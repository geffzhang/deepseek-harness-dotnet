# -*- coding: utf-8 -*-
r"""§314 的变异测试（差异账 `C359`：`AgentLoop` 构造期的两条提示词变量
归提示词服务，工厂卸载不撤它们；同一份世界重装会撞上重名）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§313 沿用，
本片是第三十八次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片一份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`），
8 条变异全落在 `AgentLoop.cs` 构造期那两行 `Variable` 上。
只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源被限定在该工程内。

判据名字（新建 `PromptVariableLifetimeTests.cs`）：
  · T1 REGISTER = TheLoopRegistersProviderAndModelVariablesOnThePromptService
  · T2 LIFETIME = UnloadingTheLoopDoesNotRetireThePromptServiceVariables
  · T3 RELOAD   = ReloadingTheSameWorldHitsTheDuplicateVariableButAFreshWorldDoesNot

⚠️ **本片补上 `C359` 的 `test` 字段自承「本片用不到，记为观察面」的那一格**：
旧账 `decision` 开头写「接受（照抄上游的不登记）」而 `status` 是 `gap`
（自相矛盾），`what` 又明写「本仓同形」——缺的只是一条入口判据，
不是一份生产结构。既有 `RejectsADuplicateVariableNameAndAnUnreferenceableName`
是服务单元判据，`ConfiguredStartupTests.Reload` 的夹具只用 `Isolate` 绕开重名，
`OwnsTheInboxProjectionUntilTheLoopUnloads` 从不读提示词变量。

⚠️ **首版落点踩过一次命名守卫**：M1／M2 最初把名字改成
`providerX`／`modelX`（大写 X 违反 `[a-z][a-z0-9_]*`），
`SystemPrompt.Variable` 在构造期就抛 `invalid prompt variable name`，
87／88 条既有判据一起红（`mut314a-first.log` 留证）。
按 §198「换落点不补夹具」改成**合法但不同**的
`provider_alt`／`model_alt`，旧红单一条不搬，重跑第一轮。
⚠️ 重跑后的第一轮 `mut314a.log`：`RED=8 GREEN=0 OTHER=0`、
8 条 `missed=[]`，只有 M2 一条 `extra` 且是**本片 T3**
（它判 `retained.Variables["model"]`）⇒ 按 §303 先例补进 M2 的
`expected`，`COLLATERAL` **全空**（8 条都是窄变异）。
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
base.STEM = "mut-prompt-variable-lifetime"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 491
base.FLAKY = set(base.FLAKY)

LOOP = "AgentLoop.cs"
base.FILES = {
    LOOP: base.SOURCES["Dsh.AgentLoop"] / LOOP,
}

T1 = "TheLoopRegistersProviderAndModelVariablesOnThePromptService"
T2 = "UnloadingTheLoopDoesNotRetireThePromptServiceVariables"
T3 = "ReloadingTheSameWorldHitsTheDuplicateVariableButAFreshWorldDoesNot"

# ── 片段（整段锚定，避免短锚点多处命中） ──────────────────────────────────

PROVIDER_LINE = r"""        _ = _systemPrompt.Variable("provider", static context => (context.Agent as IAgent)?.Options.Provider);"""

MODEL_LINE = r"""        _ = _systemPrompt.Variable("model", static context => (context.Agent as IAgent)?.Options.Model);"""

VARIABLES_BLOCK = r"""        _ = _systemPrompt.Variable("provider", static context => (context.Agent as IAgent)?.Options.Provider);
        _ = _systemPrompt.Variable("model", static context => (context.Agent as IAgent)?.Options.Model);"""

MUTATIONS = [
    (
        # ① provider 换成**合法但不同**的名字 ⇒ 两档解析、卸载后形状、
        #    重名文案全变。⚠️ 首版写 `providerX`（大写 X 违反
        #    `[a-z][a-z0-9_]*`），构造期就被 `IsVariableName` 拒掉，
        #    87 条既有判据一起红 ⇒ 按 §198「换落点不补夹具」改成
        #    `provider_alt`，旧红单一条不搬。
        "M1 provider 变量名字写错",
        [(LOOP, PROVIDER_LINE,
          r"""        _ = _systemPrompt.Variable("provider_alt", static context => (context.Agent as IAgent)?.Options.Provider);""")],
        [T1, T2, T3],
    ),
    (
        # ② model 换成**合法但不同**的名字 ⇒ 避开命名守卫。
        #    ⚠️ 实测 T3 也红：它判 `retained.Variables["model"]`，
        #    那一格消失就红 ⇒ 按 §303 先例把 T3 **补进 expected**
        #    （不是塞进 COLLATERAL，它是本片判据）。
        "M2 model 变量名字写错",
        [(LOOP, MODEL_LINE,
          r"""        _ = _systemPrompt.Variable("model_alt", static context => (context.Agent as IAgent)?.Options.Model);""")],
        [T1, T2, T3],
    ),
    (
        # ③ provider 改固定值 ⇒ 「按 context.Agent 读」这一格没了。
        "M3 provider 不再按主体解析",
        [(LOOP, PROVIDER_LINE,
          r"""        _ = _systemPrompt.Variable("provider", static _ => "fixed-provider");""")],
        [T1, T2, T3],
    ),
    (
        # ④ model 改固定值 ⇒ 与 ③ 同一行族的两个方向互补。
        "M4 model 不再按主体解析",
        [(LOOP, MODEL_LINE,
          r"""        _ = _systemPrompt.Variable("model", static _ => "fixed-model");""")],
        [T1, T2, T3],
    ),
    (
        # ⑤ 把两条句柄记进工厂的拆解账 ⇒ 变量寿命跟着工厂，
        #    `DisposeAsync` 会撤掉它们（最窄的「寿命」证据）。
        "M5 变量句柄改由工厂拆解",
        [(LOOP, VARIABLES_BLOCK,
          r"""        _resumeEffects.Add(_systemPrompt.Variable("provider", static context => (context.Agent as IAgent)?.Options.Provider));
        _resumeEffects.Add(_systemPrompt.Variable("model", static context => (context.Agent as IAgent)?.Options.Model));""")],
        [T2, T3],
    ),
    (
        # ⑥ 两行都不注册 ⇒ 三条全失（宽变异，对照 ①–⑤ 的窄方向）。
        "M6 构造期不再注册两条变量",
        [(LOOP, VARIABLES_BLOCK,
          r"""        _ = _systemPrompt;""")],
        [T1, T2, T3],
    ),
    (
        # ⑦ 两个名字对调 ⇒ 两格都在、位置也还在，但值互换。
        "M7 provider 与 model 名字对调",
        [(LOOP, VARIABLES_BLOCK,
          r"""        _ = _systemPrompt.Variable("model", static context => (context.Agent as IAgent)?.Options.Provider);
        _ = _systemPrompt.Variable("provider", static context => (context.Agent as IAgent)?.Options.Model);""")],
        [T1, T2, T3],
    ),
    (
        # ⑧ provider 读成 Options.Model ⇒ 单档串格（与 ③ 是同一行两个方向）。
        "M8 provider 读成 model 字段",
        [(LOOP, PROVIDER_LINE,
          r"""        _ = _systemPrompt.Variable("provider", static context => (context.Agent as IAgent)?.Options.Model);""")],
        [T1, T2, T3],
    ),
]

# ── 实测的 collateral ────────────────────────────────────────────────────
# 重跑后第一轮 `mut314a.log`：M1–M8 8 条全红、8 条 `missed=[]`；
# 唯一的 `extra` 是 M2 的本片 T3，按 §303 先例补进 `expected`，
# 逐变异行与 VERDICT TABLE 两处 `extra` 由 `ast.literal_eval`
# 解析后逐位对撞一致（`_gen314_collateral.py`）。
# ⇒ `COLLATERAL` 全空：8 条变异都窄到只碰构造期那两行 `Variable`，
# 没有一条带既有判据 collateral。
COLLATERAL = {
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
