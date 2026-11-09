# -*- coding: utf-8 -*-
r"""§312 的变异测试（上游 `packages/core/agent-loop/tests/config-session-id.spec.ts`
的 `identity-nests the deferred resume fiber under its labeled owner effect` `:381`，
差异账 `C363`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§311 沿用，
本片是第三十六次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨两份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）与
`src/Dsh.Session`（27 个 `.cs`），共 57 个文件；
8 条变异全落在 `AgentLoop.cs`。只跑 `Dsh.AgentLoop.Tests.exe`。

判据名字（新建 `DeferredResumeFiberOwnershipTests.cs`）：
  · T1 REGISTER = ADeferredResumeRegistersItsOwnNamedChildFiber
  · T2 RETIRE   = DisposingTheLoopRetiresTheDeferredResumeChildFiber
  · T3 BOTH     = ALiveLoopStillRunsTheDeferredResumeWhenTheBackendArrivesLate

⚠️ **本片补上 `C363` 退让判据缺的牙齿**：既有
`DisposingTheLoopTearsDownTheDeferredResumeBeforeTheBackendArrives` 只判
「拆后 `agents.List()` 为空」（被所有权闸门兜住，`decision` 自承变异下是绿的），
且没有成功路径正对照。本片用<b>公开</b> `RegistryService.Values()` 与
`PluginRuntime.Fibers` 钉「子 fiber 登记／拆解」，再加「没拆的工厂真的跑过
恢复」的双向正对照。

⚠️ 第一轮 `COLLATERAL` 留空，按实测逐条点名补，不预判、
不改宽 `expected` 去凑、不补夹具、不删变异。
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
base.STEM = "mut-deferred-resume-fiber-ownership"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 488
base.FLAKY = set(base.FLAKY)

LOOP = "AgentLoop.cs"
base.FILES = {
    LOOP: base.SOURCES["Dsh.AgentLoop"] / LOOP,
}

T1 = "ADeferredResumeRegistersItsOwnNamedChildFiber"
T2 = "DisposingTheLoopRetiresTheDeferredResumeChildFiber"
T3 = "ALiveLoopStillRunsTheDeferredResumeWhenTheBackendArrivesLate"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# `DisposeAsync` 先拆延后恢复那几条（子 fiber 随之卸下）。
DISPOSE_LOOP = r"""        for (var index = _resumeEffects.Count - 1; index >= 0; index--)
        {
            await _resumeEffects[index].DisposeAsync().ConfigureAwait(false);
        }"""

# `Context.Inject` 的显示名（成为 `PluginRuntime.Name`）。
INJECT_NAME = r"""                            return Effect.None.Instance;
                        },
                        $"agentLoop.resume({agent.ConfigId})");"""

# `ownerCtx.Effect` 的标签（挂在调用方 fiber 上）。
EFFECT_LABEL = r"""                },
                $"agentLoop.resume({agent.ConfigId})"));
        }
    }"""

# 配置驱动的延后恢复：`try` 里冷读 + 恢复。
RESUME_BODY = r"""            var persistence = childCtx.Get<SessionPersistence>(SessionPersistence.ServiceName)!;
            _ = await ResumeWithAsync(ownerCtx, persistence, new ResumeAgentOptions
            {
                ResumeSessionId = resumeId,
                AgentOptions = agent.Options,
            }).ConfigureAwait(false);"""

# 被咽下的失败要报给按身份绑定的消费者。
REPORT = r"""            _startupReporter.Report(agent.ConfigId, ConfiguredStartupAction.Resume, resumeId, error);"""

# 配置里那条 `resumeSessionId`。
RESUME_ID = r"""            var resumeId = agent.ResumeSessionId.Value;"""

# 整段「登记 + Inject」：M8 用它做最宽的「什么都没登记」对照。
REGISTER_BLOCK = r"""            var resumeId = agent.ResumeSessionId.Value;
            _resumeEffects.Add(_ctx.Effect(
                () =>
                {
                    var fiber = _ctx.Inject(
                        new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            [SessionPersistence.ServiceName] = null,
                        },
                        (childCtx, _) =>
                        {
                            // 上游 `void this.resumeWith(...).catch(...)`：不等、不抛。
                            _ = ResumeConfiguredQuietlyAsync(_ctx, childCtx, agent, resumeId);
                            return Effect.None.Instance;
                        },
                        $"agentLoop.resume({agent.ConfigId})");

                    return new Effect.Disposer(() => new ValueTask(fiber.DisposeAsync()));
                },
                $"agentLoop.resume({agent.ConfigId})"));"""

MUTATIONS = [
    (
        # ① 拆解时不再销毁 `_resumeEffects` ⇒ 子 fiber 存活、runtime 不消失，
        #    拆后后端到还会报告。**最窄的「拆解」证据**。
        "M1 拆解时不销毁延后恢复 effect",
        [(LOOP, DISPOSE_LOOP,
          r"""        _ = _resumeEffects;""")],
        [T2, T3],
    ),
    (
        # ② Inject 的显示名写错 ⇒ 具名 runtime 找不到，三条全红。
        "M2 子 fiber 显示名写错",
        [(LOOP, INJECT_NAME,
          r"""                            return Effect.None.Instance;
                        },
                        $"agentLoop.resumeX({agent.ConfigId})");""")],
        [T1, T2, T3],
    ),
    (
        # ③ 顶层 owner effect 的标签写错 ⇒ 顶层探针找不到，
        #    runtime 名字没变（T3 不读顶层）⇒ 只红 T1／T2。
        "M3 顶层 owner effect 标签写错",
        [(LOOP, EFFECT_LABEL,
          r"""                },
                $"agentLoop.resumeX({agent.ConfigId})"));
        }
    }""")],
        [T1, T2],
    ),
    (
        # ④ 失败不再上报 ⇒ 没拆的一档等不到报告；拆后那一档本来就是零 ⇒ 只有 T3 红。
        "M4 延后恢复失败不再上报",
        [(LOOP, REPORT,
          r"""            _ = error;""")],
        [T3],
    ),
    (
        # ⑤ 不再真的调 `ResumeWithAsync` ⇒ 没有 not-found 异常、没有报告 ⇒ T3 红。
        "M5 不再真的发起恢复",
        [(LOOP, RESUME_BODY,
          r"""            _ = childCtx.Get<SessionPersistence>(SessionPersistence.ServiceName);""")],
        [T3],
    ),
    (
        # ⑥ 恢复身份写错 ⇒ 报告里的 `SessionId` 不再是 `deferred` ⇒ T3 红（最窄）。
        "M6 恢复身份写错",
        [(LOOP, RESUME_ID,
          r"""            var resumeId = new SessionId("wrong");""")],
        [T3],
    ),
    (
        # ⑦ 报告里的身份写成配置标签 ⇒ T3 的逐字断言红；
        #    与 M4 共用同一行锚点，分别验唯一。
        "M7 报告身份写成配置标签",
        [(LOOP, REPORT,
          r"""            _startupReporter.Report(agent.ConfigId, ConfiguredStartupAction.Resume, new SessionId(agent.ConfigId), error);""")],
        [T3],
    ),
    (
        # ⑧ 整段「登记 + Inject」都不做 ⇒ 什么都没发生，三条全红（最宽）。
        #    与 M1（登记了但不拆）是同一族两个方向的互补对照。
        "M8 延后恢复整段不登记",
        [(LOOP, REGISTER_BLOCK,
          r"""            continue;""")],
        [T1, T2, T3],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# 第一轮 `mut312a.log`：`RED=7 GREEN=0 OTHER=1`，M1–M7 **7 条全红、
# 7 条 `missed=[]`**；M8 首版 `BUILD-FAILED`（新片段 `_ = resumeId;` 引用了
# 被整段替换掉的局部变量）⇒ 按 §198「改的行不在被判路径上就换落点」
# 改成 `continue;`，单变异探测 `mut312m8.log`：`RED=1 GREEN=0 OTHER=0`、
# 只红本片三条、`missed=[]`。按「换过落点只收新落点探测日志的红单」，
# 旧 M8 的 BUILD-FAILED 行一条都不搬。
# 两份日志的逐变异行与 VERDICT TABLE 两处 `extra` 由 `ast.literal_eval`
# 解析后逐位对撞一致；合并后 8 组同因 `extra` 共 **9** 条，
# 其中 1 条按 §252 记为偶发族移出 ⇒ `COLLATERAL` 收 **8** 条
# （M1 0／M2 0／M3 0／M4 1／M5 2／M6 2／M7 1／M8 2）。
# ⚠️ 偶发族（§252 三重证伪）：M6 首轮 `extra` 含 §310 的
# `TheErrorNotificationAndTheDurableTurnEndShareTheSameAdapterFacts`
# —— 与「改 `resumeId`」毫无关系的接缝。确认轮偶发绿、单变异串行复跑
# `mut312m6.log` 又红；BASELINE／RESTORE 各 `488 / 0 / 0`、两整轮不一致、
# 一次进程内串行复跑 ⇒ 从 `COLLATERAL["M6"]` **精确删除该条**，
# 差集放回 `UNSTABLE["M6"]`，不冒充判别性证据（§305／§309 先例）。
# ⚠️ 首轮 7 条 ＋ M8 探测 1 条 **`missed=[]`** ⇒ expected 一条都不收窄；
# 没有 GREEN 落点问题。
# ⚠️ M1（不拆 `_resumeEffects`）／M2（子 fiber 显示名）／M3（顶层标签）
# 零 collateral，是最窄的三个方向；M1 与 M8（整段不登记）是同一族
# 「登记了但不拆」与「根本没登记」两个方向的互补对照。
# M4／M5／M6／M7 也只钉 T3 的报告链， collateral 各 1–3 条。
# ⚠️ `UNSTABLE` 从第一轮起按标号与 `COLLATERAL` 做差集。
COLLATERAL = {
    'M1': [
    ],
    'M2': [
    ],
    'M3': [
    ],
    'M4': [
        'ConfigDrivenResumeOfAMissingSessionIsContained',
    ],
    'M5': [
        'ConfigDrivenResumeOfAMissingSessionIsContained',
        'ConfigDrivenResumeSessionIdContinuesAPersistedSession',
    ],
    'M6': [
        'ConfigDrivenResumeOfAMissingSessionIsContained',
        'ConfigDrivenResumeSessionIdContinuesAPersistedSession',
    ],
    'M7': [
        'ConfigDrivenResumeOfAMissingSessionIsContained',
    ],
    'M8': [
        'ConfigDrivenResumeOfAMissingSessionIsContained',
        'ConfigDrivenResumeSessionIdContinuesAPersistedSession',
    ],
}

_FLAKY_NAMES = set(base.FLAKY) | {
    "AThrowingStepEndObserverCannotInterruptErrorFinalization",
    "AThrowingTurnStoppingListenerEndsTheTurnWithAnErrorAndTheLoopSurvives",
    "AThrowingAgentErrorListenerDoesNotUnbalanceTheFailedTurn",
    # §252 偶发族：M6 首轮红、确认轮偶发绿、单变异串行复跑又红
    # ⇒ 从 COLLATERAL["M6"] 删除、差集放回 UNSTABLE["M6"]（不冒充判别性证据）。
    "TheErrorNotificationAndTheDurableTurnEndShareTheSameAdapterFacts",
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
