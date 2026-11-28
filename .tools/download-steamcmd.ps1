$ErrorActionPreference = "Stop"

$destDir = Join-Path $PSScriptRoot "steamcmd"
if (-not (Test-Path $destDir)) {
    New-Item -ItemType Directory -Path $destDir -Force | Out-Null
}

$zipPath = Join-Path $destDir "steamcmd.zip"
Write-Host "Downloading SteamCMD from Valve CDN..."
Invoke-WebRequest -Uri "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip" -OutFile $zipPath

Write-Host "Extracting archive..."
Expand-Archive -Path $zipPath -DestinationPath $destDir -Force
Remove-Item $zipPath -Force

Write-Host "SteamCMD downloaded successfully to $destDir"
Get-ChildItem -Path $destDir
