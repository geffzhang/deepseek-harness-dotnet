r"""§301 的变异测试（上游 `packages/core/agent-loop/tests/tool-order.spec.ts`
的 `describe('loop-level canonical tool order')` `:82`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§300 沿用，
本片是第二十五次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨三份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）、
`src/Dsh.Session`（27 个 `.cs`）、`src/Dsh.SystemPrompt`（7 个 `.cs`），
共 64 个文件；改 `ReactLoopAgent.cs`／`Session.cs`／`SessionRequestHeader.cs`／
`ToolOrder.cs`／`SystemPrompt.cs`。只跑 `Dsh.AgentLoop.Tests.exe` ⇒
`extra` 来源限定在该工程。

判据名字（新建 `RegistrationOrderInvarianceTests.cs`，自带
`StartAsync`／`RegisterNamed`／`RunTurnAsync`／`HeaderTools`／`RequestTools`／
`AssertBalancedTurn`／`ScriptedAdapter` 假接缝）：
  · T1 FIRST   = TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder
  · T2 REVERSE = ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder
  · T3 AGREE   = TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest

⚠️ 三条分别盯住「升序档逐字是规范顺序」「降序档仍收敛到同一规范顺序」
「两个独立会话的头与请求逐位相等且都等于字典序」。
第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、
不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ 按 §298 教训 `UNSTABLE` 在 `COLLATERAL` 之后**按标号做差集**。
⚠️ 四层自愈沿用 §261–§300；**构建失败只看退出码**并另存原始输出；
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
base.STEM = "mut-registration-order-invariance"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
    "Dsh.SystemPrompt": REPO / "src" / "Dsh.SystemPrompt",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 458
base.FLAKY = set(base.FLAKY)  # 骨架既有偶发族，跨工程沿用

AGENT = "ReactLoopAgent.cs"
SESSION = "Session.cs"
HEADER = "SessionRequestHeader.cs"
ORDERS = "ToolOrder.cs"
PROMPT = "SystemPrompt.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
    HEADER: base.SOURCES["Dsh.Session"] / HEADER,
    ORDERS: base.SOURCES["Dsh.SystemPrompt"] / ORDERS,
    PROMPT: base.SOURCES["Dsh.SystemPrompt"] / PROMPT,
}

T1 = "TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder"
T2 = "ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder"
T3 = "TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# 未配置 toolOrder 时按名字字典序排（M1／M2 是一对互补的最窄落点）。
SORTED_DEFAULT = r"""            return SortedBy(tools, static tool => tool.Name);"""

# 装配层把收集到的声明交给 ToolOrder.Apply。
APPLY_TOOLS = r"""            Tools = ToolOrder.Apply(collected, _toolOrder, knownNames),"""

# 规范头折叠：工具表脱钩与保留的唯一落点。
FOLD_TOOLS = r"""            Tools = keepTools ? header.Tools : null,"""

# BuildRequest 把头里的工具表交给 GenerateOptions。
REQUEST_TOOLS = r"""            Tools = header.Tools,"""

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
        # ① 取消排序（按注册顺序原样输出）⇒ 降序档 T2 红、两档对比 T3 红，
        #    而升序档 T1 的注册顺序恰好就是字典序 ⇒ **仍绿**。
        #    这是全片最窄的一条，独立证明「固定单点样本 ≠ 属性组合」。
        "M1 未配置时按注册顺序原样输出",
        [(ORDERS, SORTED_DEFAULT,
          r"""            return tools.ToList();""")],
        [T2, T3],
    ),
    (
        # ② 改成逆序 ⇒ 升序档 T1 红、两档对比 T3 红，降序档 T2 恰好逆回字典序 ⇒ 仍绿。
        #    与 M1 是同一行两个方向的互补改写（§299 M1／M7、§300 M2／M3 同形）。
        "M2 未配置时按注册顺序逆序输出",
        [(ORDERS, SORTED_DEFAULT,
          r"""            return tools.Reverse().ToList();""")],
        [T1, T3],
    ),
    (
        # ③ 装配层只收集第一条声明 ⇒ 三条的 `['alpha','mike','zulu']` 逐字断言全红。
        "M3 装配层只收第一条工具声明",
        [(PROMPT, APPLY_TOOLS,
          r"""            Tools = ToolOrder.Apply(collected.Take(1).ToList(), _toolOrder, knownNames),""")],
        [T1, T2, T3],
    ),
    (
        # ④ 规范头折叠丢掉工具表 ⇒ HeaderTools 抛，三条全红。
        "M4 规范头折叠丢掉工具表",
        [(HEADER, FOLD_TOOLS,
          r"""            Tools = null,""")],
        [T1, T2, T3],
    ),
    (
        # ⑤ 请求不带工具表 ⇒ RequestTools 为空，三条全红（头仍正确，落点只在请求侧）。
        "M5 请求不带工具表",
        [(AGENT, REQUEST_TOOLS,
          r"""            Tools = null,""")],
        [T1, T2, T3],
    ),
    (
        # ⑥ 用户消息文案改错 ⇒ 三条的 UserTexts 逐字断言红（§297 M7 同款）。
        "M6 用户消息文案改错",
        [(AGENT, APPEND_USER,
          r"""                    Session.Append(new UserMessageEvent(Messages.CreateUserMessage(
                        [new TextBlock("wrong")]))
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });""")],
        [T1, T2, T3],
    ),
    (
        # ⑦ 助手消息内容块写错 ⇒ 三条的 `[TextBlock("done")]` 红（§297 M5 同款）。
        "M7 助手消息内容块写错",
        [(AGENT, LIVE_BLOCKS,
          r"""                    [new TextBlock("wrong")],""")],
        [T1, T2, T3],
    ),
    (
        # ⑧ 提交后不清事件快照 ⇒ SnapshotEvents() 读陈旧日志，
        #    三条的边界／终局／header 断言一起红（§295 M7／§297 M8／§298 M6 同款；最宽）。
        "M8 提交后不清事件快照",
        [(SESSION, SNAPSHOT_CLEAR,
          r"""            _ = evt;""")],
        [T1, T2, T3],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# 第一轮 `mut301a.log`：`RED=8 GREEN=0 OTHER=0`、**8 条 `missed=[]`**，
# 8 组同因既有落点共 **269** 条 `COLLATERAL`（M1 2／M2 1 最窄），
# 按日志 `ast.literal_eval` 自动生成，
# 并与 VERDICT TABLE 两处 `extra` 逐位对撞（§292 起的收口口径）。
# ⚠️ 零 `missed` 的 `expected` 一条都不收窄、不删变异、不补夹具；
# M1／M2 是「同一行两个方向」的最窄证据，M3–M8 是打穿全仓的宽变异，
# 标 `RED-BUT-COLLATERAL`，不冒充窄判别性证据。
COLLATERAL = {
    'M1': [
        'LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne',
        'LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest',
    ],
    'M2': [
        'LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest',
    ],
    'M3': [
        'HonorsAConfiguredToolOrderInTheHeaderAndTheDispatchedRequest',
        'LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne',
        'LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest',
        'TheToolHistoryUpdateIdentitiesComeFromTheLoggedDeveloperMessages',
    ],
    'M4': [
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
        'EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults',
        'EachTurnGetsItsOwnLocalHeaderWhileTheLogHeaderIsDetached',
        'EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest',
        'HonorsAConfiguredToolOrderInTheHeaderAndTheDispatchedRequest',
        'LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne',
        'LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest',
        'TheToolHistoryUpdateIdentitiesComeFromTheLoggedDeveloperMessages',
    ],
    'M5': [
        'EachTurnGetsItsOwnLocalHeaderWhileTheLogHeaderIsDetached',
        'HonorsAConfiguredToolOrderInTheHeaderAndTheDispatchedRequest',
        'LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne',
        'LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest',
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
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    'M7': [
        'ACancelledToolBatchLeavesNoInjectedContextForTheFollowingTurn',
        'ADisposalCancellationParksTheResultContextInTheLastDurableSplice',
        'ADuplicateAdapterRegistrationIsRejectedWithoutReplacingTheOriginalRoute',
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
        'AMidTurnForkSeedContinuesAsAResumeWithTheBranchedReply',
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
        'ThePostExecutePayloadCarriesTheUnchangedExecutionIdentity',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TheSameWaterfallRetriesWhenItIsNotCancelled',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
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
        'UsesAnEmptyObjectWhenToolCallArgumentsAreEmpty',
        'WhenIdleWaitsForTheActivityThatReplacedTheOneItStartedWaitingOn',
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
