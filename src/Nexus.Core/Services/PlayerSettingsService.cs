// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using Nexus.API;

namespace Nexus.Core.Services;

/// <summary>
/// Registry of player preferences shown in the css_settings menu.
/// Values live in nexus_settings via INexusPlayer.Get/SetSetting. Main thread only.
/// </summary>
public sealed class PlayerSettingsService
{
	private readonly List<NexusPlayerSetting> _settings = [];

	/// <summary>Menu order = registration order.</summary>
	public IReadOnlyList<NexusPlayerSetting> Settings => _settings;

	public void Register(NexusPlayerSetting setting)
	{
		// Re-registration (module reload) replaces the previous definition in place.
		_settings.RemoveAll(s => s.OwnerId == setting.OwnerId && s.Key == setting.Key);
		_settings.Add(setting);
	}

	public void UnregisterOwner(string ownerId) =>
		_settings.RemoveAll(s => s.OwnerId == ownerId);

	/// <summary>Remove one setting. For features that come and go with a config toggle.</summary>
	public void Unregister(string ownerId, string key) =>
		_settings.RemoveAll(s => s.OwnerId == ownerId && s.Key == key);

	public static bool GetValue(INexusPlayer player, NexusPlayerSetting setting) =>
		player.GetSetting<bool?>(setting.Key) ?? setting.DefaultValue;

	public void Toggle(INexusPlayer player, NexusPlayerSetting setting)
	{
		var value = !GetValue(player, setting);
		player.SetSetting(setting.Key, value);
		setting.OnChanged?.Invoke(player, value);
	}
}
