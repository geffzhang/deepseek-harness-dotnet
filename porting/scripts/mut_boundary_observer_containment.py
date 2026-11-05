r"""§263 的变异测试（上游 `contract-regressions.spec.ts` 的 `:884`／`:1104`／`:1210`）。

模板照 §262 的 `mut_aborted_tool_batch_contexts.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片变异跨两个工程**：`src/Dsh.Session`（`SessionStore.cs` 的
`InvokeEventObservers` containment、`Session.cs` 的 `Commit`）与
`src/Dsh.AgentLoop`（`ReactLoopAgent.cs` 的四个边界事件落盘与回合号）。
判据全在 `test/Dsh.AgentLoop.Tests/BoundaryObserverContainmentTests.cs`，
脚本只跑这一个工程的 exe ⇒ `extra` 来源被限定在 `Dsh.AgentLoop.Tests` 内。
**按子目录各存一份 pristine**（27＋30＝57 个 `.cs`），还原时逐目录逐文件比对。

判据名字（各对应上游一条 `it`）：
  · T1 STEPSTART = AStepStartObserverFailureCannotChangeASuccessfulTurn             (`:884`)
  · T2 TURNSTART = ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns        (`:1104`)
  · T3 TURNEND   = ATurnEndObserverFailureIsContainedAndTheLoopSurvives           (`:1210`)

⚠️ **四层自愈沿用 §261／§262**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次自愈
重跑并另存首次真实输出；再加 `FLAKY` 已知偶发族，变异轮 `extra` **全部**命中时
另存首次输出并重跑一次 exe，**重跑后仍有 extra 如实记、真红抹不掉**。
`UNSTABLE` 保留按标号的历史判决记录，两层不互相替代。

⚠️ 已知 `C294` 偶发（`service "llm" has no isolation label`）在本片整工程
连跑 5 次里红 1 次，堆栈在既有 `FailedTurnSettlementTests.StartDriverAsync`
夹具里，与本片三条判据无因果 ⇒ 按 §252 不 A/B 不归因，交给 `FLAKY` 自愈。

⚠️ 不打 `if (false)`（`CS0162` 不可达代码，警告即错误）；变异片段不引入新的 `using`。

**工程纪律**：超时要能杀进程树（输出进临时文件 ＋ `taskkill /F /T`）；强杀会把变异留在盘上
⇒ 起始断言原文各命中 1 次、留 pristine；**别用 `git checkout --`**；变异跑着别碰工作区。
**构建失败只看退出码**（`' error ' in out` 会误报 `BUILD FAILED`），并另存原始输出。

⚠️ **第一轮 `/tmp/mut263a.log`：8 红 0 绿、8 个问题**，全是「绿得有理／同因
collateral」，不是偶发、不是改 expected 去凑：
  · M1 的 T3 绿得有理（`turn/end` 在 `finally` 里 `_log.Add` 之后才通知观察者）
    ⇒ 按实测收 expected 并写明原因；
  · 其余 `extra` 全是同一个因的既有落点 ⇒ 由 `gen263.py` 从日志 `extra`
    逐条抄进 `COLLATERAL`（M8 87 条、M6 50 条、M2 21 条、M3 14 条、
    M7 10 条、M4／M5 各 9 条、M1 1 条），**不冒充判别性证明**；
  · 八份原始输出里都没有 `service "llm" has no isolation label`（`C294`）
    ⇒ 没有偶发红被误补进 expected。
判别性由 M1／M2／M4／M5／M7（都红本片判据）证明。

⚠️ **第二轮 `/tmp/mut263b.log`：8 红 0 绿、只剩 M1 一条 `C294` 偶发 `extra`**：
`AFullFinishErrorReachesEveryObserverWithItsFiveFields` 红在
`service "llm" has no isolation label`（`LlmRuntime..ctor` →
`ReflectService.Register`），与 containment 变异无因果。三重验证
（单跑该判据 12 次全绿／整工程 5 次 374 全绿／单跑 M1 零 extra）后，
按 §252 把 §259 三条共用 `LlmRuntime` 夹具的 finish 判据**整族**补进
`FLAKY`（`extra` 全命中才自愈重跑，重跑仍有 extra 如实记），
不删变异、不改宽 expected、不 A/B 归因。

⚠️ **第三轮 `/tmp/mut263c.log`：8 红 0 绿、只剩 M6 一条 `C294` 偶发**，
这次落在 `TurnBoundaryDecisionsTests.RejectsADirectTurnInvocationWithoutADriverReservation`
（同一个固定串），单跑该判据 12 次全绿、整工程 5 次 374 全绿 ⇒ 偶发。
**按名字逐个补 `FLAKY` 接不住随机落点**（§261 三轮＋§263 三轮各落在不同判据），
于是把自愈升级为**按症状**：`c294_names(out)` 扫本次输出里带
`service "llm" has no isolation label` 的 `[FAIL]`，`extra` 全为
「名字在 `FLAKY` 或命中症状」才自愈重跑；重跑仍有 extra 如实记、真红抹不掉。
`FLAKY` 保留为已知落点的历史记录，两层不互相替代。第四轮完整复跑收口。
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
STEM = "mut-boundary-observer-containment"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-pristine")
LOCK = PRISTINE.parent / (STEM + ".lock")
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-run.txt")

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

SESSION_STORE = "SessionStore.cs"
SESSION = "Session.cs"
REACT_LOOP = "ReactLoopAgent.cs"
FILES = {
    SESSION_STORE: SOURCES["Dsh.Session"] / SESSION_STORE,
    SESSION: SOURCES["Dsh.Session"] / SESSION,
    REACT_LOOP: SOURCES["Dsh.AgentLoop"] / REACT_LOOP,
}

T1 = "AStepStartObserverFailureCannotChangeASuccessfulTurn"
T2 = "ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns"
T3 = "ATurnEndObserverFailureIsContainedAndTheLoopSurvives"

# 整个测试工程的规模下限：§262 收口后的 371 条存量（本片 +3 ⇒ 374）。
TOTAL_FLOOR = 371

UNSTABLE = {}

# ⚠️ 已知冷构建偶发族（§261／§262 实测）：落点随机，与变异标号无关。
FLAKY = {
    "SuppressesAConfiguredResumeFailureThatLandsAfterTeardown",
    "RendersACodedErrorThrownFromAPlugin",
    "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
    "WhenIdleResolvesForAWaiterWhoseAwaitedRunFails",
    # ⚠️ 第二轮 `/tmp/mut263b.log` 的 M1 多出
    # `AFullFinishErrorReachesEveryObserverWithItsFiveFields`，原始输出是
    # `service "llm" has no isolation label`（`LlmRuntime..ctor` →
    # `ReflectService.Register`），堆栈里没有 `InvokeEventObservers` ⇒ 无因果。
    # 按 §259 的先例，§259 三条 finish 判据共用 `new LlmRuntime(ctx)` 夹具，
    # 偶发会随机落在其中任一条 ⇒ **整族一起列入**，不按标号逐个补。
    # 三重验证：无变异单跑该判据 12 次全绿／无变异整工程 5 次 374 全绿／
    # 单跑 M1 零 extra。不删变异、不改宽 expected、不 A/B 归因。
    "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
    "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
    "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
    # ⚠️ 第三轮 `/tmp/mut263c.log` 的 M6 又落在
    # `TurnBoundaryDecisionsTests.RejectsADirectTurnInvocationWithoutADriverReservation`
    # （同为 `service "llm" has no isolation label`）。单跑该判据 12 次全绿、
    # 整工程 5 次 374 全绿 ⇒ 偶发。**按名字逐个补接不住随机落点**（§261 教训），
    # 于是下面改为**按症状**识别：本次输出里带 C294 形状的 [FAIL] 一律视为偶发。
    "RejectsADirectTurnInvocationWithoutADriverReservation",
}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：post-commit containment 的 catch（提交之后的观察者失败一律吞掉）。
CONTAIN_CATCH = r"""                catch (Exception error)
                {
                    // 提交点之后的观察者失败一律吞掉：事件已经进了日志，把它变回失败
                    // 只会让调用方以为"没记上"。
                    Log($"session \"{Id}\": {EventEvent} listener threw: {Describe(error)}");
                }"""

# M2：Commit 里解析观察者回调。
RESOLVE_CALLBACKS = r"""                callbacks = publication.ResolveEventCallbacks(evt);"""

# M8：Commit 里让事件快照失效。
INVALIDATE_SNAPSHOT = r"""            _log.Add(evt);
            _eventsSnapshot = null;"""

# M3：回合号递增 + turn/start 落盘。
TURN_START = r"""        var turn = phase.Turn + 1;
        Session.Append(new TurnStartEvent(turn));"""

# M7：只改回合号（同一锚点的另一半由 M3 用）。
TURN_COUNTER = r"""        var turn = phase.Turn + 1;"""

# M4：step/start 落盘。
STEP_START = r"""                Session.Append(new StepStartEvent(turn, step));"""

# M5：step/end 的 finally。
STEP_END = r"""                finally
                {
                    Session.Append(new StepEndEvent(turn, step));
                }"""

# M6：turn/end 的 finally。
TURN_END = r"""        finally
        {
            Session.Append(new TurnEndEvent(turn, turnEnds ?? new CompletedTurnEnd()));
        }"""

MUTATIONS = [
    (
        # ⚠️ 第一轮实测 T3 **绿得有理**：`turn/end` 是最外层 `finally` 里
        # `_log.Add` 之后才通知观察者，containment 与否不改变这条判据的可观察
        # 后果（日志最后一条仍是 turn/end、第二回合照跑）。按实测收 expected；
        # T1／T2 红在 `Assert.Single()` 空集（step/start 与 turn/start 的观察者
        # 外溢打断了 try，对应的 step/end 与 turn/end 没有落盘）。
        "M1 containment 不再吞掉观察者失败",
        [(SESSION_STORE, CONTAIN_CATCH,
          r"""                catch (Exception)
                {
                    throw;
                }""")],
        [T1, T2],
    ),
    (
        # 观察者回调恒 null ⇒ 三个监听器都没被调用，置位正对照全红。
        "M2 不再解析 session/event 观察者",
        [(SESSION, RESOLVE_CALLBACKS,
          r"""                callbacks = null;""")],
        [T1, T2, T3],
    ),
    (
        # turn/start 不落盘 ⇒ 三条的边界计数平衡全红。
        "M3 不再落 turn/start",
        [(REACT_LOOP, TURN_START,
          r"""        var turn = phase.Turn + 1;
        _ = turn;""")],
        [T1, T2, T3],
    ),
    (
        # step/start 不落盘 ⇒ T1 的四格边界计数与「被观察事件在日志里」补格红。
        "M4 不再落 step/start",
        [(REACT_LOOP, STEP_START,
          r"""                _ = step;""")],
        [T1],
    ),
    (
        # step/end 不落盘 ⇒ T1 的 stepEnd 计数与「step/end 早于 turn/end」红。
        "M5 不再落 step/end",
        [(REACT_LOOP, STEP_END,
          r"""                finally
                {
                    _ = step;
                }""")],
        [T1],
    ),
    (
        # turn/end 不落盘 ⇒ 三条的终局计数与日志末尾红。
        "M6 不再落 turn/end",
        [(REACT_LOOP, TURN_END,
          r"""        finally
        {
            _ = turnEnds;
        }""")],
        [T1, T2, T3],
    ),
    (
        # 回合号恒 1 ⇒ T2／T3 第二回合的 `Turn == 2` 补格红；T1 单回合绿得有理。
        "M7 回合号不再递增",
        [(REACT_LOOP, TURN_COUNTER,
          r"""        var turn = 1;""")],
        [T2, T3],
    ),
    (
        # ⚠️ 快照不失效 ⇒ SnapshotEvents() 返回旧快照，所有读日志的判据一起红。
        # 宽变异，按 §259／§262 如实记 collateral，标 `RED-BUT-COLLATERAL`。
        "M8 事件快照不再失效",
        [(SESSION, INVALIDATE_SNAPSHOT,
          r"""            _log.Add(evt);
            // mutation: snapshot kept""")],
        [T1, T2, T3],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# §254／…／§262 口径：按实测补进 expected 并逐条注明；
# 不删变异、不改宽 expected 去凑、不把变异收窄成只为判据定做的形状。
# ⚠️ 八份原始输出里**没有** `service "llm" has no isolation label`（C294 偶发）
# ⇒ 这些 extra 全是有因果的真红，不是偶发，可以安全补进 expected。
COLLATERAL = {
    # catch 改 throw ⇒ §255 那条 step/end containment 判据一起红（同一个因）。
    # 共 1 条，逐条由 /tmp/mut263a.log 的 extra 抄录。
    "M1": [
        "ContainsAStepEndObserverFailureWithoutChangingContinuation",
    ],
    # 观察者回调恒 null ⇒ 所有挂 session/event 监听器的既有判据一起红。
    # 共 21 条，逐条由 /tmp/mut263a.log 的 extra 抄录。
    "M2": [
        "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle",
        "ADisposalDuringStreamingProducesTheDisposedTurnReason",
        "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
        "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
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
    # 不落 turn/start ⇒ 所有判 turn/start 或首回合边界的既有判据一起红。
    # 共 14 条，逐条由 /tmp/mut263a.log 的 extra 抄录。
    "M3": [
        "ACancelMidStepDropsEveryQueuedTailItem",
        "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle",
        "AgentCreatedFiresStartupForCreateAndResumeForResume",
        "ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep",
        "DoesNotRetryWhenTheRecoveryListenerFails",
        "KeepsTheBoundaryNestingForASimpleTurn",
        "LetsCancellationWinOverARetryAction",
        "LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses",
        "OwnerUnloadDrainsBeforeUnregisteringAndBeforeDetachingTheSession",
        "RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload",
        "ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader",
        "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering",
        "RoundTripsToolCallsThroughTheScheduler",
        "WhenIdleResolvesForAWaiterWhoseAwaitedRunFails",
    ],
    # 不落 step/start ⇒ 所有判 step/start 或步边界嵌套的既有判据一起红。
    # 共 9 条，逐条由 /tmp/mut263a.log 的 extra 抄录。
    "M4": [
        "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle",
        "AgentCreatedFiresStartupForCreateAndResumeForResume",
        "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
        "KeepsMaxTokensStickyAcrossALaterCompletedStep",
        "KeepsTheBoundaryNestingForASimpleTurn",
        "ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader",
        "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering",
        "RoundTripsToolCallsThroughTheScheduler",
        "TheRequestIsDispatchedAfterTheStepIsOpened",
    ],
    # 不落 step/end ⇒ 所有判 step/end 或边界闭合的既有判据一起红。
    # 共 9 条，逐条由 /tmp/mut263a.log 的 extra 抄录。
    "M5": [
        "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle",
        "AgentCreatedFiresStartupForCreateAndResumeForResume",
        "ContainsAStepEndObserverFailureWithoutChangingContinuation",
        "FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled",
        "KeepsTheBoundaryNestingForASimpleTurn",
        "ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort",
        "RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch",
        "ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader",
        "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering",
    ],
    # ⚠️ 不落 turn/end ⇒ 所有判终局/边界平衡的既有判据一起红（宽变异）。
    # 共 50 条，逐条由 /tmp/mut263a.log 的 extra 抄录。
    "M6": [
        "ACancelDuringThePreStepWaterfallBeatsTheRejection",
        "ACancelMidStepDropsEveryQueuedTailItem",
        "ACancelledTurnRecordsTheAbortedReasonAndCloses",
        "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
        "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle",
        "ADefaultNextEnterKeepsTheClaimedMessageUnchanged",
        "ADisposalDuringStreamingProducesTheDisposedTurnReason",
        "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
        "AFollowupOpensOneTurnAndOneStep",
        "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
        "APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked",
        "ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep",
        "AbandonsTheStartedAttemptWhenFinalBlockAssemblyFails",
        "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
        "AnAgentWithoutProviderOrModelFailsWithAClearError",
        "AnEmptyFirstBatchOwnsTheTurnBoundaryWithoutSpendingAModelCall",
        "AnEnterWithAdditionalMessagesRecordsSeparateSources",
        "AnUnregisteredRouteIsToleratedByThePreparation",
        "AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage",
        "AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage",
        "AppendsEachCallsContextsOnlyAfterAllToolResults",
        "AppendsMultipleContextsDeferredByOneCompositeTool",
        "CancelOnAnIdleAgentIsANoOpAndTheNextPromptStillRuns",
        "ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep",
        "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
        "ContainsAStepEndObserverFailureWithoutChangingContinuation",
        "DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees",
        "DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep",
        "DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart",
        "DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery",
        "DoesNotRetryWhenTheRecoveryListenerFails",
        "FinalizesNothingWhenCancelledBeforeAnyVisibleContent",
        "FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled",
        "KeepsMaxTokensOutOfTheNextTurn",
        "KeepsMaxTokensStickyAcrossALaterCompletedStep",
        "KeepsTheBoundaryNestingForASimpleTurn",
        "LetsCancellationWinOverARetryAction",
        "OwnerUnloadDrainsBeforeUnregisteringAndBeforeDetachingTheSession",
        "ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort",
        "PreservesTheStreamFailureWhenItsDurableSettlementIsRejected",
        "RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch",
        "RecordsNormalizedModelErrorsOnTheTurnBoundary",
        "RendersACodedErrorThrownFromAPlugin",
        "ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps",
        "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering",
        "RoundTripsToolCallsThroughTheScheduler",
        "SurfacesMaxTokensAsTheTurnEndReason",
        "TheFirstTypedCauseWinsForAnActiveTurn",
        "ThrowsWhenToolCallsArriveWithoutTheToolsService",
        "WhenIdleWaitsForTheActivityThatReplacedTheOneItStartedWaitingOn",
    ],
    # 回合号恒 1 ⇒ 所有判回合坐标/序列重开的既有判据一起红。
    # 共 10 条，逐条由 /tmp/mut263a.log 的 extra 抄录。
    "M7": [
        "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle",
        "ClearsAPreviousCapacityWhenTheNextRouteAdvertisesNone",
        "LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne",
        "PreservesAnExplicitAgentMaxTokensAcrossAProviderSwitch",
        "RecordsASecondCapacityWhenTheRouteChanges",
        "RematerializesTheAdapterMaxTokensAfterAProviderSwitch",
        "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering",
        "RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader",
        "StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne",
        "SupportsPerTurnEffortChangesAndRestoresTheEffectiveValue",
    ],
    # ⚠️ 快照不失效 ⇒ 所有读 SnapshotEvents 的既有判据一起红（最宽变异，
    # RED-BUT-COLLATERAL，不冒充判别性证明）。
    # 共 87 条，逐条由 /tmp/mut263a.log 的 extra 抄录。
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
        "ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep",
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
