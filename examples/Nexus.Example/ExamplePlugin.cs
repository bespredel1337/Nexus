// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)

using System.Collections.Concurrent;
using System.Data.Common;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Modules.Commands;
using Microsoft.Extensions.Logging;
using Nexus.API;

namespace Nexus.Example;

/// <summary>
/// A complete-but-tiny Nexus module. It counts how many times each player has connected
/// this season and greets them with the running total. Read top to bottom, it shows every
/// building block a real module uses:
///
///   * NexusPluginBase          — the base takes care of the core capability, the API-version
///                                check and a clean detach; you override OnCoreAttached, not Load.
///   * INexusModule             — the core orchestrates LoadPlayerAsync/SavePlayerAsync for you,
///                                on a background thread, inside a shared transaction.
///   * RunMigrations            — the module owns its own table.
///   * PlayerLoaded             — react to a player becoming fully loaded.
///   * RegisterPlayerPlaceholder — expose {example_visits} to chat / clan-tag formats.
///   * RegisterPlayerSetting    — a toggle in the core's !settings menu.
///   * RegisterMenuEntry        — an entry in the shared !menu.
///   * SubscribeEvent           — the inter-module event bus.
///   * WatchConfig              — hot-reload this plugin's config file.
/// </summary>
public sealed class ExamplePlugin : NexusPluginBase, IPluginConfig<ExampleConfig>, INexusModule
{
    public override string ModuleName => "Nexus | Example";
    public override string ModuleVersion => "1.0.0";
    public override string ModuleAuthor => "besprede1";
    public override string ModuleDescription => "Example Nexus module: a per-player visit counter";

    public ExampleConfig Config { get; set; } = new();
    public void OnConfigParsed(ExampleConfig config) => Config = config;

    /// <summary>Module id — used for MarkDirty, RunMigrations and nexus_schema_version. Only [a-z0-9_-].</summary>
    public string ModuleId => "example";

    // Per-player state. LoadPlayerAsync fills it on a background thread; the game thread reads and
    // increments it; SavePlayerAsync writes it back — so it must be a concurrent collection.
    private readonly ConcurrentDictionary<ulong, int> _visits = new();

    private INexusModuleContext? _module;

    // ---------------------------------------------------------------- lifecycle

    // Called once the core is present AND its database is ready (the base defers it for you).
    // This is the module's real "start": everything that needs the core goes here, not in Load.
    protected override void OnCoreAttached(bool hotReload)
    {
        // 1) Make sure our table exists. Blocks briefly; safe now that the database is ready.
        CoreApi.RunMigrations(ModuleId, Migrations.All);

        // 2) Announce ourselves as a data module. From now on the core calls Load/SavePlayerAsync.
        //    For players already online (module hot-reload) LoadPlayerAsync runs immediately.
        _module = CoreApi.RegisterModule(this);

        // 3) React to players finishing load (every module done): count the visit and greet.
        CoreApi.PlayerLoaded += OnPlayerLoaded;

        // 4) A {example_visits} placeholder usable in the core's chat / clan-tag formats.
        CoreApi.RegisterPlayerPlaceholder(ModuleId, "example_visits",
            controller => VisitsOf(controller).ToString());

        // 5) A per-player toggle shown in the core's !settings menu (stored in nexus_settings).
        CoreApi.RegisterPlayerSetting(new NexusPlayerSetting(
            OwnerId: ModuleId,
            Key: "example_greet",
            DefaultValue: true,
            DisplayName: c => Localizer.ForPlayer(c, "example.setting.greet")));

        // 6) An entry in the shared !menu root.
        CoreApi.RegisterMenuEntry(new NexusMenuEntry(
            OwnerId: ModuleId,
            Title: c => Localizer.ForPlayer(c, "example.menu.title"),
            OnOpen: ShowVisitsMenu));

        // 7) Listen to the event bus. Subscribing to the base NexusEvent receives everything;
        //    real modules publish specific types (RankChangedEvent, PlayerPunishedEvent, ...).
        CoreApi.SubscribeEvent<NexusEvent>(ModuleId, e =>
            Logger.LogInformation("Nexus event on the bus: {Event}", e.GetType().Name));

        // 8) Hot-reload this plugin's config on change — no server restart needed.
        WatchConfig(Config);
    }

    // Undo OnCoreAttached. Unregister() also sweeps everything registered under our ModuleId
    // (module, placeholder, setting, menu entry, event subscription); the only thing left to do by
    // hand is the plain PlayerLoaded event, which is not owner-scoped.
    protected override void OnCoreDetached()
    {
        CoreApi.PlayerLoaded -= OnPlayerLoaded;
        _module?.Unregister();
        _module = null;
        _visits.Clear();
    }

    // Config values here (GreetOnJoin, RegularThreshold) are read per use, so a reload takes effect
    // on its own and this override has nothing to rebuild. It exists to make that explicit; if you
    // cached a config value in a timer or a service, you would recreate it here.
    protected override void OnConfigReloaded() { }

    // ---------------------------------------------------------------- game logic

    private void OnPlayerLoaded(INexusPlayer player)
    {
        // Count the visit and mark the data dirty; the core persists it on the next flush
        // (save interval / round end / disconnect) — you never write to the database yourself here.
        var visits = _visits.AddOrUpdate(player.SteamId, 1, (_, current) => current + 1);
        player.MarkDirty(ModuleId);

        // Greet, unless the server disabled it or the player toggled it off in !settings.
        if (Config.GreetOnJoin
            && player.GetSetting<bool>("example_greet") != false
            && player.Controller is { } controller)
        {
            player.Print(Msg(controller, "example.greet", visits));
        }
    }

    [ConsoleCommand("css_visits", "Show how many times you have connected this season")]
    public void OnVisitsCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (CoreMissing || player is null)
            return;

        command.ReplyToCommand(Msg(player, "example.visits", VisitsOf(player)));
    }

    private void ShowVisitsMenu(CCSPlayerController player)
    {
        var visits = VisitsOf(player);
        CoreApi.OpenMenu(player, Localizer.ForPlayer(player, "example.menu.title"),
        [
            // A disabled row is just a label; a real option passes an OnSelect action.
            new NexusMenuOption(Localizer.ForPlayer(player, "example.menu.count", visits), _ => { }, Disabled: true),
        ]);
    }

    // ---------------------------------------------------------------- INexusModule (background thread)

    // Background thread with an open connection. Load this player's row into our cache.
    // Never touch game entities from here — only the database.
    public async Task LoadPlayerAsync(INexusPlayer player, DbConnection connection)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT visits FROM nexus_example_visits WHERE steam_id=@sid AND season_id=@season";
        AddParam(cmd, "@sid", player.SteamId);
        AddParam(cmd, "@season", CoreApi.CurrentSeasonId);

        var scalar = await cmd.ExecuteScalarAsync();
        _visits[player.SteamId] = scalar is null or DBNull ? 0 : Convert.ToInt32(scalar);
    }

    // Background thread, inside the transaction the core shares across all modules. We write an
    // absolute value (the whole count), so there is nothing to reconcile in OnSaveFinished — a
    // rolled-back save simply re-runs this method with the same number next time.
    public async Task SavePlayerAsync(INexusPlayer player, DbConnection connection, DbTransaction transaction)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO nexus_example_visits (steam_id, season_id, visits)
            VALUES (@sid, @season, @visits)
            ON DUPLICATE KEY UPDATE visits = VALUES(visits)
            """;
        AddParam(cmd, "@sid", player.SteamId);
        AddParam(cmd, "@season", CoreApi.CurrentSeasonId);
        AddParam(cmd, "@visits", VisitsOf(player.SteamId));
        await cmd.ExecuteNonQueryAsync();
    }

    // Main thread, after the final save. Drop the cache entry so it can never outlive its player.
    public void OnPlayerUnloaded(INexusPlayer player) => _visits.TryRemove(player.SteamId, out _);

    // ---------------------------------------------------------------- helpers

    private int VisitsOf(ulong steamId) => _visits.GetValueOrDefault(steamId, 0);

    private int VisitsOf(CCSPlayerController controller)
    {
        var player = CoreApi.GetPlayer(controller);
        return player is null ? 0 : VisitsOf(player.SteamId);
    }

    private static void AddParam(DbCommand cmd, string name, object value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }
}
