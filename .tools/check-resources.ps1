$asm = [System.Reflection.Assembly]::LoadFrom("C:\projects\advanced medicine\bin\Release\AdvancedMedicine.dll")
Write-Host "Embedded resources count: $($asm.GetManifestResourceNames().Count)"
foreach ($name in $asm.GetManifestResourceNames()) {
    Write-Host " - $name"
}
