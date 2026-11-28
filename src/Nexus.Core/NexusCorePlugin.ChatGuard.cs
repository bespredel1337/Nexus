// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using Microsoft.Extensions.Logging;

namespace Nexus.Core;

// Drops say/say_team from clients that are not fully in game.
//
// The engine dispatches client string commands from SIGNONSTATE_CONNECTED on, and the game's
// Host_Say has no signon check of its own: with a controller (created in ClientPutInServer,
// before the client is active) the line goes out under the player's name; without one it
// falls back to "Console<0>". Spam bots sit in a CONNECTED/NEW reconnect loop and never reach
// player_connect_full, so everything that reacts to a full connect (whitelist kicks, gags) is
// too late. Same mitigation as CS2Fixes e5a3557.
public sealed partial class NexusCorePlugin
{
	/// <summary>Slots that have reached player_connect_full since their last disconnect.</summary>
	private readonly HashSet<int> _inGameSlots = new();

	/// <summary>Slots already logged this connection, so a reconnect loop logs once.</summary>
	private readonly HashSet<int> _chatGuardLogged = new();

	/// <summary>Controller-less clients have no slot to remember, so they log at most this often.</summary>
	private DateTime _chatGuardAnonymousLoggedAt = DateTime.MinValue;

	private void RegisterChatGuard(bool hotReload)
	{
		// A hot reload missed the connect events of everyone already playing.
		if (hotReload)
		{
			foreach (var player in Utilities.GetPlayers())
			{
				if (player is { IsValid: true, Connected: PlayerConnectedState.Connected })
					_inGameSlots.Add(player.Slot);
			}
		}

		RegisterEventHandler<EventPlayerConnectFull>((@event, _) =>
		{
			if (@event.Userid is { IsValid: true } player)
				_inGameSlots.Add(player.Slot);
			return HookResult.Continue;
		});

		RegisterListener<Listeners.OnClientDisconnect>(slot =>
		{
			_inGameSlots.Remove(slot);
			_chatGuardLogged.Remove(slot);
		});

		// Global listener rather than AddCommandListener("say"): CounterStrikeSharp matches
		// named listeners case-sensitively while the engine resolves "SAY" all the same, so a
		// named one is trivially bypassed. It also runs before every named listener, and Stop
		// keeps the line away from the other plugins as well.
		AddCommandListener(null, OnChatGuardCommand, HookMode.Pre);
	}

	private HookResult OnChatGuardCommand(CCSPlayerController? caller, CommandInfo info)
	{
		// null is the server console itself (slot -1); a client without a controller still
		// gets a wrapper, just an invalid one.
		if (caller == null)
			return HookResult.Continue;

		var command = info.GetArg(0);
		if (!command.Equals("say", StringComparison.OrdinalIgnoreCase)
			&& !command.Equals("say_team", StringComparison.OrdinalIgnoreCase))
			return HookResult.Continue;

		if (caller.IsValid && _inGameSlots.Contains(caller.Slot))
			return HookResult.Continue;

		var slot = caller.IsValid ? caller.Slot : -1;
		var log = slot >= 0
			? _chatGuardLogged.Add(slot)
			: DateTime.UtcNow - _chatGuardAnonymousLoggedAt > TimeSpan.FromSeconds(10);
		if (log)
		{
			if (slot < 0)
				_chatGuardAnonymousLoggedAt = DateTime.UtcNow;
			var name = caller.IsValid ? caller.PlayerName : "<no controller>";
			var steamId = caller.IsValid ? caller.SteamID : 0;
			Logger.LogWarning("Blocked {Command} from a client not fully in game: slot {Slot}, '{Name}' ({SteamId}): {Text}",
				command, slot, name, steamId, info.ArgString);
		}

		return HookResult.Stop;
	}
}
