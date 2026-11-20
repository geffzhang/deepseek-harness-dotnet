r"""§513 定向变异：有界文本滚动缓冲（BoundedTextBuffer）。

只改 src/Dsh.Tools/BoundedTextBuffer.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 空块不早退、M2 surrogate pair 跨块不减 2、M3 行界驱逐不减 newlines、
M4 只按字节界（忽略行界）、M5 尾块不合并、M6 均摊复制阈值加倍、
M7 consume 不清截断标志、M8 pair 驱逐不减 4、M9 pair 驱逐只走 1 码元、
M10 append 的 UTF-8 计数把代理对当两个孤立字符。

用法：python porting/scripts/mut_bounded_text_buffer.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"btb": REPO / "src/Dsh.Tools/BoundedTextBuffer.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T896": "BoundedTextBufferTests.APairSplitAcrossTheCoalescedBoundarySurvivesEviction",
    "T897": "BoundedTextBufferTests.LoneAndSplitSurrogatesSurviveEverySmallByteLimit",
    "T898": "BoundedTextBufferTests.TrailingEmptyLinesCountTowardTheLineBound",
    "T899": "BoundedTextBufferTests.ConsumeResetsTruncationButScrollbackEvictionStaysStickyUntilConsumed",
    "T900": "BoundedTextBufferTests.ExactBoundaryDoesNotTruncate",
    "T901": "BoundedTextBufferTests.MultibyteCharactersAreEvictedByCodePointNotByCodeUnit",
    "T902": "BoundedTextBufferTests.TinyProducerChunksSurviveCoalescedNodeRollovers",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.BoundedTextBufferTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 空块不早退 ───────────────────────────────────────────────────
EMPTY_EARLY = """        if (text.Length == 0)
        {
            return;
        }
"""
EMPTY_EARLY_OFF = """        if (text.Length == 0 && false)
        {
            return;
        }
"""

# ── M2 surrogate pair 跨块不减 2 ───────────────────────────────────
PAIR_MERGE = "                _bytes -= 2;"
PAIR_MERGE_OFF = "                _ = _bytes;"

# ── M3 行界驱逐不减 newlines ───────────────────────────────────────
NEWLINE_DEC = r"""            if (first == '\n')
            {
                _newlines -= 1;
            }
"""
NEWLINE_DEC_OFF = r"""            if (first == '\n')
            {
                _ = _newlines;
            }
"""

# ── M4 只按字节界（忽略行界）───────────────────────────────────────
LINE_BOUND = "&& (_bytes > _maxBytes || (_maxLines is { } limit && _newlines >= limit))"
LINE_BOUND_OFF = "&& (_bytes > _maxBytes)"

# ── M7 consume 不清截断标志 ────────────────────────────────────────
CONSUME_RESET = """        _dropped = false;
        return (text, truncated);"""
CONSUME_RESET_OFF = """        _ = _dropped;
        return (text, truncated);"""

# ── M8 pair 驱逐不减 4 ─────────────────────────────────────────────
PAIR_EVICT_BYTES = "            _bytes -= paired ? 4 : CodeUnitByteLength(first);"
PAIR_EVICT_BYTES_OFF = "            _bytes -= CodeUnitByteLength(first);"

# ── M9 pair 驱逐只走 1 码元 ────────────────────────────────────────
PAIR_EVICT_UNITS = "            Advance(paired ? 2 : 1);"
PAIR_EVICT_UNITS_OFF = "            Advance(1);"

# ── M10 append 的 UTF-8 计数把代理对当两个孤立字符 ────────────────
APPEND_PAIR = """                bytes += 4;
                i += 1; // 代理对只计一次。"""
APPEND_PAIR_OFF = """                bytes += 3;
                // 变异：不跳过 low surrogate，让它再算一次。"""

MUTATIONS = [
    ("M1", "btb", EMPTY_EARLY, EMPTY_EARLY_OFF, {"T897", "T898"}),
    ("M2", "btb", PAIR_MERGE, PAIR_MERGE_OFF, {"T896", "T897"}),
    ("M3", "btb", NEWLINE_DEC, NEWLINE_DEC_OFF, {"T897", "T898"}),
    ("M4", "btb", LINE_BOUND, LINE_BOUND_OFF, {"T897", "T898"}),  # 纯性能，可能无观察后果 → 实测定  # 纯性能，可能无观察后果 → 实测定
    ("M7", "btb", CONSUME_RESET, CONSUME_RESET_OFF, {"T896", "T897", "T899"}),
    ("M8", "btb", PAIR_EVICT_BYTES, PAIR_EVICT_BYTES_OFF, {"T896", "T901"}),
    ("M9", "btb", PAIR_EVICT_UNITS, PAIR_EVICT_UNITS_OFF, {"T896", "T897", "T901"}),
    ("M10", "btb", APPEND_PAIR, APPEND_PAIR_OFF, {"T901"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--no-restore"], cwd=str(REPO), capture_output=True,
        text=True, encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def wait_writable(path: Path, attempts: int = 40) -> None:
    for _ in range(attempts):
        try:
            with path.open("ab"):
                pass
            return
        except PermissionError:
            time.sleep(0.25)
    raise TimeoutError(f"{path} stayed locked")


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE), "-class", "Dsh.Tools.Tests.BoundedTextBufferTests"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL[m] for m in FAIL_RE.findall(output) if m in BY_FULL}


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    payload = raw.encode("utf-8")
    last: Exception | None = None
    for attempt in range(12):
        try:
            path.write_bytes(payload)
            return
        except PermissionError as error:
            last = error
            time.sleep(0.25 * (attempt + 1))
    raise last if last is not None else RuntimeError("write failed")


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for row in MUTATIONS:
        label, key, anchor, replacement = row[0], row[1], row[2], row[3]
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
        for row in mutations:
            label, key, anchor, replacement, expected = row[0], row[1], row[2], row[3], row[4]
            wait_writable(SOURCES[key])
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut513_{label}.log").write_text(outs[0][1], encoding="utf-8")
                actual = reds(outs[0][1]) & reds(outs[1][1])
                verdict = (
                    "TIMEOUT" if any(c == -1 for c, _ in outs)
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    wait_writable(path)
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            wait_writable(path)
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(2)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 13" in out for _, out in restore_outs)
        and not (reds(restore_outs[0][1]) & reds(restore_outs[1][1]))
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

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
