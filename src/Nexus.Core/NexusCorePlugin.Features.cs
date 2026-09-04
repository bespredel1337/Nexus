// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Menu;
using Microsoft.Extensions.Logging;
using Nexus.API;
using Nexus.Core.Database;
using Nexus.Core.Players;
using Nexus.Core.Services;

namespace Nexus.Core;

// Event-bus announcer, css_settings menu, css_nexus_status diagnostics.
public sealed partial class NexusCorePlugin
{
	// ---------------------------------------------------------- announcer

	/// <summary>
	/// Server-wide chat announcements for bus events (config section Announcements).
	/// Every handler reads Config per event rather than capturing it, so editing the
	/// section takes effect on the next reload without re-subscribing.
	/// </summary>
	private void RegisterAnnouncer()
	{
		_eventBus.Subscribe<RankChangedEvent>(CoreMigrations.ModuleId, ev =>
		{
			if (Config.Announcements.RankUps && ev.Promoted)
				Broadcast("core.announce.rankup", ev.Player.Name, ev.NewRank);
		});

		_eventBus.Subscribe<KillStreakEvent>(CoreMigrations.ModuleId, ev =>
		{
			if (Config.Announcements.KillStreaks && Config.Announcements.KillStreakThresholds.Contains(ev.Streak))
				Broadcast("core.announce.killstreak", ev.Player.Name, ev.Streak);
		});

		_eventBus.Subscribe<MilestoneEvent>(CoreMigrations.ModuleId, ev =>
		{
			if (!Config.Announcements.Milestones)
				return;

			// Only kinds the core ships announcement strings for.
			var key = ev.Kind switch
			{
				"kills" => "core.announce.milestone.kills",
				"playtime_hours" => "core.announce.milestone.playtime",
				_ => null,
			};

			if (key != null)
				Broadcast(key, ev.Player.Name, ev.Value);
		});
	}

	/// <summary>Localized chat line with the core prefix, sent to every human player.</summary>
	private void Broadcast(string key, params object[] args)
	{
		foreach (var controller in Utilities.GetPlayers())
		{
			if (controller is { IsValid: true, IsBot: false, IsHLTV: false })
				controller.PrintToChat(CoreMsg(controller, key, args));
		}
	}

	/// <summary>Sends an already chat-ready line (see NexusChat.ChatLine) to every human player.</summary>
	private void BroadcastLine(string line)
	{
		foreach (var controller in Utilities.GetPlayers())
		{
			if (controller is { IsValid: true, IsBot: false, IsHLTV: false })
				controller.PrintToChat(line);
		}
	}

	private string CoreMsg(CCSPlayerController controller, string key, params object[] args) =>
		NexusChat.ChatLine(Config.ChatPrefix + " " + Localizer.ForPlayer(controller, key, args));

	/// <summary>
	/// The configured prefix with its color tags removed. Admin diagnostics (css_nexus_status,
	/// migration reports) are plain technical lines that go to chat and console alike, so
	/// they carry the server's prefix without colors instead of a hardcoded "[Nexus]".
	/// </summary>
	private string PlainPrefix => NexusChat.StripColorTags(Config.ChatPrefix);

	// ----------------------------------------------------- settings menu

	/// <summary>Core-owned entries of the css_settings menu.</summary>
	private void RegisterCoreSettings()
	{
		if (!Config.ClanTag.Enabled)
			return;

		_playerSettings.Register(new NexusPlayerSetting(
			CoreMigrations.ModuleId, ClanTagService.SettingKey, DefaultValue: true,
			controller => Localizer.ForPlayer(controller, "core.settings.clantag"),
			(player, _) => _clanTags.Apply((NexusPlayer)player, Config.ClanTag)));
	}

	// ---------------------------------------------------------- shared root menu

	/// <summary>The core's own entry of the shared css_menu root (player settings).</summary>
	private void RegisterCoreMenu() =>
		_api.RegisterMenuEntry(new NexusMenuEntry(CoreMigrations.ModuleId,
			c => Localizer.ForPlayer(c, "core.settings.title"), OpenSettingsMenu, Permission: null, Order: 100));

	[ConsoleCommand("css_menu", "Nexus main menu")]
	[CommandHelper(whoCanExecute: CommandUsage.CLIENT_ONLY)]
	public void OnMainMenuCommand(CCSPlayerController? caller, CommandInfo command)
	{
		if (caller != null)
			OpenMainMenu(caller);
	}

	private void OpenMainMenu(CCSPlayerController caller)
	{
		var options = new List<NexusMenuOption>();
		foreach (var entry in _api.MenuEntries)
		{
			if (entry.Permission is { } permission
				&& !AdminManager.PlayerHasPermissions(caller, permission))
				continue;

			// An owner-supplied gate must never take the whole menu down with it.
			try
			{
				if (entry.Visible?.Invoke(caller) == false)
					continue;
			}
			catch (Exception ex)
			{
				Logger.LogError(ex, "Visibility gate of menu entry {Owner} threw", entry.OwnerId);
				continue;
			}

			options.Add(new NexusMenuOption(entry.Title(caller), entry.OnOpen));
		}

		if (options.Count == 0)
		{
			caller.PrintToChat(CoreMsg(caller, "core.menu.empty"));
			return;
		}

		_api.OpenMenu(caller, Localizer.ForPlayer(caller, "core.menu.title"), options);
	}

	[ConsoleCommand("css_settings", "Player settings menu")]
	[CommandHelper(whoCanExecute: CommandUsage.CLIENT_ONLY)]
	public void OnSettingsCommand(CCSPlayerController? caller, CommandInfo command)
	{
		if (caller != null)
			OpenSettingsMenu(caller);
	}

	private void OpenSettingsMenu(CCSPlayerController caller)
	{
		if (_playerSettings.Settings.Count == 0)
		{
			caller.PrintToChat(CoreMsg(caller, "core.settings.none"));
			return;
		}

		var player = _playerManager.Get(caller.SteamID);
		if (player is not { IsLoaded: true })
		{
			caller.PrintToChat(CoreMsg(caller, "core.settings.loading"));
			return;
		}

		var options = new List<NexusMenuOption>();
		foreach (var setting in _playerSettings.Settings)
		{
			var stateKey = PlayerSettingsService.GetValue(player, setting)
				? "core.settings.on"
				: "core.settings.off";
			// Menu labels are plain text: color tags would render literally in center HTML.
			var label = $"{setting.DisplayName(caller)} {StripColorTags(Localizer.ForPlayer(caller, stateKey))}";

			options.Add(new NexusMenuOption(label, controller =>
			{
				var target = _playerManager.Get(controller.SteamID);
				if (target is not { IsLoaded: true })
					return;

				try
				{
					_playerSettings.Toggle(target, setting);
				}
				catch (Exception ex)
				{
					Logger.LogError(ex, "Setting {Key} of {Owner} threw on toggle", setting.Key, setting.OwnerId);
				}

				// Reopen so every entry shows its current state.
				OpenSettingsMenu(controller);
			}));
		}

		_api.OpenMenu(caller, Localizer.ForPlayer(caller, "core.settings.title"), options);
	}

	private static string StripColorTags(string input) => NexusChat.StripColorTags(input);

	// -------------------------------------------------------- diagnostics

	[ConsoleCommand("css_nexus_status", "Nexus core diagnostics")]
	[RequiresPermissions("@css/root")]
	[CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
	public void OnStatusCommand(CCSPlayerController? caller, CommandInfo command)
	{
		var players = _playerManager.Players;
		var loaded = players.Count(p => p.IsLoaded);
		var modules = _playerManager.ModuleIds;
		var saves = _playerManager.SaveStats;

		command.ReplyToCommand(
			$"{PlainPrefix} Core {ModuleVersion} | uptime {FormatSpan(DateTime.UtcNow - _loadedAtUtc)} | season #{_seasons.CurrentSeasonId}");
		// "Modules" = participants of the player save pipeline (RegisterModule);
		// "attached" = every plugin bound to the core, incl. read-only ones (Toplists, Admin).
		var attached = _api.AttachedPlugins
			.Select(name => name.Replace("Nexus | ", ""))
			.ToArray();
		command.ReplyToCommand(
			$"{PlainPrefix} Modules ({modules.Count}): {(modules.Count == 0 ? "none" : string.Join(", ", modules))}"
			+ $" | attached plugins ({attached.Length}): {(attached.Length == 0 ? "none" : string.Join(", ", attached))}");
		command.ReplyToCommand(
			$"{PlainPrefix} Players: {players.Count} online, {loaded} loaded, {_playerManager.DirtyCount} dirty | bus subs: {_eventBus.SubscriptionCount} | settings: {_playerSettings.Settings.Count}");
		command.ReplyToCommand(
			$"{PlainPrefix} Saves: {saves.Ok} ok, {saves.Failed} failed | last ok: {FormatAgo(saves.LastOkUtc)} | last error: {(saves.LastError == null ? "none" : $"{FormatAgo(saves.LastErrorUtc)} — {saves.LastError}")}");

		// The DB ping is async; the CommandInfo cannot be replied to later, so the result
		// goes to the caller's chat (or the server log for a console caller).
		var callerSteamId = caller?.SteamID;
		_ = Task.Run(async () =>
		{
			string line;
			try
			{
				line = $"{PlainPrefix} DB: ok, ping {await _db.PingAsync():0} ms";
			}
			catch (Exception ex)
			{
				line = $"{PlainPrefix} DB: UNREACHABLE — {ex.Message}";
			}

			Server.NextWorldUpdate(() =>
			{
				if (callerSteamId == null)
				{
					Logger.LogInformation("{Line}", line);
					return;
				}

				var controller = Utilities.GetPlayers()
					.FirstOrDefault(p => p is { IsValid: true } && p.SteamID == callerSteamId);
				controller?.PrintToChat(line);
			});
		});
	}

	/// <summary>
	/// Center-HUD pin diagnostics. The anti-flicker pin is invisible from the outside: every
	/// reason it does not run looks the same on screen, so "does it flicker because the pin is
	/// on, or because it is off" cannot be answered by looking. Run this while the HUD is on
	/// screen — in a live round and during warmup — and compare.
	/// </summary>
	[ConsoleCommand("css_nexus_hud", "Center-HUD pin diagnostics")]
	[RequiresPermissions("@css/root")]
	[CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
	public void OnHudCommand(CCSPlayerController? caller, CommandInfo command)
	{
		var gameRules = GameRulesProxy()?.GameRules;
		if (gameRules == null)
		{
			command.ReplyToCommand($"{PlainPrefix} HUD pin: no gamerules entity right now");
			return;
		}

		command.ReplyToCommand(
			$"{PlainPrefix} HUD pin: {(_gameRestartPinned ? "ON" : "off")} | last gate: {_pinGate}"
			+ $" | last source: {_hudSource} | ticks with HUD: {_hudTicks} | flag writes: {_pinWrites}");
		command.ReplyToCommand(
			$"{PlainPrefix} GameRules: m_bGameRestart={gameRules.GameRestart} warmup={gameRules.WarmupPeriod}"
			+ $" freeze={gameRules.FreezePeriod} restartIn={gameRules.RestartRoundTime - Server.CurrentTime:0.0}s");
	}

	private static string FormatSpan(TimeSpan span) =>
		span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes}m" : $"{span.Minutes}m {span.Seconds}s";

	private static string FormatAgo(DateTime? utc) =>
		utc == null ? "never" : FormatSpan(DateTime.UtcNow - utc.Value) + " ago";
}
