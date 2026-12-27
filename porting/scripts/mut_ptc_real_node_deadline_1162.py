r"""§1162 变异：C313 真 Node 单次进程死线默认值、显式超时封顶、死线到点、超时日志保留与绑定等待不暂停死线必要子集。

判据：Dsh.Tools.Tests 本刀新增 5 个方法 / 6 个 test case（PtcRealNodeProgramTests
T2933–T2937），并含一处生产语义修复（宿主超时／取消定稿时按已接纳日志结算）。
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
    2933: f"{SUITE}.T2933RealNodeProgramUsesDefaultDeadlineAndCapsExplicitRequests",
    2934: f"{SUITE}.T2934RealNodeProgramAdvertisesCappedDefaultWhenDeploymentMaximumIsLower",
    2935: f"{SUITE}.T2935RealNodeProgramEndsUnfinishedProgramAtElapsedDeadline",
    2936: f"{SUITE}.T2936RealNodeProgramRetainsConsoleOutputBeforeNonYieldingProgram",
    2937: f"{SUITE}.T2937RealNodeProgramDoesNotPauseDeadlineWhileBindingIsPending",
    2938: "PtcNativeOutputTests.T2938HostFailureBoundsConsolePrefixWithFailureMessage",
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
}
# 同因 collateral（按实测定稿）
COLLATERAL: dict[str, set[str]] = {
    "M1162-A": {"NodePtcRuntimeTests.T2689AdvertisesProviderMetadataAndCappedTimeout"},
    "M1162-B": {"NodePtcRuntimeTests.T2690ResolvesOmittedCwdFromWorkspaceAndClampsExplicitTimeout"},
    "M1162-C": {"NodePtcRuntimeTests.T2690ResolvesOmittedCwdFromWorkspaceAndClampsExplicitTimeout"},
    "M1162-D": {"PtcHostExecutionTests.T2682EndsAtDeadlineWithTimeoutAndTerminatesProcess"},
}

RUNTIME = REPO / "src/Dsh.Tools/NodePtcRuntime.cs"
EXECUTION = REPO / "src/Dsh.Tools/PtcHostExecution.cs"
CONTROL = REPO / "src/Dsh.Tools/PtcHostControl.cs"

# A：公布的默认超时不再受部署最大值封顶。
TIMEOUT_ACCESSOR = """    public override PtcRuntimeTimeout Timeout =>
        new(Math.Min(_config.TimeoutMs, _config.MaxTimeoutMs), _config.MaxTimeoutMs);"""
TIMEOUT_ACCESSOR_NOOP = """    public override PtcRuntimeTimeout Timeout =>
        new(_config.TimeoutMs, _config.MaxTimeoutMs);"""

# B：显式请求的 NaN／Infinity 死线不再被拒。
TIMEOUT_GUARD = """            if (!double.IsFinite(requested) || requested <= 0)"""
TIMEOUT_GUARD_NOOP = """            if (requested <= 0)"""

# C：显式请求超时不再按部署最大值封顶。
TIMEOUT_CAP = """            timeout = Math.Min(requested, _config.MaxTimeoutMs);"""
TIMEOUT_CAP_NOOP = """            timeout = requested;"""

# D：死线到点被误报成调用方取消（abort），而不是 timeout。
ABORT_KIND = """            Finish(timedOut
                ? new PtcRunFailure(PtcFailureKind.Timeout,
                    $"execution deadline reached ({options.TimeoutMs}ms)")
                : new PtcRunFailure(PtcFailureKind.Abort, MessageOf(signal.Reason)));"""
ABORT_KIND_NOOP = """            Finish(new PtcRunFailure(PtcFailureKind.Abort, timedOut ? "execution deadline reached" : MessageOf(signal.Reason)));"""

# E：宿主超时／取消定稿时不记录宿主失败，控制机未结算则无 Result，已接纳日志被丢。
HOST_FAILURE_RECORD = """                _terminalFailure = hostFailure;
                _terminalValue = null;"""
HOST_FAILURE_RECORD_NOOP = """                _terminalValue = null;"""

MUTATIONS = [
    ("M1162-A", RUNTIME, TIMEOUT_ACCESSOR, TIMEOUT_ACCESSOR_NOOP, {NAMES[2934]}),
    ("M1162-B", RUNTIME, TIMEOUT_GUARD, TIMEOUT_GUARD_NOOP, {NAMES[2933]}),
    ("M1162-C", RUNTIME, TIMEOUT_CAP, TIMEOUT_CAP_NOOP, {NAMES[2933]}),
    ("M1162-D", EXECUTION, ABORT_KIND, ABORT_KIND_NOOP, {NAMES[2935], NAMES[2936], NAMES[2937]}),
    ("M1162-E", CONTROL, HOST_FAILURE_RECORD, HOST_FAILURE_RECORD_NOOP, {NAMES[2938]}),
]

# Theory 判据的括号参数可能含嵌套括号（如 (program: "await new Promise(() => {})")），
# 故用贪婪 .* 匹配到 " [FAIL]" 前的最后一个右括号。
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


def kill_orphan_test_nodes() -> None:
    """终止测试进程被超时强杀后遗留的 persistent-process.js 子进程，避免管道 EOF 阻塞。"""
    script = (
        "Get-CimInstance Win32_Process -Filter \"Name='node.exe'\" | "
        "Where-Object { $_.CommandLine -like '*persistent-process.js*' -and "
        "$_.CommandLine -like '*Dsh.Tools.Tests*' } | "
        "ForEach-Object { Stop-Process -Id $_.ProcessId -Force -Confirm:$false }"
    )
    try:
        subprocess.run(["powershell", "-NoProfile", "-Command", script],
                       capture_output=True, text=True, timeout=30)
    except Exception:
        pass


def run(target: str) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(exe_of(target))], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired as error:
        kill_orphan_test_nodes()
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
                (LOGDIR / f"mut1162_{label}.log").write_text(output, encoding="utf-8")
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
