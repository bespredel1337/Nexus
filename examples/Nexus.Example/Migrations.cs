// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)

using Nexus.API;

namespace Nexus.Example;

/// <summary>
/// The module owns its own table. Versions are tracked by the core in nexus_schema_version
/// per (module, version); only migrations newer than the recorded version are applied, each
/// in its own transaction. Never edit an already-shipped migration — add a new one.
/// </summary>
internal static class Migrations
{
    public static readonly IReadOnlyList<NexusMigration> All =
    [
        new(1, "create_example_visits", """
            CREATE TABLE IF NOT EXISTS nexus_example_visits (
                steam_id  BIGINT UNSIGNED NOT NULL,
                season_id INT             NOT NULL,
                visits    INT             NOT NULL DEFAULT 0,
                PRIMARY KEY (steam_id, season_id)
            );
            """),
    ];
}
