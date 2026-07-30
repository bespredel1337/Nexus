# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 besprede1 (github.com/bespredel1337)

<#
.SYNOPSIS
    Builds the GitHub release notes for a Nexus Core release out of the commit log.

.DESCRIPTION
    Reads every commit since the previous v* tag and groups it by Conventional Commit
    type (feat/fix/docs/…), so the release page shows what actually changed instead of
    one fixed sentence. Commits that do not follow the convention still show up, under
    "Other" — nothing is silently dropped. Release commits are skipped: "bumped the
    version" is not news on the page the bump produced.

    Kept out of the workflow YAML so it can be run by hand to preview the notes:
        ./.github/release-notes.ps1 -Tag v1.0.3 -Repo bespredel1337/Nexus
#>

[CmdletBinding()]
param(
    # The tag being released, e.g. "v1.0.3". Not expected to exist yet.
    [Parameter(Mandatory = $true)] [string] $Tag,

    # "owner/name", used to link commits and the compare view.
    [Parameter(Mandatory = $true)] [string] $Repo,

    # Where to write the notes; prints to stdout when omitted.
    [string] $OutFile
)

$ErrorActionPreference = 'Stop'

# The previous release: newest v* tag that is not the one being released (a re-run may
# have created it already).
$previous = @(git tag --list 'v*' --sort=-v:refname | Where-Object { $_ -ne $Tag })[0]
$range = if ($previous) { "$previous..HEAD" } else { 'HEAD' }

# Unit separator: safe inside a commit subject in a way that ';' or '|' are not.
$unitSeparator = [char]0x1f
$commits = @(git log $range --no-merges --pretty=format:"%H$unitSeparator%s")

# Output order, which is also priority order — most interesting first.
$sections = [ordered]@{
    'breaking' = '### 💥 Breaking changes'
    'feat'     = '### ✨ Features'
    'fix'      = '### 🐛 Fixes'
    'perf'     = '### ⚡ Performance'
    'refactor' = '### ♻️ Refactoring'
    'docs'     = '### 📝 Documentation'
    'ci'       = '### 🤖 Tooling'
    'chore'    = '### 🧹 Chores'
    'other'    = '### 📦 Other'
}

$grouped = [ordered]@{}
foreach ($key in $sections.Keys) { $grouped[$key] = New-Object System.Collections.ArrayList }

foreach ($commit in $commits) {
    if (-not $commit) { continue }

    $parts = $commit -split $unitSeparator, 2
    $sha = $parts[0]
    $subject = $parts[1]

    # The release commit exists only to trigger this workflow.
    if ($subject -match '^chore\(release\)') { continue }

    $type = 'other'
    $scope = ''
    $text = $subject

    if ($subject -match '^(?<type>[a-z]+)(\((?<scope>[^)]+)\))?(?<breaking>!)?:\s*(?<text>.+)$') {
        $type = $Matches['type']
        $scope = $Matches['scope']
        $text = $Matches['text']

        if ($Matches['breaking']) { $type = 'breaking' }
        elseif ($type -eq 'build' -or $type -eq 'ci') { $type = 'ci' }
        elseif ($type -eq 'test' -or $type -eq 'style') { $type = 'chore' }
        elseif (-not $grouped.Contains($type)) { $type = 'other' }
    }

    # Subjects carry a gitmoji of their own; the section heading already says the type.
    $text = ($text -replace '^[\p{So}\p{Cs}️‍]+\s*', '').Trim()
    $text = $text.Substring(0, 1).ToUpperInvariant() + $text.Substring(1)

    $short = $sha.Substring(0, 7)
    $link = "[``$short``](https://github.com/$Repo/commit/$sha)"
    $entry = if ($scope) { "- **$scope** — $text ($link)" } else { "- $text ($link)" }

    [void] $grouped[$type].Add($entry)
}

$notes = New-Object System.Collections.ArrayList
foreach ($key in $sections.Keys) {
    if ($grouped[$key].Count -eq 0) { continue }
    [void] $notes.Add($sections[$key])
    [void] $notes.Add(($grouped[$key] -join "`n"))
    [void] $notes.Add('')
}

if ($notes.Count -eq 0) {
    [void] $notes.Add('No code changes since the previous release.')
    [void] $notes.Add('')
}

if ($previous) {
    [void] $notes.Add("**Full changelog**: https://github.com/$Repo/compare/$previous...$Tag")
    [void] $notes.Add('')
}

[void] $notes.Add('### 📥 Install')
[void] $notes.Add('')
[void] $notes.Add('Unzip and upload the `addons` folder over `game/csgo/addons` on your server, then')
[void] $notes.Add("follow [docs/Installation.md](https://github.com/$Repo/blob/main/docs/Installation.md):")
[void] $notes.Add('set `FollowCS2ServerGuidelines=false` in `configs/core.json` and fill in the `Database`')
[void] $notes.Add('section of the core config.')
[void] $notes.Add('')
[void] $notes.Add('Updating an existing install: replacing `shared/Nexus.API.dll` needs a full server restart.')

$text = ($notes -join "`n").TrimEnd() + "`n"

if ($OutFile) {
    # UTF-8 without BOM: GitHub renders the BOM as a stray character in the release body.
    [System.IO.File]::WriteAllText(
        (Join-Path (Get-Location) $OutFile), $text, (New-Object System.Text.UTF8Encoding $false))
    Write-Host "Wrote release notes for $Tag to $OutFile ($($commits.Count) commits since $previous)."
}
else {
    Write-Output $text
}
