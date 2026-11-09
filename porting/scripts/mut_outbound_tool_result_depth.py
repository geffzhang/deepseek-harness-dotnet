# -*- coding: utf-8 -*-
r"""§318 的变异测试（差异账 `C333`：工具结果那一支出站渲染停在 64 层，
在 `ChatRequestProjection` 真入口上逐格钉住边界、文案与两类失败的方向）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§317 沿用，
本片是第四十二次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片两份 pristine**：`src/Dsh.Ai`（23 个 `.cs`）与
`src/Dsh.Ai.ChatClient`（6），合计 **29**。8 条变异落在 `ContainerJson.cs`（3）／
`DshChatClientJson.cs`（3）／`ChatRequestProjection.cs`（2）。
只跑 `Dsh.Ai.ChatClient.Tests.exe` ⇒ `extra` 来源被限定在该工程内（99 条）。

判据名字（新建 `OutboundToolResultDepthTests.cs`）：
  · T1 DEEP   = AFiveThousandLevelToolResultIsRejectedOnlyWhenItReachesTheOutboundRequest
  · T2 EDGE   = TheOutboundBoundaryAcceptsExactlySixtyFourLevelsAndRefusesSixtyFive
  · T3 KINDS  = TooDeepAndOpaqueToolResultsKeepOppositeOutboundCodes

⚠️ **探针先于判据（§305）实测**（临时 `_Probe318.cs`，跑完即删、未进 diff）：
`ContainerJson.MaxDepth = 64`；64 层恰好进请求、65 层起（含 100／5,000）
一律 `TooDeep` ⇒ `DSH_CHAT_CLIENT_UNSUPPORTED_REQUEST`，
文案逐字 `tool result nests deeper than 64 levels (or contains a cycle); refusing
rather than overflowing the stack`；`failure.Depth` 实测是 **65**（守卫在第 65 层短路）；
循环引用走同一码、不可序列化类型走 `DSH_CHAT_CLIENT_UNSUPPORTED_CONTENT`；
工具参数支的文案前缀是 `tool-call arguments`。
⚠️ 会话侧 5,000 层能派发／落盘／写盘读回是既有判据
（`RunCodeDeepArgumentsTests`／`ClrJsonTests`／`SessionEventSnapshotTests`），
本片不重复判、也不冒充新观察点。

⚠️ **变异落点纪律**：
① **不放宽 `depth > MaxDepth` 守卫** —— T3 用循环引用，`ContainerJson` 靠这道
   守卫把循环变成可捕获的 `TooDeep`；放宽会让 exe 栈溢出、连汇总行都没有。
   M1 改为**收紧**到 32，安全且直接让 64 层那一档翻。
② 短锚点一律整段锚定（两处 `DshChatClientException` 分支各自整段）；
③ 两份 pristine 按工程子目录存，还原后逐字节对齐；
④ `UNSTABLE` 初始每组是全量 `base.FLAKY` ⇒ §316／§317 的教训：判 collateral
   必须拿原始 `-M*.txt` 的 `[FAIL]` 名单与日志 `failed` 对撞，别把真红当噪声。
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
base.STEM = "mut-outbound-tool-result-depth"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.Ai": REPO / "src" / "Dsh.Ai",
    "Dsh.Ai.ChatClient": REPO / "src" / "Dsh.Ai.ChatClient",
}
base.TEST = REPO / "test" / "Dsh.Ai.ChatClient.Tests" / "Dsh.Ai.ChatClient.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.Ai.ChatClient.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Ai.ChatClient.Tests.exe"
base.TOTAL_FLOOR = 99
base.FLAKY = set(base.FLAKY)

CONTAINER = "ContainerJson.cs"
CLIENTJSON = "DshChatClientJson.cs"
PROJECTION = "ChatRequestProjection.cs"
base.FILES = {
    CONTAINER: base.SOURCES["Dsh.Ai"] / CONTAINER,
    CLIENTJSON: base.SOURCES["Dsh.Ai.ChatClient"] / CLIENTJSON,
    PROJECTION: base.SOURCES["Dsh.Ai.ChatClient"] / PROJECTION,
}

T1 = "AFiveThousandLevelToolResultIsRejectedOnlyWhenItReachesTheOutboundRequest"
T2 = "TheOutboundBoundaryAcceptsExactlySixtyFourLevelsAndRefusesSixtyFive"
T3 = "TooDeepAndOpaqueToolResultsKeepOppositeOutboundCodes"

# ── 片段（整段锚定，避免短锚点多处命中） ──────────────────────────────────

DEPTH_GUARD = r"""        if (depth > MaxDepth)
        {
            failure = new ContainerJsonFailure(ContainerJsonFailureKind.TooDeep, string.Empty, depth);
            return false;
        }"""

DESCRIBE_DEEP = r"""        ContainerJsonFailureKind.TooDeep =>
            $"nests deeper than {ContainerJson.MaxDepth} levels (or contains a cycle)",
        _ => "could not be rendered to JSON","""

CLIENT_THROW = r"""        throw failure!.Kind == ContainerJsonFailureKind.TooDeep
            ? new DshChatClientException(
                $"{what} {failure.Describe()}; refusing rather than overflowing the stack",
                DshChatClientErrorCodes.UnsupportedRequest)
            : new DshChatClientException(
                $"{what} {failure.Describe()}; convert it to a string, JsonElement, "
                + "dictionary or list first — serializing it as '{}' would hand the model "
                + "an empty payload",
                DshChatClientErrorCodes.UnsupportedContent);"""

RENDER_RESULT = r"""    private static string RenderResult(object? result) => result switch
    {
        null => string.Empty,
        string text => text,
        // 非字符串结果按 JSON 落文本：dsh 的工具结果块是文本，而 ToString() 会给出
        // 一个类型名或调试表示——那会让模型读到 "System.Collections.Generic.List`1[...]"
        // 这种东西，而且没有任何一层会报错。
        _ => DshChatClientJson.Write(result, "tool result"),
    };"""

MUTATIONS = [
    (
        # ① 收紧深度守卫（不放宽，避免循环引用把 exe 栈打穿）⇒ 64 层那一档翻。
        #    ⚠️ 第一轮 `missed=[T3]`：收紧到 32 后循环引用仍在 33 层被
        #    `TooDeep` 拒、码不变 ⇒ T3 没落差。按 §198「按实测收 expected」
        #    收成 [T1, T2]，不补夹具、不换落点。
        "M1 深度守卫收紧到 32",
        [(CONTAINER, DEPTH_GUARD,
          r"""        if (depth > 32)
        {
            failure = new ContainerJsonFailure(ContainerJsonFailureKind.TooDeep, string.Empty, depth);
            return false;
        }""")],
        [T1, T2],
    ),
    (
        # ② 把 TooDeep 报成 OpaqueType ⇒ 码与文案一起变。
        "M2 超深失败报成不可序列化类型",
        [(CONTAINER, DEPTH_GUARD,
          r"""        if (depth > MaxDepth)
        {
            failure = new ContainerJsonFailure(ContainerJsonFailureKind.OpaqueType, string.Empty, depth);
            return false;
        }""")],
        [T1, T2, T3],
    ),
    (
        # ③ 失败说明文案写错 ⇒ 逐字字面量读不到。
        "M3 超深说明文案写错",
        [(CONTAINER, DESCRIBE_DEEP,
          r"""        ContainerJsonFailureKind.TooDeep =>
            $"nests deeper than 32 levels or so",
        _ => "could not be rendered to JSON",""")],
        [T1, T2, T3],
    ),
    (
        # ④ 两个失败种类的判定互换 ⇒ 码方向反转。
        "M4 两类失败的判定互换",
        [(CLIENTJSON, CLIENT_THROW,
          r"""        throw failure!.Kind == ContainerJsonFailureKind.OpaqueType
            ? new DshChatClientException(
                $"{what} {failure.Describe()}; refusing rather than overflowing the stack",
                DshChatClientErrorCodes.UnsupportedRequest)
            : new DshChatClientException(
                $"{what} {failure.Describe()}; convert it to a string, JsonElement, "
                + "dictionary or list first — serializing it as '{}' would hand the model "
                + "an empty payload",
                DshChatClientErrorCodes.UnsupportedContent);""")],
        [T1, T2, T3],
    ),
    (
        # ⑤ 只把 TooDeep 分支的码改成另一个 ⇒ 两档不再相反。
        "M5 超深分支的码写错",
        [(CLIENTJSON, CLIENT_THROW,
          r"""        throw failure!.Kind == ContainerJsonFailureKind.TooDeep
            ? new DshChatClientException(
                $"{what} {failure.Describe()}; refusing rather than overflowing the stack",
                DshChatClientErrorCodes.UnsupportedContent)
            : new DshChatClientException(
                $"{what} {failure.Describe()}; convert it to a string, JsonElement, "
                + "dictionary or list first — serializing it as '{}' would hand the model "
                + "an empty payload",
                DshChatClientErrorCodes.UnsupportedContent);""")],
        [T1, T2, T3],
    ),
    (
        # ⑥ 只把不可序列化分支的码改成另一个 ⇒ 与 M5 互补。
        "M6 不可序列化分支的码写错",
        [(CLIENTJSON, CLIENT_THROW,
          r"""        throw failure!.Kind == ContainerJsonFailureKind.TooDeep
            ? new DshChatClientException(
                $"{what} {failure.Describe()}; refusing rather than overflowing the stack",
                DshChatClientErrorCodes.UnsupportedRequest)
            : new DshChatClientException(
                $"{what} {failure.Describe()}; convert it to a string, JsonElement, "
                + "dictionary or list first — serializing it as '{}' would hand the model "
                + "an empty payload",
                DshChatClientErrorCodes.UnsupportedRequest);""")],
        [T3],
    ),
    (
        # ⑦ 工具结果支的 what 写成工具参数支 ⇒ 文案前缀不再是 tool result。
        "M7 工具结果支的说明写成参数支",
        [(PROJECTION, RENDER_RESULT,
          r"""    private static string RenderResult(object? result) => result switch
    {
        null => string.Empty,
        string text => text,
        // 非字符串结果按 JSON 落文本：dsh 的工具结果块是文本，而 ToString() 会给出
        // 一个类型名或调试表示——那会让模型读到 "System.Collections.Generic.List`1[...]"
        // 这种东西，而且没有任何一层会报错。
        _ => DshChatClientJson.Write(result, "tool-call arguments"),
    };""")],
        [T1, T3],
    ),
    (
        # ⑧ 字符串结果也走 JSON 渲染 ⇒ 成功路径正对照读到带引号的文本。
        "M8 字符串结果改走 JSON 渲染",
        [(PROJECTION, RENDER_RESULT,
          r"""    private static string RenderResult(object? result) => result switch
    {
        null => string.Empty,
        string text => DshChatClientJson.Write(text, "tool result"),
        // 非字符串结果按 JSON 落文本：dsh 的工具结果块是文本，而 ToString() 会给出
        // 一个类型名或调试表示——那会让模型读到 "System.Collections.Generic.List`1[...]"
        // 这种东西，而且没有任何一层会报错。
        _ => DshChatClientJson.Write(result, "tool result"),
    };""")],
        [T3],
    ),
]

# ── 实测的 collateral（逐条点名，不预判） ──────────────────────────────────
# 第一轮 `mut318a.log`：`RED=8 GREEN=0 OTHER=0`、6 PROBLEM(S)：
# ① M1 的 `missed=[T3]` 按实测收 expected（循环引用在 33 层仍被 TooDeep 拒）；
# ② 5 组 `extra` 共 **6 条**全是既有 `RequestProjectionTests` 判据
#    （工具参数支／工具结果浅值支），逐变异行与 VERDICT TABLE 两处 `extra`
#    由 `ast.literal_eval` 解析后逐位对撞一致（`_gen318_collateral.py`），
#    原始 `-M*.txt` 的 `[FAIL]` 名单与日志 `failed` 对撞**没有 hidden**
#    ⇒ 本片没有被 `UNSTABLE` 全量 FLAKY 吞掉的真红。
# 最终 `COLLATERAL` **6 条**（M1 0／M2 1／M3 0／M4 2／M5 1／M6 1／M7 0／M8 1）。
COLLATERAL = {
    "M1": [],
    "M2": [
        "Project_WhenToolArgumentsNestTooDeeply_ShouldRefuseInsteadOfOverflowing",
    ],
    "M3": [],
    "M4": [
        "Project_WhenToolArgumentsContainAnOpaqueObject_ShouldRefuse",
        "Project_WhenToolArgumentsNestTooDeeply_ShouldRefuseInsteadOfOverflowing",
    ],
    "M5": [
        "Project_WhenToolArgumentsNestTooDeeply_ShouldRefuseInsteadOfOverflowing",
    ],
    "M6": [
        "Project_WhenToolArgumentsContainAnOpaqueObject_ShouldRefuse",
    ],
    "M7": [],
    "M8": [
        "Project_WhenToolMessageHasOneResult_ShouldBecomeAToolResultMessage",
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
