# Build Watt-style Glance.Setup wrapping a Velopack silent bootstrapper.
# Usage:
#   .\packaging\build-setup.ps1 -Version 0.0.38 -VelopackSetup artifacts\velopack\Glance-win-VelopackSetup.exe
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$VelopackSetup,
    [string]$OutDir = "artifacts\release"
)

$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent
$setupProj = Join-Path $repo "packaging\Glance.Setup\Glance.Setup.csproj"
$publishDir = Join-Path $repo "publish\setup"
$velo = (Resolve-Path $VelopackSetup).Path

if (-not (Test-Path $velo)) { throw "VelopackSetup not found: $VelopackSetup" }

New-Item -ItemType Directory -Force -Path $publishDir | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $repo $OutDir) | Out-Null

dotnet publish $setupProj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:Platform=x64 `
    -p:PublishTrimmed=false `
    -p:Version=$Version `
    -p:VelopackSetupPath=$velo `
    -o $publishDir

$built = Join-Path $publishDir "Glance-win-Setup.exe"
if (-not (Test-Path $built)) { throw "Glance-win-Setup.exe missing after publish" }

$dest = Join-Path $repo $OutDir "Glance-win-Setup.exe"
Copy-Item $built $dest -Force
Write-Host "Wrote $dest"
Get-Item $dest | Format-List FullName, Length
