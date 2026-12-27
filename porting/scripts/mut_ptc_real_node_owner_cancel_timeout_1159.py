r"""§1159 变异：C313 真 Node 归属者释放、取消活动执行、超时重置与退出进程不复用必要子集。

判据：Dsh.Tools.Tests 本刀新增 3 个 test case（PtcRealNodePersistentTests
T2915、T2916、T2917）。按用户口径只实跑本脚本必要子集。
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

SUITE = "PtcRealNodePersistentTests"
HOST_TESTS = "PtcPersistentKernelHostTests"
CONTROL_TESTS = "PtcPersistentKernelControlTests"
RUNTIME_TESTS = "PtcPersistentRuntimeTests"
NAMES = {
    2915: f"{SUITE}.T2915RealNodeReleasesOwnerAndReportsMissingVariablesUntilRecreated",
    2916: f"{SUITE}.T2916RealNodeCancelsActiveExecutionAwaitsExitAndClearsVariables",
    2917: f"{SUITE}.T2917RealNodeResetsTimedOutEnvironmentAndDoesNotReuseExitedProcess",
}
# 已知偶发项（§1156 补登与基线复跑均见过）：可缺席、复现也不计 extra。
FLAKY = {
    f"{HOST_TESTS}.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
    f"{HOST_TESTS}.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
    "BrowserTerminalTests.KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess",
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcPersistentProcessTests.T2861InteroperatesWithHostPersistentKernelControlEndToEnd",
}
# 同因 collateral（按首轮实测定稿）：
# A 释放完全失效 → 释放收口/收尾相关判据；
# B 中止错归 worker-exit → T2831/T2843/T2865/T2869 中止类别；
# C 超时错归 exception → T2831/T2842；
# D 复用已退出内核 → T2839/T2842/T2843/T2848/T2820/T2894/T2896/T2913/T2916；
# E 异常错归协议失败 → T2828/T2893/T2907。
COLLATERAL = {
    "M1159-A": {
        f"{HOST_TESTS}.T2838ReleaseDisposesProcessAndNextRunStartsFresh",
        f"{HOST_TESTS}.T2874ReleaseWarnsWhenOutputPipeDidNotDrainAndIsIdempotent",
        f"{HOST_TESTS}.T2876RetriesProcessObservationBeforeReleasingOwnerAfterCleanupFailure",
        f"{HOST_TESTS}.T2887KeepsIdleCrashCleanupTrackedThrough",
        f"{RUNTIME_TESTS}.T2815IsolatesOwnersAndDropsOwnerlessKernels",
        f"{RUNTIME_TESTS}.T2816ReleaseDisposesOwnerAndNextRunCreatesFreshKernel",
        f"{RUNTIME_TESTS}.T2819RejectsPolicyChangeForRetainedOwner",
        f"{RUNTIME_TESTS}.T2820ReplacesClosedKernelOnNextRun",
        f"{RUNTIME_TESTS}.T2877ParseOutputOverflowReservesOwnerUntilReleaseCompletes",
        f"{RUNTIME_TESTS}.T2878ParseOutputOverflowReportsCleanupFailureWhenReleaseThrows",
        f"{SUITE}.T2895ReleasingRealNodeOwnerTerminatesProcessAndDiscardsState",
    },
    "M1159-B": {
        f"{CONTROL_TESTS}.T2831TimeoutAndAbortClearRetainedStateAndStop",
        f"{HOST_TESTS}.T2843AbortClearsRetainedState",
        "PtcPersistentPolicyAdmissionTests.T2865PolicyChangeDuringWaitAbortsWithoutSpawningAnyProcess",
        "PtcPersistentPolicyAdmissionTests.T2869RealPolicyProcessesSetSandboxModeCancelsActivePersistentRun",
    },
    "M1159-C": {
        f"{CONTROL_TESTS}.T2831TimeoutAndAbortClearRetainedStateAndStop",
        f"{HOST_TESTS}.T2842TimeoutClearsRetainedState",
    },
    "M1159-D": {
        f"{HOST_TESTS}.T2839ReportsWorkerExitWhenProcessDiesDuringEvaluationAndClearsState",
        f"{HOST_TESTS}.T2842TimeoutClearsRetainedState",
        f"{HOST_TESTS}.T2843AbortClearsRetainedState",
        f"{HOST_TESTS}.T2848OutputOverflowClearsRetainedState",
        f"{RUNTIME_TESTS}.T2820ReplacesClosedKernelOnNextRun",
        f"{SUITE}.T2894RealNodeOutputBudgetOverflowClearsRetainedVariables",
        f"{SUITE}.T2896RealNodeProviderConsumesSandboxPolicyAndRejectsUnconfinedRestrictedMode",
        f"{SUITE}.T2913RealNodeReportsDirectExitStatusAndStderrAfterDrainingRawOutput",
        f"{SUITE}.T2916RealNodeCancelsActiveExecutionAwaitsExitAndClearsVariables",
    },
    "M1159-E": {
        f"{CONTROL_TESTS}.T2828AcceptsTerminalErrorsAndRejectsLossyCompletion",
        f"{SUITE}.T2893RealNodeExceptionKeepsEarlierMutationsAndNextRunAlive",
        f"{SUITE}.T2907RealNodeKeepsMutationsBeforeExceptionAndRecoversAfterSyntaxAndOutputErrors",
    },
}

HOST = REPO / "src/Dsh.Tools/PtcPersistentKernelHost.cs"
CONTROL = REPO / "src/Dsh.Tools/PtcPersistentKernelControl.cs"
RUNTIME = REPO / "src/Dsh.Tools/PtcPersistentRuntime.cs"

# A：释放归属者彻底失效（既不收尾内核也不摘除归属者/内核登记）。
RELEASE_DISPOSE = """        await entry.Kernel.DisposeAsync().ConfigureAwait(false);
        lock (_gate)
        {
            if (_owners.TryGetValue(owner, out var current) && ReferenceEquals(current, entry))
            {
                _owners.Remove(owner);
            }

            _kernels.Remove(entry);
        }"""
RELEASE_DISPOSE_NOOP = """        await Task.FromResult(0).ConfigureAwait(false);"""

# B：中途中止被结算成进程退出而不是 abort。
ABORT_KIND = """            evaluation.AbortRegistration = signal.Token.Register(() =>
                Finish(evaluation, new PtcRunFailure(PtcFailureKind.Abort,"""
ABORT_KIND_NOOP = """            evaluation.AbortRegistration = signal.Token.Register(() =>
                Finish(evaluation, new PtcRunFailure(PtcFailureKind.WorkerExit,"""

# C：超时被结算成普通异常而不是 timeout。
TIMEOUT_KIND = """                _ => Finish(evaluation, new PtcRunFailure(PtcFailureKind.Timeout,"""
TIMEOUT_KIND_NOOP = """                _ => Finish(evaluation, new PtcRunFailure(PtcFailureKind.Exception,"""

# D：已退出的内核仍按 Closed 判断复用，下一次求值不再换新进程。
CLOSED_REUSE = """        if (entry is null || entry.Kernel.Closed)"""
CLOSED_REUSE_NOOP = """        if (entry is null)"""

# E：程序异常的类别被错映射成协议失败（缺失变量不再报 exception）。
EXCEPTION_KIND = """                "exception" => PtcFailureKind.Exception,"""
EXCEPTION_KIND_NOOP = """                "exception" => PtcFailureKind.Protocol,"""

MUTATIONS = [
    ("M1159-A", RUNTIME, RELEASE_DISPOSE, RELEASE_DISPOSE_NOOP, {NAMES[2915]}),
    ("M1159-B", CONTROL, ABORT_KIND, ABORT_KIND_NOOP, {NAMES[2916]}),
    ("M1159-C", CONTROL, TIMEOUT_KIND, TIMEOUT_KIND_NOOP, {NAMES[2917]}),
    ("M1159-D", RUNTIME, CLOSED_REUSE, CLOSED_REUSE_NOOP, {NAMES[2917]}),
    ("M1159-E", CONTROL, EXCEPTION_KIND, EXCEPTION_KIND_NOOP, {NAMES[2915]}),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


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
    try:
        proc = subprocess.run(
            [str(exe_of(target))], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired as error:
        tail = error.stdout or b""
        if isinstance(tail, bytes):
            tail = tail.decode("utf-8", errors="replace")
        return -1, tail + "\nTIMEOUT"
    return 0, proc.stdout + proc.stderr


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
                (LOGDIR / f"mut1159_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("tools", output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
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
