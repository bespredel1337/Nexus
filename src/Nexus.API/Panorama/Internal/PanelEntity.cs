// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace Nexus.API.Panorama.Internal;

/// <summary>
/// Owns the <c>custom_hud_layout</c> entity behind one layout path. The entity is shared per layout:
/// two panels on the same layout drive one entity, because the layout — not the entity — is what the
/// client loads.
/// </summary>
internal sealed class PanelEntity(string layoutPath, ILogger logger)
{
	private const string ClassName = "custom_hud_layout";

	private uint? _index;

	internal string LayoutPath { get; } = layoutPath;

	/// <summary>
	/// Bumped every time <see cref="Resolve"/> binds an entity that is not the one it handed out
	/// before — a fresh spawn after a round restart deleted the old one, or one adopted from another
	/// panel. A fresh entity knows none of the strings or classes the old one was told, so whoever
	/// wrote them has to write them again; comparing this against a remembered value is how they
	/// find out.
	/// </summary>
	internal int Generation { get; private set; }

	/// <summary>
	/// The live entity, spawned on first use and re-spawned after the world took the last one away.
	/// Null when it could not be created.
	///
	/// <para>The cached index is re-validated on every call rather than dropped on a round-start
	/// event, because a round start does not necessarily destroy anything: dropping it there and
	/// spawning a replacement for an entity that is still alive leaves the old one on screen,
	/// wearing the last card it was told and fading it through the new one.</para>
	/// </summary>
	internal CCSCustomHudLayout? Resolve()
	{
		if (_index is { } index)
		{
			// The designer name is checked before anything else, not just validity: indices are
			// recycled, and reading m_strLayout off whatever entity inherited this slot would be a
			// schema read into a struct that has no such field.
			if (Utilities.GetEntityFromIndex<CCSCustomHudLayout>((int)index) is { IsValid: true } existing
			    && existing.DesignerName == ClassName
			    && existing.StrLayout == LayoutPath)
				return existing;

			_index = null;
		}

		return Spawn();
	}

	private CCSCustomHudLayout? Spawn()
	{
		// Adopt an entity already spawned for this layout rather than stacking duplicates. Filter on
		// the layout instead of taking the first custom_hud_layout and checking afterwards: with two
		// layouts live we would otherwise look at one candidate and spawn a duplicate whenever it is
		// not ours. m_strLayout is the entity's own record of which layout it was spawned for, so
		// nothing outside it has to be remembered.
		var adopted = Utilities.FindAllEntitiesByDesignerName<CCSCustomHudLayout>(ClassName)
			.FirstOrDefault(entity => entity.IsValid && entity.StrLayout == LayoutPath);

		if (adopted is { IsValid: true })
		{
			_index = adopted.Index;
			Generation++;

			return adopted;
		}

		// Raw factory rather than Utilities.CreateEntityByName: an unknown classname comes back as a
		// null pointer here, where the wrapper hands back a CBaseEntity over address 0 whose IsValid
		// dereferences 0x10.
		var pointer = VirtualFunctions.UTIL_CreateEntityByName(ClassName, -1);

		if (pointer == IntPtr.Zero)
		{
			logger.LogWarning("[Panorama] UTIL_CreateEntityByName({ClassName}) returned null.", ClassName);

			return null;
		}

		var spawned = new CCSCustomHudLayout(pointer);

		// The layout MUST be a spawn keyvalue, never a write to m_strLayout afterwards. The field
		// write networks fine and reads back correctly, so it looks like it worked — but the client
		// never loads the layout and answers with "[custom_hud] Failed to load layout" naming no
		// violation, which then reads like an XML problem. Do not "simplify" this into a schema write.
		using (var keyValues = new CEntityKeyValues())
		{
			keyValues.SetVector("origin", 0f, 0f, 0f); // HUD manager entity — position is irrelevant.
			keyValues.SetString("layout", LayoutPath);

			spawned.DispatchSpawn(keyValues);
		}

		if (!spawned.IsValid)
		{
			logger.LogWarning("[Panorama] DispatchSpawn({ClassName}) left an invalid entity.", ClassName);

			return null;
		}

		_index = spawned.Index;
		Generation++;

		logger.LogInformation(
			"[Panorama] spawned {ClassName} index={Index} layout='{Layout}'", ClassName, spawned.Index, LayoutPath);

		return spawned;
	}
}
