// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using System.Data.Common;

namespace Nexus.API;

/// <summary>
/// Nexus module contract. A module registers with the core explicitly (no stack-trace magic)
/// and gets orchestrated load/save of player data: the core opens the connections,
/// batches saves into transactions and invokes these methods on a background thread.
/// </summary>
public interface INexusModule
{
	/// <summary>Unique module identifier (e.g. "ranks"). Only [a-z0-9_-].</summary>
	string ModuleId { get; }

	/// <summary>
	/// Load the player's data from the database into the module's own cache.
	/// Called on a background thread with an open connection. Do not touch game entities!
	/// </summary>
	Task LoadPlayerAsync(INexusPlayer player, DbConnection connection);

	/// <summary>
	/// Save the player's data. Called on a background thread when the player is marked
	/// MarkDirty(ModuleId), inside a transaction shared with other modules.
	/// </summary>
	Task SavePlayerAsync(INexusPlayer player, DbConnection connection, DbTransaction transaction);

	/// <summary>
	/// The player is unloading (after the final save) — the module must evict it from its caches.
	/// Called on the main thread.
	/// </summary>
	void OnPlayerUnloaded(INexusPlayer player);

	/// <summary>
	/// The verdict on this player's save. The transaction is shared with the other modules
	/// and with the core's own writes, so returning from SavePlayerAsync without throwing
	/// does NOT mean the rows landed: settings, nexus_players and the commit itself still
	/// come after, and any of them failing rolls the module's rows back too.
	///
	/// A module that drains in-memory state while saving (incremental deltas) must hold it
	/// until this call: put it back when committed is false, and the retry — which re-runs
	/// SavePlayerAsync — writes it again. Dropping it in SavePlayerAsync loses it for good.
	/// Modules that write absolute values have nothing to do here.
	///
	/// True is also reported when the commit's own outcome is unknown (the connection died
	/// while committing): the rows may have landed, so re-sending them on a retry could
	/// count them twice. For additive data, dropping a batch that in fact rolled back loses
	/// a few increments; re-sending one that in fact committed corrupts the totals — the
	/// core picks the recoverable direction.
	///
	/// Fires for every module the save covered, including ones whose SavePlayerAsync never
	/// ran this attempt (an earlier module threw first) — so undo only what this save
	/// actually took, tracked by the module itself, rather than assuming it was called.
	///
	/// Called on a background thread, after the commit or the rollback.
	/// </summary>
	void OnSaveFinished(INexusPlayer player, bool committed) { }
}
