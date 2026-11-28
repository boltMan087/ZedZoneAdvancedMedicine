$ErrorActionPreference='Stop'
$s=Get-Content (Join-Path $PSScriptRoot 'dump/showcase-session.json') -Raw | ConvertFrom-Json
if(Get-Process -Id $s.pid -ErrorAction SilentlyContinue){Stop-Process -Id $s.pid}
Remove-Item -LiteralPath (Join-Path $s.run stop) -ErrorAction SilentlyContinue
Remove-Item -LiteralPath (Join-Path $s.run state.json) -ErrorAction SilentlyContinue
Copy-Item (Join-Path $PSScriptRoot '../bin/Release/AdvancedMedicine.dll') (Join-Path $s.game 'BepInEx/plugins/AdvancedMedicine/AdvancedMedicine.dll') -Force
$env:ADVANCED_MEDICINE_TEST_DIR=$s.run
$env:ADVANCED_MEDICINE_SHOWCASE='1'
$p=Start-Process -FilePath (Join-Path $s.game 'ZEDZONE.exe') -WorkingDirectory $s.game -ArgumentList @('-screen-fullscreen','0','-screen-width','1600','-screen-height','900','-logFile',('"'+(Join-Path $s.run 'Player.log')+'"')) -PassThru
$s.pid=$p.Id
$s | ConvertTo-Json | Set-Content (Join-Path $PSScriptRoot 'dump/showcase-session.json')
$p.Id
