r"""§1178 变异：C313 求值结算时取消 wall timer 必要子集。

判据：Dsh.Tools.Tests 本刀新增 12 个 test case（T2980 五行 Theory、T2981、
T2982 四行 Theory、T2983、T2984）。按用户口径只实跑本脚本必要子集。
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

HOST = REPO / "src/Dsh.Tools/PtcHostExecution.cs"
CONTROL = REPO / "src/Dsh.Tools/PtcPersistentKernelControl.cs"

P2980 = "PtcHostExecutionTests.T2980CancelsDeadlineTimerOnSettlement"
P2981 = "PtcHostExecutionTests.T2981ReportsTimeoutWhenDeadlineExpiresBeforeSettlement"
P2982 = "PtcPersistentKernelControlTests.T2982CancelsEvaluationDeadlineTimerOnSettlement"
P2983 = "PtcPersistentKernelControlTests.T2983GivesEachEvaluationAnIndependentDeadlineTimer"
P2984 = "PtcPersistentKernelControlTests.T2984IgnoresAlreadyCancelledDeadlineTimerWhileEvaluationIsActive"

# FAIL_RE 只捕获方法全名（Theory 参数在括号中不带入捕获组），按方法全名期望。
T2980_ALL = {P2980}
T2982_ALL = {P2982}

# A：per-call Finish 不取消 wall timer（上游 src/index.ts:165 clearTimeout）。
HOST_CANCEL = """            // 上游 index.ts:165 的 clearTimeout(wallTimer)：结算即取消死线计时器，不再挂起计时任务。
            deadlineCts.Cancel();"""
HOST_CANCEL_NOOP = """            // 上游 index.ts:165 的 clearTimeout(wallTimer)：结算即取消死线计时器，不再挂起计时任务。
            _ = deadlineCts;"""

# B：per-call 忽略 deadlineDelay 接缝（退回无令牌的 clock）。
HOST_TIMER = """            var wallTimer = deadlineDelay is not null
                ? deadlineDelay(span, deadlineCts.Token)
                : delay is null
                    ? Task.Delay(span, deadlineCts.Token)
                    : clock(span);"""
HOST_TIMER_NOOP = """            var wallTimer = clock(span);"""

# C：持久内核 Finish 不取消本次求值的 wall timer（上游 src/persistent.ts:130 clearTimeout）。
CONTROL_CANCEL = """        // 上游 persistent.ts:130 的 clearTimeout(timer)：结算即取消本次求值的死线计时器。
        evaluation.DeadlineCts.Cancel();"""
CONTROL_CANCEL_NOOP = """        // 上游 persistent.ts:130 的 clearTimeout(timer)：结算即取消本次求值的死线计时器。
        _ = evaluation.DeadlineCts;"""

# D：持久内核忽略 DeadlineDelay 接缝（退回无令牌计时器）。
CONTROL_TIMER = """            var timer = _options.DeadlineDelay is not null
                ? _options.DeadlineDelay(span, evaluation.DeadlineCts.Token)
                : _options.Delay is not null
                    ? _options.Delay(span)
                    : Task.Delay(span, evaluation.DeadlineCts.Token);"""
CONTROL_TIMER_NOOP = """            var timer = (_options.Delay ?? (s => Task.Delay(s)))(span);"""

# E：持久内核 timer 续体不忽略已取消计时器。
CONTROL_CANCEL_GUARD = """                    if (task.IsCanceled || !ReferenceEquals(_active, evaluation)) return;"""
CONTROL_CANCEL_GUARD_NOOP = """                    if (!ReferenceEquals(_active, evaluation)) return;"""

MUTATIONS = [
    ("M1178-A", HOST, HOST_CANCEL, HOST_CANCEL_NOOP, T2980_ALL),
    ("M1178-B", HOST, HOST_TIMER, HOST_TIMER_NOOP, T2980_ALL | {P2981}),
    ("M1178-C", CONTROL, CONTROL_CANCEL, CONTROL_CANCEL_NOOP, T2982_ALL | {P2983}),
    ("M1178-D", CONTROL, CONTROL_TIMER, CONTROL_TIMER_NOOP, T2982_ALL | {P2983}),
    ("M1178-E", CONTROL, CONTROL_CANCEL_GUARD, CONTROL_CANCEL_GUARD_NOOP, {P2984}),
]

FLAKY = {
    "DetachedRunsTests.DrainWaitsForARunTrackedWhileAPriorWaveWasSettling",
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcOsProcessTests.T2799ClassifiesBadUtf8FromRealChildAsProtocolFailure",
    "PtcOsProcessTests.T2791RetainsRealChildLogsAndNativeStderrTailOnFailure",
    "PtcHostExecutionTests.T2939TerminatesProcessTreeBeforePublishingProgramResult",
    "PtcPersistentKernelHostTests.T2886DoesNotDispatchToExitedIdleProcessDuringHandling",
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
    "PtcPersistentKernelHostTests.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
    "BrowserTerminalTests.KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess",
    "BrowserTerminalTests.SharesConcurrentCloseAttemptsAndPermitsRetryAfterTerminationFails",
    "JsonChannelTests.T2615ConsecutiveFramesKeepOrderAndDrainAwaitsReceipts",
    "AcpBridgeHostTests.T414DisposalCancelsOwnPromptBeforeAwaitingDescendantDrain",
}

COLLATERAL: dict[str, set[str]] = {
    # A 关闭 Finish 取消后，超时结算路径同样不取消 wall timer，T2981 同因连带。
    "M1178-A": {P2981},
}

FAIL_RE = re.compile(r"^\s+(Dsh\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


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


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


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
                (LOGDIR / f"mut1178_{label}.log").write_text(output, encoding="utf-8")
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
