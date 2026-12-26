r"""§1127 变异：C313 PTC 受管进程终止与有界输出排空 PtcProcessTermination。

判据：Dsh.Tools.Tests 本刀新增的 8 条（PtcProcessTerminationTests）。
按用户口径只实跑本脚本必要子集，其余既有 PTC/Tools 脚本未跑单列。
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


SUITE = "PtcProcessTerminationTests"
T2665 = f"{SUITE}.T2665DrainsQueuedOutputAndAcceptsAlreadyEndedOrAbsentStream"
T2666 = f"{SUITE}.T2666BoundsOutputDescriptorRetainedAfterProcessExit"
T2667 = f"{SUITE}.T2667ReportsIncompleteOutputOnCloseOrError"
T2668 = f"{SUITE}.T2668FirstSettlementWinsOverLateAndRepeatedEvents"
T2669 = f"{SUITE}.T2669TerminatesResumesAwaitsExitAndDestroysBothStreams"
T2670 = f"{SUITE}.T2670PropagatesManagedCleanupFailureButStillDestroysStreams"
T2671 = f"{SUITE}.T2671ReportsIncompleteDrainWhenEitherStreamIsBroken"
T2672 = f"{SUITE}.T2672HandlesAbsentOutputStreams"

PROD = REPO / "src/Dsh.Tools/PtcProcessTermination.cs"

# A：已销毁流不再立即判 false。
DESTROYED_CHECK = """        if (stream.Destroyed) return Task.FromResult(false);
"""
DESTROYED_NO_CHECK = ""

# B：close 被当成干净结束。
CLOSE_INCOMPLETE = """        onClose = () => Finish(false);"""
CLOSE_COMPLETE = """        onClose = () => Finish(true);"""

# C：不再恢复两条输出流。
RESUME_STREAMS = """            handle.Stdout?.Resume();
            handle.Stderr?.Resume();
"""
RESUME_NOOP = ""

# D：done 通知失败不再吞掉。
DONE_SWALLOW = """                SwallowAsync(handle.Done),"""
DONE_RAW = """                handle.Done,"""

# E：finally 不再销毁输出流。
DESTROY_FINALLY = """        finally
        {
            handle.Stdout?.Destroy();
            handle.Stderr?.Destroy();
        }"""
DESTROY_NOOP = """        finally
        {
        }"""

# 账本记载的历史偶发抖动（非本脚本同因项）：按用户要求补登进 expected，
# 并作为可缺席项不参与“必中”判定，避免无抖动轮因 missed 误判。
FLAKY = {
    "BrowserTerminalTests.KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess",
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
}

MUTATIONS = [
    ("M1127-A", PROD, DESTROYED_CHECK, DESTROYED_NO_CHECK, {T2666}),
    ("M1127-B", PROD, CLOSE_INCOMPLETE, CLOSE_COMPLETE, {T2667, T2671}),
    ("M1127-C", PROD, RESUME_STREAMS, RESUME_NOOP, {T2669}),
    # D 的同因 collateral（§1137/§1151 后新增）：done 错误不再吞掉会波及宿主失败归因与
    # Dispose 期流错误判据；T2840 为单跑中复现的既有 idle-bytes 偶发，一并登记进 FLAKY。
    ("M1127-D", PROD, DONE_SWALLOW, DONE_RAW,
     {T2669,
      "PtcHostFailureTests.T2782ReportsStartupTransportLossWhenDirectOutcomeRejects",
      "PtcPersistentKernelHostTests.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState"} | FLAKY),
    ("M1127-E", PROD, DESTROY_FINALLY, DESTROY_NOOP, {T2669, T2670, T2671}),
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
                (LOGDIR / f"mut1127_{label}.log").write_text(output, encoding="utf-8")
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
