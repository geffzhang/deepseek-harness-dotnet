r"""§1149 变异：C313 持久内核已退出空闲进程的出处与收口判据。

判据：Dsh.Tools.Tests 本刀新增 3 个 test case（PtcPersistentKernelHostTests
T2886 三例 Theory：exit/abort/cleanup）。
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
T2886 = f"{HOST_TEST}.T2886DoesNotDispatchToExitedIdleProcessDuringHandling"
ALL = {T2886}

PROD_HOST = REPO / "src/Dsh.Tools/PtcPersistentKernelHost.cs"

# A：已退出空闲结论门被绕过，第二次求值仍尝试派发 run 帧。
EXIT_GATE = """        if (_exitOutcome is { } exited)"""
EXIT_GATE_NOOP = """        if (_exitOutcome is { } exited && exited.ExitCode is > 1000)"""

# B：已退出空闲处理不再把取消信号折成 abort。
ABORT_FORK = """            PtcRunFailure failure = spec.Request.Signal?.IsAborted == true"""
ABORT_FORK_NOOP = """            PtcRunFailure failure = spec.Request.Signal?.IsAborted == true && exited.ExitCode is < -1000"""

# C：已退出空闲处理不再等待/传播停机收口失败。
CLEANUP_AWAIT = """            try
            {
                await StopAsync().ConfigureAwait(false);
            }"""
CLEANUP_AWAIT_NOOP = """            try
            {
                await Task.CompletedTask.ConfigureAwait(false);
            }"""

# D：退出诊断丢失退出码。
EXIT_CODE = """                    $"{ExitMessage(exited.ExitCode, exited.Stderr)}; retained variables were cleared");"""
EXIT_CODE_NOOP = """                    $"{ExitMessage(null, exited.Stderr)}; retained variables were cleared");"""

# E：观察退出时丢弃真实退出码与 stderr 尾窗。
OBSERVE_EXIT = """        _exitOutcome = new ExitOutcome(process.ExitCode, control.Stderr);
        var grace = TimeSpan.FromMilliseconds(_config.GraceMs);
        await Task.WhenAll(
            PtcProcessTermination.DrainOutputAsync(process.Stdout, grace, _host.Delay),
            PtcProcessTermination.DrainOutputAsync(process.Stderr, grace, _host.Delay)).ConfigureAwait(false);
        _exitOutcome = new ExitOutcome(process.ExitCode, control.Stderr);"""
OBSERVE_EXIT_NOOP = """        _exitOutcome = new ExitOutcome(null, string.Empty);
        var grace = TimeSpan.FromMilliseconds(_config.GraceMs);
        await Task.WhenAll(
            PtcProcessTermination.DrainOutputAsync(process.Stdout, grace, _host.Delay),
            PtcProcessTermination.DrainOutputAsync(process.Stderr, grace, _host.Delay)).ConfigureAwait(false);
        _exitOutcome = new ExitOutcome(null, string.Empty);"""

MUTATIONS = [
    ("M1149-A", PROD_HOST, EXIT_GATE, EXIT_GATE_NOOP, ALL),
    ("M1149-B", PROD_HOST, ABORT_FORK, ABORT_FORK_NOOP, {T2886}),
    ("M1149-C", PROD_HOST, CLEANUP_AWAIT, CLEANUP_AWAIT_NOOP, {T2886}),
    ("M1149-D", PROD_HOST, EXIT_CODE, EXIT_CODE_NOOP, {T2886}),
    ("M1149-E", PROD_HOST, OBSERVE_EXIT, OBSERVE_EXIT_NOOP, ALL),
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
                (LOGDIR / f"mut1149_{label}.log").write_text(output, encoding="utf-8")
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
