r"""§1167 变异：C313 执行模式配置 workspace 解析与 provider 重载清状态必要子集。

判据：Dsh.Tools.Tests 本刀新增 3 个 test case（PtcRealNodeProgramTests
T2952 两行 Theory、PtcPersistentRuntimeTests T2953）。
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
    2952: "PtcRealNodeProgramTests.T2952RuntimeResolvesOmittedCwdFromConfiguredWorkspace",
    2953: "PtcPersistentRuntimeTests.T2953ProviderReloadWithAnotherExecutionModeClearsRetainedOwnerState",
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
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcHostFailureTests.T2782ReportsStartupTransportLossWhenDirectOutcomeRejects",
}
# 同因 collateral（按实测定稿）
COLLATERAL: dict[str, set[str]] = {
    "M1167-A": {
        "NodePtcRuntimeTests.T2690ResolvesOmittedCwdFromWorkspaceAndClampsExplicitTimeout",
    },
    "M1167-C": {
        "PtcPersistentDisposeOrderTests.T2902WaitsForAnotherEnvironmentToStopBeforeReportingFailedCleanup",
        "PtcPersistentKernelHostTests.T2845DisposalAbortsInFlightRunAndUnregistersPolicy",
        "PtcPersistentKernelHostTests.T2887KeepsIdleCrashCleanupTrackedThrough",
        "PtcPersistentRuntimeTests.T2821DisposalDisposesAllKernelsAndClosesService",
        "PtcRealNodePersistentTests.T2918RealNodeDisposesInFlightExecutionAndRemovesServiceOnUnload",
    },
    "M1167-D": {
        "PtcPersistentPolicyAdmissionTests.T2866DisposalDuringPolicyWaitRejectsAdmissionWithoutCreatingKernel",
        "PtcPersistentRuntimeTests.T2813ResolveAppliesPolicyCwdAndTimeoutAndRefusesAfterDisposal",
        "PtcPersistentRuntimeTests.T2821DisposalDisposesAllKernelsAndClosesService",
        "PtcRealNodePersistentTests.T2918RealNodeDisposesInFlightExecutionAndRemovesServiceOnUnload",
    },
    "M1167-E": {
        "PtcPersistentRuntimeTests.T2812MetadataMatchesUpstreamReplProvider",
        "PtcRealNodePersistentTests.T2919RealNodeResolvesConfinementAndValidatesOptionsBeforeStartingProcess",
        "PtcRealNodePersistentTests.T2921RealNodeRejectsPackagedHostWithoutPersistentBootstrapAndAcceptsNodeScript",
    },
}

NODE_RUNTIME = REPO / "src/Dsh.Tools/NodePtcRuntime.cs"
PERSISTENT_RUNTIME = REPO / "src/Dsh.Tools/PtcPersistentRuntime.cs"

# A：per-call 前门忽略显式 cwd。
NODE_CWD = """        var cwd = request.Cwd ?? policy.WorkspaceRoot;"""
NODE_CWD_NOOP = """        var cwd = policy.WorkspaceRoot;"""

# B：持久前门忽略配置的 workspace 根。
PERSISTENT_CWD = """        var cwd = request.Cwd ?? policy.WorkspaceRoot;"""
PERSISTENT_CWD_NOOP = """        var cwd = request.Cwd ?? Path.GetFullPath(".");"""

# C：provider 卸载不再处置保留内核，旧状态泄漏。
DISPOSE_KERNEL = """                await entry.Kernel.DisposeAsync().ConfigureAwait(false);"""
DISPOSE_KERNEL_NOOP = """                _ = entry;"""

# D：provider 卸载不置 disposed，旧 provider 仍可继续解析旧 retained 状态。
DISPOSE_FLAG = """        if (_disposed) return;
        _disposed = true;"""
DISPOSE_FLAG_NOOP = """        if (_disposed) return;
        _disposed = false;"""

# E：持久 provider 伪装成 function-body 形态。
REPL_FORMAT = """    public override string ProgramFormat => ReplProgramFormat;"""
REPL_FORMAT_NOOP = """    public override string ProgramFormat => FunctionBodyProgramFormat;"""

MUTATIONS = [
    ("M1167-A", NODE_RUNTIME, NODE_CWD, NODE_CWD_NOOP, {NAMES[2952]}),
    ("M1167-B", PERSISTENT_RUNTIME, PERSISTENT_CWD, PERSISTENT_CWD_NOOP, {NAMES[2952]}),
    ("M1167-C", PERSISTENT_RUNTIME, DISPOSE_KERNEL, DISPOSE_KERNEL_NOOP, {NAMES[2953]}),
    ("M1167-D", PERSISTENT_RUNTIME, DISPOSE_FLAG, DISPOSE_FLAG_NOOP, {NAMES[2953]}),
    ("M1167-E", PERSISTENT_RUNTIME, REPL_FORMAT, REPL_FORMAT_NOOP, {NAMES[2953]}),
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
    path = LOGDIR / f"mut1167_{target}_stdout.log"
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
                (LOGDIR / f"mut1167_{label}.log").write_text(output, encoding="utf-8")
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
