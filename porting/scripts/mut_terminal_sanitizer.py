r"""§511 定向变异：流式终端控制序列清洗（TerminalSanitizer）。

只改 src/Dsh.Tools/TerminalSanitizer.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 OSC 终止符取 max（取晚到的那个）、M2 prompt 标记判定去掉、
M3 split CSI 当成两字节转义（终字节提前）、M4 CR 不跨块携带、
M5 flush 不给独立 CR 补 LF、M6 上界按 UTF-16 码元计、
M7 丢弃态判成 CSI（OSC 被当 CSI）、M8 ST 分块的转义前缀不认、
M9 prompt 尾巴不清空（同块双标记时留旧尾巴）。

用法：python porting/scripts/mut_terminal_sanitizer.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"ts": REPO / "src/Dsh.Tools/TerminalSanitizer.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T870": "TerminalSanitizerTests.ASplitCsiAndOwnedOscPromptAreRecognizedAcrossChunks",
    "T871": "TerminalSanitizerTests.UnrelatedOscShortEscapesBelAndIncompleteTailAreDropped",
    "T872": "TerminalSanitizerTests.NormalizeTerminalTextHandlesCrlfStandaloneCrAndBel",
    "T873": "TerminalSanitizerTests.TrailingCarriageReturnIsCarriedAcrossChunksAndFlushed",
    "T874": "TerminalSanitizerTests.PromptTailAfterAMarkerInALaterChunkIsReported",
    "T875": "TerminalSanitizerTests.AnOversizedUnterminatedOscIsDiscardedThroughBel",
    "T876": "TerminalSanitizerTests.AnOversizedUnterminatedOscIsDiscardedThroughStringTerminator",
    "T877": "TerminalSanitizerTests.AnOversizedUnterminatedOscWithDirectStIsDiscarded",
    "T878": "TerminalSanitizerTests.AnOversizedOscWithFalseStKeepsDiscardingUntilBel",
    "T879": "TerminalSanitizerTests.AnOversizedOscWithANonTerminatingEscapeKeepsDiscardingUntilBel",
    "T880": "TerminalSanitizerTests.AnOversizedUnterminatedCsiIsDiscardedThroughItsFinalByte",
    "T881": "TerminalSanitizerTests.AnOversizedSequenceIsResetByFlush",
    "T882": "TerminalSanitizerTests.TheByteBoundCountsUtf8BytesNotUtf16CodeUnits",
    "T883": "TerminalSanitizerTests.TwoMarkersInOneChunkLeaveOnlyTheLastPromptTail",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.TerminalSanitizerTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 OSC 终止符取 max ───────────────────────────────────────────────
OSC_END = "                    end = Math.Min(bel + 1, st + 2);"
OSC_END_OFF = "                    end = Math.Max(bel + 1, st + 2);"

# ── M2 prompt 标记判定去掉 ───────────────────────────────────────────
PROMPT_CHECK = "                if (content.StartsWith(PromptMarkerPrefix, StringComparison.Ordinal))"
PROMPT_CHECK_OFF = "                if (content.Length >= 0)"

# ── M3 split CSI：终字节判断永远真（把参数字节也当终字节）──────────
CSI_END = """                    var code = _pending[end];
                    if (code is >= (char)0x40 and <= (char)0x7e)
                    {
                        break;
                    }
"""
CSI_END_OFF = """                    var code = _pending[end];
                    if (code is >= (char)0x20 and <= (char)0x7e)
                    {
                        break;
                    }
"""

# ── M4 CR 不跨块携带 ────────────────────────────────────────────────
CR_CARRY = '        var complete = _trailingCarriageReturn ? $"\\r{text}" : text;'
CR_CARRY_OFF = '        var complete = text;'

# ── M5 flush 不给独立 CR 补 LF ─────────────────────────────────────
FLUSH_LF = '        return $"{normalized}\\n";'
FLUSH_LF_OFF = '        return normalized;'

# ── M6 上界按 UTF-16 码元计 ────────────────────────────────────────
BYTE_BOUND = "        if (Encoding.UTF8.GetByteCount(_pending) <= _maxPendingBytes)"
BYTE_BOUND_OFF = "        if (_pending.Length <= _maxPendingBytes)"

# ── M7 丢弃态恒判成 CSI ────────────────────────────────────────────
DISCARD_MODE = "        _discardMode = _pending.Length > 1 && _pending[1] == ']' ? DiscardMode.Osc : DiscardMode.Csi;"
DISCARD_MODE_OFF = "        _discardMode = DiscardMode.Csi;"

# ── M8 ST 分块的转义前缀不认 ──────────────────────────────────────
ST_PREFIX = "            if (chunk.StartsWith('\\\\'))"
ST_PREFIX_OFF = "            if (chunk.StartsWith('/'))"

# ── M9 prompt 尾巴不清空 ──────────────────────────────────────────
TAIL_CLEAR = "                    promptTail.Clear();"
TAIL_CLEAR_OFF = "                    _ = promptTail.Length;"



MUTATIONS = [
    ("M1", "ts", OSC_END, OSC_END_OFF, {"T871"}),
    ("M2", "ts", PROMPT_CHECK, PROMPT_CHECK_OFF, {"T871"}),
    ("M3", "ts", CSI_END, CSI_END_OFF, {"T870", "T880"}),
    ("M4", "ts", CR_CARRY, CR_CARRY_OFF, {"T873"}),
    ("M5", "ts", FLUSH_LF, FLUSH_LF_OFF, {"T873"}),
    ("M6", "ts", BYTE_BOUND, BYTE_BOUND_OFF, {"T882"}),
    ("M7", "ts", DISCARD_MODE, DISCARD_MODE_OFF, {"T875", "T876", "T877", "T878", "T879", "T882"}),
    ("M8", "ts", ST_PREFIX, ST_PREFIX_OFF, {"T876"}),
    ("M9", "ts", TAIL_CLEAR, TAIL_CLEAR_OFF, {"T883"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.TerminalSanitizerTests"],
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
                (RAWS / f"mut511_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 14" in out for _, out in restore_outs)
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
