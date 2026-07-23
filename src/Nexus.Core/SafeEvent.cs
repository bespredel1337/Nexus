// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using Microsoft.Extensions.Logging;

namespace Nexus.Core;

/// <summary>
/// Per-subscriber event dispatch: core events fan out to independent modules, and one
/// subscriber throwing must not silently deprive the rest of the notification.
/// </summary>
internal static class SafeEvent
{
	internal static void Invoke<T>(Action<T>? handler, T arg, string eventName, ILogger logger)
	{
		if (handler is null)
			return;

		foreach (var callback in handler.GetInvocationList().Cast<Action<T>>())
		{
			try
			{
				callback(arg);
			}
			catch (Exception ex)
			{
				logger.LogError(ex, "{Event} subscriber threw", eventName);
			}
		}
	}
}
