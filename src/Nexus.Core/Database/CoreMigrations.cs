// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 besprede1 (github.com/bespredel1337)
using Nexus.API;

namespace Nexus.Core.Database;

public static class CoreMigrations
{
	public const string ModuleId = "core";

	public static readonly IReadOnlyList<NexusMigration> All =
	[
		new(1, "create players", """
			CREATE TABLE IF NOT EXISTS nexus_players (
				steam_id   BIGINT UNSIGNED NOT NULL,
				name       VARCHAR(128)    NOT NULL DEFAULT '',
				first_seen DATETIME        NOT NULL DEFAULT CURRENT_TIMESTAMP,
				last_seen  DATETIME        NOT NULL DEFAULT CURRENT_TIMESTAMP,
				PRIMARY KEY (steam_id),
				INDEX idx_last_seen (last_seen)
			) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
			"""),

		new(2, "create settings", """
			CREATE TABLE IF NOT EXISTS nexus_settings (
				steam_id BIGINT UNSIGNED NOT NULL,
				data     JSON            NOT NULL,
				PRIMARY KEY (steam_id)
			) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
			"""),

		new(3, "create seasons", """
			CREATE TABLE IF NOT EXISTS nexus_seasons (
				id         INT          NOT NULL AUTO_INCREMENT,
				name       VARCHAR(64)  NOT NULL,
				started_at DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP,
				ended_at   DATETIME     NULL,
				PRIMARY KEY (id),
				INDEX idx_current (ended_at)
			) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
			"""),
	];
}
