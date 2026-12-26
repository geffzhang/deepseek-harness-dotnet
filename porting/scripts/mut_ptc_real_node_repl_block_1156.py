r"""§1156 变异：C313 真 Node REPL 语句块、错误恢复与同归属者并发门必要子集。

判据：Dsh.Tools.Tests 本刀新增 3 个 test case（PtcRealNodePersistentTests
T2906、T2907、T2908）。按用户口径只实跑本脚本必要子集。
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

SUITE = "PtcRealNodePersistentTests"
NAMES = {
    2906: f"{SUITE}.T2906RealNodeRunsTopLevelAwaitBlocksWithReusableLocalsAndKeepsOuterState",
    2907: f"{SUITE}.T2907RealNodeKeepsMutationsBeforeExceptionAndRecoversAfterSyntaxAndOutputErrors",
    2908: f"{SUITE}.T2908RealNodeRejectsOverlappingOwnerRunsAndPermitsOtherOwners",
}

BUNDLE = REPO / "src/Dsh.Tools/Assets/ptc-runtime-node/persistent-process.js"
CONTROL = REPO / "src/Dsh.Tools/PtcPersistentKernelControl.cs"
HOST = REPO / "src/Dsh.Tools/PtcPersistentKernelHost.cs"
RUNTIME = REPO / "src/Dsh.Tools/PtcPersistentRuntime.cs"

# A：顶层花括号语句块不再以分号前缀消歧。
BLOCK_PREFIX = """\t\t\t\tconst program = stripped.trimStart().startsWith("{") ? `;${stripped}` : stripped;"""
BLOCK_PREFIX_NOOP = """\t\t\t\tconst program = stripped;"""

# B：无损 JSON 检查放弃，函数等不可序列化完成值不再报 invalid-output。
LOSSLESS = """\tif (snapshot === void 0) return prepareFailure("invalid-output", "program completion must be lossless JSON", remainingOutputBytes, maxOutputBytes);"""
LOSSLESS_NOOP = """\tif (snapshot === void 0) return {};"""

# C：REPL 输出写入的异常文本不再结算当前求值。
OUTPUT_ERROR = """\t\tif (current?.active && message) current.finish(prepareException(message, current.logs.remainingOutputBytes(), current.maxOutputBytes));"""
OUTPUT_ERROR_NOOP = """\t\tif (current?.active && message) void message;"""

# D：同时拆掉宿主与状态机两层同归属者并发门。
HOST_RUNNING = """        if (_running)
        {
            throw new InvalidOperationException("persistent PTC does not accept concurrent runs for one state owner");
        }"""
HOST_RUNNING_NOOP = """        _ = _running;"""
CONTROL_ACTIVE = """        if (_active is not null)
        {
            throw new InvalidOperationException("persistent PTC does not accept concurrent runs for one state owner");
        }"""
CONTROL_ACTIVE_NOOP = """        _ = _active;"""

# E：外层归属者映射不再复用已有内核。
OWNER_LOOKUP = """            lock (_gate)
            {
                _owners.TryGetValue(owner, out entry);
            }"""
OWNER_LOOKUP_NOOP = """            lock (_gate)
            {
                entry = null;
            }"""

COLLATERAL_E = {
    "PtcPersistentKernelHostTests.T2836CreateHostedRetainsStateAcrossEvaluationsInOneProcess",
    "PtcPersistentKernelHostTests.T2844RejectsConcurrentRunsForOneOwner",
    "PtcPersistentKernelHostTests.T2876RetriesProcessObservationBeforeReleasingOwnerAfterCleanupFailure",
    "PtcPersistentKernelHostTests.T2886DoesNotDispatchToExitedIdleProcessDuringHandling",
    "PtcPersistentKernelHostTests.T2887KeepsIdleCrashCleanupTrackedThrough",
    "PtcPersistentPolicyAdmissionTests.T2867OneShotWiderPolicyUsesSeparateKernelAndLeavesStandingStateUntouched",
    "PtcPersistentRuntimeTests.T2814RetainsOneKernelPerOwnerAcrossEvaluations",
    "PtcPersistentRuntimeTests.T2815IsolatesOwnersAndDropsOwnerlessKernels",
    "PtcPersistentRuntimeTests.T2817RejectsOverlappingRunsForOneOwnerAndPermitsOtherOwners",
    "PtcPersistentRuntimeTests.T2818RejectsRunWhileCleanupPending",
    "PtcPersistentRuntimeTests.T2819RejectsPolicyChangeForRetainedOwner",
    "PtcPersistentRuntimeTests.T2877ParseOutputOverflowReservesOwnerUntilReleaseCompletes",
    "PtcPersistentRuntimeTests.T2879ParseExceptionWithinBudgetLeavesOwnerRetained",
    "PtcRealNodePersistentTests.T2890RealNodeRetainsVariablesAndCapturesConsoleLogsAcrossEvaluations",
    "PtcRealNodePersistentTests.T2891RealNodeCallsBindingsAndKeepsCallerAsyncLocalAcrossEvaluations",
    "PtcRealNodePersistentTests.T2893RealNodeExceptionKeepsEarlierMutationsAndNextRunAlive",
    "PtcRealNodePersistentTests.T2903RealNodeRetainsDeclarationsClosuresObjectIdentityAndImports",
    "PtcRealNodePersistentTests.T2904RealNodeRetainsImplicitGlobalsAndIsolatesLateCallbackException",
    "PtcRealNodePersistentTests.T2905RealNodeUsesCurrentHostBindingsThroughSavedFunctionReferences",
    "PtcRealNodePersistentTests.T2906RealNodeRunsTopLevelAwaitBlocksWithReusableLocalsAndKeepsOuterState",
    "PtcRealNodePersistentTests.T2907RealNodeKeepsMutationsBeforeExceptionAndRecoversAfterSyntaxAndOutputErrors",
}

# 首轮未写入 expected、按用户要求补登的既有偶发串扰；作为可缺席项，
# 不参与“必中”判定，避免无抖动轮因 missed 误判。
FLAKY_A = {
    "BrowserTerminalTests.KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess",
}
FLAKY_E = {
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
}

MUTATIONS = [
    ("M1156-A", [(BUNDLE, BLOCK_PREFIX, BLOCK_PREFIX_NOOP)], {NAMES[2906]} | FLAKY_A),
    ("M1156-B", [(BUNDLE, LOSSLESS, LOSSLESS_NOOP)], {NAMES[2907]}),
    ("M1156-C", [(BUNDLE, OUTPUT_ERROR, OUTPUT_ERROR_NOOP)],
     {NAMES[2907], "PtcRealNodePersistentTests.T2893RealNodeExceptionKeepsEarlierMutationsAndNextRunAlive"}),
    ("M1156-D", [(HOST, HOST_RUNNING, HOST_RUNNING_NOOP),
                 (CONTROL, CONTROL_ACTIVE, CONTROL_ACTIVE_NOOP)],
     {NAMES[2908], "PtcPersistentKernelHostTests.T2844RejectsConcurrentRunsForOneOwner"}),
    ("M1156-E", [(RUNTIME, OWNER_LOOKUP, OWNER_LOOKUP_NOOP)],
     {NAMES[2908]} | COLLATERAL_E | FLAKY_E),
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
    originals = {p: read(p) for _, pairs, _ in MUTATIONS for p, _, _ in pairs}
    for label, pairs, _ in MUTATIONS:
        for src, anchor, replacement in pairs:
            if originals[src][0].count(anchor) != 1 or anchor == replacement:
                print(f"ANCHOR {label}: hits={originals[src][0].count(anchor)} noop={anchor == replacement}")
                return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, pairs, expected in MUTATIONS:
            if only and label not in only:
                continue
            for path, anchor, replacement in pairs:
                original, newline = originals[path]
                write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build("tools")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("tools")
                (LOGDIR / f"mut1156_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("tools", output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                for path, _, _ in pairs:
                    original, newline = originals[path]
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
        required = expected - FLAKY_A - FLAKY_E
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
