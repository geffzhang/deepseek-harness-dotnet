r"""§1101 变异：AcpSession.close 四段 teardown 失败聚合与 session/close 未知会话门。

判据：Dsh.Acp.Tests 659 条中本刀新增的 §1101 判据（AcpSessionTests 6 条、AcpProductionBridgeTests 1 条）
与同步更新的未知会话门判据 T294。
按用户口径只实跑本脚本必要子集，其余既有脚本未跑单列。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SRC_ACP = REPO / "src/Dsh.Acp"
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")

TARGETS = {
    "acp": (
        REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj",
        "Dsh.Acp.Tests",
        659,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def t(target: str, name: str, method: str) -> str:
    return f"{name}.{method}"


SESSION = "AcpSessionTests"
PROD = "AcpProductionBridgeTests"
HANDLERS = "AcpBridgeHandlersTests"

AGGREGATE = t("acp", SESSION, "CloseAggregatesAllFourTeardownStageFailuresInOrder")
SINGLE = t("acp", SESSION, "CloseSingleTeardownFailureIsRethrownVerbatim")
NO_PROMPT = t("acp", SESSION, "CloseWithoutPromptTriggersAutonomousWorkCancellation")
QUEUED_PROMPT = t("acp", SESSION, "CloseWithQueuedInFlightPromptSkipsAutonomousWorkCancellation")
BEFORE_QUEUE = t("acp", SESSION, "CloseWithPromptBeforeMessageQueuedTriggersAutonomousWorkCancellation")
HANDLER_AGGREGATE = t("acp", SESSION, "CloseHandlerWrapsTeardownAggregateOnceAndReleasesSession")
RUNTIME_CLOSE = t("acp", PROD, "RuntimeCloseWaitsAgentIdleThenDrainsDescendantsBeforeDispose")
UNKNOWN_CLOSE = t("acp", HANDLERS, "T294ClosingAnUnknownSessionDoesNotFlush")

ACTIVITY_CATCH = """                catch (Exception error)
                {
                    failures.Add(AcpTeardownFailures.StageFailure(
                        AcpTeardownFailures.ActivityDrainFailurePrefix, error));
                }
"""

SUBAGENT_STAGE = """                // ② 子代理森林排空；失败记 `subagent teardown failed`，不阻断后面两段。
                if (lifecycle.CloseSubagentDrainer is not null)
                {
                    try
                    {
                        await lifecycle.CloseSubagentDrainer(id).ConfigureAwait(false);
                    }
                    catch (Exception error)
                    {
                        failures.Add(AcpTeardownFailures.StageFailure(
                            AcpTeardownFailures.SubagentDrainFailurePrefix, error));
                    }
                }

"""

FLUSH_CATCH = """                    catch (Exception error)
                    {
                        failures.Add(AcpTeardownFailures.StageFailure(
                            AcpTeardownFailures.PersistenceFlushFailurePrefix, error));
                    }
"""

DISPOSE_CATCH = """                catch (Exception error)
                {
                    failures.Add(error);
                }
"""

COMBINE_AGGREGATE = """            _ => new AggregateException(
                AggregatePrefix + string.Join("; ", failures.Select(HarnessErrors.RenderChain)),
                failures),
"""

WHEN_IDLE_BLOCK = """                    if (lifecycle.AgentWhenIdle is not null)
                    {
                        await lifecycle.AgentWhenIdle(id).ConfigureAwait(false);
                    }
"""

UNKNOWN_GATE = """            // §1101：上游 closeSession 先 requireSession(sessionId)：只认桥表里的活跃记录，
            // 未知/已关闭的会话按 invalidParams 拒绝，不去碰 flush。
            if (!registry.Contains(sessionId))
            {
                throw AcpProtocolError.InvalidParams($"unknown session: {sessionId}");
            }

"""

HOST_DRAINER = """        Func<string, Task>? closeSubagentDrainer = descendantDrainer is null
            ? null
            : id => descendantDrainer(new[] { id });
"""

RUNTIME_IDLE = """            agentWhenIdle: id => _agentOf(new SessionId(id))?.WhenIdleAsync() ?? Task.CompletedTask);
"""

MUTATIONS = [
    (
        "M1101-A",
        "acp",
        SRC_ACP / "AcpSession.cs",
        ACTIVITY_CATCH,
        """                catch (Exception)
                {
                    // mutant: 活动排空失败被吞掉，不再记入 failures
                }
""",
        {AGGREGATE, HANDLER_AGGREGATE},
    ),
    (
        "M1101-B",
        "acp",
        SRC_ACP / "AcpSession.cs",
        SUBAGENT_STAGE,
        "",
        {AGGREGATE, HANDLER_AGGREGATE, RUNTIME_CLOSE},
    ),
    (
        "M1101-C",
        "acp",
        SRC_ACP / "AcpSession.cs",
        FLUSH_CATCH,
        """                    catch (Exception error)
                    {
                        failures.Add(error);
                    }
""",
        {
            AGGREGATE,
            SINGLE,
            HANDLER_AGGREGATE,
            t("acp", "AcpBridgeClosedRaceTests", "NewClosedDuringCreateReportsCloseFlushFailureOverConnectionClosed"),
            t("acp", "AcpConfigDiscoveryRollbackTests", "FailedResumeConfigDiscoveryReportsCloseFlushFailureOverDiscoveryError"),
            t("acp", "AcpResumeCwdVerificationTests", "ResumeCwdMismatchReportsCloseFlushFailureOverMismatch"),
            t("acp", SESSION, "CloseSurfaceReportsFlushFailureButStillDisposesAgent"),
        },
    ),
    (
        "M1101-D",
        "acp",
        SRC_ACP / "AcpSession.cs",
        DISPOSE_CATCH,
        """                catch (Exception error)
                {
                    failures.Add(AcpTeardownFailures.StageFailure(
                        AcpTeardownFailures.PersistenceFlushFailurePrefix, error));
                }
""",
        {AGGREGATE, HANDLER_AGGREGATE},
    ),
    (
        "M1101-E",
        "acp",
        SRC_ACP / "AcpTeardownFailures.cs",
        COMBINE_AGGREGATE,
        """            _ => new AggregateException(
                AggregatePrefix + string.Join("; ", failures.Reverse().Select(HarnessErrors.RenderChain)),
                failures.Reverse()),
""",
        {AGGREGATE, HANDLER_AGGREGATE},
    ),
    (
        "M1101-F",
        "acp",
        SRC_ACP / "AcpSession.cs",
        "        if (!cancelledActive || !queued)",
        "        if (!cancelledActive && !queued)",
        {BEFORE_QUEUE},
    ),
    (
        "M1101-G",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        UNKNOWN_GATE,
        "",
        {UNKNOWN_CLOSE},
    ),
    (
        "M1101-H",
        "acp",
        SRC_ACP / "AcpBridgeHost.cs",
        HOST_DRAINER,
        "        Func<string, Task>? closeSubagentDrainer = null;\n",
        {RUNTIME_CLOSE},
    ),
    (
        "M1101-I",
        "acp",
        SRC_ACP / "AcpBridgeRuntime.cs",
        RUNTIME_IDLE,
        "            agentWhenIdle: null);\n",
        {RUNTIME_CLOSE},
    ),
    (
        "M1101-J",
        "acp",
        SRC_ACP / "AcpSession.cs",
        WHEN_IDLE_BLOCK,
        "                    // mutant: 跳过 agent whenIdle 等待\n",
        {AGGREGATE, HANDLER_AGGREGATE, RUNTIME_CLOSE},
    ),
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


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        raw = handle.read()
    newline = "\r\n" if "\r\n" in raw else "\n"
    return raw.replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {p: read(p) for p in {entry[2] for entry in MUTATIONS}}
    for label, _, src, anchor, replacement, _ in MUTATIONS:
        if originals[src][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[src][0].count(anchor)} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, target, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build(target)
                if code != 0:
                    rows.append((label, target, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run(target)
                (LOGDIR / f"mut1101_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(target, output)
                rows.append((label, target, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_ok = True
    touched_targets = sorted({entry[1] for entry in MUTATIONS})
    for target in touched_targets:
        restore_code, restore_out = build(target)
        run_code, output = run(target) if restore_code == 0 else (1, "")
        _, name, total = TARGETS[target]
        baseline_ok = (
            restore_code == 0
            and run_code == 0
            and not reds(target, output)
            and f"Total: {total}," in output
        )
        print(f"RESTORE {target} build={restore_code} run={run_code} baseline_ok={baseline_ok}")
        if not baseline_ok:
            print(restore_out[-800:])
            print(output[-800:])
        restore_ok &= baseline_ok

    ok = restore_ok
    for label, _, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(f"{label}: {verdict} missed={sorted(expected-actual)} extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
