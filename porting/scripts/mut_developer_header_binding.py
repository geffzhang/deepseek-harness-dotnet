r"""§282 的变异测试（上游 `packages/core/session/tests/developer-header.spec.ts`
的 `describe('developer request-header references')` `:23`／`:49`／`:99`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§281／本片
沿用的第六次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片只在 `src/Dsh.Session` 一份 pristine（27 个 `.cs`）里**，改到五个源文件：
`SessionEventValidation.cs`／`SurfaceFold.cs`／`Session.cs`／
`SessionForkSeed.cs`／`SessionEventSnapshot.cs`。只跑 `Dsh.Session.Tests.exe` ⇒
`extra` 来源被限定在该工程内。

判据名字：
  · T1 BINDING = ADeveloperHeaderBindingSurvivesChangeReplaceRestoreAndFork   (`:23`)
  · T2 REFUSE  = AppendRefusesAHeaderReferenceThatIsNotAnEarlierRequestHeader  (`:49`)
  · T3 IMPORT  = TheSameBindingCheckAppliesToImportedEventsAndFullLogFolds     (`:99`)

⚠️ 第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、不改宽 `expected` 去凑、
不删变异；`expected` 的绿／红一律按实测收。第一轮 `RED=8 GREEN=0`、零
`missed`、两组同因 `extra` ⇒ 只按实测点名补 3 条 `COLLATERAL`，无需换落点。
⚠️ **四层自愈沿用 §261–§281**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次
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
base.STEM = "mut-developer-header-binding"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {"Dsh.Session": REPO / "src" / "Dsh.Session"}
base.TEST = REPO / "test" / "Dsh.Session.Tests" / "Dsh.Session.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.Session.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Session.Tests.exe"
base.TOTAL_FLOOR = 341
base.UNSTABLE = {}
base.FLAKY = set(base.FLAKY) | {
    "AThrowingStepEndObserverCannotInterruptErrorFinalization",
    "CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch",
}

VALIDATION = "SessionEventValidation.cs"
FOLD = "SurfaceFold.cs"
SESSION = "Session.cs"
FORK = "SessionForkSeed.cs"
SNAPSHOT = "SessionEventSnapshot.cs"
base.FILES = {
    VALIDATION: base.SOURCES["Dsh.Session"] / VALIDATION,
    FOLD: base.SOURCES["Dsh.Session"] / FOLD,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
    FORK: base.SOURCES["Dsh.Session"] / FORK,
    SNAPSHOT: base.SOURCES["Dsh.Session"] / SNAPSHOT,
}

T1 = "ADeveloperHeaderBindingSurvivesChangeReplaceRestoreAndFork"
T2 = "AppendRefusesAHeaderReferenceThatIsNotAnEarlierRequestHeader"
T3 = "TheSameBindingCheckAppliesToImportedEventsAndFullLogFolds"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# `AssertDeveloperHeader` 里「绑定来自 headerSeq」的那一行（唯一）。
BINDING_INDEX = r"""        var index = headerSeq.Value - baseSeq.Value;"""

# `PlanEvent` 里调用绑定检查的那一行（唯一）。
PLAN_CHECK = r"""        SessionEventValidation.AssertDeveloperHeader(evt, events, baseSeq);"""

# `AppendCore` 的提交调用（唯一）。
COMMIT_CALL = r"""            Commit(snapshot, publication);
            return snapshot;"""

# 构造期 seed 循环的校验门（唯一；`Commit` 里那行缩进不同）。
SEED_VALIDATE = r"""                    _surfaceManager.ValidateNext(snapshot);"""

# seed 循环「restore 就地采纳」的三元（唯一）。
SEED_ADOPT = r"""                var snapshot = restore
                    ? seed[index]
                    : SessionEventSnapshot.Capture(seed[index], $"seed event at index {index}");"""

# seed 校验抛错的包装（唯一；`InnerException` 是判据）。
SEED_WRAP = r"""                catch (InvalidOperationException error)
                {
                    throw new InvalidOperationException(
                        $"invalid seed event at index {index}: {error.Message}", error);
                }"""

# fork 前缀逐条复制（唯一）。
FORK_COPY = r"""            prefix.Add(events[index]);"""

# `SessionEventSnapshot.Capture` 的 developer 臂（唯一）。
DEVELOPER_CAPTURE = r"""            DeveloperMessageEvent developer => developer with
            {
                Message = (DeveloperMessage)developer.Message.Detach(),
                SourceEventSeqs = CopySeqList(developer.SourceEventSeqs),
            },"""

MUTATIONS = [
    (
        # ① 绑定不看 headerSeq、改取紧邻前一条 ⇒ T1 取到第二条头（`other` 找不到）、
        #    T2 三个引用都放行、T3 两个入口都不抛。⚠️ 宽变异，按实测收 expected。
        "M1 绑定索引改成紧邻前一条",
        [(VALIDATION, BINDING_INDEX,
          r"""        var index = evt.Seq.Value - 1 - baseSeq.Value;""")],
        [T1, T2, T3],
    ),
    (
        # ② `PlanEvent` 里撤掉绑定检查 ⇒ append 与整份折叠两个入口都不再判。
        "M2 PlanEvent 撤掉绑定检查",
        [(FOLD, PLAN_CHECK,
          r"""        _ = baseSeq;""")],
        [T2, T3],
    ),
    (
        # ③ append 校验抛错时仍把候选落进日志 ⇒ 「拒了不改日志／seq」这半格破。
        #    合法 append 完全不走 catch，判别性窄。
        "M3 被拒的 append 仍落盘",
        [(SESSION, COMMIT_CALL,
          r"""            try
            {
                Commit(snapshot, publication);
            }
            catch (InvalidOperationException)
            {
                _log.Add(snapshot);
                throw;
            }

            return snapshot;""")],
        [T2],
    ),
    (
        # ④ 构造期 seed 循环跳过校验 ⇒ 导入的坏 developer 消息不再被拒。
        "M4 seed 循环跳过校验门",
        [(SESSION, SEED_VALIDATE,
          r"""                    _ = snapshot;""")],
        [T3],
    ),
    (
        # ⑤ fork 前缀跳过 developer 消息 ⇒ 副本的序号不再连续、替换消息读不回来。
        "M5 fork 前缀跳过 developer 消息",
        [(FORK, FORK_COPY,
          r"""            if (events[index] is not DeveloperMessageEvent)
            {
                prefix.Add(events[index]);
            }""")],
        [T1],
    ),
    (
        # ⑥ 脱钩时把 HeaderSeq 丢掉 ⇒ 提交前校验在 snapshot 上炸，三条都破。
        #    ⚠️ `Capture` 被 append 与 seed 循环共用 ⇒ 对称变异，按实测收。
        "M6 脱钩丢掉 HeaderSeq",
        [(SNAPSHOT, DEVELOPER_CAPTURE,
          r"""            DeveloperMessageEvent developer => developer with
            {
                Message = (DeveloperMessage)developer.Message.Detach(),
                SourceEventSeqs = CopySeqList(developer.SourceEventSeqs),
                HeaderSeq = null,
            },""")],
        [T1, T2, T3],
    ),
    (
        # ⑦ restore 采纳的 seed 把 HeaderSeq 抹掉 ⇒ `FromRestore` 的绑定保真破。
        #    非 restore 的 `Session.Create` 不受影响 ⇒ 只打 T1。
        "M7 restore 采纳丢掉绑定",
        [(SESSION, SEED_ADOPT,
          r"""                var snapshot = restore
                    ? seed[index] is DeveloperMessageEvent dev
                        ? dev with { HeaderSeq = null }
                        : seed[index]
                    : SessionEventSnapshot.Capture(seed[index], $"seed event at index {index}");""")],
        [T1],
    ),
    (
        # ⑧ seed 抛错不再带 InnerException ⇒ 「两个入口同一句错误」这半格破。
        "M8 seed 抛错丢掉内层原因",
        [(SESSION, SEED_WRAP,
          r"""                catch (InvalidOperationException error)
                {
                    throw new InvalidOperationException(
                        $"invalid seed event at index {index}: {error.Message}");
                }""")],
        [T3],
    ),
]

# ── 第一轮实测的 collateral（逐条点名，不预判） ────────────────────────────
# 第一轮 `RED=8 GREEN=0 OTHER=0`、零 `missed`；只有两组 `extra`，都是同因既有落点：
#  · M3 在 `AppendCore` 的提交抛错时仍落盘 ⇒ 两条「internal/dispatch 否决候选
#    不落盘」的既有判据同样会红（判据面是同一格「被拒不改日志」）。
#  · M4 撤掉构造期 seed 循环的 `ValidateNext` ⇒ 既有「seed 无效表面转换要抛并
#    点名 index」的判据同样会红（判据面是同一格「seed 校验得抛」）。
COLLATERAL = {
    "M3": [
        "Append_ResolvesTheEventDispatchBeforeCommit",
        "Append_VetoesTheCandidateWhenInternalDispatchThrows",
    ],
    "M4": ["Seed_RejectsAnInvalidSurfaceTransition_WithTheIndexInTheMessage"],
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))

base.MUTATIONS = MUTATIONS
base.COLLATERAL = COLLATERAL


if __name__ == "__main__":
    if base.CHECK_ONLY:
        sys.exit(base.check_fragments())
    sys.exit(base.main())
