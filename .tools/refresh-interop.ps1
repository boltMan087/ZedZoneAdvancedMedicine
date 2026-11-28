param([string]$GameDir = '')
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'env.ps1')
if ($GameDir) { $env:ZEDZONE_DIR = [System.IO.Path]::GetFullPath($GameDir) }
$python = Join-Path $PSScriptRoot 'universal-modder/venv/Scripts/python.exe'
if (-not (Test-Path -LiteralPath $python)) { throw 'Run .tools/setup-universal-modder.ps1 first.' }
& $python (Join-Path $PSScriptRoot 'refresh-interop.py')
if ($LASTEXITCODE -ne 0) { throw "Interop refresh failed ($LASTEXITCODE). Existing references were not approved." }
