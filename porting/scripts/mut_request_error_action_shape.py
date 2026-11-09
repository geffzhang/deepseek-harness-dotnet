# -*- coding: utf-8 -*-
r"""§315 的变异测试（差异账 `C348`：`agent/request-error` 瀑布的封闭两态、
`object?` 边界、缺席归一化、判定处按具体类型窄化）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§314 沿用，
本片是第三十九次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片一份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`），
8 条变异落在 `RequestErrorAction.cs`／`AgentEvents.cs`／`ReactLoopAgent.cs`。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源被限定在该工程内。

判据名字（新建 `RequestErrorActionShapeTests.cs`）：
  · T1 SHAPE   = RetryAndNoRetryAreConcreteRecordsThatSurviveTheObjectBoundary
  · T2 ABSENCE = TheWaterfallTurnsAbsenceAndWrongShapesIntoNamedErrors
  · T3 NARROW  = TheDecisionNarrowsOnTheConcreteRetryTypeNotTheBaseBrand

⚠️ **本片补上 `C348` 的 `test` 字段自承「判据要等消费流 + 重试那一片」的欠账**：
那一片（B1.4 重试、StepStreamingTests／FailedTurnSettlementTests 的行为判据）
早已落码；欠的其实是「类型形状 + object? 边界 + 缺席归一化 + 按具体类型窄化」
这条观察点。`decision` 写「已接受」而 `status` 留 `gap`（自相矛盾），
`what` 里的类型名还停在旧名 `RetryRequest`／`FailRequest`。

⚠️ **首版四条变异踩过「改判定行为造成无限重发」**：
M2 把全局 `NoRetry` 改成 Retry 类型、M6 把判定处换成基类品牌、
M7 废掉异步监听器一臂、M8 把最内层 `next()` 改成 Retry —— 都会让
全工程那些「单趟失败脚本」的既有判据无限重发，`WhenIdleAsync` 挂住
（`TIMEOUT`，重跑仍挂）。按 §198「TIMEOUT 换落点、收窄到只碰目标分支」
全部换成**不改「是否重发」**的窄变异：default 臂是否抛、两个静态值
是否为 null／同一实例、失败消息是否原样。旧红单一条不搬
（首版日志另存 `mut315a-first.log`）。
⚠️ 换落点后的第一轮 `COLLATERAL` 留空起跑，按 `mut315a.log` 实测
逐条点名补了 22 条（全是既有判据，5 组；两处 `extra` 逐位对撞一致），
其中 1 条按 §252 三重证伪判为不稳定族移出 ⇒ 最终收 **21** 条；
不预判、不改宽 `expected` 去凑、不补夹具、不删变异。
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
base.STEM = "mut-request-error-action-shape"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 494
base.FLAKY = set(base.FLAKY)

ACTION = "RequestErrorAction.cs"
EVENTS = "AgentEvents.cs"
AGENT = "ReactLoopAgent.cs"
base.FILES = {
    ACTION: base.SOURCES["Dsh.AgentLoop"] / ACTION,
    EVENTS: base.SOURCES["Dsh.AgentLoop"] / EVENTS,
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
}

T1 = "RetryAndNoRetryAreConcreteRecordsThatSurviveTheObjectBoundary"
T2 = "TheWaterfallTurnsAbsenceAndWrongShapesIntoNamedErrors"
T3 = "TheDecisionNarrowsOnTheConcreteRetryTypeNotTheBaseBrand"

# ── 片段（整段锚定，避免短锚点多处命中） ──────────────────────────────────

RETRY_VALUE = r"""    public static readonly RequestErrorAction Retry = new RetryRequestErrorAction();"""

NORETRY_VALUE = r"""    public static readonly RequestErrorAction NoRetry = new NoRetryRequestErrorAction();"""

TYPED_ARM = r"""            case Task<T> typed:
                return await typed.ConfigureAwait(false);"""

DIRECT_ARM = r"""            case T direct:
                return direct;"""

DEFAULT_ARM = r"""            default:
                throw new InvalidOperationException(
                    $"a waterfall listener for this agent event returned {value?.GetType().Name ?? "null"}, not a {typeof(T).Name}");
        }
    }"""

INNERMOST = r"""                        () => Task.FromResult(RequestErrorAction.NoRetry)).ConfigureAwait(false);"""

THROW_LINE = r"""                        throw new LlmError(failure.Message, failure.Code, failure);"""

DECISION = r"""                    if (action is not RetryRequestErrorAction)
                    {
                        throw new LlmError(failure.Message, failure.Code, failure);
                    }"""

MUTATIONS = [
    (
        # ① Retry 写成 NoRetry 的具体类型 ⇒ 形状与重发两档一起红。
        "M1 Retry 写成 NoRetry 具体类型",
        [(ACTION, RETRY_VALUE,
          r"""    public static readonly RequestErrorAction Retry = new NoRetryRequestErrorAction();""")],
        [T1, T3],
    ),
    (
        # ② default 臂不再抛、直接返回空值 ⇒ 缺席那一档读不到具名错误。
        #    ⚠️ 首版把全局 NoRetry 改成 RetryRequestErrorAction，所有失败路径
        #    都变成重试 ⇒ 适配器脚本用完后无限重发、`WhenIdleAsync` TIMEOUT
        #    （重跑仍挂住）。按 §198「TIMEOUT 换落点、收窄到只碰目标分支」
        #    换到 SettleAsync 的 default 臂，不改判定行为、旧红单一条不搬。
        #    与 M4（只改文案）是同一臂两个方向的互补改写。
        "M2 缺席不再归一化成具名错误",
        [(EVENTS, DEFAULT_ARM,
          r"""            default:
                return default!;
        }
    }""")],
        [T2],
    ),
    (
        # ③ 两个具名值指向同一实例 ⇒ Assert.NotSame 与两档行为一起红。
        "M3 两态指向同一实例",
        [(ACTION, RETRY_VALUE,
          r"""    public static readonly RequestErrorAction Retry = NoRetry;""")],
        [T1, T3],
    ),
    (
        # ④ SettleAsync 的 default 臂文案改错 ⇒ 归一化那两档读不到具名错误。
        "M4 归一化错误文案写错",
        [(EVENTS, DEFAULT_ARM,
          r"""            default:
                throw new InvalidOperationException(
                    $"a waterfall listener for this agent event returned {value?.GetType().Name ?? "null"}, wrong shape");
        }
    }""")],
        [T2],
    ),
    (
        # ⑤ 同步返回值不再原样交回 ⇒ 两态的具体类型在判定处消失。
        "M5 同步返回值被抹成 null",
        [(EVENTS, DIRECT_ARM,
          r"""            case T direct:
                return default!;""")],
        [T1, T3],
    ),
    (
        # ⑥ Retry 静态值写成 null ⇒ 形状与两档行为一起红（不重发，不会死循环）。
        #    首版改判定处 `is not RequestErrorAction` 会让全工程单趟失败脚本
        #    无限重发 ⇒ TIMEOUT；按 §198 换落点，旧红单一条不搬。
        "M6 Retry 静态值写成 null",
        [(ACTION, RETRY_VALUE,
          r"""    public static readonly RequestErrorAction Retry = null!;""")],
        [T1, T3],
    ),
    (
        # ⑦ NoRetry 静态值写成 null ⇒ 形状那一格红（不重发，不会死循环）。
        #    首版废掉异步监听器那一臂同样 TIMEOUT，按 §198 换落点。
        "M7 NoRetry 静态值写成 null",
        [(ACTION, NORETRY_VALUE,
          r"""    public static readonly RequestErrorAction NoRetry = null!;""")],
        [T1],
    ),
    (
        # ⑧ 判定处抛出的失败消息写错 ⇒ T2 第三档「原 LlmError 原样收口」红。
        #    首版把最内层 next() 改成 Retry 会 TIMEOUT，按 §198 换落点。
        "M8 失败消息写错",
        [(AGENT, THROW_LINE,
          r"""                        throw new LlmError("wrong", failure.Code, failure);""")],
        [T2],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# 换落点后的第一轮 `mut315a.log`：`RED=8 GREEN=0 OTHER=0`，
# M1–M8 **8 条全红、8 条 `missed=[]`**；5 组同因 `extra` 共 **22** 条，
# 逐变异行与 VERDICT TABLE 两处 `extra` 由 `ast.literal_eval` 解析后
# 逐位对撞一致（`_gen315_collateral.py`）。
# ⚠️ 除 1 条不稳定族外，**21 条全部是既有判据**（重试行为、前步改写、
# 错误归一化），不是本片 T1–T3 ⇒ 按 §303 先例进 `COLLATERAL`
# （M1 3／M2 0／M3 3／M4 0／M5 8／M6 3／M7 0／M8 4）。
# ⚠️ 确认轮第一次 M5 的 `ACodedErrorAndAPlainExceptionTakeOppositeHalvesOfTheSettlement`
# 首轮偶发红、确认轮与单变异串行复跑（`mut315m5.log`）都稳定不红
# ⇒ 按 §252 三重证伪精确移出 `COLLATERAL`、放进 `_FLAKY_NAMES`
# （差集回到 `UNSTABLE["M5"]`），不冒充判别性证据。
# 零 `missed` ⇒ 其余 8 条 expected 一条都不收窄。
# ⚠️ M2／M4／M7 零 collateral 是最窄三个方向：
# M2「default 臂不抛」与 M4「只改文案」是同一臂两个方向的互补改写，
# M7（NoRetry 写成 null）只碰 T1 的形状格。
# M8 的 4 条 extra 含 §310／§255 的既有错误归一化判据，
# 不冒充判别性证据；`UNSTABLE` 按标号与 `COLLATERAL` 做差集。
COLLATERAL = {
    'M1': [
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt',
        'TheSameWaterfallRetriesWhenItIsNotCancelled',
    ],
    'M2': [
    ],
    'M3': [
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt',
        'TheSameWaterfallRetriesWhenItIsNotCancelled',
    ],
    'M4': [
    ],
    'M5': [
        'APreStepListenerCanRewriteTheMessages',
        'ARewrittenPromptIsWhatTheModelActuallySees',
        'AnEmptyFirstBatchOwnsTheTurnBoundaryWithoutSpendingAModelCall',
        'AnEnterWithAdditionalMessagesRecordsSeparateSources',
        'ClosesAnEmptyAdmittedBatchAsATurnWithoutAStep',
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt',
        'TheSameWaterfallRetriesWhenItIsNotCancelled',
    ],
    'M6': [
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt',
        'TheSameWaterfallRetriesWhenItIsNotCancelled',
    ],
    'M7': [
    ],
    'M8': [
        'AFinishErrorAfterTheStepClosedLeavesExactlyOneStepBoundary',
        'AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn',
        'AThrowingStepEndObserverCannotInterruptErrorFinalization',
        'RecordsNormalizedModelErrorsOnTheTurnBoundary',
    ],
}

_FLAKY_NAMES = set(base.FLAKY) | {
    # §252 不稳定族：首轮 `mut315a.log` M5 偶发红，确认轮 `mut315b-first.log`
    # 与单变异串行复跑 `mut315m5.log` 都稳定不红 ⇒ 首轮那次红是噪声。
    # 从 COLLATERAL["M5"] 精确删除、差集放回 UNSTABLE["M5"]，
    # 不冒充判别性证据（§305／§309／§312 先例）。
    "ACodedErrorAndAPlainExceptionTakeOppositeHalvesOfTheSettlement",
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
