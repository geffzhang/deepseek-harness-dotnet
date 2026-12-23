r"""§1129 变异：C313 PTC 宿主侧一次完整执行编排 PtcHostExecution。

判据：Dsh.Tools.Tests 本刀新增的 11 条（PtcHostExecutionTests）。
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


SUITE = "PtcHostExecutionTests"
T2678 = f"{SUITE}.T2678SendsBootAfterReadyAndReturnsDecodedCompletionWithLogs"
T2679 = f"{SUITE}.T2679RoutesBindingCallThroughDeclaredFunctionAndReply"
T2680 = f"{SUITE}.T2680PropagatesProgramReportedInvalidOutputAndStillTerminatesProcess"
T2681 = f"{SUITE}.T2681TurnsOuterOutputOverflowIntoBoundedOutputLimit"
T2682 = f"{SUITE}.T2682EndsAtDeadlineWithTimeoutAndTerminatesProcess"
T2683 = f"{SUITE}.T2683MapsCallerAbortToAbortFailureWithReason"
T2684 = f"{SUITE}.T2684TurnsProtocolFailureIntoProtocolOutcomeAndStopsProcess"
T2685 = f"{SUITE}.T2685TurnsEarlyProcessExitIntoWorkerExitWithStderr"
T2686 = f"{SUITE}.T2686AllowsQueuedControlFramesBeforeClassifyingExit"
T2687 = f"{SUITE}.T2687AddsWorkerExitWhenOutputDoesNotDrainCleanly"
T2688 = f"{SUITE}.T2688MarksSandboxDeniedWhenFailureMatchesSignature"

PROD = REPO / "src/Dsh.Tools/PtcHostExecution.cs"

# A：接收控制帧时跳过扁平前序 wire 解码。
RECEIVE_DECODE = """(raw, bytes) => controllerForChannel.HandleFrame(DecodeWireFrame(raw), bytes)"""
RECEIVE_RAW = """(raw, bytes) => controllerForChannel.HandleFrame(raw, bytes)"""

# B：控制帧状态机内部定稿不通知宿主编排器停机。
ON_SETTLED = """() => Finish(control?.Result?.Failure)),"""
ON_SETTLED_NOOP = """() => { }),"""

# C：输出未干净排空时不补 worker-exit。
DRAIN_GUARD = """                if (!drained && failure is null)
                {
                    failure = new PtcRunFailure(PtcFailureKind.WorkerExit,
                        "Node process output did not close cleanly");
                }"""
DRAIN_NOOP = """                if (!drained && failure is null)
                {
                }"""

# D：超时不置 timedOut，超时与取消折叠成同一个 abort 分类。
TIMEOUT_FLAG = """                timedOut = true;
                controller.Abort("execution deadline reached");"""
TIMEOUT_NEVER = """                timedOut = false;
                controller.Abort("execution deadline reached");"""

# E：绑定回复的完成值不按 wire 编码。
REPLY_ENCODE = """            ["value"] = new PtcJsonArray(PtcJsonWireCodec.Encode(value).ToArray()),"""
REPLY_RAW = """            ["value"] = value,"""

MUTATIONS = [
    ("M1129-A", PROD, RECEIVE_DECODE, RECEIVE_RAW, {T2678, T2679, T2686}),
    ("M1129-B", PROD, ON_SETTLED, ON_SETTLED_NOOP,
     {T2678, T2679, T2680, T2681, T2684, T2686, T2687, T2688}),
    ("M1129-C", PROD, DRAIN_GUARD, DRAIN_NOOP, {T2687}),
    ("M1129-D", PROD, TIMEOUT_FLAG, TIMEOUT_NEVER, {T2682}),
    ("M1129-E", PROD, REPLY_ENCODE, REPLY_RAW, {T2679}),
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
                (LOGDIR / f"mut1129_{label}.log").write_text(output, encoding="utf-8")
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
        good = verdict == "RED" and expected == actual
        ok &= good
        print(
            f"{label}: {verdict} missed={sorted(expected-actual)} "
            f"extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}"
        )
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
