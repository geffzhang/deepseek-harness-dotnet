r"""§1163 变异：C313 真 Node 单次进程终止顺序、V8 堆上限、处置收口与 hostile 控制帧必要子集。

判据：Dsh.Tools.Tests 本刀新增 4 个方法 / 6 个 test case（T2939–T2942）。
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
    2939: "PtcHostExecutionTests.T2939TerminatesProcessTreeBeforePublishingProgramResult",
    2940: "PtcRealNodeProgramTests.T2940RealNodeProgramAppliesConfiguredV8OldGenerationCeiling",
    2941: "PtcRealNodeProgramTests.T2941RealNodeProgramDisposesActiveProgramAndRejectsLaterExecution",
    2942: "PtcHostFailureTests.T2942RefusesHostileProgramControlTraffic",
}
# 已知偶发项：可缺席、复现也不计 extra。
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
}
# 同因 collateral（按实测定稿）
COLLATERAL: dict[str, set[str]] = {
    "M1163-A": {
        "PtcHostLaunchTests.T2768ResolvesNodeScriptArgvWithHeapFlagAndExplicitBootstrap",
        "PtcHostLaunchTests.T2769MapsHostBootstrapWhenUnspecifiedAndFailsClosedWhenUnavailable",
        "PtcHostLaunchTests.T2772ConfinesArgvAndCarriesEnforcementAndEvidence",
        "PtcRealNodePersistentTests.T2898RealNodeAssetsAndBootstrapArgsResolveVerbatimUpstreamExecutionBody",
    },
    "M1163-B": {"PtcHostProcessLauncherTests.T2810DisposalAbortsHostedRun"},
    "M1163-C": {"NodePtcRuntimeTests.T2691RejectsResolveAndRunAfterDisposal",
                "NodePtcRuntimeTests.T2692DisposesActiveProgramsAndRejectsLaterExecution"},
    "M1163-D": {
        "NodePtcRuntimeTests.T2699ComposesWithHostExecutionToReturnSuccessfulResult",
        "PtcHostExecutionTests.T2678SendsBootAfterReadyAndReturnsDecodedCompletionWithLogs",
        "PtcHostExecutionTests.T2679RoutesBindingCallThroughDeclaredFunctionAndReply",
        "PtcHostExecutionTests.T2680PropagatesProgramReportedInvalidOutputAndStillTerminatesProcess",
        "PtcHostExecutionTests.T2681TurnsOuterOutputOverflowIntoBoundedOutputLimit",
        "PtcHostExecutionTests.T2682EndsAtDeadlineWithTimeoutAndTerminatesProcess",
        "PtcHostExecutionTests.T2683MapsCallerAbortToAbortFailureWithReason",
        "PtcHostExecutionTests.T2684TurnsProtocolFailureIntoProtocolOutcomeAndStopsProcess",
        "PtcHostExecutionTests.T2686AllowsQueuedControlFramesBeforeClassifyingExit",
        "PtcHostExecutionTests.T2687AddsWorkerExitWhenOutputDoesNotDrainCleanly",
        "PtcHostFailureTests.T2779KeepsPartialEnforcementSeparateFromSuccessfulProgram",
        "PtcHostLaunchTests.T2776ComposesWithHostExecutionToRunBootToDone",
        "PtcHostProcessLauncherTests.T2801CreateHostedRunsRealChildThroughFullAssembly",
        "PtcHostProcessLauncherTests.T2806ScrubsAmbientEnvironmentBeforeRealChild",
        "PtcHostProcessLauncherTests.T2807RunsSequentialHostedRunsWithFreshProcesses",
        "PtcHostProcessLauncherTests.T2808RoundTripsBindingsThroughHostedRuntime",
        "PtcNativeOutputTests.T2764HostExecutionFlushesIncompleteNativeOutputOnEnd",
        "PtcNativeOutputTests.T2930HostExecutionRetainsNativeOutputArrivingDuringTerminationDrain",
        "PtcNativeOutputTests.T2931HostExecutionTurnsOverflowDuringTerminationDrainIntoOutputLimit",
        "PtcOsProcessTests.T2790RunsRealChildProcessThroughInheritedControlChannel",
        "PtcOsProcessTests.T2792RoundTripsBindingCallOverRealControlPipe",
        "PtcOsProcessTests.T2800WiresHostLaunchSpecIntoRealProcess",
        "PtcRealNodePersistentTests.T2897RealNodePerCallProviderRunsProcessBundleWithBindings",
        "PtcRealNodeProgramTests.T2924RealNodeProgramRunsErasableTypeScriptInResolvedDirectoryWithEmptyEnvironment",
        "PtcRealNodeProgramTests.T2925RealNodeProgramReturnsBindingValuesAndPreservesTypedRejection",
        "PtcRealNodeProgramTests.T2926RealNodeProgramKeepsRawNativeStdoutAndStderrSeparateFromControlFrames",
        "PtcRealNodeProgramTests.T2940RealNodeProgramAppliesConfiguredV8OldGenerationCeiling",
    },
    "M1163-E": {"PtcHostControlTests.T2655RejectsMalformedProgramFramesAsProtocolFailures"},
}

LAUNCH = REPO / "src/Dsh.Tools/PtcHostLaunch.cs"
RUNTIME = REPO / "src/Dsh.Tools/NodePtcRuntime.cs"
EXECUTION = REPO / "src/Dsh.Tools/PtcHostExecution.cs"
CONTROL = REPO / "src/Dsh.Tools/PtcHostControl.cs"

# A：真 Node 子进程不再收到 --max-old-space-size 参数。
HEAP_FLAG = """        if (!packaged) arguments.Add(heapFlag);"""
HEAP_FLAG_NOOP = """        if (heapFlag.Length < 0) arguments.Add(heapFlag);"""

# B：处置时不再中止在飞运行（仍置 disposed）。
DISPOSE_ABORT = """            run.Controller.Abort(new InvalidOperationException("runtime disposed"));"""
DISPOSE_ABORT_NOOP = """            _ = run.Controller;"""

# C：处置不再置 disposed，后续执行不被拒绝。
DISPOSE_FLAG = """        _disposed = true;"""
DISPOSE_FLAG_NOOP = """        _disposed = false;"""

# D：发布结果前不再等待 StopAsync 终止整棵进程树。
STOP_BEFORE_RESULT = """                var drained = await StopAsync().ConfigureAwait(false);"""
STOP_BEFORE_RESULT_NOOP = """                _ = new Func<Task<bool>>(StopAsync);
                var drained = false;"""

# E：未声明绑定调用不再判 protocol 失败。
UNDECLARED_BINDING = """            ProtocolFailure("program requested an undeclared binding");"""
UNDECLARED_BINDING_NOOP = """            _ = fn;"""

MUTATIONS = [
    ("M1163-A", LAUNCH, HEAP_FLAG, HEAP_FLAG_NOOP, {NAMES[2940]}),
    ("M1163-B", RUNTIME, DISPOSE_ABORT, DISPOSE_ABORT_NOOP, {NAMES[2941]}),
    ("M1163-C", RUNTIME, DISPOSE_FLAG, DISPOSE_FLAG_NOOP, {NAMES[2941]}),
    ("M1163-D", EXECUTION, STOP_BEFORE_RESULT, STOP_BEFORE_RESULT_NOOP, {NAMES[2939]}),
    ("M1163-E", CONTROL, UNDECLARED_BINDING, UNDECLARED_BINDING_NOOP, {NAMES[2942]}),
]

# Theory 判据的括号参数可能含嵌套括号，故用贪婪 .* 匹配到 " [FAIL]" 前的最后一个右括号。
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
    """输出写文件而非管道：超时强杀整树后不依赖孤儿进程关闭 stdout 管道 EOF。"""
    path = LOGDIR / f"mut1163_{target}_stdout.log"
    with path.open("wb") as sink:
        proc = subprocess.Popen(
            [str(exe_of(target))], cwd=str(REPO), stdout=sink, stderr=subprocess.STDOUT,
        )
        try:
            proc.wait(timeout=300)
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
                (LOGDIR / f"mut1163_{label}.log").write_text(output, encoding="utf-8")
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
