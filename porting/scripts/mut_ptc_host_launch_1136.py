r"""§1136 变异：C313 宿主侧启动装配 PtcHostLaunch 与 runner 失败归因。

判据：Dsh.Tools.Tests 本刀新增的 11 条（PtcHostLaunchTests T2768–T2778）。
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


SUITE = "PtcHostLaunchTests"
T2768 = f"{SUITE}.T2768ResolvesNodeScriptArgvWithHeapFlagAndExplicitBootstrap"
T2769 = f"{SUITE}.T2769MapsHostBootstrapWhenUnspecifiedAndFailsClosedWhenUnavailable"
T2770 = f"{SUITE}.T2770ResolvesEmbeddedLaunchWithoutHeapFlagAndSetsPackagedEnvironment"
T2771 = f"{SUITE}.T2771ScrubsStartupPathsAndElectronSelectorWhileKeepingAmbientKeys"
T2772 = f"{SUITE}.T2772ConfinesArgvAndCarriesEnforcementAndEvidence"
T2773 = f"{SUITE}.T2773SkipsConfineInDangerFullAccess"
T2774 = f"{SUITE}.T2774RejectsRequiredSandboxWithoutAllocatingAProcess"
T2775 = f"{SUITE}.T2775PropagatesExecutableLookupFailureAndCancellation"
T2776 = f"{SUITE}.T2776ComposesWithHostExecutionToRunBootToDone"
T2777 = f"{SUITE}.T2777AttributesFatalRunnerStderrToSandboxUnavailable"
T2778 = f"{SUITE}.T2778AttributesConfinedRunnerSpawnFailureOnlyWithRunnerEvidence"

PROD = REPO / "src/Dsh.Tools/PtcHostLaunch.cs"
EXEC = REPO / "src/Dsh.Tools/PtcHostExecution.cs"

# A：node-script 不再注入 V8 堆上限参数。
HEAP_FLAG = """        if (!packaged) arguments.Add(heapFlag);"""
HEAP_FLAG_NOOP = """        if (!packaged && double.IsNaN(0)) arguments.Add(heapFlag);"""

# B：环境清洗不再排除原生启动路径与 Electron 选择器。
SCRUB = """                if (PtcChildProcess.StartupEnvironmentNames.Contains(upper, StringComparer.Ordinal) ||
                    upper == ElectronRunAsNode)
                {
                    continue;
                }
                env[key] = null;"""
SCRUB_NOOP = """                env[key] = null; _ = upper;"""

# C：embedded 载体不叠加 DSH_PTC_RUNTIME_NODE 与 NODE_OPTIONS。
PACKAGED_ENV = """            env[PackagedRuntimeFlag] = "1";
            env["NODE_OPTIONS"] = heapFlag;"""
PACKAGED_ENV_NOOP = """            _ = PackagedRuntimeFlag; _ = heapFlag;"""

# D：受限模式整体跳过 confine 与缺失沙箱拒绝。
CONFINE_GATE = """        if (policy.Mode != SandboxMode.DangerFullAccess)"""
CONFINE_GATE_NOOP = """        if (policy.Mode != SandboxMode.DangerFullAccess && double.IsNaN(0))"""

# E：退出时不再按 runner 致命签名归因 sandbox-unavailable。
RUNNER_FATAL = """                SandboxDiagnostics.ClassifyRunnerFailure(exitCode, tail, rules) is { } fatal)"""
RUNNER_FATAL_NOOP = """                double.IsNaN(0) && SandboxDiagnostics.ClassifyRunnerFailure(exitCode, tail, rules) is { } fatal)"""

# 按用户要求补登的历史偶发全名（非本变异同因项）：并入 expected 后作为可缺席项，
# 不参与“必中”判定，避免无抖动轮因 missed 误判、有抖动轮因 extra 误判。
FLAKY_A = {
    "BrowserTerminalTests.KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess",
}
FLAKY_C = {
    "BrowserTerminalTests.SharesConcurrentCloseAttemptsAndPermitsRetryAfterTerminationFails",
}
FLAKY = FLAKY_A | FLAKY_C

MUTATIONS = [
    # §1152/§1162 后新增的真 Node 判据同样断言 heapFlag 装配，属同因 collateral 按实测定稿。
    ("M1136-A", PROD, HEAP_FLAG, HEAP_FLAG_NOOP,
     {T2768, T2769, T2772,
      "PtcRealNodePersistentTests.T2898RealNodeAssetsAndBootstrapArgsResolveVerbatimUpstreamExecutionBody",
      "PtcRealNodeProgramTests.T2940RealNodeProgramAppliesConfiguredV8OldGenerationCeiling"} | FLAKY_A),
    ("M1136-B", PROD, SCRUB, SCRUB_NOOP, {T2771}),
    ("M1136-C", PROD, PACKAGED_ENV, PACKAGED_ENV_NOOP, {T2770} | FLAKY_C),
    ("M1136-D", PROD, CONFINE_GATE, CONFINE_GATE_NOOP, {T2772, T2774}),
    ("M1136-E", EXEC, RUNNER_FATAL, RUNNER_FATAL_NOOP, {T2777}),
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
                (LOGDIR / f"mut1136_{label}.log").write_text(output, encoding="utf-8")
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
