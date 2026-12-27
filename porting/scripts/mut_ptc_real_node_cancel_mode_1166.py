r"""§1166 变异：C313 真 Node 单次进程取消在跑程序与 per-call 每次全新状态必要子集。

判据：Dsh.Tools.Tests 本刀新增 4 个 test case（PtcRealNodeProgramTests
T2949 两行 Theory、T2950 两行 Theory）。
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
    2949: f"{SUITE}.T2949RealNodeProgramCancelEndsActiveProgramAndClosesManagedProcess",
    2950: f"{SUITE}.T2950RealNodeProgramStartsFreshStateForEachCallInPerCallMode",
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
}
# 同因 collateral（按实测定稿）
COLLATERAL: dict[str, set[str]] = {
    "M1166-A": {
        "PtcHostExecutionTests.T2683MapsCallerAbortToAbortFailureWithReason",
        "PtcHostProcessLauncherTests.T2810DisposalAbortsHostedRun",
        "PtcHostProcessLauncherTests.T2811PolicyInvalidationAbortsHostedRun",
        "PtcRealNodeProgramTests.T2941RealNodeProgramDisposesActiveProgramAndRejectsLaterExecution",
    },
    "M1166-B": {
        "PtcHostExecutionTests.T2683MapsCallerAbortToAbortFailureWithReason",
    },
    "M1166-C": {
        "PtcHostExecutionTests.T2683MapsCallerAbortToAbortFailureWithReason",
        "PtcHostProcessLauncherTests.T2810DisposalAbortsHostedRun",
        "PtcHostProcessLauncherTests.T2811PolicyInvalidationAbortsHostedRun",
    },
    "M1166-D": {
        "NodePtcRuntimeTests.T2689AdvertisesProviderMetadataAndCappedTimeout",
    },
    "M1166-E": {
        "NodePtcRuntimeTests.T2689AdvertisesProviderMetadataAndCappedTimeout",
    },
}

EXECUTION = REPO / "src/Dsh.Tools/PtcHostExecution.cs"
RUNTIME = REPO / "src/Dsh.Tools/NodePtcRuntime.cs"

# A：调用方取消被误分类为超时。
ABORT_KIND = """                : new PtcRunFailure(PtcFailureKind.Abort, MessageOf(signal.Reason)));"""
ABORT_KIND_NOOP = """                : new PtcRunFailure(PtcFailureKind.Timeout, MessageOf(signal.Reason)));"""

# B：取消原因文本被换掉。
ABORT_REASON = """                : new PtcRunFailure(PtcFailureKind.Abort, MessageOf(signal.Reason)));"""
ABORT_REASON_NOOP = """                : new PtcRunFailure(PtcFailureKind.Abort, "aborted"));"""

# C：只监听内部控制器，调用方信号不触发 OnAbort。
ABORT_REGISTER = """        using var abortRegistration = signal.Token.Register(OnAbort);"""
ABORT_REGISTER_NOOP = """        using var abortRegistration = controller.Signal.Token.Register(OnAbort);"""

# D：per-call provider 伪装成 REPL 形态。
PROGRAM_FORMAT = """    public override string ProgramFormat => FunctionBodyProgramFormat;"""
PROGRAM_FORMAT_NOOP = """    public override string ProgramFormat => ReplProgramFormat;"""

# E：per-call provider 公布错误默认沙箱模式。
SANDBOX_MODE = """    public override SandboxMode? SandboxMode => _options.DefaultSandboxMode;"""
SANDBOX_MODE_NOOP = """    public override SandboxMode? SandboxMode => Dsh.Session.SandboxMode.ReadOnly;"""

MUTATIONS = [
    ("M1166-A", EXECUTION, ABORT_KIND, ABORT_KIND_NOOP, {NAMES[2949]}),
    ("M1166-B", EXECUTION, ABORT_REASON, ABORT_REASON_NOOP, {NAMES[2949]}),
    ("M1166-C", EXECUTION, ABORT_REGISTER, ABORT_REGISTER_NOOP, {NAMES[2949]}),
    ("M1166-D", RUNTIME, PROGRAM_FORMAT, PROGRAM_FORMAT_NOOP, {NAMES[2950]}),
    ("M1166-E", RUNTIME, SANDBOX_MODE, SANDBOX_MODE_NOOP, {NAMES[2950]}),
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
    path = LOGDIR / f"mut1166_{target}_stdout.log"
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
                (LOGDIR / f"mut1166_{label}.log").write_text(output, encoding="utf-8")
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
