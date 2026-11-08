r"""§299 的变异测试（上游 `packages/core/agent-loop/tests/contract-regressions.spec.ts`
的 `describe('abort during tool execution ends the turn')` `:206`／`:259`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§298 沿用，
本片是第二十三次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨两份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）与
`src/Dsh.Session`（27 个 `.cs`），共 57 个文件；改
`ReactLoopAgent.cs`／`Session.cs`。只跑 `Dsh.AgentLoop.Tests.exe` ⇒
`extra` 来源限定在该工程。

判据名字（新建 `InjectionDeferralAcrossTurnsTests.cs`，自带
`StartAsync`／`RegisterTool`／`RunCancelledBatchAsync`／
`AppendOnSecondTurnAsync`／`ScriptedAdapter` 假接缝）：
  · T1 DISPOSAL = ADisposalCancellationParksTheResultContextInTheLastDurableSplice
  · T2 BATCH    = ACancelledToolBatchLeavesNoInjectedContextForTheFollowingTurn
  · T3 SECOND   = ASecondTurnPreStepAppendReachesOnlyThatTurnsRequest

⚠️ 三条分别盯住「拆解取消时 context 停在末条 durable splice、disposed 平衡回合」
「第一条工具就取消 ⇒ 第二条零执行、零注入落盘」「第二趟 pre-step `next()` 加料
只落在那一趟并抵达 `requests[1]`」。
第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、
不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ 按 §298 教训 `UNSTABLE` 在 `COLLATERAL` 之后**按标号做差集**，
避免同名既在两者里被 `observed()` 剔除后冒成 `missed`。
⚠️ 四层自愈沿用 §261–§298；**构建失败只看退出码**并另存原始输出；
不打 `if (false)`（`CS0162`）；片段不引入新 `using`；
按 §295 教训不碰 inbox／唤醒开关，八条全是数据内容类落点，避免全仓 TIMEOUT。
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
base.STEM = "mut-injection-deferral-across-turns"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 452
base.FLAKY = set(base.FLAKY)  # 骨架既有偶发族，跨工程沿用

AGENT = "ReactLoopAgent.cs"
SESSION = "Session.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
}

T1 = "ADisposalCancellationParksTheResultContextInTheLastDurableSplice"
T2 = "ACancelledToolBatchLeavesNoInjectedContextForTheFollowingTurn"
T3 = "ASecondTurnPreStepAppendReachesOnlyThatTurnsRequest"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# 取消收口的终局 reason（M1／M7 是一对互补的最窄落点）。
ABORTED_END = r"""            turnEnds = new AbortedTurnEnd(phase.AbortCause ?? new LegacyAgentCancel());"""

# post-execute 的 context 抵达 inbox 的唯一收口。
SPLICE_CONTEXT = r"""            context => Inbox.Splice(InboxTarget.NextStep, Inbox.NextStep.Count, 0, [context]))"""

# ReactLoopAgent 用户消息逐条落盘。
APPEND_USER = r"""                    Session.Append(new UserMessageEvent(message)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });"""

# enter 决定里的消息逐条落盘（M8 只截第一条 ⇒ 加料消息不落盘、不进请求）。
ENTER_MESSAGES = r"""            foreach (var message in enter.Messages)"""

# Session.DeriveMessages 交回定长数组。
DERIVED = r"""        return [.. _derived];"""

# Session.Commit 清快照缓存。
SNAPSHOT_CLEAR = r"""            _eventsSnapshot = null;"""

MUTATIONS = [
    (
        # ① 恒写 UserAgentCancel ⇒ T1 的 `AbortedTurnEnd(DisposedAgentCancel)` 红，
        #    T2 期望的正是 UserAgentCancel ⇒ 不红（最窄的互补落点之一）。
        "M1 取消终局恒写 user cancel",
        [(AGENT, ABORTED_END,
          r"""            turnEnds = new AbortedTurnEnd(new UserAgentCancel());""")],
        [T1],
    ),
    (
        # ② post-execute context 写错 ⇒ T1 的末条 splice inserted 逐字断言红；
        #    T2／T3 的第一趟没有 post-execute context ⇒ 这条回调根本不触发。
        "M2 post-execute context 文本写错",
        [(AGENT, SPLICE_CONTEXT,
          r"""            context => Inbox.Splice(InboxTarget.NextStep, Inbox.NextStep.Count, 0, [Messages.CreateUserMessage([new TextBlock("wrong")])]))""")],
        [T1],
    ),
    (
        # ③ 用户消息不落盘 ⇒ T2／T3 的 UserTexts 逐字断言红（§297 M6 同款）。
        "M3 用户消息不落盘",
        [(AGENT, APPEND_USER,
          r"""                    _ = message;""")],
        [T2, T3],
    ),
    (
        # ④ 用户消息文案改错 ⇒ T2／T3 的 UserTexts 逐字断言红（§297 M7 同款）。
        "M4 用户消息文案改错",
        [(AGENT, APPEND_USER,
          r"""                    Session.Append(new UserMessageEvent(Messages.CreateUserMessage(
                        [new TextBlock("wrong")]))
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });""")],
        [T2, T3],
    ),
    (
        # ⑤ 派生历史只留第一条 ⇒ 请求从日志派生时丢了第二趟的加料消息，
        #    T3 的 `Requests[1]` 不含 `new turn context` ⇒ 红（§298 M3 同款）。
        "M5 派生历史只留第一条",
        [(SESSION, DERIVED,
          r"""        return _derived.Count == 0 ? [] : [_derived[0]];""")],
        [T3],
    ),
    (
        # ⑥ 提交后不清事件快照 ⇒ SnapshotEvents() 读陈旧日志，
        #    三条的边界／终局／splice 断言一起红（§295 M7／§297 M8／§298 M6 同款；最宽）。
        "M6 提交后不清事件快照",
        [(SESSION, SNAPSHOT_CLEAR,
          r"""            _ = evt;""")],
        [T1, T2, T3],
    ),
    (
        # ⑦ 恒写 DisposedAgentCancel ⇒ T2 的 `AbortedTurnEnd(UserAgentCancel)` 红，
        #    T1 期望的正是 disposed ⇒ 不红；与 M1 互为对照。
        "M7 取消终局恒写 disposed",
        [(AGENT, ABORTED_END,
          r"""            turnEnds = new AbortedTurnEnd(new DisposedAgentCancel());""")],
        [T2],
    ),
    (
        # ⑧ enter 的消息只落第一条 ⇒ 第二趟 pre-step 追加的 `new turn context`
        #    不落盘、也不进请求 ⇒ T3 红；第一趟只有一条消息 ⇒ T1／T2 不红。
        "M8 enter 消息只落第一条",
        [(AGENT, ENTER_MESSAGES,
          r"""            foreach (var message in enter.Messages.Take(1))""")],
        [T3],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# 第一轮 `mut299a.log`：`RED=8 GREEN=0 OTHER=0`、**8 条 `missed=[]`**，
# 8 组同因既有落点共 **338** 条 `COLLATERAL`，
# 按日志 `ast.literal_eval` 自动生成，
# 并与 VERDICT TABLE 两处 `extra` 逐位对撞（§292 起的收口口径）。
# ⚠️ 零 `missed` 的 `expected` 一条都不收窄、不删变异、不补夹具；
# M3／M4／M5／M6 是打穿全仓的宽变异，标 `RED-BUT-COLLATERAL`，
# 不冒充窄判别性证据；M1／M2／M7／M8 是最窄的四条。
COLLATERAL = {
    'M1': [
        'ADisposalDuringAHeldRequestKeepsTheTwoStateStatusContractBalanced',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'ADisposalDuringTheHeldPreStepWindowClosesANoStepTurn',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'ReleasingTheHeldDecisionLeaksNeitherAnLlmCallNorAnAssistantSettlement',
        'TheFirstTypedCauseWinsForAnActiveTurn',
    ],
    'M2': [
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
    ],
    'M3': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelMidStepDropsEveryQueuedTailItem',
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
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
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
        'KeepsTheBoundaryNestingForASimpleTurn',
        'MixedSettledAndSameTickSendsPreserveOneTurnPerMessage',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PreservesIndependentMessageSourcesAcrossAnAdjacentSend',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload',
        'SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers',
        'SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    'M4': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelMidStepDropsEveryQueuedTailItem',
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
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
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
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    'M5': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
        'AFreshInstanceOverASeedLogStaysByteAlignedWithItsPredecessor',
        'ALaterTurnAppendExtendsThePreviousTurn',
        'AMidTurnForkSeedContinuesAsAResumeWithTheBranchedReply',
        'AOneShotAppendFailureDoesNotBlockTheNextFollowup',
        'APendingDecisionPublishesTheClaimedMessageVerbatim',
        'AReplayEnvelopeIsDetachedBeforeItIsLogged',
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'AnInjectDuringTheRequestWaterfallJoinsTheNextRequest',
        'AppendsAChangedPromptAfterCachedHistoryOnAnInHistoryRouteWhileTheSeriesContinues',
        'AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage',
        'AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'ConfigDrivenResumeSessionIdContinuesAPersistedSession',
        'ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest',
        'DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees',
        'DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving',
        'DisposingThePluginFiberRemovesAllFourListeners',
        'DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep',
        'EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults',
        'EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary',
        'EmptiesEveryActiveTailNotJustTheLatest',
        'EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest',
        'EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix',
        'FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'ReservesAnEmptyHeadBeforeUserHistoryAndReplacesItWhenAPromptAppears',
        'RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload',
        'RoundTripsToolCallsThroughTheScheduler',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
        'TheDerivedHistoryAndTheRequestKeepTheSameReplaySource',
        'TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    'M6': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelDuringTheHeldPreStepWindowBeatsAReleasedEnterDecision',
        'ACancelDuringThePreStepWaterfallBeatsTheRejection',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancellationAfterTheRecoveryWaterfallBeatsALateRetry',
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ACapOfOneStartsNoSecondCallBeforeTheFirstSettles',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADelegatingListenerCannotMutateTheSeedSoTheFoldStaysLogTrue',
        'ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch',
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'ADisposalDropsTheQueuedTailWithoutAnyDurableTrace',
        'ADisposalDuringAHeldRequestKeepsTheTwoStateStatusContractBalanced',
        'ADisposalDuringTheHeldPreStepWindowClosesANoStepTurn',
        'ADuplicateAdapterRegistrationIsRejectedWithoutReplacingTheOriginalRoute',
        'AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary',
        'AFollowupOpensOneTurnAndOneStep',
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
        'AForkedAgentContinuesTurnNumbersAfterTheSeedLog',
        'AFreshInstanceOverASeedLogStaysByteAlignedWithItsPredecessor',
        'AHeldRequestIsNotIdleBeforeDisposalAndConvergesAfterIt',
        'ALatchedWakeAfterAnAbortIsReplayedAtConvergence',
        'ALaterTurnAppendExtendsThePreviousTurn',
        'AMaintenanceWakeIsLatchedAndReplayedAtConvergence',
        'AMidTurnForkSeedClosesTheOpenTurnThenStartsAtTurnThree',
        'AMidTurnForkSeedContinuesAsAResumeWithTheBranchedReply',
        'AModelLessAgentNamesTheRequestWaterfallAndClosesOneBalancedTurn',
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'AOneShotAppendFailureDoesNotBlockTheNextFollowup',
        'APendingDecisionPublishesTheClaimedMessageVerbatim',
        'APersistentStepCloseVetoStillPublishesTheTerminalStatus',
        'APreCommitSettlementVetoIsNotOfferedToRequestRecovery',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreCommitThrowPreservesBothQueuedInputsWithoutAnyDurableTrace',
        'APreCommitTurnStartRejectionLeavesNoDurableTurnState',
        'APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked',
        'APreStepListenerCanRewriteTheMessages',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'ARecoveryWaterfallThatRunsToCompletionStillClosesOneBalancedTurn',
        'ARejectedClaimedPromptLeavesNoStepOrUserMessage',
        'ARejectedTurnEndAppendIsContainedWithoutRetry',
        'AReplayEnvelopeIsDetachedBeforeItIsLogged',
        'AResumedInstanceLogsAResumeReasonAndInheritsTheSameModelEffort',
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AStepStartObserverFailureCannotChangeASuccessfulTurn',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep',
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'ATurnEndObserverFailureIsContainedAndTheLoopSurvives',
        'ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns',
        'AWakeAfterAnAbortStartsTheNextTurnInsteadOfJoiningTheAbortedOne',
        'AbandonsTheStartedAttemptWhenFinalBlockAssemblyFails',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnAgentWithoutProviderOrModelFailsWithAClearError',
        'AnAssistantReplaySourceRecordsProviderModelAndEnvelopeVerbatim',
        'AnEmptyFirstBatchOwnsTheTurnBoundaryWithoutSpendingAModelCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'AnInjectedMessageDoesNotWakeTheDriver',
        'AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode',
        'AnUnregisteredRouteIsToleratedByThePreparation',
        'AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage',
        'AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'CancelOnAnIdleAgentIsANoOpAndTheNextPromptStillRuns',
        'CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch',
        'ClearsAPreviousCapacityWhenTheNextRouteAdvertisesNone',
        'ClearsBothPendingListsAsDurableCancellations',
        'ClosesANoStepTurnWhenToolOrderNamesAnUnregisteredTool',
        'ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep',
        'CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst',
        'ContainsAStepEndObserverFailureWithoutChangingContinuation',
        'ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest',
        'CreatesConfiguredAgentsWithTheirEffortOnBothRequestAndHeader',
        'DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees',
        'DisposingThePluginFiberRemovesAllFourListeners',
        'DistinguishesNeverExistedFromNoneRetained',
        'DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep',
        'DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart',
        'DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery',
        'DoesNotRetryWhenTheRecoveryListenerFails',
        'DropsAHalfStreamedToolCallAndKeepsTheCompletedTextBeforeIt',
        'DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource',
        'EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults',
        'EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary',
        'EachTurnGetsItsOwnLocalHeaderWhileTheLogHeaderIsDetached',
        'EveryAgentsConfiguredCapReachesItsOwnScheduler',
        'EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest',
        'EveryRequestHeaderRebuildsByteEqualFromItsOwnLogPrefix',
        'EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix',
        'FinalizesNothingWhenCancelledBeforeAnyVisibleContent',
        'FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled',
        'ForwardsAToolHarnessErrorOntoTheToolResultEvent',
        'HonorsAConfiguredToolOrderInTheHeaderAndTheDispatchedRequest',
        'KeepInboxParksQueuedWorkAfterAnActiveTurnAborts',
        'KeepsAModelAdapterCallbackSendInTheFollowingTurn',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'KeepsMaxTokensOutOfTheNextTurn',
        'KeepsMaxTokensStickyAcrossALaterCompletedStep',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'LetsCancellationWinOverARetryAction',
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne',
        'LogsAnAdapterOwnedMaxTokensDefaultBeforeDispatch',
        'LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest',
        'MixedSettledAndSameTickSendsPreserveOneTurnPerMessage',
        'NormalizesSpliceCoordinatesRejectsDuplicateIdentitiesAndReportsMissingRemovals',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PassesThroughNonJsonArgumentsWithoutCrashing',
        'PreservesAnExplicitAgentMaxTokensAcrossAProviderSwitch',
        'PreservesIndependentMessageSourcesAcrossAnAdjacentSend',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'PreservesTheStreamFailureWhenItsDurableSettlementIsRejected',
        'PublishesOneDenseAttemptAndCommitsOneMessageWithTheExactStream',
        'RecordsAPresentationMetaPayloadOnTheToolResultEvent',
        'RecordsASecondCapacityWhenTheRouteChanges',
        'RecordsAndDeduplicatesARouteWhoseAdapterAdvertisesNoCapacity',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'RecordsCapacityOnceAndSkipsItWhileTheRouteIsUnchanged',
        'RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim',
        'RecordsNormalizedModelErrorsOnTheTurnBoundary',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'ReleasingTheHeldDecisionLeaksNeitherAnLlmCallNorAnAssistantSettlement',
        'RematerializesTheAdapterMaxTokensAfterAProviderSwitch',
        'ReplaysASessionLogIntoAnIdenticalDerivedHistory',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering',
        'ResumedInstancesInheritTheEffortOnlyForTheSameModel',
        'RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader',
        'RollingPoolStartsAtMostTheCapAndReplenishesAsCallsSettle',
        'RoundTripsToolCallsThroughTheScheduler',
        'SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers',
        'SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
        'StepStartIsVisibleInTheSnapshotWhenItsObserverFires',
        'StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive',
        'SupportsPerTurnEffortChangesAndRestoresTheEffectiveValue',
        'SurfacesMaxTokensAsTheTurnEndReason',
        'TheDerivedHistoryAndTheRequestKeepTheSameReplaySource',
        'TheFirstRequestLogsOneInitialHeader',
        'TheFirstTypedCauseWinsForAnActiveTurn',
        'TheRequestIsDispatchedAfterTheStepIsOpened',
        'TheRequestWaterfallCanSupplyTheModelForAModellessAgent',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TheSamePluginBlocksADestructivePromptInsideANoStepTurn',
        'TheSameWaterfallRetriesWhenItIsNotCancelled',
        'TheToolHistoryUpdateIdentitiesComeFromTheLoggedDeveloperMessages',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
        'UsesAnEmptyObjectWhenToolCallArgumentsAreEmpty',
        'WhenIdleWaitsForTheActivityThatReplacedTheOneItStartedWaitingOn',
    ],
    'M7': [
        'ACancelDuringTheHeldPreStepWindowBeatsAReleasedEnterDecision',
        'ACancelDuringThePreStepWaterfallBeatsTheRejection',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancellationAfterTheRecoveryWaterfallBeatsALateRetry',
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch',
        'ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep',
        'DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery',
        'FinalizesNothingWhenCancelledBeforeAnyVisibleContent',
        'LetsCancellationWinOverARetryAction',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'TheFirstTypedCauseWinsForAnActiveTurn',
    ],
    'M8': [
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
    ],
}

# ⚠️ §298 第二轮实测：`UNSTABLE` 与 `COLLATERAL` 同名会互相打架
# （前者把红名从 `observed()` 剔除、后者把同名加进 `expected` ⇒ 必冒 `missed`）
# ⇒ 只在 `COLLATERAL` 之后按标号做差集。偶发族双保险：骨架 `FLAKY` 全集
# 写进 `UNSTABLE`（红了不算 `extra`、不红不算 `missed`），但凡该标号已经
# 把它收进 `COLLATERAL` 的就剔除，保留稳定同因落点的判别性。
_FLAKY_NAMES = set(base.FLAKY) | {
    "AThrowingStepEndObserverCannotInterruptErrorFinalization",
    "AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives",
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
