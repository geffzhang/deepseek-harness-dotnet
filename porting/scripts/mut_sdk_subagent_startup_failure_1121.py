r"""§1121 变异：N037 SDK 子代理启动回滚安全事实聚合。

判据：Dsh.AgentLoop.Tests 本刀新增的 4 条（SdkSubagentStartupFailureTests）。
按用户口径只实跑本脚本必要子集，其余既有 AgentLoop/SDK 脚本未跑单列。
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
    "loop": (
        REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj",
        "Dsh.AgentLoop.Tests",
        None,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


SUITE = "SdkSubagentStartupFailureTests"
T2610 = f"{SUITE}.T2610SingleStartupRejectionKeepsItsClassifiedSafeFact"
T2611 = f"{SUITE}.T2611StartupRollbackFailureAggregatesInitializeAndShutdownWithoutLeakingRawText"
T2612 = f"{SUITE}.T2612CancelledStartupRollbackFailureReportsOnlyTheShutdownFact"
T2613 = f"{SUITE}.T2613AThrowingHostErrorSinkCannotReplaceTheSafeFailure"

PROD = REPO / "src/Dsh.AgentLoop/SdkSubagentOutcome.cs"

# A：直接构造 AggregateException，消息会追加内层原始异常文案（泄漏 stderr）。
SAFE_AGG = """    private static SdkSubagentAggregateFailure SafeAggregate(IReadOnlyList<SdkSubagentFailure> failures) =>
        new(failures);
"""
LEAKY_AGG = """    private static AggregateException SafeAggregate(IReadOnlyList<SdkSubagentFailure> failures) =>
        new(string.Join(\"; \", failures.Select(failure => failure.Message)), failures);
"""

# B：两条内层异常也不进聚合分支。
AGG_GUARD = """        if (error is not AggregateException aggregate || aggregate.InnerExceptions.Count < 2)
"""
AGG_GUARD_BAD = """        if (error is not AggregateException aggregate || aggregate.InnerExceptions.Count <= 2)
"""

# C：回滚失败不再固定 shutdown/unknown。
CLEANUP_SAFE = """        var cleanupFailure = new SdkSubagentFailure(
            SdkFailureStage.Shutdown, SdkFailureCategory.Unknown, cleanupError);
"""
CLEANUP_INIT = """        var cleanupFailure = new SdkSubagentFailure(
            SdkFailureStage.Initialize, SdkFailureCategory.Unknown, cleanupError);
"""

# D：取消启动回滚失败不再把原始异常报告给宿主诊断槽。
CANCEL_REPORT = """        Report(onError, cleanupError);
        return SafeAggregate([
            new SdkSubagentFailure(SdkFailureStage.Shutdown, SdkFailureCategory.Unknown, cleanupError),
        ]);
"""
CANCEL_NO_REPORT = """        return SafeAggregate([
            new SdkSubagentFailure(SdkFailureStage.Shutdown, SdkFailureCategory.Unknown, cleanupError),
        ]);
"""

# E：宿主诊断槽抛错不再被吞掉，替代子代理失败。
REPORT_SAFE = """    private static void Report(Action<Exception>? sink, Exception error)
    {
        try
        {
            sink?.Invoke(error);
        }
        catch
        {
            // 宿主诊断日志不能替代子代理失败（同上游 reportFailure）。
        }
    }
"""
REPORT_RAW = """    private static void Report(Action<Exception>? sink, Exception error) => sink?.Invoke(error);
"""

MUTATIONS = [
    ("M1121-A", PROD, SAFE_AGG, LEAKY_AGG, {T2611, T2612, T2613}),
    ("M1121-B", PROD, AGG_GUARD, AGG_GUARD_BAD, {T2611, T2613}),
    ("M1121-C", PROD, CLEANUP_SAFE, CLEANUP_INIT, {T2611, T2613}),
    ("M1121-D", PROD, CANCEL_REPORT, CANCEL_NO_REPORT, {T2612, T2613}),
    ("M1121-E", PROD, REPORT_SAFE, REPORT_RAW, {T2613}),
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
                code, out = build("loop")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("loop")
                (LOGDIR / f"mut1121_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("loop", output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build("loop")
    run_code, output = run("loop") if restore_code == 0 else (1, "")
    baseline_total = total_of(output)
    baseline_ok = restore_code == 0 and run_code == 0 and not reds("loop", output)
    print(f"RESTORE loop build={restore_code} run={run_code} baseline_ok={baseline_ok} total={baseline_total}")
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
