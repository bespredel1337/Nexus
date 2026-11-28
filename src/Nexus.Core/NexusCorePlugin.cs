// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Modules.Extensions;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Timers;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using Nexus.API;
using Nexus.Core.Database;
using Nexus.Core.Players;
using Nexus.Core.Services;

namespace Nexus.Core;

[MinimumApiVersion(260)]
public sealed partial class NexusCorePlugin : BasePlugin, IPluginConfig<CoreConfig>
{
	public override string ModuleName => "Nexus | Core";
	public override string ModuleVersion => "1.2.0";
	public override string ModuleAuthor => "Nexus";
	public override string ModuleDescription => "Modular core: players, database, seasons, placeholders, clan tags, event bus";

	public CoreConfig Config { get; set; } = new();

	private DatabaseService _db = null!;
	private MigrationRunner _migrations = null!;
	private PlayerManager _playerManager = null!;
	private PlaceholderService _placeholders = null!;
	private ClanTagService _clanTags = null!;
	private SeasonService _seasons = null!;
	private EventBusService _eventBus = null!;
	private PlayerSettingsService _playerSettings = null!;
	private GeoIpService _geoIp = null!;
	private CoreApi _api = null!;
	internal Nexus.API.WorldText.WorldTextService WorldTextRenderer { get; private set; } = null!;
	private DateTime _loadedAtUtc;

	private CounterStrikeSharp.API.Modules.Timers.Timer? _savingTimer;
	private CounterStrikeSharp.API.Modules.Timers.Timer? _clanTagTimer;
	private ConfigWatchService _configWatch = null!;
	private IDisposable? _ownConfigWatch;
	private string _dbFingerprint = "";
	private int _purgeDays;

	// Database bootstrap is retried in the background when it fails, so the plugin finishes
	// wiring up first (capability, listeners) and only turns "live" once the database is up.
	// Readiness itself lives on the CoreApi (modules gate on it too).
	private CounterStrikeSharp.API.Modules.Timers.Timer? _dbRetryTimer;

	// Cached cs_gamerules entity, refreshed each map — used by the center-HTML pin in OnTick.
	private CCSGameRulesProxy? _gameRulesProxy;

	// Whether the HUD fix currently holds m_bGameRestart (see ApplyCenterHtmlPin).
	private bool _gameRestartPinned;

	// Diagnostics for css_nexus_hud: which condition decided the last pin, how many ticks had
	// center HTML up, and how often the flag was actually written and networked.
	private string _pinGate = "no tick yet";
	private string _hudSource = "none";
	private long _hudTicks;
	private long _pinWrites;

	public void OnConfigParsed(CoreConfig config) => Config = config;

	public override void Load(bool hotReload)
	{
		WorldTextRenderer = new Nexus.API.WorldText.WorldTextService(this);
		_loadedAtUtc = DateTime.UtcNow;
		_db = new DatabaseService(Config.Database);
		_migrations = new MigrationRunner(_db, Logger);
		_placeholders = new PlaceholderService(Logger);
		_playerManager = new PlayerManager(_db, Logger);
		_clanTags = new ClanTagService(_placeholders);
		_seasons = new SeasonService(_db, Logger);
		_eventBus = new EventBusService(Logger);
		_playerSettings = new PlayerSettingsService();
		_geoIp = new GeoIpService(ModuleDirectory, Logger);
		_configWatch = new ConfigWatchService(Logger);

		// Final state of the old season must be persisted before the season id changes.
		_seasons.BeforeRotate = () => _playerManager.SaveAllBlocking(TimeSpan.FromSeconds(30));

		_api = new CoreApi(this, _db, _migrations, _playerManager, _placeholders, _seasons,
			_eventBus, _playerSettings, _configWatch);
		// Publishing goes through the shared locator instead of registering the capability
		// directly: CounterStrikeSharp never withdraws a provider and always serves the first
		// one, so a reloaded core would keep handing modules the dead instance (see NexusCore).
		// The locator also re-attaches every module, so a core reload no longer needs the
		// modules to be reloaded by hand.
		NexusCore.PublishCore(_api);

		RegisterBuiltinPlaceholders();
		RegisterAnnouncer();
		RegisterCoreMenu();
		RegisterChat();
		RegisterChatGuard(hotReload);
		// The clan tag opt-out setting is registered by ApplyClanTagConfig below, together
		// with the timer — both exist only while the feature is enabled.

		RegisterListener<Listeners.OnClientAuthorized>((slot, steamId) =>
		{
			// While the database is still down the bootstrap has not finished; players are
			// swept in by OnDatabaseReady once it does, so skip loading them here.
			if (!_api.DatabaseReady)
				return;
			_playerManager.OnAuthorized(slot, steamId.SteamId64);
		});

		// Steam validates the SteamID seconds after the client is in on a fast reconnect, so the
		// session registers at connect from the claimed SteamID (see PlayerManager.OnConnected).
		// connect_full covers an engine that had not filled the SteamID yet at put-in-server.
		RegisterListener<Listeners.OnClientPutInServer>(slot =>
		{
			if (_api.DatabaseReady)
				_playerManager.OnConnected(slot);
		});

		RegisterEventHandler<EventPlayerConnectFull>((@event, _) =>
		{
			if (_api.DatabaseReady && @event.Userid is { IsValid: true } controller)
				_playerManager.OnConnected(controller.Slot);
			return HookResult.Continue;
		});

		// The gamerules entity is recreated every map, so the cached handle and pin state
		// always belong to one map only.
		RegisterListener<Listeners.OnMapStart>(_ =>
		{
			_gameRulesProxy = null;
			_gameRestartPinned = false;
		});

		RegisterListener<Listeners.OnClientDisconnect>(slot =>
		{
			// The leave broadcast rides on PlayerManager.PlayerUnloaded (see RegisterChat).
			_geoIp.Evict(slot);
			_playerManager.OnDisconnect(slot);
		});

		// Voice state and active center HTML are re-asserted every tick: the client displays a
		// center-HTML message only for an instant, so we push it until it expires.
		RegisterListener<Listeners.OnTick>(() =>
		{
			var now = DateTime.UtcNow;
			var centerHtmlOnScreen = false;

			foreach (var basePlayer in _playerManager.Players)
			{
				var player = (NexusPlayer)basePlayer;
				var controller = player.Controller;
				if (controller == null)
					continue;

				// Voice block: the engine occasionally resets voice flags, so the
				// core re-asserts the mute while the flag is set (see INexusPlayer).
				if (player.VoiceBlocked && (controller.VoiceFlags & VoiceFlags.Muted) == 0)
					controller.VoiceFlags |= VoiceFlags.Muted;

				// An open menu owns the center area — don't print over it (CounterStrikeSharp
				// redraws the menu itself every tick, see CenterHtmlMenu.Display). It is still
				// center HTML on screen, so it needs the pin just as much: counting it only when
				// we are the one printing left menus flickering, which is the one HUD this
				// server actually shows.
				var menuOpen = CounterStrikeSharp.API.Modules.Menu.MenuManager.GetActiveMenu(controller) != null;
				if (menuOpen)
				{
					centerHtmlOnScreen = true;
					_hudSource = "menu";
				}

				var html = player.CenterHtml;
				if (html == null)
					continue;

				if (now >= player.CenterUntil)
				{
					player.CenterHtml = null;
					continue;
				}

				if (menuOpen)
					continue;

				controller.PrintToCenterHtml(html);
				centerHtmlOnScreen = true;
				_hudSource = "core message";
			}

			ApplyCenterHtmlPin(centerHtmlOnScreen);
		});

		RegisterEventHandler<EventRoundEnd>((_, _) =>
		{
			if (Config.Saving.SaveOnRoundEnd)
				_playerManager.FlushDirty();
			return HookResult.Continue;
		});

		// Both timers bake their interval in at creation, so a config reload has to rebuild
		// them (see OnConfigReloaded).
		ApplySavingConfig();
		ApplyClanTagConfig();

		// Restart-only values, remembered so a reload can say so instead of staying quiet.
		_dbFingerprint = DatabaseFingerprint();
		_purgeDays = Config.PurgeInactiveAfterDays;
		StartConfigWatch();

		// Bring the database up last, once everything else is wired. On a fresh install the
		// admin has not filled in the Database section yet, so a failure here is expected —
		// not a crash. StartDatabase prints one clear instruction instead of a stack trace and
		// keeps retrying in the background. Everything that needs a live database (the season
		// timer, the purge, loading connected players, the "loaded" log) runs from
		// OnDatabaseReady once the connection succeeds.
		StartDatabase(hotReload);
	}

	// ------------------------------------------------------- database bootstrap

	/// <summary>
	/// Run migrations and load the current season. If the database is unreachable — the usual
	/// case on a first launch before the admin has configured it — this reports the problem in
	/// plain language and retries every 15s instead of failing the whole plugin with a stack
	/// trace. A genuine fault (a broken migration, an unexpected error) still surfaces loudly.
	/// </summary>
	private void StartDatabase(bool hotReload)
	{
		if (TryBootstrapDatabase())
		{
			// Cold start (hotReload false): this runs inside Load, before the engine globals
			// are up, so the connected-player sweep must be skipped — there are none anyway.
			// A hot-reload runs on a live server, so sweeping is both safe and required.
			OnDatabaseReady(sweepConnectedPlayers: hotReload);
			return;
		}

		// The first failure already printed the guidance box. The admin may be starting MySQL
		// or fixing the config right now, so keep trying quietly — a recovery must not need a
		// server restart.
		_dbRetryTimer = AddTimer(15f, () =>
		{
			if (!TryBootstrapDatabase(quiet: true))
				return;

			_dbRetryTimer?.Kill();
			_dbRetryTimer = null;
			Logger.LogInformation("Database is reachable again — Nexus.Core is resuming.");

			// The retry timer only fires on a running server, so the sweep is safe here and
			// picks up anyone who connected while the database was down.
			OnDatabaseReady(sweepConnectedPlayers: true);
		}, TimerFlags.REPEAT);
	}

	private bool TryBootstrapDatabase(bool quiet = false)
	{
		try
		{
			_migrations.Run(CoreMigrations.ModuleId, CoreMigrations.All);
			_seasons.Initialize(Config.Seasons);
			return true;
		}
		catch (MySqlException ex) when (IsDatabaseSetupError(ex))
		{
			if (!quiet)
				LogDatabaseUnavailable(ex);
			return false;
		}
	}

	/// <summary>
	/// Everything that only makes sense once the database is actually up. sweepConnectedPlayers
	/// is false only on a cold start, where this runs inside Load before the engine globals are
	/// ready (Utilities.GetPlayers would throw) and there are no players to load anyway.
	/// </summary>
	private void OnDatabaseReady(bool sweepConnectedPlayers)
	{
		// Release the modules first: they run their migrations and RegisterModule now, so they
		// must be registered before the player sweep below hands them connected players to load.
		_api.MarkDatabaseReady();

		// Season auto-rotation check every 10 minutes, and the inactive-player purge — both
		// need a live season, so they start only now.
		AddTimer(600f, () => _seasons.CheckRotation(Config.Seasons), TimerFlags.REPEAT);

		if (Config.PurgeInactiveAfterDays > 0)
			SchedulePurge();

		// Load everyone already on the server: a hot-reload — or a database that only came back
		// after some players joined during the outage — leaves connected players that must be
		// loaded now. quietLoad: they are already here, so a re-fired PlayerLoaded must not
		// broadcast a spurious join message.
		if (sweepConnectedPlayers)
		{
			foreach (var controller in Utilities.GetPlayers())
			{
				if (controller is { IsValid: true, IsBot: false, IsHLTV: false } &&
					controller.AuthorizedSteamID != null)
				{
					_playerManager.OnAuthorized(controller.Slot, controller.AuthorizedSteamID.SteamId64, quietLoad: true);
				}
			}
		}

		Logger.LogInformation("Nexus.Core loaded. Season #{Season}", _seasons.CurrentSeasonId);
	}

	/// <summary>Connection/credential/database problems the admin is expected to fix in the config.</summary>
	private static bool IsDatabaseSetupError(MySqlException ex) => ex.ErrorCode is
		MySqlErrorCode.UnableToConnectToHost
		or MySqlErrorCode.AccessDenied
		or MySqlErrorCode.UnknownDatabase
		or MySqlErrorCode.HostIsBlocked
		or MySqlErrorCode.HostNotPrivileged;

	private void LogDatabaseUnavailable(MySqlException ex)
	{
		var db = Config.Database;
		const string bar = "══════════════════════════════════════════════════════════════════";
		Logger.LogError(
			"\n" + bar + "\n" +
			"  Nexus.Core could not reach the database and has not started yet.\n" +
			"\n" +
			$"  Tried   : {db.Host}:{db.Port}  (database '{db.Database}', user '{db.Username}')\n" +
			$"  Reason  : {SummarizeDatabaseError(ex)}\n" +
			"\n" +
			"  Open  addons/counterstrikesharp/configs/plugins/Nexus.Core/Nexus.Core.json\n" +
			"  and fill in the 'Database' section (host, port, user, password, database\n" +
			"  name), then make sure your MySQL server is running.\n" +
			"\n" +
			"  Nexus retries automatically every 15s — no restart is needed once the\n" +
			"  database becomes reachable.\n" +
			bar);
	}

	private static string SummarizeDatabaseError(MySqlException ex) => ex.ErrorCode switch
	{
		MySqlErrorCode.UnableToConnectToHost => "cannot reach the MySQL host — is the server running and the host/port correct?",
		MySqlErrorCode.AccessDenied => "access denied — check the username and password",
		MySqlErrorCode.UnknownDatabase => "the configured database does not exist",
		_ => ex.Message,
	};

	/// <summary>
	/// Flashing-HTML-HUD fix. Re-sending center HTML every tick keeps it on screen, but on its
	/// own it *flickers*: each refresh restarts the client's fade. Parking the gamerules in the
	/// "restart" state (m_bGameRestart) pins the center channel, so the client stops fading it.
	///
	/// That flag is game state, not a render hint: while it is set the engine never leaves
	/// warmup, and the client draws "Match restarting in N" whenever m_flRestartRoundTime is in
	/// the future — which is exactly what happens after every round end. So it is pinned only
	/// while center HTML is actually on screen, never during warmup or a restart countdown, and
	/// it is cleared again the moment the HUD is gone. Clearing needs the proxy invalidated as
	/// well: a bare bool write is missed by the change detection and clients keep the last
	/// snapshot value.
	/// </summary>
	private void ApplyCenterHtmlPin(bool centerHtmlOnScreen)
	{
		var proxy = GameRulesProxy();
		if (proxy?.GameRules is not { } gameRules)
		{
			_pinGate = "no gamerules";
			return;
		}

		// The engine schedules a restart after every round end, and while m_flRestartRoundTime is
		// in the future a set m_bGameRestart makes the client draw "Match restarting in N" over
		// the screen (verified on the live server 2026-08-14 by pinning through that window —
		// the banner showed up after every round). So the inter-round window stays unpinned and
		// the menu flickers there; that is the cheaper of the two.
		var restartPending = gameRules.RestartRoundTime >= Server.CurrentTime;

		// Freeze time is deliberately NOT excluded. It was, out of fear for the first-round C4
		// hand-out, but that came from a version where the pin was held unconditionally and
		// forever — including through warmup, which is what actually broke the first round.
		// Every published fix of this kind (Ghost's, Deana's) pins through freeze time; only
		// warmup is worth gating, and that gate stays right below.
		var pin = centerHtmlOnScreen
			&& !gameRules.WarmupPeriod
			&& !restartPending;

		// Which condition decided it, for css_nexus_hud: from the outside every "no pin" looks
		// identical, and the flicker question is exactly "does the pin run here or not".
		if (centerHtmlOnScreen)
			_hudTicks++;

		_pinGate = !centerHtmlOnScreen ? "no center html on screen"
			: gameRules.WarmupPeriod ? "warmup"
			: restartPending ? "restart countdown"
			: gameRules.FreezePeriod ? "pinned (freeze time)"
			: "pinned";

		// Never touch the flag unless this fix put it there: the engine owns it otherwise.
		if (!pin && !_gameRestartPinned)
			return;

		_gameRestartPinned = pin;

		// Act only on a real change, comparing against the live value rather than a cached
		// bool — the engine writes the flag back on its own, and that has to be re-asserted.
		// Networking it every tick re-sends the whole gamerules block, and the client redraws
		// its center panel on every one of those: that IS the flicker this fix exists to
		// remove (visible in rounds, absent during warmup, where the pin never runs).
		if (gameRules.GameRestart == pin)
			return;

		gameRules.GameRestart = pin;
		NexusGameRules.MarkChanged(proxy);
		_pinWrites++;
	}

	/// <summary>Drop the center-HTML pin, leaving the gamerules the way the engine expects.</summary>
	private void ReleaseCenterHtmlPin()
	{
		if (!_gameRestartPinned)
			return;

		_gameRestartPinned = false;

		try
		{
			var proxy = GameRulesProxy();
			if (proxy?.GameRules is not { GameRestart: true } gameRules)
				return;

			gameRules.GameRestart = false;
			NexusGameRules.MarkChanged(proxy);
		}
		catch (NativeException)
		{
			// Map is unloading — nothing to restore into.
		}
	}

	/// <summary>
	/// Lazily find and cache the cs_gamerules entity; the cache is cleared on every map start,
	/// and IsValid covers the window between a map ending and that listener running.
	/// </summary>
	private CCSGameRulesProxy? GameRulesProxy()
	{
		try
		{
			if (_gameRulesProxy is { IsValid: true })
				return _gameRulesProxy;

			return _gameRulesProxy = NexusGameRules.FindProxy();
		}
		catch (NativeException)
		{
			_gameRulesProxy = null;
			return null;
		}
	}

	public override void Unload(bool hotReload)
	{
		// The HUD fix must not leave m_bGameRestart set behind on a live server.
		ReleaseCenterHtmlPin();

		// A database bootstrap may still be retrying if it never succeeded — stop it.
		_dbRetryTimer?.Kill();
		_dbRetryTimer = null;

		// Stop watching before the modules detach: their reload callbacks are about to die.
		_ownConfigWatch?.Dispose();
		_ownConfigWatch = null;
		_configWatch.Dispose();

		// Save first: CoreUnloading makes modules unregister, after which
		// the PlayerManager has nobody left to persist data for.
		_playerManager.SaveAllBlocking(TimeSpan.FromSeconds(10));
		_api.InvokeCoreUnloading(hotReload);

		// After the modules have detached: the capability now resolves to null, so anything
		// looking the core up sees "not installed" rather than this dead instance.
		NexusCore.WithdrawCore(_api);
		WorldTextRenderer.Dispose();

		_geoIp.Dispose();
	}

	// ------------------------------------------------------- config auto-reload

	/// <summary>
	/// One watcher for the whole config tree, shared with every module through
	/// INexusCoreApi.WatchConfigFile. The core's own config is just its first subscriber.
	/// AutoReload is read once here on purpose: turning the watcher off from inside the
	/// file it watches is a knot not worth tying.
	/// </summary>
	private void StartConfigWatch()
	{
		if (!Config.AutoReload)
		{
			Logger.LogInformation("Config auto-reload is disabled (Core config AutoReload).");
			return;
		}

		// …/configs/plugins/Nexus.Core/Nexus.Core.json -> …/configs/plugins
		var ownPath = Config.GetConfigPath();
		var root = Path.GetDirectoryName(Path.GetDirectoryName(ownPath));
		if (root == null || !Directory.Exists(root))
		{
			Logger.LogWarning("Config auto-reload off: cannot resolve the config root of {Path}", ownPath);
			return;
		}

		_configWatch.Start(root);
		_ownConfigWatch = _configWatch.Subscribe(ownPath, () =>
		{
			try
			{
				Config.Reload();
			}
			catch (Exception ex)
			{
				Logger.LogWarning("Nexus.Core.json was not reloaded: {Reason}",
					ex.InnerException?.Message ?? ex.Message);
				return;
			}

			OnConfigReloaded();
			Logger.LogInformation("Config reloaded: Nexus.Core.json");
		});
	}

	/// <summary>
	/// The config file changed on disk. Values the core reads per use (ChatPrefix, MenuMode,
	/// Chat.*, Announcements, Seasons) are already live by the time this runs; the rest is
	/// rebuilt here, and what genuinely needs a restart is named in the log rather than
	/// silently ignored.
	/// </summary>
	private void OnConfigReloaded()
	{
		ApplySavingConfig();
		ApplyClanTagConfig();

		if (DatabaseFingerprint() != _dbFingerprint)
		{
			Logger.LogWarning(
				"Database settings changed, but the connection is built once at load — restart the server to apply them.");
		}

		if (Config.PurgeInactiveAfterDays != _purgeDays)
		{
			Logger.LogWarning(
				"PurgeInactiveAfterDays changed to {Days}; the purge only runs at load, so it will apply on the next restart.",
				Config.PurgeInactiveAfterDays);
		}
	}

	/// <summary>Periodic flush of dirty player data; the interval is fixed per timer.</summary>
	private void ApplySavingConfig()
	{
		_savingTimer?.Kill();
		_savingTimer = Config.Saving.IntervalSeconds > 0
			? AddTimer(Config.Saving.IntervalSeconds, () => _playerManager.FlushDirty(), TimerFlags.REPEAT)
			: null;
	}

	/// <summary>
	/// Clan tags: the timer and the opt-out setting both exist only while the feature is on,
	/// so toggling Enabled has to add or remove them.
	/// </summary>
	private void ApplyClanTagConfig()
	{
		_clanTagTimer?.Kill();
		_clanTagTimer = null;

		if (!Config.ClanTag.Enabled)
		{
			// Only the clan tag's own setting — the core may register others later, and
			// they have nothing to do with clan tags being off.
			_playerSettings.Unregister(CoreMigrations.ModuleId, ClanTagService.SettingKey);
			return;
		}

		_clanTagTimer = AddTimer(Math.Max(1f, Config.ClanTag.ReapplySeconds), () =>
		{
			foreach (var player in _playerManager.Players)
				_clanTags.Apply((NexusPlayer)player, Config.ClanTag);
		}, TimerFlags.REPEAT);

		RegisterCoreSettings();
	}

	/// <summary>Identity of the database connection, to spot changes a reload cannot apply.</summary>
	private string DatabaseFingerprint()
	{
		var db = Config.Database;
		return $"{db.Host}:{db.Port}/{db.Database}/{db.Username}/{db.Password}/{db.SslMode}";
	}

	/// <summary>Admin: end the current season and start a new one.</summary>
	[CounterStrikeSharp.API.Core.Attributes.Registration.ConsoleCommand("css_nexus_season_rotate", "End the current season and start a new one")]
	[CounterStrikeSharp.API.Modules.Admin.RequiresPermissions("@css/root")]
	public void OnSeasonRotate(CCSPlayerController? caller, CounterStrikeSharp.API.Modules.Commands.CommandInfo command)
	{
		command.ReplyToCommand($"{PlainPrefix} Season rotation started...");
		_ = Task.Run(() =>
		{
			var newId = _seasons.Rotate(Config.Seasons.NameFormat);
			Server.NextWorldUpdate(() =>
				BroadcastLine(NexusChat.ChatLine($"{Config.ChatPrefix} A new season has started! (#{newId})")));
		});
	}

	private void RegisterBuiltinPlaceholders()
	{
		_placeholders.RegisterPlayer(CoreMigrations.ModuleId, "name", p => p.PlayerName);
		_placeholders.RegisterPlayer(CoreMigrations.ModuleId, "steamid", p => p.SteamID.ToString());
		_placeholders.RegisterServer(CoreMigrations.ModuleId, "map_name", () => Server.MapName);
		_placeholders.RegisterServer(CoreMigrations.ModuleId, "max_players", () => Server.MaxPlayers.ToString());
		_placeholders.RegisterServer(CoreMigrations.ModuleId, "players_online",
			() => Utilities.GetPlayers().Count(p => p is { IsValid: true, IsBot: false, IsHLTV: false }).ToString());
	}

	private void SchedulePurge()
	{
		_ = Task.Run(async () =>
		{
			try
			{
				await using var connection = await _db.OpenAsync();
				var deleted = await Dapper.SqlMapper.ExecuteAsync(connection,
					"DELETE FROM nexus_players WHERE last_seen < DATE_SUB(CURRENT_TIMESTAMP, INTERVAL @Days DAY)",
					new { Days = Config.PurgeInactiveAfterDays });

				if (deleted > 0)
					Logger.LogInformation("Purged {Count} inactive players (>{Days} days)", deleted, Config.PurgeInactiveAfterDays);
			}
			catch (Exception ex)
			{
				Logger.LogError(ex, "Purge failed");
			}
		});
	}
}
