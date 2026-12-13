<#
.SYNOPSIS
  x64 と arm64 の .msix を 1 つの .msixbundle にまとめる（Partner Center に出すファイル。署名はしない。Store が署名する）。

.EXAMPLE
  ./build/publish.ps1 -Distro Msix -Arch x64 -Version 0.1.0
  ./build/publish.ps1 -Distro Msix -Arch arm64 -Version 0.1.0
  ./build/store/bundle-msix.ps1 -Version 0.1.0
  出力：artifacts/Msix/TekutekuDaw-<版>.msixbundle
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Version)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$Version = $Version.TrimStart('v')
$msixRoot = Join-Path $root 'artifacts/Msix'
$packages = @(Get-ChildItem $msixRoot -Recurse -Filter "TekutekuDaw-$Version-*.msix")
if ($packages.Count -lt 2) { throw "Expected the x64 and arm64 packages in $msixRoot, found $($packages.Count)." }
if ($Version -notmatch '^(\d+)\.(\d+)\.(\d+)(-preview\.(\d+))?$') { throw "The version $Version is not MAJOR.MINOR.PATCH[-preview.N]." }
$p = if ($Matches[5]) { [int]$Matches[5] } else { 999 }
$bundleVersion = '{0}.{1}.{2}.0' -f $Matches[1], $Matches[2], ([int]$Matches[3] * 1000 + $p)

$makeAppx = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter 'makeappx.exe' -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName -Descending | Select-Object -First 1
if (-not $makeAppx) { throw 'makeappx.exe was not found (install the Windows SDK).' }
$stage = Join-Path $root 'artifacts/staging/msixbundle'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
$packages | Copy-Item -Destination $stage
$bundle = Join-Path $msixRoot "TekutekuDaw-$Version.msixbundle"
& $makeAppx.FullName bundle /d $stage /p $bundle /bv $bundleVersion /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makeappx bundle failed ($LASTEXITCODE)" }
Remove-Item $stage -Recurse -Force
Write-Host "msixbundle: $bundle ($bundleVersion)"
