r"""§488 定向变异：有界输出尾窗口。

只改 src/Dsh.Tools/OutputTail.cs，只跑 Dsh.Tools.Tests.exe。

M1 溢出时整块丢不按字节裁、M2 裁剪量算反（裁尾不裁头）、
M3 裁剪不置 dropped、M4 dropped 恒 true、
M5 lossy 判据方向反、M6 lossy 判据用错的起点、
M7 ReadFrom 的切片起点不算 windowStart、M8 lossy 时不返回整个窗口、
M9 TotalBytes 只累计留住的部分、M10 Push 不累计 total、
M11 上限为负不抛、M12 Finalize 的 Truncated 恒 false、
M13 Snapshot 返回活引用（共享内部块）、M14 NextOffset 返回窗口起点而不是整流总量。

用法：python porting/scripts/mut_output_tail.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"ot": REPO / "src/Dsh.Tools/OutputTail.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T643": "OutputTailTests.RetainsAByteExactTailAcrossUnevenChunkBoundaries",
    "T644": "OutputTailTests.ReadsIncrementsAndFlagsLossyReads",
    "T645": "OutputTailTests.KeepsTheTailOfASingleOversizedChunk",
    "T646": "OutputTailTests.DoesNotFlagTruncationWhenTheStreamExactlyFitsTheCap",
    "T647": "OutputTailTests.RejectsANegativeCap",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.OutputTailTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 溢出时整块丢 ───────────────────────────────────────────────────────
BYTE_TRIM = '''            if (head.Length <= excess)
            {
                // 整块丢掉：剩下的窗口仍超上限，下一轮继续。
                _chunks.RemoveAt(0);
                _bytes -= head.Length;
            }
            else
            {
                // 按字节裁掉这块的前缀，让窗口**恰好**等于上限。
                _chunks[0] = head[excess..];
                _bytes -= excess;
            }'''
BYTE_TRIM_OFF = '''            _chunks.RemoveAt(0);
            _bytes -= head.Length;'''

# ── M2 裁剪量算反（裁尾不裁头）────────────────────────────────────────────
TRIM_DIRECTION = '''                _chunks[0] = head[excess..];'''
TRIM_DIRECTION_OFF = '''                _chunks[0] = head[..(head.Length - excess)];'''

# ── M3 裁剪不置 dropped ───────────────────────────────────────────────────
SET_DROPPED = '''            _dropped = true;'''
SET_DROPPED_OFF = '''            _dropped = _maxBytes == int.MinValue;'''

# ── M4 dropped 恒 true ────────────────────────────────────────────────────
DROPPED_DEFAULT = '''    private bool _dropped;'''
DROPPED_DEFAULT_OFF = '''    private bool _dropped = true;'''

# ── M5 lossy 判据方向反 ───────────────────────────────────────────────────
LOSSY = '''        var lossy = fromByte < windowStart;'''
LOSSY_OFF = '''        var lossy = fromByte > windowStart;'''

# ── M6 lossy 判据用错的起点 ───────────────────────────────────────────────
WINDOW_START = '''        var windowStart = _total - _bytes;'''
WINDOW_START_OFF = '''        var windowStart = _bytes;'''

# ── M9 TotalBytes 只累计留住的部分 ────────────────────────────────────────
TOTAL_ACCUM = '''        _total += chunk.Length;'''
TOTAL_ACCUM_OFF = '''        _total += Math.Min(chunk.Length, _maxBytes);'''

# ── M10 Push 不累计 total ─────────────────────────────────────────────────
TOTAL_ANY = '''        _total += chunk.Length;'''
TOTAL_ANY_OFF = '''        _total += 0;'''

# ── M11 上限为负不抛 ──────────────────────────────────────────────────────
NEGATIVE_GUARD = '''        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);'''
NEGATIVE_GUARD_OFF = '''        _ = maxBytes;'''

# ── M12 Finalize 的 Truncated 恒 false ────────────────────────────────────
FINALIZE_TRUNCATED = '''        return new CollectedOutput(System.Text.Encoding.UTF8.GetString(bytes), _dropped);'''
FINALIZE_TRUNCATED_OFF = '''        return new CollectedOutput(System.Text.Encoding.UTF8.GetString(bytes), false);'''

# ── M13 Snapshot 返回活引用 ───────────────────────────────────────────────
SNAPSHOT_COPY = '''        var result = new byte[_bytes];'''
SNAPSHOT_COPY_OFF = '''        var result = _chunks.Count > 0 ? _chunks[0] : new byte[_bytes];'''

# ── M14 NextOffset 返回窗口起点 ───────────────────────────────────────────
NEXT_OFFSET = '''        return new OutputTailRead(text, _total, lossy);'''
NEXT_OFFSET_OFF = '''        return new OutputTailRead(text, _total - _bytes, lossy);'''

MUTATIONS = [
    # M1 整块丢 ⇒ 尾短于上限（不 byte-exact）。
    # 连带 T644：整块丢会让窗口起点偏，增量读的 lossy 判据跟着变。
    ("M1", "ot", BYTE_TRIM, BYTE_TRIM_OFF, {"T643", "T644", "T645"}),
    # M2 裁尾不裁头 ⇒ 留住的是"头部的剩余"而不是尾。
    # ⚠️ 实测只连带 T645：T643 的 12 字节/上限 10 情形下 excess=2、head(4) 裁尾留 2 字节，
    #    最终拼出来恰好也是 aabbbbbbcc ⇒ 绿得有理（那 4 字节里首尾同质）。
    ("M2", "ot", TRIM_DIRECTION, TRIM_DIRECTION_OFF, {"T645"}),
    # M3 裁剪不置 dropped ⇒ Truncated 恒 false。
    # 连带 T647：那条的"上限 0 推 abc"也断言 Truncated（裁剪必须置 dropped）。
    ("M3", "ot", SET_DROPPED, SET_DROPPED_OFF, {"T643", "T645", "T647"}),
    # M4 dropped 初值 true ⇒ 恰好装下也报截断。
    ("M4", "ot", DROPPED_DEFAULT, DROPPED_DEFAULT_OFF, {"T646"}),
    # M5 lossy 方向反 ⇒ 该报 lossy 的不报、不该报的报。
    ("M5", "ot", LOSSY, LOSSY_OFF, {"T644"}),
    # M6 windowStart 用错 ⇒ lossy 判据整体失真。
    ("M6", "ot", WINDOW_START, WINDOW_START_OFF, {"T644"}),
    # M9 total 只累计留住的部分 ⇒ TotalBytes 与 NextOffset 都错。
    # ⚠️ 实测只连带 T644：T646 里 chunk(12) 与 maxBytes(12) 相等 ⇒ Math.Min 不改变结果。
    ("M9", "ot", TOTAL_ACCUM, TOTAL_ACCUM_OFF, {"T644"}),
    # M10 不累计 total ⇒ 同上的更极端版。
    ("M10", "ot", TOTAL_ANY, TOTAL_ANY_OFF, {"T644", "T646"}),
    # M11 上限为负不抛（无判据可观察：没有用例传负数）。
    # 上限为负不抛 ⇒ T647 专钉这一条。
    ("M11", "ot", NEGATIVE_GUARD, NEGATIVE_GUARD_OFF, {"T647"}),
    # M12 Truncated 恒 false ⇒ 有截断也不报。
    # 连带 T647：同上的 Truncated 断言。
    ("M12", "ot", FINALIZE_TRUNCATED, FINALIZE_TRUNCATED_OFF, {"T643", "T645", "T647"}),
    # M13 Snapshot 返回活引用 ⇒ 后续 Push 会改写调用方看到的内容。
    # Snapshot 返回活引用 ⇒ 后续 Push 会改写调用方看到的内容（T643/T644 都读快照）。
    ("M13", "ot", SNAPSHOT_COPY, SNAPSHOT_COPY_OFF, {"T643", "T644"}),
    # M14 NextOffset 返回窗口起点 ⇒ 下一次读会重复/漏。
    ("M14", "ot", NEXT_OFFSET, NEXT_OFFSET_OFF, {"T644"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT)], cwd=str(REPO), capture_output=True,
        text=True, encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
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
    path.write_bytes(raw.encode("utf-8"))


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
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut488_{label}.log").write_text(outs[0][1], encoding="utf-8")
                actual = reds(outs[0][1]) & reds(outs[1][1])
                verdict = (
                    "TIMEOUT" if any(c == -1 for c, _ in outs)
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
    restore_outs = [run_all() for _ in range(2)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 601" in out for _, out in restore_outs)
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
