# -*- coding: utf-8 -*-
r"""§310 的变异测试（上游 `packages/core/agent-loop/tests/coverage-edges.spec.ts`
的 `describe('unrenderable failure settlement')` `:452`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§309 沿用，
本片是第三十四次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨两份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）与
`src/Dsh.Session`（27 个 `.cs`），共 57 个文件；8 条变异全落在
`ReactLoopAgent.cs`。只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源限定在该工程。

判据名字（新建 `UnrenderableFailureSettlementTests.cs`）：
  · T1 FACTS  = ADurableFailureKeepsItsFactsWhenTheErrorChainIsUnrenderable
  · T2 SAME   = TheErrorNotificationAndTheDurableTurnEndShareTheSameAdapterFacts
  · T3 HALVES = ACodedErrorAndAPlainExceptionTakeOppositeHalvesOfTheSettlement

⚠️ **本片推翻的是 `:452` 连写多次的「真·结构性差异」**：
`LlmError` 是 `sealed`，但 `Exception.Message` 背后是实例字段 `_message`，
测试侧一次反射写它就能造出「链侧哨兵、facts 原文」的分叉。
⚠️ 落点是 **`agent/request` 提交前瀑布**抛同一个实例（不是适配器脚本）：
适配器抛错会过 `AdapterFailures.Normalize`／请求失败链重建 `LlmError`，
分叉在到达 `StepAsync.catch` 之前就被抹平。

⚠️ 第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、
不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ 按 §298 教训 `UNSTABLE` 在 `COLLATERAL` 之后**按标号做差集**。
"""

import importlib.util
import os
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
BASE = REPO / "porting" / "scripts" / "mut_staged_pre_step_input.py"

_spec = importlib.util.spec_from_file_location("mut276_base", BASE)
base = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(base)

TEMP = Path(os.environ.get("TEMP", r"C:\Windows\Temp"))
base.STEM = "mut-unrenderable-failure-settlement"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 485
base.FLAKY = set(base.FLAKY)

AGENT = "ReactLoopAgent.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
}

T1 = "ADurableFailureKeepsItsFactsWhenTheErrorChainIsUnrenderable"
T2 = "TheErrorNotificationAndTheDurableTurnEndShareTheSameAdapterFacts"
T3 = "ACodedErrorAndAPlainExceptionTakeOppositeHalvesOfTheSettlement"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# `StepAsync` 的 catch：`LlmError` 走左半保留 facts，其余压成 errorChain → UNKNOWN。
SETTLEMENT = r"""            turnEnds = new ErrorTurnEnd(
                error is LlmError llm
                    ? llm.Failure
                    : new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown));"""

# 把任意异常压成一行文本（上游 `errorChain`）。
ERROR_CHAIN = r"""    private static string ErrorChain(Exception error) =>
        error is AggregateException aggregate
            ? string.Join(" -> ", aggregate.InnerExceptions.Select(ErrorChain))
            : error.Message;"""

# 失败通知（原样送出异常实例）。
EMIT_ERROR = r"""        _dispatch.EmitError(turn, step, error);"""

# finally 里耐久回合结局的唯一落点。
TURN_END = r"""            Session.Append(new TurnEndEvent(turn, turnEnds ?? new CompletedTurnEnd()));"""

# 用户消息落盘（请求历史由 `Session.DeriveMessages()` 派生，改这里两边一起变）。
APPEND_USER = r"""                    Session.Append(new UserMessageEvent(message)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });"""

# 请求里的派生历史。
REQUEST_MESSAGES = r"""            Messages = boundaryMessages,"""

MUTATIONS = [
    (
        # ① 左半改成「读链但不改码」⇒ durable 的 message 变成哨兵，
        #    `SERVER` 码还在。**最窄证据**：只碰 message 一格，
        #    `FinishErrorTurnEndTests` 那种「message 与 Failure.Message 恒等」
        #    的夹具根本分不开左右半。
        "M1 左半改读错误链但保留机器码",
        [(AGENT, SETTLEMENT,
          r"""            turnEnds = new ErrorTurnEnd(
                error is LlmError llm
                    ? new LlmFailure(ErrorChain(error), llm.Code)
                    : new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown));""")],
        [T1, T2, T3],
    ),
    (
        # ② 左半用 `with` 复制 facts 再改 message ⇒ message 变哨兵且
        #    `Assert.Same(error.Failure, reason.Error)` 红。
        #    与 M1 是同一行两个方向的互补最窄改写（§299／§301 先例）。
        "M2 左半复制 facts 再改成错误链",
        [(AGENT, SETTLEMENT,
          r"""            turnEnds = new ErrorTurnEnd(
                error is LlmError llm
                    ? llm.Failure with { Message = ErrorChain(error) }
                    : new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown));""")],
        [T1, T2, T3],
    ),
    (
        # ③ 右半 `errorChain` 返回空串 ⇒ T3 的普通异常档逐字红（只碰右半）。
        "M3 右半错误链压成空串",
        [(AGENT, ERROR_CHAIN,
          r"""    private static string ErrorChain(Exception error) =>
        error is AggregateException aggregate
            ? string.Join(" -> ", aggregate.InnerExceptions.Select(ErrorChain))
            : string.Empty;""")],
        [T3],
    ),
    (
        # ④ 不再发 `agent/error` ⇒ 三条的「错误真的发出过一次」正对照红。
        "M4 失败通知不再发出",
        [(AGENT, EMIT_ERROR,
          r"""        _ = error;""")],
        [T1, T2, T3],
    ),
    (
        # ⑤ `agent/error` 的 step 坐标写错 ⇒ 只有 T1 的 `payload.Step == 1` 红。
        "M5 失败通知步号写错",
        [(AGENT, EMIT_ERROR,
          r"""        _dispatch.EmitError(turn, step + 1, error);""")],
        [T1],
    ),
    (
        # ⑥ 耐久结局恒 completed ⇒ 三条的 `ErrorTurnEnd` 断言红（宽变异）。
        "M6 耐久结局恒 completed",
        [(AGENT, TURN_END,
          r"""            Session.Append(new TurnEndEvent(turn, new CompletedTurnEnd()));""")],
        [T1, T2, T3],
    ),
    (
        # ⑦ 用户消息文案写错 ⇒ T2 第二趟的 `UserTexts` 逐字红（最窄）。
        "M7 用户消息文案写错",
        [(AGENT, APPEND_USER,
          r"""                    Session.Append(new UserMessageEvent(Messages.CreateUserMessage(
                        [new TextBlock("wrong")]))
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });""")],
        [T2],
    ),
    (
        # ⑧ 请求历史截断 ⇒ T2 第二趟的 `UserTexts` 红（§308／§309 M8 同款，最宽）。
        "M8 请求历史截断",
        [(AGENT, REQUEST_MESSAGES,
          r"""            Messages = boundaryMessages.Take(1).ToList(),""")],
        [T2],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# 第一轮 `mut310a.log`：`RED=8 GREEN=0 OTHER=0`、**8 条 `missed=[]`**、
# 8 组同因 `extra` 共 **181** 条（逐变异行与 VERDICT TABLE 两处 `extra`
# 由 `ast.literal_eval` 解析后逐位对撞一致；写文件再跑，不用 heredoc）
# ⇒ 全部进 `COLLATERAL`（M1 0／M2 0／M3 12／M4 8／M5 0／M6 51／M7 66／M8 44）。
# ⚠️ 零 `missed` ⇒ 8 条 expected **一条都不收窄**（§198）；
# 8 条全红，没有 §309 那种「删了绿要换落点」的情形。
# ⚠️ M1（左半改读链但保留 `llm.Code`）／M2（左半 `with` 复制 facts 再改
# message）／M5（失败通知步号）**零 collateral**，是最窄的三个方向；
# M1 与 M2 是同一行两个方向的互补最窄改写（§299／§301 先例）。
# M3（右半错误链压成空串）与 M4（不发 `agent/error`）也是窄变异，
# 分别只钉 T3 右半与三条的正对照。
# M6／M7／M8 是打穿全仓的宽变异，标 `RED-BUT-COLLATERAL`，
# 不冒充窄判别性证据。
# ⚠️ `UNSTABLE` 从第一轮起按标号与 `COLLATERAL` 做差集。
COLLATERAL = {
    'M1': [
    ],
    'M2': [
    ],
    'M3': [
        'AFailedFreezeTraversalEndsTheTurnWithTheVerbatimErrorAndNoRequest',
        'ALiveSchedulerFailureEndsTheTurnWithTheVerbatimUnknownError',
        'AModelLessAgentNamesTheRequestWaterfallAndClosesOneBalancedTurn',
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AnAgentWithoutProviderOrModelFailsWithAClearError',
        'AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode',
        'DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart',
        'DoesNotRetryWhenTheRecoveryListenerFails',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
    ],
    'M4': [
        'AFailedFreezeTraversalEndsTheTurnWithTheVerbatimErrorAndNoRequest',
        'APersistentStepCloseVetoStillPublishesTheTerminalStatus',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode',
        'PreservesTheStreamFailureWhenItsDurableSettlementIsRejected',
        'RecordsNormalizedModelErrorsOnTheTurnBoundary',
    ],
    'M5': [
    ],
    'M6': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelDuringTheHeldPreStepWindowBeatsAReleasedEnterDecision',
        'ACancelDuringThePreStepWaterfallBeatsTheRejection',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancellationAfterTheRecoveryWaterfallBeatsALateRetry',
        'ACancelledToolBatchLeavesNoInjectedContextForTheFollowingTurn',
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch',
        'ADisposalCancellationParksTheResultContextInTheLastDurableSplice',
        'ADisposalDuringAHeldRequestKeepsTheTwoStateStatusContractBalanced',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'ADisposalDuringTheHeldPreStepWindowClosesANoStepTurn',
        'AFailedFreezeTraversalEndsTheTurnWithTheVerbatimErrorAndNoRequest',
        'AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary',
        'ALiveSchedulerFailureEndsTheTurnWithTheVerbatimUnknownError',
        'AModelLessAgentNamesTheRequestWaterfallAndClosesOneBalancedTurn',
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'APersistentStepCloseVetoStillPublishesTheTerminalStatus',
        'APreCommitSettlementVetoIsNotOfferedToRequestRecovery',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'ARejectedClaimedPromptLeavesNoStepOrUserMessage',
        'ARetryAfterTheFailedTraversalDispatchesExactlyOneRequest',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AbandonsTheStartedAttemptWhenFinalBlockAssemblyFails',
        'AnAgentWithoutProviderOrModelFailsWithAClearError',
        'AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode',
        'AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage',
        'ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest',
        'DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep',
        'DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart',
        'DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery',
        'DoesNotRetryWhenTheRecoveryListenerFails',
        'FinalizesNothingWhenCancelledBeforeAnyVisibleContent',
        'KeepsMaxTokensOutOfTheNextTurn',
        'KeepsMaxTokensStickyAcrossALaterCompletedStep',
        'LetsCancellationWinOverARetryAction',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'PreservesTheStreamFailureWhenItsDurableSettlementIsRejected',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'RecordsNormalizedModelErrorsOnTheTurnBoundary',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'ReleasingTheHeldDecisionLeaksNeitherAnLlmCallNorAnAssistantSettlement',
        'SurfacesMaxTokensAsTheTurnEndReason',
        'TheFirstTypedCauseWinsForAnActiveTurn',
        'TheSamePluginBlocksADestructivePromptInsideANoStepTurn',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
    ],
    'M7': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancelledToolBatchLeavesNoInjectedContextForTheFollowingTurn',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'ADisposalDropsTheQueuedTailWithoutAnyDurableTrace',
        'ADuplicateAdapterRegistrationIsRejectedWithoutReplacingTheOriginalRoute',
        'AFollowupOpensOneTurnAndOneStep',
        'AHeldRequestIsNotIdleBeforeDisposalAndConvergesAfterIt',
        'ALatchedWakeAfterAnAbortIsReplayedAtConvergence',
        'AMaintenanceWakeIsLatchedAndReplayedAtConvergence',
        'AOneShotAppendFailureDoesNotBlockTheNextFollowup',
        'APendingDecisionPublishesTheClaimedMessageVerbatim',
        'APreStepListenerCanRewriteTheMessages',
        'ARecoveryWaterfallThatRunsToCompletionStillClosesOneBalancedTurn',
        'AReentrantSendLeavesNoDurableMessageOrSecondSplice',
        'ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder',
        'AResumedAgentContinuesTheCompensatedHistoryIntoTheNextRequest',
        'ARetiredLifecycleEffectLetsTheSameSessionResumeAgain',
        'ARetryAfterTheFailedTraversalDispatchesExactlyOneRequest',
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASecondTurnCompletesWithPairedStepBoundariesAfterTheObserverThrows',
        'ASecondTurnPreStepAppendReachesOnlyThatTurnsRequest',
        'ASendOutsideThePublicationWindowStillOpensTheFollowingTurn',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'AVirtualStreamServesTwoBalancedTurnsWithoutAnAdapter',
        'AWakeAfterAnAbortStartsTheNextTurnInsteadOfJoiningTheAbortedOne',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'AnInjectDuringTheRequestWaterfallJoinsTheNextRequest',
        'AnInjectedMessageDoesNotWakeTheDriver',
        'AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage',
        'AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'CancelOnAnIdleAgentIsANoOpAndTheNextPromptStillRuns',
        'CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch',
        'ConfigDrivenResumeSessionIdContinuesAPersistedSession',
        'ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest',
        'DisposingThePluginFiberRemovesAllFourListeners',
        'DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep',
        'DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource',
        'EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary',
        'EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix',
        'KeepInboxParksQueuedWorkAfterAnActiveTurnAborts',
        'KeepsAModelAdapterCallbackSendInTheFollowingTurn',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
        'MixedSettledAndSameTickSendsPreserveOneTurnPerMessage',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PreservesIndependentMessageSourcesAcrossAnAdjacentSend',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload',
        'SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'TheAdmittedInjectReachesTheFollowingRequestAndDerivedHistoryVerbatim',
        'TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall',
        'TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder',
        'TheForkedRequestContinuesTheFailedHistoryAndClosesTurnTwo',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    'M8': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
        'AFreshInstanceOverASeedLogStaysByteAlignedWithItsPredecessor',
        'ALaterTurnAppendExtendsThePreviousTurn',
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'APendingDecisionPublishesTheClaimedMessageVerbatim',
        'AReplayEnvelopeIsDetachedBeforeItIsLogged',
        'AResumedAgentContinuesTheCompensatedHistoryIntoTheNextRequest',
        'ARetiredLifecycleEffectLetsTheSameSessionResumeAgain',
        'ARetryAfterTheFailedTraversalDispatchesExactlyOneRequest',
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASecondTurnPreStepAppendReachesOnlyThatTurnsRequest',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'AnInjectDuringTheRequestWaterfallJoinsTheNextRequest',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest',
        'DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees',
        'DisposingThePluginFiberRemovesAllFourListeners',
        'EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults',
        'EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary',
        'EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest',
        'EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix',
        'FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'RoundTripsToolCallsThroughTheScheduler',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
        'TheAdmittedInjectReachesTheFollowingRequestAndDerivedHistoryVerbatim',
        'TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall',
        'TheDerivedHistoryAndTheRequestKeepTheSameReplaySource',
        'TheFailedTraversalLeavesTheHistoryIdentityIntactForTheRetryRequest',
        'TheForkedRequestContinuesTheFailedHistoryAndClosesTurnTwo',
        'ThePostExecutePayloadCarriesTheUnchangedExecutionIdentity',
        'TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity',
    ],
}

_FLAKY_NAMES = set(base.FLAKY) | {
    "AThrowingStepEndObserverCannotInterruptErrorFinalization",
    "AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives",
    "AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn",
}
base.UNSTABLE = {
    f"M{i}": set(_FLAKY_NAMES) - set(COLLATERAL.get(f"M{i}", []))
    for i in range(1, 9)
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))

base.MUTATIONS = MUTATIONS
base.COLLATERAL = COLLATERAL


if __name__ == "__main__":
    if base.CHECK_ONLY:
        sys.exit(base.check_fragments())
    sys.exit(base.main())
