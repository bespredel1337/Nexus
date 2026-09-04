// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace Nexus.API;

/// <summary>
/// Access to the cs_gamerules entity, and the one supported way to network a change written
/// into the game rules.
///
/// CCSGameRules is not an entity: it hangs off the CCSGameRulesProxy entity, and only that
/// proxy is networked. A bare field write therefore updates the server-side value while every
/// client keeps the last snapshot — the change has to be announced separately.
///
/// Announce it by invalidating the proxy, never by calling NetworkStateChanged on the rules
/// object with a hand-rolled offset. That call wants the CNetworkVarChainer inside CCSGameRules
/// (schema field __m_pChainEntity); a guessed offset hands the engine a pointer into unrelated
/// data — at +8 that is m_szQuestName, a plain char[128] — which the engine then dereferences as
/// a chainer, at random crashing the server. Invalidating the proxy is what the game does for
/// nested rules itself, needs no hardcoded offset, and costs one extra field in the snapshot.
/// </summary>
public static class NexusGameRules
{
	/// <summary>The cs_gamerules entity, or null while the entity system is not up.</summary>
	public static CCSGameRulesProxy? FindProxy()
	{
		try
		{
			return Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
				.FirstOrDefault();
		}
		catch (NativeException)
		{
			// Early startup, or briefly during a map change: there are no game rules to read.
			return null;
		}
	}

	/// <summary>
	/// Push game-rules state to the clients. Call after writing any CCSGameRules field the
	/// clients must see.
	/// </summary>
	public static void MarkChanged(CCSGameRulesProxy proxy) =>
		Utilities.SetStateChanged(proxy, "CCSGameRulesProxy", "m_pGameRules");
}
