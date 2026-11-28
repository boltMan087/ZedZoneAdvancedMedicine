Add-Type -AssemblyName System.Drawing
$p1 = "C:\Program Files (x86)\Steam\steamapps\common\ZED ZONE\ZEDZONE_Data\StreamingAssets\PaintDecals\icon_medical.png"
$img1 = [System.Drawing.Image]::FromFile($p1)
Write-Host "icon_medical.png: $($img1.Width)x$($img1.Height)"
$img1.Dispose()

$p2 = "C:\Program Files (x86)\Steam\steamapps\common\ZED ZONE\ZEDZONE_Data\StreamingAssets\TileMapTextures\TerrainTile\3.png"
$img2 = [System.Drawing.Image]::FromFile($p2)
Write-Host "TerrainTile 3.png: $($img2.Width)x$($img2.Height)"
$img2.Dispose()
