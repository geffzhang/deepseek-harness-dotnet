# -*- coding: utf-8 -*-
r"""§320 的变异测试（差异账 `C256`：边界按类型识别、不按品牌 ——
`AgentRegistry.RunWithInitiator` 只把 `Task` 挂进排空，非 `Task` 返回值当场当同步值放掉）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§319 沿用，
本片是第四十四次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片一份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）。8 条变异**全部**落在
`AgentRegistry.cs`。只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源被限定在该工程内（503 条）。

判据名字（新建 `NonTaskInitiatorBoundaryTests.cs`）：
  · T1 SYNC  = ANonTaskBoundaryIsReleasedBeforeItsOwnWorkSettles
  · T2 SHAPE = EveryNonTaskShapeKeepsItsIdentityWhileTheTaskShapeStillDrains
  · T3 NEST  = ANestedNonTaskChildDoesNotHoldTheDrainOpen

⚠️ **选片（§198 第三十七次回头重判，`gap` 逐格复核第九片）**：`C256` 的 `test`
是**空的**，`decision` 写「要收窄这个缺口就在 `RunWithInitiator` 的 `result is Task`
处加分支，但那要先有真实调用方需要它」；§318 的同批候选复核又把它挡成
「`RunWithInitiator` 是私有件、`AgentInitiatorTests` 已有 20 余条边界判据」。
两句都挡错：① 私有只挡直调，挡不住 `WithInitiator<T>`／`WithoutInitiator<T>` 两个
公开泛型入口（T 可以是任何类型）；② 既有 `AgentInitiatorTests.cs` 实为 **12 条**
`[Fact]`，逐格核完只有 `gate.Task`／`Task.CompletedTask`／`async` lambda／同步值
四种形状，`ValueTask`／自定义 awaitable **零命中**。「夹具同族 ≠ 观察点判过」
＋「等第二个消费者」的又一处 ⇒ 按 §198 回头重判它压住的这一族。

⚠️ **探针先于判据（§305）实测**（临时 `_Probe320.cs`，跑完即删、未进 diff）：
A `ValueTask`／B `ValueTask<int>`／C 自定义 awaitable 三档在 gate **未放行**时
`Fiber.DisposeAsync()` 都已结算、`CurrentInitiator()` 抛
`agent initiator scope is disposed`；D `Task` 正对照同一时刻**不**结算、放行后才结算；
E 嵌套（外层 Task／内层 ValueTask）只放行外层即结算；F 嵌套正对照（内外都 Task）
只放行外层仍不结算、两个都放行才结算。

⚠️ **形状差（写明等价物、改钉等价后果、不新增号）**：上游 `isPromise` 认任意
thenable（跨 realm 也认），本仓只认 `Task`；让 `ValueTask` 真被排空要改 `src`
（加分支），这句仍对 ⇒ **`C256` 保持 `gap`**，本片只收口「`test` 空着」的行为
判据欠账。期望值逐字抄生产常量之外的形状，全按探针实测写，不拿 `Task` 的语义
当独立 oracle。

⚠️ **变异落点纪律**：
① 五条变异共用 `RUN_IF` **整段锚点**（`result is Task task` 那一段）——
   `ReleaseInitiatorRun(run);` 这个短锚点在全文件出现 **3 次**，必须整段锚定；
   M1／M2 是同一行的两个互补方向（让 `ValueTask` 被排空 vs 永不释放）。
② 不让「排空永久挂住」变成整轮 TIMEOUT：判据的「已结算」一律用
   `SettledWithin`（`Task.WhenAny` + 1 秒有界窗口），挂住时是 `Assert.True` 当场红。
③ `M6`／`M8` 是「状态读」与「状态写」两个不同落点，方向相同但各自独立可红；
   `M5`／`M7` 会碰既有 12 条同族判据 ⇒ `extra` 按分组如实补 `COLLATERAL`，
   不预判、不改 `expected` 凑绿。
④ 一份 pristine 按工程子目录存，还原后逐字节对齐；`git diff -- src` 0 字节。
⑤ **第一轮 `UNSTABLE` 整表重置为空集**：§316／§317 的教训是「全量 `base.FLAKY`
   会吞掉真红」，§319 已证明「空集 + 原始红单三方对撞」更省一轮且不吞真红。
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
base.STEM = "mut-non-task-initiator-boundary"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 503
base.FLAKY = set(base.FLAKY)

REGISTRY = "AgentRegistry.cs"
base.FILES = {
    REGISTRY: base.SOURCES["Dsh.AgentLoop"] / REGISTRY,
}

T1 = "ANonTaskBoundaryIsReleasedBeforeItsOwnWorkSettles"
T2 = "EveryNonTaskShapeKeepsItsIdentityWhileTheTaskShapeStillDrains"
T3 = "ANestedNonTaskChildDoesNotHoldTheDrainOpen"

# ── 片段（整段锚定；`--check` 先验唯一） ────────────────────────────────────

RUN_IF = r"""        if (result is Task task)
        {
            // **不 await、不包装。**只挂一个观察者：完成（成功或失败都算）就放掉这次边界。
            // ExecuteSynchronously 让"已经完成的任务"当场结算，与上游挂 then 的时机一致
            // （两者都在 RunWithInitiator 返回前后，都不改变返回值本身）。
            _ = task.ContinueWith(
                _ => ReleaseInitiatorRun(run),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        else
        {
            ReleaseInitiatorRun(run);
        }"""

TASK_ARM = r"""        if (result is Task task)
        {
            // **不 await、不包装。**只挂一个观察者：完成（成功或失败都算）就放掉这次边界。
            // ExecuteSynchronously 让"已经完成的任务"当场结算，与上游挂 then 的时机一致
            // （两者都在 RunWithInitiator 返回前后，都不改变返回值本身）。
            _ = task.ContinueWith(
                _ => ReleaseInitiatorRun(run),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }"""

RESTORE = r"""            _runs.Value = previousRun;
            _initiators.Value = previousAgent;"""

ASSERT_READABLE = r"""    private void AssertInitiatorsReadable()
    {
        if (_state == InitiatorScopeState.Disposed)
        {
            throw new InvalidOperationException(DisposedInitiatorMessage);
        }
    }"""

DISPOSE_END = r"""        _state = InitiatorScopeState.Disposed;
    }"""

DRAIN_BLOCK = r"""        if (Volatile.Read(ref _activeRuns) != 0)
        {
            Task drain;
            lock (_gate)
            {
                _drain ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                drain = _drain.Task;
            }

            await drain.ConfigureAwait(false);
        }

        _state = InitiatorScopeState.Disposed;"""

WATCH = r"""            _ = value.ContinueWith(
                _ => ReleaseInitiatorRun(run),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);"""


def with_extra_arm(condition, expression, keep_plain_else):
    """在 TASK_ARM 后面拼一条 `else if`，避免五条变异各自重复整段注释。"""
    arm = ""
    if condition is not None:
        arm = (
            "        else if (" + condition + ")\n"
            "        {\n"
            + WATCH.replace("value.ContinueWith", expression + ".ContinueWith")
            + "\n"
            "        }\n"
        )
    tail = ""
    if keep_plain_else:
        tail = (
            "        else\n"
            "        {\n"
            "            ReleaseInitiatorRun(run);\n"
            "        }"
        )
    else:
        tail = (
            "        else if (result is not ValueTask)\n"
            "        {\n"
            "            ReleaseInitiatorRun(run);\n"
            "        }"
        )
    return TASK_ARM + "\n" + arm + tail


MUTATIONS = [
    (
        # ① 消除能力缺口方向：给 ValueTask 也挂排空 ⇒ 三档里只有这一档翻转。
        "M1 让 ValueTask 也被排空",
        [(REGISTRY, RUN_IF,
          with_extra_arm("result is ValueTask valueTask", "valueTask.AsTask()", True))],
        [T1, T2, T3],
    ),
    (
        # ② 与 M1 同一行的互补方向：ValueTask 永不释放 ⇒ 排空计数不归零。
        "M2 让 ValueTask 永不释放",
        [(REGISTRY, RUN_IF,
          TASK_ARM + "\n" +
          "        else if (result is not ValueTask)\n"
          "        {\n"
          "            ReleaseInitiatorRun(run);\n"
          "        }")],
        [T1, T2, T3],
    ),
    (
        # ③ 只让 ValueTask<int> 被排空 ⇒ T2 四档逐位数组里只有第二格翻。
        "M3 只让 ValueTask<int> 被排空",
        [(REGISTRY, RUN_IF,
          with_extra_arm("result is ValueTask<int> typed", "typed.AsTask()", True))],
        [T2],
    ),
    (
        # ④ 单边界 Parent 恒为 null ⇒ 无落差；嵌套时释放父 run 而不是自己 ⇒ T3 挂住。
        "M4 释放父 run 而不是自己",
        [(REGISTRY, RUN_IF,
          TASK_ARM + "\n" +
          "        else\n"
          "        {\n"
          "            ReleaseInitiatorRun(run.Parent ?? run);\n"
          "        }")],
        [T3],
    ),
    (
        # ⑤ ⚠️ **两次换落点（§315 先例）**。首版 `result is Task task && task.IsCompleted`
        #    让所有未完成 Task 当场释放；第二版让 `DisposeInitiatorsCoreAsync` 不再
        #    `await drain`。两版都改到「dispose 是否挂住」这条全局时序 ⇒
        #    既有 12 条里靠 `SettleAsync() + Assert.False(disposal.IsCompleted)` 判
        #    「挂住」的判据进入 Yield 竞态，a/b/c 与 d/e/f 各三轮红单互不相同，
        #    连本片 T3 都偶发 `missed` ⇒ 永远收不干净。
        #    **第三版彻底不碰 Task 分支与排空闸门**：只让 `ValueTask` 与
        #    `ValueTask<int>` 在 `else` 分支里都不释放，`CustomAwaitable`／同步值／
        #    `Task` 三档行为逐字不变 ⇒ 既有 12 条一条都不该红。
        #    与 M3（`ValueTask<int>` 被排空）构成**同一档的两个互补方向**；
        #    与 M2（只有 `ValueTask` 不释放）在 T2 的逐位数组上形状不同
        #    （M2 `[false,true,true,false]` vs 本条 `[false,false,true,false]`）。
        #    ⚠️ 全靠 `SettledWithin` 的 1 秒有界窗口判「挂住」，不依赖 Yield 时序。
        #    ⚠️ **旧红单不搬**：`COLLATERAL["M5"]`／`UNSTABLE["M5"]` 一并清空。
        "M5 两个 ValueTask 形态都不释放",
        [(REGISTRY, RUN_IF,
          TASK_ARM + "\n" +
          "        else if (result is ValueTask or ValueTask<int>)\n"
          "        {\n"
          "            _ = result;\n"
          "        }\n"
          "        else\n"
          "        {\n"
          "            ReleaseInitiatorRun(run);\n"
          "        }")],
        [T1, T2, T3],
    ),
    (
        # ⑥ 读守卫改成只在 Closing 抛 ⇒ disposed 之后读不抛。
        "M6 读守卫判错状态",
        [(REGISTRY, ASSERT_READABLE,
          ASSERT_READABLE.replace(
              "_state == InitiatorScopeState.Disposed",
              "_state == InitiatorScopeState.Closing"))],
        [T1, T2],
    ),
    (
        # ⑦ finally 把发起者还原成内层主体 ⇒ operation() 返回后 CurrentInitiator() 非空。
        "M7 同步段把发起者还原成内层主体",
        [(REGISTRY, RESTORE,
          r"""            _runs.Value = previousRun;
            _initiators.Value = agent;""")],
        [T1, T2],
    ),
    (
        # ⑧ 与 M6 不同落点：排空结束时写错状态 ⇒ 状态读永远不认 Disposed。
        "M8 排空结束写错状态",
        [(REGISTRY, DISPOSE_END,
          r"""        _state = InitiatorScopeState.Closing;
    }""")],
        [T1, T2],
    ),
]

# ── 实测的 collateral（第一轮按实测逐条点名补，不预判） ────────────────────
# 第一轮 `mut320a.log`：`RED=8 GREEN=0 OTHER=0`、5 PROBLEM(S)。
# `_gen320_collateral.py` 拿 8 份原始 `-M*.txt` 的 `[FAIL]` 名单与逐变异行
# `failed`、VERDICT TABLE 两处 `extra` 三方逐位对撞：8/8 一致、
# `hidden true-red = {}` ⇒ 没有被 `UNSTABLE`／`FLAKY` 吞掉的真红。
# ⚠️ **M5 首轮 `missed=[T2]` 不收 expected，改判据**：T2 第 4 档原先用
#    `await SettleAsync(); Assert.False(disposal.IsCompleted)` 判「挂住」，
#    靠 8 次 `Task.Yield()` 的偶然时序；M5 让未完成的 Task 当场释放后，
#    这一档有时还没来得及完成就判了 false ⇒ 假绿。按 §198「有界等待要真有界」
#    改成与前三档同一口径的 `settled.Add(await SettledWithin(disposal))`，
#    M5 下这一格稳定翻成 true ⇒ T2 稳定红；**不改 expected 凑绿**。
# ⚠️ **M4／M5／M6／M7／M8 的 `extra` 全是既有 `AgentInitiatorTests` 判据**，
#    按分组边界各自点名补进 `COLLATERAL`（同名跨分组两处都补、不合并）：
#    M4 1／M5 3／M6 6／M7 5／M8 6 ⇒ 首轮合计 21 条；M5 那一组随后因
#    **整条换落点**清空重收（见下），其余 6 组共 **18 条**保持不变；
#    M1／M2／M3 全空。
COLLATERAL = {
    "M1": [],
    "M2": [],
    "M3": [],
    "M4": [
        "RestoresNestedAndExplicitlyClearedBoundaries",
    ],
    "M5": [],
    "M6": [
        "DoesNotSelfDeadlockWhenABoundaryReturnsServiceDisposal",
        "DoesNotSelfDeadlockWhenNestedBoundariesReturnAncestorDisposal",
        "ExcludesAnAsynchronousTeardownInitiatorWhileDrainingUnrelatedBoundaries",
        "HoldsDisposalUntilAPendingBoundarySettlesWithoutReplacingIt",
        "StopsNewBoundariesDrainsActiveTasksAndInvalidatesRetainedReferences",
        "TracksBoundariesThatSettleOnAnotherThread",
    ],
    "M7": [
        "IsolatesOverlappingInitiators",
        "PreservesExactSynchronousAndTaskReturnIdentitiesAcrossAwait",
        "RestoresNestedAndExplicitlyClearedBoundaries",
        "RestoresTheParentAfterSynchronousThrowsAndRejectedOperations",
        "StopsNewBoundariesDrainsActiveTasksAndInvalidatesRetainedReferences",
    ],
    "M8": [
        "DoesNotSelfDeadlockWhenABoundaryReturnsServiceDisposal",
        "DoesNotSelfDeadlockWhenNestedBoundariesReturnAncestorDisposal",
        "ExcludesAnAsynchronousTeardownInitiatorWhileDrainingUnrelatedBoundaries",
        "HoldsDisposalUntilAPendingBoundarySettlesWithoutReplacingIt",
        "StopsNewBoundariesDrainsActiveTasksAndInvalidatesRetainedReferences",
        "TracksBoundariesThatSettleOnAnotherThread",
    ],
}

# ⚠️ **M5 首版已整条换落点**（§315 先例，旧红单不搬）：
#    `mut320a.log`／`mut320b.log`／`mut320c.log` 三轮的 M5 红单互不相同
#    （`ReleasesASettledBoundaryExactlyOnce` 4 次里 2 红 2 不红，
#    c 轮又冒 `DoesNotSelfDeadlockWhenNestedBoundariesReturnAncestorDisposal`／
#    `HoldsDisposalUntilAPendingBoundarySettlesWithoutReplacingIt`），
#    pristine 30 个 `.cs` 逐字节一致、`git diff -- src` 0 字节 ⇒ 竞态来自
#    「未完成 Task 是否释放」这个**宽判定**让既有判据的 `SettleAsync()` 窗口失效。
#    第二版（排空闸门）的 `mut320d/e/f.log` 三轮红单**仍然互不相同**
#    （d 3 条既有判据、e 多 1 条、f 又少 2 条且本片 T3 偶发 missed）⇒
#    判定「凡改 dispose 时序的变异都会把既有判据推进竞态」，按 §315
#    **第三次换落点**：只让 `ValueTask`／`ValueTask<int>` 都不释放，
#    不碰 Task 分支、不碰排空闸门 ⇒ `COLLATERAL["M5"]`／`UNSTABLE["M5"]`
#    一并清空，三版旧红单都不搬。最终 `COLLATERAL` **18 条**
#    （M4 1／M6 6／M7 5／M8 6），`UNSTABLE` 全空集；
#    §252 三重证伪与三轮竞态日志（`mut320m5a/b.log`／`mut320d/e/f.log`）
#    作为「旧落点不可用」的留证保留，不借过滤掩盖任何真红。
_UNSTABLE_ONLY = {
    "M1": [],
    "M2": [],
    "M3": [],
    "M4": [],
    "M5": [],
    "M6": [],
    "M7": [],
    "M8": [],
}

base.UNSTABLE = {
    f"M{i}": set(_UNSTABLE_ONLY.get(f"M{i}", []))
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
