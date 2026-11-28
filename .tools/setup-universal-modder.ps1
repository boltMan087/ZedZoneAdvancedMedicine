# Install the pinned Universal Modder CLI in a project-local environment.
$ErrorActionPreference = "Stop"
$toolRoot = Join-Path $PSScriptRoot "universal-modder"
New-Item -ItemType Directory -Path $toolRoot -Force | Out-Null
$uv = Join-Path $toolRoot "uv.exe"
$uvVersion = "0.13.9"
$revision = "3c4ac6c38e411b8c543bce217eae197039516bfc"

if (-not (Test-Path -LiteralPath $uv)) {
    $downloadDir = Join-Path $toolRoot ([System.IO.Path]::GetRandomFileName())
    New-Item -ItemType Directory -Path $downloadDir | Out-Null
    try {
        $zip = Join-Path $downloadDir "uv.zip"
        Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/astral-sh/uv/releases/download/$uvVersion/uv-x86_64-pc-windows-msvc.zip" -OutFile $zip
        Expand-Archive -LiteralPath $zip -DestinationPath $downloadDir
        Copy-Item -LiteralPath (Join-Path $downloadDir "uv.exe") -Destination $uv
    } finally {
        $resolvedDownloadDir = [System.IO.Path]::GetFullPath($downloadDir)
        $allowedRoot = [System.IO.Path]::GetFullPath($toolRoot) + [System.IO.Path]::DirectorySeparatorChar
        if (-not $resolvedDownloadDir.StartsWith($allowedRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "Unexpected download directory '$resolvedDownloadDir'."
        }
        Remove-Item -LiteralPath $resolvedDownloadDir -Recurse -Force
    }
}

$previousPythonDir = $env:UV_PYTHON_INSTALL_DIR
try {
    $env:UV_PYTHON_INSTALL_DIR = Join-Path $toolRoot "python"
    $venv = Join-Path $toolRoot "venv"
    $python = Join-Path $venv "Scripts\python.exe"
    if (-not (Test-Path -LiteralPath $python)) {
        & $uv venv --python 3.12 $venv
        if ($LASTEXITCODE -ne 0) { throw "uv venv failed ($LASTEXITCODE)." }
    }
    & $uv pip install --python $python "git+https://github.com/rehan-remade/universal-modder@$revision"
    if ($LASTEXITCODE -ne 0) { throw "Universal Modder installation failed ($LASTEXITCODE)." }
    & (Join-Path $venv "Scripts\um.exe") --version
    if ($LASTEXITCODE -ne 0) { throw "Universal Modder verification failed ($LASTEXITCODE)." }
} finally {
    $env:UV_PYTHON_INSTALL_DIR = $previousPythonDir
}
