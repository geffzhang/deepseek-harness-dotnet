"""§427 定向变异：证明乱序结算下的模型序判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.AgentLoop.Tests.exe`（544 条）/ `[FAIL]` 未映射全名计入 `extra` /
每轮双跑 exe 取红单交集（§252）+ 一次 TIMEOUT 自愈重跑（§261）。

⚠️ 只改两个生产文件：`ToolCallScheduler.cs`（提交循环）与 `ToolRuntime.cs`（策略瀑布）。
⚠️ M1／M2 是 `var call = group[committed]` **同一行的两个互补方向**
（恒取组首 / 恒取组末），是本片最窄的一对；M3 只碰上下文收集、
M4／M7 只碰 post 瀑布是否发生，M5／M6 是宽变异，
按 §198 由实测红单逐位补进 `expected`、不收窄。

⚠️ 刻意不碰 `ExecutionMode` 与工具体执行路径：那会让 gated 世界第一条挂住、
后面不启动，判据的 `Until` 会 TIMEOUT（§425 M2 的教训）。

用法：python porting/scripts/mut_out_of_order_settlement.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "scheduler": REPO / "src/Dsh.AgentLoop/ToolCallScheduler.cs",
    "tools": REPO / "src/Dsh.Tools/ToolRuntime.cs",
}
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T119": "OutOfOrderSettlementOrderTests.PreAndPostExecuteObserveModelOrderWhenSettlementIsReversed",
    "T120": "OutOfOrderSettlementOrderTests.AdditionalContextsKeepModelOrderNotSettlementOrder",
    "T121": "OutOfOrderSettlementOrderTests.BothReleaseOrdersSettleAlikeAndTheNextRequestSeesModelOrder",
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

COMMITTED_CALL = "                var call = group[committed];"
# M1：恒取组首 ⇒ 三条结果全配 c1。
COMMITTED_CALL_FIRST = "                var call = group[0];"
# M2：恒取组末 ⇒ 三条结果全配 c3。
COMMITTED_CALL_LAST = "                var call = group[^1];"

CONTEXTS_FOREACH = "                foreach (var context in ToolOutcomes.ContextsOf(result) ?? [])"
CONTEXTS_FOREACH_EMPTY = "                foreach (var context in Array.Empty<UserMessage>())"

APPEND_RESULT = "                AppendToolResult(turn, step, call.Block, result, callSeqs[committed]);"
APPEND_RESULT_BAD = "                GC.KeepAlive(result);"

FINALIZE_LINE = (
    "                var result = slot.NeedsPost\n"
    "                    ? await _seam.FinalizeAsync(slot.Exec, slot.Result).ConfigureAwait(false)\n"
    "                    : _seam.Finish(slot.Exec, slot.Result);"
)
FINALIZE_LINE_BAD = (
    "                var result = slot.NeedsPost\n"
    "                    ? _seam.Finish(slot.Exec, slot.Result)\n"
    "                    : _seam.Finish(slot.Exec, slot.Result);"
)

POST_CALL = "            var post = await PostExecuteAsync(run, projected).ConfigureAwait(false);"
POST_CALL_BAD = "            var post = projected;"

# ⚠️ M6 第一版改 post 瀑布的「默认动作」不红本片：两个世界都挂了 post 监听器，
# 默认动作根本走不到（§198「改的行不在被判路径上」）。换到 AcceptContent 分支，
# 只丢掉监听器带回来的 AdditionalContexts。
ACCEPT_CONTENT = (
    "            case PostToolDecision.AcceptContent accept:\n"
    "            {\n"
    "                var content = accept.Content ?? ToolOutcomes.ContentOf(result);\n"
    "                return MarkCanonical(\n"
    "                    run,\n"
    "                    ToolOutcomes.WithContexts(\n"
    "                        ToolOutcomes.WithContent(result, content),\n"
    "                        MergeContexts(ToolOutcomes.ContextsOf(result), accept.AdditionalContexts)));\n"
    "            }"
)
ACCEPT_CONTENT_BAD = (
    "            case PostToolDecision.AcceptContent accept:\n"
    "            {\n"
    "                var content = accept.Content ?? ToolOutcomes.ContentOf(result);\n"
    "                return MarkCanonical(\n"
    "                    run,\n"
    "                    ToolOutcomes.WithContexts(\n"
    "                        ToolOutcomes.WithContent(result, content),\n"
    "                        MergeContexts(ToolOutcomes.ContextsOf(result), null)));\n"
    "            }"
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "scheduler", COMMITTED_CALL, COMMITTED_CALL_FIRST, {'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.ACapOfOneStartsNoSecondCallBeforeTheFirstSettles', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.AFailedPhaseDoesNotPoisonTheFollowingGroup', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.AVolatileBudgetChangeIsSampledByTheNextToolGroup', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.EveryAgentsConfiguredCapReachesItsOwnScheduler', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.EveryFailurePhaseKeepsExactlyTheFirstCommittedResult', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.RollingPoolStartsAtMostTheCapAndReplenishesAsCallsSettle', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive', 'T119', 'T120', 'T121'}),
    ("M2", "scheduler", COMMITTED_CALL, COMMITTED_CALL_LAST, {'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.ACapOfOneStartsNoSecondCallBeforeTheFirstSettles', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.AFailedPhaseDoesNotPoisonTheFollowingGroup', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.AVolatileBudgetChangeIsSampledByTheNextToolGroup', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.AnExclusiveCallBetweenTwoParallelSafeCallsFormsABarrier', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.EveryAgentsConfiguredCapReachesItsOwnScheduler', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.EveryFailurePhaseKeepsExactlyTheFirstCommittedResult', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.FailurePhaseDeterminesHowFarTheSecondCallGets', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.KeepsCommittedResultsWhenFinalizeFails', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.RollingPoolStartsAtMostTheCapAndReplenishesAsCallsSettle', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive', 'T119', 'T120', 'T121'}),
    ("M3", "scheduler", CONTEXTS_FOREACH, CONTEXTS_FOREACH_EMPTY, {'Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort', 'Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch', 'Dsh.AgentLoop.Tests.InjectionDeferralAcrossTurnsTests.ADisposalCancellationParksTheResultContextInTheLastDurableSplice', 'Dsh.AgentLoop.Tests.NativeHookPluginWorkedExampleTests.AllFourSeamsFireForARealAllowedTurnWithAToolCall', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts', 'Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.AppendsEachCallsContextsOnlyAfterAllToolResults', 'Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.AppendsMultipleContextsDeferredByOneCompositeTool', 'T120', 'T121'}),
    ("M4", "tools", POST_CALL, POST_CALL_BAD, {'Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort', 'Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch', 'Dsh.AgentLoop.Tests.InjectionDeferralAcrossTurnsTests.ADisposalCancellationParksTheResultContextInTheLastDurableSplice', 'Dsh.AgentLoop.Tests.NativeHookPluginWorkedExampleTests.AllFourSeamsFireForARealAllowedTurnWithAToolCall', 'Dsh.AgentLoop.Tests.PreExecuteDenialOrderTests.DenyAndPreErrorStopDispatchButKeepAllThreeResultsInModelOrder', 'Dsh.AgentLoop.Tests.PreExecuteDenialOrderTests.TheTurnSettlesAndTheModelSeesAllThreeOutcomes', 'Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.AppendsEachCallsContextsOnlyAfterAllToolResults', 'Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.AReplacedToolResultKeepsTheModelCallIdAndTheReplacementContent', 'Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall', 'Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.ThePostExecutePayloadCarriesTheUnchangedExecutionIdentity', 'T119', 'T120', 'T121'}),
    ("M5", "scheduler", APPEND_RESULT, APPEND_RESULT_BAD, {'Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort', 'Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch', 'Dsh.AgentLoop.Tests.CommittedEventObservationTests.DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource', 'Dsh.AgentLoop.Tests.CommittedEventObservationTests.RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim', 'Dsh.AgentLoop.Tests.ConfigInjectionAndReplayTests.ReplaysASessionLogIntoAnIdenticalDerivedHistory', 'Dsh.AgentLoop.Tests.ForkedToolHistoryRequestTests.AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim', 'Dsh.AgentLoop.Tests.ForkedToolHistoryRequestTests.EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults', 'Dsh.AgentLoop.Tests.ForkedToolHistoryRequestTests.EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest', 'Dsh.AgentLoop.Tests.InjectionDeferralAcrossTurnsTests.ADisposalCancellationParksTheResultContextInTheLastDurableSplice', 'Dsh.AgentLoop.Tests.NativeHookPluginWorkedExampleTests.AllFourSeamsFireForARealAllowedTurnWithAToolCall', 'Dsh.AgentLoop.Tests.PreExecuteDenialOrderTests.ADenyCarriesItsStructuredErrorWhileAPreErrorDoesNot', 'Dsh.AgentLoop.Tests.PreExecuteDenialOrderTests.DenyAndPreErrorStopDispatchButKeepAllThreeResultsInModelOrder', 'Dsh.AgentLoop.Tests.PreExecuteDenialOrderTests.TheTurnSettlesAndTheModelSeesAllThreeOutcomes', 'Dsh.AgentLoop.Tests.PtcDirectCallDenialTests.APTCDenialIsRecordedAsTheOnlyUnknownToolResult', 'Dsh.AgentLoop.Tests.PtcDirectCallDenialTests.APTCDirectCallNeverRunsTheToolBodyWhileANativeOneDoes', 'Dsh.AgentLoop.Tests.PtcDirectCallDenialTests.TheDeniedTurnSettlesAndTheModelSeesTheDenial', 'Dsh.AgentLoop.Tests.StepStreamingTests.RoundTripsToolCallsThroughTheScheduler', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.ACapOfOneStartsNoSecondCallBeforeTheFirstSettles', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.AFailedPhaseDoesNotPoisonTheFollowingGroup', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.AVolatileBudgetChangeIsSampledByTheNextToolGroup', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.AnExclusiveCallBetweenTwoParallelSafeCallsFormsABarrier', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.EveryAgentsConfiguredCapReachesItsOwnScheduler', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.EveryFailurePhaseKeepsExactlyTheFirstCommittedResult', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.FailurePhaseDeterminesHowFarTheSecondCallGets', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.KeepsCommittedResultsWhenFinalizeFails', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.ReclassifiesPendingCallsAfterAnExclusiveBarrierReplacesTheirTool', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.RollingPoolStartsAtMostTheCapAndReplenishesAsCallsSettle', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive', 'Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.AppendsEachCallsContextsOnlyAfterAllToolResults', 'Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.AppendsMultipleContextsDeferredByOneCompositeTool', 'Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees', 'Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.AReplacedToolResultKeepsTheModelCallIdAndTheReplacementContent', 'Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall', 'Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.ThePostExecutePayloadCarriesTheUnchangedExecutionIdentity', 'Dsh.AgentLoop.Tests.ToolResultPayloadTests.ForwardsAToolHarnessErrorOntoTheToolResultEvent', 'Dsh.AgentLoop.Tests.ToolResultPayloadTests.PassesThroughNonJsonArgumentsWithoutCrashing', 'Dsh.AgentLoop.Tests.ToolResultPayloadTests.RecordsAPresentationMetaPayloadOnTheToolResultEvent', 'Dsh.AgentLoop.Tests.ToolResultPayloadTests.UsesAnEmptyObjectWhenToolCallArgumentsAreEmpty', 'T119', 'T120', 'T121'}),
    ("M6", "tools", ACCEPT_CONTENT, ACCEPT_CONTENT_BAD, {'Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort', 'Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch', 'Dsh.AgentLoop.Tests.InjectionDeferralAcrossTurnsTests.ADisposalCancellationParksTheResultContextInTheLastDurableSplice', 'Dsh.AgentLoop.Tests.NativeHookPluginWorkedExampleTests.AllFourSeamsFireForARealAllowedTurnWithAToolCall', 'Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.AppendsEachCallsContextsOnlyAfterAllToolResults', 'T120', 'T121'}),
    ("M7", "scheduler", FINALIZE_LINE, FINALIZE_LINE_BAD, {'Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort', 'Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch', 'Dsh.AgentLoop.Tests.InjectionDeferralAcrossTurnsTests.ADisposalCancellationParksTheResultContextInTheLastDurableSplice', 'Dsh.AgentLoop.Tests.NativeHookPluginWorkedExampleTests.AllFourSeamsFireForARealAllowedTurnWithAToolCall', 'Dsh.AgentLoop.Tests.PreExecuteDenialOrderTests.DenyAndPreErrorStopDispatchButKeepAllThreeResultsInModelOrder', 'Dsh.AgentLoop.Tests.PreExecuteDenialOrderTests.TheTurnSettlesAndTheModelSeesAllThreeOutcomes', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.AFailedPhaseDoesNotPoisonTheFollowingGroup', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.EveryFailurePhaseKeepsExactlyTheFirstCommittedResult', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.FailurePhaseDeterminesHowFarTheSecondCallGets', 'Dsh.AgentLoop.Tests.ToolCallSchedulerTests.KeepsCommittedResultsWhenFinalizeFails', 'Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.AppendsEachCallsContextsOnlyAfterAllToolResults', 'Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.AReplacedToolResultKeepsTheModelCallIdAndTheReplacementContent', 'Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall', 'Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.ThePostExecutePayloadCarriesTheUnchangedExecutionIdentity', 'T119', 'T120', 'T121'}),
]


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
    # ⚠️ `ToolRuntime.cs` 是 CRLF、调度器是 LF；多行锚点写的是 LF ⇒ 读入时归一。
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


# 还原按**原始行尾**写回（§425 起的做法）。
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
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut427_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut427_{label}_timeout1.log").write_text(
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
