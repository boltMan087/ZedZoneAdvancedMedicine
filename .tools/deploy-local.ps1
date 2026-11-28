param([string]$GameDir = '', [string]$SourceDll = '', [string]$DataDir = '')
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'env.ps1')
$projectRoot = Split-Path -Parent $PSScriptRoot
if (-not $GameDir) { $GameDir = $env:ZEDZONE_DIR }
$GameDir = (Resolve-Path -LiteralPath $GameDir -ErrorAction Stop).ProviderPath
$bepInEx = Join-Path $GameDir 'BepInEx'
if (-not (Test-Path -LiteralPath $bepInEx -PathType Container)) { throw "BepInEx is missing in '$GameDir'." }
if (-not $SourceDll) {
    $SourceDll = Join-Path $projectRoot 'bin/Release/AdvancedMedicine.dll'
    if (-not $DataDir) { $DataDir = Join-Path $projectRoot 'data' }
}
$SourceDll = (Resolve-Path -LiteralPath $SourceDll -ErrorAction Stop).ProviderPath
$pluginRoot = Join-Path $bepInEx 'plugins'
$dest = Join-Path $pluginRoot 'AdvancedMedicine'

function Get-Sha256([string]$Path) {
    $stream = [System.IO.File]::OpenRead($Path)
    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    try { return [System.BitConverter]::ToString($sha256.ComputeHash($stream)).Replace('-', '') }
    finally { $sha256.Dispose(); $stream.Dispose() }
}

function Assert-RegularDirectory([string]$Path) {
    $directory = Get-Item -LiteralPath $Path -Force
    if (-not $directory.PSIsContainer -or ($directory.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
        throw "Expected a regular directory at '$Path'."
    }
}

function Get-RegularTreeFiles([string]$Path) {
    foreach ($entry in Get-ChildItem -LiteralPath $Path -Force) {
        if ($entry.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
            throw "Deployment directories must not contain reparse points: '$($entry.FullName)'."
        }
        if ($entry.PSIsContainer) { Get-RegularTreeFiles $entry.FullName }
        else { $entry }
    }
}

Assert-RegularDirectory $bepInEx
$dllHash = Get-Sha256 $SourceDll
$lockPath = Join-Path $bepInEx 'AdvancedMedicine.deploy.lock'
$lock = [System.IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None')
$transaction = Join-Path $bepInEx ('AdvancedMedicine.deploy-' + [guid]::NewGuid().ToString('N'))
$staged = Join-Path $transaction 'staged'
$previous = Join-Path $transaction 'previous'
$keepPrevious = $false
try {
    New-Item -ItemType Directory -Path $staged | Out-Null
    $stagedDll = Join-Path $staged 'AdvancedMedicine.dll'
    Copy-Item -LiteralPath $SourceDll -Destination $stagedDll
    if ((Get-Sha256 $stagedDll) -ne $dllHash) { throw 'Staged DLL hash mismatch.' }
    if ($DataDir) {
        $dataRoot = (Resolve-Path -LiteralPath $DataDir -ErrorAction Stop).ProviderPath.TrimEnd('\', '/')
        Assert-RegularDirectory $dataRoot
        foreach ($file in Get-RegularTreeFiles $dataRoot) {
            if ($file.Extension -notin '.json', '.png') { continue }
            $relative = $file.FullName.Substring($dataRoot.Length).TrimStart('\', '/')
            $target = Join-Path (Join-Path $staged 'data') $relative
            New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $target
            if ((Get-Sha256 $file.FullName) -ne (Get-Sha256 $target)) {
                throw "Staged data hash mismatch: $relative."
            }
        }
    }

    New-Item -ItemType Directory -Path $pluginRoot -Force | Out-Null
    Assert-RegularDirectory $pluginRoot
    if (Test-Path -LiteralPath $dest) {
        Assert-RegularDirectory $dest
        Get-RegularTreeFiles $dest | Out-Null
        $installedDll = Join-Path $dest 'AdvancedMedicine.dll'
        if (Test-Path -LiteralPath $installedDll) {
            $probe = [System.IO.File]::Open($installedDll, 'Open', 'Read', 'None')
            $probe.Dispose()
        }
        $backup = Join-Path $PSScriptRoot ('dump/backups/deploy-' + [datetime]::Now.ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8))
        New-Item -ItemType Directory -Path $backup | Out-Null
        Copy-Item -LiteralPath $dest -Destination (Join-Path $backup 'AdvancedMedicine') -Recurse
        Write-Host "Previous plugin backed up to $backup"
        foreach ($entry in Get-ChildItem -LiteralPath $dest -Force) {
            if ($entry.Name -notin 'AdvancedMedicine.dll', 'data') {
                Copy-Item -LiteralPath $entry.FullName -Destination $staged -Recurse
            }
        }
        [System.IO.Directory]::Move($dest, $previous)
    }
    try {
        [System.IO.Directory]::Move($staged, $dest)
    } catch {
        if (Test-Path -LiteralPath $previous) {
            $keepPrevious = $true
            [System.IO.Directory]::Move($previous, $dest)
            $keepPrevious = $false
        }
        throw
    }
} finally {
    try {
        if (-not $keepPrevious -and (Test-Path -LiteralPath $transaction)) {
            Assert-RegularDirectory $transaction
            $resolved = (Resolve-Path -LiteralPath $transaction).ProviderPath
            if ($resolved -ne $transaction -or (Split-Path -Parent $resolved) -ne $bepInEx) {
                throw "Unexpected deploy staging directory: '$resolved'."
            }
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    } finally {
        $lock.Dispose()
    }
}
Write-Host "Local deployment verified: $dest"
Write-Host "SHA256: $dllHash"
