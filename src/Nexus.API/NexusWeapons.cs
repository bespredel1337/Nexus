// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using CounterStrikeSharp.API.Core;

namespace Nexus.API;

/// <summary>Shared weapon-name normalization and classification (single source of truth).</summary>
public static class NexusWeapons
{
	private static readonly HashSet<string> NonBulletSet = new(StringComparer.OrdinalIgnoreCase)
	{
		"c4", "world", "inferno", "hegrenade", "flashbang",
		"smokegrenade", "decoy", "molotov", "incgrenade",
	};

	/// <summary>
	/// Names game events report for more than one actual weapon ("m4a1" covers the M4A1-S,
	/// "hkp2000" the USP-S, "deagle" the R8...). Same set Zenith disambiguates.
	/// </summary>
	private static readonly HashSet<string> AmbiguousNames = new(StringComparer.OrdinalIgnoreCase)
	{
		"m4a1", "m4a1_silencer", "hkp2000", "usp_silencer", "mp7", "mp5sd", "deagle", "revolver",
	};

	/// <summary>Strips the "weapon_" prefix ("weapon_ak47" -> "ak47").</summary>
	public static string Normalize(string weapon)
	{
		if (string.IsNullOrEmpty(weapon))
			return "unknown";

		return weapon.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase)
			? weapon["weapon_".Length..]
			: weapon;
	}

	/// <summary>
	/// Resolve an ambiguous event weapon name to the actual variant via the shooter's
	/// active weapon item definition. Falls back to the event name when the weapon is
	/// no longer active (e.g. a grenade kill right after switching).
	/// </summary>
	public static string Resolve(string normalizedWeapon, CCSPlayerController? shooter)
	{
		if (!AmbiguousNames.Contains(normalizedWeapon))
			return normalizedWeapon;

		var item = shooter?.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.AttributeManager.Item;
		return item?.ItemDefinitionIndex switch
		{
			60 => "m4a1_silencer",
			61 => "usp_silencer",
			23 => "mp5sd",
			64 => "revolver",
			63 => "cz75a",
			_ => normalizedWeapon,
		};
	}

	public static bool IsKnife(string weapon) =>
		weapon.StartsWith("knife", StringComparison.OrdinalIgnoreCase) ||
		weapon.Equals("bayonet", StringComparison.OrdinalIgnoreCase);

	/// <summary>Grenades, fire, C4, knife, world — anything that is not a fired bullet.</summary>
	public static bool IsNonBullet(string weapon) =>
		IsKnife(weapon) || NonBulletSet.Contains(weapon);
}
