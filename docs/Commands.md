# Commands

Commands prefixed `css_` also work in chat with `!` (e.g. `!menu`). Permissions use the
CounterStrikeSharp admin flag system (`addons/counterstrikesharp/configs/admins.json`).

## Player

| Chat | Console | Description |
|---|---|---|
| `!menu` | `css_menu` | The shared root menu. Modules add their entries here; a fresh core-only install shows just **Settings**. |
| `!settings` | `css_settings` | Per-player preference toggles (persisted in `nexus_settings`). Core-only, this is empty until a module registers a setting. |

## Admin

All require the `@css/root` flag.

| Console | Description |
|---|---|
| `css_nexus_status` | Core diagnostics: version, uptime, current season, registered modules, dirty count, event-bus subscriptions, save success/failure counters, last error, and an async DB ping (replied separately in chat). |
| `css_nexus_season_rotate` | End the current season and start a new one. Forces a blocking save of the old season first, then seeds the new one. Old seasons remain as an archive. |

## Example module

Present only when you build with `-Examples`:

| Chat | Console | Description |
|---|---|---|
| `!visits` | `css_visits` | Show how many times you have connected this season. |

## Notes

- `css_nexus_status` runs the DB ping asynchronously, so its result arrives as a second chat line a
  moment after the summary — that is expected.
- Menus render according to [`MenuMode`](Configuration.md#menumode); in `center` mode you pick
  options with `!1`–`!9`.
