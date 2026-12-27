r"""§1168 变异：C313 REPL `_`/`_error` 赋值与策略清理交错准入必要子集。

判据：Dsh.Tools.Tests 本刀新增 6 个 test case（PtcRealNodePersistentTests T2954 两行 Theory、
PtcPersistentPolicyAdmissionTests T2955/T2956 各两行 Theory）。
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
    2954: "PtcRealNodePersistentTests.T2954RealNodeKeepsUnderscoreAssignmentsAndSubsequentToolsInActiveEvaluation",
    2955: "PtcPersistentPolicyAdmissionTests.T2955CanceledCallStaysAbortedWhenPolicyChangesBackDuringEarlierCleanup",
    2956: "PtcPersistentPolicyAdmissionTests.T2956ProviderUnloadDuringEarlierCleanupRejectsRetainedCall",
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
}
# 同因 collateral（按实测定稿）
COLLATERAL: dict[str, set[str]] = {
    "M1168-B": {
        "PtcPersistentPolicyAdmissionTests.T2866DisposalDuringPolicyWaitRejectsAdmissionWithoutCreatingKernel",
    },
    "M1168-C": {
        "NodePtcRuntimeTests.T2693PassesBootDataNamespacesAndBindingsToExecutor",
        "NodePtcRuntimeTests.T2696AbortsLiveRunWhenPolicyProcessesReleaseFires",
        "PtcHostProcessLauncherTests.T2810DisposalAbortsHostedRun",
        "PtcHostProcessLauncherTests.T2811PolicyInvalidationAbortsHostedRun",
        "PtcHostProcessLauncherTests.T2948UnregistersSessionResourceWhenProcessSpawnFails",
    },
    "M1168-D": {
        "PtcPersistentKernelHostTests.T2845DisposalAbortsInFlightRunAndUnregistersPolicy",
        "PtcPersistentPolicyAdmissionTests.T2863PolicyReleaseAbortsActivePersistentRunAndUnregistersAdmission",
        "PtcPersistentPolicyAdmissionTests.T2864WaitsForInvalidatedPolicyProcessesBeforeCreatingKernel",
        "PtcPersistentPolicyAdmissionTests.T2865PolicyChangeDuringWaitAbortsWithoutSpawningAnyProcess",
        "PtcPersistentPolicyAdmissionTests.T2866DisposalDuringPolicyWaitRejectsAdmissionWithoutCreatingKernel",
        "PtcPersistentPolicyAdmissionTests.T2867OneShotWiderPolicyUsesSeparateKernelAndLeavesStandingStateUntouched",
    },
    "M1168-E": {
        "PtcPersistentPolicyAdmissionTests.T2863PolicyReleaseAbortsActivePersistentRunAndUnregistersAdmission",
        "PtcPersistentPolicyAdmissionTests.T2865PolicyChangeDuringWaitAbortsWithoutSpawningAnyProcess",
    },
}

NODE_RUNTIME = REPO / "src/Dsh.Tools/NodePtcRuntime.cs"
PERSISTENT_RUNTIME = REPO / "src/Dsh.Tools/PtcPersistentRuntime.cs"

# A：per-call 前门等候旧策略清理返回后不再拒绝已卸载运行。
NODE_DISPOSED = """            // 等候旧策略清理期间 provider 可能被卸载；与持久前门同序，不把已处置运行交给执行体。
            if (_disposed)
            {
                throw new InvalidOperationException("ptc-runtime-node: run after disposal");
            }
"""
NODE_DISPOSED_NOOP = """            // 变异：等候清理后不检查卸载。
"""

# B：持久前门等候旧策略清理返回后不再拒绝已卸载运行。
PERSISTENT_DISPOSED = """            await _options.Processes.WaitAsync(policy.SessionId).ConfigureAwait(false);
            if (_disposed) throw new InvalidOperationException("persistent PTC: run after disposal");"""
PERSISTENT_DISPOSED_NOOP = """            await _options.Processes.WaitAsync(policy.SessionId).ConfigureAwait(false);"""

# C：per-call 前门不在等候旧策略清理之前登记作废门。
NODE_REGISTER = """        var unregister = spec.Request.SandboxPolicy is { } policy
            ? _options.Processes.Register(policy, async () =>
            {
                controller.Abort(new InvalidOperationException("sandbox mode changed"));
                await completion.Task.ConfigureAwait(false);
            })
            : null;"""
NODE_REGISTER_NOOP = """        Action? unregister = null;"""

# D：持久前门不在等候旧策略清理之前登记作废门。
PERSISTENT_REGISTER = """        var unregister = _options.Processes.Register(policy, async () =>
        {
            controller.Abort(new InvalidOperationException("sandbox mode changed"));
            await completion.Task.ConfigureAwait(false);
        });"""
PERSISTENT_REGISTER_NOOP = """        var unregister = (Action)(() => { });"""

# E：持久前门不把合成取消信号传给内核。
PERSISTENT_SIGNAL = """        var admitted = spec with { Request = spec.Request with { Signal = signal } };"""
PERSISTENT_SIGNAL_NOOP = """        var admitted = spec;"""

MUTATIONS = [
    ("M1168-A", NODE_RUNTIME, NODE_DISPOSED, NODE_DISPOSED_NOOP, {NAMES[2956]}),
    ("M1168-B", PERSISTENT_RUNTIME, PERSISTENT_DISPOSED, PERSISTENT_DISPOSED_NOOP, {NAMES[2956]}),
    ("M1168-C", NODE_RUNTIME, NODE_REGISTER, NODE_REGISTER_NOOP, {NAMES[2955], NAMES[2956]}),
    ("M1168-D", PERSISTENT_RUNTIME, PERSISTENT_REGISTER, PERSISTENT_REGISTER_NOOP, {NAMES[2955], NAMES[2956]}),
    ("M1168-E", PERSISTENT_RUNTIME, PERSISTENT_SIGNAL, PERSISTENT_SIGNAL_NOOP, {NAMES[2955]}),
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
    path = LOGDIR / f"mut1168_{target}_stdout.log"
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
                (LOGDIR / f"mut1168_{label}.log").write_text(output, encoding="utf-8")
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
