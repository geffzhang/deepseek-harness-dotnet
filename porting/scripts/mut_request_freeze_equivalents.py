r"""§287 的变异测试（上游 `packages/core/agent-loop/tests/request-freeze.spec.ts`
的 `describe('loop-owned request freezing')` `:46`／`:162`／`:206`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§286 沿用，
本片是第十一次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨两份 pristine**：`src/Dsh.AgentLoop` 与 `src/Dsh.Session`，只跑
`Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源限定在该工程。

判据名字（追加在既有 `RequestReconstructionTests.cs` 里，复用 private 假接缝）：
  · T1 SNAPSHOT = ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows  (`:46`)
  · T2 HEADER   = EachTurnGetsItsOwnLocalHeaderWhileTheLogHeaderIsDetached    (`:162`)
  · T3 SIGNAL   = ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch (`:206`)

⚠️ 三条都走 `Session.DeriveMessages()` → `BuildRequest` → `llm/stream` 派发这条链，
`SessionEventSnapshot.CopyHeader` 还同时被 append 与 seed replay 调用 ⇒ 同一处生产改动
既打新判据、也打同因既有落点。第一轮 `COLLATERAL` 留空，按实测逐条点名补，
不预判、不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ **四层自愈沿用 §261–§286**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次
自愈重跑并另存首次真实输出；`FLAKY` 已知偶发族 ＋ `c294_names(out)` 按症状族识别。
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
base.STEM = "mut-request-freeze-equivalents"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 419
base.UNSTABLE = {}
base.FLAKY = set(base.FLAKY)  # 骨架既有偶发族，跨工程沿用

AGENT = "ReactLoopAgent.cs"
SESSION = "Session.cs"
SNAPSHOT = "SessionEventSnapshot.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
    SNAPSHOT: base.SOURCES["Dsh.Session"] / SNAPSHOT,
}

T1 = "ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows"
T2 = "EachTurnGetsItsOwnLocalHeaderWhileTheLogHeaderIsDetached"
T3 = "ADispatchedRequestKeepsItsSignalLiveAndObservesCancellationAfterDispatch"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# Session.DeriveMessages：每趟交回固定长度数组（活引用恒真的反面）。
DERIVED_RETURN = r"""        return [.. _derived];"""

# BuildRequest：派生历史、stop、tools、signal 四格（Signal 带唯一上下文）。
MESSAGES = r"""            Messages = boundaryMessages,"""
STOP = r"""            Stop = config.Stop,"""
TOOLS = r"""            Tools = header.Tools,"""
SIGNAL = r"""            SessionId = Session.Id.Value,
            Signal = signal,"""

# TurnAsync：中止收口的理由。
ABORTED_END = r"""            turnEnds = new AbortedTurnEnd(phase.AbortCause ?? new LegacyAgentCancel());"""

# SessionEventSnapshot.CopyHeader：请求头的 Stop 与调用方脱钩。
HEADER_STOP = r"""            Stop = header.Config.Stop is null ? null : [.. header.Config.Stop],"""

MUTATIONS = [
    (
        # ① 派生历史直接交回内部可变 List ⇒ 两趟请求变成同一个实例、
        #    旧请求随会话增长而变、就地 Add 不再抛 ⇒ T1 三格一起红。
        "M1 派生历史交回活列表",
        [(SESSION, DERIVED_RETURN,
          r"""        return _derived;""")],
        [T1],
    ),
    (
        # ② 请求的消息容器换成可变 List ⇒ 只有 T1 的「就地追加抛
        #    NotSupportedException」这一格有落差；身份／逐字不变都照旧。
        "M2 请求消息改成可变列表",
        [(AGENT, MESSAGES,
          r"""            Messages = boundaryMessages.ToList(),""")],
        [T1],
    ),
    (
        # ③ 派生历史倒序 ⇒ T1 的「请求首条就是表面派生首条」与
        #    「两趟前缀同一实例」两格红；逐字不变那格仍是自洽的。
        "M3 派生历史倒序",
        [(AGENT, MESSAGES,
          r"""            Messages = [.. boundaryMessages.Reverse()],""")],
        [T1],
    ),
    (
        # ④ 请求头的 Stop 不再脱钩 ⇒ 日志头与调用方那份是同一个 List，
        #    T2 的 NotSame 与「改调用方列表日志不许变」一起红。
        "M4 请求头 stop 不脱钩",
        [(SNAPSHOT, HEADER_STOP,
          r"""            Stop = header.Config.Stop,""")],
        [T2],
    ),
    (
        # ⑤ 请求丢掉 stop ⇒ T2 的「两趟请求都带 ['stop']」红。
        "M5 请求丢掉 stop",
        [(AGENT, STOP,
          r"""            Stop = null,""")],
        [T2],
    ),
    (
        # ⑥ ⚠️ 第一版换成 `CancellationToken.None` 两次有界跑都 TIMEOUT：
        #    全仓那些「挂在 options.Signal 上等取消」的适配器永远不醒，
        #    按 §253 换落点、不补夹具。改成预置已取消的令牌 ⇒ 适配器立刻抛、
        #    不会挂住，T3 的「派发那一刻未取消」这一格红。
        "M6 请求信号预置成已取消",
        [(AGENT, SIGNAL,
          r"""            SessionId = Session.Id.Value,
            Signal = new CancellationToken(true),""")],
        [T3],
    ),
    (
        # ⑦ 中止收口改成 completed ⇒ T3 的 AbortedTurnEnd 红。
        "M7 中止理由改成 completed",
        [(AGENT, ABORTED_END,
          r"""            turnEnds = new CompletedTurnEnd();""")],
        [T3],
    ),
    (
        # ⑧ 请求丢掉工具表 ⇒ T2 的「日志头工具名与请求逐位相等」红。
        "M8 请求丢掉工具表",
        [(AGENT, TOOLS,
          r"""            Tools = null,""")],
        [T2],
    ),
]

# ── 第一轮实测的 collateral（逐条点名，不预判） ────────────────────────────
# 首轮留空；按实测日志用 `ast.literal_eval` 自动生成，见 s287-collateral.py。
COLLATERAL = {
    # M1：实测同因既有落点（5 条）。
    'M1': [
        'ALaterTurnAppendExtendsThePreviousTurn',
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
        'AnInjectDuringTheRequestWaterfallJoinsTheNextRequest',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
    ],
    # M2：实测同因既有落点（1 条）。
    'M2': [
        'AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep',
    ],
    # M3：实测同因既有落点（4 条）。
    'M3': [
        'AFreshInstanceOverASeedLogStaysByteAlignedWithItsPredecessor',
        'ALaterTurnAppendExtendsThePreviousTurn',
        'KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
    ],
    # M4：实测同因既有落点（0 条）。
    'M4': [
    ],
    # M5：实测同因既有落点（0 条）。
    'M5': [
    ],
    # M6：实测同因既有落点（13 条）。
    'M6': [
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'AThrowingStatusListenerCannotBreakDisposalOrLeakTheRegistryEntry',
        'CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch',
        'DisposingTheLoopFiberMidTurnStopsTheLoop',
        'DropsAHalfStreamedToolCallAndKeepsTheCompletedTextBeforeIt',
        'FinalizesNothingWhenCancelledBeforeAnyVisibleContent',
        'FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled',
        'KeepInboxParksQueuedWorkAfterAnActiveTurnAborts',
        'MaintenanceRefusesToStartWhileADriverTurnIsActive',
        'TheFirstTypedCauseWinsForAnActiveTurn',
        'TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity',
    ],
    # M7：实测同因既有落点（12 条）。
    'M7': [
        'ACancelDuringThePreStepWaterfallBeatsTheRejection',
        'ACancelMidStepDropsEveryQueuedTailItem',
        'ACancelledTurnRecordsTheAbortedReasonAndCloses',
        'ADisposalDuringStreamingProducesTheDisposedTurnReason',
        'APreStepThrowDuringDisposalClosesABalancedNoStepTurn',
        'ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep',
        'DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery',
        'FinalizesNothingWhenCancelledBeforeAnyVisibleContent',
        'LetsCancellationWinOverARetryAction',
        'ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort',
        'RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch',
        'TheFirstTypedCauseWinsForAnActiveTurn',
    ],
    # M8：实测同因既有落点（3 条）。
    'M8': [
        'HonorsAConfiguredToolOrderInTheHeaderAndTheDispatchedRequest',
        'LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne',
        'LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest',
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
