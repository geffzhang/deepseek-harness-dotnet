r"""§1148 变异：C313 持久内核宿主输出/写预算超限与首结果保持。

判据：Dsh.Tools.Tests 本刀新增 4 个 test case（PtcPersistentKernelControlTests
T2883、T2884 两例 Theory，PtcPersistentKernelHostTests T2885）。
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
T2873 = f"{HOST}.T2873IdleCrashWarnsBoundedStderrTailAndReleasesOwner"
T2883 = f"{CONTROL}.T2883FinalDiagnosticOverflowClearsRetainedOwnerAndReportsLimit"
T2884 = f"{CONTROL}.T2884KeepsFirstOutcomeWhenRawOutputOverflowsBesideTerminalFrame"
T2885 = f"{HOST}.T2885TerminatesWhenBindingResultExceedsControlWriteBudget"

PROD_CONTROL = REPO / "src/Dsh.Tools/PtcPersistentKernelControl.cs"
PROD_HOST = REPO / "src/Dsh.Tools/PtcPersistentKernelHost.cs"

# A：最终诊断超预算不经 OutputLedger 折成 output-limit。
LEDGER_FAIL = """                ? evaluation.Ledger.Failure(evaluation.Logs, failure)"""
LEDGER_FAIL_NOOP = """                ? new PtcRunResult(evaluation.Logs, Error: failure)"""

# B：output-limit 结论不再触发停机清理保留环境。
SHOULD_STOP = """        var shouldStop = discard || outcome.Error?.Kind == PtcFailureKind.OutputLimit ||
            evaluation.Spec.Request.StateOwner is null;"""
SHOULD_STOP_NOOP = """        var shouldStop = discard || evaluation.Spec.Request.StateOwner is null;"""

# C：空闲期原始输出也进入结算门（破坏首结果保持与空闲忽略）。
ADMIT_IDLE = """        if (_active is { } evaluation) Admit(evaluation, text);"""
ADMIT_IDLE_NOOP = """        if (_active is { } evaluation) Admit(evaluation, text);
        else if (text.Length > _options.Config.MaxOutputBytes) ProtocolFailure("idle output limit exceeded");"""

# D：绑定回复超控制写预算不再归类 protocol。
SEND_FAIL = """            Finish(evaluation, new PtcRunFailure(PtcFailureKind.Protocol,
                $"control output exceeds limit or failed: {error.Message}; retained variables were cleared"),"""
SEND_FAIL_NOOP = """            Finish(evaluation, new PtcRunFailure(PtcFailureKind.WorkerExit,
                $"control output exceeds limit or failed: {error.Message}; retained variables were cleared"),"""

# E：宿主 JsonChannel 不再受 maxMessageBytes 控制写预算约束。
CHANNEL_CAP = """                process.Control,
                maxMessageBytes,"""
CHANNEL_CAP_NOOP = """                process.Control,
                int.MaxValue,"""

# 账本记载的历史偶发抖动（非本脚本同因项）：按用户要求补登进 expected，
# 并作为可缺席项不参与“必中”判定，避免无抖动轮因 missed 误判。
FLAKY_B = {
    "JsonChannelTests.T2615ConsecutiveFramesKeepOrderAndDrainAwaitsReceipts",
}
FLAKY_E = {
    "BrowserTerminalTests.SharesConcurrentCloseAttemptsAndPermitsRetryAfterTerminationFails",
}
FLAKY = FLAKY_B | FLAKY_E

MUTATIONS = [
    ("M1148-A", PROD_CONTROL, LEDGER_FAIL, LEDGER_FAIL_NOOP, {T2883}),
    ("M1148-B", PROD_CONTROL, SHOULD_STOP, SHOULD_STOP_NOOP, {T2883} | FLAKY_B),
    ("M1148-C", PROD_CONTROL, ADMIT_IDLE, ADMIT_IDLE_NOOP, {T2884, T2870, T2873}),
    ("M1148-D", PROD_CONTROL, SEND_FAIL, SEND_FAIL_NOOP, {T2885}),
    ("M1148-E", PROD_HOST, CHANNEL_CAP, CHANNEL_CAP_NOOP, {T2885} | FLAKY_E),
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
                (LOGDIR / f"mut1148_{label}.log").write_text(output, encoding="utf-8")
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
