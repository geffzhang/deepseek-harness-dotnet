r"""§1161 变异：C313 真 Node 单次进程可擦除 TS/目录环境、绑定拒绝、原生输出、程序失败、无序输出与输出上限必要子集。

判据：Dsh.Tools.Tests 本刀新增 6 个方法 / 7 个 test case（PtcRealNodeProgramTests
T2924–T2929）。按用户口径只实跑本脚本必要子集。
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

SUITE = "PtcRealNodeProgramTests"
NAMES = {
    2924: f"{SUITE}.T2924RealNodeProgramRunsErasableTypeScriptInResolvedDirectoryWithEmptyEnvironment",
    2925: f"{SUITE}.T2925RealNodeProgramReturnsBindingValuesAndPreservesTypedRejection",
    2926: f"{SUITE}.T2926RealNodeProgramKeepsRawNativeStdoutAndStderrSeparateFromControlFrames",
    2927: f"{SUITE}.T2927RealNodeProgramReportsFailureForThrownErrorAndNonErasableSyntax",
    2928: f"{SUITE}.T2928RealNodeProgramRejectsLossyProgramOutput",
    2929: f"{SUITE}.T2929RealNodeProgramEnforcesCombinedOutputCap",
    2930: "PtcNativeOutputTests.T2930HostExecutionRetainsNativeOutputArrivingDuringTerminationDrain",
    2931: "PtcNativeOutputTests.T2931HostExecutionTurnsOverflowDuringTerminationDrainIntoOutputLimit",
    2932: "PtcHostControlTests.T2932SerializesConcurrentRawAdmissionsWithoutLosingLogs",
}
# 已知偶发项：可缺席、复现也不计 extra。
FLAKY = {
    "PtcPersistentKernelHostTests.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
    "BrowserTerminalTests.KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess",
    "BrowserTerminalTests.SharesConcurrentCloseAttemptsAndPermitsRetryAfterTerminationFails",
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcPersistentProcessTests.T2861InteroperatesWithHostPersistentKernelControlEndToEnd",
    "PtcOsProcessTests.T2791RetainsRealChildLogsAndNativeStderrTailOnFailure",
    "DetachedRunsTests.DrainWaitsForARunTrackedWhileAPriorWaveWasSettling",
}
# 同因 collateral（按实测定稿）
COLLATERAL: dict[str, set[str]] = {
    "M1161-A": {"PtcHostLaunchTests.T2768ResolvesNodeScriptArgvWithHeapFlagAndExplicitBootstrap"},
    "M1161-B": {"NodePtcRuntimeTests.T2693PassesBootDataNamespacesAndBindingsToExecutor"},
    "M1161-C": {
        "PtcHostExecutionTests.T2678SendsBootAfterReadyAndReturnsDecodedCompletionWithLogs",
        "PtcHostExecutionTests.T2681TurnsOuterOutputOverflowIntoBoundedOutputLimit",
        "PtcNativeOutputTests.T2764HostExecutionFlushesIncompleteNativeOutputOnEnd",
        "PtcNativeOutputTests.T2767HostExecutionKeepsFittingNativeOutputPrefixOnOverflow",
        "PtcNativeOutputTests.T2930HostExecutionRetainsNativeOutputArrivingDuringTerminationDrain",
        "PtcNativeOutputTests.T2931HostExecutionTurnsOverflowDuringTerminationDrainIntoOutputLimit",
    },
    "M1161-D": {
        "PtcHostExecutionTests.T2688MarksSandboxDeniedWhenFailureMatchesSignature",
        "PtcHostFailureTests.T2780UsesOnlySelectedDenialDialectForProgramError",
        "PtcHostProcessLauncherTests.T2802PropagatesConfineEvidenceIntoExecutionResult",
    },
    "M1161-E": {"PtcHostExecutionTests.T2680PropagatesProgramReportedInvalidOutputAndStillTerminatesProcess"},
    "M1161-F": {
        "PtcHostExecutionTests.T2681TurnsOuterOutputOverflowIntoBoundedOutputLimit",
        "PtcHostFailureTests.T2787FailsWhenFrameBudgetCannotCarryBootstrapData",
        "PtcNativeOutputTests.T2767HostExecutionKeepsFittingNativeOutputPrefixOnOverflow",
        "PtcNativeOutputTests.T2931HostExecutionTurnsOverflowDuringTerminationDrainIntoOutputLimit",
    },
    "M1161-G": {
        "PtcHostControlTests.T2660ReturnsNonLosslessBindingResolutionAsProgramVisibleFailure",
        "PtcHostControlTests.T2664ReplyToBindingMapsMissingThrownAndLosslessResolutions",
        "PtcPersistentKernelControlTests.T2829RoundTripsBindingRepliesWithLosslessWire",
    },
}

LAUNCH = REPO / "src/Dsh.Tools/PtcHostLaunch.cs"
RUNTIME = REPO / "src/Dsh.Tools/NodePtcRuntime.cs"
EXECUTION = REPO / "src/Dsh.Tools/PtcHostExecution.cs"
CONTROL = REPO / "src/Dsh.Tools/PtcHostControl.cs"

# A：启动规格不再采用解析后的工作目录（退回宿主当前目录）。
CWD_SPEC = """            finalArgv.Skip(1).ToArray(),
            options.Cwd,
            environment,"""
CWD_SPEC_NOOP = """            finalArgv.Skip(1).ToArray(),
            Environment.CurrentDirectory,
            environment,"""

# B：绑定命名空间描述符不再携带 errorClass 契约（类型化拒绝退化为普通 Error）。
ERROR_CLASS = """            if (ns.ErrorClass is { } errorClass)
            {
                descriptor["errorClass"] = new PtcJsonObject(new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
                {
                    ["name"] = new PtcJsonString(errorClass.Name),
                    ["memberNameProperty"] = new PtcJsonString(errorClass.MemberNameProperty),
                });
            }"""
ERROR_CLASS_NOOP = """            if (ns.ErrorClass is { } errorClass)
            {
                _ = errorClass;
            }"""

# C：原生 stdout/stderr 解码结果不再进入外层输出账本。
NATIVE_ADMIT = """            nativeOutput = new PtcNativeOutput(launched, new PtcNativeOutputOptions(
                maxOutputBytes,
                controllerForChannel.Admit,"""
NATIVE_ADMIT_NOOP = """            nativeOutput = new PtcNativeOutput(launched, new PtcNativeOutputOptions(
                maxOutputBytes,
                _ => { },"""

# D：程序异常被误映射为协议失败。
EXCEPTION_KIND = """                "exception" => PtcFailureKind.Exception,"""
EXCEPTION_KIND_NOOP = """                "exception" => PtcFailureKind.Protocol,"""

# E：无序输出（lossy）失败被误映射为程序异常。
INVALID_OUTPUT_KIND = """                "invalid-output" => PtcFailureKind.InvalidOutput,"""
INVALID_OUTPUT_KIND_NOOP = """                "invalid-output" => PtcFailureKind.Exception,"""

# F：宿主控制机的输出预算误用消息预算（输出上限不再触发）。
OUTPUT_BUDGET = """                    checked((int)options.Config.MaxPendingCalls),
                    maxMessageBytes,
                    maxOutputBytes,"""
OUTPUT_BUDGET_NOOP = """                    checked((int)options.Config.MaxPendingCalls),
                    maxMessageBytes,
                    maxMessageBytes,"""

# G：绑定异常回复丢掉了原始错误消息。
BINDING_MESSAGE = """                ("message", new PtcJsonString(error.Message)));"""
BINDING_MESSAGE_NOOP = """                ("message", new PtcJsonString("binding failed: " + error.GetType().Name)));"""

# H：排空收口后不再重定稿（排空期间到达的原始输出不进入最终结果）。
RECALCULATE = """            control?.RecalculateResult();
            var report = control?.Result;"""
RECALCULATE_NOOP = """            var report = control?.Result;"""

# I：排空期间溢出的触发文本被丢弃（output-limit 诊断失去保留前缀）。
DRAIN_OVERFLOW_TEXT = """        if (Settled)
        {
            // 排空期间到达的原始输出触发外层溢出：记下触发文本，由 RecalculateResult 重定为 output-limit。
            if (overflowText is not null) _overflowText = overflowText;
            return;
        }"""
DRAIN_OVERFLOW_TEXT_NOOP = """        if (Settled)
        {
            return;
        }"""

# J：定稿时立即摘除原始输出监听（排空期间的字节不再被接纳）。
DRAIN_LISTENERS = """            settled = true;
            // 原始 stdout/stderr 监听保留到终止排空收口后再摘除：排空期间到达的字节仍进入输出账本，
            // 由 CompleteAsync 的 RecalculateResult 纳入最终结果（上游 finish 先 await stop() 再定稿）。
            channel?.Close();"""
DRAIN_LISTENERS_NOOP = """            settled = true;
            nativeOutput?.Dispose();
            nativeOutput = null;
            channel?.Close();"""

# K：并发到达的原始输出接纳不再串行（两泵线程并发写同一日志表与账本）。
ADMIT_LOCK = """        lock (_gate)
        {
            if (_outputOverflow) return;
            if (!_ledger.Admit(text, _logs))
            {
                _outputOverflow = true;
                Finish(new PtcRunFailure(PtcFailureKind.OutputLimit,
                    $"outer output exceeded {_options.MaxOutputBytes} bytes"), null, false, overflowText: text);
            }
        }"""
ADMIT_LOCK_NOOP = """        {
            if (_outputOverflow) return;
            if (!_ledger.Admit(text, _logs))
            {
                _outputOverflow = true;
                Finish(new PtcRunFailure(PtcFailureKind.OutputLimit,
                    $"outer output exceeded {_options.MaxOutputBytes} bytes"), null, false, overflowText: text);
            }
        }"""

MUTATIONS = [
    ("M1161-A", LAUNCH, CWD_SPEC, CWD_SPEC_NOOP, {NAMES[2924]}),
    ("M1161-B", RUNTIME, ERROR_CLASS, ERROR_CLASS_NOOP, {NAMES[2925]}),
    ("M1161-C", EXECUTION, NATIVE_ADMIT, NATIVE_ADMIT_NOOP, {NAMES[2926]}),
    ("M1161-D", CONTROL, EXCEPTION_KIND, EXCEPTION_KIND_NOOP, {NAMES[2927]}),
    ("M1161-E", CONTROL, INVALID_OUTPUT_KIND, INVALID_OUTPUT_KIND_NOOP, {NAMES[2928]}),
    ("M1161-F", EXECUTION, OUTPUT_BUDGET, OUTPUT_BUDGET_NOOP, {NAMES[2929]}),
    ("M1161-G", CONTROL, BINDING_MESSAGE, BINDING_MESSAGE_NOOP, {NAMES[2925]}),
    ("M1161-H", EXECUTION, RECALCULATE, RECALCULATE_NOOP, {NAMES[2931]}),
    ("M1161-I", CONTROL, DRAIN_OVERFLOW_TEXT, DRAIN_OVERFLOW_TEXT_NOOP, {NAMES[2931]}),
    ("M1161-J", EXECUTION, DRAIN_LISTENERS, DRAIN_LISTENERS_NOOP, {NAMES[2930], NAMES[2931]}),
    ("M1161-K", CONTROL, ADMIT_LOCK, ADMIT_LOCK_NOOP, {NAMES[2932]}),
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
            encoding="utf-8", errors="replace", timeout=300,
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
    originals = {p: read(p) for _, p, _, _, _ in MUTATIONS}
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
                (LOGDIR / f"mut1161_{label}.log").write_text(output, encoding="utf-8")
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
