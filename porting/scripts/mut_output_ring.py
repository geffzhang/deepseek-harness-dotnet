r"""§523 定向变异：有界输出环（OutputRing）。

只改 src/Dsh.Tools/OutputRing.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 空块也追加、M2 字节数用 UTF-16 长度、M3 整块淘汰守卫去掉、
M4 超大块尾部不裁、M5 尾部起点不跳 continuation、M6 earliest 用固定 0、
M7 readFrom 跳过重叠块、M8 lossy 恒 false、M9 next 用 from 而非 total、
M10 total 不累加、M11 尾部推进时 at 不调整。

用法：python porting/scripts/mut_output_ring.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"ring": REPO / "src/Dsh.Tools/OutputRing.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T963": "OutputRingTests.AssignsAbsoluteOffsetsByUtf8ByteLengthAndDropsEmptyChunks",
    "T964": "OutputRingTests.ReadsFromAForeignOffsetByReturningTheWholeOverlappingChunk",
    "T965": "OutputRingTests.TrimsWholeHeadChunksPastTheCapAndReportsTheEvictedSpanAsLossy",
    "T966": "OutputRingTests.KeepsALoneOversizedChunkAsAUtf8SafeTailMarkedGapBefore",
    "T967": "OutputRingTests.ReTrimsToASmallerCapOnDemandAndLeavesTotalUntouched",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.OutputRingTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

EMPTY = "        if (text.Length == 0) return false;"
EMPTY_OFF = "        if (text.Length == 0 && false) return false;"
BYTES = "        var bytes = Encoding.UTF8.GetByteCount(text);"
BYTES_OFF = "        var bytes = text.Length;"
TRIM_GUARD = "        while (RetainedBytes > cap && _chunks.Count > 1)"
TRIM_GUARD_OFF = "        while (RetainedBytes > cap && _chunks.Count > 1 && false)"
TAIL_TRIM = "            if (single.Bytes > cap)"
TAIL_TRIM_OFF = "            if (single.Bytes > cap && false)"
CONTINUATION = "        while (start < raw.Length && (raw[start] & 0xC0) == 0x80)"
CONTINUATION_OFF = "        while (start < raw.Length && (raw[start] & 0xC0) == 0x80 && false)"
EARLIEST = "        Earliest = _chunks.Count == 0 ? Total : _chunks[0].At;"
EARLIEST_OFF = "        Earliest = 0;"
OVERLAP = "            if (chunk.At + chunk.Bytes <= from) continue;"
OVERLAP_OFF = "            if (chunk.At <= from) continue;"
LOSSY = "        return new OutputRead(chunks, Total, from < Earliest);"
LOSSY_OFF = "        return new OutputRead(chunks, Total, false);"
NEXT = "        return new OutputRead(chunks, Total, from < Earliest);"
NEXT_OFF = "        return new OutputRead(chunks, from, from < Earliest);"
TOTAL = "        Total += bytes;"
TOTAL_OFF = "        _ = bytes;"
TAIL_AT = "                single.At += single.Bytes - tailBytes;"
TAIL_AT_OFF = "                _ = tailBytes;"

MUTATIONS = [
    ("M1", "ring", EMPTY, EMPTY_OFF, {"T963"}),
    ("M2", "ring", BYTES, BYTES_OFF, {"T963", "T966"}),
    ("M3", "ring", TRIM_GUARD, TRIM_GUARD_OFF, {"T965", "T967"}),
    ("M4", "ring", TAIL_TRIM, TAIL_TRIM_OFF, {"T966"}),
    ("M5", "ring", CONTINUATION, CONTINUATION_OFF, {"T966"}),
    ("M6", "ring", EARLIEST, EARLIEST_OFF, {"T965", "T966", "T967"}),
    ("M7", "ring", OVERLAP, OVERLAP_OFF, {"T963", "T964", "T967"}),
    ("M8", "ring", LOSSY, LOSSY_OFF, {"T965", "T966"}),
    ("M9", "ring", NEXT, NEXT_OFF, {"T963", "T965", "T966", "T967"}),
    ("M10", "ring", TOTAL, TOTAL_OFF, {"T963", "T964", "T965", "T966", "T967"}),
    ("M11", "ring", TAIL_AT, TAIL_AT_OFF, {"T966"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.OutputRingTests"],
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
                (RAWS / f"mut523_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 5" in out for _, out in restore_outs)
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
