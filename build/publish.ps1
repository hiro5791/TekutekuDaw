<#
.SYNOPSIS
  Tekuteku DAW の配布物を1つ作る。GitHub Actions もローカルも同じスクリプトを使う（HexEditor の build/publish.ps1 にならう）。

.EXAMPLE
  ./build/publish.ps1 -Distro Portable -Arch x64
  ./build/publish.ps1 -Distro Installer -Arch x64 -Version 0.1.0
  ./build/publish.ps1 -Distro Msix -Arch x64 -Version 0.1.0

  出力は artifacts/<Distro>/<Arch>/：
    Portable  : TekutekuDaw-<ver>-<arch>-portable.zip
                （中は TekutekuDaw\ フォルダ1つ：TekutekuDaw.exe、daw.exe、portable.marker、README.txt、
                  LICENSE.txt、THIRD-PARTY-NOTICES.txt、manual\。設定は TekutekuDaw\Data\ に置く）
    Installer : TekutekuDaw-<ver>-<arch>-Setup.exe と Velopack の更新用ファイル
    Msix      : Microsoft Store に出す、署名していない .msix（build/store/Package.appxmanifest が要る）
  -Version を付けないと 0.0.0-local（Velopack には 0.0.1-local で渡す）。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Msix', 'Installer', 'Portable')][string]$Distro,
    [Parameter(Mandatory)][ValidateSet('x64', 'arm64')][string]$Arch,
    [string]$Version = '0.0.0-local',
    [string]$Configuration = 'Release',
    [string]$PreviousReleaseDir
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$rid = "win-$Arch"
$Version = $Version.TrimStart('v')
$isStable = $Version -notmatch '-'
$channel = "win-$Arch-" + $(if ($isStable) { 'stable' } else { 'preview' })

$out = Join-Path $root "artifacts/$Distro/$Arch"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force $out | Out-Null
$staging = Join-Path $root "artifacts/staging/$Distro-$Arch"
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
$app = Join-Path $staging 'TekutekuDaw'

function Invoke-Checked([string]$exe, [string[]]$arguments) {
    Write-Host "> $exe $($arguments -join ' ')"
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "$exe failed with exit code $LASTEXITCODE" }
}

# アプリ本体（自己完結：.NET を入れていない PC でも動く）
$common = @('-c', $Configuration, '-r', $rid, '--self-contained', 'true', "-p:DawVersion=$Version", "-p:DawDistro=$Distro", '-p:DebugType=none', '-nologo')
Invoke-Checked 'dotnet' (@('publish', (Join-Path $root 'src/Daw.App/Daw.App.csproj')) + $common + @('-o', $app))

# コマンド daw.exe：同じ .NET のファイルを使うので、自分のファイルだけを隣に写す
$cli = Join-Path $staging 'Cli'
Invoke-Checked 'dotnet' (@('publish', (Join-Path $root 'src/Daw.Cli/Daw.Cli.csproj')) + $common + @('-o', $cli))
foreach ($name in 'daw.exe', 'daw.dll', 'daw.deps.json', 'daw.runtimeconfig.json') {
    Copy-Item (Join-Path $cli $name) (Join-Path $app $name) -Force
}

# マニュアル（HTML）と、ライセンスの表示
Invoke-Checked 'python' @((Join-Path $PSScriptRoot 'manual.py'), (Join-Path $app 'manual'))
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $app 'LICENSE.txt')
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.txt') $app

$velopackDlls = @(Get-ChildItem $app -Filter 'Velopack*.dll')
switch ($Distro) {
    'Portable' {
        if ($velopackDlls.Count -gt 0) { throw 'The portable version must not contain Velopack.' }
        Set-Content -Path (Join-Path $app 'portable.marker') -Value '' -Encoding ascii -NoNewline
        Copy-Item (Join-Path $PSScriptRoot 'portable/README.txt') $app
        foreach ($required in 'TekutekuDaw.exe', 'daw.exe', 'portable.marker', 'README.txt', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt', 'manual\ja\index.html', 'manual\en\index.html') {
            if (-not (Test-Path (Join-Path $app $required))) { throw "The portable version is missing $required." }
        }
        $zip = Join-Path $out "TekutekuDaw-$Version-$Arch-portable.zip"
        Invoke-Checked 'python' @((Join-Path $PSScriptRoot 'zipdir.py'), $app, $zip)
    }
    'Installer' {
        if ($velopackDlls.Count -eq 0) { throw 'The installer version must contain Velopack.' }
        Push-Location $root
        try {
            Invoke-Checked 'dotnet' @('tool', 'restore')
            if ($PreviousReleaseDir -and (Test-Path $PreviousReleaseDir)) {
                # 前の版があれば、差分の更新ファイルも作られる
                Get-ChildItem $PreviousReleaseDir -File | Copy-Item -Destination $out
            }
            Invoke-Checked 'dotnet' @('vpk', 'pack',
                '--packId', 'TekutekuDaw',
                '--packVersion', $(if ($Version -eq '0.0.0-local') { '0.0.1-local' } else { $Version }),
                '--packDir', $app,
                '--mainExe', 'TekutekuDaw.exe',
                '--packTitle', 'Tekuteku DAW',
                '--packAuthors', 'Hiroyura',
                '--icon', (Join-Path $root 'src/Daw.App/app.ico'),
                '--shortcuts', 'StartMenuRoot',
                '--noPortable',
                '--runtime', $rid,
                '--channel', $channel,
                '--outputDir', $out)
        }
        finally { Pop-Location }
        Copy-Item (Join-Path $out "TekutekuDaw-$channel-Setup.exe") (Join-Path $out "TekutekuDaw-$Version-$Arch-Setup.exe")
    }
    'Msix' {
        & (Join-Path $PSScriptRoot 'store/pack-msix.ps1') -AppDir $app -Arch $Arch -Version $Version -OutFile (Join-Path $out "TekutekuDaw-$Version-$Arch.msix")
    }
}

if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
Get-ChildItem $out -Recurse -File | Where-Object { $_.Extension -in '.zip', '.exe', '.msix', '.nupkg' } |
    ForEach-Object { '{0,14:N0}  {1}' -f $_.Length, $_.FullName }
