// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using System.Collections.Concurrent;
using System.Text;
using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging;

namespace Nexus.Core.Services;

/// <summary>
/// Registry of {key} placeholders. Player-scoped and server-scoped; registered explicitly by modules.
/// </summary>
public sealed class PlaceholderService
{
	private readonly ILogger _logger;
	private readonly ConcurrentDictionary<string, (string ModuleId, Func<CCSPlayerController, string> Resolver)> _playerPlaceholders = new();
	private readonly ConcurrentDictionary<string, (string ModuleId, Func<string> Resolver)> _serverPlaceholders = new();

	public PlaceholderService(ILogger logger) => _logger = logger;

	public void RegisterPlayer(string moduleId, string key, Func<CCSPlayerController, string> resolver) =>
		_playerPlaceholders[key] = (moduleId, resolver);

	public void RegisterServer(string moduleId, string key, Func<string> resolver) =>
		_serverPlaceholders[key] = (moduleId, resolver);

	public void UnregisterModule(string moduleId)
	{
		foreach (var (key, value) in _playerPlaceholders)
			if (value.ModuleId == moduleId)
				_playerPlaceholders.TryRemove(key, out _);

		foreach (var (key, value) in _serverPlaceholders)
			if (value.ModuleId == moduleId)
				_serverPlaceholders.TryRemove(key, out _);
	}

	public string Replace(CCSPlayerController? player, string input)
	{
		if (string.IsNullOrEmpty(input) || !input.Contains('{'))
			return input;

		var result = new StringBuilder(input.Length + 16);
		var index = 0;

		while (index < input.Length)
		{
			var open = input.IndexOf('{', index);
			if (open < 0)
			{
				result.Append(input, index, input.Length - index);
				break;
			}

			var close = input.IndexOf('}', open + 1);
			if (close < 0)
			{
				result.Append(input, index, input.Length - index);
				break;
			}

			result.Append(input, index, open - index);
			var key = input.Substring(open + 1, close - open - 1);
			result.Append(Resolve(player, key) ?? input.Substring(open, close - open + 1));
			index = close + 1;
		}

		return result.ToString();
	}

	private string? Resolve(CCSPlayerController? player, string key)
	{
		try
		{
			if (player != null && _playerPlaceholders.TryGetValue(key, out var playerEntry))
				return playerEntry.Resolver(player);

			if (_serverPlaceholders.TryGetValue(key, out var serverEntry))
				return serverEntry.Resolver();
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Placeholder {{{Key}}} resolver threw", key);
			return string.Empty;
		}

		return null;
	}
}
