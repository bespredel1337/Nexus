# Installation

## Prerequisites

- A CS2 server with **[Metamod:Source](https://www.sourcemm.net/)** and
  **[CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp)** build **260 or newer**.
- A reachable **MySQL 8+ / MariaDB 10.4+** database and an account that may create tables in it.
- **[.NET 10 SDK](https://dotnet.microsoft.com/download)** on the machine you build on (not needed
  on the game server).

## 1. Build

From the repository root:

```powershell
.\build.ps1              # core only
.\build.ps1 -Examples    # core + the example module
```

This publishes a ready-to-upload layout under `build\`:

```
build\addons\counterstrikesharp\
  shared\Nexus.API\        Nexus.API.dll        (shared assembly, loaded once)
  plugins\Nexus.Core\      Nexus.Core.dll + Dapper/MySqlConnector/MaxMind + GeoLite2-Country.mmdb
  plugins\Nexus.Example\   (only with -Examples)
```

> The build removes `Nexus.API.dll` and `CounterStrikeSharp.API.dll` from each plugin folder on
> purpose: the host loads those from `shared\`, and a second copy next to a plugin would load them
> twice.

## 2. Upload

Copy `build\addons` over `game\csgo\addons` on the server (merge, don't delete existing files).

## 3. Enable competitive scoreboard writes

Open `addons\counterstrikesharp\configs\core.json` and set:

```json
"FollowCS2ServerGuidelines": false
```

Modules that write competitive scoreboard fields (e.g. a ranks module) require this. The core
itself runs without it, but set it now so you don't chase the problem later.

## 4. First launch and database

1. Start the server once. On first load the core writes its config to
   `addons\counterstrikesharp\configs\plugins\Nexus.Core\Nexus.Core.json`.
2. Stop the server, open that file and fill in the `Database` section:

   ```jsonc
   "Database": {
     "Host": "localhost",
     "Port": 3306,
     "Username": "nexus",
     "Password": "your-password",
     "Database": "nexus",
     "SslMode": "Preferred"
   }
   ```
3. Start again. The core connects and runs its migrations automatically (tracked in
   `nexus_schema_version`); each module runs its own on first load.

> **Database not configured yet?** The core still finishes loading and simply keeps retrying the
> connection in the background — no crash. Modules wait for the database before starting and begin
> the moment it comes up, no restart needed. Verify state any time with `css_nexus_status`.

## 5. Verify

In the server console or in-game as an admin:

```
css_nexus_status
```

You should see the core version, uptime, current season, registered modules and a DB ping.

## Updating

.NET reads plugin code from the DLL lazily, so **overwriting a DLL under a running plugin** causes
`BadImageFormatException: The metadata is corrupt` on unload — with a risk of losing unsaved data.
Update safely:

1. **Restart (recommended):** stop the server → replace files → start.
2. **Hot update without changing `shared\Nexus.API.dll`:** `css_plugins unload` the plugin you are
   replacing → replace its DLL → load it again. Modules re-attach to the core on their own, so
   reloading the core does not mean reloading every module after it.
3. **If `shared\Nexus.API.dll` changed:** full restart only. The host loads shared assemblies once
   and cannot reload them. A plugin built against a newer `Nexus.API` than the one on the server
   will load and then fail to attach — it logs that it stays idle and names this as the likely
   cause.

## Optional: GeoIP database

`{country_short}` / `{country_long}` placeholders use MaxMind's GeoLite2-Country database. A copy
is bundled next to `Nexus.Core.dll`. To refresh it, download a current `GeoLite2-Country.mmdb` from
[MaxMind](https://dev.maxmind.com/geoip/geolite2-free-geolocation-data) (free account) and replace
the file. Without it, country placeholders resolve to `Unknown` and nothing else is affected.
