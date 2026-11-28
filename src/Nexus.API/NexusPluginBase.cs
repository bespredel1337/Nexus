// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)

using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Extensions;
using Microsoft.Extensions.Logging;

namespace Nexus.API;

/// <summary>
/// Base class for Nexus consumer plugins. Owns the shared plumbing:
/// core capability bootstrap with API-version check, clean detach on core unload,
/// prefixed localized chat messages, and cached game-rules access.
/// </summary>
public abstract class NexusPluginBase : BasePlugin
{
	public INexusCoreApi CoreApi = null!;

	/// <summary>true when the core is absent or has unloaded — the plugin must stay idle.</summary>
	protected bool CoreMissing;

	// Set once Unload has run. Guards the hot-reload failure path in CounterStrikeSharp's
	// PluginContext: when a reload's Load throws, the host catches it, calls Unload on the
	// dead instance, then STILL calls OnAllPluginsLoaded on that same disposed instance. Without
	// this flag that call would re-attach a zombie (subscribe CoreUnloading, re-register the
	// module) that never gets unloaded again — exactly the "N stacked instances" symptom.
	private bool _unloaded;

	// OnCoreAttached is deferred until the core's database is up (a fresh install has none yet).
	// _pendingReady holds that wait so Unload can cancel it; _coreAttached records whether the
	// attach actually ran, so detach only undoes what happened.
	private bool _coreAttached;
	private IDisposable? _pendingReady;

	/// <summary>Override for modules that can start without the core database.</summary>
	protected virtual bool RequiresDatabaseReady => true;

	// Subscription to NexusCore.CoreAvailable, kept so Unload can take it back off the static
	// event (see Unload).
	private Action<INexusCoreApi>? _coreAvailable;

	// The proxy is cached, not the rules object it points at: writers need the proxy anyway
	// (see NexusGameRules), and a stale entity can at least be spotted through IsValid.
	private CCSGameRulesProxy? _gameRulesProxy;

	public sealed override void Load(bool hotReload)
	{
		RegisterListener<Listeners.OnMapStart>(_ =>
		{
			_gameRulesProxy = null;
			OnMapStarted();
		});

		OnPluginLoad(hotReload);
	}

	public sealed override void OnAllPluginsLoaded(bool hotReload)
	{
		// A failed hot-reload Load already unloaded us; do not attach a dead instance to the core.
		if (_unloaded)
		{
			CoreMissing = true;
			return;
		}

		// Attach again whenever a core is published: the core may be loaded after this plugin,
		// and reloading it on a live server replaces the instance. Without this the plugin would
		// stay idle until it is reloaded by hand (see NexusCore for why the capability alone
		// cannot be trusted across reloads).
		_coreAvailable = api => AttachToCore(api, hotReload: true);
		NexusCore.CoreAvailable += _coreAvailable;

		INexusCoreApi? core;
		try
		{
			core = new PluginCapability<INexusCoreApi>(NexusCapabilities.Core).Get();
		}
		catch (Exception)
		{
			// The capability was never registered at all — no core has ever been loaded.
			core = null;
		}

		if (core == null)
		{
			CoreMissing = true;
			Logger.LogCritical("Nexus.Core not found — {Plugin} stays idle until the core is loaded.", ModuleName);
			return;
		}

		AttachToCore(core, hotReload);
	}

	/// <summary>
	/// Bind to a core instance: version check, unload subscription, then the deferred
	/// OnCoreAttached once its database is up. Safe to call again for a replacement core —
	/// whatever the previous one had wired up is undone first.
	/// </summary>
	private void AttachToCore(INexusCoreApi core, bool hotReload)
	{
		if (_unloaded)
			return;

		// A reload publishes the new core; drop anything still bound to the old one.
		DetachCore();

		if (core.ApiVersion != NexusCapabilities.ApiVersion)
		{
			CoreMissing = true;
			Logger.LogCritical(
				"Nexus.Core API version mismatch (core: {CoreVersion}, plugin expects: {PluginVersion}) — {Plugin} stays idle.",
				core.ApiVersion, NexusCapabilities.ApiVersion, ModuleName);
			return;
		}

		CoreApi = core;
		CoreApi.CoreUnloading += OnCoreUnloadingInternal;

		// Modules that own player data additionally announce themselves via RegisterModule;
		// read-only/write-through plugins (Toplists, Admin) do not, so without this line
		// their successful attach would be invisible in the log.
		Logger.LogInformation("Attached to Nexus.Core (API v{Version})", CoreApi.ApiVersion);

		// OnCoreAttached runs the module's migrations and registers it — all of which need a live
		// database. On a fresh install the core is up but the database is not configured yet, so
		// wait for it (runs immediately if already ready). No restart is needed when it recovers.
		// Until it fires the module stays idle exactly as if the core were missing: OnCoreAttached
		// has not run and every module handler already guards on CoreMissing, so keep it set.
		CoreMissing = true;

		if (RequiresDatabaseReady && !CoreApi.DatabaseReady)
			Logger.LogInformation("Waiting for the Nexus.Core database before starting {Plugin}...", ModuleName);

		void AttachReady()
		{
			CoreMissing = false;
			_coreAttached = true;
			_pendingReady = null;

			try
			{
				OnCoreAttached(hotReload);
			}
			catch (Exception ex)
			{
				// A half-finished attach must not keep looking live. Commands, menus and hooks
				// all gate on CoreMissing, and running them against fields the failed attach
				// never assigned turns one error into an endless stream of NullReferenceExceptions.
				// _coreAttached stays true so Unload still runs OnCoreDetached over whatever did
				// get wired up. The commonest cause is a plugin built against a newer Nexus.API
				// than the shared assembly on the server — hence the hint.
				CoreMissing = true;
				Logger.LogCritical(ex,
					"{Plugin} failed to attach to Nexus.Core and stays idle. If this is a type or "
					+ "method load error, the shared Nexus.API.dll is older than this plugin — update "
					+ "it and restart the server.", ModuleName);
			}
		}

		IDisposable? handle = null;
		if (RequiresDatabaseReady)
			handle = CoreApi.WhenDatabaseReady(AttachReady);
		else
			AttachReady();

		// Deferred (database still down): keep the handle so Unload can cancel the pending attach.
		if (!_coreAttached)
			_pendingReady = handle;
	}

	public sealed override void Unload(bool hotReload)
	{
		_unloaded = true;

		// The locator is static and lives in the shared assembly: a stranded handler would keep
		// this instance alive forever and re-attach it on the next core load.
		if (_coreAvailable != null)
		{
			NexusCore.CoreAvailable -= _coreAvailable;
			_coreAvailable = null;
		}

		_configWatcher?.Dispose();
		_configWatcher = null;
		DetachCore();
		OnPluginUnload(hotReload);
	}

	private IDisposable? _configWatcher;

	/// <summary>
	/// Auto-reload this plugin's config when the file changes on disk. Call from
	/// OnCoreAttached: the core owns the watcher (one for the whole config tree), so this
	/// needs the core to be there — which the plugin does anyway, since it stays idle
	/// without it.
	///
	/// Values read per use (a message format, a threshold) take effect immediately.
	/// Anything captured at load time — a timer's interval, a service built from the
	/// config, a value copied into a closure — does not: override
	/// <see cref="OnConfigReloaded"/> to rebuild those, or say in the log that the change
	/// needs a restart. Silently ignoring half the file is worse than not reloading at all.
	/// </summary>
	protected void WatchConfig<T>(T config) where T : BasePluginConfig, new()
	{
		if (CoreMissing)
			return;

		// Calling this twice would otherwise strand the first subscription in the core.
		_configWatcher?.Dispose();

		var path = config.GetConfigPath();
		_configWatcher = CoreApi.WatchConfigFile(path, () =>
		{
			try
			{
				config.Reload();
			}
			catch (Exception ex)
			{
				// Usually a half-written file or a typo: keep the old values and wait for
				// the next write rather than taking the plugin down.
				Logger.LogWarning("Config {File} was not reloaded: {Reason}",
					Path.GetFileName(path), ex.InnerException?.Message ?? ex.Message);
				return;
			}

			OnConfigReloaded();
			Logger.LogInformation("Config reloaded: {File}", Path.GetFileName(path));
		});
	}

	/// <summary>The config file was re-read: re-apply whatever does not read it per use.</summary>
	protected virtual void OnConfigReloaded() { }

	private void OnCoreUnloadingInternal(bool hotReload)
	{
		// The core is going away: detach now so timers/ticks stop touching a stale reference.
		// After a core reload the consumer plugins must be reloaded as well.
		DetachCore();
	}

	private void DetachCore()
	{
		// CoreMissing is set while waiting for the database, so it cannot gate this: a plain
		// unload during that wait still has to unsubscribe and cancel the pending attach. Every
		// step below is safe to repeat, which keeps the method idempotent (it may run on core
		// unload and again on plugin unload).
		if (CoreApi is null)
			return;

		// Cancel a still-pending database wait so the core never fires OnCoreAttached on a dead
		// instance — the classic zombie left behind after a failed reload.
		_pendingReady?.Dispose();
		_pendingReady = null;

		CoreApi.CoreUnloading -= OnCoreUnloadingInternal;

		// Only undo the attach if it actually ran; it is deferred until the database is up.
		if (_coreAttached)
		{
			OnCoreDetached();
			_coreAttached = false;
		}

		CoreMissing = true;
	}

	/// <summary>Plugin-specific Load logic (replaces overriding Load).</summary>
	protected virtual void OnPluginLoad(bool hotReload) { }

	/// <summary>Plugin-specific Unload logic; runs after the core has been detached.</summary>
	protected virtual void OnPluginUnload(bool hotReload) { }

	/// <summary>The core is available: run migrations, register the module, subscribe to events.</summary>
	protected abstract void OnCoreAttached(bool hotReload);

	/// <summary>Undo everything done in OnCoreAttached (unsubscribe, unregister the module).</summary>
	protected virtual void OnCoreDetached() { }

	/// <summary>Called on every map start (game-rules cache is already reset).</summary>
	protected virtual void OnMapStarted() { }

	// ------------------------------------------------------------- helpers

	/// <summary>Localized chat message with the global core prefix and colorized tags.</summary>
	public string Msg(CCSPlayerController controller, string key, params object[] args)
	{
		var prefix = CoreMissing ? "" : CoreApi.ChatPrefix + " ";
		return NexusChat.ChatLine(prefix + Localizer.ForPlayer(controller, key, args));
	}

	/// <summary>
	/// Localized command reply: a prefixed chat line for a player, plain tagless text for
	/// the console (which cannot render colors and has no language of its own).
	/// </summary>
	protected void Reply(CommandInfo command, string key, params object[] args)
	{
		if (command.CallingPlayer is { IsValid: true } caller)
			command.ReplyToCommand(Msg(caller, key, args));
		else
			command.ReplyToCommand(NexusChat.StripColorTags(Localizer[key, args]));
	}

	/// <summary>
	/// Manual minArgs validation: replies with the core chat prefix instead of CSSharp's
	/// own "[css] Expected usage" line. usageKey names the module's own usage string,
	/// which takes the full command line as {0}.
	/// </summary>
	protected bool CheckArgs(CommandInfo command, int minArgs, string usage, string usageKey)
	{
		if (command.ArgCount - 1 >= minArgs)
			return true;

		var name = command.GetArg(0);
		if (name.StartsWith("css_", StringComparison.OrdinalIgnoreCase))
			name = "!" + name[4..];

		Reply(command, usageKey, $"{name} {usage}");
		return false;
	}

	/// <summary>
	/// True when the player holds ANY of the flags — the semantics config lists of flags always
	/// mean ("immune if admin OR vip"). Do not reach for
	/// AdminManager.PlayerHasPermissions(player, params flags) here: that overload requires EVERY
	/// listed flag, which silently turns a two-entry list into an unreachable condition.
	/// An empty list matches nobody.
	/// </summary>
	protected static bool HasAnyFlag(CCSPlayerController player, IEnumerable<string> flags) =>
		flags.Any(flag => !string.IsNullOrWhiteSpace(flag) && AdminManager.PlayerHasPermissions(player, flag));

	/// <summary>
	/// The cs_gamerules entity, cached for the map. Needed to network a rules change — see
	/// NexusGameRules.MarkChanged. Callers treat null as "unknown / not now".
	/// </summary>
	protected CCSGameRulesProxy? GameRulesProxy
	{
		get
		{
			try
			{
				// The cache is dropped on every map start; IsValid catches the window between a
				// map ending and that listener running, when ticks still reach the plugin.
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
	}

	protected CCSGameRules? GameRules
	{
		get
		{
			try
			{
				return GameRulesProxy?.GameRules;
			}
			catch (NativeException)
			{
				// The entity system is not up yet (early startup, or briefly during a map change),
				// so there are no game rules to read.
				return null;
			}
		}
	}

	public bool IsWarmup() => GameRules?.WarmupPeriod ?? false;

	/// <summary>True during the halftime intermission, when the game force-opens the scoreboard for
	/// everyone (IN_SCORE is NOT pressed, so a per-holder check cannot detect it). GamePhase 4 is
	/// halftime — the value MatchZy uses (m_gamePhase).</summary>
	public bool IsHalftime() => GameRules?.GamePhase == 4;

	/// <summary>Connected non-HLTV players, bots included (shared MinPlayers gate semantics).</summary>
	public int ConnectedPlayerCount() =>
		Utilities.GetPlayers().Count(p =>
			p is { IsValid: true, IsHLTV: false, Connected: PlayerConnectedState.Connected });
}
