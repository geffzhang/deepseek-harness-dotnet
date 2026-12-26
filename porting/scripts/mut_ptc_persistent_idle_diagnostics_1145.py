r"""§1145 变异：C313 持久内核空闲失败告警与 stop() 输出排空诊断。

判据：Dsh.Tools.Tests 本刀新增 7 条（PtcPersistentKernelControlTests T2870–T2872、
PtcPersistentKernelHostTests T2873–T2876）。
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


CONTROL = "PtcPersistentKernelControlTests"
HOST = "PtcPersistentKernelHostTests"
T2870 = f"{CONTROL}.T2870IdleFailureWarnsBoundedStderrTailAndStopFailure"
T2871 = f"{CONTROL}.T2871IdleProtocolFailureWarnsRawMessageAndClosesOnce"
T2873 = f"{HOST}.T2873IdleCrashWarnsBoundedStderrTailAndReleasesOwner"
T2874 = f"{HOST}.T2874ReleaseWarnsWhenOutputPipeDidNotDrainAndIsIdempotent"
T2876 = f"{HOST}.T2876RetriesProcessObservationBeforeReleasingOwnerAfterCleanupFailure"

PROD_CONTROL = REPO / "src/Dsh.Tools/PtcPersistentKernelControl.cs"
PROD_HOST = REPO / "src/Dsh.Tools/PtcPersistentKernelHost.cs"

# A：空闲失败不再告警原始诊断（上游 fail() 的 ctx.logger.warn(message)）。
WARN_IDLE = """            if (!_closed) _options.Warn?.Invoke(rawMessage ?? failure.Message);"""
WARN_IDLE_NOOP = """            _ = _closed;"""

# B：真进程宿主不把 Warn 接缝接到控制状态机。
WARN_WIRE = """            _host.Delay,
            Warn: _host.Warn));"""
WARN_WIRE_NOOP = """            _host.Delay));"""

# C：stop() 输出未排空时不再告警（上游 stop() 的 drained warning）。
WARN_DRAIN = """        if (!drained)
        {
            _host.Warn?.Invoke("persistent Node process exited but its output did not drain cleanly");
        }"""
WARN_DRAIN_NOOP = """            _ = drained;"""

# D：停机失败时不清停机槽，禁止重试进程观察。
RETRY_SLOT = """                        if (ReferenceEquals(_stopTask, slot.Task)) _stopTask = null;"""
RETRY_SLOT_NOOP = """                        _ = slot;"""

# E：空闲停机失败不再告警（上游 fail() 的 stop().catch(warn)）。
WARN_STOP = """                        _options.Warn?.Invoke(PtcHostExecution.MessageOf(task.Exception!.GetBaseException()));"""
WARN_STOP_NOOP = """                        _ = task;"""

# F：空闲退出告警改用带清理声明的结果文案，而非原始诊断。
RAW_EXIT = """        Fail(new PtcRunFailure(PtcFailureKind.WorkerExit,
            $"{message}; retained variables were cleared"), message);"""
RAW_EXIT_NOOP = """        Fail(new PtcRunFailure(PtcFailureKind.WorkerExit,
            $"{message}; retained variables were cleared"));"""

# 账本记载的历史偶发抖动（非本脚本同因项）：按用户要求补登进 expected，
# 并作为可缺席项不参与“必中”判定，避免无抖动轮因 missed 误判。
FLAKY = {
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
}

MUTATIONS = [
    ("M1145-A", PROD_CONTROL, WARN_IDLE, WARN_IDLE_NOOP, {T2870, T2871, T2873}),
    ("M1145-B", PROD_HOST, WARN_WIRE, WARN_WIRE_NOOP, {T2873}),
    ("M1145-C", PROD_HOST, WARN_DRAIN, WARN_DRAIN_NOOP, {T2874}),
    ("M1145-D", PROD_HOST, RETRY_SLOT, RETRY_SLOT_NOOP, {T2876}),
    ("M1145-E", PROD_CONTROL, WARN_STOP, WARN_STOP_NOOP, {T2870}),
    ("M1145-F", PROD_CONTROL, RAW_EXIT, RAW_EXIT_NOOP, {T2870, T2873} | FLAKY),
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
                (LOGDIR / f"mut1145_{label}.log").write_text(output, encoding="utf-8")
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
