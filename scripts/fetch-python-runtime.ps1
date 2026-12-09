param(
    [string]$Version = '3.12.10',
    [string]$Url = 'https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip',
    [string]$ExpectedMd5 = 'fe8ef205f2e9c3ba44d0cf9954e1abd3',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$runtimeDir = Join-Path $root 'python/runtime'
$zipPath = Join-Path ([System.IO.Path]::GetTempPath()) "python-$Version-embed-amd64.zip"

if (Test-Path $runtimeDir) {
    if (-not $Force) {
        Write-Host "Python runtime already present: $runtimeDir"
        exit 0
    }

    Remove-Item $runtimeDir -Recurse -Force
}

Write-Host "Downloading CPython $Version embeddable package..."
Invoke-WebRequest -Uri $Url -OutFile $zipPath

$md5 = (Get-FileHash -Path $zipPath -Algorithm MD5).Hash.ToLowerInvariant()
$expected = $ExpectedMd5.ToLowerInvariant()
if ($md5 -ne $expected) {
    Remove-Item $zipPath -Force -ErrorAction SilentlyContinue
    throw "MD5 mismatch: expected $expected, actual $md5"
}

$sha256 = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()

New-Item -ItemType Directory -Force -Path $runtimeDir | Out-Null
Expand-Archive -Path $zipPath -DestinationPath $runtimeDir -Force
Remove-Item $zipPath -Force

$manifestPath = Join-Path $root 'artifacts/preview/python-runtime-manifest.json'
New-Item -ItemType Directory -Force -Path (Split-Path $manifestPath) | Out-Null
$manifest = [ordered]@{
    version     = $Version
    source      = $Url
    md5         = $md5
    sha256      = $sha256
    extractedTo = 'python/runtime'
}
$json = $manifest | ConvertTo-Json -Depth 3
[System.IO.File]::WriteAllText($manifestPath, $json, [System.Text.UTF8Encoding]::new($false))

Write-Host "Python runtime ready: $runtimeDir"
Write-Host "Manifest: $manifestPath"
