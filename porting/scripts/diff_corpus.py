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


def resolve_program(mappings: list[str] | None, fallback: str | None, name: str) -> str | None:
    """挑这一条语料该用哪个被测程序（§636）。

    **为什么需要它。** 本仓的语料分四类，各有各的被测方：
      · `session-*`      → `Dsh.Corpus <mode>`（模式随语料不同）
      · `config-dump-*`  → 参照实现的 `runDumpConfig` 驱动脚本
      · `stdio-bom-*`    → `Dsh.Corpus leading-bom`
      · `bom-split-*`    → 同上 + `chunk:1`
    单个 `--program` 只能覆盖其中一类 ⇒ 一次 `verify` 只能过一部分
    （账本里那句"`verify` 因整目录共用一个 `--program` 仍红"指的就是这个）。

    **匹配规则：最长前缀赢。** `--programs "session-=X --programs config-=Y"` 时
    `session-roundtrip` 走 `X`。没匹配到就用 `--program` 兜底；都没有则返回
    `None`（调用方报 SKIP，不算失败——语料本身没问题，只是本轮没给它的程序）。

    :param mappings: `前缀=program` 形态的列表（来自可重复的 `--programs`）。
    :param fallback: `--program` 给的那个（可为 None）。
    :param name: 语料名。
    :returns: 该用的命令行，或 None。
    """
    if mappings:
        best: tuple[int, str] | None = None
        for mapping in mappings:
            prefix, sep, program = mapping.partition("=")
            if not sep or not prefix or not program:
                raise SystemExit(f"--programs 要 `前缀=命令` 形态，收到 {mapping!r}")
            if name.startswith(prefix) and (best is None or len(prefix) > best[0]):
                best = (len(prefix), program)
        if best is not None:
            return best[1]
    return fallback


def note_of(input_path: Path) -> str:
    try:
        document = json.loads(input_path.read_text(encoding="utf-8"))
    except (json.JSONDecodeError, UnicodeDecodeError):
        return ""
    return (document.get("note") or "").strip() if isinstance(document, dict) else ""


def record(directory: Path, program: str | None, force: bool, programs: list[str] | None = None) -> int:
    names = cases(directory)
    if not names:
        print(f"{directory} 下没有 *{INPUT}")
        return 1

    failures = 0
    skipped = 0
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

        chosen = resolve_program(programs, program, name)
        if chosen is None:
            # 没有对应程序时**不算失败** —— 语料没问题，只是没给它配程序。
            print(f"SKIP   {name}: 没有匹配的 --programs 前缀，也没有 --program 兜底")
            skipped += 1
            continue

        code, out, err = run(chosen, stdin_payload(input_path))
        if code != 0:
            print(f"FAIL   {name}: 参照实现退出码 {code}\n{err.decode('utf-8', 'replace')[:400]}")
            failures += 1
            continue

        expected_path.write_bytes(out)
        print(f"RECORD {name}: {len(out)} bytes")
    if skipped:
        print(f"（{skipped} 条因没配程序而跳过）")
    return 0 if failures == 0 else 1


def verify(directory: Path, program: str | None, programs: list[str] | None = None) -> int:
    names = cases(directory)
    if not names:
        print(f"{directory} 下没有 *{INPUT}")
        return 1

    passed = failed = missing = skipped = 0
    for name in names:
        input_path = directory / f"{name}{INPUT}"
        expected_path = directory / f"{name}{EXPECTED}"
        if not expected_path.exists():
            print(f"MISSING {name}: 还没有 {EXPECTED}（先 record）")
            missing += 1
            continue

        chosen = resolve_program(programs, program, name)
        if chosen is None:
            print(f"SKIP   {name}: 没有匹配的 --programs 前缀，也没有 --program 兜底")
            skipped += 1
            continue

        expected = expected_path.read_bytes()
        code, out, err = run(chosen, stdin_payload(input_path))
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

    summary = f"\n汇总：通过 {passed} / 失败 {failed} / 缺期望 {missing}"
    if skipped:
        summary += f" / 跳过 {skipped}（没配程序）"
    print(summary)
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
    parser.add_argument("--program", default=None,
                        help="被测程序命令行：所有语料的兜底")
    parser.add_argument("--programs", action="append", default=None, metavar="前缀=命令",
                        help="按语料名前缀分派被测程序（可重复；最长前缀赢）。"
                             "本仓四类语料各要不同的程序，见 resolve_program 的说明")
    parser.add_argument("--force", action="store_true", help="record 时覆盖已有期望值")
    args = parser.parse_args(argv)

    directory = Path(args.dir)
    if not directory.is_dir():
        print(f"目录不存在：{directory}")
        return 1

    if args.command == "list":
        return list_cases(directory)
    if not args.program and not args.programs:
        print(f"{args.command} 需要 --program 或 --programs")
        return 1
    if args.command == "record":
        return record(directory, args.program, args.force, args.programs)
    return verify(directory, args.program, args.programs)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
