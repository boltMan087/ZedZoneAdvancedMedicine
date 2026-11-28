Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap 32, 32
$bmp.SetPixel(0, 0, [System.Drawing.Color]::Red)
$bmp.Dispose()
Write-Host "System.Drawing works!"
