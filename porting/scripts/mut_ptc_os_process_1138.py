r"""§1138 变异：C313 真 OS 进程句柄与继承控制通道。

判据：Dsh.Tools.Tests 本刀新增的 12 条（PtcOsProcessTests T2790–T2800，含 T2795 两例 Theory）。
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


SUITE = "PtcOsProcessTests"
T2790 = f"{SUITE}.T2790RunsRealChildProcessThroughInheritedControlChannel"
T2791 = f"{SUITE}.T2791RetainsRealChildLogsAndNativeStderrTailOnFailure"
T2792 = f"{SUITE}.T2792RoundTripsBindingCallOverRealControlPipe"
T2793 = f"{SUITE}.T2793ReportsDirectProcessExitCodeBeforeReady"
T2794 = f"{SUITE}.T2794TerminateKillsHoldingRealProcessAndExposesExitCode"
T2795 = f"{SUITE}.T2795RejectsMissingInheritedControlMarkerOrHandles"
T2796 = f"{SUITE}.T2796RejectsReservedControlEnvOverride"
T2797 = f"{SUITE}.T2797DeliversControlFramesAndEofThenClosesOnce"
T2798 = f"{SUITE}.T2798DrainsRawOutputEventsAndDestroysStreams"
T2799 = f"{SUITE}.T2799ClassifiesBadUtf8FromRealChildAsProtocolFailure"
T2800 = f"{SUITE}.T2800WiresHostLaunchSpecIntoRealProcess"

CHANNEL = REPO / "src/Dsh.Tools/PtcOsControlChannel.cs"
PROCESS = REPO / "src/Dsh.Tools/PtcOsProcess.cs"

# A：OpenInherited 不再校验私有启动标记。
MARKER_CHECK = """        if (!string.Equals(marker, MarkerValue, StringComparison.Ordinal))"""
MARKER_CHECK_DROP = """        if (double.IsNaN(0))"""

# B：Create 不再拒绝调用方覆盖保留控制变量。
RESERVED_CHECK = """                if (string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase) && entry.Value is not null)"""
RESERVED_CHECK_DROP = """                if (double.IsNaN(0))"""

# C：父进程写入错误的私有控制标记，子进程无法打开继承通道。
MARKER_STAMP = """            [MarkerEnv] = MarkerValue,"""
MARKER_STAMP_WRONG = """            [MarkerEnv] = "wrong","""

# D：原生 stdout/stderr 泵不再上抛数据。
RAW_DATA = """                _onData(chunk);"""
RAW_DATA_DROP = """                if (double.IsNaN(0)) _onData(chunk);"""

# E：Destroy 不再上抛 OnClose。
CLOSE = """        sink?.OnClose();
        _handles.ReleaseLocalClientHandles();"""
CLOSE_DROP = """        _handles.ReleaseLocalClientHandles();"""

MUTATIONS = [
    ("M1138-A", CHANNEL, MARKER_CHECK, MARKER_CHECK_DROP, {T2795}),
    ("M1138-B", CHANNEL, RESERVED_CHECK, RESERVED_CHECK_DROP, {T2796}),
    ("M1138-C", CHANNEL, MARKER_STAMP, MARKER_STAMP_WRONG,
     {T2790, T2791, T2792, T2793, T2794, T2797, T2799, T2800}),
    ("M1138-D", PROCESS, RAW_DATA, RAW_DATA_DROP, {T2793, T2794, T2798}),
    ("M1138-E", CHANNEL, CLOSE, CLOSE_DROP, {T2797}),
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
                (LOGDIR / f"mut1138_{label}.log").write_text(output, encoding="utf-8")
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
