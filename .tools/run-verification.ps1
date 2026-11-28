param([switch]$Single)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'env.ps1')
$python = Join-Path $PSScriptRoot 'universal-modder/venv/Scripts/python.exe'
$arguments = @((Join-Path $PSScriptRoot 'run-verification.py'))
if ($Single) { $arguments += '--single' }
& $python -u @arguments
if ($LASTEXITCODE -ne 0) { throw "Game verification failed ($LASTEXITCODE)." }
