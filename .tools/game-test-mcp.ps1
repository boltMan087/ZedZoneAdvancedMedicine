$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot 'game-test-mcp.py'
$projectPython = Join-Path $PSScriptRoot 'universal-modder/venv/Scripts/python.exe'
if (Test-Path -LiteralPath $projectPython) {
    & $projectPython $script
} elseif (Get-Command py.exe -ErrorAction SilentlyContinue) {
    & py.exe -3 $script
} else {
    & python.exe $script
}
exit $LASTEXITCODE
