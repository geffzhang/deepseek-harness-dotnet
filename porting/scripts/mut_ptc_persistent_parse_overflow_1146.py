r"""§1146 变异：C313 解析期输出溢出清理与归属者保留门。

判据：Dsh.Tools.Tests 本刀新增 3 条（PtcPersistentRuntimeTests T2877–T2879）。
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


RUNTIME = "PtcPersistentRuntimeTests"
T2877 = f"{RUNTIME}.T2877ParseOutputOverflowReservesOwnerUntilReleaseCompletes"
T2878 = f"{RUNTIME}.T2878ParseOutputOverflowReportsCleanupFailureWhenReleaseThrows"
T2879 = f"{RUNTIME}.T2879ParseExceptionWithinBudgetLeavesOwnerRetained"

PROD = REPO / "src/Dsh.Tools/PtcPersistentRuntime.cs"

# A：解析期异常不经 OutputLedger 折成 output-limit（上游 persistentOutput().failure()）。
OUTCOME = """            var outcome = ledger.Failure([], new PtcRunFailure(
                PtcFailureKind.Exception, PtcHostExecution.MessageOf(error)));"""
OUTCOME_NOOP = """            var outcome = new PtcRunResult([], Error: new PtcRunFailure(
                PtcFailureKind.Exception, PtcHostExecution.MessageOf(error)));"""

# B：解析期溢出不释放归属者的保留环境（上游 await this.release(spec.stateOwner)）。
RELEASE = """                    await ReleaseAsync(parseOwner).ConfigureAwait(false);"""
RELEASE_NOOP = """                    _ = parseOwner;"""

# C：清理失败不折叠为结果级失败，直接向上抛出。
CLEANUP_FAIL = """                catch (Exception failure)
                {
                    return ledger.Failure([], new PtcRunFailure(PtcFailureKind.WorkerExit,
                        $"managed process cleanup failed: {PtcHostExecution.MessageOf(failure)}"));
                }"""
CLEANUP_FAIL_NOOP = """                catch (Exception)
                {
                    throw;
                }"""

# D：预算内解析异常也释放归属者（去掉 output-limit 条件）。
OVERFLOW_GATE = """            if (outcome.Error?.Kind == PtcFailureKind.OutputLimit &&
                spec.Request.StateOwner is { } parseOwner)"""
OVERFLOW_GATE_NOOP = """            if (spec.Request.StateOwner is { } parseOwner)"""

# E：清理失败诊断丢失 managed process cleanup failed 前缀。
CLEANUP_MESSAGE = """                    return ledger.Failure([], new PtcRunFailure(PtcFailureKind.WorkerExit,
                        $"managed process cleanup failed: {PtcHostExecution.MessageOf(failure)}"));"""
CLEANUP_MESSAGE_NOOP = """                    return ledger.Failure([], new PtcRunFailure(PtcFailureKind.WorkerExit,
                        PtcHostExecution.MessageOf(failure)));"""

# 账本记载的历史偶发抖动（非本脚本同因项）：按用户要求补登进 expected，
# 并作为可缺席项不参与“必中”判定，避免无抖动轮因 missed 误判。
FLAKY = {
    "DetachedRunsTests.DrainWaitsForARunTrackedWhileAPriorWaveWasSettling",
}

MUTATIONS = [
    ("M1146-A", PROD, OUTCOME, OUTCOME_NOOP, {T2877, T2878}),
    ("M1146-B", PROD, RELEASE, RELEASE_NOOP, {T2877, T2878}),
    ("M1146-C", PROD, CLEANUP_FAIL, CLEANUP_FAIL_NOOP, {T2878}),
    ("M1146-D", PROD, OVERFLOW_GATE, OVERFLOW_GATE_NOOP, {T2879}),
    ("M1146-E", PROD, CLEANUP_MESSAGE, CLEANUP_MESSAGE_NOOP, {T2878} | FLAKY),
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
        tail = (error.stdout or b"")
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
                (LOGDIR / f"mut1146_{label}.log").write_text(output, encoding="utf-8")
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
