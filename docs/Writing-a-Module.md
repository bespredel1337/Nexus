# Writing a Module

This guide builds a Nexus module from scratch. It mirrors the
[`Nexus.Example`](../examples/Nexus.Example) project — open that alongside this page; it compiles and
runs, and every step below points at real code in it.

Our module counts **how many times each player has connected this season** and greets them with the
running total. Along the way it uses migrations, the load/save loop, an event handler, a placeholder,
a `!settings` toggle and a `!menu` entry — the full toolkit in ~150 lines.

## 0. Project setup

A module is a normal CounterStrikeSharp plugin that:

1. targets `net10.0`,
2. references `CounterStrikeSharp.API` with `ExcludeAssets=runtime` (the host provides it), and
3. references `Nexus.API` with `<Private>false</Private>` (the host provides it from `shared/`).

See [`Nexus.Example.csproj`](../examples/Nexus.Example/Nexus.Example.csproj). If you build inside
this repo, `Directory.Build.props` already sets the target framework and language options.

## 1. The plugin class

Inherit **`NexusPluginBase`**, not `BasePlugin`, and implement **`INexusModule`** so the core can
orchestrate your data:

```csharp
public sealed class ExamplePlugin : NexusPluginBase, IPluginConfig<ExampleConfig>, INexusModule
{
    public override string ModuleName    => "Nexus | Example";
    public override string ModuleVersion => "1.0.0";
    public override string ModuleAuthor  => "you";

    public string ModuleId => "example";   // [a-z0-9_-]; used for MarkDirty, migrations, schema table

    private readonly ConcurrentDictionary<ulong, int> _visits = new();
    private INexusModuleContext? _module;
}
```

`_visits` is your per-player cache. It is filled on a background thread (`LoadPlayerAsync`) and read
on the game thread, so it must be a concurrent collection.

> You never override `Load`/`Unload` — they are sealed on the base, which handles the core
> capability, the API-version check and clean detach. You override the `On…` hooks.

## 2. Start in `OnCoreAttached`

This is your real entry point: the core is present **and** its database is ready. Do all your wiring
here.

```csharp
protected override void OnCoreAttached(bool hotReload)
{
    CoreApi.RunMigrations(ModuleId, Migrations.All);   // 1. make sure the table exists
    _module = CoreApi.RegisterModule(this);            // 2. start the load/save loop
    CoreApi.PlayerLoaded += OnPlayerLoaded;            // 3. react to players loading
    // 4–8: placeholder, setting, menu entry, event subscription, WatchConfig — see the example
}
```

Order matters for the first two: **migrate, then register.** `RegisterModule` may immediately call
`LoadPlayerAsync` for players already online (module hot-reload), and that query needs the table to
exist.

## 3. Migrations

Your module owns its table. Describe it as a versioned migration list; the core applies only what's
new, each in its own transaction, and records it in `nexus_schema_version`.

```csharp
internal static class Migrations
{
    public static readonly IReadOnlyList<NexusMigration> All =
    [
        new(1, "create_example_visits", """
            CREATE TABLE IF NOT EXISTS nexus_example_visits (
                steam_id  BIGINT UNSIGNED NOT NULL,
                season_id INT             NOT NULL,
                visits    INT             NOT NULL DEFAULT 0,
                PRIMARY KEY (steam_id, season_id)
            );
            """),
    ];
}
```

To evolve the schema later, **add** `new(2, "…", "ALTER TABLE …")` — never edit version 1, because
servers that already ran it won't run it again. Keying on `season_id` alongside `steam_id` keeps
each season's counts separate, matching how the rest of the suite works.

## 4. Load and save (background thread)

The core hands you an open connection to load, and a connection + shared transaction to save. **Only
these methods touch the database; none of them may touch game entities.**

```csharp
public async Task LoadPlayerAsync(INexusPlayer player, DbConnection connection)
{
    await using var cmd = connection.CreateCommand();
    cmd.CommandText = "SELECT visits FROM nexus_example_visits WHERE steam_id=@sid AND season_id=@season";
    AddParam(cmd, "@sid", player.SteamId);
    AddParam(cmd, "@season", CoreApi.CurrentSeasonId);
    var scalar = await cmd.ExecuteScalarAsync();
    _visits[player.SteamId] = scalar is null or DBNull ? 0 : Convert.ToInt32(scalar);
}

public async Task SavePlayerAsync(INexusPlayer player, DbConnection connection, DbTransaction transaction)
{
    await using var cmd = connection.CreateCommand();
    cmd.Transaction = transaction;                 // enlist in the shared transaction
    cmd.CommandText = """
        INSERT INTO nexus_example_visits (steam_id, season_id, visits)
        VALUES (@sid, @season, @visits)
        ON DUPLICATE KEY UPDATE visits = VALUES(visits)
        """;
    AddParam(cmd, "@sid", player.SteamId);
    AddParam(cmd, "@season", CoreApi.CurrentSeasonId);
    AddParam(cmd, "@visits", _visits.GetValueOrDefault(player.SteamId));
    await cmd.ExecuteNonQueryAsync();
}

public void OnPlayerUnloaded(INexusPlayer player) => _visits.TryRemove(player.SteamId, out _);
```

We write an **absolute** value (the whole count), so we don't implement `OnSaveFinished`: if the
shared transaction rolls back, the core simply calls `SavePlayerAsync` again with the same number.
(A module that instead drains deltas as it writes them would need `OnSaveFinished` to put them back
on rollback — see the [API reference](API-Reference.md#onsavefinished-and-additive-data).)

The example uses plain ADO.NET to keep its dependencies to zero; real modules often add
[Dapper](https://github.com/DapperLib/Dapper) for terser queries.

## 5. React to a player loading

`SavePlayerAsync` persists whatever is in the cache; the game logic just mutates it and marks it
dirty. **You never write to the database from a game hook** — you flag the data and let the core
flush it.

```csharp
private void OnPlayerLoaded(INexusPlayer player)
{
    var visits = _visits.AddOrUpdate(player.SteamId, 1, (_, current) => current + 1);
    player.MarkDirty(ModuleId);      // core saves it on the next flush (interval / round end / disconnect)

    if (Config.GreetOnJoin
        && player.GetSetting<bool>("example_greet") != false   // player toggle, default on
        && player.Controller is { } controller)
    {
        player.Print(Msg(controller, "example.greet", visits));
    }
}
```

`Msg` produces a localized, prefixed, colour-resolved chat line from your `lang/*.json` — see the
example's [`lang/en.json`](../examples/Nexus.Example/lang/en.json).

## 6. Placeholder, setting, menu

These three make the module feel native to the suite. All are one call in `OnCoreAttached`:

```csharp
// {example_visits} usable in the core's chat / clan-tag formats
CoreApi.RegisterPlayerPlaceholder(ModuleId, "example_visits", c => VisitsOf(c).ToString());

// a toggle in !settings (stored in nexus_settings)
CoreApi.RegisterPlayerSetting(new NexusPlayerSetting(
    ModuleId, "example_greet", DefaultValue: true,
    DisplayName: c => Localizer.ForPlayer(c, "example.setting.greet")));

// an entry in the shared !menu
CoreApi.RegisterMenuEntry(new NexusMenuEntry(
    ModuleId, c => Localizer.ForPlayer(c, "example.menu.title"), OnOpen: ShowVisitsMenu));
```

## 7. Config hot-reload

Call `WatchConfig(Config)` in `OnCoreAttached` and the core re-reads your file on change. Values you
read per use (like `Config.GreetOnJoin`) take effect immediately; if you cache a value in a timer or
a service, rebuild it in `OnConfigReloaded`. The example's config needs nothing rebuilt, and says so
with an empty override.

## 8. Clean detach

Undo `OnCoreAttached`. Unregistering the module also sweeps everything registered under your
`ModuleId` (placeholder, setting, menu entry, event subscriptions); the only thing left to remove by
hand is the plain `PlayerLoaded` event, which isn't owner-scoped:

```csharp
protected override void OnCoreDetached()
{
    CoreApi.PlayerLoaded -= OnPlayerLoaded;
    _module?.Unregister();
    _module = null;
    _visits.Clear();
}
```

This runs both when the core unloads and when your plugin unloads — the base makes it idempotent.

## 9. Build and load

```powershell
.\build.ps1 -Examples
```

Upload `build\addons` over the server, make sure `Nexus.Core` loads first, then load your module.
Check it attached with `css_nexus_status` (it lists registered modules) and try `!visits`.

## Checklist for a real module

- [ ] Inherit `NexusPluginBase`; implement `INexusModule`.
- [ ] `ModuleId` is unique and `[a-z0-9_-]`.
- [ ] Migrate then `RegisterModule` in `OnCoreAttached`.
- [ ] `LoadPlayerAsync`/`SavePlayerAsync` touch only the database, never entities.
- [ ] Absolute values need no `OnSaveFinished`; additive deltas do.
- [ ] Game hooks mutate the cache and `MarkDirty` — they never write to the DB.
- [ ] `OnPlayerUnloaded` evicts the player from every cache.
- [ ] `OnCoreDetached` unregisters the module and unsubscribes plain events.
- [ ] Off-thread DB work uses your own connection from `ConnectionString` and marshals back with
      `Server.NextWorldUpdate`.
