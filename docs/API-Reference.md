# API Reference

Everything a module talks to lives in the **`Nexus.API`** assembly (namespace `Nexus.API`). This
page documents the public surface. For a runnable walkthrough see
[Writing a Module](Writing-a-Module.md) and the [`Nexus.Example`](../examples/Nexus.Example) project.

- [`NexusPluginBase`](#nexuspluginbase) — the base class every module inherits.
- [`INexusCoreApi`](#inexuscoreapi) — the core, obtained via a capability.
- [`INexusModule`](#inexusmodule) — the load/save contract.
- [`INexusPlayer`](#inexusplayer) — an online player.
- [Events](#events) — the inter-module bus.
- [Menus & settings](#menus--settings) — shared UI records.
- [Migrations](#migrations)
- [Colour tags](#colour-tags)
- [Game rules](#game-rules) — networking a change written into `CCSGameRules`.
- [World text](#world-text) — floating text in the world, scoped to your plugin.
- [Panorama HUD](#panorama-hud) — `custom_hud_layout` panels driven from the server.
- [Threading](#threading)

---

## NexusPluginBase

`abstract class NexusPluginBase : BasePlugin`

Inherit this instead of `BasePlugin`. It bootstraps the core capability, checks the API version,
defers your start until the database is ready, and detaches cleanly on core or plugin unload. You
**override the `On…` hooks below — never `Load`/`Unload`** (they are sealed).

| Member | Description |
|---|---|
| `INexusCoreApi CoreApi` | The core. Valid from `OnCoreAttached` until `OnCoreDetached`. |
| `bool CoreMissing` | `true` when the core is absent or has unloaded, or while waiting for the database. Guard game logic with it. |
| `virtual bool RequiresDatabaseReady` | Default `true`. Override with `false` in a module that has no data of its own: `OnCoreAttached` then runs as soon as the core is present instead of waiting for the database. Anything that does reach the database must still check `CoreApi.DatabaseReady`. |
| `void OnPluginLoad(bool hotReload)` | Plugin-specific load (replaces overriding `Load`). Runs before the core is attached. |
| `void OnPluginUnload(bool hotReload)` | Plugin-specific unload, after the core is detached. |
| **`void OnCoreAttached(bool hotReload)`** | **The module's real start.** The core is present and its database is ready. Run migrations, register the module, subscribe, register settings/menus here. Abstract — you must implement it. |
| `void OnCoreDetached()` | Undo everything from `OnCoreAttached` (unsubscribe, `Unregister()` the module). |
| `void OnMapStarted()` | Called on every map start (the game-rules cache has just been reset). |
| `void OnConfigReloaded()` | Your config file was re-read — re-apply anything not read per use (see `WatchConfig`). |
| `void WatchConfig<T>(T config)` | Hot-reload this plugin's config when the file changes. Call from `OnCoreAttached`. |
| `string Msg(controller, key, args…)` | Localized chat line with the global prefix and colour tags resolved. |
| `void Reply(CommandInfo, key, args…)` | Command reply: a prefixed coloured line for a player, plain tagless text for the console. |
| `bool CheckArgs(CommandInfo, minArgs, usage, usageKey)` | Manual arg-count check that replies with the Nexus prefix instead of CSSharp's default usage line. |
| `bool IsWarmup()` | True during warmup. |
| `bool IsHalftime()` | True during the halftime intermission. |
| `int ConnectedPlayerCount()` | Connected non-HLTV players, bots included. |
| `bool HasAnyFlag(controller, IEnumerable<string> flags)` | True when the player holds **any** of the flags. Use this for config lists of admin flags — see the note below. |
| `CCSGameRules? GameRules` | The live game rules, cached for the map. `null` means "unknown / not now" (the entity system is not up). |
| `CCSGameRulesProxy? GameRulesProxy` | The `cs_gamerules` entity behind those rules. Needed only to **network** a change — see [Game rules](#game-rules). |

`HasAnyFlag` exists because a list of flags in a config always means "immune if admin **or** vip".
Do not reach for `AdminManager.PlayerHasPermissions(player, params flags)`: that overload requires
**every** listed flag, which silently turns a two-entry list into an unreachable condition. An empty
list matches nobody.

### Why `OnCoreAttached`, not `Load`

On a fresh install the core is loaded but its database is not configured yet. The base waits for the
database, then calls `OnCoreAttached` (immediately if it was already up) — so your migrations and
queries never run against a dead connection. Until then the module stays idle exactly as if the core
were missing, and `CoreMissing` is `true`. No restart is needed when the database later comes up.

### Load order and core reloads

Load order does not matter. If the core is not there yet, your module waits and attaches by itself
the moment the core loads. Reloading the core on a live server is handled the same way: every module
gets `OnCoreDetached`, then `OnCoreAttached` again against the new instance, without being reloaded
by hand.

So **`OnCoreAttached` can run more than once** in one plugin lifetime, always paired with an
`OnCoreDetached` before it. Undo everything in `OnCoreDetached` — a subscription or a registration
left behind will be made twice. Anything created in `OnCoreAttached` must be rebuilt there, not
cached from an earlier attach: the `CoreApi` handed to you the second time is a different object,
and the old one is dead.

---

## INexusCoreApi

Obtain it via the `nexus:core` capability — but if you inherit `NexusPluginBase` it is handed to you
as `CoreApi`, already version-checked:

```csharp
var core = new PluginCapability<INexusCoreApi>(NexusCapabilities.Core).Get()!;
```

### Identity & readiness

| Member | Description |
|---|---|
| `string ConnectionString` | MySQL connection string. Modules open their own connections for out-of-band work; the load/save path is handed an open connection. |
| `int CurrentSeasonId` | Id of the active season. |
| `int ApiVersion` | Core API version, checked against `NexusCapabilities.ApiVersion` at load. |
| `string ChatPrefix` | Global chat prefix (with `{color}` tags). |
| `INexusWorldTextProvider WorldText` | The shared world text renderer — see [World text](#world-text). Game thread only. |
| `bool DatabaseReady` | True once the DB is up and migrations/season are loaded. `NexusPluginBase` gates `OnCoreAttached` on this, so most modules never read it. |
| `IDisposable WhenDatabaseReady(Action onReady)` | Run `onReady` on the main thread as soon as the DB is ready (immediately if it already is). Fires at most once; dispose to cancel a pending wait. |

### Modules & players

| Member | Description |
|---|---|
| `INexusModuleContext RegisterModule(INexusModule module)` | Register a data module. The core begins orchestrating its load/save; already-online players are loaded immediately. Keep the returned context and call `Unregister()` on detach. |
| `INexusPlayer? GetPlayer(CCSPlayerController? controller)` | Player by controller (`null` for bots/invalid). |
| `INexusPlayer? GetPlayer(ulong steamId)` | Player by SteamID64. |
| `IReadOnlyCollection<INexusPlayer> Players` | All online players (including not-yet-loaded). |

### Events (see [Events](#events))

| Member | Description |
|---|---|
| `event Action<INexusPlayer> PlayerLoaded` | A player finished loading (all modules). Main thread. |
| `event Action<INexusPlayer> PlayerUnloaded` | A player is unloading, before the final save. Main thread. |
| `event Action<bool> CoreUnloading` | The core is unloading (arg = hot-reload). Detach. |
| `event Action<int> SeasonChanged` | Season changed (arg = new season id). Main thread. |
| `void PublishEvent(NexusEvent e)` | Publish to the bus. Main thread. |
| `IDisposable SubscribeEvent<T>(string ownerId, Action<T> handler)` | Subscribe to events of type `T` (subscribe to `NexusEvent` for all). Dispose to unsubscribe; also removed automatically when the owner's module unregisters. |

### Placeholders

| Member | Description |
|---|---|
| `void RegisterPlayerPlaceholder(moduleId, key, Func<CCSPlayerController,string>)` | Register a per-player `{key}`. |
| `void RegisterServerPlaceholder(moduleId, key, Func<string>)` | Register a server-wide `{key}`. |
| `string ReplacePlaceholders(CCSPlayerController?, input)` | Resolve all known placeholders in a string. |

### Persistence

| Member | Description |
|---|---|
| `void FlushDirty()` | Fire-and-forget save of all dirty data. |
| `Task FlushDirtyAsync()` | Save all dirty data and await it (runs on background threads). |

### Migrations, settings, menus, config

| Member | Description |
|---|---|
| `void RunMigrations(moduleId, IReadOnlyList<NexusMigration>)` | Apply the module's new migrations. Call in `OnCoreAttached` before `RegisterModule`. |
| `void RegisterPlayerSetting(NexusPlayerSetting)` | Add a boolean toggle to `!settings`. |
| `void UnregisterPlayerSettings(string ownerId)` | Remove all settings for an owner. |
| `void OpenMenu(player, title, IReadOnlyList<NexusMenuOption>)` | Open a menu (rendered per `MenuMode`). |
| `void CloseMenu(player)` | Close the player's active menu. |
| `IDisposable RegisterMenuEntry(NexusMenuEntry)` | Add an entry to the shared `!menu`. |
| `void UnregisterMenuEntries(string ownerId)` | Remove all `!menu` entries for an owner. |
| `IDisposable WatchConfigFile(path, Action onChanged)` | Low-level config watch. Prefer `NexusPluginBase.WatchConfig`. |

> Settings, menu entries, placeholders and event subscriptions registered under a module's
> `ModuleId` are removed automatically when that module's context is unregistered — so
> `context.Unregister()` in `OnCoreDetached` sweeps them for you.

---

## INexusModule

The load/save contract. Implement it and pass yourself to `RegisterModule`.

| Member | Thread | Description |
|---|---|---|
| `string ModuleId` | — | Unique id, `[a-z0-9_-]`. Used by `MarkDirty`, `RunMigrations`, `nexus_schema_version`. |
| `Task LoadPlayerAsync(INexusPlayer, DbConnection)` | background | Load the player's rows into your cache. Connection is open. **Do not touch game entities.** |
| `Task SavePlayerAsync(INexusPlayer, DbConnection, DbTransaction)` | background | Save the player, inside a transaction shared with the other modules and the core. |
| `void OnPlayerUnloaded(INexusPlayer)` | main | Player left — evict it from your caches. |
| `void OnSaveFinished(INexusPlayer, bool committed)` | background | *(optional, default no-op)* The verdict on the save. |

### `OnSaveFinished` and additive data

The transaction is shared: returning from `SavePlayerAsync` without throwing does **not** mean the
rows landed — the core's own writes and the commit still follow, and any failure rolls your rows
back too. A module that **writes absolute values** (like the example's visit count) has nothing to
do here: a rolled-back save just re-runs `SavePlayerAsync` with the same value.

A module that **drains in-memory deltas while saving** (e.g. "+3 kills since last flush", removed
from the cache as they're written) must hold them until this call: put them back when `committed`
is `false` so the retry writes them again. `committed` is also reported `true` when the commit's own
outcome is unknown (the connection died mid-commit) — re-sending additive rows could double-count,
so the core picks the recoverable direction. See the XML docs on `INexusModule` for the full
reasoning.

---

## INexusPlayer

An online player, from connect to disconnect. Access on the **main thread** unless noted.

The session is registered as soon as the client is in the server, from the SteamID the client
claims, so module data is there without waiting seconds for Steam's validation on a fast
reconnect. Until Steam confirms that SteamID nothing is written for the player: `SavePlayerAsync`
is not called and changes stay dirty in memory, then go out with the first save after
validation. If Steam validates a different SteamID on that slot, the early session is unloaded
(`OnPlayerUnloaded` runs as usual) and dropped without a save. A reconnect loads only after the
previous session's final save has finished, so `LoadPlayerAsync` never reads stale rows.

| Member | Description |
|---|---|
| `ulong SteamId` | SteamID64. |
| `string Name` | Current name. |
| `int Slot` | Server slot. |
| `CCSPlayerController? Controller` | `null` once the player has left. |
| `bool IsLoaded` | True after every module has loaded the player. |
| `bool IsValid` | True while on the server with a valid controller. |
| `void MarkDirty(string moduleId)` | Flag the module's data as changed. Thread-safe. |
| `T? GetSetting<T>(string key)` | Read a preference from `nexus_settings`. |
| `void SetSetting<T>(string key, T value)` | Write a preference (persisted on flush). |
| `bool ChatBlocked { get; set; }` | Block text chat (enforced by the core at the chat seam). Runtime-only. |
| `bool VoiceBlocked { get; set; }` | Block voice (core re-asserts the mute flag). Runtime-only. |
| `void Print(string message)` | Print a chat line to the player. |
| `void PrintCenter(string html, float durationSeconds = 5f)` | Center-screen HTML, re-sent each tick until it expires. |

---

## Events

`abstract record NexusEvent` is the base of every bus event. Publish and subscribe on the **main
thread**. Subscribe to a concrete type to receive only it, or to `NexusEvent` to receive all.

| Event | Published by | Payload |
|---|---|---|
| `RankChangedEvent` | ranks module | `Player, OldRank, NewRank, NewTierIndex, Points, Promoted` |
| `KillStreakEvent` | ranks module | `Player, Streak` (streaks of 2+) |
| `MilestoneEvent` | any module | `Player, ModuleId, Kind, Value` (e.g. `Kind="kills", Value=500`) |
| `PlayerPunishedEvent` | admin module | `Player?, SteamId?, PlayerName, PunishmentType, DurationMinutes, Reason, AdminName` |
| `PunishmentLiftedEvent` | admin module | `SteamId?, PlayerName, PunishmentType, AdminName, Expired` |
| `VipGrantedEvent` | vip module | `Player?, SteamId, PlayerName, Group, DurationMinutes, AdminName` |
| `VipRemovedEvent` | vip module | `Player?, SteamId, PlayerName, Group, AdminName, Expired` |

These event *types* ship in the API so a module can react to them even when the publishing module
isn't installed (it just never fires). Define your own by deriving from `NexusEvent`.

```csharp
public sealed record BombDefusedEvent(INexusPlayer Player) : NexusEvent;

// publish
CoreApi.PublishEvent(new BombDefusedEvent(player));

// subscribe (auto-removed when your module unregisters)
CoreApi.SubscribeEvent<BombDefusedEvent>(ModuleId, e => { /* ... */ });
```

---

## Menus & settings

```csharp
// One selectable row.
record NexusMenuOption(string Text, Action<CCSPlayerController> OnSelect, bool Disabled = false);

// An entry of the shared !menu. Permission null = everyone; lower Order sorts first;
// Visible is an extra per-viewer gate (e.g. VIPs only), null = no extra gate.
record NexusMenuEntry(string OwnerId, Func<CCSPlayerController,string> Title,
                      Action<CCSPlayerController> OnOpen, string? Permission = null,
                      int Order = 0, Func<CCSPlayerController,bool>? Visible = null);

// A boolean preference in !settings. Key is the nexus_settings key; DisplayName resolves
// per player (localize it); OnChanged fires after the new value is stored.
record NexusPlayerSetting(string OwnerId, string Key, bool DefaultValue,
                          Func<CCSPlayerController,string> DisplayName,
                          Action<INexusPlayer,bool>? OnChanged = null);
```

Menu option text is plain (no `{color}` tags — center HTML would show them literally).

---

## Migrations

```csharp
record NexusMigration(int Version, string Name, string Sql);  // Sql may hold several ';'-separated statements
```

See [Database Schema](Database-Schema.md#migration-tracking) for how versions are tracked and why
you never edit a shipped migration.

---

## Colour tags

`{tag}` tokens are replaced with CS2 chat control characters by `NexusChat.Colorize`, which is
applied wherever the core or a module formats text (`Msg`, chat decoration, placeholders, clan tags,
join/leave). A tag is any public field name of CounterStrikeSharp's `ChatColors`, case-insensitive.
Common ones: `{default}`, `{white}`, `{grey}`, `{red}`, `{lightred}`, `{darkred}`, `{green}`,
`{lime}`, `{olive}`, `{yellow}`, `{gold}`, `{orange}`, `{blue}`, `{lightblue}`, `{darkblue}`,
`{purple}`, `{magenta}`. `NexusChat` also exposes:

- `Colorize(string)` — resolve tags to control characters.
- `Color(string name)` — a single colour character by name.
- `ChatLine(string)` — colorize and prefix a leading space (the client ignores a colour code that
  is the first character of a line).
- `StripColorTags(string)` — drop tags instead of resolving them (for console and center-HTML).

---

## Game rules

`static class NexusGameRules`

`CCSGameRules` is **not an entity**. It hangs off the `CCSGameRulesProxy` entity, and only that proxy
is networked — so writing a field updates the server-side value while every client keeps the last
snapshot. The change has to be announced separately.

| Member | Description |
|---|---|
| `CCSGameRulesProxy? FindProxy()` | The `cs_gamerules` entity, or `null` while the entity system is not up. `NexusPluginBase.GameRulesProxy` caches this for you per map. |
| `void MarkChanged(CCSGameRulesProxy proxy)` | Push game-rules state to the clients. Call after writing any `CCSGameRules` field the clients must see. |

```csharp
if (GameRulesProxy is { } proxy && proxy.GameRules is { } rules)
{
    rules.GameRestart = true;
    NexusGameRules.MarkChanged(proxy);
}
```

> **Do not hand-roll this.** The obvious-looking alternative is
> `NativeAPI.SchemaNetworkStateChanged(rules.Handle + 8, offset, …)`, which you will find in older
> plugins. That call wants the `CNetworkVarChainer` inside `CCSGameRules` (schema field
> `__m_pChainEntity`); `+ 8` is `m_szQuestName`, a plain `char[128]`. The engine then dereferences
> whatever that string happens to contain as a chainer, and the server crashes at random.
> `MarkChanged` invalidates the proxy instead — which is what the game does for nested rules itself,
> hardcodes no offset, and costs one extra field in the snapshot.

Announce a change **only when the value actually changed**. Invalidating the proxy every tick
re-sends the whole game-rules block, and clients redraw their center panel on each one — that alone
is a visible flicker.

---

## World text

`INexusWorldTextProvider CoreApi.WorldText` → `INexusWorldTextApi ForPlugin(IPlugin owner)`

A `point_worldtext` renderer owned by the core, so every plugin shares one implementation and
texts are cleaned up properly when a module reloads. Each plugin gets its own **scope**: ids are
unknown to every other scope, and `RemoveAll` removes only that plugin's texts. Scopes are keyed by
`ModuleName`, so the same plugin gets the same scope back after a hot reload. Everything runs on the
**game thread**; ids expire at map end or when the core unloads.

| Member | Description |
|---|---|
| `int AddWorldText(placement, TextLine or List<TextLine>, Vector, QAngle)` | Spawn a text at a world position and angle. Multi-line texts stack top to bottom in list order. Arguments are copied at the call. |
| `int AddWorldTextAtPlayer(player, placement, TextLine or List<TextLine>)` | Spawn a text at the player — at their feet for `Floor`, at their position for `Wall` — 15 units out in the direction they face. |
| `void UpdateWorldText(int id, TextLine? or List<TextLine>?)` | Re-apply text and styling. A `TextLine` is read only when passed in, so mutating one afterwards does nothing until this is called. |
| `void TeleportWorldText(int id, Vector, QAngle)` | Move an existing text. |
| `List<CPointWorldText>? GetWorldTextLineEntities(int id)` | The entities behind a text, one per line. |
| `void RemoveWorldText(int id)` / `void RemoveAll()` | Remove one text, or every text of this scope. |

`TextPlacement` is `Wall` (upright) or `Floor` (flat). `TextLine` carries the text and its style —
color, font, size, scale, justification, reorientation and an optional background panel. Numeric
fields are **clamped** to their documented ranges rather than rejected, and text longer than 512
UTF-8 bytes is truncated on a character boundary. The XML docs on `TextLine.FontName` list the
faces CS2 ships; `Arial` and friends come from the client's OS and are not guaranteed.

```csharp
var texts = CoreApi.WorldText.ForPlugin(this);
var id = texts.AddWorldText(TextPlacement.Wall,
    new TextLine { Text = "Welcome", Color = Color.Gold, FontSize = 48 },
    new Vector(0, 0, 128), new QAngle(0, 90, 0));
// ...
texts.RemoveAll(); // in OnCoreDetached
```


## Panorama HUD

`sealed class NexusPanorama : IDisposable` → `PanoramaPanel Spawn(layoutPath, rootPanelId = "PanoramaRoot", revealClass = "open")`

Drives a Panorama `custom_hud_layout` — a real UI on the client instead of center-HTML strings
re-sent every tick. Writing into the layout goes through CounterStrikeSharp's own
`CCSCustomHudLayout` API, so there are no signatures or gamedata to update after a CS2 patch.

The layout itself is **not** sent by the server: it lives in a Workshop addon the server delivers
(for example through MultiAddonManager), and the path names its compiled resource —
`panorama/layout/custom_game/<name>.vxml_c`, note the `_c`. Author it invisible and reveal it with a
class, because the entity shows its layout to every player the moment it spawns.

| `PanoramaPanel` member | Description |
|---|---|
| `bool SetVariable(string name, string value)` | Write a dialog variable on the root panel (children inherit it). Unchanged values are skipped. |
| `bool SetClass(string panelId, string className, bool enabled)` | Toggle a class on one panel of the layout. |
| `void Show()` / `void Hide()` | Toggle the reveal class on the root; the stylesheet's transition does the fade. |
| `bool IsVisible` | Whether `Show` is in effect. |
| `event Action? Restored` | A round restart replaced the entity and everything set through the panel was painted onto the new one. Handle it only for what a repaint cannot reproduce, such as a running animation. |

State is **server-wide**: every viewer sees the same card, and a player who joins later gets it in
the entity's first snapshot. The entity is spawned on the first write (safe before a map is up),
shared by every panel on the same layout, and re-spawned and repainted after a world reset.

```csharp
_panorama = new NexusPanorama(this);           // one per plugin
_panel = _panorama.Spawn("panorama/layout/custom_game/my_hud.vxml_c");
_panel.SetVariable("hud_timer", "1:23");
_panel.Show();
// ...
_panorama.Dispose();                           // on unload
```

---

## Threading

| Runs on the **main (game) thread** | Runs on a **background thread** |
|---|---|
| `OnCoreAttached` / `OnCoreDetached`, all `On…` hooks | `LoadPlayerAsync` |
| Every event (`PlayerLoaded`, bus events, `SeasonChanged`) | `SavePlayerAsync` |
| Commands, menus, placeholders | `OnSaveFinished` |
| `OnPlayerUnloaded` | `FlushDirtyAsync` continuation |
| Anything touching game entities | |

Rule of thumb: **only `Load`/`Save`/`OnSaveFinished` touch the database, and they must never touch
game entities.** Everything else runs on the main thread and must never block on the database. To
run DB work off a hook, `Task.Run` with your own connection from `ConnectionString`, and marshal
results back with `Server.NextWorldUpdate`.
