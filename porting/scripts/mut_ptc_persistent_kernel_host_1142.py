r"""§1142 变异：C313 持久内核真进程装配（Kernel.start/stop/dispose）。

判据：Dsh.Tools.Tests 本刀新增的 13 条（PtcPersistentKernelHostTests T2836–T2848）。
按用户口径只实跑本脚本必要子集，其余既有 ACP/SDK/RPC/Fs/Sandbox/Tools 脚本未跑单列。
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


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


SUITE = "PtcPersistentKernelHostTests"
T2836 = f"{SUITE}.T2836CreateHostedRetainsStateAcrossEvaluationsInOneProcess"
T2837 = f"{SUITE}.T2837OwnerlessRunsUseFreshTemporaryProcesses"
T2838 = f"{SUITE}.T2838ReleaseDisposesProcessAndNextRunStartsFresh"
T2839 = f"{SUITE}.T2839ReportsWorkerExitWhenProcessDiesDuringEvaluationAndClearsState"
T2840 = f"{SUITE}.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive"
T2841 = f"{SUITE}.T2841RoundTripsBindingsAcrossPersistentEvaluations"
T2842 = f"{SUITE}.T2842TimeoutClearsRetainedState"
T2843 = f"{SUITE}.T2843AbortClearsRetainedState"
T2844 = f"{SUITE}.T2844RejectsConcurrentRunsForOneOwner"
T2845 = f"{SUITE}.T2845DisposalAbortsInFlightRunAndUnregistersPolicy"
T2846 = f"{SUITE}.T2846RefusesEmbeddedLaunchAndRestrictedModeWithoutConfine"
T2847 = f"{SUITE}.T2847RejectsInvalidProcessTrafficAndStopsKernel"
T2848 = f"{SUITE}.T2848OutputOverflowClearsRetainedState"

PROD = REPO / "src/Dsh.Tools/PtcPersistentKernelHost.cs"

# A：沙箱执行证据不再透传进运行结果（保留读取避免 CS0414）。
ENFORCEMENT = """            if (_confinedMode)
            {
                sandbox = sandbox with { Enforcement = _enforcement };"""
ENFORCEMENT_NOOP = """            if (_confinedMode)
            {
                sandbox = sandbox with { Enforcement = _enforcement is null ? null : null };"""

# B：原生 stdout 解码文本不再纳入输出账本。
NATIVE_ADMIT = """                text => control.Admit(text),"""
NATIVE_ADMIT_NOOP = """                _ => { },"""

# C：进程退出诊断丢弃退出码。
EXIT_CODE = """            control.Exit(process.ExitCode);"""
EXIT_CODE_NOOP = """            control.Exit(null);"""

# D：停机收口不再注销策略失效登记。
UNREGISTER = """        _cleanupPending = false;
        var unregister = _unregister;
        _unregister = null;
        unregister?.Invoke();
        // 上游 stop() 的排空告警：进程已退出但原始输出流未干净结束时仍完成清理，仅告警。"""
UNREGISTER_NOOP = """        _cleanupPending = false;
        _ = _unregister;
        _unregister = null;
        // 上游 stop() 的排空告警：进程已退出但原始输出流未干净结束时仍完成清理，仅告警。"""

# E：启动期沙箱不可用退化为普通 worker-exit。
START_KIND = """            var kind = error is SandboxUnavailableError ||
                       spec?.ConfinementRunner is { Length: > 0 } runner &&
                       SandboxDiagnostics.IsRunnerSpawnFailure(spawnError, runner, cwd)
                ? PtcFailureKind.SandboxUnavailable
                : PtcFailureKind.WorkerExit;"""
START_KIND_NOOP = """            var kind = PtcFailureKind.WorkerExit;"""

# 按用户要求补登的历史偶发全名（非本变异同因项）：并入 expected 后作为可缺席项，
# 不参与“必中”判定，避免无抖动轮因 missed 误判、有抖动轮因 extra 误判。
FLAKY_A = {
    "BrowserTerminalTests.KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess",
}
FLAKY = FLAKY_A

# §1147/§1152 后新增判据对同因逻辑格的同因 collateral，按现码实测定稿。
A_COLLATERAL = {
    "PtcPersistentKernelHostTests.T2880ClassifiesConfinedSpawnFailureWithRunnerEvidence",
    "PtcPersistentKernelHostTests.T2881ReportsSandboxRunnerRefusalBeforeReplReady",
    "PtcPersistentKernelHostTests.T2882MarksDeniedWhenDenialSignatureMatchesNonSandboxUnavailableFailure",
}
B_COLLATERAL = {
    "PtcRealNodePersistentTests.T2912RealNodeCapturesInheritedChildStreamsWithoutLosingRetainedVariables",
}
C_COLLATERAL = {
    "PtcPersistentKernelHostTests.T2873IdleCrashWarnsBoundedStderrTailAndReleasesOwner",
    "PtcPersistentKernelHostTests.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
    "PtcRealNodePersistentTests.T2913RealNodeReportsDirectExitStatusAndStderrAfterDrainingRawOutput",
}
E_COLLATERAL = {
    "PtcPersistentKernelHostTests.T2880ClassifiesConfinedSpawnFailureWithRunnerEvidence",
    "PtcRealNodePersistentTests.T2896RealNodeProviderConsumesSandboxPolicyAndRejectsUnconfinedRestrictedMode",
}

MUTATIONS = [
    ("M1142-A", PROD, ENFORCEMENT, ENFORCEMENT_NOOP, {T2836} | A_COLLATERAL | FLAKY_A),
    ("M1142-B", PROD, NATIVE_ADMIT, NATIVE_ADMIT_NOOP, {T2840} | B_COLLATERAL),
    ("M1142-C", PROD, EXIT_CODE, EXIT_CODE_NOOP, {T2839} | C_COLLATERAL),
    ("M1142-D", PROD, UNREGISTER, UNREGISTER_NOOP, {T2845}),
    ("M1142-E", PROD, START_KIND, START_KIND_NOOP, {T2846} | E_COLLATERAL),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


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
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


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
                (LOGDIR / f"mut1142_{label}.log").write_text(output, encoding="utf-8")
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
    baseline_ok = restore_code == 0 and run_code == 0 and not reds("tools", output)
    print(f"RESTORE tools build={restore_code} run={run_code} baseline_ok={baseline_ok} total={baseline_total}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(output[-800:])
    restore_ok = baseline_ok

    ok = restore_ok
    for label, expected, actual, verdict in rows:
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
