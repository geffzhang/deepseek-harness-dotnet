r"""§1187 变异：C313 启动配置远端 bootstrap 绝对路径判据的必要子集。

判据：Dsh.Tools.Tests 本刀新增 9 个 test case（T3007 三行 Theory、
T3008 五行 Theory、T3009），对齐上游 launch.ts:26 的 node:path isAbsolute。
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
    ),
}

LAUNCH = REPO / "src/Dsh.Tools/PtcLaunch.cs"

T2643 = "PtcLaunchTests.T2643UsesExplicitInstalledBootstrapWithoutMappingHostFile"
T2646 = "PtcLaunchTests.T2646ResolvesLocalCarrierOnceWhilePreservingExplicitRemoteScriptChoice"
T2647 = "PtcLaunchTests.T2647RequiresScriptLaunchForPersistentProcessesAndSelectsTheirBootstrap"
T2648 = "PtcLaunchTests.T2648RejectsEmptyExecutableForBothLaunchKinds"
T3007 = "PtcLaunchTests.T3007RejectsDriveRelativeBootstrapPaths"
T3008 = "PtcLaunchTests.T3008AcceptsAbsoluteBootstrapPathsIncludingRootRelative"
T3009 = "PtcLaunchTests.T3009ValidateConfigRejectsDriveRelativeLaunch"

# A：不做 drive-relative 拒绝（退回 Path.IsPathRooted 的生产落差）。
DRIVE_GUARD = """        return !(path.Length >= 2 && path[1] == ':' &&
                 (path.Length == 2 || path[2] is not ('\\\\' or '/')));"""
DRIVE_GUARD_NOOP = """        return true;"""

# B：改用 Path.IsPathFullyQualified，误拒 win32 root-relative 路径。
ROOT_GUARD = """        if (!Path.IsPathRooted(path)) return false;"""
ROOT_GUARD_FULLY = """        if (!Path.IsPathFullyQualified(path)) return false;"""

# C：不校验空 executable。
EXE_GUARD = """        if (launch.Executable.Length == 0)
        {
            throw new ArgumentException("ptc-runtime-node: launch.executable must be non-empty", nameof(config));
        }
"""
EXE_GUARD_NOOP = ""

# D：ValidateConfig 不校验 launch 配置。
VALIDATE_LAUNCH = """        if (config.Launch is not null) ResolveLaunch(config.Launch, isPackaged: false, hostExecutable: string.Empty);"""
VALIDATE_LAUNCH_NOOP = ""

# E：drive-relative 判定漏掉裸盘符 "C:" 的长度二边界。
DRIVE_LENGTH = """        return !(path.Length >= 2 && path[1] == ':' &&"""
DRIVE_LENGTH_DROP = """        return !(path.Length > 2 && path[1] == ':' &&"""

MUTATIONS = [
    ("M1187-A", LAUNCH, DRIVE_GUARD, DRIVE_GUARD_NOOP, {"tools": {T3007, T3009}}),
    ("M1187-B", LAUNCH, ROOT_GUARD, ROOT_GUARD_FULLY, {"tools": {T3008}}),
    ("M1187-C", LAUNCH, EXE_GUARD, EXE_GUARD_NOOP, {"tools": {T2648}}),
    ("M1187-D", LAUNCH, VALIDATE_LAUNCH, VALIDATE_LAUNCH_NOOP, {"tools": {T3009}}),
    ("M1187-E", LAUNCH, DRIVE_LENGTH, DRIVE_LENGTH_DROP, {"tools": {T3007}}),
]

FLAKY = {
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcOsProcessTests.T2799ClassifiesBadUtf8FromRealChildAsProtocolFailure",
    "PtcOsProcessTests.T2791RetainsRealChildLogsAndNativeStderrTailOnFailure",
    "PtcPersistentKernelHostTests.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
}

T2901 = "PtcRealNodeProtocolTests.T2901RejectsInvalidResolvedInputsAndDeploymentBounds"
COLLATERAL: dict[str, dict[str, set[str]]] = {
    "M1187-B": {
        "tools": {
            "PtcHostLaunchTests.T2768ResolvesNodeScriptArgvWithHeapFlagAndExplicitBootstrap",
            "PtcHostLaunchTests.T2772ConfinesArgvAndCarriesEnforcementAndEvidence",
            "PtcHostLaunchTests.T2773SkipsConfineInDangerFullAccess",
            "PtcHostLaunchTests.T2774RejectsRequiredSandboxWithoutAllocatingAProcess",
            "PtcHostLaunchTests.T2775PropagatesExecutableLookupFailureAndCancellation",
            "PtcHostLaunchTests.T2776ComposesWithHostExecutionToRunBootToDone",
            T2646,
            "PtcLaunchTests.T2649RejectsRelativeBootstrapPathButAcceptsAbsolute",
            "PtcLaunchTests.T2652AcceptsDefaultsAndBoundaryLimits",
        },
    },
    "M1187-C": {"tools": {T2901}},
    "M1187-D": {"tools": {T2901}},
}

FAIL_RE = re.compile(r"^\s+(Dsh\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


def build(target: str) -> tuple[int, str]:
    project, _ = TARGETS[target]
    cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore",
           "-nodeReuse:false", "-p:UseSharedCompilation=false"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(
        cmd, cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def exe_of(target: str) -> Path:
    _, name = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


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
    _, name = TARGETS[target]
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
            actual: dict[str, set[str]] = {}
            build_fail = False
            try:
                for target in TARGETS:
                    code, out = build(target)
                    if code != 0:
                        rows.append((label, expected, actual, "BUILD-FAIL"))
                        print(f"{label} {target} BUILD-FAIL\n{out[-1200:]}")
                        build_fail = True
                        break
                    run_code, output = run(target)
                    (LOGDIR / f"mut1187_{label}_{target}.log").write_text(output, encoding="utf-8")
                    actual[target] = reds(target, output)
                if build_fail:
                    continue
                verdict = "RED" if any(actual.values()) else "GREEN"
                rows.append((label, expected, actual, verdict))
                for target in TARGETS:
                    print(f"{label} {target} actual={sorted(actual[target])} expected={sorted(expected[target])}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_ok = True
    for target in TARGETS:
        restore_code, restore_out = build(target)
        run_code, output = run(target) if restore_code == 0 else (1, "")
        baseline_total = total_of(output)
        baseline_reds = reds(target, output)
        ok = restore_code == 0 and run_code == 0 and not (baseline_reds - FLAKY)
        restore_ok &= ok
        print(f"RESTORE {target} build={restore_code} run={run_code} baseline_ok={ok} total={baseline_total} reds={sorted(baseline_reds)}")
        if not ok:
            print(restore_out[-800:])
            print(output[-800:])

    ok = restore_ok
    for label, expected, actual, verdict in rows:
        if verdict == "BUILD-FAIL":
            ok = False
            print(f"{label}: BUILD-FAIL NOT-DISCRIMINATING")
            continue
        all_ok = True
        for target in TARGETS:
            exp = set(expected.get(target, set())) | COLLATERAL.get(label, {}).get(target, set()) | FLAKY
            required = exp - FLAKY
            missed = required - actual.get(target, set())
            extra = actual.get(target, set()) - exp
            good = verdict == "RED" and not missed and not extra
            all_ok &= good
            print(f"{label} {target}: {verdict} missed={sorted(missed)} extra={sorted(extra)} {'OK' if good else 'NOT-DISCRIMINATING'}")
        ok &= all_ok
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
