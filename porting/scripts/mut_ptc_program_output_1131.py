r"""§1131 变异：C313 子进程侧输出缓冲与完成/异常报文准备 PtcProgramOutput。

判据：Dsh.Tools.Tests 本刀新增的 11 条（PtcProgramOutputTests）。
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


SUITE = "PtcProgramOutputTests"
T2700 = f"{SUITE}.T2700LogBufferStreamsEntriesUntilBudgetThenEmitsOneFittingPrefixAndReportsLimitOnce"
T2701 = f"{SUITE}.T2701LogBufferTruncatesOnCodePointBoundaryAndChargesEscapingBytes"
T2702 = f"{SUITE}.T2702LogBufferDropsAllWritesAfterLimitIsReported"
T2703 = f"{SUITE}.T2703PrepareCompletionOmitsUndefinedAndPassesLosslessValuesExactly"
T2704 = f"{SUITE}.T2704PrepareCompletionTurnsEveryLossyShapeIntoInvalidOutput"
T2705 = f"{SUITE}.T2705PrepareCompletionReportsOversizedValueInsteadOfSubstitutingRenderedText"
T2706 = f"{SUITE}.T2706PrepareCompletionMeasuresExactSerializerBytesAtAndOverBoundary"
T2707 = f"{SUITE}.T2707PrepareCompletionUsesRemainingBudgetForInvalidOutputDiagnostics"
T2708 = f"{SUITE}.T2708PrepareExceptionPassesFittingDiagnosticAndRejectsOneByteOver"
T2709 = f"{SUITE}.T2709PrepareExceptionWithNoRemainingBudgetNeverCarriesVariableText"
T2710 = f"{SUITE}.T2710PrepareCompletionMeasuresNestedLosslessValuesAtExactBoundary"

PROD = REPO / "src/Dsh.Tools/PtcProgramOutput.cs"

# A：日志缓冲不收分隔逗号。
SEPARATOR = """        var separatorBytes = _entries > 0 ? 1 : 0;"""
SEPARATOR_NOOP = """        var separatorBytes = 0;"""

# B：超限后继续接纳后续写入（不锁死 LimitReached）。
LIMIT_GUARD = """        if (LimitReached) return;"""
LIMIT_GUARD_NOOP = """        if (LimitReached && double.IsNaN(0)) return;"""

# C：完成值跳过无损形态裁定（交给 wire codec 异常路径，放过 -0）。
LOSSLESS_GUARD = """        if (!IsLosslessOutput(value))"""
LOSSLESS_GUARD_NOOP = """        if (!IsLosslessOutput(value) && double.IsNaN(0))"""

# D：完成值预算检查误用上限 maxOutputBytes 而不是剩余预算。
REMAINING_CHECK = """        if (JsonByteMeter.ValueBytesUpTo(value, remainingOutputBytes) is null)"""
REMAINING_CHECK_CAP = """        if (JsonByteMeter.ValueBytesUpTo(value, cap) is null)"""

# E：失败诊断不检查剩余预算，直接携带变量文本。
FAILURE_CHECK = """        JsonByteMeter.StringBytesUpTo(message, remainingOutputBytes) is null
            ? OutputLimit(maxOutputBytes)
            : new PtcProgramDone(Error: new PtcRunFailure(kind, message));"""
FAILURE_UNBOUNDED = """        new PtcProgramDone(Error: new PtcRunFailure(kind, message));"""

MUTATIONS = [
    ("M1131-A", PROD, SEPARATOR, SEPARATOR_NOOP, {T2700, T2701}),
    ("M1131-B", PROD, LIMIT_GUARD, LIMIT_GUARD_NOOP, {T2700, T2701, T2702}),
    ("M1131-C", PROD, LOSSLESS_GUARD, LOSSLESS_GUARD_NOOP, {T2704}),
    ("M1131-D", PROD, REMAINING_CHECK, REMAINING_CHECK_CAP, {T2706}),
    ("M1131-E", PROD, FAILURE_CHECK, FAILURE_UNBOUNDED, {T2707, T2708, T2709}),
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
                (LOGDIR / f"mut1131_{label}.log").write_text(output, encoding="utf-8")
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
