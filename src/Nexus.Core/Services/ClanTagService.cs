// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using CounterStrikeSharp.API;
using Nexus.Core.Players;

namespace Nexus.Core.Services;

/// <summary>
/// Applies the clan tag (text before the name in TAB) from the config format with
/// placeholders. The engine periodically resets m_szClan, so the tag is re-enforced by a timer.
/// </summary>
public sealed class ClanTagService
{
	/// <summary>nexus_settings key of the per-player opt-out (css_settings toggle).</summary>
	public const string SettingKey = "clantag";

	private readonly PlaceholderService _placeholders;

	public ClanTagService(PlaceholderService placeholders) => _placeholders = placeholders;

	public void Apply(NexusPlayer player, ClanTagConfig config)
	{
		if (!config.Enabled || !player.IsLoaded)
			return;

		var controller = player.Controller;
		if (controller == null)
			return;

		var optedIn = player.GetSetting<bool?>(SettingKey) ?? true;
		var tag = optedIn ? _placeholders.Replace(controller, config.Format).Trim() : "";
		if (controller.Clan == tag)
			return;

		controller.Clan = tag;
		Utilities.SetStateChanged(controller, "CCSPlayerController", "m_szClan");

		// The next_level event makes the client re-read the player's scoreboard row.
		var fakeEvent = new CounterStrikeSharp.API.Core.EventNextlevelChanged(false);
		fakeEvent.FireEventToClient(controller);
	}
}
