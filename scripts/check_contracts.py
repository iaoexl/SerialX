#!/usr/bin/env python3
"""契约同步检查（check-contracts.ps1 的跨平台等价实现，供无 pwsh 的 CI 使用）。

规则：contracts/ 内容变化时，contracts/VERSION 必须同时 bump。
"""

from __future__ import annotations

import hashlib
import sys
from pathlib import Path


def main() -> int:
    root = Path(__file__).resolve().parent.parent
    contracts = root / "contracts"
    if not contracts.is_dir():
        print("contracts 目录不存在")
        return 1

    files = sorted(
        p for p in contracts.rglob("*") if p.is_file() and p.name != ".lock"
    )
    if not files:
        print("contracts 目录为空")
        return 1

    lines = []
    for p in files:
        rel = p.relative_to(contracts).as_posix()
        lines.append(f"{rel}:{hashlib.sha256(p.read_bytes()).hexdigest()}\n")
    fingerprint = hashlib.sha256("".join(lines).encode("utf-8")).hexdigest()

    version = (contracts / "VERSION").read_text(encoding="utf-8").strip()
    current = f"{version}|{fingerprint}"

    lock = contracts / ".lock"
    if not lock.exists():
        lock.write_text(current + "\n", encoding="utf-8")
        print(f"首次登记契约指纹（{version}），已写入 contracts/.lock")
        return 0

    previous = lock.read_text(encoding="utf-8").strip()
    if previous == current:
        print(f"契约未变更（{version}）")
        return 0

    previous_version = previous.split("|")[0]
    if previous_version == version:
        print(f"契约内容已变更，但 contracts/VERSION 仍为 {version}")
        print("请 bump 版本后重新运行（改契约必须改版本）")
        return 1

    lock.write_text(current + "\n", encoding="utf-8")
    print(f"契约版本 {previous_version} -> {version}，已更新指纹")
    return 0


if __name__ == "__main__":
    sys.exit(main())
