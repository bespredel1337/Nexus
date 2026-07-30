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
	public override string ModuleVersion => "1.0.1";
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

	// Cached cs_gamerules, refreshed each map — used by the flashing-HTML-HUD fix in OnTick.
	private CCSGameRules? _gameRules;

	// Whether the HUD fix currently holds m_bGameRestart (see ApplyCenterHtmlPin).
	private bool _gameRestartPinned;

	public void OnConfigParsed(CoreConfig config) => Config = config;

	public override void Load(bool hotReload)
	{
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

		// The gamerules entity is recreated every map, so the cached handle must be dropped.
		RegisterListener<Listeners.OnMapStart>(_ =>
		{
			_gameRules = null;
			_gameRestartPinned = false;
		});

		RegisterListener<Listeners.OnClientDisconnect>(slot =>
		{
			// The leave broadcast rides on PlayerManager.PlayerUnloaded (see RegisterChat).
			_geoIp.Evict(slot);
			_playerManager.OnDisconnect(slot);
		});

		// Re-send active center-HTML messages: the client displays them only for an instant,
		// so we push them every tick until they expire.
		RegisterListener<Listeners.OnTick>(() =>
		{
			var now = DateTime.UtcNow;
			var centerHtmlOnScreen = false;

			foreach (var basePlayer in _playerManager.Players)
			{
				var player = (NexusPlayer)basePlayer;

				// Voice block: the engine occasionally resets voice flags, so the
				// core re-asserts the mute while the flag is set (see INexusPlayer).
				if (player.VoiceBlocked && player.Controller is { } muted
					&& (muted.VoiceFlags & VoiceFlags.Muted) == 0)
					muted.VoiceFlags |= VoiceFlags.Muted;

				var html = player.CenterHtml;
				if (html == null)
					continue;

				if (now >= player.CenterUntil)
				{
					player.CenterHtml = null;
					continue;
				}

				// An open menu owns the center area — don't fight it (both re-print per tick).
				var controller = player.Controller;
				if (controller == null
					|| CounterStrikeSharp.API.Modules.Menu.MenuManager.GetActiveMenu(controller) != null)
					continue;

				controller.PrintToCenterHtml(html);
				centerHtmlOnScreen = true;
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
	/// warmup and skips the first-round C4 hand-out, and the client draws "Match restarting
	/// in N" whenever m_flRestartRoundTime is in the future — which is exactly what happens
	/// after every round end. So it is pinned only while center HTML is actually on screen,
	/// never during warmup, freeze time or a real restart countdown, and it is cleared again
	/// the moment the HUD is gone. Clearing needs an explicit network state change: a bare
	/// bool write is missed by the change detection and clients keep the last snapshot value.
	/// </summary>
	private void ApplyCenterHtmlPin(bool centerHtmlOnScreen)
	{
		var gameRules = GameRules();
		if (gameRules == null)
			return;

		var pin = centerHtmlOnScreen
			&& !gameRules.WarmupPeriod
			&& !gameRules.FreezePeriod
			&& gameRules.RestartRoundTime < Server.CurrentTime;

		// While pinned the flag is re-asserted every tick: the engine writes it back.
		if (!pin && !_gameRestartPinned)
			return;

		_gameRestartPinned = pin;
		gameRules.GameRestart = pin;
		MarkGameRulesFieldChanged(gameRules, "m_bGameRestart");
	}

	/// <summary>
	/// Marks a CCSGameRules field as changed for networking. CCSGameRules is not a CBaseEntity,
	/// so Utilities.SetStateChanged rejects it; replicate what the engine does itself:
	/// NetworkStateChanged(gameRules + 8, fieldOffset).
	/// </summary>
	private static void MarkGameRulesFieldChanged(CCSGameRules gameRules, string fieldName)
	{
		const int chainOffset = 8;
		var fieldOffset = Schema.GetSchemaOffset("CCSGameRules", fieldName);
		if (fieldOffset < 0)
			return;

		NativeAPI.SchemaNetworkStateChanged(
			gameRules.Handle + chainOffset,
			(uint)fieldOffset,
			0xFFFFFFFF,
			0xFFFFFFFF);
	}

	/// <summary>Drop the center-HTML pin, leaving the gamerules the way the engine expects.</summary>
	private void ReleaseCenterHtmlPin()
	{
		if (!_gameRestartPinned)
			return;

		_gameRestartPinned = false;

		try
		{
			var gameRules = GameRules();
			if (gameRules == null)
				return;

			gameRules.GameRestart = false;
			MarkGameRulesFieldChanged(gameRules, "m_bGameRestart");
		}
		catch (NativeException)
		{
			// Map is unloading — nothing to restore into.
		}
	}

	/// <summary>Lazily find and cache cs_gamerules; the cache is cleared on every map start.</summary>
	private CCSGameRules? GameRules()
	{
		if (_gameRules != null)
			return _gameRules;

		try
		{
			return _gameRules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
				.FirstOrDefault()?.GameRules;
		}
		catch (NativeException)
		{
			// The entity system is not up yet (early startup or briefly during a map change);
			// there are no game rules to read. null is treated as "not now".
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
