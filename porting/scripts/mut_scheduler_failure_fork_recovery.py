r"""§306 的变异测试（上游 `packages/core/agent-loop/tests/resume.spec.ts`
的 `it.each(['resume','fork'])` `:979` 的 **fork 档**：调度 prepare 抛错之后
fork 出来的会话仍按模型顺序补齐两条工具结果并接着跑下一趟）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§305 沿用，
本片是第三十次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨两份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）与
`src/Dsh.Session`（27 个 `.cs`），共 57 个文件。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源限定在该工程。

判据名字（新建 `SchedulerFailureForkRecoveryTests.cs`）：
  · T1 ERROR  = ALiveSchedulerFailureEndsTheTurnWithTheVerbatimUnknownError
  · T2 FORK   = AForkBeforeTheFailedTurnEndSynthesizesBothPendingResults
  · T3 REPLAY = TheForkedRequestContinuesTheFailedHistoryAndClosesTurnTwo

⚠️ **本片推翻 §303 写下的「`stored` 那两格是真·落差」**。逐格核到生产：
`ToolCallRecovery.Observe` 从 `AssistantMessageEvent` 的每个 `ToolCallBlock` 建
pending，只有落过 `ToolCallEvent` 的标 started，`Results()` 按模型顺序补
`[TOOL_OUTCOME_UNKNOWN, TOOL_NOT_STARTED]`；切点早于第一个 `StepEndEvent`／
`TurnEndEvent`（那三条边界会 `Clear()`）即可复现上游用「步主当场补」得到的
同一份日志。⇒ **「补偿落点不同」≠「补偿结果不可观察」**。

⚠️ 三条分别盯住「活调度失败的逐字 UNKNOWN 终局 ＋ 零结果落盘」
「fork seed 补出的两个码与模型顺序」「下一趟请求的六项历史与 turn 2 收敛」。
第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、
不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ 按 §298 教训 `UNSTABLE` 在 `COLLATERAL` 之后**按标号做差集**。
⚠️ 锚点里含反斜杠／引号 ⇒ 一律写进本文件用 `r-字符串`，
**不在 heredoc 里现拼**（§195／§298 老坑：heredoc 把 `\n` 也吞掉，
本片首次用 heredoc 探测时 `ASSISTANT_ARM` 假报 0 次）。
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
base.STEM = "mut-scheduler-failure-fork-recovery"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 473
base.FLAKY = set(base.FLAKY)

AGENT = "ReactLoopAgent.cs"
REPAIR = "SessionRepair.cs"
FORK = "SessionForkSeed.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    REPAIR: base.SOURCES["Dsh.Session"] / REPAIR,
    FORK: base.SOURCES["Dsh.Session"] / FORK,
}

T1 = "ALiveSchedulerFailureEndsTheTurnWithTheVerbatimUnknownError"
T2 = "AForkBeforeTheFailedTurnEndSynthesizesBothPendingResults"
T3 = "TheForkedRequestContinuesTheFailedHistoryAndClosesTurnTwo"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# 普通异常压成 UNKNOWN 失败的那一行（M1／M2 同一行的两个方向）。
FAILURE_SHAPE = r"""                    : new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown));"""

# 恢复结果的两个码：started → TOOL_OUTCOME_UNKNOWN，未开始 → TOOL_NOT_STARTED。
RECOVERY_CODES = r"""                    started
                        ? new ToolResultError("ToolOutcomeUnknownError", SessionRecoveryCodes.ToolOutcomeUnknown)
                        : new ToolResultError("ToolNotStartedError", SessionRecoveryCodes.ToolNotStarted))"""

# 用户消息落盘（Claim 之后，下一趟请求的 user 内容从这里来）。
APPEND_USER = r"""                    Session.Append(new UserMessageEvent(message)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });"""

# fork seed 的关闭原因。
FORKED_CAUSE = r"""        prefix.AddRange(SessionRepair.OpenTurnClosers(prefix, OpenTurnCloseCause.Forked));"""

# fork seed 复制前缀的循环。
FORK_PREFIX = r"""        for (var index = 0; index <= boundary.Value; index++)
        {
            prefix.Add(events[index]);
        }"""

# ToolCallRecovery 从助手消息登记 pending 的那条臂。
ASSISTANT_ARM = r"""                case AssistantMessageEvent assistant:
                    foreach (var block in assistant.Message.Content)
                    {
                        if (block is ToolCallBlock call)
                        {
                            _pendingCalls[call.Id] = new PendingCall(assistant.Turn, assistant.Step);
                        }
                    }

                    break;"""

# 请求里的历史消息（对称共享路径只改这一处赋值，不动 DeriveMessages() 本体）。
REQUEST_MESSAGES = r"""            Messages = boundaryMessages,"""

MUTATIONS = [
    (
        # ① 失败文案写错 ⇒ 只有 T1 的逐字断言红；与 M2 互补（同一行两个方向）。
        "M1 失败文案写错",
        [(AGENT, FAILURE_SHAPE,
          r"""                    : new LlmFailure("wrong", LlmErrorCodes.Unknown));""")],
        [T1],
    ),
    (
        # ② 失败机器码写错 ⇒ 只有 T1 的 UNKNOWN 断言红。
        "M2 失败机器码写错",
        [(AGENT, FAILURE_SHAPE,
          r"""                    : new LlmFailure(ErrorChain(error), "WRONG"));""")],
        [T1],
    ),
    (
        # ③ 两个恢复码对调 ⇒ 只有 T2 的码序列红（T3 只判 callId／项数，不判码）。
        "M3 两个恢复码对调",
        [(REPAIR, RECOVERY_CODES,
          r"""                    started
                        ? new ToolResultError("ToolOutcomeUnknownError", SessionRecoveryCodes.ToolNotStarted)
                        : new ToolResultError("ToolNotStartedError", SessionRecoveryCodes.ToolOutcomeUnknown))""")],
        [T2],
    ),
    (
        # ④ 用户消息文案写错 ⇒ T3 的六项历史逐字红（T1／T2 不看用户文本）。
        "M4 用户消息文案写错",
        [(AGENT, APPEND_USER,
          r"""                    Session.Append(new UserMessageEvent(Messages.CreateUserMessage(
                        [new TextBlock("wrong")]))
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });""")],
        [T3],
    ),
    (
        # ⑤ fork 关闭原因换成 interrupted ⇒ 合成 turn/end 不再是 ForkedTurnEnd，
        #    T2 的原因断言红；文案与消息 id 前缀也跟着变，但 T3 不读它们。
        "M5 fork 关闭原因写错",
        [(FORK, FORKED_CAUSE,
          r"""        prefix.AddRange(SessionRepair.OpenTurnClosers(prefix, OpenTurnCloseCause.Interrupted));""")],
        [T2],
    ),
    (
        # ⑥ fork seed 丢掉最后一条（正是唯一落过盘的 tool/call）⇒ 前缀逐位
        #    不再相等、两条结果都退化成 TOOL_NOT_STARTED，且重放时序号不连续。
        "M6 seed 丢掉最后一条事件",
        [(FORK, FORK_PREFIX,
          r"""        for (var index = 0; index < boundary.Value; index++)
        {
            prefix.Add(events[index]);
        }""")],
        [T2, T3],
    ),
    (
        # ⑦ 只登记第一个 pending ⇒ 合成结果少一条，T2 的计数与 T3 的六项历史都红。
        "M7 只登记第一个 pending 调用",
        [(REPAIR, ASSISTANT_ARM,
          r"""                case AssistantMessageEvent assistant:
                    foreach (var block in assistant.Message.Content)
                    {
                        if (block is ToolCallBlock call && _pendingCalls.Count == 0)
                        {
                            _pendingCalls[call.Id] = new PendingCall(assistant.Turn, assistant.Step);
                        }
                    }

                    break;""")],
        [T2, T3],
    ),
    (
        # ⑧ 请求历史只留第一条 ⇒ T3 的六项序列红（宽变异，不动 DeriveMessages 本体）。
        "M8 请求历史截断",
        [(AGENT, REQUEST_MESSAGES,
          r"""            Messages = boundaryMessages.Take(1).ToList(),""")],
        [T3],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# 第一轮 `mut306a.log`：`RED=8 GREEN=0 OTHER=0`、**8 条 `missed=[]`**、
# 8 组同因 `extra` 共 **133** 条（逐变异行与 VERDICT TABLE 两处 `extra`
# 由 `ast.literal_eval` 解析后逐位对撞一致；写文件再跑，不用 heredoc）。
# ⇒ 全部进 `COLLATERAL`（M1 10／M2 6／M3 1／M4 62／M5 2／M6 8／M7 3／M8 41）。
# ⚠️ 8 条 `expected` 一条都不收窄：零 `missed`，且 `extra` 里没有本片三条判据
# ⇒ 不补 expected、不补夹具、不换落点。
# ⚠️ M3（两个恢复码对调）只红本片 T2 ＋ 1 条既有判据；M5（fork 关闭原因）只
# 2 条、M7（只登记第一个 pending）只 3 条 ⇒ 是三条最窄的判别性证据。
# M1／M2 是同一行两个方向的互补改写；M4／M8 是打穿全仓的宽变异，
# 标 `RED-BUT-COLLATERAL`，不冒充窄判别性证据。
COLLATERAL = {
    'M1': [
        'AFailedFreezeTraversalEndsTheTurnWithTheVerbatimErrorAndNoRequest',
        'AModelLessAgentNamesTheRequestWaterfallAndClosesOneBalancedTurn',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AnAgentWithoutProviderOrModelFailsWithAClearError',
        'AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode',
        'DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart',
        'DoesNotRetryWhenTheRecoveryListenerFails',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
    ],
    'M2': [
        'AFailedFreezeTraversalEndsTheTurnWithTheVerbatimErrorAndNoRequest',
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'APreCommitStepStartFailureDoesNotInventAStepBoundary',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork',
        'AnOpaqueWaterfallThrowKeepsTheSameInstanceAndUnknownCode',
    ],
    'M3': [
        'ResumeClosesAnInterruptedToolCallDurably',
    ],
    'M4': [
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
        'TheAdmittedInjectReachesTheFollowingRequestAndDerivedHistoryVerbatim',
        'TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall',
        'TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    'M5': [
        'AMidTurnForkSeedClosesTheOpenTurnThenStartsAtTurnThree',
        'EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults',
    ],
    'M6': [
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
        'AMidTurnForkSeedClosesTheOpenTurnThenStartsAtTurnThree',
        'AMidTurnForkSeedContinuesAsAResumeWithTheBranchedReply',
        'AReplayedSessionStillSeesThePendingInjectInItsNextStep',
        'EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults',
        'EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest',
        'ProjectsInheritedInboxEventsInAForkedSession',
        'TheAdmittedInjectReachesTheFollowingRequestAndDerivedHistoryVerbatim',
    ],
    'M7': [
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
        'EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults',
        'EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest',
    ],
    'M8': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
        'AFreshInstanceOverASeedLogStaysByteAlignedWithItsPredecessor',
        'ALaterTurnAppendExtendsThePreviousTurn',
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'APendingDecisionPublishesTheClaimedMessageVerbatim',
        'AReplayEnvelopeIsDetachedBeforeItIsLogged',
        'ARetryAfterTheFailedTraversalDispatchesExactlyOneRequest',
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASecondTurnPreStepAppendReachesOnlyThatTurnsRequest',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'AnInjectDuringTheRequestWaterfallJoinsTheNextRequest',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest',
        'DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees',
        'DisposingThePluginFiberRemovesAllFourListeners',
        'EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults',
        'EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary',
        'EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest',
        'EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix',
        'FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'RoundTripsToolCallsThroughTheScheduler',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
        'TheAdmittedInjectReachesTheFollowingRequestAndDerivedHistoryVerbatim',
        'TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall',
        'TheDerivedHistoryAndTheRequestKeepTheSameReplaySource',
        'TheFailedTraversalLeavesTheHistoryIdentityIntactForTheRetryRequest',
        'ThePostExecutePayloadCarriesTheUnchangedExecutionIdentity',
        'TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity',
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
