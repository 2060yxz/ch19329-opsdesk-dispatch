#!/usr/bin/env python3
"""把变体 B 覆盖到工作区（验证「另一种正确写法也能通过判分器」）。

用法:
    python3 scripts/apply_variant.py            # 覆盖到 env/
    python3 scripts/apply_variant.py --restore  # 还原出厂基线
"""

from __future__ import annotations

import argparse
import shutil
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
REF = REPO / "solution/variant-b/src/OpsDesk"
ENV_APP = REPO / "env/src/OpsDesk"
BACKUP = REPO / "env/.baseline-backup"


def apply():
    if BACKUP.exists():
        print("已存在出厂基线备份，跳过备份。")
    else:
        BACKUP.parent.mkdir(parents=True, exist_ok=True)
        shutil.copytree(ENV_APP, BACKUP)
        print(f"出厂基线已备份到 {BACKUP}")
    for src in REF.rglob("*"):
        if src.is_dir():
            continue
        rel = src.relative_to(REF)
        dst = ENV_APP / rel
        dst.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src, dst)
        print(f"覆盖 {rel}")


def restore():
    if not BACKUP.exists():
        print("没有出厂基线备份可还原。", file=sys.stderr)
        return 1
    shutil.rmtree(ENV_APP)
    shutil.copytree(BACKUP, ENV_APP)
    print("已还原出厂基线。")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--restore", action="store_true")
    args = parser.parse_args()
    if args.restore:
        return restore()
    apply()
    return 0


if __name__ == "__main__":
    sys.exit(main())
