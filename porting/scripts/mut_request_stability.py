r"""§285 的变异测试（上游 `packages/core/agent-loop/tests/request-reconstruction.spec.ts`
的 `describe('request stability across the loop')` `:773`／`:797`／`:826`）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§284 沿用，
本片是第九次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片跨两个工程、两份 pristine**：`src/Dsh.AgentLoop`（30 个 `.cs`）与
`src/Dsh.Session`（27 个 `.cs`），改到 `ReactLoopAgent.cs`／`Session.cs`／
`SessionRequestHeader.cs`。只跑 `Dsh.AgentLoop.Tests.exe` ⇒ `extra` 来源限定在该工程。

判据名字（追加在既有 `RequestReconstructionTests.cs` 里，复用 private 假接缝）：
  · T1 FROZEN = AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep          (`:773`)
  · T2 SEED   = AFreshInstanceOverASeedLogStaysByteAlignedWithItsPredecessor     (`:797`)
  · T3 FOLD   = ADelegatingListenerCannotMutateTheSeedSoTheFoldStaysLogTrue      (`:826`)

⚠️ 三条都是「同一条请求构建链」上的不同观察点，既有 `RequestReconstructionTests`
的 23 条判据与它们共用 `BuildRequest`／`RequestHeader`／`DeriveMessages` ⇒
同一处生产改动既打新判据、也打同因既有落点。第一轮 `COLLATERAL` 留空，
按实测逐条点名补，不预判、不改宽 `expected` 去凑、不补夹具、不删变异。
⚠️ **四层自愈沿用 §261–§284**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次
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
base.STEM = "mut-request-stability"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
base.TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
base.TOTAL_FLOOR = 410
# ⚠️ 第一轮 M8 的 `extra` 里 `RendersACodedErrorThrownFromAPlugin` 是骨架
# `FLAKY` 里已登记的冷构建偶发（不是同因真红）⇒ 按 §252 按标号写 `UNSTABLE`，
# 不写进 `COLLATERAL`。
base.UNSTABLE = {"M8": {"RendersACodedErrorThrownFromAPlugin"}}
base.FLAKY = set(base.FLAKY)  # 骨架既有偶发族，跨工程沿用

AGENT = "ReactLoopAgent.cs"
SESSION = "Session.cs"
HEADER = "SessionRequestHeader.cs"
base.FILES = {
    AGENT: base.SOURCES["Dsh.AgentLoop"] / AGENT,
    SESSION: base.SOURCES["Dsh.Session"] / SESSION,
    HEADER: base.SOURCES["Dsh.Session"] / HEADER,
}

T1 = "AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep"
T2 = "AFreshInstanceOverASeedLogStaysByteAlignedWithItsPredecessor"
T3 = "ADelegatingListenerCannotMutateTheSeedSoTheFoldStaysLogTrue"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# BuildRequest：派生历史直接塞进请求（固定长度数组）。
REQUEST_MESSAGES = r"""            Messages = boundaryMessages,"""

# DeriveMessages：返回一份新的固定长度数组。
DERIVED_RETURN = r"""        return [.. _derived];"""

# BuildRequest：首条头的理由按「有没有 baseline」分叉。
HEADER_REASON = r"""                baseline is null ? RequestHeaderReason.Initial : RequestHeaderReason.Resume,"""

# BuildRequest：读 baseline（另一处同名行在 ToolsChanged 里，故带下一行锚定）。
BASELINE_READ = r"""        var baseline = Session.RequestHeader();
        var surfaceGeneration = Session.Surface.ContentGeneration;"""

# BuildRequest：第一趟记下「已经落过初始头」（唯一）。
HEADER_LOGGED = r"""            _requestHeaderLogged = true;"""

# BuildRequest：头没变时是否仍要落一条 Change 头（唯一）。
HEADER_EQUALS_GUARD = r"""        else if (baseline is null || !SessionRequestHeader.HeaderEquals(baseline, header))"""

# CanonicalHeader：落盘头的 Config 原样照抄提议。
CANONICAL_CONFIG = r"""            Config = header.Config,"""

# PrepareRequestAsync：提议经 agent/request 瀑布。
REQUEST_WATERFALL = r"""        var proposed = await _dispatch.RequestAsync(turn, step, signal, () => Task.FromResult(seed))
            .ConfigureAwait(false);"""

MUTATIONS = [
    (
        # ① 请求消息换成可变 List ⇒ 监听器那次 `IList.Add` 不再抛、next() 被调用、
        #    请求真的发给适配器 ⇒ T1 的「零请求 + ErrorTurnEnd」一起翻红。窄。
        "M1 请求消息换成可变列表",
        [(AGENT, REQUEST_MESSAGES,
          r"""            Messages = boundaryMessages.ToList(),""")],
        [T1],
    ),
    (
        # ② DeriveMessages 直接把内部 List 交出去（活引用）⇒ 同 ① 不再抛；
        #    还会打穿凡是判「派生历史脱钩」的既有判据（宽变异，如实记 collateral）。
        "M2 派生历史交出活引用",
        [(SESSION, DERIVED_RETURN,
          r"""        return _derived;""")],
        [T1],
    ),
    (
        # ③ 已有头时仍记 Initial ⇒ T2 的第二代头理由（Resume）红；
        #    既有 resume 判据同因红。
        "M3 续跑头理由恒为 initial",
        [(AGENT, HEADER_REASON,
          r"""                RequestHeaderReason.Initial,""")],
        [T2],
    ),
    (
        # ④ baseline 永远读成 null ⇒ 每趟都当「第一趟」记头 ⇒ T2 的头条数／理由红。
        "M4 baseline 恒为空",
        [(AGENT, BASELINE_READ,
          r"""        var baseline = (Dsh.Session.EpochHeader?)null;
        var surfaceGeneration = Session.Surface.ContentGeneration;""")],
        [T2],
    ),
    (
        # ⑤ ⚠️ 第一版「不记表面代际」对本片三条**全绿得有理**：两趟请求之间
        #    `Session.Surface.ContentGeneration` 根本没有落差，`startsSeries` 恒为
        #    false ⇒ 按 §253 换落点、不补夹具。改成「第一趟不置位
        #    `_requestHeaderLogged`」⇒ 第二趟仍走初次落头分支，多落一条头，
        #    T2 的「恰好两条头」与 T3 的「恰好一条 initial 头」一起红。
        "M5 首趟把已落头标记写回 false",
        [(AGENT, HEADER_LOGGED,
          r"""            _requestHeaderLogged = false;""")],
        [T3],
    ),
    (
        # ⑥ 落盘头的 Config 被悄悄改了温度 ⇒ 瀑布 next() 交回的 seed 与
        #    日志头的 Config 不再逐字段相等 ⇒ T3 红；T1／T2 不判 Config ⇒ 绿。
        "M6 规范化头偷改采样温度",
        [(HEADER, CANONICAL_CONFIG,
          r"""            Config = header.Config with { Temperature = 0.9 },""")],
        [T3],
    ),
    (
        # ⑦ ⚠️ 第一版「请求温度恒 0.9」与 `PreparedLlmCall` 里已解析的配置
        #    不一致 ⇒ 打穿全仓、两次有界跑都 TIMEOUT（"prepared LLM call config
        #    changed before adapter dispatch"）⇒ 按 §253 换落点、不补夹具。
        #    改成把「头相等才不落 Change」的判断反过来：头相等时反而落一条，
        #    ⚠️ 探测实测 T2 **绿得有理**：第二代只有一个新回合，走的仍是
        #    `!_requestHeaderLogged` 初次落头分支，根本不进这条 `else if`
        #    ⇒ 按实测把 `expected` 收成 `[T3]`，不补夹具、不改宽 expected。
        "M7 头相等反而落 Change",
        [(AGENT, HEADER_EQUALS_GUARD,
          r"""        else if (baseline is null || SessionRequestHeader.HeaderEquals(baseline, header))""")],
        [T3],
    ),
    (
        # ⑧ 提议不经过 agent/request 瀑布 ⇒ T3 的「监听器被调用两次」与
        #    正对照（改写副本真的生效）一起红；宽变异，同因既有落点逐条点名。
        "M8 提议跳过请求瀑布",
        [(AGENT, REQUEST_WATERFALL,
          r"""        var proposed = seed;""")],
        [T3],
    ),
]

# ── 第一轮实测的 collateral（逐条点名，不预判） ────────────────────────────
# 实测口径：M1–M4／M6／M8 取第一轮完整日志，M7 取换落点后的探测日志，
# M5 取修正 `CS0649` 后的单独探测日志（两版旧文本的红单作废）。
# M8 的 `RendersACodedErrorThrownFromAPlugin` 是骨架 `FLAKY` 里已登记的
# 冷构建偶发 ⇒ 按 §252 写 `UNSTABLE["M8"]`，不写进 collateral。
# M5／M7 的 T2 绿得有理（第二代只有一个新回合，不走多落头分支）⇒
# `expected` 收成 `[T3]`，不补夹具、不改宽 expected、不删变异。
COLLATERAL = {
    # M1：实测同因既有落点（0 条）。
    'M1': [],
    # M2：实测同因既有落点（4 条）。
    'M2': [
        'ALaterTurnAppendExtendsThePreviousTurn',
        'AnInjectDuringTheRequestWaterfallJoinsTheNextRequest',
        'StagedInjectAndSteerReachTheNextRequestAfterTheEnterDecision',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
    ],
    # M3：实测同因既有落点（2 条）。
    'M3': [
        'AResumedInstanceLogsAResumeReasonAndInheritsTheSameModelEffort',
        'ResumedInstancesInheritTheEffortOnlyForTheSameModel',
    ],
    # M4：实测同因既有落点（8 条）。
    'M4': [
        'ADelegatingListenerCannotMutateTheSeedSoTheFoldStaysLogTrue',
        'ALaterTurnAppendExtendsThePreviousTurn',
        'AResumedInstanceLogsAResumeReasonAndInheritsTheSameModelEffort',
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne',
        'ResumedInstancesInheritTheEffortOnlyForTheSameModel',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
        'TheToolHistoryUpdateIdentitiesComeFromTheLoggedDeveloperMessages',
    ],
    # M5：实测同因既有落点（5 条）。
    'M5': [
        'ALaterTurnAppendExtendsThePreviousTurn',
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
        'SupportsPerTurnEffortChangesAndRestoresTheEffectiveValue',
    ],
    # M6：实测同因既有落点（0 条）。
    'M6': [],
    # M7：实测同因既有落点（9 条）。
    'M7': [
        'ALaterTurnAppendExtendsThePreviousTurn',
        'LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses',
        'LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne',
        'PreservesAnExplicitAgentMaxTokensAcrossAProviderSwitch',
        'RematerializesTheAdapterMaxTokensAfterAProviderSwitch',
        'RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader',
        'StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne',
        'SupportsPerTurnEffortChangesAndRestoresTheEffectiveValue',
        'TheToolHistoryUpdateIdentitiesComeFromTheLoggedDeveloperMessages',
    ],
    # M8：实测同因既有落点（9 条）。
    'M8': [
        'AnInjectDuringTheRequestWaterfallJoinsTheNextRequest',
        'ClearsAPreviousCapacityWhenTheNextRouteAdvertisesNone',
        'DoesNotOfferMiddlewareFailuresToRequestRecovery',
        'PreservesAnExplicitAgentMaxTokensAcrossAProviderSwitch',
        'RecordsASecondCapacityWhenTheRouteChanges',
        'RematerializesTheAdapterMaxTokensAfterAProviderSwitch',
        'RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader',
        'SupportsPerTurnEffortChangesAndRestoresTheEffectiveValue',
        'TheRequestWaterfallCanSupplyTheModelForAModellessAgent',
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
