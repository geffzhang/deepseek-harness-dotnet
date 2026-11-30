"""§753 定向变异：provider 策略前置闸门的三条边各有牙齿。

M128 受限运行时不再要求策略 / M129 丢掉 workspaceRoot 回退 / M130 无约束运行时放过策略。

用法：python porting/scripts/mut_ptc_policy_gate.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SOURCE = REPO / "src/Dsh.Ptc.Runtime/PtcRuntime.cs"
PROJECT = REPO / "test/Dsh.Ptc.Runtime.Tests/Dsh.Ptc.Runtime.Tests.csproj"
EXE = REPO / "test/Dsh.Ptc.Runtime.Tests/bin/Debug/net11.0/Dsh.Ptc.Runtime.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

BY_FULL = {
    "Dsh.Ptc.Runtime.Tests.PtcRunRequestContractTests.T2556AConfinedRuntimeRejectsAMissingPolicy": "T2556",
    "Dsh.Ptc.Runtime.Tests.PtcRunRequestContractTests.T2557AConfinedRuntimeUsesThePolicyWorkspaceAndKeepsTheBudget": "T2557",
    "Dsh.Ptc.Runtime.Tests.PtcRunRequestContractTests.T2558AnUnconfinedRuntimeRejectsAPolicyButAcceptsAnExplicitCwd": "T2558",
    "Dsh.Ptc.Runtime.Tests.PtcRunRequestContractTests.T2559ARuntimeWithoutPerCallTimeoutRejectsAnExplicitBudget": "T2559",
    "Dsh.Ptc.Runtime.Tests.PtcRunRequestContractTests.T2560AnUnsetBudgetTakesTheDefaultCappedByTheMaximum": "T2560",
    "Dsh.Ptc.Runtime.Tests.PtcRunRequestContractTests.T2561AnExplicitBudgetIsCappedButNullAndBadValuesAreDistinguished": "T2561",
}
FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+) \[FAIL\]", re.M)

REQUIRED = '''            var policy = request.SandboxPolicy
                ?? throw new InvalidOperationException("run requires a resolved sandbox policy");'''
REQUIRED_OFF = """            var policy = request.SandboxPolicy!;  // 变异 M128：不要求策略"""
FALLBACK = "            var confinedCwd = request.Cwd ?? policy.WorkspaceRoot;"
FALLBACK_OFF = "            var confinedCwd = request.Cwd!;  // 变异 M129：不回退 workspaceRoot"
REJECT = """        if (request.SandboxPolicy is not null)
        {
            throw new InvalidOperationException(
                "runtime does not support confinement but received a sandbox policy");
        }
"""
REJECT_OFF = """        // 变异 M130：无约束运行时放过策略
"""
DEFAULT_CAP = "            return Math.Min(Timeout.DefaultMs, Timeout.MaxMs);"
DEFAULT_CAP_OFF = "            return Timeout.DefaultMs;  // 变异 M132：默认不封顶"
EXPLICIT_CAP = "        return Math.Min(value.Value, Timeout.MaxMs);"
EXPLICIT_CAP_OFF = "        return value.Value;  // 变异 M131：显式预算不封顶"

MUTATIONS = [
    ("M128", REQUIRED, REQUIRED_OFF, {"T2556"}),
    ("M129", FALLBACK, FALLBACK_OFF, {"T2557"}),
    ("M130", REJECT, REJECT_OFF, {"T2558"}),
    ("M131", EXPLICIT_CAP, EXPLICIT_CAP_OFF, {"T2561"}),
    ("M132", DEFAULT_CAP, DEFAULT_CAP_OFF, {"T2560"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    result = set()
    for full in FAIL_RE.findall(output):
        m = re.search(r"\.T(\d+)", full)
        result.add(BY_FULL.get(full, "T" + m.group(1) if m else full))
    return result


def read() -> tuple[str, str]:
    with SOURCE.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def write(text: str, newline: str) -> None:
    with SOURCE.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    original, newline = read()
    for label, anchor, replacement, _ in MUTATIONS:
        if original.count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={original.count(anchor)} noop={anchor == replacement}")
            return 2

    rows = []
    try:
        for label, anchor, replacement, expected in MUTATIONS:
            write(original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut753_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(original, newline)
    finally:
        write(original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"Total:\s*22\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(restore_output[-800:])

    ok = baseline_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(f"{label}: {verdict} missed={sorted(expected-actual)} extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={baseline_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
