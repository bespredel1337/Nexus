// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Extensions;
using Microsoft.Extensions.Logging;
using Nexus.API.Panorama.Internal;

namespace Nexus.API.Panorama;

/// <summary>
/// One Panorama layout on screen, driven through the two things a server can actually send: a
/// string into a dialog variable, and a class on a panel. Everything a layout does — a color, a
/// bar position, an animation — is one of those two naming something the stylesheet already knows.
///
/// <para>State is server-wide. Every viewer of the layout sees the same card, and a player who
/// connects later gets it in the entity's first snapshot with nothing to replay by hand.</para>
///
/// <para>The layout is authored invisible and revealed by a class, because a custom_hud_layout
/// shows itself to EVERY player the moment the entity spawns; <see cref="Show"/> and
/// <see cref="Hide"/> toggle that class.</para>
/// </summary>
public sealed class PanoramaPanel : IDisposable
{
	private readonly PanelEntity _entity;
	private readonly ILogger _logger;
	private readonly Action<PanoramaPanel> _onDisposed;

	// What the layout is currently wearing. Two jobs: skip a write whose value has not changed
	// (a HUD pushing the same second twice costs nothing), and paint the whole card again from
	// scratch when a round restart replaces the entity underneath it.
	private readonly Dictionary<string, string> _variables = [];
	private readonly Dictionary<(string Panel, string Class), bool> _classes = [];

	private int _generation;
	private bool _disposed;

	internal PanoramaPanel(
		string layoutPath,
		string rootPanelId,
		string revealClass,
		ILogger logger,
		Action<PanoramaPanel> onDisposed)
	{
		_entity = new PanelEntity(layoutPath, logger);
		_logger = logger;
		_onDisposed = onDisposed;

		RootPanelId = rootPanelId;
		RevealClass = revealClass;
	}

	/// <summary>Panel the dialog variables are written on. Panorama scopes variables to the panel
	/// they are set on and children inherit them, so the root carries all of them.</summary>
	public string RootPanelId { get; }

	/// <summary>Class the root wears while the panel is up.</summary>
	public string RevealClass { get; }

	public string LayoutPath => _entity.LayoutPath;

	public bool IsVisible { get; private set; }

	/// <summary>
	/// Raised after a round restart destroyed the layout entity and everything set through this
	/// panel has been painted onto its replacement.
	///
	/// <para>Handle it for anything the repaint cannot reproduce — an animation whose timing came
	/// from the sequence it was started with, rather than from the classes it ended up wearing.</para>
	/// </summary>
	public event Action? Restored;

	/// <summary>Reveals the panel to everyone.</summary>
	public void Show()
	{
		IsVisible = true;
		SetClass(RootPanelId, RevealClass, true);
	}

	/// <summary>Hides the panel. The stylesheet's transition carries it out — this is a fade, not a
	/// disappearance, so nothing else is needed for that.</summary>
	public void Hide()
	{
		IsVisible = false;
		SetClass(RootPanelId, RevealClass, false);
	}

	/// <summary>Writes one string into a dialog variable on <see cref="RootPanelId"/>.</summary>
	public bool SetVariable(string name, string value)
	{
		value ??= string.Empty;

		// Resolve first, always: it is what notices that the entity was replaced, and the cache
		// below is meaningless until that has been settled.
		if (Target() is not { } entity)
		{
			// Nothing landed, so nothing may be remembered as landed — the cache is what decides
			// whether the next attempt is made at all.
			_variables.Remove(name);

			return false;
		}

		if (_variables.TryGetValue(name, out var current) && current == value)
			return true;

		entity.SetDialogVariableString(RootPanelId, name, value);

		_variables[name] = value;

		return true;
	}

	/// <summary>Toggles one class on one panel of the layout.</summary>
	public bool SetClass(string panelId, string className, bool enabled)
	{
		var key = (panelId, className);

		if (Target() is not { } entity)
		{
			_classes.Remove(key);

			return false;
		}

		if (_classes.TryGetValue(key, out var current) && current == enabled)
			return true;

		entity.SetHasClass(panelId, className, enabled);

		_classes[key] = enabled;

		return true;
	}

	/// <summary>
	/// Nudges the panel after a round restart or a map change, a frame later so the world has
	/// finished tearing down.
	///
	/// <para>This only asks: the resolve behind it repaints the card if the entity was replaced and
	/// does nothing at all if it survived — which is most round starts, since only a real restart
	/// bulk-deletes entities. Deciding here instead would mean guessing, and guessing "it is gone"
	/// while it is alive is what leaves a second card on screen wearing the last thing it heard.</para>
	/// </summary>
	internal void OnWorldReset()
	{
		if (!IsVisible)
			return;

		Server.NextFrame(() =>
		{
			if (!_disposed)
				Target();
		});
	}

	/// <summary>The entity to write into, or zero when there is none. Repaints the card first if
	/// the entity turns out to be a new one.</summary>
	private CCSCustomHudLayout? Target()
	{
		if (_entity.Resolve() is not { } entity)
			return null;

		if (_entity.Generation != _generation)
			Rebind(entity);

		return entity;
	}

	/// <summary>
	/// Paints everything onto a replacement entity. A fresh one wears no classes and has never
	/// heard of our panel ids, so the cache is dropped rather than diffed against — otherwise every
	/// value would be skipped as unchanged and the card would stay blank.
	/// </summary>
	private void Rebind(CCSCustomHudLayout entity)
	{
		_generation = _entity.Generation;

		var variables = _variables.ToList();
		var classes = _classes.Where(entry => entry.Value).Select(entry => entry.Key).ToList();

		_variables.Clear();
		_classes.Clear();

		if (variables.Count == 0 && classes.Count == 0)
			return;

		foreach (var (name, value) in variables)
		{
			entity.SetDialogVariableString(RootPanelId, name, value);
			_variables[name] = value;
		}

		foreach (var (panel, className) in classes)
		{
			entity.SetHasClass(panel, className, true);
			_classes[(panel, className)] = true;
		}

		_logger.LogDebug("[Panorama] repainted {Variables} variable(s) and {Classes} class(es) onto a fresh entity",
			variables.Count, classes.Count);

		if (IsVisible)
			Restored?.Invoke();
	}

	/// <summary>Takes the panel off screen and stops driving it. The entity is left alone: it costs
	/// nothing idle, and killing one another consumer adopted would take their HUD with it.</summary>
	public void Dispose()
	{
		if (_disposed)
			return;

		if (IsVisible)
			Hide();

		_disposed = true;
		_onDisposed(this);
	}
}
