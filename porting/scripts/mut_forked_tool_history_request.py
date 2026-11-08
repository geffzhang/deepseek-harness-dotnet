r"""§293 的变异测试（上游 `packages/core/agent-loop/tests/contract-regressions.spec.ts`
的 `describe('forked tool history reaches the next model request')` `:674` 的
`it.each` 五档）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§292 沿用，
本片是第十七次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨两份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）与
`src/Dsh.Session`（27 个 `.cs`），共 57 个文件；只跑 `Dsh.AgentLoop.Tests.exe`
⇒ `extra` 来源限定在该工程。

判据名字（新建 `ForkedToolHistoryRequestTests.cs`，自带 §260／§292 同形状 private
假接缝：`StartAsync`／`TwoCallsScript`／`TextScript`／`RegisterTools`／`RunParentAsync`／
`ForkAsync`／`Closers`／`Shape`／`AssertPairedTools`／`ScriptedAdapter`）：
  · T1 VERBATIM = EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest
  · T2 CLOSERS  = EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults
  · T3 ISOLATED = AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim

⚠️ 三条都走 `SessionForkSeed.Build` → `SessionStore.Create(seed)` →
`ReactLoopAgent.BuildRequest` 这条入口；离线形状（`SessionForkSeedTests.Build_*`／
`SessionRepairTests.OpenTurnClosers_*`）已判过，但「child 请求里的工具结果历史」
此前零命中 ⇒ 同一处生产改动既打新判据、也打同因既有落点。第一轮 `COLLATERAL` 留空，
按实测逐条点名补，不预判、不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ **四层自愈沿用 §261–§292**；**构建失败只看退出码**并另存原始输出；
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
base.STEM = "mut-forked-tool-history-request"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 434
# ⚠️ 按 §252 三重证伪（BASELINE／RESTORE 各 `434 / 0 / 0`、两整轮不一致、
# 一次进程内单变异复跑 `M5` 仍不红）＋骨架 `FLAKY` 明载该名字是已知偶发族
# ⇒ 从 `COLLATERAL["M5"]` 删掉、按标号写 `UNSTABLE` 备查（§288 先例）。
# 真红（本片三条与 §292 的 `AMidTurnForkSeed...`）一条都没抹。
base.UNSTABLE = {"M5": {"AFinishErrorWithoutACodeEndsTheTurnAsUnknown"}}
base.FLAKY = set(base.FLAKY)  # 骨架既有偶发族，跨工程沿用

AGENT = "ReactLoopAgent.cs"
REPAIR = "SessionRepair.cs"
FORK = "SessionForkSeed.cs"
SESSION = "Session.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    REPAIR: base.SOURCES["Dsh.Session"] / REPAIR,
    FORK: base.SOURCES["Dsh.Session"] / FORK,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
}

T1 = "EveryForkCutCarriesInheritedAndSynthesizedResultsVerbatimIntoTheChildRequest"
T2 = "EachForkCutClosesTheOpenTurnWithExactlyTheMissingResults"
T3 = "AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# OpenTurnClosers 把待定调用折成合成结果，作为 closers 的开头。
CLOSERS_SEED = r"""        var closers = new List<SessionEvent>(recovery.Results());"""

# fork 合成 closer 的 reason。
FORKED_REASON = r"""        OpenTurnCloseCause.Forked => new ForkedTurnEnd(),"""

# fork 专有的两条文案（与 interrupted 分开）。
FORKED_TEXTS = r"""        OpenTurnCloseCause.Forked => (ForkedStartedText, ForkedNotStartedText),"""

# 开着的 step 要补一条 step/end。
OPEN_STEP = r"""        if (openStep is { } step)"""

# fork seed 把合成 closers 追加在 marker 之后。
ADD_CLOSERS = r"""        prefix.AddRange(SessionRepair.OpenTurnClosers(prefix, OpenTurnCloseCause.Forked));"""

# BuildRequest 在步边界读派生历史。
BOUNDARY_MESSAGES = r"""        var boundaryMessages = Session.DeriveMessages();"""

# DeriveMessages 交回定长数组。
DERIVED = r"""        return [.. _derived];"""

# ToolCallRecovery 按转录顺序逐条补结果。
PENDING_FOREACH = r"""            foreach (var pair in _pendingCalls)"""

MUTATIONS = [
    (
        # ① 一条合成结果都不补 ⇒ seed 里只剩 step/end + turn/end，
        #    T1 的正对照（恰好两条结果）、T2 的 missing、T3 的合成断言一起红。
        "M1 合成结果一条不补",
        [(REPAIR, CLOSERS_SEED,
          r"""        var closers = new List<SessionEvent>();""")],
        [T1, T2, T3],
    ),
    (
        # ② 终局换成 interrupted ⇒ T2 的 Assert.IsType<ForkedTurnEnd> 红（窄变异）。
        "M2 fork 终局换成 interrupted",
        [(REPAIR, FORKED_REASON,
          r"""        OpenTurnCloseCause.Forked => new InterruptedTurnEnd(),""")],
        [T2],
    ),
    (
        # ③ 文案换成 interrupted 那两条 ⇒ T2 的 "The parent session may have" 红（窄变异）。
        "M3 fork 文案换成 interrupted 文案",
        [(REPAIR, FORKED_TEXTS,
          r"""        OpenTurnCloseCause.Forked => (InterruptedStartedText, InterruptedNotStartedText),""")],
        [T2],
    ),
    (
        # ④ 不补 step/end ⇒ 五档里前四档期望 1 条，一起红（窄变异）。
        "M4 不补打开的 step 边界",
        [(REPAIR, OPEN_STEP,
          r"""        if (openStep is { } step && step < 0)""")],
        [T2],
    ),
    (
        # ⑤ fork seed 不追加合成 closers ⇒ marker 之后为空，三条全红。
        "M5 fork seed 不补合成边界",
        [(FORK, ADD_CLOSERS,
          r"""        prefix.AddRange([]);""")],
        [T1, T2, T3],
    ),
    (
        # ⑥ 只改请求的投影（seed 与日志不动）⇒ 请求里没有 tool 结果，
        #    T1 逐字比、T2 恰好两条、T3 严格配对一起红。
        "M6 请求里剔掉工具结果",
        [(AGENT, BOUNDARY_MESSAGES,
          r"""        var boundaryMessages = Session.DeriveMessages().Where(entry => entry.Role != MessageRoles.Tool).ToArray();""")],
        [T1, T2, T3],
    ),
    (
        # ⑦ 派生历史截掉末条 ⇒ T3 的末条 assistant 回复逐字断言红（宽变异）。
        "M7 派生历史截掉末条",
        [(SESSION, DERIVED,
          r"""        return [.. _derived.SkipLast(1)];""")],
        [T3],
    ),
    (
        # ⑧ 只补第一条待定结果 ⇒ missing=2 的两档与 T1 的正对照一起红（窄-ish）。
        "M8 只补第一条缺失结果",
        [(REPAIR, PENDING_FOREACH,
          r"""            foreach (var pair in _pendingCalls.Take(1))""")],
        [T1, T2],
    ),
]

# ── 第一轮实测的 collateral（逐条点名，不预判） ────────────────────────────
# 首轮留空；第一轮 `RED=8 GREEN=0 OTHER=0`、8 条 `missed=[]`、7 组 `extra`
# 全是同因既有落点（M1 1／M2 1／M4 1／M5 2／M6 3／M7 34／M8 1，共 43 条），
# 由 `$TEMP/mut293a.log` 的逐变异行与 VERDICT TABLE 两处 `extra` 用
# `ast.literal_eval` 自动生成并逐位对撞（两处都是 43 条）。
# ⚠️ 第二轮实测 `COLLATERAL["M5"]` 里的 `AFinishErrorWithoutACodeEndsTheTurnAsUnknown`
# 是骨架 `FLAKY` 已知偶发族 ⇒ 按 §252 三重证伪后删除、写 `UNSTABLE["M5"]`，
# 收口 **42** 条（M5 只剩同因真红 `AMidTurnForkSeedClosesTheOpenTurnThenStartsAtTurnThree`）。
# ⚠️ 零 `missed` ⇒ `expected` 一条都不收窄、不删变异、不补夹具；
# M1／M5／M6／M7 是跨既有判据的宽变异，标 `RED-BUT-COLLATERAL`，
# 不冒充窄判别性证据；M3（文案换 interrupted）是 `extra=[]` 的纯窄变异，
# M2／M4 各带 1 条同因既有落点，M8 的 `extra` 是本片 T3（宽变异如实补）。
COLLATERAL = {
    'M1': [
        'ResumeClosesAnInterruptedToolCallDurably',
    ],
    'M2': [
        'AMidTurnForkSeedClosesTheOpenTurnThenStartsAtTurnThree',
    ],
    'M4': [
        'ResumeClosesAnInterruptedToolCallDurably',
    ],
    'M5': [
        'AMidTurnForkSeedClosesTheOpenTurnThenStartsAtTurnThree',
    ],
    'M6': [
        'AllFourSeamsFireForARealAllowedTurnWithAToolCall',
        'DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees',
        'RoundTripsToolCallsThroughTheScheduler',
    ],
    'M7': [
        'ABlockedPromptPreservesAdjacentQueuedPrompts',
        'ADefaultNextEnterKeepsTheClaimedMessageUnchanged',
        'ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows',
        'AMidTurnForkSeedContinuesAsAResumeWithTheBranchedReply',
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
    'M8': [
        'AForkDoesNotRerunToolsOrMutateTheParentAndTheChildReplyIsVerbatim',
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
