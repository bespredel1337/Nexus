// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using System.Threading;
using System.Collections.Concurrent;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using Nexus.API;

namespace Nexus.Core.Players;

public sealed class NexusPlayer : INexusPlayer
{
	public ulong SteamId { get; }
	public int Slot { get; }
	public string Name { get; internal set; }
	public bool IsLoaded { get; internal set; }

	/// <summary>Modules with unsaved changes.</summary>
	internal readonly ConcurrentDictionary<string, byte> DirtyModules = new();

	/// <summary>Modules whose per-player data has finished loading into their cache. A module is
	/// registered (and starts ticking/handling events) before its async (re)load completes —
	/// notably the plugin hot-reload back-fill — and saving it in that window would persist an
	/// empty placeholder over real data. The save loop skips modules not listed here; the entry
	/// is cleared when the module unregisters so a re-register must re-load before saving again.</summary>
	internal readonly ConcurrentDictionary<string, byte> LoadedModules = new();

	/// <summary>Player preferences (nexus_settings.data).</summary>
	internal readonly ConcurrentDictionary<string, JsonElement> Settings = new();
	internal volatile bool SettingsDirty;

	/// <summary>Serializes load/save of a single player between background threads.</summary>
	internal readonly SemaphoreSlim IoLock = new(1, 1);

	/// <summary>true after disconnect — the controller must not be touched anymore.</summary>
	internal volatile bool Disconnected;

	/// <summary>
	/// Steam has validated this SteamID (OnClientAuthorized). Sessions register earlier, at connect,
	/// from the SteamID the client claims — so data is there at once — but nothing is written to
	/// the database for them until this is set.
	/// </summary>
	internal volatile bool Validated;

	/// <summary>true when the load was replayed for an already-connected player
	/// (plugin hot-reload) — suppresses the join broadcast.</summary>
	internal bool QuietLoad;

	/// <summary>Active center-HTML message (re-sent by the core every tick until it expires).</summary>
	internal string? CenterHtml;
	internal DateTime CenterUntil;

	/// <summary>Text chat blocked (enforced in the core chat hook). Runtime-only.</summary>
	public bool ChatBlocked { get; set; }

	/// <summary>Voice blocked (VoiceFlags.Muted re-asserted by the core every tick). Runtime-only.</summary>
	public bool VoiceBlocked { get; set; }

	public NexusPlayer(ulong steamId, int slot, string name)
	{
		SteamId = steamId;
		Slot = slot;
		Name = name;
	}

	public CCSPlayerController? Controller
	{
		get
		{
			if (Disconnected)
				return null;

			var controller = Utilities.GetPlayerFromSlot(Slot);
			return controller is { IsValid: true, IsBot: false, IsHLTV: false } ? controller : null;
		}
	}

	public bool IsValid => !Disconnected && Controller != null;

	public void MarkDirty(string moduleId) => DirtyModules.TryAdd(moduleId, 0);

	public T? GetSetting<T>(string key)
	{
		if (!Settings.TryGetValue(key, out var element))
			return default;

		try
		{
			return element.Deserialize<T>();
		}
		catch (JsonException)
		{
			return default;
		}
	}

	public void SetSetting<T>(string key, T value)
	{
		Settings[key] = JsonSerializer.SerializeToElement(value);
		SettingsDirty = true;
	}

	public void Print(string message)
	{
		Controller?.PrintToChat(message);
	}

	public void PrintCenter(string html, float durationSeconds = 5f)
	{
		// A single call is not enough: the client shows center-HTML only for an instant.
		// The core re-sends the message every tick until it expires (see NexusCorePlugin.OnTick).
		CenterHtml = html;
		CenterUntil = DateTime.UtcNow.AddSeconds(durationSeconds);
		Controller?.PrintToCenterHtml(html);
	}
}
