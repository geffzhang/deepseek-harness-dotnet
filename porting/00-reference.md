# 参照物锁定（一源七参考）

- 项目：**DeepSeek Harness .NET**
- 方向：`typescript (Node.js / Cordis)` → `csharp (net11.0 / Microsoft Agent Framework)`
- **落位（2026-10-23 变更）**：`E:\GitHub\deepseek-harness-dotnet` —— **本仓自建解决方案**，不再嵌入任何既有宿主
- 建立日期：2026-10-23
- 移植路径：**行为等价重写**（见 `05-roadmap.md` 第 0 节）

## 零、一个行为源，七个实现参考

| 参照物 | 角色 | 有裁决权吗 | 指纹文件 |
|---|---|---|---|
| `deepseek-harness`（`dsh`） | **行为源**：协议、事件、持久化格式、顺序与错误语义 | ✅ **唯一裁决者** | `reference-lock.json` |
| `openclaw.net` | **实现参考 A**：项目切分、AOT 手法、工程基线属性组合、Agent 接线 | ❌ 只提供范式 | `reference-lock.openclaw.json` |
| `agent-framework/dotnet`（MAF） | **实现参考 B**：`AIAgent` 契约、`AgentSession`、流式更新、装饰链 | ❌ 只提供契约形状 | `reference-lock.agentframework.json` |
| `SharpClawCode` | **实现参考 C**：同类 C# 编码 Agent 的既成形状、MAF 1.23.0 的实际用法与已踩的坑 | ❌ 只提供旁证 | `reference-lock.sharpclaw.json` |
| **`Thalos.NET`** | **实现参考 D**：**架构护栏与契约测试怎么写**——分层/反射/依赖规则变成会红的测试，存储实现的可继承契约测试，错误码纪律 | ❌ 只提供验证形式 | `reference-lock.thalos.json` |
| **`aihappey-agents`** | **实现参考 E**：**HTTP 边界的回放落点**、agent 投影方向、凭据隔离纪律 | ❌ 只提供方法旁证 | `reference-lock.aihappey.json` |
| **`Cordis.NET`** | **实现参考 F**：**同一份上游 cordis 的第二个 C# 移植**（锁在**同一个** upstream commit `687f282e`）——`Cordis.Core` 的 C# 排布、`Cordis.Clr` 的插件加载形态、`docs/compatibility.md` 的适配线索 | ❌ 只提供写法与线索（两边都可能译错；`Cordis.Composition` ≠ 本仓 `ProfileContext`） | `reference-lock.cordisnet.json` |
| **`node-api-dotnet`** | **实现参考 G**：**C# 侧对 JS 值语义的完整建模**——`JSValueType` 把 `Undefined` / `Null` 拆成两个成员、`Number` 与 `BigInt` 分开、`JSValue.ToObject()` 的降级表；以及"微软自家仓库的工程基线组合"（`Directory.Packages.props` ＋ 源生成器 ＋ AOT 目标框架按 SDK 探测切换） | ❌ 只提供 JS 值语义的**第三列对照**（它面对的是活的 V8，本仓面对的是 JSON 树）；**不提供 XID/Unicode 标识符表**（`src/` 里零命中）；不提供任何 dsh 语义 | `reference-lock.nodeapidotnet.json` |

**一句话**：**行为只照 dsh；写法与验证方式从七个参考里挑，由本项目自己的工程基线定稿。**

> **这句话与上一版的区别，必须记清楚。** 上一版是"行为照 dsh，写法照 OpenClaw.NET，Agent 外壳照 MAF，坑照 SharpClawCode"——那是**分工制**：三个参照物各管一段，各段内它说了算。
>
> 现在是**参考制**：六个 C# 项目都只是可选素材，任何一条写法决策的最终依据是**本项目的工程基线**（`Directory.Build.props` + `05-roadmap.md` 技术选型表）与**dsh 的行为要求**。参考项目之间打架时，不再需要"谁赢了"，只需要"哪个更贴合我们的基线"。
>
> 这个转变的现实收益：**不再被别人的包版本、工程属性、会话模型、插件模型绑架**。现实代价：**所有基础设施都要自己写一遍**（见第 7 节的连带影响，估算回升 20–27 人日）。

### 七个参考的分工（各自"不重叠的那一份"）

| 参考 | 唯一能提供的东西 | 明确不提供 |
|---|---|---|
| A `openclaw.net` | 与本仓同构的工程基线（AOT + 源生成 + CPM）该怎么配 | 行为、版本（它的 MAF 是 1.10.0） |
| B MAF | `AIAgent` / `AgentSession` 的真实契约 | 回合语义 |
| C `SharpClawCode` | **1.23 线的 API 形状历史证据**（本仓基线已升 1.28.0） + 七处已踩的坑 | 工程基线（C# 13 / 无 AOT / xunit 2.9.3） |
| D `Thalos.NET` | **怎么让架构约束不靠自觉**（ArchUnitNET + Roslyn 扫描 + 契约测试基类） | 行为、依赖生态（ZeroAlloc 全家）、TFM（`net8.0;net10.0`） |
| E `aihappey-agents` | **回放该落在 HTTP/线路层**；一个"方向刚好相反"的校准样本 | 行为、可运行性（**不能独立构建**）、TFM（`net11.0` rc） |
| F `Cordis.NET` | **同一段 cordis 语义在 C# 里的第二种译法**；`docs/compatibility.md` 里"这段在 C# 里会撞什么"；"把上游原测试拉下来跑"的门禁思路 | 行为裁决权；`app-boot` / `profile-boot` / `apps/cli`（**它不覆盖**）；组合语义（`Cordis.Composition` ≠ 本仓 `ProfileContext`） |
| G `node-api-dotnet` | **`undefined` 与 `null` 在 C# 侧可以怎样分开建模**（`JSValueType.Undefined` / `.Null` 两个成员）、`Number` 与 `BigInt` 分开的边界、以及微软自家仓库"按 SDK 探测切 AOT 目标框架"的写法 | 行为裁决权；**Unicode / XID 标识符**（`src/` 零命中 —— 本仓 XID 表只能从引擎生成）；我们的 JSON 树契约（它是活的 V8 桥，`undefined` 是真实值，我们是反序列化后的树） |

> **F 的加入改变了什么、没改变什么。**
>
> 改变：**多了一份"独立第二译本"**。本仓的期望值历来只有两列来源（上游 TS 的字面量、Node 实测），
> 判据能变红只证明"实现被改坏"，**不证明"实现本来就对"**；F 提供了第三列的候选。
> 另有一处方法论缺口被它指出来：它用 `scripts/verify.py --dsh … --origin …` **把上游 TS 的原测试拉下来跑**，
> 而本仓 e2e 目前只有"读代码 + Node 实测"，**没有"跑上游原测试"这一层**。
>
> 没改变：**裁决权仍然只属于 dsh**。F 与本仓锁在**同一个** upstream commit `687f282e` 上，
> 这是罕见的有利条件，但它给的仍然是"另一种译法"——
> 它自己的 `upstream.lock.json` 就写着 `"purpose": "Pinned behavior baseline; not by itself evidence of conformance"`。
>
> ⚠️ **F 不得升级为生产依赖**：`Dsh.Cordis` 已被 **20 个工程、74 个 `.cs` 文件**引用（B1–B4 全建在上面），
> 换内核等于推倒已完成的批次；而 cordis 只占上游 2,696 行 / 9 个 TS 文件，
> **它覆盖不到 dsh 的主体**（`packages/` 646,340 行与 `apps/cli`），
> 本仓 B4 整批（10,360 行）都在它射程之外。
> **将来若要利用它，唯一可接受的形态是测试侧对拍**（只进 `test/`、只作 `PackageReference`、`src/` 一律不碰），
> 那是一次**显式决策**，按 MAF 基线那套流程走——见 `12-reference-cordisnet.md` 第九节。

> **G 的加入改变了什么、没改变什么。**
>
> 改变：**`C004`（"`undefined` 与 `null` 在本仓同形"）多了一个第三方对照**。G 把二者拆成
> `JSValueType.Undefined` 与 `JSValueType.Null` 两个成员——但**这不是"G 证明本仓错了"**：
> G 面对的是**活的 V8**（`undefined` 是一个真实存在的值，`ToObject()` 要能原样往返），
> 本仓面对的是**反序列化之后的 JSON 树**（`undefined` 在 JSON 里根本不存在，它只剩"这个键不在场"）。
> 同一组 JS 语义在两种承载下**可以且应该**不同，所以 `C004` 维持原判；G 提供的是"如果要保留这个区分，
> 该长什么样"的现成形状。**判据仍由 `JsonSchemaNode.TryRead` 的"在场/有值"两个返回值承担。**
>
> 没改变：**裁决权仍然只属于 dsh**；`Dsh.slnx` 永不含 `NodeApi.*`；**它不提供 XID 表**——
> `py-types.ts`（B3.6e）需要的 `XID_Start` / `XID_Continue` 在 G 的 `src/` 里零命中，
> 那两个属性只能从引擎生成（`porting/scripts/gen_xid_tables.mjs`）。

> **D 与 E 的加入改变了什么、没改变什么。**
>
> 改变：本仓原先"架构纪律"只写在 README 里靠 `grep` 与自觉（`04-layers-and-seams.md` 自查项、`06-target-reference.md` 引用约束表）。现在有了 D 的样板，这些可以变成 `tests/Dsh.Architecture.Tests` 里 21 条会红的规则；线路形状测试也从"起一个 mock server 进程"变成"喂录制的 `.jsonl` 字节"（E 的做法）。
>
> 没改变：**行为裁决权仍然只属于 dsh**。D 借的全是"怎么验证"，E 借的只有"验证落在哪一层"。这两个参考加起来**没有提供一条行为决策**——这是它们能被安全引入的前提。若哪天它们开始影响"dsh 应该输出什么"，就是参考制失控的信号。

## 一、行为源指纹

| 项 | 值 |
|---|---|
| 仓库 | `E:\GitHub\deepseek-harness`（origin: `deepseek-ai/deepseek-harness`） |
| 锁定版本 | `master` @ `687f282e8625c6b8d11ff58211a90524be2e4317` |
| 产品版本 | `dsh 0.2.1-rc.2`（commit: "Merge pull request #6408 … release-dsh-0.2.1-rc.2"） |
| 提交时间 | 2026-10-17 15:22:43 +0800 |
| tree hash | `f127f0f96a815eac4dea336a2ae0d9cd0f2aa82d` |
| 历史提交数 | 22,395 |
| 受版本控制文件数 | 16,297 |
| 工作区状态 | clean（`dirty files: 0`） |
| 指纹文件 | `reference-lock.json` |
| 许可证 | MIT（`LICENSE`）；第三方披露见上游 `THIRD_PARTY_NOTICES.md` |

> 本仓库是**独立分发**还是**衍生作品**，取决于是否复制上游源码。行为等价重写不复制源码，但协议、事件名、持久化格式来自上游，须保留 MIT 声明与来源说明。此点列入 `03-acceptance.md` 的未闭合风险。

## 二、实现参考指纹

| 项 | `openclaw.net` | `agent-framework/dotnet` | `SharpClawCode` | `Thalos.NET` | `aihappey-agents` | **`Cordis.NET`** |
|---|---|---|---|---|---|---|
| 角色 | 实现参考 A | 实现参考 B | 实现参考 C | 实现参考 D | 实现参考 E | **实现参考 F** |
| 锁定版本 | `108eb8c321dd29ee7216ce27dd234b7401ab5a74` | `a8e284ca8ce7c2a6b4a4641ef35e131d75a5cda3` | `4ee795ef0b96c361b5b80447da1ccedf4e0789b7` | `89d4bffa4d7c91bb43f17c2c3ca64449368b7d69` | `4263d835e9d4ed7ea1fd3a991176902e7e749b82` | `177ddd5dbd63573794ae5b3ee0c30eb990f07a9e` |
| 提交数 / 文件数 | 1,153 / 1,836 | 3,664 / 5,550 | 91 / 953 | 443 / 680 | 248 / 164 | **59 / 792** |
| tree hash | 见指纹文件 | `70516d8392dd4d2fc866dc441587c15b6fa6041f` | `21e3b04973f96c7770636100769ce43e1961986c` | `1b81f96dfe706cc061cd3e4df9528cdba9fb55e2` | `8f1c6b72e98e7c95c0adf2dc168e168a85d3ab96` | `1b2d444beaf11eb290bb074cad29447b06084b20` |
| **钉的上游 dsh commit** | — | — | — | — | — | **`687f282e8625c6b8d11ff58211a90524be2e4317`**（**与本仓 `reference-lock.json` 同一 commit**；`vendor/cordis` 4.0.4、release `0.2.1-rc.2`） |
| TFM | `net11.0`（SDK `11.0.100-rc.3.26522.148`，RC） | —（库） | 见仓库 | `net8.0;net10.0` | `net11.0`（SDK 11 rc） | `net10.0`（SDK `10.0.111`，`rollForward: disable`） |
| `LangVersion` | 15 | —（库） | 13 | 13 | 未指定 | **14.0** |
| AOT | `TrimMode=link` + `IsAotCompatible` | 库侧不强制 | 未声明 | **未全局声明**（仅 `Sandbox.Host` + 一个 NativeAOT 冒烟项目） | 未声明 | **部分支持**：`Core`/`Composition` 声明 `IsAotCompatible=true`；`Clr` 明确 `IsAotCompatible=false` + `IsTrimmable=false` |
| 钉的 MAF 包 | `Microsoft.Agents.AI` **1.10.0** | —（它就是 MAF） | **1.23.0** | **1.25.0**（M.E.AI 10.11.0） | **1.25.0**（M.E.AI 10.11.0） | **不适用**（它不依赖 MAF） |
| 测试栈 | xunit.v3 + NSubstitute | — | xunit 2.9.3 + FluentAssertions | xunit 2.9.3 + AwesomeAssertions + NSubstitute 6.2 + **ArchUnitNET** | xunit 2.9.3（无断言库） | xunit 2.9.3 + xunit.runner.visualstudio |
| 规模 | 见仓库 | 见仓库 | 793 `.cs` / 63,370 行 | **593 `.cs` / 93,172 行** | **119 `.cs` / 23,508 行** | **343 `.cs` / 92,243 行** |
| 可构建性 | 可 | 可 | 可 | 可（本机 SDK 需匹配 `10.0.100`+`latestFeature`） | **不可独立构建**（缺 `E:\GitHub\aihappey-ai`） | 可 |
| 许可证 | 见上游 `LICENSE` | MIT | MIT | MIT | 见上游 `LICENSE` | **MIT** |

### MAF 基线：`Microsoft.Agents.AI` **1.28.0**（2026-11-09 与 openclaw.net 对齐，单点锁定）

| 项 | 值 |
|---|---|
| 本项目基线 | **1.28.0**，与 `openclaw.net/Directory.Packages.props:45` 一致，写在根 `Directory.Packages.props`，全仓唯一出处 |
| 为何 2026-11-09 从 1.23.0 升到 1.28.0 | 用户显式决策：**与 openclaw.net 对齐**。上一版基线 1.23.0 的理由是「唯一有同版本可编译证据 + 同品类实现」（`SharpClawCode`），而 D/E 的 1.25.0 只是产品框架；现在 openclaw.net 已升到 1.28.0 且同组织双仓共用外壳基线，这构成「我们非升不可」的理由，不是「别人升了」的自动跟进（第三条纪律仍成立）。升级代价见下一行：1.23 线的活证据失效 |
| 1.28.0 的 API 活证据 | `openclaw.net` 的 `Directory.Packages.props:45` ＋ 其 MAF 适配器（同组织、同版本、可编译）。⚠️ `SharpClawCode` 钉的是 1.23.0，**不再是同版本证据**，降级为「1.23 线的历史形状」；它记录的 `AIAgent` 受保护成员签名在 B3.5 开工前必须用 1.28.0 包内 XML 文档 + openclaw.net 用法逐条复核 |
| 1.10.0 / 1.23.0 / 1.25.0 的位置 | 都是**对照**，不构成约束（`N007`）；1.25.0 另记版本漂移观察（`N009`）；1.23.0 于 2026-11-09 成为本仓的旧基线 |
| 升级纪律 | 升级即换基线：改 `Directory.Packages.props` 一处 + 重跑 B3.5 验收表 + 记一行包版本变更。**不写条件编译垫片，不追求多版本兼容** |
| 传递依赖 | `Microsoft.Extensions.AI.Abstractions` 由 1.28.0 的 nuspec 决定（**10.11.0**），**不手写**；2026-11-09 已由 10.10.1 同步升级，并与 openclaw.net 一致。`CentralPackageTransitivePinningEnabled=true` 下写 10.10.1 会触发 NU1605 |

> **一条必须说清的判断**：基线升到 1.28.0 之后，「读 main 推断行为」仍是**允许但需交叉验证**。凡涉及受保护成员签名、序列化形状、`AIContent` 派生集合这三类，必须找同版本的可编译产物（`openclaw.net`）或 1.28.0 包内 XML 文档来核；`SharpClawCode`（1.23.0）只能当历史线索。

> **1.25.0 与 1.28.0 之后要重申的一件事**：参考 D、E 都跑在 1.25.0 上，说明 1.23 → 1.25 这条路通；但它们不是升级理由。2026-11-09 的升级是**用户显式决策**（与 openclaw.net 对齐），不是自动跟进；判据仍是「我们非升不可」，这条写在 `07-agent-runtime-maf.md` 第九节。

## 三、规模指纹（决定范围裁剪的硬数据）

统计口径：`.ts` / `.tsx`，排除 `*.test.ts` / `*.spec.ts` / `*.e2e.ts`，排除 `node_modules`、`dist`、`build`、`target`、`snapshots`、`website`、`.pnpm`。**由 `scripts/count-scale.py` 复算，改口径必须同步改账本。**

| 维度 | 数量 |
|---|---|
| TS/TSX 生产源码总量 | **646,340 行 / 3,681 个文件** |
| 测试文件 | **2,155**（全仓）；其中 `packages/` 与 `apps/` 内 **2,004** |
| 包总数（含 apps、vendor） | **356** 个 `package.json` |
| `packages/<group>/<pkg>` 分组 | 55 组 |
| 会话事件类型 | **62** 种（`KNOWN_SESSION_EVENT_TYPES`） |
| 会话格式版本 | **4**（含 v0→v1→v2→v3→v4 迁移链，共 5 个 format 包） |
| 工具目录 | `docs/tool-catalog.md` 2,824 行 |
| 配置目录 | `docs/config-catalog.md` 4,801 行（由 `--dump-config` 派生） |

### 分层规模（按移植批次切分，源码行数）

| 批次 | 内容 | 行数 | 文件 | 测试文件 |
|---|---|---|---|---|
| B0 | 插件内核（cordis / schemastery / cosmokit / loader / util） | 6,967 | 34 | 3 |
| B1 | LLM 适配与流（llm / llm-deepseek / retry / token-meter） | 8,943 | 53 | 42 |
| B2 | 会话日志与持久化（session / jsonl / format 迁移 / projection） | 16,860 | 78 | 87 |
| B3 | 循环·工具·提示词（agent / agent-loop / tools / system-prompt） | 11,175 | 29 | 50 |
| B4 | 装配与 headless CLI（app-boot / bundle-base / cli / settings / credentials） | 10,360 | 49 | 105 |
| B5 | 协议服务（sdk protocol+server+client / acp） | 4,100 | 18 | 23 |
| **脊柱合计** | **B0–B5** | **58,405** | **261** | **310** |
| T | 测试基建（llm-replay / llm-mock-server / session-snapshot / testkit） | 7,201 | 16 | 12 |
| U | 产品 UI（`packages/client` + `apps/web` + `apps/desktop`） | 168,434 | 1,248 | 701 |
| — | 其余（`scripts/` 工具链 + 未纳入批次的产品能力：experimental / api / extensions / subagent / fs / shell / ssh / mcp / sandbox …） | 580,734 | — | — |

**结论（§935 起范围变更）：**首批脊柱 B0–B5 为 58,405 行；T 测试基建 7,201 行（支撑，不计产品面）；U 全量 UI 为 270,412 行（1,627 文件）；其余产品能力 265,831 行；`scripts/` 44,491 行非产品、不计入产品面。**新口径产品面分母 = 58,405 + 270,412 + 265,831 = 594,648 行，占全仓生产源码 92.0%。** UI 目标改为 **AvaloniaUI 等价移植**，原 React/Electron/Web 技术栈不再逐行复刻；`Dsh.Desktop` 现有壳未等同完成 U。

> 数据可复算：以 `reference-lock.json` 锁定的 commit 为准，重跑 `porting/scripts/count-scale.py --repo <参照仓>`。

## 四、架构事实（移植必须尊重的既有设计）

1. **一切皆插件**。模型适配器、工具注册表、会话日志、Agent 循环本身都是插件，通过 `ctx.plugin()` 挂载，注册即"可逆副作用"（effect），插件卸载时回滚。
2. **内核极小，依赖极广**。`vendor/cordis` 仅 2,696 行，却被 **351** 个包依赖；`vendor/schemastery`（配置 schema 校验，962 行）被 **167** 个包依赖。这两个包是"改一行震全仓"的位置。
3. **配置即产品**。profile / bundle / patch 三层 YAML 叠加，`dsh --profile web --dump-config` 打印完整插件树，任何一行都能被 patch 替换 → 配置合并语义是**可观察行为**，不是内部实现。
4. **会话日志是唯一耐久真相**。62 种事件类型写入 JSONL（`session-persistence-jsonl`，含 zstd 压缩），读取时有严格准入：遇到本构建不认识的必需事件类型即拒绝解释整份日志（除非事件带 `ignorable` 标记）。
5. **事件分发有五种模式**：`emit`（同步广播，忽略返回值）、`parallel`（并发等待）、`serial`（顺序等待至 bail）、`bail`（同步短路）、`waterfall`（环绕式 `next` 组合）。这五种语义必须逐字对齐——Agent 循环、工具管线、提示词装配全靠它们排序。
6. **循环有双队列**：steering（插话，追求及时性）与 follow-up（会后待办，追求完整性），且并行工具调用默认上限 `DEFAULT_MAX_PARALLEL_TOOL_CALLS = 10`。
7. **错误是数据**：工具失败、适配器失败、截断都以结构化结果/终态事件表达，而不是跨层抛异常。

## 五、资产清单（分"契约"与"范式"两类）

### 5.1 行为源提供的机器可读契约（可行性来源，不可替代）

上游不是黑盒——它自带机器可读的契约和成体系的黄金文件。移植不必"靠读源码猜行为"：

| 资产 | 位置 | 规模 | 在基线中的作用 |
|---|---|---|---|
| 持久化 schema 目录 | `docs/persistence-schema.json` | 636 KB，含每个根类型的结构树与 **digest** | 序列化等价性的机器判据：C# 侧生成的结构树 digest 必须与上游一致 |
| 会话/流黄金文件 | `apps/cli/tests/profiles/**/expected/*.jsonl` | 全仓 **712 个 `.jsonl`** | 现成的差分语料：stdout 流、session 日志、replay 记录 |
| 快照测试框架 | `packages/test-support/session-snapshot`（5,867 行） | 归一化规则 | 比对前必须复现同一套归一化，否则会把"归一化差异"误判成"移植差异" |
| 无凭据回放 | `packages/test-support/llm-replay`（1,281 行） | 模型流回放 | B1 的接缝验证：**不需要 API Key** 就能跑真循环 |
| 假 LLM 服务 | `packages/test-support/llm-mock-server`（1,027 行） | HTTP 假后端 | 线路形状测试的对照端 |
| 事件产消地图 | `docs/event-producer-consumer.md` | 全事件 | 事件顺序断言的检查表 |
| 接缝图谱 | `docs/capability-seams.md`（自动生成） | 全服务 | 分层设计的权威依据 |
| 模块依赖图 | `docs/module-graph.md` + `docs/dependency-catalog.json` | peer 依赖 | 分层与"不该知道什么"的依据 |

**纪律**：Golden 文件只能由上游 `dsh` 生成（`DSH_SNAPSHOT=refresh`）。禁止手工编辑 `.expected.jsonl`。参照升级时**先重录、再逐条看差异决策**。

### 5.2 实现参考提供的范式（可借形状，不可借代码）

落位变更后，这六份参考的资产全部降级为**范式**：它们不在本仓，不能 `ProjectReference`，不能共用类型。

| 范式 | 来自 | 借法 | 详见 |
|---|---|---|---|
| AOT 工程基线 | A `openclaw.net` | 抄 `Directory.Build.props` 的**属性组合**（`TrimMode=link`、`IsAotCompatible`、`InvariantGlobalization`、警告即错误），不抄文件 | `05-roadmap.md` §3 |
| 场景测试四件套 | A + C | A 的 `ScenarioHarness` / `ScenarioOracles` 结构，C 的"场景=数据、判定=插件、报告=产物"切分 | `01-baseline.md` §1.0 |
| 回放适配器 | A | `TrajectoryReplay : IChatClient` 的**思路**（用 `IChatClient` 顶替真供应商），自写 `ReplayLlmAdapter` | `01-baseline.md` §1.0 |
| Agent 接线七部件 | A | `MafAgentRuntime` / `MafAgentFactory` / `MafCapabilities` / `MafSessionStateStore` / `MafToolAdapter` / `MafTelemetryAdapter` / `MafJsonContext` 的职责划分 | `07-agent-runtime-maf.md` §3 |
| `AIAgent` 重写点 | C | 六个重写点的分工 + **1.23 线签名样例（本仓 1.28.0 须复核）** | `07-agent-runtime-maf.md` §5、`08-…` §3 |
| 自建工具循环的位置 | C | 借"在桥之下、供应商之上"的位置，不借实现（串行，`C030`） | `08-…` §4 |
| 流事件字段集 | C | `ProviderEvent` 作 `StreamEvent` 字段完备性对照 | `08-…` §3 |
| 目录即契约 | C | `SessionStorageLayout` 的思路 | `08-…` §3 |
| 策略与确认分离 | C | `IPermissionPolicyEngine` + `IApprovalService` 的结构 | `08-…` §3 |
| NDJSON 循环骨架 | C | `AcpStdioHost` 的帧循环；**不借**其方法表（`N008`） | `08-…` §4 |
| 确定性假供应商 | C | 用请求元数据选剧本的思路 | `01-baseline.md` §1.0 |
| **架构护栏即测试** | **D** `Thalos.NET` | 分层/反射/依赖/事件映射规则写成 `[Fact]`（ArchUnitNET + Roslyn 扫描），并带"空扫描通过"与"装载集合不漂移"自检 | `09-…` §3.1、§3.2 |
| **可继承契约测试** | **D** | `public abstract class *ContractTests` + 工厂方法 + `FakeTimeProvider` 注入 + "并发认领恰好一次"断言 | `09-…` §3.3 |
| **错误码纪律** | **D** | 稳定码 + 传输映射 + "保留但当前不产生"的显式标注 | `09-…` §3.4 |
| **会话权威的第三种解法** | **D** | `SessionStoreChatHistoryProvider` 接管 MAF 历史的做法 + 三条 MAF 陷阱（`ThrowOnChatHistoryProviderConflict` 等） | `09-…` §7 |
| **线路级回放** | **E** `aihappey-agents` | 录 provider 原始 `.jsonl` 字节 + 假 `HttpMessageHandler` 喂回，同时断言出站 body 形状 | `10-…` §3.1 |
| **凭据按请求绑定** | **E** | 共享 `HttpClient` 不可变；凭据/身份逐请求叠加；专门的凭据隔离测试 | `10-…` §3.3 |
| **能力关闭的形状** | **E** | `Disabled*` 实现（明确拒绝）而非 `null` 或静默降级 | `10-…` §3.4 |
| **第二译本并排读** | **F** `Cordis.NET` | 同一段 cordis 语义在两种 C# 写法里并排读，找"我漏了哪条分支"——**两边都可能译错 ⇒ 只当线索，不当答案** | `12-reference-cordisnet.md` §3.1 |
| **C# 适配日志** | **F** | `docs/compatibility.md`（522 行）逐条记着"这段语义在 C# 里会撞什么" | `12-…` §3.3 |
| **上游原测试当门禁** | **F** | `scripts/verify.py --dsh … --origin …` 把**上游 TS 的原测试**拉下来跑（本仓目前缺这一层） | `12-…` §3.4 |
| **CLR 插件加载形态** | **F** | `Cordis.Clr` 的"按一张表加载出一个插件"的组织方式（本仓 `C229` 的写法参考，**只借形态**） | `12-…` §3.2 |

> **不借清单**：`ContentBlock`、`RuntimeEvent`、`ProtocolJsonContext` 一律不作共用 DTO。`Protocol` 项目（4,945 行，全仓最大）的字段顺序与枚举字符串名**本身就是线路契约**，借来会静默替换 dsh 的线路形状，且测试全绿。参考 D 的 `ZeroAlloc.*` 家族与 `AwesomeAssertions`、参考 E 的 provider 词汇内部模型与 `net11.0`，同样在不可借之列（各见 `09-…` §4、`10-…` §4）。
> **参考 F 追加四条**（详见 `12-…` 第四节）：① **不借 `Cordis.NET.*` 的包/项目引用**（`Dsh.slnx` 永不含参考项目名——`T007` 红线）；② **不借 `Cordis.*` 命名空间与类型名**（`Cordis.Core` 与本仓 `Dsh.Cordis` 的 `Fiber`/`Plugin`/`Context` **同名**，混编未必编译失败）；③ **不借 `Cordis.Composition` 的组合语义**（本仓 `ProfileContext` 照的是上游 dsh 的 `profile-boot`，**同名不同事**）；④ **不借 Jint**（`Cordis.NET.JavaScript` 用 Jint 求值配置表达式，本仓走上游 TS 那条路）。

> **六份参考的"可借性"排序**：F（同上游 commit + 同基线 + 同品类，**但有域限制**、只覆盖 cordis 内核）≈ C（同版本 + 同品类）> A（同工程基线）> D（同验证诉求）> B（契约源）> E（方法旁证）。E 最低不是因为质量，而是因为**它不能独立构建**——任何"它的行为已经验证过"的说法在它身上都不成立。
> **F 为什么没排第一**：它的价值集中在 B0（cordis 内核），而 B0 早就做完了；**B1–B4 它基本覆盖不到**（它不覆盖 `app-boot`/`profile-boot`/`apps/cli`）。**排序不是"谁质量高"，是"当前缺口在哪"。**

## 六、同步策略

**行为源**（`dsh`）自述为 **developer preview**，明确写着 "THERE WILL BE COMPATIBILITY-BREAKING CHANGES"，当前版本号 `0.2.1-rc.2`——仍在 rc 阶段，破坏性变更频率高。

| 参照物 | 频率 | 漂移后果 | 是否门槛 |
|---|---|---|---|
| `dsh`（行为源） | 每 **周** `check` | 协议面漂移 → 必须跟进；否则"等价"会悄悄失效 | ✅ **硬门槛**：漂移即决策 |
| `openclaw.net`（参考 A） | 每 **月** | **不影响**任何编译与行为；只在重新审视"工程基线/测试框架/接线范式"时有意义 | ❌ 参考 |
| `agent-framework`（参考 B） | 每 **周** `check`，**但以 1.28.0 包为准** | 只在升级基线时跟进；仓库 main 漂移不构成行动理由 | ⚠️ 半门槛：升级基线时才看 |
| `SharpClawCode`（参考 C） | 每 **月** | 不影响编译与行为；但它**预告 MAF 版本迁移**（同版本跟进者） | ❌ 参考 |
| `Thalos.NET`（参考 D） | 每 **月** | 不影响编译与行为；它换 MAF 版本是**第三个版本信号** | ❌ 参考 |
| `aihappey-agents`（参考 E） | 每 **季** | 不影响编译与行为；且**不可独立构建**，漂移几乎没有可执行含义 | ❌ 参考（最低优先级） |
| `Cordis.NET`（参考 F） | 每 **月** | 不影响编译与行为；它跟的是**同一个上游 commit**，所以"上游动了 ⇒ 它动"是最省心的跟进方式。⚠️ **它一旦与本仓 `reference-lock.json` 分叉，它的参考价值就要降级**（变成"另一个版本的 cordis 的 C# 译法"） | ❌ 参考 |

- [x] dsh 每周、MAF 每周（只为判断基线是否该动）、参考 A/C/D/F 每月、参考 E 每季
- [x] 每次动工前跑**七个** `check`，但只有第一个是停工门槛
- [x] 每个批次收尾时，记录本批次对齐的七个 commit

> **落位变更之后，纪律反而更简单**：只有一条真正的门槛——**dsh 漂移就决策**。其余六个的漂移只是"参考书出新版了"，读不读看需要。

### 漂移处置规程（漂移不等于立即跟进）

1. 跑 `check`，拿到 `ahead / behind / dirty` 三项事实；
2. 判断漂移性质：
   - **dsh 协议面**（事件名、持久化 schema、wire 字段、JSON-RPC 方法）→ **必须跟进**；
   - **dsh 实现内部** → 记入观察，批次边界再跟进；
   - **参考项目漂移** → 默认忽略；只有当我们正卡在某处、需要新素材时才读；
3. 明确"本次跟进到哪个 commit"（七份参照物分别记），写成一行漂移记录；
4. 列出受影响的语义范围（事件类型 / schema digest / 接缝签名 / MAF 契约）；
5. 逐项回审已写实现，**统一混用之处**——半旧半新的代码比全旧更危险。

### 破坏性变更的高危面（每次升级必查）

**行为源（`dsh`）**

| 面 | 检查方式 | 后果 |
|---|---|---|
| 会话事件类型增删 | diff `KNOWN_SESSION_EVENT_TYPES`（`packages/core/session/src/known-event-types.ts`） | 读写日志直接失败 |
| 持久化 schema | diff `docs/persistence-schema.json` 的 digest | 旧日志读不出、新日志对方读不了 |
| `SESSION_FORMAT_VERSION` | 读 `packages/core/session/src/types.ts` | 迁移链要补一环 |
| JSON-RPC / ACP 方法表 | diff `packages/sdk/protocol/src/types.ts` | 客户端协议不兼容 |
| LLM wire 字段 | diff `docs/deepseek-llm-api-wire-extensions.md` | 请求被服务端拒绝 |
| 配置 schema | diff `docs/config-catalog.md` | 用户 profile 无法加载 |

**MAF 基线（`Microsoft.Agents.AI` 1.28.0 → 新版本）**

| 面 | 检查方式 | 后果 |
|---|---|---|
| `AIAgent` 重写点 | 比对 `IdCore` / `CreateSessionCoreAsync` / `SerializeSessionCoreAsync` / `DeserializeSessionCoreAsync` / `RunCoreAsync` / `RunCoreStreamingAsync` | `DshAgent` 需改签名，装饰链重编 |
| `AgentSession` / `AgentSessionStateBag` | 比对构造函数与序列化契约 | 旁挂缓存 key 失效（`C026`） |
| 流式更新契约 | 比对 `AgentResponseUpdate` / `AIContent` 派生类型集合 | 自定义内容块序列化断裂（`N006`） |
| 装饰器与构建器 | 比对 `DelegatingAIAgent`、`AIAgentBuilder`、中间件签名 | 接线顺序错位 → 观测挂在错误的层 |
| 内置函数调用循环 | 确认 `FunctionInvokingChatClient` 行为未变 | 若误启用，截断纪律被绕过（`C027`） |
| 传递依赖 | 看新包依赖的 `Microsoft.Extensions.AI` 版本 | 手写版本 = 埋版本地狱 |

**参考项目（不影响我们，只影响"素材是否还新鲜"）**

| 面 | 为什么要看 |
|---|---|
| A 的 `Directory.Build.props` | 我们抄的是它的属性组合；若它改了 AOT 策略，值得重读一次 |
| A 的 `MafAgentRuntime` 七部件 | 接线范式是否演化 |
| C 的 `SharpClawFrameworkAgent` | **1.23 线的用法若变了，说明旧基线在动**（本仓已是 1.28.0，此项降级为历史观察） |
| C 的 `Directory.Packages.props` | 它的 MAF / M.E.AI 版本是判断「1.23 生态是否还在」的温度计，**不再代表本仓基线** |
| C 的七处务实简化 | 确认 `C028`–`C032`、`N008`、`T005` 的对照仍然成立 |
| **D 的 `tests/*.Architecture/*`** | 护栏形态是否演化出我们没想到的规则类别 |
| **D 的 `*ContractTests.cs`** | 契约测试形式是否演化（它是我们 `Dsh.TestSupport` 的蓝本） |
| **D 的 `SessionStoreChatHistoryProvider.cs`** | MAF 历史提供者接管法是否有新陷阱（`ThrowOnChatHistoryProviderConflict` 一类） |
| **D/E 的 `Directory.Packages.props` / `AiAgents.Core.csproj`** | MAF **1.25.0** 的第三个与第四个消费信号；若两者都回退或重写，说明 1.25 线有问题 |
| **E 的 `Fixtures/*/raw/*.jsonl`** | 新 provider / 新 reasoning 表达出现在流里的形状（提示，非语料） |
| **F 的 `upstream.lock.json`** | 它的 harness commit 是否还与本仓 `reference-lock.json` **同一个**（分叉 ⇒ F 的参考价值降级） |
| **F 的 `docs/compatibility.md`** | 新增的"这段语义在 C# 里会撞什么"条目（**线索，不是结论**） |
| **F 的 `scripts/verify.py` / `reference/`** | 它的"跑上游原测试"门禁形态是否演化（本仓 e2e 缺这一层，是可借鉴方向） |

## 七、决策与漂移记录

| 日期 | 对象 | 从 | 到 | 影响范围 | 处置 |
|---|---|---|---|---|---|
| 2026-10-23 | dsh | — | `687f282e` | 建立行为基线（首次锁定） | 无需处置；`check` 通过 |
| 2026-10-23 | openclaw.net | — | `108eb8c3` | 首次锁定（当时定为"宿主"） | 已被下一条取代 |
| 2026-10-23 | agent-framework | — | `a8e284c` | 首次锁定 | 基线改为包 1.23.0 |
| 2026-10-23 | SharpClawCode | — | `4ee795ef` | 首次锁定 | 无需处置；`check` 通过 |
| **2026-10-23** | **落位变更** | 宿主 `openclaw.net` 内新增 `Dsh.*` | **本仓 `deepseek-harness-dotnet` 自建解决方案** | 项目布局、工程基线、复用资产、7 条差异的决策、T/B3/B4 工作量 | 见下 |
| **2026-10-23** | **MAF 基线** | `Microsoft.Agents.AI` 1.10.0 | **1.23.0** | `Dsh.Agent.Maf`、`N007`、B3.5 | 见下 |
| **2026-11-09** | **MAF 基线** | `Microsoft.Agents.AI` 1.23.0 | **1.28.0** | `Dsh.Agent.Maf`、`N007`／`N009`、B3.5、CPM 的 M.E.AI.Abstractions | 用户显式决策：与 openclaw.net 对齐；M.E.AI.Abstractions 10.10.1→10.11.0；SharpClawCode 不再是同版本活证据，改由 openclaw.net 提供；B3.5 开工前须复核 1.28.0 签名 |
| **2026-10-23** | **三者定位** | 分工制（各管一段，段内有裁决权） | **参考制（均无裁决权）** | 全部文档的裁决规则 | 见下 |
| **2026-10-23** | **参考数量** | 四个（一源三参考） | **六个（一源五参考）** | 同步频率、动工前 `check` 数（4→6）、验收的对照审计 | 新增 D `Thalos.NET` @`89d4bffa`、E `aihappey-agents` @`4263d835`；见下 |
| **2026-10-23** | **架构纪律的落实方式** | `grep` 手工清单 + 自觉 | **`tests/Dsh.Architecture.Tests` 里会红的规则**（借 D） | `04-…` 自查项、`06-…` 引用约束表、`README.md` 动工前必做、`T` 批工作量 | 见下 |
| **2026-10-23** | **线路形状测试的回放落点** | 起 `llm-mock-server` 进程 | **可并用：录制 `.jsonl` + 假 `HttpMessageHandler`**（借 E） | `WireShape.*.Tests`、T 批退出判据 | 见下 |
| **2026-10-29** | **参考数量** | 六个（一源五参考） | **七个（一源六参考）** | 同步频率、动工前 `check` 数（6→7）、`T007` 独立性扫描名单、`Dsh.slnx` 红线 | 新增 F `Cordis.NET` @`177ddd5d`（**与本仓同一 upstream commit `687f282e`**）；见 `12-reference-cordisnet.md`。⚠️ **F 登记为"读本"，不登记为依赖**：它不覆盖 `app-boot`/`profile-boot`/`apps/cli`，且 `Dsh.Cordis` 已被 20 个工程、74 个 `.cs` 文件引用 ⇒ **不得升级为生产依赖**；将来唯一可接受的形态是**测试侧对拍**（只进 `test/`），那是一次显式决策 |
| **2026-11-22** | **参考数量** | 八个（一源七参考） | **九个（一源八参考）** | 同步频率、动工前 `check` 数（8→9）、`T007` 独立性扫描名单、`Dsh.slnx` 红线 | 新增 H `Capastrum` @`2523369`（C# 的 MCP + ACP 实现，7 包 / MIT / `net10.0` / `TreatWarningsAsErrors` / 零新增外部包）。**它是本仓「缺 RPC 载具」（`C082`／§510）那条线上最贴近的 C# 参考**：`Capastrum.JsonRpc` 1346 行、**零外部依赖**，把「契约 / 关联 / 传输」切成三层，而本仓现在的 `TypertRemoteService` 是「服务基类 + RPC 暴露」混在一起。⚠️ **登记为「读本」，不登记为依赖**：它的 MCP/ACP 契约与本仓要移植的协议不是同一套，而且 `C001` 起就有零新增外部包的纪律 ⇒ **不得引入其 NuGet**；可借的只有实现思路（协作表三细节、读循环失败传播、桩传输用两个 `Channel` 对拼）。详见 `17-capastrum-reference.md`；**借法评估见 `18-rpc-carrier-assessment.md`**；**一元端点清单 + 流分发路径两张表见 `19-gateway-endpoint-tables.md`**（读完 index.ts 1732 行后的修正：**切两层而非三层**——载具 `wireStream` 只有 `open`+`failure` 两个方法，是可替换适配器；落位顺序 准入流水+一元 → 流 → 转发事件）；**descriptor 来源见 `20-descriptor-provenance.md`**（registry 是「一包一次原子注册」、descriptor 躺 `contribution.invocations`；generator 深度依赖 TS 编译器 API ⇒ **本仓不可移植**，应走「手写 descriptor + `System.Text.Json` 源生成」，并登记三条降级：无 `acceptsUndefined`、无 `strict` codec 钩子、参数声明靠手写需配守卫判据） |
| **2026-11-01** | **参考数量** | 七个（一源六参考） | **八个（一源七参考）** | 同步频率、动工前 `check` 数（7→8）、`T007` 独立性扫描名单、`Dsh.slnx` 红线 | 新增 G `node-api-dotnet` @`0483aa0`（微软的 Node-API .NET 绑定，47,751 行 / MIT / `net9.0;net8.0;netstandard2.0`）。⚠️ **登记为"读本"**：它解决的是"活的 V8 ↔ CLR"，本仓是"反序列化后的 JSON 树 ↔ CLR"，`undefined` 在后者里根本不存在 ⇒ `C004` 不改。**它的 `src/` 里没有 XID/Unicode 标识符表**（零命中），B3.6e 需要的 `XID_Start`/`XID_Continue` 只能从引擎生成 |

### 落位变更的连带影响（逐条认账）

**简化掉的（不再需要处理）**

| 原问题 | 现在 |
|---|---|
| `S003` 两套会话模型并存（日志 vs SQLite） | **消失**：本仓只有追加日志一套。单写者纪律保留并升级为全局规则 |
| `C023` 双插件模型并存（Cordis vs PluginKit） | **消失**：只有 Cordis。`Dsh.PluginBridge` 项目取消 |
| 配置树到 `GatewayConfig` 的映射 | **消失**：`--dump-config` 输出即终态 |
| "不碰宿主既有命令/输出"的约束 | **消失**：CLI 从零写，输出通道一开始就干净 |
| 宿主 AOT 约束与 `LangVersion 14` 的被动继承 | 变成**主动选择**（我们仍选 14 + AOT，但理由是自己的） |

**代价（必须承认）**

| 原复用 | 现在 |
|---|---|
| `OpenClaw.Testing` 的 `ScenarioHarness` / `TrajectoryReplay` | **不能复用**，自建。T 批 4–6 → **12–18** 人日 |
| `OpenClawToolExecutor` 的审批/策略/审计链 | **不能复用**，自建。B3 20–27 → **28–36** 人日 |
| `OpenClaw.Cli` 骨架与 `CliArgs` | **不能复用**，自建。B4 18–24 → **22–30** 人日 |
| 宿主已注册的 HttpClient / DI / 日志栈 | 自建 DI 组合根（BCL 能力仍在，成本中等）。B1 16–22 → **18–24** 人日 |
| 宿主既有的 Companion/Dashboard 作为"UI 不做的理由" | 理由改为**范围外**，不再是"宿主已有" |

### 参考 D / E 加入的连带影响（逐条认账）

**变严的（原先靠自觉，现在靠红灯）**

| 原状态 | 现在 |
|---|---|
| "L2–L4 不得出现 `AIAgent`"只是文档约束 | `tests/Dsh.Architecture.Tests` 里一条 `Types().That().Are(L2toL4).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching(MafNamespace)`（`T006`） |
| "`Dsh.slnx` 不得出现 `OpenClaw.*` / `SharpClaw.*`"是 README 里的一条 `grep` | Roslyn + `XDocument` 扫描测试，且区分"引用"与"提及"（`T007`） |
| "反射路径在 B0 就挡掉"（`C022`）是纪律 | 一条"反射只许出现在工具发现与策略查找"的规则（`T008`） |
| "62 种事件每个都有映射"靠人工核对 | "每个 `Kind` 恰好被一个类型认领 + `KindOf` 与实例类型一致"两条规则（`C034`） |
| 存储实现"必须单写者、必须不丢写"写在决策栏 | `SessionLogContractTests` 抽象基类，三个后端各派生一次（`C033`） |
| 线路形状测试必须起一个 mock server 进程 | 可改为喂录制 `.jsonl` 字节 + 假 `HttpMessageHandler`（`T009`） |

**新增的固定成本**

| 项 | 成本 | 说明 |
|---|---|---|
| `tests/Dsh.Architecture.Tests` 项目 | 约 **3–5 人日**（含 ArchUnitNET 在 AOT 项目集上的可行性验证） | 若 ArchUnitNET 不可用，退回 Roslyn + `Assembly` 反射，成本不变 |
| `Dsh.TestSupport` 的契约测试基类 | 并入 T 批，**+2–3 人日** | 三个后端 × 一套契约，实际是省了后续反复手写 |
| 线路级回放夹具 | 并入 T/B1，**+1–2 人日** | 相对"起 mock server"反而是省 CI 时间 |

> 合计 **+6–10 人日**，来自参考 D/E 的加入，**尚未计入** `05-roadmap.md` 的 144–198 —— 是否计入需一次显式决策（见 `05-roadmap.md` §5 的脚注）。理由是：这些是"提高验证强度"的成本，不是"完成移植"的成本，两者性质不同，混进一个数字会让人误以为"范围变大了"。

**净值**：估算从 124–171 → **144–198 人日**（+20–27）。这笔钱买的是"不被别人的工程基线绑架"。

## 八、纪律

> **每次动工前先跑七个 `check`。只有 dsh 漂移需要停工决策。**

```bash
python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/deepseek-harness" \
  --dest porting/reference-lock.json

python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/openclaw.net" \
  --dest porting/reference-lock.openclaw.json

python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/agent-framework" \
  --dest porting/reference-lock.agentframework.json

python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/SharpClawCode" \
  --dest porting/reference-lock.sharpclaw.json

python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/Thalos.NET" \
  --dest porting/reference-lock.thalos.json

python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/aihappey-agents" \
  --dest porting/reference-lock.aihappey.json

python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/Cordis.NET" \
  --dest porting/reference-lock.cordisnet.json
```

`check` 失败时不要 `lock --force` 覆盖——那是把事故写成了基线。

> 第二条纪律：**行为只有一个裁判，就是 dsh。** 参考项目里任何"更好的做法"，如果会改变可观察行为，一律不许采纳；如果只改变内部写法，才进入讨论。
>
> 第三条纪律：**MAF 的"最新"由 `Directory.Packages.props` 的那一行定义**（当前 1.28.0），不由仓库 main 定义。升级是一次显式决策，不是一个自动跟进。
>
> 第四条纪律：**参考项目永远不构成"必须跟进"的理由。** 它们漂移了，记一行观察即可。

## 参考八：Octopus（桌面宿主，`22-octopus-reference.md`）

`E://GitHub//Octopus`：.NET 10 ＋ Avalonia 12.2 ＋ TKCode.Arc 1.3.1 的智能体工作台，41 工程 / 12 测试工程。
**读本，不是依赖**（与本节其余六份同一条纪律）。只借**信息架构／状态呈现／组件组合／测试策略**四件事的形状，
不借 ACP 协议、不借 DTO、不共包不共工程。详见 `22-octopus-reference.md`。
