// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using Dapper;
using Microsoft.Extensions.Logging;
using Nexus.API;

namespace Nexus.Core.Database;

/// <summary>
/// Per-module versioned migrations: nexus_schema_version (module, version).
/// Each migration runs in its own transaction, strictly ordered by Version.
/// </summary>
public sealed class MigrationRunner
{
	private readonly DatabaseService _db;
	private readonly ILogger _logger;

	public MigrationRunner(DatabaseService db, ILogger logger)
	{
		_db = db;
		_logger = logger;
	}

	public void Run(string moduleId, IReadOnlyList<NexusMigration> migrations)
	{
		using var connection = _db.Open();

		connection.Execute("""
			CREATE TABLE IF NOT EXISTS nexus_schema_version (
				module     VARCHAR(64)  NOT NULL,
				version    INT          NOT NULL,
				name       VARCHAR(128) NOT NULL,
				applied_at DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP,
				PRIMARY KEY (module, version)
			) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
			""");

		var applied = connection.Query<int>(
			"SELECT version FROM nexus_schema_version WHERE module = @moduleId",
			new { moduleId }).ToHashSet();

		foreach (var migration in migrations.OrderBy(m => m.Version))
		{
			if (applied.Contains(migration.Version))
				continue;

			_logger.LogInformation("[{Module}] applying migration {Version}: {Name}",
				moduleId, migration.Version, migration.Name);

			using var tx = connection.BeginTransaction();
			try
			{
				connection.Execute(migration.Sql, transaction: tx);
				connection.Execute(
					"INSERT INTO nexus_schema_version (module, version, name) VALUES (@moduleId, @Version, @Name)",
					new { moduleId, migration.Version, migration.Name }, tx);
				tx.Commit();
			}
			catch
			{
				tx.Rollback();
				_logger.LogError("[{Module}] migration {Version} failed — rolled back", moduleId, migration.Version);
				throw;
			}
		}
	}
}
