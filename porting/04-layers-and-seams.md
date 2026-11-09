# 分层与接缝设计

> 这份文档回答两个问题：**依赖往哪个方向流**，以及**哪些变化被关在接缝外面**。
> 判据不是"架构好看"，而是控制爆炸半径——上游 351 个包依赖同一个内核，任何语义偏差都会全局扩散。
>
> **落位变更后的一个变化**：以前 L0 是"宿主"（`openclaw.net` 的既有栈），现在 L0 是"平台"（BCL + 我们自己选的 NuGet 包）。**没有宿主了，所以没有任何一层可以"靠别人已经搭好了"**。这条差别在每个接缝上都体现为"自建 vs 复用"，因此本文所有"落位"列已重写。

## 一、分层

依赖方向永远向下，**不允许反向**。

```
┌──────────────────────────────────────────────────────────────┐
│ L6 产品层  Dsh.Cli / Dsh.Sdk / Dsh.Acp / Dsh.Boot            │  装配、profile、patch、协议出口
├──────────────────────────────────────────────────────────────┤
│ L5 Agent 层  Dsh.AgentLoop / Dsh.Tools / Dsh.SystemPrompt /   │  循环、工具、提示词
│              Dsh.Agent.Maf（MAF 接线，唯一出口）               │  ← AIAgent 外壳
├──────────────────────────────────────────────────────────────┤
│ L4 会话层  Dsh.Session / Dsh.Session.Persistence /            │  事件日志、投影、恢复
│            Dsh.Session.Projection                             │
│            Dsh.Session.Format（v0→v4）                        │
├──────────────────────────────────────────────────────────────┤
│ L3 AI 层  Dsh.Ai / Dsh.Ai.DeepSeek / Dsh.Ai.Retry /           │  消息词汇、流事件、适配器
│           Dsh.Ai.TokenMeter                                   │
├──────────────────────────────────────────────────────────────┤
│ L2 内核层  Dsh.Cordis（Context/Service/Events/Fiber）          │  插件生命周期、DI、事件分发
│            Dsh.Schema（配置 schema 校验）                      │
├──────────────────────────────────────────────────────────────┤
│ L1 基础设施  Dsh.Infra（时钟/文件/进程/环境/原子写）           │  OS 边界
├──────────────────────────────────────────────────────────────┤
│ L0 平台  System.* / Microsoft.Extensions.* / Microsoft.Agents.AI │  MAF 只在 L5 出口被引用
└──────────────────────────────────────────────────────────────┘
```

> **MAF 的层位纪律**：`Microsoft.Agents.AI` 只允许被 `Dsh.Agent.Maf` 一个项目引用。L2–L4 认识 `StreamEvent`、`SessionEvent`、`RequestMessage`，**不认识** `AIAgent`、`AgentSession`、`AgentResponseUpdate`。一旦 L3 或 L4 里出现 `AgentSession`，MAF 就渗进了行为层，等于把 dsh 的行为基线托管给一个会随包升级而变的第三方。
>
> **三个实现参考都不在分层图里**。它们没有层位，因为**它们不参与构建**：不是项目引用、不是包引用、不是子模块。判断句：**如果 `Dsh.slnx` 里出现了 `OpenClaw.*` 或 `SharpClaw.*` 项目引用，分层就已经破了。** 把参考实现放进分层图，会诱导"它属于我们的架构"这一误解——而它只是一本书。

### 每一层"不该知道什么"

| 层 | 不该知道 | 若违反会怎样 |
|---|---|---|
| L6 产品 | — | — |
| L5 Agent | 配置从哪个文件来、profile 怎么叠加、有没有 HTTP | profile 逻辑渗进循环，任何配置格式变更都要改循环 |
| L4 会话 | 模型怎么调、工具怎么执行、UI 怎么渲染、**MAF 存在** | 会话格式被 wire 细节污染，历史日志读不出；MAF 升级导致日志格式被动搬迁 |
| L3 AI | 会话存在哪、Agent 有几轮、token 怎么计费 | 适配器被迫感知上层，新增供应商要改循环 |
| L2 内核 | 世界上有 LLM / 会话 / 工具 | 内核一旦认识业务，就再也不能被独立测试和复用 |
| L1 基础设施 | 一切业务概念 | 测试无法替换环境（时钟、文件、进程），只能跑真实环境 |

**自查句**：L2 内核层不该知道"会话"这个词。若 `Dsh.Cordis` 里出现 `Session`，分层已经破了。同样地，**L3/L4 里不该出现 `AIAgent`**，出现即 MAF 越位。

### 与上游分组的对应

| 本设计 | 上游分组 | 上游行数 |
|---|---|---|
| L2 `Dsh.Cordis` / `Dsh.Schema` | `vendor/cordis`、`vendor/schemastery`、`vendor/cosmokit`、`vendor/loader` | 6,967（B0） |
| L3 `Dsh.Ai*` | `packages/llm/*` | 8,943（B1） |
| L4 `Dsh.Session*` | `packages/core/session`、`packages/session/*` | 16,860（B2） |
| L5 `Dsh.Agent*` | `packages/core/{agent,agent-loop,tools,system-prompt,scope}` | 11,175（B3） |
| L6 `Dsh.Boot` / `Dsh.Cli` | `packages/boot/*`、`packages/bundle/*`、`apps/cli` | 10,360（B4） |
| L6 `Dsh.Sdk` / `Dsh.Acp` | `packages/sdk/*`、`packages/acp/*` | 4,100（B5） |

### 与三个实现参考的对应（全是"借范式"，不是"落位"）

分层不变。区别在于：**没有任何一层能"落到别人身上"**。表里"参考"列写的是"从哪借形状"，"本仓做法"列才是真正会发生的事。

| 本设计 | 参考（借什么形状） | MAF 角色 | 本仓做法 |
|---|---|---|---|
| L1 `Dsh.Infra` | A 的 `Core/Infrastructure`（文件/路径抽象）；C 的 `IFileSystem` | — | **自建**：`IEnvironment`（时钟/文件/进程/环境变量/随机）+ 原子写。测试用假实现，不碰真实环境 |
| L2 `Dsh.Cordis` / `Dsh.Schema` | 无对应物 | — | **自建**：effect 逆序回滚、服务就绪时序、isolate/intercept、五模式事件、`{path,message}` 校验错误 |
| L3 `Dsh.Ai*` | A/C 都用 `IChatClient` 作边界；C 的 `ProviderEvent` 作字段对照 | **不出现** | **自建** dsh 词汇 + `ILlmAdapter`；`IChatClient` 仅在 `Dsh.Agent.Maf` 边界被包一层 |
| L4 `Dsh.Session*` | C 的 `NdjsonEventStore`（**只借写入形状**，`C028`）、`SessionStorageLayout`（目录即契约） | **不出现** | **自建**：唯一写入口是追加日志；准入策略、尾部损坏报告、v0→v4 迁移、zstd |
| L5 `Dsh.AgentLoop` | C 的 `ProviderBackedAgentKernel`（借"循环该放哪"，不借"串行实现"，`C030`） | — | **自建**：双队列、三幕剧（预检串行 / 执行并行 ≤10 / 源序合成）、截断闸门 |
| L5 `Dsh.Tools` | C 的 `IPermissionPolicyEngine` + `IApprovalService` 分层 | — | **自建** `DshToolExecutor`：策略判定 → 人工确认 → 审计事件，全程由 dsh 事件表达（`C024`） |
| L5 `Dsh.SystemPrompt` | — | — | **自建**：分区装配，顺序由语料锁定 |
| L5 `Dsh.Agent.Maf` | A 的七部件职责划分；C 的六个重写点 + 1.23 线签名（1.28.0 须复核） | **主接线点** | **自建** `DshAgent : AIAgent`；基线 1.28.0；内置函数调用循环**关闭**（`C027`）；真增量（`C029`） |
| L6 `Dsh.Boot` | — | — | **自建**四层 YAML 叠加 + `--dump-config`；输出即终态，无宿主配置映射 |
| L6 `Dsh.Cli` | — | — | **自建**参数解析 + 纯文本 stream-json writer（`T004`/`T005`） |
| L6 `Dsh.Sdk` / `Dsh.Acp` | C 的 `AcpStdioHost` NDJSON 帧循环（**不借方法表**，`N008`） | — | **自建**：JSON-RPC 方法表按 dsh 重建 |
| 测试基建 | A 的 `ScenarioHarness`/`ScenarioOracles` 结构 + C 的"场景=数据/判定=插件/报告=产物"切分 | `ReplayLlmAdapter : IChatClient` 喂给 `DshAgent` | **自建** `Dsh.TestSupport`：场景引擎 + 回放适配器 + 归一化 + fixture 导入器（这是 T 批的主要工作，12–18 人日） |

> **"复用方式"这个列名已经删掉了**。上一版它写的是"复用 / 扩展 / 新增"，现在是"参考什么 / 本仓怎么做"。这个措辞变化就是落位变更的全部含义：**没有一个格子可以填"复用"**。

---

## 二、接缝清单（12 条）

接缝 = 一个窄接口，背后是可替换实现。**合格判据只有一条：能不能在不需要任何真实凭据的情况下跑完整条主流程？**

S1–S9 关住的是"外部世界的变化"（供应商、存储、传输、沙箱、观测）。**S10 已退役**——它原本是 dsh 插件与宿主 PluginKit 之间的桥；落位改为本仓自建后不存在第二套插件模型，该桥一并取消（编号保留、不重排，避免历史引用错位）。S11–S12 关住的是**"框架的变化"**——MAF 包升级时，能不能只改一个项目而不动行为。两类接缝的判据相同，但后者更容易被忽视，因为它在方案阶段看不出来。

| # | 接缝 | 位置 | 它关住的变化 | 零凭据可测 | 落位 |
|---|---|---|---|---|---|
| S1 | LLM 调用入口 | L3 `ILlmAdapter` | 调哪家、密钥从哪来、用哪个 SDK、HTTP 还是回放 | ✅ 自建 `ReplayLlmAdapter` | **自建**；回放适配器参照 A 的 `TrajectoryReplay : IChatClient` 思路自写 |
| S2 | 会话存储 | L4 `ISessionStore` | 内存 / JSONL / 只读 SQLite 缓存 / 远端日志 | ✅ 内存实现 | **自建**；只有一套会话模型，单写者纪律升级为全局规则（`S003`） |
| S3 | 传输 | L6 `ITransport` | stdio / HTTP / 进程内 | ✅ 进程内 | 新增 |
| S4 | 脚本引擎（PTC） | L5 `IScriptEngine` | 用哪个 JS 引擎、要不要沙箱 | ✅ 假引擎 | **自建**（六份参考里 C 与 D 都有沙箱概念，但都是"在容器里跑代码"，不是 dsh 的 PTC 语义；只借"沙箱是独立层"这个判断。⚠️ 参考 F 用 **Jint** 求值配置表达式，**不借**——本仓走上游 TS 那条路） |
| S5 | 权限与沙箱策略 | L5 `IApprovalPolicy` / `ISandboxPolicy` | 自动批准 / 人工确认 / 只读模式 | ✅ 脚本化策略 | **自建**；借 C 的"策略判定与人工确认分离"结构。审批事件是 dsh 行为契约（`C024`） |
| S6 | 遥测 | 全局 `ITelemetrySink` | OTel / 云厂商 / 自研 / 丢弃 | ✅ 内存 sink | **自建** `ITelemetrySink`；OTel 作为可选后端，不绑死 |
| S7 | 环境 | L1 `IEnvironment` | 时钟、随机数、文件系统、环境变量、进程启动 | ✅ 假时钟/假文件系统 | **自建**薄抽象（`Dsh.Infra`）；原先指望宿主提供，现在自己拥有 |
| S8 | 工具并行调度 | L5 `IToolScheduler` | 串行 / 并行上限 / 按完成顺序发事件 | ✅ 确定性调度器 | **自建**；末端执行由 `DshToolExecutor` 承担（审批/策略/审计），不再委托外部 |
| S9 | 配置 schema | L2 `IConfigSchema<T>` | 校验器实现、默认值来源、错误文案语言 | ✅ 纯函数 | **自建**；错误形状 `{path,message}` 必须与上游逐字一致 |
| ~~S10~~ | ~~插件桥~~ | ~~L6 `Dsh.PluginBridge`~~ | ~~dsh 插件 ↔ 宿主能力注册~~ | — | **已退役**：落位变更后无宿主 PluginKit 可桥。若将来要嵌入外部宿主，以 `Dsh.Hosting` 重新引入 |
| S11 | Agent 外壳 | L5 `Dsh.Agent.Maf` 的 `DshAgent : AIAgent` | MAF 包版本（基线 1.28.0）、装饰链顺序、遥测后端、`AgentSession` 载体 | ✅ 自建回放适配器当 `IChatClient` | **自建**；借 A 的七部件职责划分与 C 的六个重写点；**回合不走 MAF** |
| S12 | 会话缓存 | L5 `IAgentSessionCache` | 缓存载体（`StateBag` / 内存 / 磁盘）、失效策略 | ✅ 内存字典 + 假时钟 | **自建**；借 A 的 `MafSessionStateStore` 模式，key 换成日志前缀哈希（`C026`） |

### S1 — LLM 调用入口（最关键的一条）

```csharp
/// 一个模型流。语义：增量按产生顺序发出；错误是终态事件，不是异常。
public interface ILlmAdapter
{
    string ProviderId { get; }

    IAsyncEnumerable<StreamEvent> StreamAsync(
        LlmModelContext model,
        IReadOnlyList<RequestMessage> messages,
        GenerateOptions options,
        IReadOnlyList<ToolSchema> tools,
        CancellationToken ct);
}
```

三条设计要点：

1. **签名只表达语义**：没有 `HttpClient`、没有 SDK 类型、没有 JSON。换供应商 = 加一个实现，不动循环。
2. **错误编码为 `StreamEvent.Error`**，不抛异常。调用栈是 UI→循环→重试→遥测四层深，异常形式会逼出 try/catch 金字塔并丢上下文。
3. **必须能替换成回放实现**：`ReplayLlmAdapter` 从上游会话 JSONL 读剧本（对应上游 `packages/test-support/llm-replay`）。做到这条，B1 之后全部测试都是零成本、可穷举的。

> 每个事件都携带 `Partial`（当前已累积的完整消息）快照。看似冗余复制，换来的是状态管理从 N 个消费者收敛到 1 个生产者——这是本设计里性价比最高的一笔交易。

### S2 — 会话存储

```csharp
public interface ISessionStore
{
    Task<SessionLog> OpenAsync(SessionId id, CancellationToken ct);
    Task<AppendResult> AppendAsync(SessionId id, ReadOnlyMemory<SessionEvent> events, CancellationToken ct);
    IAsyncEnumerable<SessionHeader> ListAsync(CancellationToken ct);
}
```

**唯一写入口纪律**：`AppendAsync` 是会话状态的**唯一**写入口，其余全部是投影。派生视图（消息列表、工具历史、token 统计）一律从日志重算，禁止单独持久化——两份真相必然漂移。

存储后端换成内存/JSONL/SQLite 时，对外语义必须完全一致：**单调序列号、原子追加、未知事件准入策略**。这三条是 conformance 测试的对象，不是某个后端的细节。

### S3 — 传输

```csharp
public interface ITransport
{
    IAsyncEnumerable<RpcMessage> ReadAllAsync(CancellationToken ct);
    ValueTask SendAsync(RpcMessage message, CancellationToken ct);
}
```

stdio、HTTP、进程内三种实现共用同一份 JSON-RPC 分派，**线路形状由测试锁定**（见 `01-baseline.md` 第 3 节）。

### S7 — 环境（决定"能不能写得起测试"）

```csharp
public interface IEnvironment
{
    IClock Clock { get; }              // 单调时钟 + 墙钟分离
    IFileSystem Files { get; }
    IProcessLauncher Processes { get; }
    IEnvironmentVariables Variables { get; }
    Random Random { get; }             // 可种子化
}
```

凡是"计算耗时"的地方统一用单调时钟；凡是"记录时间戳"的地方用 `DateTimeOffset`（UTC）。两者混用是这类系统的经典 bug 源。

### S8 — 工具并行调度（三幕剧，不可合并）

```csharp
public interface IToolScheduler
{
    // 第一幕：顺序预检（权限、schema、前置钩子），任一失败即阻断
    ValueTask<ScheduleDecision> PrepareAsync(ToolCall call, CancellationToken ct);
    // 第二幕：并行执行，完成事件按完成顺序发出
    IAsyncEnumerable<ToolOutcome> DispatchAsync(IReadOnlyList<ToolCall> approved, CancellationToken ct);
}
```

第三幕（按源顺序合成结果消息）由循环负责，不在调度器里。

> **事件按完成顺序，数据按源顺序。** UI 要快，模型要稳。顺序乱了模型下一轮读上下文会精神分裂。

### S11 — Agent 外壳（MAF 的唯一入口）

dsh 车道对外必须**长得像一个正常的 MAF Agent**（这样装饰链能统一加上日志、OTel、审批中间件），但对内**绝不让 MAF 掌勺**。

```csharp
/// 唯一允许引用 Microsoft.Agents.AI 的类型。它把「MAF 的调用形状」翻译成「dsh 的回合」。
public sealed class DshAgent : AIAgent
{
    // 构造参数里没有 ChatClient——因为 dsh 的模型调用走 ILlmAdapter，不走 IChatClient 的自动循环
    public DshAgent(IAgentTurnRunner runner, IAgentSessionCache cache, DshAgentOptions options);

    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session,
        AgentRunOptions? options,
        [EnumeratorCancellation] CancellationToken ct);
}
```

四条不可让步的接线约束：

1. **不装 `FunctionInvokingChatClient`**。它会在模型一要求工具时就执行，绕过 dsh 的"先判截断再执行"与"按源顺序合成"（`C027`）。工具编排由 `IAgentTurnRunner` 内部的三幕剧完成，`AIFunction` 只是给 MAF 看的形状（`D3`）。
2. **`AgentSession` 是缓存不是状态**（`C026`）。key = `Sha256(日志前缀哈希 + MAF 包版本 + schema 版本)`；日志前缀被改写（fork / 修复 / 迁移）即丢弃重建，**不做尽力合并**。合并会产生"日志说 A、缓存说 B"的双真相。
3. **流式契约在边界翻译**。内部是带 `index` 与 `Partial` 的 `StreamEvent`；出边界才转成 `AgentResponseUpdate`。不可逆的内容块（tool-addition / tool-removal）用自定义 `AIContent` 子类承载并显式注册（`N006`）——**降级为纯文本必须登记，不许静默丢块**。
4. **观测是旁带，不是契约**。MAF 的 hooks / logging / OTel 只做观测；行为事件仍走 Cordis 五模式（`D4`）。两者绝不互相驱动——否则遥测开关一改，行为就变。

> **判断是否越位的一句话**：如果 MAF 的一个配置项能改变"什么时候执行工具"或"事件先后顺序"，那它就侵入了行为层，必须挡在 `Dsh.Agent.Maf` 之内。

### S12 — 会话缓存（派生，可丢弃）

```csharp
public interface IAgentSessionCache
{
    ValueTask<AgentSession?> TryGetAsync(SessionCacheKey key, CancellationToken ct);
    ValueTask StoreAsync(SessionCacheKey key, AgentSession session, CancellationToken ct);
    ValueTask InvalidateAsync(SessionId id, CancellationToken ct);   // 前缀重写时调用
}
```

**可丢弃性测试**：清空全部缓存后重跑同一会话，输出必须逐字节一致。做不到就说明有东西被错误地"存进缓存当状态"了。这条测试比任何架构评审都管用。

---

## 三、Cordis → C# 的映射策略（本项目最大的架构决策）

### 上游是什么

Cordis 用 JS `Proxy` 包住 `Context`，插件里写 `ctx.sessions`、`ctx.tools` 直接读到服务；`ctx.plugin(P, cfg)` 返回 `Fiber`，插件内的每次注册（监听器、服务提供、工具）都是一个**可逆副作用**，卸载时逆序回滚。

### C# 没有 Proxy，三条可选路

| 方案 | 做法 | 评价 |
|---|---|---|
| A. 动态代理 | `DispatchProxy` / `DynamicObject` 拦截 `ctx.xxx` | 运行时类型增强不可行、编译期零安全、每次访问走反射 → **否决** |
| B. 显式服务表 | `ctx.Resolve<ISessionService>()` + 类型化扩展方法 | 语义可完整保留，语法不同 → **采纳为内核** |
| C. 源生成器 | 由服务声明生成 `ctx.Sessions` 类型化访问器 | 人机双友好，但引入构建步骤 → **B 稳定后再叠加** |

**决策：B 为语义核心，C 作为后续增强。**

### 语义必须保留的四件事（这才是"等价"的落点）

1. **effect 逆序回滚**：插件装载时注册 N 个副作用，卸载时按 **LIFO** 逐个释放；释放失败要记录但不中断其余回滚。
2. **服务可见性与"就绪"时序**：服务提供后，依赖它的插件才被激活；注销后，依赖它的插件必须先停。这是 `inject` 的全部意义。
3. **五种事件分发语义**逐字对齐：`emit`（同步广播、忽略返回值）、`parallel`（并发、等全部 settle）、`serial`（顺序、遇 bail 停）、`bail`（同步短路）、`waterfall`（`next` 环绕组合）。
4. **配置校验错误形状**：`{ path, message }` 列表，且**默认值填充规则**与上游一致（缺字段填什么、`undefined` 与缺失是否同义）。

### C# 侧内核形态

```csharp
public sealed class Context : IAsyncDisposable
{
    public T Resolve<T>() where T : class;                  // 服务解析（等价 ctx.xxx）
    public IDisposable On(string @event, Delegate handler); // 返回 IDisposable = effect
    public IPluginHandle Plugin(IPlugin plugin, object? config);
    public Context Isolate(string serviceName, string label);   // 隔离作用域
    public Context Intercept(string serviceName, object config);// 拦截配置
}

public interface IPluginHandle : IAsyncDisposable
{
    PluginState State { get; }   // Pending / Active / Failed / Disposed
    Task ReadyAsync(CancellationToken ct);
}
```

### 已知必须登记的差异

`ctx.sessions`（属性访问，编译期不存在）→ `ctx.Resolve<ISessionService>()`（方法调用）。**语法变了，语义没变**，但这是本移植里最大的一处"看起来一样、其实不一样"的地方，必须编号登记（`C001`）并用测试锁定四个等价点。

---

## 四、状态模型与唯一写入口

| 状态 | 权威副本 | 唯一写入口 | 派生视图（禁止持久化） |
|---|---|---|---|
| 会话事件日志（dsh 车道） | JSONL 追加日志 | `ISessionStore.AppendAsync` | 消息列表、工具历史、token 统计、**`AgentSession` 缓存** |
| Agent 待办 | `Inbox`（steering / follow-up 两队列） | `Inbox.Enqueue*` | 队列长度投影 |
| 配置树 | profile + patch 叠加结果 | `ProfileLoader.Compose` | `--dump-config` 文本 |
| 工具注册表 | `ToolRegistry` | `Register` / `Unregister`（effect） | 模型可见的 tool schema 列表 |
| MAF `AgentSession` | **无**（它是上表第一行的派生视图） | 不直接写；由日志重算后填入 `IAgentSessionCache` | 全部内容 |

### 与会话模型的关键纪律（`S003`）

会话**只有一个写入口**：追加日志。消息列表、工具历史、token 统计、`AgentSession` 缓存全部是**只读投影**，由日志重算得出，**禁止回写**。

```
用户消息 / 模型响应 / 工具结果
        │
        ▼
 DshSessionLog.Append(events)      ← 唯一写入口
        │
        ├──► 消息列表（投影，只读，供 CLI / SDK 客户端使用）
        ├──► token 统计（投影）
        ├──► 工具历史（投影）
        └──► AgentSession 缓存（投影，可丢弃，key = 前缀哈希 + 版本）
```

**为什么不做双写**：dsh 自己在 `session-projection` 里就守"派生视图不做第二份真相"这条纪律。双写会让"日志说 A、History 说 B"成为常态，而且**两侧都不会报错**——这类错位在恢复时才会以"会话内容莫名其妙少了半轮"的形式暴露。

**纪律写进代码注释**：任何绕过唯一写入口直接改集合的地方，视为缺陷。上游用这条纪律换 O(1) 追加与极低内存；移植必须继承同一条纪律，否则两侧必然漂移。

---

## 五、信任边界（不粉饰）

| 概念 | 运行位置 | 权限 | 是不是安全边界 |
|---|---|---|---|
| **插件**（`IPlugin`，编译后的程序集） | CLI 进程内 | 进程的全部 OS 权限，能读提示词、参数、文件、凭据、会话历史 | ❌ **不是沙箱** |
| **PTC 脚本**（模型写的代码） | `IScriptEngine` 沙箱 | 只能通过注入的工具与外界交互，无网络、无文件、无定时器、有内存/超时/递归上限 | ✅ 是沙箱 |
| **工具子进程**（bash / pwsh / ssh） | 独立进程 | 受 `ISandboxPolicy` 约束 | ✅ 视策略而定 |

> 插件是"请进家门的客人"，PTC 脚本是"只能打电话的房间"。**与其给虚假的安全感，不如把边界写清楚并写进用户文档。**

---

## 六、设计自查（收尾前逐条打勾）

> **从"打勾"到"红灯"**：下面这些条目原本只能靠人逐条确认。参考 D（`Thalos.NET`）给了一个更好的落法——把可机检的条目写成 `tests/Dsh.Architecture.Tests` 里的规则，让它们**在违反时构建红灯**。右列标 🟥 的表示"已由测试接管"，标 🟨 的表示"仍需人读"，标 ⬜ 的表示"测试在 T 批落地"。详见 `09-reference-thalos.md` §3.1。

| # | 自查项 | 状态 | 接管方式 |
|---|---|---|---|
| 1 | 每一层的"不该知道什么"写得出来（第一节表格） | 🟨 | 人读；但每一行都要能翻译成第 3、4 条的机器规则 |
| 2 | 每个接缝都能替换成无凭据的脚本化实现（S1–S9、S11–S12 全部标注 ✅；S10 已退役） | 🟨 | 人读 + 回放测试证伪 |
| 3 | `Microsoft.Agents.AI` 只被 `Dsh.Agent.Maf` 引用（L2–L4 程序集不出现 `AIAgent`） | ⬜ `T006` | ArchUnitNET：`Types().That().Are(L2toL4).Should().NotDependOnAnyTypesThat().ResideInNamespaceMatching("^Microsoft\\.Agents\\.AI(\\.|$)")` |
| 4 | `OpenClaw.*` / `SharpClaw.*` / `Thalos.*` / `AgentHappey.*` / `Cordis.NET.*` / `Cordis.` / `NodeApi.*` 不出现在 `Dsh.slnx` 的任何引用里（七个参考都是读本，不是依赖） | ✅ `T007` | `XDocument` 全仓扫描（§169）：扫 `Dsh.slnx` ＋ 全部 `*.csproj` / `*.props` / `*.targets`，只认六个能建立依赖的元素（`ProjectReference` / `PackageReference` / `GlobalPackageReference` / `Reference` / `Using` / slnx 的 `Project`）——**区分"引用"与"提及"**，`Description`/注释/`NoWarn` 里的名字不算违规。**比前缀不比子串**（禁令含 `Cordis.`，本仓有 `Dsh.Cordis`）；**路径型引用先取文件名**（整串比前缀"永远不中"，而"永远不中"看起来和"没有违规"一样）。⚠️ `Cordis.Core` 与本仓 `Dsh.Cordis` 的 `Fiber`/`Plugin`/`Context` **同名** ⇒ 混编未必编译失败，这条比前四条更严 |
| 5 | 七处"看起来像 dsh 但不是"的实现（`C028`–`C032`、`N005`/`N008`/`T005`）各自有测试，且测试会在误抄时变红 | 🟨 | 人读 + 逐条测试；这七条**不可机检**（它们判的是语义，不是结构） |
| 6 | MAF 的任何配置项都不能改变"何时执行工具"或"事件先后顺序"（S11 第 1、4 条约束） | 🟨 | 人读 + B3.5 的真增量测试（`C029`） |
| 7 | `AgentSession` 可清空重算（S12 可丢弃性测试） | ⬜ B3.5 | 结构性断言（`C026`） |
| 8 | 错误是数据还是异常：跨层用**数据**（`StreamEvent.Error`、`ToolExecutionResult`）；异常只用于编程错误 | 🟨 | 人读。参考 D 的 `AgentErrorCode` 是"错误码表怎么写"的样板（`09-…` §3.4） |
| 9 | 状态有几份、唯一写入口在哪：第四节表格 | ⬜ `C033` | `SessionLogContractTests` 抽象基类：三个后端各派生一次，"并发追加不丢写 + 投影一致 + 转换恰好一次" |
| 10 | 截断/超时/取消三条路径各自行为可一句话说清 | 🟨 | 人读 + 语料（`llm-truncated-tool-call`） |
| 11 | 派生数据没有被存成第二份真相（第四节"派生视图"列） | ⬜ `C033` | 同第 9 条 |
| 12 | 能力曝光分层（direct / model-only / codemode / deferred / hidden），不为不常用能力付长期 prompt 房租 | 🟨 | 人读 + 提示词语料 |
| 13 | 信任边界写进文档（第五节） | 🟨 | 人读 |
| 14 | **反射只出现在工具发现与策略查找**（`C022` 的 AOT 前提） | ✅ `T008` | **不引 ArchUnitNET**（本仓不引参考 D 的依赖生态）⇒ 读 PE 元数据（BCL 自带的 `System.Reflection.Metadata`，§169）：① TypeRef 表里出现 `System.Reflection*` 的类型（排除 `*Attribute` 与 `MemberInfo`，`C232`）；② MemberRef 表里父类型是 `System.Type` 且成员名在"发现家族"里。**判在元数据上而不是源码文本上**：`grep GetProperty(` 会命中 `JsonElement`、`grep "using System.Reflection"` 会命中 `obj/` 里的生成文件。粒度是程序集不是类型（`C232`） |
| 15 | **62 种会话事件的 `Kind` 与类型一一对应** | ⬜ `C034` | 反射扫描：每个 `Kind` 常量恰好被一个事件类型认领，且 `KindOf` 与实例类型一致 |
| 16 | **线路形状测试不依赖运行中的 mock server** | ⬜ `T009` | 录制 `.jsonl` + 假 `HttpMessageHandler`（`10-…` §3.1） |

**三条自查纪律（比条目本身重要）**

1. **每条机器规则都必须断言"匹配到的类型/文件数 > 0"。** 参考 D 的原话：*"A scan that silently enumerated zero files would pass having checked nothing."* 没有这一句，规则会在第一次重命名后变成绿灯装饰。
2. **装载集合是唯一真源。** ArchUnitNET 只认识交给 `LoadAssemblies` 的程序集——规则指向一个未装载的程序集时匹配零个类型然后**通过**。所以"程序集清单"和"规则列表"必须从同一个数组派生，不允许各写一份。
3. **"引用"与"提及"要分开。** 本节和 `06-…`/`08-…`/`09-…`/`10-…` 里到处出现 `OpenClawToolExecutor` 这类名字；只做子串匹配的规则会被文档一进来就全红。参考 D 用 Roslyn 的 `SimpleNameSyntax` 界定"使用"，我们要照做。
