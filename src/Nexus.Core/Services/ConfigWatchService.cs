// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using System.Threading;
using CounterStrikeSharp.API;
using Microsoft.Extensions.Logging;

namespace Nexus.Core.Services;

/// <summary>
/// Watches the whole plugin config tree with a single FileSystemWatcher and routes each
/// change to whoever subscribed to that file. Modules reach this through
/// INexusCoreApi.WatchConfigFile / NexusPluginBase.WatchConfig.
///
/// Two details the OS forces on us. A single save raises several events (editors truncate
/// then write), and an atomic save writes a temp file and renames it — which raises only
/// Renamed, and only when NotifyFilters.FileName is on. So: watch names as well as
/// contents, subscribe to Renamed too, and debounce per file.
///
/// Callbacks run on the game main thread, so subscribers may touch game state directly.
/// </summary>
public sealed class ConfigWatchService : IDisposable
{
	private const int DebounceMs = 500;

	private readonly ILogger _logger;
	private readonly object _lock = new();

	/// <summary>Full config path -> callbacks waiting on that file.</summary>
	private readonly Dictionary<string, List<Action>> _subscribers = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>Paths touched since the debounce timer was last armed.</summary>
	private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);

	private readonly System.Threading.Timer _debounce;
	private FileSystemWatcher? _watcher;
	private bool _disposed;

	public ConfigWatchService(ILogger logger)
	{
		_logger = logger;
		_debounce = new System.Threading.Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
	}

	/// <summary>
	/// Start watching configRoot (…/configs/plugins) and everything under it.
	/// Failing to watch is never fatal: auto-reload is a convenience, the server runs fine
	/// without it (some filesystems — network mounts, odd containers — have no inotify).
	/// </summary>
	public void Start(string configRoot)
	{
		try
		{
			_watcher = new FileSystemWatcher(configRoot, "*.json")
			{
				NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
				IncludeSubdirectories = true,
			};

			_watcher.Changed += OnFileEvent;
			_watcher.Created += OnFileEvent;
			_watcher.Renamed += OnFileEvent;
			_watcher.EnableRaisingEvents = true;

			_logger.LogInformation("Config auto-reload is watching {Root}", configRoot);
		}
		catch (Exception ex)
		{
			_logger.LogWarning(ex, "Config auto-reload is unavailable for {Root}", configRoot);
			_watcher = null;
		}
	}

	public IDisposable Subscribe(string path, Action onChanged)
	{
		var full = Path.GetFullPath(path);
		lock (_lock)
		{
			// One file, many subscribers: keeping a single callback per path would let a
			// second subscriber silently displace the first, and the first one's Dispose
			// would then unhook the second. Each subscription owns only its own entry.
			if (!_subscribers.TryGetValue(full, out var list))
				_subscribers[full] = list = [];

			list.Add(onChanged);
		}

		return new Subscription(this, full, onChanged);
	}

	private void OnFileEvent(object sender, FileSystemEventArgs e)
	{
		lock (_lock)
		{
			if (_disposed)
				return;

			// Only bother with files somebody actually asked about — the config tree also
			// holds other plugins' files.
			var full = Path.GetFullPath(e.FullPath);
			if (!_subscribers.ContainsKey(full))
				return;

			_pending.Add(full);
			_debounce.Change(DebounceMs, Timeout.Infinite);
		}
	}

	/// <summary>Debounce elapsed: hand every touched file to its subscribers, on the main thread.</summary>
	private void Flush()
	{
		var due = new List<(string Path, Action Callback)>();
		lock (_lock)
		{
			if (_disposed)
				return;

			foreach (var path in _pending)
			{
				if (_subscribers.TryGetValue(path, out var callbacks))
					due.AddRange(callbacks.Select(c => (path, c)));
			}

			_pending.Clear();
		}

		if (due.Count == 0)
			return;

		Server.NextWorldUpdate(() =>
		{
			foreach (var (path, callback) in due)
			{
				// The subscriber may have unloaded while the debounce was running.
				lock (_lock)
				{
					if (_disposed || !_subscribers.TryGetValue(path, out var live) || !live.Contains(callback))
						continue;
				}

				try
				{
					callback();
				}
				catch (Exception ex)
				{
					_logger.LogError(ex, "Config reload callback failed for {File}", Path.GetFileName(path));
				}
			}
		});
	}

	public void Dispose()
	{
		lock (_lock)
		{
			if (_disposed)
				return;

			_disposed = true;
			_subscribers.Clear();
			_pending.Clear();
		}

		if (_watcher != null)
		{
			_watcher.EnableRaisingEvents = false;
			_watcher.Changed -= OnFileEvent;
			_watcher.Created -= OnFileEvent;
			_watcher.Renamed -= OnFileEvent;
			_watcher.Dispose();
			_watcher = null;
		}

		_debounce.Dispose();
	}

	private sealed class Subscription(ConfigWatchService service, string path, Action callback) : IDisposable
	{
		public void Dispose()
		{
			lock (service._lock)
			{
				if (!service._subscribers.TryGetValue(path, out var callbacks))
					return;

				callbacks.Remove(callback);
				if (callbacks.Count == 0)
					service._subscribers.Remove(path);
			}
		}
	}
}
