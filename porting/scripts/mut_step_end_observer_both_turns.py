r"""§307 的变异测试（上游 `packages/core/agent-loop/tests/contract-regressions.spec.ts`
的 `:1137`：post-commit 的 `step/end` 观察者抛错不改成功回合、顺序契约、第二回合照常跑完）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§306 沿用，
本片是第三十一次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨两份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）与
`src/Dsh.Session`（27 个 `.cs`），共 57 个文件。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源限定在该工程。

判据名字（新建 `StepEndObserverBothTurnsTests.cs`）：
  · T1 FIRST  = AStepEndObserverFailureKeepsTheFirstTurnBalancedAndCompleted
  · T2 ORDER  = TheStepEndPrecedesItsTurnEndInBothIndependentTurns
  · T3 SECOND = ASecondTurnCompletesWithPairedStepBoundariesAfterTheObserverThrows

⚠️ **选片推翻账本连写多次的「`:1137` 与 §255 同族」**：那是跨文件串格 ——
§255 的 `ContainsAStepEndObserverFailureWithoutChangingContinuation` 对应
`loop.spec.ts:1729`（同回合两步工具续跑、只发一次 `send`），不判五格
`boundaryCounts`／`agent/error` 零／`stepEndIdx < turnEndIdx`／两个独立回合；
`BoundaryObserverContainmentTests` 三条挂 `step/start`／`turn/start`／`turn/end`；
`:1176` 是错误定稿路径。全仓零命中「成功回合 ＋ `step/end` 观察者抛错
＋ 两个独立回合 ＋ 五格边界平衡 ＋ 跨回合顺序契约」这一条链。

⚠️ M1／M2 是 containment 同一条接缝的两个方向（吞错 ⇒ 放行／根本不调观察者）；
M6 只碰 T3 的用户文本逐字。第一轮 `COLLATERAL` 留空，按实测逐条点名补，
不预判、不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ 按 §298 教训 `UNSTABLE` 在 `COLLATERAL` 之后**按标号做差集**。
⚠️ `InvokeEventObservers` 的短 `foreach (var callback in callbacks)` 全仓 6 处
⇒ catch 段整段锚定（§302 教训）。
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
base.STEM = "mut-step-end-observer-both-turns"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 476
base.FLAKY = set(base.FLAKY)

AGENT = "ReactLoopAgent.cs"
SESSION = "Session.cs"
STORE = "SessionStore.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
    STORE: base.SOURCES["Dsh.Session"] / STORE,
}

T1 = "AStepEndObserverFailureKeepsTheFirstTurnBalancedAndCompleted"
T2 = "TheStepEndPrecedesItsTurnEndInBothIndependentTurns"
T3 = "ASecondTurnCompletesWithPairedStepBoundariesAfterTheObserverThrows"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# 提交后观察者失败的 containment：整段锚定（短 foreach 全仓 6 处）。
CONTAINMENT = r"""                catch (Exception error)
                {
                    // 提交点之后的观察者失败一律吞掉：事件已经进了日志，把它变回失败
                    // 只会让调用方以为"没记上"。
                    Log($"session \"{Id}\": {EventEvent} listener threw: {Describe(error)}");
                }"""

# Session.Commit 调用提交后观察者的那一格。
COMMIT_INVOKE = r"""            if (publication is not null && callbacks is not null)
            {
                publication.InvokeEventObservers(evt, callbacks);
            }"""

# finally 里的 step/end 追加。
STEP_END = r"""                    Session.Append(new StepEndEvent(turn, step));"""

# 回合号递增。
TURN_PLUS = r"""        var turn = phase.Turn + 1;"""

# 回合终局。
TURN_END = r"""            Session.Append(new TurnEndEvent(turn, turnEnds ?? new CompletedTurnEnd()));"""

# 用户消息落盘。
APPEND_USER = r"""                    Session.Append(new UserMessageEvent(message)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });"""

# 助手消息内容块。
LIVE_BLOCKS = r"""                var message = Messages.CreateAssistantMessage(
                    live.Blocks(),
                    request.Options.Provider,"""

# Session.Commit 清快照缓存。
SNAPSHOT_CLEAR = r"""            _eventsSnapshot = null;"""

MUTATIONS = [
    (
        # ① containment 不再吞错 ⇒ step/end 观察者抛错冒出 append，
        #    成功回合被改写成 error，"真的抛过一次"仍是正对照。
        "M1 提交后观察者失败不再吞",
        [(STORE, CONTAINMENT,
          r"""                catch (Exception error)
                {
                    _ = error;
                    throw;
                }""")],
        [T1, T2, T3],
    ),
    (
        # ② 提交后观察者根本不被调用 ⇒ 三条的「观察者真的抛过一次」正对照全红；
        #    与 M1 互补：一个放行、一个不跑。
        "M2 提交后观察者不调用",
        [(SESSION, COMMIT_INVOKE,
          r"""            if (publication is not null && callbacks is not null)
            {
                _ = callbacks;
            }""")],
        [T1, T2, T3],
    ),
    (
        # ③ step/end 换成 step/start ⇒ 顺序契约与边界配对一起红（宽变异）。
        "M3 step/end 写成 step/start",
        [(AGENT, STEP_END,
          r"""                    Session.Append(new StepStartEvent(turn, step));""")],
        [T1, T2, T3],
    ),
    (
        # ④ 回合号不递增 ⇒ 两回合坐标与末条 turn 号红（宽变异）。
        "M4 回合号不递增",
        [(AGENT, TURN_PLUS,
          r"""        var turn = phase.Turn;""")],
        [T1, T2, T3],
    ),
    (
        # ⑤ 终局强制写成 error ⇒ T1／T3 的 CompletedTurnEnd 红（§302 教训：
        #    只改 `?? new CompletedTurnEnd()` 的 fallback 不在正常路径上会 GREEN，
        #    所以整句换掉，不碰 fallback）。
        "M5 终局强制写成 error",
        [(AGENT, TURN_END,
          r"""            Session.Append(new TurnEndEvent(
                turn,
                new ErrorTurnEnd(new LlmFailure("wrong", "WRONG"))));""")],
        [T1, T3],
    ),
    (
        # ⑥ 用户消息文案写错 ⇒ 只有 T3 的 `again` 逐字红（§305 M6 同款，最窄）。
        "M6 用户消息文案写错",
        [(AGENT, APPEND_USER,
          r"""                    Session.Append(new UserMessageEvent(Messages.CreateUserMessage(
                        [new TextBlock("wrong")]))
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });""")],
        [T3],
    ),
    (
        # ⑦ 助手消息内容块写错 ⇒ 三条的 AssistantTexts 逐字红（宽变异）。
        "M7 助手消息内容块写错",
        [(AGENT, LIVE_BLOCKS,
          r"""                var message = Messages.CreateAssistantMessage(
                    [new TextBlock("wrong")],
                    request.Options.Provider,""")],
        [T1, T2, T3],
    ),
    (
        # ⑧ 提交后不清事件快照 ⇒ 三条读的 SnapshotEvents 是陈旧日志（§295 M7／§305 M8；最宽）。
        "M8 提交后不清事件快照",
        [(SESSION, SNAPSHOT_CLEAR,
          r"""            _ = evt;""")],
        [T1, T2, T3],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# 第一轮 `mut307a.log`：`RED=8 GREEN=0 OTHER=0`、**8 条 `missed=[]`**、
# 8 组同因 `extra` 共 **472** 条（逐变异行与 VERDICT TABLE 两处 `extra`
# 由 `ast.literal_eval` 解析后逐位对撞一致；写文件再跑，不用 heredoc）。
# ⇒ 全部进 `COLLATERAL`（M1 6／M2 28／M3 24／M4 35／M5 96／M6 63／M7 45／M8 175）。
# ⚠️ 8 条 `expected` 一条都不收窄：零 `missed`，且 `extra` 里没有本片三条判据
# ⇒ 不补 expected、不补夹具、不换落点。
# ⚠️ M1（不再吞错）只带 6 条 collateral、M2（观察者不调用）28 条，
# 是同一条 containment 接缝两个方向的最窄证据；M6 只碰 T3 的用户文本逐字。
# M5（终局强制 error）／M8（不清快照）是打穿全仓的宽变异，
# 标 `RED-BUT-COLLATERAL`，不冒充窄判别性证据。
COLLATERAL = {
    'M1': [
        'AReentrantSendDuringInboxPublicationKeepsOneBalancedTurn',
        'AReentrantSendLeavesNoDurableMessageOrSecondSplice',
        'ASendOutsideThePublicationWindowStillOpensTheFollowingTurn',
        'AStepStartObserverFailureCannotChangeASuccessfulTurn',
        'ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns',
        'ContainsAStepEndObserverFailureWithoutChangingContinuation',
    ],
    'M2': [
        'ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'AReentrantSendDuringInboxPublicationKeepsOneBalancedTurn',
        'AReentrantSendLeavesNoDurableMessageOrSecondSplice',
        'ASendOutsideThePublicationWindowStillOpensTheFollowingTurn',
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
        'ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle',
        'AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary',
        'APersistentStepCloseVetoStillPublishesTheTerminalStatus',
        'ARejectedTurnEndAppendIsContainedWithoutRetry',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AStepStartObserverFailureCannotChangeASuccessfulTurn',
        'AgentCreatedFiresStartupForCreateAndResumeForResume',
        'ContainsAStepEndObserverFailureWithoutChangingContinuation',
        'EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults',
        'EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary',
        'EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest',
        'EveryRequestHeaderRebuildsByteEqualFromItsOwnLogPrefix',
        'EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix',
        'FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled',
        'KeepsMaxTokensStickyAcrossALaterCompletedStep',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader',
        'ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering',
        'RoundTripsToolCallsThroughTheScheduler',
        'StepStartIsVisibleInTheSnapshotWhenItsObserverFires',
        'ThePostExecutePayloadCarriesTheUnchangedExecutionIdentity',
    ],
    'M4': [
        'ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle',
        'AForkedAgentContinuesTurnNumbersAfterTheSeedLog',
        'AMidTurnForkSeedClosesTheOpenTurnThenStartsAtTurnThree',
        'ASecondTurnPreStepAppendReachesOnlyThatTurnsRequest',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'ATurnEndObserverFailureIsContainedAndTheLoopSurvives',
        'ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns',
        'AgentCreatedFiresStartupForCreateAndResumeForResume',
        'AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage',
        'AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage',
        'ClearsAPreviousCapacityWhenTheNextRouteAdvertisesNone',
        'ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep',
        'DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep',
        'EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary',
        'EveryRequestHeaderRebuildsByteEqualFromItsOwnLogPrefix',
        'EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix',
        'KeepsAModelAdapterCallbackSendInTheFollowingTurn',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne',
        'MixedSettledAndSameTickSendsPreserveOneTurnPerMessage',
        'PreservesAnExplicitAgentMaxTokensAcrossAProviderSwitch',
        'PreservesIndependentMessageSourcesAcrossAnAdjacentSend',
        'RecordsASecondCapacityWhenTheRouteChanges',
        'RematerializesTheAdapterMaxTokensAfterAProviderSwitch',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader',
        'ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering',
        'RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader',
        'SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
        'StepStartIsVisibleInTheSnapshotWhenItsObserverFires',
        'SupportsPerTurnEffortChangesAndRestoresTheEffectiveValue',
        'TheAdmittedInjectReachesTheFollowingRequestAndDerivedHistoryVerbatim',
        'TheForkedRequestContinuesTheFailedHistoryAndClosesTurnTwo',
    ],
    'M5': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelDuringTheHeldPreStepWindowBeatsAReleasedEnterDecision',
        'ACancelDuringThePreStepWaterfallBeatsTheRejection',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancellationAfterTheRecoveryWaterfallBeatsALateRetry',
        'ACancelledToolBatchLeavesNoInjectedContextForTheFollowingTurn',
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch',
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'ADisposalCancellationParksTheResultContextInTheLastDurableSplice',
        'ADisposalDuringAHeldRequestKeepsTheTwoStateStatusContractBalanced',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'ADisposalDuringTheHeldPreStepWindowClosesANoStepTurn',
        'ADuplicateAdapterRegistrationIsRejectedWithoutReplacingTheOriginalRoute',
        'AFailedFreezeTraversalEndsTheTurnWithTheVerbatimErrorAndNoRequest',
        'AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary',
        'AFollowupOpensOneTurnAndOneStep',
        'ALiveSchedulerFailureEndsTheTurnWithTheVerbatimUnknownError',
        'AModelLessAgentNamesTheRequestWaterfallAndClosesOneBalancedTurn',
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'APendingDecisionPublishesTheClaimedMessageVerbatim',
        'APendingIdleInjectIsDurablySplicedWithoutASyntheticTurn',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'AReentrantSendDuringInboxPublicationKeepsOneBalancedTurn',
        'ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder',
        'ARejectedClaimedPromptLeavesNoStepOrUserMessage',
        'ARetryAfterTheFailedTraversalDispatchesExactlyOneRequest',
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASecondTurnPreStepAppendReachesOnlyThatTurnsRequest',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AStepStartObserverFailureCannotChangeASuccessfulTurn',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'ATurnEndObserverFailureIsContainedAndTheLoopSurvives',
        'ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns',
        'AVirtualStreamServesTwoBalancedTurnsWithoutAnAdapter',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnAgentWithoutProviderOrModelFailsWithAClearError',
        'AnEmptyFirstBatchOwnsTheTurnBoundaryWithoutSpendingAModelCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode',
        'AnUnregisteredRouteIsToleratedByThePreparation',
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
        'DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery',
        'DoesNotRetryWhenTheRecoveryListenerFails',
        'DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource',
        'EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary',
        'FinalizesNothingWhenCancelledBeforeAnyVisibleContent',
        'HonorsAConfiguredToolOrderInTheHeaderAndTheDispatchedRequest',
        'KeepsAModelAdapterCallbackSendInTheFollowingTurn',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'KeepsMaxTokensOutOfTheNextTurn',
        'KeepsMaxTokensStickyAcrossALaterCompletedStep',
        'LetsCancellationWinOverARetryAction',
        'LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest',
        'MixedSettledAndSameTickSendsPreserveOneTurnPerMessage',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PreservesIndependentMessageSourcesAcrossAnAdjacentSend',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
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
        'TheAdmittedInjectReachesTheFollowingRequestAndDerivedHistoryVerbatim',
        'TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall',
        'TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder',
        'TheFirstTypedCauseWinsForAnActiveTurn',
        'TheForkedRequestContinuesTheFailedHistoryAndClosesTurnTwo',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TheSamePluginBlocksADestructivePromptInsideANoStepTurn',
        'TheSameWaterfallRetriesWhenItIsNotCancelled',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
        'TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest',
        'WhenIdleWaitsForTheActivityThatReplacedTheOneItStartedWaitingOn',
    ],
    'M6': [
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
        'ARetryAfterTheFailedTraversalDispatchesExactlyOneRequest',
        'ARewrittenPromptIsWhatTheModelActuallySees',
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
    'M7': [
        'ACancelledToolBatchLeavesNoInjectedContextForTheFollowingTurn',
        'ADisposalCancellationParksTheResultContextInTheLastDurableSplice',
        'ADuplicateAdapterRegistrationIsRejectedWithoutReplacingTheOriginalRoute',
        'AForkBeforeTheFailedTurnEndSynthesizesBothPendingResults',
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
        'ALiveSchedulerFailureEndsTheTurnWithTheVerbatimUnknownError',
        'AMidTurnForkSeedContinuesAsAResumeWithTheBranchedReply',
        'AReentrantSendLeavesNoDurableMessageOrSecondSplice',
        'ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder',
        'AReplacedToolResultKeepsTheModelCallIdAndTheReplacementContent',
        'ARetryAfterTheFailedTraversalDispatchesExactlyOneRequest',
        'AVirtualStreamServesTwoBalancedTurnsWithoutAnAdapter',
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
        'TheForkedRequestContinuesTheFailedHistoryAndClosesTurnTwo',
        'ThePostExecutePayloadCarriesTheUnchangedExecutionIdentity',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TheSameWaterfallRetriesWhenItIsNotCancelled',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
        'TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest',
        'UsesAnEmptyObjectWhenToolCallArgumentsAreEmpty',
    ],
    'M8': [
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
        'AFailedFreezeTraversalEndsTheTurnWithTheVerbatimErrorAndNoRequest',
        'AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary',
        'AFollowupOpensOneTurnAndOneStep',
        'AForkBeforeTheFailedTurnEndSynthesizesBothPendingResults',
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
        'AForkedAgentContinuesTurnNumbersAfterTheSeedLog',
        'AFreshInstanceOverASeedLogStaysByteAlignedWithItsPredecessor',
        'AHeldRequestIsNotIdleBeforeDisposalAndConvergesAfterIt',
        'ALatchedWakeAfterAnAbortIsReplayedAtConvergence',
        'ALaterTurnAppendExtendsThePreviousTurn',
        'ALiveSchedulerFailureEndsTheTurnWithTheVerbatimUnknownError',
        'AMaintenanceWakeIsLatchedAndReplayedAtConvergence',
        'AMidTurnForkSeedClosesTheOpenTurnThenStartsAtTurnThree',
        'AMidTurnForkSeedContinuesAsAResumeWithTheBranchedReply',
        'AModelLessAgentNamesTheRequestWaterfallAndClosesOneBalancedTurn',
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'AOneShotAppendFailureDoesNotBlockTheNextFollowup',
        'APendingDecisionPublishesTheClaimedMessageVerbatim',
        'APendingIdleInjectIsDurablySplicedWithoutASyntheticTurn',
        'APersistentStepCloseVetoStillPublishesTheTerminalStatus',
        'APreCommitSettlementVetoIsNotOfferedToRequestRecovery',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreCommitThrowPreservesBothQueuedInputsWithoutAnyDurableTrace',
        'APreCommitTurnStartRejectionLeavesNoDurableTurnState',
        'APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked',
        'APreStepListenerCanRewriteTheMessages',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'ARecoveryWaterfallThatRunsToCompletionStillClosesOneBalancedTurn',
        'AReentrantSendDuringInboxPublicationKeepsOneBalancedTurn',
        'AReentrantSendLeavesNoDurableMessageOrSecondSplice',
        'ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder',
        'ARejectedClaimedPromptLeavesNoStepOrUserMessage',
        'ARejectedTurnEndAppendIsContainedWithoutRetry',
        'AReplacedToolResultKeepsTheModelCallIdAndTheReplacementContent',
        'AReplayEnvelopeIsDetachedBeforeItIsLogged',
        'AReplayedSessionStillSeesThePendingInjectInItsNextStep',
        'AResumedInstanceLogsAResumeReasonAndInheritsTheSameModelEffort',
        'ARetryAfterTheFailedTraversalDispatchesExactlyOneRequest',
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASecondTurnPreStepAppendReachesOnlyThatTurnsRequest',
        'ASendOutsideThePublicationWindowStillOpensTheFollowingTurn',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AStepStartObserverFailureCannotChangeASuccessfulTurn',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'ATurnEndObserverFailureIsContainedAndTheLoopSurvives',
        'ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns',
        'AVirtualStreamServesTwoBalancedTurnsWithoutAnAdapter',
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
        'BothAdapterModesLogOneDetachedInitialHeaderByteAligned',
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
        'TheAdmittedInjectReachesTheFollowingRequestAndDerivedHistoryVerbatim',
        'TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall',
        'TheDerivedHistoryAndTheRequestKeepTheSameReplaySource',
        'TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder',
        'TheFirstRequestLogsOneInitialHeader',
        'TheFirstTypedCauseWinsForAnActiveTurn',
        'TheForkedRequestContinuesTheFailedHistoryAndClosesTurnTwo',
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
