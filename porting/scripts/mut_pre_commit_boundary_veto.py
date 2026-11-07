r"""§278 的变异测试（上游 `packages/core/agent-loop/tests/contract-regressions.spec.ts`
的 `:914`／`:942`／`:971`，`describe('turn and step boundary recovery')`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**：用 `importlib` 加载后覆盖
`STEM`／`PRISTINE`／`LOCK`／`OUT`／`SOURCES`／`TEST`／`RUNNER`／`FILES`／
`TOTAL_FLOOR`／`MUTATIONS`／`COLLATERAL`／`UNSTABLE`，再调它的 `main()`。
骨架代码本身**一行没改**，所以「起手 `rmtree` 再 `snapshot()`、基线前无条件重建、
变异后 `--nologo --no-incremental` 重建、跑重建出来的 exe、输出走文件重定向、
每条变异原始输出另存、末尾从 pristine 还原并重建」这些硬要求原样保留；
`CHECK_ONLY`／`ONLY` 在模块加载时按 `sys.argv` 算好。§277 已证这条路可行。

⚠️ **本片跨三个工程**：`src/Dsh.AgentLoop` 30 ＋ `src/Dsh.Session` 27 ＋
`src/Dsh.Cordis` 15 ＝ **72 个 `.cs`**，按子目录各存一份 pristine、逐目录逐文件回写。
改到五个源文件：`EventService.cs`（诊断分发）、`Session.cs`（提交顺序）、
`ReactLoopAgent.cs`（三处边界落盘／终局码／驱动器收口）、`AgentEvents.cs`（错误载荷）。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源被限定在该工程内。

判据名字（各对应上游一条 `it`）：
  · T1 TURNSTART = APreCommitTurnStartRejectionLeavesNoDurableTurnState            (`:914`)
  · T2 STEPSTART = APreCommitStepStartFailureDoesNotInventAStepBoundary           (`:942`)
  · T3 STEPEND   = AStepEndValidationFailureEndsTheTurnWithThatError              (`:971`)

⚠️ **三条的否决都挂在 `internal/dispatch` 的 `session/event` 解析阶段**，
而 `Dsh.AgentLoop.Tests` 里此前**没有任何可执行代码**挂过这条诊断事件
（只有三处头注提到它）⇒ M1 那种「只为 `session/event` 掐掉诊断分发」的
变异在本工程里是**窄**的，不会顺带打穿既有夹具。

⚠️ **预判的绿（按实测收 `expected`，不补夹具去凑）**：
① M4 把 `turn/start` 挪进 `try` 只改「否决从 try 外穿出去」这一条路 ⇒ 只 T1 红；
② M5／M6 只改 error 终局与 `agent/error` 载荷 ⇒ 只 T2／T3 红，T1 不进 `catch`；
③ M7 抹掉 `step/end` ⇒ T1 根本没走到步、T2 在 `step/start` 就被拒（进不了
   内层 `finally`）⇒ 只 T3 红；
④ M8 在 `KickAsync` 的 `catch` 里清队列 ⇒ 只有 T1 判 `NextTurn` 内容 ⇒ 只 T1 红。

⚠️ 第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、不改宽 `expected` 去凑。
⚠️ **四层自愈沿用 §261–§277**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次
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
base.STEM = "mut-pre-commit-boundary-veto"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
    "Dsh.Cordis": REPO / "src" / "Dsh.Cordis",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 398
# §276／§277 的 UNSTABLE 标号与 M8 绑定在本片不成立，整张表重置。
base.UNSTABLE = {}

AGENT = "ReactLoopAgent.cs"
EVENTS = "AgentEvents.cs"
SESSION = "Session.cs"
DISPATCH = "EventService.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    EVENTS: base.SOURCES["Dsh.AgentLoop"] / EVENTS,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
    DISPATCH: base.SOURCES["Dsh.Cordis"] / DISPATCH,
}

T1 = "APreCommitTurnStartRejectionLeavesNoDurableTurnState"
T2 = "APreCommitStepStartFailureDoesNotInventAStepBoundary"
T3 = "AStepEndValidationFailureEndsTheTurnWithThatError"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# `EventService.Dispatch` 里「非内部事件才冒泡出 internal/dispatch」的唯一闸门。
DISPATCH_GATE = r"""        if (!name.StartsWith("internal/", StringComparison.Ordinal))"""

# `Session.Commit` 的「解析 → 落盘 → 调用」整块（唯一）。
COMMIT_BLOCK = r"""            IReadOnlyList<Func<object?>>? callbacks = null;
            if (publication is not null)
            {
                callbacks = publication.ResolveEventCallbacks(evt);
            }

            _log.Add(evt);
            _eventsSnapshot = null;"""

# 解析调用本身（唯一）。
RESOLVE_CALL = r"""                callbacks = publication.ResolveEventCallbacks(evt);"""

# `TurnAsync` 开回合的三行（唯一）。
TURN_START = r"""        var turn = phase.Turn + 1;
        Session.Append(new TurnStartEvent(turn));
        phase.Turn = turn;"""

# `TurnAsync` 的 try 入口（唯一）。
TRY_ENTRY = r"""        var target = InboxTarget.NextTurn;
        try
        {
            while (true)"""

# 任意异常压平出来的 UNKNOWN 失败（唯一，§277 M2 同款）。
UNKNOWN_FAILURE = r"""new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown)"""

# `AgentErrorPayload` 的 Error 字段（唯一，缩进 12，§277 M3 同款）。
ERROR_FIELD = r"""            Error = error,"""

# 步边界的两个落盘点（各唯一）。
STEP_START_APPEND = r"""                Session.Append(new StepStartEvent(turn, step));"""
STEP_END_APPEND = r"""                    Session.Append(new StepEndEvent(turn, step));"""

# `KickAsync` 的驱动器边界收口（唯一）。
KICK_CATCH = r"""        catch (Exception)
        {
            // 已报过的失败与取消在驱动器边界收住。
        }"""

MUTATIONS = [
    (
        # ① 诊断分发只掐掉 session/event ⇒ 三条否决钩子都看不到候选，
        #    三条都走成普通回合 ⇒ 三条全红。Dsh.AgentLoop.Tests 里没有别的
        #    可执行代码挂 internal/dispatch ⇒ 这一格是窄的。
        "M1 只为 session-event 掐掉诊断分发",
        [(DISPATCH, DISPATCH_GATE,
          r"""        if (!name.StartsWith("internal/", StringComparison.Ordinal)
            && !string.Equals(name, "session/event", StringComparison.Ordinal))""")],
        [T1, T2, T3],
    ),
    (
        # ② 把 _log.Add 挪到解析之前 ⇒ 否决时事件已经落盘，
        #    「零 turn/start」「零 step 边界」「step/end 不计」三格全破。
        "M2 落盘挪到解析监听器之前",
        [(SESSION, COMMIT_BLOCK,
          r"""            IReadOnlyList<Func<object?>>? callbacks = null;
            _log.Add(evt);
            _eventsSnapshot = null;
            if (publication is not null)
            {
                callbacks = publication.ResolveEventCallbacks(evt);
            }""")],
        [T1, T2, T3],
    ),
    (
        # ③ 把解析阶段的否决吞掉 ⇒ 事件照常落盘、循环照常跑，三条全红。
        "M3 吞掉提交前诊断监听器的抛错",
        [(SESSION, RESOLVE_CALL,
          r"""                try
                {
                    callbacks = publication.ResolveEventCallbacks(evt);
                }
                catch (InvalidOperationException)
                {
                    callbacks = [];
                }""")],
        [T1, T2, T3],
    ),
    (
        # ④ turn/start 挪进 try ⇒ T1 的否决不再从 try 外穿出，
        #    改成 ErrorTurnEnd ＋ agent/error ⇒ `Boundaries 为空`／`errors 为空`两格红。
        #    T2／T3 的 turn/start 本来就没被否决 ⇒ 绿。
        "M4 turn-start 落盘挪进 try",
        [(AGENT, TURN_START,
          r"""        var turn = phase.Turn + 1;
        phase.Turn = turn;"""),
         (AGENT, TRY_ENTRY,
          r"""        var target = InboxTarget.NextTurn;
        try
        {
            Session.Append(new TurnStartEvent(turn));
            while (true)""")],
        [T1],
    ),
    (
        # ⑤ 任意异常的失败码换成窗口超限 ⇒ T2／T3 的
        #    `Assert.Equal(LlmErrorCodes.Unknown, failure.Code)` 红；T1 不进 catch ⇒ 绿。
        "M5 任意异常的失败码换成窗口超限",
        [(AGENT, UNKNOWN_FAILURE,
          r"""new LlmFailure(ErrorChain(error), LlmErrorCodes.ContextWindowExceeded)""")],
        [T2, T3],
    ),
    (
        # ⑥ agent/error 载荷换成别的异常 ⇒ T2／T3 的 `errors` 逐字断言红；
        #    T1 不发 agent/error ⇒ 绿。
        "M6 agent-error 载荷换成别的异常",
        [(EVENTS, ERROR_FIELD,
          r"""            Error = new InvalidOperationException("wrong"),""")],
        [T2, T3],
    ),
    (
        # ⑦ step/end 不落盘 ⇒ T3 的边界轨迹／ErrorTurnEnd／否决钩子计数全红；
        #    T1 根本没走到步、T2 在 step/start 已被拒（进不了内层 finally）⇒ 绿。
        "M7 step-end 不落盘",
        [(AGENT, STEP_END_APPEND,
          r"""                    _ = step;""")],
        [T3],
    ),
    (
        # ⑧ 驱动器边界收口时清队列 ⇒ T1 的 `NextTurn` 逐字断言红；
        #    T2／T3 不判 inbox ⇒ 绿。
        "M8 驱动器失败时清掉排队工作",
        [(AGENT, KICK_CATCH,
          r"""        catch (Exception)
        {
            Inbox.Clear();
        }""")],
        [T1],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# /tmp/mut278a.log：**8 红 0 绿**。M1／M2／M3／M4 四条零 collateral，
# 独立证明「诊断分发 → 提交前解析 → 否决穿出 → try 外落盘」这一整条链。
# M5／M6／M7／M8 的 extra 按实测逐条点名，全是同一个因的既有落点：
# · M5（UNKNOWN → 窗口超限）：凡判「普通异常归 UNKNOWN」的既有判据。
# · M6（agent/error 载荷换异常）：凡读 AgentErrorPayload.Error.Message 的既有判据
#   （§277 M3 的 9 条 ＋ §277 新增的 T3 一条 ＝ 10 条）。
# · M7（step/end 不落盘）：凡判边界嵌套／step-end 观察点／恢复日志的既有判据。
# · M8（驱动器失败清队列）：凡判中止后 inbox 保留／latch 重放的既有判据。
# ⚠️ M7／M8 是宽变异 ⇒ 标 RED-BUT-COLLATERAL，不冒充判别性证明；
#   窄到只碰一条路的判别性证据由 M1／M2／M3／M4 给出。
# ⚠️ 不改宽 expected 去凑、不删变异；第二轮照同一份实测复跑。
COLLATERAL = {
    "M5": [
        "AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork",
        "AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives",
    ],
    "M6": [
        "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
        "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
        "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
        "AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn",
        "AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork",
        "AThrowingStepEndObserverCannotInterruptErrorFinalization",
        "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
        "PreservesTheStreamFailureWhenItsDurableSettlementIsRejected",
        "RecordsNormalizedModelErrorsOnTheTurnBoundary",
        "RendersACodedErrorThrownFromAPlugin",
    ],
    "M7": [
        "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle",
        "AStepStartObserverFailureCannotChangeASuccessfulTurn",
        "AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn",
        "AThrowingStepEndObserverCannotInterruptErrorFinalization",
        "AgentCreatedFiresStartupForCreateAndResumeForResume",
        "ContainsAStepEndObserverFailureWithoutChangingContinuation",
        "FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled",
        "KeepsTheBoundaryNestingForASimpleTurn",
        "ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort",
        "RecordsBothResultsButNoInjectedContextWhenALaterCallAbortsTheBatch",
        "ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader",
        "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering",
    ],
    "M8": [
        "ALatchedWakeAfterAnAbortIsReplayedAtConvergence",
        "AThrowingPreStepListenerReportsTheDriverErrorAndRetainsAdjacentWork",
        "AWakeAfterAnAbortStartsTheNextTurnInsteadOfJoiningTheAbortedOne",
        "KeepInboxParksQueuedWorkAfterAnActiveTurnAborts",
        "ParksAResultContextUntilAnotherWakeupAfterAToolStepAbort",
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
