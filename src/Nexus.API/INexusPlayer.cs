// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using CounterStrikeSharp.API.Core;

namespace Nexus.API;

/// <summary>
/// An online player managed by the Nexus core. Lives from authorize to disconnect.
/// All members must be accessed from the game main thread unless stated otherwise.
/// </summary>
public interface INexusPlayer
{
	/// <summary>SteamID64.</summary>
	ulong SteamId { get; }

	/// <summary>Current player name.</summary>
	string Name { get; }

	/// <summary>Server slot of the player.</summary>
	int Slot { get; }

	/// <summary>Controller; null once the player has left the server.</summary>
	CCSPlayerController? Controller { get; }

	/// <summary>true after every module has loaded the player's data from the database.</summary>
	bool IsLoaded { get; }

	/// <summary>true while the player is on the server and the controller is valid.</summary>
	bool IsValid { get; }

	/// <summary>
	/// Mark the module's data as changed — the core saves it on the next flush
	/// (interval / round end / disconnect). Thread-safe.
	/// </summary>
	void MarkDirty(string moduleId);

	/// <summary>Player preference stored by the core in nexus_settings as JSON.</summary>
	T? GetSetting<T>(string key);

	/// <summary>Set a player preference. Persisted on flush.</summary>
	void SetSetting<T>(string key, T value);

	/// <summary>
	/// Blocks the player's text chat. Enforced by the core at the chat-message seam
	/// (SayText2), so it also covers chat that bypasses the say commands.
	/// Runtime-only (not persisted); the owning module re-applies it on connect.
	/// </summary>
	bool ChatBlocked { get; set; }

	/// <summary>
	/// Blocks the player's voice. The core re-asserts VoiceFlags.Muted every tick while
	/// set (the engine occasionally resets the flag); the owning module clears the flag
	/// when it lifts the block. Runtime-only (not persisted).
	/// </summary>
	bool VoiceBlocked { get; set; }

	/// <summary>Print a chat line to the player.</summary>
	void Print(string message);

	/// <summary>Center-of-screen HTML message re-sent by the core until the requested duration expires.</summary>
	void PrintCenter(string html, float durationSeconds = 5f);
}
