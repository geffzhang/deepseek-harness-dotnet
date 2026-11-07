r"""§290 的变异测试（上游 `packages/core/agent-loop/tests/contract-regressions.spec.ts`
的 `describe('disposal and cancellation during pre-step assembly')`
`:1284`／`:1336`／`:1385`／`:1431`／`:1477`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§289 沿用，
本片是第十四次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片只在 `src/Dsh.AgentLoop` 一份 pristine（30 个 `.cs`）里**，
改 `ReactLoopAgent.cs`／`AgentEvents.cs`，只跑 `Dsh.AgentLoop.Tests.exe` ⇒
`extra` 来源限定在该工程。

判据名字（新建 `PreStepAssemblyAbortTests.cs`，自带 §276 同形状 private 假接缝）：
  · T1 DISPOSAL = ADisposalDuringTheHeldPreStepWindowClosesANoStepTurn
  · T2 CANCEL   = ACancelDuringTheHeldPreStepWindowBeatsAReleasedEnterDecision
  · T3 NOLEAK   = ReleasingTheHeldDecisionLeaksNeitherAnLlmCallNorAnAssistantSettlement

⚠️ 三条都走 `DecideStepAsync` 的 `await PreStepAsync(...)` →
`signal.ThrowIfCancellationRequested()` → `catch (Exception) when (signal...)` →
`finally` 落 `TurnEndEvent` 这同一条收口链 ⇒ 同一处生产改动既打新判据、
也打同因既有落点。第一轮 `COLLATERAL` 留空，按实测逐条点名补，
不预判、不改宽 `expected` 去凑、不补夹具、不删变异。

⚠️ M4 用「预置已取消令牌」而不是「永不取消的兜底值」：§287 实测
`CancellationToken.None` 会让别的测试挂在 `options.Signal` 上的适配器永不醒
⇒ 两次 TIMEOUT；`new CancellationToken(true)` 不会挂住。
⚠️ **四层自愈沿用 §261–§289**；**构建失败只看退出码**并另存原始输出；
不打 `if (false)`；片段不引入新 `using`。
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
base.STEM = "mut-held-pre-step-abort"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 428
base.UNSTABLE = {}
base.FLAKY = set(base.FLAKY)  # 骨架既有偶发族，跨工程沿用

AGENT = "ReactLoopAgent.cs"
EVENTS = "AgentEvents.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    EVENTS: base.SOURCES["Dsh.AgentLoop"] / EVENTS,
}

T1 = "ADisposalDuringTheHeldPreStepWindowClosesANoStepTurn"
T2 = "ACancelDuringTheHeldPreStepWindowBeatsAReleasedEnterDecision"
T3 = "ReleasingTheHeldDecisionLeaksNeitherAnLlmCallNorAnAssistantSettlement"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# ⚠️ 第一轮实测：删 `DecideStepAsync` 里那次
# `signal.ThrowIfCancellationRequested()` 是 GREEN —— `StepAsync` 里还有
# 18 处同款检查兜住（「删了绿」四因之「规则别处又写一遍」）⇒ 换落点，
# 不补夹具、不量身制造红。改用回合开始事件的唯一落盘点。

# TurnAsync 的取消过滤：只看信号，不看异常类型。
ABORT_FILTER = r"""        catch (Exception) when (signal.IsCancellationRequested)"""

# 取消原因：先到的那一个写进耐久终局。
ABORT_REASON = r"""            turnEnds = new AbortedTurnEnd(phase.AbortCause ?? new LegacyAgentCancel());"""

# 前步载荷里交给监听器的同一份控制信号。
PAYLOAD_SIGNAL = r"""                Messages = messages,
                Signal = signal,"""

# 步边界的唯一落盘点。
STEP_START = r"""                Session.Append(new StepStartEvent(turn, step));"""

# 回合边界的唯一落盘点（在 try 外）。
TURN_START = r"""        Session.Append(new TurnStartEvent(turn));"""

# Abort 里"先到的原因赢"的写入本身。
ABORT_CAUSE = r"""        phase.AbortCause = cause;"""

# 回合 finally 的终局采纳。
TURN_END = r"""            Session.Append(new TurnEndEvent(turn, turnEnds ?? new CompletedTurnEnd()));"""

MUTATIONS = [
    (
        # ① 回合开始事件不落盘 ⇒ 三条判据的 BoundaryTypes 与 T1 的
        #    「turn/start 已落盘」中间态一起红（第一轮 M1 换落点后的版本）。
        "M1 回合开始事件不落盘",
        [(AGENT, TURN_START,
          r"""        _ = turn;""")],
        [T1, T2, T3],
    ),
    (
        # ② 取消过滤器取反 ⇒ 已取消时反而落到普通 catch，结局变成 ErrorTurnEnd。
        "M2 取消过滤器取反",
        [(AGENT, ABORT_FILTER,
          r"""        catch (Exception) when (!signal.IsCancellationRequested)""")],
        [T1, T2, T3],
    ),
    (
        # ③ 耐久终局丢掉 AbortCause ⇒ disposed / user 两种原因都退化成 legacy。
        "M3 耐久终局丢掉取消原因",
        [(AGENT, ABORT_REASON,
          r"""            turnEnds = new AbortedTurnEnd(new LegacyAgentCancel());""")],
        [T1, T2, T3],
    ),
    (
        # ④ 前步载荷换成预置已取消的令牌 ⇒ T2 的「挂住那一刻信号还活着」红。
        #    用 true 而不是 None：§287 实测 None 会让全仓挂在 options.Signal 上。
        "M4 前步载荷信号预置成已取消",
        [(EVENTS, PAYLOAD_SIGNAL,
          r"""                Messages = messages,
                Signal = new CancellationToken(true),""")],
        [T2],
    ),
    (
        # ⑤ 步边界重复落盘。⚠️ 第一轮／第二轮实测：这一行在 `DecideStepAsync`
        #    之后，本片三条判据在 `DecideStepAsync` 里就被取消拦住 ⇒
        #    **改的行不在被判路径上**，对三条本片判据没有落差（两轮 `failed`
        #    都不含它们）。按 §198「按实测收 expected」如实收窄为纯 collateral
        #    宽变异，标 `RED-BUT-COLLATERAL`，不冒充判别性证据。
        "M5 步边界重复落盘",
        [(AGENT, STEP_START,
          r"""                Session.Append(new StepStartEvent(turn, step));
                Session.Append(new StepStartEvent(turn, step));""")],
        [],
    ),
    (
        # ⑥ 回合边界重复落盘 ⇒ BoundaryTypes 不再是恰好两条（宽变异）。
        "M6 回合边界重复落盘",
        [(AGENT, TURN_START,
          r"""        Session.Append(new TurnStartEvent(turn));
        Session.Append(new TurnStartEvent(turn));""")],
        [T1, T2, T3],
    ),
    (
        # ⑦ Abort 不记原因（信号仍取消）⇒ 终局退化成 legacy。
        "M7 取消不记先到的原因",
        [(AGENT, ABORT_CAUSE,
          r"""        _ = phase;""")],
        [T1, T2, T3],
    ),
    (
        # ⑧ 回合 finally 忽略 turnEnds ⇒ 收口降级成 completed。
        "M8 回合终局忽略取消理由",
        [(AGENT, TURN_END,
          r"""            Session.Append(new TurnEndEvent(turn, new CompletedTurnEnd()));""")],
        [T1, T2, T3],
    ),
]

# ── 第一轮实测的 collateral（逐条点名，不预判） ────────────────────────────
# 首轮留空；按实测日志用 `ast.literal_eval` 自动生成。
COLLATERAL = {
    'M1': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle',
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'APendingDecisionPublishesTheClaimedMessageVerbatim',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreCommitThrowPreservesBothQueuedInputsWithoutAnyDurableTrace',
        'APreCommitTurnStartRejectionLeavesNoDurableTurnState',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'ARejectedClaimedPromptLeavesNoStepOrUserMessage',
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
        'AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode',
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
    'M2': [
        'ACancelDuringThePreStepWaterfallBeatsTheRejection',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal',
        'ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary',
        'AFinishErrorWithoutACodeEndsTheTurnAsUnknown',
        'AFullFinishErrorReachesEveryObserverWithItsFiveFields',
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'APersistentStepCloseVetoStillPublishesTheTerminalStatus',
        'APreCommitSettlementVetoIsNotOfferedToRequestRecovery',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep',
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AThrowingStatusListenerCannotBreakDisposalOrLeakTheRegistryEntry',
        'AThrowingStepEndObserverCannotInterruptErrorFinalization',
        'AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives',
        'AbandonsTheStartedAttemptWhenFinalBlockAssemblyFails',
        'AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted',
        'AnAgentWithoutProviderOrModelFailsWithAClearError',
        'AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode',
        'DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart',
        'DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery',
        'DoesNotRetryWhenTheRecoveryListenerFails',
        'FinalizesNothingWhenCancelledBeforeAnyVisibleContent',
        'LetsCancellationWinOverARetryAction',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PreservesTheStreamFailureWhenItsDurableSettlementIsRejected',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'RecordsNormalizedModelErrorsOnTheTurnBoundary',
        'RendersACodedErrorThrownFromAPlugin',
        'TheFirstTypedCauseWinsForAnActiveTurn',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
    ],
    'M3': [
        'ACancelDuringThePreStepWaterfallBeatsTheRejection',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep',
        'DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery',
        'FinalizesNothingWhenCancelledBeforeAnyVisibleContent',
        'LetsCancellationWinOverARetryAction',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'TheFirstTypedCauseWinsForAnActiveTurn',
    ],
    'M4': [
        'AddsItsNoticeAfterListenersThatRewriteTheStepBatch',
        'AnnouncesSameProviderAndCrossProviderRouteChangesFromTheAssembledSelection',
        'MarksTheSwitchNoticeWithItsOwnSourceKindAndReadableSummary',
        'PreservesEmptyNoCallDecisionsAndAnnouncesAnEmptyToolContinuation',
        'RoundTripsTheSwitchNoticeThroughTheSessionJsonBridge',
    ],
    'M5': [
        'ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle',
        'AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AStepStartObserverFailureCannotChangeASuccessfulTurn',
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
        'AgentCreatedFiresStartupForCreateAndResumeForResume',
        'EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary',
        'EveryRequestHeaderRebuildsByteEqualFromItsOwnLogPrefix',
        'EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix',
        'KeepsMaxTokensStickyAcrossALaterCompletedStep',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader',
        'ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering',
        'RoundTripsToolCallsThroughTheScheduler',
        'StepStartIsVisibleInTheSnapshotWhenItsObserverFires',
    ],
    'M6': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle',
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'ARejectedClaimedPromptLeavesNoStepOrUserMessage',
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
        'AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode',
        'ClosesANoStepTurnWhenToolOrderNamesAnUnregisteredTool',
        'ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep',
        'DoesNotRetryWhenTheRecoveryListenerFails',
        'KeepsAModelAdapterCallbackSendInTheFollowingTurn',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'LetsCancellationWinOverARetryAction',
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'MixedSettledAndSameTickSendsPreserveOneTurnPerMessage',
        'PreservesIndependentMessageSourcesAcrossAnAdjacentSend',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload',
        'ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader',
        'ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering',
        'RoundTripsToolCallsThroughTheScheduler',
        'SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
    ],
    'M7': [
        'ACancelDuringThePreStepWaterfallBeatsTheRejection',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'ADisposalNeverLatchesAWake',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep',
        'DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery',
        'FinalizesNothingWhenCancelledBeforeAnyVisibleContent',
        'LetsCancellationWinOverARetryAction',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'RollsBackBothRegistriesAndTheScopeWhenCreationFailsAsynchronously',
        'TheFirstTypedCauseWinsForAnActiveTurn',
    ],
    'M8': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelDuringThePreStepWaterfallBeatsTheRejection',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal',
        'ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary',
        'AFinishErrorWithoutACodeEndsTheTurnAsUnknown',
        'AFullFinishErrorReachesEveryObserverWithItsFiveFields',
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'APersistentStepCloseVetoStillPublishesTheTerminalStatus',
        'APreCommitSettlementVetoIsNotOfferedToRequestRecovery',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'ARejectedClaimedPromptLeavesNoStepOrUserMessage',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep',
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AThrowingStepEndObserverCannotInterruptErrorFinalization',
        'AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives',
        'AbandonsTheStartedAttemptWhenFinalBlockAssemblyFails',
        'AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted',
        'AnAgentWithoutProviderOrModelFailsWithAClearError',
        'AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode',
        'AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage',
        'ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected',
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
        'RendersACodedErrorThrownFromAPlugin',
        'SurfacesMaxTokensAsTheTurnEndReason',
        'TheFirstTypedCauseWinsForAnActiveTurn',
        'TheSamePluginBlocksADestructivePromptInsideANoStepTurn',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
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
