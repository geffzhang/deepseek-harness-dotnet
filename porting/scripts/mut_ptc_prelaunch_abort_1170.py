r"""§1170 变异：C313 启动前 abort 前门与 null 死线必要子集。

判据：Dsh.Tools.Tests 本刀新增 4 个 test case
（T2960/T2962/T2963 在 PtcHostProcessLauncherTests，T2961 在 PtcHostExecutionTests）。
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
    2960: "PtcHostProcessLauncherTests.T2960AlreadyAbortedRunSkipsExecutableLookupAndSpawn",
    2961: "PtcHostExecutionTests.T2961NullDeadlineOutlivesNumericCeilingUntilCallerAborts",
    2962: "PtcHostProcessLauncherTests.T2962CancellationRacingExecutableLookupCompletionDoesNotSpawn",
    2963: "PtcHostProcessLauncherTests.T2963CancellationDuringConfinementResolvesWithoutSpawning",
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
    "PtcPersistentKernelHostTests.T2873IdleCrashWarnsBoundedStderrTailAndReleasesOwner",
    "PtcHostProcessLauncherTests.T2809ClassifiesBadUtf8FromHostedRealChildAsProtocolFailure",
    "PtcOsProcessTests.T2799ClassifiesBadUtf8FromRealChildAsProtocolFailure",
    "PtcHostFailureTests.T2782ReportsStartupTransportLossWhenDirectOutcomeRejects",
    "PtcPersistentKernelHostTests.T2886DoesNotDispatchToExitedIdleProcessDuringHandling",
}
# 同因 collateral（按实测定稿）
COLLATERAL: dict[str, set[str]] = {
    "M1170-D": {
        "PtcHostExecutionTests.T2683MapsCallerAbortToAbortFailureWithReason",
        "PtcHostProcessLauncherTests.T2810DisposalAbortsHostedRun",
        "PtcHostProcessLauncherTests.T2811PolicyInvalidationAbortsHostedRun",
        "PtcRealNodeProgramTests.T2941RealNodeProgramDisposesActiveProgramAndRejectsLaterExecution",
        "PtcRealNodeProgramTests.T2949RealNodeProgramCancelEndsActiveProgramAndClosesManagedProcess",
    },
}

LAUNCHER = REPO / "src/Dsh.Tools/PtcHostProcessLauncher.cs"
EXECUTION = REPO / "src/Dsh.Tools/PtcHostExecution.cs"

# A：删除启动前已中止过分歧门，已中止运行仍进入可执行解析。
PRELAUNCH_ABORT = """        // 上游 index.ts:195 的 abort 前门：已中止的运行不得开始可执行解析或沙箱 wrap。
        if (token.IsCancellationRequested)
        {
            return new PtcRunResult([], Error: new PtcRunFailure(
                PtcFailureKind.Abort, PtcHostExecution.MessageOf(options.Signal?.Reason)));
        }
"""
PRELAUNCH_ABORT_NOOP = """        // 变异：删除已中止前门。
"""

# B：显式 null 死线退回部署默认，注册 wall timer。
DEADLINE_GUARD = """        if (options.TimeoutMs is { } deadlineMs)"""
DEADLINE_GUARD_NOOP = """        if ((options.TimeoutMs ?? options.Config.TimeoutMs) is { } deadlineMs)"""

# C：启动前取消结算丢失调用方中止原因文本。
CATCH_REASON = """        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 上游在 spawn 前 abort 时同样结算为 abort，而不是把取消异常抛给调用方。
            return new PtcRunResult([], Error: new PtcRunFailure(
                PtcFailureKind.Abort, PtcHostExecution.MessageOf(options.Signal?.Reason)));
        }"""
CATCH_REASON_NOOP = """        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 变异：丢失中止原因文本。
            return new PtcRunResult([], Error: new PtcRunFailure(
                PtcFailureKind.Abort, "aborted"));
        }"""

# D：外部取消误分类为 timeout。
ABORT_KIND = """                : new PtcRunFailure(PtcFailureKind.Abort, MessageOf(signal.Reason)));"""
ABORT_KIND_NOOP = """                : new PtcRunFailure(PtcFailureKind.Timeout, MessageOf(signal.Reason)));"""

# E：启动前取消异常不再结算为 abort，而是抛给调用方（筛选器退化为仅无信号时捕获）。
CATCH_GUARD = """        catch (OperationCanceledException) when (token.IsCancellationRequested)"""
CATCH_GUARD_NOOP = """        catch (OperationCanceledException) when (token.IsCancellationRequested && options.Signal is null)"""

MUTATIONS = [
    ("M1170-A", LAUNCHER, PRELAUNCH_ABORT, PRELAUNCH_ABORT_NOOP, {NAMES[2960]}),
    ("M1170-B", EXECUTION, DEADLINE_GUARD, DEADLINE_GUARD_NOOP, {NAMES[2961]}),
    ("M1170-C", LAUNCHER, CATCH_REASON, CATCH_REASON_NOOP, {NAMES[2962], NAMES[2963]}),
    ("M1170-D", EXECUTION, ABORT_KIND, ABORT_KIND_NOOP, {NAMES[2961]}),
    ("M1170-E", LAUNCHER, CATCH_GUARD, CATCH_GUARD_NOOP, {NAMES[2962], NAMES[2963]}),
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
    """输出写文件而非管道：超时强杀整树后不依赖孤儿进程关闭 stdout 管道 EOF。"""
    path = LOGDIR / f"mut1170_{target}_stdout.log"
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
                (LOGDIR / f"mut1170_{label}.log").write_text(output, encoding="utf-8")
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
