# Database Schema

The core owns three tables. Everything else belongs to a module, which creates and versions its own
tables. All tables are `InnoDB` / `utf8mb4`.

## Core tables

### `nexus_players`

Player identity — one row per SteamID64 that has ever connected.

| Column | Type | Notes |
|---|---|---|
| `steam_id` | `BIGINT UNSIGNED` | Primary key (SteamID64). |
| `name` | `VARCHAR(128)` | Last known name. |
| `first_seen` | `DATETIME` | Defaults to the first connect. |
| `last_seen` | `DATETIME` | Updated each session; indexed (used by `PurgeInactiveAfterDays`). |

### `nexus_settings`

Per-player preferences, stored as one JSON document. This is what `INexusPlayer.GetSetting<T>` /
`SetSetting<T>` and every `!settings` toggle read and write.

| Column | Type | Notes |
|---|---|---|
| `steam_id` | `BIGINT UNSIGNED` | Primary key. |
| `data` | `JSON` | Arbitrary key/value settings. |

### `nexus_seasons`

Competitive seasons. The current season is the row where `ended_at IS NULL`.

| Column | Type | Notes |
|---|---|---|
| `id` | `INT AUTO_INCREMENT` | Primary key; this is `CurrentSeasonId`. |
| `name` | `VARCHAR(64)` | From `Seasons.NameFormat`. |
| `started_at` | `DATETIME` | Defaults to creation time. |
| `ended_at` | `DATETIME NULL` | `NULL` for the active season; set on rotation. Indexed. |

## Migration tracking

There is a fourth core-managed table, `nexus_schema_version`, that records which migrations have
run per module:

| Column | Notes |
|---|---|
| `module` | Module id (`core`, `example`, …). |
| `version` | Highest migration version applied for that module. |

When a module calls `CoreApi.RunMigrations(moduleId, migrations)`, the core compares each
migration's `Version` against this table and applies only the new ones, **each in its own
transaction**, in order. This means:

- **Never edit a migration that has shipped.** Servers that already ran version 3 will not re-run
  an edited version 3. Add a new, higher-numbered migration instead.
- **Migrations are cumulative and ordered.** Version 1 creates the table; later versions `ALTER`
  it.
- **`IF NOT EXISTS` is good manners** but the version gate is what actually prevents double-apply.

See [Writing a Module](Writing-a-Module.md#3-migrations) for a worked example.

## Foreign keys

Module tables that reference players (e.g. a punishments or VIP table addressing someone who may
never have connected) deliberately **do not** use a foreign key to `nexus_players`, so offline
grants are possible. Tables that only ever hold data for players the core has loaded may key on
`steam_id` freely. Either way, the core purges inactive players by `last_seen` when
`PurgeInactiveAfterDays > 0`, so design module tables to tolerate a player row disappearing.
