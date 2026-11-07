r"""§288 的变异测试（上游 `packages/core/agent-loop/tests/coverage-edges.spec.ts`
的 `thrown-value propagation`／`driver bookkeeping edges` 余格
`:116`／`:149`／`:515`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§287 沿用，
本片是第十二次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨两份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）与
`src/Dsh.Session`（27 个 `.cs`），只跑 `Dsh.AgentLoop.Tests.exe` ⇒
`extra` 来源限定在该工程。

判据名字（新建 `ThrownValueSettlementTests.cs`，复用 §278 的 private 假接缝形状）：
  · T1 PRECOMMIT = APreCommitThrowPreservesBothQueuedInputsWithoutAnyDurableTrace (`:116`)
  · T2 OPAQUE    = AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode   (`:149`)
  · T3 BOUNDARY  = AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary (`:515`)

⚠️ 三条都走 `Session.Commit` → `StepAsync` 的 `catch` → `ThrowError` →
`finally` 这同一条收口链，既有 `PreCommitBoundaryVetoTests`／
`FailedTurnSettlementTests`／`FinishErrorTurnEndTests` 与它们共用接缝 ⇒
同一处生产改动既打新判据、也打同因既有落点。第一轮 `COLLATERAL` 留空，
按实测逐条点名补，不预判、不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ **四层自愈沿用 §261–§287**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次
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
base.STEM = "mut-thrown-value-settlement"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 422
base.UNSTABLE = {"M6": {"ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected"}}
base.FLAKY = set(base.FLAKY)  # 骨架既有偶发族，跨工程沿用

AGENT = "ReactLoopAgent.cs"
SESSION = "Session.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
}

T1 = "APreCommitThrowPreservesBothQueuedInputsWithoutAnyDurableTrace"
T2 = "AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode"
T3 = "AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# Session.Commit：解析回调在 _log.Add 之前（提交前否决的位置判据）。
COMMIT_ORDER = r"""            IReadOnlyList<Func<object?>>? callbacks = null;
            if (publication is not null)
            {
                callbacks = publication.ResolveEventCallbacks(evt);
            }

            _log.Add(evt);
            _eventsSnapshot = null;"""

# 同上，只改一行：解析回调根本不跑。
RESOLVE = r"""                callbacks = publication.ResolveEventCallbacks(evt);"""

# StepAsync 的 catch：任意异常压成 ErrorTurnEnd。
CATCH_BODY = r"""            turnEnds = new ErrorTurnEnd(
                error is LlmError llm
                    ? llm.Failure
                    : new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown));"""

# 右半的 UNKNOWN 码。
UNKNOWN_CODE = r"""                    : new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown));"""

# ErrorChain 的兜底分支。
ERROR_CHAIN = r"""            : error.Message;"""

# ThrowError 把原始异常原样交出去。
THROW_ERROR = r"""            ThrowError(turn, step: phase.Step, error);"""

# finally 里唯一的 step/end 落盘点。
STEP_END = r"""                    Session.Append(new StepEndEvent(turn, step));"""

# 外层 finally 的 turn/end 收口。
TURN_END = r"""            Session.Append(new TurnEndEvent(turn, turnEnds ?? new CompletedTurnEnd()));"""

MUTATIONS = [
    (
        # ① 提交前否决挪到 _log.Add 之后 ⇒ turn/start 已经落盘，T1 的
        #    「零边界／零 user/message／两条输入还在」一起红。
        "M1 否决挪到落盘之后",
        [(SESSION, COMMIT_ORDER,
          r"""            IReadOnlyList<Func<object?>>? callbacks = null;
            _log.Add(evt);
            if (publication is not null)
            {
                callbacks = publication.ResolveEventCallbacks(evt);
            }

            _eventsSnapshot = null;""")],
        [T1],
    ),
    (
        # ② 解析回调换成空集合 ⇒ internal/dispatch 的否决根本不跑，
        #    两条输入各自跑完一个完整回合 ⇒ T1 红（宽变异，既有 post-commit 判据同因）。
        "M2 解析回调换成空集合",
        [(SESSION, RESOLVE,
          r"""                callbacks = [];""")],
        [T1],
    ),
    (
        # ③ catch 把结局写成 completed ⇒ T2／T3 的 Assert.IsType<ErrorTurnEnd> 红。
        "M3 失败结局写成 completed",
        [(AGENT, CATCH_BODY,
          r"""            turnEnds = new CompletedTurnEnd();""")],
        [T2, T3],
    ),
    (
        # ④ ErrorChain 交回空串 ⇒ T2 的「逐字文本」红。
        "M4 错误链文本抹空",
        [(AGENT, ERROR_CHAIN,
          r"""            : string.Empty;""")],
        [T2],
    ),
    (
        # ⑤ 非 LlmError 的码改成 SERVER ⇒ T2 的 UNKNOWN 红。
        "M5 通用失败码改掉",
        [(AGENT, UNKNOWN_CODE,
          r"""                    : new LlmFailure(ErrorChain(error), "SERVER"));""")],
        [T2],
    ),
    (
        # ⑥ ThrowError 交回另造的异常 ⇒ T2 的 Assert.Same(原始实例) 红。
        "M6 agent-error 载荷换成包装异常",
        [(AGENT, THROW_ERROR,
          r"""            ThrowError(turn, phase.Step, new InvalidOperationException("wrapped"));""")],
        [T2],
    ),
    (
        # ⑦ 步关闭多落一条 step/end ⇒ T3 的 Assert.Single(StepEndEvent) 红。
        "M7 步边界重复落盘",
        [(AGENT, STEP_END,
          r"""                    Session.Append(new StepEndEvent(turn, step));
                    Session.Append(new StepEndEvent(turn, step));""")],
        [T3],
    ),
    (
        # ⑧ 回合终局忽略 turnEnds ⇒ T3 的 ErrorTurnEnd 红。
        "M8 回合终局忽略失败理由",
        [(AGENT, TURN_END,
          r"""            Session.Append(new TurnEndEvent(turn, new CompletedTurnEnd()));""")],
        [T3],
    ),
]

# ── 第一轮实测的 collateral（逐条点名，不预判） ────────────────────────────
# 首轮留空；按实测日志用 `ast.literal_eval` 自动生成，见 s288-collateral.py。
COLLATERAL = {
    # M1：第一轮实测同因既有落点（6 条）。
    'M1': [
        'APersistentStepCloseVetoStillPublishesTheTerminalStatus',
        'APreCommitSettlementVetoIsNotOfferedToRequestRecovery',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreCommitTurnStartRejectionLeavesNoDurableTurnState',
        'ARejectedTurnEndAppendIsContainedWithoutRetry',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
    ],
    # M2：第一轮实测同因既有落点（35 条）。
    'M2': [
        'ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'AFinishErrorWithoutACodeEndsTheTurnAsUnknown',
        'AFullFinishErrorReachesEveryObserverWithItsFiveFields',
        'APersistentStepCloseVetoStillPublishesTheTerminalStatus',
        'APreCommitSettlementVetoIsNotOfferedToRequestRecovery',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreCommitTurnStartRejectionLeavesNoDurableTurnState',
        'ARejectedTurnEndAppendIsContainedWithoutRetry',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AStepStartObserverFailureCannotChangeASuccessfulTurn',
        'AThrowingStepEndObserverCannotInterruptErrorFinalization',
        'ATurnEndObserverFailureIsContainedAndTheLoopSurvives',
        'ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns',
        'AgentCreatedFiresStartupForCreateAndResumeForResume',
        'AgentDisposeReleasesWriteOwnershipOfItsStoredSession',
        'AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted',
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
    # M3：第一轮实测同因既有落点（21 条）。
    'M3': [
        'ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal',
        'AFinishErrorWithoutACodeEndsTheTurnAsUnknown',
        'AFullFinishErrorReachesEveryObserverWithItsFiveFields',
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'APersistentStepCloseVetoStillPublishesTheTerminalStatus',
        'APreCommitSettlementVetoIsNotOfferedToRequestRecovery',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AThrowingStepEndObserverCannotInterruptErrorFinalization',
        'AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives',
        'AbandonsTheStartedAttemptWhenFinalBlockAssemblyFails',
        'AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted',
        'AnAgentWithoutProviderOrModelFailsWithAClearError',
        'DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart',
        'DoesNotRetryWhenTheRecoveryListenerFails',
        'PreservesTheStreamFailureWhenItsDurableSettlementIsRejected',
        'RecordsNormalizedModelErrorsOnTheTurnBoundary',
        'RendersACodedErrorThrownFromAPlugin',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
    ],
    # M4：第一轮实测同因既有落点（9 条）。
    'M4': [
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives',
        'AnAgentWithoutProviderOrModelFailsWithAClearError',
        'DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart',
        'DoesNotRetryWhenTheRecoveryListenerFails',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
    ],
    # M5：第一轮实测同因既有落点（5 条）。
    'M5': [
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives',
    ],
    # M6：第一轮实测同因既有落点（13 条）；
    # ⚠️ 'ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected' 第一轮多红一次，
    #    第二轮与单变异复跑都没红 ⇒ 按 §252 三重证伪后删掉、写 UNSTABLE 备查。
    'M6': [
        'ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal',
        'AFinishErrorWithoutACodeEndsTheTurnAsUnknown',
        'AFullFinishErrorReachesEveryObserverWithItsFiveFields',
        'APersistentStepCloseVetoStillPublishesTheTerminalStatus',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AThrowingStepEndObserverCannotInterruptErrorFinalization',
        'AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted',
        'PreservesTheStreamFailureWhenItsDurableSettlementIsRejected',
        'RecordsNormalizedModelErrorsOnTheTurnBoundary',
        'RendersACodedErrorThrownFromAPlugin',
    ],
    # M7：第一轮实测同因既有落点（11 条）。
    'M7': [
        'ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle',
        'ARejectedTurnEndAppendIsContainedWithoutRetry',
        'AStepStartObserverFailureCannotChangeASuccessfulTurn',
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
        'AThrowingStepEndObserverCannotInterruptErrorFinalization',
        'AgentCreatedFiresStartupForCreateAndResumeForResume',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader',
        'ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering',
    ],
    # M8：第一轮实测同因既有落点（48 条）。
    'M8': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelDuringThePreStepWaterfallBeatsTheRejection',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal',
        'ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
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
