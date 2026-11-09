# 实现参考 A：OpenClaw.NET（写法来源，不是落位）

> **这一份的角色在 2026-10-23 变了。**
>
> 上一版里它是"目标语言落位"——项目要嵌进 `OpenClaw.Net.slnx`，它的 `Directory.Build.props`、`Session`、`OpenClawTesting` 都是被动继承的约束。现在本仓自建解决方案，它降为**实现参考 A**：提供 C# 惯用法、工程基线的属性组合、以及若干值得照形状写的部件。**它不提供代码、不提供项目引用、不提供包。**

## 一源七参考（先立铁律）

| 参照物 | 角色 | 冲突时谁说了算 |
|---|---|---|
| `deepseek-harness`（`dsh`） | **行为源**：协议、事件、持久化格式、错误文案、顺序语义 | **dsh 说了算** |
| `openclaw.net` | **实现参考 A**：C# 惯用法、工程基线属性组合、可借的部件形状 | 只在"这段 C# 该怎么组织"上说了算 |
| `agent-framework/dotnet`（MAF） | **实现参考 B / Agent 底座**：`AIAgent` 契约（参考 B 当时 1.23.0；本仓现 1.28.0） | 只在"Agent 外壳长什么样"上说了算 |
| `SharpClawCode` | **实现参考 C**：同品类同语言已成型的写法与已踩的坑 | **不算**——只作旁证，没有裁决权 |
| `Thalos.NET` | **实现参考 D**：架构护栏与契约测试怎么写 | 只在"怎么验证"上说了算 |
| `aihappey-agents` | **实现参考 E**：线路级回放落点、投影方向 | 只在"验证落在哪一层"上说了算 |
| `Cordis.NET` | **实现参考 F**：同一份上游 cordis 的第二个 C# 移植（同一 upstream commit）——第二译本与 C# 适配线索 | **不算**——只作线索，没有裁决权（详见 `12-reference-cordisnet.md`） |

一句话：**行为只照 dsh；写法与验证方式从七个参考里挑，由本项目自己的工程基线定稿。**

七个参考互相打架时不需要判断"谁赢"，只需判断"哪个更贴合本项目基线"。这条区别是从"分工制"改成"参考制"之后最重要的变化——**参考制下没有权威，只有候选**。本文（参考 A）在这个体系里的位置没变：它仍然是"这段 C# 该怎么组织"的第一顺位候选，但它的 MAF 版本（1.10.0）**已经不是**参照系。

> **四层防线的意义**：dsh 决定"做什么"，OpenClaw 决定"用什么写"，MAF 决定"长成什么形状"，SharpClaw 提醒"哪里会摔"。一旦混淆，最常见的事故是**MAF 的形状悄悄改写了 dsh 的行为**——这条界线上有四条差异（`C025`–`C027`、`N006`）看着。三者若被误当依据，事故形态是**"看起来全对、测试全绿、只有语料对不上"**——对应 `C028`–`C032`、`N008`、`T005` 七条。

## 一、OpenClaw.NET 指纹

| 项 | 值 |
|---|---|
| 仓库 | `E:\GitHub\openclaw.net`（origin: `clawdotnet/openclaw.net`） |
| 锁定版本 | `main` @ `108eb8c321dd29ee7216ce27dd234b7401ab5a74`（2026-10-21） |
| tree hash | `73edb04b04efd1798838974445208d939b521a94` |
| 历史提交数 / 受控文件 | 1,153 / 1,836 |
| 工作区状态 | clean |
| 指纹文件 | `reference-lock.openclaw.json` |
| 它自己是什么 | 自托管 .NET AI agent runtime（`OpenClaw.Gateway` / `OpenClaw.Cli` / `OpenClaw.Companion`） |
| 许可证 | MIT |
| 本仓怎么用它 | **只读**。不 fork、不引项目、不引包、不共用 DTO（`00-reference.md` §5.2） |

### 它的工程基线（本仓沿用属性，不沿用文件）

| 项 | 它的值 | 本仓怎么办 | 对移植的强制后果 |
|---|---|---|---|
| TFM | `net11.0` | **沿用** | 一致，无需多目标（本仓 2026-10-31 由 `net10.0` 升到 `net11.0`，§186） |
| LangVersion | `14` | **沿用** | 可用 primary constructor、collection expression |
| `Nullable` | `enable` | **沿用** | dsh 的 `undefined/null/缺失` 三态必须显式建模（`C004`），不能靠 `?` 糊 |
| `TreatWarningsAsErrors` | `true` | **沿用** | 任何一条警告即构建失败；移植期的"临时警告"策略不成立 |
| `InvariantGlobalization` | `true` | **沿用** | 全局文化不变 → `C015` 从"纪律"升级为"运行时保证" |
| `TrimMode` | `link` | **沿用** | 反射路径会被裁剪；dsh 依赖的运行时反射序列化**不可用**（`C022`） |
| `IsAotCompatible` | 逐项目开启 | **沿用** | 新增项目必须声明并保持 trim-safe |
| 包管理 | 根 `Directory.Packages.props` 中央版本，项目内**无版本号** | **沿用做法，另建文件** | 本仓自己的 CPM；禁止 `VersionOverride`、浮动版本 |
| 测试 | xunit.v3 3.2.2 + NSubstitute 5.3.0 | **沿用选型** | 测试命名 `MethodName_WhenCondition_ShouldExpectedBehavior` |
| JSON | 源生成（`CoreJsonContext`、`ScenarioJsonContext`） | **沿用范式，另建 context** | dsh 的"显式字段顺序 + 缺席省略"由源生成 + 手写 converter 实现（`S002`） |
| 关键依赖 | `Microsoft.Extensions.AI` 10.7.0、`YamlDotNet` 15.1.2、`Sqlite` 10.0.9、`ModelContextProtocol` 2.2.0、`Spectre.Console` 0.57 | **词汇选型可沿用，版本以本仓 CPM 为准** | 不引入 `Spectre.Console`（`T004`）、不引入 `System.CommandLine`、不引入 `Sqlite`（无 SQLite 需求） |

> **"沿用属性、不沿用文件"是参考制与分工制的具体差别**：`Directory.Build.props` 由本仓自己写，注释、理由、取舍都由自己负责。抄文件的人不知道每一行为什么在这；抄属性的人必须能对每一行说出理由——说不出的就不要。

### 它的运行时四条车道（借的是"诚实"，不是机制）

| 它的车道 | 含义 | 本仓的对应 |
|---|---|---|
| `Core` | 默认路径，有自动化测试背书 | `resolved` 的差异 |
| `Optional` | 启用对应配置/包才可用 | `accepted` 的差异 |
| `Experimental` | 可评估，不是承诺的稳定面 | `accepted`（附风险说明） |
| `JIT-only` | 需要 `jit` 车道，`aot` 下 fail fast | `gap`（如 `C020` HMR） |

> 这套四分法与 `resolved / accepted / gap` 天然同构。**照抄它的诚实**：`Not supported` 要 fail fast 并给明确诊断，不许静默降级。这一条本仓写进 `03-acceptance.md` 的验收纪律。

## 二、可借的部件形状（全部自建，无一复用）

这张表的每一行都是"**看它怎么组织，自己写一遍**"。上一版这里写的是"可直接复用的资产"，那是在嵌宿主前提下成立的；现在不成立。

| 它有的部件 | 位置 | 借什么（形状） | 明确**不**借什么 |
|---|---|---|---|
| 场景测试框架 | `src/OpenClaw.Testing/ScenarioHarness.cs`、`ScenarioLoader.cs`、`ScenarioOracles.cs`、`ScenarioQualityGate.cs`、`ScenarioReports.cs` | 加载 / 断言 / 质量门 / 报告四段职责切分 | 场景模型与 oracle 词汇（面向它自己的运行时） |
| 回放客户端 | `TrajectoryReplay.cs`（**实现 `IChatClient`**）、`TrajectoryReplayFixture.cs` | 一次性离线 provider 的骨架、偏离检测（`_diverged`）思路 | fixture schema（其 v1 与 dsh 会话 JSONL 不同） |
| 回放导入器 | `TrajectoryReplayImporter.cs` | 边界校验策略：大小/条数上限、脱敏管道顺序 | 输入格式（它读自己的轨迹导出） |
| 回归运行器 | `HarnessRegressionRunner.cs`、`HarnessRegressionScenarios.cs` | 批量执行 + 报告的结构 | 场景定义 |
| 源生成 JSON | `CoreJsonContext`、`ScenarioJsonContext`、`HarnessRegressionJsonContext` | AOT 安全的序列化范式与 context 拆分粒度 | 类型集合（dsh 类型要独立 context，`C022`） |
| 工具执行层 | `src/OpenClaw.Agent/OpenClawToolExecutor.cs`、`Tools/*`、`CapabilitySlotExecutor.cs` | 审批 → 策略解析 → 槽位执行 → 审计这条链的分段 | 工具契约形状（dsh 有 `ABORTED` / `ABORTED_BEFORE_DISPATCH` 哨兵与 PTC 派发，`C024`） |
| Agent 循环 | `AgentRuntime.cs`、`RunTurnAsync` / `RunStreamingAsync`、`CircuitBreaker.cs` | 循环外壳的接口切分（同步/流式两入口）、熔断位置 | 轮次语义（dsh 双队列 + 三幕剧 + 截断纪律，`C030`） |
| 提示词构建 | `AgentSystemPromptBuilder.cs` | 分区拼装的代码形状 | 分区顺序与工具声明顺序（dsh 有 `tool-order.spec.ts` 锁定） |
| 会话管理 | `SessionManager.cs`（唯一所有者、`ConcurrentDictionary` + `IMemoryStore`） | "单一所有者 + 并发字典"的持有方式 | **持久化模型**（它的 `History` 是可变列表，dsh 是追加日志，`S003`） |
| 可观测性 | `RuntimeMetrics.cs`、`Telemetry.cs`、`ToolAuditLog.cs`、`TurnTokenUsageAuditLog.cs` | 指标/审计的接入点位置 | 语义（dsh 有自己的 `telemetry/*` 事件） |
| 插件发现与策略 | `Core/Plugins/PluginDiscovery.cs`、`PluginCapabilityPolicy.cs`、`PluginPackageCompatibility.cs` | "发现 → 能力策略 → 版本兼容门禁"三段式 | Cordis 的 effect/isolate/intercept 语义（`C001`） |
| 凭证与脱敏 | `Security/*`、`Vault` 适配 | 密钥读取与脱敏的调用位置 | — |

### 借的纪律

1. **不 fork。** 它现在不在依赖图里，谈"改它"没有意义。若将来真需要它的某个部件，走 `Dsh.Hosting`（可选项目）路径，在此之前不引入耦合。
2. **不复制约定。** 它自己的命名/分层不带进来；本仓一律 C# 14 风格（file-scoped namespace、primary constructor、4 空格、Allman）。
3. **不扩大兼容声明。** 没有测试背书的等价，一律不写进文档（它 `AGENTS.md` 的原话，本项目照抄）。
4. **借形状必须能说出理由。** 每一处"照它这么写"都要在代码注释里写明"为什么不是别的写法"。说不出的，按 `00-reference.md` 的默认纪律——**自己决定**。

## 三、能力映射矩阵（dsh 包 → 本仓项目）

`dsh` 包 → 本仓项目 → 处置。**没有"扩展宿主"这一列了**，因为宿主已经不存在。

| dsh（行为源） | 行数 | 本仓项目 | 处置 | 参考里能借什么 |
|---|---|---|---|---|
| `vendor/cordis`（Context/Service/Events/Fiber） | 2,696 | `Dsh.Cordis` | **自建** | 无等价物；只能从下游 351 个包的用法反推语义（`C001`） |
| `vendor/schemastery` | 962 | `Dsh.Schema` | **自建** | OpenClaw `PluginConfigValidator` 的"校验器 + 路径化错误"两段式；错误形状必须是 dsh 的 `{path,message}` |
| `packages/core/session`（62 事件 / v4） | 3,387 | `Dsh.Session` | **自建** | `SessionManager` 的单一所有者持有方式（`S003`） |
| `packages/session/session-persistence-jsonl` | 5,489 | `Dsh.Session.Persistence` | **自建** | 无等价物；zstd 由本仓自行引入（`S001`） |
| 会话格式迁移 v0→v4 | — | `Dsh.Session.Format` | **自建** | 无等价物 |
| `packages/llm/llm`（词汇 + 适配器契约） | 4,088 | `Dsh.Ai` | **自建** | M.E.AI 的 `IChatClient` 只在边界出现（`N005`） |
| `packages/llm/llm-deepseek` | 4,008 | `Dsh.Ai.DeepSeek` | **自建** | wire 字段差异必须自己实现并锁形状（`N001`） |
| `llm/retry`、`token-meter` | — | `Dsh.Ai.Retry` | **自建** | — |
| `packages/core/agent-loop` | 2,738 | `Dsh.AgentLoop` | **自建** | `AgentRuntime` 的同步/流式双入口切分（`C030`） |
| `packages/core/tools` | 5,802 | `Dsh.Tools` | **自建** | 审批/策略/审计三段链的代码形状（`C024`） |
| `packages/core/system-prompt` | 691 | `Dsh.SystemPrompt` | **自建** | 分区拼装范式 |
| `packages/boot/app-boot`（profile/bundle/patch） | 5,428 | `Dsh.Boot` | **自建** | 无等价物（四层 YAML 叠加） |
| `apps/cli`（headless） | 14,268 | `Dsh.Cli` | **自建** | 无等价物；纯文本输出通道（`T004`） |
| `packages/sdk`（JSON-RPC） | 2,231 | `Dsh.Sdk` | **自建** | 方法表以 dsh 为准 |
| `packages/acp/acp` | 1,869 | `Dsh.Acp` | **自建** | 不复用 A2A（协议不同，`N008`） |
| `packages/test-support/*` | 7,201 | `Dsh.TestSupport` | **自建** | 场景四段职责切分（见第二节） |
| — （dsh 无此层） | — | `Dsh.Infra` | **自建** | 时钟/文件/进程/环境抽象；原先指望宿主 `Core` 提供，现在自己写 |
| Agent 外壳（dsh 无上游对应） | — | `Dsh.Agent.Maf` | **自建** | MAF `AIAgent` 契约，详见 `07-agent-runtime-maf.md` |
| UI（`packages/client`/`apps/web`/`apps/desktop`） | 168,434 | — | **不做** | 范围声明，不是"别人已经有了" |

## 四、五个语义取舍（原六个冲突，三个已随落位变更退役）

上一版这里列的是"与 OpenClaw.NET 的六个语义冲突"，前提是两套实现要**共存**。现在只有一套实现，其中三个冲突的前提消失了。

### 已退役（问题不存在了，不是问题解决了）

| 原冲突 | 为什么退役 | 差异台账处置 |
|---|---|---|
| ~~冲突 1：会话持久化模型 —— 追加日志 vs 可变会话 + SQLite~~ | 不再有 SQLite 路径要与 dsh 日志并存。**只有一套**：追加事件日志是唯一写入口，消息列表/统计/`AgentSession` 缓存全是投影 | `S003` 已标**不适用**（原为"双写风险"，现在没有第二套要防） |
| ~~冲突 2：插件模型 —— Cordis vs PluginKit~~ | 不再有 PluginKit。`Dsh.Cordis` 是唯一插件内核，不需要 `IPluginBridge` | `C023` 已标**不适用**（原为"双插件模型并存的代价"）；`Dsh.PluginBridge` 项目取消 |
| ~~冲突 6：配置 —— 四层 YAML 叠加 vs 强类型 Options~~ | 不再需要映射到 `GatewayConfig`。`--dump-config` 输出即终态 | 无差异编号；原"配置映射"工作量消失 |

> **退役不等于不重要**：这三条仍然写在账本里，标"不适用"而非删除——因为将来若有人提"要不要嵌进某个宿主"，这三条会立刻复活，届时账本上得有据可查。

### 仍在的五个取舍（现在是本仓内部的取舍，不是两套实现的对撞）

#### 取舍 1：工具契约 —— dsh 哨兵 vs M.E.AI `AITool`

- dsh：`ToolDefinition` + `ToolExecutionResult`（成功/失败联合）、哨兵 `TOOL_ABORTED` / `ABORTED_BEFORE_DISPATCH`、PTC（模型写代码串工具）、`DEFAULT_MAX_PARALLEL_TOOL_CALLS = 10`。
- 参考提供的候选：`Microsoft.Extensions.AI.AITool` / `FunctionCallContent`，以及 OpenClaw 的审批-策略-审计链形状。
- **决策**：**契约用 dsh，执行链自建参照其分段。** `Dsh.Tools` 拥有 dsh 形状（含哨兵语义与三幕剧），审批/策略/审计三段由本仓实现；`AITool` 只出现在 M.E.AI 边界与 `Dsh.Agent.Maf` 的 `DshToolAdapter` 里。
- 登记：`C024`（已改写为"执行链自建"）。

#### 取舍 2：内容与增量词汇 —— 7 类 `ContentBlock` vs `AIContent`

- dsh：`ContentBlock` 7 类（text / reasoning / image / file / tool-call / tool-addition / tool-removal），`StreamChunk` 带 **`index` + `Partial` 完整快照**；`assistant-stream` 还有"chunk 记录粗化"（assembler）。
- MAF / M.E.AI：`ChatResponseUpdate` + `AIContent` 子类（`TextContent` / `DataContent` / `FunctionCallContent` / `TextReasoningContent`…），无"partial 快照"概念，无 tool-add/remove 块。
- **决策**：**dsh 词汇是内部契约，M.E.AI 只在适配器边界出现。** 不把 `ChatResponseUpdate` 当内部流类型——否则"每个事件带 Partial 快照"这个设计（把状态管理收敛到 1 个生产者）会丢。
- 登记：`N005`。

#### 取舍 3：事件分发 —— 五模式 vs middleware/pipeline

- dsh：`emit` / `parallel` / `serial` / `bail` / `waterfall` 五种，顺序与短路语义皆有测试锁定（`serial-listener-review.spec.ts`）。
- 参考提供的候选：OpenClaw 的 `Middleware` + hooks + `MessagePipeline`；MAF 的 `DelegatingAIAgent` 装饰链。
- **决策**：**内核用 `Dsh.Cordis` 的五模式分发；装饰链只出现在 `Dsh.Agent.Maf` 外向**。不允许把 dsh 事件塞进任何 pipeline 复用它（短路语义不同）。
- 登记：`C001` + `C019` 关联。

#### 取舍 4：回合归属 —— MAF 生命周期 vs dsh 回合语义

完整论述在 `07-agent-runtime-maf.md` 第 3 节。此处只留一句：**MAF 管外壳，dsh 管回合；内置函数调用循环关闭**（`C025`、`C027`）。

#### 取舍 5：`AgentSession` 是派生缓存而非权威状态

完整论述在 `07-agent-runtime-maf.md` 第 3 节。此处只留一句：**key = 日志前缀哈希 + 包版本 + schema 版本；前缀改写即丢弃重建**（`C026`）。

## 五、本仓解决方案布局（与 `05-roadmap.md` 第 3 节同源）

**没有"新增/修改宿主项目"这一节了**——本仓即解决方案根，所有项目都是自己的。

```
E:\GitHub\deepseek-harness-dotnet\
├── Dsh.slnx                            # 自有解决方案，17 个 src 项目
├── Directory.Build.props               # 自有工程基线（借属性组合，理由自己写）
├── Directory.Packages.props            # 自有 CPM；Microsoft.Agents.AI = 1.28.0 单点锁定
├── global.json
├── src/                                # 17 个项目，见 05-roadmap.md 第 3 节
├── test/                               # Dsh.TestSupport + Dsh.*.Tests + WireShape.*.Tests
├── samples/                            # 可运行示例（全部进解决方案）
├── porting/                            # 三本账 + 六份指纹
└── corpus/                             # 差分语料
```

**`Dsh.slnx` 的引用约束（这是参考制的执法点）**：

| 约束 | 检查方式 | 违反后果 |
|---|---|---|
| 不出现任何 `OpenClaw.*` 项目引用或包引用 | `grep -r "OpenClaw\." Dsh.slnx src/*/*.csproj` 必须零命中 | 违反即"落位"偷偷复活 |
| 不出现任何 `SharpClaw.*` 引用 | 同上 | 同族对照变成事实依赖 |
| `Microsoft.Agents.AI` 只被 `Dsh.Agent.Maf` 引用 | `grep -rl "Microsoft.Agents.AI" src/` 只应命中一个 csproj | `AIAgent` 泄漏到 L2–L4 |
| `Microsoft.Agents.AI` 版本只在 `Directory.Packages.props` 出现一次 | 版本字面量全局唯一 | `N007` 基线唯一性被破坏 |

> 上一版这里的"改动清单（唯一允许碰既有项目的地方）"整节取消。它存在的意义是"把对宿主的侵入面积压到最小"；现在侵入面积是零，因为不碰别人的仓库。

## 六、纪律（照抄对方 `AGENTS.md` 的硬约束，逐条落到本仓）

| 它的原文要求 | 本仓的落地形式 |
|---|---|
| 保持 Core 轻量与 AOT 友好 | 核心路径（L2–L4）禁止反射密集与 trim 不安全依赖；`IsAotCompatible` 逐项目声明 |
| 可选集成必须可选 | 不支持的接口 **fail fast 并给明确诊断**，不许静默降级（对应 `C020` HMR 的 `gap` 处置） |
| 没有测试就不扩大兼容声明 | 升级为：**没有语料/测试就不标 `resolved`**（`00-reference.md` 的账本纪律） |
| 小步可组合，避免大爆炸式重写 | 批次划分：T→B0→B1→B2→B3→{B3.5, B4}→B5，不许跳批 |
| 涉及运行时兼容的改动必须写明 AOT/JIT 影响 | 每条差异的"风险"字段必须答"这条在 AOT 下会怎样" |
| 新增依赖只进根 `Directory.Packages.props`，项目内不写版本号 | 同；本项目额外禁止 `System.CommandLine`、`Spectre.Console`、`FluentAssertions`、`Sqlite` |

## 七、同步策略（实现参考 A：只跟工程基线，不跟行为）

| 项 | 策略 |
|---|---|
| 频率 | 每周 `reference_lock.py check` 一次，与 dsh 同批执行 |
| 漂移处置 | **不改变行为基线**；只影响"我们借的形状是否还成立" |
| 真正要跟的东西 | `Directory.Build.props` 的属性组合（AOT/全局化/警告即错误）、xunit.v3 与 NSubstitute 的版本节奏、源生成 JSON 的用法是否有新范式 |
| 不跟的东西 | 它的业务能力、它的 `Session` 模型、它的插件模型、它的 CLI 命令面 |
| 高危面（会影响"借的形状"） | `IServiceCollection` 组合根惯例、`Directory.Build.props` 的 AOT 设置、`Directory.Packages.props` 的 M.E.AI 版本（与 MAF 1.28.0 的传递依赖要对得上（10.11.0）） |

```bash
python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/openclaw.net" \
  --dest porting/reference-lock.openclaw.json
```

> **一条自检**：如果某次同步之后，本仓开始出现"因为 OpenClaw 这么写所以我们这么写"而**说不出第二理由**的代码，说明参考制正在退化成模仿制——那处代码应当被重审。
