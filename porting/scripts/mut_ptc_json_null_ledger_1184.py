r"""§1184 变异：C313 JSON null 完成值纳入外层输出账本生产修复的必要子集。

判据：Dsh.Tools.Tests 本刀新增 9 个 test case（T2995 三行 Theory、T2996 两行、
T2997 两行、T2998 两行）。按用户口径只实跑本脚本必要子集。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")

TARGETS = {
    "tools": (
        REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj",
        "Dsh.Tools.Tests",
        None,
    ),
}

LEDGER = REPO / "src/Dsh.Tools/OutputLedger.cs"
CTRL = REPO / "src/Dsh.Tools/PtcHostControl.cs"
PERSIST = REPO / "src/Dsh.Tools/PtcPersistentKernelControl.cs"

T2995 = "OutputLedgerTests.T2995CountsJsonNullCompletionAgainstTheOuterBudget"
T2996 = "PtcHostControlTests.T2996FoldsJsonNullCompletionWhenBudgetCannotCarryIt"
T2997 = "PtcHostExecutionTests.T2997PerCallJsonNullCompletionRespectsOuterBudget"
T2998 = "PtcPersistentKernelControlTests.T2998PersistentJsonNullCompletionRespectsOuterBudget"

# A：账本不看 valuePresent，无值也按完成值计量。
METER = """        if (valuePresent && value is not null &&
            JsonByteMeter.ValueBytesUpTo(value, _maxBytes - _bytes) is null)"""
METER_IGNORE_PRESENT = """        if (value is not null &&
            JsonByteMeter.ValueBytesUpTo(value, _maxBytes - _bytes) is null)"""

# B：账本完全不计量带值完成的字节。
METER_NOOP = """        if (valuePresent && value is not null && _maxBytes < 0 &&
            JsonByteMeter.ValueBytesUpTo(value, _maxBytes - _bytes) is null)"""

# C：per-call 状态机退回 JsonNode 转换，丢掉 JSON null 完成值。
CTRL_SUCCESS = """                    : _ledger.Success(_logs, _terminalValue, _terminalValuePresent);"""
CTRL_SUCCESS_LEGACY = """                    : _ledger.Success(_logs, _terminalValuePresent && _terminalValue is not null
                        ? JsonNode.Parse(PtcJsonValueBytes.Serialize(_terminalValue)) : null);"""

# D：持久内核退回 JsonNode 转换，丢掉 JSON null 完成值。
PERSIST_SUCCESS = """                : evaluation.Ledger.Success(evaluation.Logs, value, value is not null);"""
PERSIST_SUCCESS_LEGACY = """                : evaluation.Ledger.Success(evaluation.Logs,
                    value is not null ? JsonNode.Parse(PtcJsonValueBytes.Serialize(value)) : null);"""

# E：账本定稿丢失显式 ValuePresent 标记。
PRESENT = """            ValuePresent: valuePresent && value is not null ? true : null);"""
PRESENT_NULL = """            ValuePresent: null);"""

MUTATIONS = [
    ("M1184-A", LEDGER, METER, METER_IGNORE_PRESENT, {T2995}),
    ("M1184-B", LEDGER, METER, METER_NOOP, {T2995, T2996, T2997, T2998}),
    ("M1184-C", CTRL, CTRL_SUCCESS, CTRL_SUCCESS_LEGACY, {T2996, T2997}),
    ("M1184-D", PERSIST, PERSIST_SUCCESS, PERSIST_SUCCESS_LEGACY, {T2998}),
    ("M1184-E", LEDGER, PRESENT, PRESENT_NULL, {T2995, T2996, T2997, T2998}),
]

FLAKY = {
    "DetachedRunsTests.DrainWaitsForARunTrackedWhileAPriorWaveWasSettling",
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcOsProcessTests.T2799ClassifiesBadUtf8FromRealChildAsProtocolFailure",
    "PtcOsProcessTests.T2791RetainsRealChildLogsAndNativeStderrTailOnFailure",
    "PtcHostExecutionTests.T2939TerminatesProcessTreeBeforePublishingProgramResult",
    "PtcPersistentKernelHostTests.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
    "BrowserTerminalTests.KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess",
    "BrowserTerminalTests.SharesConcurrentCloseAttemptsAndPermitsRetryAfterTerminationFails",
    "JsonChannelTests.T2615ConsecutiveFramesKeepOrderAndDrainAwaitsReceipts",
    "AcpBridgeHostTests.T414DisposalCancelsOwnPromptBeforeAwaitingDescendantDrain",
    "AgentLoop.Tests.SubagentCatalogQueryTests.ProjectionFoldsV0OneShotWithoutLabel",
}

COLLATERAL: dict[str, set[str]] = {}

FAIL_RE = re.compile(r"^\s+(Dsh\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


def build(target: str) -> tuple[int, str]:
    project, _, _ = TARGETS[target]
    cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore",
           "-nodeReuse:false", "-p:UseSharedCompilation=false"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(
        cmd, cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run(target: str) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(exe_of(target))], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def reds(target: str, output: str) -> set[str]:
    _, name, _ = TARGETS[target]
    prefix = f"{name}."
    result = set()
    for full in FAIL_RE.findall(output):
        found = full[len(prefix):] if full.startswith(prefix) else full
        result.add(found)
    return result


def total_of(output: str) -> int | None:
    m = re.search(r"Total:\s*(\d+),", output)
    return int(m.group(1)) if m else None


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        raw = handle.read()
    newline = "\r\n" if "\r\n" in raw else "\n"
    return raw.replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {p: read(p) for p in {entry[1] for entry in MUTATIONS}}
    for label, src, anchor, replacement, _ in MUTATIONS:
        if originals[src][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[src][0].count(anchor)} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build("tools")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("tools")
                (LOGDIR / f"mut1184_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("tools", output)
                verdict = "RED" if actual else "TIMEOUT" if run_code == -1 else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build("tools")
    run_code, output = run("tools") if restore_code == 0 else (1, "")
    baseline_total = total_of(output)
    baseline_reds = reds("tools", output)
    baseline_ok = restore_code == 0 and run_code == 0 and not (baseline_reds - FLAKY)
    print(f"RESTORE tools build={restore_code} run={run_code} baseline_ok={baseline_ok} total={baseline_total} reds={sorted(baseline_reds)}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(output[-800:])
    restore_ok = baseline_ok

    ok = restore_ok
    for label, expected, actual, verdict in rows:
        expected = set(expected) | COLLATERAL.get(label, set()) | FLAKY
        required = expected - FLAKY
        missed = required - actual
        extra = actual - expected
        good = verdict == "RED" and not missed and not extra
        ok &= good
        print(
            f"{label}: {verdict} missed={sorted(missed)} "
            f"extra={sorted(extra)} {'OK' if good else 'NOT-DISCRIMINATING'}"
        )
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
