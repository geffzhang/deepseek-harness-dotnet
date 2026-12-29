r"""§1182 变异：C313 外层输出溢出时保留程序终帧 denied 归因必要子集。

判据：Dsh.Tools.Tests 本刀新增 2 个 test case（T2991、T2992）。
按用户口径只实跑本脚本必要子集。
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

SRC = REPO / "src/Dsh.Tools/PtcHostExecution.cs"
CTRL = REPO / "src/Dsh.Tools/PtcHostControl.cs"

P2779 = "PtcHostFailureTests.T2779KeepsPartialEnforcementSeparateFromSuccessfulProgram"
P2780 = "PtcHostFailureTests.T2780UsesOnlySelectedDenialDialectForProgramError"
P2989 = "PtcHostFailureTests.T2989KeepsSandboxUnavailableSeparateFromProgramDenial"
P2990 = "PtcHostFailureTests.T2990StillMarksDeniedOnWorkerExitWithDenialSignature"
P2991 = "PtcHostFailureTests.T2991RetainsProgramDenialAttributionAcrossOuterOutputOverflow"
P2992 = "PtcHostFailureTests.T2992DoesNotInferDenialFromOverflowDiagnosticAlone"

# A：归因退回外层定稿结论（本刀核心修复反转）。
ATTRIB = """            var attribution = control?.TerminalFailure ?? reported;"""
ATTRIB_REPORTED = """            var attribution = reported;"""

# B：TerminalFailure 直接读外层定稿结论，丢掉程序终帧原始失败。
TERM_FAILURE = """        get { lock (_gate) return _terminalFailure; }"""
TERM_FAILURE_RESULT = """        get { lock (_gate) return Result?.Failure; }"""

# C：Denied 从不置 true。
DENY_BLOCK = """            if (reported?.Kind != PtcFailureKind.SandboxUnavailable &&
                attribution?.Kind != PtcFailureKind.SandboxUnavailable &&
                options.DenialSignatures is { Count: > 0 } signatures &&
                attribution?.Message is { Length: > 0 } text &&
                signatures.Any(signature => text.Contains(signature, StringComparison.OrdinalIgnoreCase)))
            {
                sandbox = sandbox with { Denied = true };
            }"""
DENY_NEVER = """            _ = options.DenialSignatures;"""

# D：Denied 无条件置 true。
DENY_ALWAYS = """            sandbox = sandbox with { Denied = true };"""

# E：去掉 SandboxUnavailable 双守卫。
GUARD = """            if (reported?.Kind != PtcFailureKind.SandboxUnavailable &&
                attribution?.Kind != PtcFailureKind.SandboxUnavailable &&
                options.DenialSignatures is { Count: > 0 } signatures &&"""
GUARD_NOOP = """            if (options.DenialSignatures is { Count: > 0 } signatures &&"""

MUTATIONS = [
    ("M1182-A", SRC, ATTRIB, ATTRIB_REPORTED, {P2991}),
    ("M1182-B", CTRL, TERM_FAILURE, TERM_FAILURE_RESULT, {P2991}),
    ("M1182-C", SRC, DENY_BLOCK, DENY_NEVER, {P2991, P2990, P2780}),
    ("M1182-D", SRC, DENY_BLOCK, DENY_ALWAYS, {P2992, P2989, P2779}),
    ("M1182-E", SRC, GUARD, GUARD_NOOP, {P2989}),
]

FLAKY = {
    "DetachedRunsTests.DrainWaitsForARunTrackedWhileAPriorWaveWasSettling",
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcOsProcessTests.T2799ClassifiesBadUtf8FromRealChildAsProtocolFailure",
    "PtcOsProcessTests.T2791RetainsRealChildLogsAndNativeStderrTailOnFailure",
    "PtcHostExecutionTests.T2939TerminatesProcessTreeBeforePublishingProgramResult",
    "PtcPersistentKernelHostTests.T2886DoesNotDispatchToExitedIdleProcessDuringHandling",
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
    "PtcPersistentKernelHostTests.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
    "BrowserTerminalTests.KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess",
    "BrowserTerminalTests.SharesConcurrentCloseAttemptsAndPermitsRetryAfterTerminationFails",
    "JsonChannelTests.T2615ConsecutiveFramesKeepOrderAndDrainAwaitsReceipts",
    "AcpBridgeHostTests.T414DisposalCancelsOwnPromptBeforeAwaitingDescendantDrain",
}

COLLATERAL: dict[str, set[str]] = {
    "M1182-C": {
        "PtcHostExecutionTests.T2688MarksSandboxDeniedWhenFailureMatchesSignature",
        "PtcHostProcessLauncherTests.T2802PropagatesConfineEvidenceIntoExecutionResult",
    },
    "M1182-D": {
        "PtcHostExecutionTests.T2678SendsBootAfterReadyAndReturnsDecodedCompletionWithLogs",
        "PtcHostFailureTests.T2780UsesOnlySelectedDenialDialectForProgramError",
        "PtcHostProcessLauncherTests.T2801CreateHostedRunsRealChildThroughFullAssembly",
        "PtcOsProcessTests.T2790RunsRealChildProcessThroughInheritedControlChannel",
        "PtcRealNodeProgramTests.T2924RealNodeProgramRunsErasableTypeScriptInResolvedDirectoryWithEmptyEnvironment",
    },
}

FAIL_RE = re.compile(r"^\s+(Dsh\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


def build(target: str) -> tuple[int, str]:
    project, _, _ = TARGETS[target]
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


def run(target: str) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(exe_of(target))], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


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
                (LOGDIR / f"mut1182_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("tools", output)
                verdict = "RED" if actual else "TIMEOUT" if run_code == -1 else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build("tools")
    run_code, output = run("tools") if restore_code == 0 else (1, "")
    baseline_total = total_of(output)
    baseline_reds = reds("tools", output)
    baseline_ok = restore_code == 0 and run_code == 0 and not (baseline_reds - FLAKY)
    print(f"RESTORE tools build={restore_code} run={run_code} baseline_ok={baseline_ok} total={baseline_total} reds={sorted(baseline_reds)}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(output[-800:])
    restore_ok = baseline_ok

    ok = restore_ok
    for label, expected, actual, verdict in rows:
        expected = set(expected) | COLLATERAL.get(label, set()) | FLAKY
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
