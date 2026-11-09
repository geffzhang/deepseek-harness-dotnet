# Agent 底座：Microsoft Agent Framework（实现参考 B）

> ⚠️ **基线升级注记（2026-11-09）**：本仓 MAF 基线已由 **1.23.0 → 1.28.0**（与 `openclaw.net/Directory.Packages.props:45` 对齐），`Microsoft.Extensions.AI.Abstractions` 同步 10.10.1 → **10.11.0**。本文以下大量 `1.23.0` 字样记录的是**旧基线时期的 API 形状与论证**，它们是 `SharpClawCode`（仍钉 1.23.0）的历史证据，**不是 1.28.0 的签名**。B3.5 开工前必须逐条用 1.28.0 包内 XML 文档 + `openclaw.net` 同版本可编译用法复核；凡「与本仓同版本」「可作活证据」的旧句一律按此注记降级读。保留原数字是为了不假装已经复核过 —— 悄悄把 1.23.0 改成 1.28.0 会让这些形状看起来已验过。

> 六个参照物里，它是唯一**进依赖图**的——`Microsoft.Agents.AI` 会被真正引入，只是被约束在 `Dsh.Agent.Maf` 一个项目里。
>
> | 参照物 | 角色 | 锁定 |
> |---|---|---|
> | `deepseek-harness` | **行为源**（做什么） | `687f282e` |
> | `openclaw.net` | **实现参考 A**（C# 怎么写） | `108eb8c3` |
> | `agent-framework/dotnet`（MAF） | **实现参考 B / Agent 底座**（Agent 生命周期、会话状态、流式契约、装饰链） | `a8e284c`，**以包 1.23.0 为准** |
> | `SharpClawCode` | **实现参考 C**（同族同版本已成型的写法与已踩的坑） | `4ee795ef` |
>
> 接线范式参照 `openclaw.net/src/OpenClaw.MicrosoftAgentFrameworkAdapter`（4,717 行）的**结构**——但那是 1.10.0 时代的产物，本仓基线曾是 **1.23.0**（现 1.28.0），类型签名以 `SharpClawCode` 与包内 XML 文档为准。
>
> **两份外部验证**：
> 1. `OpenClaw.MicrosoftAgentFrameworkAdapter` 证明了"`AIAgent` 可以只当外壳"这条路在 `aot` / `jit` 两条车道都能走通（它的 `MafAgentRuntime` 就是把回合交给 MAF，反证"外壳与回合可以分离"）。
> 2. `SharpClawCode` 的 `SharpClawFrameworkAgent : AIAgent` + `ProviderBackedAgentKernel`（自建工具循环，不用 `FunctionInvokingChatClient`）在 **1.23.0** 上独立走通了同一条路，说明本文 D1/D3 不是推演（见 `08-peer-implementation-sharpclaw.md` 第二节）。**但它同时给出三处反例**：缓冲式假流式（`C029`）、串行工具循环（`C030`）、扁平内容块（`C031`）——照抄形状可以，照抄实现不行。
>
> 本文对应 **B3.5 批次**（`05-roadmap.md` 第 2 节）：它没有上游行为可对照，验收判据是"接线正确 + 外壳不改变行为"，与 B3 的"行为等价"是两件事，因此单列。

## 一、版本事实（先说清楚，否则后面全是空谈）

| 项 | 值 |
|---|---|
| 读取的源码 | `E:\GitHub\agent-framework` @ `a8e284ca`（2026-10-22，3,664 commits，5,550 files） |
| **本项目基线包** | `Microsoft.Agents.AI` **1.28.0**（在 `Directory.Packages.props` 单点锁定；本节表格的 1.23.0 为旧基线记录） |
| 参考 A 使用的包 | `Microsoft.Agents.AI` **1.10.0**（`openclaw.net/Directory.Packages.props` 第 45 行）——**仅供参考，不跟** |
| 参考 C 使用的包 | `Microsoft.Agents.AI` **1.23.0**（`SharpClawCode/Directory.Packages.props` 第 9 行）——**与本仓 1.28.0 不同版本，降级为 1.23 线历史形状** |
| SDK | `global.json` 固定 `10.0.401`，`rollForward: minor` |
| 结论 | **本仓自定基线 1.23.0。仓库 main 与 1.23.0 同在一条线上，可读 main 推断意图，但签名以 1.23.0 编译产物为准；参考 A 的 1.10.0 写法不能直接搬。** |

**这条判断的性质变了**：上一版是"跟宿主，只能用 1.10.0，读 main 是事故"；现在是"自己定 1.23.0，可以读 main，但必须用 1.23.0 的编译结果交叉验证"。放宽的代价是**失去了"有一个已经跑着的宿主当锚"**，所以交叉验证不能省：

| 判断对象 | 可信度排序 |
|---|---|
| 某 API 在 1.23.0 是否存在、签名是什么 | ① NuGet 包 1.23.0 内 XML 文档与程序集反射 → ② `SharpClawCode` 里同版本的调用点 → ③ 仓库 `main` 源码 |
| 某 API 的行为语义 | ① dsh 要什么（行为源） → ② 1.23.0 源码（若 tag 可得） → ③ 仓库 `main` |

> **`N007` 的含义随之改写**：上一版是"两仓钉不同版本，只跟宿主"；现在是"**本项目基线唯一**——1.23.0 在 `Directory.Packages.props` 出现且只出现一次，不写条件编译垫片，不引 1.10.0 兼容层"。参考 A 的 1.10.0 只用来读**结构**（哪几个部件、怎么分层），不用来读**签名**。

## 二、MAF 提供什么（可直接吃下的部分）

| 能力 | 类型 | 对 dsh 移植的意义 |
|---|---|---|
| Agent 抽象与生命周期 | `AIAgent`（`RunAsync` / `RunStreamingAsync` / `CreateSessionAsync`） | B3 的**外壳**不用自己造 |
| 会话状态 | `AgentSession` + `AgentSessionStateBag`（1.23.0 签名）+ `SerializeSessionAsync` / `DeserializeSessionAsync` | 会话状态可序列化，能旁挂落盘（见 D2） |
| 装饰链 | `DelegatingAIAgent`、`AIAgentBuilder`、`LoggingAgent`、`OpenTelemetryAgent` | 观测/日志/OTel 可插拔，不必侵入回合逻辑 |
| 默认实现 | `ChatClientAgent`（基于 `IChatClient`） | 可作对照；**dsh 车道不用它**（它默认开内置函数调用循环） |
| 钩子 | `AgentHooks`（工具调用前后拦截） | 审批与审计可挂，但**不等于** dsh 的五模式事件 |
| 工具审批 | `Harness/ToolApproval/ToolApprovalAgent` | 可借用，但 dsh 的审批事件是行为契约，必须自己发 |
| 工作流 / 耐久 | `Microsoft.Agents.AI.Workflows`、`.DurableTask` | 子代理与长任务后补批次的跳板 |
| 结构化输出 | `AIAgentStructuredOutput` | 标题生成等辅助请求可用 |

> **1.23.0 与 1.10.0 的形状差异**（影响本文所有代码片段）：`AgentSession` 的构造已改为 `base(AgentSessionStateBag)` 形式，`StateBag` 直接暴露为 `AgentSessionStateBag` 类型。`SharpClawCode` 的 `SharpClawAgentSession` 是 1.23.0 的真实用法样板，`DshAgentSession` 照它写。**参考 A 的 `MafSessionStateStore` 读的是 1.10.0 的形状，取其"key 设计"与"旁挂落盘"思路，不取其 API 调用。**

## 三、适配器给的是"接线图"（照抄结构，不照抄业务）

`OpenClaw.MicrosoftAgentFrameworkAdapter` 的八个部件，逐一对应到本仓（**注意：本仓全部自建，无一复用**）：

| 适配器部件（1.10.0） | 作用（可借的结构） | 本仓的对应（1.23.0） |
|---|---|---|
| `MafAgentRuntime : IAgentRuntime` | 运行时接口的 MAF 实现，与 `AIAgent` 分两个类型 | **只借"分两个类型"这个判断**：`DshAgentRuntime`（对内组合根）+ `DshAgent : AIAgent`（对外契约）。本仓没有宿主 `IAgentRuntime` 要实现，所以 `DshAgentRuntime` 是一个普通服务类 |
| `MafAgentFactory` | 组装 `ChatClientAgent`（system prompt + tools） | `DshAgentFactory`（提示词用 `Dsh.SystemPrompt` 装配结果，**不构造 `ChatClientAgent`**，构造 `DshAgent`） |
| `MafExecutionServiceChatClient` | 把 LLM 执行服务包成 `IChatClient` | `DshChatClient : IChatClient`（把 **dsh DeepSeek wire** 包成 `IChatClient`，供回放与真实 provider 两路替换） |
| `MafToolAdapter : AIFunction` | 把工具包成 `AIFunction` | `DshToolAdapter : AIFunction`（内部走 **dsh 三幕剧**，末端落 `DshToolExecutor`——**自建，不委托给任何宿主**） |
| `MafSessionStateStore` | MAF `AgentSession` 旁挂落盘，**按历史哈希 + MAF 包版本 + schema 版本**判定是否复用 | 照搬该 key 设计：**旁挂 keyed by dsh 日志前缀哈希 + 包版本 + schema 版本**（见 D2） |
| `MafTelemetryAdapter` | 遥测桥接 | `DshTelemetryAdapter`（映射到自建 `ITelemetrySink`） |
| `MafJsonContext` | 源生成 JSON 上下文 | `DshJsonContext`（AOT 要求，`C022`） |
| `MafCapabilities.EnsureSupported` | 车道能力声明 | 同样声明：`aot`/`jit` 两条车道都支持，但**模块级 HMR 只在 `jit`**（`C020`） |

**关键结构可借**（`MafAgentRuntime.cs:663`，形状而非签名）：

```csharp
// 借的是"每回合按当前会话重新取工具声明并构造 Agent"这个形状。
// 不借的是它构造 ChatClientAgent 的做法——dsh 车道构造 DshAgent。
private DshAgent CreateAgent(DshSession session, string? userMessage = null)
{
    var tools = _toolExecutor.GetToolDeclarations(session)
        .Select(tool => _dshToolsByName[tool.Name])
        .ToArray();
    return _agentFactory.Create(_chatClient, GetSystemPrompt(session, userMessage), tools);
}
```

与 `LoadAsync(agent, session, sidecarHash, ct)` 组合使用：**先按哈希取会话状态，再跑一轮**。dsh 的等价物是"按日志前缀哈希"，语义更硬（日志是权威源）。

## 四、两层职责划分（原三层，宿主那层已并入自建）

```
┌──────────────────────────────────────────────────────────────┐
│ MAF（Microsoft.Agents.AI 1.28.0）—— 唯一进依赖图的参考        │
│  · Agent 生命周期：RunAsync / RunStreamingAsync / Session     │
│  · 会话状态：AgentSession + AgentSessionStateBag + 序列化      │
│  · 装饰链：Logging / OTel / Hooks                             │
│  · 托管与工作流：Workflows / DurableTask（后补）               │
├──────────────────────────────────────────────────────────────┤
│ dsh 层（本仓全部自建）                                        │
│  · 回合语义：双队列、三幕剧、截断纪律、顺序纪律                  │
│  · 事件：Cordis 五模式分发                                     │
│  · 流词汇：StreamEvent（含 Partial 快照与 index）               │
│  · 会话权威：追加事件日志（唯一写入口）                          │
│  · 工具执行：DshToolExecutor（审批 / 策略 / 审计）              │
│  · 遥测：ITelemetrySink                                        │
└──────────────────────────────────────────────────────────────┘
```

**一句话**：MAF 管**一个 Agent 怎么活**，dsh 层管**一个回合怎么走**、**一次工具调用怎么落地**。

> **与上一版的差别**：上一版还有第三层"宿主 OpenClaw.NET"承担工具执行/遥测/凭证。现在这一层的活全部由 `Dsh.Tools`、`Dsh.Infra`、`Dsh.Boot` 自己干。**代价是 B3 与 B4 的工作量上升**（见 `05-roadmap.md` 第 4 节估算），收益是 D3 从"契约是 dsh、执行是别人"变成"从头到尾都是 dsh"——少了一层语义翻译，也就少了一整类"翻译错了但两边都自洽"的 bug。

## 五、六条决策

### D1 — MAF 是 AgentRuntime，但不接管回合内部

`DshAgent : AIAgent`（**直接实现，不用 `DelegatingAIAgent`**），`RunStreamingAsync` 内部执行 dsh 回合：

> **为什么不用 `DelegatingAIAgent`**：它要求有一个 `InnerAgent` 把调用转过去，而 dsh 车道没有"内层 Agent"——回合本身就在这里面实现。硬套 `DelegatingAIAgent` 会逼我们造一个空转的内层 Agent，那是纯粹的仪式感，还会让装饰链误以为多了一层可观测边界。装饰需求交给 `AIAgentBuilder` 在**外层**套（`LoggingAgent` / `OpenTelemetryAgent`），这才是 MAF 装饰链的本来用法。

```
用户消息 → 双队列取待办 → 组装请求（dsh SystemPrompt）
        → IChatClient 流式取回（dsh wire）→ StreamEvent（含 Partial）
        → 若一轮因 length 截断：所有 tool call 一律不执行，直接返回错误事件
        → 否则三幕剧执行工具 → 结果按源顺序写回 → 判是否继续
```

理由：MAF 的 `ChatClientAgent` 默认把 `IChatClient` 包进 `FunctionInvokingChatClient`（`ChatClientAgentOptions.AllowConcurrentInvocation`），工具在**模型一要求时立刻执行**、结果**按完成顺序**追加。这与 dsh 的两条硬纪律直接冲突：

- **截断纪律**：本轮截断 → 一个工具都不许执行（`FunctionInvokingChatClient` 无法表达"先看 finish_reason 再决定执行"）；
- **顺序纪律**：事件按完成顺序、**数据按源顺序**合成（它按完成顺序追加结果）。

所以 dsh 车道**不走内置函数调用循环**：自己消费 `FunctionCallContent`，自己执行、自己写回、自己决定是否继续。MAF 提供 `AIAgent` 契约与流式外壳，`RunAsync` 的调用方（`Dsh.Cli` / `Dsh.Sdk` / 任何 MAF 消费者）完全看不出差别。

> **同行给出的两个反例**（`SharpClawCode`）：它的 `SharpClawFrameworkAgent.RunCoreStreamingAsync` 是 `await RunCoreAsync()` 之后再 `ToAgentResponseUpdates()`——**假流式**（`C029`）；它的内核 `foreach + await` 串行分派工具——**丢掉了并行这个可观察行为**（`C030`）。两者都能编译、都有测试、都"能跑"，只是与 dsh 不是同一个东西。这就是为什么本文反复强调"借形状不借实现"。

### D2 — `AgentSession` 是派生缓存，不是权威

照 `MafSessionStateStore` 的模式，但把 key 换成 **dsh 日志前缀哈希**：

```csharp
// 权威：dsh 追加日志（唯一写入口，S003）
// 派生：MAF AgentSession（缓存，keyed by log prefix hash + MAF package version + schema version）
var key = Sha256(log.ComputePrefixHash(uptoSeq) + mafVersion + schemaVersion);
var session = await _mafStateStore.LoadOrCreateAsync(agent, key, ct);
```

日志前缀哈希变化的三种情况，处理方式不同：

| 变化 | 含义 | 处理 |
|---|---|---|
| 尾部追加 | 正常推进 | 复用缓存，增量推进 |
| 前缀被改写（fork / 修复 / 迁移） | 权威变了 | **丢弃缓存并重建**（不许"尽量复用"） |
| MAF 包版本或 schema 版本变 | 缓存格式不可信 | 丢弃重建 |

### D3 — 工具契约是 dsh，执行链也自建

`DshToolAdapter : AIFunction` 与参考 A 的 `MafToolAdapter` 同构，但内部只有一件事：**把 dsh 的三幕剧结果转成 MAF 能看的形状**。执行链本身在 `Dsh.Tools` 里自建。

```
dsh: 顺序预检（schema/权限/审批）→ 并行执行（上限 10）→ 按源顺序合成
                                        │
                                        └─► DshToolExecutor（自建：审批 / 策略 / 审计）
                                              · 审批事件走 Cordis 五模式
                                              · 审计写 dsh 事件流，不写外部审计日志
                                              · 进程/文件落地经 Dsh.Infra
```

`AIFunction` 只是"给 MAF 看的形状"，不是执行语义的归属地（`C024` 已改写为"执行链自建"）。

### D4 — 事件权威是 Cordis 五模式，MAF 的 Hooks 只是旁路

MAF 的 `AgentHooks`、`LoggingAgent`、`OpenTelemetryAgent` 可以做观测与拦截，但它们**没有** `serial` / `bail` / `waterfall` 的短路与环绕语义，也没有"顺序可断言"的保证。

- dsh 车道的**行为契约事件**走 `Dsh.Cordis` 五模式（有测试锁定顺序）；
- MAF 装饰链**只用于**日志、OTel、调试观测，不得作为行为分支的判定点。

### D5 — 流式词汇不交给 `AgentResponseUpdate`

`AgentResponseUpdate` / `AIContent` 是 M.E.AI 的增量模型（`N005` 已登记）。dsh 的 `StreamEvent` 带 `index` 与 `Partial` 完整快照，这是"状态管理收敛到单生产者"的设计基础。

做法：**内部流类型是 dsh 的 `StreamEvent`**；MAF 边界处做双向转换：

- `FunctionCallContent` → dsh `tool-call-delta`（带 index 归属）
- `TextReasoningContent` → dsh `reasoning-delta`
- 自定义 `AIContent` 子类承载 dsh 独有块：**tool-addition / tool-removal**（M.E.AI 无对应物）
- 每个转换后的 `StreamEvent` 附当前 `Partial` 快照（由 dsh 侧聚合器维护，不依赖 M.E.AI）

### D6 — 车道声明照抄

`MafCapabilities.EnsureSupported` 在 `aot` 与 `jit` 都返回"支持"。本项目照抄这个诚实：

| 能力 | `aot` | `jit` |
|---|---|---|
| dsh 回合、工具三幕剧、会话日志、协议服务 | ✅ | ✅ |
| 模块级 HMR | ❌ fail fast `jit_mode_required` | ✅（`C020`） |
| 动态加载 JS 插件（若将来对接外部插件包） | ❌ | ✅ |

## 六、dsh 概念 → MAF 概念映射

| dsh | MAF | 说明 |
|---|---|---|
| `Agent`（`core/agent`） | `AIAgent` | 接口层直接对齐 |
| Agent 循环（`agent-loop`） | `DshAgent.RunCoreStreamingAsync`（`AIAgent` 的六个重写点之一） | **dsh 拥有回合语义**（D1） |
| 会话（`SessionEvent` 日志） | `AgentSession`（派生缓存，`AgentSessionStateBag`） | 权威在日志（D2） |
| 消息与内容块（7 类） | `ChatMessage` + `AIContent` 子类 | 扩展自定义 content（D5） |
| 流事件（`StreamChunk` + `Partial`） | `AgentResponseUpdate` | 边界转换，内部保留 dsh 形态（D5） |
| 工具（`ToolDefinition` + 哨兵） | `AITool` / `AIFunction` | `DshToolAdapter`（D3） |
| 系统提示词分区 | `ChatClientAgentOptions.Instructions` 的**字符串形态** | 由 `Dsh.SystemPrompt` 生成整串，MAF 只当字符串 |
| 遥测（`telemetry/*` 事件） | `OpenTelemetryAgent` + `ITelemetrySink` | 双出口，dsh 事件为准（D4） |
| 子代理（`subagent`） | `Workflows` / 独立 `AIAgent` | 后补批次 |

## 七、与 MAF 的新增冲突（已登记）

| 编号 | 冲突 | 决策摘要 |
|---|---|---|
| `C025` | AgentRuntime 归属：MAF 的生命周期 vs dsh 的回合语义 | MAF 管生命周期与流式契约；回合内部由 dsh 实现（D1） |
| `C026` | `AgentSession` 是权威还是缓存 | 派生缓存，key = 日志前缀哈希（D2） |
| `C027` | 工具循环：`FunctionInvokingChatClient` 完成序执行 vs dsh 三幕剧源序合成 | 关掉内置执行器，自己编排（D1/D3） |
| `N006` | 自定义 `AIContent` 子类在 AOT 下的序列化 | 显式注册到 `DshJsonContext` 与 `AIJsonUtilities` 选项；不依赖反射发现 |
| `C029` | 流式外壳：缓冲后转 update vs 真增量 | 复用重写点形状，内部必须真流（第五节 D5 的执行细则） |
| `N007` | MAF 基线唯一 | **1.28.0 单点锁定**，只出现在 `Directory.Packages.props` 一次；不写条件编译垫片，不引 1.10.0 兼容层（第一节） |

六条均已写入 `differences.jsonl`。参考 D/E 加入后，MAF 相关的账再补两条：`C033`（会话权威的第三种解法 + Thalos 记录的三条 MAF 陷阱）与 `N009`（参考项目里 MAF 三分歧 1.10.0 / 1.23.0 / 1.25.0，本仓仍锁 1.23.0）。全账 **64 条**：已接受 63 / 真实缺口 1 / 已解决 0。`resolved` 保持 0——它们要等 B3.5 的专属验收表全绿才允许改状态。

## 八、风险

| 风险 | 影响 | 处置 |
|---|---|---|
| **自定基线的锚点是自己** | 1.10.0 时代"宿主跑着，行为有实证"这个锚没了；1.23.0 的签名只能靠包内 XML + `SharpClawCode` 交叉验证 | 第一节的可信度排序表；每次升级包先跑 golden 重放再改代码 |
| **读 1.10.0 的写法去写 1.23.0** | 参考 A 的适配器代码在 1.23.0 上编译不过（`AgentSessionStateBag` 等形状已变） | 参考 A 只读"哪几个部件、怎么分层"，签名一律以 1.23.0 为准 |
| **从同行照抄流式/工具循环的实现** | 编译通过、测试全绿，但与 dsh 行为不同（假流式、串行工具） | `C029` / `C030` 各自有测试；只借重写点与职责划分 |
| MAF 处于快速演进（1.x 频繁发版） | 适配层反复改 | 适配层收在 `Dsh.Agent.Maf` 一个项目里，接口面窄；版本升级作为独立批次，不夹带 |
| 关闭内置函数调用循环后，"MAF 生态工具"（如 Workflows 内的 function 节点）不可直接用 | 后补批次受限 | 明确记录；需要时通过 `AIFunction` 适配器桥回 |
| 自定义 `AIContent` 的序列化与三方互操作 | 与其他 MAF 消费者交换消息时可能丢块 | `N006`；只用显式注册；跨边界降级为文本时记日志 |
| `AgentSession` 缓存与 dsh 日志不一致 | 出现"回放内容与日志不符" | 前缀哈希 + 版本号双 key；不一致即重建，不做"尽力合并" |
| **`AIAgent` 从 `Dsh.Agent.Maf` 泄漏到 L2–L4** | 全仓被 MAF 的形状绑架，换基线等于重写 | 引用约束表 + 每批开工 `grep -rl "Microsoft.Agents.AI" src/` 只应命中一个 csproj |

## 九、同步检查

```bash
python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/agent-framework" \
  --dest porting/reference-lock.agentframework.json
```

**特别注意**：`reference-lock.agentframework.json` 锁的是**源码仓库**（`a8e284c`），而实际编译用的是 **NuGet 1.23.0**。两者不是同一个东西——每次升级 NuGet 包，都要在 `03-acceptance.md` 记一行"包版本变更 + golden 重放结果"。

| 项 | 策略 |
|---|---|
| 频率 | 每周 `check`，但**默认不跟进** |
| 跟进触发条件 | **仅当本仓主动决定升级基线时**（不再由任何宿主代劳） |
| 升级判据 | ① 有非升不可的理由（安全修复、必须的 API）；② `Dsh.Agent.Maf` 单项目改动可覆盖；③ golden 重放全绿；④ 差异台账登记"因升级引入的行为变化" |
| 不跟的东西 | 仓库 main 的实验性 API、Workflows/DurableTask 的演进、任何"看起来更好"的重构 |
