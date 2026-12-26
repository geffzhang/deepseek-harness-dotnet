r"""§1158 变异：C313 真 Node 继承子进程流、直接退出状态与归属者隔离必要子集。

判据：Dsh.Tools.Tests 本刀新增 3 个 test case（PtcRealNodePersistentTests
T2912、T2913、T2914）。按用户口径只实跑本脚本必要子集。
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
    2912: f"{SUITE}.T2912RealNodeCapturesInheritedChildStreamsWithoutLosingRetainedVariables",
    2913: f"{SUITE}.T2913RealNodeReportsDirectExitStatusAndStderrAfterDrainingRawOutput",
    2914: f"{SUITE}.T2914RealNodeIsolatesOwnersAndUsesFreshStateWithoutOwner",
}
# 已知偶发项（§1156 补登与基线复跑均见过）：可缺席、复现也不计 extra。
FLAKY = {
    f"{HOST_TESTS}.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
    "BrowserTerminalTests.KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess",
}
# 同因 collateral（按首轮实测定稿）：
# A 杀 raw stdout 接纳 → 原生输出归因 T2840 同时断 stdout；
# B 杀 stderr 接纳 → T2873 尾窗、T2881/T2882 runner 拒绝证据、T2840 同时断 stderr；
# C 丢退出码 → T2870/T2873/T2839 退出文案；
# D 复用已退出内核 → T2839/T2842/T2843/T2848/T2894/T2896 重启换新、T2820 关闭内核替换；
# E 归属者共享首个内核 → T2815/T2817/T2821/T2902/T2908 归属者隔离与并发门。
COLLATERAL = {
    "M1158-A": {
        f"{HOST_TESTS}.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
    },
    "M1158-B": {
        f"{HOST_TESTS}.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
        f"{HOST_TESTS}.T2873IdleCrashWarnsBoundedStderrTailAndReleasesOwner",
        f"{HOST_TESTS}.T2881ReportsSandboxRunnerRefusalBeforeReplReady",
        f"{HOST_TESTS}.T2882MarksDeniedWhenDenialSignatureMatchesNonSandboxUnavailableFailure",
    },
    "M1158-C": {
        f"{CONTROL_TESTS}.T2870IdleFailureWarnsBoundedStderrTailAndStopFailure",
        f"{HOST_TESTS}.T2839ReportsWorkerExitWhenProcessDiesDuringEvaluationAndClearsState",
        f"{HOST_TESTS}.T2873IdleCrashWarnsBoundedStderrTailAndReleasesOwner",
    },
    "M1158-D": {
        f"{HOST_TESTS}.T2839ReportsWorkerExitWhenProcessDiesDuringEvaluationAndClearsState",
        f"{HOST_TESTS}.T2842TimeoutClearsRetainedState",
        f"{HOST_TESTS}.T2843AbortClearsRetainedState",
        f"{HOST_TESTS}.T2848OutputOverflowClearsRetainedState",
        f"{RUNTIME_TESTS}.T2820ReplacesClosedKernelOnNextRun",
        f"{SUITE}.T2894RealNodeOutputBudgetOverflowClearsRetainedVariables",
        f"{SUITE}.T2896RealNodeProviderConsumesSandboxPolicyAndRejectsUnconfinedRestrictedMode",
    },
    "M1158-E": {
        "PtcPersistentDisposeOrderTests.T2902WaitsForAnotherEnvironmentToStopBeforeReportingFailedCleanup",
        f"{RUNTIME_TESTS}.T2815IsolatesOwnersAndDropsOwnerlessKernels",
        f"{RUNTIME_TESTS}.T2817RejectsOverlappingRunsForOneOwnerAndPermitsOtherOwners",
        f"{RUNTIME_TESTS}.T2821DisposalDisposesAllKernelsAndClosesService",
        f"{SUITE}.T2908RealNodeRejectsOverlappingOwnerRunsAndPermitsOtherOwners",
    },
}

HOST = REPO / "src/Dsh.Tools/PtcPersistentKernelHost.cs"
CONTROL = REPO / "src/Dsh.Tools/PtcPersistentKernelControl.cs"
RUNTIME = REPO / "src/Dsh.Tools/PtcPersistentRuntime.cs"

# A：宿主不再把原生 stdout 文本纳入外层输出账本（继承子进程的 stdout 归因丢失）。
HOST_STDOUT_ADMIT = """                text => control.Admit(text),
"""
HOST_STDOUT_ADMIT_NOOP = """                text => { },
"""

# B：宿主不再接纳 stderr（日志与退出诊断尾窗同时丢失）。
HOST_STDERR_ADMIT = """                AdmitStderr: text => control.Admit(text, trackStderr: true)));"""
HOST_STDERR_ADMIT_NOOP = """                AdmitStderr: _ => { }));"""

# C：退出结算丢掉退出码（诊断里不再报告直接退出状态）。
EXIT_CODE = """        var code = exitCode is { } value ? value.ToString() : "null";"""
EXIT_CODE_NOOP = """        var code = "null";"""

# D：已退出的内核仍按 Closed 判断复用，下一次求值不再换新进程。
CLOSED_REUSE = """        if (entry is null || entry.Kernel.Closed)"""
CLOSED_REUSE_NOOP = """        if (entry is null)"""

# E：归属者查表复用第一个现有内核而不是按归属者对象身份隔离。
OWNER_LOOKUP = """        if (spec.Request.StateOwner is { } owner)
        {
            lock (_gate)
            {
                _owners.TryGetValue(owner, out entry);
            }
"""
OWNER_LOOKUP_NOOP = """        if (spec.Request.StateOwner is { } owner)
        {
            lock (_gate)
            {
                entry = _owners.FirstOrDefault().Value;
            }
"""

MUTATIONS = [
    ("M1158-A", HOST, HOST_STDOUT_ADMIT, HOST_STDOUT_ADMIT_NOOP, {NAMES[2912]}),
    ("M1158-B", HOST, HOST_STDERR_ADMIT, HOST_STDERR_ADMIT_NOOP, {NAMES[2912], NAMES[2913]}),
    ("M1158-C", CONTROL, EXIT_CODE, EXIT_CODE_NOOP, {NAMES[2913]}),
    ("M1158-D", RUNTIME, CLOSED_REUSE, CLOSED_REUSE_NOOP, {NAMES[2913]}),
    ("M1158-E", RUNTIME, OWNER_LOOKUP, OWNER_LOOKUP_NOOP, {NAMES[2914]}),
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
                (LOGDIR / f"mut1158_{label}.log").write_text(output, encoding="utf-8")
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
