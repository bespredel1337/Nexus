# Configuration

The core's config lives at
`addons\counterstrikesharp\configs\plugins\Nexus.Core\Nexus.Core.json`. It is created on first
launch with the defaults below. With `AutoReload` on (the default), saving the file re-applies most
settings without a restart — the exceptions are called out below and logged when they change.

Colour tags like `{gold}`, `{green}`, `{default}` are resolved everywhere text is formatted; see
the [full colour list](API-Reference.md#colour-tags).

## Full default file

```jsonc
{
  "Database": {
    "Host": "localhost",
    "Port": 3306,
    "Username": "root",
    "Password": "",
    "Database": "nexus",
    "SslMode": "Preferred"
  },
  "Saving": {
    "IntervalSeconds": 120,
    "SaveOnRoundEnd": true
  },
  "ChatPrefix": "{gold}[Nexus]{default}",
  "ClanTag": {
    "Enabled": true,
    "Format": "{rank}",
    "ReapplySeconds": 3.0
  },
  "Chat": {
    "ModifyMessages": true,
    "TagFormat": "",
    "JoinMessage": "{gold}{name} {green}has joined the server from {gold}{country_long}{green}!",
    "LeaveMessage": "{gold}{name} {lightred}has left the server."
  },
  "Seasons": {
    "LengthDays": 0,
    "NameFormat": "Season {0}"
  },
  "Announcements": {
    "RankUps": true,
    "KillStreaks": true,
    "KillStreakThresholds": [5, 10, 15, 20, 25, 30],
    "Milestones": true
  },
  "MenuMode": "center",
  "PurgeInactiveAfterDays": 0,
  "AutoReload": true
}
```

## Database

Connection to your MySQL / MariaDB server. Modules create and own their own tables; the core only
needs an account that can `CREATE TABLE` and read/write in this database.

| Field | Default | Notes |
|---|---|---|
| `Host` | `localhost` | Server host or IP. |
| `Port` | `3306` | |
| `Username` / `Password` | `root` / *(empty)* | |
| `Database` | `nexus` | Must already exist; the core creates tables, not the schema. |
| `SslMode` | `Preferred` | One of `None`, `Preferred`, `Required`, `VerifyCA`, `VerifyFull`. |

> **Restart required.** The connection is built once at load. Changing this section is logged and
> ignored until the next restart.

## Saving

How often dirty player data is flushed to the database.

| Field | Default | Notes |
|---|---|---|
| `IntervalSeconds` | `120` | Periodic flush of dirty data. `0` = only on round end / disconnect. |
| `SaveOnRoundEnd` | `true` | Also flush at the end of every round. |

A player is always saved a final time on disconnect regardless of these settings. The interval
timer is rebuilt live on reload.

## ChatPrefix

Global prefix prepended to every Nexus chat message, colour tags included. Default
`{gold}[Nexus]{default}`. Because a Nexus chat line starts with a leading space, the first visible
colour is whatever the prefix ends with — end the prefix in the colour you want the message body to
be. Read per use, so changes apply immediately.

## ClanTag

The scoreboard clan tag the core keeps applied to players.

| Field | Default | Notes |
|---|---|---|
| `Enabled` | `true` | Turn the clan tag on/off. Toggling registers/removes the related setting. |
| `Format` | `{rank}` | Any placeholders, e.g. `"{rank} | {kd}"`. Empty = blank tag. |
| `ReapplySeconds` | `3.0` | How often it is re-applied (the engine periodically resets it). |

The reapply timer is rebuilt live on reload.

## Chat

Chat decoration and connect/disconnect broadcasts.

| Field | Default | Notes |
|---|---|---|
| `ModifyMessages` | `true` | Rewrite player chat with `[ALL]`/`[CT]`/`[T]`/`[SPEC]`/`[DEAD]` tags and team-coloured names. |
| `TagFormat` | `""` | Tag inserted before the player name, placeholders supported (e.g. `"{rank_color}[{rank}] "`). Empty = none. |
| `JoinMessage` | *(see file)* | Broadcast on connect. Placeholders supported. Empty = disabled. |
| `LeaveMessage` | *(see file)* | Broadcast on disconnect. Empty = disabled. |

Join/leave use `{name}` and — if the GeoIP database is present — `{country_short}` /
`{country_long}`. Read per use.

## Seasons

Competitive seasons. The current season is the `nexus_seasons` row with `ended_at IS NULL`; ranks
and stats modules key their data by season id.

| Field | Default | Notes |
|---|---|---|
| `LengthDays` | `0` | Auto-rotate after this many days. `0` = endless / rotate manually. |
| `NameFormat` | `Season {0}` | Name for a new season; `{0}` is the sequence number. |

Rotate manually any time with `css_nexus_season_rotate`. Old seasons stay in the database as an
archive.

## Announcements

Server-wide chat announcements driven by the [event bus](API-Reference.md#events). These fire only
when a module publishes the matching event (e.g. a ranks module), so they are inert on a core-only
install.

| Field | Default | Notes |
|---|---|---|
| `RankUps` | `true` | Announce rank promotions. |
| `KillStreaks` | `true` | Announce killstreaks that reach a threshold. |
| `KillStreakThresholds` | `[5,10,15,20,25,30]` | Streak counts that trigger an announcement. |
| `Milestones` | `true` | Announce cumulative milestones (kills, playtime, …) published by modules. |

Read per use.

## MenuMode

How every Nexus menu (`!menu`, `!settings`, and any module menu) is rendered: `"center"` (center-of-
screen HTML, selection with `!1`–`!9`) or `"chat"`. Read per use.

## PurgeInactiveAfterDays

Delete players whose `last_seen` is older than this many days, cascading to their module data. `0`
disables purging. This is a one-shot operation at load.

> **Restart required.** Changing this value is logged and ignored until the next restart.

## AutoReload

Watch the whole `configs/plugins` tree and hand each Nexus plugin its own reload when its file
changes — no restart. Values read per use apply at once; anything cached (a timer interval, a
service) is rebuilt by the plugin, and anything that truly needs a restart says so in the log. Turn
off only if your filesystem has no usable change notifications (some network mounts).
