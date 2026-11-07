r"""§289 的变异测试（上游 `packages/core/agent-loop/tests/request-reconstruction.spec.ts`
的 `describe('request stability across the loop')` 尾部 THEOREM `:856`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§288 沿用，
本片是第十三次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨两份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）与
`src/Dsh.Session`（27 个 `.cs`），只跑 `Dsh.AgentLoop.Tests.exe` ⇒
`extra` 来源限定在该工程。

判据名字（`RequestReconstructionTests.cs` 追加 3 条，同属 `:856` 一条 `it` 的三组观察面）：
  · T1 MESSAGES = EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix
  · T2 HEADER   = EveryRequestHeaderRebuildsByteEqualFromItsOwnLogPrefix
  · T3 BOUNDARY = EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary

⚠️ **先问「这一刻有没有落差」**：`Session.Create(id, seed)` 的 `Capture` 与
`Session.DeriveMessages()` 的 `return [.. _derived]` 都同时被原会话与重建会话走，
改它们是对称变异（两边一起变）⇒ 不取。八条里 M1/M2 只改「交给适配器的那一份请求」，
M3 只改「落盘那一份头」，M8 只改离线 `Fold` ⇒ 都是单边落差。
M4/M5/M6 各只碰 T2/T3 的一格；M7 是跨既有落点的宽变异，按实测记 `COLLATERAL`，
标 `RED-BUT-COLLATERAL`，不冒充窄判别性证据。

⚠️ 第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、不改宽 `expected` 去凑。
⚠️ **四层自愈沿用 §261–§288**；**构建失败只看退出码**并另存原始输出；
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
base.STEM = "mut-request-rebuild-theorem"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 425
base.UNSTABLE = {
    # 第一轮多红一次、第二轮与单变异复跑都稳定不红 ⇒ 已知偶发，按 §252 三重证伪。
    "M1": {"AThrowingStepEndObserverCannotInterruptErrorFinalization"},
    # 第二轮新冒出的两条 extra，单变异复跑与复跑前一轮都没有 ⇒ 偶发，不补 collateral。
    "M4": {
        "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
        "StopsNewDispatchesAndDrainsStartedBodiesBeforeSurfacingTheFirstFailure",
    },
    # 骨架 FLAKY 已知成员；第一轮红、第二轮与单变异复跑都不红。
    "M8": {"ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal"},
}
base.FLAKY = set(base.FLAKY)  # 骨架既有偶发族，跨工程沿用

AGENT = "ReactLoopAgent.cs"
HEADER = "SessionRequestHeader.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    HEADER: base.SOURCES["Dsh.Session"] / HEADER,
}

T1 = "EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix"
T2 = "EveryRequestHeaderRebuildsByteEqualFromItsOwnLogPrefix"
T3 = "EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# BuildRequest：请求的消息是 step/start 边界上派生的那一份。
BOUNDARY = r"""        var boundaryMessages = Session.DeriveMessages();"""

# 同一份边界消息塞进 GenerateOptions。
MESSAGES = r"""            Messages = boundaryMessages,"""

# 落盘那一份 EpochHeader 的 Config（与请求的 config 是两条可分离路径）。
HEADER_CONFIG = r"""            Config = config,"""

# 请求的采样标量三格。
TEMPERATURE = r"""            Temperature = config.Temperature,"""
STOP = r"""            Stop = config.Stop,"""
SESSION_ID = r"""            SessionId = Session.Id.Value,"""

# 步边界的唯一落盘点。
STEP_START = r"""                Session.Append(new StepStartEvent(turn, step));"""

# 纯离线重建：Fold 逐条采纳 request/header。
FOLD_IF = r"""            if (sessionEvent is RequestHeaderEvent header)
            {
                state = CanonicalHeader(header.Header);
            }"""

MUTATIONS = [
    (
        # ① 请求丢掉派生历史的第 0 个系统节点 ⇒ 重建出来的那份仍带着它，T1 红。
        "M1 请求截断派生历史首节点",
        [(AGENT, BOUNDARY,
          r"""        var boundaryMessages = Session.DeriveMessages().Skip(1).ToArray();""")],
        [T1],
    ),
    (
        # ② 请求丢掉最后一条（这一趟的用户原话）⇒ T1 的逐字重建与
        #    T3 的「原话在请求里」一起红。
        "M2 请求截断派生历史末节点",
        [(AGENT, MESSAGES,
          r"""            Messages = boundaryMessages.SkipLast(1).ToArray(),""")],
        [T1, T3],
    ),
    (
        # ③ 落盘头丢掉 stop ⇒ Fold(prefix) 与请求不再逐字相等（T2）。
        "M3 落盘头丢掉停止序列",
        [(AGENT, HEADER_CONFIG,
          r"""            Config = config with { Stop = null },""")],
        [T2],
    ),
    (
        # ④ 请求丢掉 stop ⇒ T2 的逐字格与「<END> 真在请求里」正对照红。
        "M4 请求丢掉停止序列",
        [(AGENT, STOP,
          r"""            Stop = null,""")],
        [T2],
    ),
    (
        # ⑤ 请求丢掉温度 ⇒ T2 的逐字格与 0.5 正对照红。
        "M5 请求丢掉采样温度",
        [(AGENT, TEMPERATURE,
          r"""            Temperature = null,""")],
        [T2],
    ),
    (
        # ⑥ 请求盖错会话身份 ⇒ T3 的逐字身份格红。
        "M6 请求盖错会话身份",
        [(AGENT, SESSION_ID,
          r"""            SessionId = "rebuild",""")],
        [T3],
    ),
    (
        # ⑦ 步边界重复落盘 ⇒ helper 里「恰好三个 step/start」先红，
        #    三条判据同因一起红（宽变异）。
        "M7 步边界重复落盘",
        [(AGENT, STEP_START,
          r"""                Session.Append(new StepStartEvent(turn, step));
                Session.Append(new StepStartEvent(turn, step));""")],
        [T1, T2, T3],
    ),
    (
        # ⑧ 离线 Fold 不认 initial/change 头 ⇒ T2 的 Assert.IsType<EpochHeader> 红。
        "M8 离线折叠跳过请求头",
        [(HEADER, FOLD_IF,
          r"""            if (sessionEvent is RequestHeaderEvent header
                && header.Reason == RequestHeaderReason.Series)
            {
                state = CanonicalHeader(header.Header);
            }""")],
        [T2],
    ),
]

# ── 第一轮实测的 collateral（逐条点名，不预判） ────────────────────────────
# 首轮留空；按实测日志用 `ast.literal_eval` 自动生成。
COLLATERAL = {
    'M1': [
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
    ],
    'M2': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'APendingDecisionPublishesTheClaimedMessageVerbatim',
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'AnInjectDuringTheRequestWaterfallJoinsTheNextRequest',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees',
        'DisposingThePluginFiberRemovesAllFourListeners',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'RoundTripsToolCallsThroughTheScheduler',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity',
    ],
    'M3': [
        'EachTurnGetsItsOwnLocalHeaderWhileTheLogHeaderIsDetached',
    ],
    'M4': [
        'EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary',
        'EachTurnGetsItsOwnLocalHeaderWhileTheLogHeaderIsDetached',
        'EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix',
    ],
    'M5': [
        'ADelegatingListenerCannotMutateTheSeedSoTheFoldStaysLogTrue',
        'EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary',
        'EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix',
    ],
    'M6': [
        'LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest',
        'TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity',
    ],
    'M7': [
        'ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle',
        'AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary',
        'ASteerFromATurnStoppingListenerContinuesTheSameTurn',
        'AStepEndValidationFailureEndsTheTurnWithThatError',
        'AStepStartObserverFailureCannotChangeASuccessfulTurn',
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
        'AgentCreatedFiresStartupForCreateAndResumeForResume',
        'KeepsMaxTokensStickyAcrossALaterCompletedStep',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader',
        'ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering',
        'RoundTripsToolCallsThroughTheScheduler',
        'StepStartIsVisibleInTheSnapshotWhenItsObserverFires',
    ],
    'M8': [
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
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))

base.MUTATIONS = MUTATIONS
base.COLLATERAL = COLLATERAL


if __name__ == "__main__":
    if base.CHECK_ONLY:
        sys.exit(base.check_fragments())
    sys.exit(base.main())
