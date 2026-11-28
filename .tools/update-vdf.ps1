$ErrorActionPreference = "Stop"

$projectRoot = Split-Path -Parent $PSScriptRoot
$enPath = Join-Path $projectRoot "workshop\DESCRIPTION_EN.txt"
$vdfPath = Join-Path $projectRoot "workshop\workshop.vdf"

$en = (Get-Content $enPath -Raw -Encoding UTF8).Trim()

# Ensure description is strictly under 8000 bytes (Steam API limit)
$descBytes = [System.Text.Encoding]::UTF8.GetByteCount($en)
Write-Host "Description length: $($en.Length) chars, $descBytes bytes"
if ($descBytes -gt 7900) {
    throw "Description exceeds 7900 bytes!"
}

$escapedDesc = $en.Replace('"', '\"')
$changePath = Join-Path $projectRoot 'workshop\CHANGELOG.txt'
$change = (Get-Content -LiteralPath $changePath -Raw -Encoding UTF8).Trim().Replace('"', '\"')

$contentFolder = (Join-Path $projectRoot "workshop\content").Replace('\', '\\')
$previewFile = (Join-Path $projectRoot "workshop\preview.png").Replace('\', '\\')

$vdfTemplate = @"
"workshopitem"
{
	"appid"		"1211600"
	"publishedfileid"		"3841409746"
	"contentfolder"		"$contentFolder"
	"previewfile"		"$previewFile"
	"visibility"		"0"
	"title"		"Advanced Medicine [ALPHA]"
	"description"		"$escapedDesc"
	"changenote"		"$change"
}
"@

[System.IO.File]::WriteAllText($vdfPath, $vdfTemplate, (New-Object System.Text.UTF8Encoding($false)))
Write-Host "Successfully updated $vdfPath with English description (size: $($vdfTemplate.Length))."
