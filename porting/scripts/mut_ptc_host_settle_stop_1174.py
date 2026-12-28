r"""§1174 变异：C313 宿主终帧 settled 守卫与 stop() 去重必要子集。

判据：Dsh.Tools.Tests 本刀新增 4 个 test case（T2972–T2975，均在 PtcHostExecutionTests）。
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
    2682: "PtcHostExecutionTests.T2682EndsAtDeadlineWithTimeoutAndTerminatesProcess",
    2683: "PtcHostExecutionTests.T2683MapsCallerAbortToAbortFailureWithReason",
    2687: "PtcHostExecutionTests.T2687AddsWorkerExitWhenOutputDoesNotDrainCleanly",
    2936: "PtcRealNodeProgramTests.T2936RealNodeProgramRetainsConsoleOutputBeforeNonYieldingProgram",
    2938: "PtcNativeOutputTests.T2938HostFailureBoundsConsolePrefixWithFailureMessage",
    2939: "PtcHostExecutionTests.T2939TerminatesProcessTreeBeforePublishingProgramResult",
    2946: "PtcHostExecutionTests.T2946ReportsFailedManagedCleanupEvenWhenProgramReturnsSuccessfully",
    2961: "PtcHostExecutionTests.T2961NullDeadlineOutlivesNumericCeilingUntilCallerAborts",
    2949: "PtcRealNodeProgramTests.T2949RealNodeProgramCancelEndsActiveProgramAndClosesManagedProcess",
    2960: "PtcHostProcessLauncherTests.T2960PreAbortedCallSettlesAbortWithoutResolvingExecutable",
    2972: "PtcHostExecutionTests.T2972KeepsSuccessfulOutcomeWhenCallerAbortsAfterTerminalFrame",
    2973: "PtcHostExecutionTests.T2973KeepsProgramFailureWhenCallerAbortsAfterTerminalFrame",
    2974: "PtcHostExecutionTests.T2974DeduplicatesTerminationAcrossRepeatedAbortsDuringCleanup",
    2975: "PtcHostExecutionTests.T2975KeepsFirstProtocolOutcomeWhenAbortArrivesDuringCleanup",
}
FLAKY = {
    "PtcPersistentKernelHostTests.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
    "BrowserTerminalTests.KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess",
    "BrowserTerminalTests.SharesConcurrentCloseAttemptsAndPermitsRetryAfterTerminationFails",
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcPersistentProcessTests.T2861InteroperatesWithHostPersistentKernelControlEndToEnd",
    "PtcOsProcessTests.T2791RetainsRealChildLogsAndNativeStderrTailOnFailure",
    "DetachedRunsTests.DrainWaitsForARunTrackedWhileAPriorWaveWasSettling",
    "PtcPersistentKernelHostTests.T2847RejectsInvalidProcessTrafficAndStopsKernel",
    "PtcPersistentKernelHostTests.T2874ReleaseWarnsWhenOutputPipeDidNotDrainAndIsIdempotent",
    "PtcRealNodePersistentTests.T2904RealNodeRetainsImplicitGlobalsAndIsolatesLateCallbackException",
    "ShellActivityPreparationTests.AQuotedOriginalZdotdirIsRestoredBeforeSourcing",
    "WslOutputSpillStoreTests.AnExclusiveOpenRefusesAPathThatAlreadyExists",
    "PtcPersistentKernelHostTests.T2873IdleCrashWarnsBoundedStderrTailAndReleasesOwner",
    "PtcHostProcessLauncherTests.T2809ClassifiesBadUtf8FromHostedRealChildAsProtocolFailure",
    "PtcOsProcessTests.T2799ClassifiesBadUtf8FromRealChildAsProtocolFailure",
    "PtcHostFailureTests.T2782ReportsStartupTransportLossWhenDirectOutcomeRejects",
    "PtcPersistentKernelHostTests.T2886DoesNotDispatchToExitedIdleProcessDuringHandling",
    "PtcPersistentKernelHostTests.T2847RejectsInvalidProcessTrafficAndStopsKernel",
}
COLLATERAL: dict[str, set[str]] = {}

EXECUTION = REPO / "src/Dsh.Tools/PtcHostExecution.cs"

ON_ABORT = """        void OnAbort()
        {
            Finish(timedOut
                ? new PtcRunFailure(PtcFailureKind.Timeout,
                    $"execution deadline reached ({options.TimeoutMs}ms)")
                : new PtcRunFailure(PtcFailureKind.Abort, MessageOf(signal.Reason)));
        }"""
ON_ABORT_BYPASS = """        void OnAbort()
        {
            completion.TrySetResult(new PtcRunResult([], Error: timedOut
                ? new PtcRunFailure(PtcFailureKind.Timeout,
                    $"execution deadline reached ({options.TimeoutMs}ms)")
                : new PtcRunFailure(PtcFailureKind.Abort, MessageOf(signal.Reason))));
        }"""

ABORT_REASON = """                : new PtcRunFailure(PtcFailureKind.Abort, MessageOf(signal.Reason)));"""
ABORT_REASON_FIXED = """                : new PtcRunFailure(PtcFailureKind.Abort, "aborted"));"""

ABORT_REGISTER = """        using var abortRegistration = signal.Token.Register(OnAbort);"""
ABORT_REGISTER_EARLY_DISPOSE = """        var abortRegistration = signal.Token.Register(OnAbort);
        abortRegistration.Dispose();"""

CLEANUP_CATCH = """                failure = new PtcRunFailure(PtcFailureKind.WorkerExit,
                    $"managed process cleanup failed: {MessageOf(error)}");"""
CLEANUP_CATCH_NOOP = """                _ = error;"""

TIMEOUT_MSG = """                    $"execution deadline reached ({options.TimeoutMs}ms)")"""
TIMEOUT_MSG_NO_MS = """                    "execution deadline reached")"""

MUTATIONS = [
    ("M1174-A", EXECUTION, ON_ABORT, ON_ABORT_BYPASS,
     {NAMES[2682], NAMES[2683], NAMES[2938], NAMES[2936], NAMES[2961], NAMES[2974], NAMES[2975]}),
    ("M1174-B", EXECUTION, ABORT_REASON, ABORT_REASON_FIXED,
     {NAMES[2683], NAMES[2949], NAMES[2961], NAMES[2974]}),
    ("M1174-C", EXECUTION, ABORT_REGISTER, ABORT_REGISTER_EARLY_DISPOSE,
     {NAMES[2682], NAMES[2683], NAMES[2938], NAMES[2961], NAMES[2974],
      "PtcHostProcessLauncherTests.T2810DisposalAbortsHostedRun",
      "PtcHostProcessLauncherTests.T2811PolicyInvalidationAbortsHostedRun"}),
    ("M1174-D", EXECUTION, CLEANUP_CATCH, CLEANUP_CATCH_NOOP, {NAMES[2946]}),
    ("M1174-E", EXECUTION, TIMEOUT_MSG, TIMEOUT_MSG_NO_MS, {NAMES[2682]}),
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
    path = LOGDIR / f"mut1174_{target}_stdout.log"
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
                (LOGDIR / f"mut1174_{label}.log").write_text(output, encoding="utf-8")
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
