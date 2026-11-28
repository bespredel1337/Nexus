# Nexus Wiki

Nexus is a modular **core** for [CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp).
It gives player-data plugins ("modules") a shared database, save loop, seasons, player object,
placeholders, an event bus and shared menus — so each module only writes its own logic.

## How the pieces fit

```
            ┌──────────────────────────────────────────┐
            │                Nexus.API                 │   shared assembly, loaded once
            │  INexusCoreApi · INexusPlayer            │   (shared/Nexus.API)
            │  INexusModule · NexusPluginBase · events │
            └──────────────────────────────────────────┘
                       ▲                     ▲
        implements &   │                     │  compiles against
        publishes      │                     │
            ┌──────────┴───────────┐   ┌─────┴───────────────────┐
            │      Nexus.Core      │   │   your module(s)        │
            │  DB · seasons · save │   │  (Nexus.Example, …)     │
            │  loop · placeholders │   │  INexusModule           │
            │  event bus · menus   │◄──┤  grabs the core via a   │
            └──────────────────────┘   │  capability at load     │
                                       └─────────────────────────┘
```

- **`Nexus.API`** — the contract. A single assembly the host loads once into `shared/`, so the
  core and every module share the same interface types. Its `ApiVersion` (currently **8**) is
  checked at load: a module built against a different version stays idle instead of crashing.
- **`Nexus.Core`** — the engine. Owns the MySQL connection, runs migrations, tracks seasons,
  batches saves, resolves placeholders, dispatches events and renders the shared menus. It exposes
  everything through `INexusCoreApi`, published as the `nexus:core` capability.
- **Modules** — normal CounterStrikeSharp plugins that inherit `NexusPluginBase`, grab the core
  capability and register themselves. They never touch the connection lifecycle; they just say how
  to load and save a player, and the core orchestrates the rest.

## The player lifecycle

1. A player connects → the core creates an `INexusPlayer` from the SteamID the client claims and
   calls every module's `LoadPlayerAsync` on a background thread with an open connection. Nothing is
   saved for the session until Steam validates that SteamID; a session Steam rejects is dropped
   without a write.
2. Once all modules have loaded → `IsLoaded` becomes true and the `PlayerLoaded` event fires on
   the main thread.
3. During play a module mutates its own cache and calls `player.MarkDirty(ModuleId)`.
4. On the save interval / round end / disconnect the core opens one transaction and calls
   `SavePlayerAsync` for every module with dirty data, then commits.
5. On disconnect the player is saved a final time, `PlayerUnloaded` fires, and each module's
   `OnPlayerUnloaded` evicts it from cache.

## Where to go next

- **[Installation](Installation.md)** — build, deploy and first launch.
- **[Configuration](Configuration.md)** — every core config field.
- **[Commands](Commands.md)** — core commands and permissions.
- **[Database Schema](Database-Schema.md)** — core tables and migrations.
- **[API Reference](API-Reference.md)** — the full public surface.
- **[Writing a Module](Writing-a-Module.md)** — build one from scratch.
