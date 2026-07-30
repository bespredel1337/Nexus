// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)

using CounterStrikeSharp.API.Core.Capabilities;

namespace Nexus.API;

/// <summary>
/// Publishes the live Nexus APIs to consumers and keeps the capability lookup honest across
/// plugin reloads.
///
/// CounterStrikeSharp capability providers are append-only: RegisterPluginCapability can only
/// add a provider, there is no way to withdraw one, and PluginCapability.Get() hands out the
/// FIRST provider ever registered. A plugin that registers its own instance therefore keeps
/// serving the dead one after a reload — modules silently attach to an unloaded core (no
/// listeners, stale player data) while the live core reports nothing attached at all.
///
/// This locator lives in the shared Nexus.API assembly, which outlives plugin reloads, so each
/// capability is registered exactly once with a provider that resolves through it. Publishing
/// swaps the target and tells consumers to (re-)attach; withdrawing leaves the capability
/// returning null, which every consumer already treats as "core missing".
/// </summary>
public static class NexusCore
{
	private static bool _coreCapabilityRegistered;
	private static bool _vipCapabilityRegistered;

	/// <summary>The core that is loaded right now, or null while none is.</summary>
	public static INexusCoreApi? Current { get; private set; }

	/// <summary>The Vip API that is loaded right now, or null (the module is optional).</summary>
	public static INexusVipApi? CurrentVip { get; private set; }

	/// <summary>
	/// A core became available: on its first load, and again after every reload. Consumers
	/// attach from here, which is what makes plugin load order — and reloading the core on a
	/// live server — a non-issue. Handlers must unsubscribe when their plugin unloads: this
	/// event lives in the shared assembly and would otherwise keep dead instances alive.
	/// </summary>
	public static event Action<INexusCoreApi>? CoreAvailable;

	/// <summary>Called by Nexus.Core as it loads.</summary>
	public static void PublishCore(INexusCoreApi api)
	{
		if (!_coreCapabilityRegistered)
		{
			Capabilities.RegisterPluginCapability(
				new PluginCapability<INexusCoreApi>(NexusCapabilities.Core), () => Current!);
			_coreCapabilityRegistered = true;
		}

		Current = api;

		// Per-subscriber isolation: one consumer throwing on attach must not rob the rest of
		// theirs. Consumers log their own failures (see NexusPluginBase.AttachToCore).
		foreach (var handler in CoreAvailable?.GetInvocationList() ?? [])
		{
			try
			{
				((Action<INexusCoreApi>)handler)(api);
			}
			catch
			{
				// Ignored on purpose — see above.
			}
		}
	}

	/// <summary>
	/// Called by Nexus.Core as it unloads, after CoreUnloading has been raised so consumers
	/// detach first. Ignores a stale instance: a reload publishes the new core before the old
	/// one is torn down in some orders.
	/// </summary>
	public static void WithdrawCore(INexusCoreApi api)
	{
		if (ReferenceEquals(Current, api))
			Current = null;
	}

	/// <summary>Called by Nexus.Vip as it loads.</summary>
	public static void PublishVip(INexusVipApi api)
	{
		if (!_vipCapabilityRegistered)
		{
			Capabilities.RegisterPluginCapability(
				new PluginCapability<INexusVipApi>(NexusCapabilities.Vip), () => CurrentVip!);
			_vipCapabilityRegistered = true;
		}

		CurrentVip = api;
	}

	/// <summary>Called by Nexus.Vip as it unloads.</summary>
	public static void WithdrawVip(INexusVipApi api)
	{
		if (ReferenceEquals(CurrentVip, api))
			CurrentVip = null;
	}
}
