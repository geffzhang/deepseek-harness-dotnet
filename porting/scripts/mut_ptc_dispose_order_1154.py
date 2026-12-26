r"""§1154 变异：C313 持久运行时卸载清理顺序必要子集。

判据：Dsh.Tools.Tests 本刀新增 1 个 test case
（PtcPersistentDisposeOrderTests T2902）。按用户口径只实跑本脚本必要子集。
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

SUITE = "PtcPersistentDisposeOrderTests"
T2902 = f"{SUITE}.T2902WaitsForAnotherEnvironmentToStopBeforeReportingFailedCleanup"

PROD_RUNTIME = REPO / "src/Dsh.Tools/PtcPersistentRuntime.cs"
PROD_HOST = REPO / "src/Dsh.Tools/PtcPersistentKernelHost.cs"

# A：第一个内核清理失败时立刻抛出，不等其余内核停机。
RUNTIME_THROW = """            catch (Exception error)
            {
                failure ??= error;
            }"""
RUNTIME_THROW_NOOP = """            catch
            {
                throw;
            }"""

# B：停机前不再等待已启动但未完成的 start 解析。
HOST_AWAIT_START = """        if (_starting is { } starting)
        {
            try
            {
                await starting.ConfigureAwait(false);
            }
            catch
            {
                // 上游 await this.starting?.catch(() => {})。
            }
        }"""
HOST_AWAIT_START_NOOP = """        // starting is no longer awaited before cleanup"""

# C：记录首个失败后跳过其余内核的处置。
RUNTIME_BREAK = """                failure ??= error;"""
RUNTIME_BREAK_NOOP = """                failure ??= error;
                break;"""

# D：吞掉已捕获的清理失败。
RUNTIME_RETHROW = """        if (failure is not null) throw failure;"""
RUNTIME_RETHROW_NOOP = """        // cleanup failure is swallowed"""

# E：卸载时不再中止在飞求值。
HOST_DISPOSE_ACTIVE = """        _control?.DisposeActive();"""
HOST_DISPOSE_ACTIVE_NOOP = """        // active evaluation is not aborted on disposal"""

# 账本记载的历史偶发抖动（非本脚本同因项）：按用户要求补登进 expected，
# 并作为可缺席项不参与“必中”判定，避免无抖动轮因 missed 误判。
FLAKY = {
    "PtcPersistentKernelHostTests.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
}

MUTATIONS = [
    ("M1154-A", PROD_RUNTIME, RUNTIME_THROW, RUNTIME_THROW_NOOP, {T2902}),
    ("M1154-B", PROD_HOST, HOST_AWAIT_START, HOST_AWAIT_START_NOOP, {T2902}),
    ("M1154-C", PROD_RUNTIME, RUNTIME_BREAK, RUNTIME_BREAK_NOOP, {T2902}),
    ("M1154-D", PROD_RUNTIME, RUNTIME_RETHROW, RUNTIME_RETHROW_NOOP, {T2902} | FLAKY),
    ("M1154-E", PROD_HOST, HOST_DISPOSE_ACTIVE, HOST_DISPOSE_ACTIVE_NOOP,
     {T2902, "PtcPersistentKernelHostTests.T2845DisposalAbortsInFlightRunAndUnregistersPolicy"}),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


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
            encoding="utf-8", errors="replace", timeout=240,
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
        result.add(full[len(prefix):] if full.startswith(prefix) else full)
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
                (LOGDIR / f"mut1154_{label}.log").write_text(output, encoding="utf-8")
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
