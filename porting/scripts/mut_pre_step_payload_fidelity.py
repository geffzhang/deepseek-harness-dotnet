r"""§286 的变异测试（上游 `packages/core/agent-loop/tests/interception.spec.ts`
的 `describe('agent/pre-step')` `:123`／`:175`／`:250`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§285 沿用，
本片是第十次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片只在 `src/Dsh.AgentLoop` 一份 pristine（30 个 `.cs`）里**，改到
`AgentEvents.cs`（前步载荷）与 `ReactLoopAgent.cs`（决策后果／落盘／拒收）。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源限定在该工程。

判据名字（追加在既有 `PreStepPayloadTests.cs` 里，复用 private 假接缝）：
  · T1 PENDING = APendingDecisionPublishesTheClaimedMessageVerbatim    (`:123`)
  · T2 REWRITE = ARewrittenPromptIsWhatTheModelActuallySees            (`:175`)
  · T3 REJECT  = ARejectedClaimedPromptLeavesNoStepOrUserMessage       (`:250`)

⚠️ 三条都走 `agent/pre-step` 瀑布与 `BuildStepRequestAsync` 的落盘循环，既有
`PreStepPayloadTests` 3 条与 `ReactLoopAgentTests`／`TurnBoundaryDecisionsTests`
的否决／改写判据与它们共用接缝 ⇒ 同一处生产改动既打新判据、也打同因既有落点。
第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、不改宽 `expected` 去凑、
不补夹具、不删变异。
⚠️ **四层自愈沿用 §261–§285**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次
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
base.STEM = "mut-pre-step-payload-fidelity"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {"Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop"}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 413
base.UNSTABLE = {}
base.FLAKY = set(base.FLAKY)  # 骨架既有偶发族，跨工程沿用

AGENT = "ReactLoopAgent.cs"
EVENTS = "AgentEvents.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    EVENTS: base.SOURCES["Dsh.AgentLoop"] / EVENTS,
}

T1 = "APendingDecisionPublishesTheClaimedMessageVerbatim"
T2 = "ARewrittenPromptIsWhatTheModelActuallySees"
T3 = "ARejectedClaimedPromptLeavesNoStepOrUserMessage"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# PreStepAsync：领到的消息原样进载荷。
PAYLOAD_MESSAGES = r"""                Messages = messages,"""

# BuildStepRequestAsync：逐条落 user/message。
APPEND_USER = r"""                    Session.Append(new UserMessageEvent(message)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });"""

# TurnAsync：回合边界的第一步。
TURN_START = r"""        Session.Append(new TurnStartEvent(turn));"""

# BuildStepRequestAsync：逐条落盘的循环源（唯一）。
FOREACH_ENTER = r"""            foreach (var message in enter.Messages)"""

# TurnAsync：否决收口的理由。
BLOCKED_END = r"""                    turnEnds = new BlockedTurnEnd();"""

# TurnAsync：否决分支的整个收口（含 return）。
BLOCKED_RETURN = r"""                    turnEnds = new BlockedTurnEnd();
                    return false;"""

# TurnAsync：是否走否决分支。
REJECTED_GUARD = r"""                if (prepared.Rejected)"""

MUTATIONS = [
    (
        # ① 载荷抹空 ⇒ T1 的「监听器恰好收到一条、内容/source 逐字段」红。
        "M1 前步载荷抹空",
        [(EVENTS, PAYLOAD_MESSAGES,
          r"""                Messages = [],""")],
        [T1],
    ),
    (
        # ② 载荷重复一条 ⇒ T1 的 Assert.Single(observed) 红；改写／拒收两条
        #    的监听器都返回自己的决策、不读载荷 ⇒ 绿。
        "M2 前步载荷重复",
        [(EVENTS, PAYLOAD_MESSAGES,
          r"""                Messages = [.. messages, ..messages],""")],
        [T1],
    ),
    (
        # ③ 决定里的消息不落盘 ⇒ T1 的「放行后恰好一条 user/message」、
        #    T2 的「落盘是 REWRITTEN」一起红；T3 本来就零落盘 ⇒ 绿得有理。
        "M3 决定消息不落盘",
        [(AGENT, APPEND_USER,
          r"""                    _ = message;""")],
        [T1, T2],
    ),
    (
        # ④ 不放 turn/start ⇒ T1 放行前的「Running + turn/start 已落盘」红。
        "M4 不放回合开始",
        [(AGENT, TURN_START,
          r"""        _ = turn;""")],
        [T1, T3],
    ),
    (
        # ⑤ ⚠️ 第一版改 `var messages = enter.Messages` 局部变量对 T2
        #    **绿得有理**：落盘循环在 `BuildStepRequestAsync` 里读的是
        #    `enter.Messages`，这个局部变量只管空批次早退 ⇒ 按 §253
        #    换落点、不补夹具。改成把落盘循环的源截空 ⇒ 决定消息一条都不落盘，
        #    T1 的「放行后恰好一条 user/message」与 T2 的落盘逐字一起红。
        "M5 落盘循环截空",
        [(AGENT, FOREACH_ENTER,
          r"""            foreach (var message in enter.Messages.Take(0))""")],
        [T1, T2],
    ),
    (
        # ⑥ ⚠️ 两版「改空批次早退」都两次有界跑 TIMEOUT：跳过早退分支会让
        #    Claim 领走的消息留在队列里，KickAsync 空转（§274 同款）⇒ 按 §253
        #    再换落点、不补夹具。改成把载荷里每条消息的内容换掉：不碰队列、
        #    不碰落盘时机，只有 T1 的「载荷逐字段保真」有落差（T2／T3 的监听器
        #    返回自己的决策、不读载荷 ⇒ 绿得有理）。
        "M6 载荷内容被换掉",
        [(EVENTS, PAYLOAD_MESSAGES,
          r"""                Messages = [.. messages.Select(m => m with { Content = [new TextBlock("LEAK")] })],""")],
        [T1],
    ),
    (
        # ⑦ 否决收口改成 completed ⇒ T3 的 BlockedTurnEnd 红。
        "M7 否决理由改成 completed",
        [(AGENT, BLOCKED_END,
          r"""                    turnEnds = new CompletedTurnEnd();""")],
        [T3],
    ),
    (
        # ⑧ 否决分支里偷偷落一条 user/message ⇒ T3 的「零 user/message」红；
        #    边界序列仍只有 turn/start + turn/end ⇒ 只打这一格。
        "M8 否决时仍落一条用户消息",
        [(AGENT, BLOCKED_RETURN,
          r"""                    turnEnds = new BlockedTurnEnd();
                    Session.Append(new UserMessageEvent(claimed[0])
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });
                    return false;""")],
        [T3],
    ),
]

# ── 第一轮实测的 collateral（逐条点名，不预判） ────────────────────────────
# 实测口径：M1–M4／M7／M8 取第一轮完整日志，M5 取换落点后的探测日志，
# M6 取第三版「载荷内容被换掉」的单独探测日志（两版空批次早退的 TIMEOUT
# 与 M5 第一版「只改局部变量」的绿单全部作废，别把旧名字搬过来）。
# M4 不放 turn/start 连本片 T3 的边界序列一起打红 ⇒ `expected` 补 T3。
COLLATERAL = {
    # M1：实测同因既有落点（9 条）。
    'M1': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'PreservesEmptyNoCallDecisionsAndAnnouncesAnEmptyToolContinuation',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'TheSamePluginBlocksADestructivePromptInsideANoStepTurn',
    ],
    # M2：实测同因既有落点（5 条）。
    'M2': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
    ],
    # M3：实测同因既有落点（43 条）。
    'M3': [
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
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    # M4：实测同因既有落点（38 条）。
    'M4': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle',
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreCommitTurnStartRejectionLeavesNoDurableTurnState',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AStepStartObserverFailureCannotChangeASuccessfulTurn',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AThrowingStepEndObserverCannotInterruptErrorFinalization',
        'AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives',
        'ATurnEndObserverFailureIsContainedAndTheLoopSurvives',
        'ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns',
        'AgentCreatedFiresStartupForCreateAndResumeForResume',
        'ClosesANoStepTurnWhenToolOrderNamesAnUnregisteredTool',
        'ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep',
        'DoesNotRetryWhenTheRecoveryListenerFails',
        'KeepsAModelAdapterCallbackSendInTheFollowingTurn',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'LetsCancellationWinOverARetryAction',
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'MixedSettledAndSameTickSendsPreserveOneTurnPerMessage',
        'OwnerUnloadDrainsBeforeUnregisteringAndBeforeDetachingTheSession',
        'PreservesIndependentMessageSourcesAcrossAnAdjacentSend',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload',
        'ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader',
        'ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering',
        'RoundTripsToolCallsThroughTheScheduler',
        'SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'WhenIdleResolvesForAWaiterWhoseAwaitedRunFails',
    ],
    # M5：实测同因既有落点（43 条）。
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
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    # M6：实测同因既有落点（7 条）。
    'M6': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'TheSamePluginBlocksADestructivePromptInsideANoStepTurn',
    ],
    # M7：实测同因既有落点（7 条）。
    'M7': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked',
        'ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected',
        'ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'TheSamePluginBlocksADestructivePromptInsideANoStepTurn',
    ],
    # M8：实测同因既有落点（4 条）。
    'M8': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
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
