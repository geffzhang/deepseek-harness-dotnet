# -*- coding: utf-8 -*-
r"""§313 的变异测试（差异账 `C324`：`run_code` 桥把被收住的失败记进注册表日志，
而不是让无人观察的异常冒到进程级）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§312 沿用，
本片是第三十七次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片一份 pristine**：`src/Dsh.Tools`（35 个顶层 `.cs`），
8 条变异落在 `ToolRuntime.cs`／`PtcRunBridge.cs`。
只跑 `Dsh.Tools.Tests.exe` ⇒ `extra` 来源被限定在该工程内。

判据名字（新建 `RunCodeFailureLogObservationTests.cs`）：
  · T1 ONE    = AThrowingDispatchLogListenerLeavesOneErrorInTheRegistryLog
  · T2 EACH   = EachFailedDispatchListenerGetsItsOwnLogEntryWhileHealthyRunsStaySilent
  · T3 SETTLE = ASettleRecordFailureIsReportedAsADistinctErrorWithTheRunStillSucceeding

⚠️ **本片补上 `C324` 的 `decision` 自承「这一面目前没有判据」的那一格**：
旧理由「`MountedAsync` 没有可记录的日志接缝」被公开
`LoggerService.Errors`／`AddSink(ILogSink)`／`LogEntry` 证伪。
既有 `AThrowingListenerFallsBackToTheSettledContent`（单元）与
`ContainsAThrowingDispatchLogListener`（真入口）都**不读日志**。

⚠️ **`WatchAsync` 的 flight 分支在本仓当前装配下不可达**
（`DispatchExecutionAsync` 的 `try/catch` 全兜成 `DispatchOutcome`），
故 8 条变异全部落在同一条桥上**可达**的两条日志路径：
`ShapeDispatchLogAsync` 的 listener-failed 与 `DrainAsync` 的 settle-record-failed。

⚠️ 第一轮 `COLLATERAL` 留空起跑，按 `mut313a.log` 实测逐条点名补了
4 条（M3 2／M5 2，全是既有判据），其中 1 条按 §252 三重证伪判为偶发族
移出（`mut313m5.log` 单变异串行复跑），最终收 **3** 条；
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
base.STEM = "mut-run-code-failure-log-observation"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.Tools": REPO / "src" / "Dsh.Tools",
}
base.TEST = REPO / "test" / "Dsh.Tools.Tests" / "Dsh.Tools.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.Tools.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe"
base.TOTAL_FLOOR = 364
base.FLAKY = set(base.FLAKY)

RUNTIME = "ToolRuntime.cs"
BRIDGE = "PtcRunBridge.cs"
base.FILES = {
    RUNTIME: base.SOURCES["Dsh.Tools"] / RUNTIME,
    BRIDGE: base.SOURCES["Dsh.Tools"] / BRIDGE,
}

T1 = "AThrowingDispatchLogListenerLeavesOneErrorInTheRegistryLog"
T2 = "EachFailedDispatchListenerGetsItsOwnLogEntryWhileHealthyRunsStaySilent"
T3 = "ASettleRecordFailureIsReportedAsADistinctErrorWithTheRunStillSucceeding"

# ── 片段（整段锚定，避免短锚点多处命中） ──────────────────────────────────

# `ShapeDispatchLogAsync` 的 catch：坏监听器 ⇒ 记一条日志 + 原内容落盘。
LISTENER_CATCH = r"""        catch (Exception error)
        {
            _ctx.Logger.Error(new InvalidOperationException(
                $"tool \"{dispatch.Name}\" ({dispatch.SubCallId}): tools/ptc-dispatch-log listener failed: {error.Message}; logging the original settled content",
                error));

            return dispatch.Content;
        }"""

LISTENER_MESSAGE = r"""                $"tool \"{dispatch.Name}\" ({dispatch.SubCallId}): tools/ptc-dispatch-log listener failed: {error.Message}; logging the original settled content",
                error));"""

LISTENER_FALLBACK = r"""            return dispatch.Content;
        }
    }

    /// <summary>
    /// 算出一次 `run_code` 该在哪个目录里跑"""

# `DrainAsync` 的 catch：settle 记录失败 ⇒ 记另一条不同文案的日志。
DRAIN_CATCH = r"""            catch (Exception error)
            {
                // 上游 `Promise.allSettled`：这里只负责"等完"，不负责传话。
                _ctx.Logger.Error(new InvalidOperationException(
                    $"run_code settle record failed: {error.Message}", error));
            }"""

DRAIN_MESSAGE = r"""                _ctx.Logger.Error(new InvalidOperationException(
                    $"run_code settle record failed: {error.Message}", error));"""

# `TrackLogWork`：把待写记录留在池子里，`DrainAsync` 才等得到它。
TRACK_ADD = r"""    private void TrackLogWork(Task task)
    {
        _logWork.Add(task);
        _ = task.ContinueWith("""

# `BlockJson` 的守门员：没有日志编码的块要抛，异常才进得到 drain 的 catch。
BLOCK_DEFAULT = r"""        _ => throw new InvalidOperationException(
            $"content block type \"{block.Type}\" has no log encoding"),
    };"""

MUTATIONS = [
    (
        # ① 坏监听器不再记日志 ⇒ T1／T2 都拿不到那一条。
        "M1 坏监听器失败不再记日志",
        [(RUNTIME, LISTENER_CATCH,
          r"""        catch (Exception error)
        {
            _ = error;

            return dispatch.Content;
        }""")],
        [T1, T2],
    ),
    (
        # ② 文案改错（只动末尾那句）⇒ 逐字断言红。
        "M2 坏监听器日志文案写错",
        [(RUNTIME, LISTENER_MESSAGE,
          r"""                $"tool \"{dispatch.Name}\" ({dispatch.SubCallId}): tools/ptc-dispatch-log listener failed: {error.Message}; logging nothing",
                error));""")],
        [T1, T2],
    ),
    (
        # ③ 收敛时不再退回原内容 ⇒ 落盘的那一份被改掉（T1 的内容断言）。
        "M3 坏监听器不再退回原内容",
        [(RUNTIME, LISTENER_FALLBACK,
          r"""            return [];
        }
    }

    /// <summary>
    /// 算出一次 `run_code` 该在哪个目录里跑""")],
        [T1],
    ),
    (
        # ④ 包装异常丢掉 inner ⇒ 「原始异常是谁」这条读不到。
        "M4 坏监听器日志丢掉原始异常",
        [(RUNTIME, LISTENER_MESSAGE,
          r"""                $"tool \"{dispatch.Name}\" ({dispatch.SubCallId}): tools/ptc-dispatch-log listener failed: {error.Message}; logging the original settled content"));""")],
        [T1, T2],
    ),
    (
        # ⑤ 待写记录不入池 ⇒ `DrainAsync` 等不到它 ⇒ settle 日志不会出现。
        "M5 待写记录不再入池",
        [(BRIDGE, TRACK_ADD,
          r"""    private void TrackLogWork(Task task)
    {
        _ = task.ContinueWith(""")],
        [T3],
    ),
    (
        # ⑥ settle 失败不再记日志 ⇒ T3 的「另一条日志」消失。
        "M6 settle 记录失败不再记日志",
        [(BRIDGE, DRAIN_CATCH,
          r"""            catch (Exception error)
            {
                // 上游 `Promise.allSettled`：这里只负责"等完"，不负责传话。
                _ = error;
            }""")],
        [T3],
    ),
    (
        # ⑦ settle 日志文案写错 ⇒ 与 T1 的区分和逐字断言一起红。
        "M7 settle 日志文案写错",
        [(BRIDGE, DRAIN_MESSAGE,
          r"""                _ctx.Logger.Error(new InvalidOperationException(
                    $"run_code settle record swallowed: {error.Message}", error));""")],
        [T3],
    ),
    (
        # ⑧ 没有日志编码的块不再抛 ⇒ 记录照常落盘、零日志。
        "M8 未知内容块不再拒绝落盘",
        [(BRIDGE, BLOCK_DEFAULT,
          r"""        _ => Obj(("type", block.Type)),
    };""")],
        [T3],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# 第一轮 `mut313a.log`：`RED=8 GREEN=0 OTHER=0`，M1–M8 **8 条全红、
# 8 条 `missed=[]`**（没有删了绿／BUILD-FAILED／TIMEOUT）；两组同因 `extra`
# 共 **4** 条，逐变异行与 VERDICT TABLE 两处 `extra` 由 `ast.literal_eval`
# 解析后逐位对撞一致（`_gen313_collateral.py`）。
# ⚠️ 两组 extra 全部是**既有判据**、不是本片 T1–T3 ⇒ 按 §303 先例
# 进 `COLLATERAL`，零 `missed` ⇒ 8 条 expected 一条都不收窄。
# ⚠️ 偶发族（§252 三重证伪）：M5 的
# `DispatchesTheThirdCallWhenThePendingLogBoundAllowsIt` 首轮红、
# 确认轮 `mut313b.log` 偶发绿、单变异串行复跑 `mut313m5.log` 又红；
# BASELINE／RESTORE 各 `364 / 0 / 0`、两整轮不一致、一次进程内串行复跑
# ⇒ 从 `COLLATERAL["M5"]` **精确删除该条**、放进 `_FLAKY_NAMES`，
# 差集放回 `UNSTABLE["M5"]`，不冒充判别性证据（§305／§309／§312 先例）。
# 最终 `COLLATERAL` 收 **3** 条
# （M1 0／M2 0／M3 2／M4 0／M5 1／M6 0／M7 0／M8 0）。
# M3（不再退回原内容）红的是 `AThrowingListenerFallsBackToTheSettledContent`
# 与 `ContainsAThrowingDispatchLogListener`；M5（待写记录不入池）红的是
# `RunCodeBackpressureTests` 的两条 —— 都是同一条链上的既有观察点。
# ⚠️ M1／M2／M4／M6／M7／M8 六条零 collateral 是最窄证据：
# M1「不记日志」与 M2「文案写错」是同一 catch 两个方向的互补改写，
# M6「不记 settle 日志」与 M7「settle 文案写错」同款；
# M8（`BlockJson` default 臂不抛）只碰 T3。
# ⚠️ `UNSTABLE` 从第一轮起按标号与 `COLLATERAL` 做差集。
COLLATERAL = {
    'M1': [
    ],
    'M2': [
    ],
    'M3': [
        'AThrowingListenerFallsBackToTheSettledContent',
        'ContainsAThrowingDispatchLogListener',
    ],
    'M4': [
    ],
    'M5': [
        'BoundsPendingLogWritesWithoutWithholdingSettledValuesFromTheProgram',
    ],
    'M6': [
    ],
    'M7': [
    ],
    'M8': [
    ],
}

_FLAKY_NAMES = set(base.FLAKY) | {
    # §252 偶发族：首轮红、确认轮偶发绿、单变异串行复跑 `mut313m5.log` 又红
    # ⇒ 从 COLLATERAL["M5"] 删除、差集放回 UNSTABLE["M5"]（不冒充判别性证据）。
    "DispatchesTheThirdCallWhenThePendingLogBoundAllowsIt",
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
