<#
.SYNOPSIS
  Make the release notes for one version from the "## [<version>]" section of CHANGELOG.md
  and build/release/release-notes-template.md. Fails (exit 1) if CHANGELOG.md has no section for the version.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$OutFile
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$Version = $Version.TrimStart('v')
$text = [System.IO.File]::ReadAllText((Join-Path $root 'CHANGELOG.md'))
$heading = [regex]::Escape("## [$Version]")
$match = [regex]::Match($text, "(?ms)^$heading[^\n]*\n(?<body>.*?)(?=^## |\z)")
if (-not $match.Success) {
    Write-Host "::error::CHANGELOG.md has no section for $Version (## [$Version])."
    exit 1
}
$notes = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot 'release/release-notes-template.md'))
$notes = $notes.Replace('{{VERSION}}', $Version).Replace('{{CHANGELOG}}', $match.Groups['body'].Value.Trim())
if ($OutFile) {
    [System.IO.File]::WriteAllText($OutFile, $notes, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "Wrote $OutFile"
} else { $notes }
