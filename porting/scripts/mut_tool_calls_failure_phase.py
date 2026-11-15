"""§424 定向变异：证明 `it.each` 三档失败相位判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按原始字节还原 /
显式 LF 读写 / 跑整个 `Dsh.AgentLoop.Tests.exe`（547 条）/
`[FAIL]` 未映射全名计入 `extra` / 每轮双跑 exe 取红单交集（§252）
+ 一次 TIMEOUT 自愈重跑（§261）。

⚠️ 只改一个生产文件 `ToolCallScheduler.cs`，但落在**四条不同的接缝**上：
  `:102` 组首分类、`:291` 每次启动前的重分类、`:221` tool/call 落盘位置、
  `:224` prepare、`:207` finalize、`:210` tool/result 落盘。
⚠️ M1／M2 是 `:291` 同一行的两个互补方向（恒 false / 恒 true），
是本片最窄的一对；M3 把 `AppendToolCall` 挪到 prepare 之后，
只改「哪一段失败时 c2 还留得下 tool/call」这一格。
M4～M7 是宽变异，按 §198 由实测红单逐位补进 `expected`、不收窄。

用法：python porting/scripts/mut_tool_calls_failure_phase.py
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
}
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T110": "ToolCallSchedulerTests.FailurePhaseDeterminesHowFarTheSecondCallGets",
    "T111": "ToolCallSchedulerTests.EveryFailurePhaseKeepsExactlyTheFirstCommittedResult",
    "T112": "ToolCallSchedulerTests.AFailedPhaseDoesNotPoisonTheFollowingGroup",
    "T103": "ToolCallSchedulerTests.AVolatileBudgetChangeIsSampledByTheNextToolGroup",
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

# 锚点含 `var nextCall` 行：两个 replacement 都不再引用它，
# 否则删掉条件里的唯一读取会触发 CS0219（警告即错误）。
RECLASSIFY = (
    "                var nextCall = group[nextToStart];\n"
    "                if (nextToStart > 0\n"
    "                    && mode == ToolExecutionMode.Parallel\n"
    "                    && _seam.ExecutionMode(nextCall.Exec) != ToolExecutionMode.Parallel)\n"
    "                {\n"
    "                    break;\n"
    "                }"
)
# M1：改成永远拿组首分类 ⇒ 注入在 c2 上永远不触发、第二条起也不 break。
RECLASSIFY_FALSE = (
    "                if (nextToStart > 0\n"
    "                    && mode == ToolExecutionMode.Parallel\n"
    "                    && _seam.ExecutionMode(group[0].Exec) != ToolExecutionMode.Parallel)\n"
    "                {\n"
    "                    break;\n"
    "                }"
)
# M2：改成第二条起恒 break（与 M1 同一行的互补方向）。
RECLASSIFY_TRUE = (
    "                if (nextToStart > 0 && group.Count > 0)\n"
    "                {\n"
    "                    break;\n"
    "                }"
)
GROUP_MODE = "            var mode = _seam.ExecutionMode(first.Exec);"
GROUP_MODE_BAD = "            var mode = ToolExecutionMode.Exclusive;"
START_TWO_LINES = (
    "            callSeqs[index] = AppendToolCall(turn, step, call.Block);\n"
    "            started++;\n"
    "\n"
    "            var prepared = await _seam.PrepareAsync(call.Exec).ConfigureAwait(false);"
)
START_TWO_LINES_MOVED = (
    "            started++;\n"
    "\n"
    "            var prepared = await _seam.PrepareAsync(call.Exec).ConfigureAwait(false);\n"
    "            callSeqs[index] = AppendToolCall(turn, step, call.Block);"
)
# M7：不落 tool/call，但仍给 callSeqs 一个默认值，避免 BUILD-FAIL / NRE。
START_TWO_LINES_DROPPED = (
    "            callSeqs[index] = default;\n"
    "            started++;\n"
    "\n"
    "            var prepared = await _seam.PrepareAsync(call.Exec).ConfigureAwait(false);"
)
FINALIZE = (
    "                var result = slot.NeedsPost\n"
    "                    ? await _seam.FinalizeAsync(slot.Exec, slot.Result).ConfigureAwait(false)\n"
    "                    : _seam.Finish(slot.Exec, slot.Result);"
)
FINALIZE_BAD = "                var result = _seam.Finish(slot.Exec, slot.Result);"
APPEND_RESULT = "                AppendToolResult(turn, step, call.Block, result, callSeqs[committed]);"
APPEND_RESULT_BAD = "                GC.KeepAlive(result);"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "scheduler", RECLASSIFY, RECLASSIFY_FALSE, {"T110", "T111", "T112"}),
    ("M2", "scheduler", RECLASSIFY, RECLASSIFY_TRUE, {"Dsh.AgentLoop.Tests.ToolCallSchedulerTests.CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.DoesNotRunAnExclusiveBarrierAfterAParallelGroupAborts", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.EveryAgentsConfiguredCapReachesItsOwnScheduler", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.RollingPoolStartsAtMostTheCapAndReplenishesAsCallsSettle", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.RunsParallelSafeSiblingsConcurrently", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsNewDispatchesAndDrainsStartedBodiesBeforeSurfacingTheFirstFailure", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive", "T103"}),
    ("M3", "scheduler", START_TWO_LINES, START_TWO_LINES_MOVED, {"Dsh.AgentLoop.Tests.SchedulerFailureForkRecoveryTests.AForkBeforeTheFailedTurnEndSynthesizesBothPendingResults", "Dsh.AgentLoop.Tests.SchedulerFailureForkRecoveryTests.ALiveSchedulerFailureEndsTheTurnWithTheVerbatimUnknownError", "T110"}),
    ("M4", "scheduler", GROUP_MODE, GROUP_MODE_BAD, {"Dsh.AgentLoop.Tests.ToolCallSchedulerTests.CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.DoesNotRunAnExclusiveBarrierAfterAParallelGroupAborts", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.EveryAgentsConfiguredCapReachesItsOwnScheduler", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.RollingPoolStartsAtMostTheCapAndReplenishesAsCallsSettle", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.RunsParallelSafeSiblingsConcurrently", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsNewDispatchesAndDrainsStartedBodiesBeforeSurfacingTheFirstFailure", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive", "T103", "T110", "T111", "T112"}),
    ("M5", "scheduler", FINALIZE, FINALIZE_BAD, {"Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort", "Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch", "Dsh.AgentLoop.Tests.InjectionDeferralAcrossTurnsTests.ADisposalCancellationParksTheResultContextInTheLastDurableSplice", "Dsh.AgentLoop.Tests.NativeHookPluginWorkedExampleTests.AllFourSeamsFireForARealAllowedTurnWithAToolCall", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.KeepsCommittedResultsWhenFinalizeFails", "Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.AppendsEachCallsContextsOnlyAfterAllToolResults", "Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.AReplacedToolResultKeepsTheModelCallIdAndTheReplacementContent", "Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall", "Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.ThePostExecutePayloadCarriesTheUnchangedExecutionIdentity", "T110", "T111", "T112"}),
    ("M6", "scheduler", APPEND_RESULT, APPEND_RESULT_BAD, {"Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort", "Dsh.AgentLoop.Tests.AbortedToolBatchContextsTests.RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch", "Dsh.AgentLoop.Tests.CommittedEventObservationTests.DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource", "Dsh.AgentLoop.Tests.CommittedEventObservationTests.RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim", "Dsh.AgentLoop.Tests.ConfigInjectionAndReplayTests.ReplaysASessionLogIntoAnIdenticalDerivedHistory", "Dsh.AgentLoop.Tests.ForkedToolHistoryRequestTests.AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim", "Dsh.AgentLoop.Tests.ForkedToolHistoryRequestTests.EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults", "Dsh.AgentLoop.Tests.ForkedToolHistoryRequestTests.EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest", "Dsh.AgentLoop.Tests.InjectionDeferralAcrossTurnsTests.ADisposalCancellationParksTheResultContextInTheLastDurableSplice", "Dsh.AgentLoop.Tests.NativeHookPluginWorkedExampleTests.AllFourSeamsFireForARealAllowedTurnWithAToolCall", "Dsh.AgentLoop.Tests.StepStreamingTests.RoundTripsToolCallsThroughTheScheduler", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.ACapOfOneStartsNoSecondCallBeforeTheFirstSettles", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.AnExclusiveCallBetweenTwoParallelSafeCallsFormsABarrier", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.EveryAgentsConfiguredCapReachesItsOwnScheduler", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.KeepsCommittedResultsWhenFinalizeFails", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.ReclassifiesPendingCallsAfterAnExclusiveBarrierReplacesTheirTool", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.RollingPoolStartsAtMostTheCapAndReplenishesAsCallsSettle", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive", "Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.AppendsEachCallsContextsOnlyAfterAllToolResults", "Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.AppendsMultipleContextsDeferredByOneCompositeTool", "Dsh.AgentLoop.Tests.ToolInterceptionContextsTests.DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees", "Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.AReplacedToolResultKeepsTheModelCallIdAndTheReplacementContent", "Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall", "Dsh.AgentLoop.Tests.ToolResultCallIdentityTests.ThePostExecutePayloadCarriesTheUnchangedExecutionIdentity", "Dsh.AgentLoop.Tests.ToolResultPayloadTests.ForwardsAToolHarnessErrorOntoTheToolResultEvent", "Dsh.AgentLoop.Tests.ToolResultPayloadTests.PassesThroughNonJsonArgumentsWithoutCrashing", "Dsh.AgentLoop.Tests.ToolResultPayloadTests.RecordsAPresentationMetaPayloadOnTheToolResultEvent", "Dsh.AgentLoop.Tests.ToolResultPayloadTests.UsesAnEmptyObjectWhenToolCallArgumentsAreEmpty", "T103", "T110", "T111", "T112"}),
    ("M7", "scheduler", START_TWO_LINES, START_TWO_LINES_DROPPED, {"Dsh.AgentLoop.Tests.ConfigInjectionAndReplayTests.ReplaysASessionLogIntoAnIdenticalDerivedHistory", "Dsh.AgentLoop.Tests.ForkedToolHistoryRequestTests.AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim", "Dsh.AgentLoop.Tests.ForkedToolHistoryRequestTests.EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults", "Dsh.AgentLoop.Tests.ForkedToolHistoryRequestTests.EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest", "Dsh.AgentLoop.Tests.SchedulerFailureForkRecoveryTests.AForkBeforeTheFailedTurnEndSynthesizesBothPendingResults", "Dsh.AgentLoop.Tests.SchedulerFailureForkRecoveryTests.ALiveSchedulerFailureEndsTheTurnWithTheVerbatimUnknownError", "Dsh.AgentLoop.Tests.StepStreamingTests.RoundTripsToolCallsThroughTheScheduler", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.ACapOfOneStartsNoSecondCallBeforeTheFirstSettles", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.AnExclusiveCallBetweenTwoParallelSafeCallsFormsABarrier", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.DoesNotRunAnExclusiveBarrierAfterAParallelGroupAborts", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.EveryAgentsConfiguredCapReachesItsOwnScheduler", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.KeepsCommittedResultsWhenFinalizeFails", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.ReclassifiesPendingCallsAfterAnExclusiveBarrierReplacesTheirTool", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.RollingPoolStartsAtMostTheCapAndReplenishesAsCallsSettle", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.RunsParallelSafeSiblingsConcurrently", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsNewDispatchesAndDrainsStartedBodiesBeforeSurfacingTheFirstFailure", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive", "Dsh.AgentLoop.Tests.ToolCallSchedulerTests.StopsStartingSiblingsWhenAbortFiresDuringOrderedPrepare", "Dsh.AgentLoop.Tests.ToolResultPayloadTests.ForwardsAToolHarnessErrorOntoTheToolResultEvent", "Dsh.AgentLoop.Tests.ToolResultPayloadTests.PassesThroughNonJsonArgumentsWithoutCrashing", "Dsh.AgentLoop.Tests.ToolResultPayloadTests.UsesAnEmptyObjectWhenToolCallArgumentsAreEmpty", "T103", "T110", "T111", "T112"}),
]


# §425：本片新增的 PTC 直呼真入口三条判据，被 M6（删 `AppendToolResult`）／
# M7（不落 `tool/call`）两条宽变异连带打红 ⇒ 按 §198 只补不收窄。
COLLATERAL_425 = {
    "M6": {
        "Dsh.AgentLoop.Tests.PtcDirectCallDenialTests.APTCDenialIsRecordedAsTheOnlyUnknownToolResult",
        "Dsh.AgentLoop.Tests.PtcDirectCallDenialTests.APTCDirectCallNeverRunsTheToolBodyWhileANativeOneDoes",
        "Dsh.AgentLoop.Tests.PtcDirectCallDenialTests.TheDeniedTurnSettlesAndTheModelSeesTheDenial",
    },
    "M7": {
        "Dsh.AgentLoop.Tests.PtcDirectCallDenialTests.APTCDenialIsRecordedAsTheOnlyUnknownToolResult",
        "Dsh.AgentLoop.Tests.PtcDirectCallDenialTests.APTCDirectCallNeverRunsTheToolBodyWhileANativeOneDoes",
    },
}


# §426：本片新增的三档 deny+error 组合三条判据，被 M5（跳过 FinalizeAsync）／
# M6（删 AppendToolResult）／M7（不落 tool/call）三条宽变异连带打红
# ⇒ 按 §198 由实测红单逐位补、不收窄。
COLLATERAL_426 = {
    "M5": {
        "Dsh.AgentLoop.Tests.PreExecuteDenialOrderTests.DenyAndPreErrorStopDispatchButKeepAllThreeResultsInModelOrder",
        "Dsh.AgentLoop.Tests.PreExecuteDenialOrderTests.TheTurnSettlesAndTheModelSeesAllThreeOutcomes",
    },
    "M6": {
        "Dsh.AgentLoop.Tests.PreExecuteDenialOrderTests.ADenyCarriesItsStructuredErrorWhileAPreErrorDoesNot",
        "Dsh.AgentLoop.Tests.PreExecuteDenialOrderTests.DenyAndPreErrorStopDispatchButKeepAllThreeResultsInModelOrder",
        "Dsh.AgentLoop.Tests.PreExecuteDenialOrderTests.TheTurnSettlesAndTheModelSeesAllThreeOutcomes",
    },
    "M7": {
        "Dsh.AgentLoop.Tests.PreExecuteDenialOrderTests.ADenyCarriesItsStructuredErrorWhileAPreErrorDoesNot",
        "Dsh.AgentLoop.Tests.PreExecuteDenialOrderTests.DenyAndPreErrorStopDispatchButKeepAllThreeResultsInModelOrder",
    },
}


# ⚠️ §427 对齐：新增乱序结算三条判据，调度器宽变异连带打红
# ⇒ 按 §198 由实测红单逐位补、不收窄（M7 只红其中一条）。
_OOO = "Dsh.AgentLoop.Tests.OutOfOrderSettlementOrderTests."
COLLATERAL_427 = {
    "M2": {
        _OOO + "AdditionalContextsKeepModelOrderNotSettlementOrder",
        _OOO + "BothReleaseOrdersSettleAlikeAndTheNextRequestSeesModelOrder",
        _OOO + "PreAndPostExecuteObserveModelOrderWhenSettlementIsReversed",
    },
    "M4": {
        _OOO + "AdditionalContextsKeepModelOrderNotSettlementOrder",
        _OOO + "BothReleaseOrdersSettleAlikeAndTheNextRequestSeesModelOrder",
        _OOO + "PreAndPostExecuteObserveModelOrderWhenSettlementIsReversed",
    },
    "M5": {
        _OOO + "AdditionalContextsKeepModelOrderNotSettlementOrder",
        _OOO + "BothReleaseOrdersSettleAlikeAndTheNextRequestSeesModelOrder",
        _OOO + "PreAndPostExecuteObserveModelOrderWhenSettlementIsReversed",
    },
    "M6": {
        _OOO + "AdditionalContextsKeepModelOrderNotSettlementOrder",
        _OOO + "BothReleaseOrdersSettleAlikeAndTheNextRequestSeesModelOrder",
        _OOO + "PreAndPostExecuteObserveModelOrderWhenSettlementIsReversed",
    },
    "M7": {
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
    # ⚠️ `ToolCallScheduler.cs` 在工作区是 CRLF（骨架用 shutil.copy2 保留行尾），
    # 而本片多行锚点写的是 LF ⇒ 读入时统一归一，锚点才能逐字对上。
    # 还原用 `write(newline="\n")` 写回 LF；Git 按 text=auto 归一化，内容逐字不变。
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


def write(path: Path, text: str) -> None:
    with path.open("w", encoding="utf-8", newline="\n") as handle:
        handle.write(text)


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
            expected = (
                expected
                | COLLATERAL_425.get(label, set())
                | COLLATERAL_426.get(label, set())
                | COLLATERAL_427.get(label, set())
            )
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut424_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut424_{label}_timeout1.log").write_text(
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
        and "Total: 547" in restore_output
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
