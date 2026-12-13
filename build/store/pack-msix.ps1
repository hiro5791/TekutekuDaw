<#
.SYNOPSIS
  build/publish.ps1 -Distro Msix から呼ばれ、出来上がったアプリのフォルダを Microsoft Store 用の .msix にする（署名はしない。Store が署名する）。

.DESCRIPTION
  MSIX の版は MAJOR.MINOR.(PATCH*1000 + P).0（HexEditor と同じ計算）。P はプレビュー版なら N、安定版なら 999、ローカルは 0。
  Identity の Name と Publisher は build/store/identity.json（Partner Center で予約した値）。
  表示言語は src/Daw.Core/Strings/*.json の 23 言語を宣言する。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppDir,
    [Parameter(Mandatory)][ValidateSet('x64', 'arm64')][string]$Arch,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$OutFile
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

if ($Version -notmatch '^(\d+)\.(\d+)\.(\d+)(-preview\.(\d+)|-local)?$') { throw "The version $Version is not MAJOR.MINOR.PATCH[-preview.N]." }
$p = if ($Matches[5]) { [int]$Matches[5] } elseif ($Matches[4] -eq '-local') { 0 } else { 999 }
$msixVersion = '{0}.{1}.{2}.0' -f $Matches[1], $Matches[2], ([int]$Matches[3] * 1000 + $p)

function Find-SdkTool([string]$name) {
    $tool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter $name -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $tool) { throw "$name was not found (install the Windows SDK)." }
    $tool.FullName
}

$id = Get-Content (Join-Path $PSScriptRoot 'identity.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$languages = (Get-ChildItem (Join-Path $root 'src/Daw.Core/Strings') -Filter '*.json' | Sort-Object { $_.BaseName -ne 'en' }, BaseName |
    ForEach-Object { "    <Resource Language=`"$($_.BaseName)`" />" }) -join "`r`n"
$manifest = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot 'AppxManifest.xml'))
$manifest = $manifest.Replace('{{NAME}}', $id.name).Replace('{{PUBLISHER}}', $id.publisher).Replace('{{VERSION}}', $msixVersion).
    Replace('{{ARCH}}', $Arch).Replace('{{DISPLAY_NAME}}', $id.displayName).Replace('{{PUBLISHER_DISPLAY_NAME}}', $id.publisherDisplayName).Replace('{{LANGUAGES}}', $languages)
[System.IO.File]::WriteAllText((Join-Path $AppDir 'AppxManifest.xml'), $manifest, (New-Object System.Text.UTF8Encoding($false)))
Copy-Item (Join-Path $PSScriptRoot 'Assets') (Join-Path $AppDir 'Assets') -Recurse -Force

# resources.pri（ロゴの大きさの使い分けと、宣言した言語）
$makePri = Find-SdkTool 'makepri.exe'
$priConfig = Join-Path ([System.IO.Path]::GetTempPath()) "tekutekudaw-priconfig-$Arch.xml"
& $makePri createconfig /cf $priConfig /dq en-US /pv 10.0.0 /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makepri createconfig failed ($LASTEXITCODE)" }
& $makePri new /pr $AppDir /cf $priConfig /mn (Join-Path $AppDir 'AppxManifest.xml') /of (Join-Path $AppDir 'resources.pri') /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makepri new failed ($LASTEXITCODE)" }
Remove-Item $priConfig -Force

$makeAppx = Find-SdkTool 'makeappx.exe'
& $makeAppx pack /d $AppDir /p $OutFile /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makeappx pack failed ($LASTEXITCODE)" }
Write-Host "msix: $OutFile ($msixVersion, $($id.name))"
