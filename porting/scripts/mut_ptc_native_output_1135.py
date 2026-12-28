r"""§1135 变异：C313 原生输出流解码、end flush 与输出流错误收敛 PtcNativeOutput。

判据：Dsh.Tools.Tests 本刀新增的 11 条（PtcNativeOutputTests T2757–T2767）。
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


SUITE = "PtcNativeOutputTests"
T2757 = f"{SUITE}.T2757DecodesSplitUtf8SequencesAndRetainsBom"
T2758 = f"{SUITE}.T2758FlushOnEndPreservesIncompleteFinalUtf8"
T2759 = f"{SUITE}.T2759KeepsSeparateDecodersForStdoutAndStderr"
T2760 = f"{SUITE}.T2760BoundsStderrTailWhileAdmittingEveryChunk"
T2761 = f"{SUITE}.T2761ReportsBrokenStdoutPipe"
T2762 = f"{SUITE}.T2762ReportsBrokenStderrPipe"
T2763 = f"{SUITE}.T2763DisposeDetachesAllOutputListeners"
T2764 = f"{SUITE}.T2764HostExecutionFlushesIncompleteNativeOutputOnEnd"
T2765 = f"{SUITE}.T2765HostExecutionReportsBrokenRawStdoutPipe"
T2766 = f"{SUITE}.T2766HostExecutionRetainsStderrAndExitCodeBeforeCompletion"
T2767 = f"{SUITE}.T2767HostExecutionKeepsFittingNativeOutputPrefixOnOverflow"

PROD = REPO / "src/Dsh.Tools/PtcNativeOutput.cs"

# A：End 不再 flush 解码器尾部残字节。
END_FLUSH = """        _onStdoutEnd = () => AdmitDecoded(_stdoutDecoder, [], flush: true, trackStderr: false);
        _onStderrEnd = () => AdmitDecoded(_stderrDecoder, [], flush: true, trackStderr: true);"""
END_FLUSH_NOOP = """        _onStdoutEnd = () => { _ = _stdoutDecoder; };
        _onStderrEnd = () => { _ = _stderrDecoder; };"""

# B：每个数据块都 flush，不再跨分片保持 UTF-8 序列。
STREAM_FALSE = """        _onStdoutData = chunk => AdmitDecoded(_stdoutDecoder, chunk, flush: false, trackStderr: false);
        _onStderrData = chunk => AdmitDecoded(_stderrDecoder, chunk, flush: false, trackStderr: true);"""
STREAM_TRUE = """        _onStdoutData = chunk => AdmitDecoded(_stdoutDecoder, chunk, flush: true, trackStderr: false);
        _onStderrData = chunk => AdmitDecoded(_stderrDecoder, chunk, flush: true, trackStderr: true);"""

# C：stderr 尾窗不再截断。
STDERR_TAIL = """            _stderr = combined.Length > _options.MaxStderrChars
                ? combined[^_options.MaxStderrChars..]
                : combined;"""
STDERR_TAIL_FULL = """            _stderr = combined; _ = _options.MaxStderrChars;"""

# D：stdout 原始输出流错误不再收敛。
STDOUT_ERROR = """        _onStdoutError = error => _options.OnError(error);"""
STDOUT_ERROR_NOOP = """        _onStdoutError = _ => { };"""

# E：Dispose 不再摘除 stdout/stderr 的数据事件监听。
DETACH_DATA = """        _process.StdoutData -= _onStdoutData;
        _process.StderrData -= _onStderrData;"""
DETACH_DATA_NOOP = """        _ = _onStdoutData;
        _ = _onStderrData;"""

# 按用户要求补登的历史偶发全名（非本变异同因项）：并入 expected 后作为可缺席项，
# 不参与“必中”判定，避免无抖动轮因 missed 误判、有抖动轮因 extra 误判。
FLAKY_E = {
    "BrowserTerminalTests.KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess",
}
FLAKY = FLAKY_E

MUTATIONS = [
    ("M1135-A", PROD, END_FLUSH, END_FLUSH_NOOP, {T2757, T2758, T2764}),
    ("M1135-B", PROD, STREAM_FALSE, STREAM_TRUE, {T2757, T2758, T2759}),
    ("M1135-C", PROD, STDERR_TAIL, STDERR_TAIL_FULL, {T2760}),
    ("M1135-D", PROD, STDOUT_ERROR, STDOUT_ERROR_NOOP, {T2761, T2765}),
    ("M1135-E", PROD, DETACH_DATA, DETACH_DATA_NOOP, {T2763} | FLAKY_E),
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
                (LOGDIR / f"mut1135_{label}.log").write_text(output, encoding="utf-8")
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
