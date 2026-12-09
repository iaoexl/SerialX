<#
.SYNOPSIS
    SerialX 唯一验证入口。agent 提交前必须跑通，并贴出完整输出。

.DESCRIPTION
    依次执行：还原 → 格式检查 → 编译（警告即错误）→ 单元测试 → 集成测试 → 分层规则 → 契约同步。
    任何一步失败立即中止并返回非零退出码。

.NOTES
    兼容 Windows PowerShell 5.1 与 PowerShell 7+。
#>

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$failed = $null

Push-Location $root
try {
    function Invoke-Step {
        param(
            [Parameter(Mandatory = $true)][string] $Name,
            [Parameter(Mandatory = $true)][scriptblock] $Action
        )

        Write-Host ""
        Write-Host "==> $Name" -ForegroundColor Cyan
        & $Action
        if ($LASTEXITCODE -ne 0) {
            throw "$Name 失败（退出码 $LASTEXITCODE）"
        }
    }

    Invoke-Step -Name "还原依赖" -Action { dotnet restore SerialX.sln }
    Invoke-Step -Name "格式检查" -Action { dotnet format SerialX.sln --verify-no-changes --verbosity minimal }
    Invoke-Step -Name "编译（警告即错误）" -Action { dotnet build SerialX.sln -c Release --no-restore -warnaserror }
    Invoke-Step -Name "单元测试" -Action { dotnet test tests/SerialX.Core.Tests --no-build -c Release }
    Invoke-Step -Name "集成测试" -Action { dotnet test tests/SerialX.Integration.Tests --no-build -c Release }
    Invoke-Step -Name "分层规则" -Action { dotnet test tests/SerialX.Arch.Tests --no-build -c Release }
    Invoke-Step -Name "契约同步" -Action { & (Join-Path $PSScriptRoot "check-contracts.ps1") }

    Write-Host ""
    Write-Host "全部通过。" -ForegroundColor Green
}
catch {
    $failed = $_.Exception.Message
    Write-Host ""
    Write-Host "验证失败：$failed" -ForegroundColor Red
}
finally {
    Pop-Location
}

if ($null -ne $failed) { exit 1 }
exit 0
