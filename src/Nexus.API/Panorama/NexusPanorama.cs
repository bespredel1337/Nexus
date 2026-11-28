// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using CounterStrikeSharp.API.Core;
using Nexus.API.Panorama.Internal;

namespace Nexus.API.Panorama;

/// <summary>
/// Drives Panorama <c>custom_hud_layout</c> panels — a real UI on the client, in place of the
/// center-HTML strings the game re-sends a hundred times a second.
///
/// <code>
/// _panorama = new NexusPanorama(this);
/// _panel = _panorama.Spawn("panorama/layout/custom_game/nexus_match_hud.vxml_c");
/// _panel.SetVariable("hud_timer", "1:23");
/// _panel.Show();
/// </code>
///
/// <para>The layout itself is not ours to send: it lives in a Workshop addon the server delivers
/// (MultiAddonManager), and this only names it. Note the <c>_c</c> in the path — the compiled
/// resource, not the authored .xml.</para>
///
/// <para>Writing into the layout is CounterStrikeSharp's own <c>CCSCustomHudLayout</c> API (1.0.374
/// and newer), so there is nothing here to re-derive after a CS2 update.</para>
///
/// <para>One instance per plugin. It registers the listeners that put panels back after a world
/// reset, so it needs the plugin those listeners belong to, and it must be disposed on unload.</para>
/// </summary>
public sealed class NexusPanorama : IDisposable
{
	private readonly BasePlugin _plugin;
	private readonly List<PanoramaPanel> _panels = [];

	private readonly Listeners.OnMapStart _onMapStart;
	private readonly BasePlugin.GameEventHandler<EventRoundStart> _onRoundStart;

	private bool _disposed;

	public NexusPanorama(BasePlugin plugin)
	{
		_plugin = plugin;

		// Both bulk-delete non-player entities, taking every live panel with them.
		_onMapStart = _ => WorldReset();
		_onRoundStart = (_, _) =>
		{
			WorldReset();

			return HookResult.Continue;
		};

		plugin.RegisterListener(_onMapStart);
		plugin.RegisterEventHandler(_onRoundStart);
	}

	/// <summary>
	/// Creates a panel on <paramref name="layoutPath"/>. The entity is spawned on the first write,
	/// not here, so this is safe to call before a map is up.
	/// </summary>
	/// <param name="layoutPath">Compiled layout, e.g.
	/// <c>panorama/layout/custom_game/nexus_match_hud.vxml_c</c>.</param>
	/// <param name="rootPanelId">Panel the dialog variables are written on. Children inherit them.</param>
	/// <param name="revealClass">Class the root wears while the panel is up. The layout is authored
	/// invisible, because the entity shows its layout to every player the moment it spawns.</param>
	public PanoramaPanel Spawn(
		string layoutPath,
		string rootPanelId = "PanoramaRoot",
		string revealClass = "open")
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		if (string.IsNullOrWhiteSpace(layoutPath))
			throw new ArgumentException("A layout path is required.", nameof(layoutPath));

		var panel = new PanoramaPanel(layoutPath, rootPanelId, revealClass, _plugin.Logger, Forget);

		_panels.Add(panel);

		return panel;
	}

	public void Dispose()
	{
		if (_disposed)
			return;

		_disposed = true;

		foreach (var panel in _panels.ToList())
			panel.Dispose();

		_panels.Clear();

		_plugin.RemoveListener(_onMapStart);
		_plugin.DeregisterEventHandler(_onRoundStart);
	}

	private void Forget(PanoramaPanel panel) => _panels.Remove(panel);

	private void WorldReset()
	{
		foreach (var panel in _panels.ToList())
			panel.OnWorldReset();

	}
}
