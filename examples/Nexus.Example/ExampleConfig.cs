// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)

using System.Text.Json.Serialization;
using CounterStrikeSharp.API.Core;

namespace Nexus.Example;

/// <summary>
/// The module's config file. The core writes it on first launch to
/// configs/plugins/Nexus.Example/Nexus.Example.json and hot-reloads it on change
/// (see WatchConfig in ExamplePlugin).
/// </summary>
public sealed class ExampleConfig : BasePluginConfig
{
    /// <summary>Greet a player in chat when they connect, showing their visit count.</summary>
    [JsonPropertyName("GreetOnJoin")]
    public bool GreetOnJoin { get; set; } = true;

    /// <summary>How many visits earn the "regular" badge in the {example_visits} placeholder.</summary>
    [JsonPropertyName("RegularThreshold")]
    public int RegularThreshold { get; set; } = 10;
}
