$ErrorActionPreference = 'Stop'
$python = Join-Path $PSScriptRoot 'universal-modder\venv\Scripts\python.exe'
if (-not (Test-Path -LiteralPath $python)) { throw 'Run .tools/setup-universal-modder.ps1 first.' }
& $python (Join-Path $PSScriptRoot 'draw-medical-icons.py')
if ($LASTEXITCODE -ne 0) { throw 'Medical icon generation failed.' }
