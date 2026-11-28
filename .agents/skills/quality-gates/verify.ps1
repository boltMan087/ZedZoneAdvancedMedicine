# Quality gates for Advanced Medicine
$ErrorActionPreference = "Stop"

$skillDir = $PSScriptRoot
$projectRoot = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $skillDir))
$envScript = Join-Path $projectRoot ".tools\env.ps1"
if (Test-Path $envScript) {
    . $envScript
}

$failed = 0

function Pass([string]$name, [string]$detail) {
    Write-Host "[PASS] $name - $detail" -ForegroundColor Green
}

function Fail([string]$name, [string]$detail) {
    Write-Host "[FAIL] $name - $detail" -ForegroundColor Red
    $script:failed++
}

# Gate 1: Release build with warnings as errors
$csproj = Join-Path $projectRoot "AdvancedMedicine.csproj"
$buildOutput = & dotnet build $csproj -c Release -nologo -warnaserror 2>&1
if ($LASTEXITCODE -eq 0) {
    Pass "build" "dotnet build -c Release -warnaserror succeeded"
} else {
    $tail = ($buildOutput | Select-Object -Last 15) -join "`n"
    Fail "build" "dotnet build failed (exit $LASTEXITCODE)`n$tail"
}

# Gate 2: No raw C# 'is'/'as' casts on IL2CPP proxy types
$il2cppTypes = @(
    "BasicCharacterController",
    "HumanCharacterController",
    "ZombieController",
    "HordeZombieController",
    "ItemAttr",
    "ItemAttr_Food",
    "BasicItemUI",
    "CharacterBodyPartUI",
    "CharacterData"
)
$castPattern = "\b(?:is|as)\s+(?:" + ($il2cppTypes -join "|") + ")\b"
$srcDir = Join-Path $projectRoot "src"
$badCasts = @()
foreach ($file in Get-ChildItem $srcDir -Recurse -Filter *.cs) {
    $lines = Get-Content $file.FullName
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $codeLine = $lines[$i] -replace '//.*$', ''
        if ($codeLine -match $castPattern) {
            $rel = $file.FullName.Substring($projectRoot.Length + 1).Replace('\', '/')
            $badCasts += "${rel}:$($i + 1): $($lines[$i].Trim())"
        }
    }
}
if ($badCasts.Count -eq 0) {
    Pass "il2cpp-casts" "no raw 'is'/'as' casts on IL2CPP proxy types"
} else {
    Fail "il2cpp-casts" ("use .TryCast<T>() instead:`n  " + ($badCasts -join "`n  "))
}

# Gate 3: Release hygiene - debug flags must default to false
$pluginText = Get-Content (Join-Path $srcDir "Plugin.cs") -Raw
$configText = Get-Content (Join-Path $srcDir "Trauma\TraumaConfig.cs") -Raw
$hygieneErrors = @()
if ($pluginText -notmatch 'Config\.Bind\(\s*"Debug"\s*,\s*"LogHealthEvents"\s*,\s*false\b') {
    $hygieneErrors += "src/Plugin.cs: LogHealthEvents default is not false"
}
if ($configText -notmatch 'cfg\.Bind\(\s*"Debug"\s*,\s*"EnableTestTools"\s*,\s*false\b') {
    $hygieneErrors += "src/Trauma/TraumaConfig.cs: EnableTestTools default is not false"
}
if ($configText -notmatch 'cfg\.Bind\(\s*"Debug"\s*,\s*"AutoDumpGameData"\s*,\s*false\b') {
    $hygieneErrors += "src/Trauma/TraumaConfig.cs: AutoDumpGameData default is not false"
}
if ($hygieneErrors.Count -eq 0) {
    Pass "release-hygiene" "all [Debug] config flags default to false"
} else {
    Fail "release-hygiene" ($hygieneErrors -join "; ")
}

# Gate 4: Unique item IDs in MedItems.cs
$medItemsText = Get-Content (Join-Path $srcDir "Items\MedItems.cs") -Raw
$idMatches = [regex]::Matches($medItemsText, '\bId\s*=\s*(\d+)\b')
$ids = @($idMatches | ForEach-Object { $_.Groups[1].Value })
$dupes = @($ids | Group-Object | Where-Object { $_.Count -gt 1 } | ForEach-Object { $_.Name })
if ($ids.Count -gt 0 -and $dupes.Count -eq 0) {
    Pass "item-ids" "$($ids.Count) unique item IDs in src/Items/MedItems.cs"
} else {
    Fail "item-ids" "found $($ids.Count) IDs; duplicates: $($dupes -join ', ')"
}

# Gate 5: Pure logic and data unit tests
$testProj = Join-Path $projectRoot "tests\AdvancedMedicine.Tests\AdvancedMedicine.Tests.csproj"
$testOutput = & dotnet run --project $testProj -c Release -nologo 2>&1
if ($LASTEXITCODE -eq 0) {
    $summary = ($testOutput | Select-Object -Last 1)
    Pass "unit-tests" "$summary"
} else {
    $tail = ($testOutput | Select-Object -Last 15) -join "`n"
    Fail "unit-tests" "tests failed (exit $LASTEXITCODE)`n$tail"
}

# Gate 6: Readiness/timeouts must be testable without launching the game.
$python = Join-Path $projectRoot '.tools\universal-modder\venv\Scripts\python.exe'
if (-not (Test-Path -LiteralPath $python)) {
    Fail 'game-harness' 'project Python is missing; run .tools/setup-universal-modder.ps1'
} else {
    $harnessOutput = & $python (Join-Path $projectRoot '.tools\test-python.py') 2>&1
    if ($LASTEXITCODE -eq 0) {
        Pass 'game-harness' 'readiness budgets and exact-build release-proof regressions passed'
    } else {
        Fail 'game-harness' (($harnessOutput | Select-Object -Last 15) -join "`n")
    }
}

if ($failed -gt 0) {
    Write-Host "`nQuality gates failed: $failed gate(s) did not pass." -ForegroundColor Red
    exit 1
}
Write-Host "`nAll quality gates passed." -ForegroundColor Green
exit 0
