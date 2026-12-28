r"""§1175 变异：C313 持久内核清理/排空失败诊断输出预算守卫必要子集。

判据：Dsh.Tools.Tests 本刀新增 7 个 test case（T2976、T2977 两行、T2978 四行）。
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

NAMES = {
    2833: "PtcPersistentKernelControlTests.T2833ExitAndChannelFailureSettleActiveAndPreserveCleanupFailure",
    2878: "PtcPersistentRuntimeTests.T2878ParseOutputOverflowReportsCleanupFailureWhenReleaseThrows",
    2976: "PtcPersistentKernelControlTests.T2976ReportsFailedManagedCleanupWithinOutputBudget",
    2977: "PtcPersistentRuntimeTests.T2977BoundsCleanupFailureDiagnosticAfterParseOutputOverflow",
    2978: "PtcPersistentKernelControlTests.T2978BoundsCleanupAndDrainFailureDiagnostics",
}
FLAKY = {
    "DetachedRunsTests.DrainWaitsForARunTrackedWhileAPriorWaveWasSettling",
    "BrowserTerminalTests.SharesConcurrentCloseAttemptsAndPermitsRetryAfterTerminationFails",
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcOsProcessTests.T2799ClassifiesBadUtf8FromRealChildAsProtocolFailure",
    "PtcPersistentKernelHostTests.T2886DoesNotDispatchToExitedIdleProcessDuringHandling",
    "PtcPersistentKernelHostTests.T2874ReleaseWarnsWhenOutputPipeDidNotDrainAndIsIdempotent",
    "PtcPersistentKernelHostTests.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
    "PtcRealNodePersistentTests.T2904RealNodeRetainsImplicitGlobalsAndIsolatesLateCallbackException",
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcHostExecutionTests.T2939TerminatesProcessTreeBeforePublishingProgramResult",
}
COLLATERAL: dict[str, set[str]] = {}

CONTROL = REPO / "src/Dsh.Tools/PtcPersistentKernelControl.cs"
RUNTIME = REPO / "src/Dsh.Tools/PtcPersistentRuntime.cs"

CATCH_LEDGER = """        catch (Exception error)
        {
            outcome = evaluation.Ledger.Failure(evaluation.Logs,
                new PtcRunFailure(PtcFailureKind.WorkerExit,
                    $"managed process cleanup failed: {PtcHostExecution.MessageOf(error)}"));
        }"""
CATCH_SWALLOW = """        catch (Exception error)
        {
            _ = error;
        }"""

CATCH_MESSAGE = """            outcome = evaluation.Ledger.Failure(evaluation.Logs,
                new PtcRunFailure(PtcFailureKind.WorkerExit,
                    $"managed process cleanup failed: {PtcHostExecution.MessageOf(error)}"));"""
CATCH_RAW = """            outcome = new PtcRunResult(evaluation.Logs, Error:
                new PtcRunFailure(PtcFailureKind.WorkerExit,
                    $"managed process cleanup failed: {PtcHostExecution.MessageOf(error)}"));"""

DRAIN_LEDGER = """                outcome = evaluation.Ledger.Failure(evaluation.Logs,
                    new PtcRunFailure(PtcFailureKind.WorkerExit,
                        "managed process exited but its output did not drain cleanly"));"""
DRAIN_RAW = """                outcome = new PtcRunResult(evaluation.Logs, Error:
                    new PtcRunFailure(PtcFailureKind.WorkerExit,
                        "managed process exited but its output did not drain cleanly"));"""

PARSE_CATCH = """                    return ledger.Failure([], new PtcRunFailure(PtcFailureKind.WorkerExit,
                        $"managed process cleanup failed: {PtcHostExecution.MessageOf(failure)}"));"""
PARSE_CATCH_RAW = """                    return new PtcRunResult([], Error: new PtcRunFailure(PtcFailureKind.WorkerExit,
                        $"managed process cleanup failed: {PtcHostExecution.MessageOf(failure)}"));"""
PARSE_CATCH_IGNORE = """                    _ = failure;
                    return outcome;"""

MUTATIONS = [
    ("M1175-A", CONTROL, CATCH_LEDGER, CATCH_SWALLOW,
     {NAMES[2976], NAMES[2833], NAMES[2978]}),
    ("M1175-B", CONTROL, CATCH_MESSAGE, CATCH_RAW,
     {NAMES[2978]}),
    ("M1175-C", CONTROL, DRAIN_LEDGER, DRAIN_RAW,
     {NAMES[2978]}),
    ("M1175-D", RUNTIME, PARSE_CATCH, PARSE_CATCH_RAW,
     {NAMES[2977]}),
    ("M1175-E", RUNTIME, PARSE_CATCH, PARSE_CATCH_IGNORE,
     {NAMES[2878], NAMES[2977]}),
]

FAIL_RE = re.compile(r"^\s+(Dsh\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def build(target: str) -> tuple[int, str]:
    project, _, _ = TARGETS[target]
    cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore"]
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
    path = LOGDIR / f"mut1175_{target}_stdout.log"
    with path.open("wb") as sink:
        proc = subprocess.Popen(
            [str(exe_of(target))], cwd=str(REPO), stdout=sink, stderr=subprocess.STDOUT,
        )
        try:
            proc.wait(timeout=420)
            code = proc.returncode
        except subprocess.TimeoutExpired:
            subprocess.run(["taskkill", "/F", "/T", "/PID", str(proc.pid)],
                           capture_output=True, text=True, timeout=30)
            try:
                proc.wait(timeout=30)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.wait(timeout=10)
            code = -1
    return code, path.read_text(encoding="utf-8", errors="replace")


def reds(target: str, output: str) -> set[str]:
    _, name, _ = TARGETS[target]
    prefix = f"{name}."
    result = set()
    for full in FAIL_RE.findall(output):
        result.add(full[len(prefix):] if full.startswith(prefix) else full)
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
    payload = text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")
    tmp = path.with_name(path.name + ".mut-tmp")
    try:
        with tmp.open("wb") as handle:
            handle.write(payload)
        os.replace(tmp, path)
    finally:
        if tmp.exists():
            tmp.unlink()


def main() -> int:
    originals = {p: read(p) for _, p, _, _, _ in MUTATIONS}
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
                (LOGDIR / f"mut1175_{label}.log").write_text(output, encoding="utf-8")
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
