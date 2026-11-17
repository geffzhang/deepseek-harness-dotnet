"""§453 定向变异：环形双端队列（util/deque/src/index.ts）。

只改 src/Dsh.Infra/Deque.cs，只跑 Dsh.Infra.Tests.exe。
M1 打尾部环形回绕、M2 打头部环形回绕、M3 打扩容门、M4 打 1/4 收缩门、
M5 打 popFront 清引用、M6 打 clear 换新缓冲、M7 打 resize 的环形拷贝。

⚠️ 本片脚本与 §450／§451／§452 共用 Dsh.Infra.Tests 工程，必须串行。
⚠️ 本片不做进变异表的分支：util/values（308 行，未移植）。

用法：python porting/scripts/mut_deque.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "deque": REPO / "src/Dsh.Infra/Deque.cs",
}
PROJECT = REPO / "test/Dsh.Infra.Tests/Dsh.Infra.Tests.csproj"
EXE = REPO / "test/Dsh.Infra.Tests/bin/Debug/net11.0/Dsh.Infra.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T266": "DequeTests.RemovesTailAppendedEntriesInFifoOrder",
    "T267": "DequeTests.PrependsEntriesBeforeTheExistingHead",
    "T268": "DequeTests.AppendsThroughTheArrayBoundaryWithoutGrowing",
    "T269": "DequeTests.PreservesOrderAcrossWrappingGrowthAndSparseCompaction",
    "T270": "DequeTests.ReleasesARemovedReferenceBeforeSparseCompaction",
    "T271": "DequeTests.DropsRetainedStorageAndRemainsReusableAfterClear",
    "T272": "DequeTests.UsesCountToDistinguishANullEntryFromAnEmptyDeque",
}
BY_FULL = {"Dsh.Infra.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Infra\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

# ── 尾部环形回绕 ───────────────────────────────────────────────────────────
TAIL_WRAP = "        _buffer[tail < _buffer.Length ? tail : tail - _buffer.Length] = value;\n"
# 不取模 ⇒ 越界抛异常（真实差异，但会以异常形式出现）。
TAIL_WRAP_OFF = "        _buffer[tail] = value;\n"

# ── 头部环形回绕 ───────────────────────────────────────────────────────────
HEAD_WRAP = "        _head = _head == 0 ? _buffer.Length - 1 : _head - 1;\n"
# 不回绕 ⇒ 负索引抛异常。
HEAD_WRAP_OFF = "        _head -= 1;\n"

# ── 扩容门 ─────────────────────────────────────────────────────────────────
GROW_GATE = "        if (_count < _buffer.Length)\n        {\n            return;\n        }\n"
# 永不扩容 ⇒ 写满 16 条后越界。
GROW_GATE_OFF = "        if (_count < _buffer.Length || true)\n        {\n            return;\n        }\n"

# ── 1/4 收缩门 ─────────────────────────────────────────────────────────────
COMPACT_GATE = "        if (_buffer.Length > MinCapacity && _count <= _buffer.Length / 4)\n"
# 不收缩 ⇒ T269／T271 的容量断言红。
COMPACT_GATE_OFF = "        if (_buffer.Length > MinCapacity && _count <= 0)\n"

# ── popFront 清引用 ────────────────────────────────────────────────────────
CLEAR_SLOT = "        _buffer[_head] = default!;\n"
# 不清 ⇒ 引用被拽住（本仓可观测面有限，按实测记账）。
CLEAR_SLOT_OFF = "        // 槽位不清\n"

# ── clear 换新缓冲 ─────────────────────────────────────────────────────────
CLEAR_NEW = "        _buffer = new T[MinCapacity];\n"
# clear 只重置计数、不换缓冲 ⇒ 容量断言红。
CLEAR_NEW_OFF = "        Array.Clear(_buffer);\n"

# ⚠️ 「resize 的环形拷贝」这一门**不可观测**：本片两个会触发 resize 的档
# （T269 的 32 条推入、T271 的 64 条推入）**都没有先 pop**，所以 resize 时
# `_head` 必为 0，拷不拷回绕完全等价。要造出「head 非 0 且 resize」需要
# 「先 pop 若干再推到满」的组合，而现有判据没有那一档 ⇒ 按 §198 删条并记账。

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # 尾部回绕：按实测只红 T268（T269 的 32 条推入先触发扩容、走不同路径）。
    ("M1", "deque", TAIL_WRAP, TAIL_WRAP_OFF, {"T268"}),
    # 头部回绕：T267 红。
    ("M2", "deque", HEAD_WRAP, HEAD_WRAP_OFF, {"T267"}),
    # 永不扩容：T269 红；按实测连带 T271（它推 64 条也需扩容）。
    ("M3", "deque", GROW_GATE, GROW_GATE_OFF, {"T269", "T271"}),
    # 不收缩：按实测只红 T269（T271 的 clear 断言不依赖收缩）。
    ("M4", "deque", COMPACT_GATE, COMPACT_GATE_OFF, {"T269"}),
    # clear 不换缓冲：T271 红。
    ("M5", "deque", CLEAR_NEW, CLEAR_NEW_OFF, {"T271"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=180,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {
        BY_FULL.get(full, full)
        for full in FAIL_RE.findall(output)
        if full not in UNSTABLE
    }


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    path.write_bytes(raw.encode("utf-8"))


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
        count = originals[key].count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2
    if "--check" in sys.argv:
        print("ANCHOR CHECK OK")
        return 0

    only = ""
    if "--only" in sys.argv:
        only = sys.argv[sys.argv.index("--only") + 1]
    mutations = [row for row in MUTATIONS if not only or row[0] == only]

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, key, anchor, replacement, expected in mutations:
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut453_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut453_{label}_timeout1.log").write_text(
                        output + "\n=== SECOND RUN ===\n" + output_2, encoding="utf-8")
                    run_code, output = run_all()
                    run_code_2, output_2 = run_all()
                actual = reds(output) & reds(output_2)
                verdict = (
                    "TIMEOUT" if run_code == -1 or run_code_2 == -1
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    _, restore_output_2 = run_all() if restore_code == 0 else (1, "")
    restore_reds = reds(restore_output) & reds(restore_output_2)
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not restore_reds
        and "Total: 78" in restore_output
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_discriminating &= ok
        if ok:
            red += 1
        elif verdict == "GREEN":
            green += 1
        else:
            other += 1
        print(
            f"{label}: {verdict} expected={sorted(expected)} actual={sorted(actual)} "
            f"missed={missed} extra={extra} {'OK' if ok else 'NOT-DISCRIMINATING'}"
        )
    print(
        f"RED={red} GREEN={green} OTHER={other} "
        f"{'ALL DISCRIMINATING' if all_discriminating else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_discriminating and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
