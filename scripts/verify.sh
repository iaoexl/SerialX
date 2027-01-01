#!/usr/bin/env bash
# SerialX 唯一验证入口（Linux / macOS）。等价于 scripts/verify.ps1。
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"

step() {
    echo
    echo "==> $1"
    shift
    "$@"
}

step "还原依赖"           dotnet restore SerialX.sln
step "格式检查"           dotnet format SerialX.sln --verify-no-changes --verbosity minimal
step "编译（警告即错误）" dotnet build SerialX.sln -c Release --no-restore -warnaserror
step "单元测试"           dotnet test tests/SerialX.Core.Tests --no-build -c Release
step "集成测试"           dotnet test tests/SerialX.Integration.Tests --no-build -c Release
step "分层规则"           dotnet test tests/SerialX.Arch.Tests --no-build -c Release

echo
echo "全部通过。"
