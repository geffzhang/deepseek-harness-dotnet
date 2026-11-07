r"""§277 的变异测试（上游 `packages/core/agent-loop/tests/interception.spec.ts` 的
`:382`／`:495`／`:534`，`describe('agent/pre-step')` 里的最后三条）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**：用 `importlib` 加载后覆盖
`STEM`／`PRISTINE`／`LOCK`／`OUT`／`SOURCES`／`TEST`／`RUNNER`／`FILES`／
`TOTAL_FLOOR`／`MUTATIONS`／`COLLATERAL`／`UNSTABLE`，再调它的 `main()`／
`run_all()`。骨架代码本身**一行没改**，所以「起手 `rmtree` 再 `snapshot()`、
基线前无条件重建、变异后 `--nologo --no-incremental` 重建、跑重建出来的 exe、
输出走文件重定向、每条变异原始输出另存、末尾从 pristine 还原并重建」这些
硬要求原样保留；`CHECK_ONLY`／`ONLY` 在模块加载时按 `sys.argv` 算好。

⚠️ **本片只在 `src/Dsh.AgentLoop` 一份 pristine（30 个 `.cs`）里**，改到三个源文件：
`ReactLoopAgent.cs`（blocked 终局、error 终局、Steer/Inject 归属）、
`ReactLoopInbox.cs`（Claim 的 NextTurn 范围）、
`AgentEvents.cs`（PreStepAsync 载荷、AgentErrorPayload.Error）。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源被限定在该工程内。

判据名字（各对应上游一条 `it`）：
  · T1 ORDER  = PreservesLaterQueuedWorkWhenAStepIsRejected                       (`:382`)
  · T2 BLOCKED= ABlockedPromptPreservesAdjacentQueuedPrompts                    (`:495`)
  · T3 THROW  = AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork (`:534`)

⚠️ **三条都是绝对断言**（不是 §275 那种两边对称比较）⇒ 落点自由度大，
但仍按「这一刻有没有落差」逐条预判：
① `turnEnds = new BlockedTurnEnd()` 只在 reject 路径 ⇒ 换终局只该碰 T1／T2；
② `LlmErrorCodes.Unknown` 与 `AgentErrorPayload.Error` 只在 error 路径 ⇒ 只该碰 T3；
③ `AgentPreStepPayload.Messages` 被 T1／T2 的 reject 判定读、T3 的抛错不读
   ⇒ 抹空只该碰 T1／T2（§276 M7 同款）；
④ `Steer`／`Inject` 只有 T1 调用 ⇒ 改归属只该碰 T1；
⑤ 「用户消息不落盘」是打穿全仓的宽变异、reject 后的 `Inbox.Clear()` 是
   reject 独有的窄路径 ⇒ 按实测收 `COLLATERAL`／`expected`。

⚠️ 第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、不改宽 `expected` 去凑。
⚠️ **四层自愈沿用 §261–§276**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次自愈
重跑并另存首次真实输出；`FLAKY` 已知偶发族 ＋ `c294_names(out)` 按症状族识别。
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
base.STEM = "mut-rejected-step-queued-work"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {"Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop"}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 395
# ⚠️ 第二轮实测：`AFinishErrorWithoutACodeEndsTheTurnAsUnknown` 第一轮在 M5 里
# 红过、第二轮没红 ⇒ 已知 `FLAKY` 偶发（§276 同款）。按 §252 从
# `COLLATERAL["M5"]` 删掉、按标号写 `UNSTABLE`，不预判、不抹掉真红。
base.UNSTABLE = {"M5": {"AFinishErrorWithoutACodeEndsTheTurnAsUnknown"}}

AGENT = "ReactLoopAgent.cs"
INBOX = "ReactLoopInbox.cs"
EVENTS = "AgentEvents.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    INBOX: base.SOURCES["Dsh.AgentLoop"] / INBOX,
    EVENTS: base.SOURCES["Dsh.AgentLoop"] / EVENTS,
}

T1 = "PreservesLaterQueuedWorkWhenAStepIsRejected"
T2 = "ABlockedPromptPreservesAdjacentQueuedPrompts"
T3 = "AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# reject 的终局（唯一）。
BLOCKED_END = r"""                    turnEnds = new BlockedTurnEnd();"""

# 任意异常压平出来的 UNKNOWN 失败（唯一）。
UNKNOWN_FAILURE = r"""new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown)"""

# AgentErrorPayload 的 Error 字段（唯一，缩进 12）。
ERROR_FIELD = r"""            Error = error,"""

# 用户消息逐条落盘（唯一，缩进 20/20/24/20；§276 M8 同款锚点）。
APPEND_USER = r"""                    Session.Append(new UserMessageEvent(message)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });"""

# PreStepAsync 的 Messages 载荷（唯一，§273／§276 同款锚点）。
PRE_STEP_MESSAGES = r"""                Messages = messages,"""

# Steer 唤醒到 NextStep / Inject 不唤醒到 NextStep（各唯一）。
STEER_WAKEUP = r"""    public void Steer(UserMessage message) => Send(message, InboxTarget.NextStep, true);"""
INJECT_WAKEUP = r"""    public void Inject(UserMessage message) => Send(message, InboxTarget.NextStep, false);"""

MUTATIONS = [
    (
        # ① reject 路径独有：换成 completed ⇒ T1 的 `Assert.Contains(... BlockedTurnEnd)`
        # 与 T2 的 `Assert.IsType<BlockedTurnEnd>` 红；T3 走 error 路径 ⇒ 绿。
        "M1 否决终局写成 completed",
        [(AGENT, BLOCKED_END,
          r"""                    turnEnds = new CompletedTurnEnd();""")],
        [T1, T2],
    ),
    (
        # ② error 终局独有：把 UNKNOWN 换成别的码 ⇒ T3 的
        # `Assert.Equal(LlmErrorCodes.Unknown, failure.Code)` 红；T1／T2 不进 catch ⇒ 绿。
        "M2 任意异常的失败码换成窗口超限",
        [(AGENT, UNKNOWN_FAILURE,
          r"""new LlmFailure(ErrorChain(error), LlmErrorCodes.ContextWindowExceeded)""")],
        [T3],
    ),
    (
        # ③ error 通知独有：把载荷里的异常换掉 ⇒ T3 的
        # `Assert.Equal(["prompt hook broke"], errors)` 红；T1／T2 没有 error 观察者 ⇒ 绿。
        "M3 agent-error 载荷换成别的异常",
        [(EVENTS, ERROR_FIELD,
          r"""            Error = new InvalidOperationException("wrong"),""")],
        [T3],
    ),
    (
        # ④ 第一版「一次认领整份 NextTurn」对本片三条全绿得有理：闸门挂在
        # pre-step 监听器里，而 `Claim` 在它之前就跑完了，那一刻 NextTurn 里
        # 只有被否决的那一条（相邻工作是闸门期间才 splice 进来的），
        # `Mutate` 又把 `int.MaxValue` clamp 到列表长度 ⇒ 没有落差。
        # 按 §253 换落点、不补夹具：改成「用户消息不落盘」（§276 M8 同款宽变异），
        # 队列照常清空、不挂。⚠️ 第二轮实测 T3 **绿得有理**：T3 本来就是零请求、
        # 判「零条 user/message」，不落盘反而更贴合 ⇒ 按实测收 expected 为 T1／T2。
        "M4 用户消息不落盘",
        [(AGENT, APPEND_USER,
          r"""                    _ = message;""")],
        [T1, T2],
    ),
    (
        # ⑤ T1／T2 的否决判定都读 `payload.Messages`；T3 的抛错不读 ⇒ 抹空只红 T1／T2。
        "M5 前步载荷抹空认领消息",
        [(EVENTS, PRE_STEP_MESSAGES,
          r"""                Messages = [],""")],
        [T1, T2],
    ),
    (
        # ⑥ 只有 T1 调 Steer：把它塞进 NextTurn ⇒ `NextStep` 少一条 ⇒ 只 T1 红。
        "M6 Steer 塞进 NextTurn",
        [(AGENT, STEER_WAKEUP,
          r"""    public void Steer(UserMessage message) => Send(message, InboxTarget.NextTurn, true);""")],
        [T1],
    ),
    (
        # ⑦ 只有 T1 调 Inject：把它塞进 NextTurn ⇒ `NextStep` 少一条 ⇒ 只 T1 红
        # （§276 M6 同款落点，但本片只有 T1 用它）。
        "M7 Inject 塞进 NextTurn",
        [(AGENT, INJECT_WAKEUP,
          r"""    public void Inject(UserMessage message) => Send(message, InboxTarget.NextTurn, false);""")],
        [T1],
    ),
    (
        # ⑧ reject 时连 NextStep 一起清掉。⚠️ 第一轮实测 T3 **绿得有理**：
        # 它走的是前步抛错的 error 路径，根本不进 `if (prepared.Rejected)` 这一行
        # ⇒ 按实测收 expected 为 T1／T2，不补夹具、不量身改样本去凑红。
        "M8 否决时清掉 NextStep",
        [(AGENT, BLOCKED_END,
          r"""                    turnEnds = new BlockedTurnEnd();
                    Inbox.Clear();""")],
        [T1, T2],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# /tmp/mut277a.log：8 红 0 绿。七条的 `extra` 全是同一个因的既有落点，按实测点名：
# · M1（blocked → completed）：凡判 `BlockedTurnEnd` 的既有判据，含 §276 两条。
# · M2（UNKNOWN → 窗口超限）：`AThrowingTurnStoppingListener...` 判 error 终局的码。
# · M3（error 载荷换异常）：九条既有判据都读 `AgentErrorPayload.Error.Message`。
# · M5（前步载荷抹空）：八条都读 `AgentPreStepPayload.Messages`（§276 M7 同款）。
# · M6／M7（Steer／Inject 归属）：既有判据都判 splice 的 target 或 staged 内容。
# · M8（reject 时清 NextStep）：§276 两条 staged 判据同因。
# ⚠️ M4 第一版（整份认领 NextTurn）对本片三条全绿得有理，第二版换了落点
#   ⇒ 第一轮红单不作数，第二轮照新日志重收了 38 条。
# ⚠️ M8 的 T3 绿得有理（走 error 路径，不进 reject 分支）⇒ 按实测收 expected。
# ⚠️ M4 的 T3 同样绿得有理（T3 本来零请求、判零条 user/message）⇒ 收为 T1／T2。
# /tmp/mut277b.log：8 红 0 绿，M1／M2／M3／M6／M7／M8 六条全 missed=[] extra=[]。
COLLATERAL = {
    "M1": [
        "APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked",
        "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
        "ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest",
        "RejectedBatchKeepsStagedInputForTheResumedRequest",
        "TheSamePluginBlocksADestructivePromptInsideANoStepTurn",
    ],
    "M2": ["AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives"],
    "M3": [
        "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
        "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
        "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
        "AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn",
        "AThrowingStepEndObserverCannotInterruptErrorFinalization",
        "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
        "PreservesTheStreamFailureWhenItsDurableSettlementIsRejected",
        "RecordsNormalizedModelErrorsOnTheTurnBoundary",
        "RendersACodedErrorThrownFromAPlugin",
    ],
    # 第二轮实测：M4「用户消息不落盘」是打穿全仓的宽变异，38 条 extra 全来自
    # 同一个因（凡判 `user/message` 落盘、请求历史或 inbox 归属的既有判据）。
    # 按实测逐条点名，标 `RED-BUT-COLLATERAL`，不冒充判别性证明。
    "M4": [
        "ACancelMidStepDropsEveryQueuedTailItem",
        "ADefaultNextEnterKeepsTheClaimedMessageUnchanged",
        "AFollowupOpensOneTurnAndOneStep",
        "ALatchedWakeAfterAnAbortIsReplayedAtConvergence",
        "AMaintenanceWakeIsLatchedAndReplayedAtConvergence",
        "APreStepListenerCanRewriteTheMessages",
        "ASteerFromATurnStoppingListenerContinuesTheSameTurn",
        "ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn",
        "AWakeAfterAnAbortStartsTheNextTurnInsteadOfJoiningTheAbortedOne",
        "AllFourSeamsFireForARealAllowedTurnWithAToolCall",
        "AnEnterWithAdditionalMessagesRecordsSeparateSources",
        "AnInjectDuringTheRequestWaterfallJoinsTheNextRequest",
        "AnInjectedMessageDoesNotWakeTheDriver",
        "AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage",
        "AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage",
        "AppendsEachCallsContextsOnlyAfterAllToolResults",
        "AppendsMultipleContextsDeferredByOneCompositeTool",
        "CancelOnAnIdleAgentIsANoOpAndTheNextPromptStillRuns",
        "CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch",
        "ConfigDrivenResumeSessionIdContinuesAPersistedSession",
        "ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest",
        "DisposingThePluginFiberRemovesAllFourListeners",
        "DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep",
        "DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource",
        "KeepInboxParksQueuedWorkAfterAnActiveTurnAborts",
        "KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls",
        "KeepsTheBoundaryNestingForASimpleTurn",
        "MixedSettledAndSameTickSendsPreserveOneTurnPerMessage",
        "ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort",
        "RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim",
        "RejectedBatchKeepsStagedInputForTheResumedRequest",
        "ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps",
        "RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload",
        "SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers",
        "SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt",
        "StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision",
        "TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity",
        "WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload",
    ],
    "M5": [
        "ADefaultNextEnterKeepsTheClaimedMessageUnchanged",
        "AllFourSeamsFireForARealAllowedTurnWithAToolCall",
        "AnEnterWithAdditionalMessagesRecordsSeparateSources",
        "PreservesEmptyNoCallDecisionsAndAnnouncesAnEmptyToolContinuation",
        "ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps",
        "StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision",
        "TheSamePluginBlocksADestructivePromptInsideANoStepTurn",
    ],
    "M6": [
        "ASteerFromATurnStoppingListenerContinuesTheSameTurn",
        "DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource",
        "KeepsMaxTokensStickyAcrossALaterCompletedStep",
        "RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim",
        "RejectedBatchKeepsStagedInputForTheResumedRequest",
        "StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision",
    ],
    "M7": [
        "ACancelDropsTheLatchedWakeSoItIsNotReplayed",
        "AllFourSeamsFireForARealAllowedTurnWithAToolCall",
        "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
        "ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest",
        "RejectedBatchKeepsStagedInputForTheResumedRequest",
        "StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision",
        "TheSamePluginBlocksADestructivePromptInsideANoStepTurn",
    ],
    "M8": [
        "ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest",
        "RejectedBatchKeepsStagedInputForTheResumedRequest",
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
