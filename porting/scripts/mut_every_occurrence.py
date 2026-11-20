r"""§516 定向变异：固定频率到期决议（EveryOccurrenceResolver）。

只改 src/Dsh.Tools/EveryOccurrenceResolver.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 acceptedAt 安全整数检查去掉、M2 acceptedAt 下界去掉、M3 acceptedAt 上界去掉、
M4 interval 检查去掉、M5 「不能早于锚点」去掉、M6 floor 改 ceil、
M7 occurrence 用 target+interval（单步）、M8 occurrence 守卫去掉、
M9 next 上界检查去掉、M10 next 越界时给空串而非 null、M11 安全整数上界去掉。

用法：python porting/scripts/mut_every_occurrence.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"eo": REPO / "src/Dsh.Tools/EveryOccurrenceResolver.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T917": "EveryOccurrenceResolverTests.SelectsOnlyTheLatestMissedOccurrenceAndTheFirstFutureAnchor",
    "T918": "EveryOccurrenceResolverTests.CoalescesAnOverdueRecurrenceAfterAPersistedRestart",
    "T919": "EveryOccurrenceResolverTests.KeepsTheCreationAnchorForArbitrarySkippedOccurrences",
    "T920": "EveryOccurrenceResolverTests.RejectsADecisionBeforeTheAnchor",
    "T921": "EveryOccurrenceResolverTests.RejectsANonSafeAcceptedAt",
    "T922": "EveryOccurrenceResolverTests.RejectsAnIntervalThatOverflowsMilliseconds",
    "T923": "EveryOccurrenceResolverTests.OmitsNextScheduledAtWhenItWouldExceedTheFourDigitYearCeiling",
    "T924": "EveryOccurrenceResolverTests.AcceptsAnOffsetIsoAnchorAndNormalizesToUtc",
    "T925": "EveryOccurrenceResolverTests.RejectsAcceptedAtOutsideTheFourDigitYearRange",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.EveryOccurrenceResolverTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 acceptedAt 安全整数检查去掉 ────────────────────────────────
ACCEPTED_SAFE = "        if (!IsSafeInteger(acceptedAt)"
ACCEPTED_SAFE_OFF = "        if (false && !IsSafeInteger(acceptedAt)"

# ── M2 acceptedAt 下界去掉 ────────────────────────────────────────
ACCEPTED_LOW = "            || acceptedAt < MinFourDigitYearMs"
ACCEPTED_LOW_OFF = "            || false"

# ── M3 acceptedAt 上界去掉 ────────────────────────────────────────
ACCEPTED_HIGH = "            || acceptedAt > MaxFourDigitYearMs)"
ACCEPTED_HIGH_OFF = "            || false)"

# ── M4 interval 检查去掉 ──────────────────────────────────────────
INTERVAL_GUARD = "        if (!IsSafeInteger(interval) || interval <= 0)"
INTERVAL_GUARD_OFF = "        if (false)"

# ── M5 「不能早于锚点」去掉 ───────────────────────────────────────
BEFORE_ANCHOR = "        if (acceptedAt < target)"
BEFORE_ANCHOR_OFF = "        if (false)"

# ── M6 floor 改 ceil ──────────────────────────────────────────────
FLOOR = "        var steps = Math.Floor((acceptedAt - target) / interval);"
FLOOR_OFF = "        var steps = Math.Ceiling((acceptedAt - target) / interval);"

# ── M7 occurrence 用单步 ──────────────────────────────────────────
STEPS = "        var occurrence = target + steps * interval;"
STEPS_OFF = "        var occurrence = target + interval;"

# ── M9 next 上界检查去掉 ──────────────────────────────────────────
NEXT_GUARD = "        if (!IsSafeInteger(next) || next > MaxFourDigitYearMs)"
NEXT_GUARD_OFF = "        if (next < -1)"

# ── M10 越界时给空串而非 null ─────────────────────────────────────
OMIT_NEXT = "            return new RecurringOccurrence(occurrenceAt, null);"
OMIT_NEXT_OFF = '            return new RecurringOccurrence(occurrenceAt, "");'

# ── M11 安全整数上界去掉 ─────────────────────────────────────────
SAFE_UPPER = "        && Math.Abs(value) <= 9007199254740991d;"
SAFE_UPPER_OFF = "        && true;"

MUTATIONS = [
    ("M1", "eo", ACCEPTED_SAFE, ACCEPTED_SAFE_OFF, {"T921"}),
    ("M2", "eo", ACCEPTED_LOW, ACCEPTED_LOW_OFF, {"T925"}),
    ("M3", "eo", ACCEPTED_HIGH, ACCEPTED_HIGH_OFF, {"T925"}),
    ("M4", "eo", INTERVAL_GUARD, INTERVAL_GUARD_OFF, {"T922"}),
    ("M5", "eo", BEFORE_ANCHOR, BEFORE_ANCHOR_OFF, {"T920"}),
    ("M6", "eo", FLOOR, FLOOR_OFF, {"T917", "T919", "T923"}),
    ("M7", "eo", STEPS, STEPS_OFF, {"T917", "T918", "T919", "T923", "T924"}),
    ("M9", "eo", NEXT_GUARD, NEXT_GUARD_OFF, {"T923"}),
    ("M10", "eo", OMIT_NEXT, OMIT_NEXT_OFF, {"T923"}),
    ("M11", "eo", SAFE_UPPER, SAFE_UPPER_OFF, {"T922"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.EveryOccurrenceResolverTests"],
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
                (RAWS / f"mut516_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 9" in out for _, out in restore_outs)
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
