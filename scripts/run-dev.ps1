# Build Release and launch Glance so a desktop shortcut always opens the latest code.
$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent
Set-Location $repo

# Unlock output DLL/EXE before build (dev + install stubs may both be named Glance).
Get-Process Glance -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -like "*\bin\x64\Release\*" -or $_.Path -like "*\Glance.App\*" } |
    ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
Start-Sleep -Milliseconds 400

Write-Host "Building Glance (Release x64)..."
dotnet build "$repo\winui\Glance.App\Glance.App.csproj" -c Release -p:Platform=x64 --nologo -v q
if ($LASTEXITCODE -ne 0) {
    Write-Host "Build failed." -ForegroundColor Red
    Read-Host "Press Enter to close"
    exit $LASTEXITCODE
}

$exe = Get-ChildItem "$repo\winui\Glance.App\bin\x64\Release" -Recurse -Filter "Glance.exe" |
    Where-Object { $_.FullName -notmatch '\\ref\\' } |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1

if (-not $exe) {
    Write-Host "Glance.exe not found after build." -ForegroundColor Red
    Read-Host "Press Enter to close"
    exit 1
}

Start-Process $exe.FullName
