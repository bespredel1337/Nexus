// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging;
using Nexus.API;
using Nexus.Core.Database;
using Nexus.Core.Players;
using Nexus.Core.Services;

namespace Nexus.Core;

public sealed class CoreApi : INexusCoreApi
{
	private readonly NexusCorePlugin _plugin;
	private readonly DatabaseService _db;
	private readonly MigrationRunner _migrations;
	private readonly PlayerManager _playerManager;
	private readonly PlaceholderService _placeholders;
	private readonly SeasonService _seasons;
	private readonly EventBusService _eventBus;
	private readonly PlayerSettingsService _playerSettings;
	private readonly ConfigWatchService _configWatch;

	public CoreApi(
		NexusCorePlugin plugin,
		DatabaseService db,
		MigrationRunner migrations,
		PlayerManager playerManager,
		PlaceholderService placeholders,
		SeasonService seasons,
		EventBusService eventBus,
		PlayerSettingsService playerSettings,
		ConfigWatchService configWatch)
	{
		_configWatch = configWatch;
		_plugin = plugin;
		_db = db;
		_migrations = migrations;
		_playerManager = playerManager;
		_placeholders = placeholders;
		_seasons = seasons;
		_eventBus = eventBus;
		_playerSettings = playerSettings;

		// Per-subscriber isolation, same as InvokeCoreUnloading below: these events fan out
		// to independent modules, and one of them throwing must not silently deprive the
		// rest — a module that misses SeasonChanged keeps writing into the closed season.
		_playerManager.PlayerLoaded += p => SafeEvent.Invoke(PlayerLoaded, p, nameof(PlayerLoaded), _plugin.Logger);
		_playerManager.PlayerUnloaded += p => SafeEvent.Invoke(PlayerUnloaded, p, nameof(PlayerUnloaded), _plugin.Logger);
		_seasons.SeasonChangedBackground += id =>
			Server.NextWorldUpdate(() => SafeEvent.Invoke(SeasonChanged, id, nameof(SeasonChanged), _plugin.Logger));
	}

	public Nexus.API.WorldText.INexusWorldTextProvider WorldText => _plugin.WorldTextRenderer.Provider;
	public string ConnectionString => _db.ConnectionString;
	public int CurrentSeasonId => _seasons.CurrentSeasonId;
	public int ApiVersion => NexusCapabilities.ApiVersion;
	public string ChatPrefix => _plugin.Config.ChatPrefix;

	// Database readiness gate. Modules that touch the database (their migrations, RegisterModule)
	// must wait for this instead of running unconditionally on attach — on a fresh install the
	// database is not configured yet and the core is still retrying the connection. Everything
	// here lives on the main thread (attach and the ready signal both run there), so no lock.
	private bool _databaseReady;
	private readonly List<Action> _readyWaiters = [];

	public bool DatabaseReady => _databaseReady;

	public IDisposable WhenDatabaseReady(Action onReady)
	{
		if (_databaseReady)
		{
			onReady();
			return NoopDisposable.Instance;
		}

		_readyWaiters.Add(onReady);
		return new ReadyWaiterHandle(this, onReady);
	}

	/// <summary>The database came up: release every waiter once, each isolated so one failing
	/// module cannot rob the rest of their attach or take down the core's bootstrap.</summary>
	internal void MarkDatabaseReady()
	{
		if (_databaseReady)
			return;

		_databaseReady = true;

		// Snapshot: a waiter may register more waiters or dispose others while running.
		var waiters = _readyWaiters.ToArray();
		_readyWaiters.Clear();

		foreach (var waiter in waiters)
		{
			try
			{
				waiter();
			}
			catch (Exception ex)
			{
				_plugin.Logger.LogError(ex, "A module failed to attach after the database became ready");
			}
		}
	}

	private sealed class ReadyWaiterHandle(CoreApi api, Action waiter) : IDisposable
	{
		public void Dispose() => api._readyWaiters.Remove(waiter);
	}

	private sealed class NoopDisposable : IDisposable
	{
		public static readonly NoopDisposable Instance = new();
		public void Dispose() { }
	}

	public event Action<INexusPlayer>? PlayerLoaded;
	public event Action<INexusPlayer>? PlayerUnloaded;
	public event Action<bool>? CoreUnloading;
	public event Action<int>? SeasonChanged;

	/// <summary>
	/// Per-subscriber isolation matters most here: one broken module (e.g. its DLL was
	/// replaced on disk while loaded) must not prevent the remaining modules from detaching.
	/// </summary>
	internal void InvokeCoreUnloading(bool hotReload) =>
		SafeEvent.Invoke(CoreUnloading, hotReload, nameof(CoreUnloading), _plugin.Logger);

	/// <summary>
	/// Names of the plugins currently attached to the core — including ones that never
	/// call RegisterModule (Toplists, Admin), which css_nexus_status would otherwise not
	/// see at all. Every NexusPluginBase subscribes CoreUnloading exactly once on attach
	/// and unsubscribes on detach, so the event's invocation list doubles as the
	/// attachment registry without any extra API surface.
	/// </summary>
	internal IReadOnlyList<string> AttachedPlugins =>
		CoreUnloading?.GetInvocationList()
			.Select(d => (d.Target as BasePlugin)?.ModuleName ?? d.Target?.GetType().Name ?? "unknown")
			.ToArray() ?? [];

	public void OpenMenu(CCSPlayerController player, string title, IReadOnlyList<NexusMenuOption> options)
	{
		if (player is not { IsValid: true })
			return;

		if (_plugin.Config.MenuMode.Equals("chat", StringComparison.OrdinalIgnoreCase))
		{
			var menu = new CounterStrikeSharp.API.Modules.Menu.ChatMenu(title);
			foreach (var option in options)
				menu.AddMenuOption(option.Text, (controller, _) => option.OnSelect(controller), option.Disabled);
			CounterStrikeSharp.API.Modules.Menu.MenuManager.OpenChatMenu(player, menu);
			return;
		}

		var centerMenu = new CounterStrikeSharp.API.Modules.Menu.CenterHtmlMenu(title, _plugin);
		foreach (var option in options)
			centerMenu.AddMenuOption(option.Text, (controller, _) => option.OnSelect(controller), option.Disabled);
		CounterStrikeSharp.API.Modules.Menu.MenuManager.OpenCenterHtmlMenu(_plugin, player, centerMenu);
	}

	public void CloseMenu(CCSPlayerController player) =>
		CounterStrikeSharp.API.Modules.Menu.MenuManager.CloseActiveMenu(player);

	// ---------------------------------------------------------- css_menu registry (main thread)

	private readonly List<NexusMenuEntry> _menuEntries = [];

	internal IEnumerable<NexusMenuEntry> MenuEntries => _menuEntries.OrderBy(e => e.Order);

	public IDisposable RegisterMenuEntry(NexusMenuEntry entry)
	{
		_menuEntries.Add(entry);
		return new MenuEntryHandle(this, entry);
	}

	public void UnregisterMenuEntries(string ownerId) =>
		_menuEntries.RemoveAll(e => e.OwnerId == ownerId);

	private sealed class MenuEntryHandle(CoreApi api, NexusMenuEntry entry) : IDisposable
	{
		public void Dispose() => api._menuEntries.Remove(entry);
	}

	public INexusModuleContext RegisterModule(INexusModule module)
	{
		if (string.IsNullOrWhiteSpace(module.ModuleId))
			throw new ArgumentException("ModuleId must not be empty.", nameof(module));

		_playerManager.AddModule(module);
		_plugin.Logger.LogInformation("Module registered: {Module}", module.ModuleId);
		return new ModuleContext(this, module);
	}

	public INexusPlayer? GetPlayer(CCSPlayerController? controller)
	{
		if (controller is not { IsValid: true } || controller.IsBot || controller.IsHLTV)
			return null;

		var steamId = controller.SteamID;
		return steamId == 0 ? null : _playerManager.Get(steamId);
	}

	public INexusPlayer? GetPlayer(ulong steamId) => _playerManager.Get(steamId);

	public IReadOnlyCollection<INexusPlayer> Players => _playerManager.Players;

	public void RegisterPlayerPlaceholder(string moduleId, string key, Func<CCSPlayerController, string> resolver) =>
		_placeholders.RegisterPlayer(moduleId, key, resolver);

	public void RegisterServerPlaceholder(string moduleId, string key, Func<string> resolver) =>
		_placeholders.RegisterServer(moduleId, key, resolver);

	public string ReplacePlaceholders(CCSPlayerController? player, string input) =>
		_placeholders.Replace(player, input);

	public void FlushDirty() => _playerManager.FlushDirty();

	public Task FlushDirtyAsync() => _playerManager.FlushAsync();

	public void PublishEvent(NexusEvent nexusEvent) => _eventBus.Publish(nexusEvent);

	public IDisposable SubscribeEvent<T>(string ownerId, Action<T> handler) where T : NexusEvent =>
		_eventBus.Subscribe(ownerId, handler);

	public void RegisterPlayerSetting(NexusPlayerSetting setting) => _playerSettings.Register(setting);

	public void UnregisterPlayerSettings(string ownerId) => _playerSettings.UnregisterOwner(ownerId);

	public void RunMigrations(string moduleId, IReadOnlyList<NexusMigration> migrations) =>
		_migrations.Run(moduleId, migrations);

	public IDisposable WatchConfigFile(string path, Action onChanged) =>
		_configWatch.Subscribe(path, onChanged);

	private sealed class ModuleContext : INexusModuleContext
	{
		private readonly CoreApi _api;
		private readonly INexusModule _module;
		private bool _unregistered;

		public ModuleContext(CoreApi api, INexusModule module)
		{
			_api = api;
			_module = module;
		}

		public string ModuleId => _module.ModuleId;

		public void Unregister()
		{
			if (_unregistered)
				return;

			_unregistered = true;
			_api._playerManager.RemoveModule(_module);
			_api._placeholders.UnregisterModule(_module.ModuleId);
			_api._eventBus.UnsubscribeOwner(_module.ModuleId);
			_api._playerSettings.UnregisterOwner(_module.ModuleId);
			_api.UnregisterMenuEntries(_module.ModuleId);
			_api._plugin.Logger.LogInformation("Module unregistered: {Module}", _module.ModuleId);
		}
	}
}
