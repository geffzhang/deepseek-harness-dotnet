# -*- coding: utf-8 -*-
r"""§316 的变异测试（差异账 `C357`：适配器真抛中止 → 边界收敛 →
`FinishFailureOf` → `ErrorTurnEnd(ABORTED)` 的完整入口链）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§315 沿用，
本片是第四十次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片两份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）与
`src/Dsh.Llm`（5 个 `.cs`，合计 **35**）。8 条变异落在 `LlmRuntime.cs`（边界四格）与
`ReactLoopAgent.cs`（`FinishFailureOf` 两臂／失败结算／错误移交）。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源被限定在该工程内。

判据名字（新建 `AbortedFinishEntryChainTests.cs`）：
  · T1 ENTRY = AnAdapterReportedAbortWithoutACancelledSignalEndsTheTurnAsACodedError
  · T2 ARMS  = BothFinishArmsReachTheSameErrorTurnEndButKeepTheirBoundaryShapes
  · T3 CANCEL= CancellingInTheWaterfallRoutesTheSameAbortedFinishIntoAnAbortedTurnEnd

⚠️ **探针先于判据（§305）的五档实测**（临时 `_Probe316.cs`，跑完即删、未进 diff）：
A 适配器抛 `LlmError(ABORTED)` 且信号未取消 ⇒ `ErrorTurnEnd(ABORTED)`；
B 抛普通传输错 ⇒ `ErrorTurnEnd(UNKNOWN)`；
C A 档在 `agent/request-error` 瀑布里 `Cancel` ⇒ `AbortedTurnEnd(UserAgentCancel)`；
D 健康 `stop` ⇒ `CompletedTurnEnd`＋一条助手消息；
E 直接喂 `AbortedFinish` chunk（既有 `FinishErrorTurnEndTests` 的夹具）⇒ **与 A 逐字同形**。
⇒ E 证明不了边界那一格，这正是「单元判据 ≠ 入口判据」的又一处。

⚠️ **变异落点纪律**：
① 不改「是否重发」的全局判定（§315 首版四条 TIMEOUT 的教训），
   八条都只碰类型形状／归一化文案／失败结算；
② 不删 `:620`／`:672` 的信号闸门 —— 下游还有 18 处同款门，单删绿得有理；
③ 适配器脚本的抛出发生在 `MoveNextAsync` 内 ⇒ 被 `iterationFailure` 那一臂
   收敛，不是 `startFailure`（§198「改的行不在被判路径上 ⇒ 按实测收 expected」）；
④ 短锚点一律整段锚定（`SettleAttempt` 在 catch 里还有一行）。

⚠️ 第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、不改宽 `expected` 去凑。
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
base.STEM = "mut-aborted-finish-entry-chain"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Llm": REPO / "src" / "Dsh.Llm",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 497
base.FLAKY = set(base.FLAKY)

LLM = "LlmRuntime.cs"
AGENT = "ReactLoopAgent.cs"
base.FILES = {
    LLM: base.SOURCES["Dsh.Llm"] / LLM,
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
}

T1 = "AnAdapterReportedAbortWithoutACancelledSignalEndsTheTurnAsACodedError"
T2 = "BothFinishArmsReachTheSameErrorTurnEndButKeepTheirBoundaryShapes"
T3 = "CancellingInTheWaterfallRoutesTheSameAbortedFinishIntoAnAbortedTurnEnd"

# ── 片段（整段锚定，避免短锚点多处命中） ──────────────────────────────────

PREDICATE = r"""        var aborted = signal.IsCancellationRequested
            || string.Equals(failure.Code, LlmErrorCodes.Aborted, StringComparison.Ordinal);"""

FINISH_BUILD = r"""        return new FinishChunk(aborted ? new AbortedFinish(failure) : new ErrorFinish(failure));"""

NORMALIZE = r"""        var failure = AdapterFailures.Normalize(error);"""

# ⚠️ 首版只替换那一行，结果 `catch (Exception error)` 的 error 失用 ⇒
#    CS0168 BUILD-FAILED。按 §198「换落点不补夹具」把整段 catch 锚定，
#    新片段仍消费 error（消息原样、码被抹成 UNKNOWN），旧红单一条不搬。
ITERATION_CATCH = r"""                catch (Exception error)
                {
                    // 这里不能 yield：`yield` 在 catch 块里既非法、也正好是上面说的那个错法。
                    iterationFailure = AdapterFailureChunk(error, options.Signal);
                }"""

FINISH_ARMS = r"""    private static LlmFailure? FinishFailureOf(FinishReason finish) => finish switch
    {
        ErrorFinish error => error.Failure,
        AbortedFinish aborted => aborted.Failure,
        _ => null,
    };"""

FAILURE_OPEN = r"""                var failure = FinishFailureOf(live.Finish);
                if (failure is not null)
                {
                    SettleAttempt(live, turn, step);"""

THROW_LINE = r"""                        throw new LlmError(failure.Message, failure.Code, failure);"""

MUTATIONS = [
    (
        # ① 边界只认令牌、不认适配器自报的 ABORTED 码 ⇒ A 档变成 ErrorFinish。
        "M1 边界不再认适配器自报的中止码",
        [(LLM, PREDICATE,
          r"""        var aborted = signal.IsCancellationRequested;""")],
        [T1, T2, T3],
    ),
    (
        # ② 两个终止原因互换 ⇒ 两档边界形状逐位反了（与 M1 互补）。
        "M2 边界把两种终态原因互换",
        [(LLM, FINISH_BUILD,
          r"""        return new FinishChunk(aborted ? new ErrorFinish(failure) : new AbortedFinish(failure));""")],
        [T1, T2, T3],
    ),
    (
        # ③ 归一化后的消息写错 ⇒ 上游字面量 'model stream aborted'/'wire is down' 全红。
        #    ⚠️ 第一轮 `missed=[T3]`：T3 只判码／终局类型，不判消息 ⇒
        #    按 §198「按实测收 expected」收成 [T1, T2]，不补夹具、不换落点。
        "M3 边界归一化消息写错",
        [(LLM, NORMALIZE,
          r"""        var failure = AdapterFailures.Normalize(error) with { Message = "boundary-normalized" };""")],
        [T1, T2],
    ),
    (
        # ④ 迭代失败那一臂绕过 AdapterFailureChunk，直接交一条 ErrorFinish
        #    ⇒ 适配器自报的 ABORTED 码再没人认，A 档不再是 AbortedFinish。
        "M4 迭代失败臂不再按抛出值收敛",
        [(LLM, ITERATION_CATCH,
          r"""                catch (Exception error)
                {
                    iterationFailure = new FinishChunk(new ErrorFinish(new LlmFailure(error.Message, LlmErrorCodes.Unknown)));
                }""")],
        [T1, T2, T3],
    ),
    (
        # ⑤ FinishFailureOf 的 aborted 臂把码抹成 UNKNOWN ⇒ 上游 `:807` 的 ABORTED 读不到。
        "M5 aborted 臂抹掉 ABORTED 码",
        [(AGENT, FINISH_ARMS,
          r"""    private static LlmFailure? FinishFailureOf(FinishReason finish) => finish switch
    {
        ErrorFinish error => error.Failure,
        AbortedFinish aborted => new LlmFailure(aborted.Failure.Message, LlmErrorCodes.Unknown),
        _ => null,
    };""")],
        [T1, T2, T3],
    ),
    (
        # ⑥ FinishFailureOf 的 error 臂把消息写错 ⇒ 传输错档逐字读不回。
        #    ⚠️ 第一轮 `missed=[T1,T3]`：这两条只跑 AbortedFinish 档，
        #    改 error 臂对它们没有落差 ⇒ 按实测收成 [T2]。
        "M6 error 臂写错失败消息",
        [(AGENT, FINISH_ARMS,
          r"""    private static LlmFailure? FinishFailureOf(FinishReason finish) => finish switch
    {
        ErrorFinish error => new LlmFailure("wrong", error.Failure.Code),
        AbortedFinish aborted => aborted.Failure,
        _ => null,
    };""")],
        [T2],
    ),
    (
        # ⑦ 失败分支不再结算 assistant/attempt ⇒ 日志形状格红。
        #    ⚠️ 第一轮 `missed=[T2,T3]`：只有 T1 判 `assistant/attempt` 在日志里，
        #    按实测收成 [T1]。
        "M7 失败分支不再结算一次尝试",
        [(AGENT, FAILURE_OPEN,
          r"""                var failure = FinishFailureOf(live.Finish);
                if (failure is not null)
                {""")],
        [T1],
    ),
    (
        # ⑧ 最内层 NoRetry 移交的 LlmError 码写错 ⇒ agent/error 与耐久终局都读不到 ABORTED。
        "M8 移交的 LlmError 码写错",
        [(AGENT, THROW_LINE,
          r"""                        throw new LlmError(failure.Message, LlmErrorCodes.Unknown, failure);""")],
        [T1, T2, T3],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# 第一轮 `mut316a.log`：`RED=7 GREEN=0 OTHER=1`（M4 首版 CS0168 BUILD-FAILED），
# 逐变异行与 VERDICT TABLE 两处 `extra` 由 `ast.literal_eval` 解析后逐位对撞一致
# （`_gen316_collateral.py`）：7 组 `extra` 共 13 条，全部是既有判据。
#
# ⚠️ **本片最贵的一课**：`UNSTABLE` 初始每组都是全量 `base.FLAKY`，
# 骨架 `observed()` 会把这些名字从 `reds` 里过滤掉。逐组把原始
# `-M*.txt` 的 `[FAIL]` 名单与日志 `failed` 对撞后，捞出 **13 条被吞的名字**
# （全是错误归一化／终局／结算判据，变异直接改了它们判的码、消息与日志形状）。
# 其中 1 条按 §252 三重证伪判为偶发移出，余 **12 条真红** 按 §198
# 「同名跨分组要按分组边界精确删」补进对应组的 `COLLATERAL`
# ⇒ `UNSTABLE = FLAKY − COLLATERAL` 的差集自动把它们放回 `observed()`，
# 不冒充偶发噪声、也不掩盖真红。最终 `COLLATERAL` **26 条**
# （M1 0／M2 0／M3 3／M4 2／M5 1／M6 8／M7 6／M8 6）。
#
# ⚠️ M4 换过片段（整段 catch 锚定，仍消费 `error`），按「换过落点只收新落点
# 探测日志的红单」用单变异串行探测 `mut316m4.log` 收 expected／collateral，
# 首版 BUILD-FAILED 的红单一条不搬。该探测首次 exe 收尾 TIMEOUT、
# 骨架自愈重跑后 RED（`mut-aborted-finish-entry-chain-M4-timeout-first.txt`
# 留证），不是「重跑仍挂住」⇒ 不换落点。
#
# ⚠️ `missed` 按实测收窄 expected，零 `missed` 的 5 组一条都不收窄：
# M3 收 [T1,T2]（T3 不判消息）、M6 收 [T2]（T1/T3 只跑 aborted 档）、
# M7 收 [T1]（只有 T1 判 `assistant/attempt` 在日志里）。
COLLATERAL = {
    "M1": [],
    "M2": [],
    "M3": [
        "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
        "RecordsNormalizedModelErrorsOnTheTurnBoundary",
        "TheWaterfallTurnsAbsenceAndWrongShapesIntoNamedErrors",
    ],
    "M4": [
        "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
        "LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses",
    ],
    "M5": [
        "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
    ],
    "M6": [
        "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
        "AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary",
        "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
        "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
        "AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn",
        "AThrowingStepEndObserverCannotInterruptErrorFinalization",
        "RecordsNormalizedModelErrorsOnTheTurnBoundary",
        "TheWaterfallTurnsAbsenceAndWrongShapesIntoNamedErrors",
    ],
    "M7": [
        "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
        "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
        "AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn",
        "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
        # ⚠️ 按 §252 三重证伪精确移出（首轮 `mut316a.log` 的原始 -M7.txt 红、
        # 确认轮 `mut316b-first.log` 与单变异串行复跑 `mut316m7.log` 都稳定不红）。
        # 它本来就在 `base.FLAKY` 里 ⇒ 从 COLLATERAL 删掉后，
        # `UNSTABLE = FLAKY − COLLATERAL` 的差集自动把它放回过滤集合，
        # 不冒充判别性证据（§305／§309／§312／§315 先例）。
        "DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery",
        "SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt",
    ],
    "M8": [
        "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
        "AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary",
        "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
        "AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn",
        "AThrowingStepEndObserverCannotInterruptErrorFinalization",
        "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
    ],
}

_FLAKY_NAMES = set(base.FLAKY)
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
