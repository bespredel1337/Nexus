<div align="center">

# Nexus

**A modular core for CounterStrikeSharp — the foundation for ranks, stats and player-data plugins on CS2.**

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![CounterStrikeSharp](https://img.shields.io/badge/CounterStrikeSharp-1.0.380-orange.svg)](https://github.com/roflmuffin/CounterStrikeSharp)
[![API v8](https://img.shields.io/badge/Nexus%20API-v8-success.svg)](docs/API-Reference.md)

</div>

---

Nexus is a small, opinionated **core** that other plugins ("modules") plug into. Instead of
every plugin opening its own database, inventing its own save loop and racing on disconnect,
the core does that once — and does it carefully:

- **One database, one save loop.** Modules describe how to load and save a player; the core
  batches every module's changes into a single transaction on an interval, at round end and on
  disconnect. Saves retry on transient MySQL errors and never silently drop data.
- **Normalized schema, seasons built in.** Player identity, settings and seasons live in the
  core; each module owns its own tables with versioned migrations tracked in `nexus_schema_version`.
- **Shared player object.** `INexusPlayer` — settings persisted as JSON, chat/voice blocking,
  chat and center-screen printing — reused by every module.
- **Chat & clan-tag placeholders.** Register a `{key}`; it resolves per player anywhere the core
  formats text (chat decoration, join/leave broadcasts, clan tags).
- **Event bus.** Modules publish and subscribe to typed events (`RankChangedEvent`,
  `PlayerPunishedEvent`, …) without referencing each other.
- **Shared UI.** One `!menu` root and one `!settings` menu that any module can add entries to,
  rendered as center-HTML or chat.
- **World text and Panorama HUDs.** A shared, owner-scoped `point_worldtext` renderer and a
  `custom_hud_layout` panel layer on CounterStrikeSharp's own API — no signatures to re-derive
  after a CS2 update.
- **Hot config reload.** The core watches the whole config tree and hands each plugin its own
  reload — no restart, and it says in the log when something genuinely needs one.

> **Scope of this release.** This repository ships the **core (`Nexus.Core`) and the shared API
> (`Nexus.API`)** plus a fully-worked [example module](examples/Nexus.Example). The ranks, stats,
> admin and VIP modules are not part of this release yet. The API is versioned (`ApiVersion = 8`)
> so modules built against it stay compatible.

## Requirements

- A CS2 server with [Metamod:Source](https://www.sourcemm.net/) and
  [CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp) (build **260+**).
- A **MySQL / MariaDB** database.
- [.NET 10 SDK](https://dotnet.microsoft.com/download) to build from source.

## Quick start

```powershell
# 1. Build (adds the example module with -Examples)
.\build.ps1

# 2. Upload build\addons over game\csgo\addons on your server.

# 3. In addons\counterstrikesharp\configs\core.json set:
#      "FollowCS2ServerGuidelines": false
#    (required so plugins may write competitive scoreboard fields).

# 4. Start once — the core writes its config, then fill in the Database section of
#    configs\plugins\Nexus.Core\Nexus.Core.json and restart. Migrations run automatically.
```

Full steps and troubleshooting: **[docs/Installation.md](docs/Installation.md)**.

## Configuration at a glance

```jsonc
{
  "Database":   { "Host": "localhost", "Port": 3306, "Username": "nexus",
                  "Password": "", "Database": "nexus", "SslMode": "Preferred" },
  "Saving":     { "IntervalSeconds": 120, "SaveOnRoundEnd": true },
  "ChatPrefix": "{gold}[Nexus]{default}",
  "MenuMode":   "center",           // or "chat"
  "AutoReload": true
}
```

Every field, with defaults and reload behaviour: **[docs/Configuration.md](docs/Configuration.md)**.

## Commands

| Command | Permission | What it does |
|---|---|---|
| `!menu` | — | Shared root menu (modules add entries) |
| `!settings` | — | Per-player preference toggles |
| `css_nexus_status` | `@css/root` | Core diagnostics: uptime, season, saves, DB ping |
| `css_nexus_season_rotate` | `@css/root` | End the current season and start a new one |

## Building your own module

A module is a normal CounterStrikeSharp plugin that inherits `NexusPluginBase`. The
[**`Nexus.Example`**](examples/Nexus.Example) project is a complete, heavily-commented module you
can copy: it counts each player's visits, persists them, greets on join, adds a `!settings` toggle,
a `{example_visits}` placeholder and a `!menu` entry.

```csharp
public sealed class MyPlugin : NexusPluginBase, INexusModule
{
    public string ModuleId => "mymodule";

    protected override void OnCoreAttached(bool hotReload)
    {
        CoreApi.RunMigrations(ModuleId, Migrations.All);
        CoreApi.RegisterModule(this);
    }

    public Task LoadPlayerAsync(INexusPlayer p, DbConnection c) { /* read your rows */ }
    public Task SavePlayerAsync(INexusPlayer p, DbConnection c, DbTransaction t) { /* write them */ }
    public void OnPlayerUnloaded(INexusPlayer p) { /* evict from cache */ }
}
```

Step-by-step guide: **[docs/Writing-a-Module.md](docs/Writing-a-Module.md)** ·
Full API: **[docs/API-Reference.md](docs/API-Reference.md)**.

## Documentation

| Page | |
|---|---|
| [Home](docs/Home.md) | Overview and how the pieces fit |
| [Installation](docs/Installation.md) | Build, deploy, first launch, updating |
| [Configuration](docs/Configuration.md) | Every core config field explained |
| [Commands](docs/Commands.md) | All core commands and permissions |
| [Database Schema](docs/Database-Schema.md) | Core tables and the migration system |
| [API Reference](docs/API-Reference.md) | `INexusCoreApi`, `INexusPlayer`, events, base class |
| [Writing a Module](docs/Writing-a-Module.md) | Build a module from scratch |

## GeoIP (optional)

Country placeholders (`{country_short}`, `{country_long}`) use MaxMind's GeoLite2-Country
database, bundled here for convenience. To keep your own copy up to date, download a fresh
`GeoLite2-Country.mmdb` from [MaxMind](https://dev.maxmind.com/geoip/geolite2-free-geolocation-data)
(free account) and place it next to `Nexus.Core.dll`. Without the file, country resolves to
`Unknown` and nothing else breaks.

## License

Nexus is free software, licensed under the **[GNU General Public License v3.0 or later](LICENSE)**.
It is an independent reimplementation, not a fork.

Copyright (C) 2026 besprede1 ([github.com/bespredel1337](https://github.com/bespredel1337)).
