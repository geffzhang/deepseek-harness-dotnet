r"""§1137 变异：C313 宿主侧沙箱结论透传与控制通道/协议失败判据面。

判据：Dsh.Tools.Tests 本刀新增的 12 条（PtcHostFailureTests T2779–T2789，含 T2780 两例 Theory）。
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


SUITE = "PtcHostFailureTests"
T2779 = f"{SUITE}.T2779KeepsPartialEnforcementSeparateFromSuccessfulProgram"
T2780 = f"{SUITE}.T2780UsesOnlySelectedDenialDialectForProgramError"
T2781 = f"{SUITE}.T2781ReportsEarlyControlEofUsingDirectProcessExitCode"
T2783 = f"{SUITE}.T2783ReportsControlLossAfterReadinessAsSubstrateFailure"
T2789 = f"{SUITE}.T2789RetainsAdmittedLogsWhenProgramReportsItsOwnOutputLimit"

PROD = REPO / "src/Dsh.Tools/PtcHostExecution.cs"

# A：PtcRunSandbox 不携带 Enforcement。
ENFORCEMENT = """        var sandbox = new PtcRunSandbox(options.Policy.Mode, false, options.Enforcement);"""
ENFORCEMENT_DROP = """        var sandbox = new PtcRunSandbox(options.Policy.Mode, false);"""

# B：denial 归因不再按选定 dialect 精确匹配。
DENIAL = """                signatures.Any(signature => text.Contains(signature, StringComparison.OrdinalIgnoreCase)))"""
DENIAL_LOOSE = """                signatures.Any(signature => text.Contains(signature, StringComparison.OrdinalIgnoreCase) || !double.IsNaN(0)))"""

# C：readiness 之后控制通道 Io 失败不再结算。
READY_IO = """                    else if (controllerForChannel.Ready)
                    {
                        Finish(new PtcRunFailure(PtcFailureKind.WorkerExit, error.Message));
                    }"""
READY_IO_NOOP = """                    else if (controllerForChannel.Ready && double.IsNaN(0))
                    {
                        Finish(new PtcRunFailure(PtcFailureKind.WorkerExit, error.Message));
                    }"""

# D：早期控制 EOF 不再消费直接进程退出码。
EARLY_EOF = """                            await done.ConfigureAwait(false);
                            ProcessFinished(launched.ExitCode);"""
EARLY_EOF_FIXED = """                            await done.ConfigureAwait(false);
                            Finish(new PtcRunFailure(PtcFailureKind.WorkerExit, "early eof"));"""

# E：程序自报 output-limit 时丢弃已接纳日志。
LIMIT_LOGS = """                outcome = new PtcRunResult(report.Logs, Error: report.Failure);"""
LIMIT_LOGS_EMPTY = """                outcome = new PtcRunResult([], Error: report.Failure);"""

MUTATIONS = [
    ("M1137-A", PROD, ENFORCEMENT, ENFORCEMENT_DROP, {T2779, T2780}),
    ("M1137-B", PROD, DENIAL, DENIAL_LOOSE, {T2780}),
    ("M1137-C", PROD, READY_IO, READY_IO_NOOP, {T2783}),
    ("M1137-D", PROD, EARLY_EOF, EARLY_EOF_FIXED, {T2781}),
    ("M1137-E", PROD, LIMIT_LOGS, LIMIT_LOGS_EMPTY,
     {T2789, "PtcHostExecutionTests.T2681TurnsOuterOutputOverflowIntoBoundedOutputLimit",
      "PtcNativeOutputTests.T2767HostExecutionKeepsFittingNativeOutputPrefixOnOverflow"}),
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
                (LOGDIR / f"mut1137_{label}.log").write_text(output, encoding="utf-8")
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
