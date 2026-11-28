# Decompile ZED ZONE (GameAssembly.dll -> IL -> C#) into .tools/dump/cs
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "env.ps1")

$gameDir = $env:ZEDZONE_DIR
if (-not (Test-Path (Join-Path $gameDir "GameAssembly.dll"))) {
    throw "ZED ZONE not found at '$gameDir'. Set `$env:ZEDZONE_DIR before running."
}

$cpp2il = Join-Path $PSScriptRoot "cpp2il\Cpp2IL.exe"
if (-not (Test-Path $cpp2il)) {
    throw "Cpp2IL.exe not found at '$cpp2il'."
}

$ilDir = Join-Path $PSScriptRoot "dump\il"
$csDir = Join-Path $PSScriptRoot "dump\cs"
New-Item -ItemType Directory -Force $ilDir, $csDir | Out-Null

Write-Host "[1/2] Running Cpp2IL on '$gameDir'..."
& $cpp2il `
    --game-path $gameDir `
    --exe-name ZEDZONE `
    --output-as dll_il_recovery `
    --use-processor attributeanalyzer,attributeinjector `
    --output-to $ilDir

if ($LASTEXITCODE -ne 0) {
    throw "Cpp2IL failed with exit code $LASTEXITCODE"
}

$asmCSharp = Join-Path $ilDir "Assembly-CSharp.dll"
if (-not (Test-Path $asmCSharp)) {
    throw "Expected recovered assembly '$asmCSharp' was not generated."
}

Write-Host "[2/2] Decompiling Assembly-CSharp.dll with ilspycmd..."
& ilspycmd -p -o $csDir $asmCSharp -r $ilDir
if ($LASTEXITCODE -ne 0) {
    throw "ilspycmd failed with exit code $LASTEXITCODE"
}

$count = (Get-ChildItem $csDir -Recurse -Filter *.cs).Count
Write-Host "Done: $count C# files written to $csDir"
