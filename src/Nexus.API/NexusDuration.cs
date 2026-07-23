// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using System.Text.RegularExpressions;

namespace Nexus.API;

/// <summary>
/// Shared duration parsing for module commands (punishments, VIP grants):
/// "0" = permanent, a plain integer = minutes, or unit combos like
/// "30m", "1h", "2d", "1w", "1mo", "1y", "1d12h".
/// </summary>
public static partial class NexusDuration
{
	[GeneratedRegex(@"(\d+)(mo|[mhdwy])", RegexOptions.IgnoreCase)]
	private static partial Regex UnitPartRegex();

	/// <summary>Returns minutes (0 = permanent), or -1 when the input is not a duration.</summary>
	public static int Parse(string? input)
	{
		if (string.IsNullOrWhiteSpace(input))
			return -1;

		input = input.Trim();

		if (int.TryParse(input, out var plain))
			return plain < 0 ? -1 : plain;

		// Require the whole string to consist of unit parts ("1d12h" is fine, "1d?" is not).
		var parts = UnitPartRegex().Matches(input);
		if (parts.Count == 0 || parts.Sum(m => m.Length) != input.Length)
			return -1;

		long total = 0;
		foreach (Match part in parts)
		{
			var value = long.Parse(part.Groups[1].Value);
			total += part.Groups[2].Value.ToLowerInvariant() switch
			{
				"m" => value,
				"h" => value * 60,
				"d" => value * 60 * 24,
				"w" => value * 60 * 24 * 7,
				"mo" => value * 60 * 24 * 30,
				"y" => value * 60 * 24 * 365,
				_ => 0
			};
		}

		return total > int.MaxValue ? int.MaxValue : (int)total;
	}

	/// <summary>Human-readable duration for chat ("Permanent", "2d 4h", "35m").</summary>
	public static string Format(int minutes)
	{
		if (minutes <= 0)
			return "Permanent";

		var days = minutes / 1440;
		var hours = minutes % 1440 / 60;
		var mins = minutes % 60;

		var parts = new List<string>(3);
		if (days > 0) parts.Add($"{days}d");
		if (hours > 0) parts.Add($"{hours}h");
		if (mins > 0 || parts.Count == 0) parts.Add($"{mins}m");
		return string.Join(' ', parts);
	}
}
