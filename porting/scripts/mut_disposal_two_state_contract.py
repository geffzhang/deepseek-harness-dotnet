r"""§294 的变异测试（上游 `packages/core/agent-loop/tests/contract-regressions.spec.ts`
的 `describe('disposal leaves the two-state status contract balanced')` `:375`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§293 沿用，
本片是第十八次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片只在 `src/Dsh.AgentLoop` 一份 pristine（30 个 `.cs`）里**，改
`ReactLoopAgent.cs`（`SetPhase` 的状态去重／`Cancel` 的清队列／`Abort` 的原因／
终局 reason／用户消息落盘）与 `ReactLoopInbox.cs`（`Clear` 的 NextTurn 那一格）。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源限定在该工程。

判据名字（新建 `DisposalTwoStateContractTests.cs`，自带 §287／§290／§292 同形状
private 假接缝：`StartAsync`／`HangingAdapter`／`WaitBoundedAsync`／
`EnterHeldRequestAsync`／`Statuses`／`Endings`／`UserTexts`）：
  · T1 TWO_STATE = ADisposalDuringAHeldRequestKeepsTheTwoStateStatusContractBalanced
  · T2 NO_TAIL   = ADisposalDropsTheQueuedTailWithoutAnyDurableTrace
  · T3 HELD      = AHeldRequestIsNotIdleBeforeDisposalAndConvergesAfterIt

⚠️ 三条都走 `HangingAdapter`（请求已发出并挂在 `options.Signal` 上）→
`Cancel(new DisposedAgentCancel())` → `SetPhase` 发 `agent/status` →
`TurnAsync` 的 catch 收口这条链；同一处生产改动既打新判据、也打同因既有落点
（`TheDriverReportsTheStatusTransitionOnlyWhenItChanges`／
`ACancelMidStepDropsEveryQueuedTailItem` 等）。第一轮 `COLLATERAL` 留空，
按实测逐条点名补，不预判、不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ **四层自愈沿用 §261–§293**；**构建失败只看退出码**并另存原始输出；
不打 `if (false)`（CS0162 不可达代码，警告即错误）；片段不引入新 `using`；
变异后不能让挂住的适配器永不醒（§287 两次 TIMEOUT 教训）。
⚠️ **第一轮两个落点按 §198／§253 换过**：M1 第一版「去重失效」在本片路径上
**这一刻没有落差**（SetPhase 两次状态都变，去重本来就发两条）⇒ 换成「通知重复发一遍」；
M8 第一版「不发 Idle 通知」两次有界跑都 TIMEOUT（`agent/status` 的 idle 边被
多个夹具当状态机输入，§265 教训）⇒ 换成「Cancel 不调 Clear」。
两个新落点用一次进程内串行 `python script.py M1 M8` 探测真实红单后，
再从 `mut294a.log`（M2–M7）＋探测日志合并生成 `COLLATERAL`。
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
base.STEM = "mut-disposal-two-state-contract"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 437
base.UNSTABLE = {}
base.FLAKY = set(base.FLAKY)  # 骨架既有偶发族，跨工程沿用

AGENT = "ReactLoopAgent.cs"
INBOX = "ReactLoopInbox.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    INBOX: base.SOURCES["Dsh.AgentLoop"] / INBOX,
}

T1 = "ADisposalDuringAHeldRequestKeepsTheTwoStateStatusContractBalanced"
T2 = "ADisposalDropsTheQueuedTailWithoutAnyDurableTrace"
T3 = "AHeldRequestIsNotIdleBeforeDisposalAndConvergesAfterIt"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# 状态通知的那一句（唯一）。
EMIT_STATUS = r"""            _dispatch.EmitStatus(status);"""

# Cancel 里清队列的那一次调用（唯一）。
CLEAR_INBOX = r"""            Inbox.Clear();"""

# Cancel：不是 keepInbox 就清队列并抹掉闩。
KEEP_INBOX = r"""        if (options?.KeepInbox != true)
        {
            Inbox.Clear();
            if (_phase is not IdleAgentPhase)
            {
                _phase.WakeRequested = false;
            }
        }"""

# Inbox.Clear：先 next-step 后 next-turn。
CLEAR_NEXT_TURN = r"""            _ = Splice(InboxTarget.NextTurn, 0, NextTurn.Count, []);"""

# Abort：先到的原因赢。
ABORT_CAUSE = r"""        phase.AbortCause = cause;"""

# TurnAsync 的取消收口。
ABORTED_END = r"""            turnEnds = new AbortedTurnEnd(phase.AbortCause ?? new LegacyAgentCancel());"""

# 用户消息逐条落盘。
APPEND_USER = r"""                    Session.Append(new UserMessageEvent(message)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });"""

MUTATIONS = [
    (
        # ① 第一版「去重失效」对本片全绿得有理：本片路径上 SetPhase 两次状态
        #    都变了，去重本来就发两条 ⇒ 这一刻没有落差（§198 换落点，不补夹具）。
        #    换成「每次迁移重复发一遍」：轨迹 [Running, Running, Idle, Idle]，
        #    T1 的恰好两态、T3 的拆解前 [Running] 一起红，且 Idle 通知仍发 ⇒ 不挂住。
        "M1 状态迁移通知重复发一遍",
        [(AGENT, EMIT_STATUS,
          r"""            _dispatch.EmitStatus(status);
            _dispatch.EmitStatus(status);""")],
        [T1, T3],
    ),
    (
        # ② 通知恒发 Idle ⇒ 轨迹变成 [Idle, Idle]，T1／T3 红。
        "M2 状态通知恒发 idle",
        [(AGENT, EMIT_STATUS,
          r"""            _dispatch.EmitStatus(AgentStatus.Idle);""")],
        [T1, T3],
    ),
    (
        # ③ 拆解不清队列也不抹闩 ⇒ tail 仍在 inbox，T2 的「队列真的空了」红；
        #    不放行任何会让挂住适配器永不醒的兜底值（§287）。
        "M3 拆解不清队列也不抹闩",
        [(AGENT, KEEP_INBOX,
          r"""        if (options is not null && options.KeepInbox != true)
        {
            Inbox.Clear();
            if (_phase is not IdleAgentPhase)
            {
                _phase.WakeRequested = false;
            }
        }""")],
        [T2],
    ),
    (
        # ④ Clear 只清 NextStep、不清 NextTurn ⇒ T2 的队列清空与逐字断言红。
        "M4 清队列漏掉 next-turn",
        [(INBOX, CLEAR_NEXT_TURN,
          r"""            _ = Splice(InboxTarget.NextTurn, 0, 0, []);""")],
        [T2],
    ),
    (
        # ⑤ 原因恒为 UserAgentCancel ⇒ T1 的 disposed 终局逐字断言红（宽变异）。
        "M5 中止原因换成 user",
        [(AGENT, ABORT_CAUSE,
          r"""        phase.AbortCause = new UserAgentCancel();""")],
        [T1],
    ),
    (
        # ⑥ 取消收口写成 completed ⇒ T1 的终局 reason 红（宽变异）。
        "M6 取消收口写成 completed",
        [(AGENT, ABORTED_END,
          r"""            turnEnds = new CompletedTurnEnd();""")],
        [T1],
    ),
    (
        # ⑦ 用户消息不落盘 ⇒ T2 的 UserTexts == ['go'] 红（打穿全仓的宽变异）。
        "M7 用户消息不落盘",
        [(AGENT, APPEND_USER,
          r"""                    _ = message;""")],
        [T2],
    ),
    (
        # ⑧ 第一版「旧状态恒 Idle ⇒ 不发 Idle 通知」两次有界跑都 TIMEOUT：
        #    `agent/status` 的 idle 边被多个夹具**当状态机输入**（等 Idle），
        #    不发就整份挂住（§265 教训）⇒ 按 §253 换落点、不补夹具。
        #    改成「Cancel 直接不调 Clear」：tail 留在队列，T2 的清空与逐字断言红，
        #    但 WakeRequested 仍被抹掉 ⇒ 不会挂住。
        "M8 取消时不清队列",
        [(AGENT, CLEAR_INBOX,
          r"""            _ = Inbox;""")],
        [T2],
    ),
]

# ── 第一轮实测的 collateral（逐条点名，不预判） ────────────────────────────
# 首轮留空；第一轮 `RED=7 GREEN=0 OTHER=1`：M2–M7 六条 `missed=[]`，
# M1（旧落点）`missed=[T1,T3]`（这一刻没有落差）、M8（旧落点）两次 TIMEOUT
# ⇒ 按 §198／§253 换落点后，用一次进程内串行 `python script.py M1 M8`
# 探测新落点真实红单（都 `missed=[]` RED、无 TIMEOUT）。
# 从 `$TEMP/mut294a.log` 的 M2–M7 ＋ `$TEMP/mut294-probe.log` 的新 M1/M8
# 用 `ast.literal_eval` 自动生成共 **99** 条（M1 7／M2 8／M3 5／M4 3／
# M5 7／M6 16／M7 49／M8 4）；**旧落点的红单一条都不搬**。
# M7 的 `extra` 含本片 T3 ⇒ 宽变异如实补进 `expected`（§291 先例）。
# ⚠️ 零 `missed` 的六条 `expected` 一条都不收窄、不删变异、不补夹具；
# M2／M6／M7 是打穿全仓的宽变异，标 `RED-BUT-COLLATERAL`，
# 不冒充窄判别性证据；M4（只漏 NextTurn）是最窄的一条。
COLLATERAL = {
    'M1': [
        'APersistentStepCloseVetoStillPublishesTheTerminalStatus',
        'ARejectedTurnEndAppendIsContainedWithoutRetry',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AThrowingStatusListenerCannotBreakDisposalOrLeakTheRegistryEntry',
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'TheDriverReportsTheStatusTransitionOnlyWhenItChanges',
    ],
    'M2': [
        'APersistentStepCloseVetoStillPublishesTheTerminalStatus',
        'ARejectedTurnEndAppendIsContainedWithoutRetry',
        'ARunningStatusListenerCanCancelBeforeTheTurnOpens',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AThrowingStatusListenerCannotBreakDisposalOrLeakTheRegistryEntry',
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'TheDriverReportsTheStatusTransitionOnlyWhenItChanges',
    ],
    'M3': [
        'ACancelDropsTheLatchedWakeSoItIsNotReplayed',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
    ],
    'M4': [
        'ACancelMidStepDropsEveryQueuedTailItem',
        'CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch',
        'ClearsBothPendingListsAsDurableCancellations',
    ],
    'M5': [
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'ADisposalDuringTheHeldPreStepWindowClosesANoStepTurn',
        'ADisposalNeverLatchesAWake',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'ReleasingTheHeldDecisionLeaksNeitherAnLlmCallNorAnAssistantSettlement',
        'RollsBackBothRegistriesAndTheScopeWhenCreationFailsAsynchronously',
        'TheFirstTypedCauseWinsForAnActiveTurn',
    ],
    'M6': [
        'ACancelDuringTheHeldPreStepWindowBeatsAReleasedEnterDecision',
        'ACancelDuringThePreStepWaterfallBeatsTheRejection',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'ADisposalDuringTheHeldPreStepWindowClosesANoStepTurn',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep',
        'DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery',
        'FinalizesNothingWhenCancelledBeforeAnyVisibleContent',
        'LetsCancellationWinOverARetryAction',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'ReleasingTheHeldDecisionLeaksNeitherAnLlmCallNorAnAssistantSettlement',
        'TheFirstTypedCauseWinsForAnActiveTurn',
    ],
    'M7': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'AFollowupOpensOneTurnAndOneStep',
        'AHeldRequestIsNotIdleBeforeDisposalAndConvergesAfterIt',
        'ALatchedWakeAfterAnAbortIsReplayedAtConvergence',
        'AMaintenanceWakeIsLatchedAndReplayedAtConvergence',
        'APendingDecisionPublishesTheClaimedMessageVerbatim',
        'APreStepListenerCanRewriteTheMessages',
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
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    'M8': [
        'ACancelMidStepDropsEveryQueuedTailItem',
        'CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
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
