// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using CounterStrikeSharp.API.Core;

namespace Nexus.API;

/// <summary>
/// Public API of the Nexus VIP module, available via
/// PluginCapability&lt;INexusVipApi&gt;(NexusCapabilities.Vip).
/// Main thread only unless stated otherwise.
/// </summary>
public interface INexusVipApi
{
	/// <summary>Group names defined in the VIP config.</summary>
	IReadOnlyCollection<string> Groups { get; }

	/// <summary>true while the player holds a VIP that has not expired.</summary>
	bool IsVip(CCSPlayerController? player);

	/// <summary>The player's VIP group, or null when they are not a VIP.</summary>
	string? GetGroup(CCSPlayerController? player);

	/// <summary>When the player's VIP expires (UTC); null for permanent or non-VIP.</summary>
	DateTime? GetExpiry(CCSPlayerController? player);

	/// <summary>true when the player's group grants the feature (a false/empty value does not count).</summary>
	bool HasFeature(CCSPlayerController? player, string featureId);

	/// <summary>
	/// Access state of the feature: NoAccess when the group does not grant it, otherwise
	/// the player's toggle (non-toggle features are always Enabled once granted).
	/// </summary>
	VipFeatureState GetFeatureState(CCSPlayerController? player, string featureId);

	/// <summary>Set the toggle state of a granted feature; persisted with the player's settings.</summary>
	void SetFeatureState(CCSPlayerController? player, string featureId, VipFeatureState state);

	/// <summary>
	/// The value the player's group assigns to the feature, e.g. 2 for "healthshot": 2.
	/// Never throws: returns false with value = default when the group does not grant the
	/// feature or the configured value does not fit T (the mismatch is logged once).
	/// </summary>
	bool TryGetFeatureValue<T>(CCSPlayerController? player, string featureId, out T value);

	/// <summary>
	/// Register a feature. Dispose the handle to remove it (mandatory in the owner's Unload).
	/// The VIP module registers its built-in features through the same path.
	/// </summary>
	IDisposable RegisterFeature(NexusVipFeature feature);

	/// <summary>
	/// Grant or replace VIP, online or not. minutes = 0 means permanent.
	/// Writes to the database in the background; the caches update when it lands.
	/// </summary>
	void Grant(ulong steamId, string playerName, string group, int minutes, CCSPlayerController? admin = null);

	/// <summary>Remove VIP, online or not. Background write, as with Grant.</summary>
	void Remove(ulong steamId, CCSPlayerController? admin = null);
}

/// <summary>Access state of a VIP feature for one player.</summary>
public enum VipFeatureState
{
	/// <summary>The player is not a VIP, or their group does not grant the feature.</summary>
	NoAccess,

	/// <summary>Granted and switched on.</summary>
	Enabled,

	/// <summary>Granted, switched off by the player in the VIP menu.</summary>
	Disabled,
}

/// <summary>How a feature appears in the VIP menu.</summary>
public enum VipFeatureType
{
	/// <summary>Player-switchable; the state persists across sessions in nexus_settings.</summary>
	Toggle,

	/// <summary>Menu entry that performs an action instead of switching (e.g. respawn).</summary>
	Selectable,

	/// <summary>Always on while granted; not listed in the menu.</summary>
	Hidden,
}

/// <summary>
/// Base class of a VIP feature. Hook game events in the constructor and gate every effect
/// on <see cref="IsActiveFor"/> — it stays false while the player has no VIP, lacks the
/// feature, has switched it off, or the VIP module is not attached to the core.
/// </summary>
public abstract class NexusVipFeature
{
	protected NexusVipFeature(INexusVipApi vip) => Vip = vip;

	/// <summary>Config key of the feature inside a group's "Features" section.</summary>
	public abstract string Id { get; }

	/// <summary>Menu behaviour; Toggle by default.</summary>
	public virtual VipFeatureType Type => VipFeatureType.Toggle;

	protected INexusVipApi Vip { get; }

	/// <summary>The single gate a feature's effects belong behind.</summary>
	public bool IsActiveFor(CCSPlayerController? player) =>
		Vip.GetFeatureState(player, Id) == VipFeatureState.Enabled;

	/// <summary>The player's configured value for this feature (see TryGetFeatureValue).</summary>
	protected bool TryGetValue<T>(CCSPlayerController? player, out T value) =>
		Vip.TryGetFeatureValue(player, Id, out value);

	/// <summary>The player spawned; fired after the config's SpawnDelaySeconds, VIPs only.</summary>
	public virtual void OnSpawn(CCSPlayerController player) { }

	/// <summary>The player's VIP data is loaded, or VIP was just granted to them.</summary>
	public virtual void OnVipLoaded(CCSPlayerController player, string group) { }

	/// <summary>The player's VIP was removed or expired while they were online.</summary>
	public virtual void OnVipRemoved(CCSPlayerController player, string group) { }

	/// <summary>
	/// The player picked this feature in the VIP menu. For Toggle features state is the
	/// new state (already stored); for Selectable ones it is the current state.
	/// </summary>
	public virtual void OnMenuSelect(CCSPlayerController player, VipFeatureState state) { }

	/// <summary>
	/// The player left; drop any per-slot state. Slots are reused by the next player to
	/// connect, so state kept by slot must be cleared here.
	/// </summary>
	public virtual void OnPlayerDisconnected(int slot) { }

	/// <summary>
	/// The feature was unregistered — the owner is unloading, or the VIP module detached
	/// from the core. Game hooks installed in the constructor outlive this call, so any
	/// cached "this player has the perk" state must be dropped here: acting on it after
	/// unregistration hands out the perk for free.
	/// </summary>
	public virtual void OnUnregistered() { }
}
