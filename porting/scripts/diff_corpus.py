#!/usr/bin/env python3
"""差分语料的录制与校验工具。

README（`corpus/README.md`）描述了它，但此前从未落地。本脚本按那份纪律实现：

命名：`<case>.input.json` / `<case>.expected.json`。

输入约定（与 README 一致）：
  - 文件里若有 `payload` 键：该键的值被序列化后送入被测程序 stdin。
  - 没有 `payload`：整个文件原样送入 stdin。

用法：
    # 用参照实现录制期望值（唯一合法来源；禁止手写 .expected.json）
    python diff_corpus.py record --dir corpus --program "node apps/cli/dist/index.js --profile web --dump-config"

    # 对某个实现校验（C# 侧、或上游参照实现自检）
    python diff_corpus.py verify --dir corpus --program "dotnet run --project src/Dsh.Cli"

    # 只列语料与状态
    python diff_corpus.py list --dir corpus

纪律（与 corpus/README.md 第 1、2 条一致）：
  - `record` 是 `.expected.json` 的唯一写入者。手写即失去语料资格。
  - 会话 JSONL 的比较**按字节**，不按 JSON 语义（字段顺序本身是契约，见 S002/C013）。
    ⇒ 本脚本**没有** `--json-canonical` 开关，也不打算加。
  - 每条语料的 `note` 必须非空，否则拒绝录制。
"""

from __future__ import annotations

import argparse
import json
import shutil
import subprocess
import sys
from pathlib import Path

EXPECTED = ".expected.json"
INPUT = ".input.json"


def cases(directory: Path) -> list[str]:
    """目录下的语料名（按 `<case>.input.json` 发现）。"""
    return sorted(p.name[: -len(INPUT)] for p in directory.glob(f"*{INPUT}"))


def stdin_payload(input_path: Path) -> bytes:
    """按 README 的约定算 stdin 字节。"""
    raw = input_path.read_bytes()
    try:
        document = json.loads(raw)
    except json.JSONDecodeError:
        return raw  # 不是 JSON：整个文件原样送入
    if isinstance(document, dict) and "payload" in document:
        return json.dumps(document["payload"], ensure_ascii=False).encode("utf-8")
    return raw


def run(program: str, payload: bytes) -> tuple[int, bytes, bytes]:
    """跑被测程序，返回 (rc, stdout, stderr)。program 按 shell 风格切分。"""
    parts = program.split()
    proc = subprocess.run(
        parts,
        input=payload,
        capture_output=True,
        timeout=180,
    )
    return proc.returncode, proc.stdout, proc.stderr


def note_of(input_path: Path) -> str:
    try:
        document = json.loads(input_path.read_text(encoding="utf-8"))
    except (json.JSONDecodeError, UnicodeDecodeError):
        return ""
    return (document.get("note") or "").strip() if isinstance(document, dict) else ""


def record(directory: Path, program: str, force: bool) -> int:
    names = cases(directory)
    if not names:
        print(f"{directory} 下没有 *{INPUT}")
        return 1

    failures = 0
    for name in names:
        input_path = directory / f"{name}{INPUT}"
        expected_path = directory / f"{name}{EXPECTED}"

        note = note_of(input_path)
        if not note:
            print(f"REFUSE {name}: {INPUT} 里没有非空 note（README 第 4 条）")
            failures += 1
            continue

        if expected_path.exists() and not force:
            print(f"SKIP   {name}: 已存在 {EXPECTED}（要重录加 --force）")
            continue

        code, out, err = run(program, stdin_payload(input_path))
        if code != 0:
            print(f"FAIL   {name}: 参照实现退出码 {code}\n{err.decode('utf-8', 'replace')[:400]}")
            failures += 1
            continue

        expected_path.write_bytes(out)
        print(f"RECORD {name}: {len(out)} bytes")
    return 0 if failures == 0 else 1


def verify(directory: Path, program: str) -> int:
    names = cases(directory)
    if not names:
        print(f"{directory} 下没有 *{INPUT}")
        return 1

    passed = failed = missing = 0
    for name in names:
        input_path = directory / f"{name}{INPUT}"
        expected_path = directory / f"{name}{EXPECTED}"
        if not expected_path.exists():
            print(f"MISSING {name}: 还没有 {EXPECTED}（先 record）")
            missing += 1
            continue

        expected = expected_path.read_bytes()
        code, out, err = run(program, stdin_payload(input_path))
        if code != 0:
            print(f"FAIL   {name}: 被测程序退出码 {code}\n{err.decode('utf-8', 'replace')[:400]}")
            failed += 1
            continue

        if out == expected:
            passed += 1
            print(f"OK     {name}")
            continue

        # 逐字节定位第一处不同，给出可读的诊断
        limit = min(len(out), len(expected))
        offset = next((i for i in range(limit) if out[i] != expected[i]), limit)
        print(
            f"FAIL   {name}: 字节不一致于 offset {offset}"
            f"（实测 {len(out)} bytes / 期望 {len(expected)} bytes）"
        )
        print(f"  期望: {expected[max(0, offset - 40):offset + 60]!r}")
        print(f"  实测: {out[max(0, offset - 40):offset + 60]!r}")
        failed += 1

    print(f"\n汇总：通过 {passed} / 失败 {failed} / 缺期望 {missing}")
    return 0 if failed == 0 and missing == 0 else 1


def list_cases(directory: Path) -> int:
    names = cases(directory)
    if not names:
        print(f"{directory} 下没有 *{INPUT}")
        return 0
    print(f"{'语料':<34}{'期望':<8}守护什么")
    for name in names:
        has = "已录" if (directory / f"{name}{EXPECTED}").exists() else "待录"
        note = note_of(directory / f"{name}{INPUT}")
        print(f"{name:<34}{has:<8}{note[:60]}")
    return 0


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description="差分语料录制与校验")
    parser.add_argument("command", choices=["record", "verify", "list"])
    parser.add_argument("--dir", default="corpus", help="语料目录")
    parser.add_argument("--program", default="", help="被测程序命令行（record 与 verify 必填）")
    parser.add_argument("--force", action="store_true", help="record 时覆盖已有期望值")
    args = parser.parse_args(argv)

    directory = Path(args.dir)
    if not directory.is_dir():
        print(f"目录不存在：{directory}")
        return 1

    if args.command == "list":
        return list_cases(directory)
    if not args.program:
        print(f"{args.command} 需要 --program")
        return 1
    return record(directory, args.program, args.force) if args.command == "record" else verify(directory, args.program)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
