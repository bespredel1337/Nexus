// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
namespace Nexus.API;

/// <summary>
/// Base type for inter-module events published through the core event bus.
/// Publish and subscribe on the game main thread only.
/// </summary>
public abstract record NexusEvent;

/// <summary>A player's rank tier changed (published by the Ranks module).</summary>
public sealed record RankChangedEvent(
	INexusPlayer Player,
	string OldRank,
	string NewRank,
	int NewTierIndex,
	long Points,
	bool Promoted) : NexusEvent;

/// <summary>A player's killstreak advanced (published by the Ranks module for streaks of 2+).</summary>
public sealed record KillStreakEvent(INexusPlayer Player, int Streak) : NexusEvent;

/// <summary>
/// A player crossed a cumulative milestone, e.g. Kind="kills", Value=500.
/// Kind is a free-form slug scoped by the publishing module.
/// </summary>
public sealed record MilestoneEvent(
	INexusPlayer Player,
	string ModuleId,
	string Kind,
	long Value) : NexusEvent;

/// <summary>
/// A punishment was applied (published by the Admin module).
/// Player is null when the target is offline; SteamId is null for pure IP bans.
/// PunishmentType is the DB slug: ban/mute/gag/silence/warn/kick.
/// </summary>
public sealed record PlayerPunishedEvent(
	INexusPlayer? Player,
	ulong? SteamId,
	string PlayerName,
	string PunishmentType,
	int DurationMinutes,
	string Reason,
	string AdminName) : NexusEvent;

/// <summary>A punishment was lifted by an admin or expired (published by the Admin module).</summary>
public sealed record PunishmentLiftedEvent(
	ulong? SteamId,
	string PlayerName,
	string PunishmentType,
	string AdminName,
	bool Expired) : NexusEvent;

/// <summary>
/// VIP was granted, extended or its group changed (published by the Vip module).
/// Player is null when the target is offline. DurationMinutes 0 means permanent.
/// </summary>
public sealed record VipGrantedEvent(
	INexusPlayer? Player,
	ulong SteamId,
	string PlayerName,
	string Group,
	int DurationMinutes,
	string AdminName) : NexusEvent;

/// <summary>VIP ended: lifted by an admin or expired (published by the Vip module).</summary>
public sealed record VipRemovedEvent(
	INexusPlayer? Player,
	ulong SteamId,
	string PlayerName,
	string Group,
	string AdminName,
	bool Expired) : NexusEvent;
