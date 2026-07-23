// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using System.Reflection;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API.Modules.Utils;

namespace Nexus.API;

/// <summary>Chat helper: replaces {color} tags with ChatColors control characters.</summary>
public static partial class NexusChat
{
	private static readonly Dictionary<string, char> ColorMap = BuildColorMap();

	private static Dictionary<string, char> BuildColorMap()
	{
		var map = new Dictionary<string, char>(StringComparer.OrdinalIgnoreCase);
		foreach (var field in typeof(ChatColors).GetFields(BindingFlags.Public | BindingFlags.Static))
		{
			if (field.GetValue(null) is char value)
				map[field.Name] = value;
		}
		return map;
	}

	/// <summary>Replaces {green}, {red}, {default} etc. with chat control characters.</summary>
	public static string Colorize(string input)
	{
		if (string.IsNullOrEmpty(input) || !input.Contains('{'))
			return input;

		foreach (var (name, ch) in ColorMap)
			input = input.Replace("{" + name + "}", ch.ToString(), StringComparison.OrdinalIgnoreCase);

		return input;
	}

	/// <summary>Color character by name ("green" -> \x04); falls back to default when unknown.</summary>
	public static char Color(string name) =>
		ColorMap.GetValueOrDefault(name, ColorMap.GetValueOrDefault("Default", '\x01'));

	/// <summary>
	/// Chat-ready line: colorized and prefixed with a space, because the CS2 client
	/// ignores a color code that is the very first character of a chat line.
	/// </summary>
	public static string ChatLine(string input) => " " + Colorize(input);

	/// <summary>
	/// Drops {color} tags instead of resolving them, for the two places that cannot show
	/// colors: console output and center-HTML menu labels (which would print them literally).
	/// </summary>
	public static string StripColorTags(string input) => ColorTagRegex().Replace(input, "");

	[GeneratedRegex(@"\{[a-zA-Z]+\}")]
	private static partial Regex ColorTagRegex();
}
