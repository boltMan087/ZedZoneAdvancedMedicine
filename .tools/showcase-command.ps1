param([Parameter(Mandatory=$true)][string]$Scene, [string]$Output)
$ErrorActionPreference = 'Stop'
$session = Get-Content (Join-Path $PSScriptRoot 'dump/showcase-session.json') -Raw | ConvertFrom-Json
$requestId = [guid]::NewGuid().ToString('N')
$request = Join-Path $session.run 'request.json'
$response = Join-Path $session.run ($requestId + '.json')
@{id=$requestId;scenario=$Scene} | ConvertTo-Json | Set-Content ($request + '.tmp') -Encoding utf8
Move-Item -LiteralPath ($request + '.tmp') -Destination $request
for($attempt=0;$attempt -lt 100;$attempt++) {
    if(Test-Path $response) {break}
    Start-Sleep -Milliseconds 100
}
Get-Content $response
if($Output) {
    Start-Sleep -Seconds 2
    $window = (Get-Process -Id $session.pid).MainWindowHandle
    & (Join-Path $PSScriptRoot 'universal-modder/venv/Scripts/um.exe') win shot $Output --hwnd $window --scale 0.5
}
