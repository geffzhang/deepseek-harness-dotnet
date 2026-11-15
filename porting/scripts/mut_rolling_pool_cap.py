r"""§283 的变异测试（上游 `packages/core/agent-loop/tests/tool-calls.spec.ts`
的 `describe('tool-call scheduler: rolling pool honors maxParallelToolCalls')`
`:279`／`:311`／`:330`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§282／本片
沿用的第七次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片只在 `src/Dsh.AgentLoop` 一份 pristine（30 个 `.cs`）里**，改到两个源文件：
`ToolCallScheduler.cs`（cap 读取／池条件／补充时机）与 `AgentLoopConfig.cs`
（配置注入窗口）。只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源限定在该工程。

判据名字（追加在既有 `ToolCallSchedulerTests.cs` 里，复用其 private 假接缝）：
  · T1 POOL   = RollingPoolStartsAtMostTheCapAndReplenishesAsCallsSettle      (`:279`)
  · T2 SERIAL = ACapOfOneStartsNoSecondCallBeforeTheFirstSettles              (`:311`)
  · T3 CONFIG = EveryAgentsConfiguredCapReachesItsOwnScheduler                (`:330`)

⚠️ 既有 12 条调度器判据也用 `new Setup(cap: 2/8)` ⇒ 改 cap 会打到同因落点。
第一轮 `COLLATERAL` 留空、`RED=8 GREEN=0`、零 TIMEOUT／BUILD-FAILED，只有
M1／M2／M3／M4／M6／M7 六组同因 `extra` 与 M5 的一条 `missed` ⇒
按实测逐条点名补 `COLLATERAL`、按绿得有理收窄 M5 的 `expected`，
不预判、不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ **四层自愈沿用 §261–§282**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次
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
base.STEM = "mut-rolling-pool-cap"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {"Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop"}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 407
# ⚠️ §423 三重证伪：§422 首轮把 `ClosesAnEnteredTurnAsBlocked...` 当成
# M1 的稳定 extra 补进 COLLATERAL；§423 两轮复跑里它**连续两次 missed**
# （不红）。按 §252 不 A/B、不归因，删 COLLATERAL 条目、按标号写进 UNSTABLE，
# 让这个 teardown 竞态判据即使偶尔飘红也不计入判别性。
# ⚠️ §427 三轮复跑：偶发红在不同轮次飘到不同标号／不同判据
# （首轮 M2/M7 是 §427 新增三条 ⇒ 已补进 COLLATERAL；次轮 M4/M7 换成错误收尾族；
#   三轮 M1 又换成取消瀑布族）⇒ 按 §252 不 A/B、不归因、不改判据、不收窄 expected，
# 只按**标号**登记偶发族，让 `observed()` 不计入判别性。
base.UNSTABLE = {
    "M1": {
        "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
        "CancellingInTheWaterfallRoutesTheSameAbortedFinishIntoAnAbortedTurnEnd",
    },
    "M4": {
        "BothFinishArmsReachTheSameErrorTurnEndButKeepTheirBoundaryShapes",
    },
    "M7": {
        "ACodedErrorAndAPlainExceptionTakeOppositeHalvesOfTheSettlement",
        "AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn",
    },
}
# ⚠️ §424 复跑里 M6 的 extra 全是 `RetryAndNoRetry...`（同一 teardown 竞态族，
# 已在 §421／§423 变异脚本的 UNSTABLE 名单里逐字列过）⇒ 按 §252 只做症状族识别，
# 不 A/B、不归因、不改判据、不改 expected。
# ⚠️ §427 复跑：两轮飘的是**不同判据**（首轮 M2/M7 的 extra 是 §427 新增三条，
# 补进 COLLATERAL 后已绿；次轮 M4/M7 换成下面三条错误收尾族）⇒ 按 §252
# 不 A/B、不归因、不改判据、不收窄 expected，只做症状族识别登记。
base.FLAKY = set(base.FLAKY) | {
    "AThrowingStepEndObserverCannotInterruptErrorFinalization",
    "CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch",
    "RetryAndNoRetryAreConcreteRecordsThatSurviveTheObjectBoundary",
    "BothFinishArmsReachTheSameErrorTurnEndButKeepTheirBoundaryShapes",
    "ACodedErrorAndAPlainExceptionTakeOppositeHalvesOfTheSettlement",
    "AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn",
    "CancellingInTheWaterfallRoutesTheSameAbortedFinishIntoAnAbortedTurnEnd",
}

SCHEDULER = "ToolCallScheduler.cs"
CONFIG = "AgentLoopConfig.cs"
base.FILES = {
    SCHEDULER: base.SOURCES["Dsh.AgentLoop"] / SCHEDULER,
    CONFIG: base.SOURCES["Dsh.AgentLoop"] / CONFIG,
}

T1 = "RollingPoolStartsAtMostTheCapAndReplenishesAsCallsSettle"
T2 = "ACapOfOneStartsNoSecondCallBeforeTheFirstSettles"
T3 = "EveryAgentsConfiguredCapReachesItsOwnScheduler"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# `RunGroupAsync` 每组读一次 cap（唯一）。
CAP_READ = r"""        var cap = _maxParallel();"""

# `FillPoolAsync` 的池条件（唯一）。
POOL_WHILE = r"""            while (!aborted && nextToStart < group.Count && inFlight.Count < cap)"""

# 结算一条之后的补充调用（16 空格；首次填充那行是 12 空格，故唯一）。
REPLENISH = r"""                await FillPoolAsync().ConfigureAwait(false);"""

# 配置对象 cap 的「无活引用」分支（唯一）。§422 起 cap 走
# `LiveMaxParallelToolCalls is { } live ? ReadInt(...) : _maxParallelToolCalls`，
# T3 造的是 `new AgentLoopConfig { MaxParallelToolCalls = 1/2 }`（无活引用），
# 所以仍从这一行注入。replacement 保留对 `_maxParallelToolCalls` 的读取，
# 免得私有字段变成「赋值但从未使用」触发警告即错误 ⇒ BUILD-FAILED。
CONFIG_PROP = r"""            : _maxParallelToolCalls;"""

MUTATIONS = [
    (
        # ① cap 恒不限 ⇒ 三条都起满，T1/T2/T3 全破。
        "M1 cap 改成不限",
        [(SCHEDULER, CAP_READ,
          r"""        var cap = int.MaxValue;""")],
        [T1, T2, T3],
    ),
    (
        # ② cap 恒为 1 ⇒ T1 凑不齐两条、T3 的 paired agent 只起一条；
        #    T2 本来就 cap=1 ⇒ 绿得有理，按实测收 expected。
        "M2 cap 恒为 1",
        [(SCHEDULER, CAP_READ,
          r"""        var cap = 1;""")],
        [T1, T3],
    ),
    (
        # ③ 池条件放宽一格 ⇒ 每个 cap 都多起一条。
        "M3 池条件放宽成小于等于",
        [(SCHEDULER, POOL_WHILE,
          r"""            while (!aborted && nextToStart < group.Count && inFlight.Count <= cap)""")],
        [T1, T2, T3],
    ),
    (
        # ④ 池条件里撤掉 cap ⇒ 一次把整组都派发出去（宽变异）。
        "M4 池条件撤掉 cap",
        [(SCHEDULER, POOL_WHILE,
          r"""            while (!aborted && nextToStart < group.Count)""")],
        [T1, T2, T3],
    ),
    (
        # ⑤ 结算之后不再补充 ⇒ 初始池跑完就收口，第三条永远不补。
        #    `Until` 有 5 秒上界 ⇒ 判据自己红，不是 TIMEOUT。
        #    ⚠️ 第一轮实测 T2 绿得有理：cap=1 的池子只有一条在飞，
        #    补充格由 T1／T3 的「第三条」独立证明 ⇒ 按实测收 expected。
        "M5 结算后不再补充池子",
        [(SCHEDULER, REPLENISH,
          r"""                // mutation: no replenishment after a call settles""")],
        [T1, T3],
    ),
    (
        # ⑥ 配置对象的 cap 恒返回缺省 10 ⇒ 只打 T3 的注入窗口；
        #    T1/T2 把字面量直接传给调度器，绿得有理。
        "M6 配置 cap 恒为缺省值",
        [(CONFIG, CONFIG_PROP,
          r"""            : _maxParallelToolCalls * 0 + DefaultMaxParallelToolCalls;""")],
        [T3],
    ),
    (
        # ⑦ 配置对象的 cap 恒为 1 ⇒ T3 的 paired agent（cap=2）红。
        # ⚠️ §422：只改「无活引用」分支，`AgentLoopLiveCapTests` 与新调度器判据
        # 都走活引用分支，绿得有理 ⇒ 按实测收 expected，不冒充宽证据。
        "M7 配置 cap 恒为 1",
        [(CONFIG, CONFIG_PROP,
          r"""            : _maxParallelToolCalls * 0 + 1;""")],
        [T3],
    ),
    (
        # ⑧ 补充只在池子排空之后 ⇒ 「结算一条就补下一条」的时机破，
        #    T1／T3 等不到第三条；T2 的池子本来就只有一个槽，绿得有理。
        "M8 补充推迟到池子排空",
        [(SCHEDULER, REPLENISH,
          r"""                if (inFlight.Count == 0)
                {
                    await FillPoolAsync().ConfigureAwait(false);
                }""")],
        [T1, T3],
    ),
]

# ── 第一轮实测的 collateral（逐条点名，不预判） ────────────────────────────
# 第一轮 `RED=8 GREEN=0 OTHER=0`、零 TIMEOUT／BUILD-FAILED；`extra` 全是同因
# 既有落点：
#  · M1／M3／M4 放宽池上限 ⇒ 三条既有判据（abort 后的补充、exclusive 重分类、
#    第一次失败后的排水）同样红。
#  · M2 把 cap 钉成 1 ⇒ 既有 cap=8/2 的模型序、并发、abort 判据一并红。
#  · M6／M7 改配置属性的 getter ⇒ `AgentLoopConfigSchemaTests` 里读
#    `MaxParallelToolCalls` 值的判据同样红。
#  · M5 的 T2 绿得有理 ⇒ 收窄 expected，不改夹具、不改宽 expected 去凑。
_POOL = [
    "StopsNewDispatchesAndDrainsStartedBodiesBeforeSurfacingTheFirstFailure",
    "StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts",
    "StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive",
]
# ⚠️ §422 对齐：`CONFIG_PROP` 现在锚在「无活引用」分支，M6／M7 只改
# `new AgentLoopConfig { MaxParallelToolCalls = … }` 那条路；
# `AgentLoopConfigSchemaTests` 的单元判据走 `Parse` ⇒ 带 `VolatileRef` ⇒ 活分支，
# 对这两条变异**绿得有理**，按实测从 expected 收掉（§198「绿得有理就收窄」）。
# 反过来 `TheLegacyConstructorKeepsItsExplicitConfigAndTheNewOverloadRequiresALoad`
# 用的是显式 `new AgentLoopConfig { MaxParallelToolCalls = 7 }`，逐字打红。
# 另：§422 新增的 `AVolatileBudgetChangeIsSampledByTheNextToolGroup` 连喂三组
# 调度器，任何放宽／钉死 cap 的变异都会红，按 §198 只补不收窄。
_LIVE_BUDGET = "AVolatileBudgetChangeIsSampledByTheNextToolGroup"
_LEGACY = "TheLegacyConstructorKeepsItsExplicitConfigAndTheNewOverloadRequiresALoad"
COLLATERAL = {
    # §423：`ClosesAnEnteredTurnAsBlocked...` 连续两轮不红 ⇒ 从 expected 撤掉，
    # 按标号写进上面的 `base.UNSTABLE`（§252 三重证伪，不收窄其它条目）。
    "M1": list(_POOL) + [
        _LIVE_BUDGET,
    ],
    "M2": _POOL + [
        "CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst",
        "DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving",
        "DoesNotRunAnExclusiveBarrierAfterAParallelGroupAborts",
        "RunsParallelSafeSiblingsConcurrently",
        _LIVE_BUDGET,
        # §427：乱序结算世界的三条判据（cap 钉成 1 会让闸门世界起不来）。
        "PreAndPostExecuteObserveModelOrderWhenSettlementIsReversed",
        "AdditionalContextsKeepModelOrderNotSettlementOrder",
        "BothReleaseOrdersSettleAlikeAndTheNextRequestSeesModelOrder",
    ],
    "M3": list(_POOL) + [_LIVE_BUDGET],
    "M4": list(_POOL) + [_LIVE_BUDGET],
    "M6": [_LEGACY],
    "M7": [
        "ParallelDefaultMatchesTheSharedConstant",
        "TheSameDefaultConstantSurvivesEitherCopyBeingRemoved",
        _LEGACY,
        # §427：同上，配置 cap 恒为 1 的宽变异连带打红三条。
        "PreAndPostExecuteObserveModelOrderWhenSettlementIsReversed",
        "AdditionalContextsKeepModelOrderNotSettlementOrder",
        "BothReleaseOrdersSettleAlikeAndTheNextRequestSeesModelOrder",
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
