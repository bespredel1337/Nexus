# Builds Nexus into a ready-to-upload CounterStrikeSharp layout under .\build\
#
#   build\addons\counterstrikesharp\shared\Nexus.API    <- shared assembly (loaded once)
#   build\addons\counterstrikesharp\plugins\Nexus.Core   <- the core plugin
#   build\addons\counterstrikesharp\plugins\Nexus.Example (only with -Examples)
#
# Upload build\addons over game\csgo\addons on the server. See docs/Installation.md.

param(
    [switch] $Examples  # also build the example module
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$out  = Join-Path $root "build\addons\counterstrikesharp"

Remove-Item -Recurse -Force (Join-Path $root "build") -ErrorAction SilentlyContinue

# Shared API assembly — loaded once by the host for every Nexus plugin.
dotnet publish (Join-Path $root "src\Nexus.API") -c Release -o (Join-Path $out "shared\Nexus.API")
if ($LASTEXITCODE -ne 0) { throw "Publish failed: Nexus.API" }

# Plugins: (project directory, plugin name). publish pulls the NuGet runtime deps
# (Dapper, MySqlConnector, MaxMind.GeoIP2).
$plugins = @(
    @{ Path = "src\Nexus.Core";            Name = "Nexus.Core" }
)
if ($Examples) {
    $plugins += @{ Path = "examples\Nexus.Example"; Name = "Nexus.Example" }
}

foreach ($p in $plugins) {
    $dst = Join-Path $out "plugins\$($p.Name)"
    dotnet publish (Join-Path $root $p.Path) -c Release -o $dst
    if ($LASTEXITCODE -ne 0) { throw "Publish failed: $($p.Name)" }

    # The host provides these from the shared folder; a copy next to a plugin double-loads them.
    Remove-Item (Join-Path $dst "Nexus.API.dll") -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $dst "CounterStrikeSharp.API.dll") -ErrorAction SilentlyContinue
}

Write-Host ""
Write-Host "Done: $out" -ForegroundColor Green
Write-Host "1) Upload build\addons over game\csgo\addons"
Write-Host "2) Set FollowCS2ServerGuidelines=false in configs\core.json"
Write-Host "3) Fill in the Database section of configs\plugins\Nexus.Core\Nexus.Core.json and restart"
