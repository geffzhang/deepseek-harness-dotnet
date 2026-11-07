r"""§279 的变异测试（上游 `packages/core/agent-loop/tests/coverage-edges.spec.ts`
的 `:300`／`:350`／`:404`，三条分属三个 `describe`、同写一条
「提交前否决落在耐久结算／持久步关闭／回合关闭时的收容」规则）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278／本片
沿用的第三次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／
`OUT`／`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`，再调 `main()`。骨架代码本身**一行没改**：
起手 `rmtree` 再 `snapshot()`、基线前无条件重建、变异后 `--no-incremental`
重建、跑重建出来的 exe、输出走文件重定向、每条原始输出另存、末尾还原并重建，
全部硬要求原样保留；`CHECK_ONLY`／`ONLY` 在模块加载时按 `sys.argv` 算好。

⚠️ **跨三个工程**：`src/Dsh.AgentLoop` 30 ＋ `src/Dsh.Session` 27 ＋
`src/Dsh.Cordis` 15 ＝ **72 个 `.cs`**（§278 同款），按子目录各存一份 pristine、
逐目录逐文件回写。改到五个源文件：`EventService.cs`、`Session.cs`、
`ReactLoopAgent.cs`、`AgentEvents.cs`、`AssistantStreamAttempt.cs`。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源被限定在该工程内。

判据名字：
  · T1 SETTLE = APreCommitSettlementVetoIsNotOfferedToRequestRecovery            (`:300`)
  · T2 CLOSE  = APersistentStepCloseVetoStillPublishesTheTerminalStatus          (`:350`)
  · T3 TURNEND= ARejectedTurnEndAppendIsContainedWithoutRetry                   (`:404`)

⚠️ **三条的否决都挂在 `internal/dispatch` 的 `session/event` 解析阶段**。
§278 已证伪 §263 的「C# 侧没有等价物」；本片沿用那套闸门，把否决移到
`assistant/message`／**持久**的 `step/end`／`turn/end` 三处新边界。

⚠️ 第一轮 `COLLATERAL` 留空、`expected` 按预判写；按实测逐条点名补，
不预判、不改宽 `expected` 去凑、不删变异。
⚠️ **四层自愈沿用 §261–§278**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次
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
base.STEM = "mut-pre-commit-settlement-veto"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
    "Dsh.Cordis": REPO / "src" / "Dsh.Cordis",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 401
# §276／§277 的 UNSTABLE 标号与 M8 绑定在本片不成立，整张表重置。
base.UNSTABLE = {}

# ⚠️ §279 新记下的 `C294` 冷构建偶发形状：变异后重建的**首跑**会随机多红
# 一条既有判据，且每次名字都不同（第二轮 `AThrowingStepEndObserver...`、
# 第三轮 `CancelWithoutKeepInbox...`）。三重证伪：无变异单跑 404/0/0、
# 整工程连跑三次全绿、M1 单变异复跑仍红但换了判据名 ⇒ 与本片无因果。
# 按 §252 不 A/B 不归因：把它并进 `FLAKY` 家族，让骨架既有的
# 「extra 全部命中才自愈重跑一次 exe」生效（覆盖常量、骨架一行没改）。
base.FLAKY = set(base.FLAKY) | {
    "AThrowingStepEndObserverCannotInterruptErrorFinalization",
    "CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch",
}

AGENT = "ReactLoopAgent.cs"
EVENTS = "AgentEvents.cs"
ATTEMPT = "AssistantStreamAttempt.cs"
SESSION = "Session.cs"
DISPATCH = "EventService.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    EVENTS: base.SOURCES["Dsh.AgentLoop"] / EVENTS,
    ATTEMPT: base.SOURCES["Dsh.AgentLoop"] / ATTEMPT,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
    DISPATCH: base.SOURCES["Dsh.Cordis"] / DISPATCH,
}

T1 = "APreCommitSettlementVetoIsNotOfferedToRequestRecovery"
T2 = "APersistentStepCloseVetoStillPublishesTheTerminalStatus"
T3 = "ARejectedTurnEndAppendIsContainedWithoutRetry"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# `EventService.Dispatch` 里「非内部事件才冒泡出 internal/dispatch」的唯一闸门（§278 M1 同款）。
DISPATCH_GATE = r"""        if (!name.StartsWith("internal/", StringComparison.Ordinal))"""

# `Session.Commit` 的「解析 → 落盘 → 调用」整块（§278 M2 同款）。
COMMIT_BLOCK = r"""            IReadOnlyList<Func<object?>>? callbacks = null;
            if (publication is not null)
            {
                callbacks = publication.ResolveEventCallbacks(evt);
            }

            _log.Add(evt);
            _eventsSnapshot = null;"""

# 解析调用本身（§278 M3 同款）。
RESOLVE_CALL = r"""                callbacks = publication.ResolveEventCallbacks(evt);"""

# 状态迁移通知（唯一，表达式形式）。
EMIT_STATUS = r"""    public void EmitStatus(AgentStatus status) =>
        Emit(AgentEventNames.Status, new AgentStatusPayload { Agent = _agent, Status = status });"""

# `AgentErrorPayload` 的 Error 字段（§277 M3／§278 M6 同款）。
ERROR_FIELD = r"""            Error = error,"""

# 回合终局与步关闭的两个落盘点（各唯一）。
TURN_END_APPEND = r"""            Session.Append(new TurnEndEvent(turn, turnEnds ?? new CompletedTurnEnd()));"""
STEP_END_APPEND = r"""                    Session.Append(new StepEndEvent(turn, step));"""

# `AssistantStreamAttempt.Settle` 里「结算被拒 ⇒ 放弃并原样抛出」的 catch（唯一）。
SETTLE_CATCH = r"""        catch
        {
            Abandon();
            throw;
        }"""

MUTATIONS = [
    (
        # ① 诊断分发只掐掉 session/event ⇒ 三条否决钩子都看不到候选，
        #    三条都走成普通回合 ⇒ ErrorTurnEnd／step-end 缺席／turn-end 缺席三格全破。
        "M1 只为 session-event 掐掉诊断分发",
        [(DISPATCH, DISPATCH_GATE,
          r"""        if (!name.StartsWith("internal/", StringComparison.Ordinal)
            && !string.Equals(name, "session/event", StringComparison.Ordinal))""")],
        [T1, T2, T3],
    ),
    (
        # ② 把 _log.Add 挪到解析之前 ⇒ 被拒的事件仍落盘。
        "M2 落盘挪到解析监听器之前",
        [(SESSION, COMMIT_BLOCK,
          r"""            IReadOnlyList<Func<object?>>? callbacks = null;
            _log.Add(evt);
            _eventsSnapshot = null;
            if (publication is not null)
            {
                callbacks = publication.ResolveEventCallbacks(evt);
            }""")],
        [T1, T2, T3],
    ),
    (
        # ③ 吞掉解析阶段的否决 ⇒ 三条都走成普通回合。
        "M3 吞掉提交前诊断监听器的抛错",
        [(SESSION, RESOLVE_CALL,
          r"""                try
                {
                    callbacks = publication.ResolveEventCallbacks(evt);
                }
                catch (InvalidOperationException)
                {
                    callbacks = [];
                }""")],
        [T1, T2, T3],
    ),
    (
        # ④ 每次状态通知发两遍 ⇒ T2／T3 的 ['running','idle'] 轨迹变长；
        #    T1 不判状态轨迹 ⇒ 绿。窄变异、不会挂。
        "M4 状态迁移通知发两遍",
        [(EVENTS, EMIT_STATUS,
          r"""    public void EmitStatus(AgentStatus status)
    {
        Emit(AgentEventNames.Status, new AgentStatusPayload { Agent = _agent, Status = status });
        Emit(AgentEventNames.Status, new AgentStatusPayload { Agent = _agent, Status = status });
    }""")],
        [T2, T3],
    ),
    (
        # ⑤ turn/end 不落盘 ⇒ T1／T2 的 Assert.IsType<ErrorTurnEnd>(Assert.Single(TurnEndEvent))
        #    找不到终局 ⇒ 红；T3 的「否决钩子命中 turn/end 恰好一次」也红（钩子不命中），
        #    ⚠️ 第一轮实测推翻了「零落盘判据对不落盘变异绿得有理」的预判。
        "M5 turn-end 不落盘",
        [(AGENT, TURN_END_APPEND,
          r"""            _ = turnEnds;""")],
        [T1, T2, T3],
    ),
    (
        # ⑥ agent/error 载荷换成别的异常 ⇒ T2 的 errors 逐字断言红；
        #    T1／T3 不判 errors 内容（T3 还判它为空）⇒ 绿。
        "M6 agent-error 载荷换成别的异常",
        [(EVENTS, ERROR_FIELD,
          r"""            Error = new InvalidOperationException("wrong"),""")],
        [T2],
    ),
    (
        # ⑦ step/end 不落盘 ⇒ 持久否决钩子根本不命中 ⇒ T2／T3 走成普通回合；
        #    ⚠️ 第一轮实测 T1 **绿得有理**：T1 的否决挂在 `assistant/message` 上，
        #    与 `step/end` 无关 ⇒ 按实测收 expected 为 [T2, T3]，不补夹具去凑。
        "M7 step-end 不落盘",
        [(AGENT, STEP_END_APPEND,
          r"""                    _ = step;""")],
        [T2, T3],
    ),
    (
        # ⑧ 结算异常被吞掉 ⇒ assistant/message 没落盘但回合照常完成 ⇒
        #    T1 的 ErrorTurnEnd 红；T2／T3 的 append 不抛、走不到这个 catch ⇒ 绿。
        "M8 吞掉被拒的耐久结算异常",
        [(ATTEMPT, SETTLE_CATCH,
          r"""        catch
        {
            Abandon();
            return;
        }""")],
        [T1],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# /tmp/mut279a.log：**8 红 0 绿**。M1／M2／M3 的 extra 全是 §278 三条
# `PreCommitBoundaryVetoTests` 判据（同一条诊断闸门失效）；M4 是凡判
# `agent/status` 轨迹或事件投递次数的既有判据；M6 是凡读
# `AgentErrorPayload.Error.Message` 的既有判据（含 §278 两条）；
# M7 是凡判 `step/end` 落盘／边界嵌套的既有判据；M8 是两条
# 「耐久追加被拒」的既有判据；M5 是打穿全仓的宽变异（79 条，凡判
# `turn/end` 落盘的既有判据）⇒ 标 `RED-BUT-COLLATERAL`，不冒充判别性证明。
# ⚠️ 按实测收 expected：M5 的 T3 **也红**（veto 钩子命中数变了，
#    不是「零落盘判据对不落盘变异绿得有理」）；M7 的 T1 **绿得有理**
#    （T1 的否决挂在 `assistant/message` 上，与 `step/end` 无关）。
# ⚠️ 不改宽 expected 去凑、不删变异；第二轮照同一份实测复跑。
COLLATERAL = {
    'M1': [
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreCommitTurnStartRejectionLeavesNoDurableTurnState',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
    ],
    'M2': [
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreCommitTurnStartRejectionLeavesNoDurableTurnState',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
    ],
    'M3': [
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreCommitTurnStartRejectionLeavesNoDurableTurnState',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
    ],
    'M4': [
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AThrowingStatusListenerCannotBreakDisposalOrLeakTheRegistryEntry',
        'ContainsEachSynchronousThrowAndReturnedTaskFailure',
        'DeliversEachAgentEventOnlyToListenersInsideItsOwnScope',
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'TheDriverReportsTheStatusTransitionOnlyWhenItChanges',
    ],
    'M5': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelDuringThePreStepWaterfallBeatsTheRejection',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal',
        'ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'AFinishErrorWithoutACodeEndsTheTurnAsUnknown',
        'AFollowupOpensOneTurnAndOneStep',
        'AFullFinishErrorReachesEveryObserverWithItsFiveFields',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked',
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
        'AnUnregisteredRouteIsToleratedByThePreparation',
        'AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage',
        'AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'CancelOnAnIdleAgentIsANoOpAndTheNextPromptStillRuns',
        'ClosesANoStepTurnWhenToolOrderNamesAnUnregisteredTool',
        'ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep',
        'ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected',
        'ContainsAStepEndObserverFailureWithoutChangingContinuation',
        'ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest',
        'DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees',
        'DisposingThePluginFiberRemovesAllFourListeners',
        'DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep',
        'DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart',
        'DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery',
        'DoesNotRetryWhenTheRecoveryListenerFails',
        'DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource',
        'FinalizesNothingWhenCancelledBeforeAnyVisibleContent',
        'FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled',
        'HonorsAConfiguredToolOrderInTheHeaderAndTheDispatchedRequest',
        'KeepsMaxTokensOutOfTheNextTurn',
        'KeepsMaxTokensStickyAcrossALaterCompletedStep',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'LetsCancellationWinOverARetryAction',
        'LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest',
        'MixedSettledAndSameTickSendsPreserveOneTurnPerMessage',
        'OwnerUnloadDrainsBeforeUnregisteringAndBeforeDetachingTheSession',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'PreservesTheStreamFailureWhenItsDurableSettlementIsRejected',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim',
        'RecordsNormalizedModelErrorsOnTheTurnBoundary',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'RendersACodedErrorThrownFromAPlugin',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering',
        'RoundTripsToolCallsThroughTheScheduler',
        'SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'StepStartIsVisibleInTheSnapshotWhenItsObserverFires',
        'SurfacesMaxTokensAsTheTurnEndReason',
        'TheFirstTypedCauseWinsForAnActiveTurn',
        'TheSamePluginBlocksADestructivePromptInsideANoStepTurn',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
        'WhenIdleWaitsForTheActivityThatReplacedTheOneItStartedWaitingOn',
    ],
    'M6': [
        'ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal',
        'AFinishErrorWithoutACodeEndsTheTurnAsUnknown',
        'AFullFinishErrorReachesEveryObserverWithItsFiveFields',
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
    'M7': [
        'ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AStepStartObserverFailureCannotChangeASuccessfulTurn',
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
        'AThrowingStepEndObserverCannotInterruptErrorFinalization',
        'AgentCreatedFiresStartupForCreateAndResumeForResume',
        'ContainsAStepEndObserverFailureWithoutChangingContinuation',
        'FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader',
        'ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering',
    ],
    'M8': [
        'AbandonsTheAttemptWhenTheDurableAppendIsRejected',
        'PreservesTheStreamFailureWhenItsDurableSettlementIsRejected',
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
