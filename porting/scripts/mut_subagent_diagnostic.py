r"""§520 定向变异：子代理诊断裁剪（SubagentDiagnostic）。

只改 src/Dsh.Tools/SubagentDiagnostic.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 超界判定改用 UTF-16 长度、M2 后缀不算进预算、M3 码点回退去掉、
M4 回退方向改成前进、M5 裁剪输出丢后缀、M6 预算上限翻倍、
M7 回退守卫 prefixBytes>0 去掉（越界索引）。

用法：python porting/scripts/mut_subagent_diagnostic.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"sd": REPO / "src/Dsh.Tools/SubagentDiagnostic.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T946": "SubagentDiagnosticTests.LeavesAnExactlySizedDiagnosticUntouched",
    "T947": "SubagentDiagnosticTests.BoundsMultibyteDiagnosticsAndMarksTruncation",
    "T948": "SubagentDiagnosticTests.TheSuffixIsInsideTheBudget",
    "T949": "SubagentDiagnosticTests.ACodePointStraddlingTheCutIsDroppedWholeNotSplit",
    "T950": "SubagentDiagnosticTests.AnEmptyDiagnosticIsReturnedAsIs",
    "T951": "SubagentDiagnosticTests.ASingleEmojiAtTheBoundaryIsPreservedIntact",
    "T952": "SubagentDiagnosticTests.TheByteBudgetIsUtf8NotUtf16",
    "T953": "SubagentDiagnosticTests.ABudgetJustAboveTheCeilingStillTruncates",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.SubagentDiagnosticTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 超界判定改 UTF-16 长度 ─────────────────────────────────────
BYTE_CHECK = "        if (bytes.Length <= MaxBytes)"
BYTE_CHECK_OFF = "        if (diagnostic.Length <= MaxBytes)"

# ── M2 后缀不算进预算 ─────────────────────────────────────────────
SUFFIX_BUDGET = "        var prefixBytes = MaxBytes - suffixBytes;"
SUFFIX_BUDGET_OFF = "        var prefixBytes = MaxBytes;"

# ── M3 码点回退去掉 ───────────────────────────────────────────────
BACKTRACK = "        while (prefixBytes > 0 && (bytes[prefixBytes] & 0b1100_0000) == 0b1000_0000)"
BACKTRACK_OFF = "        while (prefixBytes < -1)"

# ── M4 回退方向改成前进 ───────────────────────────────────────────
BACK_STEP = "            prefixBytes -= 1;"
BACK_STEP_OFF = "            prefixBytes += 1;"

# ── M5 裁剪输出丢后缀 ─────────────────────────────────────────────
OUTPUT = "        return Encoding.UTF8.GetString(bytes, 0, prefixBytes) + TruncationSuffix;"
OUTPUT_OFF = "        return Encoding.UTF8.GetString(bytes, 0, prefixBytes);"

# ── M6 预算上限翻倍 ───────────────────────────────────────────────
MAX_BYTES = "    public const int MaxBytes = 4096;"
MAX_BYTES_OFF = "    public const int MaxBytes = 8192;"



MUTATIONS = [
    ("M1", "sd", BYTE_CHECK, BYTE_CHECK_OFF, {"T952"}),
    ("M2", "sd", SUFFIX_BUDGET, SUFFIX_BUDGET_OFF, {"T947", "T948", "T949", "T951", "T952", "T953"}),
    ("M3", "sd", BACKTRACK, BACKTRACK_OFF, {"T947", "T949", "T952"}),
    ("M4", "sd", BACK_STEP, BACK_STEP_OFF, {"T947", "T949", "T952"}),
    ("M5", "sd", OUTPUT, OUTPUT_OFF, {"T947", "T948", "T951", "T952", "T953"}),
    ("M6", "sd", MAX_BYTES, MAX_BYTES_OFF, {"T953"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.SubagentDiagnosticTests"],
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
                (RAWS / f"mut520_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 8" in out for _, out in restore_outs)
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
