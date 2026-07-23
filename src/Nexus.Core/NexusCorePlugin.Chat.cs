// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Modules.UserMessages;
using CounterStrikeSharp.API.Modules.Utils;
using Nexus.API;
using Nexus.Core.Database;
using Nexus.Core.Players;

namespace Nexus.Core;

// Chat decoration ([ALL]/[CT]/[DEAD] tags, team-colored names) and join/leave broadcasts.
public sealed partial class NexusCorePlugin
{
	/// <summary>SayText2 — the user message carrying player chat lines.</summary>
	private const int ChatUserMessageId = 118;

	private void RegisterChat()
	{
		_placeholders.RegisterPlayer(CoreMigrations.ModuleId, "country_short", c => _geoIp.Resolve(c).Short);
		_placeholders.RegisterPlayer(CoreMigrations.ModuleId, "country_long", c => _geoIp.Resolve(c).Long);

		// Hooked unconditionally: the ChatBlocked gate must hold even when
		// chat decoration is disabled in the config.
		HookUserMessage(ChatUserMessageId, OnChatMessage, HookMode.Pre);

		// Subscribed unconditionally, with the "is it configured?" test inside: subscribing
		// only for a non-empty message would freeze that decision at load time, and filling
		// the message in later would do nothing until a restart.

		// Fires on the main thread once the player's data is loaded (mirrors Zenith,
		// which announced after LoadPlayerData rather than on raw connect).
		_playerManager.PlayerLoaded += player =>
		{
			if (string.IsNullOrEmpty(Config.Chat.JoinMessage))
				return;

			var nexusPlayer = (NexusPlayer)player;
			if (nexusPlayer.QuietLoad)
				return;

			var controller = nexusPlayer.Controller;
			if (controller != null)
				BroadcastFormat(Config.Chat.JoinMessage, controller);
		};

		// PlayerUnloaded fires from PlayerManager.OnDisconnect for loaded players while
		// the controller is still valid; subscriber exceptions are isolated there
		// (SafeEvent.Invoke), so a failed broadcast can never abort the final save.
		_playerManager.PlayerUnloaded += player =>
		{
			if (string.IsNullOrEmpty(Config.Chat.LeaveMessage))
				return;

			var controller = ((NexusPlayer)player).Controller;
			if (controller != null)
				BroadcastFormat(Config.Chat.LeaveMessage, controller);
		};
	}

	/// <summary>
	/// Colorizes the format template first and fills placeholders afterwards, so
	/// player-controlled values (names) never pass through Colorize and cannot
	/// inject color codes into the broadcast. The core prefix is prepended so
	/// join/leave lines carry the same tag as every other Nexus broadcast.
	/// </summary>
	private void BroadcastFormat(string format, CCSPlayerController subject) =>
		BroadcastLine(_placeholders.Replace(subject, NexusChat.ChatLine(Config.ChatPrefix + " " + format)));

	private HookResult OnChatMessage(UserMessage um)
	{
		var controller = Utilities.GetPlayerFromIndex(um.ReadInt("entityindex"));
		if (controller is not { IsValid: true } || controller.IsBot || controller.IsHLTV)
			return HookResult.Continue;

		// Module-driven chat block (gag): this seam sees every chat line regardless
		// of how it entered the pipeline, unlike say-command listeners.
		if (_playerManager.GetBySlot(controller.Slot) is { ChatBlocked: true })
			return HookResult.Stop;

		if (!Config.Chat.ModifyMessages)
			return HookResult.Continue;

		var dead = controller.PawnIsAlive
			? string.Empty
			: Localizer.ForPlayer(controller, "core.chat.tag.dead");

		// "Cstrike_Chat_All"/"Cstrike_Chat_AllDead" vs team-scoped message names.
		var team = um.ReadString("messagename").Contains("All")
			? Localizer.ForPlayer(controller, "core.chat.tag.all")
			: TeamTag(controller);

		// Colorize only the trusted template parts, then fill placeholders ({rank_color}
		// resolves to a raw color character, so the order is safe). The player-controlled
		// name (param1) and message (param2) are appended afterwards and never pass
		// through Colorize — a nickname or message like "{red}" stays literal text.
		var left = _placeholders.Replace(controller,
			NexusChat.Colorize($" {dead}{team}{Config.Chat.TagFormat}"));
		var separator = NexusChat.Colorize(Localizer.ForPlayer(controller, "core.chat.tag.separator"));

		var formatted = left + ChatColors.ForTeam(controller.Team) + um.ReadString("param1")
			+ separator + ChatColors.Default + um.ReadString("param2");

		um.SetString("messagename", formatted);
		return HookResult.Changed;
	}

	private string TeamTag(CCSPlayerController controller) => controller.Team switch
	{
		CsTeam.CounterTerrorist => Localizer.ForPlayer(controller, "core.chat.tag.team.ct"),
		CsTeam.Terrorist => Localizer.ForPlayer(controller, "core.chat.tag.team.t"),
		CsTeam.Spectator => Localizer.ForPlayer(controller, "core.chat.tag.team.spec"),
		_ => Localizer.ForPlayer(controller, "core.chat.tag.team.none"),
	};
}
