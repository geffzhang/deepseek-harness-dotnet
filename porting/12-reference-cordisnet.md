# 实现参考 F：Cordis.NET（同一份上游 cordis 的另一个 C# 移植）

> **一句话定位**：它与本仓**锁在同一个上游 commit** 上，是 `@deepseek-ai/cordis` 的第二个 C# 实现。
> 因此它对"这段语义在 C# 里怎么写"极有参考价值，**而对"这段行为对不对"没有裁决权**。

## 一、指纹

| 项 | 值 |
|---|---|
| 仓库 | `E:\GitHub\Cordis.NET`（`gentt1024/Cordis.NET`，GitHub 公开发布） |
| 锁定 commit | `177ddd5dbd63573794ae5b3ee0c30eb990f07a9e`（第 30 次提交，工作树干净，792 个受版本控制的文件） |
| 锁文件 | `porting/reference-lock.cordisnet.json` |
| 包 ID / 命名空间 | `Cordis.NET.*` / `Cordis.*` |
| **NuGet 发布** | **已发布**：`Cordis.NET.Core` 最新 **`0.2.1-alpha.1`**（nuget.org，最近 8 个版本全是 alpha，两天前还在发）；另有 `Cordis.NET.Composition` / `.Hosting` / `.Extensions` / `.AspNetCore` / `.Clr` / `.JavaScript` / `.Tool`。⇒ **技术上随时可以引进来**，所以"引不引"必须显式决策，不能默认 |
| 工程基线 | `net10.0`、LangVersion **14.0**、nullable enable、`TreatWarningsAsErrors`、SDK `10.0.111`（`rollForward: disable`） |
| 上游基线 | `upstream.lock.json`：harness **`687f282e8625c6b8d11ff58211a90524be2e4317`**、`vendor/cordis` **4.0.4**、release `0.2.1-rc.2` |
| AOT | **部分支持**：`Core`/`Composition` 声明 `IsAotCompatible=true`；`Clr` 明确 `IsAotCompatible=false` + `IsTrimmable=false`（CLR 插件加载本质是反射重活） |
| 规模 | **343 个 `.cs` / 92,243 行**；测试栈 xunit 2.9.3 + xunit.runner.visualstudio；许可证 **MIT** |

⚠️ **它的工程基线与本仓几乎逐条相同**（`net10.0` / LangVersion 14 / nullable / 警告即错误）——
这不是巧合，是同一个年代的 C# 移植。这意味着它的写法**在本仓能直接编译**，
不需要"降级适配"这一层。

## 二、它是什么（以及不是什么）

`README.md` 的自述是 "a faithful, idiomatic .NET port of the DSH-maintained Cordis runtime and
its application infrastructure"。交付形态是 **7 个 NuGet 包**：

| 包 | 职责 |
|---|---|
| `Cordis.NET.Core` | 插件、服务注册与生命周期（对应本仓 `Dsh.Cordis`） |
| `Cordis.NET.Composition` | 配置组合与**运行期热更新** |
| `Cordis.NET.Clr` | 独立 CLR 插件的加载与制品 |
| `Cordis.NET.Hosting` | 接入 Microsoft Generic Host |
| `Cordis.NET.AspNetCore` | HTTP/WebSocket 适配 |
| `Cordis.NET.Extensions` / `.JavaScript` / `.Tool` | 运行时扩展、配置表达式求值（**Jint**）、`cordis` CLI |

**它不是什么**：它**不是**本仓的替代品，也不是上游 dsh 的其余部分。它只覆盖 cordis 运行时这一层
（加上它自己那一层的组合与 CLR 插件能力），**不覆盖** `app-boot`、`profile-boot`、`apps/cli`。

⚠️ 它的 `upstream.lock.json` 自己写着 `"purpose": "Pinned behavior baseline; not by itself
evidence of conformance"` —— **锁了基线不等于行为对得上**。这句自陈比很多文档都诚实，
本仓引用它时也照这个口径：**它提供的是"另一种译法"，不是"正确答案"**。

## 三、可借的四种形状（本文的主体）

### 3.1 `Cordis.Core` 与本仓 `Dsh.Cordis` 文件一一对应 ⇒ 逐文件对照最省事

| `Cordis.NET/src/Cordis.Core` | 本仓 `src/Dsh.Cordis` |
|---|---|
| `Fiber.cs` / `FiberState` 相关 | `Fiber.cs` / `FiberState.cs` ✔ 同名 |
| `Effect.cs` / `EffectHandle.cs` | `Effect.cs` / `EffectHandle.cs` ✔ 同名 |
| `Plugin.cs` / `Context.cs` | `Plugin.cs` / `Context.cs` ✔ 同名 |
| `EventsService.cs` / `ReflectService.cs` / `TypedEvents.cs` | `EventService.cs` / `ReflectService.cs` / — |
| `Configuration.cs` ＋ `Configuration.{Annotations,References,Serialization}.cs` | `ConfigValidation.cs` / `ServiceConfig.cs`（**本仓更细**，按上游 `vendor/cordis` 拆开） |
| `Runtime.cs` / `ExecutionContext.cs` / `IEventFilter.cs` | `Scope.cs` / `RegistryService.cs` |
| （无） | `CordisException.cs` / `DisposableList.cs` / `JsonText.cs`（本仓自有的三件） |

⇒ **它比本仓多的是 `Composition` / `Settings` / `Remote` / `Clr` / `Hosting` 那几层**，
少的是本仓按上游 TS 拆得更细的 `Configuration.*` 三件。**逐文件对照时以本仓的拆法为准**
（那是照上游 TS 逐行读出来的），它提供的是"同一段语义在 C# 里的另一种排布"。

### 3.2 `Cordis.Clr`：CLR 插件加载 —— 对本仓 `C229` 那条 gap 有直接价值

`C229` 是"『包表 → 插件源』在仓内没有实现"，而 `C229` 挡着的正是 `--dump-config-schema` 的 CLI 壳。
`Cordis.Clr` 恰好是这件事的 C# 形态：**怎么把"按一张表加载出一个插件"在 C# 里组织**
（制品发现、加载上下文、注册与服务可见性）。

⇒ **只借写法，不借行为**：上游 dsh 走的是 `profile-resolution/` 那套（本仓明确不移植那个包），
本仓那条路还没开工。借它的**组织形态**，判据仍按上游 dsh 的语义写。

### 3.3 `docs/compatibility.md`（522 行）：逐条记着"哪些上游行为在 C# 里要换写法"

它的 `AGENTS.md` 要求"read `docs/compatibility.md` before changing behavior and record adaptations
explicitly"，于是那份文档是**逐条适配日志**：`Scoped .NET caller adaptation`、`Numeric enum projection`、
`Group withdrawal persistence correction`、`Module export and Typert continuation`…

⇒ **它是线索，不是结论**。粒度是"一次发布一条适配"，不是"上游行为 → C# 表达"的对照表；
用它来找"这段语义在 C# 里会撞上什么"很有效，用它来定"本仓该怎么判"不行。
⚠️ 它的条目也带着 Cordis.NET 自己的取舍（它的 `Composition` 走的是 cordis 的 composition，
与本仓 `ProfileContext` 那一套**不是同一件事**，见第四节）。

### 3.4 它的 `reference/` 目录：一整套"跑上游原测试"的脚手架

`reference/` 下有 `run-reference.mjs`、`collect-candidate-tests.mjs`、`scenarios.mjs`、
`candidate-patches/`、`probes/`、`upgrade-profile.mjs` —— 它**把上游 TS 的原测试拉下来直接跑**
（`candidate-adaptation.json` 记的是"上游 TS 在 Windows 上的路径适配"这个本地 patch）。

⇒ 值得看的是**它怎么把上游测试拉成自己的门禁**这条思路：上游有 712 个 golden `.jsonl` 与一整片
vitest 用例，**在 TS 侧跑一遍**是比"读上游代码推语义"强得多的证据。本仓目前对上游 TS 的依赖
是"读代码 + Node 实测"，**这一条是可借鉴的方向**（但它需要 Node 运行时，本仓的 e2e 目前无此依赖）。

## 四、五处不能借

1. **行为裁决权**：它是同一份 TS 的**第二个** C# 实现，**两边都可能译错**。裁决权只在
   `E:\GitHub\deepseek-harness`（`687f282e`）。任何"两边都这么做"都要回 TS 核。
2. **`Cordis.Composition` ≠ 本仓 `ProfileContext`** ⚠️ **这一条最容易出事**：
   本仓的 `composeProfile` / 五层补丁叠放（`ProfileContext`）是照**上游 dsh 的 `profile-boot`** 写的，
   自成一套；cordis 的 composition 是**插件配置组合**。两者混用会把"dsh 的五层补丁"
   悄悄换成"cordis 的 composition 语义"，而后者本仓**连 vendored cordis 的 composition 那一层都还没移植**。
   ——这类"同名不同事"的替换**测试可能全绿**。
3. **不借 DTO / 命名 / 包结构**：`Cordis.*` 命名空间、`Cordis.NET.*` 包 ID、它的 `Composition` API 形状
   一律不作共用类型（沿用 `00-reference.md` 既有的"不借清单"条款）。
4. **不借它的发布流程与版本策略**（`0.2.1-alpha.1`、双语文档、生成式 Remote 契约）——本仓的基线是
   MAF 1.23.0 ＋ 上游 dsh `0.2.1-rc.2`，与它的发布节奏无关。
5. **不借它的 Jint 依赖**：`Cordis.NET.JavaScript` 用 **Jint** 求值配置表达式，而本仓的
   `app-boot` 配置表达式走的是**上游 TS 那条路**（本仓 `Dsh.Boot.AppBoot` 里已有对应实现）。
   引入 Jint 等于换一条语义路。

## 五、工程基线冲突（不能混编）

**基线原本不冲突**（net10.0 / LangVersion 14 / nullable / 警告即错误 —— 与本仓当时一致；本仓 2026-10-31 升到 net11.0 / LangVersion 15，见 §186，差别只在 TFM 与语言版本，四条纪律不变），
但**独立性红线要加一条**：

- `Dsh.slnx` / `*.csproj` / `*.props` / `*.targets` **禁止** `Cordis.NET.*` 的包/项目引用；
  `*.cs` 里禁止 `Cordis.*` 命名空间的使用（`T007` 扫描名单加 `Cordis.NET.*` 与 `Cordis.`）。
- ⚠️ **命名空间相近是个真风险**：本仓是 `Dsh.Cordis`，它是 `Cordis.*`。规则要写死
  "扫 `Cordis.` 开头**且不是** `Dsh.` 开头"，否则将来一个 `using Cordis.Core;` 能悄悄进来
  ——而 `Cordis.Core` 与本仓 `Dsh.Cordis` 的类型名高度重合（`Fiber` / `Plugin` / `Context`），
  混编时**编译器不一定会拦**（不同命名空间同名类型要写全名才能消歧，于是"以为在用本仓的"会编译失败——
  失败是好的；但若将来引入 `global using` 或别名，就会静默）。
- `Cordis.NET.*` 的包**不得**出现在 `Directory.Packages.props`（CPM）——与"MAF 只被 `Dsh.Agent.Maf`
  引用、1.28.0 在 CPM 只出现一次"是同一条纪律的推广。

## 六、三借三不借

| 借 | 不借 |
|---|---|
| **写法**：`Cordis.Core` 里同一段语义的 C# 排布（泛型约束、`ref struct`、事件过滤器的实现方式） | **行为**：它的任何"行为等价"声明；裁决权只在 `687f282e` |
| **形态**：`Cordis.Clr` 的"按包表加载插件"的组织方式（本仓 `C229` 的写法参考） | **组合语义**：`Cordis.Composition` 与本仓 `ProfileContext` 不是一回事 |
| **线索**：`docs/compatibility.md` 里"这段在 C# 里会撞什么" | **依赖与发布**：Jint、它的包/命名/版本策略、Remote 生成链 |

## 七、它对 B3 / B4 的直接贡献

- **B3（循环·工具·提示词）**：本仓这一批**基本未开工**（`Dsh.Agent` / `Dsh.Tools` 都不存在）。
  `Cordis.NET` 不覆盖 agent 循环与工具（那是 dsh 的 `core/agent`、`agent-loop`、`tools`，不在 cordis 里），
  ⇒ **它对 B3 没有直接帮助**，B3 的行为源仍是上游 dsh 的那三个包。
- **B4（装配与 CLI）**：`Cordis.NET.Composition` / `.Settings` / `.Hosting` **不是**本仓 B4 要移植的东西
  （本仓 B4 照的是上游 dsh 的 `app-boot` 与 `apps/cli`），
  但 `Cordis.Clr` 对 `C229` 有写法价值；`.Hosting` 的 Generic Host 接线对本仓 `Dsh.Boot.Host`
  的形状有旁证意义（**仅形状**）。

## 八、同步策略（实现参考 F）

- **每月**复查一次（与其它参考项目同档）。它跟的是**同一个上游 commit**，
  所以"上游动了 ⇒ 它动"是最省心的跟进方式。
- 复查时**先看 `upstream.lock.json`**：它的 harness commit 一旦与本仓 `reference-lock.json`
  **分叉**，它的参考价值就要**降级**（变成"另一个版本的 cordis 的 C# 译法"）——
  这时它只能提供写法，不能再提供"同一基线的第二种译法"这层旁证。
  ⚠️ 这一格**现在是同一个 commit**，是它当前价值最高的唯一理由。

## 九、引入形态的决策：读本 / 生产依赖 / 测试侧对拍

`Cordis.NET.Core` **已经发布在 nuget.org 上**（`0.2.1-alpha.1`，最近 8 个版本全是 alpha，
两天前还在发新版），所以"引入成依赖"在技术上随时可行。**决策必须显式做，不能默认。**

| 形态 | 结论 | 理由 |
|---|---|---|
| **只作读本**（实现参考 F） | ✅ **当前采用** | 不动依赖图、不动 `Dsh.slnx`、不动 CPM；可借的四种形状（第三节）已经拿到 |
| **生产依赖**（`PackageReference` 顶替 `Dsh.Cordis`） | ❌ **否决** | 见下方五条 |
| **测试侧对拍**（只进 `test/`） | ⏸ **待决策** | 价值最高，但要动 `T007` 红线与 CPM ⇒ 一次显式决策 |

### 9.1 为什么否决生产依赖（五条）

1. **覆盖不到主体。** 上游 vendored cordis 只有 **2,696 行 / 9 个 TS 文件**；dsh 的量在
   `packages/`（646,340 行）与 `apps/cli`。`Cordis.NET` **不覆盖** `app-boot`/`profile-boot`/`apps/cli`
   ——本仓 B4 整批（10,360 行 / 49 文件 / 105 个测试文件）都在它射程之外。
2. **锁的是"另一个人的翻译"。** 本仓整套验证方法论是"读上游 TS + Node 实测"，
   期望值直接来自上游。引依赖 ⇒ 期望值来源从"上游 TS"变成"`gentt1024` 对 cordis 的理解"，
   **"行为等价于 dsh"被偷换成"行为等价于 Cordis.NET"**。
   它自己的 `upstream.lock.json` 写着 `"purpose": "Pinned behavior baseline; not by itself evidence of conformance"`。
3. **代价已经写在代码里。** `Dsh.Cordis` 被本仓 **20 个工程、74 个 `.cs` 文件**引用
   （B1–B4 全建在上面）——换内核不是"引入依赖"，是**推倒已完成的批次**；
   而且类型形状不同（它有 `Runtime.cs`/`ExecutionContext.cs`，本仓是 `Scope.cs`/`RegistryService.cs`；
   配置层它合并了，本仓按上游 TS 拆成三件）。
4. **版本节奏不由我们控。** 它每几天一个 alpha；本仓规则是"基线由 `Directory.Packages.props`
   那一行定义，升级是显式决策"。把**内核**交给一个 alpha 节奏的第三方，
   等于把"改一行震全仓"的位置交给别人的发版节奏。
5. **撞三条红线。** `Cordis.NET.*` 进 `Dsh.slnx`/CPM ⇒ 撞"`Dsh.slnx` 永不含参考项目名"
   与"MAF 只被 `Dsh.Agent.Maf` 引用、1.28.0 在 CPM 只出现一次"的推广；
   且 `Cordis.NET.Clr` 是 `IsAotCompatible=false` + `IsTrimmable=false`。

### 9.2 测试侧对拍：价值与形态（待决策）

**它补的是本仓现在最大的方法论缺口**：判据能变红只证明"实现被改坏"，
**不证明"实现本来就对"**——期望值历来只有两列来源（上游 TS 字面量、Node 实测），
缺"第二份独立实现"这一列。三方一致（上游 TS → 本仓 C# → `Cordis.NET`）是强证据；
不一致 ⇒ 回 TS 核。

**形态要求（若将来决策）**：

| 项 | 要求 |
|---|---|
| 落地位置 | **只进 `test/`**，独立工程，**不挂进 `Dsh.slnx` 的生产图** |
| 引用方式 | 只作 `PackageReference`，**`src/` 一律不碰** |
| 判据 | "对拍结果一致"，**不是**"它的类型进我们的 API" |
| 期望值 | **仍只来自上游 TS**——对拍是交叉验证，不是期望值来源 |
| 流程 | 按 MAF 基线那套走：决策记录 + 独立工程 + 只读上游断言；并同步改 `T007` 红线与 CPM |

### 9.3 它指出的另一个缺口（与本片无关，但记在这）

`Cordis.NET` 用 `scripts/verify.py --dsh … --origin …` **把上游 TS 的原测试拉下来跑**。
本仓 e2e 目前只有"读代码 + Node 实测"，**没有"跑上游原测试"这一层**。
⇒ 这是**方向**，不是已完成的门禁；上游有 712 个 golden `.jsonl` 与一整片 vitest 用例，
在 TS 侧跑一遍是比"读上游代码推语义"强得多的证据。

> **口径提醒**：本仓对"行为"的判断权仍然只属于 `687f282e`。F 的价值是
> "**另一种译法**"，不是"正确答案"——引用它时永远要带这句。
