r"""§292 的变异测试（上游 `packages/core/agent-loop/tests/contract-regressions.spec.ts`
的 `describe('turn numbering continues across seeded sessions')` `:566`／`:603`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§291 沿用，
本片是第十六次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨两份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）与
`src/Dsh.Session`（27 个 `.cs`），只跑 `Dsh.AgentLoop.Tests.exe` ⇒
`extra` 来源限定在该工程。

判据名字（新建 `SeededTurnNumberingTests.cs`，自带 §285 同形状 private 假接缝）：
  · T1 FORKED  = AForkedAgentContinuesTurnNumbersAfterTheSeedLog
  · T2 CLOSER  = AMidTurnForkSeedClosesTheOpenTurnThenStartsAtTurnThree
  · T3 RESUME  = AMidTurnForkSeedContinuesAsAResumeWithTheBranchedReply

⚠️ 三条都走 `Session.Create(id, seed)` → `SessionForkSeed.Build` →
`ReactLoopAgent.TurnAsync` 的回合号推导与 `BuildRequest` 的头理由 ⇒
同一处生产改动既打新判据、也打同因既有落点。第一轮 `COLLATERAL` 留空，
按实测逐条点名补，不预判、不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ **四层自愈沿用 §261–§291**；**构建失败只看退出码**并另存原始输出；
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
base.STEM = "mut-seeded-turn-numbering"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 431
base.UNSTABLE = {}
base.FLAKY = set(base.FLAKY)  # 骨架既有偶发族，跨工程沿用

AGENT = "ReactLoopAgent.cs"
REPAIR = "SessionRepair.cs"
FORK = "SessionForkSeed.cs"
HEADER = "SessionRequestHeader.cs"
SESSION = "Session.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    REPAIR: base.SOURCES["Dsh.Session"] / REPAIR,
    FORK: base.SOURCES["Dsh.Session"] / FORK,
    HEADER: base.SOURCES["Dsh.Session"] / HEADER,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
}

T1 = "AForkedAgentContinuesTurnNumbersAfterTheSeedLog"
T2 = "AMidTurnForkSeedClosesTheOpenTurnThenStartsAtTurnThree"
T3 = "AMidTurnForkSeedContinuesAsAResumeWithTheBranchedReply"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# TurnAsync 从投影里读上一个回合号（文件末尾）。
LAST_TURN = r"""        return lastTurn;
    }
}"""

# fork 合成 closer 的 reason。
FORKED_REASON = r"""        OpenTurnCloseCause.Forked => new ForkedTurnEnd(),"""

# fork seed 把合成 closers 追加在 marker 之后。
ADD_CLOSERS = r"""        prefix.AddRange(SessionRepair.OpenTurnClosers(prefix, OpenTurnCloseCause.Forked));"""

# BuildRequest：有 baseline 就是 resume。
HEADER_REASON = r"""                baseline is null ? RequestHeaderReason.Initial : RequestHeaderReason.Resume,"""

# BuildRequest 读日志里折出来的上一个头。
BASELINE = r"""        var baseline = Session.RequestHeader();
        var surfaceGeneration = Session.Surface.ContentGeneration;"""

# 回合开始的唯一落盘点。
TURN_START = r"""        Session.Append(new TurnStartEvent(turn));"""

# 离线折叠逐条采纳 request/header。
FOLD_IF = r"""            if (sessionEvent is RequestHeaderEvent header)
            {
                state = CanonicalHeader(header.Header);
            }"""

# DeriveMessages 交回定长数组。
DERIVED = r"""        return [.. _derived];"""

MUTATIONS = [
    (
        # ① 回合号推导归零 ⇒ fork seed 之后从 1 起，T1 的 2／T2 的 3 一起红。
        "M1 回合号推导归零",
        [(AGENT, LAST_TURN,
          r"""        return 0;
    }
}""")],
        [T1, T2],
    ),
    (
        # ② 合成 closer 换成 interrupted ⇒ T2 的 Assert.IsType<ForkedTurnEnd> 红。
        "M2 合成 closer 换成 interrupted",
        [(REPAIR, FORKED_REASON,
          r"""        OpenTurnCloseCause.Forked => new InterruptedTurnEnd(),""")],
        [T2],
    ),
    (
        # ③ 不补合成 closers ⇒ seed 末条不再是 forked turn/end，T2 红。
        "M3 fork seed 不补合成边界",
        [(FORK, ADD_CLOSERS,
          r"""        prefix.AddRange([]);""")],
        [T2],
    ),
    (
        # ④ 头理由恒 initial ⇒ T3 的 [Resume] 红（宽变异：§285 同族也红）。
        "M4 头理由恒为 initial",
        [(AGENT, HEADER_REASON,
          r"""                RequestHeaderReason.Initial,""")],
        [T3],
    ),
    (
        # ⑤ 不再读日志里的上一个头 ⇒ 同样降级成 initial，T3 红。
        "M5 不再读日志里的上一个头",
        [(AGENT, BASELINE,
          r"""        EpochHeader? baseline = null;
        var surfaceGeneration = Session.Surface.ContentGeneration;""")],
        [T3],
    ),
    (
        # ⑥ 回合号整体加一 ⇒ T1／T2 的回合号逐字格红（宽变异）。
        "M6 回合开始号整体加一",
        [(AGENT, TURN_START,
          r"""        Session.Append(new TurnStartEvent(turn + 1));""")],
        [T1, T2],
    ),
    (
        # ⑦ 离线折叠不认头 ⇒ baseline 为空，T3 红（宽变异）。
        "M7 离线折叠跳过请求头",
        [(HEADER, FOLD_IF,
          r"""            if (sessionEvent is RequestHeaderEvent header
                && header.Reason == RequestHeaderReason.Series)
            {
                state = CanonicalHeader(header.Header);
            }""")],
        [T3],
    ),
    (
        # ⑧ 派生历史截掉末条 ⇒ T3 的「助手回复是最后一条」红（窄变异）。
        "M8 派生历史截掉末条",
        [(SESSION, DERIVED,
          r"""        return [.. _derived.SkipLast(1)];""")],
        [T3],
    ),
]

# ── 第一轮实测的 collateral（逐条点名，不预判） ────────────────────────────
# 首轮留空；第一轮 `RED=8 GREEN=0 OTHER=0`、8 条 `missed=[]`、6 组 `extra`
# 全是同因既有落点（M1 2／M4 3／M5 10／M6 14／M7 63／M8 33，共 125 条），
# 由 `$TEMP/mut292a.log` 的逐变异行与 VERDICT TABLE 两处 `extra` 用
# `ast.literal_eval` 自动生成并逐位对撞（两处都是 125 条）。
# ⚠️ 零 `missed` ⇒ `expected` 一条都不收窄、不删变异、不补夹具；
# M1／M4／M5／M6／M7／M8 是跨既有判据的宽变异，标 `RED-BUT-COLLATERAL`，
# 不冒充窄判别性证据；M2／M3 是只红本片 T2 一格的窄变异。
COLLATERAL = {
    'M1': [
        'ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle',
        'ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering',
    ],
    'M4': [
        'AFreshInstanceOverASeedLogStaysByteAlignedWithItsPredecessor',
        'AResumedInstanceLogsAResumeReasonAndInheritsTheSameModelEffort',
        'ResumedInstancesInheritTheEffortOnlyForTheSameModel',
    ],
    'M5': [
        'ADelegatingListenerCannotMutateTheSeedSoTheFoldStaysLogTrue',
        'AFreshInstanceOverASeedLogStaysByteAlignedWithItsPredecessor',
        'ALaterTurnAppendExtendsThePreviousTurn',
        'AResumedInstanceLogsAResumeReasonAndInheritsTheSameModelEffort',
        'EachTurnGetsItsOwnLocalHeaderWhileTheLogHeaderIsDetached',
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne',
        'ResumedInstancesInheritTheEffortOnlyForTheSameModel',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
        'TheToolHistoryUpdateIdentitiesComeFromTheLoggedDeveloperMessages',
    ],
    'M6': [
        'ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
        'AThrowingStepEndObserverCannotInterruptErrorFinalization',
        'AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives',
        'ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns',
        'AgentCreatedFiresStartupForCreateAndResumeForResume',
        'KeepsAModelAdapterCallbackSendInTheFollowingTurn',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'MixedSettledAndSameTickSendsPreserveOneTurnPerMessage',
        'PreservesIndependentMessageSourcesAcrossAnAdjacentSend',
        'ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader',
        'ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering',
        'SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers',
    ],
    'M7': [
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ADelegatingListenerCannotMutateTheSeedSoTheFoldStaysLogTrue',
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'AFreshInstanceOverASeedLogStaysByteAlignedWithItsPredecessor',
        'ALatchedWakeAfterAnAbortIsReplayedAtConvergence',
        'ALaterTurnAppendExtendsThePreviousTurn',
        'AResumedInstanceLogsAResumeReasonAndInheritsTheSameModelEffort',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'ASynchronousBurstGivesEveryMessageItsOwnStrictlyIncreasingTurn',
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
        'AThrowingStepEndObserverCannotInterruptErrorFinalization',
        'AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives',
        'ATurnEndObserverFailureIsContainedAndTheLoopSurvives',
        'ATurnStartObserverFailureCannotStarveTheLoopOrLaterTurns',
        'AWakeAfterAnAbortStartsTheNextTurnInsteadOfJoiningTheAbortedOne',
        'AddsItsNoticeAfterListenersThatRewriteTheStepBatch',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnInjectDuringTheRequestWaterfallJoinsTheNextRequest',
        'AnnouncesSameProviderAndCrossProviderRouteChangesFromTheAssembledSelection',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch',
        'ClearsAPreviousCapacityWhenTheNextRouteAdvertisesNone',
        'ContainsAStepEndObserverFailureWithoutChangingContinuation',
        'DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees',
        'DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource',
        'EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary',
        'EachTurnGetsItsOwnLocalHeaderWhileTheLogHeaderIsDetached',
        'EveryRequestHeaderRebuildsByteEqualFromItsOwnLogPrefix',
        'EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix',
        'FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled',
        'ForwardsAToolHarnessErrorOntoTheToolResultEvent',
        'HonorsAConfiguredToolOrderInTheHeaderAndTheDispatchedRequest',
        'KeepInboxParksQueuedWorkAfterAnActiveTurnAborts',
        'KeepsAModelAdapterCallbackSendInTheFollowingTurn',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'KeepsMaxTokensOutOfTheNextTurn',
        'KeepsMaxTokensStickyAcrossALaterCompletedStep',
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne',
        'LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest',
        'MarksTheSwitchNoticeWithItsOwnSourceKindAndReadableSummary',
        'MixedSettledAndSameTickSendsPreserveOneTurnPerMessage',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PassesThroughNonJsonArgumentsWithoutCrashing',
        'PreservesAnExplicitAgentMaxTokensAcrossAProviderSwitch',
        'PreservesEmptyNoCallDecisionsAndAnnouncesAnEmptyToolContinuation',
        'PreservesIndependentMessageSourcesAcrossAnAdjacentSend',
        'RecordsASecondCapacityWhenTheRouteChanges',
        'RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim',
        'RematerializesTheAdapterMaxTokensAfterAProviderSwitch',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'ResumedInstancesInheritTheEffortOnlyForTheSameModel',
        'RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader',
        'RoundTripsTheSwitchNoticeThroughTheSessionJsonBridge',
        'RoundTripsToolCallsThroughTheScheduler',
        'SequentialSendsEachGetTheirOwnTurnWithIncreasingNumbers',
        'SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
        'SupportsPerTurnEffortChangesAndRestoresTheEffectiveValue',
        'TheToolHistoryUpdateIdentitiesComeFromTheLoggedDeveloperMessages',
    ],
    'M8': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'APendingDecisionPublishesTheClaimedMessageVerbatim',
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'AnInjectDuringTheRequestWaterfallJoinsTheNextRequest',
        'AppendsAChangedPromptAfterCachedHistoryOnAnInHistoryRouteWhileTheSeriesContinues',
        'AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage',
        'AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'AppendsTheFirstRenderedPromptSkipsAnUnchangedOneAndReplacesTheRetainedNodeOnChange',
        'ClearsMultiblockAndNontextSystemNodesRatherThanTreatingThemAsDormant',
        'DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees',
        'DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving',
        'DisposingThePluginFiberRemovesAllFourListeners',
        'DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep',
        'EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary',
        'EmptiesAllActiveNodesWhenClearingAnInHistoryPrompt',
        'EmptiesEveryActiveTailNotJustTheLatest',
        'EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'ReservesAnEmptyHeadBeforeUserHistoryAndReplacesItWhenAPromptAppears',
        'RoundTripsToolCallsThroughTheScheduler',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity',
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
