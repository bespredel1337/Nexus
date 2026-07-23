// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using System.Text.Json.Serialization;
using CounterStrikeSharp.API.Core;

namespace Nexus.Core;

public sealed class CoreConfig : BasePluginConfig
{
	[JsonPropertyName("Database")]
	public DatabaseConfig Database { get; set; } = new();

	[JsonPropertyName("Saving")]
	public SavingConfig Saving { get; set; } = new();

	/// <summary>Global chat prefix used by all Nexus modules; supports {color} tags.</summary>
	[JsonPropertyName("ChatPrefix")]
	public string ChatPrefix { get; set; } = "{gold}[Nexus]{default}";

	[JsonPropertyName("ClanTag")]
	public ClanTagConfig ClanTag { get; set; } = new();

	[JsonPropertyName("Chat")]
	public ChatConfig Chat { get; set; } = new();

	[JsonPropertyName("Seasons")]
	public SeasonsConfig Seasons { get; set; } = new();

	[JsonPropertyName("Announcements")]
	public AnnouncementsConfig Announcements { get; set; } = new();

	/// <summary>Rendering of all Nexus menus (css_settings, css_admin, ...): "center" or "chat".</summary>
	[JsonPropertyName("MenuMode")]
	public string MenuMode { get; set; } = "center";

	[JsonPropertyName("PurgeInactiveAfterDays")]
	public int PurgeInactiveAfterDays { get; set; } = 0;

	/// <summary>
	/// Re-read plugin configs when their file changes, no restart needed. Applies to every
	/// Nexus module: the core watches the config tree and tells them. Values a module reads
	/// per use apply at once; the rest it rebuilds, and what truly needs a restart says so
	/// in the log. Turn off if the filesystem has no usable change notifications.
	/// </summary>
	[JsonPropertyName("AutoReload")]
	public bool AutoReload { get; set; } = true;
}

public sealed class DatabaseConfig
{
	[JsonPropertyName("Host")] public string Host { get; set; } = "localhost";
	[JsonPropertyName("Port")] public uint Port { get; set; } = 3306;
	[JsonPropertyName("Username")] public string Username { get; set; } = "root";
	[JsonPropertyName("Password")] public string Password { get; set; } = "";
	[JsonPropertyName("Database")] public string Database { get; set; } = "nexus";
	[JsonPropertyName("SslMode")] public string SslMode { get; set; } = "Preferred";
}

public sealed class SavingConfig
{
	/// <summary>Periodic flush of dirty data, seconds. 0 — only round end / disconnect.</summary>
	[JsonPropertyName("IntervalSeconds")] public int IntervalSeconds { get; set; } = 120;

	[JsonPropertyName("SaveOnRoundEnd")] public bool SaveOnRoundEnd { get; set; } = true;
}

public sealed class ClanTagConfig
{
	[JsonPropertyName("Enabled")] public bool Enabled { get; set; } = true;

	/// <summary>Clan tag format; supports placeholders, e.g. "{rank}".</summary>
	[JsonPropertyName("Format")] public string Format { get; set; } = "{rank}";

	/// <summary>How often the tag is re-applied, seconds (the engine likes to reset it).</summary>
	[JsonPropertyName("ReapplySeconds")] public float ReapplySeconds { get; set; } = 3f;
}

/// <summary>Chat decoration and connect/disconnect broadcasts.</summary>
public sealed class ChatConfig
{
	/// <summary>Rewrite player chat: [ALL]/[CT]/[DEAD] tags and team-colored names.</summary>
	[JsonPropertyName("ModifyMessages")] public bool ModifyMessages { get; set; } = true;

	/// <summary>Tag inserted before the player name; placeholders supported (e.g. "{rank_color}[{rank}] "). Empty — disabled.</summary>
	[JsonPropertyName("TagFormat")] public string TagFormat { get; set; } = "";

	/// <summary>Broadcast when a player connects; placeholders supported. Empty — disabled.</summary>
	[JsonPropertyName("JoinMessage")]
	public string JoinMessage { get; set; } = "{gold}{name} {green}has joined the server from {gold}{country_long}{green}!";

	/// <summary>Broadcast when a player disconnects; placeholders supported. Empty — disabled.</summary>
	[JsonPropertyName("LeaveMessage")]
	public string LeaveMessage { get; set; } = "{gold}{name} {lightred}has left the server.";
}

/// <summary>Server-wide chat announcements driven by the event bus.</summary>
public sealed class AnnouncementsConfig
{
	/// <summary>Announce rank promotions to the whole server.</summary>
	[JsonPropertyName("RankUps")] public bool RankUps { get; set; } = true;

	/// <summary>Announce killstreaks that reach one of the thresholds.</summary>
	[JsonPropertyName("KillStreaks")] public bool KillStreaks { get; set; } = true;

	[JsonPropertyName("KillStreakThresholds")]
	public List<int> KillStreakThresholds { get; set; } = [5, 10, 15, 20, 25, 30];

	/// <summary>Announce cumulative milestones (kills, playtime) published by modules.</summary>
	[JsonPropertyName("Milestones")] public bool Milestones { get; set; } = true;
}

public sealed class SeasonsConfig
{
	/// <summary>Season length in days. 0 — auto-rotation disabled (endless / manual season).</summary>
	[JsonPropertyName("LengthDays")] public int LengthDays { get; set; } = 0;

	/// <summary>Name template for a new season; {0} is the sequence number.</summary>
	[JsonPropertyName("NameFormat")] public string NameFormat { get; set; } = "Season {0}";
}
