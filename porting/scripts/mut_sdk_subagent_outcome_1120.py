r"""§1120 变异：N037 SDK 子代理安全诊断与终局映射。

判据：Dsh.AgentLoop.Tests 本刀新增的 5 条（SdkSubagentOutcomeTests）。
按用户口径只实跑本脚本必要子集，其余既有 AgentLoop/SDK 脚本未跑单列。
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
    "loop": (
        REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj",
        "Dsh.AgentLoop.Tests",
        None,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


SUITE = "SdkSubagentOutcomeTests"
T2605 = f"{SUITE}.T2605KnownTurnEndReasonsMapOnceWithoutLeakingRawErrors"
T2606 = f"{SUITE}.T2606AbsentOrUnknownTerminalReasonMapsToFixedSafeDiagnostic"
T2607 = f"{SUITE}.T2607FailureDiagnosticExposesOnlyProviderStageAndCategoryAndPreservesCause"
T2608 = f"{SUITE}.T2608ClassificationUsesOnlyExceptionTypesNotMessages"
T2609 = f"{SUITE}.T2609EveryFailureDiagnosticIsBuiltFromTheSameFixedVocabulary"

PROD = REPO / "src/Dsh.AgentLoop/SdkSubagentOutcome.cs"

# A：把原始 cause.Message 拼进模型可见诊断（安全诊断失效）。
BASE_MSG = """        : base("subagent-dsh-sdk: " + FailureDiagnostic(stage, category), cause)
"""
LEAK_MSG = """        : base("subagent-dsh-sdk: " + FailureDiagnostic(stage, category) + ": " + cause.Message, cause)
"""

# B：分类丢掉 TransportClosedException 分支。
TRANSPORT_ARM = """            SdkTransportClosedException => SdkFailureCategory.Transport,
"""
NO_TRANSPORT_ARM = ""

# C：分类丢掉 JsonRpcResponseError 分支。
RPC_ARM = """            SdkProtocolException or JsonRpcResponseError => SdkFailureCategory.Protocol,
"""
NO_RPC_ARM = """            SdkProtocolException => SdkFailureCategory.Protocol,
"""

# D：ErrorTurnEnd 不再带 child-error 安全诊断。
ERROR_ARM = """        ErrorTurnEnd => new(
            SubagentStopReason.Error,
            SdkSubagentFailure.FailureDiagnostic(
                SdkFailureStage.SessionRun, SdkFailureCategory.ChildError)),
"""
PLAIN_ERROR_ARM = """        ErrorTurnEnd => new(SubagentStopReason.Error, null),
"""

# E：DisposedAgentCancel 不再单独映射，退成普通 aborted。
DISPOSED_ARM = """        AbortedTurnEnd { Reason: DisposedAgentCancel } => new(
            SubagentStopReason.Aborted,
            SdkSubagentFailure.FailureDiagnostic(
                SdkFailureStage.SessionRun, SdkFailureCategory.ChildDisposed)),
"""
NO_DISPOSED_ARM = ""

MUTATIONS = [
    ("M1120-A", PROD, BASE_MSG, LEAK_MSG, {T2607, T2608, T2609}),
    ("M1120-B", PROD, TRANSPORT_ARM, NO_TRANSPORT_ARM, {T2608, T2609}),
    ("M1120-C", PROD, RPC_ARM, NO_RPC_ARM, {T2608}),
    ("M1120-D", PROD, ERROR_ARM, PLAIN_ERROR_ARM, {T2605}),
    ("M1120-E", PROD, DISPOSED_ARM, NO_DISPOSED_ARM, {T2605}),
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
                code, out = build("loop")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("loop")
                (LOGDIR / f"mut1120_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("loop", output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build("loop")
    run_code, output = run("loop") if restore_code == 0 else (1, "")
    baseline_total = total_of(output)
    baseline_ok = restore_code == 0 and run_code == 0 and not reds("loop", output)
    print(f"RESTORE loop build={restore_code} run={run_code} baseline_ok={baseline_ok} total={baseline_total}")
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
