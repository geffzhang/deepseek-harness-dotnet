r"""§296 的变异测试（上游 `packages/core/agent-loop/tests/contract-regressions.spec.ts`
的 `describe('assistant replay provider and model fields')` `:60`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§295 沿用，
本片是第二十次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨四份 pristine**：`src/Dsh.AgentLoop`／`src/Dsh.Session`／
`src/Dsh.Ai`／`src/Dsh.Llm`，按 `SOURCES` dict 各存各的子目录；
改 `ReactLoopAgent.cs`／`Session.cs`／`SessionEventSnapshot.cs`／
`Messages.cs`／`BlockAssembler.cs`／`LlmRuntime.cs`。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源限定在该工程。

判据名字（新建 `AssistantReplaySourceTests.cs`，自带 §293／§295 同形状 private
假接缝：`StartAsync`／`RunAsync`／`WakeAgainAsync`／`SourceShape`／`ScriptedAdapter`）：
  · T1 LOGGED  = AnAssistantReplaySourceRecordsProviderModelAndEnvelopeVerbatim
  · T2 SHARED  = TheDerivedHistoryAndTheRequestKeepTheSameReplaySource
  · T3 DETACHED= AReplayEnvelopeIsDetachedBeforeItIsLogged

⚠️ 三条都走 `FinishChunk(StopFinish, replay)` → `BlockAssembler.ReplayState` →
`Messages.CreateAssistantMessage(..., live.ReplayState)` → `Session.Append` 的
`SessionEventSnapshot.DetachAssistantMessage`／`DetachEnvelope` →
`DeriveMessages()` → `LlmRuntime.StreamWithRegistration` 的 replay 归属检查
这条链；同一处生产改动既打新判据、也打同因既有落点
（`MaxTokensAnchorTests` 的 Blocks 剪枝、`Dsh.Ai.*` 的编解码）。
第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、
不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ **四层自愈沿用 §261–§295**；**构建失败只看退出码**并另存原始输出；
不打 `if (false)`（CS0162 不可达代码，警告即错误）；片段不引入新 `using`；
**本片八条全是数据内容类落点，不碰调度／inbox／唤醒，避免 §295 那种全仓 TIMEOUT**。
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
base.STEM = "mut-assistant-replay-source"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
    "Dsh.Ai": REPO / "src" / "Dsh.Ai",
    "Dsh.Llm": REPO / "src" / "Dsh.Llm",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 443
base.UNSTABLE = {}
base.FLAKY = set(base.FLAKY)  # 骨架既有偶发族，跨工程沿用

AGENT = "ReactLoopAgent.cs"
SESSION = "Session.cs"
SNAPSHOT = "SessionEventSnapshot.cs"
MESSAGES = "Messages.cs"
ASSEMBLER = "BlockAssembler.cs"
RUNTIME = "LlmRuntime.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
    SNAPSHOT: base.SOURCES["Dsh.Session"] / SNAPSHOT,
    MESSAGES: base.SOURCES["Dsh.Ai"] / MESSAGES,
    ASSEMBLER: base.SOURCES["Dsh.Ai"] / ASSEMBLER,
    RUNTIME: base.SOURCES["Dsh.Llm"] / RUNTIME,
}

T1 = "AnAssistantReplaySourceRecordsProviderModelAndEnvelopeVerbatim"
T2 = "TheDerivedHistoryAndTheRequestKeepTheSameReplaySource"
T3 = "AReplayEnvelopeIsDetachedBeforeItIsLogged"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# Messages.DetachSource：把 Blocks 换成新容器（脱钩）。
DETACH_BLOCKS = r"""                Blocks = envelope.Blocks is null ? null : [.. envelope.Blocks],"""

# Messages.DetachSource 的整个 with 表达式。
DETACH_SOURCE = r"""            ReplayState = envelope with
            {
                Blocks = envelope.Blocks is null ? null : [.. envelope.Blocks],
            },"""

# BlockAssembler 接住 finish 上的重放状态。
ASSEMBLE_REPLAY = r"""                _replayState = finish.ReplayState;"""

# ReactLoopAgent 两条结算路径各写一次 live.ReplayState。
LIVE_REPLAY_CLOSE = r"""                    live.ReplayState);"""
LIVE_REPLAY_COMMA = r"""                    live.ReplayState),"""

# ReactLoopAgent 两条结算路径各写一次 model。
OPTIONS_MODEL = r"""                    options.Model,"""
REQUEST_MODEL = r"""                    request.Options.Model,"""

# SessionEventSnapshot.DetachEnvelope 的整个方法体（第二道脱钩门）。
DETACH_ENVELOPE_BODY = r"""    private static ReplayEnvelope DetachEnvelope(ReplayEnvelope envelope, string subject, string field) =>
        new(
            JsonSerializable.Capture(envelope.Response, subject, $"{field}.response"),
            envelope.Blocks is null
                ? null
                : [.. envelope.Blocks.Select((block, index) =>
                    JsonSerializable.Capture(block, subject, $"{field}.blocks[{index}]"))]);"""

# Session.DeriveMessages 交回定长数组。
DERIVED = r"""        return [.. _derived];"""

# LlmRuntime.OwnsReplayState 的归属判定。
OWNS_REPLAY = r"""        _adapters.TryGetValue(provider, out var owner) && ReferenceEquals(owner.Adapter, adapter);"""

MUTATIONS = [
    (
        # ① 第一轮只改 Messages.DetachSource 这一道门 ⇒ GREEN：
        #    SessionEventSnapshot.DetachEnvelope 还会再深拷一次（§290「删了绿先数
        #    别处有几道门」）。改成两个 patch 一次把两道门都关掉 ⇒ T3 红。
        "M1 两道脱钩门一起关掉",
        [(MESSAGES, DETACH_BLOCKS,
          r"""                Blocks = envelope.Blocks,"""),
         (SNAPSHOT, DETACH_ENVELOPE_BODY,
          r"""    private static ReplayEnvelope DetachEnvelope(ReplayEnvelope envelope, string subject, string field) =>
        envelope;""")],
        [T3],
    ),
    (
        # ② 装配层不接 replayState ⇒ 三处来源都缺信封，三条一起红。
        "M2 装配层丢掉 replayState",
        [(ASSEMBLER, ASSEMBLE_REPLAY,
          r"""                _replayState = null;""")],
        [T1, T2, T3],
    ),
    (
        # ③ 两条结算路径都不把 replayState 写进助手消息（两个 patch，避免只改单边绿）。
        "M3 落盘助手消息不带 replayState",
        [(AGENT, LIVE_REPLAY_CLOSE, r"""                    null);"""),
         (AGENT, LIVE_REPLAY_COMMA, r"""                    null),""")],
        [T1, T2, T3],
    ),
    (
        # ④ 第一版「快照不补深拷贝」单独也 GREEN（被 DetachSource 兜住）⇒
        #    按 §198 换落点：派生历史只留第一条，T2 的末条 assistant 逐字断言红
        #    （与 M5 同规则不同改法，§288 先例）。
        "M4 派生历史只留第一条",
        [(SESSION, DERIVED,
          r"""        return [.. _derived.Take(1)];""")],
        [T2],
    ),
    (
        # ⑤ 派生历史截掉末条 ⇒ T2 的末条 assistant 断言红
        #   （§292／§295 同款安全落点，不碰调度）。
        "M5 派生历史截掉末条",
        [(SESSION, DERIVED,
          r"""        return [.. _derived.SkipLast(1)];""")],
        [T2],
    ),
    (
        # ⑥ 归属判定恒 false ⇒ 第二趟请求把历史助手消息的 replayState 剥掉，T2 红。
        "M6 请求里剥掉 replayState",
        [(RUNTIME, OWNS_REPLAY,
          r"""        false;""")],
        [T2],
    ),
    (
        # ⑦ DetachSource 直接把信封置空 ⇒ 落盘／派生／请求三处都缺，三条一起红。
        "M7 来源脱钩置空 replayState",
        [(MESSAGES, DETACH_SOURCE,
          r"""            ReplayState = null,""")],
        [T1, T2, T3],
    ),
    (
        # ⑧ 两条结算路径都写错 model ⇒ 三处的 Model 逐字断言红。
        "M8 助手来源 model 写错",
        [(AGENT, OPTIONS_MODEL, r"""                    "wrong-model","""),
         (AGENT, REQUEST_MODEL, r"""                    "wrong-model",""")],
        [T1, T2, T3],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# 首轮 `RED=6 GREEN=2 OTHER=0`：M1／M4 各自只关掉脱钩两道门中的一道，
# 被另一道兜住（§290「删了绿先数别处有几道门」）⇒ M1 改成两个 patch
# 一次关全、M4 换落到派生历史另一改法，用一次进程内串行
# `python script.py M1 M4` 探测真实红单（都 `missed=[]` RED）。
# 从 `mut296a.log` 的 M2/M3/M5/M6/M7/M8 ＋ `mut296-probe.log` 的新 M1/M4
# 用 `ast.literal_eval` 自动生成共 **92** 条（M2 2／M3 1／M4 46／M5 37／
# M6 2／M7 1／M8 3；M1 是 `extra=[]` 的纯窄变异）；骨架 `FLAKY` 明载的
# `AFinishErrorWithoutACodeEndsTheTurnAsUnknown` 按 §288 不收进 `COLLATERAL`。
# M6 的 `extra` 含本片 T3 ⇒ 宽变异如实补进 `expected`。
# ⚠️ 六条零 `missed` 的 `expected` 一条都不收窄、不删变异、不补夹具；
# M4／M5 是打穿全仓的宽变异，标 `RED-BUT-COLLATERAL`。
COLLATERAL = {
    'M2': [
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
        'KeepsTheVisiblePrefixUsageAndTerminalReplayStateOfAnInterruptedAttempt',
    ],
    'M3': [
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
    ],
    'M4': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
        'AFreshInstanceOverASeedLogStaysByteAlignedWithItsPredecessor',
        'ALaterTurnAppendExtendsThePreviousTurn',
        'AMidTurnForkSeedContinuesAsAResumeWithTheBranchedReply',
        'AOneShotAppendFailureDoesNotBlockTheNextFollowup',
        'APendingDecisionPublishesTheClaimedMessageVerbatim',
        'AReplayEnvelopeIsDetachedBeforeItIsLogged',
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
        'ConfigDrivenResumeSessionIdContinuesAPersistedSession',
        'ContextOnlyInjectionStagedDuringPreStepReachesTheResumedRequest',
        'DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees',
        'DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving',
        'DisposingThePluginFiberRemovesAllFourListeners',
        'DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep',
        'EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults',
        'EachOfTheThreeDispatchesIsBoundToItsOwnStepBoundary',
        'EmptiesEveryActiveTailNotJustTheLatest',
        'EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest',
        'EveryRequestMessagesRebuildByteEqualFromItsOwnLogPrefix',
        'FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled',
        'KeepsASessionListenerSendInTheFollowingTurn',
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
        'KeepsTheBoundaryNestingForASimpleTurn',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'PreservesLaterQueuedWorkWhenAStepIsRejected',
        'RejectedBatchKeepsStagedInputForTheResumedRequest',
        'ReportsTheCoordinatesOfInitialAndToolContinuationPreSteps',
        'ReservesAnEmptyHeadBeforeUserHistoryAndReplacesItWhenAPromptAppears',
        'RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload',
        'RoundTripsToolCallsThroughTheScheduler',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
        'TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity',
        'WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload',
    ],
    'M5': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
        'AMidTurnForkSeedContinuesAsAResumeWithTheBranchedReply',
        'AOneShotAppendFailureDoesNotBlockTheNextFollowup',
        'APendingDecisionPublishesTheClaimedMessageVerbatim',
        'AReplayEnvelopeIsDetachedBeforeItIsLogged',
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
    'M6': [
        'AReplayEnvelopeIsDetachedBeforeItIsLogged',
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
    ],
    'M7': [
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
    ],
    'M8': [
        'AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage',
        'AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage',
        'DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep',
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
