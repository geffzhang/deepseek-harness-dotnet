r"""§302 的变异测试（上游 `packages/core/agent-loop/tests/loop.spec.ts`
的 `describe('agent loop')` `:1759`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§301 沿用，
本片是第二十六次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨两份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）与
`src/Dsh.Session`（27 个 `.cs`），共 57 个文件；改
`ReactLoopAgent.cs`／`Session.cs`／`SessionStore.cs`。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源限定在该工程。

判据名字（新建 `ReentrantSendContainmentTests.cs`，自带
`StartAsync`／`InstallReentrantObserver`／`WaitBoundedAsync`／`ScriptedAdapter` 假接缝）：
  · T1 BALANCED = AReentrantSendDuringInboxPublicationKeepsOneBalancedTurn
  · T2 DURABLE  = AReentrantSendLeavesNoDurableMessageOrSecondSplice
  · T3 OUTSIDE  = ASendOutsideThePublicationWindowStillOpensTheFollowingTurn

⚠️ 三条分别盯住「重入 send 之后只开一个平衡回合」「重入消息零落盘、
splice 逐格只剩插入＋认领删除」「观察窗口之外再发一条真的开第二个回合
（否定断言的成功路径正对照）」。
第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、
不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ 按 §298 教训 `UNSTABLE` 在 `COLLATERAL` 之后**按标号做差集**。
⚠️ 四层自愈沿用 §261–§301；**构建失败只看退出码**并另存原始输出；
不打 `if (false)`（`CS0162`）；片段不引入新 `using`；
按 §295 教训不碰 inbox／唤醒开关（除 M8 只换消息内容），八条全是
数据内容类落点，避免全仓 TIMEOUT。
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
base.STEM = "mut-reentrant-send-containment"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 461
base.FLAKY = set(base.FLAKY)  # 骨架既有偶发族，跨工程沿用

AGENT = "ReactLoopAgent.cs"
SESSION = "Session.cs"
STORE = "SessionStore.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
    STORE: base.SOURCES["Dsh.Session"] / STORE,
}

T1 = "AReentrantSendDuringInboxPublicationKeepsOneBalancedTurn"
T2 = "AReentrantSendLeavesNoDurableMessageOrSecondSplice"
T3 = "ASendOutsideThePublicationWindowStillOpensTheFollowingTurn"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# 提交窗口的重入守卫（本片最核心的一行）。
REENTRY_GUARD = r"""        if (publication is { Appending: true })
        {
            throw new InvalidOperationException(
                "session append cannot reenter while another append is being published");
        }"""

# 提交后观察者分发（长锚点：短 `foreach (var callback in callbacks)` 全仓有 4 处）。
OBSERVER_LOOP = r"""            foreach (var callback in callbacks)
            {
                try
                {
                    var returned = callback();
                    ObserveRejection(returned);
                }"""

# 正常回合的终局收口（不在 no-step 分支里；短锚点已核唯一）。
TURN_END = r"""            Session.Append(new TurnEndEvent(turn, turnEnds ?? new CompletedTurnEnd()));"""

# Send 把消息插进 inbox 的唯一收口。
SEND_SPLICE = r"""        _ = Inbox.Splice(resolvedTarget, int.MaxValue, 0, [message]);"""

# 助手消息落盘时用的内容块。
LIVE_BLOCKS = r"""                    live.Blocks(),"""

# ReactLoopAgent 用户消息逐条落盘。
APPEND_USER = r"""                    Session.Append(new UserMessageEvent(message)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });"""

# Session.Commit 清快照缓存。
SNAPSHOT_CLEAR = r"""            _eventsSnapshot = null;"""

MUTATIONS = [
    (
        # ① 去掉重入守卫 ⇒ 观察窗口里的 Followup 真的落盘、造第三条 splice，
        #    T2／T3 的逐字断言红。T1 只判回合／终局／请求／Idle，仍绿。
        #    ⚠️ 第一轮实测 T1 也红（extra 里就是本片判据名）⇒ 按实测补进 expected，
        #    不预判、不改宽 `expected` 去凑；旧红单一条不搬。
        "M1 去掉提交窗口的重入守卫",
        [(SESSION, REENTRY_GUARD,
          r"""        _ = publication;""")],
        [T1, T2, T3],
    ),
    (
        # ② 观察者一个都不跑 ⇒ `reentrant == 0` 的正对照三条全红
        #    （不是「守卫把整条循环废掉」的假绿）。
        "M2 提交后观察者一个都不跑",
        [(STORE, OBSERVER_LOOP,
          r"""            foreach (var callback in Array.Empty<Func<object?>>())
            {
                try
                {
                    var returned = callback();
                    ObserveRejection(returned);
                }""")],
        [T1, T2, T3],
    ),
    (
        # ③ ⚠️ 第一版改 `turnEnds ?? new CompletedTurnEnd()` 的 fallback ⇒ GREEN：
        #    正常回合 `turnEnds = stepEnd`（非 null），fallback 根本不执行
        #    ⇒ 改的行不在被判路径上（§198「删了绿」四因之一）。按「换落点别补夹具」
        #    改成强制写 aborted（保留 `turnEnds` 的读取，避免未使用警告）。
        #    ⇒ T1 的 CompletedTurnEnd 红（T2／T3 不判终局类型）。
        "M3 正常回合终局强制写成 aborted",
        [(AGENT, TURN_END,
          r"""            _ = turnEnds;
            Session.Append(new TurnEndEvent(turn, new AbortedTurnEnd(new UserAgentCancel())));""")],
        [T1],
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
        # ⑤ 用户消息不落盘 ⇒ T2／T3 的 UserTexts 红（§297 M6 同款）。
        "M5 用户消息不落盘",
        [(AGENT, APPEND_USER,
          r"""                    _ = message;""")],
        [T2, T3],
    ),
    (
        # ⑥ 助手消息内容块写错 ⇒ T2 的 `[TextBlock("first")]` 红（§297 M5 同款）。
        "M6 助手消息内容块写错",
        [(AGENT, LIVE_BLOCKS,
          r"""                    [new TextBlock("wrong")],""")],
        [T2],
    ),
    (
        # ⑦ 提交后不清事件快照 ⇒ SnapshotEvents() 读陈旧日志，
        #    三条的边界／终局／splice 断言一起红（§295 M7／§297 M8／§298 M6 同款；最宽）。
        "M7 提交后不清事件快照",
        [(SESSION, SNAPSHOT_CLEAR,
          r"""            _ = evt;""")],
        [T1, T2, T3],
    ),
    (
        # ⑧ Send 层把消息内容换错（只换内容、不碰 splice／唤醒）⇒
        #    T2／T3 的 UserTexts 与 splice inserted 逐字红；与 M4 的落盘层互补。
        "M8 Send 层把消息内容换错",
        [(AGENT, SEND_SPLICE,
          r"""        _ = Inbox.Splice(resolvedTarget, int.MaxValue, 0, [Messages.CreateUserMessage([new TextBlock("wrong")])]);""")],
        [T2, T3],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# ⚠️ 第一轮 `mut302a.log` 的 M3 是 GREEN（fallback 不在被判路径上），已换落点；
# M1 的 `extra` 含本片 T1，已按实测补进 expected。⇒ 取 `mut302b.log` 为准，
# 旧红单一条不搬。
# 换落点后第一轮 `mut302b.log`：`RED=8 GREEN=0 OTHER=0`、**8 条 `missed=[]`**，
# 7 组同因既有落点共 **483** 条 `COLLATERAL`（M1 的 `extra=[]`），
# 按日志 `ast.literal_eval` 自动生成，
# 并与 VERDICT TABLE 两处 `extra` 逐位对撞（§292 起的收口口径）。
# ⚠️ 零 `missed` 的 `expected` 一条都不收窄、不删变异、不补夹具；
# M1 是本片守卫后果的最窄证据，M2／M7 是打穿全仓的宽变异，
# 标 `RED-BUT-COLLATERAL`，不冒充窄判别性证据。
COLLATERAL = {
    'M1': [],
    'M2': [
        'ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'AStepStartObserverFailureCannotChangeASuccessfulTurn',
        'ATurnEndObserverFailureIsContainedAndTheLoopSurvives',
        'ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns',
        'AgentCreatedFiresStartupForCreateAndResumeForResume',
        'AgentDisposeReleasesWriteOwnershipOfItsStoredSession',
        'ClearsTheRetainedNodeWhenAReplacementCitesIt',
        'ConfigDrivenCreateUsesAFreshSessionPerRun',
        'ConfigDrivenResumeSessionIdContinuesAPersistedSession',
        'ContainsAStepEndObserverFailureWithoutChangingContinuation',
        'DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource',
        'FollowsANewSnapshotOnTheSameSession',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'OwnerUnloadDrainsBeforeUnregisteringAndBeforeDetachingTheSession',
        'RecordsNormalizedModelErrorsOnTheTurnBoundary',
        'RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload',
        'ResumeCannotCrashRepairATurnOwnedByALiveAgent',
        'ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader',
        'ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering',
        'StepStartIsVisibleInTheSnapshotWhenItsObserverFires',
        'TheSamePluginBlocksADestructivePromptInsideANoStepTurn',
        'UpdatesTheProjectionCellBeforeSessionObserversRun',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    'M3': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch',
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'ADisposalCancellationParksTheResultContextInTheLastDurableSplice',
        'ADisposalDuringAHeldRequestKeepsTheTwoStateStatusContractBalanced',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'ADisposalDuringTheHeldPreStepWindowClosesANoStepTurn',
        'ADuplicateAdapterRegistrationIsRejectedWithoutReplacingTheOriginalRoute',
        'AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary',
        'AFollowupOpensOneTurnAndOneStep',
        'AModelLessAgentNamesTheRequestWaterfallAndClosesOneBalancedTurn',
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'APendingDecisionPublishesTheClaimedMessageVerbatim',
        'APersistentStepCloseVetoStillPublishesTheTerminalStatus',
        'APreCommitSettlementVetoIsNotOfferedToRequestRecovery',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder',
        'ARejectedClaimedPromptLeavesNoStepOrUserMessage',
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASecondTurnPreStepAppendReachesOnlyThatTurnsRequest',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AStepStartObserverFailureCannotChangeASuccessfulTurn',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'ATurnEndObserverFailureIsContainedAndTheLoopSurvives',
        'ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns',
        'AbandonsTheStartedAttemptWhenFinalBlockAssemblyFails',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnAgentWithoutProviderOrModelFailsWithAClearError',
        'AnEmptyFirstBatchOwnsTheTurnBoundaryWithoutSpendingAModelCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode',
        'AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage',
        'AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep',
        'ContainsAStepEndObserverFailureWithoutChangingContinuation',
        'ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest',
        'DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees',
        'DisposingThePluginFiberRemovesAllFourListeners',
        'DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep',
        'DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart',
        'DoesNotRetryWhenTheRecoveryListenerFails',
        'DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource',
        'EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary',
        'HonorsAConfiguredToolOrderInTheHeaderAndTheDispatchedRequest',
        'KeepsAModelAdapterCallbackSendInTheFollowingTurn',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'KeepsMaxTokensOutOfTheNextTurn',
        'KeepsMaxTokensStickyAcrossALaterCompletedStep',
        'LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest',
        'MixedSettledAndSameTickSendsPreserveOneTurnPerMessage',
        'PreservesIndependentMessageSourcesAcrossAnAdjacentSend',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'PreservesTheStreamFailureWhenItsDurableSettlementIsRejected',
        'RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim',
        'RecordsNormalizedModelErrorsOnTheTurnBoundary',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'ReleasingTheHeldDecisionLeaksNeitherAnLlmCallNorAnAssistantSettlement',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'RoundTripsToolCallsThroughTheScheduler',
        'SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'StepStartIsVisibleInTheSnapshotWhenItsObserverFires',
        'SurfacesMaxTokensAsTheTurnEndReason',
        'TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall',
        'TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder',
        'TheFirstTypedCauseWinsForAnActiveTurn',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TheSamePluginBlocksADestructivePromptInsideANoStepTurn',
        'TheSameWaterfallRetriesWhenItIsNotCancelled',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
        'TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest',
        'WhenIdleWaitsForTheActivityThatReplacedTheOneItStartedWaitingOn',
    ],
    'M4': [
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
        'ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder',
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASecondTurnPreStepAppendReachesOnlyThatTurnsRequest',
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
        'TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall',
        'TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    'M5': [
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
        'ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder',
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASecondTurnPreStepAppendReachesOnlyThatTurnsRequest',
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
        'TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall',
        'TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder',
        'TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    'M6': [
        'ACancelledToolBatchLeavesNoInjectedContextForTheFollowingTurn',
        'ADisposalCancellationParksTheResultContextInTheLastDurableSplice',
        'ADuplicateAdapterRegistrationIsRejectedWithoutReplacingTheOriginalRoute',
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
        'AMidTurnForkSeedContinuesAsAResumeWithTheBranchedReply',
        'ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder',
        'AReplacedToolResultKeepsTheModelCallIdAndTheReplacementContent',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnAssistantReplaySourceRecordsProviderModelAndEnvelopeVerbatim',
        'AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage',
        'AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'ContainsAStepEndObserverFailureWithoutChangingContinuation',
        'DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees',
        'DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep',
        'DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource',
        'EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults',
        'EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest',
        'ForwardsAToolHarnessErrorOntoTheToolResultEvent',
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PassesThroughNonJsonArgumentsWithoutCrashing',
        'RecordsAPresentationMetaPayloadOnTheToolResultEvent',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim',
        'ReplaysASessionLogIntoAnIdenticalDerivedHistory',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'RoundTripsToolCallsThroughTheScheduler',
        'TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall',
        'TheDerivedHistoryAndTheRequestKeepTheSameReplaySource',
        'TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder',
        'ThePostExecutePayloadCarriesTheUnchangedExecutionIdentity',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TheSameWaterfallRetriesWhenItIsNotCancelled',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
        'TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest',
        'UsesAnEmptyObjectWhenToolCallArgumentsAreEmpty',
    ],
    'M7': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelDuringTheHeldPreStepWindowBeatsAReleasedEnterDecision',
        'ACancelDuringThePreStepWaterfallBeatsTheRejection',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancellationAfterTheRecoveryWaterfallBeatsALateRetry',
        'ACancelledToolBatchLeavesNoInjectedContextForTheFollowingTurn',
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ACapOfOneStartsNoSecondCallBeforeTheFirstSettles',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADelegatingListenerCannotMutateTheSeedSoTheFoldStaysLogTrue',
        'ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch',
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'ADisposalCancellationParksTheResultContextInTheLastDurableSplice',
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
        'ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder',
        'ARejectedClaimedPromptLeavesNoStepOrUserMessage',
        'ARejectedTurnEndAppendIsContainedWithoutRetry',
        'AReplacedToolResultKeepsTheModelCallIdAndTheReplacementContent',
        'AReplayEnvelopeIsDetachedBeforeItIsLogged',
        'AResumedInstanceLogsAResumeReasonAndInheritsTheSameModelEffort',
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASecondTurnPreStepAppendReachesOnlyThatTurnsRequest',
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
        'TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall',
        'TheDerivedHistoryAndTheRequestKeepTheSameReplaySource',
        'TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder',
        'TheFirstRequestLogsOneInitialHeader',
        'TheFirstTypedCauseWinsForAnActiveTurn',
        'ThePostExecutePayloadCarriesTheUnchangedExecutionIdentity',
        'TheRequestIsDispatchedAfterTheStepIsOpened',
        'TheRequestWaterfallCanSupplyTheModelForAModellessAgent',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TheSamePluginBlocksADestructivePromptInsideANoStepTurn',
        'TheSameWaterfallRetriesWhenItIsNotCancelled',
        'TheToolHistoryUpdateIdentitiesComeFromTheLoggedDeveloperMessages',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
        'TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest',
        'UsesAnEmptyObjectWhenToolCallArgumentsAreEmpty',
        'WhenIdleWaitsForTheActivityThatReplacedTheOneItStartedWaitingOn',
    ],
    'M8': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancelledToolBatchLeavesNoInjectedContextForTheFollowingTurn',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'ADisposalCancellationParksTheResultContextInTheLastDurableSplice',
        'ADisposalDropsTheQueuedTailWithoutAnyDurableTrace',
        'ADuplicateAdapterRegistrationIsRejectedWithoutReplacingTheOriginalRoute',
        'AFollowupOpensOneTurnAndOneStep',
        'AHeldRequestIsNotIdleBeforeDisposalAndConvergesAfterIt',
        'ALatchedWakeAfterAnAbortIsReplayedAtConvergence',
        'AMaintenanceWakeIsLatchedAndReplayedAtConvergence',
        'AOneShotAppendFailureDoesNotBlockTheNextFollowup',
        'APendingDecisionPublishesTheClaimedMessageVerbatim',
        'APreCommitThrowPreservesBothQueuedInputsWithoutAnyDurableTrace',
        'APreCommitTurnStartRejectionLeavesNoDurableTurnState',
        'ARecoveryWaterfallThatRunsToCompletionStillClosesOneBalancedTurn',
        'AReentrantCancelAtClaimTimeStopsTheStepBeforeItStarts',
        'ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder',
        'ASecondTurnPreStepAppendReachesOnlyThatTurnsRequest',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AWakeAfterAnAbortStartsTheNextTurnInsteadOfJoiningTheAbortedOne',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'AnInjectDuringTheRequestWaterfallJoinsTheNextRequest',
        'AnInjectedMessageDoesNotWakeTheDriver',
        'AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage',
        'AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage',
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
        'PreservesIndependentMessageSourcesAcrossAnAdjacentSend',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload',
        'SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall',
        'TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TheSamePluginBlocksADestructivePromptInsideANoStepTurn',
        'TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
}

# ⚠️ §298 第二轮实测：`UNSTABLE` 与 `COLLATERAL` 同名会互相打架
# ⇒ 只在 `COLLATERAL` 之后按标号做差集，偶发族双保险仍保留。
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
