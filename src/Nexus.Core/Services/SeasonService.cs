// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using Dapper;
using Microsoft.Extensions.Logging;
using Nexus.Core.Database;

namespace Nexus.Core.Services;

/// <summary>
/// Seasons: the current one is the nexus_seasons row with ended_at IS NULL.
/// Auto-rotation by configured length; the archive is simply the modules' rows with old season ids.
/// </summary>
public sealed class SeasonService
{
	private readonly DatabaseService _db;
	private readonly ILogger _logger;

	/// <summary>Invoked right before rotation: force-saves all data of the old season.</summary>
	public Action? BeforeRotate;

	public int CurrentSeasonId { get; private set; }
	public string CurrentSeasonName { get; private set; } = "";
	public DateTime CurrentSeasonStartedAt { get; private set; }

	/// <summary>Fired from a background thread! Subscribers marshal to the main thread themselves.</summary>
	public event Action<int>? SeasonChangedBackground;

	public SeasonService(DatabaseService db, ILogger logger)
	{
		_db = db;
		_logger = logger;
	}

	/// <summary>Synchronous init on core load: find or create the current season.</summary>
	public void Initialize(SeasonsConfig config)
	{
		using var connection = _db.Open();

		// The age comes from MySQL, not from comparing started_at to our clock: the column
		// defaults to CURRENT_TIMESTAMP, which is the database's local time, while we think
		// in UTC. Subtracting the age from UtcNow gives a start we can compare against, and
		// it stays right whatever timezone either machine is in.
		var current = connection.QuerySingleOrDefault<(int Id, string Name, long AgeSeconds)?>(
			"""
			SELECT id, name, TIMESTAMPDIFF(SECOND, started_at, NOW()) AS AgeSeconds
			FROM nexus_seasons WHERE ended_at IS NULL ORDER BY id DESC LIMIT 1
			""");

		if (current == null)
		{
			var count = connection.ExecuteScalar<int>("SELECT COUNT(*) FROM nexus_seasons");
			var name = string.Format(config.NameFormat, count + 1);
			var id = connection.ExecuteScalar<int>(
				"INSERT INTO nexus_seasons (name) VALUES (@name); SELECT LAST_INSERT_ID();", new { name });

			CurrentSeasonId = id;
			CurrentSeasonName = name;
			CurrentSeasonStartedAt = DateTime.UtcNow;
			_logger.LogInformation("Created season #{Id} '{Name}'", id, name);
		}
		else
		{
			CurrentSeasonId = current.Value.Id;
			CurrentSeasonName = current.Value.Name;
			CurrentSeasonStartedAt = DateTime.UtcNow.AddSeconds(-current.Value.AgeSeconds);
			_logger.LogInformation("Current season: #{Id} '{Name}'", CurrentSeasonId, CurrentSeasonName);
		}
	}

	/// <summary>Auto-rotation check (core timer, main thread; the rotation itself goes to a background thread).</summary>
	public void CheckRotation(SeasonsConfig config)
	{
		if (config.LengthDays <= 0)
			return;

		if (DateTime.UtcNow < CurrentSeasonStartedAt.AddDays(config.LengthDays))
			return;

		_ = Task.Run(() => Rotate(config.NameFormat));
	}

	/// <summary>End the current season and start a new one. Returns the new season id.</summary>
	public int Rotate(string nameFormat)
	{
		lock (this)
		{
			// The old season's final state must reach the database before the id changes.
			BeforeRotate?.Invoke();

			using var connection = _db.Open();
			using var tx = connection.BeginTransaction();

			connection.Execute(
				"UPDATE nexus_seasons SET ended_at = CURRENT_TIMESTAMP WHERE id = @Id",
				new { Id = CurrentSeasonId }, tx);

			var count = connection.ExecuteScalar<int>("SELECT COUNT(*) FROM nexus_seasons", transaction: tx);
			var name = string.Format(nameFormat, count + 1);
			var newId = connection.ExecuteScalar<int>(
				"INSERT INTO nexus_seasons (name) VALUES (@name); SELECT LAST_INSERT_ID();", new { name }, tx);

			tx.Commit();

			_logger.LogInformation("Season rotated: #{Old} -> #{New} '{Name}'", CurrentSeasonId, newId, name);

			CurrentSeasonId = newId;
			CurrentSeasonName = name;
			CurrentSeasonStartedAt = DateTime.UtcNow;

			SeasonChangedBackground?.Invoke(newId);
			return newId;
		}
	}
}
