r"""§1183 变异：C313 终帧失败在外层输出溢出与多路径结算下的保持必要子集。

判据：Dsh.Tools.Tests 本刀新增 5 个 test case（T2993 两行 Theory、T2994 三行 Theory）。
按用户口径只实跑本脚本必要子集。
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

CTRL = REPO / "src/Dsh.Tools/PtcHostControl.cs"

P2993 = "PtcHostControlTests.T2993KeepsTerminalFailureWhenOuterOutputOverflows"
P2994 = "PtcHostControlTests.T2994RecordsTerminalFailureOnlyOnSettledFailures"

# A：排空期溢出结算覆盖终帧失败。
SETTLED_ADMIT = """            if (overflowText is not null) _overflowText = overflowText;
            return;"""
SETTLED_ADMIT_OVERWRITE = """            if (overflowText is not null) { _overflowText = overflowText; _terminalFailure = failure; }
            return;"""

# B：TerminalFailure 直接读外层结论。
TERM_FAILURE = """        get { lock (_gate) return _terminalFailure; }"""
TERM_FAILURE_RESULT = """        get { lock (_gate) return Result?.Failure; }"""

# C：RecalculateResult 在溢出分支把终帧失败改写成 output-limit。
OVERFLOW_RESULT = """            var finalized = _outputOverflow
                ? _ledger.Limit(limitLogs)
                : _terminalFailure is not null
                    ? _ledger.Failure(_logs, _terminalFailure)
                    : _ledger.Success(_logs, _terminalValuePresent && _terminalValue is not null ? ToJsonNode(_terminalValue) : null);"""
OVERFLOW_RESULT_OVERWRITE = """            Dsh.Ptc.Runtime.PtcRunResult OverwriteTerminalOnOverflow()
            {
                var limit = _ledger.Limit(limitLogs);
                _terminalFailure = limit.Error;
                return limit;
            }
            var finalized = _outputOverflow
                ? OverwriteTerminalOnOverflow()
                : _terminalFailure is not null
                    ? _ledger.Failure(_logs, _terminalFailure)
                    : _ledger.Success(_logs, _terminalValuePresent && _terminalValue is not null ? ToJsonNode(_terminalValue) : null);"""

# D：外层溢出时不再把 Result 折成 output-limit，让终帧失败直接定稿。
OVERFLOW_RESULT_IGNORE = """            var finalized = _outputOverflow && _terminalFailure is not null
                ? _ledger.Failure(_logs, _terminalFailure)
                : _outputOverflow
                    ? _ledger.Limit(limitLogs)
                    : _terminalFailure is not null
                        ? _ledger.Failure(_logs, _terminalFailure)
                        : _ledger.Success(_logs, _terminalValuePresent && _terminalValue is not null ? ToJsonNode(_terminalValue) : null);"""

# E：TerminalFailure 恒返回 null。
TERM_FAILURE_NULL = """        get { lock (_gate) return null; }"""

MUTATIONS = [
    ("M1183-A", CTRL, SETTLED_ADMIT, SETTLED_ADMIT_OVERWRITE, {P2993}),
    ("M1183-B", CTRL, TERM_FAILURE, TERM_FAILURE_RESULT, {P2993}),
    ("M1183-C", CTRL, OVERFLOW_RESULT, OVERFLOW_RESULT_OVERWRITE, {P2993}),
    ("M1183-D", CTRL, OVERFLOW_RESULT, OVERFLOW_RESULT_IGNORE, {P2993}),
    ("M1183-E", CTRL, TERM_FAILURE, TERM_FAILURE_NULL, {P2993, P2994}),
]

FLAKY = {
    "DetachedRunsTests.DrainWaitsForARunTrackedWhileAPriorWaveWasSettling",
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcOsProcessTests.T2799ClassifiesBadUtf8FromRealChildAsProtocolFailure",
    "PtcOsProcessTests.T2791RetainsRealChildLogsAndNativeStderrTailOnFailure",
    "PtcHostExecutionTests.T2939TerminatesProcessTreeBeforePublishingProgramResult",
    "PtcPersistentKernelHostTests.T2886DoesNotDispatchToExitedIdleProcessDuringHandling",
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
    "PtcPersistentKernelHostTests.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
    "BrowserTerminalTests.KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess",
    "BrowserTerminalTests.SharesConcurrentCloseAttemptsAndPermitsRetryAfterTerminationFails",
    "JsonChannelTests.T2615ConsecutiveFramesKeepOrderAndDrainAwaitsReceipts",
    "AcpBridgeHostTests.T414DisposalCancelsOwnPromptBeforeAwaitingDescendantDrain",
    "AgentLoop.Tests.SubagentCatalogQueryTests.ProjectionFoldsV0OneShotWithoutLabel",
}

COLLATERAL: dict[str, set[str]] = {
    "M1183-B": {
        "PtcHostFailureTests.T2991RetainsProgramDenialAttributionAcrossOuterOutputOverflow",
    },
    "M1183-D": {
        "PtcHostExecutionTests.T2681TurnsOuterOutputOverflowIntoBoundedOutputLimit",
        "PtcNativeOutputTests.T2767HostExecutionKeepsFittingNativeOutputPrefixOnOverflow",
        "PtcRealNodeProgramTests.T2944RealNodeProgramBoundsNativeOutputOverflow",
    },
    "M1183-E": {
        "PtcHostFailureTests.T2991RetainsProgramDenialAttributionAcrossOuterOutputOverflow",
    },
}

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
                (LOGDIR / f"mut1183_{label}.log").write_text(output, encoding="utf-8")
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
