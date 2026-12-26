r"""§1139 变异：C313 上层宿主装配 PtcHostProcessLauncher / NodePtcRuntime.CreateHosted。

判据：Dsh.Tools.Tests 本刀新增的 11 条（PtcHostProcessLauncherTests T2801–T2811）。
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


SUITE = "PtcHostProcessLauncherTests"
T2801 = f"{SUITE}.T2801CreateHostedRunsRealChildThroughFullAssembly"
T2802 = f"{SUITE}.T2802PropagatesConfineEvidenceIntoExecutionResult"
T2803 = f"{SUITE}.T2803AttributesMissingExecutableAsWorkerExit"
T2804 = f"{SUITE}.T2804RefusesRestrictedModeWithoutConfine"
T2805 = f"{SUITE}.T2805PropagatesAbortIntoHostedExecution"
T2806 = f"{SUITE}.T2806ScrubsAmbientEnvironmentBeforeRealChild"
T2807 = f"{SUITE}.T2807RunsSequentialHostedRunsWithFreshProcesses"
T2808 = f"{SUITE}.T2808RoundTripsBindingsThroughHostedRuntime"
T2809 = f"{SUITE}.T2809ClassifiesBadUtf8FromHostedRealChildAsProtocolFailure"
T2810 = f"{SUITE}.T2810DisposalAbortsHostedRun"
T2811 = f"{SUITE}.T2811PolicyInvalidationAbortsHostedRun"

PROD = REPO / "src/Dsh.Tools/PtcHostProcessLauncher.cs"
LAUNCH = REPO / "src/Dsh.Tools/PtcHostLaunch.cs"

# A：沙箱结论（enforcement）不再并入执行输入。
ENFORCEMENT = """            Enforcement = spec.Enforcement,"""
ENFORCEMENT_NOOP = """            Enforcement = null,"""

# B：沙箱拒绝签名不再并入执行输入。
DENIAL = """            DenialSignatures = spec.DenialSignatures,"""
DENIAL_NOOP = """            DenialSignatures = null,"""

# C：真进程不再接收清洗后的子进程环境，而是原样继承宿主环境（§1152 起启动参数多带 UseNamedPipeControl）。
ENVIRONMENT = """                    spec.Argv, spec.Cwd, spec.Environment, UseNamedPipeControl: host.UseNamedPipeControl));"""
ENVIRONMENT_NOOP = """                    spec.Argv, spec.Cwd, host.AmbientEnvironment ?? spec.Environment, UseNamedPipeControl: host.UseNamedPipeControl));"""

# D：启动解析期取消不再结算为 abort。
ABORT = """        catch (OperationCanceledException) when (token.IsCancellationRequested)"""
ABORT_NOOP = """        catch (OperationCanceledException) when (double.IsNaN(0))"""

# E：受限模式的 confined argv 不再替换原启动 argv（上游 confined?.argv ?? argv）。
CONFINED_ARGV = """        IReadOnlyList<string> finalArgv = confined?.Argv ?? argv;"""
CONFINED_ARGV_NOOP = """        IReadOnlyList<string> finalArgv = argv; _ = confined;"""

# 账本记载的历史偶发抖动（非本脚本同因项）：按用户要求补登进 expected，
# 并作为可缺席项不参与“必中”判定，避免无抖动轮因 missed 误判。
FLAKY = {
    "DetachedRunsTests.DrainWaitsForARunTrackedWhileAPriorWaveWasSettling",
}

MUTATIONS = [
    ("M1139-A", PROD, ENFORCEMENT, ENFORCEMENT_NOOP, {T2802} | FLAKY),
    ("M1139-B", PROD, DENIAL, DENIAL_NOOP, {T2802}),
    ("M1139-C", PROD, ENVIRONMENT, ENVIRONMENT_NOOP, {T2806}),
    ("M1139-D", PROD, ABORT, ABORT_NOOP, {T2805}),
    ("M1139-E", LAUNCH, CONFINED_ARGV, CONFINED_ARGV_NOOP,
     {T2802, T2806, T2807, T2808, T2809}),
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
                (LOGDIR / f"mut1139_{label}.log").write_text(output, encoding="utf-8")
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
