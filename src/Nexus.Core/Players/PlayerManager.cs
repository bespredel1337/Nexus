// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using System.Collections.Concurrent;
using System.Text.Json;
using CounterStrikeSharp.API;
using Dapper;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using Nexus.API;
using Nexus.Core.Database;

namespace Nexus.Core.Players;

/// <summary>
/// Player lifecycle: load on authorize, in-memory cache, dirty-flag flushes, final save.
/// All database access happens on background threads; module events fire on the main thread.
/// </summary>
public sealed class PlayerManager
{
	private readonly DatabaseService _db;
	private readonly ILogger _logger;
	private readonly ConcurrentDictionary<ulong, NexusPlayer> _players = new();
	private readonly List<INexusModule> _modules = [];
	private readonly object _modulesLock = new();

	public event Action<INexusPlayer>? PlayerLoaded;
	public event Action<INexusPlayer>? PlayerUnloaded;

	// Save diagnostics for css_nexus_status. Written from background threads under _statsLock.
	private readonly object _statsLock = new();
	private DateTime? _lastSaveOkUtc;
	private DateTime? _lastSaveErrorUtc;
	private string? _lastSaveError;
	private long _savesOk;
	private long _savesFailed;

	public (DateTime? LastOkUtc, DateTime? LastErrorUtc, string? LastError, long Ok, long Failed) SaveStats
	{
		get
		{
			lock (_statsLock)
				return (_lastSaveOkUtc, _lastSaveErrorUtc, _lastSaveError, _savesOk, _savesFailed);
		}
	}

	public int DirtyCount => _players.Values.Count(p => !p.DirtyModules.IsEmpty || p.SettingsDirty);

	public IReadOnlyList<string> ModuleIds
	{
		get
		{
			lock (_modulesLock)
				return _modules.Select(m => m.ModuleId).ToArray();
		}
	}

	public PlayerManager(DatabaseService db, ILogger logger)
	{
		_db = db;
		_logger = logger;
	}

	// Snapshot cache: Players is read from OnTick 64 times/sec — without the cache that is
	// an array allocation per tick. Invalidated on connect/disconnect.
	private volatile INexusPlayer[]? _playersSnapshot;

	public IReadOnlyCollection<INexusPlayer> Players => _playersSnapshot ??= [.. _players.Values];

	public NexusPlayer? Get(ulong steamId) => _players.GetValueOrDefault(steamId);

	public NexusPlayer? GetBySlot(int slot) =>
		_players.Values.FirstOrDefault(p => p.Slot == slot && !p.Disconnected);

	private INexusModule[] ModulesSnapshot()
	{
		lock (_modulesLock)
			return [.. _modules];
	}

	public void AddModule(INexusModule module)
	{
		lock (_modulesLock)
		{
			if (_modules.Any(m => m.ModuleId == module.ModuleId))
				throw new InvalidOperationException($"Module '{module.ModuleId}' is already registered.");
			_modules.Add(module);
		}

		// Late load of the module's data for players already connected (module hot-reload).
		foreach (var player in _players.Values.Where(p => p.IsLoaded))
		{
			var target = player;
			_ = Task.Run(async () =>
			{
				try
				{
					await target.IoLock.WaitAsync();
					try
					{
						await using var connection = await _db.OpenAsync();
						await module.LoadPlayerAsync(target, connection);
						target.LoadedModules[module.ModuleId] = 1;
					}
					finally
					{
						target.IoLock.Release();
					}
				}
				catch (Exception ex)
				{
					_logger.LogError(ex, "Late load of module {Module} failed for {SteamId}", module.ModuleId, target.SteamId);
				}
			});
		}
	}

	public void RemoveModule(INexusModule module)
	{
		lock (_modulesLock)
			_modules.Remove(module);

		// Its per-player caches die with the module instance (plugin unload/hot-reload). Drop the
		// loaded marks so a re-registered instance must re-load before its data may be saved —
		// otherwise a stale mark would let the back-fill window persist an empty placeholder.
		foreach (var player in _players.Values)
			player.LoadedModules.TryRemove(module.ModuleId, out _);
	}

	// ---------------------------------------------------------------- connect

	public void OnAuthorized(int slot, ulong steamId, bool quietLoad = false)
	{
		var controller = Utilities.GetPlayerFromSlot(slot);
		if (controller is not { IsValid: true } || controller.IsBot || controller.IsHLTV)
			return;

		if (_players.ContainsKey(steamId))
			return;

		var player = new NexusPlayer(steamId, slot, TrimName(controller.PlayerName)) { QuietLoad = quietLoad };
		_players[steamId] = player;
		_playersSnapshot = null;

		_ = Task.Run(() => LoadAsync(player));
	}

	private async Task LoadAsync(NexusPlayer player)
	{
		try
		{
			await player.IoLock.WaitAsync();
			try
			{
				await using var connection = await _db.OpenAsync();

				await connection.ExecuteAsync("""
					INSERT INTO nexus_players (steam_id, name)
					VALUES (@SteamId, @Name)
					ON DUPLICATE KEY UPDATE name = VALUES(name), last_seen = CURRENT_TIMESTAMP
					""", new { player.SteamId, player.Name });

				var settingsJson = await connection.QuerySingleOrDefaultAsync<string>(
					"SELECT data FROM nexus_settings WHERE steam_id = @SteamId", new { player.SteamId });

				if (!string.IsNullOrEmpty(settingsJson))
				{
					var parsed = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(settingsJson);
					if (parsed != null)
						foreach (var (key, value) in parsed)
							player.Settings[key] = value;
				}

				foreach (var module in ModulesSnapshot())
				{
					await module.LoadPlayerAsync(player, connection);
					player.LoadedModules[module.ModuleId] = 1;
				}
			}
			finally
			{
				player.IoLock.Release();
			}

			Server.NextWorldUpdate(() =>
			{
				if (player.Disconnected)
				{
					// Left during the load: evict whatever the load already put into module
					// caches (unless a new session with the same SteamID has appeared).
					if (!_players.ContainsKey(player.SteamId))
					{
						foreach (var module in ModulesSnapshot())
						{
							try
							{
								module.OnPlayerUnloaded(player);
							}
							catch (Exception ex)
							{
								_logger.LogError(ex, "OnPlayerUnloaded (mid-load disconnect) failed in {Module}", module.ModuleId);
							}
						}
					}
					return;
				}

				player.IsLoaded = true;
				SafeEvent.Invoke(PlayerLoaded, player, nameof(PlayerLoaded), _logger);
			});
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Failed to load player {SteamId}; retrying in 10s", player.SteamId);
			await Task.Delay(TimeSpan.FromSeconds(10));
			if (!player.Disconnected)
				await LoadAsync(player);
		}
	}

	// ------------------------------------------------------------- disconnect

	public void OnDisconnect(int slot)
	{
		var player = GetBySlot(slot);
		if (player == null)
			return;

		// The name may have changed; the controller is still alive at this point.
		var controller = player.Controller;
		if (controller != null)
			player.Name = TrimName(controller.PlayerName);

		if (player.IsLoaded)
			SafeEvent.Invoke(PlayerUnloaded, player, nameof(PlayerUnloaded), _logger);

		player.Disconnected = true;
		_players.TryRemove(player.SteamId, out _);
		_playersSnapshot = null;

		var modules = ModulesSnapshot();
		_ = Task.Run(async () =>
		{
			// Final save: persist all modules regardless of dirty flags.
			await SavePlayerAsync(player, modules, force: true);

			Server.NextWorldUpdate(() =>
			{
				// Fast reconnect: a new session of the same SteamID has already loaded
				// its data — its cache must not be evicted.
				if (_players.ContainsKey(player.SteamId))
					return;

				foreach (var module in modules)
				{
					try
					{
						module.OnPlayerUnloaded(player);
					}
					catch (Exception ex)
					{
						_logger.LogError(ex, "OnPlayerUnloaded failed in module {Module}", module.ModuleId);
					}
				}
			});
		});
	}

	// ------------------------------------------------------------------ save

	/// <summary>
	/// Save all players with pending changes: one background task, players processed
	/// sequentially (pooled connections are reused instead of N parallel connects).
	/// </summary>
	public void FlushDirty(bool force = false) => _ = FlushAsync(force);

	/// <summary>Same as FlushDirty, but the returned task completes when every save has finished.</summary>
	public Task FlushAsync(bool force = false)
	{
		var modules = ModulesSnapshot();
		var targets = _players.Values
			.Where(p => p.IsLoaded && (force || !p.DirtyModules.IsEmpty || p.SettingsDirty))
			.ToArray();

		if (targets.Length == 0)
			return Task.CompletedTask;

		return Task.Run(async () =>
		{
			foreach (var target in targets)
				await SavePlayerAsync(target, modules, force);
		});
	}

	private async Task SavePlayerAsync(NexusPlayer player, INexusModule[] modules, bool force)
	{
		if (!player.IsLoaded)
			return;

		try
		{
			await player.IoLock.WaitAsync();
			try
			{
				var dirtyIds = force
					? modules.Select(m => m.ModuleId).ToHashSet()
					: player.DirtyModules.Keys.ToHashSet();

				// Never save a module whose per-player data has not finished loading (hot-reload
				// back-fill window): its cache may hold an empty placeholder that would overwrite
				// real DB data. Its dirty flag is left untouched below, so it flushes once loaded.
				dirtyIds.RemoveWhere(id => !player.LoadedModules.ContainsKey(id));

				var saveSettings = force || player.SettingsDirty;

				if (dirtyIds.Count == 0 && !saveSettings)
					return;

				// Clear the flags before the save; restore them on failure.
				foreach (var id in dirtyIds)
					player.DirtyModules.TryRemove(id, out _);
				player.SettingsDirty = false;

				try
				{
					// Transient DB failures (connection blip, deadlock, timeout) are retried
					// with backoff; the data stays in memory the whole time either way.
					const int maxAttempts = 3;
					for (var attempt = 1; ; attempt++)
					{
						try
						{
							await SaveToDatabaseAsync(player, modules, dirtyIds, saveSettings);
						}
						catch (Exception ex)
						{
							// The transaction rolled back, including the rows the modules
							// wrote. Tell them before anything else: a retry re-runs
							// SavePlayerAsync, and modules holding drained deltas must get
							// them back first or the retry writes an empty set.
							//
							// Except when the commit itself failed: the server may have
							// applied the transaction even though no acknowledgement came
							// back, and restoring + re-sending additive deltas would then
							// count them twice. That in-doubt window is reported as
							// committed — losing a batch that in fact rolled back is
							// recoverable noise, doubling one that landed is permanent.
							var inDoubt = ex is InDoubtCommitException;
							NotifySaveFinished(player, modules, dirtyIds, committed: inDoubt);

							var cause = inDoubt ? ex.InnerException! : ex;
							if (attempt >= maxAttempts || !IsTransient(cause))
								throw;

							_logger.LogWarning(
								"Save of {SteamId} failed (attempt {Attempt}/{Max}): {Error} — retrying",
								player.SteamId, attempt, maxAttempts, cause.Message);
							await Task.Delay(TimeSpan.FromSeconds(attempt * 2));
							continue;
						}

						// Outside the try on purpose: in there, a throw from the success
						// notification would land in the catch above and be reported to the
						// modules as a rollback — putting already-committed deltas back.
						NotifySaveFinished(player, modules, dirtyIds, committed: true);
						break;
					}

					lock (_statsLock)
					{
						_lastSaveOkUtc = DateTime.UtcNow;
						_savesOk++;
					}
				}
				catch (Exception ex)
				{
					foreach (var id in dirtyIds)
						player.DirtyModules.TryAdd(id, 0);
					player.SettingsDirty = player.SettingsDirty || saveSettings;

					lock (_statsLock)
					{
						_lastSaveErrorUtc = DateTime.UtcNow;
						_lastSaveError = ex.Message;
						_savesFailed++;
					}
					throw;
				}
			}
			finally
			{
				player.IoLock.Release();
			}
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Failed to save player {SteamId}", player.SteamId);
		}
	}

	/// <summary>
	/// Hand the transaction's verdict to every module that took part in this save.
	/// One module throwing here must not rob the others of theirs — a swallowed rollback
	/// notice costs data (see INexusModule.OnSaveFinished).
	/// </summary>
	private void NotifySaveFinished(
		NexusPlayer player, INexusModule[] modules, HashSet<string> dirtyIds, bool committed)
	{
		foreach (var module in modules)
		{
			if (!dirtyIds.Contains(module.ModuleId))
				continue;

			try
			{
				module.OnSaveFinished(player, committed);
			}
			catch (Exception ex)
			{
				_logger.LogError(ex, "OnSaveFinished(committed: {Committed}) failed in {Module}",
					committed, module.ModuleId);
			}
		}
	}

	private async Task SaveToDatabaseAsync(
		NexusPlayer player, INexusModule[] modules, HashSet<string> dirtyIds, bool saveSettings)
	{
		await using var connection = await _db.OpenAsync();
		await using var transaction = await connection.BeginTransactionAsync();

		foreach (var module in modules)
		{
			if (dirtyIds.Contains(module.ModuleId))
				await module.SavePlayerAsync(player, connection, transaction);
		}

		if (saveSettings)
		{
			var json = JsonSerializer.Serialize(
				player.Settings.ToDictionary(kv => kv.Key, kv => kv.Value));

			await connection.ExecuteAsync("""
				INSERT INTO nexus_settings (steam_id, data) VALUES (@SteamId, @Json)
				ON DUPLICATE KEY UPDATE data = VALUES(data)
				""", new { player.SteamId, Json = json }, transaction);
		}

		await connection.ExecuteAsync(
			"UPDATE nexus_players SET name = @Name, last_seen = CURRENT_TIMESTAMP WHERE steam_id = @SteamId",
			new { player.Name, player.SteamId }, transaction);

		try
		{
			await transaction.CommitAsync();
		}
		catch (MySqlException ex) when (ex.ErrorCode is MySqlErrorCode.LockDeadlock or MySqlErrorCode.LockWaitTimeout)
		{
			// The server answered the COMMIT with an error: the transaction is definitely
			// rolled back, so the normal restore-and-retry path applies.
			throw;
		}
		catch (Exception ex)
		{
			throw new InDoubtCommitException(ex);
		}
	}

	/// <summary>
	/// The commit call failed without the server reporting a verdict: the transaction may
	/// have been applied even though no acknowledgement arrived (e.g. the connection died
	/// while waiting for the OK packet). Everything thrown before the commit — and every
	/// error the server itself returns for it — is a certain rollback; only this window
	/// is ambiguous.
	/// </summary>
	private sealed class InDoubtCommitException(Exception inner)
		: Exception($"Commit outcome unknown: {inner.Message}", inner);

	private static bool IsTransient(Exception ex) => ex switch
	{
		MySqlException mysql => mysql.IsTransient || mysql.ErrorCode == MySqlErrorCode.UnableToConnectToHost,
		TimeoutException or System.IO.IOException => true,
		_ => false,
	};

	/// <summary>
	/// Re-read every loaded player's module data from the database into the in-memory
	/// caches (used after an external data import, e.g. the Zenith migration).
	/// </summary>
	public Task ReloadLoadedPlayersAsync()
	{
		var modules = ModulesSnapshot();
		var targets = _players.Values.Where(p => p.IsLoaded).ToArray();

		if (targets.Length == 0 || modules.Length == 0)
			return Task.CompletedTask;

		return Task.Run(async () =>
		{
			foreach (var target in targets)
			{
				try
				{
					await target.IoLock.WaitAsync();
					try
					{
						await using var connection = await _db.OpenAsync();
						foreach (var module in modules)
						{
							await module.LoadPlayerAsync(target, connection);
							target.LoadedModules[module.ModuleId] = 1;
						}
					}
					finally
					{
						target.IoLock.Release();
					}
				}
				catch (Exception ex)
				{
					_logger.LogError(ex, "Reload of player {SteamId} failed", target.SteamId);
				}
			}
		});
	}

	/// <summary>Synchronous save of everyone — only on core unload / season rotation.</summary>
	public void SaveAllBlocking(TimeSpan timeout)
	{
		var modules = ModulesSnapshot();
		var tasks = _players.Values
			.Where(p => p.IsLoaded)
			.Select(p => SavePlayerAsync(p, modules, force: true))
			.ToArray();

		try
		{
			Task.WaitAll(tasks, timeout);
		}
		catch (AggregateException ex)
		{
			_logger.LogError(ex, "SaveAllBlocking finished with errors");
		}
	}

	/// <summary>nexus_players.name is VARCHAR(128): without trimming a crafted name breaks the INSERT (strict mode).</summary>
	private static string TrimName(string name) =>
		name.Length <= 128 ? name : name[..128];
}
