# Interactive SteamCMD upload script for Advanced Medicine
param(
    [string]$SteamUser = ""
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "env.ps1")

$projectRoot = Split-Path -Parent $PSScriptRoot
$vdfPath = Join-Path $projectRoot "workshop\workshop.vdf"
$steamcmdExe = Join-Path $PSScriptRoot "steamcmd\steamcmd.exe"

if (-not (Test-Path $steamcmdExe)) {
    throw "SteamCMD not found at '$steamcmdExe'. Run .tools/download-steamcmd.ps1 first."
}

if (-not (Test-Path $vdfPath)) {
    throw "VDF descriptor not found at '$vdfPath'. Run .tools/prepare-workshop.ps1 first."
}

if ([string]::IsNullOrWhiteSpace($SteamUser)) {
    $SteamUser = Read-Host "Enter your Steam username"
}

if ([string]::IsNullOrWhiteSpace($SteamUser)) {
    throw "Steam username cannot be empty."
}

$python = Join-Path $PSScriptRoot 'universal-modder/venv/Scripts/python.exe'
if (-not (Test-Path -LiteralPath $python)) { throw 'Run .tools/setup-universal-modder.ps1 first.' }
& $python (Join-Path $PSScriptRoot 'release_proof.py') upload
if ($LASTEXITCODE -ne 0) { throw 'Workshop upload was cancelled because package verification failed.' }

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "Uploading Advanced Medicine to Steam Workshop via SteamCMD" -ForegroundColor Cyan
Write-Host "VDF: $vdfPath" -ForegroundColor Cyan
Write-Host "User: $SteamUser" -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "NOTE: SteamCMD will prompt for password and Steam Guard code." -ForegroundColor Yellow
Write-Host ""

& $steamcmdExe +login $SteamUser +workshop_build_item "$vdfPath" +quit
if ($LASTEXITCODE -ne 0) { throw "SteamCMD failed with exit code $LASTEXITCODE." }
