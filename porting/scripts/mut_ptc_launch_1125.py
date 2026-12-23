r"""§1125 变异：C313 PTC 启动配置与执行世界引导参数解析 PtcLaunch。

判据：Dsh.Tools.Tests 本刀新增的 10 条（PtcLaunchTests）。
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


SUITE = "PtcLaunchTests"
T2643 = f"{SUITE}.T2643UsesExplicitInstalledBootstrapWithoutMappingHostFile"
T2644 = f"{SUITE}.T2644FailsWhenExecutionWorldCannotReadSourceBootstrap"
T2645 = f"{SUITE}.T2645UsesRemoteEmbeddedWorkerWhenCarrierRunsOrdinaryNode"
T2646 = f"{SUITE}.T2646ResolvesLocalCarrierOnceWhilePreservingExplicitRemoteScriptChoice"
T2647 = f"{SUITE}.T2647RequiresScriptLaunchForPersistentProcessesAndSelectsTheirBootstrap"
T2648 = f"{SUITE}.T2648RejectsEmptyExecutableForBothLaunchKinds"
T2649 = f"{SUITE}.T2649RejectsRelativeBootstrapPathButAcceptsAbsolute"
T2650 = f"{SUITE}.T2650RejectsNonPositiveAndNonFiniteNumericLimits"
T2651 = f"{SUITE}.T2651RejectsTimerOverflowAndNonIntegerBudgetFields"
T2652 = f"{SUITE}.T2652AcceptsDefaultsAndBoundaryLimits"

PROD = REPO / "src/Dsh.Tools/PtcLaunch.cs"

# A：可执行名为空也不拒绝。
EXECUTABLE_CHECK = """        if (launch.Executable.Length == 0)
        {
            throw new ArgumentException("ptc-runtime-node: launch.executable must be non-empty", nameof(config));
        }
"""
EXECUTABLE_NO_CHECK = ""

# B：bootstrapPath 相对路径也不拒绝。
BOOTSTRAP_CHECK = """        if (launch is PtcLaunchConfig.NodeScript { BootstrapPath: { } path } && !Path.IsPathRooted(path))
        {
            throw new ArgumentException("ptc-runtime-node: launch.bootstrapPath must be absolute", nameof(config));
        }
"""
BOOTSTRAP_NO_CHECK = ""

# C：显式 bootstrapPath 也去映射宿主文件（违背「不假装映射远端 worker」）。
EXPLICIT_PATH = """        if (bootstrapPath is not null) return [bootstrapPath, limit];"""
EXPLICIT_MAPPED = """        if (bootstrapPath is not null) return [fs.ProcessPathFromHostPath(bootstrapPath) ?? bootstrapPath, limit];"""

# D：embedded 也允许 persistent。
EMBEDDED_GUARD = """            PtcLaunchConfig.Embedded => persistent
                ? throw new InvalidOperationException("Persistent PTC requires a node-script launch")
                : [limit],"""
EMBEDDED_NO_GUARD = """            PtcLaunchConfig.Embedded => [limit],"""

# E：去掉定时器上限校验。
TIMER_RANGE = """        CheckTimerRange(nameof(config.TimeoutMs), config.TimeoutMs);
        CheckTimerRange(nameof(config.MaxTimeoutMs), config.MaxTimeoutMs);
        CheckTimerRange(nameof(config.GraceMs), config.GraceMs);
"""
TIMER_NO_RANGE = ""

MUTATIONS = [
    ("M1125-A", PROD, EXECUTABLE_CHECK, EXECUTABLE_NO_CHECK, {T2648}),
    ("M1125-B", PROD, BOOTSTRAP_CHECK, BOOTSTRAP_NO_CHECK, {T2649}),
    ("M1125-C", PROD, EXPLICIT_PATH, EXPLICIT_MAPPED, {T2643, T2646, T2647}),
    ("M1125-D", PROD, EMBEDDED_GUARD, EMBEDDED_NO_GUARD, {T2647}),
    ("M1125-E", PROD, TIMER_RANGE, TIMER_NO_RANGE, {T2651}),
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
                (LOGDIR / f"mut1125_{label}.log").write_text(output, encoding="utf-8")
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
