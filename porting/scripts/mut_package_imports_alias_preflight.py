# -*- coding: utf-8 -*-
r"""§321 的变异测试（差异账 `C198`：`#` 包内导入没有解析器，`ManifestOf`
第一步只「没有意见」；在 `PrepareProfileEntries`／`PrepareProfilePatches`
两条真入口、包表回调调用面、组子行递归、拒收方向上逐格钉住）。

⚠️ **骨架复用 §276 的 `mut_staged_pre_step_input.py`**（§277 首创、§278–§320 沿用，
本片是第四十五次 `importlib` 复用）：加载后覆盖 `STEM`／`PRISTINE`／`LOCK`／`OUT`／
`SOURCES`／`TEST`／`RUNNER`／`FILES`／`TOTAL_FLOOR`／`MUTATIONS`／
`COLLATERAL`／`UNSTABLE`／`FLAKY`，再调 `main()`。骨架代码本身**一行没改**。

⚠️ **本片一份 pristine**：`src/Dsh.Boot.AppBoot`，8 条变异全落
`CompatibilityPreflight.cs`。只跑 `Dsh.Boot.AppBoot.Tests.exe` ⇒ `extra`
来源被限定在该工程内（`Total: 404` = 402 通过 ＋ 2 环境相关跳过）。

判据名字（新建 `PackageImportsAliasPreflightTests.cs`）：
  · T1 LOOKUP = APackageImportsAliasNeverReachesTheManifestLookup
  · T2 PATCH  = ComposedPatchesKeepTheAliasAndStillDenyABareName
  · T3 THROW  = AFailingLookupNeverTurnsAnAliasIntoADenial

⚠️ **探针先于判据（§305）实测**（临时 `_Probe321.cs`，跑完即删、未进 diff）：
① 装了包表回调时，回调逐位收到 `plugin#alias`／`bare-plugin`／`node:fs`，
   两个 `#` 开头的名字一次都没被问到；那两行 `Disabled` 为 `null` 且
   **返回的就是入参对象**（`ReferenceEquals` 为真）；三条拒收诊断分别带
   `row "midhash"`／`row "bare"`／`row "builtin"`。
② `manifests: null`（既有 `Preflight` helper 那一档）时 `#alias` 不 Disabled、
   `denied-plugin` 由目录扫描判 Disabled ⇒ **删掉整个 `#` 分支在这一档也全绿**：
   `#alias` 既不是裸包名也不是路径形状，天然落到「没有清单可判」。
   ⚠️ 这就是本片最要紧的「换落点」：**判据必须装包表回调，否则结构恒真**。
③ `PrepareProfilePatches` 产出 1 条插入补丁、`Insert` 是 2 条 `List<EntryOptions>`；
④ 组子行递归与 `Denial` 的 `catch` 实测形状：回调抛
   `InvalidOperationException("alias resolution failed")` 时，顶层／组子行各问一次
   普通裸包名，两条诊断都是 `cannot be validated: alias resolution failed`，
   两个 `#` 顶层行与 `#` 子行都不 Disabled。
⑤ `PackageNames.BarePackageName`：`#alias`／`#internal/sub`／`node:fs`／
   `cordis:group` 给 `null`，`plugin#alias` 与 `bare-plugin` 给自身。

⚠️ **选片（§198 第三十八次回头重判，`gap` 逐格复核第十片）**：`C198` 的
`test` 是空的、`decision` 写「已接受（`isBuiltin` 部分）」却仍标 `gap`，
并自承「上游那条 `blocks a denied plugin reached through a package-imports alias`
因此没有对应用例」。逐格核后：全仓 `test/` 里 `#alias` 只出现在
`CompatibilityPreflightTests.cs:629` 的 `[InlineData("#alias", null)]`，
那是 `PackageNames.BarePackageName` 的**单元**判据；`PrepareProfilePatches`
四处调用（:462/:468/:566/:615）全是空组合／形状／非 profile，没有一处带
包表回调或 `#` 名；`manifests:` 在源码测试里只有 :520 的 `(_, _) => null`。
⇒ **单元判据 ≠ 入口判据**，两条真入口里 `ManifestOf` 的 `#` 分支零判据。

⚠️ **形状差（写明等价物、改钉等价后果、不新增号）**：上游把 `#alias` 用
Node ESM 的 `imports` 字段经 `resolvePluginResource` 解成一个**文件路径**，
再拿那个路径问包表／走目录走查，于是「被拒插件经包内别名到达」判得出来；
本仓没有模块解析器（`C022`），只能选「没有意见」——少判但不会误杀。
M4 就是这条形状差的安全改写（把 `#` 解成一个路径）：结局仍是「没有意见」，
但回调调用面立刻改变 ⇒ 三条判据全红。**`C198` 保持 `gap`**，本片只收口
行为判据欠账；`isBuiltin` 那半已接受，不在这一片改写。

⚠️ **变异落点纪律**：
① **不写「删掉分支后靠 `manifests: null` 判」的变异**——探针②已证伪，
   那一档没有落差，必然 GREEN。
② **M1／M2／M4 是同一条分支的三个方向**：当作普通名字（删）、照抄上游
   失败方向（抛）、解成路径（能力缺口被填上）；三者都从 pristine 独立还原。
③ **M3 只改判定式**（`StartsWith` → `IndexOf >= 0`），钉的是「`#` 必须在
   开头」而不是「名字里出现过 `#`」；T1 的 `plugin#alias` 档是唯一牙齿。
④ **M6 不把 `catch` 整段删掉**：`error` 会变成未使用变量（`CS0168`，
   警告即错误）⇒ 整段锚定、新片段用 `_ = error.Message;` 消费它。
⑤ **M7 不写 `if (false)`**（`CS0162` 不可达代码）⇒ 只把组子行列表
   换成 `children.Take(0)`，递归仍发生但空转，`children` 变量仍被消费。
⑥ **第一轮 `UNSTABLE` 整表重置为空集**：§316／§317 的教训是「`UNSTABLE`
   全量 `base.FLAKY` 会吞掉真红」，本片宁可让所有红单原样显现，再拿
   原始 `-M*.txt` 的 `[FAIL]` 名单与 VERDICT TABLE 的 `extra` 逐位对撞后
   按分组补 `COLLATERAL`；偶发族按 §252 三重证伪才放进 `UNSTABLE`。
⑦ 还原后逐字节对齐、基线前／还原后均 `--no-incremental` 重建，
   `git diff -- src` 0 字节；禁用 `git checkout --`。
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
base.STEM = "mut-package-imports-alias-preflight"
base.PRISTINE = TEMP / (base.STEM + "-pristine")
base.LOCK = TEMP / (base.STEM + ".lock")
base.OUT = TEMP / (base.STEM + "-run.txt")
base.SOURCES = {
    "Dsh.Boot.AppBoot": REPO / "src" / "Dsh.Boot.AppBoot",
}
base.TEST = REPO / "test" / "Dsh.Boot.AppBoot.Tests" / "Dsh.Boot.AppBoot.Tests.csproj"
base.RUNNER = REPO / "test" / "Dsh.Boot.AppBoot.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Boot.AppBoot.Tests.exe"
base.TOTAL_FLOOR = 404
base.FLAKY = set(base.FLAKY)

PREFLIGHT = "CompatibilityPreflight.cs"
base.FILES = {
    PREFLIGHT: base.SOURCES["Dsh.Boot.AppBoot"] / PREFLIGHT,
}

T1 = "APackageImportsAliasNeverReachesTheManifestLookup"
T2 = "ComposedPatchesKeepTheAliasAndStillDenyABareName"
T3 = "AFailingLookupNeverTurnsAnAliasIntoADenial"

# ── 片段（整段锚定，避免短锚点多处命中；逐条 `--check` 先验唯一） ──────────

HASH_BRANCH = r"""            // ① 包内导入（`#alias`）：上游先 `resolvePluginResource` 把它解成**一个路径**，
            // 再拿那个路径去问包表。那一步用的是 Node 的 ESM 解析器（要读 package.json 的
            // `imports` 字段并跑它的条件导出），本仓没有对应物（`C198`）。
            // **方向是"没有意见"而不是"拒收"**：上游在那里失败会抛，抛的结果是拒收一行；
            // 而本仓根本走不到那一步，装作判过比装作没判过危险得多。
            if (name.StartsWith('#'))
            {
                return null;
            }"""

HASH_GUARD_ONLY = r"""            if (name.StartsWith('#'))
            {
                return null;
            }"""

READ_MANIFEST = r"""                    return ReadManifest(manifestPath);"""

DENIAL_CATCH = r"""            catch (Exception error)
            {
                // 上游：`its declared dsh requirements cannot be validated: ${detail}`。
                // **方向是拒收而不是放行**：一个声明了 dsh 要求、但那些要求读不出来/验不过的插件，
                // 放行它等于放行一个没人验证过的组合。这与"模块解析不到就留给装载器"是两条不同的路。
                return $"its declared dsh requirements cannot be validated: {error.Message}";
            }"""

GROUP_CHILDREN = r"""                        var list = new List<EntryOptions>(children);"""

PATCHES_PREFLIGHT = r"""        var rows = PrepareProfileEntries(profile, entries, parentUrl, manifests, binName, sink);"""

MUTATIONS = [
    (
        # ① 整个 # 分支消失 ⇒ # 名被当成普通名字问包表：三条判据全红。
        "M1 删掉包内导入分支",
        [(PREFLIGHT, HASH_BRANCH, "")],
        [T1, T2, T3],
    ),
    (
        # ② 照抄上游「解析失败会抛」的方向 ⇒ 抛被 Denial 的 catch 兜成拒收，
        #    两个 # 行都 Disabled=true；三条判据全红。
        "M2 包内导入分支改成抛",
        [(PREFLIGHT, HASH_GUARD_ONLY,
          r"""            if (name.StartsWith('#'))
            {
                throw new InvalidOperationException("package imports alias cannot be resolved");
            }""")],
        [T1, T2, T3],
    ),
    (
        # ③ 只改判定式：# 在中间也算 ⇒ T1 的 plugin#alias 档不再被问（唯一牙齿）。
        "M3 把开头判定改成包含判定",
        [(PREFLIGHT, HASH_GUARD_ONLY,
          r"""            if (name.IndexOf('#') >= 0)
            {
                return null;
            }""")],
        [T1],
    ),
    (
        # ④ 消除能力缺口的安全改写：把 # 名解成一个路径（上游 resolvePluginResource
        #    的方向）。结局仍是「没有意见」，但回调调用面立刻改变 ⇒ 三条全红。
        "M4 把包内导入解成路径",
        [(PREFLIGHT, HASH_GUARD_ONLY,
          r"""            if (name.StartsWith('#'))
            {
                name = "./alias-placeholder.mjs";
            }""")],
        [T1, T2, T3],
    ),
    (
        # ⑤ 包表认得名字却不读清单 ⇒ 三档普通名不再判出不兼容。
        #    T3 的回调在 manifests(...) 调用处就抛，与 ReadManifest 无关 ⇒ 不红。
        "M5 包表命中后不读清单",
        [(PREFLIGHT, READ_MANIFEST,
          r"""                    _ = manifestPath;
                    return null;""")],
        [T1, T2],
    ),
    (
        # ⑥ Denial 的 catch 不再把「验不出来」兜成拒收 ⇒ T3 的两条正对照
        #    （顶层与组子行的 bare-plugin）都不 Disabled、诊断归零。
        #    整段锚定并消费 error，避免 CS0168。
        "M6 吞掉准入里的解析异常",
        [(PREFLIGHT, DENIAL_CATCH,
          r"""            catch (Exception error)
            {
                // 上游：`its declared dsh requirements cannot be validated: ${detail}`。
                // **方向是拒收而不是放行**：一个声明了 dsh 要求、但那些要求读不出来/验不过的插件，
                // 放行它等于放行一个没人验证过的组合。这与"模块解析不到就留给装载器"是两条不同的路。
                _ = error.Message;
                return null;
            }""")],
        [T3],
    ),
    (
        # ⑦ 组子行递归空转 ⇒ T3 的 childBare 不被判、回调少一次、诊断少一条。
        #    既有组判据按实测补 COLLATERAL。
        "M7 组子行递归空转",
        [(PREFLIGHT, GROUP_CHILDREN,
          r"""                        var list = new List<EntryOptions>(children.Take(0));""")],
        [T3],
    ),
    (
        # ⑧ 补丁入口绕过准入 ⇒ T2 的 bare 行不再被拒、回调零调用、诊断归零。
        #    T1／T3 走的是另一条公开入口 ⇒ 不红。
        "M8 补丁入口跳过准入",
        [(PREFLIGHT, PATCHES_PREFLIGHT,
          r"""        var rows = entries;""")],
        [T2],
    ),
]

# ── 实测的 collateral（mut321a.log：2 条，按分组边界精确补） ────────────────
# `_gen321_collateral.py` 三方逐位对撞：8 组 log_failed 与原始 `-M*.txt` 的
# `[FAIL]` 名单逐位相等、VERDICT TABLE 两处 `extra` 逐位相等、
# `hidden true-red = {}`（UNSTABLE 空集，没有真红被 FLAKY 吞掉）。
# 唯一 2 条 extra 都是既有 `CompatibilityPreflightTests` 判据，且都由**宽**
# 变异确定性地打红：M6 改 `Denial` 的 catch ⇒ 清单读不出来的那一行不再拒收；
# M7 让组子行递归空转 ⇒ 组里的被拒子行不再被判。按分组补进 expected，
# 不收窄任何一条本片判据、不改 expected 凑绿。
# ⚠️ 最终两轮 `mut321b.log`／`mut321c.log` **一致**：`RED=8 GREEN=0 OTHER=0`、
# `MUTATION SUITE: ALL DISCRIMINATING`、逐条 `missed=[] extra=[]`，
# BASELINE／RESTORE 各 `Total: 404 / Failed: 0 / Skipped: 2`，
# pristine 28 个 `.cs` 逐字节还原、`git diff -- src` 0 字节；
# 两轮 `_gen321_collateral.py` 三方对撞都 `problems=0`、`hidden true-red = {}`，
# `UNSTABLE` 全空集、`COLLATERAL` **2 条**。两轮都无偶发族 ⇒ 不触发 §252
# 三重证伪，也不改 `expected` 凑绿。
COLLATERAL = {
    "M1": [],
    "M2": [],
    "M3": [],
    "M4": [],
    "M5": [],
    "M6": ["RefusesARowWhoseManifestCannotBeRead"],
    "M7": ["DeniesANestedGroupChildWithoutDisablingTheGroup"],
    "M8": [],
}

# ⚠️ 整表重置为空集：不让 base.FLAKY / 旧 UNSTABLE 吞掉任何真红。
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
