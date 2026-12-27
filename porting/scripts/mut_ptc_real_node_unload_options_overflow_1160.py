r"""§1160 变异：C313 真 Node 卸载中止、选项解析、解析输出溢出、打包载体、输出溢出与取消清理门必要子集。

判据：Dsh.Tools.Tests 本刀新增 6 个 test case（PtcRealNodePersistentTests
T2918–T2923）。按用户口径只实跑本脚本必要子集。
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
NAMES = {
    2918: f"{SUITE}.T2918RealNodeDisposesInFlightExecutionAndRemovesServiceOnUnload",
    2919: f"{SUITE}.T2919RealNodeResolvesConfinementAndValidatesOptionsBeforeStartingProcess",
    2920: f"{SUITE}.T2920RealNodeBoundsParseDiagnosticsAndClearsOwnerAfterParseOutputOverflow",
    2921: f"{SUITE}.T2921RealNodeRejectsPackagedHostWithoutPersistentBootstrapAndAcceptsNodeScript",
    2922: f"{SUITE}.T2922RealNodeBoundsOutputAndClearsStateAfterOverflow",
    2923: f"{SUITE}.T2923RealNodeRejectsNewRunUntilCancellationCleanupCompletes",
}
# 已知偶发项（§1156 补登与基线复跑均见过）：可缺席、复现也不计 extra。
FLAKY = {
    "PtcPersistentKernelHostTests.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
    "BrowserTerminalTests.KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess",
    "BrowserTerminalTests.SharesConcurrentCloseAttemptsAndPermitsRetryAfterTerminationFails",
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcPersistentProcessTests.T2861InteroperatesWithHostPersistentKernelControlEndToEnd",
    "PtcOsProcessTests.T2791RetainsRealChildLogsAndNativeStderrTailOnFailure",
    "DetachedRunsTests.DrainWaitsForARunTrackedWhileAPriorWaveWasSettling",
}
# 同因 collateral（按首轮实测定稿）
COLLATERAL: dict[str, set[str]] = {
    "M1160-B": {"PtcPersistentRuntimeTests.T2813ResolveAppliesPolicyCwdAndTimeoutAndRefusesAfterDisposal"},
    "M1160-C": {
        "OutputLedgerTests.RetainsABoundedPrefixWhenLogsOrAFailureDiagnosticExceedTheLimit",
    },
    "M1160-D": {"PtcPersistentKernelHostTests.T2846RefusesEmbeddedLaunchAndRestrictedModeWithoutConfine"},
    "M1160-E": {
        "PtcPersistentKernelControlTests.T2827AdmitsLogsAndBoundsOuterOutputWithRetainedClearMessage",
        "PtcPersistentKernelControlTests.T2834StopsOnOutputLimitOrOwnerlessButKeepsRetainedOwner",
        "PtcPersistentKernelControlTests.T2835YieldFramesLetsQueuedRawOutputWinOverTerminalFrame",
        "PtcPersistentKernelControlTests.T2883FinalDiagnosticOverflowClearsRetainedOwnerAndReportsLimit",
        "PtcPersistentKernelHostTests.T2848OutputOverflowClearsRetainedState",
        "PtcRealNodePersistentTests.T2894RealNodeOutputBudgetOverflowClearsRetainedVariables",
        "PtcRealNodePersistentTests.T2920RealNodeBoundsParseDiagnosticsAndClearsOwnerAfterParseOutputOverflow",
    },
}

HOST = REPO / "src/Dsh.Tools/PtcPersistentKernelHost.cs"
CONTROL = REPO / "src/Dsh.Tools/PtcPersistentKernelControl.cs"
RUNTIME = REPO / "src/Dsh.Tools/PtcPersistentRuntime.cs"
LEDGER = REPO / "src/Dsh.Tools/OutputLedger.cs"

# A：绑定返回 null（JSON null）被误判成缺失值（恢复旧的三元特殊化）。
NULL_BINDING = """        var resolved = await captured(node).ConfigureAwait(false);
        return OutputLedger.FromJsonNode(resolved);"""
NULL_BINDING_NOOP = """        var resolved = await captured(node).ConfigureAwait(false);
        return resolved is null ? null : OutputLedger.FromJsonNode(resolved);"""

# B：Resolve 不再拒绝相对 cwd。
RELATIVE_CWD = """        if (!Path.IsPathFullyQualified(cwd))"""
RELATIVE_CWD_NOOP = """        if (cwd.Length == 0)"""

# C：output-limit 失败诊断按两倍预算截断，越过外层输出硬上限。
LIMIT_TRUNCATE = """        var availableMessageBytes = _maxBytes - retainedBytes;
        var message = JsonByteMeter.TruncateStringBytes(fullMessage, availableMessageBytes);"""
LIMIT_TRUNCATE_NOOP = """        var availableMessageBytes = _maxBytes - retainedBytes + _maxBytes;
        var message = JsonByteMeter.TruncateStringBytes(fullMessage, availableMessageBytes);"""

# D：打包载体 + 持久模式不再要求显式 node-script 启动。
PACKAGED_GUARD = """        if (_config.ExecutionMode == PtcExecutionMode.PersistentInMemory &&
            options.Config.Launch is PtcLaunchConfig.Embedded)
        {
            throw new InvalidOperationException("Persistent PTC requires a node-script launch");
        }"""
PACKAGED_GUARD_NOOP = """        if (_config.ExecutionMode != PtcExecutionMode.PersistentInMemory &&
            options.Config.Launch is PtcLaunchConfig.Embedded)
        {
            throw new InvalidOperationException("Persistent PTC requires a node-script launch");
        }"""

# E：输出上限失败不再停机清理（保留变量与进程继续存活）。
STOP_CONDITION = """        var shouldStop = discard || outcome.Error?.Kind == PtcFailureKind.OutputLimit ||
            evaluation.Spec.Request.StateOwner is null;"""
STOP_CONDITION_NOOP = """        var shouldStop = outcome.Error?.Kind != PtcFailureKind.OutputLimit &&
            (discard || evaluation.Spec.Request.StateOwner is null);"""

# F：求值在飞时不再拒绝同归属者的新运行（并发门失效）。
RUNNING_GATE = """        if (_running)
        {
            throw new InvalidOperationException("persistent PTC does not accept concurrent runs for one state owner");
        }"""
RUNNING_GATE_NOOP = """        _ = _running;"""

MUTATIONS = [
    ("M1160-A", HOST, NULL_BINDING, NULL_BINDING_NOOP, {NAMES[2918]}),
    ("M1160-B", RUNTIME, RELATIVE_CWD, RELATIVE_CWD_NOOP, {NAMES[2919]}),
    ("M1160-C", LEDGER, LIMIT_TRUNCATE, LIMIT_TRUNCATE_NOOP, {NAMES[2920]}),
    ("M1160-D", RUNTIME, PACKAGED_GUARD, PACKAGED_GUARD_NOOP, {NAMES[2921]}),
    ("M1160-E", CONTROL, STOP_CONDITION, STOP_CONDITION_NOOP, {NAMES[2922]}),
    ("M1160-F", HOST, RUNNING_GATE, RUNNING_GATE_NOOP, {NAMES[2923]}),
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
                (LOGDIR / f"mut1160_{label}.log").write_text(output, encoding="utf-8")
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
