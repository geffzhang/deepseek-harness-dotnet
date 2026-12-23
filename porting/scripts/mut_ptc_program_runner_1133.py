r"""§1133 变异：C313 子进程侧运行编排 PtcProgramRunner。

判据：Dsh.Tools.Tests 本刀新增的 12 条（PtcProgramRunnerTests）。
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


SUITE = "PtcProgramRunnerTests"
T2734 = f"{SUITE}.T2734ConsoleShimCapturesFiveMethodsAndRendersNonStringsInspectStyle"
T2735 = f"{SUITE}.T2735CaptureStreamWritesRedirectsWritesAndRestoresOnRequest"
T2736 = f"{SUITE}.T2736CaptureStreamWritesInvokesCallbackAsynchronouslyInBothShapes"
T2737 = f"{SUITE}.T2737CaptureStreamWritesStillFiresCallbackForDroppedWrite"
T2738 = f"{SUITE}.T2738RunProgramEndToEndBindingsConsoleAndReturnValue"
T2739 = f"{SUITE}.T2739RunProgramReportsWorkerSideLogCaptureOverflowBeforeCompleting"
T2740 = f"{SUITE}.T2740RunProgramReportsThrownProgramErrorOnDoneMessage"
T2741 = f"{SUITE}.T2741RunProgramRendersNonErrorThrowsAndBareExceptions"
T2742 = f"{SUITE}.T2742RunProgramReplacesGiantThrownStringsBeforePostingDone"
T2743 = f"{SUITE}.T2743RunProgramSurfacesHostFailureReplyAsCatchableBindingRejection"
T2744 = f"{SUITE}.T2744RunProgramMaterializesConsumerDeclaredErrorClass"
T2745 = f"{SUITE}.T2745RunProgramIgnoresUnknownReplyIdsAndKeepsStreamCaptureInstalled"

PROD = REPO / "src/Dsh.Tools/PtcProgramRunner.cs"

# A：console 不把渲染文本送进日志缓冲。
CONSOLE_PUSH = """    private void Write(object?[] args) => _logs.Push(string.Join(' ', args.Select(RenderArg)));"""
CONSOLE_PUSH_NOOP = """    private void Write(object?[] args) { _ = args.Length; }"""

# B：流捕获不替换写槽。
STREAM_PATCH = """        stream.Patch((text, callback) =>
        {
            logs.Push(text);
            if (callback is not null) _ = Task.Run(callback);
            return true;
        });"""
STREAM_PATCH_NOOP = """        // patch omitted"""

# C：runProgram 不捕获 stderr。
STDERR_CAPTURE = """        PtcProgramCapture.CaptureStreamWrites(logs, stdout);
        PtcProgramCapture.CaptureStreamWrites(logs, stderr);"""
STDERR_CAPTURE_ONE = """        PtcProgramCapture.CaptureStreamWrites(logs, stdout);"""

# D：求值抛错时不写 done.error。
CATCH_ERROR = """            var fragment = PtcProgramOutput.PrepareException(error.Message, logs.RemainingOutputBytes(), boot.MaxOutputBytes);
            if (fragment.Error is not null) entries["error"] = Failure(fragment.Error);"""
CATCH_ERROR_NOOP = """            _ = error;"""

# E：完成值预算误用配置上限而非剩余预算。
REMAINING_BUDGET = """            var fragment = PtcProgramOutput.PrepareCompletion(value, logs.RemainingOutputBytes(), boot.MaxOutputBytes);"""
REMAINING_BUDGET_CAP = """            var fragment = PtcProgramOutput.PrepareCompletion(value, boot.MaxOutputBytes, boot.MaxOutputBytes);"""

MUTATIONS = [
    ("M1133-A", PROD, CONSOLE_PUSH, CONSOLE_PUSH_NOOP, {T2734, T2738, T2739}),
    ("M1133-B", PROD, STREAM_PATCH, STREAM_PATCH_NOOP, {T2735, T2736, T2737, T2745}),
    ("M1133-C", PROD, STDERR_CAPTURE, STDERR_CAPTURE_ONE, {T2745}),
    ("M1133-D", PROD, CATCH_ERROR, CATCH_ERROR_NOOP, {T2740, T2741, T2742}),
    ("M1133-E", PROD, REMAINING_BUDGET, REMAINING_BUDGET_CAP, {T2739}),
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
                (LOGDIR / f"mut1133_{label}.log").write_text(output, encoding="utf-8")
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
