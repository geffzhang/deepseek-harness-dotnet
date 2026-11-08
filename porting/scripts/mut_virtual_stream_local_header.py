r"""§303 的变异测试（上游 `packages/core/agent-loop/tests/request-freeze.spec.ts`
的 `it.each([true, false])('freezes each local header with an adapter present: %s')`
`:162`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§302 沿用，
本片是第二十七次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨三份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）、
`src/Dsh.Session`（27 个 `.cs`）与 `src/Dsh.Llm`（5 个 `.cs`），共 62 个文件；
改 `ReactLoopAgent.cs`／`SessionEventSnapshot.cs`／`LlmRuntime.cs`。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源限定在该工程。

判据名字（新建 `VirtualStreamLocalHeaderTests.cs`，自带
`StartAsync`／`Assemble`／`RewriteAsync`／`Dispatch`／`WakeAsync`／`TwoTextAdapter`）：
  · T1 SERVES   = AVirtualStreamServesTwoBalancedTurnsWithoutAnAdapter
  · T2 REFCHAIN = EachVirtualTurnKeepsItsOwnToolSchemaAndStopByReference
  · T3 DETACH   = BothAdapterModesLogOneDetachedInitialHeaderByteAligned

⚠️ 三条分别盯住「没有适配器也跑完两趟（成功路径正对照）」「逐趟 tools／stop
各是自己那一份且请求就拿它」「两档都只落一条 Initial 头、头与派发请求脱钩」。
第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、
不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ 按 §298 教训 `UNSTABLE` 在 `COLLATERAL` 之后**按标号做差集**。
⚠️ 按 §295 教训不碰 inbox／唤醒开关；八条全是数据内容类／引用类落点，
避免全仓 TIMEOUT。`--check` 先验 8 个锚点各唯一。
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
base.STEM = "mut-virtual-stream-local-header"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
    "Dsh.Llm": REPO / "src" / "Dsh.Llm",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 464
base.FLAKY = set(base.FLAKY)  # 骨架既有偶发族，跨工程沿用

AGENT = "ReactLoopAgent.cs"
SNAPSHOT = "SessionEventSnapshot.cs"
LLM = "LlmRuntime.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    SNAPSHOT: base.SOURCES["Dsh.Session"] / SNAPSHOT,
    LLM: base.SOURCES["Dsh.Llm"] / LLM,
}

T1 = "AVirtualStreamServesTwoBalancedTurnsWithoutAnAdapter"
T2 = "EachVirtualTurnKeepsItsOwnToolSchemaAndStopByReference"
T3 = "BothAdapterModesLogOneDetachedInitialHeaderByteAligned"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# 日志头脱钩的唯一落点：Stop 与 Tools 都在这里换成新容器。
COPY_HEADER = r"""    private static EpochHeader CopyHeader(EpochHeader header, string subject) => header with
    {
        Config = header.Config with
        {
            Stop = header.Config.Stop is null ? null : [.. header.Config.Stop],
        },
        Tools = header.Tools is null
            ? null
            : [.. header.Tools.Select(tool => CopyToolSchema(tool, subject))],
    };"""

# 派发请求取 Stop／Tools 的那三行（M2／M3 同一段两个方向的互补改写）。
REQUEST_COPY = r"""            Stop = config.Stop,
            Messages = boundaryMessages,
            Tools = header.Tools,"""

# llm/stream 瀑布：false 档靠「监听器不调 next()、自己交流」才跑得通。
STREAM_WATERFALL = r"""        var result = _ctx.Waterfall(StreamEvent, [options], () => AdapterStream(options, prepared));"""

# 只记一条 Initial 头守卫（带后面的注释，避免命中别处）。
HEADER_GUARD = r"""        if (!_requestHeaderLogged)
        {
            // 第一个请求头之前的那次压缩，也必须标出一段新序列。"""

# 助手消息落盘时用的内容块。
LIVE_BLOCKS = r"""                var message = Messages.CreateAssistantMessage(
                    live.Blocks(),
                    request.Options.Provider,"""

# 用户消息逐条落盘（§302 同款锚点）。
APPEND_USER = r"""                    Session.Append(new UserMessageEvent(message)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });"""

# 装配出来的工具表交给 BuildRequest 的那一段。
CURRENT_TOOLS = r"""        var request = BuildRequest(
            prepared.Config,
            prepared.PreparedCall,
            current.Tools,"""

MUTATIONS = [
    (
        # ① 日志头不再脱钩 ⇒ 头与派发请求共享同一份 Stop／Tools，
        #    T3 的两条 NotSame 与「改请求那一份，头不许跟着变」一起红。
        #    本片最核心的一格：证明脱钩是 CopyHeader 造出来的，不是结构恒真。
        "M1 日志头不再脱钩（直接共享调用方那一份）",
        [(SNAPSHOT, COPY_HEADER,
          r"""    private static EpochHeader CopyHeader(EpochHeader header, string subject)
    {
        _ = subject;
        return header;
    }""")],
        [T3],
    ),
    (
        # ② 派发请求的 Stop 换成副本 ⇒ T2 的 Assert.Same(stops[i], request.Stop) 红；
        #    实测 T3 也红（集合表达式落到数组，IsType<List<string>> 不再成立）
        #    ⇒ 按实测把 expected 补成 [T2, T3]，不预判。
        #    「同一段两个方向」的互补改写之一；排除本片判据后 extra=[]，最窄证据。
        "M2 派发请求的 Stop 换成副本",
        [(AGENT, REQUEST_COPY,
          r"""            Stop = config.Stop is null ? null : [.. config.Stop],
            Messages = boundaryMessages,
            Tools = header.Tools,""")],
        [T2, T3],
    ),
    (
        # ③ 派发请求的 Tools 换成副本 ⇒ T2 的 Assert.Same(schemas[i], request.Tools) 红；
        #    实测 T3 也红（同上，IsType<List<ToolSchema>> 不再成立）
        #    ⇒ 按实测把 expected 补成 [T2, T3]；与 M2 互补，零 collateral。
        "M3 派发请求的 Tools 换成副本",
        [(AGENT, REQUEST_COPY,
          r"""            Stop = config.Stop,
            Messages = boundaryMessages,
            Tools = header.Tools is null ? null : [.. header.Tools],""")],
        [T2, T3],
    ),
    (
        # ④ llm/stream 瀑布整个跳过 ⇒ false 档拿不到虚拟流（撞 NO_ADAPTER），
        #    两档的 llm/stream 记录也都没了 ⇒ 三条一起红。
        #    ⚠️ 宽变异（全仓所有 llm/stream 监听器失效），标 RED-BUT-COLLATERAL，
        #    不冒充窄判别性证据；但它是「虚拟流真的被判」的唯一落点。
        "M4 llm/stream 瀑布整个跳过",
        [(LLM, STREAM_WATERFALL,
          r"""        var result = (object?)AdapterStream(options, prepared);""")],
        [T1, T2, T3],
    ),
    (
        # ⑤ 第二趟也走「第一个头」分支 ⇒ 落两条头、第二条理由是 Resume，
        #    T1／T3 的 Assert.Single(Headers) 与 Initial 一起红。
        "M5 第二趟也记一条头",
        [(AGENT, HEADER_GUARD,
          r"""        if (!_requestHeaderLogged || baseline is not null)
        {
            // 第一个请求头之前的那次压缩，也必须标出一段新序列。""")],
        [T1, T3],
    ),
    (
        # ⑥ 助手消息内容块写错 ⇒ T1 的 AssistantTexts ["virtual","virtual"] 红
        #    （§297 M5／§302 M6 同款）。
        "M6 助手消息内容块写错",
        [(AGENT, LIVE_BLOCKS,
          r"""                var message = Messages.CreateAssistantMessage(
                    [new TextBlock("wrong")],
                    request.Options.Provider,""")],
        [T1],
    ),
    (
        # ⑦ 用户消息文案写错 ⇒ T1 的 UserTexts ["first","second"] 红
        #    （§297 M7／§302 M4 同款）。
        "M7 用户消息文案写错",
        [(AGENT, APPEND_USER,
          r"""                    Session.Append(new UserMessageEvent(Messages.CreateUserMessage(
                        [new TextBlock("wrong")]))
                    {
                        SurfaceOp = SurfaceOp.Append,
                    });""")],
        [T1],
    ),
    (
        # ⑧ 装配出来的工具表交空给 BuildRequest ⇒ 请求与头都没有 nested，
        #    T2 的 Same／逐字与 T3 的逐字 oracle 一起红；与 M3 的「引用 vs 内容」互补。
        "M8 装配好的工具表不交给 BuildRequest",
        [(AGENT, CURRENT_TOOLS,
          r"""        var request = BuildRequest(
            prepared.Config,
            prepared.PreparedCall,
            current.Tools.Take(0).ToList(),""")],
        [T2, T3],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# ⚠️ 第一轮 `mut303a.log`：`RED=8 GREEN=0 OTHER=0`、**8 条 `missed=[]`**、
# 8 组同因 `extra` 共 **121** 条（逐变异行与 VERDICT TABLE 两处 `extra`
# 由 `ast.literal_eval` 解析后逐位对撞一致）。其中 M2／M3 的 `extra` **只有本片 T3**
# ⇒ 按 §302「`extra` 含本片判据时如实补进 expected」把两条的 expected 补成
# `[T2, T3]`（不收窄、不改宽去凑）；其余 **119** 条既有判据进 `COLLATERAL`
# （M1 1／M2 0／M3 0／M4 4／M5 7／M6 40／M7 59／M8 8）。
# ⚠️ M2／M3 排除本片判据后 `extra=[]`，是本片最窄的两条互补证据；
# M6／M7 是打穿全仓的宽变异，标 `RED-BUT-COLLATERAL`，不冒充窄判别性证据。
# ⚠️ 零 `missed` 时 `expected` 一条都不收窄；换落点／删偶发条目都按实测，
# 不靠补夹具制造红。
COLLATERAL = {
    'M1': [
        'EachTurnGetsItsOwnLocalHeaderWhileTheLogHeaderIsDetached',
    ],
    'M2': [
    ],
    'M3': [
    ],
    'M4': [
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'AnUnregisteredRouteIsToleratedByThePreparation',
        'DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart',
        'PreservesTheStreamFailureWhenItsDurableSettlementIsRejected',
    ],
    'M5': [
        'ADelegatingListenerCannotMutateTheSeedSoTheFoldStaysLogTrue',
        'ALaterTurnAppendExtendsThePreviousTurn',
        'EachTurnGetsItsOwnLocalHeaderWhileTheLogHeaderIsDetached',
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
        'SupportsPerTurnEffortChangesAndRestoresTheEffectiveValue',
    ],
    'M6': [
        'ACancelledToolBatchLeavesNoInjectedContextForTheFollowingTurn',
        'ADisposalCancellationParksTheResultContextInTheLastDurableSplice',
        'ADuplicateAdapterRegistrationIsRejectedWithoutReplacingTheOriginalRoute',
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
        'AMidTurnForkSeedContinuesAsAResumeWithTheBranchedReply',
        'AReentrantSendLeavesNoDurableMessageOrSecondSplice',
        'ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder',
        'AReplacedToolResultKeepsTheModelCallIdAndTheReplacementContent',
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'AnAssistantReplaySourceRecordsProviderModelAndEnvelopeVerbatim',
        'AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage',
        'AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage',
        'AppendsEachCallsContextsOnlyAfterAllToolResults',
        'AppendsMultipleContextsDeferredByOneCompositeTool',
        'ContainsAStepEndObserverFailureWithoutChangingContinuation',
        'DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees',
        'DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep',
        'DurableInboxSplicesCarryExactMessagesAndClaimedSteerKeepsItsSource',
        'EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults',
        'EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest',
        'ForwardsAToolHarnessErrorOntoTheToolResultEvent',
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PassesThroughNonJsonArgumentsWithoutCrashing',
        'RecordsAPresentationMetaPayloadOnTheToolResultEvent',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'RecordsEachAdmittedNextStepBatchBeforeTheFollowingClaim',
        'ReplaysASessionLogIntoAnIdenticalDerivedHistory',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'RoundTripsToolCallsThroughTheScheduler',
        'TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall',
        'TheDerivedHistoryAndTheRequestKeepTheSameReplaySource',
        'TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder',
        'ThePostExecutePayloadCarriesTheUnchangedExecutionIdentity',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TheSameWaterfallRetriesWhenItIsNotCancelled',
        'ThrowsWhenToolCallsArriveWithoutTheToolsService',
        'TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest',
        'UsesAnEmptyObjectWhenToolCallArgumentsAreEmpty',
    ],
    'M7': [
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
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'ASecondTurnPreStepAppendReachesOnlyThatTurnsRequest',
        'ASendOutsideThePublicationWindowStillOpensTheFollowingTurn',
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
        'TheDerivedHistoryAndTheNextRequestPairTheReplacedResultWithTheOriginalCall',
        'TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder',
        'TheRequestWaterfallSuppliesTheModelAndTheRoutedReplyReachesTheDerivedHistory',
        'TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    'M8': [
        'ARegistrationOrderInReverseStillLogsTheSameCanonicalOrder',
        'EachTurnGetsItsOwnLocalHeaderWhileTheLogHeaderIsDetached',
        'HonorsAConfiguredToolOrderInTheHeaderAndTheDispatchedRequest',
        'LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne',
        'LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest',
        'TheFirstRegistrationOrderStillLogsTheCanonicalToolOrder',
        'TheToolHistoryUpdateIdentitiesComeFromTheLoggedDeveloperMessages',
        'TwoIndependentRunsAgreeOnTheHeaderAndTheDispatchedRequest',
    ],
}

# ⚠️ §298 第二轮实测：`UNSTABLE` 与 `COLLATERAL` 同名会互相打架
# ⇒ 只在 `COLLATERAL` 之后按标号做差集，偶发族双保险仍保留。
_FLAKY_NAMES = set(base.FLAKY) | {
    "AThrowingStepEndObserverCannotInterruptErrorFinalization",
    "AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives",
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
