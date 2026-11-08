# -*- coding: utf-8 -*-
r"""§309 的变异测试（上游 `packages/core/agent-loop/tests/resume.spec.ts`
的 `:705` `successful resume disposal retires its caller-owned transaction effects`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§308 沿用，
本片是第三十三次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨两份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）与
`src/Dsh.Session`（27 个 `.cs`），共 57 个文件。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源限定在该工程。

判据名字（新建 `ResumeLifecycleEffectRetirementTests.cs`）：
  · T1 REGISTER = AResumedSessionRegistersItsCallerOwnedLifecycleEffect
  · T2 RETIRE   = DisposingTheResumeHandleRetiresOnlyItsLifecycleEffect
  · T3 RENEW    = ARetiredLifecycleEffectLetsTheSameSessionResumeAgain

⚠️ **探针先于判据（§305）**：实测 `EffectHandle.DisposeAsync()` 不从
`Fiber._disposables` 移除自己，于是上游「标签消失」在本仓结构上不成立；
本片改钉「那一条句柄进入 disposed、同族全销毁、工厂/服务仍 active、总数不变」。
⇒ 变异要分别钉住「标签」与「销毁」两个方向，别只改一处就宣称全链有牙齿。

⚠️ 第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、
不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ 按 §298 教训 `UNSTABLE` 在 `COLLATERAL` 之后**按标号做差集**。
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
base.STEM = "mut-resume-lifecycle-effect-retirement"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 482
base.FLAKY = set(base.FLAKY)

LOOP = "AgentLoop.cs"
AGENT = "ReactLoopAgent.cs"
SESSION = "Session.cs"
base.FILES = {
    LOOP: base.SOURCES["Dsh.AgentLoop"] / LOOP,
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
}

T1 = "AResumedSessionRegistersItsCallerOwnedLifecycleEffect"
T2 = "DisposingTheResumeHandleRetiresOnlyItsLifecycleEffect"
T3 = "ARetiredLifecycleEffectLetsTheSameSessionResumeAgain"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# 生命周期 effect 的 label（`:705` 的 `agentLoop.lifecycle(<id>)`）。
LIFECYCLE_LABEL = r"""                },
                $"agentLoop.lifecycle({id})");"""

# 作用域 effect 的 label（同族的第二格）。
SCOPE_LABEL = r"""                            ]),
                            $"agentLoop.scope({id})");"""

# 一次性 resume-load effect 的 label（T1 的「已收尾」正对照）。
LOAD_LABEL = r"""            }),
            $"agentLoop.resume-load({id})");"""

# `DisposeLifecycleAsync` 的 finally：两个"不再跟随"登记要一起摘。
# ⚠️ 整段锚定 —— `unfollowOwner.DisposeAsync()` 在 `ResumeWithCoreAsync`
# 的 finally（1151 行）还有一处，短锚点会串位。
RETIRE_BOTH = r"""                if (unfollowOwner is not null)
                {
                    await unfollowOwner.DisposeAsync().ConfigureAwait(false);
                }

                if (unfollowScope is not null)
                {
                    await unfollowScope.DisposeAsync().ConfigureAwait(false);
                }"""

# `ResumeWithCoreAsync` 的 finally：一次性 `resume-load` effect 在这里收尾。
# ⚠️ 整段锚定（带 `ownerCtx.Fiber.AssertActive()`）—— 与 `RETIRE_BOTH` 里的
# `unfollowOwner.DisposeAsync()` 是同名但**不同**的两道门。
LOAD_RETIRE = r"""            finally
            {
                await unfollowOwner.DisposeAsync().ConfigureAwait(false);
            }

            ownerCtx.Fiber.AssertActive();"""

# 用户消息落盘（请求历史由 `Session.DeriveMessages()` 派生，改这里两边一起变）。
APPEND_USER = r"""                    Session.Append(new UserMessageEvent(message)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });"""

# restore 分支的普通恢复标记（stored 前缀第三条）。
MARKER = r"""            Append(new SessionEndSeedEvent());"""

# 请求里的派生历史。
REQUEST_MESSAGES = r"""            Messages = boundaryMessages,"""

MUTATIONS = [
    (
        # ① label 文本改错 ⇒ 三条都找不到那条 effect（最窄的形状证据）。
        "M1 lifecycle 标签写错",
        [(LOOP, LIFECYCLE_LABEL,
          r"""                },
                $"agentLoop.lifecycleX({id})");""")],
        [T1, T2, T3],
    ),
    (
        # ② dispose 不再销毁 owner effect ⇒ T2/T3 的「已退役」断言红。
        #    `Teardown()` 仍跑，所以第二次 resume 仍可能成功 ⇒ 这是**最窄**的
        #    「退役」证据，不拿第二次 resume 当挡箭牌。
        "M2 dispose 不销毁 owner effect",
        [(LOOP, RETIRE_BOTH,
          r"""                if (unfollowOwner is not null)
                {
                    _ = unfollowOwner;
                }

                if (unfollowScope is not null)
                {
                    await unfollowScope.DisposeAsync().ConfigureAwait(false);
                }""")],
        [T2, T3],
    ),
    (
        # ③ `ResumeWithCoreAsync` 的 finally 不再销毁 `resume-load` effect
        #    ⇒ 只有 T1 的「一次性 load 已收尾」正对照红。
        #    ⚠️ 首版改的是 `DisposeLifecycleAsync` 里的 `unfollowScope.DisposeAsync()`
        #    ，实测 **GREEN**：`scope` 那一条由另一道门销毁，改的行不在被判路径上
        #    ⇒ 按 §198「删了绿先数别处有几道门／换落点」换到 1151 这一道，
        #    与 M2（lifecycle 不销毁，红 T2/T3）构成同族两条不同 effect 的互补窄证据。
        "M3 resume-load effect 不销毁",
        [(LOOP, LOAD_RETIRE,
          r"""            finally
            {
                _ = unfollowOwner;
            }

            ownerCtx.Fiber.AssertActive();""")],
        [T1],
    ),
    (
        # ④ scope label 改错 ⇒ T1 的 active 正对照与 T2 的 disposed 断言红。
        "M4 scope 标签写错",
        [(LOOP, SCOPE_LABEL,
          r"""                            ]),
                            $"agentLoop.scopeX({id})");""")],
        [T1, T2],
    ),
    (
        # ⑤ resume-load label 改错 ⇒ 只有 T1 的「一次性 load 已收尾」红。
        "M5 resume-load 标签写错",
        [(LOOP, LOAD_LABEL,
          r"""            }),
            $"agentLoop.resume-loadX({id})");""")],
        [T1],
    ),
    (
        # ⑥ 用户消息文案写错 ⇒ T3 的 `UserTexts` 逐字红（§305／§307 M6 同款，最窄）。
        "M6 用户消息文案写错",
        [(AGENT, APPEND_USER,
          r"""                    Session.Append(new UserMessageEvent(Messages.CreateUserMessage(
                        [new TextBlock("wrong")]))
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });""")],
        [T3],
    ),
    (
        # ⑦ 恢复标记不落盘 ⇒ stored 前缀少一条 ⇒ T3 的三条逐字红（宽变异）。
        "M7 恢复标记不落盘",
        [(SESSION, MARKER,
          r"""            _ = _log.Count;""")],
        [T3],
    ),
    (
        # ⑧ 请求历史截断 ⇒ T3 的 `UserTexts` 红（§308 M6 同款，最宽）。
        "M8 请求历史截断",
        [(AGENT, REQUEST_MESSAGES,
          r"""            Messages = boundaryMessages.Take(1).ToList(),""")],
        [T3],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# 第一轮 `mut309a.log`：`RED=7 GREEN=1 OTHER=0`。M1／M2／M4／M5 零 `missed`
# 零 `extra`；M6／M7／M8 是宽变异，8 组同因 `extra` 共 **117** 条
# （逐变异行与 VERDICT TABLE 两处 `extra` 由 `ast.literal_eval` 解析后
# 逐位对撞一致；写文件再跑，不用 heredoc）
# ⇒ 全部进 `COLLATERAL`（M1 0／M2 0／M3 0／M4 0／M5 0／M6 65／M7 9／M8 43）。
# ⚠️ 首版 M3 改的是 `DisposeLifecycleAsync` 里的 `unfollowScope.DisposeAsync()`
# ，实测 **GREEN**（`missed=[T2]`）：`scope` 那一条由另一道门销毁，
# 改的行不在被判路径上 ⇒ 按 §198「删了绿先数别处有几道门／换落点」
# 换到 `ResumeWithCoreAsync` 的 finally（1151 行，`resume-load` 的销毁门）。
# 单变异探测 `mut309m3.log`：`RED=1 GREEN=0 OTHER=0`
# / **`ALL DISCRIMINATING`** / 只红 T1 / `extra=[]`
# ⇒ 按「换过落点只收新落点探测日志的红单」，旧 M3 的 GREEN 行一条都不搬。
# ⚠️ 零 `missed` 的 8 条 expected 一条都不收窄；M3 新落点也零 `missed`。
# ⚠️ M1（lifecycle 标签）／M2（lifecycle 不销毁）／M3（resume-load 不销毁）
# ／M4（scope 标签）／M5（resume-load 标签）**零 collateral**，
# 是「标签」与「销毁」两条接缝上最窄的五个方向；M2 与 M3 是同族两条
# 不同 effect 的互补证据。M6／M7／M8 是打穿全仓的宽变异，
# 标 `RED-BUT-COLLATERAL`，不冒充窄判别性证据。
# ⚠️ `UNSTABLE` 从第一轮起按标号与 `COLLATERAL` 做差集。
COLLATERAL = {
    'M1': [
    ],
    'M2': [
    ],
    'M3': [
    ],
    'M4': [
    ],
    'M5': [
    ],
    'M6': [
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
        'AResumedAgentContinuesTheCompensatedHistoryIntoTheNextRequest',
        'ARetryAfterTheFailedTraversalDispatchesExactlyOneRequest',
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASecondTurnCompletesWithPairedStepBoundariesAfterTheObserverThrows',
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
        'TheForkedRequestContinuesTheFailedHistoryAndClosesTurnTwo',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    'M7': [
        'ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle',
        'AResumeOfACompensatedFailureInheritsTheStoredLogWithoutExtraClosers',
        'AResumedSessionStoresItsRepairSuffixDurablyBeforePublication',
        'ReplaysASessionLogIntoAnIdenticalDerivedHistory',
        'ResumeAppendsInterruptedTurnClosersDurablyThroughTheHandle',
        'ResumeAwaitsSetupWhileUnpublishedThenPublishesInOrder',
        'ResumeClosesAnInterruptedToolCallDurably',
        'ResumeOverATornPhysicalTailContinuesFromTheCommittedPrefix',
        'ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering',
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
        'AResumedAgentContinuesTheCompensatedHistoryIntoTheNextRequest',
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
        'TheForkedRequestContinuesTheFailedHistoryAndClosesTurnTwo',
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
