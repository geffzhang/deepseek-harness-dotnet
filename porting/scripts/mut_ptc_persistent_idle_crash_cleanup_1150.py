r"""§1150 变异：C313 空闲崩溃清理在归属者释放／卸载期间的跟踪。

判据：Dsh.Tools.Tests 本刀新增 2 个 test case（PtcPersistentKernelHostTests
T2887 两例 Theory：owner release / provider unload）。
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


HOST_TEST = "PtcPersistentKernelHostTests"
T2887 = f"{HOST_TEST}.T2887KeepsIdleCrashCleanupTrackedThrough"
ALL = {T2887}

PROD_HOST = REPO / "src/Dsh.Tools/PtcPersistentKernelHost.cs"
PROD_RUNTIME = REPO / "src/Dsh.Tools/PtcPersistentRuntime.cs"

# A：assertIdle 不再拒绝清理未收口的运行。
ASSERT_CLEANUP = """        if (_cleanupPending)
        {
            throw new InvalidOperationException(
                "persistent PTC environment cleanup is incomplete; release the owner before running another program");
        }"""
ASSERT_CLEANUP_NOOP = """        if (_cleanupPending && _started && !_started)
        {
            throw new InvalidOperationException(
                "persistent PTC environment cleanup is incomplete; release the owner before running another program");
        }"""

# B：停机槽启动时不标记清理未收口。
PENDING_ON = """            _cleanupPending = true;"""
PENDING_ON_NOOP = """            _cleanupPending = false;"""

# C：停机槽在清理未收口时不再缓存，重复释放会二次停机。
CACHE_STOP = """            if (_stopTask is { } cached) return cached;"""
CACHE_STOP_NOOP = """            if (_stopTask is { } cached && cached.IsCompleted) return cached;"""

# D：release 不再等待内核停机即摘除归属者。
RELEASE_AWAIT = """        if (entry is null) return;
        await entry.Kernel.DisposeAsync().ConfigureAwait(false);"""
RELEASE_AWAIT_NOOP = """        if (entry is null) return;
        await Task.CompletedTask.ConfigureAwait(false);"""

# E：卸载不再等待内核停机即完成。
DISPOSE_AWAIT = """            try
            {
                await entry.Kernel.DisposeAsync().ConfigureAwait(false);
            }"""
DISPOSE_AWAIT_NOOP = """            try
            {
                await Task.CompletedTask.ConfigureAwait(false);
            }"""

# A/B 的同因 collateral：T2876 同样以 "cleanup is incomplete" 判据验证清理门。
AB_COLLATERAL = ALL | {
    "PtcPersistentKernelHostTests.T2876RetriesProcessObservationBeforeReleasingOwnerAfterCleanupFailure",
}
# D/E 的同因 collateral：release/DisposeAsync 不再等待内核停机，直接波及所有依赖
# 释放收口语义的既有判据，按实测定稿（T2797/T2791 真子进程抖动按用户要求补登进 expected，见 FLAKY_D/FLAKY_E）。
D_COLLATERAL = ALL | {
    "PtcPersistentKernelHostTests.T2874ReleaseWarnsWhenOutputPipeDidNotDrainAndIsIdempotent",
    "PtcPersistentKernelHostTests.T2876RetriesProcessObservationBeforeReleasingOwnerAfterCleanupFailure",
    "PtcPersistentRuntimeTests.T2815IsolatesOwnersAndDropsOwnerlessKernels",
    "PtcPersistentRuntimeTests.T2816ReleaseDisposesOwnerAndNextRunCreatesFreshKernel",
    "PtcPersistentRuntimeTests.T2820ReplacesClosedKernelOnNextRun",
    "PtcPersistentRuntimeTests.T2877ParseOutputOverflowReservesOwnerUntilReleaseCompletes",
    "PtcPersistentRuntimeTests.T2878ParseOutputOverflowReportsCleanupFailureWhenReleaseThrows",
    # §1152 后新增真 Node 归属者释放判据，同样覆盖 release 等待停机语义。
    "PtcRealNodePersistentTests.T2895ReleasingRealNodeOwnerTerminatesProcessAndDiscardsState",
}
E_COLLATERAL = ALL | {
    "PtcPersistentKernelHostTests.T2845DisposalAbortsInFlightRunAndUnregistersPolicy",
    "PtcPersistentRuntimeTests.T2821DisposalDisposesAllKernelsAndClosesService",
    # §1154 后新增卸载顺序判据，同样覆盖 Disposal 等待各内核停机语义。
    "PtcPersistentDisposeOrderTests.T2902WaitsForAnotherEnvironmentToStopBeforeReportingFailedCleanup",
}

# 账本记载的历史偶发抖动（非本脚本同因项）：按用户要求补登进 expected，
# 并作为可缺席项不参与“必中”判定，避免无抖动轮因 missed 误判。
FLAKY_D = {
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
}
FLAKY_E = {
    "PtcOsProcessTests.T2791RetainsRealChildLogsAndNativeStderrTailOnFailure",
}
FLAKY = FLAKY_D | FLAKY_E

MUTATIONS = [
    ("M1150-A", PROD_HOST, ASSERT_CLEANUP, ASSERT_CLEANUP_NOOP, AB_COLLATERAL),
    ("M1150-B", PROD_HOST, PENDING_ON, PENDING_ON_NOOP, AB_COLLATERAL),
    ("M1150-C", PROD_HOST, CACHE_STOP, CACHE_STOP_NOOP, ALL),
    ("M1150-D", PROD_RUNTIME, RELEASE_AWAIT, RELEASE_AWAIT_NOOP, D_COLLATERAL | FLAKY_D),
    ("M1150-E", PROD_RUNTIME, DISPOSE_AWAIT, DISPOSE_AWAIT_NOOP, E_COLLATERAL | FLAKY_E),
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
            encoding="utf-8", errors="replace", timeout=180,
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
    # 原子替换：磁盘瞬时写满时不会把源文件截断成 0 字节。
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
                (LOGDIR / f"mut1150_{label}.log").write_text(output, encoding="utf-8")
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
