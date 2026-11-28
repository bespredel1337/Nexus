// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using System.Threading;
using System.Collections.Concurrent;
using CounterStrikeSharp.API.Core;
using MaxMind.GeoIP2;
using MaxMind.GeoIP2.Exceptions;
using Microsoft.Extensions.Logging;

namespace Nexus.Core.Services;

/// <summary>
/// Country lookup for {country_short}/{country_long} placeholders.
/// Uses GeoLite2-Country.mmdb next to the plugin; resolves once per player and caches.
/// </summary>
public sealed class GeoIpService : IDisposable
{
	private static readonly (string Short, string Long) Unknown = ("??", "Unknown");

	private readonly ILogger _logger;
	private readonly Lazy<DatabaseReader?> _reader;

	// Keyed by player slot: available even before Steam authorization completes and
	// evicted on that slot's disconnect, so an entry can never outlive its player.
	private readonly ConcurrentDictionary<int, (string Short, string Long)> _cache = new();

	public GeoIpService(string moduleDirectory, ILogger logger)
	{
		_logger = logger;
		var databasePath = Path.Combine(moduleDirectory, "GeoLite2-Country.mmdb");
		_reader = new Lazy<DatabaseReader?>(() => OpenReader(databasePath),
			LazyThreadSafetyMode.ExecutionAndPublication);

		// Warm up off the game thread: the reader constructor parses the ~9 MB database,
		// which must not happen inline on the first join broadcast.
		_ = Task.Run(() => _reader.Value);
	}

	public (string Short, string Long) Resolve(CCSPlayerController controller)
	{
		var slot = controller.Slot;
		if (_cache.TryGetValue(slot, out var cached))
			return cached;

		var result = Lookup(controller.IpAddress?.Split(':')[0]);
		_cache[slot] = result;
		return result;
	}

	public void Evict(int slot) => _cache.TryRemove(slot, out _);

	private DatabaseReader? OpenReader(string databasePath)
	{
		try
		{
			if (File.Exists(databasePath))
				return new DatabaseReader(databasePath);

			_logger.LogWarning("GeoLite2-Country.mmdb not found next to Nexus.Core.dll — country placeholders resolve to Unknown");
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Failed to open GeoLite2-Country.mmdb");
		}

		return null;
	}

	private (string Short, string Long) Lookup(string? ipAddress)
	{
		if (string.IsNullOrEmpty(ipAddress) || _reader.Value is not { } reader)
			return Unknown;

		try
		{
			var response = reader.Country(ipAddress);
			return (response.Country.IsoCode ?? "??", response.Country.Name ?? "Unknown");
		}
		catch (AddressNotFoundException)
		{
			// Private/unroutable addresses — expected, not an error.
			return Unknown;
		}
		catch (Exception ex)
		{
			_logger.LogWarning("GeoIP lookup for {Ip} failed: {Error}", ipAddress, ex.Message);
			return Unknown;
		}
	}

	public void Dispose()
	{
		if (_reader.IsValueCreated)
			_reader.Value?.Dispose();
	}
}
