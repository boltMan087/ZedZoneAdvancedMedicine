# Exercise real PowerShell entry points against disposable paths and expected failures.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'env.ps1')
$projectRoot = Split-Path -Parent $PSScriptRoot
$run = Join-Path $PSScriptRoot ('dump/tool-checks/' + [guid]::NewGuid().ToString('N'))
$fakeGame = Join-Path $run 'fake game'
New-Item -ItemType Directory -Path (Join-Path $fakeGame 'BepInEx') -Force | Out-Null

function Invoke-CheckedChild([string]$ScriptFile, [string[]]$ChildArguments) {
    $previousPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $lines = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $ScriptFile @ChildArguments 2>&1
        $code = $LASTEXITCODE
    } finally { $ErrorActionPreference = $previousPreference }
    return [pscustomobject]@{ Exit = $code; Output = ($lines -join "`n") }
}

$deploy = Join-Path $PSScriptRoot 'deploy-local.ps1'
Push-Location -LiteralPath $env:TEMP
try { $success = Invoke-CheckedChild $deploy @('-GameDir', $fakeGame) }
finally { Pop-Location }
if ($success.Exit -ne 0 -or $success.Output -notmatch 'Local deployment verified') { throw $success.Output }
if (-not (Test-Path -LiteralPath (Join-Path $fakeGame 'BepInEx/plugins/AdvancedMedicine/data/lang/ru.json')) -or
    -not (Test-Path -LiteralPath (Join-Path $fakeGame 'BepInEx/plugins/AdvancedMedicine/data/sprites/777001.png'))) { throw 'Wrong deployment data layout.' }
Write-Host '[PASS] deploy from another working directory with the correct data layout'

$missing = Invoke-CheckedChild $deploy @('-GameDir', $fakeGame, '-SourceDll', (Join-Path $run 'missing.dll'))
if ($missing.Exit -eq 0 -or $missing.Output -match 'Local deployment verified') { throw 'Missing source reported successful deployment.' }
Write-Host '[PASS] missing DLL stops deployment without a success message'

$target = Join-Path $fakeGame 'BepInEx/plugins/AdvancedMedicine/AdvancedMedicine.dll'
$before = (Get-FileHash -LiteralPath $target).Hash
$lock = [System.IO.File]::Open($target, 'Open', 'ReadWrite', 'None')
try { $locked = Invoke-CheckedChild $deploy @('-GameDir', $fakeGame) }
finally { $lock.Dispose() }
if ($locked.Exit -eq 0 -or $locked.Output -match 'Local deployment verified' -or (Get-FileHash -LiteralPath $target).Hash -ne $before) {
    throw 'A locked target was treated as success or the existing DLL changed.'
}
Write-Host '[PASS] file-lock failure preserves the existing DLL and reports failure'

$previousPreference = $ErrorActionPreference
try {
    $ErrorActionPreference = 'Continue'
    $stale = & dotnet build (Join-Path $projectRoot 'AdvancedMedicine.csproj') -c Release -nologo -p:SkipGameDeploy=true -p:VerifiedInteropHash=000 2>&1
    $staleCode = $LASTEXITCODE
} finally { $ErrorActionPreference = $previousPreference }
if ($staleCode -eq 0 -or ($stale -join "`n") -notmatch 'game, loader or interop changed') { throw 'Stale references were not rejected.' }
Write-Host '[PASS] build rejects a mismatched interop fingerprint'

$stage = Join-Path $projectRoot 'workshop/content/AdvancedMedicine.dll'
$stageHash = if (Test-Path -LiteralPath $stage) { (Get-FileHash -LiteralPath $stage).Hash } else { '' }
$package = Invoke-CheckedChild (Join-Path $PSScriptRoot 'prepare-workshop.ps1') @()
if ($package.Exit -eq 0 -or $package.Output -notmatch 'verification.*required|verification.*again|verification.*first|verification for this build') {
    throw 'Packaging without current proof was not rejected as expected.'
}
if ($stageHash -and (Get-FileHash -LiteralPath $stage).Hash -ne $stageHash) { throw 'Rejected packaging changed staging.' }
Write-Host '[PASS] packaging requires current game evidence before changing staging'
@{ deploy = $success.Exit; missingRejected = $missing.Exit; lockedRejected = $locked.Exit;
   staleRejected = $staleCode; packageRejected = $package.Exit; passed = $true } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'result.json') -Encoding UTF8
Write-Host "Tool check evidence: $run"
