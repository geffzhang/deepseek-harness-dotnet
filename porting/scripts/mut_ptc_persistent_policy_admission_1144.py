r"""§1144 变异：C313 持久运行策略准入门与绑定调用 ExecutionContext 保持。

判据：Dsh.Tools.Tests 本刀新增 7 条（PtcPersistentPolicyAdmissionTests T2863–T2869）。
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


SUITE = "PtcPersistentPolicyAdmissionTests"
T2863 = f"{SUITE}.T2863PolicyReleaseAbortsActivePersistentRunAndUnregistersAdmission"
T2864 = f"{SUITE}.T2864WaitsForInvalidatedPolicyProcessesBeforeCreatingKernel"
T2865 = f"{SUITE}.T2865PolicyChangeDuringWaitAbortsWithoutSpawningAnyProcess"
T2866 = f"{SUITE}.T2866DisposalDuringPolicyWaitRejectsAdmissionWithoutCreatingKernel"
T2867 = f"{SUITE}.T2867OneShotWiderPolicyUsesSeparateKernelAndLeavesStandingStateUntouched"
T2868 = f"{SUITE}.T2868BindingCallbacksPreserveCallerAsyncLocalAcrossReusedPersistentEvaluations"
T2869 = f"{SUITE}.T2869RealPolicyProcessesSetSandboxModeCancelsActivePersistentRun"
T2845 = "PtcPersistentKernelHostTests.T2845DisposalAbortsInFlightRunAndUnregistersPolicy"

PROD_RUNTIME = REPO / "src/Dsh.Tools/PtcPersistentRuntime.cs"
PROD_HOST = REPO / "src/Dsh.Tools/PtcPersistentKernelHost.cs"

# A：去掉运行前门的策略登记（上游 index.ts 的 processes.register）。
REGISTER = """        var unregister = _options.Processes.Register(policy, async () =>
        {
            controller.Abort(new InvalidOperationException("sandbox mode changed"));
            await completion.Task.ConfigureAwait(false);
        });"""
REGISTER_NOOP = """        var unregister = (Action)(static () => { });"""

# B：去掉旧策略清理等待（上游 index.ts 的 processes.wait）。
WAIT = """            await _options.Processes.WaitAsync(policy.SessionId).ConfigureAwait(false);"""
WAIT_NOOP = """            await Task.CompletedTask.ConfigureAwait(false);"""

# C：策略变更释放回调不再联动中止本次运行。
ABORT = """            controller.Abort(new InvalidOperationException("sandbox mode changed"));
            await completion.Task.ConfigureAwait(false);"""
ABORT_NOOP = """            _ = controller;
            await completion.Task.ConfigureAwait(false);"""

# D：清理等待之后不再复检卸载状态。
DISPOSED = """            await _options.Processes.WaitAsync(policy.SessionId).ConfigureAwait(false);
            if (_disposed) throw new InvalidOperationException("persistent PTC: run after disposal");"""
DISPOSED_NOOP = """            await _options.Processes.WaitAsync(policy.SessionId).ConfigureAwait(false);
            _ = _disposed;"""

# E：绑定回调不再恢复调用方 ExecutionContext（上游 AsyncLocalStorage 上下文保持）。
CAPTURE = """        var caller = ExecutionContext.Capture();"""
CAPTURE_NOOP = """        ExecutionContext? caller = null;"""

# 账本记载的历史偶发抖动（非本脚本同因项）：按用户要求补登进 expected，
# 并作为可缺席项不参与“必中”判定，避免无抖动轮因 missed 误判。
FLAKY = {
    "DetachedRunsTests.DrainWaitsForARunTrackedWhileAPriorWaveWasSettling",
    "BrowserTerminalTests.KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess",
}

MUTATIONS = [
    ("M1144-A", PROD_RUNTIME, REGISTER, REGISTER_NOOP,
     {T2863, T2864, T2865, T2866, T2867, T2845} | FLAKY),
    ("M1144-B", PROD_RUNTIME, WAIT, WAIT_NOOP, {T2864, T2865, T2866}),
    ("M1144-C", PROD_RUNTIME, ABORT, ABORT_NOOP, {T2863, T2865}),
    ("M1144-D", PROD_RUNTIME, DISPOSED, DISPOSED_NOOP, {T2866}),
    ("M1144-E", PROD_HOST, CAPTURE, CAPTURE_NOOP, {T2868}),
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
                (LOGDIR / f"mut1144_{label}.log").write_text(output, encoding="utf-8")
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
