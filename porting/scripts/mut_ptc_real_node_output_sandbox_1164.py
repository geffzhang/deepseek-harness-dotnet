r"""§1164 变异：C313 空 console 条目、原生输出溢出定界与受限模式 fail-closed 必要子集。

判据：Dsh.Tools.Tests 本刀新增 3 个方法 / 4 个 test case（PtcRealNodeProgramTests
T2943、T2944、T2945 两行 Theory）。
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

SUITE = "PtcRealNodeProgramTests"
NAMES = {
    2943: f"{SUITE}.T2943RealNodeProgramPreservesEmptyConsoleEntries",
    2944: f"{SUITE}.T2944RealNodeProgramBoundsNativeOutputOverflow",
    2945: f"{SUITE}.T2945RealNodeProgramRequiresOsConfinementBackendForRestrictedModes",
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
}
# 同因 collateral（按实测定稿）
COLLATERAL: dict[str, set[str]] = {
    "M1164-B": {
        "PtcHostExecutionTests.T2681TurnsOuterOutputOverflowIntoBoundedOutputLimit",
        "PtcNativeOutputTests.T2767HostExecutionKeepsFittingNativeOutputPrefixOnOverflow",
        "PtcNativeOutputTests.T2931HostExecutionTurnsOverflowDuringTerminationDrainIntoOutputLimit",
    },
    "M1164-C": {
        "OutputLedgerTests.RetainsABoundedPrefixWhenLogsOrAFailureDiagnosticExceedTheLimit",
        "PtcHostExecutionTests.T2681TurnsOuterOutputOverflowIntoBoundedOutputLimit",
        "PtcNativeOutputTests.T2767HostExecutionKeepsFittingNativeOutputPrefixOnOverflow",
        "PtcNativeOutputTests.T2931HostExecutionTurnsOverflowDuringTerminationDrainIntoOutputLimit",
        "PtcPersistentKernelControlTests.T2827AdmitsLogsAndBoundsOuterOutputWithRetainedClearMessage",
        "PtcRealNodePersistentTests.T2894RealNodeOutputBudgetOverflowClearsRetainedVariables",
        "PtcRealNodeProgramTests.T2929RealNodeProgramEnforcesCombinedOutputCap",
    },
    "M1164-D": {
        "PtcHostLaunchTests.T2774RejectsRequiredSandboxWithoutAllocatingAProcess",
        "PtcHostProcessLauncherTests.T2804RefusesRestrictedModeWithoutConfine",
        "PtcPersistentKernelHostTests.T2846RefusesEmbeddedLaunchAndRestrictedModeWithoutConfine",
        "PtcRealNodePersistentTests.T2896RealNodeProviderConsumesSandboxPolicyAndRejectsUnconfinedRestrictedMode",
    },
    "M1164-E": {
        "PtcHostExecutionTests.T2681TurnsOuterOutputOverflowIntoBoundedOutputLimit",
        "PtcNativeOutputTests.T2767HostExecutionKeepsFittingNativeOutputPrefixOnOverflow",
        "PtcNativeOutputTests.T2931HostExecutionTurnsOverflowDuringTerminationDrainIntoOutputLimit",
    },
}

CONTROL = REPO / "src/Dsh.Tools/PtcHostControl.cs"
LEDGER = REPO / "src/Dsh.Tools/OutputLedger.cs"
LAUNCH = REPO / "src/Dsh.Tools/PtcHostLaunch.cs"

# A：空字符串 log 帧被忽略。
LOG_ADMIT = """                Admit(text.Value);"""
LOG_ADMIT_NOOP = """                if (text.Value.Length > 0) Admit(text.Value);"""

# B：溢出定稿丢触发文本，日志中看不到任何前缀。
OVERFLOW_TEXT = """overflowText: text);"""
OVERFLOW_TEXT_NOOP = """overflowText: null);"""

# C：超限定界不再为诊断预留空间。
LOG_BUDGET = """        var logBudget = _maxBytes - messageBytes;"""
LOG_BUDGET_NOOP = """        var logBudget = _maxBytes + messageBytes;"""

# D：受限模式缺沙箱后端时静默放行（不再 fail-closed）。
CONFINE_GATE = """        if (policy.Mode != SandboxMode.DangerFullAccess)
        {
            if (options.Confine is null) throw new SandboxUnavailableError(policy.Mode);
            confined = await options.Confine(argv, policy, cancellationToken).ConfigureAwait(false);"""
CONFINE_GATE_NOOP = """        if (policy.Mode != SandboxMode.DangerFullAccess && options.Confine is not null)
        {
            confined = await options.Confine(argv, policy, cancellationToken).ConfigureAwait(false);"""

# E：原始输出溢出时不再置 _outputOverflow，重定稿走失败分支并丢失触发文本前缀。
OVERFLOW_FLAG = """            if (!_ledger.Admit(text, _logs))
            {
                _outputOverflow = true;"""
OVERFLOW_FLAG_NOOP = """            if (!_ledger.Admit(text, _logs))
            {
                _ = _overflowText;"""

MUTATIONS = [
    ("M1164-A", CONTROL, LOG_ADMIT, LOG_ADMIT_NOOP, {NAMES[2943]}),
    ("M1164-B", CONTROL, OVERFLOW_TEXT, OVERFLOW_TEXT_NOOP, {NAMES[2944]}),
    ("M1164-C", LEDGER, LOG_BUDGET, LOG_BUDGET_NOOP, {NAMES[2944]}),
    ("M1164-D", LAUNCH, CONFINE_GATE, CONFINE_GATE_NOOP, {NAMES[2945]}),
    ("M1164-E", CONTROL, OVERFLOW_FLAG, OVERFLOW_FLAG_NOOP, {NAMES[2944]}),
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
    path = LOGDIR / f"mut1164_{target}_stdout.log"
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
                (LOGDIR / f"mut1164_{label}.log").write_text(output, encoding="utf-8")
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
