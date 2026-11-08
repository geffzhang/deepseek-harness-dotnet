r"""§305 的变异测试（上游 `packages/core/agent-loop/tests/resume.spec.ts`
的 `it.skipIf(win32)` `:947` pending idle inject 跨日志重放仍存活）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§304 沿用，
本片是第二十九次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨两份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）与
`src/Dsh.Session`（27 个 `.cs`），共 57 个文件。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源限定在该工程。

判据名字（新建 `PendingInjectResumeSurvivalTests.cs`）：
  · T1 DURABLE = APendingIdleInjectIsDurablySplicedWithoutASyntheticTurn
  · T2 PENDING = AReplayedSessionStillSeesThePendingInjectInItsNextStep
  · T3 ADMIT   = TheAdmittedInjectReachesTheFollowingRequestAndDerivedHistoryVerbatim

⚠️ 三条分别盯住「inject 的耐久 splice 逐字、零合成回合」「seed 重放后仍在
NextStep 且不进派生历史」「下一趟请求与派生历史原样认领」。
第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、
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
base.STEM = "mut-pending-inject-resume"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 470
base.FLAKY = set(base.FLAKY)

AGENT = "ReactLoopAgent.cs"
INBOX = "ReactLoopInbox.cs"
PROJECTION = "InboxProjectionUnit.cs"
FORK = "SessionForkSeed.cs"
SNAPSHOT = "SessionEventSnapshot.cs"
SESSION = "Session.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    INBOX: base.SOURCES["Dsh.AgentLoop"] / INBOX,
    PROJECTION: base.SOURCES["Dsh.AgentLoop"] / PROJECTION,
    FORK: base.SOURCES["Dsh.Session"] / FORK,
    SNAPSHOT: base.SOURCES["Dsh.Session"] / SNAPSHOT,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
}

T1 = "APendingIdleInjectIsDurablySplicedWithoutASyntheticTurn"
T2 = "AReplayedSessionStillSeesThePendingInjectInItsNextStep"
T3 = "TheAdmittedInjectReachesTheFollowingRequestAndDerivedHistoryVerbatim"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# Inject 的唯一收口（M1／M2 同一行两个方向）。
INJECT = r"""    public void Inject(UserMessage message) => Send(message, InboxTarget.NextStep, false);"""

# 投影重放 splice 的插入段。
SPLICE_INSERT = r"""        foreach (var message in splice.Inserted)
        {
            next.Add(SessionMessageNode.Encode(message));
        }"""

# fork seed 复制前缀的循环。
FORK_PREFIX = r"""        for (var index = 0; index <= boundary.Value; index++)
        {
            prefix.Add(events[index]);
        }"""

# 落盘快照的 splice 脱钩臂。
SNAPSHOT_SPLICE = r"""            AgentInboxSplicedEvent splice => splice with
            {
                Inserted = [.. splice.Inserted.Select(static message => (UserMessage)message.Detach())],
            },"""

# 用户消息逐条落盘（Claim 之后，inject 的 context 也走这里）。
APPEND_USER = r"""                    Session.Append(new UserMessageEvent(message)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });"""

# 助手消息落盘时用的内容块。
LIVE_BLOCKS = r"""                var message = Messages.CreateAssistantMessage(
                    live.Blocks(),
                    request.Options.Provider,"""

# 回合终局。
TURN_END = r"""            Session.Append(new TurnEndEvent(turn, turnEnds ?? new CompletedTurnEnd()));"""

# Session.Commit 清快照缓存。
SNAPSHOT_CLEAR = r"""            _eventsSnapshot = null;"""

MUTATIONS = [
    (
        # ① Inject 投进 NextTurn ⇒ next-step 的 splice 消失，
        #    T1 的 splice 逐字／T2 的 NextStep 都红。窄证据。
        "M1 inject 投错队列",
        [(AGENT, INJECT,
          r"""    public void Inject(UserMessage message) => Send(message, InboxTarget.NextTurn, false);""")],
        [T1, T2, T3],
    ),
    (
        # ② Inject 改成唤醒 ⇒ 顺手开一个合成回合，T1 的边界计数红。窄证据。
        "M2 inject 改成唤醒",
        [(AGENT, INJECT,
          r"""    public void Inject(UserMessage message) => Send(message, InboxTarget.NextStep, true);""")],
        [T1, T2, T3],
    ),
    (
        # ③ 投影重放时只跳过 next-step 那一支的 Inserted ⇒ 重放后 NextStep 空，
        #    T2／T3 红。⚠️ 第一版把**所有** splice 的 Inserted 都丢掉 ⇒
        #    队列留未认领消息，整份 TIMEOUT（§198「挂住两形」）⇒ 按
        #    「TIMEOUT 换落点、不补夹具」改成按 target 收窄，旧红单一条不搬。
        "M3 投影重放只跳过 next-step 的插入",
        [(PROJECTION, SPLICE_INSERT,
          r"""        foreach (var message in splice.Inserted)
        {
            _ = message;
            if (!string.Equals(target, InboxTarget.NextStepValue, StringComparison.Ordinal))
            {
                next.Add(SessionMessageNode.Encode(message));
            }
        }""")],
        [T1, T2, T3],
    ),
    (
        # ④ fork seed 丢掉最后一条（正是 inject 的 splice）⇒ T2／T3 红。窄证据。
        "M4 seed 丢掉最后一条事件",
        [(FORK, FORK_PREFIX,
          r"""        for (var index = 0; index < boundary.Value; index++)
        {
            prefix.Add(events[index]);
        }""")],
        [T2, T3],
    ),
    (
        # ⑤ 快照脱钩时把插入消息内容换错 ⇒ 三格的逐字断言一起红（宽变异）。
        "M5 快照 splice 插入内容写错",
        [(SNAPSHOT, SNAPSHOT_SPLICE,
          r"""            AgentInboxSplicedEvent splice => splice with
            {
                Inserted = [.. splice.Inserted.Select(static message =>
                    (UserMessage)Messages.CreateUserMessage([new TextBlock("wrong")], message.Source))],
            },""")],
        [T1, T2, T3],
    ),
    (
        # ⑥ 用户消息落盘文案写错 ⇒ T3 的请求／派生历史逐字红（§297 M7／§302 M4 同款）。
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
        # ⑦ 助手消息内容块写错 ⇒ 宽变异。⚠️ 第一轮实测 `missed=[T3]`：
        #    T3 判的是 pending context 的逐字，助手内容块与它不相干 ⇒ 没落差，
        #    按 §304 收窄 expected、不补夹具。
        "M7 助手消息内容块写错",
        [(AGENT, LIVE_BLOCKS,
          r"""                var message = Messages.CreateAssistantMessage(
                    [new TextBlock("wrong")],
                    request.Options.Provider,""")],
        [],
    ),
    (
        # ⑧ 提交后不清事件快照 ⇒ 三格的 SnapshotEvents 读陈旧日志（§295 M7 同款；最宽）。
        "M8 提交后不清事件快照",
        [(SESSION, SNAPSHOT_CLEAR,
          r"""            _ = evt;""")],
        [T1, T2, T3],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# ⚠️ **废弃第一轮 `mut305a.log`**：M3 第一版把**所有** splice 的 `Inserted`
# 都丢掉 ⇒ 队列留未认领消息、整份 TIMEOUT（§198「挂住两形」）⇒ 按
# 「TIMEOUT 换落点、不补夹具」改成只跳过 `next-step` 那一支，
# **旧红单一条不搬**，取 `mut305b.log` 为准。
# ⚠️ 换落点后第一轮 `mut305b.log`：`RED=8 GREEN=0 OTHER=0`、
# **7 条 `missed=[]`**、8 组同因 `extra` 共 **389** 条
# （逐变异行与 VERDICT TABLE 两处 `extra` 由 `ast.literal_eval` 解析后逐位对撞一致）。
# ⇒ **388** 条既有判据进 `COLLATERAL`
# （M1 8／M2 4／M3 19／M4 7／M5 77／M6 61／M7 42／M8 170）。
# ⚠️ 两处按实测调整 expected，都不预判、不改宽去凑：
# ① M3 的 `extra` 里**含本片 T1** ⇒ 按 §302 补进 expected（不收窄、不改宽）；
# ② M7 的 `missed=[T3]` 是**没落差**：M7 改的是助手消息内容块，
#    T3 判的是 pending context 的请求／派生历史逐字，两者不相干
#    ⇒ 按 §304「没落差 ⇒ 按实测收 expected」把 M7 的 expected 收成 `[]`，
#    不补夹具、不量身制造红；M7 仍是 `RED-BUT-COLLATERAL` 的宽变异。
# ⚠️ 零 `missed` 的 7 条 `expected` 一条都不收窄；M5／M8 是打穿全仓的宽变异，
# 不冒充窄判别性证据。
# ⚠️ 最终轮 `mut305c.log` 只剩 M4 一条 `missed`：
# `AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn` 第一轮红、最终轮不红
# ⇒ 按 §293／§298 判定为偶发族，只从 `COLLATERAL["M4"]` 删条目
# （M8 分组也有同名，但 M8 最终轮仍红它 ⇒ 不能全文替换）、
# 差集放回 `UNSTABLE`；collateral 388 → **387** 条，`mut305d.log` 为确认轮。
COLLATERAL = {
    'M1': [
        'ACancelDropsTheLatchedWakeSoItIsNotReplayed',
        'ADisposalCancellationParksTheResultContextInTheLastDurableSplice',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'TheSamePluginBlocksADestructivePromptInsideANoStepTurn',
    ],
    'M2': [
        'ACancelDropsTheLatchedWakeSoItIsNotReplayed',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnInjectedMessageDoesNotWakeTheDriver',
        'TheSamePluginBlocksADestructivePromptInsideANoStepTurn',
    ],
    'M3': [
        'ACancelDropsTheLatchedWakeSoItIsNotReplayed',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnInjectedMessageDoesNotWakeTheDriver',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'ClearsBothPendingListsAsDurableCancellations',
        'ConsumesNextStepInputBeforeTheQueuedTurnAndNeverDiscards',
        'ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest',
        'DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource',
        'KeepsMaxTokensStickyAcrossALaterCompletedStep',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'RejectsDuplicateIdentitiesInTheNaturalStateOrder',
        'RejectsInvalidDurableCoordinatesAndDuplicateIdentitiesDuringReconstruction',
        'ReplacesAPendingMessageByIdentityAcrossBothLists',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
    ],
    'M4': [
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
        'AMidTurnForkSeedClosesTheOpenTurnThenStartsAtTurnThree',
        'AMidTurnForkSeedContinuesAsAResumeWithTheBranchedReply',
        'EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults',
        'EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest',
        'ProjectsInheritedInboxEventsInAForkedSession',
    ],
    'M5': [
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
        'AReentrantSendLeavesNoDurableMessageOrSecondSplice',
        'ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder',
        'ARetryAfterTheFailedTraversalDispatchesExactlyOneRequest',
        'ASecondTurnPreStepAppendReachesOnlyThatTurnsRequest',
        'ASendOutsideThePublicationWindowStillOpensTheFollowingTurn',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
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
        'ClampsCoordinatesAndTreatsAnEmptyChangeAsNoEvent',
        'ClearsBothPendingListsAsDurableCancellations',
        'ConfigDrivenResumeSessionIdContinuesAPersistedSession',
        'ConsumesNextStepInputBeforeTheQueuedTurnAndNeverDiscards',
        'ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest',
        'DetachesTheInsertedListFromTheCaller',
        'DisposingThePluginFiberRemovesAllFourListeners',
        'DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep',
        'EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary',
        'EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix',
        'KeepInboxParksQueuedWorkAfterAnActiveTurnAborts',
        'KeepsAModelAdapterCallbackSendInTheFollowingTurn',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'KeepsOtherListenersRunningWhenOneThrows',
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
        'MixedSettledAndSameTickSendsPreserveOneTurnPerMessage',
        'NormalizesSpliceCoordinatesRejectsDuplicateIdentitiesAndReportsMissingRemovals',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PreservesIndependentMessageSourcesAcrossAnAdjacentSend',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'ProjectsInheritedInboxEventsInAForkedSession',
        'ReadsTheSharedProjectionWithoutOwningItsRegistration',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'RejectsDuplicateIdentitiesInTheNaturalStateOrder',
        'RejectsInvalidDurableCoordinatesAndDuplicateIdentitiesDuringReconstruction',
        'ReplacesAPendingMessageByIdentityAcrossBothLists',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload',
        'SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall',
        'TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TheSamePluginBlocksADestructivePromptInsideANoStepTurn',
        'TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest',
        'UpdatesTheProjectionCellBeforeSessionObserversRun',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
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
        'TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall',
        'TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    'M7': [
        'ACancelledToolBatchLeavesNoInjectedContextForTheFollowingTurn',
        'ADisposalCancellationParksTheResultContextInTheLastDurableSplice',
        'ADuplicateAdapterRegistrationIsRejectedWithoutReplacingTheOriginalRoute',
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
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
        'AReentrantSendDuringInboxPublicationKeepsOneBalancedTurn',
        'AReentrantSendLeavesNoDurableMessageOrSecondSplice',
        'ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder',
        'ARejectedClaimedPromptLeavesNoStepOrUserMessage',
        'ARejectedTurnEndAppendIsContainedWithoutRetry',
        'AReplacedToolResultKeepsTheModelCallIdAndTheReplacementContent',
        'AReplayEnvelopeIsDetachedBeforeItIsLogged',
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
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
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
