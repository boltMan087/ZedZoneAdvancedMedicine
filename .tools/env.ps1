# Dot-source in PowerShell: . .\.tools\env.ps1

$localDotnet = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet"
$msixDotnet = Join-Path $env:LOCALAPPDATA "Packages\Claude_pzs8sxrjxfjjc\LocalCache\Local\Microsoft\dotnet"
if (Test-Path (Join-Path $localDotnet "dotnet.exe")) {
    $env:DOTNET_ROOT = $localDotnet
} elseif (Test-Path (Join-Path $msixDotnet "dotnet.exe")) {
    $env:DOTNET_ROOT = $msixDotnet
}

$env:DOTNET_ROLL_FORWARD = "Major"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"

$toolsPaths = @()
if ($env:DOTNET_ROOT) { $toolsPaths += $env:DOTNET_ROOT }
$dotnetTools = Join-Path $env:USERPROFILE ".dotnet\tools"
if (Test-Path $dotnetTools) { $toolsPaths += $dotnetTools }
$cpp2ilDir = Join-Path $PSScriptRoot "cpp2il"
if (Test-Path $cpp2ilDir) { $toolsPaths += $cpp2ilDir }
$steamcmdDir = Join-Path $PSScriptRoot "steamcmd"
if (Test-Path $steamcmdDir) { $toolsPaths += $steamcmdDir }
$alcocNode = "C:\projects\alcoc\.tools\node"
if (Test-Path $alcocNode) { $toolsPaths += $alcocNode }

$existingParts = $env:PATH -split ';'
$newParts = $toolsPaths | Where-Object { $_ -and ($existingParts -notcontains $_) }
if ($newParts.Count -gt 0) {
    $env:PATH = ($newParts -join ';') + ';' + $env:PATH
}

if (-not $env:ZEDZONE_DIR) {
    $env:ZEDZONE_DIR = "C:\Program Files (x86)\Steam\steamapps\common\ZED ZONE"
}

$localDumpCs = Join-Path $PSScriptRoot "dump\cs"
if (Test-Path $localDumpCs) {
    $env:ZEDZONE_DUMP_CS = $localDumpCs
} else {
    $env:ZEDZONE_DUMP_CS = Join-Path $env:TEMP "claude\dump\cs"
}
