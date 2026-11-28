// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using System.Threading;
using MySqlConnector;

namespace Nexus.Core.Database;

/// <summary>
/// Connection factory. Pooling is handled by MySqlConnector — a connection is created per operation.
/// </summary>
public sealed class DatabaseService
{
	public string ConnectionString { get; }

	public DatabaseService(DatabaseConfig config)
	{
		ConnectionString = new MySqlConnectionStringBuilder
		{
			Server = config.Host,
			Port = config.Port,
			UserID = config.Username,
			Password = config.Password,
			Database = config.Database,
			SslMode = Enum.TryParse<MySqlSslMode>(config.SslMode, true, out var ssl) ? ssl : MySqlSslMode.Preferred,
			CharacterSet = "utf8mb4",
			Pooling = true,
			MinimumPoolSize = 0,
			MaximumPoolSize = 20,
			ConnectionIdleTimeout = 30,
			DefaultCommandTimeout = 30,
		}.ConnectionString;
	}

	public async Task<MySqlConnection> OpenAsync(CancellationToken ct = default)
	{
		var connection = new MySqlConnection(ConnectionString);
		await connection.OpenAsync(ct);
		return connection;
	}

	public MySqlConnection Open()
	{
		var connection = new MySqlConnection(ConnectionString);
		connection.Open();
		return connection;
	}

	/// <summary>Round-trip time of a trivial query, ms (diagnostics). Throws when the database is down.</summary>
	public async Task<double> PingAsync()
	{
		var stopwatch = System.Diagnostics.Stopwatch.StartNew();
		await using var connection = await OpenAsync();
		await using var command = connection.CreateCommand();
		command.CommandText = "SELECT 1";
		await command.ExecuteScalarAsync();
		return stopwatch.Elapsed.TotalMilliseconds;
	}
}
