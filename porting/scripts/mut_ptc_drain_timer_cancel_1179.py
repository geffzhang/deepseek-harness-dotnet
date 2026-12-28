r"""§1179 变异：C313 输出流排空 grace 计时器结算取消必要子集。

判据：Dsh.Tools.Tests 本刀新增 7 个 test case（T2985 四行 Theory、T2986、T2987、T2988）。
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

SRC = REPO / "src/Dsh.Tools/PtcProcessTermination.cs"

P2985 = "PtcProcessTerminationTests.T2985CancelsGraceTimerOnDrainSettlement"
P2986 = "PtcProcessTerminationTests.T2986GivesEachOutputStreamAnIndependentCancelableGraceTimer"
P2987 = "PtcProcessTerminationTests.T2987DoesNotCreateGraceTimerForAbsentEndedOrDestroyedStreams"
P2988 = "PtcProcessTerminationTests.T2988IgnoresLateTimerCompletionAfterDrainSettled"

# A：排空结算时不取消 grace 计时器（上游 output-stream.ts:24 clearTimeout）。
CANCEL = """            // 上游 output-stream.ts:24 的 clearTimeout(timer)：结算即取消 grace 计时器，不遗留计时任务。
            cts.Cancel();"""
CANCEL_NOOP = """            // 上游 output-stream.ts:24 的 clearTimeout(timer)：结算即取消 grace 计时器，不遗留计时任务。
            _ = cts;"""

# B：忽略 cancelableDelay 接缝，退回无令牌计时器。
CLOCK = """        var clock = cancelableDelay is not null
            ? (span => cancelableDelay(span, cts.Token))
            : delay ?? (span => Task.Delay(span, cts.Token));"""
CLOCK_NOOP = """        var clock = delay ?? (span => Task.Delay(span, cts.Token));"""

# C：TerminateProcessAsync 不透传 cancelableDelay 给两条流。
PASS = """                DrainOutputAsync(handle.Stdout, grace, delay, cancelableDelay),
                DrainOutputAsync(handle.Stderr, grace, delay, cancelableDelay)).ConfigureAwait(false);"""
PASS_NOOP = """                DrainOutputAsync(handle.Stdout, grace, delay),
                DrainOutputAsync(handle.Stderr, grace, delay)).ConfigureAwait(false);"""

# D：grace 到点不结算排空（计时任务完成被忽略）。
TICK = """                if (!settled.Task.IsCompleted) Finish(false);"""
TICK_NOOP = """                if (!settled.Task.IsCompleted && grace > TimeSpan.FromDays(1)) Finish(false);"""

# E：排空结算不摘除流事件监听。
UNSUB = """            stream.End -= onEnd;
            stream.Close -= onClose;
            stream.Error -= onError;"""
UNSUB_NOOP = """            _ = onEnd;
            _ = onClose;
            _ = onError;"""

MUTATIONS = [
    ("M1179-A", SRC, CANCEL, CANCEL_NOOP, {P2985, P2986, P2988}),
    ("M1179-B", SRC, CLOCK, CLOCK_NOOP, {P2985, P2986, P2988}),
    ("M1179-C", SRC, PASS, PASS_NOOP, {P2986}),
    ("M1179-D", SRC, TICK, TICK_NOOP, {P2985}),
    ("M1179-E", SRC, UNSUB, UNSUB_NOOP, {P2985, P2986}),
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
    # D 让 grace 到点不结算，依赖宽限到期的既有判据同因连带。
    "M1179-D": {
        "PtcHostExecutionTests.T2687AddsWorkerExitWhenOutputDoesNotDrainCleanly",
        "PtcProcessTerminationTests.T2666BoundsOutputDescriptorRetainedAfterProcessExit",
    },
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
                (LOGDIR / f"mut1179_{label}.log").write_text(output, encoding="utf-8")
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
