r"""§1151 变异：C313 流错误、进程失败与退出结果不保留状态。

判据：Dsh.Tools.Tests 本刀新增 3 个 test case（PtcPersistentKernelHostTests
T2888 三例 Theory：stream / exit / rejection）。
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


HOST_TEST = "PtcPersistentKernelHostTests"
T2888 = f"{HOST_TEST}.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState"
ALL = {T2888}

PROD_HOST = REPO / "src/Dsh.Tools/PtcPersistentKernelHost.cs"
PROD_CONTROL = REPO / "src/Dsh.Tools/PtcPersistentKernelControl.cs"

# A：原生输出流错误不再归类 worker-exit。
STREAM_KIND = """                error => control.WorkerFailure(PtcFailureKind.WorkerExit, PtcHostExecution.MessageOf(error)),"""
STREAM_KIND_NOOP = """                error => control.WorkerFailure(PtcFailureKind.Exception, PtcHostExecution.MessageOf(error)),"""

# B：进程 Done 观察异常不再归类 worker-exit。
DONE_KIND = """            control.WorkerFailure(PtcFailureKind.WorkerExit, PtcHostExecution.MessageOf(error));"""
DONE_KIND_NOOP = """            control.WorkerFailure(PtcFailureKind.Exception, PtcHostExecution.MessageOf(error));"""

# C：崩溃失败不再触发停机清理保留环境。
FAIL_DISCARD = """            Finish(evaluation, failure, null, discard: true);"""
FAIL_DISCARD_NOOP = """            Finish(evaluation, failure, null, discard: false);"""

# D：退出观察丢失真实退出码。
EXIT_REPORT = """            control.Exit(process.ExitCode);"""
EXIT_REPORT_NOOP = """            control.Exit(null);"""

# E：WorkerFailure 不再补清理声明。
WORKER_DECL = """    public void WorkerFailure(PtcFailureKind kind, string message) =>
        Fail(new PtcRunFailure(kind, $"{message}; retained variables were cleared"), message);"""
WORKER_DECL_NOOP = """    public void WorkerFailure(PtcFailureKind kind, string message) =>
        Fail(new PtcRunFailure(kind, message), message);"""

# C/D 的同因 collateral：去停机清理声明 / 去退出码直接波及既有崩溃与退出诊断判据。
C_COLLATERAL = ALL | {
    "PtcPersistentKernelHostTests.T2839ReportsWorkerExitWhenProcessDiesDuringEvaluationAndClearsState",
}
D_COLLATERAL = C_COLLATERAL | {
    "PtcPersistentKernelHostTests.T2873IdleCrashWarnsBoundedStderrTailAndReleasesOwner",
}

MUTATIONS = [
    ("M1151-A", PROD_HOST, STREAM_KIND, STREAM_KIND_NOOP, ALL),
    ("M1151-B", PROD_HOST, DONE_KIND, DONE_KIND_NOOP, ALL),
    ("M1151-C", PROD_CONTROL, FAIL_DISCARD, FAIL_DISCARD_NOOP, C_COLLATERAL),
    ("M1151-D", PROD_HOST, EXIT_REPORT, EXIT_REPORT_NOOP, D_COLLATERAL),
    ("M1151-E", PROD_CONTROL, WORKER_DECL, WORKER_DECL_NOOP, ALL),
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
                (LOGDIR / f"mut1151_{label}.log").write_text(output, encoding="utf-8")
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
