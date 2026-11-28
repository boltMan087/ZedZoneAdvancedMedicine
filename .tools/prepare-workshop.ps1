# Build Release DLL and package Steam Workshop artifacts under workshop/
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "env.ps1")

$projectRoot = Split-Path -Parent $PSScriptRoot

Write-Host "[1/3] Running complete quality gates and checking game-test proof..."
$previousSkipDeploy = $env:SkipGameDeploy
try {
    $env:SkipGameDeploy = 'true'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $projectRoot '.agents/skills/quality-gates/verify.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'Quality gates failed. Workshop staging was not changed.' }
} finally {
    $env:SkipGameDeploy = $previousSkipDeploy
}
$python = Join-Path $PSScriptRoot 'universal-modder/venv/Scripts/python.exe'
& $python (Join-Path $PSScriptRoot 'release_proof.py')
if ($LASTEXITCODE -ne 0) { throw 'Current-build game verification is required. Workshop staging was not changed.' }

$releaseDll = Join-Path $projectRoot "bin\Release\AdvancedMedicine.dll"
if (-not (Test-Path $releaseDll)) {
    throw "Release DLL not found at '$releaseDll'."
}

$workshopDir = Join-Path $projectRoot "workshop"
New-Item -ItemType Directory -Path $workshopDir -Force | Out-Null
$workshop = Get-Item -LiteralPath $workshopDir -Force
if ($workshop.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
    throw "Workshop directory must be a regular directory: '$workshopDir'."
}
$vdfPath = Join-Path $workshopDir "workshop.vdf"
if (Test-Path -LiteralPath $vdfPath) {
    & $python (Join-Path $PSScriptRoot 'release_proof.py') vdf
    if ($LASTEXITCODE -ne 0) { throw 'Workshop VDF does not point at this checkout. Workshop staging was not changed.' }
}
$contentDir = Join-Path $workshopDir "content"
$expectedContentDir = [System.IO.Path]::GetFullPath((Join-Path $projectRoot "workshop\content"))
if (Test-Path -LiteralPath $contentDir) {
    $staging = Get-Item -LiteralPath $expectedContentDir -Force
    if (-not $staging.PSIsContainer -or ($staging.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
        throw "Staging directory must be a regular directory: '$contentDir'."
    }
    $resolvedContentDir = (Resolve-Path -LiteralPath $expectedContentDir).ProviderPath
    if ($resolvedContentDir -ne $expectedContentDir -or (Split-Path -Parent $resolvedContentDir) -ne $workshop.FullName) {
        throw "Unexpected staging directory '$resolvedContentDir'."
    }
    Remove-Item -LiteralPath $resolvedContentDir -Recurse -Force
}
New-Item -ItemType Directory -Force $contentDir | Out-Null

Write-Host "[2/3] Staging DLL and building .zedmod archive..."
$stagedDll = Join-Path $contentDir "AdvancedMedicine.dll"
Copy-Item $releaseDll $stagedDll -Force

$zedmodPath = Join-Path $workshopDir "AdvancedMedicine.zedmod"
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression
$temporaryArchive = Join-Path $workshopDir ([System.IO.Path]::GetRandomFileName())
try {
    $archive = [System.IO.Compression.ZipFile]::Open($temporaryArchive, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $stagedDll, "AdvancedMedicine.dll") | Out-Null
    } finally {
        $archive.Dispose()
    }
    Move-Item -LiteralPath $temporaryArchive -Destination $zedmodPath -Force
} finally {
    if (Test-Path -LiteralPath $temporaryArchive) { Remove-Item -LiteralPath $temporaryArchive -Force }
}

& $python (Join-Path $PSScriptRoot 'release_proof.py') package
if ($LASTEXITCODE -ne 0) { throw 'Workshop archive verification failed.' }

if (-not (Test-Path $vdfPath)) {
    $vdfContentDir = $contentDir.Replace('\', '\\')
    $vdfPreview = (Join-Path $workshopDir "preview.png").Replace('\', '\\')
    $vdf = @"
"workshopitem"
{
	"appid"		"1211600"
	"publishedfileid"		"0"
	"contentfolder"		"$vdfContentDir"
	"previewfile"		"$vdfPreview"
	"visibility"		"0"
	"title"		"Advanced Medicine [ALPHA]"
	"description"		"Alpha version. Bugs and unexpected behavior may occur. Advanced medicine, trauma, heavy bleeding, fractures, blood loss stages, and medical items for ZED ZONE. Requires ZED ZONE code mod loader (BepInEx IL2CPP / DLL Mods, Workshop ID 3834614258)."
	"changenote"		"Release"
}
"@
    Set-Content -Path $vdfPath -Value $vdf -Encoding UTF8
    Write-Host "[3/3] Created template $vdfPath (add workshop/preview.png before uploading with SteamCMD)."
} else {
    Write-Host "[3/3] Preserved existing $vdfPath."
}

Write-Host "Prepared:"
Write-Host "  - $stagedDll"
Write-Host "  - $zedmodPath"
Write-Host "  - $vdfPath"
