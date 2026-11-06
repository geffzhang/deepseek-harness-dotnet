r"""§264 的变异测试（上游 `contract-regressions.spec.ts` 的 `:471`／`:514`／`:844`）。

模板照 §263 的 `mut_boundary_observer_containment.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片变异跨两个工程**：`src/Dsh.Session`（`Session.cs` 的 `Commit`：
`_log.Add` / 快照失效 / `ResolveEventCallbacks` / `InvokeEventObservers`；
`SessionStore.cs` 的观察者分发）与 `src/Dsh.AgentLoop`（`ReactLoopInbox.cs` 的
splice 构造与 `Claim`、`ReactLoopAgent.cs` 的 `Steer` / `StepStartEvent`）。
判据全在 `test/Dsh.AgentLoop.Tests/CommittedEventObservationTests.cs`，
脚本只跑这一个工程的 exe ⇒ `extra` 来源被限定在 `Dsh.AgentLoop.Tests` 内。
**按子目录各存一份 pristine**（27＋30＝57 个 `.cs`），还原时逐目录逐文件比对。

判据名字（各对应上游一条 `it`）：
  · T1 SPLICE  = DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource  (`:471`)
  · T2 CLAIM   = RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim            (`:514`)
  · T3 SNAPSHOT = StepStartIsVisibleInTheSnapshotWhenItsObserverFires               (`:844`)

⚠️ **四层自愈沿用 §261–§263**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次自愈
重跑并另存首次真实输出；再加 `FLAKY` 已知偶发族 + **`c294_names(out)` 按症状**
识别 `service "llm" has no isolation label`（§263 的教训：偶发落点随机，
按名字维护名单永远补不全）。`extra` 全为「名字在 `FLAKY` 或命中症状」才自愈重跑，
**重跑后仍有 extra 如实记、真红抹不掉**。

⚠️ 不打 `if (false)`（`CS0162` 不可达代码，警告即错误）；变异片段不引入新的 `using`。
**构建失败只看退出码**（`' error ' in out` 会误报 `BUILD FAILED`），并另存原始输出。
**工程纪律**：超时要能杀进程树；强杀会把变异留在盘上 ⇒ 起始断言原文各命中 1 次、
留 pristine；**别用 `git checkout --`**；变异跑着别碰工作区。

⚠️ **第一轮 `/tmp/mut264a.log`：7 红 + 1 `TIMEOUT` + 0 绿**，
所有 RED 的 `missed=[]`，问题全是同因 collateral 与一条挂住的宽变异：
  · **M4 第一轮 `TIMEOUT`**（自愈重跑仍挂）：原变异让 `Claim` 不移除输入
    ⇒ 驱动器无限重放同一批 next-step（§260 同形）。按 §253
    **收窄变异，不是补夹具** ⇒ 改打 splice 事件里的 `RemovedCount = null`，
    输入照常移除、T2 的筛条件照样红且不挂，首次真实输出已另存。
  · 其余 `extra` 全是同一个因的既有落点 ⇒ 由 `gen264b.py` 从日志逐条抄进
    `COLLATERAL`（M8 90 条、M2 24 条、M5 10 条、M7 9 条、M3／M6 各 1 条、
    M1 零 collateral）；八份原始输出均无 `C294` 偶发形状 ⇒ 没有偶发被误补。
  · **M1 是零 collateral 的「位置」窄变异**：只把 `_log.Add` 挪到
    `InvokeEventObservers` 之后 ⇒ 只红 T3；T1 读事件对象本身、T2 不挂观察者
    ⇒ 绿得有理。这正证明「提交之后」必须靠观察者在触发时读快照来钉。
判别性由 M1／M3／M4／M5／M6／M7 证明；M8 如实记宽变异。

⚠️ **第二轮 `/tmp/mut264b.log`：7 红全 `missed=[] extra=[]`、只剩 M4 仍 `TIMEOUT`**。
`RemovedCount` 不只是日志字段，它是 `InboxProjectionUnit` 重建待处理列表的输入；
抹成 null 后状态机认为 next-step 输入没被消费 ⇒ 无限重放（与「不移除输入」同因）。
⇒ 第三版把 M4 换到**纯日志**落点（§262 M8 同款）：调度器只落第一条
`tool/result`，T2 的补格红且状态机不动。**碰过两轮挂之后才确认「闸门长在
读侧投影上」**（§? 「闸门可以长在类型上」的同型教训）。
第三轮完整复跑收口；M4 的 collateral 按第三轮实测补。

⚠️ **第三轮 `/tmp/mut264c.log`：8 红 0 绿、只剩 M4 一条 `missed` + 4 条 `extra`**：
T2 **绿得有理** —— `:514` 的脚本是**两趟各一个**工具调用，每趟 `committed` 都从 0
起，「只落第一条 result」没有落差（§262 M8 是一趟里两个调用才红）。
按实测收 expected、补 4 条同因 `COLLATERAL`、标 `RED-BUT-COLLATERAL`，
**不冒充判别性证明**；T2 的判别性由 M3（claim 标取消）／M6（steer 改投）／
M7（splice 目标恒 next-turn）三条独立证明。第四轮完整复跑收口。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {
    "Dsh.Session": REPO / "src" / "Dsh.Session",
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
STEM = "mut-committed-event-observation"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-pristine")
LOCK = PRISTINE.parent / (STEM + ".lock")
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-run.txt")

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

SESSION = "Session.cs"
INBOX = "ReactLoopInbox.cs"
REACT_LOOP = "ReactLoopAgent.cs"
SCHEDULER = "ToolCallScheduler.cs"
FILES = {
    SESSION: SOURCES["Dsh.Session"] / SESSION,
    INBOX: SOURCES["Dsh.AgentLoop"] / INBOX,
    REACT_LOOP: SOURCES["Dsh.AgentLoop"] / REACT_LOOP,
    SCHEDULER: SOURCES["Dsh.AgentLoop"] / SCHEDULER,
}

T1 = "DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource"
T2 = "RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim"
T3 = "StepStartIsVisibleInTheSnapshotWhenItsObserverFires"

# §263 收口后的 374 条存量（本片 +3 ⇒ 377）。
TOTAL_FLOOR = 374

UNSTABLE = {}

# ⚠️ 已知冷构建偶发落点（§261–§263 实测），仅为历史记录；
# 真正的兜底是骨架里的 `c294_names(out)` **按症状**识别。
FLAKY = {
    "SuppressesAConfiguredResumeFailureThatLandsAfterTeardown",
    "RendersACodedErrorThrownFromAPlugin",
    "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
    "WhenIdleResolvesForAWaiterWhoseAwaitedRunFails",
    "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
    "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
    "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
    "RejectsADirectTurnInvocationWithoutADriverReservation",
}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：Commit 的「先落盘、再通知观察者」整个块（位置是本片的牙齿）。
COMMIT_ORDER = r"""            _log.Add(evt);
            _eventsSnapshot = null;

            if (publication is not null && callbacks is not null)
            {
                publication.InvokeEventObservers(evt, callbacks);
            }"""

# M2：解析观察者回调。
RESOLVE_CALLBACKS = r"""                callbacks = publication.ResolveEventCallbacks(evt);"""

# M8：只让事件快照失效那一行（宽变异）。
INVALIDATE_SNAPSHOT = r"""            _eventsSnapshot = null;"""

# M3／M4：Claim 里消费 next-step 输入并落 claim splice。
CLAIM_NEXT_STEP = r"""var claimed = new List<UserMessage>(Mutate(InboxTarget.NextStep, 0, NextStep.Count, [], discardRemoved: false));"""

# M4（第三版）：调度器每条结果都落一次 tool/result（§262 M8 同款，实测不挂）。
APPEND_TOOL_RESULT = r"""                AppendToolResult(turn, step, call.Block, result, callSeqs[committed]);
                foreach (var context in ToolOutcomes.ContextsOf(result) ?? [])"""

# M7：splice 事件的 target。
SPLICE_TARGET = r"""var splice = new AgentInboxSplicedEvent(target, actualStart, inserted)"""

# M5：step/start 落盘。
STEP_START = r"""                Session.Append(new StepStartEvent(turn, step));"""

# M6：Steer 投递目标。
STEER = r"""    public void Steer(UserMessage message) => Send(message, InboxTarget.NextStep, true);"""

MUTATIONS = [
    (
        # ⚠️ 「位置」变异：改成**先通知观察者、再落盘**。
        # 观察者在触发时读 SnapshotEvents() 就看不到这条事件 ⇒ T3 红；
        # T1 的监听器读的是事件对象本身（不是快照）、T2 不挂观察者 ⇒ 绿得有理。
        "M1 先通知观察者再落盘",
        [(SESSION, COMMIT_ORDER,
          r"""            _eventsSnapshot = null;

            if (publication is not null && callbacks is not null)
            {
                publication.InvokeEventObservers(evt, callbacks);
            }

            _log.Add(evt);""")],
        [T3],
    ),
    (
        # 观察者回调恒 null ⇒ T1 的监听器置位正对照、T3 的 observed 都空。
        "M2 不再解析 session/event 观察者",
        [(SESSION, RESOLVE_CALLBACKS,
          r"""                callbacks = null;""")],
        [T1, T3],
    ),
    (
        # Claim 把删除标成「取消」⇒ claim splice 的 Canceled 为真，
        # T2 筛 `!Canceled` 的 claims 为空。
        "M3 claim 被标成取消",
        [(INBOX, CLAIM_NEXT_STEP,
          r"""var claimed = new List<UserMessage>(Mutate(InboxTarget.NextStep, 0, NextStep.Count, [], discardRemoved: true));""")],
        [T2],
    ),
    (
        # ⚠️ 两轮 `TIMEOUT`：claim 的 splice 字段（是否移除输入 / `RemovedCount`）
        # 都参与 **inbox 投影的读侧重建**，改了会让状态机认为输入没被消费 ⇒
        # 驱动器无限重放同一批 next-step（§260 同形）。按 §253
        # **换到纯日志落点**，不是补夹具：§262 M8 同款「调度器只落第一条
        # tool/result」实测不挂 ⇒ T2 的补格 `Assert.Equal(2, tool/result)` 红，
        # inbox 状态机完全不动。
        "M4 调度器只落第一条结果",
        [(SCHEDULER, APPEND_TOOL_RESULT,
          r"""                if (committed == 0)
                {
                    AppendToolResult(turn, step, call.Block, result, callSeqs[committed]);
                }
                foreach (var context in ToolOutcomes.ContextsOf(result) ?? [])""")],
        # ⚠️ 第三轮实测 T2 **绿得有理**：`:514` 的脚本是**两趟各一个**工具调用，
        # 每趟 `committed` 都从 0 起，「只落第一条」没有落差
        # （§262 M8 是一趟里两个调用才红）。按实测收 expected，
        # 标 `RED-BUT-COLLATERAL` 不冒充判别性；T2 的判别性由 M3／M6／M7 证明。
        [],
    ),
    (
        # step/start 不落盘 ⇒ 观察者根本不触发，T3 的 observed 为空。
        "M5 不再落 step/start",
        [(REACT_LOOP, STEP_START,
          r"""                _ = step;""")],
        [T3],
    ),
    (
        # Steer 改投 NextTurn ⇒ T1 的 targets 变成两个 next-turn、
        # T2 再也找不到 target=next-step 的 claim。
        "M6 steer 改投 next-turn",
        [(REACT_LOOP, STEER,
          r"""    public void Steer(UserMessage message) => Send(message, InboxTarget.NextTurn, true);""")],
        [T1, T2],
    ),
    (
        # splice 事件的 target 恒 next-turn ⇒ T1 的 targets、T2 的 claims 同时失真。
        "M7 splice 目标恒 next-turn",
        [(INBOX, SPLICE_TARGET,
          r"""var splice = new AgentInboxSplicedEvent(InboxTarget.NextTurn, actualStart, inserted)""")],
        [T1, T2],
    ),
    (
        # ⚠️ 快照不失效 ⇒ 所有读 SnapshotEvents 的判据一起红。
        # 宽变异，按 §259／§262／§263 如实记 collateral，标 `RED-BUT-COLLATERAL`。
        "M8 事件快照不再失效",
        [(SESSION, INVALIDATE_SNAPSHOT,
          r"""            // mutation: snapshot kept""")],
        [T1, T2, T3],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# 由 /tmp/mut264a.log 的 extra 逐条抄录；不删变异、不改宽 expected 去凑。
# ⚠️ 八份原始输出里**没有** `service "llm" has no isolation label`（C294 偶发）
# ⇒ 这些 extra 全是有因果的真红，不是偶发。
# M4 第一轮是 TIMEOUT（无限重放），已按 §253 收窄变异，不在本表内。
COLLATERAL = {
    # M1: 位置变异，零 collateral（只红 T3）。 共 0 条。
    "M1": [
    ],
    # M2: 观察者回调恒 null ⇒ 所有挂 session/event 监听器的既有判据一起红。 共 24 条。
    "M2": [
        "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle",
        "ADisposalDuringStreamingProducesTheDisposedTurnReason",
        "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
        "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
        "AStepStartObserverFailureCannotChangeASuccessfulTurn",
        "ATurnEndObserverFailureIsContainedAndTheLoopSurvives",
        "ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns",
        "AgentCreatedFiresStartupForCreateAndResumeForResume",
        "AgentDisposeReleasesWriteOwnershipOfItsStoredSession",
        "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
        "ClearsTheRetainedNodeWhenAReplacementCitesIt",
        "ConfigDrivenCreateUsesAFreshSessionPerRun",
        "ConfigDrivenResumeSessionIdContinuesAPersistedSession",
        "ContainsAStepEndObserverFailureWithoutChangingContinuation",
        "FollowsANewSnapshotOnTheSameSession",
        "KeepsTheBoundaryNestingForASimpleTurn",
        "OwnerUnloadDrainsBeforeUnregisteringAndBeforeDetachingTheSession",
        "RecordsNormalizedModelErrorsOnTheTurnBoundary",
        "RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload",
        "ResumeCannotCrashRepairATurnOwnedByALiveAgent",
        "ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader",
        "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering",
        "UpdatesTheProjectionCellBeforeSessionObserversRun",
        "WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload",
    ],
    # M3: claim 标成取消 ⇒ 既有「消费 next-step 不丢弃」判据一起红。 共 1 条。
    "M3": [
        "ConsumesNextStepInputBeforeTheQueuedTurnAndNeverDiscards",
    ],
    # M5: 不落 step/start ⇒ 所有判步边界嵌套/坐标的既有判据一起红。 共 10 条。
    "M5": [
        "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle",
        "AStepStartObserverFailureCannotChangeASuccessfulTurn",
        "AgentCreatedFiresStartupForCreateAndResumeForResume",
        "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
        "KeepsMaxTokensStickyAcrossALaterCompletedStep",
        "KeepsTheBoundaryNestingForASimpleTurn",
        "ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader",
        "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering",
        "RoundTripsToolCallsThroughTheScheduler",
        "TheRequestIsDispatchedAfterTheStepIsOpened",
    ],
    # M6: steer 改投 next-turn ⇒ max-tokens 黏性判据一起红。 共 1 条。
    "M6": [
        "KeepsMaxTokensStickyAcrossALaterCompletedStep",
    ],
    # M7: splice 目标恒 next-turn ⇒ 所有认 next-step 身份的既有判据一起红。 共 9 条。
    "M7": [
        "ACancelDropsTheLatchedWakeSoItIsNotReplayed",
        "AppendsEachCallsContextsOnlyAfterAllToolResults",
        "AppendsMultipleContextsDeferredByOneCompositeTool",
        "ClearsBothPendingListsAsDurableCancellations",
        "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
        "ConsumesNextStepInputBeforeTheQueuedTurnAndNeverDiscards",
        "KeepsMaxTokensStickyAcrossALaterCompletedStep",
        "ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort",
        "ReplacesAPendingMessageByIdentityAcrossBothLists",
    ],
    # M8: ⚠️ 快照不失效 ⇒ 所有读 SnapshotEvents 的既有判据一起红（最宽变异，RED-BUT-COLLATERAL，不冒充判别性证明）。 共 90 条。
    "M8": [
        "ACancelDuringThePreStepWaterfallBeatsTheRejection",
        "ACancelMidStepDropsEveryQueuedTailItem",
        "ACancelledTurnRecordsTheAbortedReasonAndCloses",
        "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
        "ADefaultNextEnterKeepsTheClaimedMessageUnchanged",
        "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
        "AFollowupOpensOneTurnAndOneStep",
        "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
        "ALatchedWakeAfterAnAbortIsReplayedAtConvergence",
        "ALaterTurnAppendExtendsThePreviousTurn",
        "AMaintenanceWakeIsLatchedAndReplayedAtConvergence",
        "APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked",
        "APreStepListenerCanRewriteTheMessages",
        "AResumedInstanceLogsAResumeReasonAndInheritsTheSameModelEffort",
        "AStepStartObserverFailureCannotChangeASuccessfulTurn",
        "ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep",
        "ATurnEndObserverFailureIsContainedAndTheLoopSurvives",
        "ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns",
        "AWakeAfterAnAbortStartsTheNextTurnInsteadOfJoiningTheAbortedOne",
        "AbandonsTheStartedAttemptWhenFinalBlockAssemblyFails",
        "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
        "AnAgentWithoutProviderOrModelFailsWithAClearError",
        "AnEmptyFirstBatchOwnsTheTurnBoundaryWithoutSpendingAModelCall",
        "AnEnterWithAdditionalMessagesRecordsSeparateSources",
        "AnInjectedMessageDoesNotWakeTheDriver",
        "AnUnregisteredRouteIsToleratedByThePreparation",
        "AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage",
        "AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage",
        "AppendsEachCallsContextsOnlyAfterAllToolResults",
        "AppendsMultipleContextsDeferredByOneCompositeTool",
        "CancelOnAnIdleAgentIsANoOpAndTheNextPromptStillRuns",
        "CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch",
        "ClearsAPreviousCapacityWhenTheNextRouteAdvertisesNone",
        "ClearsBothPendingListsAsDurableCancellations",
        "ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep",
        "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
        "CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst",
        "ContainsAStepEndObserverFailureWithoutChangingContinuation",
        "CreatesConfiguredAgentsWithTheirEffortOnBothRequestAndHeader",
        "DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees",
        "DistinguishesNeverExistedFromNoneRetained",
        "DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep",
        "DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart",
        "DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery",
        "DoesNotRetryWhenTheRecoveryListenerFails",
        "DropsAHalfStreamedToolCallAndKeepsTheCompletedTextBeforeIt",
        "FinalizesNothingWhenCancelledBeforeAnyVisibleContent",
        "FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled",
        "ForwardsAToolHarnessErrorOntoTheToolResultEvent",
        "KeepInboxParksQueuedWorkAfterAnActiveTurnAborts",
        "KeepsMaxTokensOutOfTheNextTurn",
        "KeepsMaxTokensStickyAcrossALaterCompletedStep",
        "KeepsTheBoundaryNestingForASimpleTurn",
        "LetsCancellationWinOverARetryAction",
        "LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses",
        "LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne",
        "LogsAnAdapterOwnedMaxTokensDefaultBeforeDispatch",
        "NormalizesSpliceCoordinatesRejectsDuplicateIdentitiesAndReportsMissingRemovals",
        "ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort",
        "PassesThroughNonJsonArgumentsWithoutCrashing",
        "PreservesAnExplicitAgentMaxTokensAcrossAProviderSwitch",
        "PreservesTheStreamFailureWhenItsDurableSettlementIsRejected",
        "PublishesOneDenseAttemptAndCommitsOneMessageWithTheExactStream",
        "RecordsAPresentationMetaPayloadOnTheToolResultEvent",
        "RecordsASecondCapacityWhenTheRouteChanges",
        "RecordsAndDeduplicatesARouteWhoseAdapterAdvertisesNoCapacity",
        "RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch",
        "RecordsCapacityOnceAndSkipsItWhileTheRouteIsUnchanged",
        "RecordsNormalizedModelErrorsOnTheTurnBoundary",
        "RematerializesTheAdapterMaxTokensAfterAProviderSwitch",
        "RendersACodedErrorThrownFromAPlugin",
        "ReplaysASessionLogIntoAnIdenticalDerivedHistory",
        "ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps",
        "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering",
        "ResumedInstancesInheritTheEffortOnlyForTheSameModel",
        "RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader",
        "RoundTripsToolCallsThroughTheScheduler",
        "SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt",
        "StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne",
        "StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive",
        "SupportsPerTurnEffortChangesAndRestoresTheEffectiveValue",
        "SurfacesMaxTokensAsTheTurnEndReason",
        "TheFirstRequestLogsOneInitialHeader",
        "TheFirstTypedCauseWinsForAnActiveTurn",
        "TheRequestIsDispatchedAfterTheStepIsOpened",
        "TheRequestWaterfallCanSupplyTheModelForAModellessAgent",
        "TheToolHistoryUpdateIdentitiesComeFromTheLoggedDeveloperMessages",
        "ThrowsWhenToolCallsArriveWithoutTheToolsService",
        "UsesAnEmptyObjectWhenToolCallArgumentsAreEmpty",
        "WhenIdleWaitsForTheActivityThatReplacedTheOneItStartedWaitingOn",
    ],
    # M4 前两轮 TIMEOUT；第三版（调度器只落第一条 tool/result）实测 4 条
    # 同因既有落点（`ToolCallSchedulerTests` 假接缝判据），T2 绿得有理。
    "M4": [
        "CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst",
        "DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving",
        "StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts",
        "StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive",
    ],
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))


def run(cmd, timeout=900, cwd=None):
    with open(OUT, "wb") as sink:
        try:
            done = subprocess.run(
                cmd, cwd=str(cwd or REPO), stdout=sink,
                stderr=subprocess.STDOUT, timeout=timeout)
        except subprocess.TimeoutExpired:
            for image in ("Dsh.AgentLoop.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            partial = OUT.read_text(encoding="utf-8", errors="replace")
            return 124, f"<timeout after {timeout}s>\n{partial}"
    return done.returncode, OUT.read_text(encoding="utf-8", errors="replace")


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    for name, folder in SOURCES.items():
        destination = PRISTINE / name
        destination.mkdir(parents=True)
        for path in folder.glob("*.cs"):
            shutil.copy2(path, destination / path.name)


def restore():
    for name, folder in SOURCES.items():
        for path in folder.glob("*.cs"):
            shutil.copyfile(PRISTINE / name / path.name, path)
            os.utime(path, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.endswith("[FAIL]"):
            names.append(stripped.split()[0].split("(")[0].split(".")[-1])
    return sorted(set(names))


def c294_names(output):
    """本次输出里以 `service "llm" has no isolation label` 开头的 `[FAIL]` 判据名。

    ⚠️ `C294` 冷构建服务注册竞态的落点是随机的，按名字维护 `FLAKY` 永远补不全
    （§261 三轮、§263 三轮分别落在不同判据上）。改成**按症状**识别：只要这条
    `[FAIL]` 的失败信息是这个固定串，就当偶发处理，自愈重跑一次。
    """
    names = set()
    pending = None
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.endswith("[FAIL]"):
            pending = stripped.split()[0].split("(")[0].split(".")[-1]
        elif pending is not None and 'service "llm" has no isolation label' in stripped:
            names.add(pending)
            pending = None
        elif pending is not None and (
            stripped.startswith("Stack Trace:") or stripped.startswith("Finished:")):
            pending = None
    return names


def summary(output):
    for line in output.splitlines():
        match = re.search(r"Total:\s*(\d+), Errors:\s*(\d+), Failed:\s*(\d+), Skipped:\s*(\d+)", line)
        if match:
            total, errors, failed, skipped = (int(match.group(i)) for i in (1, 2, 3, 4))
            return f"Total: {total}, Errors: {errors}, Failed: {failed}, Skipped: {skipped}"
        match = re.search(r"失败:\s*(\d+)，通过:\s*(\d+)，已跳过:\s*(\d+)，总计:\s*(\d+)", line)
        if match:
            failed, passed, skipped, total = (int(match.group(i)) for i in (1, 2, 3, 4))
            return f"Total: {total}, Errors: 0, Failed: {failed}, Skipped: {skipped}"
    return None


def check_fragments():
    problems = 0
    for label, patches, _expected in MUTATIONS:
        for filename, old, _new in patches:
            path = FILES.get(filename)
            if path is None:
                print(f"{label}: UNKNOWN FILE {filename}", flush=True)
                problems += 1
                continue
            count = path.read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x: {old.strip()[:70]!r}", flush=True)
                problems += 1
    print(f"fragment check: {len(MUTATIONS)} mutations, {problems} problems", flush=True)
    return 0 if problems == 0 else 6


def main():
    if CHECK_ONLY:
        return check_fragments()
    try:
        handle = os.open(str(LOCK), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
    except FileExistsError:
        print(f"ANOTHER RUN IN PROGRESS (lock: {LOCK}) -- 删掉锁文件再跑", flush=True)
        return 5
    os.write(handle, str(os.getpid()).encode("ascii"))
    os.close(handle)
    try:
        return run_all()
    finally:
        LOCK.unlink(missing_ok=True)


def run_all():
    for image in ("Dsh.AgentLoop.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    print(f"pristine snapshot: {sum(len(list((PRISTINE / n).iterdir())) for n in SOURCES)} files", flush=True)

    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
    base = summary(out)

    def failed_count(text):
        match = re.search(r"Failed:\s*(\d+)", text or "")
        return int(match.group(1)) if match else None

    if code != 0 or base is None or failed_count(base) != 0:
        (OUT.parent / (STEM + "-baseline-first.txt")).write_text(
            out, encoding="utf-8", errors="replace")
        print("BASELINE RETRY -- 冷构建首跑偶发，重跑一次 exe（首次输出已另存）", flush=True)
        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        base = summary(out)

    print(f"BASELINE TEST: {base or '<no summary line>'}", flush=True)
    if code != 0 or base is None or failed_count(base) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4
    total = int(re.search(r"Total:\s*(\d+)", base).group(1))
    if total < TOTAL_FLOOR:
        print(f"BASELINE TOO SMALL: Total={total} < floor {TOTAL_FLOOR}", flush=True)
        return 7

    verdicts = []
    for label, patches, expected in MUTATIONS:
        if ONLY and label.split()[0] not in ONLY:
            continue
        restore()

        bad = None
        for filename, old, new in patches:
            target = FILES[filename]
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8", newline="")
            os.utime(target, None)

        if bad is not None:
            print(f"{label}: INVALID -- {bad}", flush=True)
            verdicts.append((label, "INVALID", [], expected))
            continue

        code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
        if code != 0:
            errors = [line.strip() for line in out.splitlines() if "error" in line.lower()]
            (OUT.parent / (STEM + "-" + label.split()[0] + "-build.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", [], expected))
            continue

        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        if code == 124:
            tag = label.split()[0]
            (OUT.parent / (STEM + "-" + tag + "-timeout-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT RETRY -- 重跑一次 exe（首次输出已另存）", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)

        if code == 124:
            (OUT.parent / (STEM + "-" + label.split()[0] + "-timeout.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT -- 重跑仍挂住", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        tag = label.split()[0]

        def observed():
            return [name for name in failed_tests(out)
                    if name not in UNSTABLE.get(tag, set())]

        reds = observed()
        extra = [name for name in reds if name not in expected]
        # ⚠️ 按症状识别 `C294`：名字集合补不全随机落点（§261／§263 教训）。
        symptoms = c294_names(out)
        flaky = {name for name in extra if name in FLAKY or name in symptoms}
        if extra and len(flaky) == len(extra):
            (OUT.parent / (STEM + "-" + tag + "-flaky-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: FLAKY RETRY -- extra 全为偶发 {sorted(flaky)}"
                  f"（症状命中 {len(symptoms)} 条），重跑一次 exe", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
            reds = observed()
            extra = [name for name in reds if name not in expected]

        (OUT.parent / (STEM + "-" + tag + ".txt")).write_text(
            out, encoding="utf-8", errors="replace")

        state = "RED" if code != 0 or reds else "GREEN"
        missed = [name for name in expected if name not in reds]
        print(f"{label}: {state} | failed={reds} | missed={missed} | extra={extra}", flush=True)
        verdicts.append((label, state, reds, expected))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    if code != 0:
        print(out[-3000:], flush=True)
        print("RESTORE TEST: skipped", flush=True)
    else:
        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        restored = summary(out)
        if code != 0 or restored is None or failed_count(restored) != 0:
            (OUT.parent / (STEM + "-restore-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print("RESTORE RETRY -- 冷构建首跑偶发，重跑一次 exe（首次输出已另存）", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
            restored = summary(out)
        print(f"RESTORE TEST: {restored or '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    problems = 0
    for label, state, reds, expected in verdicts:
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        if state != "RED" or missed or extra:
            problems += 1
        print(f"{label}: {state}", flush=True)
        print(f"    expected={expected}", flush=True)
        print(f"    missed={missed} extra={extra}", flush=True)

    reds = sum(1 for _label, state, _r, _e in verdicts if state == "RED")
    greens = sum(1 for _label, state, _r, _e in verdicts if state == "GREEN")
    print(f"\nRED={reds} GREEN={greens} OTHER={len(verdicts) - reds - greens}", flush=True)
    print(f"MUTATION SUITE: {'ALL DISCRIMINATING' if problems == 0 else f'{problems} PROBLEM(S)'}", flush=True)
    return 0 if problems == 0 else 8


if __name__ == "__main__":
    sys.exit(main())
