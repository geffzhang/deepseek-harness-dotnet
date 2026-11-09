# 实现参考 D：Thalos.NET（架构护栏与契约测试的蓝本）

> 前三个参考都在"怎么写出 dsh 的行为"上帮忙，这一个帮的是另一件事：**怎么让架构约束不靠自觉**。
>
> 它是一个独立第三方（`MarcelRoozekrans/Thalos.NET`，与 `clawdotnet` 无关）在 MAF 之上搭的 Ports & Adapters 框架。它的价值不在功能，而在**用测试把"分层不许漏""反射只许出现在两处""仓库里不许出现某个依赖"变成构建红灯**——这些正是本仓目前只写在 README 里、靠 `grep` 手工检查的纪律。

| 参照物 | 角色 | 锁定 |
|---|---|---|
| `deepseek-harness` | **行为源**（唯一裁决） | `687f282e` |
| `openclaw.net` | **实现参考 A**（C# 怎么写、工程基线属性组合） | `108eb8c3` |
| `agent-framework/dotnet` | **实现参考 B / Agent 底座**（基线 `Microsoft.Agents.AI` **1.23.0**） | `a8e284c` |
| `SharpClawCode` | **实现参考 C**（同族同版本已成型的写法与坑） | `4ee795ef` |
| **`Thalos.NET`** | **实现参考 D（本文）**：架构护栏、契约测试、错误即数据 | `89d4bffa` |
| `aihappey-agents` | **实现参考 E**：协议投影与 HTTP 边界回放 | `4263d835` |

## 一、指纹

| 项 | 值 |
|---|---|
| 仓库 | `E:\GitHub\Thalos.NET`（origin: `MarcelRoozekrans/Thalos.NET`） |
| 锁定版本 | `main` @ `89d4bffa4d7c91bb43f17c2c3ca64449368b7d69`（2026-10-23 01:19 +0200） |
| tree hash | `1b81f96dfe706cc061cd3e4df9528cdba9fb55e2` |
| 历史提交数 / 受控文件 | 443 / 680 |
| 工作区状态 | clean |
| 规模 | **593 个 `.cs` / 93,172 行**（`src` 332 文件、`tests` 259 文件、`samples` 2 项目） |
| 版本 / 许可 | `0.3.0` / MIT |
| 指纹文件 | `reference-lock.thalos.json` |
| 它的定位 | "Hermes-style, ZeroAlloc-native agent framework"，**建在 MAF 之上**、而非替代 MAF |

> 规模上它比脊柱（65,606 行）大 42%，比 `SharpClawCode`（63,370 行）大 47%。但它做的**不是**同一件事：它没有 dsh 的 62 种会话事件、没有 v0→v4 迁移链、没有四层配置叠加。它的行数花在**广度**（MCP / 记忆 / 技能 / 沙箱 / 工作流 / 渠道 / git），不在**深度**（逐字节协议等价）。所以它对本仓的贡献几乎全在**测试与护栏的形式**，不在业务形状。

## 二、它是什么（以及不是什么）

```
Thalos.NET.Abstractions    ← 12 个 Ports + 模型 + 强类型 Id + AgentError
        ▲
Thalos.NET（core）          ← AgentFactory、ThalosAgentRuntime、会话状态机、工具目录+授权、DI 入口 AddThalos
        ▲
      适配层：Mcp / Anthropic / Memory(.RagNet) / Skills / Git(.LibGit2Sharp) / Channels(.Telegram)
             Workflow(.Orm) / Sandbox(.Docker/.Host) / Sentinel
        ▲
Thalos.NET.Testing          ← ScriptedChatClient、6 个抽象契约测试基类、ResultAssertions、TelemetryCapture
```

**它不是**"另一个 dsh 移植"。差别在根上：

| 维度 | Thalos.NET | 本仓 |
|---|---|---|
| 上游 | 无（原创框架） | dsh（逐字节等价） |
| 会话权威 | 可变记录 `AgentSessionRecord` + 状态机 | 追加事件日志 |
| 错误模型 | `Result<T, AgentError>` + 稳定错误码 | 失败编码为数据（同向，dsh 亦如此） |
| 目标框架 | `net8.0;net10.0` 多目标 | `net11.0` 单目标 |
| AOT | **仅一个项目声明 + 一个 NativeAOT 冒烟测试** | 全项目 `IsAotCompatible` |
| 对外契约 | 自己的 Ports | dsh 的 JSON-RPC / ACP |

> **一句话**：它证明"在 MAF 之上用一个薄运行时 + Ports 就能撑起一套产品"，同时又证明"**这套东西离逐字节等价还差很远**"——两个结论对本仓同时有用。

## 三、可借的五种形状（这是本文的主体）

### 3.1 架构护栏：把分层规则写成会红的测试

`tests/Thalos.NET.Tests.Architecture/` 三个文件、21 条规则，用 ArchUnitNET + Roslyn 把架构不变量变成 `[Fact]`：

| 它的规则 | 本仓的对应 | 为什么比 `grep` 强 |
|---|---|---|
| `Abstractions_do_not_depend_on_MAF_or_providers` | **`Dsh.Cordis` / `Dsh.Ai` / `Dsh.Session` / `Dsh.AgentLoop` / `Dsh.Tools` 不得依赖 `Microsoft.Agents.AI`** | `grep` 查字符串，规则查**类型级依赖图**：`using` 别名、全限定名、`var` 推断、泛型实参全被抓住 |
| `Reflection_is_confined_to_tool_discovery_and_policy_lookup` | **反射只许出现在 `Dsh.Tools` 的工具发现与 `Dsh.Boot` 的策略查找**（`C022` 的 AOT 前提） | `C022` 现在是"纪律"，有了这条才变成"事实" |
| `Every_declared_event_kind_is_claimed_by_exactly_one_agent_event`<br>`Every_agent_event_has_a_KindOf_mapping_equal_to_its_instance_kind` | **62 种会话事件：每个 `Kind` 常量恰好被一个事件类型认领，且 `KindOf` 与实例类型一致** | B2 最怕"加了事件类型忘了注册/映射反了"，这两条把它变成编译后必红 |
| `No_project_or_build_file_in_the_repository_references_a_Daedalus_package_or_project`<br>`No_Csharp_source_declares_or_uses_a_Daedalus_type` | **`Dsh.slnx` / `*.csproj` / `*.props` / 任何 `.cs` 不得出现 `OpenClaw.*` / `SharpClaw.*` / `Thalos.*` / `AgentHappey.*`** | 这是本仓 README 里那条 `grep` 检查的正规化版本；它还区分"**引用**"与"**提及**"（见 3.2） |
| `Every_public_type_in_..._has_XML_documentation` | 公开 API 必须有 XML 文档 | 它的编译期 `NoWarn CS1591` 把检查关掉了，于是用测试补回来——**这个组合值得照抄** |
| `Channels_leaf_csproj_declares_no_direct_package_reference_outside_...`<br>`Repo_wide_package_references_that_reach_X_are_build_time_private` | 叶子项目不得引入范围外的直接包引用；传递依赖必须 `PrivateAssets` | 防"从别处飘进来一个依赖" |

**这套规则直接替代本仓现在的手工检查清单**（`README.md` 动工前必做第 4 条、`04-layers-and-seams.md` 自查项、`06-target-reference.md` 引用约束表）。收益不只是省事：手工检查**会漏、会忘、会在赶工时被跳过**，而测试不会。

### 3.2 两个必须一起抄的"防假绿"细节

这是 Thalos 最容易被忽略、也最值钱的两段注释：

1. **空扫描通过**。它的独立性测试先断言 `projectFiles.Should().NotBeEmpty("...")`，理由是：*"A scan that silently enumerated zero files would pass having checked nothing — the exact vacuous-pass failure mode this guard exists to avoid."*
2. **装载集合与规则集合不许漂移**。ArchUnitNET 只认识交给 `LoadAssemblies` 的程序集：**规则指向一个未装载的程序集时，匹配零个类型，然后通过**。它的处理是把 `LoadedAssemblies` 数组作为唯一真源，并让反射扫描走同一个数组。

> 本仓直接沿用这两条。**没有它们，架构测试会在第一次重构后就变成绿灯装饰。**

还有第三个细节：它区分**引用**与**提及**——

> 一个 `SimpleNameSyntax`（`IdentifierNameSyntax` / `GenericNameSyntax`）才是 C# "使用"一个已有名字的方式（`using Daedalus.Foo;`、全限定类型、成员访问、调用）；而声明处的标识符 token（类名、方法名、参数名、局部变量名）**永远不会**成为 `SimpleNameSyntax`。

所以文档注释里提到 `Daedalus`、变量叫 `daedalusPath`，都不算违规；真正 `new DaedalusClient()` 才算。本仓也需要这层区分：`06-target-reference.md` 里大量出现 `OpenClawToolExecutor` 这类名字，如果规则只做子串匹配，文档一进来就全红。

### 3.3 契约测试：把"这个存储实现必须满足什么"写成可继承的基类

`Thalos.NET.Testing` 里有 **6 个 `public abstract class ...ContractTests`**（`SessionStore` / `MemoryStore` / `MemoryIndex` / `SkillStore` / `SkillIndex` / `RoleCharterStore`），每个都是"派生一个 public 测试类、实现一个工厂方法、让 xUnit 发现继承来的 `[Fact]`"。它的 `SessionStoreContractTests` 文档写明了几条硬要求：

- 时间用 `FakeTimeProvider` 注入并**在两次操作之间推进**；时间戳比较容差 1 ms（"存储必须至少毫秒精度"）；
- `FunctionCallContent` / `FunctionResultContent` 必须往返，序列化用 `AIJsonUtilities.DefaultOptions`；
- **并发追加 + 同会话回合记录不许丢写**；`TryTransitionAsync` 的并发认领必须**恰好成功一次**（"实现为原子条件写"）。

> **对本仓的直接用法**：`Dsh.Session` 的三个实现（JSONL+zstd 主路径、将来的内存后端、只读 SQLite 二级缓存）都要满足同一套契约。把"唯一写入口 + 投影一致 + 并发不丢写 + 转换恰好一次"写成 `SessionLogContractTests` 抽象基类，三个实现各派生一次——这比在 `S003` 的决策栏里写"必须单写者"强得多。
>
> 注意它的语义与 dsh **不同**：它的 `TryTransitionAsync` 是"状态机转换认领"（Idle→Running），dsh 没有这个概念，dsh 只有"追加"。所以**借的是形式，不是那套状态机**。

### 3.4 错误即数据：`AgentError` 的稳定错误码

`AgentErrorCode` 是一个枚举 + 每个成员的 XML 文档写明 HTTP 映射与"0.1 里会不会真的产生"。三个细节值得学：

| 细节 | 它的做法 | 本仓对应 |
|---|---|---|
| 错误码稳定且带映射 | 每个成员注释写 HTTP 码（`Validation`→400、`SessionBusy`→409、`Cancelled`→499） | `Dsh.Sdk` 的 JSON-RPC 错误码 / ACP 错误码需要同样的"码 ↔ 语义 ↔ 传输映射"表 |
| **故意答 404 不答 403** | `SessionNotFound` 注释：会话 id 属于别人时**故意返回 404**，"so session ids cannot be probed" | 安全语义写进错误码注释，而不是散在代码里 |
| **保留但当前不产生** | `ToolDenied` / `ToolNotFound` 标注 "Reserved (not produced in 0.1)"，并写明实际行为（拒绝以工具结果返回给模型、回合继续） | 本仓 `gap` 状态的差异应当有同样的"声明了但当前不产生"的诚实标注 |

> 与 dsh 是同向的：dsh 的 `adapter-failure.spec.ts` 要求失败编码为数据而非抛异常。Thalos 提供了**错误码表怎么写才不留坑**的样板。

### 3.5 回放与遥测：`ScriptedChatClient` + `TelemetryCapture`

- `ScriptedChatClient`：按脚本产出 `IChatClient` 响应，用来在没有 provider 的情况下跑完整回合。
- `TelemetryCapture`：捕获遥测，用来断言"遥测是旁带，不改变行为顺序"。
- `ResultAssertions`：断言 `Result` 的**错误码**而不只是"失败了"。

> 与本仓 `Dsh.TestSupport` 的关系：**同层不同实现**。我们要的 `IChatClient` 回放必须能读 dsh 的 `.jsonl` golden 并保留 `Partial` 快照与 chunk 粗化（`N005`），`ScriptedChatClient` 没有这个概念。借的是"回放客户端是个 `IChatClient`"这个判断（与参考 A 的 `TrajectoryReplay` 一致——**两个独立实现都选了这条路，这本身是证据**）。

## 四、七处不能借

| # | 它的东西 | 为什么不能借 |
|---|---|---|
| D1 | **ZeroAlloc 家族 11 个包**（Results / ValueObjects / Mediator / Authorization / AsyncEvents / StateMachine / Telemetry / Validation / Inject / ORM / Outbox） | 它的"零分配"是一整套生态。本仓引入等于把依赖策略、序列化策略、DI 策略全交给第三方；且 ZeroAlloc 的 AOT/trim 声明不明（它自己只有 Sandbox.Host 声明了 `IsAotCompatible`）。**本仓只用 BCL + 选定的少数 NuGet**（`05-roadmap.md` 技术选型） |
| D2 | **`net8.0;net10.0` 多目标** | 本仓单目标 `net11.0`。多目标会让每个 API 都被"这个 TFM 有没有"绑架（它自己就因为 net8 没有 `System.Threading.Lock` 而全局 `NoWarn MA0158`） |
| D3 | **`LangVersion 13.0`** | 本仓 14。C# 13 写法的代码拿进来能编译，但会拖住 `field` 关键字之类的能力 |
| D4 | **xunit 2.9.3 + AwesomeAssertions** | 本仓 xunit.v3 + NSubstitute。注意 `AwesomeAssertions` 是 FluentAssertions 的社区 fork——**同样不引**（`05-roadmap.md` 技术选型已明确） |
| D5 | **`Result<T, AgentError>` 的 ZeroAlloc.Results 实现** | 借"错误即数据"这个形状（dsh 本来就要求），**不借那个类型**。本仓用自己的 `ToolExecutionResult` / `AgentResult` 形状，且必须能映射到 dsh 的哨兵语义 |
| D6 | **会话状态机 `SessionState`（Idle/Running/Closed）+ `TryTransitionAsync`** | dsh 没有"会话状态机"，只有追加日志。借它的**并发认领测试思路**，不借状态机本身（否则 `S003` 会从"单一真相"退化成"状态机 + 日志"两套） |
| D7 | **它的业务广度**（记忆 / 技能 / 沙箱 / 工作流 / 渠道 / git） | 那是 B6+ 的事，且它每个能力都自带一套自己的抽象。本仓后补批次应照 dsh 的包边界，不照它的 |

## 五、工程基线冲突（不能混编）

| 项 | `Thalos.NET` | 本仓 | 取谁 |
|---|---|---|---|
| TFM | `net8.0;net10.0` | `net11.0` | **本仓** |
| `LangVersion` | `13.0` | `14` | **本仓**（同参考 A） |
| `TreatWarningsAsErrors` | `true` | `true` | 一致 |
| `Nullable` / `ImplicitUsings` | `enable` / `enable` | `enable` / `enable` | 一致 |
| AOT / trim | **未全局声明**（仅 `Sandbox.Host` + 一个 NativeAOT 冒烟项目） | 全项目 `IsAotCompatible`、`TrimMode=link`、CLI `PublishAot` | **本仓**（同参考 A） |
| `InvariantGlobalization` | 未声明 | `true` | **本仓** |
| 包管理 | CPM（`ManagePackageVersionsCentrally`） | CPM | 一致 |
| 分析器 | Meziantou + Roslynator + ZeroAlloc.Analyzers，`AnalysisLevel=latest-recommended` | 未指定 | **可选借鉴**：本仓可加 Roslynator / Meziantou，但必须先在"警告即错误"下跑通；这是独立决策，不随本文生效 |
| 测试栈 | xunit 2.9.3 + AwesomeAssertions + NSubstitute 6.2.0 + ArchUnitNET | xunit.v3 + NSubstitute + FsCheck | **本仓**，但 **ArchUnitNET 单独评估引入**（见第六节） |
| `Microsoft.Agents.AI` | **1.25.0** | **1.28.0** | **本仓**（`N007` 基线唯一） |
| `Microsoft.Extensions.AI` | 10.11.0 | 随 1.28.0 传递依赖（10.11.0） | **本仓** |
| SDK | `10.0.100`，`rollForward: latestFeature` | 同 | 一致 |

## 六、三借三不借

**借**

1. **借护栏形式**：架构规则写成测试（ArchUnitNET + Roslyn 扫描），并带上"空扫描通过"与"装载集合不漂移"两道自检。
2. **借契约测试形式**：抽象 `*ContractTests` 基类 + 工厂方法 + `FakeTimeProvider` 注入 + 恰好一次的并发认领断言。
3. **借错误码纪律**：稳定码 + 传输映射 + "保留但当前不产生"的显式标注。

**不借**

1. **不借依赖生态**：ZeroAlloc 家族一个都不引；`AwesomeAssertions` 不引。
2. **不借 TFM 与语言版本**：单目标 `net11.0`、LangVersion 15 —— **但这条现在不是「不借」而是「自己升的」**：2026-10-31 用户拍板升到 .NET 11 RC3（§186），与 Thalos 的多目标毫无关系；本仓仍单目标、仍不用 `NoWarn MA0158`（它为了 net8 的 `System.Threading.Lock` 全局压制，本仓没有 net8 目标）。
3. **不借它的业务抽象与会话状态机**：`Dsh.Session` 仍是追加日志，不加状态机。

> **ArchUnitNET 的引入决策（独立于本文）**：它是一个测试期依赖，不改变运行时形状，但要新增一个 `tests/Dsh.Architecture.Tests` 项目。建议在 T 批末尾评估：**若它能在 AOT 项目集上正常装载程序集并给出非空匹配**，就采用；否则退回 Roslyn 语法扫描 + 手写 `Assembly` 反射（Thalos 的 `DaedalusIndependenceTests` 本身就没用 ArchUnitNET，只用 Roslyn + `XDocument`——**最小可用版本不依赖任何架构测试库**）。

## 七、它对 B3.5 的直接贡献：会话权威的第三种解法

这是本文技术上最有价值的一条，且与前两个参考形成三方对照。

`06-target-reference.md` 与 `07-agent-runtime-maf.md` 里，B3.5 的核心难题是 `C026`：**MAF 的 `AgentSession` 是权威还是缓存？** 三个实现给了三个答案：

| 实现 | 答案 | 机制 | 后果 |
|---|---|---|---|
| `SharpClawCode` | 没正面回答 | 自己存 `events.ndjson`，MAF 会话只当载体 | 扁平、务实、**丢会话演化语义**（`C032`） |
| **`Thalos.NET`** | **store 是权威，靠接管 MAF 的历史提供者** | `SessionStoreChatHistoryProvider : ChatHistoryProvider`，把 `SessionId` 放进 MAF state bag；**每轮新建一个 `AgentSession`** | 会话历史由自己的 store 供给，MAF 不持有真相 |
| **本仓** | **日志是权威，`AgentSession` 是派生缓存** | key = 日志前缀哈希 + 包版本 + schema 版本；前缀改写即丢弃重建 | 日志可逐字节验证，缓存可随时丢弃 |

Thalos 在 `SessionStoreChatHistoryProvider` 的注释里留下了**两条只有踩过才知道的坑**，值得原样记进本仓的设计约束：

1. **`ChatClientAgentOptions.ThrowOnChatHistoryProviderConflict` 默认 `true`**：一旦配置了 `ChatHistoryProvider`，而 chat client 又返回 `ChatResponse.ConversationId`（声称服务端管历史），MAF 直接抛。
   → 本仓推论：**`DshChatClient` 必须永不返回 `ConversationId`**。这条要写进 B1 的退出判据。
2. **每轮新建 `AgentSession` 会让 state bag 里除 `SessionId` 之外的一切失效**，包括服务端托管的对话 id。
   → 本仓推论：与 `D2` 一致（缓存按前缀哈希重建），但要显式承认"**MAF state bag 不可作为跨回合状态载体**"。
3. 还有一条：`SessionId` 在 state bag 里但**不是合法值**时，它选择"按损坏绑定失败整个回合（`StoreError`）"，而不是当成未绑定。
   → 与 dsh 的"尾部损坏报告、不猜"同一条纪律。

## 八、同步策略（实现参考 D）

| 项 | 策略 |
|---|---|
| 频率 | 每 **月** `check` 一次 |
| 跟进触发条件 | ① 它的 `Directory.Packages.props` 里 `Microsoft.Agents.AI` 变版本（第三个版本信号）；② 它的架构测试新增了本仓没想到的规则类别；③ 它记录了新的 MAF 陷阱（像 §7 那三条） |
| 不需要跟进 | 它的功能扩张（Memory / Skills / Sandbox / Workflow / Channels / Git）——那是它的产品路线 |
| 高危面 | `tests/Thalos.NET.Tests.Architecture/*`（护栏形态）、`src/Thalos.NET.Testing/*ContractTests.cs`（契约形态）、`src/Thalos.NET/Sessions/SessionStoreChatHistoryProvider.cs`（MAF 陷阱）、`src/Thalos.NET.Abstractions/AgentError.cs`（错误码纪律） |

```bash
python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/Thalos.NET" \
  --dest porting/reference-lock.thalos.json
```

> **一条自检**：本文借的全是"**怎么验证**"，没有一条是"**验证什么**"。如果哪天本仓开始因为 Thalos 有某个能力而想加某个能力，说明参考 D 正在被误用成参考 A——那处需求应先回到 dsh 去问"上游有没有"。
