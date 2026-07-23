// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using Microsoft.Extensions.Logging;
using Nexus.API;

namespace Nexus.Core.Services;

/// <summary>
/// Typed pub/sub between modules. Main thread only (no locking by design).
/// A handler subscribed to a base type also receives derived events, so
/// Subscribe&lt;NexusEvent&gt; acts as a catch-all.
/// </summary>
public sealed class EventBusService
{
	private sealed record Subscription(string OwnerId, Type EventType, Delegate Handler);

	private readonly ILogger _logger;
	private readonly List<Subscription> _subscriptions = [];

	public EventBusService(ILogger logger) => _logger = logger;

	public int SubscriptionCount => _subscriptions.Count;

	public IDisposable Subscribe<T>(string ownerId, Action<T> handler) where T : NexusEvent
	{
		var subscription = new Subscription(ownerId, typeof(T), handler);
		_subscriptions.Add(subscription);
		return new Unsubscriber(this, subscription);
	}

	public void UnsubscribeOwner(string ownerId) =>
		_subscriptions.RemoveAll(s => s.OwnerId == ownerId);

	public void Publish(NexusEvent nexusEvent)
	{
		// Snapshot: a handler may subscribe/unsubscribe while we iterate.
		foreach (var subscription in _subscriptions.ToArray())
		{
			if (!subscription.EventType.IsInstanceOfType(nexusEvent))
				continue;

			try
			{
				subscription.Handler.DynamicInvoke(nexusEvent);
			}
			catch (Exception ex)
			{
				_logger.LogError(ex.InnerException ?? ex,
					"Event handler of {Owner} threw on {Event}", subscription.OwnerId, nexusEvent.GetType().Name);
			}
		}
	}

	private sealed class Unsubscriber : IDisposable
	{
		private readonly EventBusService _bus;
		private readonly Subscription _subscription;

		public Unsubscriber(EventBusService bus, Subscription subscription)
		{
			_bus = bus;
			_subscription = subscription;
		}

		public void Dispose() => _bus._subscriptions.Remove(_subscription);
	}
}
