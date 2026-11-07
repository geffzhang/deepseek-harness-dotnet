r"""§280 的变异测试（上游 `packages/core/agent-loop/tests/loop.spec.ts`
的 `describe('agent loop')` `:1784`／`:1806`／`:1832`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278／§279／本片
沿用的第四次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **跨三个工程**：`src/Dsh.AgentLoop` 30 ＋ `src/Dsh.Session` 27 ＋
`src/Dsh.Ai` 23 ＝ **80 个 `.cs`**，按子目录各存一份 pristine、逐目录逐文件回写。
改到五个源文件：`ReactLoopAgent.cs`、`ReactLoopInbox.cs`、`Session.cs`、
`Messages.cs`。只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 限定在该工程内。

判据名字：
  · T1 SOURCE = PreservesIndependentMessageSourcesAcrossAnAdjacentSend      (`:1784`)
  · T2 LISTEN = KeepsASessionListenerSendInTheFollowingTurn                 (`:1806`)
  · T3 ADAPTER= KeepsAModelAdapterCallbackSendInTheFollowingTurn             (`:1832`)

⚠️ 第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、不改宽 `expected` 去凑、
不删变异；`expected` 的绿／红一律按实测收。
⚠️ **四层自愈沿用 §261–§279**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次
自愈重跑并另存首次真实输出；`FLAKY` 已知偶发族 ＋ `c294_names(out)` 按症状族识别。
**构建失败只看退出码**并另存原始输出；不打 `if (false)`；片段不引入新 `using`。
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
base.STEM = "mut-adjacent-send-turn-ownership"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
    "Dsh.Ai": REPO / "src" / "Dsh.Ai",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 404
# §276／§277 的 UNSTABLE 标号与 M8 绑定在本片不成立，整张表重置。
# ⚠️ 第二轮实测：`AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted` 在
# M3 第一轮红过、第二轮没红 ⇒ 已知 `FLAKY` 偶发（§252 同款）。按标号写
# `UNSTABLE`，不固化成同因真红；M8 的同一条第二轮仍红 ⇒ 那里保留。
base.UNSTABLE = {"M3": {"AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted"}}
# §279 记下的 `C294` 新形状跨工程沿用（变异后重建首跑随机多红一条既有判据）。
base.FLAKY = set(base.FLAKY) | {
    "AThrowingStepEndObserverCannotInterruptErrorFinalization",
    "CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch",
}

AGENT = "ReactLoopAgent.cs"
SESSION = "Session.cs"
MESSAGES = "Messages.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
    MESSAGES: base.SOURCES["Dsh.Ai"] / MESSAGES,
}

T1 = "PreservesIndependentMessageSourcesAcrossAnAdjacentSend"
T2 = "KeepsASessionListenerSendInTheFollowingTurn"
T3 = "KeepsAModelAdapterCallbackSendInTheFollowingTurn"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# `TurnAsync` 末尾「队列还有就再开一个回合」的唯一决定点。
KEEP_DRIVING = r"""        phase.Step = 0;
        return true;"""

# `Followup` 的归属（唯一）。
FOLLOWUP = r"""    public void Followup(UserMessage message) => Send(message, InboxTarget.NextTurn, true);"""

# ⚠️ 第一轮实测：`Claim` 那一刻 `NextTurn` 只有一条 ⇒ 改认领范围对本片三条
# **全绿得有理**（§253）⇒ 换落点到「回合号不递增」这条真正有落差的路。
TURN_ASSIGN = r"""        phase.Turn = turn;"""

# 用户消息逐条落盘（§277／§278 同款锚点，唯一）。
APPEND_USER = r"""                    Session.Append(new UserMessageEvent(message)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });"""

# 回合终局落盘（唯一）。
TURN_END_APPEND = r"""            Session.Append(new TurnEndEvent(turn, turnEnds ?? new CompletedTurnEnd()));"""

# 派生历史读表面节点（§272 M8 同款，唯一）。
READ_NODES = r"""        var nodes = _surfaceManager.Nodes;"""

# `CreateUserMessage` 带上下文（这一句在 CreateDeveloperMessage 里也出现，必须带上签名）。
CREATE_USER = r"""    public static UserMessage CreateUserMessage(
        IReadOnlyList<ContentBlock> content,
        MessageSource? source = null) =>
        new(NewMessageId(), content, source ?? UserMessageSource.Instance);"""

# `OpaqueMessageSource.Kind` 带上下文（唯一）。
OPAQUE_KIND = r"""public sealed record OpaqueMessageSource(string SourceKind, string RawJson) : MessageSource
{
    /// <inheritdoc />
    public override string Kind => SourceKind;"""

MUTATIONS = [
    (
        # ① 驱动器不许接下一回合。⚠️ 第一轮实测 T1／T2 **绿得有理**：
        #    `KickAsync` 的 finally 里 `wakeRequested && Inbox.HasPending` 会再唤醒一次
        #    ⇒ 仍开第二个回合；只有 T3（适配器回调时机）红 ⇒ 按实测收 expected。
        "M1 驱动器不接下一回合",
        [(AGENT, KEEP_DRIVING,
          r"""        phase.Step = 0;
        return false;""")],
        [T3],
    ),
    (
        # ② 创建用户消息时丢掉传入的 source ⇒ T1 的 ["user","test"] 变 ["user","user"]；
        #    T2／T3 不用自定义 source ⇒ 绿。
        "M2 创建用户消息时忽略自定义来源",
        [(MESSAGES, CREATE_USER,
          r"""    public static UserMessage CreateUserMessage(
        IReadOnlyList<ContentBlock> content,
        MessageSource? source = null) =>
        new(NewMessageId(), content, UserMessageSource.Instance);""")],
        [T1],
    ),
    (
        # ③ Followup 塞进 NextStep。⚠️ 第一轮实测只有 T3 红：
        #    T1 的 `await Task.Yield()` 与 T2 的观察窗口都让第二条在第一回合
        #    收口之后才进 NextStep ⇒ 照样开第二个回合 ⇒ 按实测收 expected。
        "M3 Followup 塞进 NextStep",
        [(AGENT, FOLLOWUP,
          r"""    public void Followup(UserMessage message) => Send(message, InboxTarget.NextStep, true);""")],
        [T3],
    ),
    (
        # ④ ⚠️ 第一版「一次认领整份 NextTurn」对本片三条**全绿得有理**：
        #    第二条 send 在首趟开跑之后发，`Claim` 那一刻 `NextTurn` 只有一条，
        #    `Mutate` 又把 `int.MaxValue` clamp 到列表长度 ⇒ 没有落差。
        #    按 §253 换落点、不补夹具：改成「回合号不递增」，
        #    三条的 `[1,2]` 都会变成 `[1,1]`。
        "M4 回合号不递增",
        [(AGENT, TURN_ASSIGN,
          r"""        phase.Turn = 0;""")],
        [T1, T2, T3],
    ),
    (
        # ⑤ 用户消息不落盘 ⇒ 三条的 user/message 逐字断言全破（宽变异）。
        "M5 用户消息不落盘",
        [(AGENT, APPEND_USER,
          r"""                    _ = message;""")],
        [T1, T2, T3],
    ),
    (
        # ⑥ 派生历史读成空 ⇒ 第二趟请求不再含 first；T1／T3 不判请求文本 ⇒ 绿。
        "M6 派生历史读成空",
        [(SESSION, READ_NODES,
          r"""        var nodes = new List<SessionSeq>();""")],
        [T2],
    ),
    (
        # ⑦ OpaqueMessageSource.Kind 读错 ⇒ T1 的 ["user","test"] 变 ["user","user"]；
        #    T2／T3 不用自定义 source ⇒ 绿。与 M2 是两条不同的生产接缝
        #    （创建时不带 vs 带上了但 Kind 读错）。
        "M7 插件来源的类型名读成 user",
        [(MESSAGES, OPAQUE_KIND,
          r"""public sealed record OpaqueMessageSource(string SourceKind, string RawJson) : MessageSource
{
    /// <inheritdoc />
    public override string Kind => "user";""")],
        [T1],
    ),
    (
        # ⑧ 终局一律写成 blocked ⇒ 三条的 CompletedTurnEnd 断言全破（宽变异）。
        "M8 回合终局一律写成 blocked",
        [(AGENT, TURN_END_APPEND,
          r"""            Session.Append(new TurnEndEvent(turn, new BlockedTurnEnd()));""")],
        [T1, T2, T3],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# /tmp/mut280a.log：**8 红 0 绿**。M1／M3 的 T1／T2 绿得有理、
# M4 第一版三条全绿得有理 ⇒ 按 §253 换落点、不补夹具（COLLATERAL["M4"] 留空，
# 新落点的 extra 按第二轮实测补）。其余 extra 全是同一个因的既有落点：
# M2／M7 是凡判 `Message.Source.Kind` 的既有判据；M5／M6／M8 是打穿全仓的
# 宽变异 ⇒ 标 `RED-BUT-COLLATERAL`，不冒充判别性证明。
# ⚠️ 第二轮实测：M4 换落点后的 16 条 `extra` 按实测补进 COLLATERAL["M4"]；
#    M3 的 `AnAbortedFinish...` 第一轮红、第二轮没红 ⇒ 按 §252 从 COLLATERAL
#    删掉并按标号写 `UNSTABLE["M3"]`，不预判、不抹掉 M8 里的同一条真红。
COLLATERAL = {
    'M1': [
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'KeepInboxParksQueuedWorkAfterAnActiveTurnAborts',
    ],
    'M2': [
        'AddsItsNoticeAfterListenersThatRewriteTheStepBatch',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'AnnouncesSameProviderAndCrossProviderRouteChangesFromTheAssembledSelection',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'ClearsTheRetainedNodeWhenAReplacementCitesIt',
        'DistinguishesNeverExistedFromNoneRetained',
        'DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource',
        'FollowsANewSnapshotOnTheSameSession',
        'KeepsTheRetainedNodeWhenAReplacementCitesSomethingElse',
        'MarksTheSwitchNoticeWithItsOwnSourceKindAndReadableSummary',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PreservesEmptyNoCallDecisionsAndAnnouncesAnEmptyToolContinuation',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'RestoresTheLatestVisibleOwnedSnapshotAndIgnoresOtherSessions',
        'RestoresTheNewestVisibleSnapshotNotTheOldest',
        'RoundTripsTheSwitchNoticeThroughTheSessionJsonBridge',
        'WritesTheClearedMarkerWithoutContributions',
    ],
    'M3': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'APreCommitTurnStartRejectionLeavesNoDurableTurnState',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource',
        'KeepInboxParksQueuedWorkAfterAnActiveTurnAborts',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim',
    ],
    'M4': [
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
        'AThrowingStepEndObserverCannotInterruptErrorFinalization',
        'AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives',
        'ATurnEndObserverFailureIsContainedAndTheLoopSurvives',
        'ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns',
        'ClearsAPreviousCapacityWhenTheNextRouteAdvertisesNone',
        'LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne',
        'MixedSettledAndSameTickSendsPreserveOneTurnPerMessage',
        'PreservesAnExplicitAgentMaxTokensAcrossAProviderSwitch',
        'RecordsASecondCapacityWhenTheRouteChanges',
        'RematerializesTheAdapterMaxTokensAfterAProviderSwitch',
        'RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader',
        'SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
        'SupportsPerTurnEffortChangesAndRestoresTheEffectiveValue',
    ],
    'M5': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'AFollowupOpensOneTurnAndOneStep',
        'ALatchedWakeAfterAnAbortIsReplayedAtConvergence',
        'AMaintenanceWakeIsLatchedAndReplayedAtConvergence',
        'APreStepListenerCanRewriteTheMessages',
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
        'KeepInboxParksQueuedWorkAfterAnActiveTurnAborts',
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'MixedSettledAndSameTickSendsPreserveOneTurnPerMessage',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload',
        'SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers',
        'SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    'M6': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ALaterTurnAppendExtendsThePreviousTurn',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'AnInjectDuringTheRequestWaterfallJoinsTheNextRequest',
        'AppendsAChangedPromptAfterCachedHistoryOnAnInHistoryRouteWhileTheSeriesContinues',
        'AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage',
        'AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'AppendsTheFirstRenderedPromptSkipsAnUnchangedOneAndReplacesTheRetainedNodeOnChange',
        'ClearsMultiblockAndNontextSystemNodesRatherThanTreatingThemAsDormant',
        'ConfigDrivenResumeSessionIdContinuesAPersistedSession',
        'ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest',
        'DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees',
        'DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving',
        'DisposingThePluginFiberRemovesAllFourListeners',
        'DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep',
        'EmptiesAllActiveNodesWhenClearingAnInHistoryPrompt',
        'EmptiesEveryActiveTailNotJustTheLatest',
        'FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled',
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'ReBaselinesNodeZeroAndEmptiesLaterActiveNodesAtASeriesStart',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'ReservesAnEmptyHeadBeforeUserHistoryAndReplacesItWhenAPromptAppears',
        'RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload',
        'RoundTripsToolCallsThroughTheScheduler',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
        'TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    'M7': [
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
    ],
    'M8': [
        'ACancelDuringThePreStepWaterfallBeatsTheRejection',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'AFinishErrorWithoutACodeEndsTheTurnAsUnknown',
        'AFollowupOpensOneTurnAndOneStep',
        'AFullFinishErrorReachesEveryObserverWithItsFiveFields',
        'APersistentStepCloseVetoStillPublishesTheTerminalStatus',
        'APreCommitSettlementVetoIsNotOfferedToRequestRecovery',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AStepStartObserverFailureCannotChangeASuccessfulTurn',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep',
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AThrowingStepEndObserverCannotInterruptErrorFinalization',
        'AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives',
        'ATurnEndObserverFailureIsContainedAndTheLoopSurvives',
        'ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns',
        'AbandonsTheStartedAttemptWhenFinalBlockAssemblyFails',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted',
        'AnAgentWithoutProviderOrModelFailsWithAClearError',
        'AnEmptyFirstBatchOwnsTheTurnBoundaryWithoutSpendingAModelCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage',
        'AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep',
        'ContainsAStepEndObserverFailureWithoutChangingContinuation',
        'DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees',
        'DisposingThePluginFiberRemovesAllFourListeners',
        'DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep',
        'DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart',
        'DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery',
        'DoesNotRetryWhenTheRecoveryListenerFails',
        'DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource',
        'FinalizesNothingWhenCancelledBeforeAnyVisibleContent',
        'HonorsAConfiguredToolOrderInTheHeaderAndTheDispatchedRequest',
        'KeepsMaxTokensOutOfTheNextTurn',
        'KeepsMaxTokensStickyAcrossALaterCompletedStep',
        'LetsCancellationWinOverARetryAction',
        'LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest',
        'MixedSettledAndSameTickSendsPreserveOneTurnPerMessage',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PreservesTheStreamFailureWhenItsDurableSettlementIsRejected',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim',
        'RecordsNormalizedModelErrorsOnTheTurnBoundary',
        'RendersACodedErrorThrownFromAPlugin',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'RoundTripsToolCallsThroughTheScheduler',
        'SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'StepStartIsVisibleInTheSnapshotWhenItsObserverFires',
        'SurfacesMaxTokensAsTheTurnEndReason',
        'TheFirstTypedCauseWinsForAnActiveTurn',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
        'WhenIdleWaitsForTheActivityThatReplacedTheOneItStartedWaitingOn',
    ],
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))

base.MUTATIONS = MUTATIONS
base.COLLATERAL = COLLATERAL


if __name__ == "__main__":
    if base.CHECK_ONLY:
        sys.exit(base.check_fragments())
    sys.exit(base.main())
