r"""§1134 变异：C313 子进程握手与程序编排接线 PtcProgramEvaluatorAdapter。

判据：Dsh.Tools.Tests 本刀新增的 11 条（PtcProgramEvaluatorAdapterTests）。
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


SUITE = "PtcProgramEvaluatorAdapterTests"
T2746 = f"{SUITE}.T2746ParseBootReadsMaxOutputBytesNamespacesAndErrorClass"
T2747 = f"{SUITE}.T2747ParseBootRejectsInvalidLimitAndMalformedDeclarations"
T2748 = f"{SUITE}.T2748EndToEndClearsEnvironmentDispatchesBindingReplyAndFlushesDone"
T2749 = f"{SUITE}.T2749EndToEndBridgesStdoutAndStderrWritesIntoTheSameLogBudget"
T2750 = f"{SUITE}.T2750EndToEndPreparedExceptionBecomesDoneError"
T2751 = f"{SUITE}.T2751EndToEndLogsOverflowReportsOutputLimitBeforeDone"
T2752 = f"{SUITE}.T2752EndToEndHostFailureReplyIsCatchableThroughAdapter"
T2753 = f"{SUITE}.T2753EndToEndKeepsControlOpenUntilHostClosesAfterDone"
T2754 = f"{SUITE}.T2754EndToEndRecordsExitCodeOneWhenPeerFailsBeforeBoot"
T2755 = f"{SUITE}.T2755EndToEndQueuedControlWriteOverflowSetsExitCodeOne"
T2756 = f"{SUITE}.T2756EndToEndRejectsInvalidLimitAndUnexpectedFirstFrame"

PROD = REPO / "src/Dsh.Tools/PtcProgramEvaluatorAdapter.cs"

# A：端口适配器不订阅宿主回复。
ON_REPLY = """            port.OnReply(message => Message?.Invoke(message));"""
ON_REPLY_NOOP = """            _ = Message;"""

# B：boot 输出上限不再校验下界与 32 位可表示范围。
LIMIT_BOUNDS = """            limitNumber < 4 || limitNumber > int.MaxValue ||"""
LIMIT_BOUNDS_NOOP = """            limitNumber < 0 && double.IsNaN(0) ||"""

# C：boot 声明丢弃 errorClass 契约。
ERROR_CLASS_ADD = """            declarations.Add(new PtcNamespaceDeclaration(global, names, errorClass));"""
ERROR_CLASS_DROP = """            declarations.Add(new PtcNamespaceDeclaration(global, names, null)); _ = errorClass;"""

# D：boot 输出上限被放大到 int.MaxValue。
BOOT_LIMIT = """        return new PtcProgramBoot((int)limitNumber, declarations, code);"""
BOOT_LIMIT_MAX = """        return new PtcProgramBoot(int.MaxValue, declarations, code);"""

# E：boot 的 code 字段不再透传。
BOOT_CODE = """            ? codeText.Value
            : string.Empty;"""
BOOT_CODE_EMPTY = """            ? string.Empty
            : string.Empty;"""

MUTATIONS = [
    ("M1134-A", PROD, ON_REPLY, ON_REPLY_NOOP, {T2748, T2752}),
    ("M1134-B", PROD, LIMIT_BOUNDS, LIMIT_BOUNDS_NOOP, {T2747}),
    ("M1134-C", PROD, ERROR_CLASS_ADD, ERROR_CLASS_DROP, {T2746, T2752}),
    ("M1134-D", PROD, BOOT_LIMIT, BOOT_LIMIT_MAX, {T2746, T2751}),
    ("M1134-E", PROD, BOOT_CODE, BOOT_CODE_EMPTY, {T2746}),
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
                (LOGDIR / f"mut1134_{label}.log").write_text(output, encoding="utf-8")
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
