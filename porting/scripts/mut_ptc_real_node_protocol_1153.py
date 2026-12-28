r"""§1153 变异：C313 真 Node 通道协议失败与部署边界必要子集。

判据：Dsh.Tools.Tests 本刀新增 4 个 test case（PtcRealNodeProtocolTests
T2899、T2900 两例 Theory、T2901）。按用户口径只实跑本脚本必要子集，其余既有脚本未跑单列。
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


SUITE = "PtcRealNodeProtocolTests"
NAMES = {
    2899: f"{SUITE}.T2899RealNodeRejectsCorruptFramedTrafficBeforeEvaluator",
    2900: f"{SUITE}.T2900UnsolicitedIdleTrafficFailsProtocolAndAwaitsRetainedExit",
    2901: f"{SUITE}.T2901RejectsInvalidResolvedInputsAndDeploymentBounds",
}

PROD_CONTROL = REPO / "src/Dsh.Tools/PtcPersistentKernelControl.cs"
PROD_HOST = REPO / "src/Dsh.Tools/PtcPersistentKernelHost.cs"
PROD_RUNTIME = REPO / "src/Dsh.Tools/PtcPersistentRuntime.cs"
PROD_LAUNCH = REPO / "src/Dsh.Tools/PtcLaunch.cs"

# A：空闲期非请自来的控制帧被静默丢弃，不触发协议失败与停机。
IDLE_FRAME = """            ProtocolFailure("frame arrived without an active PTC evaluation");
            return;"""
IDLE_FRAME_NOOP = """            return;"""

# B：宿主 JsonChannel 协议失败不再经 ChannelFailure 定稿。
HOST_PROTOCOL = """                        control.ChannelFailure(error, kind);
                        return;"""
HOST_PROTOCOL_NOOP = """                        // protocol failure no longer settles the active evaluation"""

# C：控制机把协议通道失败误归为 worker-exit（不归 protocol）。
CONTROL_PROTOCOL = """            ProtocolFailure("invalid persistent PTC frame");"""
CONTROL_PROTOCOL_NOOP = """            Fail(new PtcRunFailure(PtcFailureKind.WorkerExit,
                "invalid persistent PTC frame; retained variables were cleared"));"""

# D：持久运行时放弃对已解析 timeout 的有限性与上限检查。
RUNTIME_TIMEOUT = """            (!double.IsFinite(timeout) || timeout <= 0 || timeout > _config.MaxTimeoutMs))"""
RUNTIME_TIMEOUT_NOOP = """            (timeout <= 0))"""

# E：部署配置放弃 maxOutputBytes 至少 4 字节的边界。
LAUNCH_BOUND = """        if (!IsSafeInteger(config.MaxOutputBytes) || config.MaxOutputBytes < 4)"""
LAUNCH_BOUND_NOOP = """        if (!IsSafeInteger(config.MaxOutputBytes) || config.MaxOutputBytes < 0)"""

# 按用户要求补登的历史偶发全名（非本变异同因项）：并入 expected 后作为可缺席项，
# 不参与“必中”判定，避免无抖动轮因 missed 误判、有抖动轮因 extra 误判。
FLAKY_C = {
    "DetachedRunsTests.DrainWaitsForARunTrackedWhileAPriorWaveWasSettling",
}
FLAKY = FLAKY_C

MUTATIONS = [
    ("M1153-A", PROD_CONTROL, IDLE_FRAME, IDLE_FRAME_NOOP,
     {NAMES[2900], "PtcPersistentKernelControlTests.T2825RejectsNonReadyFirstFrameAndIdleFrames",
      "PtcPersistentKernelControlTests.T2871IdleProtocolFailureWarnsRawMessageAndClosesOnce"}),
    ("M1153-B", PROD_HOST, HOST_PROTOCOL, HOST_PROTOCOL_NOOP, {NAMES[2899]}),
    ("M1153-C", PROD_CONTROL, CONTROL_PROTOCOL, CONTROL_PROTOCOL_NOOP,
     {NAMES[2899], "PtcPersistentKernelControlTests.T2833ExitAndChannelFailureSettleActiveAndPreserveCleanupFailure"} | FLAKY_C),
    ("M1153-D", PROD_RUNTIME, RUNTIME_TIMEOUT, RUNTIME_TIMEOUT_NOOP,
     {NAMES[2901], "PtcPersistentRuntimeTests.T2823RunRequiresResolvedInputsAndRejectsInvalidTimeout"}),
    ("M1153-E", PROD_LAUNCH, LAUNCH_BOUND, LAUNCH_BOUND_NOOP,
     {NAMES[2901], "PtcLaunchTests.T2651RejectsTimerOverflowAndNonIntegerBudgetFields"}),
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
            encoding="utf-8", errors="replace", timeout=240,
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
                (LOGDIR / f"mut1153_{label}.log").write_text(output, encoding="utf-8")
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
