"""§426 定向变异：证明「放行 / deny / pre 抛错」三档组合判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.AgentLoop.Tests.exe`（544 条）/ `[FAIL]` 未映射全名计入 `extra` /
每轮双跑 exe 取红单交集（§252）+ 一次 TIMEOUT 自愈重跑（§261）。

⚠️ 只改 `src/Dsh.Tools` 下两个文件与 `src/Dsh.AgentLoop/ToolCallScheduler.cs`，
落在**三条不同的接缝**上：`PrepareExecutionAsync` 的 deny 分支与 pre 瀑布 catch、
`ToolOutcomes.Failure` 的失败消息/身份、调度器的 `AppendToolResult`。
⚠️ M1／M4 是「谁进 post-execute」这条规则的两个互补方向：
M1 让 deny 也跳过 post、M4 让 pre 抛错也进 post，是最窄的一对。
M2／M3 只碰 deny 的结构化身份／理由；M5～M7 是宽变异，
按 §198 由实测红单逐位补进 `expected`、不收窄。

用法：python porting/scripts/mut_pre_execute_denial_order.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "tools": REPO / "src/Dsh.Tools/ToolRuntime.cs",
    "outcomes": REPO / "src/Dsh.Tools/ToolOutcomes.cs",
    "scheduler": REPO / "src/Dsh.AgentLoop/ToolCallScheduler.cs",
}
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T116": "PreExecuteDenialOrderTests.DenyAndPreErrorStopDispatchButKeepAllThreeResultsInModelOrder",
    "T117": "PreExecuteDenialOrderTests.ADenyCarriesItsStructuredErrorWhileAPreErrorDoesNot",
    "T118": "PreExecuteDenialOrderTests.TheTurnSettlesAndTheModelSeesAllThreeOutcomes",
}
BY_FULL = {"Dsh.AgentLoop.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.AgentLoop\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE = {
    "Dsh.AgentLoop.Tests.ConfiguredStartFailureEdgesTests.SuppressesAConfiguredResumeFailureThatLandsAfterTeardown",
    "Dsh.AgentLoop.Tests.RequestErrorActionShapeTests.RetryAndNoRetryAreConcreteRecordsThatSurviveTheObjectBoundary",
    "Dsh.AgentLoop.Tests.RequestErrorActionShapeTests.TheWaterfallTurnsAbsenceAndWrongShapesIntoNamedErrors",
    "Dsh.AgentLoop.Tests.ReactLoopAgentTests.CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch",
    "Dsh.AgentLoop.Tests.AbortedFinishEntryChainTests.AnAdapterReportedAbortWithoutACancelledSignalEndsTheTurnAsACodedError",
}

DENY_BRANCH = (
    "                case PreToolDecision.Deny deny:\n"
    "                    return new ScheduledStep(\n"
    "                        StepKind.PostResult,\n"
    "                        run,\n"
    "                        ToolOutcomes.Materialize(ToolOutcomes.Failure(deny.Reason, deny.Info)));"
)
# M1：deny 也跳过 post-execute ⇒ `post` 只剩 c1。
DENY_BRANCH_FINAL = (
    "                case PreToolDecision.Deny deny:\n"
    "                    return new ScheduledStep(\n"
    "                        StepKind.FinalResult,\n"
    "                        run,\n"
    "                        ToolOutcomes.Materialize(ToolOutcomes.Failure(deny.Reason, deny.Info)));"
)
# M2：丢掉结构化身份 ⇒ 第二条结果没有 ToolResultError。
DENY_BRANCH_NO_INFO = (
    "                case PreToolDecision.Deny deny:\n"
    "                    return new ScheduledStep(\n"
    "                        StepKind.PostResult,\n"
    "                        run,\n"
    "                        ToolOutcomes.Materialize(ToolOutcomes.Failure(deny.Reason)));"
)
# M3：换掉拒绝理由 ⇒ 文本与第二趟请求都变。
DENY_BRANCH_NO_REASON = (
    "                case PreToolDecision.Deny deny:\n"
    "                    return new ScheduledStep(\n"
    "                        StepKind.PostResult,\n"
    "                        run,\n"
    "                        ToolOutcomes.Materialize(ToolOutcomes.Failure(\"no reason\", deny.Info)));"
)

PRE_CATCH = (
    "        catch (Exception error)\n"
    "        {\n"
    "            return new ScheduledStep(StepKind.FinalResult, run, ToolOutcomes.Failure(error));\n"
    "        }"
)
# M4：pre 瀑布抛错也进 post-execute ⇒ `post` 变成 [c1,c2,c3]。
PRE_CATCH_POST = (
    "        catch (Exception error)\n"
    "        {\n"
    "            return new ScheduledStep(StepKind.PostResult, run, ToolOutcomes.Failure(error));\n"
    "        }"
)

FAILURE_TEMPLATE = "            [new TextBlock($\"Error: {message}\")]);"
FAILURE_TEMPLATE_BAD = "            [new TextBlock($\"failure: {message}\")]);"

FAILURE_INFO = "            new ToolFailure(message, info),"
FAILURE_INFO_BAD = "            new ToolFailure(message, null),"

APPEND_RESULT = "                AppendToolResult(turn, step, call.Block, result, callSeqs[committed]);"
APPEND_RESULT_BAD = "                GC.KeepAlive(result);"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "tools", DENY_BRANCH, DENY_BRANCH_FINAL, {'T116'}),
    ("M2", "tools", DENY_BRANCH, DENY_BRANCH_NO_INFO, {'T117'}),
    ("M3", "tools", DENY_BRANCH, DENY_BRANCH_NO_REASON, {'Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees', 'T117', 'T118'}),
    ("M4", "tools", PRE_CATCH, PRE_CATCH_POST, {'T116'}),
    ("M5", "outcomes", FAILURE_TEMPLATE, FAILURE_TEMPLATE_BAD, {'Dsh.AgentLoop.Tests.PtcDirectCallDenialTests.APTCDenialIsRecordedAsTheOnlyUnknownToolResult', 'Dsh.AgentLoop.Tests.PtcDirectCallDenialTests.TheDeniedTurnSettlesAndTheModelSeesTheDenial', 'Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees', 'T117', 'T118'}),
    ("M6", "outcomes", FAILURE_INFO, FAILURE_INFO_BAD, {'Dsh.AgentLoop.Tests.PtcDirectCallDenialTests.APTCDenialIsRecordedAsTheOnlyUnknownToolResult', 'Dsh.AgentLoop.Tests.ToolResultPayloadTests.ForwardsAToolHarnessErrorOntoTheToolResultEvent', 'T117'}),
    ("M7", "scheduler", APPEND_RESULT, APPEND_RESULT_BAD, {'Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort', 'Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch', 'Dsh.AgentLoop.Tests.CommittedEventObservationTests.DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource', 'Dsh.AgentLoop.Tests.CommittedEventObservationTests.RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim', 'Dsh.AgentLoop.Tests.ConfigInjectionAndReplayTests.ReplaysASessionLogIntoAnIdenticalDerivedHistory', 'Dsh.AgentLoop.Tests.ForkedToolHistoryRequestTests.AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim', 'Dsh.AgentLoop.Tests.ForkedToolHistoryRequestTests.EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults', 'Dsh.AgentLoop.Tests.ForkedToolHistoryRequestTests.EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest', 'Dsh.AgentLoop.Tests.InjectionDeferralAcrossTurnsTests.ADisposalCancellationParksTheResultContextInTheLastDurableSplice', 'Dsh.AgentLoop.Tests.NativeHookPluginWorkedExampleTests.AllFourSeamsFireForARealAllowedTurnWithAToolCall', 'Dsh.AgentLoop.Tests.PtcDirectCallDenialTests.APTCDenialIsRecordedAsTheOnlyUnknownToolResult', 'Dsh.AgentLoop.Tests.PtcDirectCallDenialTests.APTCDirectCallNeverRunsTheToolBodyWhileANativeOneDoes', 'Dsh.AgentLoop.Tests.PtcDirectCallDenialTests.TheDeniedTurnSettlesAndTheModelSeesTheDenial', 'Dsh.AgentLoop.Tests.StepStreamingTests.RoundTripsToolCallsThroughTheScheduler', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.ACapOfOneStartsNoSecondCallBeforeTheFirstSettles', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.AFailedPhaseDoesNotPoisonTheFollowingGroup', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.AVolatileBudgetChangeIsSampledByTheNextToolGroup', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.AnExclusiveCallBetweenTwoParallelSafeCallsFormsABarrier', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.EveryAgentsConfiguredCapReachesItsOwnScheduler', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.EveryFailurePhaseKeepsExactlyTheFirstCommittedResult', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.FailurePhaseDeterminesHowFarTheSecondCallGets', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.KeepsCommittedResultsWhenFinalizeFails', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.ReclassifiesPendingCallsAfterAnExclusiveBarrierReplacesTheirTool', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.RollingPoolStartsAtMostTheCapAndReplenishesAsCallsSettle', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive', 'Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.AppendsEachCallsContextsOnlyAfterAllToolResults', 'Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.AppendsMultipleContextsDeferredByOneCompositeTool', 'Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees', 'Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.AReplacedToolResultKeepsTheModelCallIdAndTheReplacementContent', 'Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall', 'Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.ThePostExecutePayloadCarriesTheUnchangedExecutionIdentity', 'Dsh.AgentLoop.Tests.ToolResultPayloadTests.ForwardsAToolHarnessErrorOntoTheToolResultEvent', 'Dsh.AgentLoop.Tests.ToolResultPayloadTests.PassesThroughNonJsonArgumentsWithoutCrashing', 'Dsh.AgentLoop.Tests.ToolResultPayloadTests.RecordsAPresentationMetaPayloadOnTheToolResultEvent', 'Dsh.AgentLoop.Tests.ToolResultPayloadTests.UsesAnEmptyObjectWhenToolCallArgumentsAreEmpty', 'T116', 'T117', 'T118'}),
]


# ⚠️ §427 对齐：M7 删 AppendToolResult 的宽变异连带打红乱序结算三条判据
# ⇒ 按 §198 由实测红单逐位补、不收窄。
_OOO = "Dsh.AgentLoop.Tests.OutOfOrderSettlementOrderTests."
COLLATERAL_427 = {
    "M7": {
        _OOO + "AdditionalContextsKeepModelOrderNotSettlementOrder",
        _OOO + "BothReleaseOrdersSettleAlikeAndTheNextRequestSeesModelOrder",
        _OOO + "PreAndPostExecuteObserveModelOrderWhenSettlementIsReversed",
    },
}


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {
        BY_FULL.get(full, full)
        for full in FAIL_RE.findall(output)
        if full not in UNSTABLE
    }


def read(path: Path) -> str:
    # ⚠️ 两个 `Dsh.Tools` 文件在工作区是 CRLF、调度器是 LF；多行锚点写的是 LF ⇒ 读入时归一。
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


# 还原按**原始行尾**写回（§425：不让工作树留下「内容没变却显示 M」的假变更）。
ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    path.write_bytes(raw.encode("utf-8"))


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
        count = originals[key].count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, key, anchor, replacement, expected in MUTATIONS:
            expected = expected | COLLATERAL_427.get(label, set())
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut426_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut426_{label}_timeout1.log").write_text(
                        output + "\n=== SECOND RUN ===\n" + output_2, encoding="utf-8")
                    run_code, output = run_all()
                    run_code_2, output_2 = run_all()
                actual = reds(output) & reds(output_2)
                verdict = (
                    "TIMEOUT" if run_code == -1 or run_code_2 == -1
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            write(path, originals[restore_key])

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    _, restore_output_2 = run_all() if restore_code == 0 else (1, "")
    restore_reds = reds(restore_output) & reds(restore_output_2)
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not restore_reds
        and "Total: 544" in restore_output
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_discriminating &= ok
        if ok:
            red += 1
        elif verdict == "GREEN":
            green += 1
        else:
            other += 1
        print(
            f"{label}: {verdict} expected={sorted(expected)} actual={sorted(actual)} "
            f"missed={missed} extra={extra} {'OK' if ok else 'NOT-DISCRIMINATING'}"
        )
    print(
        f"RED={red} GREEN={green} OTHER={other} "
        f"{'ALL DISCRIMINATING' if all_discriminating else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_discriminating and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
