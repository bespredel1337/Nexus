// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using CounterStrikeSharp.API.Core;

namespace Nexus.API;

/// <summary>
/// Public API of the Nexus core, available to modules via
/// PluginCapability&lt;INexusCoreApi&gt;(NexusCapabilities.Core).
/// </summary>
public interface INexusCoreApi
{
	/// <summary>Shared owner-scoped world text renderer. Game thread only.</summary>
	WorldText.INexusWorldTextProvider WorldText { get; }

	/// <summary>MySQL connection string (modules own their tables themselves).</summary>
	string ConnectionString { get; }

	/// <summary>ID of the current season (the nexus_seasons row with ended_at IS NULL).</summary>
	int CurrentSeasonId { get; }

	/// <summary>Core API version for module compatibility checks.</summary>
	int ApiVersion { get; }

	/// <summary>
	/// True once the database is up and the core has run its migrations and loaded the season.
	/// On a fresh install the admin has not configured the database yet, so the core finishes
	/// wiring up but stays not-ready and retries the connection in the background. Modules must
	/// not touch the database (RunMigrations, RegisterModule, queries) until this is true —
	/// NexusPluginBase already defers OnCoreAttached until then, so most modules never read it.
	/// </summary>
	bool DatabaseReady { get; }

	/// <summary>
	/// Run onReady on the main thread as soon as the database is ready. If it already is, the
	/// callback runs immediately (synchronously, before this returns). It fires at most once.
	/// Dispose the returned handle to cancel a still-pending wait (e.g. from the module's Unload
	/// before the database ever came up). NexusPluginBase uses this to gate OnCoreAttached, so a
	/// module only needs it directly for extra work that must wait for the database.
	/// </summary>
	IDisposable WhenDatabaseReady(Action onReady);

	/// <summary>Global chat prefix (core config), already containing {color} tags.</summary>
	string ChatPrefix { get; }

	/// <summary>
	/// Register a module. The core starts orchestrating load/save of the module's player data.
	/// For players already loaded, LoadPlayerAsync is invoked immediately (module hot-reload).
	/// </summary>
	INexusModuleContext RegisterModule(INexusModule module);

	/// <summary>Player by controller (null for bots/invalid).</summary>
	INexusPlayer? GetPlayer(CCSPlayerController? controller);

	/// <summary>Player by SteamID64.</summary>
	INexusPlayer? GetPlayer(ulong steamId);

	/// <summary>All online players (including those not fully loaded yet).</summary>
	IReadOnlyCollection<INexusPlayer> Players { get; }

	/// <summary>Player fully loaded by all modules. Main thread.</summary>
	event Action<INexusPlayer>? PlayerLoaded;

	/// <summary>Player is unloading (before the final save). Main thread.</summary>
	event Action<INexusPlayer>? PlayerUnloaded;

	/// <summary>Core is unloading; the argument is the hot-reload flag. Modules must detach.</summary>
	event Action<bool>? CoreUnloading;

	/// <summary>Season changed; the argument is the new season ID. Main thread.</summary>
	event Action<int>? SeasonChanged;

	/// <summary>Register a {key} placeholder resolved per player.</summary>
	void RegisterPlayerPlaceholder(string moduleId, string key, Func<CCSPlayerController, string> resolver);

	/// <summary>Register a server-wide {key} placeholder.</summary>
	void RegisterServerPlaceholder(string moduleId, string key, Func<string> resolver);

	/// <summary>Replace all known placeholders in the input string.</summary>
	string ReplacePlaceholders(CCSPlayerController? player, string input);

	/// <summary>Schedule an immediate save of all dirty data (fire-and-forget).</summary>
	void FlushDirty();

	/// <summary>Save all dirty data and await completion. Runs on background threads; safe to await from Task.Run.</summary>
	Task FlushDirtyAsync();

	/// <summary>Publish an event to all subscribers. Main thread only.</summary>
	void PublishEvent(NexusEvent nexusEvent);

	/// <summary>
	/// Subscribe to events of type T (subscribe to NexusEvent itself to receive everything).
	/// Main thread only. Dispose the handle to unsubscribe; all subscriptions with a module's
	/// ownerId are also removed automatically when that module context is unregistered.
	/// </summary>
	IDisposable SubscribeEvent<T>(string ownerId, Action<T> handler) where T : NexusEvent;

	/// <summary>
	/// Register a boolean player preference shown in the core's css_settings menu.
	/// Settings with a module's ownerId are removed automatically on module unregister.
	/// </summary>
	void RegisterPlayerSetting(NexusPlayerSetting setting);

	/// <summary>Remove all css_settings entries registered under the owner.</summary>
	void UnregisterPlayerSettings(string ownerId);

	/// <summary>
	/// Run versioned migrations for a module. Versions are tracked in nexus_schema_version
	/// per (module, version); only new ones are applied, each in its own transaction.
	/// Call in OnAllPluginsLoaded before RegisterModule. Blocks synchronously (fast).
	/// </summary>
	void RunMigrations(string moduleId, IReadOnlyList<NexusMigration> migrations);

	/// <summary>
	/// Open a menu for the player, rendered per the core MenuMode config (center HTML
	/// or chat); selection via chat !1..!9. Option text is plain (no {color} tags —
	/// center HTML would show them literally). Submenus: open another menu from
	/// OnSelect. Main thread only.
	/// </summary>
	void OpenMenu(CCSPlayerController player, string title, IReadOnlyList<NexusMenuOption> options);

	/// <summary>Close the player's active menu, if any. Main thread only.</summary>
	void CloseMenu(CCSPlayerController player);

	/// <summary>
	/// Register an entry of the shared css_menu root menu. The title resolves per
	/// player (localize with the owning plugin's Localizer); entries the viewer lacks
	/// the permission for are hidden. Dispose the handle to remove the entry; entries
	/// registered under a module's ownerId are also removed on module unregister.
	/// </summary>
	IDisposable RegisterMenuEntry(NexusMenuEntry entry);

	/// <summary>Remove all css_menu entries registered under the owner.</summary>
	void UnregisterMenuEntries(string ownerId);

	/// <summary>
	/// Call onChanged whenever the file at path is rewritten. The core watches the whole
	/// config tree with a single watcher and routes events to the file's subscriber;
	/// bursts are debounced (one save fires several OS events) and onChanged runs on the
	/// game main thread. Off when Core config AutoReload is false.
	/// Dispose the handle to stop watching. Prefer NexusPluginBase.WatchConfig, which
	/// wires this to the plugin's own config file.
	/// </summary>
	IDisposable WatchConfigFile(string path, Action onChanged);
}

/// <summary>One selectable entry of a core-rendered menu.</summary>
public sealed record NexusMenuOption(string Text, Action<CCSPlayerController> OnSelect, bool Disabled = false);

/// <summary>
/// An entry of the shared css_menu root menu. OnOpen typically opens the module's
/// own submenu via OpenMenu. Permission null = visible to everyone; lower Order
/// sorts first. Visible is an extra per-viewer gate for entries whose audience is not
/// an admin flag (e.g. VIPs only) — null means no extra gate.
/// </summary>
public sealed record NexusMenuEntry(
	string OwnerId,
	Func<CCSPlayerController, string> Title,
	Action<CCSPlayerController> OnOpen,
	string? Permission = null,
	int Order = 0,
	Func<CCSPlayerController, bool>? Visible = null);

/// <summary>A single SQL migration of a module. Sql may contain multiple statements separated by ';'.</summary>
public sealed record NexusMigration(int Version, string Name, string Sql);

/// <summary>
/// A boolean player preference editable through the core's css_settings menu.
/// Key is the nexus_settings storage key. DisplayName is resolved per player so the
/// owning plugin can localize it with its own Localizer. OnChanged fires on the main
/// thread after the new value has been stored on the player.
/// </summary>
public sealed record NexusPlayerSetting(
	string OwnerId,
	string Key,
	bool DefaultValue,
	Func<CCSPlayerController, string> DisplayName,
	Action<INexusPlayer, bool>? OnChanged = null);

/// <summary>Handle of a registered module.</summary>
public interface INexusModuleContext
{
	string ModuleId { get; }

	/// <summary>Unregister the module (mandatory in the module's Unload).</summary>
	void Unregister();
}

/// <summary>Capability keys and API constants.</summary>
public static class NexusCapabilities
{
	public const string Core = "nexus:core";

	/// <summary>INexusVipApi, published by the Vip module (absent when it is not installed).</summary>
	public const string Vip = "nexus:vip";

	public const int ApiVersion = 8;
}
