<#
.SYNOPSIS
    契约同步检查：contracts/ 下的内容一旦变化，contracts/VERSION 必须同时 bump。

.DESCRIPTION
    对 contracts/ 下所有文件按路径排序后做指纹（SHA256），与 contracts/.lock 中记录的
    "版本|指纹" 比对：
      - 无 .lock        → 视为首次登记，写入并通过
      - 完全一致        → 通过
      - 指纹变、版本未变 → 失败（最常见的错误：悄悄改契约不同步版本）
      - 指纹变、版本也变 → 更新 .lock 并通过
#>

$ErrorActionPreference = "Stop"

$contractsDir = Join-Path (Split-Path -Parent $PSScriptRoot) "contracts"
$lockFile = Join-Path $contractsDir ".lock"

if (-not (Test-Path $contractsDir)) {
    Write-Host "contracts 目录不存在" -ForegroundColor Red
    exit 1
}

$files = Get-ChildItem -Path $contractsDir -Recurse -File |
    Where-Object { $_.Name -ne ".lock" } |
    Sort-Object FullName

if ($files.Count -eq 0) {
    Write-Host "contracts 目录为空" -ForegroundColor Red
    exit 1
}

$sb = New-Object System.Text.StringBuilder
foreach ($f in $files) {
    $rel = $f.FullName.Substring($contractsDir.Length + 1).Replace('\', '/')
    $h = (Get-FileHash -Path $f.FullName -Algorithm SHA256).Hash
    [void]$sb.Append($rel).Append(':').Append($h).Append("`n")
}

$sha = [System.Security.Cryptography.SHA256]::Create()
try {
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($sb.ToString())
    $fingerprint = ([System.BitConverter]::ToString($sha.ComputeHash($bytes)) -replace '-', '').ToLowerInvariant()
}
finally {
    $sha.Dispose()
}

$version = (Get-Content (Join-Path $contractsDir "VERSION") -Raw).Trim()
$current = "$version|$fingerprint"

if (-not (Test-Path $lockFile)) {
    Set-Content -Path $lockFile -Value $current -Encoding ASCII
    Write-Host "首次登记契约指纹（$version），已写入 contracts/.lock" -ForegroundColor Yellow
    exit 0
}

$previous = (Get-Content $lockFile -Raw).Trim()
if ($previous -eq $current) {
    Write-Host "契约未变更（$version）" -ForegroundColor Green
    exit 0
}

$previousVersion = ($previous -split '\|')[0]
if ($previousVersion -eq $version) {
    Write-Host "契约内容已变更，但 contracts/VERSION 仍为 $version。" -ForegroundColor Red
    Write-Host "请 bump 版本后重新运行（改契约必须改版本）。" -ForegroundColor Red
    exit 1
}

Set-Content -Path $lockFile -Value $current -Encoding ASCII
Write-Host "契约版本 $previousVersion -> $version，已更新指纹" -ForegroundColor Yellow
exit 0
