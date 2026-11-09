# -*- coding: utf-8 -*-
r"""§319 的变异测试（差异账 `C083`：文件读路径解析未接，当前组装体恒走
「没有可读路径」那一支；在 `LlmRuntime.FileRequestText`／`StreamAsync` 装配链
两条真入口上逐格钉住，并把「只差一个 resolver」钉成可观察后果）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§318 沿用，
本片是第四十三次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片两份 pristine**：`src/Dsh.Ai`（23 个 `.cs`）与 `src/Dsh.Llm`（5 个），
合计 **28**。8 条变异落在 `ContentProjections.cs`（5）／`LlmRuntime.cs`（3）。
只跑 `Dsh.Llm.Tests.exe` ⇒ `extra` 来源被限定在该工程内（99 条）。

判据名字（新建 `FileRequestPathSeamTests.cs`）：
  · T1 LIVE  = TheLiveRuntimeHandsEveryReferenceTheSameNoPathHandleText
  · T2 CHAIN = TheDispatchChainReplacesOnlyFileBlocksBeforeTheAdapterSeesTheRequest
  · T3 RESOL = TheMissingResolverIsTheOnlyDifferenceBetweenTheTwoHandleTexts

⚠️ **探针先于判据（§305）实测**（临时 `_Probe319.cs`，跑完即删、未进 diff）：
`LlmRuntime.FileRequestText` 逐字等于 `FileHandleText(ref, null)`；带引号的
文件名被 `JsText.Quote` 正确转义；`StreamAsync` dispatch 后 `FileBlock` 换成
句柄 `TextBlock`、同消息里的 `TextBlock("keep")` 逐字不动；无文件时
`GenerateOptions.Messages` 是**同一引用**；resolver 给路径时产出的是另一句。

⚠️ **选片（§198 第三十六次回头重判，`gap` 逐格复核第八片）**：`C083` 的
`test` 写「`AdapterStreamTests.cs` 只覆盖了无路径那一支」、`decision` 写
「等两个服务落地后补一条两档文本不同的测试」——但全仓 grep 后两条都过期：
`AdapterStreamTests.cs` 里根本没有文件句柄判据（只有一条
`Stream_ShouldProjectFilesToHandleText` 判身份子串），
`Dsh.Ai.Tests/ContentProjectionTests.cs` 早已有 `FileHandleText` 两档逐字断言
与 `ProjectFilesToText` 的位置／原列表／多处替换三条。**单元判据 ≠ 入口判据**：
`LlmRuntime.FileRequestText` 与 `LlmRuntime.cs:919` 的
`ProjectFilesToText(projectedMessages, FileReadPath)` 装配链在 `test/` 里零引用。

⚠️ **形状差（写明等价物、改钉等价后果、不新增号）**：上游 `fileReadPath` 走
两步（`attachments.fileHostPath(ref)` → `fs.processPathFromHostPath(hostPath)`），
本仓 `Dsh.Attachment`（B6）与 `Dsh.Fs`（B2）都没移植，`FileReadPath` 恒 `null`
⇒ 模型永远收到「没有可读路径」那句。这与上游「附件服务没挂载」的真实部署
形态同形，但能力缺口仍在 ⇒ **`C083` 保持 `gap`**，本片只收口行为判据欠账。
期望值逐字抄上游 `content.ts` 整句，不拿 `ContentProjections.FileHandleText`
当独立 oracle。

⚠️ **变异落点纪律**：
① **不把 `FileReadPath => null` 改成「抛异常／返回 null 的同义写法」**（没有落差
   会 GREEN）；M1 改为**返回一个真实路径**，是「消除能力缺口」方向的安全改写。
② **M1／M2／M3 是同一条 resolver 的三个不同注入点**：resolver 实现、公开入口
   调用点、dispatch 装配链调用点；三者各自独立可红 ⇒ 证明「只差一个 resolver」
   不是一句注释。
③ **M4 不把 `readonlyPath is null` 简单反转** —— 那样 path 分支会拿
   `JsText.Quote(null)`，触发 `CS8604`（警告即错误）变成 `BUILD-FAILED`。
   改为「两档文本互换」且 null 档用固定字面量，编译干净、方向仍相反。
④ **M7／M8 共用 `ReplaceFilesWithHandles` 整段锚点**，两个互补方向：
   一个让 `resolvePath` 不被调用（T3 的 withPath 档塌回 null 档），
   一个让非文件块也被改写（T2 的 `TextBlock("keep")` 逐字不动被打破）。
⑤ 两份 pristine 按工程子目录存，还原后逐字节对齐；`git diff -- src` 0 字节。
⑥ **第一轮 `UNSTABLE` 整表重置为空集**：§316／§317 的教训是「`UNSTABLE`
   全量 `base.FLAKY` 会吞掉真红」，本片宁可让所有红单原样显现，再拿
   原始 `-M*.txt` 的 `[FAIL]` 名单与 VERDICT TABLE 的 `extra` 逐位对撞后
   按分组补 `COLLATERAL`；偶发族按 §252 三重证伪才放进 `UNSTABLE`。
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
base.STEM = "mut-file-request-path-seam"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.Ai": REPO / "src" / "Dsh.Ai",
    "Dsh.Llm": REPO / "src" / "Dsh.Llm",
}
base.TEST = REPO / "test" / "Dsh.Llm.Tests" / "Dsh.Llm.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.Llm.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Llm.Tests.exe"
base.TOTAL_FLOOR = 99
base.FLAKY = set(base.FLAKY)

PROJECTIONS = "ContentProjections.cs"
RUNTIME = "LlmRuntime.cs"
base.FILES = {
    PROJECTIONS: base.SOURCES["Dsh.Ai"] / PROJECTIONS,
    RUNTIME: base.SOURCES["Dsh.Llm"] / RUNTIME,
}

T1 = "TheLiveRuntimeHandsEveryReferenceTheSameNoPathHandleText"
T2 = "TheDispatchChainReplacesOnlyFileBlocksBeforeTheAdapterSeesTheRequest"
T3 = "TheMissingResolverIsTheOnlyDifferenceBetweenTheTwoHandleTexts"

# ── 片段（整段锚定，避免短锚点多处命中；逐条 `--check` 先验唯一） ──────────

READ_PATH = r"""    private string? FileReadPath(FileAttachmentRef reference) => null;"""

FILE_REQUEST_TEXT = r"""    public string FileRequestText(FileAttachmentRef reference) =>
        ContentProjections.FileHandleText(reference, FileReadPath(reference));"""

DISPATCH_PROJECTION = r"""                projectedMessages = ContentProjections.ProjectFilesToText(projectedMessages, FileReadPath);"""

HANDLE_TWO_ARMS = r"""        return readonlyPath is null
            ? $"[{identity} was uploaded, but the current execution environment cannot access a readable path."
              + " Report that limitation if its contents are needed; do not claim to have read it.]"
            : $"[{identity}: verbatim read-only copy saved at {JsText.Quote(readonlyPath)}."
              + " Read that path with your file tools when its contents are needed;"
              + " copy it to a writable location before modifying it."
              + " When delegating file work, include this saved path in the delegation prompt;"
              + " only subagents sharing this execution environment can read it.]";"""

NO_PATH_ARM = r'''            ? $"[{identity} was uploaded, but the current execution environment cannot access a readable path."
              + " Report that limitation if its contents are needed; do not claim to have read it.]"'''

PATH_ARM = r'''            : $"[{identity}: verbatim read-only copy saved at {JsText.Quote(readonlyPath)}."'''

REPLACE_FILES = r"""    private static IReadOnlyList<ContentBlock> ReplaceFilesWithHandles(
        IReadOnlyList<ContentBlock> blocks,
        Func<FileAttachmentRef, string?> resolvePath) =>
        ReplaceBlocks(blocks, block => block is FileBlock file
            ? new TextBlock(FileHandleText(file.Attachment, resolvePath(file.Attachment)))
            : null);"""

MUTATIONS = [
    (
        # ① resolver 实现返回一个真实路径 ⇒ 公开入口与 dispatch 两条真入口
        #    一起翻到「有只读副本」那一档（T3 的 `FileRequestText(notes)` 对齐也断）。
        "M1 resolver 实现改成返回真实路径",
        [(RUNTIME, READ_PATH,
          r"""    private string? FileReadPath(FileAttachmentRef reference) => "/x/stub.bin";""")],
        [T1, T2, T3],
    ),
    (
        # ② 公开入口绕过 `FileReadPath`，直接给一个路径 ⇒ 与 M1 的落点不同：
        #    dispatch 那条链仍走 null，只有 `FileRequestText` 脱钩。
        "M2 公开入口绕过 resolver",
        [(RUNTIME, FILE_REQUEST_TEXT,
          r"""    public string FileRequestText(FileAttachmentRef reference) =>
        ContentProjections.FileHandleText(reference, "/x/detached.bin");""")],
        [T1, T2, T3],
    ),
    (
        # ③ dispatch 装配链绕过 `FileReadPath` ⇒ 只有适配器收到的请求形状翻，
        #    公开入口与两档单元投影都不动（最窄的入口判据证据）。
        "M3 装配链绕过 resolver",
        [(RUNTIME, DISPATCH_PROJECTION,
          r"""                projectedMessages = ContentProjections.ProjectFilesToText(projectedMessages, static _ => "/x/routed.bin");""")],
        [T2],
    ),
    (
        # ④ 两档文本互换（null 档用固定字面量，避免 `JsText.Quote(null)` 的 CS8604）
        #    ⇒ 逐字字面量两档全错，但身份前缀仍在。
        "M4 两档句柄文本互换",
        [(PROJECTIONS, HANDLE_TWO_ARMS,
          r"""        return readonlyPath is null
            ? $"[{identity}: verbatim read-only copy saved at \"none\"."
              + " Read that path with your file tools when its contents are needed;"
              + " copy it to a writable location before modifying it."
              + " When delegating file work, include this saved path in the delegation prompt;"
              + " only subagents sharing this execution environment can read it.]"
            : $"[{identity} was uploaded, but the current execution environment cannot access a readable path."
              + " Report that limitation if its contents are needed; do not claim to have read it.]";""")],
        [T1, T2, T3],
    ),
    (
        # ⑤ 只改 null 档的一句 ⇒ 逐字字面量读不到，但两档仍然不同。
        "M5 无路径档的说明写错",
        [(PROJECTIONS, NO_PATH_ARM,
          r'''            ? $"[{identity} was uploaded, but the current execution environment can access a readable path."
              + " Report that limitation if its contents are needed; do not claim to have read it.]"''')],
        [T1, T2, T3],
    ),
    (
        # ⑥ 只改 path 档的一句 ⇒ 与 M5 互补：当前组装体的 null 档不受影响，
        #    所以 T2（只看 dispatch 的 null 档）不红。
        "M6 有路径档的说明写错",
        [(PROJECTIONS, PATH_ARM,
          r'''            : $"[{identity}: a copy was placed at {JsText.Quote(readonlyPath)}."''')],
        [T1, T3],
    ),
    (
        # ⑦ 投影里不再调用传入的 `resolvePath` ⇒ T3 的 withPath 档塌回 null 档，
        #    但当前组装体（resolver 恒 null）的 dispatch 形状不变。
        "M7 投影不调用传入的 resolver",
        [(PROJECTIONS, REPLACE_FILES,
          r"""    private static IReadOnlyList<ContentBlock> ReplaceFilesWithHandles(
        IReadOnlyList<ContentBlock> blocks,
        Func<FileAttachmentRef, string?> resolvePath) =>
        ReplaceBlocks(blocks, block => block is FileBlock file
            ? new TextBlock(FileHandleText(file.Attachment, null))
            : null);""")],
        [T3],
    ),
    (
        # ⑧ 与 M7 同段锚点的互补方向：非文件块也被改写 ⇒
        #    T2 的「同消息里 `TextBlock("keep")` 逐字不动」被打破；
        #    T1 不进投影、T3 的单块消息里没有非文件块 ⇒ 都不红。
        "M8 投影连非文件块一起改写",
        [(PROJECTIONS, REPLACE_FILES,
          r"""    private static IReadOnlyList<ContentBlock> ReplaceFilesWithHandles(
        IReadOnlyList<ContentBlock> blocks,
        Func<FileAttachmentRef, string?> resolvePath) =>
        ReplaceBlocks(blocks, block => block is FileBlock file
            ? new TextBlock(FileHandleText(file.Attachment, resolvePath(file.Attachment)))
            : new TextBlock("rewritten"));""")],
        [T2],
    ),
]

# ── 实测的 collateral（两轮一致：**0 条**） ────────────────────────────────
# `mut319a.log`／`mut319b.log` 两轮都是 `RED=8 GREEN=0 OTHER=0`、
# `ALL DISCRIMINATING`、逐条 `missed=[] extra=[]`，
# BASELINE／RESTORE 各 `99 / 0 / 0`，pristine 28 个 `.cs` 逐字节还原、
# `git diff -- src` 0 字节 ⇒ **`COLLATERAL` 与 `UNSTABLE` 全空保持**。
# 判据形状逐条按预判命中：M1／M2／M4／M5 三条全红、M6 红 T1+T3、
# M3／M8 只红 T2、M7 只红 T3，没有一条 GREEN／TIMEOUT／BUILD-FAILED；
# 尤其 M3（只换装配链的 resolver）与 M7（只去掉投影里的 resolver 调用）
# 各自只打一条 ⇒ 「只差一个 resolver」被钉成三个独立注入点。
# ⚠️ `base.UNSTABLE` 整表重置为空集后 `observed()` 不过滤任何名字 ⇒
#    `_gen319_collateral.py` 拿 8 份原始 `-M*.txt` 的 `[FAIL]` 名单与逐变异行
#    `failed`、VERDICT TABLE 两处 `extra` 三方逐位对撞：`problems=0`、
#    `hidden true-red = {}` ⇒ 没有 §316 那种被全量 FLAKY 吞掉的真红。
# ⚠️ 两轮都没有偶发族 ⇒ 不触发 §252 三重证伪，也不改 `expected` 凑绿。
COLLATERAL = {
    "M1": [],
    "M2": [],
    "M3": [],
    "M4": [],
    "M5": [],
    "M6": [],
    "M7": [],
    "M8": [],
}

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
