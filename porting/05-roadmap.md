# 分批路线图

## 0. 路径选择与理由（先认账，再动手）

| 路径 | 为什么不选 / 为什么选 |
|---|---|
| 逐文件翻译 | 3,715 个文件、356 个包，一对一映射不可持续；且 Cordis 的响应式插件模型在 C# 里没有同构对应物，只会翻出僵硬的仿制品 |
| 让 AI 逐段翻译 | 前 80% 会很好看，后 20%（流式顺序、截断语义、恢复分叉点、BOM、Map 顺序）会把成本全部推到最后。本项目**恰恰**有大量这类边界 |
| 推翻重写 | 丢弃上游 22,395 个提交沉淀的行为资产、62 种事件类型、4 个格式版本的兼容链，且失去与上游同步的能力 |
| **行为等价重写（已选）** | 需要长期跟随上游（用户已确认），且上游自带机器可读契约（`persistence-schema.json` 的 digest、712 个 golden `.jsonl`、`llm-replay` 无凭据回放），让"等价"可被自动验证 |

**选路后的第一句话**：移植的验收标准是**可观察行为等价**，不是"编译通过"，也不是"源码长得像"。

### 0.1 落位决策（2026-10-23 变更）

**本仓 `E:\GitHub\deepseek-harness-dotnet` 自建解决方案**，不再嵌入 `openclaw.net`。

| 维度 | 上一版（嵌宿主） | 现在（自建） |
|---|---|---|
| 解决方案 | 在 `OpenClaw.Net.slnx` 内加 17 个 `Dsh.*` 项目 | 本仓自建 `Dsh.slnx`，17 个项目全在自己手里 |
| 工程基线 | 被动继承宿主 `Directory.Build.props` | **主动制定**自己的 `Directory.Build.props`（组合仍取 AOT + 警告即错误，但理由是我们自己的） |
| 会话模型 | 要与宿主 `Session`/`SQLite` 并存，按 profile 分流 | **只有一套**：追加日志是唯一真相 |
| 插件模型 | Cordis 与 PluginKit 并存，需要桥接层 | **只有一套**：Cordis |
| 配置 | 要映射到宿主 `GatewayConfig` | `--dump-config` 输出即终态，无需映射 |
| MAF 版本 | 跟宿主（1.10.0） | **自己定（1.23.0）** |
| 三个 C# 项目 | 一个是宿主、两个是分工参照 | **全部降为"实现参考"**，只借范式 |

**这个变更让方案变干净，也让工作量变多。** 干净的收益在架构（少两套并存模型、少一层桥、少一层映射）；代价在工程（场景测试框架、工具执行链、CLI 骨架都要自己写）。

## 1. 范围三档

### 必须有（本路线图交付）

- B0–B5 脊柱：插件内核、LLM 适配与流、会话日志与持久化、循环与工具、装配与 headless CLI、SDK/ACP 协议
- T 测试基建：**自建**场景编排 / 回放 / 归一化（不再有现成框架可借，只能借结构与思路）
- **Agent 外壳**：`Dsh.Agent.Maf`，按 MAF `AIAgent` 契约（基线 **1.23.0**）实现
- 落位：本仓自建 `Dsh.slnx` + 自有 `Directory.Build.props` / `Directory.Packages.props` / `global.json`
- 四类证据 + 三本账 + 差异登记

### 可以后补（不阻塞主干）

- 编译式配置访问器（源生成器）
- 本地模型适配器之外的更多供应商（`llm-pi-ai` 等价物）
- 用 SQLite 作 dsh 日志的只读二级缓存（**投影**，不是第二写入口）
- 更多工具（fs / shell / ssh / MCP / 子代理）
- 可选的外部宿主适配层（`Dsh.Hosting`）——若将来要嵌进某个产品

### 明确不做（写进验收账，避免验收时扯皮）

- `packages/client`（90,566 行）+ `apps/web` + `apps/desktop`：React/Electron 前端**不移植**（本仓不做 UI，这是范围声明，不是"别人已经有了"）
- `packages/experimental`（56,642 行）：实验性、主动变动，不跟随
- 模块级 HMR（`C020` 已登记为真实缺口；对应 `jit` 车道）
- TUI：上游 headless 不做 TUI；本仓**不引入任何控制台装饰库**（`T004`）
- `python/sdk`：走子进程协议，B5 兼容即可对接，不重写
- **复用七个参考项目的代码**：不引项目、不引包、不共用 DTO。它们只提供范式（`00-reference.md` §5.2）

## 2. 批次表

批次的**进入条件**与**退出判据**都是可验的，不接受"基本完成"。

| 批次 | 覆盖 | LOC | 进入条件 | 退出判据（全部满足才算完） | 主要风险 |
|---|---|---|---|---|---|
| **T** 测试基建 | **自建**场景编排 / 断言 / 报告；**自建**回放适配器（`IChatClient` 顶替供应商）；移植上游归一化；写 dsh fixture 导入器；**新增 `tests/Dsh.Architecture.Tests`（架构护栏）与线路级回放夹具** | 7,201 中约 4,200 需移植或重写 | dsh 已锁定 | ① `DshSessionFixtureImporter` 能读上游 `.jsonl` golden 并跑通一次流；② 归一化规则与上游逐项一致（上游样本自校验）；③ 回放实现能直接喂给 `IChatClient` 并被 `DshAgent` 消费，全程无 API Key；④ 场景报告可机读、可回归；⑤ 新增项目 `IsAotCompatible` 且 0 警告；⑥ 测试命名 `MethodName_WhenCondition_ShouldExpectedBehavior`；⑦ **架构护栏 6 条全绿**（`T006` 分层依赖 / `T007` 独立性扫描 / `T008` 反射收敛 / `C034` 事件映射完备 / 契约测试基类 / 空扫描自检）；⑧ **线路级回放**能只喂录制字节完成一次 `WireShape` 断言（`T009`） | 归一化差一点，后面 712 个 golden 全红却分不清是谁的错；fixture 格式桥接写错会静默丢工具结果；**自建框架容易做成"能跑但不可信"**；**架构规则写错会"匹配零个类型然后通过"** |
| **B0** 插件内核 | `vendor/cordis`(2,696)、`schemastery`(962)、`cosmokit/loader/group/include/timer`、`util/values`、`util/brand`；另建 `Dsh.Infra`（时钟/文件/进程/环境） | 6,967 + 约 1,200 | T 完成 | ① **自建**行为测试通过（上游零测试）；② 五种事件分发语义逐条测试；③ effect 逆序回滚 + 失败不中断测试；④ 服务就绪时序与隔离作用域测试；⑤ 配置校验错误形状 `{path,message}` 与上游一致；⑥ `IEnvironment` 假实现能覆盖时钟/文件/进程，测试不碰真实环境 | 上游**零测试**，没有现成断言可搬；语义只能反推，错在底层会全局扩散 |
| **B1** LLM 适配与流 | `llm`(4,088)、`llm-deepseek`(4,008)、`llm-retry`、`token-meter` | 8,943 | B0 + T | ① **零凭据**跑通一次完整模型流（回放顶替 provider）；② 文本/reasoning/工具调用三类流与语料逐字节一致；③ 截断的半个工具调用**不执行**、全部返回错误；④ DeepSeek wire 形状由测试锁定（含 `max_tokens` 字段选择）；⑤ 边界适配 `IChatClient` 不丢 `Partial` 快照（`N005`） | 流式增量与"快照累积"语义；SSE 跨 chunk；截断语义；M.E.AI 粒度不匹配；自建 DI 组合根 |
| **B2** 会话日志与持久化 | `core/session`(3,387)、`session-persistence-jsonl`(5,489)、`session-format` v0→v4、`session-projection`、`session-stats` | 16,860 | B1 | ① 会话写入→读出往返字节一致（含 zstd 解压后一致）；② 未知必需事件类型→**拒绝解释整份日志**，`ignorable` 例外；③ 尾部损坏→丢弃尾部+报告，不猜（`C028`）；④ v0–v3 历史日志能读并迁移到 v4；⑤ `persistence-schema.json` digest 结构校验通过；⑥ **日志是唯一写入口**，消息列表/统计/`AgentSession` 缓存都是投影（`S003` 已升级为全局规则） | 62 种事件类型 + 4 段迁移链；zstd 互读；修复路径的"不许猜"纪律 |
| **B3** 循环·工具·提示词 | `core/agent`、`agent-loop`(2,738)、`tools`(5,802)、`system-prompt`、`scope`；**自建** `DshToolExecutor`（审批/策略/审计） | 11,175 + 约 2,000 | B2 | ① 双队列（steering / follow-up）轮询时机与上游一致；② 三幕剧并行工具执行：预检串行、执行并行 ≤10、结果按源序合成；③ 取消/超时/截断三条路径行为可区分；④ 事件按完成顺序、数据按源顺序；⑤ 提示词分区与工具声明顺序与上游一致；⑥ **自建**审批链：策略判定 → 人工确认 → 审计事件，全部由 dsh 事件表达（`C024`）；⑦ `ABORTED` 哨兵语义与上游一致 | 并发语义（Node 单线程 → 线程池）；事件顺序断言；哨兵语义；**审批/审计链从零写** |
| **B3.5** MAF 外壳接线 | `Dsh.Agent.Maf`（`DshAgent : AIAgent`、`DshToolAdapter : AIFunction`、`IAgentSessionCache`、`DshCapabilities`、`MafTelemetrySink`） | 新增约 2,500–3,500（无上游对应） | B3 | ① `DshAgent` 能被 `AIAgentBuilder` 装饰链识别，`RunStreamingAsync` 输出 `AgentResponseUpdate` 流；② **真增量**：首个 update 早于流结束（`C029`）；③ **内置函数调用循环关闭**且截断时零执行（`C027`）；④ `AgentSession` 清空后重跑逐字节一致（`C026`）；⑤ 自定义 `AIContent` 块在 AOT 车道序列化往返无损（`N006`）；⑥ 遥测开关不改变任何行为事件顺序（`D4`）；⑦ 基线锁定 `Microsoft.Agents.AI` 1.23.0，无版本垫片（`N007`） | 基线 1.23.0 的 API 形状只能从同版本编译产物反证；MAF 升级改契约导致外壳重写；装饰链顺序错位 |
| **B4** 装配与 headless CLI | `boot/app-boot`(5,428)、`bundle/base`、`apps/cli`、`settings`、`credentials`；**自建**参数解析与输出通道 | 10,360 + 约 1,500 | B3（B3.5 可与 B4 并行） | ① profile/bundle/patch 四层叠加优先级与上游一致；② `--dump-config` 输出文本与语料一致（行序、缩进、id 排序）；③ **上游 headless golden 场景重放，session 日志与 stdout 逐行一致**（整条链总验收）；④ 无凭据 smoke 通过；⑤ 输出通道为纯文本 LF、无 ANSI/装饰（`T001`/`T004`）；⑥ headless 是 **stream-json 过程流**而非单次结果（`T005`） | 配置合并语义、YAML 宽松度、退出码与优雅关闭；CLI 骨架从零写 |
| **B5** 协议服务 | `sdk/protocol+server+client`、`acp/acp` | 4,100 | B4 | ① JSON-RPC 方法表与通知集合与上游一致（通知必须省略 id）；② ACP `initialize/authenticate/session/new/list/resume/prompt/cancel` 全通（`N008`）；③ 取消与错误可区分；④ 用上游 SDK 客户端对接 C# 服务端跑通一次会话 | 传输层差异；id/null 语义；错误码映射 |
| **B6+** 产品能力（可选） | `fs`/`shell`/`ssh`/`subprocess`/`sandbox`/`mcp`/`subagent`/`compaction`/`skill`/`workflow`… | ≈180,000 | B4 稳定 | 每个能力自带语料与线路形状测试 | 规模大但彼此独立 |

> **B3.5 为什么单列**：它没有上游对应物（是"如何挂到 MAF 上"而非"dsh 有什么"），验收判据也完全不同（真增量、车道能力、序列化、可丢弃性），混进 B3 会让"行为等价"和"接线正确"两个目标互相遮挡。它与 B4 可并行，但**必须在 B4 的总验收之前完成**——否则 headless golden 场景跑的是"没接外壳"的路径，等于总验收漏掉了最外层。

### 对照锚点（差异落在哪批）

参考 C/D/E 不改变批次划分，也不减少工作量——C 让我们**提前知道坑在哪**，D 让我们**把纪律变成红灯**，E 让我们**把回放落点下沉一层**。每条差异各自绑定到具体批次与验收项，避免"记在账本上但没人管"：

| 批次 | 差异 | 该批必须证明什么 |
|---|---|---|
| T | `T006` 分层依赖、`T007` 独立性扫描、`T008` 反射收敛、`C033` 存储契约、`C034` 事件映射完备、`T009` 线路级回放 | 六条架构规则全绿，且每条都断言"匹配到的类型数 > 0"（防空扫描假绿） |
| B2 | `C028` 日志损坏报告、`C032` 单一写入口、`C034` 62 事件映射 | 未知必需事件 → 拒绝解释；尾部损坏 → 丢弃并报告；删快照重放逐字节一致；每个 `Kind` 恰好被一个类型认领 |
| B3 | `C030` 三幕剧并行 | 并行上限 10 生效；结果按源序合成；串行实现无法通过 |
| B3.5 | `C029` 真增量、`N007` 基线唯一、`C026` AgentSession 派生缓存 | 首个 update 早于流结束；`Directory.Packages.props` 只有一个 MAF 版本；`DshChatClient` **永不返回 `ConversationId`**（否则 MAF `ThrowOnChatHistoryProviderConflict` 直接抛） |
| B4 | `T005` stream-json | headless 输出是**过程流**不是单结果；行序与字段顺序由语料锁定 |
| B5 | `N008` ACP 全量方法表 | `authenticate` / `session/list` / `session/resume` / `session/cancel` 全通，`cancelled` 与错误可区分 |
| B1 | `N001` 显式头、`N010` provider 词汇不外溢 | 凭据按请求绑定（共享 `HttpClient` 不可变）；`Dsh.Ai` 的公开类型里不出现任何 provider 词汇 |

> 这张表是 `08-…` §4、`09-…` §3、`10-…` §3 的施工落点。读本里写的条目，如果在这六批里没有对应测试，就等于没写。

### 依赖顺序（不许跳批）

```
T ──► B0 ──► B1 ──► B2 ──► B3 ──► B4 ──► B5 ──► B6+
                  │        │      │
                  │        │      └──► B3.5（可与 B4 并行，但须早于 B4 总验收）
                  └────────┴──► 语料逐批累积，后批复用前批全部语料
```

**跳批的代价**：没有 T 就做 B2，等于用一把没校准的尺子量 712 个文件；没有 B2 就做 B3，恢复语义无从验证。

## 3. 解决方案布局（本仓自建）

```
E:\GitHub\deepseek-harness-dotnet\      ← 落位：本仓即解决方案根
├── Dsh.slnx                            # 自有解决方案
├── Directory.Build.props               # 自有工程基线（AOT/警告即错误/全局化）
├── Directory.Packages.props            # 自有 CPM；Microsoft.Agents.AI = 1.23.0 单点锁定
├── global.json                         # SDK 版本固定
├── src/
│   ├── Dsh.Infra/                      # L1 环境抽象（时钟/文件/进程/环境变量）+ 原子写
│   ├── Dsh.Cordis/                     # L2 Context / Service / Events / Fiber / Effect
│   ├── Dsh.Schema/                     # L2 配置 schema（schemastery 等价物）
│   ├── Dsh.Ai/                         # L3 dsh 消息词汇、流事件、ILlmAdapter
│   ├── Dsh.Ai.DeepSeek/                # L3 DeepSeek wire 实现
│   ├── Dsh.Ai.Retry/                   # L3 重试与退避
│   ├── Dsh.Session/                    # L4 事件日志、投影、修复、准入策略
│   ├── Dsh.Session.Persistence/        # L4 JSONL + zstd
│   ├── Dsh.Session.Format/             # L4 v0→v4 迁移链
│   ├── Dsh.AgentLoop/                  # L5 循环、双队列、三幕剧
│   ├── Dsh.Tools/                      # L5 工具契约 + 哨兵 + 自建 DshToolExecutor（审批/策略/审计）
│   ├── Dsh.SystemPrompt/               # L5 提示词分区装配
│   ├── Dsh.Agent.Maf/                  # L5 MAF 外壳（唯一引用 Microsoft.Agents.AI 的项目）
│   ├── Dsh.Boot/                       # L6 profile / bundle / patch 叠加
│   ├── Dsh.Cli/                        # L6 headless stream-json（纯文本）
│   ├── Dsh.Sdk/                        # L6 JSON-RPC 服务端（进程内嵌于 Dsh.Cli）
│   └── Dsh.Acp/                        # L6 ACP 服务端
├── test/
│   ├── Dsh.TestSupport/                # T 场景引擎 + 回放适配器 + 归一化 + fixture 导入器
│   │                                   # + *ContractTests 抽象基类（借参考 D）
│   ├── Dsh.Architecture.Tests/         # 架构护栏：分层依赖、反射收敛、独立性扫描、
│   │                                   # 事件映射完备（借参考 D 的形式，T006–T008/C034）
│   ├── Dsh.*.Tests/                    # xunit.v3，命名 MethodName_WhenCondition_ShouldExpectedBehavior
│   └── WireShape.*.Tests/              # 六类协议面；可只喂录制 .jsonl 字节（借参考 E，T009）
├── samples/                            # 可运行示例（全部进解决方案）
├── porting/                            # 三本账 + 指纹（本仓，不随代码搬走）
└── corpus/                             # 差分语料（本仓）
```

**17 个 `src` 项目，但组成变了**：去掉 `Dsh.PluginBridge`（不再有第二套插件模型要桥接），补上 `Dsh.Infra`（原先指望宿主的 `Core` 提供时钟/文件/进程抽象）。数量巧合相同，含义完全不同——这一点必须写清，否则会有人以为"什么都没变"。

**若将来需要嵌入某个外部宿主**：新增 `Dsh.Hosting`（可选项目），负责把 dsh 的工具/服务注册面桥到目标宿主。**现在不做**，因为没有目标宿主。

### 工程基线（自有，2026-10-23 定稿）

| 项 | 值 | 理由 |
|---|---|---|
| TFM | `net11.0` / `LangVersion 15` | 2026-10-31 用户拍板升到 .NET 11 RC3（§186）；SDK 由 `global.json` 单点固定，退回去只改这一行与 `global.json`——代码里没有 `#if NET10_0` |
| `LangVersion` | `14` | primary constructor、collection expression、`field` 关键字都可用 |
| `Nullable` | `enable` | 与 dsh 的 `strict` 对齐；`undefined`/缺失三态用 `Optional<T>` 显式化（`C004`） |
| `ImplicitUsings` | `enable` | 减少噪声 |
| `TreatWarningsAsErrors` | `true` | 全仓 0 警告是硬门槛，不设例外 |
| `InvariantGlobalization` | `true` | 一切格式化与比较走 Invariant/Ordinal（`C015`/`C016`） |
| `TrimMode` | `link` + `IsAotCompatible` | 反射路径在 B0 就挡掉（`C022`） |
| `PublishAot`（CLI） | `true` | `Dsh.Cli` 发布为原生可执行 |
| `Deterministic` | `true` | 构建产物可复现 |

> 这套属性组合**取自实现参考 A（`openclaw.net`）的 `Directory.Build.props`**，但我们是复制属性、不是复制文件——理由、注释、取舍都由自己写。这是"参考制"与"分工制"的具体差别。

### 技术选型

| 关注点 | 选型 | 理由 / 风险 |
|---|---|---|
| JSON | `System.Text.Json` **源生成** + 手写转换器 | `TrimMode=link` 下反射序列化不可用（`C022`）。字段顺序与"缺席即省略"由转换器显式控制（`C013`/`S002`） |
| 依赖注入 | `Microsoft.Extensions.DependencyInjection` + 自研 `Dsh.Cordis` | MEDI 提供组合根；Cordis 提供 effect 回滚、服务就绪时序、isolate/intercept |
| 日志 | `Microsoft.Extensions.Logging.Abstractions` | 只做抽象，不绑后端 |
| Agent 外壳 | `Microsoft.Agents.AI` **1.23.0** | 仅 `Dsh.Agent.Maf` 引用；不启用内置函数调用循环（`C027`） |
| LLM 边界 | `Microsoft.Extensions.AI`（版本随 1.23.0 传递依赖） | 只在适配器边界使用；内部流类型仍是 dsh 的 `StreamEvent`（`N005`） |
| HTTP | `HttpClient` + `Microsoft.Extensions.Http` | 显式设头、显式版本（`N001`）；连接池自己配 |
| 压缩 | `ZstdSharp.Port` | 纯托管、无原生依赖；等价口径为解压后一致（`S001`） |
| YAML | `YamlDotNet` | profile / patch 文件；宽松度差异需语料锁定 |
| CLI 解析 | **自研最小解析器** | 命令面不复杂（`--profile`/`--patch`/`--no-open`）；不引 `System.CommandLine`，避免第二套约定 |
| CLI 输出 | **纯文本 writer**，不引入任何控制台装饰库 | 机器可读通道污染即 golden 全红（`T004`） |
| 测试 | xunit.v3 + NSubstitute + FsCheck（仅属性测试） | 属性测试对应上游 `properties.spec.ts`；不用 FluentAssertions、不用 AwesomeAssertions |
| 架构测试 | **ArchUnitNET**（`TngTech.ArchUnitNET.xUnit`），带 Roslyn 语法扫描兜底 | 借参考 D。**待验证**：它能否在本仓的 AOT 项目集上正常装载程序集；若不成立，退回 Roslyn + `Assembly` 反射（参考 D 的独立性测试本身就没用 ArchUnitNET） |
| 线路回放 | 录制 `.jsonl` + 假 `HttpMessageHandler`，**与 `llm-mock-server` 并存** | 借参考 E：不起进程、不进 CI 网络。两级回放的分工见 `10-reference-aihappey.md` §3.1 |
| 遥测 | 自建 `ITelemetrySink` | 见接缝 S6 |

## 4. 每批的开工 / 收工检查单

**开工（5 分钟，不许跳）**

```bash
# 七个参照物都查；只有第一个是停工门槛
python <skill>/scripts/reference_lock.py check --repo "E:/GitHub/deepseek-harness" --dest porting/reference-lock.json
python <skill>/scripts/reference_lock.py check --repo "E:/GitHub/openclaw.net" --dest porting/reference-lock.openclaw.json
python <skill>/scripts/reference_lock.py check --repo "E:/GitHub/agent-framework" --dest porting/reference-lock.agentframework.json
python <skill>/scripts/reference_lock.py check --repo "E:/GitHub/SharpClawCode" --dest porting/reference-lock.sharpclaw.json
python <skill>/scripts/reference_lock.py check --repo "E:/GitHub/Thalos.NET" --dest porting/reference-lock.thalos.json
python <skill>/scripts/reference_lock.py check --repo "E:/GitHub/aihappey-agents" --dest porting/reference-lock.aihappey.json
python <skill>/scripts/reference_lock.py check --repo "E:/GitHub/Cordis.NET" --dest porting/reference-lock.cordisnet.json

python <skill>/scripts/diff_register.py lint --dir porting
```

漂移了 → **dsh 漂移必须决策并写记录**；其余六个记观察即可。

> **B3.5 的额外开工项**：确认 `Directory.Packages.props` 里 `Microsoft.Agents.AI` 仍是 **1.23.0**，且没有第二处写版本号。这是唯一一条"版本不对就直接停工"的检查。

**收工**

```bash
python <skill>/scripts/diff_corpus.py verify --cmd "<C# 被测程序>" --corpus corpus/
python <skill>/scripts/diff_register.py lint --dir porting
python <skill>/scripts/diff_register.py render --dir porting

# 本仓标准验证流
dotnet build Dsh.slnx --configuration Release --no-restore
dotnet test Dsh.slnx --configuration Release --no-build
dotnet publish src/Dsh.Cli/Dsh.Cli.csproj -c Release -r win-x64   # aot 车道
```

并把本批数字（构建警告数、测试总数/通过/跳过、语料通过率、新增差异数、AOT 兼容项状态）写进 `03-acceptance.md` 的批次表。

## 5. 工作量估算

假设：1 名熟悉 TypeScript 与 C# 的工程师 + AI 辅助；以"等价行为 + 可自动验证"为交付标准（不是"能跑 demo"）。

| 批次 | 人日（自建方案） | 相比"嵌宿主"版的变化 | 主要成本在哪 |
|---|---|---|---|
| T | **12–18**（原 4–6） | ↑ 自建场景引擎 + 回放适配器（原本可借宿主现成框架） | 归一化移植、fixture 导入器、场景判定与报告、回放适配器 |
| B0 | 20–28 | — | **上游零测试**，语义反推 + 自建行为测试；`Dsh.Infra` 的假环境 |
| B1 | 18–24（原 16–22） | ↑ 自建 DI 组合根与 HTTP 配置 | 流式增量/快照、SSE 状态机、wire 形状 |
| B2 | 26–36（原 28–38） | ↓ 不再有第二套会话模型与 profile 分流的纪律成本 | 62 种事件 + 4 段迁移 + 修复路径 + zstd 互读 |
| B3 | **28–36**（原 20–27） | ↑ 审批/策略/审计链从零写（原本借宿主执行器） | 并发改造、三幕剧、事件顺序、审批链 |
| B3.5 | 8–12 | — | `AIAgent` 契约对齐、缓存 key、内容块 AOT、车道矩阵 |
| B4 | **22–30**（原 18–24） | ↑ CLI 骨架与参数解析自建 | 配置叠加、golden 场景重放、输出通道 |
| B5 | 10–14 | — | 协议面窄但细节多 |
| **合计** | **144–198**（原 124–171） | **+20–27 人日** | |

**这笔账要算清**：+20–27 人日买的不是功能，是**独立性**——不再被别人的包版本、工程属性、会话模型、插件模型绑架。反过来，它省掉的是"两套模型并存"的长期纪律成本（那部分不出现在人日表里，但会在每一次改动里收税）。

**这不是"多久能做完"的承诺，而是"要做到等价需要多少工作量"的估算。** 若砍掉等价要求只要 demo，数字可以除 3——但那不是这个项目。

> **脚注：验证强度升级的 +6–10 人日不在上表内。** 参考 D/E 的加入带来三项固定成本——`Dsh.Architecture.Tests` 项目 3–5 人日、契约测试基类 2–3 人日、线路级回放夹具 1–2 人日（详见 `00-reference.md` §7 的"参考 D/E 加入的连带影响"）。它们**不在 144–198 区间内**，理由是二者性质不同：
>
> - 144–198 = "把 dsh 的行为搬到 C# 并证明它等价"；
> - +6–10 = "让这个证明本身不靠自觉"。
>
> 混成一个数字会让人误以为范围变大了，从而去砍范围；分开列则会让人看到"这 6–10 人日买的是**以后每次改动的返工率下降**"。**是否合入总估需一次显式决策**，默认不合入。

## 6. 风险登记（与 `03-acceptance.md` 的未闭合风险对应）

| 风险 | 概率 | 影响 | 缓解 |
|---|---|---|---|
| **自建基础设施"能跑但不可信"** | 中 | 高 | T 批的退出判据是"归一化与上游一致 + 报告可机读"，不是"框架能跑"；复用宿主时代被现成框架挡住的坑，现在要自己挡 |
| B0 语义反推出错，错误在下游才暴露 | 中 | 高 | 自建专项测试 + 每批回归都跑 B0 套件；把 B0 当作"永不修改的地基"之外的唯一例外——允许改，但每次改都要跑全量 |
| 归一化未对齐，golden 全红难归因 | 中 | 高 | T 批用上游样本自校验归一化，不通过不进 B1 |
| **审批/审计链自建后与 dsh 语义漂移** | 中 | 高 | `C024` 的测试是"审批事件序列逐条一致"，不是"能批准"；用上游 `tool-*` 事件产消地图当检查表 |
| **AOT 车道下反射写法当场失效** | 中 | 高 | 新增项目一律 `IsAotCompatible=true`，B0 起就在 `aot` 车道构建；源生成 JSON 强制 |
| **MAF 基线 1.23.0 的 API 形状判断错** | 中 | 中 | 以同版本编译产物（`SharpClawCode`）与包内 XML 文档为证据；`N007` 不允许条件编译垫片 |
| **MAF 升级改契约，外壳被迫重写** | 中 | 中 | 把所有 MAF 接触面收敛到 `Dsh.Agent.Maf` 一个项目，爆炸半径 = 1 个项目 |
| **把实现参考当依赖用** | 中 | 高 | `00-reference.md` §5.2：不引项目、不引包、不共用 DTO。七条对照各配测试，误抄时必须变红 |
| 上游 rc 期破坏性变更 | 高 | 中 | 每周 check（dsh 是硬门槛）；协议面变更立即跟进；台账记录每次漂移 |
| 并发改造引入偶发失败（flaky） | 中 | 中 | 显式串行化 + 测试里禁用依赖时序的断言；CI 连跑 20 次检验稳定性 |
| 配置合并/YAML 宽松度差异 | 中 | 中 | `--dump-config` 语料逐字节比对 |
| 144 人日以上的持续投入 | 高 | 中 | 按批次交付，每批独立可验收、可暂停；B4 结束时已可用（headless CLI 可跑真会话） |

## 7. T 批进度（2026-10-23 首次推进）

T 批的退出判据共 8 条。本次推进的落点是"能跑起来并被上游样本验证"，不是"框架成型"。

### 已完成

| 内容 | 落点 | 拿什么证明 |
|---|---|---|
| 工程基线 + solution | `global.json` / `Directory.Build.props` / `Directory.Packages.props` / `Dsh.slnx` / 2 个 csproj | `dotnet build` 0 警告 0 错误（`TreatWarningsAsErrors` + `IsAotCompatible` 同时开着） |
| 自有 JSON 层 | `test/Dsh.TestSupport/Json/`（8 个类型） | 17 份上游 golden 的**每一行**解析→序列化后逐字节还原 |
| 归一化移植 | `test/Dsh.TestSupport/Normalization/`（8 个类型） | 10 份会话日志 + 7 份 stdout 转录的**幂等**；边界用例逐条 |
| 区间编码 | `SeqRanges` | 压缩阈值、非单调原样返回、JS double 语义（`1e3` = 1000）、越界拒绝 |
| 身份关系脱敏 | `SessionIdentityRedactor` | 父子日志共享 id 拿同一 token；人名/id 形状判定 |
| dsh fixture 适配器 | `test/Dsh.TestSupport/Fixtures/`（4 个类型） | 9 份真实会话日志派生成功；第 10 份**正确地被拒绝**（见下） |
| 回放客户端 | `test/Dsh.TestSupport/Llm/`（2 个类型） | 真实录制整份重放（逐 chunk 对上 `RawRepresentation`）、欠跑收尾报错、半截工具参数不被伪装成完整调用 |
| 场景报告 | `test/Dsh.TestSupport/Scenarios/`（5 个类型） | 9 份真实 golden 全批零失败；同批跑两遍**逐字节相同**；偏离落点细分到 `call n` / `chunk k` |

测试 **149 条全绿**，`dotnet test` 约 0.2 秒（不含构建）。

### 场景报告的五个取舍（判据④）

判据④的原话是"场景报告可机读、可回归——同一批场景重跑结果稳定，偏离项必须定位到具体事件序号"。
后两个词各自决定了几个不显眼但关键的设计：

| 取舍 | 为什么 |
|---|---|
| 报告**只有** `id` / `source` / `checks`，没有时间戳、耗时、机器名 | 报告里只要有一个会变的东西，"回归"就退化成"每次都是新的"。耗时属于控制台输出，不属于报告 |
| **NDJSON 一行一条检查**，不是一棵 JSON 树 | 树在 git 里 pretty-print 之后，改一条检查会让整份文件 diff 成几十行；压成一行又没法看。一行一条，diff 精确落到"哪条检查变了" |
| 检查**不排序**，按加入顺序输出 | 排序看着更规范，但会把"检查顺序变了"这个真实信号抹掉——顺序本身是场景语义 |
| **三态** `passed` / `failed` / `skipped`，且"全跳过"判 `skipped` 而不是 `passed` | 一份"什么都没验"的报告判成 `passed`，在 CI 里和"验过且通过"长得一模一样。这是本仓反复要防的那类假绿 |
| 字段缺失**不补 `null`** | 多出来的 `"expected":null` 是噪声，而且"字段缺失"与"字段为 null"在读报告的人眼里是两种意思 |

落点细分同样是有讲究的，因为它决定"看到红之后去哪儿"：

- chunk **条数**不对 → 落点 `call n`。整条流都不是同一段对话，指到某个 chunk 没有意义；
- 条数对但第 k 条不一样 → 落点 `chunk k`。这才是真正需要人去看的那一条；
- 录制**没放完** → 落点 `call n+1`。差的那一次调用；
- 客户端抛了**非剧本**异常（录制提前耗尽、客户端装配错）→ 也落成一条失败检查，而不是让异常逃出去。
  报告不存在在 CI 里看起来很像"没跑这个场景"——那是比红更糟的状态。

**为什么不落一份 golden 报告进仓。** 理由与 `.expected.json` 只能由参照实现生成是同一条：
报告是本仓自己的产物，把它固化成"期望值"只能证明"它没变"，证明不了"它对"。
稳定性由测试里的两遍逐字节比对守着（真 golden 全批 + 报告自身），
形状由 `ScenarioReportTests` 的字节断言守着。落盘只会多一份需要人工同步的副本。

### 一个真数据发现的坑（值得单独记）

`acp/goal-round-driver/session.expected.jsonl` 的 turn 3/1 只留下
`block-start` + 一段文本，**没有** `block-end` / `usage` / `finish`——目标轮次用尽，流被截断。
上游对此的处置是"派生拒绝 + 要求场景补 `replay.override.json` sidecar"。我们照做了，
于是这条 golden 从"应当派生成功"改成"**应当被拒绝**"，并且断言精确到 turn/step。

这件事的意义：`deriveReplayScript` 里的 `finish` 检查看起来像防御性编程，实际上**第一次碰真实数据就命中了**。
在自建实现里，最容易省掉的正是这类"看起来不会发生"的检查。

### 明确未做（不是漏，是切片）

- `normalizeSessionSnapshots`：依赖 `prepareSessionSnapshotFixtureForComparison` → 整条 v0→v4 迁移链。登记为 `N013`（真实缺口）。三个组件（日志归一化、快照投影、身份脱敏）都已就绪，格式目录到位后按上游原样组合即可。
- `tests/Dsh.Architecture.Tests`（ArchUnitNET 六条护栏）：退出判据 ⑦，未开始。
- 线路级回放（假 `HttpMessageHandler` 喂录制字节）：退出判据 ③⑧，未开始。
- 场景**编排**（把多份报告汇成一次批次运行、失败清单、CI 退出码）：判据④只要求"报告可机读可回归"，这一层属于 B4 总验收的入口，现在做没有消费方。批次稳定性已在测试里逐字节验过。

### 退出判据对照

| # | 判据 | 状态 |
|---|---|---|
| ① | dsh fixture 适配器能读上游 `.jsonl` 并产出回放夹具 | ✅ 9/10 派生成功，1 份按上游规则拒绝 |
| ② | 归一化输出与上游样本一致 | 🟨 幂等 + 逐字节还原成立；**"原始输入→期望输出"无法断言**（上游不存原始字节，见 `golden/session-snapshot/PROVENANCE.md`） |
| ③ | 回放能喂 `IChatClient` 全程无 API Key | 🟨 `DshReplayChatClient` 已通（12 条测试，含真实录制整份重放）；"被 `DshAgent` 消费"要等 B3.5 |
| ④ | 场景报告可机读可回归 | ✅ NDJSON 逐字节稳定；9 份真实 golden 全批两遍一致；落点细分到 `call`/`chunk` |
| ⑤ | 新增项目 `IsAotCompatible` 且 0 警告 | ✅ |
| ⑥ | 测试命名 `MethodName_WhenCondition_ShouldExpectedBehavior` | ✅ 149 条全符合 |
| ⑦ | 架构护栏 6 条全绿 | ⬜ 见下方"为什么现在不做" |
| ⑧ | 线路级回放只喂录制字节 | ⬜ 见下方"为什么现在不做" |

**② 的 🟨 要盯住**：它现在的证据强度是"在不动点上稳定"，不是"与上游逐分支一致"。
后者只能靠代码对照，不能靠测试——这一点写进 `PROVENANCE.md` 是为了防止将来有人把
"测试全绿"当成"归一化等价"的证明。

### 为什么 ⑦⑧ 现在不做（不是懒，是做了也是假绿）

**⑦ 架构护栏**：六条规则里五条指向 L1–L5 的分层与 `Microsoft.Agents.AI` 的引用面。
现在仓里只有 `Dsh.TestSupport` 一个项目，这些规则会**匹配零个类型然后通过**——
这正是参考 D 警告过的失败形态（*a scan that silently enumerated zero files would pass
having checked nothing*）。现在写它们，唯一效果是给自己一个"护栏已就位"的错觉。
正确顺序是：`Dsh.Agent.Maf` 出现之后再建 `tests/Dsh.Architecture.Tests`，
并且第一条自检规则就是"每条规则的匹配数 > 0"。

**⑧ 线路级回放**：喂字节的假 `HttpMessageHandler` 本身好写，但**没有吃字节的一方**。
线路形状断言的意义是"我们发出去的请求字节与录制一致"，那需要一个真正说 HTTP 的
LLM 客户端——那是 B1 的产物。现在只做 handler，测试只能断言"handler 把字节还回来了"，
一条恒真断言。留到 B1 与 `llm-deepseek` 一起做，才有东西可断言。

## 8. B0 批进度（2026-10-23 首次推进）

B0 的退出判据共 6 条。这批与 T 批有一处根本不同：**上游一行测试都没有**——
`vendor/cordis/` 全仓零测试文件。所以判据①的"自建行为测试通过"不是"把上游测试搬过来跑绿"，
而是"这套语义由一套我们写、且能证明它真的在断言的测试集撑着"。
这句话决定了下面所有数字该被怎么读：52 条是我们对上游代码的理解，不是上游的承诺。

### 已完成

| 内容 | 落点 | 拿什么证明 |
|---|---|---|
| 环境抽象 + 真实宿主 + 假实现 | `src/Dsh.Infra/`（4 接口 + 4 真实 + 4 假，879 行） | 13 条用例；假实现走完一整轮 IO 后，真实文件系统上那个路径**确实什么都没有** |
| cordis 核心五件 | `src/Dsh.Cordis/`（14 个类型，2,546 行） | 39 条用例（13 分发 + 11 fiber/effect + 8 就绪 + 7 隔离） |
| 五种事件分发 | `EventService.cs`（420 行） | 13 条，五种语义各 2 条以上 |
| fiber 六态 + effect 两层清理 | `Fiber.cs`（617 行）/ `EffectHandle.cs` | 11 条，含"一个清理抛错不放过其余"与"插件体抛错仍进 Failed" |
| 服务就绪时序 | `ReflectService.cs` / `RegistryService.cs` | 8 条，含"服务撤下后退回 Pending" |
| 隔离作用域 | `Scope.cs`（写时复制链） | 7 条，含"子作用域 provide 不唤醒父作用域依赖者" |
| 配置校验错误形状 | `ConfigValidation.cs` | 消息格式 `invalid config:\n  - msg (at path)` 与上游逐字一致 |

上游 `vendor/cordis/src/` 2,696 行 TS → 2,546 行 C#。
测试合计 **201 条全绿**（B0 新增 52 + T 批 149），`dotnet build` 0 警告 0 错误。

### 三处不可直译的结构（已登记 C035–C037）

这三条不是"写法不同"级别的差异，是**上游赖以工作的机制在 C# 里没有对应物**。
共同点是：照字面翻会得到一个能编译、能跑、但在边界上悄悄错的实现。

| 上游机制 | C# 的做法 | 照搬会怎么错 |
|---|---|---|
| `typeof args[0] === 'object'` 猜分发上下文（`events.ts:166`） | `Emit(Context? ctx, string name, params object?[])` | 任何对象载荷都会被当成上下文吞掉；`typeof null === 'object'` 更没得救 |
| 插件入口函数 / 类 / `{apply}` 对象三形态 | 只有 `PluginCallback` 一个委托 | 要维护三套加载与生命周期语义，而它们在上游本来只是"JS 里三种可调用值" |
| traceable proxy 把 `.ctx` 重绑为读取方（`utils.ts:165`） | 每个服务方法显式收 `Context caller` | 见下 |

第三条是最危险的一条，因为它的失败是**静默**的。

### 一个自己写出来的坑（跑测试之前没发现）

服务解析最初写成以根上下文为作用域——毕竟"服务是全应用共享的"，听起来很对。
结果整条隔离作用域失效：子作用域 `provide` 会落到根的标签上，两个组件明明是隔离的却互相可见。
测试一跑，7 条隔离用例红了 5 条。

修法是把 `caller` 变成每个方法的必填参数，`ReflectService` 的类注释里写清了这一点的由来。
上游靠 proxy 隐式传递的东西其实是"**谁在读**"，这件事在 C# 里只能写在参数表里。
所以 C037 的决策栏里那句话不是修辞：漏传 `caller` 不会报错，只会让隔离悄悄失效。

### 两处刻意相反的清理语义（不许合并）

同一批代码里有两层清理，语义**故意**相反。写下来是因为后来者很容易"统一一下"：

| 层 | 顺序 | 失败怎么办 |
|---|---|---|
| 同一个 effect 内的多个 disposer | **逆序**、串行 | **首个失败即停**，后面的不跑了 |
| fiber 卸载时跨 effect | **并发** | 每个 effect 各自 try/catch，**一个失败不中断其余的**，但必须记日志 |

第一层的"即停"是因为 disposer 之间有依赖：前面的失败可能让后面的前提不成立，
硬跑下去是在错误状态下继续做事。第二层反过来——卸载绝不能因为一个插件的清理炸了就漏掉别的插件，
那会把"卸载"变成"部分卸载"，比直接失败更难查。
两层各有一条测试专门守着，注释里也互相指认了对方。

### `Bail` 不等返回值里的 Task 是刻意的

`Bail` 拿到监听器的返回值直接判 `isBailed`，不 await。看起来像漏了 `await`，实际是照上游：
JS 里若监听器返回 Promise，**那个 Promise 本身就是 bail 值**（对象，为真），立即短路是对的。
改成 await 会让"bail + 异步监听器"的行为与上游相反。

`isBailed` 的判定口径也是照抄的：`value !== null && value !== false && value !== undefined`。
**`0` 和 `""` 算短路**——这是显式三值比较，不是真值判断。C# 里写 `if (value is not null)` 就对了，
写成 `Convert.ToBoolean(value)` 会丢掉 `0` 与 `""` 这两个分支。

### 一个纯 C# 的坑：`Task.Yield()` 不能省

`ReloadAsync` / `UnloadAsync` 开头那行 `await Task.Yield()` 看起来多余，删掉会让 `AwaitAsync` 永久挂起。

原因是 C# 与 JS 的 async 语义差一小块：JS 的 `async` 函数至少推迟一个微任务，
而 C# 的 async 方法**在第一个未完成的 await 之前是同步跑完的**。
没有 yield 时，`Inertia = ReloadAsync()` 的赋值会和函数体收尾竞态——
函数可能先跑完把 `Inertia` 清成 null，赋值随后又覆盖成一个已完成的任务。
`Task.Yield()` 把函数体推到"赋值一定已发生"之后，才和 JS 对齐。

### 退出判据对照

| # | 判据 | 状态 |
|---|---|---|
| ① | **自建**行为测试通过（上游零测试） | ✅ 52 条，五件核心各有着落 |
| ② | 五种事件分发语义逐条测试 | ✅ `emit` / `parallel` / `serial` / `bail` / `waterfall` 各 2 条以上，含 `waterfall` 不调 `next` 的否决路径 |
| ③ | effect 逆序回滚 + 失败不中断 | ✅ 两层语义各一条，且分别在测试名里写明 |
| ④ | 服务就绪时序与隔离作用域 | ✅ 8 + 7 条，含服务撤下退回 Pending、子作用域不唤醒父作用域 |
| ⑤ | 配置校验错误形状 `{path,message}` 与上游一致 | ✅ B0.5 由 `Dsh.Schema` 闭合，71 条用例逐句对照上游拼接结果（见 §9） |
| ⑥ | `IEnvironment` 假实现覆盖时钟/文件/进程，测试不碰真实环境 | ✅ 13 条；假实现放在 `Dsh.Infra` 而非测试项目里——判据⑥要求它是**交付物**，不是测试私货 |

**⑤ 闭合的过程值得记一笔**：B0 当时只做到"形状对"——`ConfigIssue(path, message)`
的类型与 `ValidationException` 的拼接格式都逐字照抄了，但**生产这些字符串的校验器还不存在**，
所以"内容对"没有任何证据。判据⑤缺的正是 `vendor/schemastery` 那 979 行。
B0.5 补上 `Dsh.Schema` 之后，消息文本第一次有了对照物（每条断言标了对应的上游位置），
于是这一条从 🟨 翻成 ✅。**这也说明一件事：错误形状的判据不能靠"把界面写好"来满足。**
一条只有 `{path,message}` 形状而没有内容的错误，在端到端对照里和没有错误是一样的。

### 明确未做（不是漏，是切片）

B0 只覆盖了 cordis 的**核心五件**。上游同一层里其余包的行数摆在这里，不假装它们不存在：

| 包 | 行数 | 状态 |
|---|---|---|
| `vendor/cordis` | 2,696 | ✅ 核心五件已移植（`hmr` 除外，见 `C020`） |
| `vendor/loader` | 1,083 | 🟨 配置树已移植（§11）。`isolate` / `Loader` 服务 / `Group` 插件 / `internal.ts` / 配置表达式未做 |
| `vendor/schemastery` | 979 | 🟨 校验半边已移植（§9）。`toJSON` / `i18n` / `simplify` / `bitset` / `date` / `regExp` / `arrayBuffer` 未做 |
| `vendor/cosmokit` | 591 | 🟨 值语义与稳定引用已移植（§10）。`Binary` / `Time` / `string.ts` / `array.ts` 未做，各有零消费者或未到批次的具体理由 |
| `vendor/hmr` | 463 | ⬜ 不做（`C020` 已登记为真实缺口，AOT 下本就不可用） |
| `vendor/include` | 343 | ⬜ 未动 |
| `vendor/logger-console` | 169 | ⬜ 未动。`LoggerService` 只是"错误不静默"的最小实现 |
| `vendor/timer` | 147 | ⬜ 未动 |
| `vendor/group` | 3 | ⬜ 未动 |

B0 之所以敢在 `loader` 之前收工，是因为 `loader` 的每一条行为都建立在核心五件之上：
不知道 fiber 何时从 `Pending` 走到 `Active`，就没法写"配置变更触发 reload"的断言；
不知道 effect 怎么回滚，就没法写"插件重载失败后回到干净状态"的断言。
先做 `loader` 会得到一个只能验证"函数被调用了"的测试集。

下一批的顺序建议：`Dsh.Schema` ✅（已完成，见 §9）→ `cosmokit` ✅（已完成，见 §10）→
`loader`。理由同上：`loader` 依赖前两个，反过来不成立。

（这里原先写的是"补 `cosmokit` 的 `DisposableList`"。查上游后更正：
`DisposableList` 在 `vendor/cordis/src/utils.ts`，B0 已随核心五件一起移植；
`cosmokit` 里真正待做的是 `volatile.ts` 与 `types.ts` 的 `deepEqual` / `clone`，见 §10。）

## 9. B0.5 批：`Dsh.Schema`（校验半边）（2026-10-23）

这批只有一个目标：把判据⑤从"形状对"推到"内容对"。所以范围是**按判据切的，不是按文件切的**。

### 为什么只做一半

`vendor/schemastery`（979 行）同时承担三件事，只有第一件有判据：

| 半边 | 内容 | 判据 | 这批做不做 |
|---|---|---|---|
| 校验与规范化 | `resolve` → `~standard.validate` | ⑤（错误形状与内容） | ✅ |
| JSON Schema 投影 | `toJSON` + `uid`/`refs` 的引用守恒 | T004/T005 的 `config` dump 语料 | ⬜ 等 B4 |
| 表单元数据消费 | `i18n` / `badges` / `role` 的渲染方 | 无（没有消费方就没有判据） | ⬜ |

后两半现在写，只能自己给自己断言——那与本仓反复在防的假绿是同一类东西。

### 落点

| 内容 | 落点 | 拿什么证明 |
|---|---|---|
| 契约 `{path, message}` | `src/Dsh.Schema/ConfigSchemaContract.cs` | `ConfigIssue` 的 `Path` 在根级为 **null 而非空数组**（上游是 `undefined`） |
| 节点模型 + 16 个类型 | `src/Dsh.Schema/SchemaNode.cs`（547 行） | 32 条容器/默认值用例 |
| 校验核心 | `src/Dsh.Schema/SchemaResolver.cs`（689 行） | 消息逐句对照上游拼接结果 |
| JS 三套转换 | `src/Dsh.Schema/JsValue.cs`（391 行） | 9 条 `JsFormattingTests`（含 7 组数字格式参数化），覆盖 `1e-7` / `1e+21` / 中文不转义 |
| 单点校验错误 | `src/Dsh.Schema/SchemaValidationException.cs` | 消息自带 `$.a[0].b` 前缀，与上游逐字一致 |
| 稳定引用盒子 | `src/Dsh.Schema/VolatileValue.cs` | 形状对上、响应式未做（`C021`） |

上游 979 行 TS → 本仓 1,931 行 C#（7 个文件，含注释）。新增测试 **71 条**（65 个方法，其中 1 个参数化展开 7 条），全仓 **272 条全绿**。

### 三件看起来琐碎、其实决定判据⑤成败的事

1. **JS 的隐式转换必须显式重写一遍。** 报错把值插进模板字符串，走的是 `String(v)`；
   union/intersect 的报错走 `JSON.stringify(v)`；数字走 `Number::toString`。
   于是 `Schema.const({a:1})` 拿到 `{a:2}` 报的是 `expected [object Object] but got [object Object]`——
   两条完全没用的消息，但必须照抄。更隐蔽的是数字：.NET 给 `1E-05`，JS 给 `0.00001`；
   .NET 给 `1E+21`，JS 给 `1e+21`。一条 `expected number >= 0.00001` 若写成 `1E-05`，对照就红。
   实现是取 .NET 的最短往返数字串，按 ECMA-262 §6.1.6.1.20 重新排版（`C041`）。
2. **同一段错误里路径出现两遍。** 消息自带 `$.port`，框架又拼 `(at port)`，
   最终是 `  - $.port expected number but got abc (at port)`。想"去重"的人会同时破坏两处对照。
3. **上游的错别字是契约。** `expect string to match regexp`（缺 ed）、
   `never` 报 `expected nullable`、`volatile` 那条路径里的数组下标是**字符串** `.0` 而不是 `[0]`。
   通顺化与规范化都会让逐字对照失效。

### 从上游读出来、不读就会写错的六条语义

| 语义 | 不照做会怎样 |
|---|---|
| **"可空"是默认状态，`required()` 才是例外** | 按 zod 的直觉去读 `Schema.string()`，会把"没配"当非法 |
| **`object`/`dict` 天生带默认值 `{}`，`array`/`tuple` 带 `[]`** | "整个字段没写"与"写了空对象"得不到同一结果 |
| **数组长度检查在内层有默认值时跳过下限** | 空数组补默认值这一步会被 min 挡在前面，永远补不上 |
| **`transform` 非 preserve 会把结果写回父对象** | 插件拿到的 config 与用户写的不同形状，而这件事没有别处可观察 |
| **union 的分支失败是正常路径，不聚合消息** | 一个 5 分支联合每次校验失败 4 次，把它们的消息存下来只会淹没真错误 |
| **`loose` 吞掉所有异常，包括编程错误** | 以为它只拦校验失败，就会在"拼错消息"时得到一个静默的默认值 |

### 契约搬了个家

`IConfigSchema` / `ConfigIssue` 原先定义在 `Dsh.Cordis`（消费方拥有端口，依赖倒置）。
写 `Dsh.Schema` 时发现这个方向不对：通用校验库不该认识 fiber。上游的解法是把这份契约放在
独立的 `@standard-schema/spec` 包里，cordis 与 schemastery 都只依赖它，**cordis 不依赖 schemastery**。

本仓不为一页接口单开项目，于是契约搬进低一层的 `Dsh.Schema`，方向变成
`Dsh.Infra` ← `Dsh.Schema` ← `Dsh.Cordis`。代价是 cordis 的依赖图里多了 schemastery
（上游刻意没有），收益是没有第二份定义。这条取舍登记在 `C039` 的说明里。

### 两条测试写错了、实现是对的

第一版 volatile 用例断言消息是那句英文原文，跑出来却带着 `$.outer.inner` 前缀。
回去读上游才发现：`throw new ValidationError(msg, { path })` —— **它自己就带路径前缀**。
同类还有一条：根级失败的 `path` 在上游是 `undefined`，我返回的是空数组 `[]`
（"有没有 (at …)"的判断都不受影响，但序列化后是两种形状），改成 null。

记这一笔是因为它说明判据⑤的证据强度到底在哪：**不在"跑绿了"，在"每条断言旁边都能指出上游的第几行"**。
两次都是测试错、实现对，靠的是回去读那 979 行，不是靠跑测试。

### 明确未做

- `toJSON` / `uid` / `refs`（JSON Schema 投影）：等 B4 的 `config` 子命令，那里才有语料。
- `i18n` / `badges` / `simplify`：没有消费方。
- `bitset` / `date` / `regExp` / `arrayBuffer`：JS 专有类型，配置里不需要。
  其中 `date`/`regExp` 的等价物在 C# 里应当是 `TimeSpan`/`Regex` 之类的显式类型，等有消费者再定。
- `Schema.extend(type, resolver)`：运行时扩展点，无消费者且与 AOT 封闭世界假设冲突（`C022`）。
- volatile 的响应式推进：属 `cosmokit`（`C021`）。

### 判据⑤对照

| 检查项 | 结论 |
|---|---|
| 错误消息文本 | ✅ 24 条 `ValidationMessageTests`，每条标了上游位置 |
| 结构化路径 | ✅ 嵌套字段、数组下标、`<key>`、`*`、字符串形式的下标五种形状都有用例 |
| 值插值格式 | ✅ 9 条 `JsFormattingTests`，三套转换各覆盖 |
| 端到端聚合消息 | ✅ `invalid config:` 与 `(at path)` 的拼法有两条用例，含根级不带 `(at)` |
| 与上游同一份非法配置两边各跑一遍 | ⬜ **做不到**：需要在 Node 里 import 上游包，而它依赖两个 workspace 包，本仓不引 Node 工具链。替代证据是逐句对照源码 |

## 10. B0.6 批：`Dsh.Cosmokit`（2026-10-23）

上游 `vendor/cosmokit` 591 行、7 个文件，是 `cordis` 与 `schemastery` 的**共同下层**。
本仓这一批 484 行（`CosmoValues.cs` 270 + `VolatileRef.cs` 214），只做有消费者的那部分。

### 上一批把一个东西做错了

`C021` 是上一批登记的，当时的判断是"上游用访问器加快照实现**响应式读取**，
C# 需要显式的变更通知机制"。基于这个判断，`Dsh.Schema` 里造了个 `VolatileValue` 占位盒，
留了个 `Get()` 恒返回同一个值——因为"变更广播还没做"。

这批打开 `volatile.ts`（86 行）读了全文，才发现**上游根本没有响应式**：
没有观察者、没有订阅、没有依赖者重跑。它一共五个函数：

| 上游 | 本仓 |
|---|---|
| `createVolatile(value)` | `VolatileRef.Create(value)` |
| `isVolatile(value)` | `VolatileRef.Is(value)` |
| `snapshot(value)` | 内联进 `Create`（上游也只在 `createVolatile` 里调它） |
| `volatileEntries(config)` | `VolatileRef.Entries(config)` |
| `updateVolatile(target, source)` | `VolatileRef.Update(target, source)` |

所谓"稳定引用"只是两件事：**创建时深拷贝并冻结一份快照**，以及**所有者把整份快照换掉**。
占位盒删了，`C021` 从"前半已落地"改写成"已完成"，连标题一起改了——
旧标题里的"响应式配置引用"本身就是错的。

记这一笔不是因为改了个名字，而是因为它说明**参考制下最贵的错误是"名字引起的联想"**。
`Volatile` 这个词在 .NET 里对应 `System.Threading.Volatile`，在 Rx 里对应 `IObservable`，
在实际代码里对应"一个快照句柄"。前两个联想都能编出很像的架构，第三个才是真的。

### `deepEqual` 168 行里，我先看懂的只有递归

第一版把 `deepEqual` 写成"树遍历 + 标量比较"，读起来很对，但有四处是错的。
四处都只有回去读源码才能发现，测试跑绿过三次：

| 错法 | 上游真相 | 后果 |
|---|---|---|
| 键数不等即 `false` | 比的是 `Object.keys({...a, ...b})` 的**键并集**，缺键当 `undefined` 读 | `{a:null}` 与 `{a:null,b:null}` 在非 strict 下**相等**；写成键数比较会判"配置变了" |
| 忘了 `isVolatile` 短路 | `if (isVolatile(a) \|\| isVolatile(b)) return isVolatile(a) && isVolatile(b)` | 见下，这是**会引发无限重载**的那个 |
| 字典对列表会掉进序列分支 | 逐类型显式分派，`Array.isArray` 判不过直接 `false` | 结果取决于 `Dictionary<,>` 的枚举器吐什么——巧合，不是语义 |
| 没有环检测 | `if (ancestors.has(a)) return false`，注释写明"distinct cyclic structures unequal" | 有环值把栈打穿。栈溢出**不可捕获**，进程直接死 |

第一条上一批已修，后三条这批补的。

### 一个会无限重载的 bug

第二条值得单独说，因为它的失败不是"比较结果不对"，而是**停不下来**：

```csharp
// 上游：两个稳定引用恒等，不看内容。
if (VolatileRef.Is(left) || VolatileRef.Is(right))
{
    return VolatileRef.Is(left) && VolatileRef.Is(right);
}
```

`loader` 判"配置有没有变"用的就是 `deepEqual(..., strict: true)`。若 volatile 字段参与内容比较，
那么每次重载都会**重新解析出一个新的 `VolatileRef`**，与旧的不等 → 判定配置变了 → 再重载
→ 再造一个引用，一圈一圈没有终点。

所以这条不是优化，是**这条短路本身就是 volatile 能与"配置差异判断"共存的前提**：
volatile 字段有自己独立的换值通道（`Update`），它压根不该参与"变没变"的判断。
非 strict 与 strict 下都短路——上游那两个参数在这条判断里不起作用。

`loader/src/config/entry.ts` 的 `_commitVolatile()` 里，两条 `deepEqual` 隔四行挨着，
**一条必须短路、一条必须不短路**，这是最容易写反的地方：

```ts
if (!deepEqual(fiber.config, candidate, true)) return false   // 比配置本身 → 引用短路生效
...
if (deepEqual(ref.get(), source.get(), true)) return []       // 比两份快照 → 传的是内容不是引用
updateVolatile(ref, source)
```

第二行传的是 `ref.get()` ——取出来是冻结的数据，短路根本不参与，它比的是**内容**；
第一行比的是**装着引用的那份配置**，靠短路把引用当成"永远没变"。
两种写错都很安静：

| 写错的方式 | 会怎样 |
|---|---|
| 不写短路 | 第一行永远判不等 → 每次重载都"配置变了" → **无限重载** |
| 短路写成"任一侧是引用就相等"（漏掉 `&&`） | 引用与任何值都判相等，`const` 之类的校验会放行不该放行的值 |
| 第二行漏写 `.get()`，直接比两个引用 | 永远判相等 → 快照永远不更新，插件读到的一直是旧配置 |

### 冻结用什么做

`Object.freeze` 在 C# 里没有对应物，选的是 `ReadOnlyDictionary` / `ReadOnlyCollection`：
读取接口不变，写入抛 `NotSupportedException`——这正是冻结对象在严格模式下赋值的效果。

一个刻意的选择：**传入一个已经是只读包装的值，仍然复制**。理由是"来源仍是可变对象时，
复用它的存储等于把冻结建立在别人的自觉上"。有一条测试专门守这个：
`Create_WhenValueIsAlreadyReadOnly_ShouldStillCopy`。

判定顺序也是契约：`Snapshot` 先判委托、再判标量、再判环、最后判形状。
一个有环的委托列表应当报 `cannot contain functions` 而不是 `cannot contain cycles`——
顺序换了报错内容就变，测试名写的是 `...BothADelegateAndACycleArePresent_ShouldReportTheDelegateFirst`。

### 只做有消费者的成员

上游 591 行里没做的部分，逐项给出理由（不是"以后再做"，是"现在不做的具体依据"）：

| 未做 | 上游行数 | 理由 |
|---|---|---|
| `Binary`（base64 / hex） | `types.ts` 一部分 | 全仓零消费者。AOT 下 `Convert.ToBase64String` 能用，但没有调用点就没有可验证的行为 |
| `Time`（namespace + 单位换算） | `time.ts` 92 | 零消费者。时间在 `Dsh.Infra` 有 `IClock`，配置里没有 `30s` 这种字面量 |
| `string.ts` 全部 | 113 | `capitalize` / `camelCase` / `paramCase` / `snakeCase` / `formatProperty` / `trimSlash` / `sanitize` 全部零消费者 |
| `array.ts` 全部 | 42 | `contain` / `intersection` / `difference` / `union` / `deduplicate` / `remove` / `makeArray` 全部零消费者 |
| `filterKeys` / `pick` / `omit` / `noop` / `defineProperty` | `misc.ts` 一部分 | `filterKeys` 与 `pick` 的消费者是 `schemastery` 的 `i18n` 与 `regExp` 分支，而这两个都在 §9 的未做清单里 |
| `isPlainObject` 的 `Object.prototype` 判定 | `misc.ts:30` | C# 侧收敛成 `value is IDictionary`（`C042` 的容器形状决定） |

**唯一的例外是 `hyphenate`（= `paramCase`）**：它有一个明确的、还没到的消费者——
`vendor/cordis/src/logger.ts:256` 的 `name ??= hyphenate(fiber.name)`。
`logger-console` 是下一批之后的活，所以这个函数现在写就等于写没人调用的代码，
但它的消费者是**已知的**，不是"也许将来有人用"。等 logger 批次一起做。

### 一条测试写错了、实现是对的（第三次）

`Entries_WhenReferenceHoldsNestedReferences_ShouldNotDescendIntoItsSnapshot` 第一版断言
`Assert.Empty(entries[0].Path)`，跑出来是 `["live"]`。

回去读实现才明白：路径是**引用在配置里的位置**，所以 `Map(("live", ref))` 得到 `["live"]`；
空路径只在**根本身就是引用**时出现。于是把断言改成 `["live"]`，
并另加一条 `Entries_WhenRootIsAReference_ShouldReportAnEmptyPath` 把空路径这条语义正面锁住——
空路径是合法结果，不是"没找到"，两者的区别在 `Path` 上有/无而不在记录条数上。

这是连续第三批出现"测试错、实现对"（§8 两次、§9 两次、这里一次）。
它不是在证明实现总对，而是在证明**测试写完也要回去读源码**：
一个照直觉写的期望值，跑绿和跑红的概率各半，跑红时它不会告诉你哪边错了。

### 依赖方向

`Dsh.Cosmokit` 独立成项目，不塞进 `Dsh.Infra`、也不塞进 `Dsh.Schema`：

- 放 `Dsh.Infra` 会和"OS 边界"混在一起——`Dsh.Infra` 是文件/进程/时钟/环境的抽象，
  值语义工具与这些毫无关系，测试替身也会被牵连。
- 放 `Dsh.Schema` 会让 `cordis` 为了一个 `isNullable` 去依赖校验库，
  而 §9 已经记过一次同样的教训（`IConfigSchema` 搬家）。

于是方向是 `Dsh.Infra` / `Dsh.Cosmokit`（无依赖）← `Dsh.Schema` ← `Dsh.Cordis`，
与上游 `vendor/cosmokit` 作为共同下层一致。

### 判据对照

B0.6 不新增判据，它补的是 B0 判据①③⑤在"值语义"这一侧的证据：

| # | 本条的相关性 | 状态 |
|---|---|---|
| ① | 自建行为测试（上游零测试） | ✅ 33 条（18 volatile + 15 值语义），每条能指向上游行号 |
| ⑤ | 配置校验错误消息里的值插值 | ✅ `C041` 三套转换的输入现在是**真的**值语义；`deepEqual` 让 `const` 校验可用了 |
| — | 与上游同一份值两边各跑一遍 | ⬜ **做不到**，同 §9：不引 Node 工具链 |

测试合计 **305 条全绿**（149 + 52 + 71 + 33），`dotnet build` 0 警告 0 错误。
新增差异 `C043`–`C045`。

### 下一批

`vendor/loader`（1,083 行）：配置加载、插件解析、热重载编排。
它正是 `VolatileRef.Entries` / `Update` 的真正消费者（`loader/src/config/entry.ts:166,184`），
所以这批的两个类型到下一批才会第一次被真实调用——
在那之前，它们的行为只由测试保证，不由使用保证。这一点应当如实记着。

## 11. B1 批：`Dsh.Loader` 配置树（2026-10-23）

上游 `vendor/loader` 1,067 行源码（不含 tsdown 配置）。这批做了配置树那一半：
`EntryOptions` / `Entry` / `EntryGroup` / `EntryTree` / `ConfigDiff`，本仓 **1,565 行 C#**（8 个文件），测试 **42 条**。

对应的上游行数是 507（`entry` 239 + `tree` 133 + `group` 90 + `diff` 45）。
C# 侧翻了三倍，主要是注释与显式的类型断言——这个比例在前几批是稳定的（`schemastery` 979 → 1,931，
`cosmokit` 591 → 484）。

### 切片的理由

1,067 行里有一半在 C# 里没有对应物。按"没有判据的那半边不写"分：

| 上游 | 行数 | 本批 | 理由 |
|---|---|---|---|
| `config/entry.ts` | 239 | ✅ | 三步更新、volatile 提交、禁用链——本批的主体 |
| `config/tree.ts` | 133 | ✅ | `import` 除外（见下） |
| `config/group.ts` | 90 | ✅ | 双向对齐；`Group` 插件包装等下一批 |
| `config/diff.ts` | 45 | ✅ | raw 层的 volatile 判定 |
| `config/utils.ts` | 32 | ⬜ | `new Function` + `eval`（`C047`，**gap**） |
| `config/isolate.ts` | 173 | ⬜ | 需要 `Loader` 服务与 realm 表，下一批 |
| `internal.ts` | 144 | ⬜ | 探测 Node 内部 ESM loader，是 HMR 的地基（`C020`） |
| `index.ts` | 211 | ⬜ | `Loader` 服务本体与五个内部钩子，下一批 |

明确没做的代价：**`entries()` / `getTasks()` / 双向对齐 / 子树嵌套都做完了，但"谁在驱动它们"还没有**。
本批的树是一棵能被显式调用的树，还不是一个会被配置变更自动驱动的加载器。

### `C047` 是本项目第一个真正的"不可等价"缺口

前面所有差异都是"换个写法，行为一样"。这一条不是：上游的配置值可以是
`!!js process.env.NODE_ENV === 'dev'`，本仓**做不到**，而且不该假装做到。

选择的处理是：

| 位置 | 行为 |
|---|---|
| 配置值里的表达式 | 原样保留成 `JsExpression`（它是数据，可比、可写回、可 diff） |
| `disabled` 上的表达式 | 抛 `NotSupportedException` 并指明是哪个节点 |

第二条是刻意的：**当成 `false` 会让本该禁用的插件跑起来**，而"配置里明明写着禁用"
是用户最后会拿去对质的一句话。宁可加载失败，也不要一个安静地跑错的环境。

为什么不做"阉割版表达式语言"：用户会以为写的是 JS。而一个 90% 像 JS 的东西，
剩下 10% 的差异会在最难查的时候出现。

### 两层 volatile 判定，上一批只看到了第二层

这是这批最重要的一个结构性发现。`volatile` 在整个链路里被判定**两次**，用的依据完全不同：

| 层 | 位置 | 依据 | 回答的问题 |
|---|---|---|---|
| raw 配置层 | `config/diff.ts` | **schema 上的 `volatile` 标记** | 要不要走"只换快照"这条捷径 |
| 运行配置层 | `entry.ts::_commitVolatile` | **稳定引用短路**（`C043`） | 哪些引用的快照要换 |

第一层不能靠引用短路：raw 配置里根本没有 `VolatileRef`——volatile 字段此刻还是普通对象，
它变成引用要等校验器跑完。所以只能读 schema 的 `meta.volatile`。

**只看第二层的后果**：每次都是"普通重载"，volatile 字段的整个意义（不重挂、不中断）就没了。
上一批做完 `VolatileRef` 时我以为 volatile 只差引用短路那一条，这批才发现短路只覆盖了一半。

### 不可变 record 带来的两处**静默**故障

上游的 `EntryOptions` 是可变对象，所有"就地改"的地方在 C# 里都变成"产出新实例"。
两处不显式回写就会静默出错，而且两处的**症状都不在测试期望里**：

| 漏了哪一步 | 症状 | 为什么难发现 |
|---|---|---|
| `Parent.ReplaceOptions(Options)` | 用户改了配置、运行时也生效了、但写回文件时写的是**旧值** | 只在"改完再重启"时出现。单次会话里一切正常 |
| `EntryGroup.UpdateAsync` 里先补 id 再换 `Data` | 同一个匿名节点每次对齐都被当新节点**重建** | 表现是"每次保存配置，所有匿名插件全部重启一次"。热重载看起来仍然工作，只是每次都慢一拍 |

第二条尤其值得记：上游靠 `ensureId` 就地写 `options.id`，此后 `data` 里那个对象就有 id 了；
C# 的 record 补不回 `Data` 里那个对象，于是下一次对齐认不出它。这不是"写法不同"，是
**可变性是上游算法的一部分**——它不用显式回写，因为回写是语言自动做的。

两条各有一条测试守着，测试注释里写的都是症状而不是实现细节。

### `Context.Reparent`：B0 的只读决定要开口子

B0 把 `Context` 的父链与作用域映射做成只读，理由充分（写时复制链、不需要回滚）。
这批撞上了唯一需要改的需求：`entry._patchContext` 要 `Object.setPrototypeOf(ctx, parent.ctx)`。

加的不是一个 setter，而是三件配套的东西：

1. `Context.Reparent(parent)`——只换父，`internal`。
2. `IsolateScope.Rebased(newParent)` / `InterceptScope.Rebased(...)`——**保留本层映射**再挂新父。
   ⚠️ **这一条在 §12 里被判定为错误并删除**：它产出新对象，而已建好的子节点持有的是旧对象。
   现在的做法是 `Reset(newParent, entries)` 就地换内容。下面两个反例的结论仍然成立，只是手段换了。
3. `InternalsVisibleTo("Dsh.Loader")`——把这份能力收在"cordis 与 loader 是一伙的"这条边上。

第 2 条的两个反例都是真实故障：
- 只换父、不保留本层 → 节点自己的 `isolate` 声明被悄悄抹掉；
- 只保留本层、不换父 → 隔离继承的还是旧组，即"父换了、作用域没换"。

第 3 条是取舍：`setPrototypeOf` 在 JS 里谁都能用，C# 里若把 `Reparent` 放到 public 表面上，
插件就能在运行期随手改上下文父子关系——而 C# 没有语言级语义去约束它。收在程序集边界比收在文档里可靠。

### 一条测试写错了、实现是对的（第四次）

`UpdateAsync_WhenAnOrdinaryFieldChangesAlongsideTheVolatileOne` 里把 `live` 设成 9、`fixed` 设成 2，
然后断言 `live` 是 2——明显是复制上一条时改了一半。跑红时第一反应是"volatile 提交没生效"，
回去看才发现是期望值写错。

累计：§8 两次、§9 两次、B0.6 一次、这里一次。这已经是稳定出现的模式，
它的意思不是"测试不可信"，而是**写测试时的手比写实现时更容易滑**：实现有源码可对照，
而期望值只有一个自己刚写下的数字。

### 判据对照

B1 不新增判据，它补的是 B0 判据①在"配置树"这一侧的证据：

| # | 本条的相关性 | 状态 |
|---|---|---|
| ① | 自建行为测试（上游零测试） | ✅ 42 条（16 结构 + 9 更新 + 9 diff + 8 写回形状），每条能指向上游位置 |
| ⑤ | 配置校验的错误形状 | ✅ 解析失败（`PluginNotFoundException`）与校验失败（`ValidationException`）分开留痕，都进 `Logger.Errors` |
| `C047` | 表达式求值 | ⬜ **gap，未闭合**。不是"以后做"，是"本仓不可等价" |

测试合计 **347 条全绿**（149 + 71 + 52 + 33 + 42），`dotnet build` 0 警告 0 错误。
新增差异 `C046`–`C050`，其中 `C047` 是第一条 status 为 `gap` 的**未闭合**差异
（对比 `C020` 的 HMR——那条也是 gap，但它挂着"替身路线待定"）。

### 下一批

`vendor/loader` 剩下的两半，顺序有依赖：

1. **`Loader` 服务 + `isolate` 域**（211 + 173 行）。两者互相咬合：`isolate` 挂在
   `loader/patch-context` 与 `loader/partial-dispose` 两个钩子上，而这两个钩子由 `Loader` 注册。
2. `Group` 插件包装（`group.ts` 的 `Group` 类），它把 `EntryGroup` 变成可被配置树承载的插件。

做完这两半，`loader` 才算能自己跑起来；现在的树需要外部代码显式调 `UpdateAsync`。

## 12. B1 续：`isolate` 域（2026-10-23）

上批留的两半里，先做小的一半：`vendor/loader/src/config/isolate.ts` 173 行 →
本仓 `Isolation/Realm.cs` + `Isolation/IsolationService.cs` 两个文件，测试 **+16 条**（42 → 58），
全仓 **364 条全绿**。

配套的 cordis 改动不多但都是开洞：`Context.Reparent` 的语义收窄、`Context.GiveOwnScopes` 新增、
`IsolateScope` / `InterceptScope` 各加 `Reset` 与 `Build`、`ReflectService` 加 `Find` 与 `IsWithin`。

### 这批最重要的一件事：把 `Rebased` 扔了

上批为 `Reparent` 加的 `IsolateScope.Rebased(newParent)` 是**错的**，而且错法不抛异常。

上游第 3 步是两段：

```js
Object.setPrototypeOf(entry.ctx[Context.isolate], entry.parent.ctx[Context.isolate])
swap(entry.ctx[Context.isolate], newMap)   // 删自有键、按来源重填；对象本身不换
```

也就是说，**换的是那个被所有子级引用着的对象的内容**。而 `Rebased` 产出的是新对象。
一旦父组把自己的作用域换成新对象，已经存在的子节点手里的引用就永远指向旧的那个：

| 谁看 | 结果 |
|---|---|
| 父组自己 | ✅ 新标签生效 |
| 已经建好的子节点 | ❌ 还读旧标签 |
| 新建的子节点 | ✅ 新标签 |

于是"改完 isolate 之后，一部分节点用新标签、一部分用旧标签"，两拨人各自看到一份实现，
而**没有任何一处会报错**。这正是 §11 里"不可变 record 的两处静默故障"的同一类问题：
C# 的写时复制（不可变）与上游的就地改（可变）在"已经有人持有引用"这一点上不等价。

现在 `Reset(newParent, entries)` 是唯一的换内容手段，`Rebased` 从两个作用域类里删掉了
（无消费者即不保留）。配套还有两条：

1. `Context.Reparent` **只改父引用**。上游 `setPrototypeOf(ctx, parent.ctx)` 改的是上下文自己的原型，
   而 ctx 上的 `[isolate]` 是**自有属性**，本来就不受影响——上批把这两件事合成一件，是过度设计。
   作用域重建归 `patch-context` 钩子，且必须发生在重载**之前**（上游第 3 步在第 4 步前面）。
2. `Context.GiveOwnScopes()` 承接上游 `loader/entry-init` 钩子的全部内容。没有它，
   `Extend()` 造出来的节点上下文与父组**共用同一个作用域对象**，节点一 `Reset` 就把父组的映射也改了。

第 2 条原来没有对应物，是因为上批 `Rebased` 恰好"顺手"造出了独立对象——用错的方法掩盖了缺的步骤。

### 归属判定：Symbol 世代标记 → 祖先链

上游判断"这个实现是不是我提供的"用的是一个挂在上下文上的 Symbol：

```js
entry.ctx[delim] = Symbol(`${name}#${entry.id}`)      // 每次 patch 换一个新的
... impl.fiber.ctx[delim]                             // 后代沿原型链读到同一个
```

本仓的 `Context.Parent` 是字段，属性不沿链继承，于是直接问
`ReflectService.IsWithin(impl.Fiber.Ctx, entry.Ctx)`——两者回答的是同一个问题。
上游第 7 步（清掉不再需要的 `delim` 标记）在本仓**没有对应动作**，因为没有标记要清；这不是漏了。

顺带把第 6 步那个布尔表达式直译了，因为它比"只通知子树外"多一半：

```
related && (依赖者在我子树里) != (实现在我子树里)
```

| 实现在哪 | 通知谁 | 为什么 |
|---|---|---|
| 子树**内** | 子树**外**绑在旧/新标签上的 | 实现被搬走了，外面的人手里那根引用要重新解析 |
| 子树**外** | 子树**内**绑在旧/新标签上的 | 实现来自父作用域，重载不会重新提供它，子树内的依赖者必须被单独唤醒一次 |

只写前一行会让"父提供、子继承"这一类在改 isolate 之后没有人刷新。

### 上游有个不对称：某条声明**第一次**被删除时不会被处理

每轮要看哪些名字，上游写的是 `{ ...newMap, ...delims }`，而 `delims` 是**模块级**累积的集合
（加进去之后只在 step 7 里删掉 `entry.ctx` 上的标记，集合本身不减）。于是：

- 第一次把 `isolate: {compaction: ...}` 删掉 → `delims` 里还没有 `compaction` → 这一条不处理；
- 第二次删（哪怕删的是另一个节点的 `compaction`）→ 处理了。

这是历史依赖的行为，不是设计。**照抄了**，理由是它可观测：同一份配置改动序列在两边留下相同的标签集合；
顺手"修好"会让本仓在这一点上不再是 dsh 的等价物。代码里把这条写成了注释，
免得下一个人把它当 bug 改掉。

### 测试写错了两次、实现都是对的（第五、六次）

| 现象 | 真相 |
|---|---|
| `ctx.Provide("svc", x)` 之后 `ctx.GetService("svc")` 是 `null` | 插件体跑的时候 fiber 还不是 `Active`，而 `GetService` 默认 `strict: true` **只接受已就绪的实现**。要断言"提供了什么"，得 `strict: false` |
| `Assert.Equal(1, plugin.Loads)` 读到 0 | 插件体在第一个 `Task.Yield()` 之后才跑，`InitAsync` 只等"fiber 建好"。少了一个 `await tree.AwaitAsync()`，这类断言会随调度时快慢而飘 |

第二个尤其值得记：它**上批是绿的**，这批因为时序变化就红了。绿过一次不代表不是竞态。
累计 §8 两次、§9 两次、B0.6 一次、§11 一次、这里两次。

### 判据对照

| # | 本条的相关性 | 状态 |
|---|---|---|
| ① | 自建行为测试 | ✅ 16 条：标签身份 5、真隔离 2、改声明搬迁 2、作用域身份 2、拦截 2、命名域回收 2、值域外 1 |
| ⑤ | 配置校验 | ✅ `isolate` 值域外输入不再静默降级（`C053`） |

新增差异 `C051`（`swap` 的对象身份）、`C052`（归属判定）、`C053`（`isolate` 值域外输入），
三条都是 `accepted` 且带测试落点。

### 下一批

`Loader` 服务本体（`index.ts` 211 行）与 `Group` 插件包装（`config/group.ts` 的 `Group` 类 17 行）。

三个内部事件（`internal/config` / `internal/update` / `internal/plugin`）本仓已经齐了，
所以这两个不是"没地基"，只差两块具体工作：

1. `Loader`：`provide('loader')` 的可用性判定（`await` 配置 + 未完成的加载任务）、
   `internal/config` 的插值（`C047` 会在这里第二次撞墙）、`internal/update` 的两条写回钩子、
   `internal/plugin` 的"自卸载 → 把配置行标成 `disabled: true` 并写回"。
2. `Group`：构造函数取 `ctx.fiber.entry.parent.tree`、`internal/update` 同步子节点、
   `[Service.init]` 里先发 disposer 再 `update(config)`。**这里会撞上本仓没有"异步插件体"**
   ——`PluginCallback` 是同步的，上游的 `await this.update(config)` 只能变成发起后不等，
   差异要单独登记。

---

## 13. B1 续：`Loader` 服务与 `Group` 包装（2026-10-23）

### 批次定义

上游两处：`vendor/loader/src/index.ts` 的 `class Loader`（211 行里除去树本体与 `isolate` 安装的那部分），
与 `config/group.ts` 的 `class Group`（17 行）。它们做的事是同一件：**把配置树接到框架上**。

树本身（`Entry` / `EntryTree` / `EntryGroup` / `diff` / `isolate`）在前三批里已经能跑，
但那时它是"一份能被显式调用的结构"。这一批补的是"运行中的插件动一下，配置树会不会跟着动"：

| 入口 | 谁在动 | 树该做什么 |
|---|---|---|
| `internal/plugin`（创建段） | 某一行被加载 | 把行上写的 `inject` 合并进 fiber |
| `internal/plugin`（卸载段） | 插件自己调 `ctx.Fiber.Dispose()` | 把那行标成 `disabled: true` 并落盘 |
| `internal/update`（写回） | 插件调 `ctx.Update(config)` | 新配置写回树与持久层 |
| `internal/update`（日志） | 同上 | 记一行 reload |
| `internal/update`（组内） | 组的配置行被改写 | 对齐子节点，不重启组自己 |
| `provide('loader', check)` | 依赖者读 loader | 按依赖者自己的 `{ await: true }` 决定是否就绪 |

四类入口的共同特征是**不做也不报错**：不做的话插件照跑，只有重启后才发现配置没变，
或者"禁用没生效"。

### 一、§12 末尾那条预判是错的

§12 结尾写的是：

> **这里会撞上本仓没有"异步插件体"** ——`PluginCallback` 是同步的，上游的 `await this.update(config)` 只能变成发起后不等。

错在把"插件入口是同步委托"推成了"表达不了先交清理再干活"。
`Effect.DeferredMany(IAsyncEnumerable<DisposableFn>)` 早就在那儿，`EffectHandle.CollectManyAsync`
与 `Fiber.StartEffectsAsync` 都把它 `await foreach` 到底，`Settled` 覆盖整段对齐。
`Group.Mount()` 就是 `yield` 一个 `Stop()` 再 `await UpdateAsync(_config)` —— 与上游
`async* [Service.init]` 一字不差地同序。

**真正需要小心的是别把两处"等"统一掉**：

- `Mount()` 里那次**必须等**（先登记清理，再建子节点）；
- `Watch()` 里接 `internal/update` 的钩子**必须不等**（`_ = UpdateAsync(...)`），
  这与上游 `ctx.on('internal/update', (config) => { this.update(config) })` 完全一致，
  上游那里也没 `await`。

写在 `C056` 里的教训是：这条差异的价值不在机制，而在这句"各有一处，不要统一"。

### 二、本批唯一的真 bug：判据方向写反了

`internal/plugin` 的卸载段要跳过"插件内部再挂的子插件"，上游判据：

```ts
if (fiber.parent.fiber?.entry === fiber.entry) return   // case 3
```

我第一版把它读成"跳过插件本体（那一行的根 fiber）"，在 `Loader.OnInternalPlugin` 里写了
`if (ReferenceEquals(fiber, entry.Fiber)) return`。**方向正好相反**，而且两条后果都不报错：

| 谁自卸载 | 上游 | 第一版本仓 |
|---|---|---|
| 插件本体（`ctx.Fiber.Dispose()`） | 标 `disabled: true` | **静默不标**——删了配置行，重启又回来 |
| 节点 ctx 上另挂的插件 | 标 `disabled: true` | 标了（碰巧对） |
| 插件内部再挂的孙级 | 跳过 | **也标了**——内部零件把用户整行关掉 |

之所以第一版"看起来像对"，是因为测试只覆盖了第二行那种情形，而它恰好两边都标。

正确判据在本仓有一个更省的形式：`EntryRegistry.Of(fiber.Parent)` 是**精确匹配**，
孙级的父 ctx 是插件 ctx、查不到 Entry 标记，于是 `entry is null` 已经退出。
`ReferenceEquals(fiber, entry.Fiber)` 这条额外守卫不但多余，而且有害，已删除（`C058`）。

**支撑它的前提必须写下来**：配置树驱动的重载只 reload、**不销毁 fiber**，
所以 `internal/plugin` 的卸载段只可能来自 `ctx.Fiber.Dispose()`。
少了这句，"跳过插件本体"看起来同样合理——这就是它骗过一遍的原因。

### 三、`internal/update` 的写回也有同一个方向错误

同一条误读被复制到 `OnUpdateWriteBack` 与 `OnUpdateLog` 上：

```csharp
if (entry is null || ReferenceEquals(fiber, entry.Fiber)) return next();   // 错
```

后果是**插件本体改自己的配置永远不落盘**——而这是最常见的一条路径
（用户点了开关、插件调 `ctx.Update(config)`）。同样因为测试用的是"另挂一个插件"而没有暴露。

修正后只留 `entry is null` 一个条件，因为精确匹配已经分开了孙级。

### 四、两处"隐式参数"变成了显式参数

这两条不是被迫降级，而是等价物：

1. **`Service.check` 的 `this.ctx` 是谁**（`C055`）。上游把服务值做成 traceable proxy，
   谁读就绑谁，于是 `check` 里的 `this.ctx` 是**依赖者**的上下文。
   本仓改成 `Provide(name, value, Func<Context, bool>?)`，依赖者上下文由 `Fiber.CheckImpl` 显式传入。
   **`loader` 的 `await` 语义全靠这个参数**：`{ loader: { await: true } }` 写在依赖者的 `inject` 里，
   落在依赖者自己的作用域链上，从树的上下文读永远读不到——第一版就是按树上下文算的，判据恒为真。

2. **"哪个 fiber 在更新"**（`C054`）。上游靠 `internal/listener` + traceable proxy 给回调绑 `this`。
   本仓的 `EventCallback` 只收参数、没有 `this`，于是在 `Waterfall` 里维护一个分发栈
   （`EventService.Dispatching`，`try/finally` 弹出），需要知道的钩子从栈上取；取不到就什么都不做
   ——错写一次配置比少写一次糟得多。

顺带记一条容易读漏的：**本 fiber 的私有钩子排在全局监听器之前**。上游非 global 钩子先跑，
所以 `Group` 接自己配置变更的那条（不调 `next`）能挡住后面的全局写回，
否则组里子行的配置会被当成组自己的写进磁盘。

### 五、刻意没做的两件

| 项 | 状态 | 理由 |
|---|---|---|
| `internal/config` 插值 | 缺口（`C059`） | 撞在 `C047` 上：`new Function` + `eval` 不可等价。连带"树载体保持字面"那个分支一起消失——它只在求值存在时才有意义 |
| 写回时的 `simplify` | 缺口（`C057`） | 依赖 schema 的 `simplify`（B0.5 未做）。现在原样写回：插件传什么写什么，不会擅自加键；但"插件传了带默认值的对象"时默认值会被持久化 |

两条都写成了"未闭合"，不是"已接受"。`Group` 的 `config` 只收已成形的 `EntryOptions`
是另一件事，那条是 `accepted`（`C060`）——代价是**本仓现在读不了配置文件里的组**，
YAML→`EntryOptions` 的映射归配置前端（B4）。

### 六、测试写错第七次：`bool?` 当成 `bool` 断

`Assert.False(entry.Options.Disabled)` 在"没被禁用"时报 `Expected: False, Actual: null`。
`EntryOptions.Disabled` 是 `bool?`：**没被写过就是 `null`**，只有用户或加载器明确关掉才是 `true`。
改成 `Assert.NotEqual(true, ...)`。

这条本身不是实现问题，但它暴露了一个断言习惯：断"某件事没发生"时，
不能用"字段等于默认值"，得用"字段不等于发生后的值"——`null` 与 `false` 在这里是两种意思。

### 七、判据对照

| # | 本条的相关性 | 状态 |
|---|---|---|
| ① | 自建行为测试 | ✅ 13 条：服务提供 1、可用性 2、定位 1、`inject` 合并 1、写回 2、自卸载 3、组 3 |
| ④ | 差异账 | ✅ 新增 `C054`–`C060`，5 条 `accepted`、2 条 `gap` |
| ⑤ | 配置校验 | 🟨 `simplify` 未做（`C057`），写回不做规范化还原 |

### 八、一处已知边界（未处理）

`EntryGroup.Remove` 里 `fiber.DisposeAsync()` 不 await，于是 `internal/plugin` 的卸载段
可能在 `Unlink` 之前跑，把那条**正在被移除**的配置标成 `disabled: true` 并触发一次写回。
上游顺序相同（`entry.fiber?.dispose()` 在 `unlink` 之前），所以这不是本仓的偏差；
但只要写回是同步的，那一刻 `Data` 里还有这条，就会留下一次"disabled 的残留写盘"。
文件树若是 debounce 写，实际看不到。**本批不改**，记在这里，等 B4 接真实持久层时再判。

### 九、下一批

`Dsh.Loader` 剩下的都是边角，可以先收工：

- `internal.ts`（144 行，Node ESM loader 探测，`C020` 已判不移植）
- `config/utils.ts`（32 行，`C047` **gap**）
- `Loader` 的 `baseUrl` 与 `showLog` 的日志通道（依赖 `Dsh.Infra` 的 logger 落地）

真正的下一步是 **`Dsh.Agent.Maf` 之外的 `B2`**：`Dsh.Config`（文件树 + YAML 前端）。
它同时是 `C060`（组读不了 YAML）与 `C047`/`C059`（`!!js`）的落点，
也是"配置能落盘"这件事从内存走到磁盘的唯一路径。`Loader.Write()` 现在是空实现，
就是等它。

---

## 14. B2 第一步：`Dsh.Config` 配置前端（2026-10-23）

### 批次定义

上游的配置前端不在 `vendor/loader` 里。`vendor/loader` 只有**抽象**的 `EntryTree`
（`abstract write()`，而 `Loader` 的实现是空的），真正落盘的那一半在
**`vendor/include`（343 行，`class Include extends EntryTree`）**。
这一点是开工时才确认的：§13 里写的"B2 = 文件树 + YAML 前端"方向对，
但位置写成了"从 loader 里找"，实际要从 include 里找。

切法：上游 343 行里 70 行是 `applyEntryPatches`（dsh 独有的 patch 语义），
其余是通用的文件读写。**先做独有的、再做通用的**——前者零依赖且最易错，后者要单独决定
依赖与 AOT 影响。于是本批落地三块：

| 块 | 上游 | 本仓 |
|---|---|---|
| patch 语义 | `applyEntryPatches`（70 行） | `PatchOptions` / `EntryPatcher` |
| 配置数据映射 | 不需要（结构化类型） | `EntryDocument` |
| YAML / JSON 方言 | `js-yaml` + `JSON_SCHEMA` + `!!js` | `YamlConfig` / `JsonConfig` |
| 文件树 | `class Include` | `EntryFileTree` |

### 一、YAML 走事件层，不走表示模型

这是本批最重要的技术判断，也是唯一一次"先写错再改对"。

第一版用 `YamlStream` / `YamlNode`（YamlDotNet 的表示模型），想着"纯数据树、AOT 安全"。
测试立刻抓到：**`0777` 读回来是 `777`**。原因是表示模型在装载时按默认 schema 把标量
**规范化**了——`on`/`yes` 变布尔、`0777` 变八进制数、日期变 `DateTime`，而且原文再也拿不回来。

那条 schema 正是上游用 `JSON_SCHEMA` 要关掉的东西。改成走 `Parser` 事件层之后，
`Scalar.Value` 是文件里的原文，类型解释只有一处（我们自己的 `ConvertScalar`）：

- 数字按 **JSON 语法逐字符扫**（ECMA-404）。不用 `double.TryParse`——
  它对 `0777`、`+1`、千分位、`Infinity` 的接受范围随文化与本仓 `InvariantGlobalization` 设置而变，
  而"配置文件读出来的类型取决于运行时设置"是最难查的一类 bug。
- 引号与块标量一律字符串（作者已经声明了这一点）。
- `!!js` 的 tag 优先于内容：`!!js null` 仍是表达式，不是 `null`。
- 锚点与别名按 YAML 语义**共享同一个对象**，不深拷贝。

副产品：事件层也是唯一能同时满足 `EnableTrimAnalyzer` + `EnableAotAnalyzer` 的用法。
`Serializer`/`Deserializer` 要运行时类型信息，剪裁后静默得到默认值对象，只在发布版复现。

### 二、引入 YamlDotNet（`C064`）

工程基线新增**唯一一个非测试依赖**。四选四：参考 A 用 15.1.2，C/D/E 用 18.1.0。
取 18.1.0，理由是"更贴合本仓基线"（同年、且用法相同），不是"谁更新"。

硬约束写进了 `Directory.Packages.props`：**只用事件层/表示模型，不用反射序列化器**。
实测在 Analyzer 全开下构建 **0 警告**，AOT 基线没破。

### 三、patch 语义里三个不显眼、错了也不报错的点

1. **入参永不被修改，但挡住它的不是 record。** 上游为此 `structuredClone(data)`。
   本仓的 `EntryOptions` 是不可变 record，改行只能产出新实例——但
   **往组列表里塞一行**仍然是就地改。只读 record 挡不住这个，所以列表本身还得显式复制。
   测试里专门用 `List<EntryOptions>` 当组的 config 来验这件事（用数组测等于什么都没测）。
2. **插入的行必须当场进索引。** 分层顺序是"bundle 层 → 用户层 → `--patch` 覆盖层"，
   后一层要能配置前一层插入的行。少了这一步，被插入的行是补丁不到的死角，而且不报错。
3. **`Slot` 必须持有"列表 + 下标"，不能只持有行。** 上游就地改对象，一个引用就够；
   本仓的 record 改一次换一个实例，父列表那份得跟着换——否则"补丁生效了"只体现在索引里，
   写回和后续补丁看到的还是旧行。

顺带修掉了上游的一个坑（本仓更严格，不是缺口）：上游把 `insert` 的元素直接 `push`，
而 `structuredClone` 只作用于 `data`，于是后续补丁会就地改到**补丁文件里的对象**上，
同一份补丁应用两次时第二次看到的是第一次改过的值。本仓插入时也复制。

### 四、配置行映射：未知键当场报错（`C062`）

上游不需要这一层（结构化类型，"形状对得上就算"）。本仓必须显式映射，于是每个键都要有处置。
**认不出的键直接抛 `FormatException`，并指出第几项、哪个键。**

判据是"两条路的代价不对称"：报错让一个本来就不支持的配置当场停下，用户看得到；
静默丢掉的是用户的数据——读进来没了、写回也没了，而配置"看起来生效了"（其它键都对了）。

代价写清楚：dsh 未来新增配置行字段时，本仓会直接加载失败而不是忽略。可接受，
因为忽略一个新字段往往意味着行为与书写者预期不同（比如新增 `enabled: false`，忽略了插件就跑起来了）。

### 五、`IFileSystem` 加两项（`C065`）

`ReplaceFileAsync`（rename 语义）与 `CanWriteAsync`（试写）。两处语义写进了接口注释：

- **禁止实现成"删目标再移动"**：中间有目标不存在的窗口，读到它的一方会走 `initial` 分支
  把文件重建——用户的配置就这样没了。
- `CanWriteAsync` 是"试一下"不是"查一下"：Windows 上没有 `access(W_OK)`，而判定错了的
  后果不对称（说可写但写不进去会报错，看得见；说不可写但实际可写会让整棵树永远不落盘，看不见）。

### 六、写合并：`setTimeout(fn, 0)` → pending 槽 + 单飞循环（`C066`）

C# 的 `Task` 调度没有"宏任务空转"这个概念，硬凑 `Delay(0)` 只会得到"看起来在合并、
实际每次都可能写"的代码。改成 pending 槽：`Write` 登记待写内容，已有 flush 在跑就直接返回；
flush 循环每轮取走槽里的值写一次，槽空退出。

代价写清楚：**调用方无法在 `Write` 返回时断言已经写完**，要等就必须 `FlushAsync`。
这不是能力缺失，是把隐含的等待变成可见的等待。合并语义不变（同一批同步改动只落盘一次）。

`StopAsync` 里是 **flush → `Root.Stop()` → flush**，两次夹一次，少掉前一次则卸载前挂着的改动会随树消失。

### 七、测试第八次写错：平台路径当成了同一个字符串

`/cfg/dsh.yaml` 在 Windows 上**是**根相对路径（`Path.IsPathRooted` 为真），树那边会补成
`E:/cfg/dsh.yaml`，而假文件系统里存的是原来那个字符串。两边看起来"同名"，实际是两个键，
症状是"文件明明写了却说找不到"。用 `GetFullPath` 一次定形。

累计 §8 两次、§9 两次、B0.6 一次、§11 一次、§12 两次、§13 一次、这里一次。

顺带一条同类的：**断言"加载失败"不能用 `PendingTask`**。fiber 把错误记在 `_error` 里，
只有 `Fiber.AwaitAsync()` 会重新抛；`PendingTask` 是一个已正常完成的任务。
这两条测试第一版都是绿的（因为"什么都没加载"同样不抛），改成 `Record.ExceptionAsync` +
`Fiber.AwaitAsync()` 之后才真的在测东西。

### 八、刻意没做的

| 项 | 状态 | 理由 |
|---|---|---|
| 模块型配置（`.js`/`.mjs`） | 缺口（`C067`） | 上游 `await import(filename)` 那一分支：本质是"用任意 JS 模块当配置"。与 `C020` 同源，本仓整体不移植 |
| `internal/config` 插值 | 缺口（`C059`，§13 已记） | 文件树是"树载体"，恰好不需要它；但这是巧合，不是闭合 |
| 写回时的 `simplify` | 缺口（`C057`，§13 已记） | 依赖 schema 的 `simplify` |
| `Include` 的 `refresh()` 自动触发 | 未接 | 上游靠外部（文件监听/命令）调；本仓暴露 `RefreshAsync()` 由宿主决定 |

### 九、判据对照

| # | 本条的相关性 | 状态 |
|---|---|---|
| ① | 自建行为测试 | ✅ 58 条：patch 语义 21、YAML 14、配置行映射 10、文件树 13 |
| ④ | 差异账 | ✅ 新增 `C061`–`C067`，6 条 `accepted`、1 条 `gap` |
| ⑤ | 配置校验 | ✅ YAML 的类型推断显式关掉，配置行未知键当场报错 |

### 十、下一批

`Dsh.Config` 的二步，按"哪个缺口最堵路"排：

1. **`Dsh.Agent.Maf`（B3.5 的前半）**：MAF 基线 1.23.0 一直没落地，而判据 ⑦（架构护栏）
   与 ⑧（线路级回放）都等它。这是 T 批留下的最大空档。
2. **`Loader` 的 `baseUrl`**：上游 `Loader` 构造里 `if (config.baseUrl) ctx.baseUrl = ...`，
   本仓 `Context.BaseUrl` 已加但 `Loader` 没读它。小活，但少了它"配置文件引配置文件"这条
   相对路径链是断的。
3. **`internal.ts`（144 行）与 `config/utils.ts`（32 行）**：前者 `C020` 不移植，
   后者是 `C047` 的 gap。都不做，但要在台账里由 `gap` 明确钩住，不留"以为做了"的空间。

`Dsh.Config` 真正闭合要等 `C047`（`!!js` 求值）。在那之前，配置里写表达式会得到
一个 `JsExpression` 值——可比较、可写回、不可求值。

---

## 15. B1 第一步：`Dsh.Ai` 词表与装配（2026-10-23）

### 先纠正上一批写下的"下一步"

§14 末尾写的下一步是"`Dsh.Agent.Maf`（B3.5 前半）"，理由是判据 ⑦⑧ 都等它。
**那条排错了，而且排错的方式值得记下来**：它不是"判断失误"，而是把两件事混成一件。

1. 路线图第 2 节明写 **B3.5 的进入条件是 B3**，而 B3 的进入条件是 B2，B2 的进入条件是 B1。
   跳批的代价表里写着"没有 B2 就做 B3，恢复语义无从验证"。
2. `Dsh.Agent.Maf` 是**外壳**。它内部要执行"dsh 回合"，而回合、流事件、消息词汇全都不存在。
   现在做出来会是一个把调用转给空气的适配器——能编译、能装饰、能通过"能被 `AIAgentBuilder` 识别"
   这类形式判据，然后一行行为都验不了。
3. 判据 ⑦（架构护栏）与 ⑧（线路级回放）确实还没闭，但它们缺的不是 MAF：
   ⑦ 要的是 `Dsh.Architecture.Tests` 与**至少一个 MAF 引用点**同时存在才有意义；
   ⑧ 要的是 `IChatClient` 边界上的**真实线路形状**，那是 `Dsh.Ai` 与 `Dsh.Ai.DeepSeek` 的事。

所以真正的下一步是**路线图的 B1：LLM 适配与流**（上游 `llm` 4,088 + `llm-deepseek` 4,008
+ `llm-retry` + `token-meter`，共 8,943 行）。本批是它的第一段。

### 批次切片

上游 `packages/llm/llm` 4,088 行里，只有一半是"词汇与算法"，另一半是"运行时"。
切片判据选的是**"有没有 I/O 与 cordis 依赖"**，不是"文件大小"：

| 块 | 上游 | 本批 |
|---|---|---|
| 标识 | `brand.ts` | `Ids.cs` |
| 内容块 / 消息 / chunk 词表 | `types.ts` / `message.ts` | `ContentBlocks.cs` / `Messages.cs` / `StreamChunks.cs` |
| **装配算法** | `assembler.ts` | `BlockAssembler.cs` |
| 紧凑记录写侧与读侧 | `assistant-stream.ts` | `AssistantStream.cs` |
| 失败归一化与错误分类 | `error.ts` / `adapter-failure.ts` | `Errors.cs` / `AdapterFailure.cs` |
| 请求投影 | `content.ts` | `ContentProjections.cs` |
| 凭据判定 / 归属头 | `api-key.ts` / `attribution.ts` | `ApiKey.cs` / `Attribution.cs` |
| 附件引用形状 | `@deepseek-ai/dsh-attachment` 的两个接口 | `Attachments.cs` |

**刻意不在本批**：

- `index.ts` 的 `LlmRuntime`（1,218 行）：适配器注册表 + `TypertRemoteService` RPC +
  `llm/stream` waterfall。它要 cordis 的 waterfall 与 `AbortSignal → CancellationToken`
  的换算，属于 B1.2。
- `retry-policy.ts`（195 行）：依赖 schemastery，归 B1.3 与 `Dsh.Ai.Retry` 一起。
- `call-config.ts`（96 行）：**唯一消费者是 B1.2 的 `adapterStream`**。`callConfigEquals`
  本身是纯函数，但没有调用方就是没有行为可断言，写了只能自证。
- `GenerateOptions`：同上，消费者是 `LlmAdapter` 与运行时。
- `ContextForm` / `boundContextSummary`：消费者是 B3 的通知消息。

`Dsh.Ai` 因此是**零依赖项目**。上游这一层依赖 `dsh-brand` / `dsh-util-values` / `dsh-attachment`
三个包，本仓分别收敛成 `Ids.cs`、记录自身的不可变性、`Attachments.cs`——没有一个是
"为了对齐 import 表"而加的。

### 一、装配器：唯一一处"把 chunk 拼成消息"

`BlockAssembler` 是上游注释里点名的"单一权威装配算法"。本仓逐条照抄了五条判据，
其中三条不显眼但都是契约：

1. **缺省 `finish` 是 `stop` 不是 `error`。** 一个只发 delta 不发 `finish` 的适配器仍然
   是成功的调用；缺省成 `error` 会让循环判失败并重试——而它其实已经成功。
2. **`block-end` 携带的块是权威。** 装配不再从 `blockType` 重新装配，因为那个块已经是
   结果了。同理"先关者胜"：重复关闭被忽略，否则流式输出与最终装配块会不一致。
3. **兜底 id 只有一条可达路径。** `call-{index}` 只在"声明了 tool-call 块却一条 delta 都没发"
   时才用得上。我第一版的测试用"空 id 的 delta"去造这个场景，**测错了**：
   上游写的是 `partial.toolCallId ?? fallback`，空串不会触发兜底。这条误判很危险，
   因为"顺手修正成'空就用 index'"会让本应被判为坏流的输入看起来正常，
   而结果挂错的调用永远查不出来。现在两条路径各有一个测试。

**截断纪律的落点在装配器而不是循环**：`finish.kind === 'max-tokens'` 时，
装配器**丢弃全部工具调用块**，块列表与重放元数据从**同一次**判定派生。
分成两处各算一次，早晚会在"截断 + 有逐块元数据"这个组合上错位。

`InterruptedBlocks()` 的判据是 `block.text.trim() !== ''`。本仓写成
"存在非 JS 空白字符"——两者等价，但前提是空白集合用 **JS 的那一套**。
见下一节。

### 二、JS 的空白集合与 `JSON.stringify`

`JsText` 里三个语义，各自都只有一个正确集合，写两遍必然分叉：

- `IsWhitespace`：与 .NET `char.IsWhiteSpace` 在四个字符上分歧，且方向相反。
  JS 认为 `U+FEFF`（BOM）是空白而 .NET 不认；.NET 认为 `U+0085`（NEL）与
  `U+001C`–`U+001F` 是空白而 JS 不认。于是"一段只有 BOM 的文本算不算有内容"这个问题，
  两个实现给出相反答案——**而它决定的正是"这条流算不算产出了可见内容"**。
  两条测试各钉一个方向。
- `Quote`：复刻 `JSON.stringify(string)`。**不能用 `JsonSerializer.Serialize(string)`**——
  默认编码器会额外转义非 ASCII、`<`、`>`、`&`、`'`、`U+2028`、`U+2029`。
  而这里的产物是模型读到的文本（`File "notes.md" (12 bytes, sha256:…)`），
  多一个 `\u003C` 就是模型看到一个转义序列而不是一个字符。
- `Slice`：`String.prototype.slice` 越界不抛。`string.Substring` 会抛，
  而"附件 id 长度不合规"不该让整条消息渲染失败。

**技术债（本轮明确记下，不留在脑子里）**：`test/Dsh.TestSupport/Normalization/JsText.cs`
里有一份面向归一化的同族实现。测试侧的实现不能作为生产实现的依赖方向，所以现在两份都在。
等 B2 的会话日志与 B4 的 CLI 也需要 `trim`/`split`/`quote` 时，应当把这一份提升到
`Dsh.Cosmokit` 并让 `Dsh.TestSupport` 改为引用它。**B2 开工第一件事就是做这个提升**，
否则两套空白集合在日志写出与日志归一化之间分叉，症状是"同一份日志写出来和读回去不一样"。

### 三、`AssistantStreamAccumulator`：压缩记录必须无损

压缩把"同类型、同下标、时间连续"的 delta 合成一条带 `dt[]` 的记录。四条判据：

1. **只有与紧邻的上一条同类型同下标才并入**，不是按下标分组。中间插一条 reasoning
   就断成三段——这是契约，不是实现细节。
2. **空 id 或空 name 的 `tool-call-delta` 一律落成原始 chunk。** 压缩记录把 id/name
   提升成段级字段；一条空 id 的 delta 一旦并进任何一段，**整段的 id 就错了**。
   注意判据是**严格等于空串**，"没带 name"不会落进这一支。
3. **name 的"有无"必须一致才合并。** 上游比的是
   `Object.hasOwn(previous,'name') === Object.hasOwn(chunk,'name')` 再比值。
   本仓用 `Name is not null` 表达前者——两者严格等价，因为空 name 已经在第 2 条被拦掉了。
   少了这条，一条带名字的 delta 后跟一条不带的，两段会被错误合并，
   而合并后的段名取决于谁先来——纯属巧合。
4. **`dt` 只记第 2 个及以后的成员间隔**，所以 `dt.Length == members.Length - 1` 恒成立。
   校验这一条不是"更严格"，而是因为不自洽意味着日志已经坏了。

写侧用两个可变的内部子类（`MutableRun` / `MutableRaw`），`ToRecord()` 是唯一出口。
分两个子类比"一个带可空 `Raw` 字段的类"安全：后者会让"这是压缩段吗"变成一次可空判断，
而任何一处判错都会静默产出空的成员数组。

### 四、请求投影：位置、引用与不变的列表

`content.ts` 三处投影（文件→文本、已卸载图片→文本、纯文本模型的图片→文本）都遵守
同一条纪律：**替换保持位置，无变化时返回原列表引用**。

返回原引用不是优化而是契约：调用方靠"列表换没换"决定要不要复制消息，
而"消息换没换"决定请求是否需要重建。每处替换都新建列表会让
`ProjectToolUpdates` 的 unchanged 判定永远为假，于是每条请求都被重建——
行为相同、代价是每轮多分配一份历史，而且永远不会有人发现。

`ProjectToolUpdates` 的两条易漏分支：

- **显式延迟的基线工具要等它的第一次新增才可用。** `deferLoading` 的工具在基线里就存在，
  但"生效"要等一条 `tool-addition`。上游用 `offered` 集合把这两件事分开，
  只判 `declarations.ContainsKey` 会把所有已有声明都当成"已可用"，于是激活块全被丢掉。
- **不支持更新的路由要剥掉 `deferLoading`。** 那种路由没有"延迟加载"的通道，
  留着标记等于把工具声明成一个模型永远看不到的东西。

`RequiredImageOffload` 里有一处**刻意的不对称**：量子为 1 时用 `>=`、大于 1 时用 `>`
判断字节目标是否达成，且"按最旧优先移除"。逐字照抄——它决定了卸载几张，
而卸载是持久化决策，必须是确定性的。

### 五、被测试抓出来的五个实现错误

本批 181 条测试，第一轮 5 条红，归到 3 个根因。全部是**实现错，测试对**（这次没有反过来）：

| 症状 | 根因 |
|---|---|
| `sha256:` 前缀消失，`(12 bytes, 01234567)`（3 条测试同因） | 我把 `slice(7,15)` 的结果当成完整摘要，忘了上游在每处调用点各写了一次 `sha256:` 字面量 |
| 聚合异常渲染成 `…[a; b]: a`（1 条） | `AggregateException.InnerException` **定义上就是** `InnerExceptions[0]`，不是独立的 cause；JS 的 `AggregateError` 不传 `options.cause` 时没有 cause。照抄会把第一个成员重复一遍 |
| 兜底 id 测不出来（1 条，见第一节第 3 条） | 测试造的场景不可达 |

第三条是这批里最值得记的：**"测试写错"和"实现对"混在一起时，两边都不会告诉你哪边错**。
这次的判据是"上游那一行到底写的是什么"，不是"哪个结果看起来更合理"。

### 六、`C068`–`C072`

| 编号 | 内容 |
|---|---|
| `C068` | 附件引用落在 `Dsh.Ai`，不新建 `Dsh.Attachment`。判据是"有没有第二个消费者"：`AttachmentStore` 出现时再搬 |
| `C069` | JS 的安全整数 / `own` 属性 / `lastTime` 判据在本仓无对应物；另认一处**能力退化**：`LastChunk<T>` 的"排除 delta 类型"约束 C# 表达不了，传 delta 恒返回 `null` |
| `C070` | `User-Agent` 版本号改取程序集元数据（`package.json` → `AssemblyInformationalVersion`，剥掉 `+` 后的构建元数据）。**已接受**：影响出站身份不影响行为，伪造上游版本号更糟 |
| `C071` | `RequestMessage` 联合 → `IRequestMessage` 接口；`tool?: never` 字段**不写**（"不可能有值"在 C# 里就是"没有这个字段"） |
| `C072` | 图片媒体类型 字符串联合 → 枚举 + 显式 wire 映射。枚举让"新增取值忘给扩展名"由编译器抓，字符串做不到 |

### 七、判据对照

B1 的退出判据（路线图第 2 节）与本批的关系：

| 判据 | 状态 |
|---|---|
| ① 零凭据跑通一次完整模型流 | ⬜ 等 B1.2（回放 `IChatClient` 已由 T 批提供，缺运行时接线） |
| ② 文本/reasoning/工具调用三类流与语料一致 | 🟨 **装配侧成立**：三类块、截断丢工具、顺序、中断收尾各有断言；语料逐字节比对等 B1.2 |
| ③ 截断的半个工具调用不执行、全部返回错误 | ✅ **装配侧已闭**（`Blocks_WhenMaxTokensTruncates_ShouldDropEveryToolCall`）；"零执行"的执行侧归 B3 |
| ④ DeepSeek wire 形状 | ⬜ 等 B1.3 |
| ⑤ `IChatClient` 不丢 `Partial` 快照 | ⬜ 等 B1.2。**注意**：本批的 `StreamChunk` **不含 `Partial` 快照字段**，因为上游 `llm` 的 `StreamChunk` 也没有——`Partial` 是 `agent-loop` 那一层的概念。判据 ⑤ 真正要证明的是"跨 `IChatClient` 边界时快照能重建"，重建算法就是 `BlockAssembler` |

### 八、刻意的技术债（按"什么时候必须还"排序）

1. **`JsText` 两份**（`Dsh.Ai` 与 `Dsh.TestSupport`）。B2 开工第一件事：提升到 `Dsh.Cosmokit`，
   `Dsh.TestSupport` 改为引用。
2. **压缩记录的展开有两份实现**：`AssistantStreams.Expand`（类型层）与
   `AssistantStreamExpander.Expand`（`JsonValue` 层）。前者是工作路径，后者是**持久边界的校验路径**
   （上游注释正是这么分工的）。现在没有测试钉住"两者对同一份语料给出一致结果"——
   B2 必须补这条对照测试，否则序列化与反序列化会各自正确地漂移。
3. 本批没有 JSON 序列化。`Type`/`Kind` 这些判别字符串已经在类型里，但**线上拼写**
   （字段顺序、缺席省略、`dt` 数组）归 B2 的会话日志。

### 九、下一批

仍按"哪个缺口最堵路"排：

1. **B1.2 `LlmRuntime` + `DshChatClient`**：适配器注册表、`llm/stream` waterfall、
   `prepareCall` / `resolveModelInfo`、`adapterStream` 的失败归一化边界，
   以及把 `Dsh.Ai` 的 `IAsyncEnumerable<StreamChunk>` 包成 `IChatClient`。
   判据 ①⑤ 都落在这里。
2. **B1.3 `Dsh.Ai.DeepSeek`**：serialize / translate / SSE / `max_tokens` 字段选择 /
   出站头集合。判据 ④ 落在这里，也是 `N001`（凭据逐请求绑定）与 `N010`
   （provider 词汇不外溢）的落点。
3. **`Dsh.Ai.Retry`**：`retry-policy.ts` 的解析与三处量子校验（重试上限、退避上下界、
   `retryableCodes` 非空且不重复）。

**不建议**在没有 ①②⑤ 证据的情况下开 `Dsh.Agent.Maf`。它现在能做出来的只是一个空壳，
而空壳通过形式判据之后，最难的那条验收（"套上 MAF 外壳没有改变任何行为"）
会因为"没有行为可比"而无法执行——那比没做更糟。

## 16. B1.2：`Dsh.Llm` 服务运行时（2026-10-23）

### 一、切在哪、为什么切在

§15 把上游 `packages/llm/llm` 按"有没有 I/O 与 cordis 依赖"切了一半，`LlmRuntime`
（`index.ts` 1,218 行）留给本批。本批做了它的**进程内那一半**，并按同一条判据继续分家：

| 块 | 上游 | 落点 |
|---|---|---|
| 模型 / 目录 / 发现 / 计价 / 请求形状 | `types.ts` 的其余部分 | `Dsh.Ai`（续） |
| 调用配置与 `callConfigEquals` | `call-config.ts` | `Dsh.Ai` 的 `CallConfig.cs` |
| 重试策略的解析 | `retry-policy.ts` 的 `resolveRetryPolicy` | `Dsh.Ai` 的 `RetryPolicy.cs` |
| 适配器抽象 | `index.ts` 的 `LlmAdapter` | `Dsh.Ai` 的 `LlmAdapter.cs` |
| **注册表 / 目录 / 发现 / 解析 / 投影 / 失败边界 / waterfall** | `index.ts` 的 `LlmRuntime` | `Dsh.Llm`（新工程） |

`Dsh.Ai` 仍然是**零项目依赖**，而且这条边界现在有了具体收益：`LlmAdapter` 在 `Dsh.Ai` 里，
于是 B1.3 的 DeepSeek 适配器只引 `Dsh.Ai` 就够——**唯一该对 provider 说话的那层，
它的依赖面里没有 cordis**。

`ctx.effect` / `ctx.waterfall` / `ctx.provide` / `ctx.logger` 这四样是 `LlmRuntime` 的全部
框架依赖，而它们恰好只服务四件互不相干的事：注册随 fiber 卸载、`llm/stream` 拦截、
服务注入、非否决通知的日志。四条都能一句话说清，这是这片代码该有多大的判据。

体量：`src/Dsh.Llm` 4 文件 1,401 行（`LlmRuntime.cs` 独占 1,130），`src/Dsh.Ai` 补 7 文件
1,101 行；测试 `test/Dsh.Llm.Tests` 6 文件 1,957 行 / 96 条，`test/Dsh.Ai.Tests` 补两文件 35 条。

**刻意不在本批**：`@Remote` RPC 表面（`C081`）、`DshChatClient`（`IChatClient` 桥）、
文件读路径的真实解析（`C083`）。

### 二、注册表：全或是唯一可接受的原子性

`RegisterAdapter` 与 `RegisterConfigurableProviders` 都先**整体校验**再写表。
这不是"防御性编程"，而是**失败时用户拿不到可清理的句柄**：

> 一个五条路由的适配器在第三条上失败，如果边校验边写，注册表里会留下前两条；
> 调用方看到的是一句"注册失败"，它没有任何手段知道要清理哪两条。

同理 `Replace` 是"交换"而不是"先删后加"：先删后加在候选被拒时会留下空表，
而空表意味着期间到达的每一次调用都是 `NO_ADAPTER`。

两个容易写错的细节：

1. **"已释放"不能靠"还持有几条路由"来表达。** `Replace([])` 合法地留下一个
   *活着但零路由* 的注册，两者在路由集合上长得一模一样。所以有独立的
   `released` / `disposed` 标志，并在 `Dispose` 之后让 `Replace` 抛
   `REGISTRATION_DISPOSED`——否则这条路径会泄漏它注册的一切（effect 的清理已经跑过，
   之后再放进表里的东西没人负责撤下）。
2. **路由顺序是契约。** 上游 `Map` 保持插入顺序，而 `ListProviders` 的文档写的是
   "in registration order"。本仓用 `OrderedDictionary` 而不是 `Dictionary`
   （后者的枚举顺序没有保证），并配了一个 `Set` 辅助：键存在就**原位替换**
   （保持位置）、不存在才追加——这正是 JS `Map.set` 的语义。

### 三、失败边界：三段失败，一个出口

`adapterStream` 要收敛三段失败：**适配器选择**（没有适配器 / 准备阶段抛）、
**dispatch 构造**（`stream()` 当场抛）、**迭代**（`MoveNext` 抛）。
三段都变成一个终态 `error` 或 `aborted` 的 finish chunk；而**中间件、嵌套调用、
清理与消费方的失败照常抛出**。

分界线是"provider 那边出事了"还是"我们自己写错了"。

实现这条的难点不是捕获，而是**别把 `yield` 放进被捕获的那段 `try` 里**：

```csharp
// 错法（C# 里还编译不过，但换个语言就会写成这样）：
try { ... yield return item; }
catch { yield return failure; }   // 消费方在 yield 之后的抛错被吞成"适配器失败"
```

一旦混在一起，真正的 bug 会变成一个看起来很正常的错误 finish。所以本仓的循环写成
"内层 try 只包 `MoveNextAsync`，`yield return item` 在内层 try 之外、外层 try 之内"：

- 内层 catch 只接适配器的迭代失败 → 转成 chunk；
- 外层 try/finally 只负责"没跑完就收掉内层枚举器"；
- 消费方的失败从 `yield return` 那一行恢复进来，一路抛出。

**枚举器拿 `CancellationToken.None`，不拿 `options.Signal`。** 上游的 `AsyncIterable`
根本没有"迭代时传令牌"这个概念，取消由适配器自己从 `options.signal` 上读。
顺手把 signal 传进去会额外得到一条上游没有的取消通道：适配器没处理 signal 时，
取消会以枚举器抛 `OperationCanceledException` 的形式出现，于是"流自己结束"
被改写成"被取消"——而 `aborted` 与 `stop` 在下游是两个完全不同的结局。

**跑完的路径不释放枚举器。** 上游 `if (!completed) iterator.return?.()`；
C# 的异步迭代器在 `MoveNextAsync` 返回 `false` 之前已经把自己的 `finally` 跑完了，
再 `DisposeAsync` 一次是多余的（虽然后者更"安全"，但"多一次清理"在适配器那里
可能意味着多一次 `AbortController.abort()` 与一条多余的网络日志）。

### 四、校验即契约：八个拒绝与两处顺序

`normalizeModelInfo` 的每一个拒绝都能指到一个**会上线出事的错法**：

| 拒绝 | 出什么事 |
|---|---|
| `INVALID_MODEL_INFO`（身份不匹配） | 把 A 模型的能力用到 B 模型上 |
| `INVALID_MODEL_CONTEXT`（窗口非正） | 压缩永远不触发，直到撞上 provider 的硬上限 |
| `INVALID_MODEL_MAX_TOKENS`（默认上限非正） | 请求带着 `max_tokens: 0` 出门 |
| `INVALID_MODEL_REASONING`（空集合 / 重复 / 未知默认） | 调用方永远选不到那个默认档 |
| `INVALID_CATALOG`（目录项身份不合 / 重复 id） | 选择器里两个条目指向同一个模型 |

两处**顺序**也是契约：

- `resolveCallWithInfo` 里**先**补 `maxTokens`、**再**处理推理强度。反过来的话，
  `configure` 回调里判断"调用方有没有给 maxTokens"时看到的已经是补过的值，
  于是"这是适配器默认"这条信息丢了——而那正是 `LlmCallConfigAdapterDefaults` 存在的理由。
- `RetryPolicies.Resolve` 里先 `maxRetries`，再 `retryableCodes` 的三种错
  （空集 / 有空串 / 有重复），最后 `backoff`。用户改一次配置只会看到第一个错，
  顺序错了会把人指向不对的那一行。

`UnsupportedReasoningEffort` **不夹逼、不改名**。把 `max` 悄悄降成 `high`
会让用户以为自己正在用更强的档位。

### 五、投影与重放状态：引用保持、按实例判定

`adapterStream` 里的三处投影（文件→文本、纯文本路由的图片→文本、工具更新）全部
复用 `Dsh.Ai` 的 `ContentProjections`——包括那条"无变化时返回原列表引用"的纪律。
运行时只多做一件事：**只有引用真的变了才重建请求**。

`forAdapter` 剥重放状态的判据是**适配器实例**而不是 provider 名：

```csharp
_adapters.TryGetValue(provider, out var owner) && ReferenceEquals(owner.Adapter, adapter)
```

因为重放元数据是实例私有的。同一家 provider 被两个适配器实例服务（一次热重载就会
这样）时，按名字判会把它发给另一个实例，而两家的字段名往往真的撞。

**这里踩到一个本仓特有的坑：`Message.Source` 不能 `with`。** 上游写
`{ ...message, source: {...} }` 造新对象；本仓的 `Source` 是从构造函数带进来的
`Origin` 派生出来的只读属性，`with` 赋不进去。只能走构造函数重建：

```csharp
new AssistantMessage(assistant.Id, assistant.Content, source with { ReplayState = null })
```

内容块列表照旧共享（上游的 spread 也不深拷它）。这条写进注释了，因为它的症状是
**编译错误**——比静默出错好，但会让人误以为"这条路走不通"。

### 六、`EmitContained`：非否决通知

上游的 `emitAdaptersUpdated` 绕开 `ctx.emit`，直接取监听器数组自己逐个 try/catch，
因为 cordis 的 `emit` 是 `Array.map`：**第一个监听器同步抛出，后面的根本不会跑**。
而 provider 拓扑通知是非否决的——它描述一件已经发生的事（路由已经写进表了），
观察者失败不能让提交回退，也不能让别的观察者收不到。

本仓 B0 把 `dispatch` 做成了 private，于是这一批补了一个公开的
`EventService.EmitContained`（`C084`）。**这是补回上游本来就公开的能力，不是发明新 API。**
它比既有的 `EmitSwallowingErrors` 多做一件必要的事：把监听器返回的 `Task` 的失败
也接住（`ContinueWith(OnlyOnFaulted)`），否则那条失败会变成"未观察的异常"——
既没进日志，也不会让任何测试变红。

两条测试钉住它：同步抛出之后**提交仍然成立且第二个监听器照跑**；异步拒绝同样被接住。

### 七、判据对照

| 判据 | 状态 |
|---|---|
| ① 零凭据跑通一次完整模型流 | ✅ **已闭**。`EndToEndStreamTests.FullStream_ShouldAssembleACompleteMessageWithoutAnyCredential`：注册 → prepareCall（默认值物化）→ waterfall → 投影 → dispatch → 失败边界 → 装配 → 助手消息，全程不发请求、不读环境变量 |
| ② 文本/reasoning/工具调用三类流与语料一致 | 🟨 加强。三类块 + usage + replay 穿过运行时后仍装配出同样的块；**逐字节语料比对等 B1.3** |
| ③ 截断的半个工具调用不执行 | ✅ 沿用 §15 的装配侧结论；执行侧归 B3 |
| ④ DeepSeek wire 形状 | ⬜ 等 B1.3 |
| ⑤ `IChatClient` 不丢 `Partial` 快照 | 🟨 **本层能证的部分已证**：上游的 `Partial` 是 `agent-loop` 那层的概念，本层 `StreamChunk` 不含它；这一层要保证的是"跨过运行时之后 chunk 序列仍足以重建同样的块"，对照测试见 `FullStream_ShouldReconstructTheSameBlocksAsTheRawChunks`。`IChatClient` 那一半等 `DshChatClient` |

### 八、`C073`–`C084`

| 编号 | 内容 | 状态 |
|---|---|---|
| `C073` | 单包 `dsh-llm` 拆成 `Dsh.Ai`（零依赖）+ `Dsh.Llm`（cordis） | accepted |
| `C074` | 判别字段字符串联合 → 枚举，连带"非法取值"校验路径消失 | accepted，**B4 必须显式拒绝未知字符串** |
| `C075` | `deepFreeze` 运行时冻结 → 记录 + `init`；嵌套集合的可变性防不住 | accepted，代价明确 |
| `C076` | `SessionId` 名义类型 → 裸 `string`（会话层落地时对齐） | accepted |
| `C077` | 重试策略判别联合 → 抽象记录 + `Mode` | accepted |
| `C078` | 重试策略的未知键校验上移到配置边界 | accepted，B4 落点 |
| `C079` | `ResolvedRetryPolicy` 扁平继承 → 组合 `Backoff` | accepted |
| `C080` | 注册句柄：可调用函数 + 属性 → 类 + `Dispose`/`Replace` | accepted |
| `C081` | **没有 RPC 表面**（`@Remote` / `TypertRemoteService` 未移植） | accepted，**能力缺口** |
| `C082` | 运行时错误码集中为 `LlmServiceErrorCodes` | accepted（只为断言可引用） |
| `C083` | **文件读路径解析未接**（缺 `Dsh.Attachment` / `Dsh.Fs`） | **gap** |
| `C084` | Cordis 补回 `EmitContained` | accepted（补上游公开能力） |

台账此时 **117 条**（110 accepted / 7 gap）。

### 九、被测试抓出来的错误（这次是反过来的）

本批 96 条新测试 + 35 条 `Dsh.Ai` 新测试，**第一次跑就全绿**。这与前九次
"测试错、实现对"形成对照，而原因值得记下来：这一批是**先读上游、再写实现、最后写测试**，
断言是照着读过的那几行写的，不是照直觉写的。

不过写测试时当场改掉了四处**测试自己的错**：

1. 一条断言写成 `Assert.NotNull(prepared.Context is null ? new object() : null)`——
   无意义的三元，真正想说的是 `Assert.Null`。
2. 一条测试里留了个 `args0(fixture) => null` 的空壳辅助，会让"waterfall 收到同一个对象"
   永远成立（`Assert.Same(request, null)` 之前先赋成 null）。改成真在监听器里捕获。
3. 一条 `[Theory]` 的两个用例里有一个的输入恰好等于默认值，期望"不等"必然失败。
4. `Assert.Equal(marked, lookalike)` 想证"记录值相等所以不能用它判身份"，
   但 `Messages` 是列表字段、默认记录相等性比引用，两个 `[]` 不相等——
   **前提就是假的**。改成先让两条请求共享同一个空数组证明 `==` 成立，再证标记仍能分开它们。

第 4 条是这批里最值得记的：**"我想证明的那件事"和"代码实际表达的命题"不是一回事**，
而测试全绿会把两者混成一件。

### 十、技术债

1. **`JsText` 两份**（`Dsh.Ai` 与 `Dsh.TestSupport`）——上一批就记了，仍在。
   `Dsh.Llm` 没有新增第三份（它复用 `Dsh.Ai` 的投影），这条债没变大。
2. **压缩记录展开两份**（`AssistantStreams.Expand` 与 `AssistantStreamExpander.Expand`）——
   仍缺对照测试。
3. **`EmitContained` 没有 `Dsh.Cordis` 自己的测试**：行为由 `Dsh.Llm` 的两条测试覆盖，
   但它是 cordis 的公开 API，测试应该在 cordis 那边。下一批顺手补。
4. **`C083` 的文件读路径**：接的时候要同时给出"有路径/无路径"两种组装体的对照测试。

### 十一、下一批

1. **B1.2b `DshChatClient`**：把 `IAsyncEnumerable<StreamChunk>` 包成 `IChatClient`。
   判据 ⑤ 的另一半落在这里。**单独一个工程**（`Dsh.Ai.ChatClient`），
   因为它是全仓除 `Dsh.Agent.Maf` 之外唯一该出现 `Microsoft.Extensions.AI` 类型的地方——
   这条边界必须由项目引用而不是命名空间约定来保证。
2. **B1.3 `Dsh.Ai.DeepSeek`**：serialize / translate / SSE / `max_tokens` 选择 /
   出站头集合。判据 ④，`N001`（凭据逐请求绑定）与 `N010`（provider 词汇不外溢）的落点。
   有了本批的 `LlmAdapter` 与失败边界，适配器可以只关心"怎么把 chunk 吐出来"。
3. **`Dsh.Ai.Retry`**：`retry-policy.ts` 里**执行**那一半（策略已在本批解析完）。
   它挂在 loop 的"失败步骤"扩展点上，所以实际排在 B3 之后；但退避计算是纯函数，
   可以先做。

---

## 17. B1.2b：`Dsh.Ai.ChatClient`（dsh 路由的 `IChatClient` 投影）

**范围**：`src/Dsh.Ai.ChatClient` 6 文件 1,308 行；`test/Dsh.Ai.ChatClient.Tests` 6 文件 1,601 行 / **96 条**。
差异 `C085`–`C090`，台账 **123 条**（116 accepted / 7 gap）。全仓 **843 条全绿**。

### 一、切在哪，以及方向

上游 dsh 是 TypeScript，**没有** `Microsoft.Extensions.AI`，也就没有任何"把 dsh 路由投影成
`IChatClient`"的东西；参考 E 的 `AgentChatClient` 方向还相反（把一整个 agent 塞进更窄的接口）。
所以这一批没有行为源可照，只有两条约束可依：

1. `07-agent-runtime-maf.md` 第三节已经把落点写死了：`DshChatClient : IChatClient`，
   对标参考 A 的 `MafExecutionServiceChatClient`（把 LLM 执行服务包成 `IChatClient`）。
2. `04-layers-and-seams.md` §S11 已经把**方向**写死了：`DshAgent` 的构造参数里没有 ChatClient，
   dsh 自己的回合走 `LlmAdapter` / `LlmRuntime`。

于是本批的方向是**出站**：让一个不是 dsh 的 M.E.AI 消费方把 dsh 的一条路由当成"一个模型"用。
这不是把 dsh 的回合绕出去转一圈——恰恰相反，**正是为了不让它绕出去**。
如果 dsh 自己的回合也走这里，块下标、工具历史与重放信封会在一次往返里被拍平丢掉，
而没有任何断言会发现；把两个方向分成两个类，这条边界才是可检查的。

**独立工程的理由是一句话**：M.E.AI 类型只允许出现在 `Dsh.Agent.Maf` 与本工程。
这条约束只能由**项目引用**保证——写成命名空间约定或"只在某个类里 using 一下"，
第一次有人图方便在 `Dsh.Llm` 里加一个 `ToChatClient()` 扩展方法就失效，且不会报错。

**收委托而不是收运行时**：构造参数是 `Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>`
（`LlmRuntime.StreamAsync` 的方法组恰好是这个签名）。收了 `LlmRuntime` 就要引 `Dsh.Llm`，
那条引用会把 `Dsh.Cordis` 拖进"唯一该对 provider 说话的那一层"——正是 B1.2 拆项目时想避免的。

### 二、投影：一条 chunk 恰好一个 update

`RawRepresentation` 恒为 **chunk 实例本身**。这是保真的锚点，也是回收的唯一依据。
其余逐条对齐 T 批回放客户端的纪律：

| chunk | 投影 | 刻意不做的 |
|---|---|---|
| `text-delta` / `reasoning-delta` | 一个 delta 一个 `TextContent` / `TextReasoningContent` | 不合并（合并会抹掉"真增量"，让"首个 update 早于流结束"的断言永远通过） |
| `tool-call-delta` | `FunctionCallContent`，`Arguments` 留空，增量进 `dsh.argumentsDelta`，name 按 callId 记忆 | 不解析半截 JSON（半截本来就不合法） |
| `block-start` / `block-end` | 只带 `dsh.blockType` / `dsh.index`，**不投影标准内容** | 不重复投影（块内内容已由 delta 逐段投影，再投一次会让累加型消费方看到两遍） |
| `usage` | `UsageContent` + 原始 `TokenUsage` 挂在 `dsh.usage` | 不做损失归一（`UsageDetails` 没有 `cacheWriteTokens` 的位置） |
| `finish` | `stop`/`tool-calls`/`max-tokens` → `Stop`/`ToolCalls`/`Length` | `aborted`/`error` **归 `null`**，不塞 `Stop` |
| 插件自定义 chunk | 原样穿过，只带 `RawRepresentation` 与 `dsh.chunkType` | 不抛、不猜、不丢（`C088`，与入站方向刻意不对称） |

**usage 的加法是这一层最容易漏的一处**：dsh 的计数是**互斥**的（`inputTokens` 只含未命中缓存的部分），
M.E.AI 的 `InputTokenCount` 是输入总量，所以映射必须做加法。不做加法的症状是"用量统计与上游对不上，
且只在有缓存命中时出现"，两边各自都自洽，没有断言会红。

**永不设置 `ConversationId`，也永不设置 `MessageId`。** 前者是 MAF 的硬约束
（`ThrowOnChatHistoryProviderConflict` 默认 `true`：客户端一回报会话身份，同时配了 history provider
的 Agent 就直接抛）；后者是因为 dsh 的 chunk 根本不携带消息身份，编一个会让"同一条流"看起来可关联
而实际不可关联，症状是下游把两段无关的流拼成一条消息。

### 三、回收：只认 `RawRepresentation`，绝不反推

`ChatResponseRecovery.Recover` 在 `RawRepresentation` 不是 chunk 时**抛错**，不用"尽力而为"的空 chunk 顶上。

**为什么不从 `Contents` 反推**：反推注定有损。`TextContent` 不知道自己属于哪个块；
`FunctionCallContent.Arguments` 在投影时有意留空；`UsageContent` 丢了 `cacheWriteTokens`；
`block-end` 的块根本没投影成标准内容。反推写出来"大体上对"，而它在**截断、工具调用与多块交错**
这三种情况下会静默拼出与原始流不一样的块——正是判据 ⑤ 要防的东西。

### 四、请求侧：拒绝，而不是近似

这是本批立场最鲜明的一处。`ChatOptions` 上 12 个成员在 dsh 的 `GenerateOptions` 里**没有槽位**
（`ResponseFormat` / `ToolMode` 非 `Auto` / `AllowMultipleToolCalls=false` / `AllowBackgroundResponses` /
`ContinuationToken` / `RawRepresentationFactory` / `PresencePenalty` / `FrequencyPenalty` /
`TopP` / `TopK` / `Seed` / `Reasoning.Output`），一设值就抛 `UnsupportedOption` 并**点名成员与理由**。

理由不是洁癖：**请求参数被静默丢掉，模型看到的东西就和调用方以为的不一样，而这种差异没有任何断言能发现**
——它只表现为"模型今天表现怪"。这与本仓对同类问题的既有立场一致（`C075` 上游用 `deepFreeze` 阻止
监听器重写请求、`C057` 写回时拒绝悄悄丢 `simplify`）。

同理，`DataContent` / `UriContent`（图片与文件）一律拒绝：`ImageAttachmentRef` 是附件服务拥有的
**引用**而不是字节，从字节造不出合法的 `ImageBlock`（同 `C083` 的缺口）。静默丢块会让模型收到
一条少了一张图的请求，而调用方以为发过了。

**接受的那一半**：`TextContent` / `TextReasoningContent` / `FunctionCallContent` / `FunctionResultContent`、
`AIFunctionDeclaration` 工具（`JsonSchema` 搬成 `IReadOnlyDictionary`）、`Temperature` /
`MaxOutputTokens` / `StopSequences` / `ModelId` / `ConversationId` / `Reasoning.Effort`。
`StopSequences` **必须复制**（调用方常直接传自己还要改的那个 `List`）。

**推理强度的拼写是 M.E.AI 的，不是任何 provider 的**（`none`/`low`/`medium`/`high`/`extra-high`）。
dsh 的 `ReasoningEffortId` 由各适配器自己声明取值，所以本层给什么都有可能被 `LlmRuntime` 以
`UnsupportedReasoningEffort` 拒掉——**那个拒绝才是正确的结局**。本层猜一个"deepseek 大概认 high"
的映射，会让调用方以为自己拿到了想要的档位而实际拿到别的。

### 五、系统提示词与消息身份

- 系统提示词走 `GenerateOptions.System`（而不是消息列表首条 `SystemMessage`）：那个槽位的文档写着
  它服务的是**一次性调用方**，而本桥的调用方正是那种。
- **三处都给就抛**（`Instructions` + system 消息 + `DshChatClientOptions.System` 中两处同时有值）。
  排优先级看起来更友好，但它会把"我明明设了 `Instructions` 却没生效"变成一次静默覆盖。
- system 消息出现在非 system 消息之后也抛：dsh 的 `System` 永远在所有消息之前，这个顺序它表达不了。
- **用户消息投影成 `RequestUserInput`**（无身份）。给它一个持久 `MessageId` 等于凭空承诺"日志里查得到"，
  而日志的写入方根本不是它。assistant / tool 没有无身份的表达方式，用 `Messages.NewMessageId()`
  生成合法 UUIDv4——保持全仓"id 恒为 UUIDv4"这条形状不变量（`C089`）。

### 六、AOT 下的 JSON

工具参数与工具结果可能是第三方给的任意对象，而这里的**类型集合是开集**。
`System.Text.Json` 的 `Serialize(object, Type, …)` 带 `RequiresUnreferencedCode`（本仓警告即错误），
源生成上下文又要求把每个可能类型都登记进去。于是自建 `DshChatClientJson`：

- 只认一组封闭形状（JSON 原语 + `JsonElement` + `IDictionary<string,object?>` + `IEnumerable`），
  其余**抛错并点名 CLR 类型**。剪裁后"工具参数变成 `{}`"的那类 bug 只在发布版复现。
- 用 `Utf8JsonWriter` 写，不拼字符串：转义规则（控制字符、引号、代理对）写错会产出
  **语法有效但含义不同**的 JSON，模型会照着错的参数去调工具。
- **嵌套深度上限 64**：循环引用在 .NET 里是**不可捕获**的 `StackOverflowException`，进程直接死。
  上限把"进程崩溃"换成"一次明确的拒绝"。

### 七、判据对照

| 判据 | 状态 |
|---|---|
| ① 零凭据跑通一次完整流 | ✅ 沿用 B1.2 的结论；本批的端到端走 `DshChatClient` → 投影 → 回收 → 装配，全程无供应商 |
| ② 三类流与语料逐字节一致 | 🟨 等 B1.3（wire 形状） |
| ③ 回放能喂 `IChatClient` 并被消费 | 🟨 **加强**：`ProjectionParityTests` 把 11 种 chunk 形状同时喂给回放客户端与本工程投影，逐字段比较。"被 `DshAgent` 消费"仍等 B3.5 |
| ④ DeepSeek wire 形状 | ⬜ 等 B1.3 |
| ⑤ **跨 `IChatClient` 边界不丢 `Partial` 快照** | ✅ **本批已闭**（见下） |

判据 ⑤ 的两半都在 `BoundaryRoundTripTests`：

1. **往返等值**：chunk 序列 → 投影 → 回收 → 同一个 `BlockAssembler`，与直接装配的
   `Blocks()` / `Usage` / `Finish` / 重放信封**逐项相同**。覆盖完整会话、**截断**（工具块被丢弃）、
   失败（保留已到文本 + 保留失败事实）、被取消（与失败可区分）四种流。
2. **只读 `Contents` 的消费方也拿得到正确结果**：`ToChatResponse()` 之后文本、reasoning、
   用量（含加法后的输入）、结束原因都对；`aborted`/`error` 不伪装成 `Stop`。

只有前者是本仓自娱自乐（`RawRepresentation` 是自己挂上去的）；只有后者则"看起来对"但块下标与重放信封全丢。
两半缺一不可。

### 八、`C085`–`C090`

| 编号 | 内容 | 状态 |
|---|---|---|
| `C085` | 出站 `IChatClient` 投影：上游无此概念，本仓独立成工程（收委托不收运行时） | accepted |
| `C086` | 同一套投影纪律两份实现（JSON 侧 / 类型侧），靠 `ProjectionParityTests` 钉住 | accepted |
| `C087` | 请求投影：12 个无槽位的 `ChatOptions` 成员 + 图片/文件内容一律**拒绝**，不做近似 | accepted（比参考实现严格） |
| `C088` | 未知 chunk 类型：**出站穿过、入站报错**（刻意不对称） | accepted |
| `C089` | 消息身份：用户消息 → `RequestUserInput`；assistant/tool → 新造 UUIDv4 | accepted |
| `C090` | 自建 JSON 写入器（AOT 下开集 CLR 类型不可序列化；深度上限防栈溢出） | accepted |

### 九、被测试抓出来的错误

本批 96 条测试**第一次跑 93 通过 / 2 失败**，两处都是**测试自己的错**（累计第十次）：

1. 断言 `((FinishChunk)update.RawRepresentation).Type == "stop"`——`FinishChunk.Type` 是 `"finish"`，
   finish **原因**才在 `Reason` 里。想证的命题与代码表达的命题又错位了一次。
2. 期望 `InputTokenCount == 15`，实际 `10`：夹具用了 `CacheReadTokens: 0`，15 是 `TotalTokens`。
   改夹具为 `10 + 3 + 2` 之后，**加法这件事本身也进了对照断言的射程**——原来那个夹具让加法隐身了。

另有一条**不是测试错，而是对照测试立刻抓到的真差异**：`ProjectionParityTests` 里我把
`StreamProjectionState` 放在循环外共用，于是第二个 `tool-call-delta`（不带 name）从第一个用例
"记住"了 `get_weather`，而回放客户端每次都新建状态、得到 `""`。修的是测试（每个用例一个新状态），
但**这正是加这条对照测试的理由**：两份实现的"每流一个状态"这条纪律没有任何类型系统在看着。

### 十、技术债与下一批

新增债务一条：**`Dsh.Ai.ChatClient` 与 `DshReplayChatClient` 的对照测试只覆盖 11 种 chunk 形状**，
`ProjectionParityTests` 用的是手写的 (JSON, chunk) 对照表；将来 chunk 类型增加时，这张表要跟着长，
否则"新类型只在一边支持"不会被发现。

存量债务不变（`JsText` 两份、压缩记录展开两份、`EmitContained` 缺 cordis 侧测试、`C083` 文件读路径）。

下一批按依赖顺序：

1. **B1.3 `Dsh.Ai.DeepSeek`**：serialize / translate / SSE / `max_tokens` 字段选择 / 出站头集合。
   判据 ④，`N001`（凭据逐请求绑定）与 `N010`（provider 词汇不外溢）的落点。有了 B1.2 的
   `LlmAdapter` 与失败边界，适配器只需关心"怎么把 chunk 吐出来"。
2. **`Dsh.Ai.Retry`**：`retry-policy.ts` 里**执行**那一半。它挂在 loop 的"失败步骤"扩展点上，
   实际排在 B3 之后；但退避计算是纯函数，可以先做。
3. **`Dsh.Agent.Maf`（B3.5）** 的进入条件仍然是 B3 → B2 → B1，本条不改。

---

## 18. B1.3：`Dsh.Ai.DeepSeek`（Messages 适配器）

**范围**：`src/Dsh.Ai.DeepSeek` 13 文件 2,950 行；`src/Dsh.Ai/ContainerJson.cs` 250 行；
`src/Dsh.Infra/IdleWatchdog.cs` 237 行。`test/Dsh.Ai.DeepSeek.Tests` 10 文件 2,740 行 / **221 条**，
外加 `test/Dsh.Ai.Tests/ContainerJsonTests.cs` **11 条**。
差异 `C091`–`C099`，台账 **132 条**（125 accepted / 7 gap）。全仓 **1,074 条全绿**。

### 一、切在哪，以及方向

上游 `packages/llm/llm-deepseek` 2,865 行、25 个文件。本批只做**核心链路**那 11 个：
`wire-types` / `serialize` / `translate` / `sse` / `replay` / `transport` / `adapter` /
`defaults` / `model-info` / `models` / `messages-api`，外加一份把 wire 形状写成 JSON 的写入器。

切法是**"这条链路上有没有一个我此刻能测的消费者"**，不是"这个文件重不重要"：

| 在 | 消费者是谁 |
|---|---|
| `serialize` | 判据 ④。三档 `max_tokens` 与 effort 推导只有在这里才看得见 |
| `translate` | 块序、用量累加、四个终态——`Dsh.Llm` 的装配器要吃它 |
| `sse` | 分帧与带内错误，`transport` 的错误分类靠它喂 |
| `replay` | 原生思考信封，`N005` 的另一半 |
| `adapter` | 出站头集合与 `N001` 的逐请求凭据 |
| `defaults` / `model-info` / `models` / `messages-api` | 上面五个的直接参数 |

不接的五块各有**"缺一个更底层的服务"**这样的硬理由，逐条登记：`config.ts`（329 行，
schemastery 配置面，消费者是插件层）、Files API 五件（1,207 行，要 `Dsh.Attachment`+`Dsh.Fs`，
与 `C083` 同源）、图片三件（379 行，同上）、`request-extensions`（59 行，要扩展点协议）、
`host`（65 行，cordis 装配）。

**依赖方向：`Dsh.Ai` + `Dsh.Infra`，刻意不引 `Dsh.Cordis`。** 适配器是纯传输件；
注册与生命周期归插件层。这条不是"暂时不引"，是分层——`csproj` 的注释里写死了，
将来插件层到了也不该改（`C096`）。

### 二、判据 ④：`max_tokens` 三档与 effort 推导

判据 ④ 是"同一条配置产出同一份请求"。它在这一批里具体化成**两处顺序**：

**`max_tokens` 是三档取首有**：`options.MaxTokens ?? model?.MaxTokens ?? connection.MaxTokens`。
三档之外没有第四档，也没有"取小者"这种听起来更安全的规则——上游就是"谁先声明听谁的"。
写错成 `??` 链的另一种顺序，症状是"某些模型安静地用了错的预算"，两边都自洽，没有断言会红。
三条测试分别只让一档有值，逐档钉死。

**effort 是四步推导**：

```
options.ReasoningEffort
  ?? (defaults.ReasoningEffort ?? (defaults.Thinking == Disabled ? "off" : "high"))
```

然后两道校验：拼写必须是 `off|low|high|max` 之一（否则 `UNSUPPORTED_REASONING_EFFORT`），
且 `defaults.Thinking == Disabled` 时结果必须是 `off`（否则同码拒绝）。
后一条不是冗余：`Thinking == Disabled` 配一个 `ReasoningEffort: "high"` 是**自相矛盾的配置**，
宽容地"以 Thinking 为准"会让那个写错的字段永远不被发现。

`off` 的处理是这一批唯一一处**字段成对出现**的规则：`thinking.type` 恒写出
（`off` → `disabled`，否则 `enabled`），而 `output_config` **只在 `effort != off` 时出现**。
所以"缺席"才表示 off——不是 `output_config: {effort: "off"}`。写成后者不会报错，
但服务端读到的是一个它不认识的档位。

### 三、serialize：角色、系统更新与工具配对

四件事只能在这个函数里做对：

1. **`system` 是拼接而非数组**：`[options.System, historySystem].filter(Boolean).join("\n\n")`，
   空则整字段省略。`filter(Boolean)` 意味着**空串算没有**——`"" + "\n\n" + "x"` 会得到
   前导空行，那是另一种字节。
2. **developer 消息变成 system-role 更新**，但**必须排在前一条 user / tool-result 之后**：
   `flushSystemUpdates` 在 `messages.at(-1)?.role !== 'user'` 时判 `unsupported`。
   把这条宽松成"插到最前面"会让一段真实的对话顺序被静默重排。
3. **`tool_result` 在同一条 user 消息里提到最前**：`[...results, ...others]`。协议要求的，
   而"提最前"与"保持原序"的区别只在**同时有文本和工具结果**时才可见。
4. **工具调用 id 三重校验**：assistant 内重复 / result 找不到对应 call / 末尾留下未解析的 call，
   全部 `INVALID_REQUEST`。三条都不能软化——软化的后果是模型看到一个半截的对话。

两个细节值得单独记：

- `toolInput(raw)`：`JSON.parse` 失败**或解析出的不是对象**时返回 `{}`，不是抛错。
  理由是"历史参数无法表达时用空 input"，而**持久内容不变**——所以这不是吞错，
  是把"上游根本读不懂这段历史"这件事表达成协议能接受的最小形状。
- `ImageBlock` 直接抛 `INVALID_REQUEST`（`C092`）。编造占位文本"先让它能跑"会让模型收到
  一段描述而不是图，而**没有任何一层会报错**。

### 四、translate：双下标、四个终态与 `EMPTY_RESPONSE`

**双下标是这一层最容易写错的地方**：wire 的块下标（`content_block` 里的 `index`）只保证
**流内不重复**，不保证从 0 开始、不保证连续；本仓的块下标是**首次出现顺序**。
所以 `byWireIndex`（映射）与 `ordered`（顺序）是两份结构，缺一个就会出现"块序按 wire 的
下标排序"，在并发块或跳号时静默错位。

**块开始时要立刻补一条 delta**：`text`/`thinking` 块若 `block-start` 已带非空文本，
必须当场发一条 `block-start` + 一条 `delta`；`tool_use` 则补一条**带 name 的
空 `argumentsDelta`**。漏掉的理由总是"后面还有 delta"，而真实后果是"名字永远到不了下游"。

`message_stop` 处四道校验，顺序也是契约：

| 校验 | 失败 |
|---|---|
| 所有块已关闭 + 有 stop reason | `MALFORMED_RESPONSE` |
| `blocks == 0 && reason == stop` | `EMPTY_RESPONSE`（只有这一种组合算空响应）|
| 非 `max-tokens` 时，每个工具块的 JSON 能解析成**对象** | `MALFORMED_RESPONSE` |
| — | `usage.totalTokens = input + output + cacheRead + cacheWrite` |

`EMPTY_RESPONSE` **只在 `stop`** 时成立：`max-tokens` 打出零块是合法的（预算耗尽），
把它也算空响应会让"被截断"报成"模型什么都不肯说"。

**流在 `message_stop` 之前结束 → `STREAM_CLOSED`**，不是"正常结束"。这是"绿过一次就
不代表不是竞态"那条教训的直接产物：少一个终止事件时，一个 `await foreach` 会安静地结束。

### 五、SSE 分帧的三条规范细节

自己写分帧器而不是找一个现成库，是因为三条规范细节各有各的静默失败方式：

1. **三种行终止符都要认，且 `\r` 与后续 `\n` 可以落在不同的块里。** 只在块内做
   `Replace("\r\n", "\n")` 会在边界处漏一个 `\n`，症状是"偶尔多一个空行"——
   而空行在 SSE 里是**帧分隔符**，于是偶尔多派发一个空帧。
2. **一个 `data:` 后面的单个空格要剥，多个不剥。** 规范是"剥一个"。
   用 `TrimStart()` 会把合法数据的前导空格吃掉。
3. **未终止的尾部不派发。** 连接断开时缓冲区里剩半帧是常事，把它当完整帧解析
   会得到"坏 JSON"而不是"流被关掉了"——两者对重试策略是相反的决定。

`type == "error"` 的带内错误走 `DeepSeekTransport.ProviderError(root, null, null)`：
状态码为空，于是分类瀑布落到 `status == null ? SERVER : HTTP_{status}`。

解码用 `Encoding.UTF8.GetDecoder()` 而不是每块 `GetString`：多字节字符跨块时，
后者会把它变成 `U+FFFD`，而 `U+FFFD` 是**合法 JSON 字符**——于是错误被写进模型的输入里。
首块还要剥 BOM（上游也剥）。

### 六、错误分类顺序与 `retry-after`

分类瀑布的顺序**就是契约**，不是"差不多就行"：

```
AUTH(401/403/authentication_error/permission_error)
  → QUOTA(措辞或 402)
  → RATE_LIMIT(429/rate_limit_error)
  → CONTEXT_WINDOW_EXCEEDED(措辞)
  → INVALID_REQUEST(400/413/invalid_request_error)
  → SERVER(>=500/api_error/overloaded_error)
  → status == null ? SERVER : HTTP_{status}
```

两处顺序尤其要留：`402` 必须在 `400` 之前（`402` 是配额，重试无意义但换 key 有意义）；
`429` 在 `CONTEXT_WINDOW_EXCEEDED` 之前（限流措辞里也常出现 "too many tokens"）。

`retry-after` 先按**无符号十进制（允许小数）**当秒数 ×1000，否则当 HTTP-date。
日期解析收窄成 `TryParseExact(["R","o"])`（`C098`，本批唯一一处"比上游更严格"）：
.NET 的宽松 `TryParse` 会把 `"3"` 读成"当前月的 3 号"，等于把垃圾值变成一个合法延迟。
只保留 `finite && > 0`——过去的时间不算"立刻重试"，算"没有这个头"。

`request-id` 按 `request-id` → `x-request-id` → `x-deepseek-request-id` 取第一个非空。
顺序固定，因为三个头同时出现时它们**不是同一个值**（网关、CDN、后端各写一个）。

### 七、空闲看门狗：它必须自己结束索取

`IdleWatchdog`（`Dsh.Infra`，`C097`）不是"带超时的 `foreach`"。核心是
`Task.WhenAny(move, _elapsed.Task)`：**HTTP body 的 read 可以永久挂起**，
等迭代器自己观察取消信号等于没写看门狗——那条 `MoveNextAsync` 永远不会完成，
于是取消永远不被检查。看门狗必须**在另一条路上把索取结束掉**。

配套的一处纪律：`finally` 里对被抛下的索取是 `_ = DisposeQuietlyAsync(inner)`，**不 await**。
C# 的异步迭代器把自己的 `return` 排在未完成的 `MoveNextAsync` 之后（与 JS
`AsyncGenerator` 同一机制），await 它会把超时变成死锁。

三层取消的汇合也在这里：内层枚举器拿 `CancellationToken.None`，取消**只走
`watchdog.Signal` 一条通道**。否则"用户取消"会绕过 `Classify` 变成裸
`OperationCanceledException`，而上游把它归成 `ABORTED`。

`MaxTimerDelayMs = 2_147_483_647` 保留（Node `setTimeout` 上界）。**对 `int` 入参这条
校验永远不成立**，留着是为了与上游的 `double` 入参共用同一份判据——这一点写进了测试注释，
免得下一个人以为它是个有效防线。

### 八、显式不接的三块与 `C091`–`C099`

| 编号 | 内容 | 状态 |
|---|---|---|
| `C091` | 容器 JSON 保留 `JsonElement` 原文数字（`1e-5` 不规范化成 `0.00001`） | accepted |
| `C092` | 图片 + Files API 整块不接（1,586 行），图片走显式 `INVALID_REQUEST` | accepted |
| `C093` | `is_error` 恒写出，上游可缺席（无行为差别的字节差异） | accepted |
| `C094` | `config.ts` 329 行不接：配置校验归 `Dsh.Config` | accepted |
| `C095` | `request-extensions` 与三个扩展诊断回调不接 | accepted |
| `C096` | `host.ts` 不接：cordis 装配归插件层（分层，非缺口） | accepted |
| `C097` | `IdleWatchdog` 落 `Dsh.Infra`，用 `TimeProvider` 而非 `IClock` | accepted |
| `C098` | `retry-after` 日期解析收窄成 `R`/`o` 两种精确格式 | accepted（比上游严格） |
| `C099` | 错误码字面量留在 `DeepSeekErrorCodes`，不提升到中立集合 | accepted |

`C091` 是这一批里唯一一处**明知会产出不同字节而选择不修**的地方，理由写在这里：
`Dsh.Ai` 零依赖，而本仓已经有一份按 ECMA-262 写的格式化器在
`Dsh.Schema.JsValue.FormatNumber`（它依赖 `Dsh.Cosmokit`）。在这个零依赖层再抄第三份，
会让"将来到底哪一份对"更难回答。所以保留原文，把偏差钉在
`Serialize_WritesJsonElementNumbersVerbatim` 这条测试里，并把"合流"记进技术债。

`C092` 与 `C083` 是**同一个缺口**的两个出口，不重复登记：接附件服务时两处一起做，
用"有/无路径"的对照测试补齐。

### 九、被测试抓出来的错误（第十一次）

本批 220 条测试第一次跑，**三处红**，全部是**我的错**：

1. **两条互斥的期望**：`Serialize_RejectsUnknownEffort("")` 与
   `Serialize_EmptyEffortIdIsTreatedAsUnset` 都对空串有主张。删掉前者——
   空串按未设置处理，因为 `ReasoningEffortId` 的空值在本仓表达"没填"。
2. **`xUnit2000` ×3**：`Assert.Equal(idle, DeepSeekDefaults.StreamIdleTimeoutMs)` 两边
   都是常量，没有 expected 一侧。改成直接写三个字面量——顺带发现这条"默认值对齐"
   本来就该是**字面量**断言，拿常量比常量等于什么都没钉。
3. **`Classify_IgnoresUnparseableRetryAfter(" 1")` 失败**。查证：.NET 的响应头会把首尾
   空白规范化掉，`" 1"` 到这一层已经是 `"1"`（合法秒数），**这个形状根本经头传不进来**。
   换 `"Jan 5"` 并写注释说明。

第 3 条里藏着一处**实现真的偏宽**：原来用 `DateTimeOffset.TryParse`，它会把 `"3"` 读成
某月 3 号。测试红是因为形状选错了，但顺手一查发现判据本身比上游宽——这是本批唯一一处
"测试写错却揪出实现问题"的收获，也是 `C098` 的来源。

至此"测试错、实现对"累计到**第十一次**。本批的形态与以往不同：前两次是纯测试错，
第三次是测试错夹着一处实现对宽。共同点还是那一条——**"我想证明的那件事"和
"代码实际表达的命题"不是一回事**。

### 十、判据对照与技术债

| 判据 | 状态 |
|---|---|
| ① 零凭据跑通一次完整流 | ✅ 沿用 |
| ② 三类流与语料逐字节一致 | 🟨 语料侧未跑；本批把 wire 形状钉住了，缺的是与真实录制字节的对照 |
| ③ 回放能喂 `IChatClient` 并被消费 | 🟨 "线路形状"见 `T009` 的假 `HttpMessageHandler`；"被 `DshAgent` 消费"等 B3.5 |
| ④ **DeepSeek wire 形状**：同一条配置产出同一份请求 | ✅ **本批已闭**（`max_tokens` 三档 + effort 推导 + 字段顺序 + 稳定性字节测试）|
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 B1.2b |
| ⑥ 差异账无空口 accepted | ✅ 九条全部指向可执行测试或写明"架构约束" |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | ⬜ |

新增债务三条：

1. **`ContainerJson` 的数字格式化应与 `Dsh.Schema.JsValue.FormatNumber` 合流**（`C091`）。
   合流点应是 `Dsh.Cosmokit`，但 `Dsh.Cosmokit` 不能反向依赖 `Dsh.Ai`——所以顺序是
   "先把格式化器下沉，再让 `Dsh.Ai` 只做形状判别"。
2. **`C092` 与 `C083` 共用一个出口**：接附件服务时两处一起补对照测试。
3. **`is_error` 只钉了 `false` 一条路径**（本批补测试时发现）：原来的字节断言里
   `is_error` 只出现在 `true` 缺失的那条上。已补 `Serialize_ToolResultAlwaysWritesIsError`，
   但它提醒了同一类问题——**"恒写出"这种纪律要多钉一条"值确实变过"的路径**，
   否则"恒写出 false"也能绿。

存量债务不变（`JsText` 两份、压缩记录展开两份、`EmitContained` 缺 cordis 侧测试、
`ProjectionParityTests` 的对照表要随 chunk 类型增长）。

下一批：**`Dsh.Ai.Retry`**（`retry-policy.ts` 里**执行**那一半；退避计算是纯函数，
可以先做完再等 B3 的挂载点）。`Dsh.Agent.Maf`（B3.5）的进入条件仍是 **B3 → B2 → B1**，不改。

---

## 19. B1.4：`Dsh.Ai.Retry`（重试执行器）

**范围**：`src/Dsh.Ai.Retry` 8 文件 849 行；`src/Dsh.Cosmokit/JsNumbers.cs` 123 行（自 `Dsh.Schema` 下沉）。
`test/Dsh.Ai.Retry.Tests` 7 文件 899 行 / **54 条**，`test/Dsh.Cosmokit.Tests/JsNumbersTests.cs` **18 条**。
差异 `C100`–`C106`，台账 **139 条**（132 accepted / 7 gap）。全仓 **1,146 条全绿**。

### 一、切在哪，以及方向

上游 `packages/llm/llm-retry` 三文件 320 行，但它是一个 **cordis 插件**：`apply(ctx)` 挂
`agent/request-error` waterfall、往会话里 `append` 两条事件、注册投影、用 `ctx.effect` 做
"卸载时中止并排空在飞的等待"。那四件事各需要 B3 的 `Dsh.Agent` / `Dsh.Session`。

所以本批切走的是**决策**，切法与 B1.3 同一条：**"这个函数要不要一个我此刻能测的消费者"**。

| 在（纯函数） | 消费者是谁 |
|---|---|
| `localDelay` | 上游测试自己就断言了 450 / 1,100 / 3 三个值 |
| `retryPolicyKey` / `retryStateKey` | 投影状态的键，会随快照落盘 |
| `recover` 整条状态机 | 预算门、Retry-After 上限、链身份复用、always 先问下游的顺序 |
| 投影 `apply` | 上游断言 `toBe(state)`（引用相等） |
| `cancellableDelay` | "等到了"与"被取消"是两种结局 |
| `validateConfig` | 两条错误消息是用户在配置文件里看到的全部信息 |

不在：`ctx.on(...)` 注册、`session.append`、`sessionProjections.register`、
`ctx.effect` 的 abort+drain、以及 `AbortSignal.any([signal, lifetime])` 的**融合点**
（`lifetime` 是插件的生命周期，不是执行器的）。逐条在 `C101`。

**`RetryOutcome.ScheduledRetry` 同时带 `Event` 与 `Started` 两份载荷。** 这不是"顺手多返回一个值"：
上游的顺序是 *append 事件 → 可取消等待 → append started*，而这个顺序在"只返回一个布尔值"的
接口下**写反了也不会有任何症状**——重试照样发生，只是日志里少一条、或者多一条不该有的。
把两半一起交出去，"先记录再等待"就成了类型能表达的东西。

### 二、先把两个 JS 原语搬到能被共用的地方（`C100`）

策略键要复现 `JSON.stringify([...])`，于是需要 ECMA-262 的数字落地格式与 `JSON.stringify` 的
字符串转义。这两样本仓**都已经有一份**：数字在 `Dsh.Schema.JsValue.FormatNumber`，
字符串在 `Dsh.Ai.JsText.Quote`。

难题是依赖方向：`Dsh.Ai.Retry` 只该引 `Dsh.Ai` + `Dsh.Cosmokit`，而
**`Dsh.Ai` 不能引 `Dsh.Cosmokit`** —— "`Dsh.Ai` 零依赖"是承重不变量（适配器为了拿一个词表
就不该被拖进整条校验链）。第一次尝试就是把 `JsText.Quote` 转发给 Cosmokit，编译立刻红：
`CS0234 命名空间 Dsh 中不存在 Cosmokit`。**那条红是正确的**，它挡住了一次会静默破掉
分层约束的改动。

最终落法：

- 数字：实现在 `Dsh.Cosmokit/JsNumbers.cs`，`JsValue.FormatNumber` 转发（`Dsh.Schema` 本来就依赖 Cosmokit）。
- 字符串：**留在 `Dsh.Ai.JsText`，但把类改成 `public`**。少一次搬家，多一个公开类型——
  比在叶子层放第二份副本便宜。

`Dsh.Schema` 的 71 条测试原样绿，是"搬家没有改变字节"的证据。这也是 `C091` 那笔
"将来在 `Dsh.Cosmokit` 合流"的第一笔还款。

### 三、退避：运算顺序就是行为

```
exponent   = min(retry - 1, 1024)
exponential = min(initialDelayMs * 2 ** exponent, maxDelayMs)
jitter      = 1 - jitterRatio + 2 * jitterRatio * random()
delay       = min(exponential * jitter, maxDelayMs)
```

四处不能动：

1. **`min(..., maxDelayMs)` 出现两次。** 去掉后面那次，抖动上界（`1 + ratio`）会让
   `maxDelayMs: 10_000` 配 `jitterRatio: 0.5` 走出 15,000——而配置里写着 10,000。
2. **`1 - ratio + 2 * ratio * random` 不能化简成 `1 + ratio * (2 * random - 1)`。** 数学等价、
   浮点不等价；上游的期望值（450 / 1,100）是按前者算的。
3. **指数上限 1024。** `2 ** 1024` 在 JS 里已经是 `Infinity`，乘上初值仍是无穷，最后被
   `maxDelayMs` 夹住。没有上限时 `Math.Pow` 在极大 `retry` 上给出的值会一路传下去。
4. **随机只在真的要退避时采一次。** 有界 `Retry-After` 命中时上游**不调用** `localDelay`，
   所以不消耗随机数。测试用会记账的采样器把这条钉住——`LocalDelay_SamplesExactlyOncePerCall`
   与 `Recover_HonoursBoundedProviderRetryAfterVerbatim`（后者断言采样次数为 0）。

### 四、策略键：为什么要字节级复现

```
normal: ["normal", maxRetries, [...codes].sort(), initialDelayMs, maxDelayMs, jitterRatio]
always: ["always",                          initialDelayMs, maxDelayMs, jitterRatio]
state:  [provider, policyKey]
```

三条细节：

- **两种模式的数组长度不同。** `always` 没有预算，也就不该有 `maxRetries` 与码表两个元素。
  统一成同一数组、用 `null` 占位，会让"改预算"这种对 `always` 毫无意义的事情也改变它的指纹
  ——而指纹一变，投影状态里的重试计数就被清零。
- **码表先按原始字符串排序再转义。** 上游是 `[...codes].sort()`，JS 默认排序按 UTF-16 码元比
  **原始**字符串。先转义的话，含 `"` 的码会被排到 `Z` 后面去（`"` 是 U+0022，转义后的 `\"`
  以 U+005C 开头）。`["AZ", "A\""]` 正是那个反例。
- **`long` 先转 `double`。** JS 里所有数字都是 double，`2^53 + 1` 根本存不下；
  逐位打印 `long` 会造出一个 JS 永远写不出的键，回读时对不上。

**为什么要字节级。** 这个键进的是投影状态，投影状态随会话快照落盘。上游写的快照被本仓读回来时
（`N013` 那条迁移链的终局），键对不上就意味着"重试预算被重置"——症状是重试次数比配置的多，
而配置本身看起来完全正确。一个自定义但稳定的键在单实现里够用，它只是不能跨实现读。

### 五、状态机：顺序就是全部

`recover` 的判据不多，但**它们之间的先后**全都在"谁会先被问到"这种看不见的地方：

| 位置 | 规则 | 写反的后果 |
|---|---|---|
| 最前 | 没有策略 → 委托 | — |
| `always` | **先问下游**；下游给重试就用它，抛异常只记警告再兜底 | 专门化的恢复策略（压缩后重发）永远没机会插队，而正常路径全绿 |
| `always` | 问之前与问之后**各查一次**取消 | 取消赢得比下游的结论更晚 → 取消之后还发一条重试 |
| `normal` | 码不在清单 → 委托，**不采样不落盘** | 白白消耗随机数、写一条没有对应重试的日志 |
| 预算门 | 读完状态之后、加一之前 | 写成"先加一再比"会让预算少一次 |
| 链身份 | `retryId = previous?.retryId ?? new` | 每次新铸一个 → 一条链在日志里变成三条无关请求 |
| Retry-After | 只在 `isFinite && > 0` 且 `<= maxDelayMs` 时照用 | 会把 `NaN` 当"立刻重试"、把"等一小时"当"等一小时" |
| 超上限 | `normal` 委托、`always` 用本地退避 | 两种模式对"放弃"的态度本来就是相反的 |

**每次断言都同时看结论与 `downstream.Calls`。** 只看结论的话，"委托了"在
"下游被调了"与"下游没被调"两种实现下都是绿的。

### 六、投影：引用相等是可观察行为

上游测试直接断言 `apply(state, event) === state`（同一条事件重放两次）。投影框架靠
"返回同一个对象"决定跳过下游的变更通知——内容相同的新字典在内容上完全看不出区别，
只会让每次重放多触发一轮重新渲染。

所以在 C# 里这条**只能用 `Assert.Same` 表达**；用 `Assert.Equal` 写的断言永远绿，等于没测。
去重判据是"次数相同**且**链相同"：只比次数会把两条不同链的第一条事件当成重复丢掉。

清空发生在 `step/start` 与 `turn/end`：预算是按步骤算的，用户说了第二句话就是新的一次机会。

### 七、可取消等待的两个悬崖

1. **负数与 `NaN`。** 上游用 `setTimeout`，它把它们当 0；`Task.Delay(TimeSpan, ct)` 对它们
   **抛** `ArgumentOutOfRangeException`。而负延时不是理论输入：`maxDelayMs` 允许为零，
   抖动可以把延时压到零，`maxDelayMs: NaN` 这种配置也能走到这里。判据写成
   `!(delayMs > 0)` —— 一个写法同时收进负值与 NaN。
2. **上界差一。** 策略上界常量 `2_147_483_647` 恰好等于 `int.MaxValue`，而
   `Task.Delay(int, ct)` 的合法上界差一就溢出。走 `TimeSpan` 重载没有这个悬崖。

### 八、`C100`–`C106`

| 编号 | 内容 | 状态 |
|---|---|---|
| `C100` | 两个 JS 原语下沉：数字 → `Dsh.Cosmokit`，字符串 → `JsText` 改 public | accepted |
| `C101` | 只切决策；cordis 注册、落盘、生命周期 drain、信号融合留给 B3 | accepted |
| `C102` | 重试结论三值（`None`/`Next`/`Scheduled`），替代上游 `undefined` 与 `next()` | accepted |
| `C103` | 等待的边界对齐（负数/NaN 当零、TimeSpan 重载） | accepted |
| `C104` | 投影事件收窄成四值枚举，会话事件表归 B3 | accepted |
| `C105` | 事件载荷用两条记录表达判别联合（`maxRetries` 只在 normal 上） | accepted |
| `C106` | 配置校验收键集合并抛 `InvalidOperationException`，消息逐字 | accepted |

`C101` 是这批最需要复查的一条：它列的四件事**一件都没少**，只是没做。B3 落地时若发现
本工程缺了什么，那说明切错了地方，而不是"补一个参数就行"。

### 九、被测试抓出来的错误（第十二次）

首跑 54 条，**6 红 / 3 个原因**，全部是我的错：

1. **`LocalDelay_MatchesUpstreamBoundedJitterSequence` 期望 450、实得 550。**
   夹具 `RandomScript` 有两个构造：`(params double[])` 与 `(double fallback, params double[] samples)`，
   于是 `new RandomScript(0, 1)` 绑定到后者 ——"fallback=0、样本 [1]"而不是"样本 [0, 1]"。
   删掉那个重载，fallback 改成 `init` 属性。**重载解析在 `params` 上就是会这样**，
   而症状是"一条本该验 450 的断言算出了 550"，看起来像实现错了。
2. **`Recover_IgnoresUnusableRetryAfterValues` ×4 期望 450、实得 500。**
   同一个夹具问题的另一半：空脚本的 fallback 是 0.5，抖动因子正好 1.0 → 500。
   修法同上，并给采样器写上"为什么不做成构造参数"的注释。
3. **`PolicyKey_RendersLongMaxValueAsItsDoubleImage` 期望 `9223372036854775808`、实得 `9223372036854776000`。**
   我按**精确展开**写了期望值，而 JS 打印 `2 ** 63` 用的是**最短往返**（`String(2**63)` 给出
   `"9223372036854776000"`）。**实现对、测试错**——这是第十二次，也是最值得记的一种：
   期望值不是从上游读来的，是我"按数学算的"。

第 3 条同时说明 `JsNumbers` 那条转移是对的：它照 `.NET` 的最短往返 + ECMA-262 排版，
而 ECMA-262 的定义本来就是"最短往返"，不是"精确展开"。

### 十、判据对照与技术债

| 判据 | 状态 |
|---|---|
| ① 零凭据跑通一次完整流 | ✅ 沿用 |
| ② 三类流与语料逐字节一致 | 🟨 不变 |
| ③ 回放能喂 `IChatClient` 并被消费 | 🟨 不变（等 B3.5） |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 差异账无空口 accepted | ✅ 七条全部指向测试或写明"归 B3" |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | ⬜ 等 B3 |

本批不新增判据行——重试是**行为**，它的验收点在"退避序列与上游一致 + 预算门正确"，
这两条都在本批的 54 条里。真正需要新判据的是"取消与重试的竞态"，那要等 B3 的循环。

**技术债变化：**

- 减少一笔：`C091` 的数字格式化已合流（`Dsh.Schema` 与 `Dsh.Ai.Retry` 共用一份）。
- 减少一笔：`JsText` 不再是 internal 的孤岛，跨工程可复用（`TestSupport` 那份可以在方便时删掉）。
- 新增一笔：`RetryStateProjection.Apply` 的 `Other` 分支依赖调用方**不**把 `llm/retry` 误映射成
  `Other`。B3 的映射函数需要一条对照测试（正向映射 `step/start`、`turn/end`、`llm/retry`
  三个，其余归 `Other`）。
- 新增一笔：`ScheduledRetry.WaitAsync` 与"落盘顺序"的配合只有注释约束，没有测试。
  B3 落地时应加一条"事件先于 started"的顺序断言，否则这条纪律仍是靠人记。

下一批仍是 **`Dsh.Agent.Maf`（B3.5）的进入条件不变：B3 → B2 → B1**。
B3 到位后 `Dsh.Ai.Retry` 只加一个插件适配层（注册监听器 + append + drain），不动本批的决策代码。

---

## 20. B3.1：`Dsh.Session` 的纯推导半边

**范围**：`src/Dsh.Session` 4 文件 731 行（`SessionIds.cs` 293 / `SessionSeqRanges.cs` 217 /
`SessionRequestHeader.cs` 178 / `Dsh.Session.csproj` 43）；`test/Dsh.Session.Tests` 3 文件 536 行 / **45 条**。
差异 `C107`–`C109`，台账 **142 条**（134 accepted / 8 gap）。全仓 **1,191 条全绿**。

### 一、B3 一次做不完，切法是"有没有可以直接对照的 spec"

上游 `packages/core/session/src` 共 **3,324 行**，加 `agent` / `agent-loop` / `session-projection`
之后 B3 整体接近 8,200 行 src、约 2 万行测试。一次做完的结果只能是"每一块都写了一半"。

切法沿用 B1.3/B1.4 那条：**看这个函数有没有一个我此刻能测的消费者**。落到 session 上，
判据进一步收窄成"**有没有一份上游 spec 能逐条对照**"：

| 上游文件 | 行数 | 有 spec？ | 本批 |
|---|---|---|---|
| `seq-ranges.ts` | 73 | `tests/seq-ranges.spec.ts` 全份 | ✅ |
| `types.ts`（品牌子集） | ~60 | `tests/sequence-types.spec.ts` 全份 | ✅ |
| `request-header.ts`（canonical/equals） | ~40 | `tests/request-header.spec.ts` 前两节 | ✅ |
| `index.ts` | 1,453 | 有，但要先有事件词表 | ⬜ B3.1b |
| `surface.ts` | 712 | 同上 | ⬜ B3.1b |
| `types.ts`（事件联合） | ~500 | 词表本身就是待搬物 | ⬜ B3.1b |
| `repair.ts` | 211 | 同上 | ⬜ B3.1b |
| `known-event-types.ts` | 90 | — | ⬜ B3.1b |
| `tool-history.ts` | 75 | 同上 | ⬜ B3.1b |
| `preparation.ts` / `fork.ts` | 79 | 同上 | ⬜ B3.1b |

**`foldRequestHeader` 也在 B3.1b**，尽管它只有七行。它的签名是
`(events: readonly SessionEvent[]) => EpochHeader | undefined`，而本仓还没有 `SessionEvent`。
少写一个只有签名、没有消费者的函数，比写一个用 `object` 装载荷的版本更诚实——后者编译得过，
语义全丢，而且"能编译"会让 B3.1b 忘了它其实是空的。

### 二、三种位置是三个类型（`C107`）

上游给 `SessionId` / `SessionSeq` / `SessionLogOffset` 打了名义类型，运行时就是裸 `string` / `number`。
本仓落成三个 `readonly struct`：

```
SessionSeq        一条**已存在**事件的序号
SessionLogOffset  间隙 / 前缀长度 / 读取位置，**可以等于事件总数**
```

这两条边界看起来只差一，而差一在日志层会静默切掉一条事件：`session.events[seq]` 越界是
`undefined`（后续代码把它当"没有内容"），`session.events.slice(0, offset)` 越界则什么也不报。
把两者分成不同类型，"把序号当偏移传"在编译期就过不去。

判据一条不省：

- 非负；
- **安全整数上界 `2^53 - 1`**，不是 `long.MaxValue`。用 `long.MaxValue` 会造出
  `2^53 + 1` 与 `2^53` 在 JS 里相等、在本仓不等的两个键，同一份日志两边算出的位置不同；
- **拒绝 `-0`**（下一节单独讲）。

异常类型做了映射：位置类用 `ArgumentOutOfRangeException`（带 `ActualValue`，便于日志定位），
解析期用 `JsonException`。消息文本与判据顺序照抄上游——`NegativeZeroRendersAsZeroInTheMessage`
钉的就是"消息里印出 `got 0`"这个看起来自相矛盾、实际是上游行为的细节。

### 三、为什么 `-0` 必须拒绝

```
Number.isSafeInteger(-0) === true        -0 < 0 === false        JSON.stringify(-0) === "0"
```

三条判据全都放它过去，而它落盘之后变成 `0`。于是内存里的 `SessionSeq(-0)` 与重新读回来的
`SessionSeq(0)` 是**同一个类型、不同的值**，而哈希与相等都按数值算——只要从不打印就永远发现不了。
症状是"这条事件是否已经记录"在重启前后给出不同答案，且只在重启后才出现。

上游为此在 `SessionSeq()` 里显式加了 `Object.is(value, -0)`。本仓把它落在
`FromJsonNumber(double)`：**`-0` 只有从文本解析这一条路能进来**（`long` 参数表达不了负零），
所以那条判据必须在这里，而不是"反正 `long` 里没有负零"。

### 四、"三段才划算"是契约，不是阈值

```
end - start >= 2   →  [start, end]      （三段及以上）
否则               →  start, start + 1   （逐项写出）
```

理由不是省字节（两段两种写法长度差不多），而是**同一份日志必须写出同一串字节**。
改这个阈值（比如写成 `>= 1`）之后往返仍然完全正确、`Decode(Encode(x)) == x` 仍然成立，
只是每一对相邻序号都变成一个区间——落盘的字节全变了，没人报错。

这条是`C109` 之外最容易"优化"掉的一处，所以单独两条测试钉：`EncodeLeavesTwoElementRunsExpanded`
（长度 2 展开、长度 3 成区间）与 `EncodeThenDecodeRoundTripsCompressesTheLongRuns`
（编码确实压过，不是"往返成立"顺带证明的）。

### 五、编码端宽容、解码端严厉

`Encode` 遇到**不严格递增**的输入时原样返回，不编码也不报错。这不是容错：编码端处理的数组
本来就已经通过校验，压成区间反而会让解码端看到一个"看起来合法、实际换过位置"的序列。
原样返回保住往返等值。

`Decode` 面对的是磁盘上可能被手改过的文本，所以每一种畸形形状各有消息：

| 形状 | 消息 |
|---|---|
| 不是数组 | `sourceEventSeqs must be an array` |
| 区间不是二元组 | `sourceEventSeqs range entries must be [start, end] pairs` |
| `end < start` | `sourceEventSeqs ranges require start <= end` |
| 单项超上限 | `sourceEventSeqs exceeds its event sequence` |
| 区间超上限 | `sourceEventSeqs range exceeds its event sequence` |
| 展开后不严格递增 | `sourceEventSeqs ranges must be strictly increasing` |
| 数字不是非负安全整数 | `sourceEventSeqs must contain non-negative safe integers` |
| 数字是 `-0` | `SessionSeq must be a non-negative safe integer, got 0` |

最后两条是**两道门、两条消息，不能合并**。上游先 `assertSeq`（安全整数 + 非负），再调
`SessionSeq()`（额外拒 `-0`）。我第一版让 `ReadSeq` 直接转调 `SessionSeq.FromJsonNumber`，
把第一道门吞掉了：`-1` 于是报品牌的消息而不是字段的消息。合并之后往返仍然全绿
（`-0` 与负数都还是被拒），只是拒得没有诊断价值——`-1` 这条消息在日志里指向的是
"某处有人把负数当序号用"，而品牌那条指向"一个字段的内容不合法"，排查方向不同。

### 六、请求头：规范化在前，比较在后（`C108`）

```
canonicalHeader:  空工具列表 → 缺席；adapterDefaults 两项皆假 → 缺席；config 引用透传
headerEquals:     config 相等 && adapterDefaults 逐项相等 && 工具逐项相等且**保序**
```

规范化存在的理由：同一次请求的头有两条来源（调用方提议的、适配器物化之后的），不归一就会
出现"语义相同的两个头判不等"，于是循环每走一步都写一条 `request/header`——日志膨胀而
没人看得出原因。

比较里三处各有一次踩过的坑：

1. `config` 用 `LlmCallConfig.Equals`（B1.2 的自定义实现：`Temperature` 的 NaN 不等于自身）。
2. `adapterDefaults` **压成 `bool?`**，见下一节。
3. 工具数组**保序**比。同名工具换位置在协议上是另一个请求（缓存命中、提示词里的位置都会变），
   所以不能用集合相等。

**`C108` 是一处放宽。** 上游 `sameSchema` 是 `JSON.stringify(a) === JSON.stringify(b)`，
连 `parameters` 对象的键顺序都比。本仓的 `ToolSchema.Parameters` 是 `IReadOnlyDictionary`，
丢了插入顺序，只能换成 `CosmoValues.DeepEqual` 按内容比。上游那句注释写着
"assembled through the same path"——同路径装配在本仓是构造保证，所以这条放宽在实践中不可达。
真要保留字节比较，就得给每个 schema 留一份原始 JSON 串，那会把 `Dsh.Llm` 的值模型污染成
"带原文的字典"。`HeaderEqualsIgnoresParameterKeyOrder` 记录的就是这次放宽，不是"应该这样"。

### 七、`adapterDefaults` 为什么压成 `bool?`

JS 里那两个字段的类型是 `true | undefined`（**不是 `boolean | undefined`**）。本仓若落成
`bool`，就会出现一个上游表达不出来的状态："默认值对象存在、两项都为假"。它与"没有默认值对象"
在语义上是同一件事（上游两处都是 `undefined`），但用 `false` 比 `undefined` 会判不等。

所以 `MaterializedEffort` / `MaterializedMaxTokens` 返回 `bool?`：`true` 或 `null`，
**永远不产生 `false`**。`HeaderEqualsCollapsesAnAllFalseDefaultObjectIntoAbsence` 钉住这一条。

顺带一处自检：《测试里原本写着 `Assert.Same(canonical.Config, canonical.Config)`——恒真，
读起来像在检查"config 被保留"，实际什么也没检查。上游是 `config: header.config`，
改成 `Assert.Same(input, canonical.Config)` 才真的钉住"规范化不复制配置"。

### 八、`C107`–`C109`

| 编号 | 内容 | 状态 |
|---|---|---|
| `C107` | 三种位置标识从类型层品牌改为运行时结构；判据与消息逐字，异常类型映射 | accepted |
| `C108` | 工具 schema 比较从 JSON 字节相等放宽成顺序无关深比较 | accepted |
| `C109` | 本批只做纯推导半边，`SessionStore` / 事件词表 / `surface` / `repair` 归 B3.1b | gap |

`C109` 是这批唯一需要复查的一条：它列的八个文件**一件都没做**，不是"做了一半"。
B3.1b 的入口是 `types.ts` 的事件联合，再往上接 `store`——顺序不能反，
因为 `store` 的每个方法签名都写着事件类型。

### 九、被测试抓出来的错误（第十三次）

首跑 43 条，**4 红 / 3 个原因**，全部是我的错：

1. **`EncodeThenDecodeRoundTrips` ×2 期望"编码输出等于输入"。**
   上游写的是 `decodeSeqRanges(encodeSeqRanges(seqs(values)))` **`toEqual(values)`**——
   从输入出发，编码再解码，等于输入。我把它读成了"编码输出 == 输入"，于是
   `[10,11,12,13,14]` 期望 `[10,11,12,13,14]`、实得 `[[10,14]]`。
   **实现对、测试错**：`[[10,14]]` 正是"无损"该有的样子。修法是重写往返语义，
   另加一条 `EncodeThenDecodeRoundTripsCompressesTheLongRuns` 单独钉压缩确实发生过——
   否则"往返成立"在"完全不压缩"的实现下也绿。
   这一条与第十二次同源：**期望值不是从上游读来的**。
2. **`DecodeRejectsNegativeEntries` 期望 `ArgumentOutOfRangeException`、实得 `JsonException`。**
   这次是**实现漏了一道门**：`ReadSeq` 直接转调 `SessionSeq.FromJsonNumber`，
   把上游 `assertSeq` 那一层吞掉了。修实现（见第五节），并补
   `DecodeRejectsNegativeZeroThroughTheBrandMessage` 钉住另一道门。
3. **`NegativeZeroRendersAsZeroInTheMessage` 用 `Assert.EndsWith("got 0")`。**
   .NET 的 `ArgumentOutOfRangeException.Message` 末尾会追加
   `(Parameter 'SessionSeq')\r\nActual value was -0.`，所以 `EndsWith` 永远假。
   改成 `StartsWith("... , got 0")`——同时钉住前缀与"渲染成 0"两件事。

第 2 条是这三次里唯一一次**实现对、测试也对、我实现少写了一层**。
它值得记的原因是：这里合并两层的动机是"看起来更统一"，而统一的代价是少一次诊断。

### 十、判据对照与技术债

| 判据 | 状态 |
|---|---|
| ① 零凭据跑通一次完整流 | ✅ 沿用 |
| ② 三类流与语料逐字节一致 | 🟨 不变 |
| ③ 回放能喂 `IChatClient` 并被消费 | 🟨 不变（等 B3.5） |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 差异账无空口 accepted | ✅ `C107`/`C108` 指向测试，`C109` 显式标 gap |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | ⬜ 等 B3 |

本批不新增判据行。session 的验收点在落盘与重放（判据 ⑧），而那要等 B3.1b 的 store。

### 十一、`diff_register.py check`：把纪律变成机检

"登记差异时引用的测试名要先 grep 一遍"这条纪律在 B1.3 栽过一次（一口气引了四个不存在的测试名），
只靠人记显然不够。本批把它做成子命令：

```
python porting/scripts/diff_register.py check            # 只报硬错误；规划中的落点只计数
python porting/scripts/diff_register.py check --strict    # 规划中的落点也逐条列出并失败
```

抓四类硬错误：引用了不存在的测试方法、方法存在但不在所写的类里、`accepted`/`resolved` 的
`test` 为空、状态值非法，外加标题重复。它**不**判断"这条测试是否真的覆盖了这个差异"——
那件事机器判不了。`check` 保的是下限：**账里指过去的地方，至少得真的存在**。

写这条规则时踩的两个坑，都是"规则自己假绿"的形状：

1. **把 `Tests` 写在捕获组外面**（`([A-Z]\w*)Tests\.`）。类名于是少了后缀，`per_class` 永远
   查不到键，而"方法在、但不在这个类里"这条检查**静默失效**——跨类引用一条都报不出来。
   用临时台账探针（`GhostTests.SeqRejectsNegativeZero`、
   `SessionSeqRangesTests.SeqRejectsNegativeZero`）才照出来。这跟 `T006` 的教训同型：
   **一条永远返回"没问题"的检查，比没有检查更坏**。
2. **`\w*Tests\.(\w+)` 会把 `EventDispatchTests.cs` 的 `.cs` 当成方法名**，报 141 个假问题。
   `(?!cs\b)` 解决。

顺带被这条规则照出来一件事：**60 条 `accepted` 的测试路径仍是"（规划）"**。一开始当"历史欠账",
翻了 `02-differences.md` 第 22 行才确认 `accepted` 的定义本来就是"设计决策已定、测试路径已规划"。
方案阶段那批（`C001`–`C034`、`E`/`N`/`S`/`T`）正是这个意思；B0 之后的口径收紧成"路径要真实"。
两层并存，所以 `check` 默认只计数：**一跑就红 60 条的检查，第二天就没人跑了**。

**技术债变化：**

- 减少一笔：`seq-ranges` 的六组往返有了真实对照，不再只是"文档里说无损"。
- 新增一笔：`SessionSeq.ToString()` 走 `JsNumbers.Format(long)`，而 `JsNumbers` 的入参语义是
  `double`。目前所有可达值都在 `2^53 - 1` 以内，转换精确；但这条依赖没有断言。
  B3.1b 引入 `SessionSeqCursor = SessionSeq | -1` 时应补一条。
- 新增一笔：`EpochHeader.Tools` 持有 `IReadOnlyList<ToolSchema>`，`HeaderEquals` 逐项比
  `Parameters` 的**深度**递归用的是 `CosmoValues.DeepEqual`。它对循环引用的处理在
  `CosmoValuesTests` 里有覆盖，但"工具参数里带循环"这个组合没测——B3.1b 落地装配时会自然覆盖。

下一批是 **B3.1b**：从 `types.ts` 的事件联合开始（`SessionEvent` 的判别字段与载荷形状），
再往上接 `SessionStore`（`index.ts` 1,453 行）、`surface.ts`、`repair.ts`、`tool-history.ts`、
`foldRequestHeader`、`fork.ts`、`preparation.ts`、`known-event-types.ts`。
`C081`（RPC 表面）与 `N013`（`normalizeSessionSnapshots` 的 v0→v4 迁移链）在那之后。
B3.5（`Dsh.Agent.Maf`）的进入条件不变：**B3 → B2 → B1**。

---

## 21. B3.1b：事件联合、词表、工具历史与尾部修复

**范围**：`src/Dsh.Session` 新增 6 文件 1,364 行（`SessionEvents.cs` 393 / `SessionRepair.cs` 328 /
`SessionEventData.cs` 304 / `ToolHistoryProjection.cs` 183 / `KnownSessionEventTypes.cs` 120 /
`ToolSchemas.cs` 36），`SessionRequestHeader.cs` 补 `Fold`（+26），工程累计 **2,078 行**；
`test/Dsh.Session.Tests` 新增 4 文件 1,234 行，工程累计 **2,093 行 / 126 条**。
差异 `C110`–`C112`（`C108` 的落点扩到 `tool-history` 的复用），台账 **145 条（137 accepted / 8 gap）**。
全仓 **1,272 条全绿**。

### 一、事件联合是唯一的入口

上一批（§20）只做了三块**纯函数**，因为它们有独立 spec 可逐条对照。这一批开始碰"谁维护状态"，
而所有状态都以事件为输入——所以第一件事必须是 `SessionEvent`。

上游 `types.ts` 的联合共 **14 种**事件，其中 **5 种**是"消息类"（必须携带表面操作），
其余 9 种是日志类（禁止携带）。这个划分在上游是靠条件类型表达的：

```ts
type SessionEvent<K> = { type: K; seq; time; data: SessionEventMap[K]; ignorable?: true }
  & (K extends SurfaceEventType ? SurfaceIntent<K> : { surfaceOp?: never; sourceEventSeqs?: never })
```

**`surfaceOp?: never` 就是"禁止"的意思。** 一个插件想给 `turn/start` 塞表面操作，
在 TS 里编译不过。本仓没有条件类型，所以这件事必须在**类型结构**上成立，而不是靠运行期校验。

### 二、两种落法，选了继承

| 落法 | 形状 | 问题 |
|---|---|---|
| 单一 record | `SessionEvent { string Type; SessionEventData Data }` | `Data` 是抽象基类，`switch` 到 `Type` 之后**仍要向下转型** |
| 抽象基类 + 14 子类 | `abstract record SessionEvent`，每个子类自带载荷字段 | 判别字段与载荷不可能不匹配 |

上游那句注释写得很明确：**"a proper discriminated union over `type` (not independent
`type`/`data` unions), so `switch (event.type)` narrows `event.data` without casts"**。
第二种落法正是这个意思，所以选它。

代价是 14 个子类各写一遍 `Type`。用 `SessionEventTypes` 常量类集中放这些字符串——
两处各写一遍，迟早一处改了另一处没改，症状是"写出去的日志自己读不回来"。

### 三、`user/message` 的形状不对称

```
'user/message':      UserMessage                          ← data 就是消息本身
'developer/message': { turn, step, message, headerSeq? }
'system/message':    { turn, step, message }
'tool/result':       { turn, step, message, error?, meta? }
```

第一行与后三行不一样，这不是笔误。照"都包一层"的直觉写，会得到一份**读不回来的日志**：
读方按 `data.message` 取消息，而盘上 `data` 就是消息，于是拿到 `undefined`——
除非某处恰好没有校验，那就会更晚、更远地炸。

`SessionEventUnionTests.UserMessageWrapsOnlyTheMessageWhileDeveloperAndSystemAddTurnAndStep` 钉这条。

### 四、比上游更严的一处：Citing 分层

`assistant/message` 的 `sourceEventSeqs` 在上游是 `never`（助手消息内嵌自己的 provider 流，
不引用别的源事件）。本仓把表面事件拆成两层：

```
SurfaceSessionEvent         ← 5 种，带 SurfaceOp
├── CitingSurfaceSessionEvent   ← 4 种，另带 SourceEventSeqs
└── AssistantMessageEvent       ← 助手消息不在这层
```

于是"给助手消息写 `sourceEventSeqs`"在 C# 里**没有属性可写**。这比上游的条件类型更直接，
是一条正向差异（不需要登记——它没有放宽任何东西）。
`SessionEventUnionTests.FourSurfaceEventTypesCiteEarlierSources` 把这个分层钉住：将来有人
"顺手"把 `AssistantMessageEvent` 挪进 citing 层，那条断言会红。

### 五、`Ignorable` 的方向，以及 `UnknownSessionEvent`

上游的 `ignorable?: true` 只有两态，默认缺席。**默认方向是刻意选的**：

- 缺席 = 必需：读方遇到不认识的 `type` 时**必须拒绝**重建整个会话；
- `true` = 可跳：这是一条纯信息记录，丢了不影响重建。

反过来（默认可跳）的后果是"忘了标"变成静默跳过，于是本仓恢复出一个**被掏空的会话**——
而它看起来完全正常，只是少了几个工具调用。默认必需则是"过度拒绝"，那只是不便。

`C110`：上游靠 `declare module` 让插件把事件合并进 `SessionEventMap`，于是每种插件事件
都有静态类型；本仓落成一个封闭的 14 子类集合，外加 `UnknownSessionEvent`（原样透传 `type`）。
两者正好接上：**认不出的 `type` 带 `ignorable` 才跳过，否则拒绝**。

代价说清楚：插件事件在本仓没有静态类型，读载荷要自己校验。上游对 `PluginRecord` 本来就写着
"Stored records still require owner validation"，所以这不是新增负担。

`TurnEndReason` 同理封闭成 7 个子类。这条比 `SessionEvent` 更要紧：`turn/end.reason` 会落盘，
读方必须认得每个 `kind` 才能判断回合成功与否；而 `turn/end` **恰恰不能在读不懂时忽略**
——忽略之后那个回合永远不闭合。

### 六、词表：62 个、生成改成手写、`FrozenSet` 抓到的真缺陷

上游 `KNOWN_SESSION_EVENT_TYPES` 是**生成**的（`gen-persistence-catalog.ts`），并有 306 行 spec
校验新鲜度。它是全仓并集：本包的 14 个只占一部分，其余来自 retry / compaction / approval /
team / tool-workflow 等插件包的合并声明。

本仓手写。两件事值得记：

1. **数量是 62，不是 61。** 我第一版凭印象写 61，测试报 `Expected: 61, Actual: 62`，
   才发现"上游到底有多少个"也得去数。用脚本数 `new Set([...])` 的字面量：62 项、零重复。
2. **第一版用 `HashSet` 声明成 `IReadOnlySet`，这是假只读。** 调用方一句
   `as ICollection<string>` 就能 `Add` 进去——而这是一个全局共享的"本仓能读哪些日志"。
   测试抓到了（`TheCatalogRefusesMutation` 第一版写成 `Assert.IsNotAssignableFrom<HashSet<string>>`，
   跑出来 `Expected: HashSet / Actual: HashSet`，才发现类型根本挡不住）。改成 `FrozenSet`：
   `IsReadOnly` 为真、写入直接抛，而且读更快。

`C111` 说清楚手写的上限：数量断言防"整批变少"、核心 14 条与九个载重成员各一条断言，
但防不住"上游新增了一个插件事件"。那是同步任务，与 `N009` 的 MAF 基线同性质。

### 七、`repair`：序号与时间戳从哪里推

`repair.ts` 211 行的职责是"把日志的尾巴补干净"。三件事都只有一种正确做法：

1. **序号接在最后一个真实事件之后且连续。** 断一个，整份日志就读不回来了。
   合成结果从 `last.seq + 1` 起，`step/end` 与 `turn/end` 从 `last.seq + 结果数 + 1` 继续。
2. **时间戳复用最后一个真实事件的时刻。** 自己造一个时间看起来更自然，但造出来的要么在过去
   （伪造历史）要么在未来（比真实事件还晚）。测试里刻意让 `time` 与 `seq` 错开
   （100/110/120 对 20/21/22）——不错开就证明不了"复用的是 time 而不是 seq"。
3. **先补结果，再关 step，最后关回合。** provider 拒绝"助手声明了调用却没有结果"的历史，
   所以结果必须出现在 step 关掉之前。

四段文案是**模型可见的契约**，逐字照抄。它们不是装饰：模型要在"这个调用结果不明"的时候
决定重试与否，而"结果不明"（可能已经产生了副作用）与"没开始过"（一定没有）需要完全不同的判断。

`ToolCallRecovery` 的待定表用 `OrderedDictionary` 而不是 `Dictionary`：`Results()` 的输出顺序
就是转录顺序，而 `Dictionary` 删除后会**复用空闲槽位**，于是"删一个再加一个"之后枚举顺序
不再等于插入顺序——这正是 `C003` 记的那条 Map 语义。

三个"复用同一个 callId 却不能算回答"的情形各有一条断言：`replace` 型结果（那是被压缩的历史，
不是这次调用的答案）、别的回合、别的步。

### 八、`tool-history`：四种重启条件与一种退回

折叠的判据不多，但**触发重启的条件有四个**，少一个都会让模型看到"同一个工具有两个定义"：

```
_baselineSeq is null
  || reason == 'series'
  || startsSeries
  || 某个保留下来的名字换了定义
```

第四条的动机写在实现里：换了定义还继续用旧系列，前缀复用就断了。
注意"移除"**不**触发重启——被移除的定义仍留在 `_declared` 里（上游注释：
"Definitions retained in the current declaration series, including removed tools"），
所以它回来时若定义未变，就只是"恢复"，不是"换了"。

`Snapshot()` 有一条容易读错的判据：

```
active.Count != available.Count || active 里有名字不在 available 里  →  退回 { tools: active, updates: [] }
```

它覆盖的日志是"头里写着工具、却没有任何 developer 消息解释它们怎么来的"（更早的版本不发射
tool-update）。这时报一份对不上的更新列表，会让装配方以为这些工具是中途加的。判据是**双向**的：
`available` 比 `active` 多（有工具被移除）同样算不一致。

`SameSchema` 的判据被提成 `ToolSchemas.Same`，与 `SessionRequestHeader` 共用一份实现。
上游两处各写一遍 `JSON.stringify` 是因为它就在语言里；本仓的替代品必须共享，
否则某天一处改了另一处没改，症状是"头相等了但工具历史判成重新声明"或者反过来，两种都不报错。

### 九、被测试抓出来的错误（第十四次）

首跑 125 条，**2 红**，都是我的错，但性质比前几次更值得记：**两次都是"我以为的类型挡得住"**。

1. **`MatchesTheUpstreamCatalogSize` 期望 61、实得 62。** 上游是 62 项。
   变体：**"上游有多少个"这种量也得去数**，不能凭印象。数法是用脚本正则扫 `new Set([...])`。
2. **`TheCatalogIsReadOnly` 用 `Assert.IsNotAssignableFrom<HashSet<string>>`，实得 `Expected: HashSet / Actual: HashSet`。**
   这条断言从写下的那一刻就注定失败——`IReadOnlySet` 的运行时类型**就是** `HashSet`。
   更严重的是它暴露了**实现的真缺陷**：`as ICollection<string>` 之后能 `Add`。
   修法是换 `FrozenSet`，断言改成"`IsReadOnly` 为真 + `Add` 抛"。

顺带两处小错：`AssistantWithCalls(turn, step, seq, time, params callIds)` 里 `time` 与 `params`
互相抢（`params` 必须最后），拆成 `AssistantWithCalls` / `AssistantWithCallsAt` 两个方法；
以及把 `result.Time` 按"最后一个事件的序号"写成 3，实际是 `assistant/message` 的 `time`=2。

还有一处**测试写法**的教训：`SessionEvent` 是 record，但载荷里的集合字段在自动相等里是
**引用比较**，所以 `Assert.Equal(两次调用的结果)` 永远不等（上游 vitest 的 `toEqual` 是深比较）。
改成比 `Seq`/`Type` 这些可观察字段。

### 十、`C110`–`C112`

| 编号 | 内容 | 状态 |
|---|---|---|
| `C110` | `SessionEventMap` / `TurnEndReasonMap` 的合并扩展改为封闭子类 + `UnknownSessionEvent` 出口 | accepted |
| `C111` | 事件词表从生成改为手写；`FrozenSet` 只读 | accepted |
| `C112` | `surface.ts`（712）与 `index.ts`（1,453）仍未做，归 B3.1c | gap |

`C108` 的落点扩了一条：`ToolSchemas.Same` 现在被 `headerEquals` 与 `toolHistory` 的"是否重新声明"
共用。上游能各写一遍是因为 `JSON.stringify` 就在语言里；本仓的替代品必须只有一份。

### 十一、判据对照与技术债

| 判据 | 状态 |
|---|---|
| ① 零凭据跑通一次完整流 | ✅ 沿用 |
| ② 三类流与语料逐字节一致 | 🟨 不变 |
| ③ 回放能喂 `IChatClient` 并被消费 | 🟨 不变（等 B3.5） |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 差异账无空口 accepted | ✅ 145 条硬错误 0，三条新差异都指向测试或显式标 gap |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | ⬜ 等 B3.1c 的 store（落盘与重放要它） |

**技术债变化：**

- 减少一笔：`EpochHeader` / `RequestHeaderReason` 有了真实消费者，`Fold` 不再只是签名。
- 减少一笔：`ToolSchema` 的比较判据只有一份（`ToolSchemas.Same`），两处漂移的风险消失。
- 新增一笔：`UnknownSessionEvent.Data` 是 `object?`，没有任何序列化约束。
  `Session.append` 落地时要照上游那样用 `isJsonValue` 在**源头**拒绝不可序列化的载荷
  （`tool/result.meta` 是第一条需要它的路径）。
- 新增一笔：`SessionHeader` 的 `CreatedAt` / `DelegationDepth` 没有数值校验
  （上游在 `index.ts:110`/`129` 抛 `... must be a non-negative safe integer`）。
  随 B3.1c 的 `Session` 构造函数落地。
- 新增一笔：`repair` 只有"从零开始观察"的测试。上游还有一条**增量**路径
  （恢复长日志时从已折叠的状态继续），要等 `Session` 才有。
- 新增一笔：`KnownSessionEventTypes` 是手写的，与上游之间没有机检同步。

下一批是 **B3.1c**：`surface.ts`（712 行，1,030 行 spec）→ `index.ts`（1,453 行）→
`fork.ts` / `preparation.ts`。surface 先做，因为它是纯推导的延伸（维护一张有序表 +
校验 `replace` 的被遮蔽节点），而 index 要管落盘、单写者队列、生命周期与 RPC。

## 22. B3.1c：表面层（有序视图、替换校验、增量折叠）

**范围**：`src/Dsh.Session` 新增 4 文件 1,244 行（`SurfaceFold.cs` 508 / `SessionEventValidation.cs` 379 /
`SurfaceManager.cs` 236 / `SessionSurfaceGuards.cs` 121），工程累计 **3,322 行**；
`test/Dsh.Session.Tests` 新增 3 文件 1,284 行，工程累计 **3,136 行 / 177 条**（+51）。
差异 `C113`–`C114`（`C112` 的落点改写：surface 已落，index 归 B3.1d），台账 **147 条（139 accepted / 8 gap）**。
全仓 **1,323 条全绿**。

### 一、表面是"日志之上的有序视图"，不是第二份真相

`surface.ts` 的第一句注释就是这条：**the append-only log remains the source of truth**。
表面只回答一个问题——"模型此刻看到哪几条、按什么顺序"。

这件事决定了两件事：

1. 折叠只**读**事件，不写、不改、不补。它算出的节点表可以从头重算，且必须重算得出同样的结果。
2. `foldSurface` 的返回值必须**脱离**折叠状态（上游最后一行 `[...state.nodes]`），
   而 `SurfaceManager` 的 `Nodes` 必须**是**活引用（上游 spec 用 `toBe` 钉住了这一点）。
   两者方向相反不是不一致：一个是"重放一份，随便改"，另一个是"这就是当前的表，别拷"。

### 二、折叠拆成 plan / apply：为什么不能边校验边改

上游把它拆成 `planSurfaceEvent`（纯校验 + 预备跃迁）与 `applySurfacePlan`（只改状态）两半。
本仓照拆（`SurfaceFolding.PlanEvent` / `ApplyPlan`）。拆开的理由是**增量路径的存在**：

```
ValidateNext(evt)          → 只算计划，不动状态
   ... 事件真的进了日志 ...
读 Nodes/Generation        → 才把计划施加掉（且不重算）
```

如果校验与施加是一件事，那么一次"校验通过、日志却没接住"的 append 会把表面永久带歪；
而校验失败时连"半个计划"都不能留下。上游 spec 有一条专门钉这个：一次被拒的 append 之后
`surface.nodes` 既没变、还是同一个对象、且下一次合法追加照常生效。

### 三、`replace` 的三道关系校验

替换是表面层唯一有"跨事件关系"的操作，于是三道校验都在这里：

| 校验 | 判据 | 不做会怎样 |
|---|---|---|
| 引用完整性 | `sourceEventSeqs` 必须覆盖**每一个**被遮蔽节点 | 内容变了却没人说得清为什么变，压缩后的审计断链 |
| 只改内容 | `tool/result` 的替换除 `content` 外必须整体相等 | `toolCallId`/`isError` 被换掉：一次调用失去回答，或失败被洗成成功 |
| 节点 0 保护 | 覆盖节点 0 且节点 0 是 `system/message` 时，替换只能是"一条系统消息覆盖且只覆盖它" | 一次压缩盖住提示词，模型在没有任何提示词的情况下继续对话，而日志完全正常 |

三道都是"关系"而不是"字段"：它们要读当前表面与历史窗口，所以放在 `PlanEvent` 里，
而不是 `ValidateEventData`（那一层只判事件自己说不说得通）。

**区间定位的消息必须分三条**：`start seq X not found` / `end seq Y not found` /
`start seq X (index i) is after end seq Y (index j)`。它们指向完全不同的排查方向——
前者是压缩时算错了起点（或跨窗口切了一刀），后者通常是起点对、但被引用的尾部节点
在更早的一次替换里已经被遮掉了。

### 四、`tool/result` 的"只改内容"（`C114`）

上游的做法是把 `data` 与 `message` 各展开一份、把 `content` 置成 `null`，再
`isDeepEqualJson` 深比较——**将来新增的字段自动被管住**。

本仓的数据是 record，没有可展开的任意 JSON 记录，于是逐项比同一批字段：
`Turn` / `Step` / `Error` / `Meta` 加消息的 `Id` / `ToolCallId` / `IsError`
（`role` 是常量、`source` 由 `toolCallId` 派生，都不单独比）。

`Meta` 走 `CosmoValues.DeepEqual(strict: true)`。**`strict` 不是可选项**：非 strict 下
缺键会被读成 `null`，于是"删掉一个字段"会被判成没变——上游那句
`Object.keys(a).length !== Object.keys(b).length` 正是这个意思。

代价记在 `C114` 里：新增字段必须显式加进比较（漏加即白名单漏洞），以及
`error: null` / `meta: null` 在本仓塌成"缺席"（`C004` 同源）。

### 五、标记与形状：类型承载了什么，运行期还剩什么（`C113`）

上游的四个守卫（`isSurfaceEligibleType` / `isSurfaceEvent` / `isAppendSurfaceEvent` /
`isReplacementSurfaceEvent`）判的是"`type` 在五种里"**且**"事件上带了 `surfaceOp`"。

本仓把第二件事搬进了类型结构：`SurfaceSessionEvent` 必带 `SurfaceOp`，
`CitingSurfaceSessionEvent` 再补可空的 `SourceEventSeqs` 列表。于是**只判第一件事**，
但第一件事仍然是运行期的：

```csharp
public static bool IsSurfaceEvent(SessionEvent evt) =>
    evt is SurfaceSessionEvent && IsEligible(evt.Type);
```

`SurfaceSessionEvent` 是公开抽象类，谁都能派生一个 `type` 不在五种里的子类——
JSON 读取器将来正是用这条判据拒绝"给 `turn/start` 带上表面标记"的日志。

**被消掉的四条上游文案**（记在 `C113`）：

- `carries an invalid surfaceOp` / `invalid replace surfaceOp`：`SurfaceOp` 只有两态，
  两端都是 `SessionSeq`，`-0` 与非法值在构造时就过不去。
- `sourceEventSeqs ... must be an array` / `densely contain non-negative safe integers`：
  元素类型是 `SessionSeq`，报的是它自己的文案。
- `assistant/message embeds its source stream`：助手消息类型上**没有**那个属性可写
  ——比上游的条件类型更严。

一条反射断言把这个事实钉住（`TheAssistantMessageHasNoSourceEventSeqsPropertyAtAll`）：
哪天有人把 `CitingSurfaceSessionEvent` 提到 `SurfaceSessionEvent` 这一层，它会红。

### 六、`SurfaceManager`：活引用、pending plan、解释器失效

四件事在这里咬合：

1. **`_lastProcessedSeq` 是有符号的**。空窗口需要一个"比 0 还小"的起点；
   `SessionSeq` 最小值是 0，拿它当"还没处理"的哨兵会和"处理过第 0 条"混起来。
2. **pending plan 靠引用相等认人**。`_log[idx] === candidate.Event` 是关键：
   同一个事件对象进了日志才施加计划，否则重新校验。测试里传两个"内容相同但实例不同"的
   事件会让投影跑两遍——那不是缺陷，是契约被违反（`§八` 第 4 条）。
3. **解释器失效检测要算上 pending 里那个**。第一次改写时它还没进 `_state.Projections`，
   漏了它，第一次改写之后的读取会漏检。而这条检查**只在事件已经进日志之后才可能触发**
   ——上游同样是 `log[idx] === candidate.event` 才算 pending，所以"验完、卸载插件、再进日志"
   才是它真正保护的窗口（`§八` 第 3 条）。
4. **失效是引用相等，不是类型相等**。换成一个同类型的新实例同样是失效：
   新实例背后的插件可能改了规则。

### 七、解释器：`image/offload` 这类事件为什么需要插件

有些事件的模型可见效果**推不出来**：`image/offload` 说的是"这张图被卸载到了附件库"，
而"卸载"意味着历史里那个图片块要换成一句句柄文本——换哪一条、换成什么，
只有拥有这个事件的插件知道。于是折叠器只负责"把它交给解释器，再把结果贴回去"。

`KnownSessionEventTypes.MessageProjection`（目前只有 `image/offload`）是"这条事件
必须有解释器"的判据：缺了它，折叠直接报
`requires a message projection; load its owning plugin or supply its projection definition`。
这条判据存在的意义是**不要让改写悄悄不发生**——没有它，一张已卸载的图会继续以图片形式
发给 provider，而日志里明明写着它被卸载了。

解释器的两条契约（写在接口注释里）：纯函数、不改输入、先校验完再返回。
不纯的实现在折叠时看不出问题，只在"同一段日志折两次得到不同历史"时才暴露。

### 八、被测试抓出来的错误（第十五次）

本批首跑 5 红，其中 **4 条是测试错、1 条是实现错**：

1. **`Assert.Null(DeriveEventMessage(user))`**：不给投影映射时，用户消息当然投影成它自己。
   我把"用映射"与"不用映射"两条路径的期望写串了。改成 `Assert.Same(user.Message, ...)`
   ——顺带把"调用方自己负责对齐前缀"这句话写进了断言。
2. **`IList.Add` 打在 `SessionSeq[]` 上**：数组实现 `IList` 但是固定长度，`Add` 抛
   `NotSupportedException`。想验"折叠结果与内部状态无关"，该按下标赋值。
3. **pending plan 的失效检测"没触发"**：我按"验完就卸载插件"写的测试，而这条检查
   **只在事件已经进日志之后**才可能成立。改成"验完 → 卸载 → 进日志 → 读"才是它保护的窗口。
   这一条是**对上游的读法错了**，不是实现漏了。
4. **`ValidateNext(Offload(1))` 与 `log.Add(Offload(1))` 是两个实例**：增量折叠靠引用相等
   认"这条就是我验过的那条"，于是回退成重新校验、投影跑了第二遍。改成同一个实例之后
   `Calls == 1`——这条断言本身就是"计划被复用"的证据。

**实现错的那一条**：`tool/result` 里的工具增删块没有被拒。上游那条判据挂在
"所有消息类事件"上（`SURFACE_EVENT_TYPES.has(type) && isRecord(data)`），
我只在 user/system/assistant 上判了。工具结果消息里带一个 `tool-addition` 同样是
"没有 developer 角色的工具变更"，必须报 `tool-change blocks require developer role`。

### 九、`C113`–`C114`

| 编号 | 内容 | 状态 |
|---|---|---|
| `C113` | 表面标记的运行时形状校验改为类型承载（`surfaceOp` / `sourceEventSeqs`） | accepted |
| `C114` | `tool/result` 重写的"只改内容"改用类型化字段比较 | accepted |

`C112` 的落点改写：`surface.ts` 已落，`index.ts` / `fork.ts` / `preparation.ts`
与两条 `SessionHeader` 数值校验归 B3.1d。

### 十、判据对照与技术债

| 判据 | 状态 |
|---|---|
| ① 零凭据跑通一次完整流 | ✅ 沿用 |
| ② 三类流与语料逐字节一致 | 🟨 不变 |
| ③ 回放能喂 `IChatClient` 并被消费 | 🟨 不变（等 B3.5） |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 差异账无空口 accepted | ✅ 147 条硬错误 0 |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | ⬜ 等 B3.1d 的 store（落盘与重放要它） |

**技术债变化：**

- 减少一笔：`SessionSeqCursor` 不再需要。上游用它表达"可以是 -1 的游标"，
  本仓在 `SurfaceManager` 内部用有符号 `long` 就够了——那个类型只为这一个字段存在。
- 新增一笔：`Fold` / `PlanEvent` 的 `events` 参数是整段窗口，每次 `AssertDeveloperHeader`
  与 tool-result 重写都要按下标回查。上游同样如此（`events[seq - baseSeq]`），
  但本仓多了一处边界检查（负数下标在 JS 里取到 `undefined`，在 C# 里会抛）。
  将来若窗口很大，可以考虑传一个 `Func<SessionSeq, SessionEvent?>` 而不是列表。
- 新增一笔：`SessionMessageProjectionContext` 暴露的是**活引用**
  （`_state.Nodes` 与 `_state.ProjectedMessages`）。解释器只看不改是契约，
  但本仓没法在类型上禁止改写——`IReadOnlyList` 可以 `as IList` 打回去。
  这与 `KnownSessionEventTypes` 用 `FrozenSet` 的理由同源，但这里代价是每次折叠都包一层。
- 新增一笔：`C114` 的白名单式字段比较。加字段到 `ToolResultEvent` 时要连带加比较与测试，
  漏了就是"重写可以改那个字段"的静默洞。

下一批是 **B3.1d**：`index.ts`（1,453 行）——`Session` 本体（`append` 的单写者语义、
封面快照、`deriveMessages` 的表面路径）、`SessionStore`（JSONL 落盘、恢复、`isJsonValue`
源头校验、`SessionHeader` 的两条数值校验），随后 `fork.ts` / `preparation.ts`。

## 23. B3.1d：`Session` 本体（append、三个边界、五个折叠缓存）

### 一、这一批为什么切在 `Session` 与 `SessionStore` 之间

`index.ts` 1,453 行，一只手写 `Session`，另一只手写 `SessionStore`。上游把两者放在同一个模块里，
因为它们**互相看见对方的私有类型**：`Session.append` 要读 `attachments` 这张
`WeakMap<Session, SessionEntry>`，而 `SessionEntry` 是 `SessionStore` 的条目。

但这不构成"必须一起落"的理由。它们能分开，因为耦合只有四件事：单写者标记、监听器快照、
监听器调用、延迟卸载。把这四件事提成一个接口之后，`Session` 完全离线可测
（`Session.create` 造出来的会话根本没有存储），`SessionStore` 则要等 `Dsh.Cordis` 与作用域。

于是本批：

- **在**：`Session`（`append` / `commit` / 三个边界 / 五个缓存）、`SessionHeader` 的四条可达校验、
  `SessionForkSeed.Build`（`fork.ts`，30 行）、`SessionPreparation`（`preparation.ts`，49 行）、
  插件记录文法与读写。
- **不在**：`SessionStore` 的 `create` / `prepare` / `enter` / `announce` / `flush` / `fork` /
  `get` / `list`、`SessionForkError` 四个码、`registerMessageProjection`、
  `Dsh.Scope`（`scopeOf` / `scopeTarget` / `Scoped`，上游 471 行）、JSONL 读写器。**全部归 B3.1e。**

切分判据与前几批一致：**"规则对不对"与"接线对不对"两种红混在一批里分不开**。
本批的红只可能来自折叠规则与边界关系；B3.1e 的红只可能来自 cordis 发布时序。

### 二、`Session.append` 的三条，比折叠规则更容易写错

上游注释里三句话，每一条都被 spec 钉住过：

1. **重入必须拒，且必须在日志变化之前拒。** 一个 `session/event` 监听器在分发里再 append，
   会让"这一次提交的观察者顺序"变成两个提交交错的顺序。判据放在造事件之后、载荷校验之前
   （`PublicationEntry()`），与上游同序——于是"重入且载荷也坏"时报的是重入。
2. **监听器快照在日志 push 之前解析，调用在 push 之后。** 合成一次 `emit` 会得到两种坏结果：
   监听器看到的事件还没进日志；或者解析失败把已经落盘的事件吞掉。所以
   `ISessionPublication` 有两个方法而不是一个（`ResolveEventCallbacks` / `InvokeEventObservers`）。
3. **卸载请求要等到接纳边界退出。** `commit` 的 `finally` 里才看 `DetachRequested`，
   并且 `Announcing` 为真时还要继续等——创建分发的回滚需要那对 created/disposed 边是成对的。

三条都有独立用例，第三条还分成"接纳期间请求"与"创建分发期间请求"两个。

### 三、三个边界不是三个数字

`firstLiveSeq` / `firstLifecycleSeq` / `inheritedEventCount` 名字相近而含义差得很远：

| 边界 | 含义 | fork 出来的子会话 |
|---|---|---|
| `inheritedEventCount` | 复制来的源事件数，**不含**合成关闭事件 | `boundary + 1` |
| `firstLiveSeq` | 构造期种子长度，在任何自动追加之前 | 等于种子总长（含标记与关闭事件） |
| `firstLifecycleSeq` | 这个对象生命周期里产出的第一条事件 | 等于 `inheritedEventCount` |

差别的来源是"标记与关闭事件算谁的"。一个 fork 出来的子会话**自己拥有**它的继承标记和合成
关闭事件，所以它的生命周期从切点开始，而它可发布的新事件从种子末尾开始。恢复则相反：
磁盘上的整段都是它自己的前缀，于是 `firstLiveSeq` 就是日志长度。

写错这一处的症状不是崩溃，而是**落盘时少写几条**——`ownEvents()` 少一条，恢复之后那段历史就没了。

### 四、构造函数的两条自动追加与它们的四条拒绝

构造函数末尾那两句 `append` 是整批最绕的地方：

```text
seeded 且未标切点（快照模式）        → 追加 { inherited: true }
非 seeded（含显式空种子）且末尾不是 → 追加 {}
```

第二条对**空种子**为真（`log.at(-1)?.type !== 'session/end-seed'` 在空日志上是真），
于是"重开一份空会话"与"新建一份空会话"的日志字节不同。这条靠一条用例钉住：
`Session.Create(id, [])` 之后 `SnapshotEvents()` 有一条标记，而 `Session.Create(id)` 之后是空的。

四条拒绝按上游文案逐字：

- `seeded session requires an explicit constructor seed`
- `seeded session requires an inherited event count`
- `unseeded session inherited event count must be 0`
- `session inherited event count exceeds its event log`
- `seeded session constructor seed must equal its inherited prefix or mark its inherited cut`
- `session inherited event count must identify the final inherited marker`

注意第四条与第六条的关系：前者是"数得太大了"，后者是"数小了但那个位置上不是标记"。
两者都能写出"看起来正常、恢复之后继承切点错位"的日志，所以都必须在构造期拒。

### 五、`node:path` 的 `isAbsolute` 不能换成 .NET 的判据

`SessionHeader.cwd` 的校验用上游的 `isAbsolute`。它与 .NET 的两个常见替代品方向相反：

| 输入 | Node win32 | .NET `IsPathFullyQualified` | .NET `IsPathRooted` |
|---|---|---|---|
| `/foo` | ✅ true | ❌ false | ✅ true |
| `C:foo` | ❌ false | ❌ false | ✅ true |
| `C:/foo` | ✅ true | ✅ true | ✅ true |

所以两条都用不对：用 `IsPathFullyQualified` 会拒掉合法的工作目录，用 `IsPathRooted` 会接受
盘符相对的路径。本仓写了 `NodePaths`（按平台选 posix / win32 两张表，**不取并集**），
并且把两张表都做成 `internal` 给测试直接验——只按当前平台验，等于只验了一条分支，
而错的那条恰好是当前平台用不到的那条。

### 六、五个折叠缓存，五种失效条件

| 缓存 | 增量方式 | 失效条件 |
|---|---|---|
| `eventsSnapshot` | 全量 | 下一次 append |
| `headerFold` | 折新事件 | 永不（只前移游标） |
| `contextFold` | 覆盖式取最后一条 | 永不 |
| `toolHistoryProjection` | 原地施加 | 永不 |
| `_derived` | 续接表面节点 | `contentGeneration` 变化 |

只有第一条是"全量失效"，这正好与它的语义相反——它按定义就是"当下的日志"。
其余四条都不会被 append 打回原点；`_derived` 只盯着**内容代**，因为尾部增长续得上，
而一次替换或一次消息改写让"哪些节点在、各自长什么样"全变了。

### 七、`isJsonValue` 的位置：移到 JSONL 写入器

上游 `append` 与 `create` 都做一次无损 JSON 往返（`snapshotJsonValue`），它同时管两件事：
拒绝不可序列化的载荷，以及让进日志的值与调用方的可变态脱钩。

本仓的载荷是具名 record，**结构上已可序列化**，于是只剩两个无类型出口：
`ToolResultEvent.Meta` 与 `UnknownSessionEvent.Data`。这两处的拒绝随 JSONL 写入器（`C115`），
但约束是硬的：**必须在写入之前拒**。坏数据一旦落盘，之后每一次重放都要面对它。

快照语义在 C# 里只剩外壳复制（`with { }`）。这也解释了一条看起来"应该是 `Assert.Same`"
而实际必须是 `Assert.Equal` 的用例：上游那里断言的也是 `toEqual`（深相等），
经过 JSON 往返产出的同样是新对象。

### 八、被测试抓出来的错误

| 用例 | 症状 | 根因 |
|---|---|---|
| `SeededReplay_…` | `Assert.Same` 失败，两个对象内容相同 | 快照构造复制了外壳。**测试错**：上游断言的是 `toEqual` |
| `ReentrantAppendFromAnObserver_…` | `Assert.Throws` 没抛 | **测试错**：重入的拒绝发生在**观察者内部**，被 `InvokeEventObservers` 的逐条包含吞掉了。这正是"含住重入"的语义，期望外层抛错等于要求它不外溢 |
| `Build_CopiesThePrefixInclusively_…` | 期望 2 实得 3 | **测试错**：日志是平衡的不代表**前缀**是平衡的。边界取 0 会在前缀里留一个开着回合 |
| `Build_AnswersADispatchedCall…` | 期望 7 实得 6 | **测试错**：只有 `tool/call` 事件、没有助手消息时，`ToolCallRecovery` 里根本没有这条待定调用——它是由**助手消息的 `tool-call` 块**登记的，`tool/call` 事件只负责补上 `CallSeq`。于是"未开始"与"结果未知"的区分点就在这两个事件哪个存在 |
| `Build_LeavesAClosedTurnUntouched` | 边界 4 越界 | **测试错**：4 条事件的日志，合法边界是 0–3 |
| `Build_AnswersARequestedCall…` | 期望 5 实得 7 | **测试错**：忘了"结果 + step/end + turn/end"是三条而不是一条 |

六条里五条是测试错。这一批**没有**发现实现错——与 §22 的 1:4 正好相反，
因为本批的黑箱是"构造期的六条拒绝 + 三条单写者语义"，而上游那部分 spec 的断言是
"抛不抛、文案是什么"，比表面折叠的区间关系直白。

### 九、`C115` – `C117`

| 编号 | 内容 | 状态 |
|---|---|---|
| `C115` | `append` 的 JSON 物化边界后移到 JSONL 写入器 | gap |
| `C116` | 事件外壳与载荷合并进一个 record：`Seq`/`Time` 由 `Append` 覆写 | accepted |
| `C117` | `SessionStore` 的模块私有 `WeakMap` 换成 `ISessionPublication` 接缝 | gap |

`C116` 值得单独说一句：撤掉 `Seq`/`Time` 的 `required` 看起来是"放松了类型约束"，
但保留它的代价是每次 append 都写一个占位值，而占位值**挡不住错误**——它只是必须写点什么。
真正的约束落在 `Append` 上：它无条件覆写这两个值，于是日志里的事件一定带真实序号。
"候选"与"日志条目"的区别从类型系统搬到了那个方法上。

### 十、判据对照与技术债

| 判据 | 状态 |
|---|---|
| ① 零凭据跑通一次完整流 | ✅ 沿用 |
| ② 三类流与语料逐字节一致 | 🟨 不变 |
| ③ 回放能喂 `IChatClient` 并被消费 | 🟨 不变（等 B3.5） |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 差异账无空口 accepted | ✅ 150 条硬错误 0 |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | ⬜ 等 B3.1e（落盘与重放要 store） |

**技术债变化：**

- 清掉一笔：`SessionHeader.CreatedAt` / `DelegationDepth` 无数值校验。
  `SessionHeaderRules.Snapshot` 现在四条都判，并把上界钉在 `2^53-1`。
- 清掉一笔：`UnknownSessionEvent.Data` 无序列化约束——**部分**。类型边界立住了
  （`Session.Append` 是唯一写入点），但 JSON 约束随 `C115`。
- 新增一笔：`Session.SeedEventState` 目前没有消费者。它的语义（"这份种子能不能就地采纳"）
  要等 JSONL 恢复路径才用得上；现在留着是为了让 `FromRestore` 的声明有落处，
  否则那个参数会变成一个纯装饰。
- 新增一笔：`NodePaths` 只实现了 `isAbsolute` 一条。如果后续需要 `join` / `resolve`
  （存储路径拼装，`C083` 的出口），不要在这里长出来——那是一个独立的小模块。
- 新增一笔：插件记录的"只有实验性包可以写"这条上游校验门（`verify-plugin-record-callers`）
  在本仓没有对应机制。生产代码里出现 `PluginRecords.Append` 只能靠评审挡。

下一批是 **B3.1e**：`SessionStore` 与 `Dsh.Scope`。
`Dsh.Session` 因此要加上对 `Dsh.Cordis` 的项目引用——`SessionStore` 是 cordis 服务，
`registerMessageProjection` 要 `ctx.effect`，`create` 要 `ctx.effect(function*(){ … })`
来保证"抛错的 `session/created` 监听器把挂载回滚"。那条注释里"刻意不引 `Dsh.Cordis`"
的理由（本批全部是纯函数）到那时就不成立了。

## 24. B3.1e：`Dsh.Scope` 与 `SessionStore`

**范围**：新建项目 `src/Dsh.Scope`（4 文件 889 行：`ScopeGraph.cs` 191 / `ScopeLayers.cs` 477 / `ScopedCarrier.cs` 128 / `Scope.cs` 93）与 `src/Dsh.Session/SessionStore.cs`（1,011 行）；`Dsh.Cordis` 加 79 行（`Context.Filtered` / `Context.ResolveListeners` / `EventService.Resolve`）。`test/Dsh.Scope.Tests` 新建（22 条），`test/Dsh.Session.Tests` 加 2 文件（+35 条 → 295 条）。本批 +57 条，全仓 **1,463 条全绿**。
差异 `C118`–`C122`，台账 **155 条（143 accepted / 12 gap）**。

### 一、`Dsh.Scope` 为什么先落，而且必须独立成项目

上游它是一个真包 `@deepseek-ai/dsh-scope`（`index.ts` 204 行 + `store.ts` 267 行，
两份 spec 共 511 行）。`cordis` 不认识它——反过来的方向才成立：它依赖 cordis 的
`Context` / `Fiber` / effect，而 cordis 对"作用域"一无所知。

塞进 `Dsh.Cordis` 会把"插件内核"和"会话路由"搅在一起，而后者只被上层
（`SessionStore`、后来的 agent 循环）需要。**分层约束只在被打破时才有声音**——
`Dsh.Ai` 零依赖那条不变量就是这么守住的，作用域同理。

本批把 `index.ts` 与 `store.ts` 一起落，因为它们共用一套"作用域身份"语义，
拆开会让项目文件与命名空间各改两遍。`store.ts` 的三个消费者（`tools` / `system-prompt` /
`commands`）都还没落，但 `store.spec.ts` 289 行本身就是判据——上游把它写成了规格，
于是"没有消费者"在这里不等于"没有对照"。

### 二、最贵的一处形状差异：过滤器挂在哪

上游 `ctx.emit(carrier, 'e', …)` 里，`carrier` 自己回答"哪些监听器该收到"。
它靠的是 JS 属性增强：`carrier` 上挂了一个 `[Context.filter]` 符号键方法，
而**任意对象**都能被挂上它。`scopeTarget` 的全部内容就是造一个这样的对象。

本仓的 `Context` 是封闭类型，没有属性袋；`Scoped<T>` 是不透明载体（这是设计，不是限制）。
于是只能翻过来：

```csharp
// 上游
ctx.emit(carrier, 'session/created', session)
// 本仓
ctx.Filtered(carrier.Admits).Emit('session/created', session)
```

接收者一侧提成 `IEventReceiverFilter { bool Admits(Context) }`，制造过滤器的位置
从"接收者上就地造"搬到"上下文一侧造一个短命子上下文"。**分发一侧的语义一字不差**：
`EventService` 仍然只问一句"这个过滤器是否放行这个监听器上下文"。
登记为 `C122`。

三件事别做错：带过滤器的上下文不要长期持有（它记着自己出生时的 fiber 与作用域）；
`ScopedCarrier.Admits` 的 `_base` 要先问（载体可以包在另一个接收者外面）；
判"有没有作用域"必须**沿 `ctx.Parent` 走**（下面第三节）。

### 三、两条关系方向相反

这是整个作用域设计里最容易写反的一处：

| 关系 | 方向 | 载体 |
|---|---|---|
| 注册视图（`ChainLayers` / `Merge`） | 沿链**向下**继承：子作用域看得见祖先的层 | `ScopeGraph.ChainOf` |
| 事件准入（`ScopedCarrier.Admits`） | 沿链**向上**扩展：打了标 A 的监听器收得到 A 的后代派发 | `ScopeGraph.ParentOf` 循环 |

两者共用同一张 `ConditionalWeakTable<object, Link> Parents`，但方向相反不矛盾：
"子能看见父的注册"与"父能收到子的事件"是同一棵树上的两条正常规则。
**写反的症状**是静默的——某个 agent 收不到自己子 agent 的事件，或者收得到别人的。

`ScopeGraph.Of(ctx)` 必须沿 `ctx.Parent` 显式走：上游标签挂在对象属性上靠原型链自然继承，
本仓不显式走链，`scope.ctx.Extend()` 出来的上下文会被判成无作用域，
于是它下面注册的一切都变成全局的——**这是本批最容易犯且最难发现的错**。

### 四、`NamedEntries` 的"代"

上游用的是一个 `Map`，且**清空时换一个新的**：

```ts
data.delete(name)
if (data.size === 0 && this.data === data) this.data = new Map()
```

这不是省内存，是**枚举器语义**：`for (const v of table.values())` 拿到的迭代器握着自己出生
那一代的 `Map`，于是表被清空之后它自然结束，而清空之后**又插进来**的条目它看不见。
C# 的 `List<T>` 枚举器在修改时抛异常、`Dictionary` 的顺序不稳，都不能直接用。
本仓用 `List<Entry>` + `Dictionary<string, Entry>` 双结构、删除打墓碑、清空换代。
测试里的观察方式是"先 `MoveNext` 一次拿到这一代，再撤销 + 重插，然后断言旧枚举器
`MoveNext` 返回 false"——只断言"看不见新条目"是不够的。

### 五、`Merge` 的位置必须保留首次出现处

上游 `merge` 用 `Map.set`：给已存在的键赋新值**不改变它在迭代序里的位置**。
"先删再插"会让被覆盖的名字跑到表尾。这不是洁癖：工具顺序是请求字节的一部分，
一个作用域覆盖了一个工具之后，模型看到的工具列表顺序会变——缓存前缀失效，且行为不一致。
`OrderedDictionary` 的索引器赋值保留位置，所以它是对的容器。

### 六、生成器 → 显式回滚：两处形状损失

上游三处用生成器拿到"抛出时跑已 yield 的清理"这条语义：

1. `ScopedLayers.effect`：`yield 清理` 之后还有一句 `if (notify) onChange()`——
   那个位置在**建立期**就跑完了，不是销毁期。
2. `SessionStore.create`：`yield enter(session)` 之后才 `announce(session)`——
   于是抛错的 `session/created` 监听器会让挂载回滚。
3. cordis 本身：`ctx.effect(function*(){…})`。

本仓 `Context.Effect` 一次性返回清理条目，没有"yield 之后继续说"。三处各自显式化：

- `ScopedLayers.Effect`：通知写在 `ctx.Effect(...)` **之后**；通知抛错时
  `handle.Dispose()` 再重抛。可观察序列（`notify` → `undo` → `notify`）与上游一致。
- `SessionStore.Create`：**进入 → 登记清理 → 公告**三段拆成"`Enter` / 一次 `Effect` / `Announce`"。
  顺序不能动：清理必须先登记进 owner 的 fiber，否则公告期间的卸载（创建监听器把 owner
  卸掉）找不到它，挂载就泄漏了。这一条在实现里被抓出来过一次（见第八节）。
- `Fork` / `Prepare` 不受影响。

### 七、`SessionStore` 的六件事，各有一处会写错

| 事 | 会写错的地方 |
|---|---|
| `create` | 清理登记与公告的顺序（第六节）；`already exists` 的判据不能被上一次失败卡住 |
| `prepare` | 头字段"缺席"与"空值"必须不同：上游用条件展开，本仓用 `null` 表示缺席 |
| `enter` | 要**重新**查一次 id 冲突与"已挂在别处"：`prepare`/`enter` 之间可以插任意工作 |
| `announce` | 先标记再分发；`Announcing` 期间的重入与卸载都要被挡住/推迟 |
| `flush` | 先把每个监听器**同步调起来**再一起等；全部跑完才抛第一个失败（按注册序） |
| `fork` | 继承长度只数复制来的源事件，不含合成收尾；id 冲突判据排在边界判据之前 |

另外两处结构上的：

- **附着表是模块级的**（`static ConditionalWeakTable`），不是每存储一份。每存储一份的话，
  一个会话同时挂两个存储时第二次看不见第一次，于是它覆盖发布钩子，而第一次的卸载之后
  会去删别人的条目。
- **`Session.Publication` 是唯一钩子**（`C117`）。上游用模块私有 `WeakMap` 做到"公开出去
  谁也不认识谁"，本仓用 `internal` 属性 + `InternalsVisibleTo`，等价的是"外部写不了"，
  不是"看不见"。`DetachEntered` 要把这个属性清空——不清的话，摘掉之后的追加还会往监听器里送。

### 八、被测试抓出来的错误

| 用例 | 症状 | 根因 |
|---|---|---|
| `Create_RollsBackWhenItsOwnerUnloadsFromTheCreatedListener` | 会话还在存储里 | **实现错**：清理登记放在公告之后，于是公告期间发生的卸载找不到它。上游能靠"yield 在公告之前"拿到这条；本仓必须把三段拆开 |
| `Announce_RejectsDirectAndReentrantRepeats` / `Detach_RequestedDuring…` / `Create_PairsAPartial…` / `Detach_ContainsSyncAndAsync…` | 创建监听器跑了两次、销毁通知一条不发 | **实现错（批量替换手滑）**：`EmitDisposed` 里分发的是 `session/created`。四条测试同时红把这一处暴露出来——它自己那一条（`Detach_ContainsSyncAndAsync…`）只报"`heard` 为空"，看不出根因 |
| `Prepare_RejectsInvalidScalarMeta` | 期望 `ArgumentOutOfRangeException`，实得 `InvalidOperationException` | **测试错**：头的校验复用 B3.1d 的 `SessionHeaderRules`，它抛的是 `InvalidOperationException` + 文案。我按"数值越界该是 `ArgumentOutOfRange`"想当然了 |

三条里两条是实现错，方向与 §22/§23 相反。共同点：**四条测试同时红比一条红更容易定位**——
一条红时人会先怀疑测试。

### 九、`C118` – `C122`

| 编号 | 内容 | 状态 |
|---|---|---|
| `C118` | 创建元数据的十三个校验：九个由类型系统承担 | accepted |
| `C119` | typert 服务查找器（session 资源）没有对应物 | gap |
| `C120` | fork 边界的两条判据在本仓不可达 | accepted |
| `C121` | 诊断文本的异常类型名（`Error:` → .NET 类型名） | accepted |
| `C122` | 分发过滤器的挂点翻转（第二节） | accepted |

`C120` 值得单独说：上游那里的四条输入里有三条（`-1`、`0.5`、`2^53`）在本仓
**构造不出来**，因为 `SessionSeq` 的构造函数已经把"非负安全整数"钉在类型上。
第四条（日志序号与下标不一致）也构造不出来——`Session` 的日志私有且只经 `Append<T>` 增长。
两条都保留在实现里：代价是一次比较，而它挡的是"未来某批引入可增量改写的日志"这种真错。

### 十、判据对照与技术债

| 判据 | 状态 |
|---|---|
| ① 零凭据跑通一次完整流 | ✅ 沿用 |
| ② 三类流与语料逐字节一致 | 🟨 不变 |
| ③ 回放能喂 `IChatClient` 并被消费 | 🟨 不变（等 B3.5） |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 差异账无空口 accepted | ✅ 155 条硬错误 0 |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 **本批把缺的那一半补上了**（存储 + 作用域 + 四条事件）。仍缺 JSONL 读写器，所以"落盘再重放"还不能逐字节比 |

**技术债变化：**

- 清掉一笔：`C117` 的消费者。`ISessionPublication` 现在有真实实现（`SessionEntry`）。
- 新增一笔：`SessionStore.Create` 的 `caller` 参数是**显式的**（`C001`/`C037` 那条根因）。
  漏传它是静默的——会话挂在存储的 fiber 上，插件卸载了会话还在。目前靠注释与一条
  专门用例（`Detach_HappensWhenTheCreatingFiberIsDisposed`）守，没有类型手段。
- 新增一笔：`ScopeGraph` 的两张 `ConditionalWeakTable` 是**进程级**的，没有清理入口。
  弱表本身不延长对象生命，但"某个作用域键被回收之后，它的链上的环检查"这件事没有测试。
- 新增一笔：`Observe` / `ObserveRejection` 用 `ContinueWith(ExecuteSynchronously)` 观察
  监听器返回的任务。已经完成的任务会被同步观察到（测试依赖这一点），但**尚未完成的任务
  会在线程池上记警告**——那时 `Logger` 的 sink 可能已经换了。上游用微任务，时序更确定。
- 新增一笔：`SessionStore.Plugin` 是一个静态 `Plugin` 实例。把它挂两次会造出两个存储、
  第二次 `Provide` 会抛——错误出在装载期而不是构造期，能接受，但不是一个有意的设计。

下一批是 **B3.1f**：JSONL 读写器（`C112` 的最后一块 + `C115` 的源头校验 + `N013` 的迁移链入口）。
判据 ⑧ 要等它落地才谈得上"逐字节"——现在能比的只有内存里的日志，不是磁盘上的字节。

## 25. B3.1f：`Dsh.Session.Format`（版本化头、相邻迁移链、编解码目录）

**范围**：新建项目 `src/Dsh.Session.Format`（11 文件 2,379 行：`SessionJsonValue.cs` 475 /
`SessionFormatChain.cs` 388 / `SessionFormatCatalog.cs` 360 / `SessionFormatMigrationTypes.cs` 319 /
`SessionFormatTypes.cs` 196 / `SessionFormatJson.cs` 164 / `SessionJsonText.cs` 144 /
`SessionFormatHeader.cs` 115 / `SessionFormatLogFilename.cs` 79 / `SessionFormatEvent.cs` 82 /
`SessionFormatExceptions.cs` 57）与 `test/Dsh.Session.Format.Tests`（5 文件 1,070 行，27 条）。
上游对照是 `packages/session/session-format`：945 行 src + 758 行 tests（`catalog.spec.ts` 368 /
`chain.spec.ts` 302 / `filename.spec.ts` 31 / `json.spec.ts` 57）。
本批 +27 条，全仓 **1,490 条全绿**（14 个测试工程）。差异 `C123`–`C127`，台账 **160 条（148 accepted / 12 gap）**。

### 一、为什么它必须独立成项目，而且必须在 JSONL 之前

上游这一层的上下游关系是单向的：

```
packages/core/session        ← 活会话（内存日志 + 表面）        ← 我们的 Dsh.Session
packages/session/session-format ← 磁盘形状（版本、JSON 值、相邻迁移）
packages/session/session-format-v0-to-v1 … v3-to-v4 ← 四个相邻边
packages/session/session-persistence        ← 存储契约
packages/session/session-persistence-jsonl  ← 真实现（5,068 行 + 7,700 行测试）
```

`core/session` **一次都没引用** `session-format`。所以 `Dsh.Session.Format` 只引
`Dsh.Cosmokit`（要 `Optional<T>` 与 `JsNumbers`），不引 `Dsh.Session`——这一层不认识
`TurnStartEvent` 那套具名子类，它只认识"一个带 `type`/`seq`/`time`/`data` 的 JSON 对象"。
**这正是 v0 的日志能被今天的代码读出来的原因**：格式层若依赖事件联合，每加一种事件
就得改格式层，而格式层的改动意味着旧日志的读取路径也变了。

同一理由决定了批次顺序：`session-persistence-jsonl` 是 5,068 行源码加 7,700 行测试
（`jsonl.spec.ts` 单独 2,892 行），还带 zstd、文件租约（win32）、世代轮转与
catalog 迁移四个独立子系统。把它和格式层塞进一批，等于让"链能不能正确编译"
和"租约在 Windows 上怎么抢"共用一个红灯。所以 B3.1f 只做格式层，
迁移边（v0→v1 … v3→v4）与持久化各自成批。

### 二、值模型是闭的，于是七条校验消失了

上游 `snapshotJsonValue` 是一个显式栈遍历，用来自证"这个值过一趟
`JSON.stringify` / `JSON.parse` 不会变"。它拒七类东西，外加三条数字：

| 上游拒绝的东西 | 本仓 |
|---|---|
| `undefined` 成员 | 造不出（值模型里没有） |
| 稀疏数组 | 造不出（`SessionJsonArray` 没有空槽概念） |
| Symbol 键 | 造不出 |
| 非枚举属性 | 造不出 |
| 挂在数组上的属性 | 造不出 |
| 自定义原型 | 造不出 |
| 循环引用 | 造不出（要递归构造一个包含自身的不可变对象） |
| `NaN` / `±Infinity` / `-0` | **可达**：`SessionJsonNumber.Of(double)` 三条拒绝 |

前七条不是"我们没实现"，是**类型上不存在**：`SessionJsonValue` 只有六个子类，
没有接收任意 CLR 对象的入口。所以 `snapshotSessionFormatJson` 整体不移植，
`sessionFormatCount` 里 `Object.is(-0)` 那一半也一并消失（`C123`）。

这不是偷懒，是**判据归位**：把校验写在一个永远不会被调用的函数里，它的测试只能测
"我写的那条 throw"，而"上游到底怎么判"永远没有对照。真正留下来的那三条在
构造期生效——也就是 `C115` 要的"在写入之前拒"，只是比"写入"更早。

### 三、键序就是字节，所以对象必须有序

`SessionFormatHeader extends SessionFormatJsonObject` 这件事有两层后果，两层都被低估：

1. **未知键必须穿过每一次迁移。** v1 的头带 `agentPreset`，v2→v3 的迁移要看它
   （`'code'` → `'ptc'`）。做成只有已知字段的 record，第一次跨版本就把没列出的一律丢掉。
2. **`{ ...header, version: 1 }` 不改变既有键的位置。** JS 的赋值给已有键写新值时保留首次出现处。

第 2 条最容易被当成排版问题。它不是：键序会一路走到磁盘字节，而这份字节是判据 ⑧ 的对象。
用 `Dictionary` 会让顺序不稳，用 `OrderedDictionary` 的"先删再插"会把 `version` 挪到表尾——
两种写法在内存里都对，写出来的日志差几个字节，而**差字节的日志不是等价的日志**。

所以 `SessionJsonObject` 用"数组 + 键到下标"两张结构（`SessionJsonEntries`）：

```csharp
// 重复键取后到者、保留首次出现的位置——JS 赋值与 JSON.parse 的规则
if (_positions.TryGetValue(key, out var at)) { items[at] = new(key, value); continue; }
_positions[key] = items.Count;
items.Add(new(key, value));
```

而"展开"这个动作落在类型上：`With(key, value)` 在基类是 `virtual`、在
`SessionFormatHeader` / `SessionFormatEvent` 里按**协变返回**重新声明，于是
`header.WithVersion(3)` 的静态类型还是头，不需要向下转型，也不可能在改的中途丢掉校验（`C124`）。

### 四、相邻链：三件事各管一段失败语义

`createStream` 的骨架只有十几行，但每一行都有一个"写反了会静默"的地方。

**(1) 只许相邻。** `to === from + 1` 在 `Define` 里查。允许跳版声明的话
"v0→v2"与"v0→v1→v2"会同时存在，两者一旦不一致，日志能不能读就取决于当初是谁写的。

**(2) 阶段链是倒着包的。** 最后一条边的输出是调用方的通道，第一条边的输入才是流的入口：

```csharp
var downstream = output;
for (var index = entries.Count - 1; index >= 0; index--)
    downstream = new ChainedMigrationContext(entries[index], downstream);
```

**(3) `Finish` 是顺着收的。** 每一段的 `Finish` 把尾部项交付给**下一段**，所以必须从最上游
往下游走；反了就是"下一条边已经收完尾，又收到一批项"。返回值只认最后一段的那个——
中间那些返回值的唯一作用是推进链条。

**(4) `headerInheritedEventCount` 是承诺。** 阶段可以声明"我读完正文之前就知道目标切点"
（多数相邻边都能），那就必须在 `Finish` 里返回同一个数，否则抛
`changed its predeclared inherited cut`。没声明表示"要读完才知道"，于是下游拿到 `Unset`，
只能等文件末尾。

**(5) 版本核对在 `catch` 外面。** 三个动作里只有两个被包成"读不懂这份日志"：

| 动作 | 抛出的东西 | 为什么 |
|---|---|---|
| `migrateHeader` / `createStage` / `validateTargetHeader` / `transformEvent` / `transformRun` / `finish` | `SessionFormatUnsupportedMigrationException` | 这条边理解不了这份 vN 数据 |
| "头返回了 v0，而这条边声明的是 v1" | `SessionFormatException`（原样透出） | 这条边没遵守自己的声明，是编程错误 |

把后者也吞成"读不懂"，症状是真正的 bug 被报告成"用户的日志有问题"。

### 五、目录：每一段都必须既有 codec 又有边

`SessionFormatCatalog.Create` 构造期查三件事：每个版本恰好一个 codec、
0 到当前版本一个不缺、没有比当前更新的。理由是"能不能读这份日志"是**关于这个构建**的
问题，与具体哪一份日志无关——缺 v0 的 codec 意味着这份构建根本读不了最老的会话，
应该在装配阶段就炸，而不是等第一个用户打开旧会话。

两个还原器（`restoreCurrent` 与 `restoreTransformedCurrent`）的分工也在这层：

- `validation: 'current'` → 走今天最新的校验（当前构建写出来的东西，必须满足今天的规则）；
- `validation: 'transformed'` → 走**已发布的那一版**校验（迁移产物是历史数据，
  拿今天新增的规则去卡它，会把"当年合法的日志"判成损坏）。

当前格式的输入在两种取值下都**跳过后置还原**——它已经是当前形状了。

### 六、头分类：四态，而且不抛

`readHeader` 的返回值是一个四态结论，不是一个异常：

| 状态 | 含义 | 谁的话 |
|---|---|---|
| `current` | 就是当前格式 | — |
| `migration-required` | 可读，要迁移 | — |
| `unsupported` | 懂它是什么版本，但没迁移路径（通常是太新） | "升级" |
| `malformed` | 连版本号都读不出来 | "报 bug" |

"版本太新"不是错误，是**一个正常且常见的结论**（装了新版写了日志，又回退到旧版）。
把它做成异常，上层就只能在 `catch` 里靠消息文本区分"升级"与"报 bug"。

所以 `readHeader` 捕获**所有**异常——上游写的是 `catch (error: unknown)`，
本仓照抄。一份坏 JSON 在不该炸的地方炸出来，症状是"打开旧会话直接崩"。

类型上有一处刻意的取舍：四个状态里有三个共享 `storedVersion`/`targetVersion`、
两个共享 `reason`、两个共享 `header`。拆成四个子类（像 `SessionEvent` 那样）会让
"取一个所有分支都有的字段"变成一次又一次向下转型。这里改成**私有构造 + 三个工厂**：
外面造不出"有 header 又是 malformed"这种组合，读的一方直接拿想要的字段。

### 七、本批的五个"不可达"

`C125` 把五处上游校验标成不可达，理由都是**造不出非法值**：

| 上游断言 | 本仓为什么不可达 |
|---|---|
| `count` / `safeInteger` 拒 `-0` | `SessionJsonNumber` 不可能是负零（构造期已拒） |
| `sessionFormatLogFilename(-0)` / `(1.5)` | 参数是 `long` |
| `createStream` 的 `stored version = -1` | `SessionFormatHeader` 构造期就拒负版本 |
| 还原器交回一个没有 `id` 的头 | 造不出这种头（构造函数要求 `id` 是字符串） |
| `snapshotSessionFormatHeader` 的"必须是对象"在 `With` 之后 | `With` 只存在于已经是头的实例上 |

这条纪律值得单独写下来：**把它们写成代码再补一条测试，测的只是"我写的那条 throw"。**
它会长成"看起来在校验、其实从不执行"的样子，比没有更糟——而它恰好会让覆盖率好看。

代价只有一处：`With` 的校验进的是构造函数，失败消息用默认标签 `Session header`，
而不是上游那样的调用点标签（`format v0 header id must be a string`）。
所有走 `Snapshot(value, label)` 的路径仍然带调用点标签，而 `With` 只在迁移包里用。

### 八、测试怎么写的

27 条，5 个文件，映射关系逐条可查：

| 本仓文件 | 上游 spec | 条数 |
|---|---|---|
| `SessionFormatChainTests.cs` | `chain.spec.ts` 8 条 | 8 |
| `SessionFormatCatalogTests.cs` | `catalog.spec.ts` 10 条 | 10 |
| `SessionJsonValueTests.cs` | `json.spec.ts` 5 条（七条不可达，补了两组本仓独有的性质） | 7 |
| `SessionFormatLogFilenameTests.cs` | `filename.spec.ts` 2 条 | 2 |

两处换了写法，都记在 `C125` 里："非 Error 的抛出物"改成"非格式异常"、
"还原器交回残缺头"只剩版本号那一半。

替身的设计是这一批的第二个收获。`StubStage` 的默认行为是**恒等转发，且声明了切点就守住它**
（照上游的 `identityStage`）：于是"哪一条边把切点搞错了"在测试里只表现为**一条**断言失败，
而不是"后面所有断言一起红"。

### 九、这一批之后

判据 ⑧ 仍然是 🟨，但缺的东西变得更具体了：现在能比的是**内存里的 JSON 值对象**，
不是**磁盘上的字节**。差的正是:

1. `SessionJsonValue` → UTF-8 文本（`JSON.stringify` 的字节，含 `JsNumbers` 与转义规则）；
2. JSONL 的行分隔、末尾换行、坏行恢复策略；
3. 世代文件名与目录枚举（`SessionFormatLogFilename` 已经有了，但还没有人用它读写）；
4. 四个相邻迁移边（`N013`），它们才让 v0 日志真的变成 v4。

下一批 **B3.1g** 先做 4 里的第一条（`session-format-v0-to-v1`，2,869 行 src）。
理由：迁移边是**纯函数**（给定事件 → 给定事件），判据最硬、回归最快；而 JSONL 那一半
带着文件系统、租约与压缩，把两者混在一批里，一旦红就分不清是"迁移算错了"还是"文件没写完"。
读完码之后把四条边再拆成"v0→v1"与"v1→v4"两批：前者带**物理解码器**（磁盘行形状），
后者只改已经解析出来的事件——两件事的判据根本不是同一类（见 §26 一）。

**判据进度：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 160 条硬错误 0 |
| ② 上游 spec 逐条对照 | 🟨 格式层 25 条已对完；迁移边与 jsonl 未做 |
| ③ 分层不变量 | ✅ 全绿 |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 值模型层可对，磁盘字节未做 |

**技术债变化：**

- 新增一笔：调试串 `SessionJsonText` 与将来的落盘写入器是**两份**转义实现。
  它现在只服务 `ToString()`，但两份转义迟早会漂——落盘写入器落地时必须让
  `SessionJsonText` 变成它的薄包装，否则"断言消息里对、磁盘上错"是必然结局。
- 新增一笔：`MaxSafeInteger` 在本仓有**三份**（`Dsh.Ai.RetryPolicy`、`Dsh.Session.SessionPositions`、
  `Dsh.Session.Format.SessionFormatJson`）。格式层不许引 `Dsh.Session`，这一份是必须的；
  前两份之间应该合流。
- 新增一笔：`Plan()` 用 `(int)from` 切片。合法取值被 `CurrentVersion` 的上界约束，
  但缺一条显式断言——一个 `CurrentVersion = int.MaxValue + 1` 的目录会在构造期
  死在一个长度等于 `int.MaxValue` 的循环上。
- 新增一笔：`SessionFormatHeader` 的四个可选项（`Cwd` / `ParentSession` / `Origin` /
  `AgentPreset`）是"宽松"的（非字符串一律当缺席）。这在所有 `!==` 判断里等价，
  但迁移包的 `=== undefined ? {} : { key: value }` 写法会**丢掉**一个类型不对的值——
  与上游"照样写回去"不同。要原值必须走 `Get(key)`。

## 26. B3.1g：`Dsh.Session.Format.V0ToV1`（已发布 v0/v1 物理格式与第一条迁移边）

**范围**：新建项目 `src/Dsh.Session.Format.V0ToV1`（8 文件 4,418 行：
`ReleasedV0PayloadValidation.cs` 1,619 / `ReleasedV0Relationships.cs` 890 /
`SessionFormatV0ToV1Migration.cs` 645 / `ReleasedV0Codec.cs` 613 / `ReleasedV0Validation.cs` 294 /
`ReleasedV0Keys.cs` 186 / `ReleasedV0Js.cs` 121 / 工程属性）＋
`src/Dsh.Session.Format/SessionFormatPaths.cs` 50 行（`isAbsolute`），以及
`test/Dsh.Session.Format.V0ToV1.Tests`（6 文件 1,191 行，58 条）。
上游对照是 `packages/session/session-format-v0-to-v1`：2,869 行 src（`payload-validation.ts` 1,062 /
`relationships.ts` 497 / `migration.ts` 448 / `codec.ts` 322 / `validation.ts` 217 /
`dispositions.ts` 131 / `validation-helpers.ts` 33 / `src/testing` 146）＋ 2,458 行 tests。
本批 +58 条，全仓 **1,548 条全绿**（15 个测试工程）。差异 `C128`–`C130`，台账 **163 条（151 accepted / 12 gap）**。

### 一、四条边被拆成两批，因为判据不是同一类

`N013` 原来写成"v0→v1 到 v3→v4 一次做完"。读完码之后这个切法是错的：

| 包 | src | 里面有物理解码器 | 它读什么 |
|---|---|---|---|
| `session-format-v0-to-v1` | 2,869 | **有**（`codec.ts`，`type:"session"` 头、`seedLength`、三行压缩） | 磁盘上的行 |
| `session-format-v1-to-v2` | 1,256 | 有（但行形状与 v0 同） | 磁盘上的行 |
| `session-format-v2-to-v3` | 815 | 无 | 已解析的事件 |
| `session-format-v3-to-v4` | 1,675 | 无 | 已解析的事件 |

前两条的判据是"这一行**形状**对不对"（行切点、压缩展开、`sourceEventSeqs` 的区间对）；
后两条的判据是"这个**事件语义**要不要改写"。前者一旦算错，症状是"这份日志读不出来"；
后者算错，症状是"读出来了但内容不对"。混在一批，红灯分不清是哪一类。

于是 B3.1g 只做第一条，剩下的三条留给 B3.1g2。

### 二、物理头与逻辑头是两个不同的东西

磁盘上的头：

```json
{"type":"session","version":0,"id":"…","createdAt":7,"seedLength":2,"delegationDepth":0}
```

解出来的逻辑头：

```json
{"version":0,"id":"…","createdAt":7,"isSeeded":true,"delegationDepth":0}
```

三处差异都不是改名：`type` 被吃掉、`seedLength` 变成 `isSeeded`、`parentSession` 的**位置**夹在
`cwd` 与 `isSeeded` 之间。最后一条最容易被当成排版：逻辑头的键序会一路走到下一次写出的字节里，
而"下一次写出的字节"是判据 ⑧ 的对象。所以构造逻辑头时用的是**有序成员列表**，不是对象字面量的顺序。

`seedLength` 缺席与 `seedLength: 0` 是**两件事**：前者是"这份日志没有种子"，后者是"有种子但空"。
上游用 `record['seedLength'] === undefined` 区分，于是 `isSeeded = seedLength !== undefined` ——
一个显式写下的 `0` 会让 `isSeeded` 为真。这条在 `C115` 的"空种子也算有种子"里已经出现过一次。

### 三、紧凑行：唯一"不展开就穿过去"的东西

v0 磁盘上有三行压缩：`text-chunks` / `reasoning-chunks` / `tool-call-chunks`。
一行代表 N 条 `assistant/chunk`，N 由载荷数组的长度决定，时间由 `dt` 数组累加。

`TransformRun` 对它的处理是**原样转交**，不展开。理由不是省事：这份日志本来就是为了
"上下文爆掉时还能读回来"才写的，把它拆成 N 个对象再拼回去是一次 N 倍内存峰值——
而紧接着的 v1→v2 就要把它重新压成 v1 的形状。中间那次展开纯属白做功。

判据落在展开的结果上：`seq` 从 `seq0` 起严格连续，`time` 从 `time0` 起按 `dt` 累加，
`chunk` 的键序是 `type, index, text`／`type, index, id, name?, argumentsDelta`。
`dt` 的长度必须恰好是载荷长度减一——少一个或多一个都是坏行，而不是"按短的算"。

### 四、可恢复模式的规则是"读到 turn 边界就放弃"

`scanRows(recoverable)` 有记忆，而且记忆的形状不寻常：

1. 任意一行解码失败 → **记下第一个错误**（`??=`，后来的不覆盖），返回；
2. 之后的每一行仍然继续解（为了认出 `turn/end`），但一旦认出来就**立刻抛那个旧错误**；
3. 序号不稠密 → 记成错误（这次是赋值不是 `??=`），同样在 `turn/end` 处抛。

第 2 条是整段里最容易被写漏的。跳过一条坏行继续读，等于在一个 turn 中间断开：
构造出来的会话表面缺了半轮工具调用，而且**不报错**。宁可说"这份日志在 seq N 之后不可读"，
也不给一份看起来正常、实则残缺的表面。这个策略只在文件尾部被截断时才真正生效。

压缩行不参与第 2 条：它的 `type` 是 `text-chunks`，永远不可能是 `turn/end`。

### 五、归一化是一条九段流水线，顺序即行为

`normalizeReleasedV0Event` 把一条 v0 事件依次喂给九个函数，每个都"读一遍、可能换一份 data"：

```
compact/* → compaction/*  ─┐
断言不支持的旧类型          │
turn/start 丢 trigger       │
turn/end 补 abort cause     ├─ 每一步都可能返回**新对象**
request/header 丢 prefix    │
steering/message 折成 user  │
llm/retry 补 retryId        │
compaction 补 compactionId  │
message 补 id 与 message 体 ┘
```

顺序不能调。两个具体原因：

- `compaction/*` 的改名必须最先做，否则后面三条「补 compactionId」认不出这是压缩事件；
- `steering/message` 必须在 `message` 那一步**之前**折成 `user/message`，
  否则 `NormalizeMessage` 的 `user/message` 分支看不到它，补出来的 id 会与折叠时用的那个不一致。

最后一步之后才跑 `assertReleasedEventPayload(message, 0)`。也就是说 **disposition 那 51 张表
描述的是"归一化之后应该长什么样"**，不是"v0 磁盘行长什么样"——v0 的行里
`user/message` 往往只有 `content` 与 `source`，`id`/`role` 是补出来的。

### 六、补出来的 id 必须确定性，而且必须跨行复用

三个 id 生成器：

| 补什么 | 形式 | 为什么要确定性 |
|---|---|---|
| 消息 id | `legacy-message:{sessionId}:{seq}` | 同一份日志迁移两次要得到同一串字节 |
| 重试 id | `legacy-retry:{sessionId}:{seq}` | 同一条策略链上的多次重试共用一个 id |
| 压缩 id | `legacy-compaction:{sessionId}:{seq}` | `summary`/`end`/检查点消息都要认它 |

"跨行复用"是真正难的那一半，靠的是阶段实例上的三张表：

- `MessageIds`（seq → id）：一条 `surfaceOp: replace` 的 `tool/result` 要引用**被它遮住的**
  那条消息的 id，而那条消息自己可能也是补出来的。表丢了就只能抛
  `tool/result {seq} replacement cites a message without identity`。
- `RetryIds`（策略键 → id）：策略键是 `[turn, step, provider, policyKey]` 各自
  `JSON.stringify` 之后用 `\0` 连起来。用 JSON 而不是 `String()` 是因为 `1` 与 `"1"`
  必须落成两个键；用 `\0` 而不是 `:` 是因为这些字段里可以有冒号。
- `CompactionId`（单值）：`session/end-seed` 清空它（继承事务结束），`compaction/end` 也清空。

三张表都是**阶段状态**，不是每行重算——这也正是迁移边不能是无状态纯函数的地方。

### 七、三个"这个构建读不懂"被明确判成不支持

`request/header-delta`、`mode/set`、以及 `request/header` 的 `reason: "fallback"`
抛的是 `SessionFormatUnsupportedMigrationException` 而不是 `SessionFormatException`。
它们不是"日志坏了"，是**曾经存在、后来被删掉**的语义。两者的区别在于上层要对用户说什么：
"报 bug"还是"这个版本不带这条路"。把后者谎称成前者，用户会去找一个不存在的 bug。

同一理由下，"v0 里出现未知历史事件类型"也走 Unsupported：
`format v0 contains unknown historical event type … ; migration refuses unknown historical events even when ignorable`。
**`ignorable: true` 在迁移路径上不救它**——静默跳过会让表面少一块，而少的那块没人会发现。

### 八、关系状态机守的是"构造出来的表面是对的"

`AssertReleasedArtifactRelationships` 是唯一一个必须把整份日志顺序走一遍的校验。
它维护十二个状态：`openTurn` / `openStep` / `openStepProvider` / `nextTurn` / `nextStep` / `surface` /
`openCompaction` / `retries` / `retryStarts` / `ptcRoots` / `ptcStarts` / `toolLifecycles` / `commandRuns`。

四条不那么显然的规则：

1. **`turn/end` 先查未闭合的工具，再查未闭合的 step。** 顺序决定用户在日志里先看到哪一句。
2. **`tool/result` 的"精确修复"是逐字匹配的。** 一条工具调用被广告过却没被真调起来时，
   唯一合法的结果是 `ToolNotStartedError` + `TOOL_NOT_STARTED` + 消息 id 恰好是
   `interrupted-tool-result-{callId}-{seq}` + 载荷恰好一句固定英文。
   放宽成"有 error 就行"会让"工具真的炸了"与"工具没来得及开始"混成一件事。
3. **`applySurface` 要求替换的 `sourceEventSeqs` 覆盖被遮住的每一个表面节点。**
   漏一个就意味着有一条消息既不在新表面上、也不在引用列表里——它凭空消失了。
4. **继承前缀里的未闭合压缩不算错。** `session/end-seed` 之前的 `compaction/start`
   如果没有配对的 `end`，属于被中断的上一代生命周期；这段判断要先扫一遍全表
   （`inheritedOrphanCompactionStarts`），没法边走边判。

### 九、被测试抓出来的错误

两条红，一条是测试错、一条是实现错——这次两个方向都出现了。

**测试错**：`RejectsDescendingSourceEventSeqRanges` 期望"必须严格递增"，实际报的是
"exceeds its event seq"。原因是那组数据 `[[1,2], 0]` 在跑到排序检查之前就先超长了
（`[1,2]` 展开成 2 个成员，`maxEntries` 也是 2，再加一个标量就撑破）。
上游同样先报"太长"——**期望值又是想来的，不是从上游读来的**。修法是把总长压到恰好等于
事件自身的 `seq`，让排序检查成为第一道会失败的检查。

**实现错**：`isExactToolNotStartedRepair` 里我把 `event.data` 当成了消息本身，
于是去读 `data.id`，而那个键在工具结果载荷上根本不存在——"精确修复"永远判假。
上游那三行是 `const data = event.data; const message = data['message'];`，
**差一层跳转**。这条红是测试抓出了实现，方向少见，记在这里。

**数错**（不是红，是写验收表时自己发现的）：我在 `03-acceptance.md` 里写"四个 spec 共 74 条"，
实数是**五个 spec 共 63 个 `it(` 块**。两个错叠在一起——漏了 `legacy.spec.ts`，又把
`it.each` 的表行和 `it(` 块混着数。重新按口径量：

```text
codec.spec.ts          it(非 each)= 7   each 表 [12,9,7] -> 35
legacy.spec.ts         it(非 each)= 8   each 表 [11,3]   -> 22
migration.spec.ts      it(非 each)=10   each 表 []       -> 10
relationships.spec.ts  it(非 each)=23   each 表 [8]      -> 31
validation.spec.ts     it(非 each)=15   each 表 [5]      -> 20
合计                   63 块 / 7 张表 / 展开后 118 条
```

**今后写"上游有多少条"必须带口径**：报 `it(` 块数就只说块数，报执行条数就说明表已展开。
这次是我自己核出来的，不是测试抓出来的——"测试错实现对"已经十九次，**数错不进门禁，
只能靠写下来时先数一遍**。

### 十、技术债

- **`SessionFormatPaths.IsAbsolute` 是第二份。** `Dsh.Session.NodePaths` 有一份一摸一样的
  平台分表。格式层不许引 `Dsh.Session`，所以这一份必须存在；两份之间应该合流成
  `Dsh.Cosmokit` 里的一个类型（它同时是 `Dsh.Ai` 的零依赖层，位置合适）。
- **JS 空白集合是第三份。** `ReleasedV0Js.Trim` 按规范逐个列出 `WhiteSpace + LineTerminator`，
  与 `Dsh.Ai` 的那次分歧处理是同一件事的第三个副本。
- **`ReleasedV0Relationships` 的十二个局部变量塞在一个方法里。** 890 行里有一半在这一个
  方法体内。拆成小状态对象能读，但拆错会让"顺序即行为"变得难看出来；暂时留在原地。
- **`AssertCurrentSurfaceSpan` 对缺字段直接 `return`。** 上游会在这之前就把载荷校验完，
  所以"缺 `shadowedSeqs`"到不了这里；本仓单独调用这个函数时会静默通过。
- **`ReleasedV0EventDispositions.Types` 的排序与上游不同**（`C128`）。这份清单不参与判定，
  但"稳定"这件事本身在下游可能有隐含依赖，等真有人用它排序时再处理。
- **`FrameText` 的比较依赖 `SessionJsonText.Render`。** 标题请求那句 `JSON.stringify(selected)`
  必须与 JS 逐字节一致，而 `SessionJsonText` 仍然是"调试串"身份（`C126` 那笔同源债）。

### 十一、下一批

**B3.1g2**：`session-format-v1-to-v2`（1,256 src / 1,989 tests）、`v2-to-v3`（815 / 2,057）、
`v3-to-v4`（1,675 / 3,073）。这三条都没有自己的物理解码器（v1→v2 的那个与 v0 同行形状），
判据是"事件语义改写对不对"，可以直接对着上游 spec 逐条搬。

**B3.1h**：JSONL 读写器（`C112` 最后一块）。判据 ⑧ 到那时才谈得上"逐字节"。

**判据进度：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 163 条硬错误 0 |
| ② 上游 spec 逐条对照 | 🟨 格式层 25 条 + v0/v1 边 63 块（展开 118 条）已对完；v1→v4 与 jsonl 未做 |
| ③ 分层不变量 | ✅ 全绿 |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 值模型层与 v0 物理行可对，磁盘字节未做 |

## 27. B3.1g2（第一切）：`Dsh.Session.Format.V1ToV2`（chunk 收进 attempt）

**范围**：新建项目 `src/Dsh.Session.Format.V1ToV2`（6 文件 2,075 行：
`SessionFormatV1ToV2Migration.cs` 945 / `ReleasedV2Codec.cs` 454 / `SessionStreamPacking.cs` 359 /
`ReleasedV2Validation.cs` 255 / `ReleasedV2Dispositions.cs` 62 / 工程属性）＋
`test/Dsh.Session.Format.V1ToV2.Tests`（8 文件 3,122 行，60 条）。
上游对照是 `packages/session/session-format-v1-to-v2`：1,256 行 src（`migration.ts` 695 /
`codec.ts` 252 / `validation.ts` 163 / `testing/validation.ts` 105 / `dispositions.ts` 34 / `index.ts` 7）
＋ 1,989 行 tests（`migration.spec.ts` 1,251 / `validation.spec.ts` 444 / `codec.spec.ts` 294）。
本批 +60 条，全仓 **1,608 条全绿**（16 个测试工程）。差异 `C131`–`C132`，台账 **165 条（153 accepted / 12 gap）**。

### 一、这条边换的不是版本号

v0→v1 是恒等边：磁盘行形状不变。v1→v2 换掉了"一次模型尝试在日志里长什么样"：

| | v1 | v2 |
|---|---|---|
| 一次尝试 | N 条并列的 `assistant/chunk` | 一条 `assistant/attempt`（失败、无产出）或一条带 `stream` 的 `assistant/message`（成功） |
| 头的种子信息 | `seedLength?` | 必填 `isSeeded` |
| 继承切点 | 头里那个数（会撒谎） | 正文里最后一条 `inherited:true` 的 `session/end-seed` |

**于是日志的事件条数会变，序号必须重排。** 这是本批与前面所有批最不一样的地方：
v0→v1 的九段归一化只改单条事件的形状，而这里要维护一张"旧序号 → 新序号"的表，
并让所有指向旧序号的五处引用一起走它。

### 二、继承切点不再来自头，所以 `HeaderInheritedEventCount` 恒为 `Unset`

v1 的头可以写 `seedLength: 7`，而正文里那 7 条可能包含一次被合并掉的尝试——
合并之后标记的位置变了，头里的数就成了谎话。v2 的处置是**把它从头的职责里删掉**：
正文里最后一条 `inherited:true` 的 `session/end-seed` 才是切点，收尾时反过来要求
"有种子 ⟺ 有标记"（`seeded header disagrees with its last inherited end-seed marker`）。

所以 `ISessionFormatMigrationStage.HeaderInheritedEventCount` 在这条边上是
`Optional<long>.Unset`——与 v0→v1 刚好相反（那条边敢提前声明，因为行形状不变）。
**"可选切点"这个字段的真正含义是"能不能在读完之前确定"，不是"想不想提前说"。**

三处插入/移动标记的分支，顺序不能换：

1. 源里没有 `end-seed` 但切在 `>= sourceCut` 的第一条目标项之前 → 插一条；
2. 源里恰好有一条落在 `sourceCut` 上 → 它自己变成标记（`WithData(MarkerData())`），不另插；
3. 读到末尾还没遇到切点 → 用 `LastTime` 补一条（空种子也算：`TargetCut = 0`）。

### 三、一张表管五处引用

`MapOne` 找不到映射就**拒收**（`targets consumed assistant/chunk {seq}`），不猜。
猜出来的序号能让日志读得出来，但会指错地方——这种错要在几个月后才发现。
五处：`sourceEventSeqs`、`surfaceOp` 的 `{start,end}`、`command/done.sourceEventSeq`、
压缩的 `shadowedRange` / `shadowedSeqs`、标题的 `messageSeqs`。

`surfaceOp: "append"` 是字符串，`{op:'replace',...}` 是对象，两者在重排时要分开处理；
重排之后 `sourceEventSeqs` / `surfaceOp` 一律**追加到事件末尾**（上游的展开运算符就是这么写的），
所以键序会与源不同——这不是 bug，是写出顺序。

### 四、打包是"合并窗口"，不是"同类归并"

只有**上一条记录类型相同、块下标相同、时间差是安全整数、工具调用的 `id` 与 `name` 的有无都相同**
才合并。空 `id` 或空 `name` 的 `tool-call-delta` 一律落成原始 chunk——
压进同一条会把两个调用缝在一起。原文 chunk（`block-start`/`block-end`/`usage`/`finish`）原样穿过。

**"时间差是安全整数"在 .NET 的等价物要自己写**：`checked` 加减 + `Math.Abs(gap) > MaxSafeInteger`，
溢出当"接不上"而不是"算错"。上游那句 `Number.isSafeInteger(gap) && previous + gap === next`
在 JS 里 `+` 会先变成 double 而丢精度，本仓 `long` 不会——但 `< long.MinValue` 会抛，所以还是得判。

### 五、两个累计点

- `Pending`：正在拼的那次尝试。它只在三种情况下被交出去——见到关闭事件
  （`step/end`/`turn/end`/`llm/retry`/`llm/retry-started`）、见到下一条属于别的尝试的 chunk/message、
  `Finish`。
- `AfterLastChunk`：**最后一条 chunk 之后、这次尝试被交出之前**到来的普通事件。
  它们必须排在 attempt 事件之后，所以先缓冲再 flush。少了这个缓冲，
  `feedback/record` 会插到 attempt 前面，序号全错。

`FlushBuffered` 在 `FinishAttempt` 里的位置即行为：**先交 attempt，再放缓冲**。

### 六、两处 legacy 形状

1. **目标变更从用户消息里拆出来**（v1 把它塞在 `user/message.source.change`）。
   一条源事件变成两条目标事件：`goal/change`（数据就是那个 `change`）+ 原来的消息
   （来源改成 `plugin/goal`，因为"是谁说的话"变了）。判断条件是
   `source.kind === 'goal' && source.change !== undefined` **且 version < 2**——
   v2 的载荷校验不再认这种形状，所以这条分支只在造 v2 的过程中存在。
2. **下一轮恢复补一条 `turn/end`**：`agent/inbox/spliced{target:'next-turn'}` 之后
   紧跟 `turn/start` 的 `turn` 恰好是 `openTurn + 1` 时，先补一条
   `turn/end{turn: openTurn, reason: 'interrupted'}`。三个前置条件缺一不可
   （`OpenStep` 必须是空的、`Previous` 必须正是那条 splice、`inserted` 必须非空）。

### 七、被测试抓出来的错误

**实现错（1 条，本批最贵）**：`PackedStreamRecord.FromRun` 把 `time0` 与 `dt` 的间隔
用 `SessionFormatJson.Count` 读，而它们是**安全整数**不是计数——上游 `decodePackedRun` 用的是
`sessionFormatSafeInteger`。后果是**一份合法的 v1 日志被拒**（负时间戳、或任何超过 `2^53-1` 的值）。
抓到它的是上游 `migration.spec.ts` 那条用 `Number.MIN_SAFE_INTEGER` 做 `time0` 的用例：
它测的本来是"时间差接不上就不合并"，顺手把这道口径也测了。**同一次判定里混用"计数"与"安全整数"
是这类错误的常见来源**（`SessionPositions` 那边已经犯过一次）。

**测试错（2 条）**：
- `CoalescesAdjacent...` 我按上游 `toMatchObject` 的字面把工具串写成
  `{type,time0,index,id,name,dt,args}`，实际写出顺序是 `{type,time0,index,dt,id,name,args}`
  （上游 `decodePackedRun` 构造对象的顺序）。`toMatchObject` 不判键序，所以上游那条用例
  根本看不出这件事——**我把"断言不关心"读成了"顺序如此"**。这是"测试错、实现对"的第二十次。
- `V2.AssistantData` 收 `replayState` 参数却没传给 `V2.Message`，于是"重放状态不一致"那条
  永远报错。夹具的哑参数比实现错更难发现：它让**正确的实现**看起来错。

**造不出来（1 条）**：上游 `it.each` 第三行是"`assistant/chunk` 信封缺 `data` 成员"。
本仓的 `SessionFormatEvent` 在构造期就要求 `type/seq/time/data`，这种值不存在。
校验代码保留（它守着物理行的边界），但没有可写的反例——与 `C123` 的七类拒绝同源，
写进用例注释而不是删掉分支。

### 八、数错（这次先数了）

上一批我在验收表里把"五个 spec 63 块"写成了"四个 spec 74 条"。这次先跑脚本再写：

```text
codec.spec.ts        it(非 each)= 9    it.each 表 = 2
validation.spec.ts   it(非 each)=10    it.each 表 = 6
migration.spec.ts    it(非 each)=28    it.each 表 = 3
合计                 47 个 it( 块 + 11 张表 = 58 个用例块
```

本仓 60 条 `[Fact]` 逐个区块对：表行按块并进循环（每一行是一条断言），
相邻的状态机块并成一条（与 v0→v1 同一口径）。

### 九、技术债

- **`C131`：打包规则是重写的。** 与 `Dsh.Ai.AssistantStreamAccumulator` 有约 60 行重复逻辑。
  格式层不许引 `Dsh.Ai`，所以只能靠一条对照测试兜底（`StreamPackingOracleTests`：
  同一串 chunk 喂两个实现，比规范串）。它只覆盖三种 delta 的压缩记录，原始 chunk 的透传
  由编解码逐字节用例守着——**两份实现里任何一份改了合并窗口，这条测试都会红**。
- **`C132`：`AssertReleasedV2Header` 收 `SessionJsonValue`。** 上游参数是 `SessionFormatHeader`
  但可以强转任何值；本仓构造即校验，所以另开原始入口。目录的"还原头"委托还需要一个
  返回 `SessionFormatHeader` 的重载——两个重载并存，调用方按参数类型自动选。
- **`V2TestValidation.StreamAssembly` 是自己写的 JSON 版装配器**，不模拟 max-token 截断时的
  工具调用剪裁与重放条目的逐块剪裁。那两个行为只在"模型因长度截断"时出现，本批夹具不碰；
  写在类注释里，免得以后误以为已经覆盖。
- **`SessionJsonText` 与落盘写入器仍是两份转义**（B3.1f 那笔债没动）。本批新增的
  `PackedStreamRecord.Render()` 走的是 `SessionJsonObject`，所以自动落在 `SessionJsonText` 这一份上。
- **`AssertAttemptCut` 只判"首条与当前成员是否跨切点"**，不判整段。上游也是这么写的
  （两条恰好在首尾两端各判一次），但这种"用两端代表全段"的写法依赖"序号连续"这条不变量。

### 十、下一批

**B3.1g2 余下两条边**：`session-format-v2-to-v3`（815 src / 2,057 tests）、
`session-format-v3-to-v4`（1,675 / 3,073）。两条都没有自己的物理解码器，
判据是"事件语义改写对不对"，可以直接对着上游 spec 逐条搬。

**B3.1h**：JSONL 读写器（`C112` 最后一块）。判据 ⑧ 到那时才谈得上"逐字节"。

**判据进度：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 165 条硬错误 0 |
| ② 上游 spec 逐条对照 | 🟨 格式层 25 条 + v0/v1 边 63 块 + v1/v2 边 58 个用例块已对完；v2→v4 与 jsonl 未做 |
| ③ 分层不变量 | ✅ 全绿 |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 v1 物理行（含压缩串）可对，磁盘字节仍未做 |

## 28. B3.1g2（第二切）：`Dsh.Session.Format.V2ToV3`（提示词提升成表面事件）

**产出**：`src/Dsh.Session.Format.V2ToV3`（5 文件 1,608 行——`Payload.cs` 716 / `Migration.cs` 385 /
`Validation.cs` 240 / `Codec.cs` 170 / `References.cs` 97）；
`test/Dsh.Session.Format.V2ToV3.Tests`（11 文件 5,429 行，483 条）。
上游对照是 `packages/session/session-format-v2-to-v3`：815 行 src（`payload.ts` 371 /
`migration.ts` 173 / `validation.ts` 120 / `codec.ts` 94 / `references.ts` 51 / `index.ts` 6）
＋ 2,057 行 tests（`canonical-envelopes.spec.ts` 520 / `migration.spec.ts` 499 /
`content-admission.spec.ts` 224 / `structural-regressions.spec.ts` 217 /
`canonical-regressions.spec.ts` 193 / `combined-migration.spec.ts` 168 / `admission.spec.ts` 139 /
`preset-migration.spec.ts` 76 / `catalog.ts` 21）。
本批 +483 条，全仓 **2,091 条全绿**（17 个测试工程），`dotnet build Dsh.slnx` 0 警告 0 错误。
差异 `C133`–`C135`，台账 **168 条（156 accepted / 12 gap）**。

### 一、这条边是"插入"，不是"恒等"也不是"合并"

| 边 | 条数 | 序号 |
|---|---|---|
| v0→v1 | 不变 | 原样 |
| v1→v2 | **变少**（N 条 chunk 收成一次 attempt） | 全部重排 |
| v2→v3 | **变多**（提示词提成 `system/message`） | 插入点之后的全部 +1 |

v2 把系统提示词塞在 `request/header.data.header.system` 里——它是一份**请求快照**，不是一条
会话事件，所以"提示词换过"这件事在日志里没有位置。v3 把每次变化提成一条 `system/message`
**表面事件**，并钉在"受保护的头"这个位置上。

### 二、插入的事件拿目标序号，但不占映射表的一格

映射表按**源序号**索引，格数必须恒等于源事件条数。插入的事件在
`_mapping.Add(...)` **之前**就从 `_targetSeq` 取号，所以表长不受影响——这一点写错了，
后面所有引用重映射都会整体偏一位，而且症状是"引用指向了错误的兄弟事件"，不是崩。

取号规则三条，顺序即行为：

1. `request/header` 的提示词与当前**不同**时，先 `EmitSystem`（在请求自己取号之前），
   所以系统消息拿到的正是"请求本来会拿到"的那个序号；提示词相同则**不插入**（`beta` 请求两次只出一条）。
2. `step/start` 时若还没有头，补一条**空提示词**的 `system/message`（`append`）。
   于是"一次请求都没有的日志"也有受保护的头——上游 `canonical-envelopes` 那批不带请求的用例
   里，`events[2]` 就是它。
3. 系统消息的 `time` 抄**锚点事件**的 `time`（不是自增、不是请求的）。本批夹具故意用
   `time = -100 + seq * 7` 才看得出这件事：等差时间会让"抄错了谁"暴露成数值不符。

### 三、受保护的头

第一条 `system/message` 必须是 `append`；之后每一条都只能"替换**恰好当前那一条**"
（`{op:'replace', startSeq:head, endSeq:head}` + `sourceEventSeqs:[head]`）。所以：

- 首步之前出现的表面事件 → 拒（`surface before first step cannot acquire a system head without
  changing chronology`）；
- 普通表面替换若吃掉了头所在的区间 → 拒；
- 步外的提示词变化 → 拒（`changed request prompt outside an open step cannot retain source chronology`）。

### 四、确定性 id 是跨实现契约

`sha256(JSON.stringify([名字, 会话 id, 锚点序号, 锚点类型]))`，前缀 `v2-to-v3-system-`。
同一份源迁移多少次都是同一批 id；换会话 id 全部换一批；换 `time` **不影响**。
身份锚的是(会话, 源序号, 源类型)——不是时间，也不是"第几个系统消息"。

**这个 id 与已有消息 id 撞了要拒**（`generated system message id collides`），反向也要拒
（`source message id collides with a generated system message id`）：先出现的消息记进
`_originalIds`，生成的记进 `_generatedIds`，两边互查。于是"把生成出来的头 id 当后续消息 id 用"
这条用例在五种载体上都能抓到。

### 五、切点仍不来自头

v2 的切点是"最后一条 `inherited:true` 的 `session/end-seed` 的**源**序号"，收尾反查；
目标切点是那条标记**自己**的目标序号（`_targetCut = _targetSeq`，在它取号之前）。

- 未播种（`isSeeded:false`）→ `HeaderInheritedEventCount = Optional.Of(0)`，读正文之前就能定；
- 播种 → `Unset`，读到那条标记才知道。

上游 `structural-regressions` 那条"两个切点（`undefined` 与 `13`）得到同一份产物"是在证明
**切点只是校验输入**：给对了就必须与正文一致（`disagrees with its source cut`），给 `undefined`
就只信正文。

### 六、两套合格标准方向相反

| | 迁入侧（v2 信封） | 迁出侧（v3 事件） |
|---|---|---|
| 目的 | 拒绝"看不懂的旧日志" | 写出前的最后一关 |
| 空的可选项 | 认（`tools: []` 是"没有"） | 拒（v3 用**缺席**表示没有） |
| 未知内容块 | 拒（`cannot safely transform unclassified ...`） | 认（扩展原样保留） |
| 同一条事件的诊断文案 | `format v2 <type> at seq <n> ...` | `format v3 <type> at seq <n> ...` |

**所以本批每个判据都要分 `migration` / `native V3` 两种口径**，测试里逐条分开写，
不能"同一个断言跑两遍"。

### 七、v3 可恢复模式只留第一条问题

坏事件之后的坐标可能全错（继承切点尤其），它们的错误只会掩盖第一条；留第一条才算说清
"哪里开始坏"。读到 `turn/end` 才抛。`Finish` 用 `_acceptedInheritedCut` 兜住已经收下的切点，
所以"被丢掉的那条标记"不会推进切点——`withholds a malformed canonical tail` 那条守的就是它。

### 八、本批最贵的一条：投影要覆盖状态机读的每一个键（`C133`）

本仓的关系校验（`ReleasedV0Relationships`）是 v0/v1/v2 共用的**冻结**状态机，硬编码 v2 词汇：
`tool/code-dispatch*`、`system/message` 取 `user/message` 形状、替换端点读 `surfaceOp.start/end`、
修复 id 读旧后缀。v3 全换了名，所以在 `RestoreReleasedV3Artifact` 里先造一份只给关系层看的投影。

**第一版只改了类型名与归属槽，漏了端点改名。** 于是关系层看到的是"一条没有端点的替换"，
每条替换都被判非法，报出来是：

```text
user/message 4 surface start must be a non-negative safe integer
```

——离病因极远，而且只在**带替换**的日志上出现（不带替换的用例全绿，看起来很健康）。
补上 `ProjectEndpoints`（`startSeq/endSeq` → `start/end`）之后整类转绿。
**教训：投影不是"改名"，是"喂给那个状态机的每个键都得对上它读的那套名字"。**

### 九、被测试抓出来的错误

**实现错（2 条，都在本批）**：
1. 上面那条投影漏键。
2. `IsRepairIdentity` 的模式 `if (callId is not SessionJsonString { Value: var value } call)`
   —— 多绑了一个没用的 `value`，于是 `call` 永远拿不到值、永远返回 false，
   `TOOL_NOT_STARTED` 的**合法**历史 id 全被判坏。这类"模式里多写一个名字"编译器不会报错，
   只会让整条分支变成恒假。

**为了支持上游用例加的健壮性补丁（1 条，登记为 `C134`）**：
`ReleasedV0Relationships` 里三处 `((SessionJsonString)data.Get("callId")!).Value` 改成 `JsText(...)`。
`source.callId: 123` 在上游是"查不到广告 → `SessionFormatException`"，C# 强转是
`InvalidCastException`——那不是"日志坏了"而是"程序崩了"，还会绕过恢复路径。

**测试错（4 类）**：
- **把 `toEqual` 读成 `toBe`**：`remapEvent` 是 `{...event, seq, data}`，它自己就返回新对象，
  所以哪怕一个键都没改也不能用引用相等判"没动过"（只有 `data` 才是同一实例）。
  这一条与 `C131` 那次的"`toMatchObject` 不判键序"是同一类错误的两面。
- **`physicalHeader` 的 id 没跟着走**：上游 `{ type:'session', ...header, version: 3 }` 里
  `id` 来自当前 spec 的头，我写死了默认的 `stage`，于是"产物头 id 不等"。
- **`user(seq, {})` 与 `user(seq)` 不是一回事**：前者**没有** `surfaceOp`（是要被丢掉的那条），
  后者是 `append`。夹具里拆成 `User(seq)` / `BareUser(seq)` 两个名字才不再混。
- **多包了一层 `Nested`**：`tool/result` 载体的内容直接就是 `tool-result.content`，我多套了一层，
  于是诊断路径多出一段 `.content[0]`。**期望值是从上游整段抄的，多写一层就对不上。**

### 十、数错（这次仍然先数了）

上游 8 个 spec 的用例块：

```text
admission.spec.ts              it( 11 + it.each  5 = 16
canonical-envelopes.spec.ts    it( 12 + it.each 22 = 34
canonical-regressions.spec.ts  it(  4 + it.each  2 =  6
combined-migration.spec.ts     it(  6 + it.each  3 =  9
content-admission.spec.ts      it(  5 + it.each 12 = 17   ← 其中 9 个 it.each 在 for 循环里，×9
migration.spec.ts              it( 28 + it.each 12 = 40
preset-migration.spec.ts       it(  2 + it.each  3 =  5
structural-regressions.spec.ts it(  5 + it.each  3 =  8
合计 135 个用例块
```

本仓 483 条，按类对照（表行与循环展开成独立用例，所以条数远多于块数）：

| 上游 spec | 本仓测试类 | 条数 |
|---|---|---|
| `preset-migration` | `PresetMigrationTests` | 22 |
| `admission` | `AdmissionTests` | 31 |
| `migration` | `MigrationTests` | 29 |
| `canonical-envelopes`（信封规范化） | `CanonicalEnvelopeTests` | 114 |
| `canonical-envelopes`（物理层准入） | `NativeCodecTests` | 12 |
| PTC 词汇（散在 `migration` / `admission`） | `PtcTests` | 22 |
| `structural-regressions` | `StructuralRegressionTests` | 15 |
| `combined-migration` | `CombinedMigrationTests` | 15 |
| `canonical-regressions` | `CanonicalRegressionTests` | 10 |
| `content-admission` | `ContentAdmissionTests` | 213 |
| | **合计** | **483** |

`content-admission` 那 213 条 = 1 + 2 + 2 + 2 + 8 + 9×(1+1+7+5+2) + 2×(7+4+6+6+1+2+1)，
与上游 `it.each` 的实际展开数逐项相等。

### 十一、技术债

- **`C133` 投影是第二份词汇表。** 它只活在 `RestoreReleasedV3Artifact` 里，返回原产物；
  但"v3 名字 ↔ v2 名字"的对应关系现在有两处（`RenamePtcEvent` 与 `ProjectForRelationships`），
  任一处漏改不会被编译器发现。
- **`C134` `JsText` 是第三份 JS 文本口径**（另有 `ReleasedV0Js` / `SessionJsonText`）。
  三份必须合流，否则"同一个值渲染成不同字符串"会在 id 生成、诊断文案、落盘三处各错一次。
- **`C135` 生成 id 复用 `ReleasedV0Js.JsonString`**（不引 `JsonSerializer`，理由见该条）。
  身份串是跨实现契约，`JSON.stringify` 的口径必须逐字节一致。
- **`V3Fixture` 现在 464 行、11 个文件共用。** `Migrate` / `MigrateIndexed` / `MigrateAndRestore` /
  `RoundTrip` / `Reopen` / `Requests` 六个入口分别对应上游六个不同口径的夹具函数，
  名字相近而语义不同（尤其 `Migrate` 的切点默认值与 `MigrateIndexed` 的重排），是下一批最容易踩的地方。
- **`knownEventTypes` 一直传空集。** 上游 `catalog.ts` 用的是 `KNOWN_SESSION_EVENT_TYPES`
  （62 项）。本批的用例不含扩展类型，所以空集等价；但 `Dsh.Session` 不能被格式层引用
  （铁律），于是这条"词汇表注入"迟早要有个不破坏分层的来源。

### 十二、下一批

**B3.1g2 第三切**：`session-format-v3-to-v4`（1,675 行 src / 3,073 行 tests / 19 个 spec）。
它同样没有自己的物理解码器，判据是"事件语义改写对不对"。

**B3.1h**：JSONL 读写器（`C112` 最后一块）。判据 ⑧ 到那时才谈得上"逐字节"。

**判据进度：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 168 条硬错误 0 |
| ② 上游 spec 逐条对照 | 🟨 格式层 25 条 + v0/v1 63 块 + v1/v2 58 块 + v2/v3 135 块已对完；v3→v4 与 jsonl 未做 |
| ③ 分层不变量 | ✅ 全绿 |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 v1/v2/v3 物理行（含压缩串）可对，磁盘字节仍未做 |

## 29. B3.1g2b2（第三切·末）：`Dsh.Session.Format.V3ToV4`（摊平工具结果 + 补齐轮末 + 追加子会话目录）

**产出**：`src/Dsh.Session.Format.V3ToV4`（17 文件 3,498 行 —— `Relationships.cs` 872 /
`Migration.cs` 348 / `Developer.cs` 246 / `Validation.cs` 238 / `Content.cs` 219 / `ToolRole.cs` 212 /
`Sources.cs` 190 / `Facts.cs` 163 / `RetiredSyntax.cs` 154 / `References.cs` 150 /
`SystemMessage.cs` 132 / `ForkResult.cs` 124 / `Codec.cs` 124 / `ExtensionIdentities.cs` 102 /
`Js.cs` 100 / `MessageSources.cs` 87 / `Testing.cs` 37）；
`test/Dsh.Session.Format.V3ToV4.Tests`（20 文件 6,808 行，423 条）。
上游对照是 `packages/session/session-format-v3-to-v4`：src 1,675 行（16 个顶层 `.ts` 共 1,660
＋ `testing/validation.ts` 15）＋ 3,073 行 tests（20 个 spec，**156 个 `it(` 块 + 49 处 `it.each`
＋ 30 个 `describe`**）。
本批 +423 条，全仓 **2,514 条全绿**（18 个测试工程），`dotnet build Dsh.slnx` 0 警告 0 错误。
差异 `C136`–`C140`，台账 **173 条（156 accepted / 17 gap）**。

### 一、这条边是"摊平 + 插入 + 追加"三件事叠在一条边上

| 边 | 条数 | 序号 | 形状 |
|---|---|---|---|
| v0→v1 | 不变 | 原样 | 恒等（只动头） |
| v1→v2 | **变少**（N 条 chunk 收成一次 attempt） | 全部重排 | 单条变胖 |
| v2→v3 | **变多**（提示词提成 `system/message`） | 插入点之后的全部 +n | 插入的新事件是新形状 |
| v3→v4 | **变多**，且末尾追加 | 插入点之后的全部 +n | **已有事件的 `data` 也变** |

四代里只有 v3→v4 会改写**已有事件内部形状**（`tool-result` 包装块要摊平成 `tool/result.message`）。
所以这条边的测试不能只数条数与序号，必须逐事件比 `data`——本批 4 个类（`ToolRole` / `Content` /
`Sources` / `RetiredContent`，165 条）全是形状断言。

三件事在 `Migration.cs` 里的固定顺序即行为：先看要不要插入 `turn/end`（它会改变序号）→
再给本体取号 → 最后在收尾时追加 `subagent/catalog`。

### 二、这条边自己跑不起来（`C136`）

上游 `sessionFormatV3ToV4.createStage()` 直接抛：

```text
V3 catalog migration requires explicit historical child facts, including an empty array for a parent without children
```

因为"这个父会话有没有子会话"不在父会话自己的日志里——它在磁盘的另一处。
本仓把两种形态**照原样**搬过来：`SessionFormatV3ToV4Migration.Declaration`（只有头，`CreateStage` 抛）
与 `SessionFormatV3ToV4Migration.Create(children)`（可用的那条边）。
测试只用后者，并且**空数组也算一次声明**：`[]` 是"这个父会话没有子会话"，
`null` 是"我不知道它有没有"——这两件事在 v4 的目录里去向相反。

### 三、中断轮的判据是五条同时成立，而且其中一个标志只活一条

插入 `turn/end`（`reason: 'interrupted'`）的条件：

```text
type == 'turn/start' && _turn is not null && !_stepOpen && _nextTurnSpliced && data.turn == _turn + 1
```

`_nextTurnSpliced` 只由 `agent/inbox/spliced` + `target == 'next-turn'` + `inserted.Length > 0` 置真，
但**每个事件都重算**（`_nextTurnSpliced = <本条是否满足>`），所以它只对**紧邻的下一条** `turn/start` 生效。
写成"置真后一直为真"，症状不是崩，而是后面每一轮都被补一个 `turn/end`——
条数对了、序号也自洽，只有"多出来几条结束标记"。

### 四、插入的事件不占映射表一格（与 v2→v3 同一条规矩）

`nextSeq++` 给插入的 `turn/end` 取号，随后 `targetSeq = nextSeq++`，再 `mapping.Add(targetSeq)`。
表长恒等于源事件条数。写错的话后面所有引用重映射整体偏一格，
症状是"引用指向了隔壁事件"，而不是崩。

### 五、`catalog` 的四个版本与那条"当且仅当"

每个 `child` 过四条，其中一条是两字段互锁：

- `version ∈ {0,1,2}`；
- `mode ∈ {continuable, one-shot, external, unknown}`；
- **`(version == 2) == (mode == 'external')`**——双向都必须成立；
- v0 不许 `unknown`；`continuable` 必须有字符串 `label`。

第三条只写单向的话，"v2 配 `continuable`"照样过。

`_catalogs` 只在**最后一条继承标记之后**才属于本会话：读到 `session/end-seed` 且 `inherited: true`
就 `_catalogs.Clear()`。于是"继承前缀里带的目录"不算本会话的子会话——这与切点是同一件事的两面：
切点之前的东西不属于你。

### 六、v4 的头第一次有白名单，而且它不在解码后复查

五个必填（`version` / `id` / `createdAt` / `isSeeded` / `delegationDepth`）＋ 四个可选
（`cwd` / `parentSession` / `origin` / `agentPreset`）= **九键**，多一个就报
`format v4 header has unexpected field <key>`。前三代的头是"挑着读"（多出来的键没人管）。

v4 也**不在解码后逐条复查**（与 v3 的根本差别）：它只跑 `AssertV4RowAdmission`，
而且抢在恢复之前（`V4Decoder.DecodeRow` 里先准入、再交给 v2 解码器）。
理由写在 `Codec.cs` 的注释里：可恢复模式的扫描器会把坏行当成"尾部损坏"丢掉，
而一条"形状合法、语义退役"的行（比如还带着 `tool-result` 包装块）不该被当成损坏——
它是**读懂了并且拒绝**。这个区别对用户是"日志能修"与"数据没了"。

### 七、两套判据方向相反，其中一处是提前返回（`C139`）

| | 事件侧 `AssertV4MessageSources` | 行准入侧 `AssertV4SourceRowAdmission` |
|---|---|---|
| `user/message` | 消息本体 | `data` 本身 |
| `system/message` / `assistant/message` / `tool/result` | 消息本体（**一条**） | 消息**包成一元数组** |
| `agent/inbox/spliced` | — | `data.inserted` |
| `session/title-llm-request` | — | `data.messages` |

同一个文件里两张形状不同的表，照抄、不抽公共函数（抽了就会有人"顺手统一"）。

更阴的一条：`AssertV4RowAdmission` 开头那段是**提前 return**——
`developer/message` ＋ `ignorable: true` ＋ `knownEventTypes` 不含它 → **整条准入都不跑**
（含来源、退役语法、系统消息字段、工具结果、fork 结果五道）。
少写这个 return 的后果是"读者不认识的扩展事件被当成坏日志拒绝"。

### 八、关系层是第二份实现，且不许合流（`C137`）

上游 v4 有独立 `relationships.ts`（385 行）做生命周期/压缩/工具/PTC/重试/标题/命令/受保护头的
全套校验，与 v2/v3 的兄弟文件不共享代码。本仓照做：`V4Relationships` 872 行，不复用 `V2ToV3` 那份。
**第二份实现必须有与两侧都无关的对照**：`RelationshipsTests` 61 条全部从 `relationships.spec.ts`
逐条抄来（含 4 处 `it.each` 展开的 51 条），不引用 v2 的任何断言。

`===` 与 `isDeepStrictEqual` 也不能合并：`V4Js.SameValue` 比引用与原始值，`V4Js.DeepSame` 比结构。

### 九、被测试抓出来的错误

**实现错（1 条）**：`system/message` / `assistant/message` / `tool/result` 三类在**事件侧**承载的
消息是"一条"，我按"一个数组"取，于是 `Content` 44 + `Sources` 59 一起红，报
`expected a message object`。上游的原始读法是 `mapEventMessages` 里的 `[data.message]`——
它**包成一元数组再走同一段循环**。所以事件侧单条、行准入侧数组，两处形状相反（`C139`）。

**测试错（7 类，全部是"期望值想出来的"）**：
1. `V4.Restore(rows)` 不传物理头 → 头 id 变成默认 `stage`，四条 `InterruptedTurn` 报"头不等"。
   上游那条用例的 header `id` 是 `'restart'`。
2. `Assert.Null(x.Data)` 失败而实际期望值都是 null——`Data` 是 `SessionJsonNull.Instance`，
   `SessionJsonValue` 是闭类型，没有 C# `null` 那一格。改 `Assert.Same`。
3. `[Theory]` 的 `InlineData` 把 JSON 文本当字符串字面量套了两三层引号 → 全部改 raw string。
4. **`-0` 第三次咬人**：本仓在**构造期**就拒（`C123`），所以"渲染期拒 `-0`"这条验不到；
   拆成单独一条并注明拒绝发生在构造而不是渲染。
5. 每条 `Row` 都是新解码器实例，所以上游 `row()` 的 seq 恒 0；我按数组下标给了 `index`，
   报 `released v2 row 0 has seq gap (expected 0, got 1)`。
6. `Dispatch` 的返回类型写成 `SessionJsonValue`，`.With(...)` 编译不过（`With` 只在对象上）。
7. `Assert.ThrowsAny` 两次都没抛：`sourceEventSeqs: []` 在 `surfaceOp:'append'` 上**根本不被检查**
   （`FoldSurface` 只对 `replace` 读引用集），拒绝它的是 `Session.fromRestore`
   （`SessionEventValidation.AssertSourceEventReferences`），本仓桥未移植。拆成两条用例，
   其中一条明确记录"格式层不拒，拒绝发生在 Session 恢复那一层"。

### 十、数错（这次先数了）

```text
上游 20 个 spec              it(   it.each    describe
attribution                    0       1          1
canonical                      4       1          1
catalog-completion            14       2          1
codec                         14       1          1
content                       11       7          3
corpus                         1       0          0   ← 未移植（C138）
developer-relationships        5       1          1
developer                     13      16          1
fork                           4       1（6 行）   1
interrupted-turn               7       2          1
message-sources                3       2          1   ← 与 sources 合到 SourcesTests
migration                     10       3          1
open-vocabulary                5       0          1
relationships                 10       4          4
retired-content                3       1          1
retired-syntax                 2       0          1
sources                       11       3          3
system-message                 2       0          1
tool-role                     28       4          4
validation                     9       0          2
合计                         156      49         30
```

本仓 423 条按类（用 `trx` 的 `TestClass` 统计，不是从源码数 `[Fact]`）：

| 上游 spec | 本仓测试类 | 条数 |
|---|---|---|
| `relationships` | `RelationshipsTests` | 61 |
| `developer` | `DeveloperTests` | 60 |
| `sources` + `message-sources` | `SourcesTests` | 59 |
| `content` | `ContentTests` | 44 |
| `tool-role` | `ToolRoleTests` | 44 |
| `codec` | `CodecTests` | 26 |
| `interrupted-turn` | `InterruptedTurnTests` | 20 |
| `catalog-completion` | `CatalogCompletionTests` | 19 |
| `retired-content` | `RetiredContentTests` | 18 |
| 夹具自证（非上游） | `FixtureTests` | 17 |
| `migration` | `MigrationTests` | 14 |
| `fork` | `ForkResultTests` | 9 |
| `validation` | `ValidationTests` | 8 |
| `developer-relationships` | `DeveloperRelationshipsTests` | 7 |
| `canonical` | `CanonicalTests` | 6 |
| `open-vocabulary` | `OpenVocabularyTests` | 5 |
| `attribution` | `AttributionTests` | 2 |
| `system-message` | `SystemMessageTests` | 2 |
| `retired-syntax` | `RetiredSyntaxTests` | 2 |
| | **合计** | **423** |

`FixtureTests` 那 17 条不是上游用例，是本仓的**前置条件自证**：测试夹具自带一个极小 JSON 解析器
（`V4.J` / `V4.O` / `V4.E`），把上游字面量逐字符抄进来。所以"解析器读得对"必须先被证明，
否则后面 406 条的失败原因无法区分——**夹具的哑参数最阴**（§27 五），这一批的等价物是夹具的解析器。

### 十一、技术债

- **JS 文本口径现在是四份**：`SessionJsonText`（落盘）、`ReleasedV0Js`（v0 归一化）、
  `V2ToV3` 的 `JsText`（诊断文案）、`V4Js`（v4 身份与等值）。`C135` 已经因为"生成 id 用哪一份"
  踩过一次；四份必须合流。
- **`V4Js.DeepSame` 不能与 `SessionFormatJson` 的等值判断合并**：前者是 `isDeepStrictEqual`
  语义（含 `-0` 与 `NaN` 的边角），后者是格式层的值模型等值。
- **`knownEventTypes` 仍然恒传空集**（`C139`）：那个提前 return 的分支在本批**只有一条用例真跑到**。
  词汇表来源仍未解决——格式层不许引 `Dsh.Session`。
- **`V4Fixture.cs` 698 行**：`Restore` 走整条相邻链的流式通道（先攒后迁会漏掉解码器 `Finish`
  补交的尾巴，且 `canonical` 的起点是 v2），`Decode` 只解码不迁移。两个入口名字差一个字，
  语义差一整代。
- **`Testing.cs` 落在 src 里**（`C140`）：照抄上游位置，但本仓其余工程的测试辅助都在
  `Dsh.TestSupport`，这是唯一一处例外。
- **`V4Relationships` 872 行 vs 上游 385 行**：差额主要在"没有结构化类型，每个投影都要显式写一遍"。

### 十二、下一批

**B3.1h**：JSONL 读写器（`C112` 最后一块）。它同时解锁 `C138` 里那四类缺口
（`fork.spec` 两条端到端、`migration.spec` 的四代整链、`validation.spec` 三条"形状都不存在的记录"、
`corpus.spec` 的 25 对父子与 24 条冲突）——它们的共同依赖都是"JSON → `SessionEvent`"的桥。

**判据进度：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 173 条硬错误 0 |
| ② 上游 spec 逐条对照 | 🟨 格式层 25 条 + v0/v1 63 块 + v1/v2 58 块 + v2/v3 135 块 + v3/v4 20 spec（156 `it(` + 49 `it.each`）里 19 个已对完；`corpus.spec` 与 jsonl 未做 |
| ③ 分层不变量 | ✅ 全绿 |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 v1/v2/v3/v4 物理行（含压缩串）可对，磁盘字节仍未做 |

## 30. B3.1h（第一刀）：`Dsh.Session.Persistence.Jsonl` 的磁盘布局层

**产出**：`src/Dsh.Session.Persistence.Jsonl`（3 文件 332 行 —— `JsonlPaths.cs` 219 /
`JsonlNaming.cs` 70 / `JsonlHeaderPolicy.cs` 43）；
`test/Dsh.Session.Persistence.Jsonl.Tests`（4 文件 369 行，**40 条**）。
上游对照是 `packages/session/session-persistence-jsonl/src/format.ts` 的路径与命名半边
（538 行里的前 305 行）与 `win32.ts` 的命名约束。
本批 +40 条，全仓 **2,554 条全绿**（**19 个测试工程**），`dotnet build Dsh.slnx` 0 警告 0 错误。
差异 `C141`–`C142`，台账 **175 条（157 accepted / 18 gap）**。

### 一、为什么 B3.1h 不按上游的文件边界切

开工第一件事是把 `format.ts` 的 import 数一遍，结果是**它引了三个本仓还没有的东西**（`C142`）：

| 缺的东西 | 上游行数 | 它提供什么 | 谁还依赖它 |
|---|---|---|---|
| `session-format-catalog` | 153（+ 561 tests） | `sessionFormatCatalog`（`createRestore` / `encodeCurrentHeader` / `encodeCurrentEvent`）、`historicalSessionFormatCatalog`、`createSessionFormatCatalogWithChildren` | `format.ts`、`generation.ts`、`index.ts` |
| `session-persistence` | 629（+ 322 tests） | `SessionFormatUnsupportedError`、`sessionFormatVersionRefusal`、`SessionStorageMetadata`、`storage-contract` 的五个校验函数 | `format.ts`、`storage.ts`、`index.ts` |
| **"JSON → `SessionEvent`"的桥** | 没量过 | 把逻辑 JSON 事件建成 `Dsh.Session` 那套具名 `SessionEvent` | `current.ts`、`format.ts` 的 `finish()`、**`C138` 的四类缺口** |

所以按上游文件切会得到一堆**编不过的半成品**。改按依赖切，四步：

1. `B3.1h0a` catalog 装配（闭合 `N013`，153 行，最小）；
2. `B3.1h0b` persistence 接缝（629 行，纯契约与错误）；
3. `B3.1h1` 那座桥（估 800–1,200 行，14 种事件的载荷解析）；
4. `B3.1h2` 后端本体（扫描器 / zstd / lease / generation / storage / index，约 3,700 行）。

**本轮只做了 `h1` 之前就能独立成立的那一层：磁盘布局。** 这不是"挑软的"，而是因为它零依赖、
且错一个字符的后果最贵。

### 二、布局层为什么值得单独一刀

**路径差一个字符 = 磁盘上另一个目录。** 症状是"会话明明写成功了，下次打开却说找不到"，
而所有日志都健康——这类 bug 不会崩，只会丢数据。三条判据：

- `encodeSegment` 必须**对全部 UTF-16 码元单射**（上游注释原话：injective over ALL JS strings）；
- `projectKey` 是**故意有损**的，而且损法要逐字一致（分隔符连续段只留一个、前导 `-` 全剥、剥空用 `root`、截 251）；
- 世代名规则必须与读取方**共用同一份实现**（`SessionFormatLogFilename.For/Parse`）。

### 三、单射的三个来源，每个都容易被"顺手优化"掉

| 写法 | 为什么不是等价改写 |
|---|---|
| 按码位（`Rune`）迭代 | 孤立代理项变成 `U+FFFD` → **另一个字符串**，那个会话 id 在本仓存不下来。上游按 `charCodeAt` 迭代，四位十六进制正好装一个码元 |
| `~` 放进安全字符集 | 转义前缀原样通过就不再单射：`"~002E"` 与 `"."` 撞成同一个目录 |
| 对 `..` 只看前缀 | `"../x"` 的 `..` 在**段中间**，逐字符编码是 `..~002Fx`（`.` 本来就安全）。特判只对整段成立 |

`projectKey` 那边相反，三处"看起来该统一"的地方都必须保留差异：

- **尾随 `-` 不剥**：`"C:"` → `--C---`（不是 `--C--`）。写成两端 trim 只在"cwd 以冒号结尾"时暴露。
- **剥空给 `root` 而不是空串**：空目录名在部分平台上非法。
- **截 251 而不是 255**：两侧各加 `--`，合计 255。

期望值不是"看着对"：每个转义都写成码元的十六进制（`~002F` 是 `U+002F`），
每个"不剥/要剥"都配一条反向用例。

### 四、`win32.ts` 这一轮一条都没搬，而且是对的

上游 `win32.ts`（208 行）做三件事：`MoveFileExW(..., MOVEFILE_WRITE_THROUGH)` 的写穿重命名、
以**命名内核信号量**当跨进程写锁、以及"每层目录先建暂存名再写穿改名"的耐久 mkdir。

这三件事在 .NET 里全都有更直接的对位（`File.Move` 的写穿语义、`Semaphore` 命名对象、
`Directory.CreateDirectory` 的原子性），但它们属于**I/O 层**，与本轮的纯函数层没有交集。
搬进布局层只会让这一层多出平台分支，而平台分支正是最难测的那部分。

### 五、被测试挡下来的一次"想当然"

`ProjectKey("C:")` 的期望值我先写成了 `--C--`（"冒号变成 `-` 再 trim"），
按上游逐行重算才是 `--C---`：剥的是**前导**，尾随留着。
这一条**只在这一种输入上暴露**（cwd 恰好以冒号结尾），而任何真实路径都不会这样——
所以它只能是读上游读出来的，不能是"跑一下看看"跑出来的。

### 六、技术债

- **`JsonlPaths` 用的是 `Path.Combine`，不是 node 的 `join`。** 两者在"第二个参数是绝对路径"
  与"尾随分隔符归一"上不同；我们的段都是净化的（`encodeSegment` 与 `projectKey` 都不产出
  前导分隔符），所以当下等价。**但这条等价是被输入集合保护的，不是被实现保护的**——
  将来若有人在这里传原始 `cwd`，`Path.Combine` 会静默丢掉根目录，而 `join` 不会。
- **没有上游 spec 可对照。** `format.spec.ts` 不存在：上游是通过 `jsonl.spec.ts` 的端到端
  间接测这一层的。所以本轮 40 条的期望值全部来自**读上游源码手算**，注释里带码元；
  等 `h2` 的端到端能跑起来，还要回来补一层"端到端反查路径"的对照。
- **`SessionFormatLogFilename.Parse` 的 JavaScript 数字语义已在 B3.1f 证过**，本轮直接复用，
  但 `parseGenerationLogFilename` 的"先剥后缀后判规则"顺序仍只有本仓的一条用例守。

### 七、下一批

**B3.1h0a**：`Dsh.Session.Format.Catalog`（153 行，闭合 `N013`）。
装配 `SessionFormatCatalogOptions` 的四处：静态目录（v0–v4 全链）、历史目录（v0–v3）、
绑定子会话证据的目录、以及 `current.ts` 的"已安装会话校验"。
最后一项依赖那座桥，所以 `h0a` 会先落前三处、把 `ValidateInstalledCurrentSessionArtifact`
留给 `h1`。

**判据进度：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 175 条硬错误 0（§31 起为 178） |
| ② 上游 spec 逐条对照 | 🟨 格式层四条边已对完；jsonl 20 spec 里只有磁盘布局这一层（无上游 spec）已对，其余未做 |
| ③ 分层不变量 | ✅ 全绿 |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 内存里的物理行可对；**磁盘字节**要等 `h2` 的 zstd 与原子发布 |

## 31. B3.1h（第二刀）：`Dsh.Session.Format.Catalog`（三份目录 + 活会话头校验）

**产出**：`src/Dsh.Session.Format.Catalog`（4 文件 314 行 —— `CurrentSessionValidation.cs` 105 /
`HistoricalAndChildrenCatalogs.cs` 97 / `SessionFormatCatalogAssembly.cs` 83 / `MessageProjections.cs` 29）；
`test/Dsh.Session.Format.Catalog.Tests`（5 文件 1,273 行，**35 条**）。
上游对照是 `packages/session/session-format-catalog/`（src 153 行 + tests 561 行五个 spec）。
本批 +35 条，全仓 **2,589 条全绿**（**20 个测试工程**），`dotnet build Dsh.slnx` 0 警告 0 错误。
差异 `C143`–`C145`，台账 **178 条（158 accepted / 20 gap）**。

### 一、三份目录的分工，比它们的名字重要

| 目录 | 边 | 能做 | 不能做 |
|---|---|---|---|
| 静态 `SessionFormatCatalogAssembly.Catalog` | v0–v4，**v3→v4 是 `Declaration`** | 读头、读 **v4 原生**正文、编码头与事件 | 读 v0–v3 正文：建流即抛 `explicit historical child facts` |
| `HistoricalCatalog.Catalog` | v0–v3 | 补全父目录时给出"当时那个读者"的词表 | 产出当前格式（停在 v3） |
| `ChildrenCatalog.Create(children)` | v0–v4，v3→v4 显式绑证据 | 读任何版本的正文 | 通用性：每次都得给证据，**空数组也算一次声明**（`C136`） |

**静态目录读不了 v0–v3 正文，这在上游也是真的**——它的 v3→v4 边同样要子会话证据，而证据不在
父会话日志里。第一版我把 5 条用例全挂在静态目录上，5 条全红；红得对，因为上游这 5 条用的
都是 `createSessionFormatCatalogWithChildren([])`。**照名字选入口是这里最容易犯的错。**

### 二、`C144`：强类型把"版本检查的顺序"倒过来了

上游 `validateInstalledCurrentSessionHeader(header: SessionFormatHeader)` —— TS 的结构类型让
v0 头能传进去，函数体第一件事是比 `version`。本仓的 `SessionFormatHeader` 是构造期校验过的
类型，v0 头（用 `seedLength` 而非 `isSeeded`）**根本造不出来**，于是先抛
`isSeeded must be a boolean`——"你的数据坏了"，而不是"升一下版本"。

修法：形参收 `SessionJsonValue`，先用 `SessionFormatJson.InspectVersion` 只读 `version`，
比过之后才 `SessionFormatHeader.Snapshot`。**照抄签名不等于照抄行为**，这是第 N 次。

同一条链上还有个夹具侧的镜像问题：`H()`（物理头，任何版本）与 `CurrentH()`（已校验的当前头）
必须分成两个函数。合成一个，v0 输入会在夹具里就红，且红错理由。

### 三、那些"不一致"是刻意的

`HistoricalCatalog` 与 `ChildrenCatalog` 对同一份日志给出**不同的事件类型**：
历史路径给 `developer/message`，当前路径给 `plugin:developer/message`。这不是 bug——
历史路径要"当时那个读者看到的名字"，否则补全父目录时子会话证据的取值会变。两个目录必须同存，
少了任何一条，"统一改成新名字"这种实现就能全绿。

### 四、上游用例数错了两个文件

`session-format-catalog/tests/` 下**五个** spec：`catalog` 305 / `developer-history` 121 /
`current` 53 / `preset-migration` 44 / `children` 38 = 561 行。第一版只对着前三个写，
另两个是逐目录 `wc -l` 才露出来的（"上游有多少个也要数"的第三次提醒）。补了 6 条：

- `preset-migration` 4 条（v0/v1/v2 的 `agentPreset: code → ptc`，加 v3 自定义同名不改写）。
  第一次跑就全绿——说明那条改名在 `v0→v1`/`v1→v2` 边里已经落好了（B3.1g2a），本轮只是补验证。
  **两条方向相反的断言缺一不可**："见到 code 就换"与"永远不换"各自能单独骗过一条。
- `developer-history` 2 条（已知/未知 `developer/message` 的可忽略事件）。这条补上了 `C139`
  那个"已知集提前 return"分支的**唯一真用例**——此前 `knownEventTypes` 恒传空集，
  那个分支没有一条用例真跑到过。

未移植的四条，逐条有理由：`imageOffloadProjection`（`C143`，与 `C083`/`C092` 同批）、
`validateInstalledCurrentSessionArtifact`（要那座桥）、`reconstructs remove/re-add…`（要
`Session` + `SessionForkSeed` 的端到端）、`stores only the activated name`（`expectTypeOf`
编译期断言，C# 无对等物，不算缺口）。

### 五、三个坑，全在测试侧

1. **CS9007**：`$"""…}}"""` —— JSON 收尾的 `}}` 被当成插值定界符。
2. **CS8997**：退一步改用 `string.Concat` 分片，但**单行原始字符串的内容不许以引号开头或结尾**，
   而 JSON 分片恰恰两头都是引号（`""","id":…"seedLength":"""`）。这是语言规则，不是风格问题。
   最终方案：夹具加 `Text(template, slots)`，模板保持**完整字面量**（无 `$`、无分片、
   首尾是 `{`/`}`），变量走 `@名字@` 占位符（`@` 在 JSON 里不出现，一眼可分）。
3. **模板里的引号也是期望值的一部分**：`"version":"@version@"` 生成的是字符串 `"0"` 而不是
   数字 `0`，报出来是 `version must be a non-negative safe integer`——看起来像实现坏了，
   实际是夹具把类型写错了。同类还有 `"isSeeded":"@isSeeded@"`、`"seedLength":"@seedLength@"`。

### 六、顺带撞见一条既有并发缺口（`C145`）

全仓并行跑时 `Dsh.Llm.Tests` 偶发一条 `NullReferenceException`：`Fiber.UpdateState` 遍历
`ReflectService.SnapshotStore()` 时撞上空项。单跑 96 条全绿，两次全仓跑里出现一次。
窗口是：`LlmFixture.Dispose` 用 `GetAwaiter().GetResult()` 阻塞，`Inertia` 的续体在线程池
线程上继续 `UpdateState`，两边并发读写 `Dictionary<object, ServiceImpl>`。
上游没有"`UpdateState` 遍历注册表"这一步（那是本仓为"通知依赖者"自造的），**没有写法可抄**，
所以本轮只记窗口与判据，不盲改 B0 核心。

### 七、下一批

**`B3.1h0b`**：`Dsh.Session.Persistence`（629 行）—— `errors.ts` 的 8 个错误类型 +
`sessionFormatVersionRefusal`、`storage-contract.ts` 的 5 个校验函数、`handle.ts`、`revision.ts`、
`index.ts` 的 cordis Service。它同样是纯契约层，不依赖那座桥，可以和 `h1` 并行判断。

**判据进度：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 178 条硬错误 0 |
| ② 上游 spec 逐条对照 | 🟨 格式层四条边 + catalog 的五个 spec 已对完（除四条有理由未移植）；jsonl 其余未做 |
| ③ 分层不变量 | ✅ 全绿 |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 内存里的物理行可对；**磁盘字节**要等 `h2` 的 zstd 与原子发布 |

---

## 32. B3.1h（第三刀）：`Dsh.Session.Persistence`（后端共享契约层）

### 一、切法：这一刀落在"不依赖那座桥"的地方

上游 `packages/session/session-persistence/src/` 五个文件 **629 行**：`errors.ts` 137、
`handle.ts` 117、`index.ts` 206、`revision.ts` 18、`storage-contract.ts` 151。
测试侧三个文件：`storage-contract.spec.ts` 322 行 **18 条 `it`**；`contract.ts` 614 行与
`live-write-contract.ts` 311 行是**后端行为契约**（导出 `runPersistenceContract(factory)`，
由每个后端在自己的 spec 里跑一遍：create/open 语义、单写者所有权、惰性物化、新鲜度、
撕裂尾巴修复），要真后端实例，归 `B3.1h2`。

`§31` 里判断过 `h` 不能按上游文件边界切、要按依赖切四步。这一步的结论是
**`h0b` 能独立成立**：`storage-contract.ts` 依赖的 `adoptSessionEvent` 剥掉冻结之后只剩
`validateEventData` + `validateSurfaceMetadata` 两个实质动作，而本仓 `Dsh.Session` 里两者都有。
之前担心"它要那座桥"，是把 `adoptSessionEvent` 的三层结构当成了不可分的整体。

本仓 7 个文件 **1,048 行**（`src/Dsh.Session.Persistence/`）：

| 文件 | 行 | 上游 | 说明 |
|---|---|---|---|
| `PersistenceErrors.cs` | 183 | `errors.ts` | 8 个异常 + `SessionLocation` + 版本拒绝文案 |
| `LosslessJson.cs` | 126 | `util-values` 的 `snapshotJsonValue`（判定半边） | 本仓特有 |
| `EventLossless.cs` | 156 | 同上，**应用到事件树** | 本仓特有，见第三节 |
| `StorageContract.cs` | 243 | `storage-contract.ts` | 6 个校验函数 |
| `SessionPersistenceService.cs` | 170 | `index.ts` | 抽象 Service + 3 个记录 + 格式状态枚举 |
| `SessionHandles.cs` | 111 | `handle.ts` | `SessionAccess` / 读结果 / `ISessionHandle` |
| `SessionPersistenceRevision.cs` | 59 | `revision.ts` | 名义 struct |

### 二、最贵的一个错：把"判据面"当成了"两个字段"

上游 `materializeAppendBatch` 用 `snapshotJsonValue(events)` 判**整棵树**能不能无损往返 JSON。
第一版实现把它翻译成"找出唯一能装任意值的字段"，写成一张两行的表：

```csharp
ToolResultEvent result => result.Meta,
UnknownSessionEvent unknown => unknown.Data,
```

`grep "object?"` 在 `Dsh.Session` 与 `Dsh.Ai` 里只找到这两个公开字段，看起来证据充分。
**实际漏了三条**：

1. `ToolSchema.Parameters` 是 `IReadOnlyDictionary<string, object?>`——`grep "object?"` 看得见，
   但它悬在 `EpochHeader.Tools` 上、经 `RequestHeaderEvent` 才可达，被我按"事件顶层字段"过滤掉了。
2. `ModelMessageSource.ReplayState` 是 `object?`，挂在 `AssistantMessage.Source` 上。
3. `FinishChunk.ReplayState` → `ReplayEnvelope.Response` / `.Blocks`，挂在 `RawChunkRecord.Chunk` 上。

还有一条更隐蔽的：`LlmCallConfig.Temperature` 是 **`double?`**。`NaN` 与 `±Infinity` 是合法的
`double`，但不是 JSON——它**连 `object?` 都不是**，任何按 `object?` 搜的清单都搜不到它。
而 `CallConfig.cs` 自己的注释还写着"NaN 与 NaN 不相等"（为了让相等性与上游 IEEE 语义一致），
说明 NaN 温度在这个仓里出现过。

症状会很晚才出现：坏值**落盘成功**，等某天重放时在那个"已经不知道是谁写的"位置炸。

修法不是"再补两行"，而是换判据面。**能装非 JSON 值的通道只有两类**：`object?`（含
`IReadOnlyDictionary<string, object?>`）与 `double`。这两类可以按类型系统穷举，而且穷举完
就完备——其它字段在类型层面只能是 `string` / `long` / `int` / `bool` / 枚举 / 有类型的 record。
补全后是**七条**通道：

| # | 通道 | 类型 | 可达路径 |
|---|---|---|---|
| ① | `ToolResultEvent.Meta` | `object?` | 事件顶层 |
| ② | `UnknownSessionEvent.Data` | `object?` | 事件顶层 |
| ③ | `EpochHeader.Config.Temperature` | `double?` | `RequestHeaderEvent` |
| ④ | `EpochHeader.Tools[].Parameters` | `IReadOnlyDictionary<string, object?>` | `RequestHeaderEvent` |
| ⑤ | `ModelMessageSource.ReplayState` | `object?` | `AssistantMessageEvent.Message.Source` |
| ⑥ | `ReplayEnvelope.Response` | `object?` | 两者 → `Stream[]` → `FinishChunk.ReplayState` |
| ⑦ | `ReplayEnvelope.Blocks` | `IReadOnlyList<object?>?` | 同⑥ |

`switch` 的默认分支返回 `false`（fail-closed）：将来新增 `SessionEvent` 子类却忘登记，
那个子类**落盘被拒**而不是静默放行。拒绝会立刻被撞到，放行要等重放时才知道。
测试从 18 条涨到 20 条，多出来的两条就是这七条通道的正反两面
（`RejectsBadValuesNestedInTypedPayloads` / `AcceptsTheSameFourChannelsWhenTheirValuesAreJson`）。

**教训记在这里**：`grep` 出的是**字段声明**，不是**可达路径**。判"有多少处"要按"从入口怎么走到"
去数，不能按"名字长什么样"去数。这已经是同一类错误的第 N 次（`v0-to-v1` 写 74 实测 63、
`IReadOnlySet` 运行时就是 `HashSet`、`KnownSessionEventTypes` 看到 `new HashSet` 就以为可变
而它后面接了 `.ToFrozenSet()`——最后这条本轮又差点犯一次）。

### 三、两条上游用例搬不过来，理由都是"类型让输入构造不出"

1. **退役的 `request/header` `fallback` 原因**（上游 cases 150–174）。上游第一遍扫描有两条判据：
   ①未知类型且未标 `ignorable` → 拒；②类型是 `request/header` 且 `data.reason === 'fallback'` → 拒。
   第二条是**已知类型下面藏着的退役形状**（已移除的 delta codec 的全头原因），上游注释明说
   "其余退役物都是整类型，只有这一个是形状"。本仓 `RequestHeaderReason` 是四成员枚举，
   `fallback` 造不出来——**但这不是"已搬到别处"，是当前没有这道防线**。判据必须下移到
   `B3.1h1` 的 JSON 读取器：读到 `"reason":"fallback"` 当场拒，且**禁止**宽容地落到枚举默认成员
   （那会把退役日志读成一份语义不同的当代日志，且完全静默）。登记 `C149`，状态 gap。

2. **adopt 侧格式拒绝的透传**（上游 cases 200–215）。上游用一条 getter 陷阱
   （`get data() { throw passthrough }`）证明"adopt 抛格式拒绝时不得重新包装成损坏"。
   C# 的 record 属性是编译生成的取值器，挂不上会抛的 getter；而本仓 `SessionEventValidation`
   抛的全是 `InvalidOperationException` 系（损坏），不存在"adopt 抛格式拒绝"的产生者。
   分支保留（删掉等于把意图也删了），但无测试路径。登记 `C150`，状态 gap。

### 四、一条新差异：聚合失败在 `await` 下会被拆包

上游 `flush()` 的契约是"抛 `AggregateError`，逐项命名每个失败会话，其余句柄仍继续 flush"。
Promise reject 之后 `await` 拿到的就是那个实例，`errors` 数组完整。C# 里以 `AggregateException`
结束的 `Task` 在 `await` 时**会被拆包**，调用方只拿到第一个内层异常。
所以 `h2` 不能写 `throw new AggregateException(failures)`，得用自定义异常类型承载失败集合
（`IReadOnlyList<Exception>`）。登记 `C151`，状态 gap，实现在 `h2`。

### 五、其余三条差异

- `C146`：8 个异常类后缀 `Error` → `Exception`（消息文案、字段、自由函数形态逐字照抄）。
- `C147`：`LosslessJson` 的白名单从"原型链"挪到"类型清单"（`TrimMode=link` 不能反射），
  加上判据面从"整树"下移到"七条通道"。
- `C148`：上游每个方法的 `options` 对象塌成具名可选参数，取消令牌排最后。

### 六、顺带撞掉一条既有的 10%–50% 偶发红（`C152`）

全仓跑的时候 `Dsh.Session.Tests.SessionStoreTests.Create_RollsBackWhenItsOwnerUnloadsFromTheCreatedListener`
红了。查下去不是本轮引入的——它是**上游写法的单线程假设在 C# 里不再成立**：

上游 `session.spec.ts` 那条用例的创建监听器里写 `void owner.dispose()`（丢弃 Promise），
随后 `create(id)`，再 `await owner.dispose()`，断言条目已被摘掉，**上游是稳的**。
稳的原因很具体：Node 单线程，`dispose()` 的同步段一路跑到 effect 回收，
于是 `SessionStore.Announce` 的 `finally` 里 `DetachRequested` 已被置真、条目当场摘掉。

C# 的接力点是 `Fiber.TeardownAsync`：它同步做完 `Uid = null` / `EmitPluginDisposed` /
`removeSelf` / `SetEpoch`，但真正回收 `_disposables`（会话的 detach 闭包在里面）是
`await Inertia`（`UnloadAsync`），**在第一个挂起点之后**。
`EffectHandle` 的幂等（`_disposal` 缓存）只能保证"第二次 `await` 等同一个清理"，
不能保证"第一次的清理在 `create` 返回前开始"。

实测：单条串行跑 8 次全绿；整工程跑 6 次里 **3 次红**（50%）。
处理是**测试侧显式化**——把监听器那次调用保存成 `Task` 并 `await` 它，再 `await` 第二次
（保持上游形状与幂等语义）。改后 11 次连跑全绿。
**没有改 B0 核心**：`Fiber`/`EffectHandle` 与上游单线程语义的这处差异是真实的，但改它要先回答
"`UnloadAsync` 的同步段该推进到哪一步"，超出本批范围，且 `EffectHandle` 的幂等本身是对的。

### 七、测试：20 条

上游 18 条里**覆盖 16 条**，2 条搬不过来（上节）；另加 4 条本仓特有
（共享子结构不是环、`createdAt` 非负且不超 `2^53-1`、七条通道正反两面）。

`Dsh.Session` 侧加了一个 `RequireMessageIdentity`：上游 `adoptSessionEvent` 第三层
（`assertMessageEventShape`）有五条判据，本仓只有"消息必须有身份"这一条可达
（其它四条被 record 的必填构造参数挡住）。少了它，"没有身份的消息"可以落盘。

### 八、下一批

**`B3.1h1`**：`JSON → SessionEvent` 的桥。规模按"本仓要实现多少种事件"算，不按"上游有多少种"算——
本仓 `KnownSessionEventTypes.All` 已经是完整的 **62 项**（与上游逐字一致），但只有 **15 种**
有具体 record，其余 47 种经 `C110` 落成 `UnknownSessionEvent`（需 `ignorable` 才能穿过，否则拒，
与上游 fail-closed 语义一致）。桥要做的是这 15 种的载荷解析 + `C149` 的 `fallback` 判据。

⚠️ **命名空间陷阱（给 `h2` 留的便条）**：`Dsh.Session.Persistence.Jsonl` 的命名空间是
`Dsh.Session.Persistence.Jsonl`。今天它不引 `Dsh.Session.Persistence` 程序集，所以
`Dsh.Session.Persistence` 这个命名空间对它不可见、无影响。`h2` 一旦让它引父程序集，
C# 的"先当前命名空间、再父命名空间"规则会让 `Dsh.Session.Persistence.Jsonl` 里的裸类型名
多出一层候选。

**判据进度：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 185 条硬错误 0 |
| ② 上游 spec 逐条对照 | 🟨 格式层四条边 + catalog 五个 spec + `storage-contract.spec.ts` 16/18 已对完；`contract.ts` / `live-write-contract.ts` 归 `h2` |
| ③ 分层不变量 | ✅ 全绿 |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 内存里的物理行可对；**磁盘字节**要等 `h2` 的 zstd 与原子发布 |



---

## 33. B3.1h（第四刀）：`Dsh.Session.Json`（强类型事件 → 格式层 JSON 的桥，前两片）

### 一、这一层上游没有，所以没有"照抄"这个选项

TS 里 `SessionFormatEvent` 与 `SessionEvent` 是**同一个运行时对象**的两套类型声明：
`SessionFormatEvent` 只保证 `type/seq/time/data` 在，`SessionEvent` 把它收窄成按 `type` 判别的联合。
于是上游 `decodeRow` 出来直接 `as SessionEvent`、`encodeEvent` 直接吃 `SessionEvent` ——
**中间没有任何转换代码**。

本仓必须有这道转换，因为两条既有的架构约束同时成立：

1. `SessionEvent` 是**强类型 record 联合**（`switch` 到子类就有载荷，不转型）；
2. 格式层铁律不许 `Dsh.Session.Format*` 引 `Dsh.Session`。

所以这一层的正确性只有三个来源：逐字段对照上游类型、往返等值、以及"不支持的形状当场抛"。
最后一条不是洁癖——一条编错形状的事件写进日志，症状是"这行日志自己读不回来"，
而且要等到下次打开会话才发现。

**它引 `Dsh.Session` 与 `Dsh.Session.Format` 都是对的**（铁律约束的是 `Dsh.Session.Format*` 那一侧）；
后端工程 `Dsh.Session.Persistence.Jsonl` 引 `Dsh.Session` 同理。

### 二、键序：不是互操作契约，但对账需要它

上游日志里的键序**由生产路径决定**，不是契约：

- `Session.append` 产出 `{type, seq, time, data, ...surfaceMetadata}`，
  而 `surfaceMetadata` 里 `sourceEventSeqs` 排在 `surfaceOp` **之前**；
- `data` 里的消息键序由各工厂字面量决定 —— 五个工厂都走 `createMessage({...input, id})`，
  于是 **`id` 恒在最后**，但 `input` 的内容各不相同：
  `user`/`developer` 是 `{content, source}`（`role` 由外层追加，所以 `role` 在 `source` 之后），
  `system`/`assistant` 是 `{role, content, source}`，
  `tool` 是 `{role, source, toolCallId, content, isError}`；
- `ReleasedV2Codec.encodeEvent` 在没有 `sourceEventSeqs` 时**原样返回**原对象，键序一路带到磁盘。

**结论与本仓的选择**：互操作只依赖键集，所以信封固定成
`type, seq, time, data [, sourceEventSeqs] , surfaceOp [, ignorable]`（照上游两条字面量顺序拼），
而**消息家族逐个角色照上游工厂字面量的顺序写**。后者比"统一一套顺序"多花一点代码，
换来的是"同一段历史能否与上游逐字节对账"这个维度还在——本仓这一层的存在意义正是
"没有上游可抄"，少一个可比较的维度就少一条能发现写错的通道。

### 三、四处最容易写错的形状

1. **`session/end-seed` 的 `data` 在非种子时是 `{}`，不是 `{"inherited":false}`。**
   上游类型是 `{ inherited?: true }`：只有"是种子"这一个方向能被写出来。写错方向**不报错**——
   它把活工作静默归类成种子历史。
2. **`SurfaceOp` 是 `readonly record struct`，`default` 就是 `Append`。**
   直接把它当结构体序列化会得到 `{"isReplace":false,"startSeq":0,"endSeq":0}`，
   而端上只认字符串 `"append"` 或那个三元对象。类型上"能序列化"，语义上完全不是那个形状。
3. **`user/message` 的 `data` 就是消息本身**，而 `developer`/`system`/`tool-result` 的是
   `{turn, step, message}`。照着"都包一层"的直觉写会得到一份读不回来的日志。
4. **`isError` 是"存在即 true"那六处的反例**：类型上可选、运行时必写，`false` 也要写出键。
   而 `offloaded` / `ignorable` / `interrupted` / `startsSeries` / `inherited` / `deferLoading`
   六个字段的类型是**字面量 `true`**，为假时**键不能出现**——写出 `false` 会被 v2 解码器
   （`ignorable`）或 v4 的键集判据（`offloaded`/`deferLoading`）硬拒。

第四条登记为 `C154`（含 `SurfaceOp` 那条）；字面量类型的退化是系统性的，不是单点。

### 四、`ClrJson`：把"任意 CLR 值"翻成值模型，判据与出站那条路刻意相反

会话事件里有几个字段的类型是 `object`：`ToolResultEvent.Meta`、`UnknownSessionEvent.Data`、
`ModelMessageSource.ReplayState`、`ReplayEnvelope.{Response,Blocks}`、`ToolSchema.Parameters`。
它们的形状由生产者决定，核心不解释。

`Dsh.Ai.ContainerJson` 已经在做类似的事，但**方向相反、判据也就相反**：
那边是**出站**（工具参数要发出去），所以非有限浮点写成 `null`（JS 的
`JSON.stringify(NaN)` 就是那样，"因为一个 NaN 让整条请求失败"上游明确不要）。
这边是**落盘**，判据来自上游 `walkJsonValue`：非有限浮点与 `-0` 一律**拒绝**，
因为日志是事实来源，把 NaN 悄悄写成 null 之后没有第二处能发现它被换过。

顺带一个收获：h0b 那份手写的"七条通道"清单，完备性原来只能靠"类型系统上只有
`object?` 与 `double` 两类能藏非 JSON 值"这个论证；现在每个值都真的走一遍 `ClrJson`，
装不下的当场抛——**判据从论证变成了执行**。

### 五、这一片的边界与剩下三片

| 片 | 内容 | 状态 |
|---|---|---|
| `h1b` | 信封 + `turn/start`、`step/start`、`step/end`、`session/end-seed` | ✅ |
| `h1c` | `turn/end`、`user/developer/system/tool-result` 消息、`tool/call`；消息家族 5 种 + 内容块 7 种 + 来源 4 种 + 附件引用 2 种 + 表面元数据 | ✅ |
| `h1d` | `assistant/message`、`assistant/attempt`：`AssistantStreamRecord` 4 种、`StreamChunk` 7 种、`FinishReason` 5 种、`ReplayEnvelope`、`TokenUsage` | ✅（§34） |
| `h1e` | `request/header`、`request/context`：`EpochHeader`、`LlmCallConfig`、`LlmCallConfigAdapterDefaults`、`ToolSchema`、`RequestContext`；外加 `UnknownSessionEvent`（47 种插件事件的唯一出口） | ✅（§35） |
| `h1f` | 解码方向：`JSON → SessionEvent`，含 `C149` 的 `"fallback"` 当场拒与 `C150` 的 adopt 侧透传 | ⬜ |

**编码方向到此完整**：15 种有 record 的事件 + 47 种插件事件的出口都在。

`h1d` 动手前就摆在桌上的那条陷阱**`PackedStreamRun.Members` 绝不能序列化**已经落到用例里了：
它是本仓的抽象计算属性（`Texts`/`Args` 的别名），上游叫 `texts`/`args`，而 `exactKeys` 判据要求
键集完全相等——多出一个 `members` 键，整条记录被拒。详见 §34。

### 六、测试：56 条（新工程 `Dsh.Session.Json.Tests`）

- `SessionEventJsonTests`（29 条）：信封键序、`ignorable` 两面、四种标量事件、
  `turn/end` 七个变体 + 失败事实的"有值才写"、`surfaceOp` 的两种形状、
  `sourceEventSeqs` 扁平 vs 编码器压成 `[[1,3]]`、表面元数据顺序、
  `user/message` 的 data 就是消息、消息家族四种的 `{turn,step,message}` 外壳、
  `tool/result` 的 `error`/`meta` 各自独立缺席、未移植形状抛。
- `MessageJsonTests`（16 条）：五个角色的键序逐字对照、7 种内容块、4 种来源、
  位图引用的 `name`/`originalDimensions` 位置与缺席、`offloaded` 两面、未知 kind 拒绝。
- `ClrJsonTests`（11 条）：原语、嵌套序、`JsonElement` 转换、已类型化值透传、
  非有限浮点/`-0`/超安全整数/`decimal`/不透明类型/环/深度上限。

**全仓 2,665/2,665 全绿（22 个测试工程），`dotnet build Dsh.slnx` 0 警告 0 错误，
台账 188 条（165 accepted / 23 gap）。**

### 七、下一批

**`B3.1h1f`**（解码方向）。
解码那一半才是解锁 `C138`/`C143`（后端 + 那座桥）与 `C149`/`C150` 的地方；
编码这一半先把"写出去的东西形状对不对"钉死，否则解码的往返断言没有可信的常值。

**判据进度：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 188 条硬错误 0 |
| ② 上游 spec 逐条对照 | 🟨 格式层四条边 + catalog 五个 spec + `storage-contract.spec.ts` 16/18 已对完；`contract.ts` / `live-write-contract.ts` 归 `h2` |
| ③ 分层不变量 | ✅ 全绿（`Dsh.Session.Json` 引 `Dsh.Session` 与 `Dsh.Session.Format` 都合规） |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 内存里的物理行可对；**磁盘字节**要等 `h2` 的 zstd 与原子发布 |

---

## 34. B3.1h（第五刀）：`Dsh.Session.Json` 的助手半边（`h1d`）

新增 `StreamJson.cs`（流记录、七个 chunk、五个结束原因、重放信封、用量）+ `StreamJsonTests.cs`（21 条）。
事件覆盖从 10/15 走到 **12/15**，只剩 `request/header` 与 `request/context`。

### 一、`Members` 那条陷阱，以及它为什么只有逐字比文本才抓得到

`PackedStreamRun.Members` 是本仓的**抽象计算属性**——它只是 `Texts` / `Args` 的别名，
上游那两条记录根本没有这个名字。而 v4 的 `exactKeys` 判据要求键集完全相等，
多出一个 `members` 的整条记录被拒。

所以压缩段必须**逐个具体类型手写**，不能"把 `PackedStreamRun` 的公共属性一起序列化"。
这条错在往返测试里看不出来：读回来时用的是同一个类，`members` 会被它的
`Text`/`Args` 分支静默吸收。**只有逐字比文本能发现**——用例直接
`DoesNotContain("\"members\"")`，三种压缩段各断言一次。

### 二、`name` 的缺席与空串（与 `C154` 相反的一条）

C154 说"字面量 `true` 的字段为假时键不能出现"。`name` 走的是反方向：
上游是 `name?: string`，**缺席**表示"这条 delta 没带名字"，**空串**表示"带了名字，名字是空串"。
两者在 `tool-call-delta` 与 `tool-call-chunks` 两处都出现，用
`string.IsNullOrEmpty` 合并会让压缩记录把"有的带名字有的不带"判成同一段——
而合并后的段名取决于谁先来，纯属巧合。

写出来的形状因此是三分支（`null` → 不写键、`""` → 写空串、其余 → 写值），
两处各测三次。

### 三、`failure` 与 `error`：同名不同字，照各自的上游类型写

`turn/end` 的 `reason.kind === 'error'` 里载荷字段叫 **`error`**；
`finish` 的 `reason.kind === 'error'` 里载荷字段叫 **`failure`**（`aborted` 也一样）。
统一成同一个名字"读起来更整齐"，但那是改上游形状——读一方按 `failure` 取，
取到 `undefined` 之后会当成"没有失败事实"。

### 四、`replayState.blocks` 缺席 ≠ 空数组

缺席表示"这个适配器的元数据与块结构无关，信封原样穿过装配"；
空数组表示"元数据与块有关，但一块都没发出"。
上游装配靠这个区别决定「丢块时要不要同步丢元数据」——合并两者会让它丢掉不该丢的。
两条用例分别钉住这两种形状。

`usage` 的五个可选计数同理：缺席是"适配器没报告这一项"，写成 0 会让 token 计量
把"未知"记成"零消耗"，报表合计永远小于实际。

### 五、`assistant/attempt` 是 log-only

它不在上游的 `SurfaceEventType` 里：不产生表面消息，只留下"这次尝试到底吐出了什么"的证据。
本仓的类型层级同样把它放在 `SessionEvent` 而不是 `SurfaceSessionEvent`，
于是编码器那处 `is SurfaceSessionEvent` 判断自然不给它 `surfaceOp`。
用例断言整条文本完全相等（没有 `surfaceOp`、没有 `sourceEventSeqs`）。

### 六、测试：21 条（累计 77）

- 三类压缩段的键集与键序；`Members` 绝不出现（3 条）。
- 原始 chunk 记录包一层 `time`；七个 chunk 形状逐个钉（含 `block-end` 里嵌套一个内容块）。
- `tool-call-delta` 与 `tool-call-chunks` 的 `name` 三分支。
- `usage` 部分/全量；`finish` 五个变体；`replayState` 有/无 `blocks`、`blocks` 里有 `null`。
- `assistant/message`：完整形状、`usage`/`interrupted` 缺席、写序（`usage` 在 `interrupted` 之前）、
  有 `surfaceOp` 无 `sourceEventSeqs`。
- `assistant/attempt`：整条文本相等，确认没有表面元数据。
- 未编的 `request/header`、`request/context` 仍抛。

**全仓 2,686/2,686 全绿（22 个测试工程），`dotnet build Dsh.slnx` 0 警告 0 错误，
台账 188 条（165 accepted / 23 gap）。**

### 七、下一批

**`B3.1h1e`**：`request/header`（`EpochHeader` + `LlmCallConfig` + `LlmCallConfigAdapterDefaults` +
`ToolSchema` + `RequestHeaderReason`，含 `startsSeries?: true`）与 `request/context`
（`RequestContext` 四字段）。已经量到的两条：

- **`ToolSchema` 上游的字段顺序是 `deferLoading?, name, description, parameters`**——
  `deferLoading` 在最前，且它是 `deferLoading?: true`（又一处"存在即真"）。
- `RequestHeaderReason` 是四个字符串字面量（`initial`/`resume`/`change`/`series`）；
  退役的第五个 `fallback` 必须由 `h1f` 的读取器当场拒（`C149`），不能落到枚举默认成员。

之后 **`h1f`** 解码方向，再 **`h2`** 后端本体。

**判据进度：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 188 条硬错误 0 |
| ② 上游 spec 逐条对照 | 🟨 格式层四条边 + catalog 五个 spec + `storage-contract.spec.ts` 16/18 已对完；`contract.ts` / `live-write-contract.ts` 归 `h2` |
| ③ 分层不变量 | ✅ 全绿 |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 内存里的物理行可对；**磁盘字节**要等 `h2` 的 zstd 与原子发布 |

---

## 35. B3.1h（第六刀）：`Dsh.Session.Json` 的请求头半边 + 插件事件出口（`h1e`，编码方向收尾）

新增 `RequestJson.cs`（调用配置、适配器默认、工具 schema、路由元数据、原因字面量）+
`RequestJsonTests.cs`（18 条）。顺手把 `UnknownSessionEvent` 也接了——**编码方向到此完整**：
15 种有具体 record 的事件 + 47 种插件事件的唯一出口。

### 一、`ToolSchema` 的字段顺序与直觉相反

上游声明顺序是 **`deferLoading?, name, description, parameters`**——可选项在**最前**。
"把可选字段统一挪到末尾"是排版直觉，不是上游的形状；键序本身不是互操作契约，
但它是对账的维度，所以照声明顺序写。

`parameters` 是 `Record<string, unknown>`（本仓 `IReadOnlyDictionary<string, object?>`），
走 `ClrJson` 转换——它也是 h0b「七条通道」里的一条，非 JSON 值在这里当场拒。

### 二、`temperature` 是「七条通道」里最不显眼的一条

它在 C# 是 `double?`，连 `object?` 都不是，所以 `grep "object?"` 找不到它（h0b 第一版就漏了这条）。
落盘必须过 `SessionJsonNumber.Of(double)`：`NaN`/`±Infinity`/`-0` 一律拒。
用例直接拿 `Temperature = double.NaN` 撞这条判据——不写这条用例，它只会等到某次
"温度莫名其妙变成了 null" 才被发现。

### 三、两条形状规则：为什么在编码器里做

`canonicalHeader` 那两条（空工具列表 → 缺席、什么都没物化的 `adapterDefaults` → 不出现）
在这里**照搬**了。理由不是"顺手规范化"，而是**这两种值在磁盘上没有可写形态**：
真实日志里 `tools` 要么缺席要么非空，`adapterDefaults` 要么缺席要么至少一项为真。
写成 `[]` / `{}` 会造出一个上游从不产生的形状，而"解码上游日志再原样编码"这条往返
会因为它不再稳定。除此之外这一层不做任何规范化——把生产者本该做的事藏进编码器，
会让"生产者没规范化"失去唯一的观测点。

### 四、`data` 的必填性是一个反方向（`C156`）

47 种插件事件塌成 `UnknownSessionEvent(EventType, Data)`，载荷原样透传。
但 `data` 是格式层的**必填键**（`SessionFormatEvent` 的构造要 `type/seq/time/data` 四样都在），
于是 `Data == null` 只能写 JSON 的 `null`。

这与 `C155` 方向相反（可选字段为 null 时**省略键**），两处必须分开看。
判据是「这条字段有没有『缺席』这个合法形态」，不是「值是不是 null」——
一个 repo 里同时存在两个方向并不矛盾，矛盾的是把它们统一成一条规则。

### 五、测试：18 条（累计 95）

- `request/header` 最小形状、四个原因字面量、`startsSeries` 只在其为真时出现。
- 调用配置：四个控制项"有值才写"、`stop` 空数组照样写（上游 `a.stop === b.stop` 判的是身份）。
- `adapterDefaults` 单项/双项/两项皆假被省略。
- `ToolSchema`：`deferLoading` 在最前、`parameters` 走 `ClrJson`、空工具列表被省略。
- `request/context`：`data` 就是载荷本身、四个可选字段的缺席。
- `temperature` 的 `NaN` 与 `-0` 都被拒。
- `UnknownSessionEvent`：载荷透传 + `ignorable` 最后、`data == null` 写成 `null`。
- 三个"从别的程序集加进来的子类"（事件 / chunk / 结束原因 / 流记录）仍抛。

**全仓 2,704/2,704 全绿（22 个测试工程），`dotnet build Dsh.slnx` 0 警告 0 错误，
台账 189 条（166 accepted / 23 gap）。**

### 六、下一批

**`B3.1h1f`：解码方向**（`JSON → SessionEvent`）。这一半才是解锁 `C138`/`C143` 与
`C149`/`C150` 的地方。已经摆在桌上的四条判据：

1. **`C149`**：退役的 `request/header` `"fallback"` 必须当场拒，**不能**宽容落到
   `RequestHeaderReason` 的默认成员（`Initial`）。
2. **`C150`**：adopt 侧的透传分支。
3. **可选字段的 null 与缺席**（`C155`/`C156`）：读一侧两个方向都要收，写回时按各自规则。
4. **`ignorable` 的门**：读一方不认识的 type，带 `ignorable` 才能跳过，否则必须拒绝重建整个会话。

**判据进度：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 189 条硬错误 0 |
| ② 上游 spec 逐条对照 | 🟨 格式层四条边 + catalog 五个 spec + `storage-contract.spec.ts` 16/18 已对完；`contract.ts` / `live-write-contract.ts` 归 `h2` |
| ③ 分层不变量 | ✅ 全绿 |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 内存里的物理行可对；**磁盘字节**要等 `h2` 的 zstd 与原子发布 |

---

## 36. B3.1h（第七刀）：`Dsh.Session.Json` 的解码方向（`h1f`）

新增 `SessionJsonRead.cs`（取值助手 + 不透明载荷的 CLR 树）、`MessageReader.cs`、`ScalarReader.cs`、
`StreamReader.cs`、`RequestReader.cs`、`SessionEventReader.cs`、`SessionEventUnsupportedException.cs`
与 `SessionEventReaderTests.cs`（52 条）。**桥的两个方向到此完整**：15 种有具体 record 的事件既能写也能读。

### 一、读一侧的判据面比写一侧宽，宽出来的那一半全是"装不下"

写的时候，一个 `SystemMessage` 只需要写 `role` 与 `source.kind`；读的时候，日志里那两处**可能互相矛盾**，
而 `SystemMessage` 只装得下其中一处。这类"两份事实在构造之后只剩一份"的地方，读取器是最后能看见它的位置，
所以必须当场拒——等到校验层再发现时，第二份事实已经不存在了。

十一类（`C157` 已登记）：①消息类事件缺 `surfaceOp`（`SurfaceOp` 是 `required`，塞一个 `default` 就是 `Append`）；
②非表面事件带 `surfaceOp`/`sourceEventSeqs`；③`assistant/message` 带 `sourceEventSeqs`；
④`sourceEventSeqs` 非数组或元素非法；⑤`surfaceOp` 形状非法（含多键）；⑥`header.system`；
⑦消息 `role` 与事件类型不符；⑧`system`/`assistant`/`tool` 三种来源各自不符 + 两个 `toolCallId` 不一致；
⑨`tool-addition` 带内联 `tool`；⑩未知 `reason`/`kind`/`systemPromptUpdate`；⑪未知内容块/来源/记录/chunk。

**反向的纪律同样重要：能被目标类型原样装下的判据不许在这一层重复。** 消息 id 为空、
`tool/result` 的 `error` 要求 `isError`、`headerSeq` 与工具新增配套、`sourceEventSeqs` 为空/重复/指向未来、
空 `tools`、空 `adapterDefaults` —— 这些仍归 `SessionEventValidation`。
一条用例专门钉这条分工：`EmptySourceEventSeqsIsReadable` 断言空数组**读得进来**，
意思是"不能为空"的抛出点仍然只有校验层那一个。

文案逐字用上游 `adoptSessionEvent` 那一层的原话（`carries an invalid surfaceOp` /
`must omit header.system` / `message must have role "x"` / `tool-addition must omit inline tool definitions` …），
好让两边的诊断可以并排对照。

**代价是错误优先级变了。** 上游 `validateStoredEvents` 是两遍扫描（先扫全部类型、再逐条 adopt），
所以"第 0 条载荷坏了 + 第 1 条类型不认识"报的是**类型不认识**；本仓逐行解码，第 0 条就抛了。
两条都合理，但同一份坏日志看到的句子不同——这一条写进了 `C157` 的 decision，不是疏忽。

### 二、`C149` 落地：退役的 `"fallback"` 需要一个会话 id 参数

判据本身简单：读到 `request/header` 的 `reason === "fallback"` 当场拒，绝不落到
`RequestHeaderReason.Initial`——那会把一份退役的 pre-release 日志读成一份语义不同的当代日志，
而且读出来的东西看起来完全正常，是最难查的一类。

难点在**文案**：上游那条句子的主语是 `session "${meta.id}"`，而 `meta` 在上游的
`validateStoredEvents` 手上、在读取器手上是没有的。两个选择：
（a）读取器只抛"读不懂"，消息留给后端拼；（b）让调用方把会话 id 传进来。
选了（b）：`Decode(row, sessionId)` 多一个参数，换来一条**逐字照抄**的诊断，而调用方
（jsonl 后端）本来就在解析头行之后才读正文，id 现成。

异常类型也单独立了一个：`SessionEventUnsupportedException : SessionFormatException`。
它与"这份数据坏了"的区别是**能不能靠近**——一个说"去找当时的版本读它"，一个说"去报 bug"；
混用会让两件完全不同的事拿到同一句话。继承 `SessionFormatException` 是为了不跑出调用方的兜底 `catch`。

四个已知字面量之外的取值另抛 `SessionFormatException`（`request/header at seq N has an invalid reason "x"`）：
那是"更新的 harness 加了一个原因"，动作是升级，与 `fallback` 的"旧版本写下的合法日志"不是一件事。

### 三、`ToClr` 的两个坑

**坑一：整数分流不能写成条件表达式。** 第一版是
`IsSafeInteger(v) ? (long)v : v`——条件表达式的静态类型会被提升成 `double`，于是**永远装箱成 `double`**。
渲染出来的文本一模一样（`2` 与 `2`），所有字节级往返断言全绿，只有一条 `Assert.Equal(2L, payload["attempt"])`
会红——而它的报错是"Expected: 2 / Actual: 2"，看着像无意义的自我比较。改成两条 `return` 才真。

**坑二：不透明载荷要保序。** `meta`/`replayState`/`parameters`/`blocks` 的键顺序只有靠插入顺序保住，
而 `Dictionary<,>` 的枚举顺序在净插入场景下是插入顺序**但那是实现细节**。
于是写了一个 60 行的 `JsonObjectMap`（`IReadOnlyDictionary<string, object?>` 的保序实现）。
这条不是洁癖：顺序直接决定"同一段历史两次落盘是否逐字节相同"。

顺带一条读一侧的取舍：整数读成 `long`、其余读成 `double`，**不是**一律读成 `double`。
一律 `double` 看着更"忠实"（JS 只有一种数字），但会让写一侧"拒绝 2^53 以上的整数"这条判据
在读回来再编码时**再触发一次**——一个上游写得出的 `1e20` 在这边变成"超安全整数"。

### 四、"存在即真"在读一侧塌成一条规则

`ignorable`、`offloaded`、`deferLoading`、`interrupted`、`startsSeries`、`inherited` 与
`adapterDefaults.{reasoningEffort,maxTokens}` 七处，读一侧统一成
`Materialized(obj, key) => obj.Get(key) is SessionJsonBoolean { Value: true }`。

**读到 `false` 的正确解释是"没写"，不是"明确写了假"。** 证据在 `canonicalHeader`：
它保留 `adapterDefaults` 的条件是"某一项为 `true`"，于是 `{reasoningEffort:false, maxTokens:true}`
会被规范化成 `{maxTokens:true}`——`false` 与缺席在那条规则下等价。用一条判据收掉七处，
比在七处各判一次布尔更不容易漂。

### 五、字面量对齐：读一侧必须写死字符串，所以配了五条"漂移"用例

写一侧取的是实例属性（`TurnEndReason.Kind`、`StreamChunk.Type`、`ContentBlock.Type`、`MessageSource.Kind`），
读一侧的 `switch` 标签得是编译期常量——两处的对齐**没有任何编译期保证**。
五条用例分别断言四个消息来源、七个回合结束原因、五个取消原因、七个 chunk、七个内容块的
判别值逐字相等。它们看着琐碎，挡的是这一层最隐蔽的一类错误：一个拼错的 `"reasoning-delta"`
会让**所有**真实日志在自己的构建里读不回来，而手搓的夹具用同一份错拼写造数据，测试照样全绿。

### 六、测试：52 条（累计 147）

- **往返 20 条一份清单**：15 种事件各一条（含可选字段拉满的变体），断言
  `Text(Decode(Encode(e))) == Text(e)`。不比对象相等——本仓的消息对 `Content` 是引用比较，
  比对象会在任何一侧新建列表时假红。
- 信封三项（`seq`/`time`/`ignorable`）到位；`ignorable` 只在为真时被认出。
- 表面操作两种形态；空 `sourceEventSeqs` 读得进来（钉"不重复校验层"的分工）。
- `C149`：整条文案逐字断言 + 四个已知原因 + 未知原因。
- 十一类"装不下"逐条（`C157`）。
- 未知类型的三态：可读、带 `ignorable` 时连表面元数据都不读、不带时可读但元数据照判。
- 小联合与流：未知 `kind`/`type` 一律拒；`finish` 的载荷叫 `failure` 不叫 `error`；
  `tool-call-chunks` 的 `name` 三态；`replayState.blocks` 缺席 vs 空数组；`usage` 四个可选计数为 null。
- 不透明载荷：嵌套对象的键序、整数保持 `long`。
- 五条字面量漂移用例。

**全仓 2,756/2,756 全绿（22 个测试工程），`dotnet build Dsh.slnx` 0 警告 0 错误，
台账 190 条（167 accepted / 23 gap）。**

### 七、这一轮的两个环境噪声（不是回归）

`dotnet test Dsh.slnx` 并行跑 22 个工程时出现了三种**每次位置都不同**的噪声：

1. 第一次：`Dsh.Cordis.Tests` 1 红（52 条里 1 条，`Fiber.UpdateState` 相关），单跑 52/52 全绿。
2. 第二次：`Dsh.Loader.Tests` 1 红（72 条里 1 条，
   `IsolationTests.Isolate_WhenTheGroupIsNotIsolating_ShouldStillAllowOnlyOneProvider`），
   单跑 72/72 全绿。
3. 两次都各有**一个工程整份挂住不报结果**（第一次 `Dsh.Llm.Tests`、第二次是一个 96 条的工程），
   `dotnet test` 因此不退出（7–8 分钟以上）。单跑都只有 200 ms 级。

**"红的那条每次换位置、单跑都绿"是时序问题的签名，不是回归的签名**——真实回归会稳定地红在同一个地方。
诱因也查到了：前一轮有一条 `dotnet build` 被 SIGTERM 打断，之后机器上积压了 80 多个 `dotnet` 进程
（`dotnet build-server shutdown` 之后仍有 30 多个 testhost）。同一份 MEMORY 里早就记过
"全仓跑的时候不要并发跑任何 `dotnet` 命令"，这次是它的加强版：**被中断的构建会留下泄漏的进程，
让下一次全仓跑既慢又飘**。

结论口径：**逐工程单跑全绿**（22 个工程全部通过，合计 2,756 条）；全仓一跑的偶发红/挂属于已登记的环境问题
（`C145` 同一个家族），不另立新缺口。下一批开工前先 `dotnet build-server shutdown`。

### 八、下一批

**`B3.1h2`：JSONL 后端本体**（约 3,700 行：`format.ts` 的行扫描器与 zstd 帧容器、`generation.ts` 1059、
`storage.ts` 571、`index.ts` 1837、`lease.ts` 135、`win32.ts` 208）。这一批要把三样东西接起来：
解码器产出的 `SessionEvent`、`StorageContract` 的校验、以及磁盘上的 v4 物理行。

已经量到的五条：

1. **`C150` 的翻译点就在这里**：后端必须在解码边界把 `SessionEventUnsupportedException` 翻成
   `Dsh.Session.Persistence` 的 `SessionFormatUnsupportedException` 并挂上 `SessionLocation`。
2. **`C151`**：`flush()` 的 `AggregateError` 在 C# `await` 下会被拆包，必须自定义异常承载
   `IReadOnlyList<Exception>`。
3. **zstd 帧边界只能用 `ZSTD_findFrameCompressedSize`**，不能靠 `UnwrapStream` 的 `consumed`
   （它会跨帧继续解码）。
4. **`ZSTD_c_checksumFlag` 必须显式置 1**，否则 fhd 是 `0x20` 而不是 `0x24`。
5. **撕裂尾巴的判据靠 `NeedMoreData`**：截断帧返回 `OperationStatus` 而不是抛。

**判据进度：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 190 条硬错误 0 |
| ② 上游 spec 逐条对照 | 🟨 格式层四条边 + catalog 五个 spec + `storage-contract.spec.ts` 16/18 + `adoptSessionEvent` 的十一条判据已对完；`contract.ts` / `live-write-contract.ts` 归 `h2` |
| ③ 分层不变量 | ✅ 全绿（`Dsh.Session.Json` 引 `Dsh.Session` + `Dsh.Session.Format`；不引 `Dsh.Session.Persistence`） |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 内存里的物理行可对；**磁盘字节**要等 `h2` 的 zstd 与原子发布 |

## 37. B3.1h2（第一刀）：JSON 文本层（`h2a`）

`h1f` 收口之后 `Dsh.Session.Json` 两个方向都完整了，于是 `h2`（JSONL 后端本体）看上去可以开工。
真要动手时发现**第一件事不是写后端**：上游那 3,700 行里，凡是碰文本的地方都是
`JSON.parse(line)` / `JSON.stringify(record)`——两个 Node 内建。

### 一、这一层此前根本不存在

`grep Utf8JsonReader src/` 与 `grep -i stringify src/` 都是**零命中**。也就是说本仓到今天为止
**没有任何一处把 JSON 文本变成 `SessionJsonValue`**（也没有反过来）。此前的所有用例都是从
C# 代码或 `SessionJsonValue` 构造夹具，没有任何一条走过"磁盘上的字节"。

而第一刀要切的 `format.ts` 里，`eventLine`、`eventLines`、`parseHeaderRecord`、`scanLog`、
`consumeEventLine` **全部**是"字节 ↔ 文本 ↔ 值"的转换。所以这批的边界不是上游的函数边界，
而是**依赖边界**（`C142` 的老毛病）：先补文本层，才谈得上头记录层与扫描器。

### 二、写作方向早就在，但它的身份是"调试串"

`SessionJsonText.Render` 与 `Dsh.Cosmokit.JsNumbers.Format` 都已经存在（`SessionJsonValue.ToString()`
用的就是它们），代码写法与 `JSON.stringify` 一致。问题在**身份**：类文档写的是
"只服务调试与断言消息"，落盘字节"由持久化包产出"。

这句在当时没错——持久化包还不存在。但它留下了一个陷阱：等 `h2` 真的来接这一棒，
"把 `Render` 拿去写文件"看起来像是**降级使用一个调试工具**，于是下一个人会另写一份。
本批把它提升为**唯一实现**，并把文档改成"两个方向各自的唯一实现，判据是逐字节"，
免得将来长出第三份（这一层已经吃过"同一条规则两份实现"的亏：`C131`/`C129`/`JsText`/`V4Js`）。

### 三、用 Node 当独立裁判（这一批最值钱的东西）

上游用的是语言内建，所以**没有 spec 文件可读**——这正是 `h1` 那座桥的处境（"上游没有这一层"），
只不过这次的对家不是"两套类型声明"，是 **V8 的实现**。规矩照旧：期望值不许想，要去取。

做法是跑一个 Node 22.22.2 脚本，产出 126 条 `JSON.stringify(x)` 输出（固定种子的随机 double、
ES 四个排版分支的边界值、五个具名转义、孤立代理项、成对代理项、非 ASCII、容器与重复键），
嵌进测试当 `JsStringifyOracle`，断言是：

```csharp
Assert.Equal(text, SessionJsonText.Render(SessionJsonText.Parse(text)));
```

一条用例同时钉住两个方向的字节。**它当场证明了两件原本只是"推理"的事**：

1. `double.ToString("R")` 的最短往返数字串与 V8 的 `Number::toString` **逐位相同**
   （126 条里含 60 个随机 bit pattern，分布在 1e-305 到 1e+254）。
2. 既有的转义器确实等于 `JSON.stringify`（含 U+2028/U+2029 **不**转义、孤立代理项转 `\udxxx`、
   `\u00xx` 用小写）。

另外补了一条**夹具自证**（`OracleCoversNumbersStringsAndContainers`）：钉住条数与几个关键形态。
理由还是那条老教训——"夹具生成器写错了"与"实现写错了"在断言上长得一样，上一批刚被
`AssistantData` 的哑参数咬过。

### 四、实测纠正了四条我本来会写错的东西

| 我以为 | 实测（Node 22.22.2） |
|---|---|
| `JSON.parse` 吃 ES 的 `WhiteSpace`（含 `\u00a0`、`\ufeff`） | **只有** U+0009/U+000A/U+000D/U+0020；`\u00a0`、`\ufeff`、`\u2028`、`\u3000`、`\u000b`、`\u000c` 开头一律 `SyntaxError` |
| `\u` 转义用大写十六进制（本仓别处都这么写） | `JSON.stringify` 用**小写** `\u001f` |
| U+2028/U+2029 该转义（它们能断开 JS 源码） | **不转义**，原样输出 |
| 重复键取后到者、位置也算后到 | 值取后到者，**位置留在首次出现处**（`{"a":1,"b":2,"a":3}` → `{"a":3,"b":2}`） |

第一条尤其危险：`Dsh.Ai` 里的 `JsText`（JS 空白，含 `U+FEFF`、不含 `U+000B`）与这份
**是两个不同的集合，而且方向相反**。照抄那一份会让"`\ufeff` 开头的日志"从读不了变成读得下去。
第四条本仓已经在 `SessionJsonEntries` 里做对了（构造函数注释写着同一句话），
只是没人把它和 `JSON.parse` 对上过。

### 五、解析即值模型（`C158`）

值模型是**闭**的（`C123`）：`SessionJsonNumber` 在构造期就拒非有限与 `-0`，
所以"`JSON.parse` 的中间产物"在 C# 里没有落脚点——要么解析期就拒，要么让数字类型能装 `Infinity`。

选了前者。可见差异只有一句诊断的主语：一份 `createdAt` 为 `1e999` 的头，上游走到
`isHeaderLine` 时 `Number.isSafeInteger(Infinity)` 为假，报 `corrupt session log: first line is not a
session header`（把"读不懂"说成"坏了"）；本仓报解析期的 `not lossless JSON`（把坏数字说对了位置）。
判据一致（都拒），登记为 `C158`。

下溢不拒：`1e-999` 落成 `0`，与 V8 相同（`double.TryParse` 的原生行为，注释里写明了为什么
不把它改写成"溢出即失败"）。

### 六、两个方向都改成显式栈

原来是递归渲染。递归在这里不是风格问题：**深度是输入**。一份嵌套一万层的日志行，
递归渲染在 .NET 里是**栈溢出直接杀进程**（不可捕获），而上游 `JSON.stringify` 抛的是
可捕获的 `RangeError`——"读一份坏日志"这条路径上，能抛的失败才是可恢复的失败。

所以 `Render` 改成显式栈（标点当成步骤推回去），`Parse` 从一开始就写成显式栈。
`DeepNestingIsParsedAndRenderedWithoutRecursion` 用 50,000 层钉住它。

### 七、测试与账

`SessionJsonTextTests` **42 条**（oracle 126 条文本算 1 条用例，另有自证 1 条、
空白 4+6、数字文法 10、字符串与分隔符 7、空文档与尾随 6、重复键 1、非有限/负零 1、
下溢 1、深嵌套 1、坏 UTF-8 1、数字往返 1、两个重载一致 1）。
`Dsh.Session.Format.Tests` **27 → 69**；全仓 **2,756 → 2,798**（22 个工程，`exit=0`，0 红）。
差异账 **190 → 191 条**（168 accepted / 23 gap），`C158` 新增。

### 八、下一批

**`B3.1h2` 第二刀：头记录层**（`format.ts` 100–380 行）。已经量好的五条：

1. **`parseHeaderRecord` 的六步顺序即行为**：非空且**恰好一个** `\n` 在末尾 → 解析 →
   是对象 → **先拒外来版本** → 拒退役策略字段 → `isHeaderLine` → `createRestore`
   （`strict` + `transformed`）。"先拒版本"的理由写在源码里：未来版本的日志**不需要**满足
   这一份构建的结构判据，用户必须看到"去升级"而不是"日志坏了"。
2. **`isHeaderLine` 是十键白名单**，不是 `SessionFormatHeader.Snapshot` 那套（后者允许任意键）。
   六必填（`type`/`version`/`id`/`createdAt`/`isSeeded`/`delegationDepth`）+ 四可选
   （`cwd`/`parentSession`/`origin`/`agentPreset`）。`cwd` 还要 `isAbsolute`——**`C129` 的老坑**。
3. **版本号非数字时 `refuseForeignFormatVersion` 直接放行**（`typeof version !== 'number'` 早退），
   由后面的 `isHeaderLine` 拒。两个函数各自少判一半，合起来才是完整判据。
4. **`fromHeaderLine` 把切点扔掉**：它返回 `inheritedEventCount: 0`，而 `parseHeaderRecord`
   只取 `.meta`。切点唯一的真源是正文里最后一条带标记的 `session/end-seed`。
5. **`toHeaderLine` 的两条前置**：`isSeeded` 必须给切点；未 seeded 时切点必须为 0。
   写一侧还要把 `delegationDepth ?? 0` 折进去（逻辑头里它是 `long?`）。

**判据进度（本批之后）：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 191 条硬错误 0 |
| ② 上游 spec 逐条对照 | 🟨 `JSON.parse` / `JSON.stringify` 由 126 条 Node oracle 顶上；`format.ts` 的路径半边已对完，头记录层与扫描器归下一刀 |
| ③ 分层不变量 | ✅ 全绿（文本层在 `Dsh.Session.Format`，不引 `Dsh.Ai`/`Dsh.Session`；`JsText` 的空白集合**没有**被抄进来） |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 **一行之内的字节已钉死**（126 条 oracle）；磁盘上的**整份文件**仍要等 `h2` 的扫描器、zstd 与原子发布 |

## 38. B3.1h2（第二刀）：头记录层（`h2b`）

`format.ts` 538 行里，路径半边在 `h1a` 已经做完，这一批是**第一行**剩下的部分：
`toHeaderLine` / `fromHeaderLine` / `isHeaderLine` / `parseHeaderRecord` /
`refuseForeignFormatVersion`（100–380 行）。它是 `h2` 里唯一"读和写都要"的一层：
写的时候把逻辑头变成一行字节，读的时候把一行字节变回逻辑头 + 一条绑定好的重建流。

### 一、两套"头白名单"，而它们不一样

这是本批最容易做错的一件事，也是"名字引起的联想"最典型的场合：

| 判据 | 管的是什么 | 键 |
|---|---|---|
| `ReleasedV4Validation.AssertReleasedV4Header`（落盘侧，`h0a`） | **逻辑头**（喂给编码器的对象） | 九键：`version, id, createdAt, isSeeded, delegationDepth` + 四可选。**不含 `type`**，多一个就拒 |
| `JsonlHeaderLine.IsHeaderLine`（读取侧，本批） | **物理行**（磁盘上那一行解析出来的对象） | 十键：上面九个 + `type`，`type` **必须有且等于 `"session"`** |

于是 `ToHeaderLine` 喂进去的对象**不能**带 `type`（否则编码器的白名单拒它），
而 `EncodeCurrentHeader` 吐出来的记录**一定**带 `type`（v2 编码器第一件事就是写它）。
两边都叫"会话头"，合成一套会立刻做错一头——所以本仓照上游分在两个包里，
`ToHeaderLine` 只负责"喂什么"，`IsHeaderLine` 只负责"收什么"。

### 二、六步顺序即行为

`ParseHeaderRecord` 的顺序：①恰好一个换行且在末尾 → ②能解析成 JSON → ③是对象 →
④**先拒外来版本** → ⑤拒退役政策字段 → ⑥十键白名单与字段类型 → ⑦建重建流。

第 ④ 步的位置是整段里最要紧的一处。理由是上游注释里写着的：**未来版本的日志根本不需要
满足这一份构建的结构判据**，而它的用户必须看到"去升级 harness"，永远不该看到"日志损坏"。
用例 `AForeignVersionIsRefusedBeforeAnyShapeCheck` 拿一份 `{"version":5,"junk":[1,2,3]}`
（形状全错）钉住它：报的是 `uses log format v5 … upgrade the harness`，不是 `corrupt session log`。

配套的一条反直觉处：**`refuseForeignFormatVersion` 在版本不是数字时直接早退放行**，
把那一支留给后面的 `IsHeaderLine` 报"不是会话头"。两个函数各少判一半，合起来才是完整判据
（`ANonNumericVersionFallsThroughToTheShapeCheck`）。在拒绝版本的那一步补上"非数字也拒"，
文案就变了。

### 三、缺席 ≠ `null`（又是这一条）

四个可选字段 `cwd`/`parentSession`/`origin`/`agentPreset`：**键缺席**合法，
**值是 `null`** 非法。上游写的是 `value.cwd === undefined || (typeof value.cwd === 'string' && …)`,
而 JSON 里的 `null` 既不是 `undefined` 也不是 `string`。

本仓的 `SessionJsonObject.Get` 对"键缺席"和"值是 null"**都返回 `null`**，所以
这一层必须先 `ContainsKey` 再取值——`AbsentOptionalsAreFineButNullOptionalsAreNot`
专门把这两半拆成两条断言，免得哪天有人把 `ContainsKey` 优化掉。

### 四、切点被扔掉，这是刻意的

`fromHeaderLine` 算出来的 `inheritedEventCount` 恒为 0，而 `parseHeaderRecord` **只取 `.meta`**。
切点唯一的真源是正文里最后一条带标记的 `session/end-seed`。
本仓保留了 `FromHeaderLine` 返回 `SessionStorageMetadata` 这个形状（而不是直接返回
`SessionHeader`），只为让"这里曾经有一个切点、它被扔掉了"在代码里有个可见的位置。

同理，`ToHeaderLine` 的两条前置不是参数校验，而是"这个头自相矛盾"的判据：
seeded 却不知道切到哪儿 → 读者会从头读，fork 出来的会话多一段父会话的历史；
未 seeded 却带着非零切点 → 恢复时前 N 条被当成继承来的跳过。

### 五、顺手修掉的一处：版本号印不出来

`h0b` 里 `SessionFormatRefusals.SessionFormatVersionRefusal(string id, long version)` 收的是
`long`。但上游这句文案的主语是 JS 的 `number`：一份坏头里的 `"version": 4.5` 会印成
`v4.5`，`"version": 1e300` 会印成 `v1e+300`。收 `long` 时这两种输入印出来是
`v4`（截断）与 `long.MinValue`（越界转换）——用户拿这句话去找版本，会找到**不存在**的版本。

改成 `double` 并用 `JsNumbers.Format` 印（与 JS 的 `String(version)` 同一份规则）。
两个既有调用点（`StorageContract` 与两条测试）本来就传整数，行为不变；
新增的三条用例钉住 `4.5` / `1e300` / `0` 的印法。**这条不是本仓与上游的差异，而是把一处
差异改没了**，所以账本不新增条目。

### 六、`catch` 保留，但把原始异常挂上

上游建重建流那一步是裸 `catch {}`，把任何失败都归成"第一行不是会话头"。本仓保留结论
（文案逐字），但把原始异常放进 `InnerException`。上游丢掉它是因为 JS 的 UI 只显示 message；
C# 这边丢掉它，下一次"编解码器里有个 NullReference"就会伪装成"日志损坏"，
而这条路径正好覆盖"读别人机器上的日志"。

### 七、测试与账

`JsonlHeaderRecordTests` **57 条**：往返（每个逻辑字段）+ 物理键序与逐字节 + 两条切点前置 +
头记录边界 3 + 非对象 5 + 非 JSON 3 + 外来版本（顺序）1 + 版本印法 3 + 非数字版本 3 +
退役字段 1 + 多余键 1 + 六个必填键 6 + 最小头 1 + 字段类型 16 + 缺席/`null` 1 + 可选字段形状 6 +
`isAbsolute` 按平台分叉 3（`C129`：`C:/abs` 在 Windows 上是绝对的、在 POSIX 上不是，
所以这条只能断言 `OperatingSystem.IsWindows()`，写成定值就把"跟着平台走"测成"写死了"）。

`Dsh.Session.Persistence.Jsonl.Tests` **40 → 97**；全仓 **2,798 → 2,855**（22 个工程）。
全仓一跑仍有一条 `Dsh.Session.Tests` 的偶发红（1/295，单跑全绿）——§36 第七节那条已登记的环境问题，
本批没有引入新的红。账本 **191 条不变**（本批没有新增与上游的行为差异，第五节是把差异修掉）。

### 八、下一批

**`B3.1h2` 第三刀：行扫描器**（`format.ts` 380–538：`SessionLogScanner` + `scanLog`）。
§37 里我写过"`C150` 的翻译点也在头记录层"——**那句是错的**，量完才发现它在扫描器里：
`consumeEventLine` 捕获 `assertV4RowAdmission` 抛的 `SessionFormatUnsupportedMigrationError`
并翻成 `SessionFormatUnsupportedError`（`C150` 要的"同一个引用"判据也在那里）。
已经量好的五条：

1. **`write(chunk)` 只保留末尾不完整的那一段**，且跨写片段要**复制**（解码器可能在 `write` 返回后
   复用自己的输出缓冲）。
2. **`committedBytes` 只在整行成功后推进**，`inputBytes` 每来一块就推进；两个游标不同步是刻意的。
3. **`issue` 只记第一条**（`this.issue ??= issue`），之后的行一律不再记，但
   **`turn/end` 会把已记的那条重新抛出来**——"读到回合结束就抛第一个错误"是这条可恢复语法的全部。
4. **自有结构拒绝先于可恢复抑制**：`assertV4RowAdmission` 在 `issue` 判断**之前**跑
   （注释写着理由：它不依赖解码器状态）。
5. **`finish()` 忽略末尾没有换行的那一段**（撕裂尾巴），并对产物跑
   `assertReleasedV4Relationships`。

**判据进度（本批之后）：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 191 条硬错误 0 |
| ② 上游 spec 逐条对照 | 🟨 `format.ts` 的路径半边 + 头记录层已逐函数对完；扫描器与 zstd 归下一刀 |
| ③ 分层不变量 | ✅ 全绿（后端引 `Format`/`Format.Catalog`/`Session`/`Persistence` 四份，与上游 `format.ts` 的 import 一致） |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 一行之内的字节已钉死（126 条 oracle）；**头这一整行**现在也逐字节钉住；整份文件仍等扫描器与 zstd |

## 39. B3.1h2（第三刀）：行扫描器（`h2c`）

`format.ts` 380–538：`SessionLogScanner` + `scanLog`。这一批是 `h2` 里唯一**有状态**的一层，
也是整条读路径上唯一"错了不会崩、只会丢数据"的地方。

### 一、两个游标不同步，这就是全部的契约

- `inputBytes`：**每来一块就前进**（含还没凑成整行的尾巴）。
- `committedBytes`：**只在整行解码成功之后前进**，值等于那一行末尾（含换行）的绝对偏移。

差出来的那一段尾巴正是崩溃时会被截掉的字节。用 `inputBytes` 去截，下一次追加就会从半行中间开始，
产出一条永远解析不了的第一行；用"最后一条事件的结尾"去截，则会把还没来得及落盘的那行的换行吃掉。
`TheTwoCursorsAdvanceIndependently` 把三个时刻（刚吃完头 / 一整个回合 / 半行）的二元组逐个钉住 ——
这条判据不能用"最终事件条数对不对"代替。

### 二、可恢复模式那条古怪的语法

`issue` 只记**第一条**（`??=`），之后每一行都**不再解码**（条数不动、`committedBytes` 不动），
**但 `turn/end` 会把已记的那条重新抛出来**。三个面各一条用例：

| 行为 | 用例 |
|---|---|
| 只报第一条（不是最后一条，也不是新造一条） | `TheFirstIssueIsRaisedWhenTheTurnEnds`（两行坏、报的是第 2 行） |
| 坏行之后一律不算数 | `RecoveryStopsTheContiguousPrefixAtTheFirstBadRow` |
| 没有 `turn/end` 就静默截断 | `RecoveryWithoutATurnEndSilentlyTruncates` |

**写这条用例时我自己先错了一次**：第一版把 `turn/end` 放进了"坏行之后"的那段日志里，
然后断言"只截断不抛"——跑出来抛了，而我第一反应是"实现错了"。实际是**测试错了**：
那个 `turn/end` 正是抑制器的释放点。这是这个移植里第 21 次"测试错、实现对"，
而且它又一次证明了那句老话——跑红先问"这个期望是从上游读来的，还是我想出来的"。

### 三、结构拒绝跑在抑制器前面

`assertV4RowAdmission` 在"有没有已记错误"这个判断**之前**执行。于是"退役事件类型"
这类**自有**判据在可恢复模式下依然当场抛。上游注释写的理由是"它不依赖解码器状态"；
反过来看更狠：挪到后面的话，一份坏行之后的退役类型会被静默跳过，而它本该是一次"去升级"。
`AStructuralRefusalStillThrowsAfterAnIssue` 用"坏行 + 无 `ignorable` 的 `tool/code-dispatch`"钉住。

### 四、`C150` 的一半在这里落地

```csharp
catch (SessionFormatUnsupportedMigrationException error)
{
    throw new SessionFormatUnsupportedException(error.Message);
}
```

上游是同一个 message、**新实例**（不是透传同一个引用）。这一步不做，调用方的
`catch (SessionFormatUnsupportedException)` 会漏掉它，"去升级"就会被报成"日志损坏"。
另一半（解码边界：`SessionEventUnsupportedException` → 持久化层类型 + `SessionLocation`）
仍然没有落点——扫描器交出的是**物理**事件，解码发生在后端读路径上（`h2d`）。`C150` 的
`decision` 已按"落了一半"改写，状态仍是 gap。

### 五、为什么扫描器交出的不是 `SessionEvent`

上游 `finish()` 写的是 `events: artifact.events as unknown as SessionEvent[]`——纯 cast，
零转换，因为两套声明指的是同一个运行时对象。本仓没有这种重合，所以
`JsonlLogScan.Events` 的类型是 `IReadOnlyList<SessionFormatEvent>`，桥必须在**后端**显式调用一次。
把它藏进扫描器里会让"格式层不认识会话强类型"这条分工消失（那正是 `C142` 那张依赖图的意义）。

### 六、跨写片段要复制

整行（块内自带换行）可以零拷贝直接解析；**尾巴一律抄走**（`MemoryStream`）。
上游注释："a decoder may reuse its output buffer after `write()` returns"；
本仓同理——调用方没有任何义务在 `Write` 返回后保住那块缓冲区。
`ALingSplitAcrossWritesIsReassembled` 用逐字节喂入钉住拼接，`TheIncrementalPathMatchesTheWholeBufferPath`
用 3 字节切片钉住"增量与整块两条路给出同一份结果"。

### 七、一处刻意不照抄的地方

上游 `write` 在 `finished` 之后抛裸 `Error`。本仓抛 `InvalidOperationException`：
**这不是日志的性质，是调用方的 bug**。把它混进 `SessionFormatException` 会让
"日志损坏"那条 `catch` 吞掉一个编程错误——而 `JsonlHeaderPolicy` 那次把裸 `Error`
翻成 `SessionFormatException` 是对的，因为那一条说的确实是日志内容。

### 八、测试与账

`JsonlLogScannerTests` **15 条**；`Dsh.Session.Persistence.Jsonl.Tests` **97 → 112**；
全仓 **2,855 → 2,870**（22 个工程，`exit=0`，**0 红**——这一轮连那条偶发红都没出现）。
账本 191 条（`C150` 的 decision 改写，状态不变）。

### 九、下一批

**`B3.1h2` 第四刀：zstd 帧容器**（`zstd.ts` 156 + 两个解码器 218）。三条已量判据在
§36 第八节：帧边界只能用 `ZSTD_findFrameCompressedSize`（`UnwrapStream` 会跨帧续解）、
`ZSTD_c_checksumFlag` 必须显式置 1（否则 fhd `0x20` 而非 `0x24`）、撕裂尾巴靠
`NeedMoreData` 而不是异常。之后再进 `generation.ts`（1059）/ `storage.ts`（571）/
`index.ts`（1837）/ `lease.ts`（135）。

**判据进度（本批之后）：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 191 条硬错误 0 |
| ② 上游 spec 逐条对照 | 🟨 `format.ts` **538 行全部对完**；`win32.ts` 命名半边已对；zstd 与三个大文件待做 |
| ③ 分层不变量 | ✅ 全绿（扫描器只交物理事件，桥留在后端） |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 单向：写出去的行字节已钉死；**读回来**还没到后端，且 zstd 容器未做 |

---

## 40. B3.1h2（第四刀）：zstd 帧容器（`h2d`）

上游：`zstd.ts`（156 行）+ `zstd-private-decoder.ts`（178）+ `zstd-public-decoder.ts`（40），
对应 spec 两个文件（`zstd.spec.ts` 的 "Zstandard frame structure" 组 + `zstd.compat.spec.ts`）。
本仓新增 `JsonlZstdFrames.cs`（纯扫描）、`JsonlZstdCodec.cs`（编解码 + 帧解码器）、
`JsonlZstdFrameTests.cs`（29 条），并在 CPM 里落下全仓第二个第三方依赖 `ZstdSharp.Port` 0.8.8。

### 一、上一批留的判据错了一条：帧边界**不能**问 `ZSTD_findFrameCompressedSize`

§39 第九节写着"帧边界只能用 `Methods.ZSTD_findFrameCompressedSize`（`UnwrapStream` 会跨帧续解）"。
前半句是错的，开工时用探针量出来了：

- `ZSTD_findFrameCompressedSize` 对一份**结构完整**的帧返回它的长度，没问题；
- 但它对**撕裂**输入只返回一个错误码（实测 `18446744073709551544`，即 `(size_t)-72`），
  既不给"已经找到几帧"，也不给"从哪个字节开始断"。

而恢复逻辑要的恰恰是后者。**上游 `scanZstdFrames` 本来就是手写的帧头解析器**——它回答的不是
"这一帧多长"，而是"完整帧到哪、撕裂从哪开始"，所以它没有替代品这件事是**上游的设计**，
不是本仓移植时的将就。

**转写之后做了交叉验证**（在探针里，不进仓库）：手写的扫描器与 `ZSTD_findFrameCompressedSize`
在真实帧、Node 产出帧、以及上游手搓的五个 descriptor 变体（`0x00/0x24/0x21/0x42/0x83/0xE3`）上
**逐个吻合**；而六个截断位置上，只有手写那台给得出"撕裂于第 0 字节"。
两台机器算同一件事，答案一致，说明帧尾的算术没有被我抄错。

### 二、`UnwrapStream` 跨帧续解：这条是真的，而且比记的更严重

两帧拼接（20 + 19 字节）喂给 `UnwrapStream`：

```
status=Done  consumed=39  written=13   ->  "header\nevent\n"
```

`consumed` 报的是**整段**长度、`written` 报的是**两帧全文**。所以任何"靠解压器自己停在哪"
来切帧的写法，都会把多帧悄悄合并成一帧。症状不是崩，而是**记录条数对、帧条数错**——
而帧条数是恢复逻辑的分界判据（"撕裂从第几帧开始"直接决定要截掉多少字节重写）。

顺带量到 Node 一侧**行为相反**：一次性 `zstdDecompressSync` 喂两帧只解第一帧就停。
所以 `DecompressFrame` 必须先 `Scan` 切出第一帧再解——少了这一步，"一帧一解"变成了"一次全解"，
而上游的 <code>Decode</code> 恰恰是按帧交付的。

### 三、`InvalidData` 不抛：这一层最容易静默做错的地方

坏校验和的帧喂给 `UnwrapStream`：`status=InvalidData`、`consumed=0`、`written=0`，**不抛**。
Node 在同样输入上是抛的（`ZSTD_error_checksum_wrong`）。

只按"抛没抛"分派的话，坏帧会走进"成功但零字节"那条路，于是**一份内容坏掉的文件被当成
一份空日志**——用户看到的是"这个会话什么都没有"，而不是"这个文件坏了"。所以三个返回码
（`Done` / `NeedMoreData` / `InvalidData`）必须分开判，`InvalidData` 由本仓转成
`SessionFormatException`。

续调循环还要有"零进度"出口：`DestinationTooSmall` 时可能 `consumed == 0` 却仍有输出要排空
（实测目标 1 字节、明文 7 字节：连续几次都是 `consumed=0, written=1`，排完才 `Done`）。
判据是**两者同时为零**才认为打转——"零消费就退出"会丢明文，"零进度也继续转"会死循环。

### 四、两个 `finishFlush` 在实测中完全等价

上游给了两个 options 对象：默认的 `ZSTD_e_end` 与 `decompressZstdPrefix` 的 `ZSTD_e_flush`。
在 16 个截断点 × 两个函数上实测，两列**逐行相同**（同样的长度、同样的抛/不抛）。

于是本仓保留两个入口，但共用同一个 `Drain`：保留的理由是让调用方的**意图**留在代码里
（"我在修一份撕裂的日志"与"我在读一帧完整数据"是两件事），不是因为行为有差。
这条写进了 XML 文档，免得将来有人发现"两个函数一模一样"就把一个"优化"掉。

### 五、扫描器里三处差一字节就全链错位的地方

1. **`contentSizeFlag == 0` 的字节数由 `singleSegment` 决定**，是 1 而不是 0。
   写成 0 会让所有单段帧的帧头读少 1 字节，然后从块头开始整段漂移。
2. **`dictionaryFlag == 3` 是转义值**，表示 4 字节字典 ID（0/1/2 就是字面字节数）。
3. **RLE 块（类型 1）的载荷是 1 字节**，块头里那个 `blockSize` 是"被重复多少次"。
   上游夹具的 `blockSize` 恰好是 1，于是"按类型取 1"和"按 `blockSize` 取"给出同一个答案——
   **那条用例证明不了这条规则**。本仓补了一个 `blockSize = 5` 的 RLE 块，载荷仍是 1 字节，
   按 `blockSize` 跳就立刻读越界。

### 六、`maxFrames = 0` 不是"一帧都不要"

上游写 `if (frames.length === maxFrames) return`，比较发生在 `push` **之后**，于是 `0`
永远不成立、等价于"不设限"。照抄这个怪癖并单独钉一条用例：把它"修正"成返回空，会让任何
用 `0` 表达"没设限"的调用方静默读到零帧，而零帧在上层是"产物存在但没有帧"——
一条会触发损坏判定的分支。

### 七、上游两个解码器合成一个（`C159`）

`NodePrivateZstdFrameDecoder` 走的是 Node 的**私有** stream 句柄（`_handle.writeSync`、
`_writeState` 这个 `Uint32Array`、`kError` 这个 symbol），目的是绕开"Node 只公开一次性同步解压"；
探不到那个形状就回落成 `PublicZstdFrameDecoder`。本仓没有这个缺口（`ZstdSharp` 的
`Decompressor` 本身就是可复用的同步对象），所以一个实现就够。

两条被删掉的分支本身也不可移植：那三个私有字段就是 Node 私有 ABI。连带两处形状变化：
输出缓冲不再复用（上游"产出的 buffer 只在下一次 advance 之前有效"的弱保证，在本仓变成
"产出的数组永久有效"——方向是变强），`frames` 参数收 `IEnumerable<>`。
上游断言实现身份的两条 spec（prefers private / falls back to public）在本仓无对等物，不移植；
而上游那条断言"两个实现**可互换**"的 spec 说明这两者本来就是同一个等价类，合并不改变行为。

### 八、测试与账

`JsonlZstdFrameTests` **29 条**；`Dsh.Session.Persistence.Jsonl.Tests` **112 → 141**；
全仓 **2,870 → 2,899**（22 个工程，`exit=0`，**0 红**）；`dotnet build Dsh.slnx` 0 警告 0 错误
（`IsAotCompatible` + trim/AOT 分析器对 `ZstdSharp.Port` 无意见）。

账本 **191 → 192**：新增 `C159`（accepted），改写 `S001`（decision 记下版本与 trim/AOT 已验证，
test 从"规划"改成真实路径）。

**顺手纠掉一处记账错。** 本批核账时发现 `03-acceptance.md` 上一版写的
"191 条（已接受 168 / 真实缺口 23）"与账本实际不符：按 `differences.jsonl` 逐条数，
加 `C159` 之前是 **169 accepted / 22 gap**。也就是说这个二元组从某一批起就少算了一条
accepted、多算了一条 gap，而总数 191 是对的——所以它一直没被发现（总数对得上就没人去拆）。
数字本身不影响任何判据，但"验收账里的数可以错一条"这件事本身必须记一笔：
以后收批只认 `diff_register.py check` 的输出，不手抄上一版。

**另外记一次流程失误。** 登记 `C159` 时那条 `python -c` 把 `subprocess.run` 调了两次
（一次取 stdout、一次取 stderr），于是同一个 `new` 跑了两遍，多出一个同名的 `C160`，
是 `check` 的"标题重复"检查把它抓出来的。脚本没有 `delete` 子命令，只能按行删掉重渲染——
**更该改的是调用方式**：登记条目时只调一次，把 stdout 与 stderr 一起捕获。

**两处变异验证**（确认用例有牙齿，不是照着实现写出来的）：
把 `blockType == 0x01 ? 1 : blockSize` 改成 `blockSize` → `AnRleBlockContributesOnePayloadByte` 红；
把 `dictionaryFlag == 3 ? 4 : dictionaryFlag` 改成 `dictionaryFlag` →
`EveryHeaderVariantIsMeasuredExactly` 里 `0x83`/`0xE3` 两条红（5 条中 2 条）。两处都已恢复。

### 九、下一批

**`B3.1h2` 第五刀：`generation.ts`（1059 行）。** 它是世代切换与原子发布的主体
（临时文件 → fsync → rename、世代号推进、迁移产物的落位），也是 `C112`/`C138`/`C143`
那组"同一件事的三个面"真正开始收口的地方。之后 `storage.ts`（571）/ `index.ts`（1837）/
`lease.ts`（135）/ `win32.ts` 余下（208）。

**判据进度（本批之后）：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 192 条硬错误 0 |
| ② 上游 spec 逐条对照 | 🟨 `format.ts` 538 行全对完；`zstd.ts` + 两个解码器全对完；`win32.ts` 命名半边已对；三个大文件待做 |
| ③ 分层不变量 | ✅ 全绿（zstd 落在后端工程，格式层零字节涉及压缩） |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 单向：写出去的行字节已钉死；**读回来**的帧层已就位，后端读路径未接 |


---

## 41. B3.1h2（第五刀）：世代切换与原子发布（`h2e`）

上游：`generation.ts`（1059 行）＋ `tests/generation.spec.ts`（1652 行）。spec 里有 **60 个
`it` 块**，其中 8 个是 `it.each`（贡献 22 条），展开后 **74 条执行用例**。本仓 76 条执行用例
逐条对上（多出来的两条见第十节）。

本仓新增：

| 文件 | 行 | 内容 |
|---|---|---|
| `src/Dsh.Session.Persistence.Jsonl/JsonlGeneration.cs` | 1590 | 五个对外的 `*Async` + 发布链 + 校验器 + 内嵌流重放 |
| `src/Dsh.Session.Persistence.Jsonl/JsonlGenerationTypes.cs` | 407 | 契约（六个接口 + 四个异常 + 三个 record） |
| `src/Dsh.Session.Persistence.Jsonl/JsonlPhysicalFileSystem.cs` | 270 | 真实磁盘实现（`wx` / `fsync` / 独占改名） |
| `test/.../GenerationFixtures.cs` | 467 | 临时根目录 / 文本工具 / 假适配器 / 假文件系统 |
| `test/.../JsonlGenerationPublicationTests.cs` | 1503 | 发布链（40 `[Fact]` + 8 `[Theory]` × 22 行） |
| `test/.../JsonlGenerationVerificationTests.cs` | 293 | 校验器（7 条） |
| `test/.../JsonlGenerationCatalogTests.cs` | 123 | 接真实 catalog 的三条端到端 |

### 一、抓到一个真 bug：摘要必须覆盖**全部**字节，包括压缩流自己写出来的那些

第一版的写入分工是这样的——明文走 `Write(byte[])`（句柄 + 摘要 + 计数），压缩那条路把
**句柄**交给 `CompressionStream` 直接写。看着天衣无缝：压缩流写出去的当然是压缩字节，
当然不该进摘要。

结果每一份 zstd 世代都被报成：

```
staged session generation changed during verification
```

原因不在校验器。压缩流只把**头帧**交给了 `CompressionStream` 之外的路径（`CompressFrame(header)`
走 `Write`），正文全部由压缩流内部直接 `handle.Write`，于是暂存文件的 `bytes` 与 `Digest`
只覆盖了头帧——校验器老老实实整份重算，当然对不上。

修法不是"在校验器那边放宽"，而是**把"写入"收敛成一个函数**：

```csharp
async Task WriteMemory(ReadOnlyMemory<byte> chunk)
{
    await handle.WriteAsync(chunk).ConfigureAwait(false);
    hash.AppendData(chunk.Span);
    bytes += chunk.Length;
}
Task Write(byte[] chunk) => WriteMemory(chunk);
```

压缩流拿到的是 `new HandleStream(WriteMemory)` ——**持有委托，不是持有句柄**。
`HandleStream` 只实现写入（`CanRead`/`CanSeek` 恒 `false`，`Length`/`Position`/`Read`/
`Seek`/`SetLength` 一律抛），所以它不可能绕过摘要。

**判据的形态值得记一笔**：这条 bug 的症状是"每一份 zstd 被报成被改过"，不是"某一份被报错"。
症状的**均匀性**就是线索——真正的字节损坏是偶发且指向具体文件的，全部命中说明算的根本
不是同一份东西。

### 二、`C161`：上游一条夹具前提被实测推翻

上游 `jsonl.spec.ts` 里有一条"目标是**另一份迁移**写出来的字节，应当接受"。它怎么造这份字节？
—— `zstdCompressSync`（一次性）。而生产路径用的是 `createZstdCompress`（流式）。

用 Node 22.22.2 起探针量同一段明文载荷：

```
一次性  28b52ffd 24 39c901 …   70 字节      (descriptor 0x24 + FCS 0x39 0x00)
流式    28b52ffd 04 58 c901 …   70 字节      (descriptor 0x04 + window descriptor 0x58)
```

**前 8 字节就不一样**：一次性压缩把内容长度写进帧头，流式不能（它写的时候还不知道长度）。
长度恰好都是 70，所以"看着差不多"——但逐字节比立刻分家。

于是上游那条夹具在本仓**造不出来**（我们只有流式那条路）。做法改成让本仓的写出方在独立目录里
产出一份真实的当前世代当前缀（`ProduceCurrentGenerationAsync`），再用它当"另一份迁移写出的字节"。
登记为 `C161`。

**这条的教训不是 zstd 的**："用另一个 API 造出看起来一样的字节"在跨实现对照里是常见写法，
而它成立的前提是**两个 API 的产物逐字节相同**。本批把这个前提量过了，它不成立。

### 三、发布链的**顺序**就是契约

七步，每一步的位置都有代价：

```
独占新建临时文件(wx, 0600) → 流式写 → fsync → 隔离校验 → 重读源身份 → 独占改名 → 删冗余临时名
```

两处"看起来可以调换"的：

- **把"重读源身份"提到校验之前** → 一份在校验期间被追加过的源会被当成没变。校验要花时间，
  源在这段时间里被别人写是完全正常的；判据必须是"校验**之后**的源还是不是我准备时那份"。
- **把删暂存提到校验之前** → 校验失败时就没有源字节可供诊断。失败路径上最需要的东西，
  不能在成功路径上就先扔掉。

另两条口径：

- **第一次让出在函数入口**（`await Task.Yield()`），不是每块编码之间。上游的
  `await scheduler.yield()` 就在 `publishPreparedMigration` 第一行：它要的是"准备完就立刻发布"
  这条同步路径让开，让同一轮事件循环里的取消/监听先跑。编码期间的让出由
  `EncodeMigrationRowsAsync` 自己按时间做（`MIGRATION_DECODE_YIELD_INTERVAL_MS = 500`）。
- **发布阶段刻意不响应取消**。上游传给 `writeSyncedTemp` 的是 `undefined` 而不是
  `options.signal`——发布一旦开始，中途放弃只会留下一个半写的暂存文件。本仓传
  `CancellationToken.None`，并用一条用例钉住（"发布中途取消不会把成功翻成失败"）。

### 四、Windows 那条路发布完就**没有**暂存名了

`PublishNewWin32` 是**移动**，不是建链接。所以发布成功之后既不能、也不该再去删那个名字。
这一支不写出来，会在每次成功的 Windows 迁移末尾多抛一个 `ENOENT`——用户看到"迁移失败"，
而其实世代已经好好躺在磁盘上了。

实现上用 `string? stagedPath` 在原地置 `null`（而不是给 record 加字段）：三条路径各自置 null
（Windows 发布成功、POSIX 回收成功、冲突路校验通过），`catch` 里只有 `stagedPath is not null`
才清理。

### 五、`C160`：托管面缺失的三件物理能力

| 能力 | 上游（Node） | 本仓 | 后果 |
|---|---|---|---|
| `dev`/`ino` | 真实设备号与 inode | **恒 0** | 身份判据退化成"路径 + 长度 + mtime" |
| 硬链接 | `fs.link` | 退化成 `File.Move(overwrite: false)` | POSIX 的"两个名字指向同一份数据"造不出来 |
| 目录 `fsync` | `open(dir)` + `fsync` | 恒空（`Task.CompletedTask`） | 改名本身的持久性没有保证 |

三条都不影响**判定结果**（冲突仍然冲突、身份变了仍然被发现、发布仍然原子到"要么全有要么全无"），
影响的是**判据的强度**。所以本仓那条 `UsesOneImmutablePublicationAlgorithm` 不能用
"两个名字的 `dev/ino` 相同"来断言，换成三个可观察等价物：两个名字同时存在、各自读出各自的内容、
目录里恰好两个名字。

登记为 `C160`。这一条的写法照 h1a 的规矩：**降级要写出来，不要静默**。

### 六、校验器的判据面：完整模式四关，前缀模式两关

`AssessVerificationAsync` 的两个模式**不能合并**：

- **前缀模式**承认"目标可能被追加过"，只核对前 N 字节与摘要（`Sha256Hex(bytes[..N])`）；
- **完整模式**要求整份自洽，四关全过：身份（`before`/`after` 相同）→ 结构 → 条数 → 内嵌流。

**完整模式先比 `before`/`after` 身份，再解码**。顺序反过来会在"读到一半被追加"时把一份
撕裂的字节当成损坏——而它其实只是被别人接着写了。

**`Session.FromRestore` 那一步不是为了拿会话对象**。它把"这串事件能不能重建成一个会话"
整条判据（连表的配对、表面节点的折叠、序号的连续性）跑一遍；返回值被丢弃是刻意的，
**重建失败本身才是要报的错**。

**`AssertCurrentAssistantStreams` 只在隔离校验里跑**，这是它全部的前提：它要对每条 assistant
事件重放一次流，开销与"整份历史重新调一次模型"同阶。放在读路径上会让每次打开会话都变慢，
放在这里则是"发布前把这份世代拆开看一遍"，只发生一次。

三处一致性各自防一种写坏：`content` 不符 → 消息与流说的不是一回事；`usage` 不符 → 记账被改过
或漏写；`replayState` 不符 → 重放元数据与块结构脱钩。**只有前两处一致仍然不安全**：
重放状态决定下一次调用的保真度，错了不会当场报错，而是让会话在很久以后开始给出奇怪的答案。

一处刻意的边界：**展开失败与装配失败归属不同**。`AssistantStreams.Expand` 的失败被包成
"内嵌流非法"（`seed … has an invalid embedded stream`）；`BlockAssembler.Blocks()` 在 `try`
**之外**，所以它的失败原样透出。上游同样是这个边界。

### 七、三条小口径：`C162` / `C163` / `C164`

**`C162` —— `CancellationToken` 带不了"取消原因对象"。** 上游 `controller.abort(reason)` +
`rejects.toBe(reason)` 断言的是**同一个对象实例**。.NET 的 `CancellationTokenSource.Cancel()`
没有原因通道（`Cancel(object)` 在 .NET 8 就删了），所以本仓只能表达成"令牌已取消 + 子解码器
抛自己的异常，该实例原样透出"。判据从"是那个 reason"降级成"是那个实例"。

**`C163` —— 读一侧的拒绝比上游早一步。** 上游有一条装配用例，喂进去的内嵌流记录带未知类型，
它期望的是"展开时才失败"。本仓的 JSON 读取器在解析那一层就拒（`C157` 十一类里的
"未知块/来源/记录/chunk 类型"），到不了展开那一步。做法是换输入：用"两个成员却零间隔"的
`text-chunks`——它通过了读取器，在展开期才失败。

**`C164` —— 聚合失败用 `AggregateException`，与 `C151` 分工。** 直接
`throw new AggregateException(list, message)` 时 `Task.Exception.InnerExceptions` 只有一个元素，
`await` **不会**拆包，调用方看到的就是一个 `AggregateException`，`InnerExceptions` 里两个都在。
只有"需要携带结构化字段"的场景（服务级 flush 的命名契约，也就是 `C151`）才必须自定义类型。
这条分工写进 `C164` 的 decision，免得将来有人把两处统一成一种写法。

顺带一条实现细节：`AggregateException` 的集合表达式 `[a, b]` 推不出
`IEnumerable<Exception>`，得写 `new List<Exception> { a, b }`；而且构造函数是
**先 message 后 inner**。

### 八、测试与账

`Dsh.Session.Persistence.Jsonl.Tests` **141 → 217**（+76 条执行用例，展开自 62 个
`[Fact]`/`[Theory]` 方法）；全仓 **2,899 → 2,975**（22 个工程，**0 红 0 跳过**）；
`dotnet build Dsh.slnx` 0 警告 0 错误（含 `IsAotCompatible` + trim/AOT 分析器对 `ZstdSharp` 无意见）。

账本 **192 → 197**：新增 `C160`（三件物理能力降级）、`C161`（流式 vs 一次性帧头）、
`C162`（取消无原因通道）、`C163`（读取器早一步拒绝）、`C164`（聚合异常分工），全部 `accepted`。
`diff_register.py check` 报 **197 条、硬错误 0**，状态分布 **175 accepted / 22 gap**。

**三次变异验证**（确认用例有牙齿）：

| 改坏什么 | 预期 | 实际 |
|---|---|---|
| 删掉 `AssertCurrentAssistantStreams` 的调用 | 内嵌流那 4 条红 | 1 条红（四条合并成一条 Theory 行） |
| 去掉校验期的 `Identity(before) != Identity(after)` | 撕裂检测红 | 1 条红 |
| 去掉发布前"重读源身份" | 源被改的三条红 | **3 条红** |

三处都已恢复（`grep -c "MUTATION"` 为 0）。

**顺手修掉一处编译期陷阱**：`StartMigrationStreamAsync` 的头记录参数从 `ReadOnlySpan<byte>`
改成 `ReadOnlyMemory<byte>`。异步方法不能声明 span 参数（`CS4012`），而这条路径**必须**
保持异步——头校验（`options.ValidateHistoricalHeader`）是注入点，同步化会让测试缝消失。
这个理由写进了 XML 文档，否则将来会有人"顺手"把它改成同步的。

**记一次执行失误**：登记 `C162` 时那条 `python -c` 的 decision 文本里含反引号，
被 Bash 当成了命令替换（`command substitution: syntax error near unexpected token`），
字段静默变成空串。改用 Python 读改写 `differences.jsonl` 补回再 `render`。
教训同 `h2d`：**给 shell 传含反引号/`$` 的文本，走文件，不走命令行**。

### 九、下一批

**`B3.1h2` 第六刀：`lease.ts`（135 行）＋ `win32.ts` 的锁与目录半边。** 顺序是**依赖排出来的，
不是"下一步该轮到谁"**：`storage.ts` 的写句柄要持有 `SessionWriteLease` 并在 `close` 时释放它，
所以锁必须先立起来。这一批要量三件事：

- **POSIX 的 `flock(2)` 在 .NET 里对应什么。** 上游走原生 addon；本仓要用 `FileStream` +
  `FileShare`，得先确认它在 Unix 上是不是真的 `flock(LOCK_EX|LOCK_NB)`，还是只做了进程内的簿记；
- **`C160` 的连带后果**：inode 复核（"锁住的 inode 还是路径上那个文件吗"）需要 `dev`/`ino`，
  而本仓的 `StatAsync` 恒填 0 —— 这一条在 POSIX 上是**判据消失**而不是判定变弱；
- **Windows 那个命名信号量**要不要照上游做（`CreateSemaphoreW` + 零超时 `WaitForSingleObject`），
  还是用 `FileStream(FileShare.None)` 就够。两条的差别在"锁是否碰文件系统"。

之后 **第七刀 `storage.ts`（571）** —— 后端自己的读取路径，把扫描器 / 帧层 / 世代校验接成
"打开会话"一条路，`C150` 的另一半在那里收口。再之后 `index.ts`（1837）/ `win32.ts` 余下。

**⚠️ 余量表要改：上一批漏算了三个上游文件。** 本批复核 `src/` 才发现，除了已知的
`storage.ts` / `index.ts` / `lease.ts` / `win32.ts`，这个包还有：

| 文件 | 行 | 是什么 | 状态 |
|---|---|---|---|
| `migration-verifier.ts` | 198 | 把整代校验丢进 `worker_threads`（并发上限 2），避免阻塞事件循环 | 未移植（`tests/migration-verifier.spec.ts` 273 行 + `migration-verifier-real.spec.ts` 37） |
| `worker.ts` | 56 | 上面那个 Worker 的入口 | 未移植 |
| `catalog-migration.ts` | 92 | 从子会话收集目录事实（v3→v4 的 `subagent/catalog` 要用） | 未移植（`tests/catalog-migration.spec.ts` 447 行） |

`migration-verifier` 这一条尤其不能省：它是"校验一份整代日志"这条重活**为什么可以同步做**的
原因。本仓把 `AssessVerificationAsync` 放在调用方线程上跑，一份大日志会把宿主卡住——
这是 `C160` 之外的又一处**判据没变、代价变了**的降级，要单独立一条差异。

`C112`/`C138`/`C143` 那组"同一件事的三个面"仍要等 `index.ts`——`generation.ts` 只到了
"迁移产物能落位"，还没到"会话能被打开"。

**判据进度（本批之后）：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 197 条硬错误 0（175 accepted / 22 gap） |
| ② 上游 spec 逐条对照 | 🟨 `format.ts` 538 + `zstd.ts` 156 + 两个解码器 218 + `generation.ts` 1059 + `generation.spec.ts` 74 条全对完；`win32.ts` 命名半边已对；`storage.ts`/`index.ts`/`lease.ts`/`migration-verifier.ts`/`worker.ts`/`catalog-migration.ts` 待做 |
| ③ 分层不变量 | ✅ 全绿（发布链在后端工程，格式层零字节涉及磁盘） |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 单向：写出去的字节（行 / 头 / 帧 / 暂存文件摘要）全部钉死；**读回来**的帧层与世代校验已就位，后端读路径未接 |

---

### 十、收批后复核：一句"没有 spec"是错的，而它藏着三条真缺口

**上一批的收批记录、§41 的开头、以及验收表里都写着"`generation.ts` 没有任何 `.spec.ts`
覆盖"。这句话是错的。** 上游的测试目录叫 `tests/`；我当时看的是 `test/`，`ls test/` 报
`No such file or directory`，于是把"这个目录不存在"读成了"这个包没有测试"。实际有
**1652 行的 `tests/generation.spec.ts`**，60 个 `it` 块。

先把话说清楚：**用例本身没写错。** 最初那 72 条执行用例的标题与上游 `it` 的措辞一一对应
（`refuses V2 messages without surface markers` → `RefusesV2MessagesWithoutSurfaceMarkers…`），
说明当时是照着 spec 写的。错的只是"没有 spec"这个判断，以及由它推出的"判据只能逐字读源码"。

**但这个误判不是白犯的。** 拿 spec 逐条对回来，补出三条真缺口：

| 上游用例 | 缺口 |
|---|---|
| `refuses contradictory V2 tool error metadata`（321 行） | 整条缺失。真实 v2 日志里"`isError: false` 的 tool-result 却带 `error`"这条判据从没被执行过 |
| `publishes canonical replacements and current headers`（351 行） | 只测过"能发布"，没测**产物**是不是上游那个规范形（插入空 `system/message`、`replace` 坐标从 `start/end` 重写成 `startSeq/endSeq`、`source.kind` 的 `plugin` → `plugin:<name>` 折叠、`request/header` 去掉 `system`/`tools`/`adapterDefaults` 三个空键） |
| `accepts an identical publication winner and rejects different bytes`（581 行）的第三个分支 | 前两个分支有；"字节不同而校验器只算字节 → `target bytes differ`"那个分支没到过 |

四条**不移植**（各有理由，已写进对应差异的 decision）：

| 上游用例 | 为什么不移植 |
|---|---|
| `accepts an identical regular hardlink target`（1231） | .NET 没有建硬链接的公开 API。"identical 的普通文件"那一半已由 `AcceptsAnIdenticalRegularTargetCreatedByAnotherMigration` 覆盖，硬链接只多一个 inode 判据（`C160`） |
| `retains a POSIX publication after the directory sync fails`（1287） | 本仓的目录 `fsync` 是空实现（`C160`），失败注入点根本不存在 |
| `normalizes a non-Error rejection while reopening an existing target`（1264） | C# 里 `throw` 的必须是 `Exception`，"非 Error 的拒绝"这个形态造不出来 |
| `normalizes a non-Error stage failure` ×2（1459） | 同上 |

**补测顺手撞出一处真后果（不是 bug，是 `C153` 的必然结果，但之前没人见过它长什么样）。**
按上游那条 351 的输入（`source: {kind: 'plugin', plugin: 'summary-fixture'}`），迁移产物**完全
正确**——七条规范断言逐条通过——但**发布不出去**：发布前的读回校验要
`SessionEventReader.Decode` 那条 `user/message`，而 `plugin:summary-fixture` 在
`MessageSource` 里没有子类（`C153` 的 fail-closed 决定），于是抛 `NotSupportedException`。

方向是对的：那份文件写出去也读不回来，所以不该写出去。但**后果比 `C153` 当初写的严重**：
它只说"读进来再原样写出去会失败"，实际是"**含扩展 source 的 v2/v3 日志再也无法迁移到当前
版本**"——迁移的最后一步就是读回。用户侧症状是"升级 harness 之后这个会话打不开"。
已补进 `C153` 的 decision，并在用例里显式钉住这次拒收（`Assert.Contains("C153", …)`）。

**计数口径也改了。** 这一轮全仓并行跑出现过两种异常：一次 `Dsh.Llm.Tests` 的 testhost
**挂住不动**（内存 12 分钟不增长），被 `timeout` 杀掉后那一次报出的 93 / 65（应为 96 / 72）
是**残缺汇总**，加起来少了 10 条；另一次干脆只有 21 个 dll 报数。所以并行跑的总数在
超时/挂住时**不可信**。改成**逐工程串行跑**（22 个工程，约 3.5 分钟），每个工程的
`已通过!` 行单独可信，再求和：**2,975 / 2,975 / 0 / 0**。
挂住那一条属于 `C145` 那一族（`Fiber.UpdateState` 的服务表遍历），已在该条 noting 里补一句
"偶发形态不止报错，还有挂住"。

**三次变异验证**（本批前半）：删流重放 → 1 红；删校验期 `before`/`after` 身份比对 → 1 红；
删发布前重读源身份 → 3 红。均已恢复。

---

## 42. B3.1h2（第六刀）：跨进程写锁（`lease.ts`）

上游 `lease.ts` 135 行，`win32.ts` 里跟锁有关的那半边（`acquireLockHandleWin32` /
`releaseLockHandleWin32`）。这一刀先于 `storage.ts` 是**依赖顺序**：`storage.ts` 的写句柄要
持有 `SessionWriteLease` 并在 `close` 时释放它，锁不立起来，那条路只能靠桩。

关于文档背景最重要的一句：**它自己就是契约**——`lease.ts` 顶上的注释写了七件事（内核是仲裁者、
争用映射为 `SessionAlreadyOwnedError`、进程死掉锁自动释放、没有过期机制、POSIX 锁的是 inode 不是
路径所以要复核、读从不碰锁、释放从不删文件），本仓的 XML 文档是逐条对着它写的。

### 一、`flock(2)` 在 .NET 里不需要 P/Invoke：`FileShare.None` 就是它

上游走原生 addon（`@deepseek-ai/node-addon-system/flock` 的 `tryLockExclusive(fd)`）。上一批留的
待量问题是"它对应 `FileShare` 还是只剩进程内簿记"。答案是前者，而且是**实现层面**的对应：

- .NET 在 Unix 上用 `flock` 实现 `FileShare`：`FileShare.None` → `LOCK_EX | LOCK_NB`；
- Windows 上没有 `flock`，退化成**强制共享模式**（第二个打开者被拒绝）。

于是同一段 `new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None)` 在两个平台上
都真的排他，差别只在**失败时的错误码**：Windows 是 `ERROR_SHARING_VIOLATION = 32`（实测
`IOException.HResult = 0x80070020`，低 16 位正是 32），POSIX 是 `EAGAIN = 11`（部分 libc 拼成
`EWOULDBLOCK`，macOS 是 35）。这条差别被收在 `JsonlLeaseFileSystem.TranslateOpen` 里，翻译成
上游那两个码（`EAGAIN` 表示争用、`EACCES`/`EIO` 表示真失败），上层不需要知道自己在哪个平台。

**这条本机实测的三个数（都是 Windows）：**

| 动作 | 结果 |
|---|---|
| 持锁期间再开同一路径 | `IOException`，`HResult=0x80070020`（低 16 位 32） |
| 持锁期间 `File.Delete` | 同上，`0x80070020` |
| 释放之后再开/再删 | 正常；文件仍在 |

**顺手对齐的一处细节**：上游是 `open(path, 'w')`，即**截断**打开。本仓一开始写的是
`FileMode.OpenOrCreate`。锁文件永远没有内容（没有任何代码往里写字节），所以稳态下不可观察；
但对齐的理由不是"怕将来有人写"，而是**锁文件的空是后来者复核时依赖的那个稳定形状**。已改成
`FileMode.Create`。

### 二、Windows 那条路不是文件锁：命名信号量，而且上游自己也没测过它

上游在 Windows 上**不碰文件系统**：`CreateSemaphoreW` 拿一把按锁路径命名的内核信号量，零超时
`WaitForSingleObject`，`WAIT_TIMEOUT` 就是"别人占着"。理由是注释里写的：这样读、搜索、删目录
都能自由进行，锁不存在于文件系统上。本仓照做（`JsonlLeaseRuntimeDefaults.AcquireSemaphoreAsync`，
`kernel32.dll` 的四个入口），名字是
`Local\dsh-session-lock-` + `sha256(ToLowerInvariant(GetFullPath(path)))` 的小写十六进制。

**实测（本机）：**

| 观察 | 值 |
|---|---|
| 第一次 `WaitForSingleObject(h, 0)` | `0`（`WAIT_OBJECT_0`） |
| 第二次（同一名字、未释放） | `258`（`WAIT_TIMEOUT`） |
| `ReleaseSemaphore` + `CloseHandle` 之后再等 | 又回到 `0` |
| 生成的名字长度 | 87 字符（远低于 `MAX_PATH` 的 260 限制） |
| `C:\Sessions\A` 与 `c:\sessions\a` | 同一个名字（大小写折叠后同路径 → 同锁） |

最后那条不是小事：Windows 路径不区分大小写，同一个目录用两种拼法打开必须落到**同一把锁**上，
否则两个写者各拿一把锁、各自以为自己是唯一写者。

**这一条在上游是零覆盖的。** `lease.ts` 的 Windows 分支被 `/* v8 ignore start */` 包着，理由是
"native Windows coverage exercises this platform branch"——但 `tests/` 里那 9 条相关用例全是
`it.skipIf(process.platform === 'win32')`。也就是说上游的 Windows 锁路径**没有任何自动化判据**。
本仓反而能测：5 条用例直接覆盖它（排他 + 释放后准入、名字折叠、`EBUSY` → 已占用、
非争用失败透出、释放失败）。这是"参考实现不覆盖的地方"少数几处本仓更强的点，值得记下来。

### 三、`C165`：inode 复核退化成 mtime，而且退化的方式比记的更隐蔽

上游锁完之后要复核"锁住的那个 inode 还是路径上那个文件吗"（`handle.stat()` 的 `{dev, ino}`
对 `stat(path)` 的），不同就关掉重来，3 次之后放弃。.NET 没有公开的 inode API（同仓的
`JsonlPhysicalFileSystem.StatAsync` 早把 `dev`/`ino` 恒填 0，见 `C160`），所以
`JsonlLockIdentity` 只剩 `{Exists, Length, MtimeNs}`。

**收批复核时发现这处变弱有两个面，而我一开始只记了一个：**

1. 字段换了：`{dev, ino}` → `{长度, mtime}`（原本就记着）；
2. **来源也换了**：上游比的是**两个来源**（描述符 `fstat` 对路径 `stat`），我最初两个身份都从
   路径读——那就成了路径跟自己比，"复核"退化成空操作。已改成长度取描述符侧
   （`stream.Length`，仍是 `fstat`），mtime 留在路径侧（.NET 没有描述符侧的 mtime）。

还有第三件、也是最需要说清的一件事：**长度这条通道实际不参与判别**。锁是截断打开的，而没有任何
代码往锁文件写字节，所以长度恒为 0；能区分"被换掉了"的只有 mtime。于是"长度 + 修改时间"这个
描述其实过于乐观，**真实判据是修改时间一个信号**。

这条认识的直接后果落到夹具上：原来那条"被换掉"的用例让长度从 0 变成 7、mtime 从 100 变成 200，
两个通道同时变——**但那在真磁盘上不可能发生**（长度不可能是 7）。这是"夹具的哑参数"那个老毛病：
用例看着更严，实际钉的是一条不会触发的通道。已改成只差 mtime，即真实可发生的形态。

### 四、上游那 19 条与这一批 15 条的对应关系

`tests/lease.spec.ts` 434 行，**19 个 `it`**（10 条直跑 + 9 条 `it.skipIf(win32)`）。其中
**18 条经 `backend.create()` / `backend.open()`** 走，只有 1 条直接碰 `SessionWriteLease.acquire`。
所以这一批不是"19 条的翻译"，而是**把属于这一层的可观察部分分离出来**：

| 上游用例 | 本仓落点 |
|---|---|
| `excludes a second instance while the holder is live…`（158） | `ExcludesASecondFileLockAndAdmitsItAfterRelease`（POSIX 半边）+ `ExcludesASecondAcquireWhileTheSemaphoreIsHeldAndAdmitsItAfterRelease`（Win32 半边）；后半"释放后再开"也在里面 |
| `surfaces a filesystem refusal opening the lock file`（265）+ `surfaces a non-contention flock failure`（276） | 合成 `SurfacesANonContentionFileFailure` —— 上游是两个 syscall 两个失败点，本仓取锁是**一次** `OpenAsync`（`FileShare.None` 的排他就是那把锁） |
| `maps the EWOULDBLOCK contention spelling…`（287） | `MapsFileContentionSpellingToAlreadyOwned`（两种拼法都跑） |
| `surfaces a lock-path stat refusal from the inode verification`（299） | `ClosesTheHeldDescriptorWhenTheVerificationItselfFails` |
| `retries when the locked inode is no longer the lock path…`（310） | `RetriesWhenTheLockPathIsReplacedUnderTheVerification` |
| `retries when the lock path vanishes under the verify read`（325） | `RetriesWhenTheLockPathVanishesUnderTheVerification` |
| `gives up as already-owned when the lock path never stabilizes`（337） | `GivesUpAsAlreadyOwnedWhenTheLockPathNeverStabilizes`（额外钉住"每次失败都关句柄"，否则重试自己在跟自己抢锁） |
| `release is idempotent and never removes the lock file`（406） | `ReleaseIsIdempotent` + `ExcludesASecondFileLockAndAdmitsItAfterRelease` 的文件留存断言 |
| `keeps distinct sessions independently lockable`（421） | `KeepsDistinctSessionsIndependentlyLockable` |
| `a failing lock release still frees the in-process claim on close`（349） | 前半（释放失败要透出）→ `SurfacesASemaphoreReleaseFailure`；后半（进程内 claim 仍被释放）属 `index.ts` |

十一项对上，八项**留给 `index.ts`**：`removing the lock file forfeits a wedged holder`（193）、
`write-opening an absent session leaves no lock residue`（209）、`…absent id under an existing
project directory`（216）、`a never-materialized create leaves no filesystem footprint`（227）、
`materialization publishes the lock before the first log bytes`（239）、
`an explicitly flushed empty session takes the lock with its header`（255）、
`a write-open failure with a failing release aggregates both`（363）、
`a drain failure and a release failure reject close as one AggregateError`（388）。
这八条的判据面全是"**取锁时机**"和"**close 的聚合顺序**"——即 `storage.ts` 与 `index.ts` 的活儿。

193 那条要点名：它是"删掉锁文件就把卡死的持有者作废"这个逃生口的判据。本仓的机制一样
（身份不符 → 关掉重来 → 新文件锁成功），`RetriesWhenTheLockPathIsReplacedUnderTheVerification`
钉的是同一个机制；但**本机造不出上游那个动作**——Windows 上持锁期间删不掉文件
（实测 `0x80070020`），所以真正的 e2e 只能留给 `lease.two-process.e2e.ts`（69 行，未移植）。

### 五、变异验证

| 改坏什么 | 预期 | 实际 |
|---|---|---|
| 去掉 `current == lockHandle.Held` 这条身份比较 | 重试三条红 | 2 条红（"永不稳定"与"被换掉"） |
| 失败路径不关句柄（`catch { throw; }`） | 三条红 | 3 条红（重试两条 + 关句柄那条） |
| `EBUSY` 不翻译成已占用 | 1 条红 | 2 条红（含真信号量那条） |
| 收批后补：删掉 `catch` 里的 `lockHandle.CloseAsync()` | 关句柄那条红 | 1 条红 —— **补之前它不会红**（见下） |

第四条是收批复核的收获：`ClosesTheHeldDescriptorWhenTheVerificationItselfFails` 原先只断言
异常码，句柄是由**真实文件系统**造的，没有"关没关"的观测量。改名之前的实现里那句
`CloseAsync` 删掉它照样绿。已改成用假句柄 + 断言 `Closes == 1`，再跑一次变异确认它会红。

### 六、测试与账

`Dsh.Session.Persistence.Jsonl.Tests` **217 → 232**（+15 条）；全仓 **2,975 → 2,990**
（22 个工程，**0 红 0 跳过**）；`dotnet build Dsh.slnx` 0 警告 0 错误。

账本 **197 → 198**：新增 `C165`（inode 复核退化），`accepted`；
`diff_register.py check` 报 **198 条、硬错误 0**，状态分布 **176 accepted / 22 gap**。

**取基线时又撞到一次 `C145` 的挂起，这次留下了可复现的指纹。** 逐工程串行跑在
`Dsh.Llm.Tests` 上挂住 12 分钟（进程是 `Dsh.Llm.Tests.exe` 直跑，**不是** `testhost.exe`——
杀错了对象，白等一轮）。被杀时那一次报 **80**，而真实条数是 **96**。差 16 的来源查清了：
`CallConfigResolutionTests` 有 17 条，`96 − 17 + 1 = 80`——它正卡在进入那个类的第一条用例上。
四条旁证：

- 按类过滤单独跑（17 条）连续三次全绿，每次 ~220ms；
- 把类拆成四组（7/6/3/1）分别跑，全绿；
- 换成 `--logger "console;verbosity=detailed"` 重定向到文件，96/96 全绿、3.8 秒；
- 之后再原样跑两次，又都挂。

结论：不是回归，是**首次进入某个测试类时的初始化竞态**，与 `C145`（`Fiber.UpdateState` 的服务表
遍历）同一族。两个形态要一起记：**（a）整个宿主挂住不动；（b）挂住被杀后报出残缺总数**——而
（b）才是真正危险的那个，因为残缺总数看起来是"绿灯"。这也再次说明"逐工程串行跑"只是把残缺
限制在一个工程内，**不能免疫**；判据要加一条：某个工程的条数与历史基线不符时，单独重跑该工程，
**不要**直接引用串行汇总。

顺便确认条数的算法（这次是数准的）：该工程 92 个 `[Fact]`/`[Theory]`，其中 3 个是 `[Theory]`
带 7 条 `InlineData`，于是 `92 − 3 + 7 = 96`。

### 七、下一批

**`B3.1h2` 第七刀：`win32.ts` 余下的目录那一半 + `storage.ts`（571 行）。**
`win32.ts` 现在只剩 `ensureDurableDirectoryWin32`（暂存兄弟目录 → `MOVEFILE_WRITE_THROUGH`
改名）没做，它和 `storage.ts` 的落盘路径咬在一起，一起做比分开做省一次返工。`storage.ts` 要收口
`C150` 的另一半，也是 `C112`/`C138`/`C143` 那组"同一件事的三个面"绕不开的地方。

之后 `index.ts`（1837）——那八条留给它的 `lease.spec.ts` 用例在那里落地；再之后
`migration-verifier.ts`（198）+ `worker.ts`（56）、`catalog-migration.ts`（92）。

**判据进度（本批之后）：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 198 条硬错误 0（176 accepted / 22 gap） |
| ② 上游 spec 逐条对照 | 🟨 `format.ts` / `zstd.ts` / 两个解码器 / `generation.ts` / `lease.ts` 已对完；`storage.ts`/`index.ts`/`win32.ts` 目录半边/`migration-verifier.ts`/`worker.ts`/`catalog-migration.ts` 待做 |
| ③ 分层不变量 | ✅ 全绿 |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 单向：写出去的字节全部钉死；读回来的帧层与世代校验已就位，后端读路径未接 |

---


## 43. B3.1h2（第七刀）：写句柄、进程内记账与耐久目录（`storage.ts` + `win32.ts` 余下）

上游 `storage.ts` 571 行 ＋ `win32.ts` 剩下的目录半边（`assertDirectory` /
`createLeafDirectoryWin32` / `ensureDurableDirectoryWin32`）。产物：`JsonlSessionHandle.cs`
（写句柄）、`JsonlBackendTracker.cs`（进程内记账）、`JsonlDurableNamespace.cs`（耐久目录）。
合计新增 42 条用例。

### 一、为什么这两半必须一批做

`storage.ts` 的写句柄在第一次物化之前会去要锁（`acquireWriteLease`），而"在哪个目录里要锁"
是 `index.ts` 从布局层算出来的；同时 `win32.ts` 的 `ensureDurableDirectoryWin32` 是**建那个目录**
的唯一耐久做法。两者咬在同一处：**建目录 → 取锁 → 写第一批字节**。分开做的话，前一半只能
拿桩顶着"目录已经在了"，那等于把这一批最想验证的顺序假设掉了。

### 二、571 行拆成两件：句柄是契约，记账是所有权

上游把这个类当"服务的一部分"写（它同时实现 `SessionPersistence` 与这七个存储原语）。本仓拆开：

| 上游 | 本仓 | 判据面 |
|---|---|---|
| `JsonlSessionHandle` | `JsonlSessionHandle` + `IJsonlHandleStorage` 接缝 | 串行链、读单调、攒批、close 聚合 |
| `JsonlBackendTracker` | `JsonlBackendTracker` | 单写者所有权、待物化表、两条扫描 |
| `install(ctx)`（35 行 cordis 接线） | **留给 `index.ts`** | 监听器顺序（先摘监听、再关句柄） |

**接缝只有一个理由：句柄的判据与压缩、世代、租约、原子发布全无关系。** 拆开之后，
42 条用例一条都不碰磁盘；不拆的话，每一条都得先搭一个真后端。

**`install(ctx)` 刻意不做。** 它的内容全是 `ctx.effect` / `ctx.on` / `ctx.logger.warn`，
可观察判据只有"顺序"（`session/disposed` 先摘、句柄后关）。把"扫一遍并关掉"（`CloseAllAsync`）
留在这里、把接线留给 `index.ts`，是因为只有后者才有真实的 `Context`。这一步要在 `index.ts`
那一批补，不能忘。

### 三、C# 需要一把门闩，而 JS 不需要

上游那三个字段（`buffered` / `batchTimer` / `draining`）在 JS 里根本没有并发问题：单线程事件循环
保证"读-改-写"是原子的。本仓不一样——`drainLive()` 会被**定时器线程**、`close()`、以及
服务级 flush 同时调用。所以这三样东西的读写都压在 `_gate`（`System.Threading.Lock`）上。

**语义不变，变的是"靠什么保证"。** 有一条语义尤其要保住：并发调用者**加入同一次排空**
（`_draining` 单飞）。不保住的话，两次排空都去 `splice` 缓冲，第二次会把第一次已经取走的批次
当成"新到的"再写一遍——症状是**日志里出现重复事件**，而两边的代码看起来都"没问题"。

另一个 C# 特有的坑写进了实现注释：`_draining ??= DrainBufferedAsync()` 这种写法在本仓**会留下
一个永不清除的占位**。JS 里 `promise.finally(...)` 清理一定晚于赋值（微任务），C# 里异步方法
可能**同步跑完**，于是 `finally` 里的 `_draining = null` 发生在赋值之前，字段最终停在一个
已完成的 Task 上，后续排空全部变成空转。所以先用 `IsCompleted` 判一次。

### 四、抓到一个真 bug：`Directory.CreateDirectory` 是递归的

写"暂存兄弟目录"时照直觉写了 `Directory.CreateDirectory(staging)`。它**会**成功——
因为 .NET 的这个重载默认递归建祖先。于是父目录不在时，整条链被一次性建出来，
**每一次段发布都绕过了** `MOVEFILE_WRITE_THROUGH` 那套耐久语义。

上游不会这样：`mkdtemp(parent/.dsh-mkdir-)` 在父目录缺失时直接 `ENOENT`。

这个 bug 是被用例抓到的（`SurfacesAFailureOtherThanTheExistingTargetRace` 预期
`JsonlFileSystemException`，实际拿到的是……什么都没抛）。修法是：造暂存之前**先断言父目录真的在**，
不在就按 `ENOENT` 报，不是目录就按 `ENOTDIR` 报。这条差异值得单独记一句：**"建目录"这件事在
两个平台上都不是"建一个"，而是"建一层"**。

### 五、`C166`：入队时不深拷贝

上游 `enqueueLive` 第一件事是 `structuredClone(event)`，注释写明"retained as a persistence-owned
copy"。本仓直接把引用放进缓冲。C# 里没有等价的通用深拷贝（要按类型逐个 `with` 再拷七条载荷
通道），而且 `SessionEvent` 是密封 record，绝大多数情况下深拷贝是空操作。

**没有拿"不可变所以不用拷"糊过去**：写了一条用例钉住本仓的行为——入队之后改调用方那份载荷字典，
写出的是改后的值。这样将来没人会误以为这里做过深拷贝；真需要快照时，落点应该在 `Dsh.Session`
（让所有后端一起受益），而不是在这一层按类型硬拷。

### 六、一处刻意收窄：接缝返回 `IJsonlWriteLease`

上游的 `acquireWriteLease` 返回具体类型 `SessionWriteLease`。本仓的接缝返回 `IJsonlWriteLease`
（句柄只用得到 `ReleaseAsync`）。理由不是"接口更干净"，而是**"释放失败"这个分支否则无法注入**：
`JsonlWriteLease` 是密封类，假件造不出来，而 `close` 的聚合判据（排空失败 + 释放失败 →
一个 `AggregateException`）正需要它。收窄不减判据：上游对那个对象也只调 `release()`。

### 七、`AggregateException` 的参数顺序又踩了一次

`new AggregateException(failures, message)` 编译不过——参数顺序是**先 message 后集合**
（`C164` 里已经写过这一条，我又按"集合更像主体"的直觉写反了）。三处一次性改掉。
这类"记过还会再犯"的错，值得在记忆里从"知识"升级成"检查项"。

### 八、测试与账

`Dsh.Session.Persistence.Jsonl.Tests` **232 → 274**（+42 条）；全仓 **2,990 → 3,032**
（22 个工程，**0 红 0 跳过**）；`dotnet build Dsh.slnx` 0 警告 0 错误。
账本 **198 → 199**：新增 `C166`（入队不深拷贝，accepted），并把"目录发布没有 write-through、
错误码映射更窄"补进 `C160` 的 decision；`check` 报 **199 条、硬错误 0**（177 accepted / 22 gap）。

三组用例的来处：

| 上游 | 条数 | 本仓 |
|---|---|---|
| `session-persistence/tests/live-write-contract.ts` | 12 | 攒批窗口、失败保留与暂停、单飞排空、close 排空、close 聚合、重绑定路由等落成 10 条（另 2 条要 `ctx.logger.warn`，归 `index.ts`） |
| `tests/jsonl.spec.ts` 里撞到句柄/记账的 | 5 | 空追加不物化、服务级 flush 跳过构造中的占位、拆解聚合、读不倒退、预取消 |
| `tests/win32.spec.ts` 的目录半边 | 4 | 逐段建 + 幂等、竞态容忍、非目录拒绝、非竞态失败上抛（另加暂存不残留、255 字节末段两条） |

**三次变异验证**（本批）：

| 改坏什么 | 预期 | 实际 |
|---|---|---|
| 排空失败后不暂停自动路径 | 暂停那条红 | 1 红 |
| 去掉读单调守卫 | 读倒退那条红 | 1 红 |
| `close` 不释放租约 | 四条 close 相关红 | **4 红** |

三处均已恢复（`grep -c MUTATION` 为 0）。另外 `Directory.CreateDirectory` 那个 bug 是**用例先红**
才发现的，本身就是一次天然的变异证据。

**报数口径又添一条。** 这一轮 `Dsh.Llm.Tests` 反复挂住：**前台**跑（`timeout 120 dotnet test …`）
连续两次卡在 89/96，**后台**跑（`dotnet test … > log &`）两次都是 96/96、3.8 秒。同一份二进制、
同一个命令，差别只在"是否接在前台管道上"。所以除了原有那条（某工程条数与基线不符就单独重跑），
再加一条：**卡住先换一种调用形态再试一次，别直接改代码**。

### 九、下一批

`B3.1h2` 只剩最后一刀：**`index.ts`（1837 行）**。它是装配面——`create`/`open`/`stat`/`list`/
`flush` 的编排、世代解析与迁移缓存的接线、`install(ctx)` 的监听器、以及 `C112`/`C138`/`C143`
那组"同一件事的三个面"。`lease.spec.ts` 留给它的 8 条（取锁时机、close 聚合、未物化无足迹）
也在那里落地。

再之后是 `migration-verifier.ts`（198）+ `worker.ts`（56）与 `catalog-migration.ts`（92），
以及两条未移植的 e2e（`lease.two-process.e2e.ts` 69、`built-migration-worker.e2e.ts` 92）。

**判据进度（本批之后）：**

| 判据 | 状态 |
|---|---|
| ① 差异账无空口 accepted | ✅ 199 条硬错误 0（177 accepted / 22 gap） |
| ② 上游 spec 逐条对照 | 🟨 `format` / `zstd` / `generation` / `lease` / `storage` 对完；`index.ts` 与 `migration-verifier` / `worker` / `catalog-migration` 待做 |
| ③ 分层不变量 | ✅ 全绿（句柄与记账不碰磁盘，接缝是唯一出入口） |
| ④ DeepSeek wire 形状 | ✅ 沿用 B1.3 |
| ⑤ 跨 `IChatClient` 边界不丢 `Partial` 快照 | ✅ 沿用 |
| ⑥ 架构护栏计数 > 0 | ✅ |
| ⑦ 架构护栏 | ⬜ 等 `Dsh.Agent.Maf` |
| ⑧ 线路级回放 | 🟨 单向：写出去的字节全部钉死；读回来的后端路径仍缺 `index.ts` 那一接 |

---


## 44. B3.1h2（第八刀）：往已物化的日志追加（`index.ts` 的写侧第一片）

`index.ts` 1837 行里有 40 个方法，一刀切不动。这一刀切出**第一个自成一体的竖片**：
把一批已校验的事件耐久地写进一份**已物化**的日志（追加 / 回滚 / 撕裂修复 / 两种编码）。
新增 `JsonlAppendPath.cs`（约 250 行）＋ 9 条用例；同时给文件句柄接缝补了 `SizeAsync` /
`TruncateAsync`，给文件系统接缝补了 `"a"` 与 `"r+"` 两个模式。

### 一、为什么先切这一片

`index.ts` 的读侧和写侧在 `readStoredLog` / `persistBatch` 上对穿：没有写就没有东西可读，
没有读就没法验证写对了。所以真正的切法不是"读一半写一半"，而是**按依赖竖着切**：

| 竖片 | 内容 | 状态 |
|---|---|---|
| ① 追加路径 | `appendLines` / `rollbackAppend` / `repair` / `encodeMaterialization` / `encodeEventBatch` | ✅ 本批 |
| ② 物化与发布 | `materialize` / `materializePosix` / `materializeWin32` / `rejectExistingLog` / `writeSyncedTempFile` / `rejectOppositeArtifact` | ⬜ 需要目录发现 |
| ③ 读侧 | `readStoredLog` / `decodeStoredLog` / `readZstdPrefix` / `findLog` / `listArtifacts` / `resolveCurrentLog` | ⬜ |
| ④ 服务面 | `create` / `open` / `stat` / `list` / `flush` ＋ `install(ctx)` / `apply` | ⬜ |

①之所以能独立：它只依赖"路径已经存在且已物化"这一个前提，而那个前提可以用一坨字节直接摆出来。
②③④都依赖目录发现（"这个 id 在磁盘上落在哪一代"），而目录发现本身是第③片的一半。

### 二、回滚是这一片真正的判据

上游的 `appendLines` 里有一段容易被读过去的东西：

```ts
const { size: before } = await handle.stat()
try { await handle.writeFile(content); await handle.sync() }
catch (error) {
  try { await closeAppendHandle(); await this.rollbackAppend(path, before) }
  catch (rollbackError) { throw new AggregateError([error, rollbackError], …) }
  throw error
}
```

**为什么必须截回去。** 句柄的光标只在批次落定之后才前进。写了一半 + 光标没动 = 下一次重试
从同一个序号再写一遍，而磁盘上已经躺着半个批次——症状是**日志里出现重复序号**，
而那正是读侧 `assertContiguous` 会拒绝的东西，于是"一次磁盘抖动"变成"这个会话再也打不开"。

**为什么回滚失败要一起报。** 只报追加失败，用户会以为重试就行；而真正危险的是
"日志现在半新半旧"，下一次读会报一个和原故障毫无关系的错。两个一起报，至少查得下去。

本仓的两条用例就是照这两句写的：一条让句柄**先真写一半字节再抛**（于是"半批字节在文件里"
是真的，不是嘴上说的），断言文件长度回到追加前；另一条再把回滚的截断也弄失败，
断言拿到的是一个带两个 inner 的 `AggregateException`。

### 三、头与正文必须是两帧，而且这件事只能靠字节验

压缩模式下 `encodeMaterialization` 要压**两次**：头一帧、正文一帧。理由在 `h2d` 就记过：
读路径靠"第一帧恰好是一条头行"把头和正文分开解码（`AssertIndependentHeaderFrame` 的判据是
"非空且唯一的换行在最后"）。把两者压进一帧，本仓的读侧会直接判"corrupt Zstandard session log"。

这条判据没有别的观测面——只能把产物解出来看帧边界。用例就是这么做的：扫帧、断言两帧、
把第一帧解出来断言它恰好一行。

### 四、一处反直觉的事实：继承切点**不写进头行**

写这一片的测试时顺手想验"seeded 会话的头里带着继承切点"，结果两条头行（切点 7 与 0）
**逐字节相同**。查上游 `session-format-v1-to-v2` 的 `encodeHeader`，它一样：

```ts
const cut = sessionFormatCount(inheritedEventCount, …)
if (!header.isSeeded && cut !== 0) throw …
return { type:'session', version:2, id, createdAt, …, isSeeded, delegationDepth, … }  // 没有 cut
```

切点只被**校验**、从不写入。真源是正文最后那条带标记的 `session/end-seed`
（`h2b` 已经记过"`fromHeaderLine` 算出的切点被扔掉"）。想从头行里找切点的人会找错方向，
所以这条用例最后钉的是"两行完全相同"这个观测面——反直觉的事实要用一个会变红的断言钉住，
否则下一个人会把"加一个字段"当成修复。

### 五、`--no-build` 会用旧二进制，而且不吭声

做第三次变异时把 `AggregateException` 换成 `throw;`，编译报了 4 个错（`rollbackFailure`
声明未使用，在"警告即错误"下变成硬错）。`--no-build` 于是拿**上一次**（变异 2）的 dll 跑，
报出来的两条红是变异 2 的残留——差一点就把它记成"变异 3 也红了"。

规矩：**变异之后先确认编译真的过了（`error` 计数为 0），再跑测试**。变异本身也可能编译不过，
而"没编译"和"没红"在 `--no-build` 下长得一样。

### 六、测试与账

`Dsh.Session.Persistence.Jsonl.Tests` **274 → 283**（+9 条）；全仓 **3,032 → 3,041**；
`dotnet build Dsh.slnx` 0 警告 0 错误。账本不变（**199 条 / 177 accepted / 22 gap**）：
这一片没有引入新差异——接缝上的 `SizeAsync` / `TruncateAsync` / `"a"` / `"r+"` 是**本仓自己的**
缝的扩展（上游直接调 Node 的 `fs/promises`），不是行为差异。

用法与上游 `jsonl.spec.ts` 的 durability 组对得上，那三条在那里走的是装配好的后端；
本批把它们下沉到追加路径本身（句柄的光标不参与）：`a failed appendLines truncates partial
bytes so a retry has no seq gap` / `reports both the append failure and a failed rollback` /
`a torn crash tail is served as the committed prefix and repaired only by the write path`。

**三次变异验证：**

| 改坏什么 | 预期 | 实际 |
|---|---|---|
| 失败后不回滚 | 回滚两条红 | 2 红 |
| 头与正文压进同一帧 | 帧边界两条红 | 2 红 |
| 把回滚失败吞掉（只 `throw appendFailure`） | 聚合那条红 | 1 红（第一次改法编译不过，见第五节） |

均已恢复（`grep -c MUTATION` 为 0）。

### 七、下一批

`index.ts` 还剩三片，按依赖顺序：**② 物化与发布**（含 `rejectExistingLog` /
`rejectOppositeArtifact`，要先把"这个 id 在磁盘上落在哪一代"的最小发现做出来）→
**③ 读侧**（`readStoredLog` 那条线，含冷读 memo 与迁移准备的单飞）→ **④ 服务面**
（`create`/`open`/`stat`/`list`/`flush` ＋ `install(ctx)`/`apply`）。

---


## 45. B3.1h2（第九刀）：目录发现（"这个 id 在磁盘上落在哪一代"）

`index.ts` 第二/三片共同的前置：`resolveGenerationInDirectory` / `findLog` / `listProjectDirs` /
`listSessionDirs` / `readFirstLine` / `readFirstZstdLine` / `assertStoredIdentity` / `sameFile`
＋ 三个"拒绝"（反向编码、平铺旧布局、重复 id）。新增 `JsonlDiscovery.cs`（约 480 行）＋ 17 条用例；
接缝上补了句柄的顺序读（`ReadAsync`）。

### 一、为什么这一层必须先做

物化要知道"发布到哪个名字"、读侧要知道"读哪一代"、`stat`/`list` 要知道"报哪一份"——
三个问题其实是同一个。而它独立于压缩、租约与格式迁移，只依赖"目录里有哪些名字"，
所以可以先用真磁盘钉死，再把三条上层路径接上去。

### 二、这一层的错都不会崩，只会"选错一份"

| 选错了 | 用户看到的 |
|---|---|
| 世代按升序取第一个 | 读到旧日志，然后报"这份日志损坏" |
| 忽略反向编码 | "这个会话不存在"，而磁盘上明明有一份 |
| 忽略平铺旧布局 | "所有会话都不见了"，而磁盘上什么都有 |
| 重复 id 随便取一个 | 两个项目各看到半段历史，两份都像合法日志 |

所以 17 条用例断言的全是**选中了哪个路径 / 拒了哪个路径**，不是"没抛"。

### 三、两类"没有"必须分开

`ENOENT` 表示"这个会话还没物化"——正常状态，返回 `null`；其余任何失败（权限、I/O）原样上抛。
合成一个"不可用"会让"读不到"和"不存在"变成同一件事，而前者重试有用、后者重试无用。
同一个规矩在 `AssertUsableRootAsync`（根目录不在可以，第一次物化才建）和
`ReadFirstLineAsync`（没有完整头 = 读不到头，不是损坏）里各出现一次。

### 四、两处照抄下来会咬人的细节

1. **Windows 对 `regular-file/child` 报 `ENOENT`，不报 `ENOTDIR`。** 上游为此单独补了一次
   父目录检查（`assertLogParentAllowsAbsence`），判据是"一个被文件挡住的会话目录是**存储故障**，
   不是这个会话不存在"。本仓照做，并且只在 Windows 上做——POSIX 的 `open` 在这一步之前
   已经报 `ENOTDIR`，多问一次只是每条探针多一次 syscall。
2. **`sameFile` 不能退化成比字符串。** 大小写不敏感的文件系统上同一个文件能有两百种拼法，
   直接比会把合法情况判成损坏。所以先解析出真实路径（`ResolveLinkTarget(true)`）再比，
   比较时**按平台**决定是否忽略大小写——在大小写敏感的存储上忽略大小写，等于把身份校验作废。

### 五、`ReadFirstLine` 为什么必须分块

`list` 只需要头一行。整份读进来的代价是"列 200 个会话就把内存打满"，而一份日志可以是几百 MB。
用例写了一条 20,000 字符的头行（跨三个 8KB 块），拼接之后必须逐字相等——这条同时钉住了
"分块"和"拼接"两件事，而只测一个短头行的话，分块与整读的代码看起来是一样的。

### 六、测试与账

`Dsh.Session.Persistence.Jsonl.Tests` **283 → 300**（+17 条）；全仓 **3,041 → 3,058**；
`dotnet build Dsh.slnx` 0 警告 0 错误。账本不变（**199 条 / 177 accepted / 22 gap**）：
这一片没有引入新差异（接缝上的顺序读是本仓自己的缝，不是行为差异），而平铺布局/反向编码
那两条"拒绝"上游做法的语义与文案逐字对着抄。

**三次变异验证：**

| 改坏什么 | 预期 | 实际 |
|---|---|---|
| 世代选最低而不是最高 | 选最高那条红 | 1 红 |
| 忽略反向编码世代 | 反向编码那条红 | 1 红 |
| 允许同一个 id 落在两个项目里 | 重复 id 那条红 | 1 红 |

均已恢复（`grep -c MUTATION` 为 0）。

### 七、下一批

`index.ts` 还剩两片半：

- **第二片：物化与发布** —— `materialize` / `materializePosix` / `materializeWin32` /
  `rejectExistingLog` / `writeSyncedTempFile`。现在所需的"目录里已有一代了吗"已经就位
  （`ResolveGenerationInDirectoryAsync`），可以直接做。
- **第三片：读侧** —— `readStoredLog` / `decodeStoredLog` / `readZstdPrefix` / `resolveCurrentLog`
  ＋ 冷读 memo 与迁移准备的单飞。`readFirstLine` / `readFirstZstdLine` 已经在这一片就位。
- **第四片：服务面** —— `create`/`open`/`stat`/`list`/`flush` ＋ `install(ctx)`/`apply`。

---


## 46. B3.1h2（第十刀）：物化与发布（`index.ts` 第二片）

`materialize` / `materializePosix` / `materializeWin32` / `rejectExistingLog` /
`writeSyncedTempFile` ＋ 两个顺带修掉的接缝问题。新增 `JsonlMaterializer.cs`（约 250 行）
＋ 7 条用例。目录发现（§45）已就位，这一片才做得动——"目录里已经有一代了吗"正是它的判据。

### 一、顺序即契约，每一步都有它挡的那个错

| 步骤 | 不这么做的症状 |
|---|---|
| 拒绝反向编码 | 用户以为会话不见了，而磁盘上有一份读不了的 |
| 拒绝"已有一代" | 把别人写过的事件全丢掉，两边都以为自己成功了 |
| 写暂存 + `fsync` | 改名成功而字节还在页缓存，掉电后目录项指向空洞 |
| **独占**改名（目标存在即失败） | `rename` 静默覆盖，并发物化同一个 id 时后到的赢 |
| 刷目录（本仓空实现，`C160`） | 名字没落盘，掉电后刚发布的日志丢了引用 |
| 删暂存名，**失败不上抛** | 日志已经耐久，删一个冗余名字失败却让整次追加报错 |

### 二、两条平台分支在本仓合成一条

上游 Windows 走 `MoveFileExW(WRITE_THROUGH)`、POSIX 走 `link(2)` + `unlink`。差别只有一处：
**改名穿不穿写缓存**。本仓拿不到写穿位（`C160`），两者都退化成"原子且不覆盖的改名"，
所以 `MaterializeWindowsAsync` 与 `MaterializePosixAsync` 只在**建目录**那一段不同
（Windows 逐段耐久发布，POSIX 递归建 + 刷父目录），发布那一步都走 `_files.LinkAsync`。

### 三、一处"多余的检查"，而且它连变异都测不出来

物化器开头先拒绝一次反向编码（照上游写的），紧接着 `RejectExistingLog` 里的
`ResolveGenerationInDirectoryAsync` **也会拒绝**——它遇到反向编码同样抛。于是把那一次去掉，
四条物化用例全绿。

上游那句注释说的是"在取锁建目录**之前**拒绝反向产物：那是目录还能不存在的最后时刻"。
这句在装配好的后端里成立（`acquireWriteLease` 会 `mkdir`），但在**物化器内部**不成立：
反向产物必然躺在会话目录里，那个目录和它的父目录早就在了，"别先建目录"这件事没有观测面。

结论不美化：**开头那次拒绝是防御性重复，不是独立判据。** 保留它是因为与上游结构一致、
且将来若有人把 `RejectExistingLog` 挪走，它还在；但用例只断言行为（拒绝 + 点名那个文件），
注释里写明它分不清是哪一处拒的。变异 3 全绿这件事本身就是这个事实的证据。

### 四、两个接缝问题是一路撞出来的

1. **`mode` 参数是哑的。** `OpenAsync(path, "wx", 0o600)` 上一版把这个参数收下却没用，
   于是"锁与暂存都是 0600"在本仓只是个说法——文件照默认 `0666 & umask` 建出来，
   同机别的用户能读。改用 `FileStreamOptions.UnixCreateMode` 兑现它（Windows 没这个开关）。
   **参数收下却不用，比没有这个参数更糟**：读代码的人会以为这条约定已经被执行了。
2. **Windows 分支绕过了接缝。** 它调的是静态的 `JsonlPhysicalFileSystem.PublishNewFile`，
   于是"发布失败"这条分支**注入不进去**——用例里那个故意让改名失败的假文件系统根本不生效，
   写出来的用例第一次跑就是绿的假象（实际抛的是 `EEXIST`，因为目标已存在）。改成走
   `_files.LinkAsync` 之后，失败分支才真的可测。

### 五、测试与账

`Dsh.Session.Persistence.Jsonl.Tests` **300 → 307**（+7 条）；全仓 **3,058 → 3,065**；
`dotnet build Dsh.slnx` 0 警告 0 错误。账本不变（**199 条 / 177 accepted / 22 gap**）。

**三次变异验证**（两条红、一条绿，绿的那条写在第三节）：

| 改坏什么 | 预期 | 实际 |
|---|---|---|
| 不拒绝"已有一代" | 覆盖拒绝那条红 | 1 红 |
| 发布失败后不清理暂存 | 暂存清理那条红 | 1 红 |
| 去掉开头的反向编码拒绝 | 反向编码那条红 | **0 红**（后置那次照样拒） |

均已恢复（`grep -c MUTATION` 为 0）。

### 六、下一批

`index.ts` 还剩两片：**读侧**（`readStoredLog` / `decodeStoredLog` / `readZstdPrefix` /
`resolveCurrentLog` ＋ 冷读 memo 与迁移准备的单飞）与**服务面**（`create`/`open`/`stat`/`list`/
`flush` ＋ `install(ctx)`/`apply`）。写侧的三件（追加 / 发现 / 物化）都已就位，读侧接上之后
就有一个能真正"写完再读回来"的后端了。

---


## 47. B3.1h2（第十一刀）：读侧（`index.ts` 第三片）

`readStoredLog` / `decodeStoredLog` / `readZstdPrefix` / `resolveCurrentLog` / 根编码检查
＋ 冷读缓存。新增 `JsonlStoredLogReader.cs`（约 400 行）＋ 10 条用例。

**这是这个包第一次能做"写完再读回来"。** 写侧三件（追加 / 发现 / 物化）都就位了，所以用例
用的是**本仓自己的写出方**造产物，而不是手写夹具——手写的夹具会掩盖"写出去的和读回来的是不是
同一份"这个最要紧的问题。

### 一、三处我按直觉写错、被上游语义揪回来的地方

**① 撕裂尾巴救回来的事件，同时在 `Events` 里。** 我最初的假设是"撕裂的那条记录只进
`RecoveredTail`，不进 `Events`"。上游是：

```ts
events: prefix.events,                                      // ← 包含救回来的
recoveredTail: prefix.events.slice(complete.eventCount),    // ← 同一条也在里面
```

理由说得通：那几个字节虽然撕裂，但**记录是真的发出去过**（写进帧里了），所以读侧照常交付；
`recoveredTail` 表达的是"物理字节不可信，写路径必须把它们重写一遍"。两件事都要说，
不是二选一。

**② 一条坏行不一定是损坏。** 我写的"坏行 = 损坏"用例跑出来是绿的假象之前先红了：
`{not json}` 追加在最后一个 `turn/end` **之后**时，扫描器把它当成"没落定的尾巴"容忍掉了
（这正是 `h2c` 记的"可容忍的尾巴"语义）。要报损坏，坏行必须落在一条**已提交的** `turn/end`
之前。这条判据在 `h2c` 已经写过，我在新用例里又按"坏就是坏"想了一遍。

**③ 身份不匹配的文案由发现层给。** `corrupt session log "PATH": requested id … does not match
header id …`——没有 `h2e` 那种 `(raw log: …)` 后缀。我把两种前缀混成了一种。

### 二、冷读缓存是这一层唯一的状态，而它**不可观测**

上游的用途很窄：一次"观察"紧接着一次"恢复"之间不重复解码同一份日志。所以只留两天条目，
用 stat 修订当守卫，**本地每次落盘前作废**，外来的写靠修订不匹配自然穿透。

写完才发现：**这个缓存没有任何外部可观测面。** 想让"命中"和"未命中"给出不同结果，
需要"文件内容变了但 stat 没变"——而那在真实文件系统上做不到（改内容必改 mtime）。
能测的只有它的**正确性前提**（`Invalidate` 之后能读到新内容），而那和没有缓存时一模一样。

所以这里不给它编一条假用例。事实写在这里：**缓存的正确性靠"每次本地写都作废"这个纪律维持，
不靠测试。** 谁将来动写路径，必须记得调 `Invalidate`——`h2h` 的追加路径与 `h2j` 的物化
都是在这个前提下写的。

### 三、解码要定期让出线程

`readZstdPrefix` 每解一帧看一眼时钟，超过 500ms 就 `Task.Yield()` 一次。理由不是性能，
是**宿主不该因为有人打开了一份大日志而整段时间卡住**。这条在本仓是 `Task.Yield`，
上游是 `scheduler.yield()`——都是"把控制权交回事件循环/调度器"。

### 四、根编码检查只做一次

`EnsureRootEncodingAsync` 缓存的是一个 `Task`（不是结果）：第二个调用者加入第一次检查，
而不是再扫一遍目录。这与 `h2f` 的租约排空是同一个套路——**并发的两个调用者必须加入
同一个操作**，否则"只做一次"就只是个愿望。

### 五、测试与账

`Dsh.Session.Persistence.Jsonl.Tests` **307 → 317**（+10 条）；全仓 **3,065 → 3,075**；
`dotnet build Dsh.slnx` 0 警告 0 错误。账本不变（**199 条 / 177 accepted / 22 gap**）。
未移植的读侧部分：历史世代的**迁移准备**（`PreparedStoredLog` / 单飞 / `validateRelatedSources`）
——它依赖 `PrepareJsonlMigrationAsync`，归下一片（服务面）。

**三次变异验证：**

| 改坏什么 | 预期 | 实际 |
|---|---|---|
| 未来版本当"没有"而不是"去升级" | 升级方向那条红 | 1 红 |
| 撕裂时不报截断点 | 撕裂那条红 | 1 红 |
| 根编码检查恒空 | 反向编码那条红 | 1 红 |

均已恢复（`grep -c MUTATION` 为 0）。

### 六、下一批

`index.ts` 只剩**服务面**：`create` / `open` / `stat` / `list` / `flush`（＋ `locate` /
`listGenerations` / `listArtifacts` / `readGenerationHeader` / `currentHeader` 这几个辅助）
与 `install(ctx)` / `apply` 的接线，以及历史世代的迁移准备。那一批做完，`index.ts` 1837 行就全对齐，
这个包只剩 `migration-verifier.ts` + `worker.ts` + `catalog-migration.ts` 与三条 e2e。

---


## 48. B3.1h2（第十二刀）：服务面第一半（`create` / `open` / `flush`）

`create` / `open`（当前世代，读与写）/ `flush` / `closeAll`，以及把句柄要的八条存储原语接在
服务自己身上。新增 `JsonlSessionService.cs`（约 380 行）＋ 11 条用例。

**这一批第一次走完整的 `<see cref="ISessionHandle"/>` 接缝**：创建 → 追加 → 关闭 → 以读打开 →
读回来 → 以写打开 → 再追加。也就是说，这个后端现在能被上层当后端用了。

### 一、`create` 那两处重复检查，只有一处是承重的

上游 `create` 的重复判据是两句并联：

```ts
if (this.tracker.hasPending(snapshot.id) || await this.findLog(snapshot.id) !== undefined) throw …
```

本仓照抄了，但变异时发现：**去掉整个判断，`CreateRejectsADuplicateIdThatIsStillPending` 仍然绿**
——因为 `tracker.registerCreated` 自己就会抛同一个异常（所有权表里已经有这个 id）。
所以真正承重的只有 `findLog` 那一半（磁盘上已经有这个会话）。

这条要如实写下来：并联判据里有一半是冗余的。留着它的理由与 `h2j` 那条一样——与上游结构一致，
且读起来就是"两件事都要查"；但不能因此以为两条都有测试照着。

### 二、写打开的失败路径要做三件事

上游那段 `catch` 里有两个"无论如何都要做"的动作，加一条"不许吞掉原诊断"：

| 动作 | 漏掉的症状 |
|---|---|
| 释放内核锁 | 别的进程再也打不开这个会话（锁在进程里挂着） |
| 释放进程内所有权 | **本进程**再也打不开这个会话（占位表里挂着） |
| 保留原始诊断 | 用户看到的是"释放锁也失败了"，而不是"为什么打不开" |

第二条最隐蔽：它不写盘、不报错，只是让下一次 `open` 报"已被占用"，而占用者根本不存在。
用例就钉这一条——**先让锁失败一次，再放掉外部那把锁，然后写打开必须成功**。

两条失败同时发生时抛 `AggregateException`（`C164` 的构造顺序：先 message 后集合）。

### 三、锁落在"产物所在的那个目录"

`open(write)` 的锁目录不是从 `cwd` 算出来的，而是 `Path.GetDirectoryName(解析出来的产物路径)`。
这两种算法在**历史世代**上会分叉：那时 `cwd` 已经在头里，而产物在选定那一代的目录里。
路径算错 = 锁在另一个目录上 = 两个写者互不相识，各自以为自己独占。

### 四、这一半**不做**的事，以及为什么

- **历史世代的打开**：要先做迁移准备（`PreparedStoredLog` + 单飞 + 发布）。本片遇到"只有更旧世代"
  的会话直接报"不存在"——这与上游读侧在"后继还没发布"时的口径一致（读侧不负责发布）。
- **`stat`**：它要 `readGenerationHeader`（读头一行 → 解析 → 判格式目录状态 → 转成当前头），
  是独立一片。
- **`list`**（278 行）：要并发限流、跨项目发现、待物化会话合并、快照排序，也是独立一片。
- **`install(ctx)` / `apply`**：cordis 接线，留在最后与插件装配一起做。

### 五、测试与账

`Dsh.Session.Persistence.Jsonl.Tests` **317 → 328**（+11 条）；全仓 **3,075 → 3,086**；
`dotnet build Dsh.slnx` 0 警告 0 错误。账本不变（**199 条 / 177 accepted / 22 gap**）。

**三次变异验证：**

| 改坏什么 | 预期 | 实际 |
|---|---|---|
| 创建时不查重复 | 两条重复用例红 | **1 红**（pending 那半被 tracker 兜住了，见第一节） |
| 写打开失败不释放进程内所有权 | 锁失败那条红 | 1 红 |
| `persistBatch` 的物化分支反转 | 往返那条红 | **4 红** |

均已恢复（`grep -c MUTATION` 为 0）。

### 六、下一批

`index.ts` 还剩：`stat`（＋ `readGenerationHeader` / `currentHeader` / `historicalCorpusRevision`）、
`list`（278 行 ＋ `listGenerations` / `listArtifacts`）、历史世代迁移准备，以及
`install(ctx)` / `apply`。之后这个包只剩 `migration-verifier.ts` + `worker.ts` +
`catalog-migration.ts` 与三条 e2e。

---


## 49. B3.1h2（第十三刀）：`stat` 与"只读头"（`index.ts` 服务面第二半）

`stat` / `readGenerationHeader` / `currentHeader` / `historicalCorpusRevision`
＋ 发现层补 `ListGenerationsAsync`。新增 9 条用例（实现挂在 `JsonlSessionService` 上）。

### 一、`stat` 的判据不是"快"，是"正文坏了也说得出来"

上游 `stat` 只读头一行（`readFirstLine` / `readFirstZstdLine`），绝不解码正文。这条的性质不是性能，
而是**可用性**：把事件解码塞进 `stat`，症状就是"某个会话的正文损坏之后，连它是否存在都查不出来了"
——而"查不出是否存在"和"会话没了"在用户眼里是同一件事。用例里专门把正文写坏再 `stat` 一次。

### 二、文件名版本与头版本必须一致

`readGenerationHeader` 有三条拒绝/容忍分界线，本仓逐条对着抄：

| 情形 | 结果 |
|---|---|
| 头一行连 JSON 都不是 | `null`（"没有可用的头"，不是"版本不支持"） |
| 文件名说 v3、头里说 v4 | **抛** `InvalidOperationException`：按文件名选世代这套判据此刻失效了 |
| 头是新版本（`Unsupported`） | **抛** `SessionFormatUnsupportedException` + "去升级"，点名文件 |
| 结构坏（`Malformed`） | `null` |
| 退役字段（`sandboxMode` 等） | **抛**格式异常：这是政策拒绝，得说"换一份" |

第二条最容易被当成"无所谓"：只要头能读出来，文件名差一个版本号看起来无关紧要。但整套发现层
是按**文件名**选世代的——文件名与头不一致时，"选中的那一代"就不再是"头声称的那一代"，
后面每一次读都会在一个错的假设上前进。

### 三、历史世代的修订要折进"语料指纹"，而"语料"是被选中的那一代

一条历史世代的身份**不只取决于它自己**：打开它时可能从任何一份保留下来的源迁移，所以
别的保留源变了，这次观察的结果也可能变。上游为此把 `historicalCorpusRevision` 拼进修订。

我第一版用例写错了：以为"给另一个会话再加一份更旧的 v2"就构成语料变化。实际不会——
`listGenerations` 每个目录只返回**被选中的那一代**（最高版本），加一份更旧的进不了这个集合。
要改就得改那份被选中的文件（或者让它被更高版本取代）。用例已按这条改正，并把这句话写进注释。

### 四、一次"假变异"

第二次变异我写成了：

```csharp
var revision = false ? default(SessionPersistenceRevision) : (cond ? A : B)
```

本意是"历史世代不走语料那条路"，实际它是个**恒等变换**——`false ? x : (…)` 直接就是原来的表达式。
于是三条用例全绿，差一点把它记成"这条判据测不出来"。改成把条件本身换成 `false` 之后立刻红了。

教训：**变异要先确认"改完的行为真的不一样"**，不能只看"代码长变了"。恒等变换在语法树上看得出改动，
在语义上什么都没动——这类假变异比没有变异更危险，它会让人误以为某条判据没有牙齿。

### 五、测试与账

`Dsh.Session.Persistence.Jsonl.Tests` **328 → 337**（+9 条）；全仓 **3,086 → 3,095**；
`dotnet build Dsh.slnx` 0 警告 0 错误。账本不变（**199 条 / 177 accepted / 22 gap**）。

**三次变异验证：**

| 改坏什么 | 预期 | 实际 |
|---|---|---|
| 不校验"文件名版本 = 头版本" | 版本不一致那条红 | 1 红 |
| 历史世代不折语料指纹 | 语料修订那条红 | 1 红（第一次是假变异，见第四节） |
| 待物化会话 `stat` 报 `null` | 待物化那条红 | 1 红 |

均已恢复（`grep -c MUTATION` 为 0）。

### 六、下一批

`index.ts` 只剩：**`list`**（278 行 ＋ `listArtifacts` 的并发限流与重复 id 检测）、
**历史世代迁移准备**（`PreparedStoredLog` + 单飞 + `waitWithAbort` + 发布），
以及 `install(ctx)` / `apply` 的 cordis 接线。

---


## 50. B3.1h2（第十四刀）：`list`（`index.ts` 服务面第三半）

`list` / `listArtifacts` ＋ 9 条用例。**先纠正一个估算错误**：上一批我把 `list` 记成"278 行"，
那 278 行里真正属于 `list` 的只有约 40 行（`list` 本体）＋ 35 行（`listArtifacts`），
其余 240 行是 `requireStoredLog` / `loadStoredMigration` / `waitForPreparation` /
`prepareStoredMigration`——**历史世代迁移准备**，是另一片。

教训：按"两个方法之间的行数差"估规模会把中间夹着的别的方法一起算进去。按函数体边界量。

### 一、`list` 的两条判据：无空窗、不连坐

**① 待物化表要在扫盘之前快照。** 一个会话的第一次追加如果正好落在扫描中间，它的产物可能
早于这次扫描的目录列举、却晚于这份快照——先拍快照能保证"刚建出来就能立刻列到"没有空窗。
用例把这个竞态**确定性地**摆出来：先 `create`（留下待物化条目），再手工放一份同 id 的产物，
然后 `list`——必须只出现一次。

**② 一份读不懂的产物只该自己消失。** 列表是"这个根目录里有什么"；"那一份读不懂/该去升级"
由**打开**它的人承担。把两者混在一起，症状是"根目录里有一份坏日志，于是所有会话都列不出来了"。
用例放了一份头不是 JSON 的产物、一份 v5 的产物，两者都证明别人照旧列得出来。

### 二、重复 id 在列表层也要拒

打开与列表是两条路，但"同一个 id 落在两个项目目录里"这件事两条路都得拒：随便列一份会让
上层以为只存在一个会话，而它的历史其实被劈成了两半。这条判据在发现层（`findLog`）与
`listArtifacts` 各出现一次——**不是重复实现，是两个入口各自的守卫**。

### 三、`--no-build` 又踩了一次

第二次变异我把整个 `catch` 块删掉，编译失败（`try` 结构坏），而 `--no-build` 拿的是
**上一次变异**的 dll，于是报出来的那条红是上一次的残留。同一个坑在 `h2h` 已经记过，
这次又踩——所以这轮之后的规矩写得更死：**每次变异之后先看 `grep -c " error "` 的输出，
为 0 才跑测试**。变异本身是代码改动，改动就可能编译不过，而"编译不过"和"没红"在
`--no-build` 下长得一模一样。

### 四、测试与账

`Dsh.Session.Persistence.Jsonl.Tests` **337 → 346**（+9 条）；全仓 **3,095 → 3,104**；
`dotnet build Dsh.slnx` 0 警告 0 错误。账本不变（**199 条 / 177 accepted / 22 gap**）。

**三次变异验证：**

| 改坏什么 | 预期 | 实际 |
|---|---|---|
| 待物化不复用已列出的 id | 只出现一次那条红 | 1 红 |
| 读不懂的产物直接上抛 | 坏产物不连坐那条红 | 1 红（第一次编译不过，见第三节） |
| 不拒跨项目重复 id | 重复 id 那条红 | 1 红 |

均已恢复（`grep -c MUTATION` 为 0）。

### 五、下一批

`index.ts` 只剩两件：**历史世代迁移准备**（`requireStoredLog` 的历史分支 +
`loadStoredMigration` / `waitForPreparation` / `prepareStoredMigration` / `publishStoredMigration`，
含"最后一个等待者离开才取消"的单飞语义）与 **`install(ctx)` / `apply`** 的 cordis 接线。

---


## 51. 路线修正：`index.ts` 的最后一块不是"收尾"，它有两个前置

这一轮没有新增功能，做的是一件必须先做的事：**把"剩下什么"从清单改成依赖图**。

### 一、发现的倒置

上一节我写"`index.ts` 只剩历史世代迁移准备与 `install`/`apply`"。读完 `requireStoredLog`
与 `prepareStoredMigration` 之后，那一段的真实依赖是：

| 迁移准备用到的 | 在哪 | 状态 |
|---|---|---|
| `prepareJsonlMigration` | `generation.ts` | ✅ 已移植（`h2e`） |
| `prepareCatalogFacts` | `catalog-migration.ts`（92 行） | ⬜ **未移植** |
| `createSessionFormatCatalogWithChildren` | `session-format-catalog` | ✅ 已有（`ChildrenCatalog.Create`） |
| `verifyCurrentGenerationInWorker` | `migration-verifier.ts`（198）＋ `worker.ts`（56） | ⬜ **未移植** |

也就是说：**"最后一块"其实排在两个"尾巴"后面。** 而这两个文件正是 `h2e` 收批时发现漏算的那三个
（`catalog-migration.ts` / `migration-verifier.ts` / `worker.ts`）。当时它们被记成"未移植的尾巴"，
现在成了 `index.ts` 收尾的**前置**。

这正是"余量表"该长成的样子：不是一张还差几个文件的清单，而是一张**谁卡着谁**的图。
清单会让人按"哪个看起来简单先做哪个"排序，依赖图不会。

### 二、为什么这两个文件不能省

- **`migration-verifier.ts` 是"整代校验为什么可以同步做"的原因。** 它把校验丢进
  `worker_threads`（并发上限 2），所以调用方线程不被占住。本仓没有 worker，
  只能跑在调用方线程上——这不是"少写一个文件"，而是**代价变了、判据没变**的降级，
  要单独立一条差异（`C160` 那一族的口径：降级要写出来，不要静默）。
- **`worker.ts` 只是那个 worker 的入口**，56 行。没有 worker 就没有它。
- **`catalog-migration.ts` 是 v3→v4 的 `subagent/catalog` 事实源**：从一个会话的**子会话**里
  收集目录事实，供迁移时重建父会话的 catalog。漏了它，含子会话的 v3 日志迁移会缺事实源。

### 三、本仓在这两处已经预告过的三件降级

1. **校验跑在调用方线程**（要新增一条差异）；
2. **没有 worker，所以"并发上限 2"在本仓无意义**——它是"别让两个大校验同时抢 CPU"的旋钮，
   本仓根本没有并行校验；
3. **目录 `fsync` 恒空**（`C160`），所以"校验期间源被替换"的检测强度低于上游。

第 1 条尤其要在做那一片时先写下来：症状不是"报错"，而是**大日志会把宿主卡住一段时间**，
而这段时间没有任何一条用例会变红。

### 四、基线实测（不是算术）

这一轮顺手做了一次全仓串行实测，用来验证"逐批相加"这套报数口径本身：

| | |
|---|---|
| 21 个工程（除 `Dsh.Llm.Tests`）串行跑 | **3,008** / 0 红 |
| `Dsh.Llm.Tests` 单独跑 | **96** / 0 红 |
| 合计 | **3,104** |

与逐批累加得到的 3,104 **逐位一致**。这条值得记下来：报数口径一直依赖"每批只动一个工程、
其余按上一次的值累加"，而这次实测证明了那套算术到目前为止没有漂。

`Dsh.Session.Persistence.Jsonl.Tests` 单工程 **346 条**，与逐批累加一致。

### 五、下一步的顺序（已按依赖重排）

1. **`catalog-migration.ts`（92）** —— 子会话目录事实，纯逻辑 + 目录读取，可以独立测；
2. **`migration-verifier.ts`（198）+ `worker.ts`（56）** —— 必须先立一条差异（"校验跑在调用方线程"），
   再决定 `worker.ts` 是否整体不移植（本仓没有 worker 运行时，`worker.ts` 是它的入口，
   没有入口可写）；
3. **`index.ts` 的迁移准备** —— 单飞 + "最后一个等待者离开才取消" + 发布；
4. **`install(ctx)` / `apply`** —— cordis 接线，最后做。

之后这个包就只剩三条 e2e（`lease.two-process` / `built-migration-worker` / `teardown-loader`）。

---


## 52. B3.1h2（第十五刀）：子会话目录事实（`catalog-migration.ts`）

92 行，按 §51 修正后的顺序做的第 1 步。新增 `JsonlCatalogFacts.cs`（约 210 行）＋ 6 条用例。

### 一、它为什么必须用"当时的读回器"

v3→v4 的迁移要把"这个父会话下面有哪些子会话"写进目录，而那些子会话的目录描述在 v3 里
就得用 **v3 的读回器**解出来。用当前读回器解一份 v3 子会话会得到另一套语义（还可能直接拒）。
所以这一层的适配器是**按产物自己的版本**选的：

```csharp
version <= 3 ? HistoricalCatalog.Catalog : SessionFormatCatalogAssembly.Catalog
```

本仓的这个适配器只实现 `CreateRestore`；`EncodeHeader` / `EncodeEvent` 明确抛
`NotSupportedException`——**比返回一个假值好**，因为假值会让"为什么迁出来的头不对"
变成一场猜谜。

### 二、"读不出来"与"头对不上"必须分开

| 情形 | 处理 | 为什么 |
|---|---|---|
| 子会话解码失败 | 记一条失败 + 一条 `unavailable` 事实，继续 | 一个子会话坏了，父会话的迁移仍应能进行。做成"一个坏就全崩"，症状是**一个子会话损坏之后父会话再也打不开** |
| 子会话描述符提取失败 | 同上 | 同一条道理：失败是局部的 |
| 解出来的头与索引里的**不一致** | **立刻抛** `JsonlGenerationSourceChangedException` | 这不是"读不出来"，是**源在收集期间被换过**。继续往下走会把错的事实喂给迁移 |

第三行是这一层最要紧的一条：8 个字段（id / createdAt / parentSession / origin / cwd /
isSeeded / delegationDepth / agentPreset）任一不符就抛。

### 三、复检是"用修订守住事实的时效"

`Validate()` 会把每个被检查过的子会话重新 `stat` 一次，五个字段（dev/ino/size/mtime/ctime）
任一变化就抛。用途在 `index.ts` 那一侧：迁移期间如果子会话被写长了，父会话新目录里的
"子会话描述符"就已经过时——**拿过时的事实迁出来的目录，是下一次 v4 读取时最难看的那种损坏**。

### 四、三次变异里前两次都是**假变异**（新一轮的坑）

这轮的三次变异，前两次都没变红，原因不是"判据没牙齿"，而是我把判据"改窄"了还以为关掉了：

```csharp
if (false && header.Id != indexedHeader.Id.Value
    || header.CreatedAt != indexedHeader.CreatedAt
    || …)   // ← 只关掉了第一个通道，后面七个照旧生效
```

C# 里 `&&` 比 `||` 结合得紧，于是 `false && A || B` 等于 `B`。我以为是"整条判据关掉"，
实际只关了第一个操作数。第三次同理（`false && a != b || …`）。

真正的关法是让它**恒假**：拿自己比自己（`current.Dev != current.Dev`）或者只留一个通道。
改成恒假之后三次全部变红。

这条与 `h2m` 那次假变异是同一族、不同变体：那次是**恒等变换**（语义没变），
这次是**部分改窄**（语义变了一点，但恰好没碰被测通道）。教训合并成一句：
**变异之后要问"被测的那条通道断了吗"，而不是"这行代码改了吗"。**

### 五、测试与账

`Dsh.Session.Persistence.Jsonl.Tests` **346 → 352**（+6 条）；全仓 **3,104 → 3,110**；
`dotnet build Dsh.slnx` 0 警告 0 错误。账本不变（**199 条 / 177 accepted / 22 gap**）。
上游这一层没有独立 spec（它是 `index.ts` 迁移路径的内联步骤），用例逐条对着它那三段分支写。

**三次变异验证**（都经过"重做"才成功）：

| 改坏什么 | 预期 | 实际 |
|---|---|---|
| 头一致性只比 id | 头不一致那条红 | 1 红（前两次是假变异，见第四节） |
| 不记录子会话失败 | unavailable 那条红 | 1 红 |
| 复检恒假（拿自己比自己） | 复检失效那条红 | 1 红 |

均已恢复（`grep -c MUTATION` 为 0）。

### 六、下一步

按 §51 的顺序，轮到 **`migration-verifier.ts`（198）+ `worker.ts`（56）**。开工第一件事不是写代码，
而是**先立差异**：整代校验在本仓跑在**调用方线程**上（上游丢进 `worker_threads`、并发上限 2）。
代价变了、判据没变，症状是大日志会把宿主卡住一段时间，而**没有任何用例会变红**。

---


## 53. B3.1h2（第十六刀）：整代校验的调度（`migration-verifier.ts` + `worker.ts`）

按 §51 的顺序做的第 2 步。新增差异 **`C167`**；新增 `JsonlVerificationScheduler.cs`
（约 200 行）＋ 6 条用例。**`worker.ts`（56 行）整体不移植。**

### 一、`worker.ts` 是入口，不是逻辑

那 56 行做三件事：解析 request、调 `verifyJsonlCurrentGeneration`、回消息。本仓没有 worker 运行时，
"入口"这件事不存在——本仓的入口就是一次方法调用。**移植一个没有宿主的入口只是噪音。**

### 二、`migration-verifier.ts` 只剩调度器，而它的语义**退化**了

| 上游 | 本仓 |
|---|---|
| 同时进行的校验限 2 个（**worker 线程**） | 同时开始的校验限 2 个（**排队**） |
| 取消 = `worker.terminate()`，跑到一半也能掐 | 取消只在**排队期间**有效，校验一旦开始就不可中断 |
| 校验在另一个线程烧 CPU | 校验在**调用方线程**烧 |

三条都写进 `C167`。判据面（输入、输出的物理身份与摘要、错误分类）一字不改——校验本体在
`generation.ts`，`h2e` 已逐条对过。变的是**代价**：一份几百 MB 的日志做整代校验时宿主会被卡住，
而**没有任何用例会变红**。这正是"降级要写出来"的典型：不写下来，将来只会被当成"性能问题"。

调度器仍然照抄上限 2，理由不变：它是"别让两个大校验同时抢 CPU"的旋钮。在单线程里它退化成排队，
但**排队这个语义是真的**（第二个调用者要等第一个让出），所以那几条用例仍然有牙齿。

### 三、抓到一个真 bug：`ContinueWith` 会把"已取消"吞成"成功完成"

第一版取许可写成：

```csharp
return waiter.Task.ContinueWith(_ => registration.Dispose(), …);
```

`ContinueWith` 不论前件是成功、失败还是**被取消**，都会让"续体任务"成功完成。于是：

1. 排队者被取消 → 续体任务"成功"完成 → `RunAsync` 以为拿到了许可；
2. 进了 `try`，`ThrowIfCancellationRequested()` 抛出来；
3. `finally { Release(); }` 把它**从未拿到**的许可还了回去 → `_active--`。

`_active` 因此变成 **-1**，之后所有校验的槽位永久少一个。用例报的是
`Expected: 0, Actual: -1`——如果不是这条断言，症状会是"跑了几次之后所有校验都卡住"，
而且那时没有任何异常。

修法：`await waiter.Task`（取消会照常抛 `TaskCanceledException`），注册用 `using` 撤掉。

**通用教训**：**不要用 `ContinueWith` 去"接住"一个可能被取消或失败的 `Task`**。
它把前件的结局折叠成"续体成功"，而调用方往往正需要那个结局。要接就用 `await`。

### 四、变异让用例**挂住**了，先修用例再继续

第一次做"不还许可"的变异，用例不是变红而是**挂住**（120 秒超时被杀）——
因为等待中的第三个永远不会被放行。

**挂住比红难诊断得多**：它看起来像环境问题、像 `C145` 那种偶发，很容易被误判。
所以在关键等待上加了 `WaitAsync(5s)`：卡住的语义变成"5 秒后失败"，变异立刻变红。

这条与 `C145` 那次的教训正好互补：**偶发挂住要查根因，而"设计内的等待"要带超时**。

### 五、测试与账

`Dsh.Session.Persistence.Jsonl.Tests` **352 → 358**（+6 条）；全仓 **3,110 → 3,116**；
`dotnet build Dsh.slnx` 0 警告 0 错误。账本 **199 → 200**：新增 `C167`（accepted），
状态分布 **178 accepted / 22 gap**。

**三次变异验证：**

| 改坏什么 | 预期 | 实际 |
|---|---|---|
| 不还许可（`finally` 空转） | 槽位相关全红 | **4 红**（加了超时之后才不再挂住） |
| 并发上限差一（`<=`） | 上限与顺序相关红 | 3 红 |
| 让位时多减一次 | 上限与顺序相关红 | 2 红 |

均已恢复（`grep -c MUTATION` 为 0）。

### 六、下一步

按 §51 的顺序，只剩两件：

1. **`index.ts` 的历史世代迁移准备** —— 现在两个前置（`catalog-migration` / `migration-verifier`）
   都已就位。要做的是：`requireStoredLog` 的历史分支、单飞（**最后一个等待者离开才取消**）、
   `publishStoredMigration`（写打开时先发布再授予写权）、以及 `generationFailure` 的错误翻译。
2. **`install(ctx)` / `apply`** —— cordis 接线（先摘监听、再关句柄）。

---


## 54. B3.1h2（第十七刀）：历史世代迁移准备（`index.ts` 最后一块功能）

`requireStoredLog` 的历史分支 ＋ `loadStoredMigration` / `waitForPreparation` /
`prepareStoredMigration` / `publishStoredMigration` / `generationFailure`。
新增 `JsonlMigrationPreparations.cs`（约 330 行）＋ 5 条用例，并把它们接进服务面的打开路径。

**`index.ts` 的功能面到此为止。** 只剩 `install(ctx)` / `apply` 的 cordis 接线。

### 一、三条语义，缺一条就会出错

| 语义 | 漏掉的症状 |
|---|---|
| **单飞**：同一个 id 上一个修订只准备一次 | 两个读者各自解码整份日志、各自迁移一遍；写打开时**两次发布**，第二次撞上自己刚写出来的目标 |
| **最后一个等待者离开才取消** | 一个调用方的取消会掐掉别人还在等的那份工作 |
| **读不发布，写先发布再授权** | 读打开顺手把后继写出来（读者改写了存储）；或写句柄对着一个"已经不存在"的旧世代追加 |

第三条是这一批最要紧的分界：`JsonlStoredLog` 因此多了一个 `Publication` 字段——
"准备好了"（能读）与"已发布"（磁盘上换成了新世代）是两件事，不能折叠。

### 二、抓到两个真 bug，一个是 `h2k` 遗留的

**① 被取消的准备留在槽里。** 取消/失败之后 `SettleAsync` 的清理是异步的，而"刚取消完马上
再打开"是很常见的调用序列：下一次 `OpenAsync` 会在槽里找到那份 preparation，直接 await
一个**已取消**的 Task。症状：取消过一次之后，这个会话在这个进程里再也打不开。

修法两处：取用时跳过 `IsFaulted || IsCanceled` 的槽；等待结束时把已失败/已取消的那份一并剔掉。

**② `h2k` 的根编码检查把调用方令牌缓存进了 Task。** `EnsureRootEncodingAsync` 缓存的是
`Task`（共用一次检查），而我当初把**调用方的** `CancellationToken` 传了进去。于是一次
预取消就把这份缓存**永久毒化**——之后**每一次**打开都在 await 一个已取消的任务，
而且报的是一个和"打开"毫无关系的 `OperationCanceledException`。

上游那个缓存根本不接 signal（`checkRootEncoding()` 无参），原因就是这个。
修法：缓存里那个 Task 一律用 `CancellationToken.None`，调用方的取消只在**入口**检查一次。

这条是"缓存 Task"这个模式的通用陷阱：**被缓存的共享工作不属于任何调用方，
所以它的取消令牌也不能属于任何调用方。**

### 三、一次"测不出来"的变异，而且原因本身有用

把根编码检查改回"带调用方令牌"，用例**全绿**。原因不是判据没牙齿，而是：

- 我在入口加了 `cancellationToken.ThrowIfCancellationRequested()`，所以**预取消**的调用
  在碰到缓存之前就抛了；
- 真正危险的是**中途取消**（检查已经开始、令牌随后被取消），而那需要把取消插进目录扫描的
  中间——本仓没有那个注入点。

所以这条修复目前是**防御性**的：它挡住的那个场景（mid-flight 取消毒化缓存）
在这个用例集里造不出来。如实记在这里，不假装它被覆盖了。

### 四、测试与账

`Dsh.Session.Persistence.Jsonl.Tests` **358 → 363**（+5 条）；全仓 **3,116 → 3,121**；
`dotnet build Dsh.slnx` 0 警告 0 错误。账本不变（**200 条 / 178 accepted / 22 gap**）。

**三次变异验证：**

| 改坏什么 | 预期 | 实际 |
|---|---|---|
| 写打开不发布 | 写打开那条红 | 1 红 |
| 读打开也发布 | 读不发布 + 并发两读那条红 | **2 红** |
| 根编码检查带调用方令牌 | 取消那条红 | **0 红**（原因见第三节） |

两条红均已恢复（`grep -c MUTATION` 全 0）。

### 五、下一步：只剩接线

`install(ctx)` / `apply`：把 `Tracker` 的 `session/event`、`session/flush`、`session/disposed`
三个监听器接上 cordis 上下文，并保证拆除时**先摘监听、再关句柄**（顺序是契约的一半）。
做完之后这个包只剩三条 e2e（`lease.two-process` / `built-migration-worker` / teardown）。

---


## 55. B3.1h2（第十八刀）：装机（`install(ctx)` / `apply`）——**这个包的代码到此完整**

上游 `index.ts` 的最后 35 行：把后端装进 cordis 上下文。新增 `JsonlBackend.cs`
（约 250 行）＋ 4 条用例。`Dsh.Session.Persistence.Jsonl` 现在从磁盘布局到插件接线全部就位，
只剩三条 e2e。

### 一、拆除顺序靠"逆序销毁"表达，而不是靠"记得反过来写"

上游 `install(ctx)` 是一个生成器：

```ts
yield async () => { /* 关掉所有句柄 */ }   // 第一个 yield
yield ctx.on('session/event', …)
yield ctx.on('session/flush', …)
yield ctx.on('session/disposed', …)        // 最后 yield
```

cordis 在销毁时**逆序**跑这些清理，于是监听器先摘、句柄后关。本仓没有生成器，
用的是本仓 cordis 的 `Effect.Disposers`——**同一个组里的条目也逆序执行**。所以四件事按
"关句柄、摘 disposed、摘 flush、摘 event"的顺序写，实际执行正好相反。

**为什么顺序不能反。** 句柄正在关、监听器还在把新事件塞进它缓冲：那些事件要么丢掉，
要么写进一个正在关闭的句柄——而两种都不会报错。

### 二、拆除是异步的，`Dispose()` 只是启动它

第一条用例最初断言"dispose 之后句柄都关了"，跑出来是红的：`IEffectHandle.Dispose()`
开始跑清理却不等异步部分。改成 `await install.DisposeAsync()` 之后才对。

**这是一条要写进文档的契约**：想确认"扫干净了"的调用方必须 await 异步拆除；
`Dispose()` 只适合"我不管它什么时候完成"的场合。上游没有这个歧义——cordis 用它自己的
effect 生命周期统一 await。

### 三、`Emit` 不管返回值 → 屏障必须用 await 版派发

`session/flush` 是**调用方能看见的屏障**：错误必须回给它。本仓 cordis 有两个派发口：

| 派发 | 返回值 | 适配 |
|---|---|---|
| `ctx.Emit(...)` | `void` | 只适合"发了就不管"的路由 |
| `ctx.ParallelAsync(...)` | `Task` | 会 await 监听器返回的 `Task` |

第一次做"flush 不判空"的变异时用例**全绿**——因为用例用的是 `Emit`，监听器返回的那个
失败 `Task` 没人 await，错误安静消失了。把用例改成 `ParallelAsync` 之后立刻变红。

这条不只是测试写法问题：**装配层必须用 await 版派发 `session/flush`**，否则"flush 失败"
永远传不回调用方。已经写进 `JsonlBackend` 的文档。

### 四、服务注册不在这一刀

上游 `apply` 还会 `ctx.plugin({...})` 把服务挂成 `ctx.sessionPersistence`。本仓那一半属于
**会话装配面**（`C112` 的续：`SessionStore` + 服务注入），不在这个包里——
`JsonlBackend.Apply` 负责"建后端 + 装路由"，`Service` 属性把服务交出去，由装配层注册。

### 五、测试与账

`Dsh.Session.Persistence.Jsonl.Tests` **363 → 367**（+4 条）；全仓 **3,121 → 3,125**；
`dotnet build Dsh.slnx` 0 警告 0 错误。账本不变（**200 条 / 178 accepted / 22 gap**）。

**两次变异验证：**

| 改坏什么 | 预期 | 实际 |
|---|---|---|
| 拆除时不关句柄 | 拆除两条红 | 2 红 |
| flush 不判空（无写句柄时） | 空路由那条红 | **0 红 → 改成 await 派发后 1 红**（原因见第三节） |

均已恢复（`grep -c MUTATION` 为 0）。

### 六、这个包的状态

| 上游文件 | 状态 |
|---|---|
| `format.ts`（538） | ✅ `h2c` |
| `zstd.ts` | ✅ `h2d` |
| `generation.ts`（1059） | ✅ `h2e` |
| `lease.ts`（135） | ✅ `h2f` |
| `storage.ts`（571） | ✅ `h2g` |
| `win32.ts`（208） | ✅ `h2g` |
| `catalog-migration.ts`（92） | ✅ `h2o` |
| `migration-verifier.ts`（198） | ✅ `h2p`（调度器；`C167`） |
| `worker.ts`（56） | ⛔ **不移植**（worker 入口，本仓无宿主） |
| `index.ts`（1837） | ✅ `h2h`–`h2q`（功能面 + 接线） |

**剩下只有三条 e2e**：`lease.two-process.e2e.ts`（69，跨进程锁与"删锁文件不会作废持有者"）、
`built-migration-worker.e2e.ts`（92，打包后的 worker 路径）、以及 teardown 装载那条。
三条都需要真实的子进程或多包装配，属于 e2e 批次，不在单包移植范围内。

---


## 56. 收束：`Dsh.Session.Persistence.Jsonl` 的 src 侧完成，剩余三条 e2e 记账

这一轮不加功能。做两件事：把全仓实测再跑一遍（验证"逐批累加"这套报数口径），
以及把三条未移植的 e2e **记账进验收表**——它们此前只出现在路线图的叙述里，
而"只在叙述里提过"不算记账：翻账本的人看不到它们。

### 一、实测（第二次）

| | |
|---|---|
| 21 个工程（除 `Dsh.Llm.Tests`）串行 | **3,029** / 0 红 |
| `Dsh.Llm.Tests` 单独 | **96** / 0 红 |
| 合计 | **3,125** |

`Dsh.Session.Persistence.Jsonl.Tests` 单工程 **367**，与逐批累加一致。
这是第二次做这个实测（第一次在 §51，那时是 3,104），两次都逐位对上——
说明"每批只动一个工程、其余按上次的值累加"这套口径到目前为止没有漂。

### 二、三条 e2e 为什么不在此包移植范围内

| 上游 e2e | 行数 | 要什么 |
|---|---|---|
| `lease.two-process.e2e.ts` | 69 | **两个真实进程**抢同一把锁；以及"删掉锁文件之后持有者仍然持有" |
| `built-migration-worker.e2e.ts` | 92 | **打包产物**里的 worker 入口（本仓没有 worker，`C167` 已记） |
| teardown 装载那条 | — | 真实的 cordis 装载器 + 插件卸载时序 |

三条都不是"少写几行"，而是**要有测试基建**：本仓目前没有子进程测试装置
（`Dsh.TestSupport` 只有夹具与场景，没有"起一个子进程并和它通信"这一层）。
要做的话是先建基建、再写用例；把它塞进这个包的移植批次里会让"移植"和"造测试装置"
两件事互相拖累。

**但它们的判据是真实的、而且有一条特别重要**：`C165` 把锁身份从"描述符 `fstat` 对路径 `stat`"
退成"路径对路径"，而"删掉锁文件不会让持有者失去锁"这条**只能在真跨进程时验证**——
在单进程里删文件、再打开，走的是同一份共享状态，测出来的绿是假的。

### 三、验收表补了一行

`B3.1h2s`：该包三条 e2e **不移植**，0 条用例，理由见上。它和 `C160` 记的两条
"造不出来所以不写"是同一类记账——**缺口要能在表里被看见，而不是只写在正文里**。

### 四、这个包之后的顺序

1. **`Dsh.Session` 的装配面**（`C112` 的续）：`SessionStore`、服务注入、
   `ctx.sessionPersistence` 注册。这一步把"后端"变成"能被上层装上"，
   也是 `install(ctx)` 里刻意留白的那一半。
2. **e2e 基建 + 三条 e2e**（独立批次）。
3. 之后按 `05-roadmap.md` 的主线继续（`Dsh.Agent.Maf` 与 `Dsh.Cli` 仍在后面）。

---


## 57. 收束二：`Dsh.Session` 的一条偶发红，与一次"把时序承诺换成状态等待"的改写

### 一、先纠正上一节的报数

§56 那次全仓实测报的是 **3,029 / 0 红**，但同一批事后单跑 `Dsh.Session.Tests` 出现 **1 红**
（295 条里的 1 条）。所以"0 红"这句话在当时那个时间点不成立——要么是那次串行跑恰好没赶上，
要么是我的汇总只看"通过"计数而漏了这一行的失败计数。

**报数口径再加一条：串行汇总要额外统计 `^失败!` 的行数，不能只加"通过"。**
这次是我用脚本只累加 `通过:` 而把 `失败!` 行当成"未匹配"跳过了——脚本对，用的人错。

### 二、那条偶发红是什么

`SessionStoreTests.Create_RollsBackWhenItsOwnerUnloadsFromTheCreatedListener`，
约 **30 轮里 2 次**（一次抓到用例名，另一次没留存输出）。

这条用例此前已经为 `C152` 打过一次补丁（补了 `await unloading` + 第二次 `await DisposeAsync()`），
注释里写着"少了这次 await 会 10%–50% 概率失败"。补丁之后仍然偶发，说明**那个假设本身不成立**：

> "第二次 `DisposeAsync()` 返回的仍是同一个已完成的清理任务"

上游靠 Node 单线程把"`dispose()` 返回 = 已回收"当保证。本仓的 `TeardownAsync` 在
`await Inertia` 之后才真正回滚，而 `DisposeAsync()` 可能在那一刻之前就返回。

### 三、改写：把"时序承诺"换成"有限时间内的状态"

断言从 `Assert.Null(store.Get(id))` 改成 `WaitForRollbackAsync(store, id)`：
轮询到会话消失，2 秒超时则带现场失败。

**这不是"改测试迁就实现"。** 判据是"owner 卸载会回滚这个会话"，而"回滚在哪个 await 点落地"
是实现细节——上游能当保证，本仓不能。改写之后：判据仍在（会回滚），依赖的时序承诺去掉了。

### 四、但偶发**没有根除**

改写之后又跑了 12 轮，仍有 **1 次**红；随后 8 轮未复现。所以：

- 这条用例现在**更稳**，但没有证据说它"已修好"；
- 具体断点仍未定位（红的那次输出没留住）。

如实记在这里，并进 `C145` 那一族（"绿过一次不代表不是竞态"）。
真要继续查，需要的不是再跑几轮，而是**把 `SessionStore` 的卸载路径变成可注入的**
（现在它直接 `await Inertia`，中间没有落点）。

### 五、状态

`Dsh.Session.Tests` **295 条**（295 过 / 偶发 1）；`Dsh.Session.Persistence.Jsonl.Tests`
**367 条**全绿；账本 **200 条**（178 accepted / 22 gap），`check` 硬错误 0。
`dotnet build Dsh.slnx` 0 警告 0 错误。

---


## 58. B3.1h2（第十九刀）：把后端挂成 `sessionPersistence` 服务

上游 `JsonlSessionPersistence extends SessionPersistence` 的注册语义。新增
`JsonlSessionPersistence.cs`（约 110 行）＋ 4 条用例。**这一步把"后端"变成"上层能注入的服务"。**

### 一、为什么要单独一个类

服务本体（`JsonlSessionService`）刻意**不认识 cordis**：它只有八个存储原语 + 服务面，
367 条用例里没有一个 `new Context()`。而 `SessionPersistence` 的构造函数**必须**有 `Context`
（它靠基类把自己注册进上下文）。分开之后：

- 服务本体可以离线测（速度快，失败面清楚）；
- 装配语义集中在一百行里（注册、转发、装机），出错时不必在 400 行服务里找。

转发有五个：`CreateAsync` / `OpenAsync` / `FlushAsync` / `StatAsync` / `ListAsync`。

### 二、转发层最容易写错的是 `FlushAsync`

`ISessionHandle` 上没有 `EnqueueLive`（那是 JSONL 句柄自己的活写入口），所以活写必须用具体句柄；
但**被断言的 `FlushAsync` 走的是抽象服务**。第一次做"屏障不刷"的变异时用例**全绿**——
因为它只断言"日志文件存在"，而那些文件在 `EnqueueLive` 之前就已经物化过了。

改成断言**事件真的落盘**（读回来逐条比序号）之后，变异立刻红。

这条和 §53/§55 那两次是同一种错法：**断言写在了"状态"而不是"被验证的动作的后果"上**。
文件存在是物化的后果，不是屏障的后果。

### 三、测试与账

`Dsh.Session.Persistence.Jsonl.Tests` **367 → 371**（+4 条）；全仓 **3,125 → 3,129**；
`dotnet build Dsh.slnx` 0 警告 0 错误。账本不变（**200 条 / 178 accepted / 22 gap**）。

**变异验证：**

| 改坏什么 | 预期 | 实际 |
|---|---|---|
| 服务级 `FlushAsync` 什么都不做 | 屏障那条红 | 先 0 红（断言错位）→ 改断言后 1 红 |

已恢复（`grep -c MUTATION` 为 0）。

### 四、装配面到此完成

`ctx.sessionPersistence` 现在指向一个真的 JSONL 后端。剩下的是 `SessionStore` 那一侧
把 `SessionPersistence` 当作存储端口接上去——那是 `Dsh.Session` 的事，
它认识 `SessionPersistence` 抽象（`B3.1d` 已把耦合收成 `ISessionPublication` 四件事）。

---

## 59. 装配面的一个真 bug：路由认不出会话对象

`JsonlBackend` 的事件监听器只认一条自造的记录类型 `JsonlLiveSessionEvent`。而 `SessionStore`
的 `session/event` 发的是 **`{Session, evt}`**（`ResolveEventCallbacks` 里就是这两个实参），
`session/flush` 与 `session/disposed` 只带 `{Session}`。

**后果是"静默不落盘"**：路由函数看到 `args[0] is JsonlLiveSessionEvent` 恒为假，
返回 `null`，既不抛也不记——装配起来之后**一条事件都不会写**。

### 一、为什么四条用例当时全绿

因为它们**自己发的是那条自造记录**。用例与实现犯了同一个错，于是互相印证。

这是"照着实现写测试"的典型后果：测试变成了实现的复述，而不是它的判据。

修法两步：

1. `LiveEvent` 认**三种形状**：`{Session, evt}`（真）、`{Session}`（flush/disposed）、
   以及 `JsonlLiveSessionEvent`（给没有会话对象的调用方的替身，文档里标清"只给测试与直接调用方"）。
2. 用例改成用 **`SessionStore` 造真会话**、发**真形状**。

### 二、断言还错了一次：又是"状态"而不是"后果"

改成真形状之后跑变异（把 `Session` 分支关掉），用例**仍然全绿**——因为断言是
`Assert.Equal([0L], 事件序号)`，而句柄在路由之前就已经物化过，读到的那条事件是之前写进去的。

改成断言 **"日志字节变多了"**（`before` 与 `before+` 对比）之后，变异立刻红。

**这是第四次同一族错**（§53 挂住、§55 `Emit` 不 await、§58 文件存在、本条事件条数）：
**断言要盯住"被验证动作的后果"，而且"后果"必须只有这个动作能造成。**
事件条数看起来比"文件存在"细，但它不是路由的后果——它是"之前写入"的后果。

### 三、两条偶发红，其中一条未定位

- `Dsh.Session.Tests`：`Create_RollsBackWhenItsOwnerUnloadsFromTheCreatedListener`，约 1/15（`B3.1h2t`）；
- `Dsh.Session.Persistence.Jsonl.Tests`：全量跑时出现过 **1 次**红，随后 3 轮未复现，**用例名没抓到**。

两条都并进"并发用例需要一次专门的抓偶发批次"这件事：带循环捕获、`--blame-hang`、
以及把卸载/排空路径的中间点做成可注入的。**在此之前，这个仓的"全绿"只在"跑一次"的意义上成立。**

### 四、状态

`Dsh.Session.Persistence.Jsonl.Tests` **371 条**（3 轮连续全绿，1 次偶发未复现）；
全仓 **3,129 → 3,130**（新增用例净 +0，路由修复不改条数）；
`dotnet build Dsh.slnx` 0 警告 0 错误；账本 **200 条**不变。

---

## 60. 抓偶发：8 轮连续全绿，但"没抓到"不等于"没有"

### 一、这一轮做了什么

对 `Dsh.Session.Persistence.Jsonl.Tests`（371 条，含句柄、排空定时器、拆除扫描等异步路径）
连跑 **8 轮**，每轮抓 `[FAIL]` 与 `^失败!` 行：**8 轮全绿，0 次红**。

之前那 1 次红因此**仍未定位**（用例名没抓到，也没有第二次复现）。

### 二、结论要写成三句，而不是一句

1. **"8 轮全绿"不能写成"偶发已消失"**：如果真实频率是 1/20，8 轮全绿的概率约 0.66——
   也就是**多数情况下你都会看到 8 轮全绿**，无论它有没有被修好。
2. **偶发红也没有变成"已知无害"**：一次全量跑红、八轮不复现，正好是"低频竞态"的典型形状。
3. 所以这一格的状态是**未知**，不是**绿**。验收表里 `B3.1h2t` 那一行的 `⚠️ 偶发` 保持不动。

### 三、为什么"多跑几轮"不是正确的方法

- 跑 100 轮能提高"碰上一次"的概率，但**碰上了也未必留得住现场**（上一次就是跑完才看到汇总里的 1 红，
  失败详情已经滚出缓冲）。
- 真正需要的两件东西都不在"跑"里：
  1. **捕获**：`dotnet test --blame-crash --blame-hang-timeout` 或者把每轮 `--logger trx` 落盘，
     让失败详情必然留下来；
  2. **可注入的落点**：两条已知偶发（`SessionStore` 的卸载、句柄的排空）都在"某个 await 之后才生效"，
     而中间没有落点可以钉住。没有落点，只能靠概率；有落点，一次就能钉死。

第 2 件是本仓一直在用的办法（`h2e` 的发布链、`h2f` 的锁、`h2g` 的句柄都靠它把竞态变成确定性用例），
而这两处恰恰缺它。

### 四、记账

- 这一轮**不动任何代码**，所以全仓仍是 **3,130**、账本 **200 条**、0 警告 0 错误；
- 待办改成一条明确的条目：**"给卸载/排空路径加注入点，然后把两条偶发变成确定性用例"**，
  而不是"多跑几轮看看"。

---

## 61. 注入点第一次尝试：`await Inertia` **不够**，偶发仍在

### 一、试了什么

`Create_RollsBackWhenItsOwnerUnloadsFromTheCreatedListener` 的偶发点被猜成"fiber 拆除没等完"。
于是显式 await 了 fiber 的待完成拆除任务：

```csharp
await owner.DisposeAsync();
if (owner.Inertia is { } inertia) await inertia;
```

**理由是"落点"而不是"多等一会"**：`Inertia` 是 fiber 自己记录的待完成拆除任务，await 它
等于"等这件事真的做完"，比轮询干净。

### 二、结果：13 轮里仍有 1 次红

- 前 5 轮全绿；
- 后 8 轮里 1 次红（295 → 294）。

所以 **`await Inertia` 不是那个落点**。拆卸过程里还有别的异步段落在 `Inertia` 之外——
要么 `Inertia` 在那一刻已经完成而回滚还没轮到，要么回滚走的是另一条任务链。

### 三、这次尝试的价值：把一个候选排除掉

现在知道的是：**"等 fiber 的待完成拆除"不够**。下一条候选必须更靠近回滚本身，
而 `DetachEntered` 是同步的（它做完就删条目）——所以真正的问题在**谁调用它、什么时候调用**：
`DetachRequested` 的消费点在 `Announce` 的 `finally` 与 append 之后（第 561 行附近），
那两处才是要加落点的地方。

**保留这条 await**：它语义上是对的（等拆除真的做完），只是**不够**。
文档与记忆里都写明"它没有修好偶发"，免得下个人以为这条已经处理过。

### 四、记账

- 代码改动：`test/Dsh.Session.Tests/SessionStoreTests.cs` 一处（+6 行，语义性 await）；
- `Dsh.Session.Tests` **295 条**，13 轮里 1 红 → 仍记 `⚠️ 偶发`（`B3.1h2t`）；
- 全仓 **3,130**、账本 **200 条**、`dotnet build Dsh.slnx` 0 警告 0 错误。

### 五、下一条落点在哪

`SessionStore` 里 `DetachRequested` 的**两个消费点**：
`Announce` 的 `finally`、以及 append 提交之后的那一处。要钉住回滚，就得让
"请求卸载"到"真正 Detach"之间的那一段可以被测试观察到——例如在 `SessionEntry` 上记一个
"最近一次 Detach 完成"的 `TaskCompletionSource`，用例 await 它即可。
这比在 fiber 层等更准：**判据是"条目被摘掉"，那就等这件事本身。**

---

## 62. 偶发修好了：把落点放到判据本身

### 一、改了什么

`SessionEntry` 上加一个落点：`Detached`（`TaskCompletionSource`），在 `DetachEntered` 的
**最后**点亮——那时条目已经从 `_byId`/`_order` 里摘掉、发布钩子已摘、销毁边已发。
`SessionStore` 给出 `WhenDetachedAsync(session)`。

用例从"轮询 2 秒"改成 `await store.WhenDetachedAsync(created)`。

### 二、为什么这次是对的（而 `await Inertia` 不对）

| 等的东西 | 与判据的关系 |
|---|---|
| 轮询 `store.Get(id) is null` | 判据本身，但**靠采样**（要等，且要容错） |
| `await owner.Inertia` | 等的是"拆除任务完成"，**不是**"条目被摘掉"；13 轮里仍红 1 次 |
| `await WhenDetachedAsync` | 等的就是"条目被摘掉"这一刻 |

判据在哪一段，落点就要在哪一段。这句话在 `h2e`/`h2f`/`h2g` 都用过，这次是同一招用在测试侧。

### 三、证据的强度：8 轮全绿，仍然不是证明

8 轮全绿在"频率 1/15"下仍有约 57% 的概率出现——所以**它不能单独证明修好了**。
但它与"落点结构对了"这件事叠加，比上一轮那个 13 轮里还红 1 次的尝试强得多。

我试着找一条"必然红"的变异来当证明，**结果失败了**：

| 变异 | 结果 | 说明 |
|---|---|---|
| `Detached` 在 `DetachEntered` **开头**点亮 | **全绿** | 因为 `DetachEntered` 是**同步段**：函数内部"摘除之前"与"之后"在同一线程里不可观测，断言总在它整体跑完之后才执行 |

这条绿说明了一件有用的事：**承重的不是"点亮在末尾"，而是"点亮在 `DetachEntered` 内部"**
（即"摘除这件事真的发生了"）。请求 → 消费 → 摘除那三段之间的跨度才是偶发的来源，
段内顺序无所谓。

所以这一格的证据只有两条：**结构**（等的就是判据本身）+ **8 轮全绿**。
没有"必然红"的变异可用来证明它——这与 `h2e` 那类有确定观测点的判据不同，得如实说明。
要拿到更强证据，只能把"请求卸载 → 真正 Detach"的那段跨度也做成可注入的。

### 四、状态

- `Dsh.Session.Tests` **295 条**，8 轮连续全绿；
- 全仓 **3,130**、账本 **200 条**、`dotnet build Dsh.slnx` 0 警告 0 错误；
- `B3.1h2t` 从 `⚠️ 偶发` 改成 `✅ 已修`。

**另一条**（`Jsonl.Tests` 那次未定位的红）**仍未定位**——它大概率同族，但落点要先找到
（候选：句柄的 `_draining` 排空段）。不因为修好一条就把另一条也当修好。

---

## 63. 抓到 `Jsonl.Tests` 那次未定位的红：`h2q` 自己写的一个 CTS 竞争

### 一、先解决"抓不到"

上一轮连跑 8 轮什么都没抓到，因为**汇总里只留一行**。这一轮改用 `--logger trx` 落盘：
第 3 轮就红了，trx 里有完整的名字与栈。

> **教训：抓偶发的第一步不是"多跑"，是"让失败详情必然留下来"。**
> `--logger trx` 一行参数就够，之前八轮等于白跑。

### 二、抓到的东西

```
System.ObjectDisposedException : The CancellationTokenSource has been disposed.
   at JsonlMigrationPreparations.RequireStoredLogAsync(...) line 151
   at JsonlSessionService.OpenAsync(...) line 198
```

用例：`PublishesTheSuccessorBeforeGrantingWriteAccess`（`h2q` 那一批的）。

### 三、机制（栈已经说明了，不需要猜）

`h2q` 的迁移准备里，**等待者**与**落定清理**抢同一个 `CancellationTokenSource`：

1. 等待者算出 `abort = waiters == 0 && !Settled`（此刻 `Settled` 还是 `false`），离开锁；
2. `SettleAsync` 把 `Settled` 置真，并 `Dispose()` 掉那个 CTS；
3. 等待者回来 `Controller.Cancel()` → **抛 `ObjectDisposedException`**。

这个竞争的后果比"测试红"严重得多：它从 `OpenAsync` 里冒出去，用户看到的是
**"打开一个历史世代的会话偶发失败"**。

### 四、修法

按"已经不需要取消"处理，并显式接住：

```csharp
try { preparation.Controller.Cancel(); }
catch (ObjectDisposedException) { /* 已经落定并释放：没有东西可取消 */ }
```

**为什么不挪锁**：把 `Cancel()` 放进锁里能消除竞争，但 `Cancel()` 会同步执行注册回调，
在锁内做这件事有死锁风险。这个竞争本身是良性的（产物已落定，取消无意义），
所以"接住并注明"比"改锁序"更合适。

### 五、证据的强度：这次是"机制"，不是"概率"

- 修后 3 轮带 trx 全绿；
- **反向验证失败**：把 `catch` 去掉再跑 4 轮，**没再现**——说明这个竞争频率比我以为的低
  （上一轮 1/3 的观感是运气）。
- 所以这条不是"跑绿了所以修好了"，而是"**异常类型 + 行号**直接给出了机制，修复把那个机制去掉了"。
  概率证据在这里是次要的；**栈是主证据**。

### 六、记账

- 代码：`src/Dsh.Session.Persistence.Jsonl/JsonlMigrationPreparations.cs` 一处（+12 行含注释）；
- `Dsh.Session.Persistence.Jsonl.Tests` **371 条**，修后 3 轮全绿 + 1 轮单跑全绿；
- 全仓 **3,130**、账本 **200 条**、`dotnet build Dsh.slnx` 0 警告 0 错误；
- 验收表新增 `B3.1h2w`（与此前的 `⚠️` 行并列，不改历史）。

---

## 64. 路线再修正：`SessionStore` 从来不调持久化，"下一步"里有一条是我编的

### 一、我上一条"下一步"是错的

§63 结尾我写"下一步：`SessionStore` 调 `persistence.create`——现在'会话创建 → 后端拿到写句柄'还没接"。

去上游查了一眼：**`SessionStore` 从不碰持久化**。真正调 `persistence.create` / `open(id, 'write')` 的是
**`packages/core/agent-loop/src/index.ts`**（第 718、879 行）。其他调用方也都是消费者：
`agent-team/persisted.ts`、`translator/storage.ts`、`session-log-export/archive.ts`、`session-query/cold-read.ts`。

也就是说这两层的关系是：

```
agent-loop ──► persistence.create(header) ──► 写句柄（管日志）
     └──────► SessionStore.create(...)     ──► 会话对象（管内存与 cordis 事件）
```

**两个独立命名空间，由消费者各自持有**，而不是一个调另一个。我把它想成了"存储端口"，于是生出了
一个上游不存在的接线任务。

### 二、本仓的对应状态

`src/` 里**没有任何包引用 `SessionPersistence`**（`grep -rln` 为空），因为消费者
（`Dsh.Agent.*`）还没开始。这是**正确的**——`SessionPersistence` 现在是一条"已就绪但暂无调用方"的接缝，
和 `Dsh.Session` 里那批 `ISessionPublication` 的处境一样。

### 三、`C112` 不因此标 resolved

`C112` 的标题是"`SessionStore` 与 `Dsh.Scope` 归 B3.1e"，两者在仓里都已存在（`SessionStore.cs` 1,011 行、
`Dsh.Scope` 有包有测试）。但它的 `what` 里还列了若干细项（消息投影注册、fork 错误码等），
**要逐条核对过才能翻成 resolved**。这一轮只做了一件事：把"下一步"里那条不存在的任务删掉，
并把真正的消费者写清楚。**不因为"主体都在"就翻状态**——那是上一族错误（拿"看起来齐"当判据）的变体。

### 四、修正后的下一步顺序

1. **e2e 基建 + 三条 e2e**（跨进程锁那条，`C165` 的判据至今无证据）；
2. **`C112` 的逐条复核**（把 `what` 里列的细项对着 `SessionStore.cs` 一条条勾）；
3. 之后才是主线：`Dsh.Agent.*`（那时 `SessionPersistence` 才有第一个真消费者）。

---

## 65. `C112` 复核（第一遍）：最大那块在位，两条未核清

### 一、核了什么

`C112` 的 `what` 里"未落"清单有三项。这一轮**逐条对着代码勾**：

| 清单项 | 结论 | 依据 |
|---|---|---|
| `SessionStore`（`create`/`prepare`/`enter`/`announce`/`flush`/`fork`/`get`/`list`、`SessionForkError` 四个码、`registerMessageProjection`） | ✅ **全部在位** | `SessionStore.cs` 1,011 行；逐项 `grep` 命中；`SessionForkErrorCode` 四个码齐；`SessionStoreTests` 覆盖 |
| `Dsh.Scope`（`scopeOf`/`scopeTarget`/`Scoped`） | ⬜ **未核清** | 仓里有 `Scope.cs`/`ScopeGraph.cs`/`ScopeLayers.cs`/`ScopedCarrier.cs`，但**名字与上游对不上** |
| `isJsonValue` 源头校验 | ⬜ **未核清** | `SessionEvents.cs:319` 只在注释里提到；实际由哪一层拒没确认 |

### 二、为什么"最大那块做完"也不翻状态

`SessionStore` 是清单里最大的一块（1,011 行 + 全量用例），核完很容易顺手把 `C112` 标 resolved。
**不做。** 剩下两条里，`Dsh.Scope` 的命名差异很可能只是本仓自己的写法（`ScopedCarrier` 实现了
`IEventReceiverFilter`，语义对得上），但**"很可能"不是判据**——要按行为对照
（`scopeOf` / `scopeTarget` / `Scoped` 三件事各自的语义）核过才算。

这和上一节那条路线修正同一个毛病：**把"看起来齐"当成"核过了"**。区别只是那次错在路线，这次会错在账本。

### 三、下一遍复核只做两条

1. `Dsh.Scope`：把上游三件事的**行为**写下来，再逐条找本仓对应物；找不到的就要么补，要么记成缺口。
2. `isJsonValue`：找出"不可序列化的 `meta` 在哪一层被拒"，与上游的"源头拒"对齐。

做完这两条才翻 `C112` 的状态。账本已把这次复核的结论写进 `C112` 的 `what`/`decision`
（不改 `status`）。

### 四、状态

- 代码零改动；账本 **200 条**不变（`C112` 仍 `gap`，但附上了复核结论）；
- 全仓 **3,130**、0 警告 0 错误。

---

## 66. `C112` 复核（第二遍）：两条未核清都推进成了具体问题

### 一、`Dsh.Scope`：五个对应、一个结构不同

| 上游（`core/scope`，471 行） | 本仓（`Dsh.Scope`，889 行） |
|---|---|
| `bindScopeParent` | `ScopeGraph.Bind` |
| `scopeParentOf` | `ScopeGraph.ParentOf` |
| `scopeChainOf` | `ScopeGraph.ChainOf` |
| `scopeOf(ctx)` | `ScopeGraph.Of(ctx)` |
| `createScope` | `Scope.Mint` |
| `scopeTarget<T>(base, key): Scoped<T>` | `ScopedCarrier.Target(subject, key)` ← **结构不同** |

前五个是"同一件事换了名字"。第六个不是：

- 上游返回**品牌值**：`Scoped<T> = T & { readonly [ScopedBrand]: T }`——在**对象本身上**盖一个
  symbol 商标，之后任何拿到这个对象的代码都能从它身上恢复 scope；
- 本仓返回**过滤器载体**：`ScopedCarrier` 实现 `IEventReceiverFilter`，作用是在事件分发时
  **筛掉**不属于该 scope 的接收者。

两者都"把对象与 scope 绑在一起"，但一个是**可回溯的标记**，一个是**分发时的筛子**。
**这不能靠命名对齐来判等**，要靠"调用它的那三处代码各自期望什么行为"来判。

### 二、`isJsonValue`：上游是运行时全量校验，本仓可能靠类型系统

- 上游：`Session.append` 用 `util/values.isJsonValue` 对**全部事件数据**做运行时校验，
  所以"不可序列化的 `meta` 在源头被拒"（`types.ts:367-375` 的注释就是这么写的）；
- 本仓：`Session.cs:461` 调 `SessionEventValidation.ValidateEventData`——那是**形状**校验；
  "不可序列化"在本仓多半**不可表示**（`meta` 走强类型、值走 `ClrJson.ToJson` 转换）。

如果这一点成立，那它属于本仓那一族"**判据从运行时移到类型系统**"的差异（和 `C157` 的十一类同一类）。
但**我没核到最后一个环节**：`meta` 的实际声明类型在 `Dsh.Ai` 的消息类型里，这一轮没去看。

### 三、这一遍的产出：两条"未知"变成了两条"具体问题"

| 复核前 | 复核后 |
|---|---|
| `Dsh.Scope` "名字对不上" | 五个明确对应；第六个要判"品牌值 vs 过滤器载体" |
| `isJsonValue` "只在注释里" | 上游在 append 做运行时全量校验；本仓要核 `meta` 的实际类型 |

**没有一条被含糊成"应该差不多"**——这是复核唯一有价值的地方。`C112` 的 `status` 仍是 `gap`。

### 四、状态

代码零改动；账本 **200 条**（`C112` 附上第二遍结论）；全仓 **3,130**、0 警告 0 错误。

---

## 67. `C112` 结账：`Dsh.Scope` 判等成功，`isJsonValue` 变成一条新缺口

### 一、上一节的"结构不同"是我判错了

§66 我写：`scopeTarget` 返回**品牌值**、本仓返回**过滤器载体**，两者"不是同一件事"。

去看调用处就清楚了：上游把那东西**就叫 carrier**——

```ts
// packages/core/agent/src/dispatch.ts:95
return scopeTarget(agent, agent)
// packages/core/agent/src/index.ts:466
const carrier = scopeTarget(agent, agent)
```

而且它的用途是**分发**（`peer.ts:23` 的注释："events dispatched with `scopeTarget(subject, peer)` reach…"）。
也就是说：**上游的品牌交集类型 `Scoped<T>` 就是本仓的 `ScopedCarrier`**，只是 TS 用具名品牌表达、
C# 用具名类表达。六个入口全部对得上。

**这次错在哪儿**：我看的是**类型声明**（`T & {[ScopedBrand]: T}`）而不是**用法**（叫 carrier、用于分发）。
类型声明看不出"它是干什么用的"，注释与调用点才看得出。

### 二、`isJsonValue`：不是缺口，是"未到"

本仓 `ToolResultMessage`（`Dsh.Ai/Messages.cs:223`）**没有 `meta` 成员**。所以
"不可序列化的 `meta` 在源头被拒"这条判据在本仓**没有输入、也没有失败路径**——它不是被漏掉了，
是它所约束的那个字段还没移植。

那就不能把它塞进 `C112` 一起结账：一旦 `C112` 变 `resolved`，这条会被一起埋掉。所以**另开 `C168`**：

> 移植 `meta` 时必须同时做两件事：① 让 `ToolResultMessage` 用 `SessionJsonValue` 承载它
> （让"不可序列化"在类型上不可表示）；② 在 append 侧补一条 `ClrJson.ToJson` 转不出来即拒的校验。
> **不能因为"类型系统已经挡住了"就省掉 ②**：`meta` 的内容来自工具（外部输入），
> 类型系统只挡得住本仓自己构造的那一半。

### 三、账本变化

| | 之前 | 之后 |
|---|---|---|
| `C112` | `gap` | **`resolved`**（`test` 指向 `test/Dsh.Session.Tests/SessionStoreTests.cs`） |
| `C168` | — | **`gap`**（新增：`meta` 未移植 → 源头校验无处可加） |
| 总数 | 200（178 accepted / 22 gap） | **201（179 accepted / 22 gap）** |

**一个缺口被关掉、另一个被明确打开**，而不是"总的少了俩、大概更好了"。

### 四、这次复核总共的收获

三轮下来（§65 逐项勾、§66 两个方向、§67 结账），真正得到的东西不是"`C112` 关了"，而是：

1. `SessionStore` / `Dsh.Scope` 与上游的对应关系**逐项写清了**（含"换名"与"换表达"的区别）；
2. **我自己有一次判错**（§66 的"结构不同"），错在**看类型声明而不看用法**；
3. 一条会被埋掉的判据被**单独接住**（`C168`）。

---

## 68. 跨进程证据：第一次尝试**没建立起来**，而且结果本身可疑

### 一、想做什么

`C165` 的"删掉锁文件不会让持有者失去锁"只能在真跨进程时验证。本仓没有"起子进程并和它通信"的
测试基建（`B3.1h2s`），所以用最小形态：**另一个进程用 `FileShare.None` 打开同一个 `session.lock`**，
自称 held 之后，本进程去 `AcquireAsync` —— 期望 `SessionAlreadyOwnedException`。

### 二、结果：本进程**拿到了租约**

用例红在第一步：`AcquireAsync` 没抛。这不是"删锁文件"那条判据失败，而是**更早的一条**：
"另一个进程持着锁时本进程拿不到"也**没有成立**。

两种解释，目前分不清：

1. **我的持有方式没真的独占**——子进程那条 `[IO.File]::Open(path,'Open','ReadWrite','None')`
   可能没按预期生效（比如它提前退出了、或句柄被回收）；
2. **本仓取锁的排他性没有我以为的那么强**——如果成立，这是**产品问题**：
   `C165` 里"两个进程互不相识"这条核心判据要重估。

### 三、为什么不继续查

要做决定性诊断，需要"起一个后台进程持锁、再在另一个上下文里试开"——
当前受限环境把这类操作拦掉了（后台任务、跨进程组合调用都被拒）。
再硬试只会把这一轮变成和工具搏斗，而不是查问题。

### 四、怎么处理的

- 探针**保留在仓里**，但改成 `Assert.Skip` 并写明上面这段：一条"什么也没证明"的探针
  **不该挂着红**（那会让人以为产品坏了），也**不该被删掉**（那会把问题一起删掉）；
- 套件现在 `371 通过 / 1 跳过`——**跳过是可见的**，不是静默通过；
- 这一格对 `C165` **仍然不构成证据**，验收表里那条 `—（不移植）` 的说明不变。

### 五、下一轮要做的（明确到动作）

1. 先分清那两种解释：**让子进程把"我确实持有着"证明出来**（例如它在 hold 期间反复写一行心跳，
   本进程读到心跳再试开）；
2. 若证明"持有有效但本进程仍能取到" → 立刻升级成产品 bug，`C165` 的判据强度重写；
3. 若证明"持有无效" → 换一种持有方式（真子进程运行一个最小 host），这条 e2e 才成立。

**在分清之前，`C165` 的那一格保持"无证据"状态——不因为写了用例就当补上了。**

---

## 69. 跨进程探针的价值：它问清了机制，而不是修好了判据

### 一、一句话结论

`JsonlWriteLease` 在 **Windows 上用一把命名内核信号量**（`WaitForSingleObject`），
**根本没有锁文件**（源码注释原话：「Windows 那条路根本没有锁文件」）。

所以：

- 我的探针让子进程用 `FileShare.None` 持有 `session.lock`，而租约在 Windows 上**根本不看那个文件**
  ——测的是一个不存在的机制，`AcquireAsync` 当然成功；
- `C165` 里「**删掉锁文件不会让持有者失去锁**」这半句**只在 POSIX 上有意义**；
  在 Windows 上那条判据**无可观测物**（没有文件可删）。

### 二、怎么问清的（这一步的方法是可复用的）

1. 第一版：子进程自称 `held` → 本进程仍取到锁。**分不清**是"持有无效"还是"排他不足"；
2. 第二版：加**心跳自证**（每 200ms 写序号）→ 拿到 `alive=True, beat=2`。
   这就把"它已经退出了"排除掉了，只剩"排他不足"或"测错对象"两种；
3. 然后才去读源码里那把锁到底是什么 → 一到两分钟就定位。

**关键是第 2 步**：不去证明"持有者还活着"，就无法把"测错对象"和"产品坏了"分开；
而这两者的处置完全相反（一个改探针、一个改产品）。

### 三、探针怎么处理的

`JsonlLeaseCrossProcessTests` 改成**显式 `Skip`** 并写明"测错机制"与下一步。
套件 `371 通过 / 1 跳过`。

**为什么不删**：它是唯一记录"Windows 用信号量、POSIX 用锁文件"这条差异的**可执行证据**；
删了之后下一个人还会再写一遍同样的错误探针。

### 四、真正要补的那一步（明确到代码）

1. 在 `JsonlWriteLease` 里把锁名派生暴露出来（`LockNameFor(directory, id)`，现在是内部私有）；
2. 子进程改为 `Semaphore.OpenExisting(name)` 持有同一把信号量；
3. 那时"另一个进程持有时本进程拿不到"才有证据，`C165` 的那一格才算补上。

**判据没变，只是这次终于知道该持有的是什么了。**

---

## 70. 跨进程证据成立：子进程持同一把命名信号量

### 一、做法（两行关键改动）

1. **名字由被测代码算**：`JsonlWriteLease.SemaphoreName(lockPath)`——手写一个"看起来一样"的名字，
   测出来的绿是假的；
2. 子进程改为 `[System.Threading.Semaphore]::new(1,1,<name>)` + `WaitOne(0)` 持有**同一把**；
   心跳继续写（`alive=True, beat>=2` 是"它确实持着且还活着"的自证）。

### 二、结果

| 断言 | 结果 |
|---|---|
| 子进程持有期间，本进程 `AcquireAsync` | **抛 `SessionAlreadyOwnedException`** ✅ |
| 持有者死后本进程能否拿到 | ✅（名字随全部句柄关闭而消失，下一次重新建） |
| 3 轮重复 | 3/3 绿 |

**`C165` 里"两个进程互不相识"这条核心判据，第一次有了真证据。**

### 三、顺手修掉一个**错的断言**

改对机制之后，下一步（"删掉 `session.lock` 会失败"）立刻暴露出它本身是错的：
Windows 上 `session.lock` 只是一个**没人持有的普通文件**，`File.Delete` 当然成功。
上一版把这条当断言，等于在测"删一个没人持有的文件"。

现在这一条**整段删掉**，并把原因写进注释：**"删掉锁文件不会让持有者失去锁"只在 POSIX 上有意义**，
Windows 上没有可观测物（`C165` 的 decision 里已记）。

### 四、这一条的教训（值得单独立）

**同一个探针里，一条断言错了会掩盖另一条断言是错的。**
上一版两条断言都跑在那套"持文件"的错误前提上：第一条（取不到锁）失败时，
第二条（删不掉）根本没机会暴露自己的问题。直到第一条被修对，第二条的荒谬才显形。

所以"修对第一步"之后**必须重跑全部断言**，而不是"这条过了就看下一条"。

### 五、状态

- `Dsh.Session.Persistence.Jsonl.Tests` **372 条全绿**（那条跳过变成真用例）；
- 全仓 **3,131**；账本 **201 条**（179 accepted / 22 gap）；`dotnet build Dsh.slnx` 0 警告 0 错误。

---

## 71. 又是我判错：`meta` 一直在，只是不在我看的那一层

### 一、怎么发现的

系统过 gap 清单时读到 `C115` 的原话：「……只剩**两个无类型出口**：`ToolResultEvent.Meta` 与
`UnknownSessionEvent` 的载荷」。这与 §67 我写的「`meta` 尚未移植」直接冲突。

一 grep：`SessionEvents.cs:331` —— `object? Meta = null`。**它在。**

### 二、我错在哪

我看的是 `Dsh.Ai` 的 **`ToolResultMessage`**（消息侧），那里确实没有 `meta`。
但真正承载它的是 **`ToolResultEvent`**（事件侧）。同一个名字、两层，我只看了一层就下了"未移植"的结论。

**而且结论方向正好相反**：

| 我上一轮说的 | 实际 |
|---|---|
| `meta` 未移植 → 那条判据"无可校验之物" | `meta` 是 `object?` → **有一个无类型出口、且缺校验** |

也就是说：不是"等它来了再说"，而是**现在就有洞**——`new object()` 或 `DateOnly` 这种值能构造出来，
直到写日志/回放才炸。而这正是 `C115` 早就记下的那半句。

### 三、账本怎么修

- **`C168` 重写**：从「`meta` 未移植」改成「`ToolResultEvent.Meta` 是 `object?`，append 侧缺
  「不可序列化即拒」的校验」；decision 里写明原判错在哪。
- **`C115` 加一条交叉引用**：结论不变、缺口不变，`C168` 只留作"补校验时要同时覆盖两个无类型出口"的提醒。
  **不新增缺口计数**（总数仍 201）——同源的两条不该算两次。

### 四、这是同一个毛病的第三次

1. §59：用例与实现犯同一个错（自造事件形状）→ 互相印证；
2. §66：只看类型声明不看用法 → 判 `scopeTarget` "结构不同"；
3. 本节：只看消息层不看事件层 → 判 `meta` "未移植"。

共同的形状是：**在一个"看起来该是这里"的地方看到了 absent，就当成"全仓 absent"。**
更硬的判据是：**先按名字全仓 grep，再判有无**——这次一条 `grep -rn "Meta" src/Dsh.Session/*.cs`
就能避免，而我在上一轮恰好没做这一步（只在 `Dsh.Ai` 里找了）。

### 五、状态

- 账本 **201 条**不变（`C168` 重写、`C115` 加引用），`check` 硬错误 0；
- 代码零改动；全仓 **3,131**、`dotnet build Dsh.slnx` 0 警告 0 错误。

---

## 72. 补上真缺口：不可序列化的载荷在源头被拒（`C115`/`C168`）

### 一、做了什么

新增 `JsonSerializable`（`Dsh.Session`，约 150 行）＋ 7 条用例；在 `ValidateEventData` 里给
**两个无类型出口**各加一处校验：

- `ToolResultEvent.Meta`（`object?`）——插在既有分支里；
- `UnknownSessionEvent.Data`（`object?`）——新增分支。

判据面：只接受 JSON 树能表达的值（`null`/`string`/`bool`/整数/有限浮点/`decimal`/列表/
字符串键字典），拒循环、拒日期系（`DateTime`/`DateTimeOffset`/`DateOnly`/`TimeOnly`/`TimeSpan`/`Guid`）、
拒委托、拒任意类实例、拒负零与非有限数、深度上限 64。

### 二、为什么**不用反射**遍历整条事件

本仓是 AOT + trim + 警告即错误。反射遍历会给裁剪分析器制造无法消解的告警；而且它会把
"哪些字段可能是任意类型"这件事**藏进运行时**——而出错时恰恰需要它是清单里写着的。
两个出口是**确定的**，显式写两处比"反射一切"更清楚，也更难悄悄退化。

### 三、一处必须说清的限制

`Dsh.Session` **不引用** `Dsh.Session.Format`（是后者引用前者）。所以 `SessionJsonValue`
在这个校验里**认不出来**：想在 `meta` 里带已解析的 JSON，调用方得用字典/列表/基本值表达。
这条写进了代码注释与 `C168` 的 decision，并**留在 `C115` 里继续记**。

### 四、账本

| | 之前 | 之后 |
|---|---|---|
| `C168` | `gap` | **`resolved`**（`test/Dsh.Session.Tests/JsonSerializableTests.cs`） |
| `C115` | `gap` | **`gap`**（附「已完成一半」：校验落了，**无损往返**那一半仍没做） |
| 总数 | 201（179 accepted / 22 gap） | **201（180 accepted / 21 gap）** |

**没有把 `C115` 一起关掉**：它还有另一半（`snapshotJsonValue` 的无损往返），
而本仓的具名 record 是值语义，"可变态脱钩"这半的必要性要单独论证。
**"校验补了"不等于"这条差异消了"。**

### 五、变异验证

| 改坏什么 | 预期 | 实际 |
|---|---|---|
| 不校验 `Meta` | Meta 相关四条红 | **4 红** |
| 放开日期/委托/深度上限 | 值判据那条红 | 1 红 |

均已恢复（`grep -c MUTATION` 为 0）。

### 六、状态

`Dsh.Session.Tests` **295 → 302**；全仓 **3,131 → 3,138**；
`dotnet build Dsh.slnx` 0 警告 0 错误。

---

## 73. gap 清单清理第一遍：三条"当时还没做"已经做完了

### 一、怎么判的（硬判据，不靠记忆）

对每条先**按名字找文件**，再对符号，最后看测试路径存不存在：

| 条目 | 当时的说法 | 现在的实情 |
|---|---|---|
| `C109` | "SessionStore 与事件词表留 B3.1b" | `SessionStore.cs` 1,011 行、`SessionEvents.cs`、`SessionRepair.cs`、`KnownSessionEventTypes.cs`、`ToolHistoryProjection.cs`、`SurfaceFold/SurfaceManager` **全部在位** |
| `C117` | "WeakMap 换成 `ISessionPublication` 接缝" | `SessionPublication.cs` 定义接口、`SessionStore.SessionEntry` 实现它、`Session` 只持有接口；全仓 8 处引用 |
| `C142` | "两个前置包与那座桥都还没移植" | `Dsh.Session.Format.Catalog` / `Dsh.Session.Json` / jsonl 本体**都已就位** |

三条都翻 `resolved`，并各自指到**真实存在**的测试文件（先 `test -f` 过一遍才写）。

### 二、故意**没**动 `C138`

它的标题里也提到"共同依赖是那座桥"，而桥现在有了——看起来也该结。但读它的 `what`：
四条 spec 各自的理由是"需要 `buildForkSeed` 与 `ToolResultPruner`"、"需要跨代目录"、
"本仓在构造期就拒了 -0 / 缺 seq / 数字 type"。**这些理由与桥无关**，标题只是当时顺带提了一句。

所以它仍是 `gap`，而且是**一条诚实的"还没做"**——不像上面三条那样是"已经做了但没记账"。
**标题不要当成判据，`what` 才是。**

### 三、账本

| | 之前 | 之后 |
|---|---|---|
| 已接受 / 真实缺口 / 已解决 | 178 / **21** / 2 | 178 / **18** / **5** |
| 总数 | 201 | 201（不变） |

**这两行是算出来的，不是推出来的**（`json.loads` 逐条计数）。之前我在 §72 里写过
"180 accepted / 21 gap"、本节初稿写过"183 accepted"——**两次都是我拿"总数加一"推的**，
而 `accepted` 与 `resolved` 是两个互斥状态，翻一条 `gap→resolved` 只该动后两个数。
**状态分布这类数字必须数，不能推。**

剩下的 18 条 gap 粗略分三类：
1. **设计上不做**（`C020` HMR、`C047`/`C059` `!!js`、`C067` 模块型配置、`C083` 文件读路径、`C119` typert）；
2. **还未到**（`C168` 已结；`C150`/`C151` 是需要特定注入点才能测的接受项）；
3. **还没做**（`C138` 四个 spec、`C143` catalog 两处、`C145` 竞态、`C057` 写回 simplify、`N013`）。

### 四、状态

代码零改动；账本 `check` 硬错误 0；全仓 **3,138**、0 警告 0 错误。

---

## 74. `C143` 第二半：做法定下来了（含依赖方向核查）

### 一、本条缺的两半，先分开

| 半 | 依赖 | 现在能不能做 |
|---|---|---|
| `imageOffloadProjection`（消息解释器表） | `dsh-compaction-image-offload`（**该包未移植**） | 不能 |
| `RestoreCurrent` 的活会话校验 | "JSON → SessionEvent"的桥（**已移植**） | **能** |

第二半当初不做的理由（"桥还没移植"）已经消失，所以它从"被阻塞"变成"待实现"。

### 二、上游做的到底是什么（避免又凭印象动手）

```ts
// catalog/src/generated.ts:32-36
restoreCurrent(artifact) {
  const restored = restoreReleasedV4Artifact(artifact, KNOWN_SESSION_EVENT_TYPES)
  validateInstalledCurrentSessionArtifact(restored)   // ← 只有这一句
  return restored
}
```

而它只做一件事（`current.ts:38-49`）：

```ts
Session.fromRestore(id, artifact.events, artifact.header, inherited, 'detached', projections)
```

**重建本身就是判据**——不额外写形状校验。这与本仓 `h2e` 里"`Session.FromRestore` 的返回值丢弃是刻意的"
完全一致。

### 三、依赖方向核查（这一条决定了做法）

| 检查 | 结果 |
|---|---|
| `Dsh.Session.Json` 引用谁 | `Dsh.Session` + `Dsh.Session.Format`（**不引 Catalog**） |
| `Dsh.Session.Persistence` 是否引 Catalog | **否** |
| 所以 `Catalog → Json` | **不成环，合法** |

### 四、做法

1. 给 `Dsh.Session.Format.Catalog` 加一条对 `Dsh.Session.Json` 的引用；
2. `RestoreCurrent` = 「还原 + 逐条解码成 `SessionEvent` + `Session.FromRestore(...)`（丢弃返回值）」；
3. `RestoreTransformedCurrent` **保持只还原**——上游就是这么分的（迁移产物只还原，当前格式才走活会话校验）。

**明确不做的捷径**：不借用 `StorageContract.ValidateStoredEvents`。它在 `Dsh.Session.Persistence`，
而"活会话校验"的语义是"用当前安装的 Session 重建一遍"，不是"再写一套形状校验"。
借用会让两条判据悄悄变成同一条。

### 五、状态

本轮**只记账不落码**（做法、依赖、边界都定了）。账本 `C143` 仍 `gap`，但 `decision` 里已含做法；
`check` 硬错误 0；全仓 **3,138**、0 警告 0 错误。

---

## 75. `C143` 第二半落码了——但**暂时不可观测**，这一点必须写明

### 一、改了什么

- `Dsh.Session.Format.Catalog` 加一条对 `Dsh.Session.Json` 的引用（依赖方向已在 §74 核过，不成环）；
- `RestoreCurrent` = 还原 + 逐条 `SessionEventReader.Decode` + `Session.FromRestore(...)`（丢弃返回值）；
- `RestoreTransformedCurrent` 保持只还原。

### 二、想给它做"有牙齿"的用例，两次都失败

要证明这半承重，需要一个「**格式层接受、活会话拒绝**」的产物。试了两条：

| 构造 | 结果 |
|---|---|
| 序号不从 0 起（`seq: 7`） | 格式层先拒：`released v2 row 0 has seq gap (expected 0, got 7)` |
| 消息 id 为空串 | 格式层先拒：`format v4 message requires a producer-owned source` |

**两层的判据在这几个维度上是重叠的**——格式解码器自己就查序号连续与消息来源。

### 三、变异证明它现在不承重

把 `RestoreCurrent` 换回 `RestoreTransformedCurrent`，catalog 的 **37 条用例全绿**。
也就是说：**在这套夹具下，这半校验删掉也没人会发现。**

### 四、怎么处理的（不粉饰）

1. **代码保留**：上游确实这么做，而 `Session.fromRestore` 的接纳性是"产物能不能被当前版本读回来"的
   唯一综合判据；删掉它等于主动放弃一条上游有的检查。
2. **用例只留能证明的那条**（好产物走 `Current` 不挂），并在**类注释里写明**
   "它证明不了没有这半校验也一样"；
3. **把"两层重叠"钉成一条可执行记录**（`seq gap` 那条），免得下一个人以为这里是空的；
4. **不写假绿**：没有把"格式层拒"伪装成"活会话拒"。

### 五、下一步（已具体）

要找真正的差集，先回答"**哪些约束只有活会话有**"：
表面折叠的跨事件约束（例如 `surfaceOp` 引用了**未来**的 seq）、继承切点与种子的关系、
消息投影的失败。这三样里任一造得出来，这半校验就有了牙齿。

### 六、状态

`Dsh.Session.Format.Catalog.Tests` **35 → 37**；全仓 **3,138 → 3,140**；
`dotnet build Dsh.slnx` 0 警告 0 错误；`C143` 仍 `gap`（第一半缺包，第二半已落但不可观测）。

---

## 76. `C143` 第二半：落码之后**回退**——这条缝在本仓接不上

### 一、发生了什么

§75 的改动落下去之后，**另一个包**每轮都红（不是偶发，3/3）：

```
JsonlGenerationCatalogTests.PublishesCanonicalReplacementsAndCurrentHeadersWhileRetainingExactV2Bytes
SessionFormatUnsupportedMigrationException : message source kind "plugin:summary-fixture"
is not bridged (C153); refusing to read a half-understood row
```

### 二、这不是"某条用例写错了"，是结构性的

| | 上游 | 本仓 |
|---|---|---|
| `artifact.events` 的静态类型 | **`SessionEvent[]`**（`current.ts` 里写 `artifact.events as SessionEvent[]`，等于不用转） | **JSON 行**（`SessionFormatEvent`） |
| `Session.fromRestore(...)` 拿到什么 | 已经是事件对象 | 必须先逐条**过桥**解码 |
| 桥的规则 | 不存在这一层 | 对未知 `source.kind` **拒**（`C153`，刻意的） |

同一个函数，在两侧的输入不是同一种东西。上游那条校验**不需要**额外的解码能力；
本仓做它，就必须依赖一座**带拒绝规则的桥**——于是"读旧日志"凭空多出一个失败面。

**所以回退**：`RestoreCurrent` 恢复成与 `RestoreTransformedCurrent` 同实现，
`Catalog → Json` 的那条引用撤销（`git` 不可用，csproj 是**手工重建**的——见下）。

### 三、我在这一轮犯的两个错（都记下来）

1. **§74/§75 的判断错了**：我说"上游 `restoreCurrent` 只做一件事，本仓三块都在，所以能落"。
   漏掉的是**两侧 `events` 的类型不同**——这一条决定了"能不能落"。判据又一次停留在"名字对得上"。
2. **手工改 csproj 时把文件写坏了**：一次 `replace` 之后出现重复片段，`MSB4025` 报错，
   而**这个仓没有 git**（`fatal: not a git repository`），没有版本可回退。
   我是按报错逐个补回来的（重新写 csproj + 让编译器指出缺的引用）。
   **教训：在没有 VCS 的仓里，改 csproj 前先 `cp` 一份备份。**

### 四、状态（实测，不推算）

| | |
|---|---|
| 全仓 | **22 工程 / 3,139 通过 / 0 失败 / 0 跳过** |
| `Dsh.Session.Persistence.Jsonl.Tests` | **372 / 372** |
| `Dsh.Session.Format.Catalog.Tests` | **37 / 37** |
| `dotnet build Dsh.slnx` | 0 警告 0 错误 |

§75 里我写的"3,140"也是错的（那是把两次改动逐次加出来的）。**这一轮的数字来自完整实测**。

### 五、`C143` 的前置条件（写清，不再凭感觉落码）

要真正对齐，先要有下面任一条：
1. 桥能**无损表示**未知 `source.kind`（即 `C153` 的拒绝变成"带原文的透传"）；
2. 给 catalog 一条**不经过桥**的"行 → 事件"通道。

在那之前，这半校验落地只会让"读旧日志"多一个失败面。

---

## 77. `C145`：竞态按类型修掉（并发字典），但不标 resolved

### 一、改了什么

`ReflectService._store`：`Dictionary<object, ServiceImpl>` → **`ConcurrentDictionary<object, ServiceImpl>`**（同样带 `ReferenceEqualityComparer`）。

两处 `_store.Remove(key)` 改成 `TryRemove(key, out _)`——`ConcurrentDictionary` 对 `IDictionary` 是**显式实现**，
`Remove` 会解析到 `CollectionExtensions.Remove(IDictionary, key, out value)` 而编译不过（`CS7036`）。

### 二、为什么这样修（而不是加锁）

竞态的形状是：`Fiber.UpdateState`（`Fiber.cs:624`）遍历 `SnapshotStore()` 时，
另一条状态的 `UpdateState` 正在 `Provide` / `WithdrawAsync` 里增删同一张表。

- **加锁**要回答"锁的边界在哪、会不会在锁内回调到别的 fiber"——那是 `B0` 核心的语义问题；
- **换并发集合**不动任何调用方语义：这里每个操作只碰一个键，从来不需要"读-改-写"序列的原子性。
  `ConcurrentDictionary.Values` 返回**某一刻的快照**，遍历它不会看到撕裂的桶数组。

### 三、为什么不标 `resolved`

这条的判据是"并发下不炸、不挂"，而本仓**没有稳定复现**（原记录就写着"复现不稳定"）。
现在的保证是**类型层面的**，不是"跑绿了所以好了"。这两件事不能混。

要真正关掉它，需要一个**确定性复现**：在 `SnapshotStore` 与 `Provide` 之间插同步点，
让两条 `UpdateState` 必然交错。那是一件独立的事，不该用"多跑几轮"代替。

### 四、验证（能做的都做了）

| 项 | 结果 |
|---|---|
| `Dsh.Cordis.Tests` | **52 / 52** |
| `Dsh.Llm.Tests`（`C145` 记录里挂住的那个） | **96 / 96**，0.325s |
| `Dsh.Session.Tests` | **302 / 302** |
| `dotnet build Dsh.slnx` | 0 警告 0 错误 |

**这些绿说明"没弄坏"，不说明"竞态消失了"。**

---

## 78. `N013` 复核：自评"只差组合"不成立，规模被低估

### 一、原文怎么说的

> 「待会话格式目录到位后，按上游原样组合即可（**三个组件都已就绪**）」

会话格式目录**确实到位了**（今天刚核过）。但"组合即可"是错的。

### 二、按名字全仓核（`grep -rl --include=*.cs`）

上游 `normalizeSessionSnapshots` 是**五段流水线**：

```
hasSessionFormatVersion
  → prepareSessionSnapshotFixtureForComparison        （要整条 v0→v4 链）
  → normalizeSessionFormatMetadata
  → redactSessionSnapshotIds
  → projectSessionSnapshot(scrubSessionSnapshot(normalizeSessionLog(...)))
```

本仓的实际情况：

| 段 | 本仓 |
|---|---|
| `hasSessionFormatVersion` | **零文件** |
| `prepareSessionSnapshotFixtureForComparison` | 只在注释里出现（`SessionNormalizer.cs:20`，不是实现） |
| `normalizeSessionFormatMetadata` | **零文件** |
| `redactSessionSnapshotIds` | 只在注释里出现（`SessionNormalizer.cs:24`） |
| `projectSessionSnapshot` | **零文件** |

也就是说：**五段里三段完全不存在，另两段只是被注释提到过。**

### 三、结论

- **缺口仍然真实**（原来那句"缺失即编译期失败、不提供空壳"的判断是对的）；
- 但**规模被低估**：这不是"一行组合"，而是"再写三段 + 接一条五段流水线"；
- 这是同一族的错：**把"我要的那几块好像都有"当成"只差组合"**。
  今天已经是第四次（§66 只看类型、§71 只看消息层、§76 只看名字、本节只看"组件在不在"）。

**共同的判据应该写成一句：先数阶段，再数每一段在哪。** 数完再估工作量。

### 四、状态

账本 `N013` 仍 `gap`，decision 里附了这次复核（含零文件/仅注释的清单）；
`check` 硬错误 0；代码零改动；全仓 **3,139 通过**、0 警告 0 错误。

---

## 79. §78 的复核本身错了：按上游名字 grep 得出的"零文件"不算数

### 一、错在哪

§78 我用 `grep -rl "normalizeSessionFormatMetadata" --include=*.cs` 得到"零文件"，于是断言
"五段里三段完全不存在"。

**这是 C# 移植里的经典误判**：上游是 `camelCase`，本仓是 `PascalCase`；而且有一半的段落在本仓是**私有方法**。
换一种查法（忽略大小写、按词形、也查私有）之后：

| 段 | 本仓实际 |
|---|---|
| `hasSessionFormatVersion` | ❌ 无等价物（唯一真缺的一段） |
| `prepareSessionSnapshotFixtureForComparison` | ❌ 只在注释里（`SessionNormalizer.cs:20`） |
| `normalizeSessionFormatMetadata` | ✅ `NormalizeSessionFormatMetadata`（`:254`） |
| `redactSessionSnapshotIds` | ✅ `RedactSessionSnapshotIds`（`SessionIdentityRedactor.cs:51`） |
| `projectSessionSnapshot` | ✅ `ProjectSessionSnapshot`（`:647`，私有）+ `ScrubSessionSnapshot` + `NormalizeSessionLog` |

**五段里三段在位**（不是零）。

### 二、真正的新发现（也是这条缺口的真阻力）

`Dsh.TestSupport` **没有任何 ProjectReference**（`grep -c ProjectReference` = **0**）。它是一层**纯文本处理**：
输入字符串、输出字符串，不认识任何会话模型。

而 `prepareSessionSnapshotFixtureForComparison` 要**整条 v0→v4 迁移链**——那就必须给这层加
`Dsh.Session.Json` + `Dsh.Session.Format.Catalog` + `Dsh.Session` 三条引用。

**这会改变这一层的性质**：从"纯文本"变成"认识会话模型"。这才是该拍板的地方，
而不是"再写三段"。要不要让测试支撑层依赖产品代码，是一个有代价的决定（构建图、编译时间、循环风险），
不该在"顺手实现"里悄悄做掉。

### 三、这一轮的教训（第五次，但这次是方法问题）

前四次（§66/§71/§76/§78）错在"用一个便宜的观察代替调查"；
这一次错得更具体：**用上游的命名去 grep 移植后的代码**。移植仓里名字必然变，
`grep -rl "camelCaseName"` 的"零命中"**不能推出"不存在"**。

**改判据**：
1. 先按**词形**（忽略大小写、去分隔符）grep；
2. 再按**行为**找（这个方法该干什么，产物长什么样）；
3. 最后才看文件名/类型名。

### 四、状态

账本 `N013` 仍 `gap`，decision 里附了两次复核（§78 的错误结论与 §79 的更正）；
代码零改动；`check` 硬错误 0；全仓 **3,139 通过**、0 警告 0 错误。

---

## 80. `N013` 的边界决定：不污染纯文本层

### 一、决定

`Dsh.TestSupport` **保持零 ProjectReference**。组合放进新的测试支撑工程
`test/Dsh.TestSupport.SessionSnapshot/`，它引用 `Dsh.TestSupport` + `Dsh.Session.Json` +
`Dsh.Session.Format.Catalog` + `Dsh.Session`。

**理由**：`Dsh.TestSupport` 守住"纯文本进、纯文本出"已经很久。一旦让它认识会话模型，
**所有引用它的测试工程都会被动获得三条产品依赖**（构建图与失败面一起变大）；
多一个工程只多一行 slnx，而且依赖方向是单向的：新工程 → 纯文本层，不是反过来。

### 二、已核实的实现骨架（下一轮直接照做，不再重新调查）

1. **`hasSessionFormatVersion`**：取首个非空行（按 `\r?\n` 切），必须是 JSON 对象且 `type == "session"`，
   否则抛 `session snapshot must start with a session header`；返回该对象**是否含 `version` 键**。
2. **`prepareSessionSnapshotFixtureForComparison`**：首行当 header、其余当行 →
   `Catalog.CreateRestore(header, new SessionFormatRestoreOptions(Strict, <迁移到当前>))` →
   逐行 `DecodeRow` → `Finish()`；再用 `Catalog.EncodeCurrentHeader(header, inheritedCount)`
   与 `Catalog.EncodeCurrentEvent(evt)` 把产物**编回 JSON 行**
   （这两个 API 已确认在 `SessionFormatCatalog.cs:186 / 205`）。
3. **`normalizeSessionSnapshots`**：五段照上游顺序——
   有 `version` 先跑 ②；再 `NormalizeSessionFormatMetadata`（可带 `sourceVersion`）；
   整批 `RedactSessionSnapshotIds`；最后逐条
   `ProjectSessionSnapshot(ScrubSessionSnapshot(NormalizeSessionLog(log, ctx, options)))`。
   后三段的 C# 实现**都已在位**（§79 核过）。

### 三、唯一未确认的一处（下一轮第一步）

把 **JSON 文本**解析成 `SessionJsonValue` 的**产品入口**叫什么？
`CatalogFixture` 里用的是测试侧的 `J`（`SessionJsonValue` 的快照构造），
产品侧应有对应的解析器（`Dsh.Session.Json` 那一层）。定下它，剩下的就是照骨架写。

**不猜**：这一处正是"名字 vs 行为"的老坑，先查再写。

### 四、状态

代码零改动（这一轮只做决定与骨架核实）；账本 `N013` 仍 `gap`，decision 含决定与骨架；
`check` 硬错误 0；全仓 **3,139 通过**、0 警告 0 错误。

---

## 81. `N013` 落码：新工程 + 三段实现（两段有判据）

### 一、建了什么

新工程 `test/Dsh.TestSupport.SessionSnapshot/`（已入 `Dsh.slnx`），引用
`Dsh.TestSupport` + `Dsh.Session` + `Dsh.Session.Format` + `Dsh.Session.Format.Catalog` + `Dsh.Session.Json`。
**`Dsh.TestSupport` 仍是零 ProjectReference**——§80 的边界保住了。

`SessionSnapshotComparison` 三个方法：`HasSessionFormatVersion` / `PrepareForComparison` /
`NormalizeSessionSnapshots`。文本层那三段（`NormalizeSessionFormatMetadata`、`RedactSessionSnapshotIds`、
`NormalizeSessionLog`/`NormalizeSessionSnapshot`）**只被串联，没有重写**。

### 二、实现上踩到的四件事（都是名字/形状问题）

| 事 | 结论 |
|---|---|
| JSON 解析入口 | `SessionJsonText.Parse(string)`（在 `Dsh.Session.Format`，**不在** `Dsh.Session.Json`） |
| JSON 写出 | `SessionJsonText.Render(SessionJsonValue)` |
| 字符串节点类型 | **`SessionJsonString`**（不是 STJ 的 `JsonString`） |
| 文本层命名空间 | `Dsh.TestSupport.Normalization`（不是 `Dsh.TestSupport`） |

又一次印证 §79 的判据：**按行为找，不按记忆猜名字。**

### 三、判据（3 条，全绿）

1. **头部"带不带 `version` 键"**——不是"值是不是当前版本"。v0 的日志也带键，用值判会把它当成不需要迁移；
2. **首行不是会话头时抛**——不是当 `false`。"版本未知"与"根本不是会话日志"是两种事；
3. **当前代日志"解码→编码"往返**：仍是 v4 头 + 一条 `turn/start`、序号 0。

### 四、明确没做到的

`NormalizeSessionSnapshots`（第三段）**已实现但没有用例**：它需要 `NormalizeContext` 与
"同一会话的两份快照"，属于另一批。先测能确定性判定的两段，比写一条"跑得过但证明不了什么"的用例好。

**所以 `N013` 仍 `gap`**：缺的不是"函数在不在"，而是"整条流水线在真实夹具上等价"。

### 五、状态

`Dsh.TestSupport.SessionSnapshot` **3 条**；全仓 **3,139 → 3,142**（新增一个工程）；
`dotnet build Dsh.slnx` 0 警告 0 错误；账本 `check` 硬错误 0，`N013` 仍 `gap`。

---

## 82. `N013` 第三段：两条判据，一条立住、一条被自己的错误前提打回

### 一、我第一版写错了什么

我按"两份只差会话 id 的日志，规范化之后必须相等"写了用例。**实测不等**——
失败信息里第一条的头部是 `{"type":"session","id":"{{session:1}}","createdAt":0,"cwd":"{{cwd}}",...}`，
第二条的实际内容被输出截断**没有看到**，只看到 `Assert.Equal` 报"Values differ"。

**所以我当时能确定的只有"不等"，不能确定"第二条是 `{{session:2}}`"。**
不过从 `RedactSessionSnapshotIds` 的语义可以推：它给每个**不同的** id 分配**不同的**稳定占位符，
不是把所有 id 抹成同一个。这与"只差 id 就该相等"正好相反——我把自己的期望当成了流水线的承诺。

（这一条要在文档里写清"看到了什么、推出来什么"，因为上一句我差点写成两份实际内容都贴出来。）

### 二、改成了真承诺

| 判据 | 结论 |
|---|---|
| 同一个 id 在**不同日志**里 → **同一个**占位符 | ✅ 立住（`SameIdInTwoLogsGetsTheSameToken`） |
| 不同 id → 不同占位符（所以两份日志**不会**相等） | 记在用例注释里，防止下一个人再写一遍同样的错前提 |

### 三、还发现一件没查清的事（记为跳过，不删）

单条日志走**完整**流水线时，`NormalizeSessionLog` 抛
`SessionLogFixtureException: session snapshot must start with a session header`；
而**同一条日志在两元素批次里却能正常规范化**。

两者只差**批次长度**——说明问题在"单条路径"上，不在日志本身。已写成 `Assert.Skip` 并附原因：
下一步要查 `RedactSessionSnapshotIds` 对单元素的处理（它是不是返回了一个"没有头部"的东西）。

**跳过是可见的**（本工程 `4 通过 / 1 跳过`），不是静默放过。

### 四、状态

- `Dsh.TestSupport.SessionSnapshot`：**5 条**（4 通过 / 1 跳过）；
- 全仓：**3,143 通过 / 1 跳过**（由 3,142 的实测基数 + 本工程增量推得，**未重跑全仓**）；
- `dotnet build Dsh.slnx` 0 警告 0 错误；`N013` 仍 `gap`。

---

## 83. 上一节的原因又说错了：不是"批次长度"，是"id 形状"

### 一、更正

§82 我把"单条日志抛 `must start with a session header`"归因为**批次长度**。一句话就能试掉：

| 输入 | 结果 |
|---|---|
| 单条日志，id = `"s"` | ❌ 抛 `must start with a session header` |
| 单条日志，id = `"11111111-1111-4111-8111-111111111111"`（UUID 形状） | ✅ 正常规范化 |

**所以是 id 的形状**，与批次元素个数无关。§82 的"两者只差批次长度"是错的——那次的两条用例
**同时**换了两个变量（id 形状与批次长度），我把功劳全记在了批次上。

**教训**：一次只改一个变量。两个用例同时改了两处时，"结果不同"不能归因给其中任一处。

### 二、顺带记一个观察（不是产品问题）

非 UUID 形状的 id 会以 `session snapshot must start with a session header` 失败——
**错的是 id，报的却是头部**。这条错误信息会误导排查（我就在这上面绕了一节）。
它属于纯文本层的既有行为，不在本次改动范围内，先记在这里，不顺手改。

### 三、状态

`Dsh.TestSupport.SessionSnapshot`：**5 条全绿**（跳过已转成真判据）；
全仓 **3,144 通过 / 0 跳过**（3,143 + 1，跳过转为通过）；
`dotnet build Dsh.slnx` 0 警告 0 错误；`N013` 仍 `gap`（跨代等价那条还没有）。

---

## 84. 跨代等价的夹具：上游那对**不能用**，必须自己造

### 一、本来想抄现成的

上游 `test-support/session-snapshot/tests/fixtures/record-suite/rec-pin/` 里有
`session.v3.jsonl` 与 `session.jsonl`，看起来正是"同一会话的两代"。

打开一看**不是**：

| | `session.v3.jsonl` | `session.jsonl` |
|---|---|---|
| 行数 | **5** | **2** |
| 头部 | `"version":3`，`cwd:"{{cwd}}"` | **无** `version`，`cwd:"/var/folders/…"` |
| 内容 | 含 `turn/start`、`step/start`、`system/message` | 只有 `request/header` 一条 |

两点都不合用途：

1. **它们已是规范化后的产物**（`{{session:1}}`、`{{cwd}}`、`{{message:1}}` 都是 token），
   而我要的是**原始**日志（规范化是流水线自己的活）；
2. **行数与内容都不同**——它们是**两次不同跑次**的快照，不是"同一份会话的 v3 与 v4"。

### 二、所以结论是

跨代等价那条判据**必须自己造一对**：一份 v3（或 v2）原始日志 + 一份**手写的** v4 等价物，
然后断言 `NormalizeSessionSnapshots([old, new])` 两条相等。

**手写 v4 等价物是这件事的风险点**（不是"跑一遍迁移再比"——那是循环论证：
迁移的产物当然等于迁移的产物）。要绕开它，得从 `V2ToV3`/`V3ToV4` 的**单行迁移用例**里挑一条
"输入 + 期望输出"都写明的样例，把它们拼成一对——那是下一轮的具体做法。

### 三、顺带确认的一件事

上游夹具里的 token 词汇（`{{session:1}}` / `{{cwd}}` / `{{message:1}}` / `{{system}}` / `{{tools}}`）
与本仓 `NormalizationTokens` **一致**——这条是统一词汇表的前提，值得记一笔。

### 四、状态

代码零改动；`Dsh.TestSupport.SessionSnapshot` **5 / 5**；
全仓 **3,144 通过 / 0 跳过**（未重跑，沿用上一轮实测）；`N013` 仍 `gap`。

---

## 85. 实测暴露两个报数问题：glob 漏了新工程；总数与旧记录差 13

### 一、glob 漏了新工程

我的串行脚本用的是 `test/*/*.Tests.csproj`，而新工程叫
`test/Dsh.TestSupport.SessionSnapshot/Dsh.TestSupport.SessionSnapshot.csproj`——**名字里没有 `.Tests`**。
于是它**从来没被全仓汇总到**。

这不是小事：**汇总口径漏一个工程，而那个工程的 5 条恰好全绿时，没人会发现。**
要么改名成 `.Tests`，要么把 glob 改成 `test/*/*.csproj`。我倾向**后者**（名字不该为了脚本而改）。

### 二、总数与旧记录差 13，且我解释不了

| 来源 | 工程数 | 通过 |
|---|---|---|
| §76 那次实测（改动前） | 22 | **3,139** |
| 本次实测（改动后） | 22 | **3,126** |
| 差 | 0 | **−13**，**0 失败、0 跳过** |

中间我做过的事：`ReflectService._store` 换并发字典（§77）、C143 落码又回退（§76）、
新增 `Dsh.TestSupport.SessionSnapshot`（§81–§83，**不在 glob 内**）。

**没有失败、没有跳过，总数却少了 13**——这意味着：
① 某个工程现在报的条数比之前少（用例被删/被合并），或
② 我之前那次 3,139 本身就是错的（又一次推算混进了实测）。

**我没查清是哪一种，所以不改验收表里的数字**——把差异留在这里，比换成一个我解释不了的数好。
下一步：对每个工程与 §76 的记录逐项比条数（`--strict` 式的逐工程清单），找出少的那 13 条是谁。

### 三、结论

- 本轮**不动验收表的数字**（3,144 与 3,126 都不写进去，等查清）；
- 已知的错误：glob 漏 `.Tests` 之外的工程名——**这条先修**，否则以后每次汇总都可能少一个工程；
- `Dsh.TestSupport.SessionSnapshot` **5 / 5**（单独实测）。

---

## 86. 数字终于可信了：逐工程基线落盘（`11-test-baseline.md`）

### 一、修 glob 之后发生了什么

把汇总 glob 从 `test/*/*.Tests.csproj` 改成 **`test/*/*.csproj`**，多扫到两个工程：

| 工程 | 是否测试工程 |
|---|---|
| `Dsh.TestSupport.SessionSnapshot`（新，5 条） | 是 |
| `Dsh.TestSupport`（纯文本层，无 `已通过!` 行） | **否** |

于是"22 工程 / 3,126"与"24 项 / 3,144"这两个数的差别里，**5 条来自新工程**，剩下 13 条
来自"某一轮某个工程没被扫到或没报出汇总行"——**具体是哪一轮、哪个工程，我没有留记录，无法复原**。

### 二、不再追那个 13，改为让以后能追

把这一轮的**逐工程条数**写成文件 `porting/11-test-baseline.md`（编号避开已有的 `04-layers-and-seams.md`）。
它记录的是一条**可比对的基线**：

```
23 个测试工程，3,144 通过 / 0 跳过 / 0 失败
```

以后再跑，只需与这张表逐行比——**少一条都会显形**。这比继续追一个没有历史记录可对的差额有用得多。

### 三、这一族（报数）今天总共踩了四次

1. §72 写完 `180 accepted`（推的）；
2. §75 写 `3,140`（逐次相加）；
3. §82 写 `3,143`（基数 + 增量，未重跑）；
4. §85 发现汇总 glob **漏掉整个工程**。

**四次都不是"算错一次"，而是"用便宜的推断代替一次实测"。** 现在有了基线文件，
推断这条路至少在"总数"这个维度上被堵住了。

### 四、状态

- 全仓：**23 个测试工程 / 3,144 通过 / 0 跳过 / 0 失败**（逐工程串行实测，基线已落盘）；
- `dotnet build Dsh.slnx` 0 警告 0 错误；
- 账本 **201**（178 accepted / 18 gap / 5 resolved），`N013` 仍 `gap`。

---

## 87. 跨代等价没做成：v3→v4 迁移要"显式历史子会话事实"

### 一、做了什么

写了一条最小跨代对：同一会话的 v3 与 v4 两条日志（事件用 `turn/start`，两侧同形），
断言规范化之后相等。

### 二、结果：迁移直接拒收

```
SessionFormatUnsupportedMigrationException : V3 catalog migration requires explicit historical
child facts, including an empty array for a parent without children
    at CompiledSessionFormatChain.CreateStream(...)
```

**这不是用例写错，是组合层的实现缺口**：v3→v4 的迁移需要调用方**显式**提供历史子会话事实
（连"这个父会话没有子会话"也必须显式给一个空数组），而我的 `PrepareForComparison` 只给了
header + 事件行，没有这一层。

### 三、为什么必须显式（而不是"默认没有"）

"没有子会话"与"不知道有没有子会话"是两件事。迁移要把子会话的**目录事实**焊进产物
（`gather-h2o` 那一批做的正是这件事），默认空数组会让"其实有子会话但没告诉我"的情况
**静默迁移出一个错的产物**。上游把它做成必填，是在防这个。

### 四、怎么处理的

用例改成 `Assert.Skip` 并附原因（本工程现在 **5 通过 / 1 跳过**）。
**不删**：它是这一缺口的可执行记录；删了之后下一个人还会再写一遍同样的调用。

### 五、下一步（明确）

要让 `PrepareForComparison` 支持跨代，得把**子会话事实**传进去：
`Dsh.Session.Format.Catalog` 里有 `HistoricalAndChildrenCatalogs`（`h2o` 那批落的），
组合层要照它的形状把"这个父会话有哪些子会话"喂给迁移上下文。
在那之前，**`N013` 只能处理"已经是当前代"的日志**——这一点必须写进账本，不能算"已实现"。

### 六、状态

`Dsh.TestSupport.SessionSnapshot`：**6 条**（5 通过 / 1 跳过）；
全仓基线文件 `11-test-baseline.md` 需在下一轮重跑后更新（本次未重跑全仓）；
`N013` 仍 `gap`，且**缺口的形状变了**：不是"函数没写"，是"迁移那一段需要子会话事实"。

---

## 88. `N013` 结账：跨代等价立住了——但"承重"那句我**没有**变异证据

### 一、补上的最后一块

给 `PrepareForComparison` 加 `children` 参数，**`null` = 显式声明"没有子会话"**
（`ChildrenCatalog.Create([])`），而不是"不知道"。上游把 `[]` 与"没传"当两件事：
前者能写一条空的 `subagent/catalog`，后者只能拒。

于是那条跳过的用例转成真判据：**同一会话的 v3 与 v4 两条日志，规范化之后逐字节相等**。
工程 **6 / 6 全绿**，`N013` 与相关差异一并翻 `resolved`。

### 二、我声称"这证明迁移段承重"——但变异没编译过

按规矩该用变异验证这句话：把 `PrepareForComparison` 改成 `return rawLog;`（不迁移），
看那条用例是否红。

**结果：编译失败（2 个错误）**——`return` 之后是不可达代码，在"警告即错误"下我把 pragma 放错了位置。
而 `--no-build` 跑的是**上一次的二进制**，于是输出仍是"6 绿"。

**所以那句话目前没有证据。** 我在账本里已把它写成"这条判据的意义：……"
而不是"已证明：……"，但这一段必须再补一次干净的变异，否则下一个人会以为验过了。

### 三、为什么会漏

`--no-build` + 编译失败 = 静默跑旧二进制。这条在 `h2h` 那一批就吃过（记过"先确认编译 error 计数 0 再跑测试"），
今天又踩了一次：**我看的是 `grep -c " error "` 的输出（2），却没有停下**，直接读了下一行的测试结果。

**规矩应该写成两句**：① 编译 0 错误才跑；② **变异跑完后要确认"这次跑的是新编译的二进制"**
（最省事的办法：不带 `--no-build`）。

### 四、状态

- `Dsh.TestSupport.SessionSnapshot`：**6 条全绿**（无跳过）；
- 全仓：**3,144 → 3,145**（本工程 +1，其余未重跑；基线文件待下次全仓跑时更新）；
- `dotnet build Dsh.slnx` 0 警告 0 错误；
- 账本：**201 条，`N013` 已 `resolved`**（178 accepted / 17 gap / 6 resolved）。

---

## 89. 撤回 `N013` 的 resolved：那条判据被变异打穿了

### 一、做了那次"干净的变异"

上一轮我承认"迁移段承重"没有证据。这次补上，做法吸取教训：

- 改的是**调用点**（`PrepareForComparison(rawLog)` → `rawLog`），不在函数体里造不可达代码；
- **不带 `--no-build`**，先看到 `error = 0`，再读结果。

```
0 errors
已通过! - 失败: 0，通过: 6，已跳过: 0   ← 变异之后仍然全绿
```

**结论：把迁移整段去掉，那条"跨代等价"用例照样过。**

### 二、为什么它能过

我挑的那对夹具是 `turn/start`——**两代同形**的事件。而 `NormalizeSessionFormatMetadata` 本来就会抹掉 `version` 键。
于是"v3 日志"与"v4 日志"在不迁移的情况下也已经完全一致。

**这条用例只证明了"版本键被抹掉"，一点也没证明"迁移段有用"。**

这是"**夹具的哑参数**"那一族的又一例：选了一个**不会输**的样例，于是判据永远绿。
（记忆里那条"上游 RLE 夹具 `blockSize` 恰好是 1"是同一个形状。）

### 三、所以状态退回 `gap`

`N013` 从 `resolved` 退回 **`gap`**，理由写进 decision：三段的函数都在、当前代日志能过，
**但"跨代等价"这一条没有判据**。

**这一步比保住一个 `resolved` 重要**：账本里一个没有牙齿的 `resolved`，会让后来的人
以为"这条已经验过了"，从而不再去看它。

### 四、要造出有牙齿的对

必须选**两代形状确实不同**的事件：

- v3 的 `surfaceOp.start/end` → v4 的 `startSeq/endSeq`；
- 或 v3 的 `tool/code-dispatch*` 改名；
- 或插件消息来源在 v4 降级成 `runtime-context` / `ptc-mode`。

任选一类，"不迁移"就必然让两份日志**不等**，判据才有牙齿。

### 五、状态

- `Dsh.TestSupport.SessionSnapshot`：**6 条全绿**（但其中跨代那条**判据无效**，已在用例注释外记于此）；
- 账本 **201**：178 accepted / **18 gap** / **5 resolved**（`N013` 退回）；
- `dotnet build` 0 警告 0 错误。

---

## 90. 造"有牙齿"的跨代对：卡在夹具构造器上

### 一、想用的样例

`CanonicalTests` 里那条 `surfaceOp` 的期望是现成的：

```json
{"surfaceOp":{"op":"replace","startSeq":5,"endSeq":5},"sourceEventSeqs":[5],"data":{"source":{"kind":"ptc-mode"}}}
```

它对应的 v3 输入是 `{"surfaceOp":{"op":"replace","start":2,"end":3}}` 这一族——
**两代形状确实不同**，正是要的样例。

### 二、为什么不能直接搬

那条用例的输入不是字面 JSON，而是用 **`V4` 构造器**拼出来的：

```csharp
private static SessionJsonValue User(SessionJsonValue source, string id = "context") => V4.Obj(...)
private static SessionFormatEvent[] Source() => [ V4.Row("turn/start", ...), ... ]
private static SessionFormatArtifact Migrated() => V4.Restore(V4.Timed(Source()), Header)
```

`V4` 那一套在 `Dsh.Session.Format.V3ToV4.Tests` 工程里，**第三方工程引用不到**；
而它自己又依赖 v3 消息来源的若干形状约束（`source.kind` 必须属于 v3 的词表）。

### 三、三条可行路径（按代价排）

| 路径 | 代价 | 风险 |
|---|---|---|
| A. 把 `V4Fixture` 提到 `Dsh.TestSupport.SessionSnapshot`（共享） | 中等：挪文件 + 改两处引用 | 改测试工程依赖图，可能触动 V3ToV4 的 `InternalsVisibleTo` |
| B. 在组合层手写一条 v3 `user/message` 行（带 `surfaceOp.start/end`）与它的 v4 孪生 | 小 | v3 的 `source.kind` 词表要试，可能几轮才成 |
| C. 复用 `JsonlGenerationCatalogTests` 里那套"真产物"夹具 | 大 | 那个工程的夹具是产品级的，不适合搬进测试支撑层 |

**我倾向 B**：只有两行 JSON、失败信息会直接说形状哪里不对；A 是"为了一个夹具动依赖图"，
在这个仓里（没有 git）风险偏大。

### 四、这一轮的诚实结论

`N013` 仍是 `gap`，**跨代那条判据依然没有牙齿**。这一轮**没能把它补上**，
但把"为什么补不上"从"没做"缩小成"卡在夹具构造器，且有两条可行路径"。

**不做"先结账再说"**：§89 刚因为这条退回过一次，不能在两轮内重复同一个动作。

### 五、状态

代码零改动（本轮只做了调查）；`Dsh.TestSupport.SessionSnapshot` **6 全绿**（跨代那条判据无效）；
账本 **201**：178 accepted / 18 gap / 5 resolved；`dotnet build` 0 警告 0 错误。

---

## 91. 手写那对：连试四次形状都错——**停下来，改成去读判据**

### 一、试了什么（四次都在猜 v3 的行形状）

| 尝试 | 报错 |
|---|---|
| 1. `surfaceOp` 放在 `data` 里 | `format v3 user/message at seq 1 requires a surfaceOp marker` |
| 2. 提到事件级 | `requires exact replace fields op/startSeq/endSeq` ← **v3 也用 `startSeq/endSeq`**，所谓"`start/end` → `startSeq/endSeq`"不是 v3→v4 的差异（我之前从 `"start":` 的 grep 里推的，那条命中的是 `shadowedRange`） |
| 3. 端点写 `1/1`（自身） | `replacement endpoints must reference earlier events` |
| 4. 端点改 `0/0` | `format v3 user/message at seq 1 content must be an array` ← 我的 `content` **就是**数组，说明 v3 里消息的嵌套位置不是我以为的那层 |

### 二、四次都在做同一件事：**猜形状**

每次报错都只告诉我"这一处不对"，我改一处再试。这在**每次尝试都要一轮**的节奏下是浪费；
而且我已经在这条线上（`N013`）因为"猜"错过三次（§79 名字、§82 前提、§89 夹具）。

**正确做法是把判据读出来**：`src/Dsh.Session.Format.V2ToV3/Payload.cs` 里的
`AssertV3Event` / `AssertSurfaceOperation`（报错信息就来自它们，行号 271/283/296/303）**写明了 v3 的形状**。
读它一次，胜过试它四次。

### 三、处理

- 把那条猜出来的用例**删掉**（它从未通过，留着只会让下一个人以为"这里有个坏用例"）；
- 工程回到 **6 全绿**；
- `N013` 仍 `gap`，跨代判据仍无牙齿——**这一点没有因为这一轮的尝试而改变**。

### 四、下一轮的第一步（定死）

打开 `src/Dsh.Session.Format.V2ToV3/Payload.cs` 的 `AssertV3Event`（271 行起），
把 **v3 `user/message` 的完整形状**抄下来（含 `content` 在哪一层、`surfaceOp` 允许哪些键），
再照抄写那两行 JSON。**不读就写，是这一轮已经证明无效的做法。**

### 五、状态

代码零改动（临时用例已删）；`Dsh.TestSupport.SessionSnapshot` **6 全绿**；
账本 **201**：178 accepted / 18 gap / 5 resolved；`dotnet build` 0 警告 0 错误。

---

## 92. 读了判据：v3 的 `surfaceOp` 与"start/end 在哪一代"都清楚了

### 一、从 `Payload.cs` 读到的（不是猜的）

| 事实 | 出处 |
|---|---|
| v3 的 `surfaceOp` 是**事件级**字段（`@event.Get("surfaceOp")`），不在 `data` 里 | `Payload.cs:280` |
| v3 的 replace 必须**恰好三个键** `op/startSeq/endSeq`，多一个少一个都拒 | `Payload.cs:290-297` |
| 端点必须**严格小于自身 seq**（不能引用自己） | `Payload.cs:299-303` |
| **`start/end` 是 v2 的形状**，v3 已经把名字换掉了（注释原话："v3 把 v2 的 `start/end` 改了名"） | `Payload.cs:294-295` |
| `data.message.content` 是 `tool/result` 那一支的判据（`content` 必须是**单块**数组） | `Payload.cs:649-651` |

**第 4 次报错 `content must be an array`** 落在 `AssertV3StructuralRow` / `AssertCanonicalPayload` 里，
而我只读到 `tool/result` 那一支——**`user/message` 那一支的块形状我没有读**。

### 二、这一轮学到的东西（比"再试一次"值钱）

1. **`surfaceOp` 的位置与键集现在是确定的**（事件级、三键、端点小于自身）——这三点我试了三次才对；
2. **`start/end` → `startSeq/endSeq` 是 v2→v3 的改名，不是 v3→v4**。这意味着有牙齿的那一对应该是
   **v2 vs v4**，而不是我一直在试的 v3 vs v4。§90 里"用 v3 的 `surfaceOp.start/end`"从根上就选错了代。

### 三、所以下一轮换个更省的路

不必再啃 `user/message` 的块形状：**挑一个 `content` 无关的事件**做那对夹具。v2→v3 的改名只发生在
`surfaceOp` 上，而 `surfaceOp` 只出现在表面事件上（`user/message`、`assistant/message` 等）……
也就是说躲不开消息体——那就**老老实实读 `AssertV3StructuralRow` 对 `user/message` 的那一支**，
或者干脆用 `tool/result`（它的 `content` 判据我已经读到了：**单块数组**）。

**后者是最省的一步**：`tool/result` 在 v2/v4 都有，`surfaceOp` 也带得上，`content` 的形状已知。

### 四、状态

代码零改动；`Dsh.TestSupport.SessionSnapshot` **6 全绿**；`N013` 仍 `gap`；
账本 **201**：178 accepted / 18 gap / 5 resolved；`dotnet build` 0 警告 0 错误。

---

## 93. 基线刷新到实测值（并给 `N013` 这条线画个句号）

### 一、基线

`11-test-baseline.md` 已按本轮实测重写：

```
23 个测试工程，3,145 通过 / 0 跳过 / 0 失败
```

文件里还写了三条**以后必须遵守的口径**：
1. glob 用 `test/*/*.csproj`（`*.Tests.csproj` 会漏工程，§85）；
2. 只认每个工程自己的汇总行；
3. **逐工程记**——只看合计发现不了"某个工程少了若干条"。

验收表的数字同步为 `3,145 / 3,145 / 0 / 0`。

### 二、`N013` 这条线先停在这里

从 §78 到现在共 8 节，状态始终 `gap`。这一轮**不再继续啃夹具**，理由是算过的：

- 造"有牙齿"的跨代对需要一对**两代形状确实不同**的日志；
- v3 vs v4 不行（§92：`start/end` 是 **v2** 的形状，v3 早已是 `startSeq/endSeq`）；
- v2 行的完整形状**没有可抄的现成夹具**（`V3ToV4` 的输入是 `V4` 构造器拼的，跨工程引用不到，§90），
  只能去读 `V1ToV2` 的判据——那是**又一轮"读判据"**。

**代价与收益**：这条判据能证明的只是"迁移段在测试支撑层是接通的"，而它**不改产品行为**；
把它换成一个精确的 `gap` 记录（含"该用 v2 vs v4""该用 `tool/result`""`surfaceOp` 三键事件级"三条结论）
是当前性价比最高的处理。

### 三、这条线真正的产出（不是那个 `gap`）

| 产出 | 值 |
|---|---|
| 组合层三段实现 + 6 条判据 | 有两段是真判据（版本键、非会话头抛错），一条**无牙齿**（跨代等价） |
| `ChildrenCatalog.Create([])` 的语义 | **`[]` = 声明"没有子会话"，不是"不知道"**——这条现在写在代码注释与账本里 |
| 三处"按名字 grep 推出不存在"的错 | §79/§90/§91，判据已改成"先词形、再行为、最后文件名" |
| 一处"没有牙齿的判据" | §89，靠变异发现，**已撤回 resolved** |

### 四、下一步（换主线）

`N013` 这条线到此为止。回到更有价值的两件：

1. **`C143` 前置**：桥能否无损表示未知 `source.kind`——它同时解开 `C153` 与 `C143`；
2. **三条 e2e 里剩下的两条**（打包 worker、teardown 装载）——它们比一条测试支撑层的判据更靠产品。

---

## 94. `C143` 前置论证：上游**不**拒未知 `source.kind`，本仓拒得比它狠

### 一、先查一件决定方向的事

在 `packages/core/session/src/*.ts` 里搜"未知 source kind"相关的拒绝逻辑（`unknown|reject|throw|known`
与 `source.kind|sourceKind` 的组合）：**零命中**。

也就是说：**上游的会话核心不把 `source.kind` 当闭集校验**。它把消息来源当作带 `kind` 判别字段的
**开放形状**——不认识的值照样留在数据里，由认识它的层（工具/UI）去解释。

### 二、本仓为什么拒（`C153`），以及代价是什么

本仓把 `MessageSource` 建模成**封闭的类层次**（`ToolMessageSource`、`UserMessageSource`……），
于是桥在"JSON → `SessionEvent`"时必须为每个 `kind` 找到具体类型；找不到就拒：
`message source kind "…" is not bridged (C153); refusing to read a half-understood row`。

**这个拒绝是有价值的**（宁可拒也不造一个"半懂的"对象），但它的**代价**在 `C143` 那里显形了：
`RestoreCurrent` 的活会话校验要把事件过桥，于是**任何带未知来源的会话都读不进来**——
而上游在同样的输入上会照常接受。

### 三、这不是"实现缺失"，是**比上游更严**

| | 上游 | 本仓 |
|---|---|---|
| 未知 `source.kind` | 留着（开放形状） | **拒**（封闭层次） |
| 后果 | 旧日志/插件日志能读回来 | 读不回来 |

**"更严"本身不是错**，但它必须被登记成差异、并且**只在读路径上**更严——
而现在的实现是读写两条路径共用同一个桥，于是"更严"也挡住了迁移与校验。

### 四、三个选项（按对上游的忠实度排）

| 选项 | 做法 | 代价 |
|---|---|---|
| **A** | 给桥加一条**不透明来源**（`OpaqueMessageSource(kind, rawJson)`），**只在读/校验路径**启用；写路径仍拒 | 中等：新增一个类型 + 桥的两条入口分开；**忠实于上游** |
| B | 彻底放开（未知 kind 一律变成不透明） | 小 | 写入侧也可能写出不懂的来源，违背"不写半懂" |
| C | 维持现状，`C143` 长期 `gap` | 零 | 旧日志读不回来 = 产品级缺陷 |

**推荐 A**：它把"更严"限制在真正需要严的那一侧（写），在读侧回到上游的语义。
这样 `C143` 的活会话校验才有对象可校——否则那条校验永远是"对空集合执行"。

### 五、为什么先论证再动手

A 要动 `MessageSource` 的类型图与桥的两条入口，而**这个仓没有 git**（今天手改 csproj 写坏过一次）。
一句"加个不透明来源"背后是：谁构造它、它怎么参与折叠（surface）、序列化时怎么写回、
不认识它的代码遇到它会怎样。**这些都得先写清再改**，否则就是把 `C153` 的严格换成另一处"半懂"。

### 六、状态

代码零改动（本轮只做论证与上游核对）；账本 `C143`/`C153` 待补交叉引用；
全仓 **3,145 通过 / 0 跳过 / 0 失败**（基线已刷新）；`dotnet build` 0 警告 0 错误。

---

## 95. 方案 A 的落码清单（先定位，再动手）

### 一、已定位

| 位置 | 现状 |
|---|---|
| `src/Dsh.Session.Json/MessageJson.cs:182` | **写侧**拒收：`message source kind "{source.Kind}" is not bridged (B3.1h1c/C153)` |
| `src/Dsh.Ai/Messages.cs:34-73` | `MessageSource` 封闭层次：`UserMessageSource` / `ModelMessageSource` / `ToolMessageSource` / `SystemPromptMessageSource` |

**写侧的拒收是对的，不动它**——方案 A 只加读侧。

### 二、还没定位的一处

之前跨包红时的报错是 `message source kind "plugin:summary-fixture" is not bridged (C153)`——
带 `plugin:` 前缀，与写侧那句（不带前缀）不是同一处。

**`grep "plugin:" src/Dsh.Session.Json/*.cs` 的结果是零命中**（本轮实测）。所以那个前缀不是这里的字面量，
而是**在别处拼出来的**（可能是 `kind + ":" + plugin` 这种构造，也可能在 `Dsh.Session.Format` 的迁移侧）。
**读侧位置仍未知**——下一轮第一步：`grep -rn "plugin:" src/ --include=*.cs`（全仓，不限 Json 层）。

### 三、落码清单（三步，每步单独绿）

1. **加类型**：`Dsh.Ai` 里加 `sealed record OpaqueMessageSource(string Kind, string RawJson) : MessageSource`
   —— `RawJson` 存**原样的来源对象**，因为它是唯一能"写完再读回来还一样"的表示；
2. **桥开读侧**：`SessionEventReader`（读）遇到未知 `kind` 时造 `OpaqueMessageSource`；
   `MessageJson`（写）**保持拒收**——写一个我们不懂的来源没有意义，写侧继续 fail-closed；
3. **判据**（两条，缺一不可）：
   - 未知 kind 的日志**能读回**（`RestoreCurrent`/迁移不再抛）；
   - **写侧仍然拒**（把同一条事件写回日志时必须抛）——否则方案 A 就退化成 B。

### 四、为什么写侧不能一起放开

`C153` 的价值在写侧：**不把半懂的东西写进磁盘**。读侧放开是因为"磁盘上已经有的东西必须能读"——
一个是我们**写出去的**（可以要求严），一个是别人/旧版本**已经写的**（必须能读）。
混淆这两侧，就会把"读旧日志"的宽容变成"写新日志"的随意。

### 五、风险（写在这里，等落码时逐条核对）

- `OpaqueMessageSource` 会不会参与 surface 折叠？——**不认识它的代码遇到它时的行为必须明确**（保留还是忽略）；
- 序列化时怎么写回：`RawJson` 是字符串还是已解析的 `SessionJsonValue`？后者更省，但 `Dsh.Ai` 不认识格式层类型；
- `RawJson` 里的内容**不做任何解释**，任何"顺手解析一下"的冲动都要压住。

### 六、状态

代码零改动；清单与风险已固化；全仓 **3,145 / 0 跳过 / 0 失败**；`dotnet build` 0 警告 0 错误。

---

## 96. 找到了读侧拒收点，而且这比"比上游更严"严重得多

### 一、位置

| 位置 | 作用 |
|---|---|
| `src/Dsh.Session.Json/MessageReader.cs:248` | **读侧**拒收：`message source kind "{kind}" is not bridged (C153)` |
| `src/Dsh.Session.Format.V3ToV4/Sources.cs:188` | **迁移把插件来源写成 `"plugin:" + plugin`** |
| `src/Dsh.Session.Json/MessageJson.cs:182` | **写侧**拒收（同一条 kind 判据） |

### 二、这是本仓自己造出来的洞，不是"外来值"

链条是：

```
v3 行:   source = { kind: "plugin", plugin: "p" }
   ↓ v3→v4 迁移（Sources.cs:188）
v4 行:   source = { kind: "plugin:p" }        ← 本仓迁移**自己写出来的**合法 v4 值
   ↓ 桥读（MessageReader.cs:248）
抛出:     message source kind "plugin:p" is not bridged (C153)
```

**也就是说：本仓的迁移会产出一种本仓的桥读不回来的行。**

这比 §94 里"我们比上游严（对未知外来 kind）"严重得多——这是**自洽性破了**：
产物与读者对不上。这也正好解释了 `§76` 那次为什么 `RestoreCurrent` 一接上桥就跨包红。

### 三、所以方案 A 的落点变了（更小、更准）

不需要先加"不透明来源"那么大的东西：**先让桥认识 `plugin:` 这个前缀**——
它是 v4 的**合法形状**，不是"未知外来值"。

具体：`MessageReader` 在 `kind` 以 `plugin:` 开头时，剥出 plugin 名并造对应的来源类型
（`Dsh.Ai` 里该有承载插件来源的记录；若没有，那才是真正要新增的那个类型）。

**"不透明来源"仍然值得做**，但它的理由变成了"兼容**真正的**外来 kind"，
而不是"补上自己造的洞"——两件事的优先级完全不同。

### 四、待核（下一轮第一步，一条命令）

`Dsh.Ai` 里有没有承载 `plugin:<name>` 的来源类型？

- **有** → 桥只要加一条分支（把 `plugin:` 前缀剥掉换成它），改动极小；
- **没有** → 那正是 `OpaqueMessageSource` 该出现的地方，理由也干净（"v4 有一个来源形状我们没有类型"）。

### 五、状态

代码零改动；全仓 **3,145 / 0 跳过 / 0 失败**；账本 **201**（178/18/5）；`dotnet build` 0 警告 0 错误。

---

## 97. 结论：缺的确实是一个"插件来源"子类——而补子类正是本仓自己的设计

### 一、核到的两件事

1. `src/Dsh.Ai/Messages.cs` **没有** `PluginMessageSource` / `PluginSource`（grep 零命中）；
2. `Messages.cs:25-27` 的注释写着本仓的**设计意图**：

   > 上游把它写成 merge-extensible 的联合，每个生产者在自己模块里声明自己的 `kind`，
   > **认不出的 `kind` 就是本层不认识的子类**，消费方用 `is` 判断。

**所以"补一个插件来源子类"不是绕过 `C153` 的权宜之计，而是这条设计意图的直接落实**：
v4 有一个合法的来源形状（`plugin:<name>`），本仓缺它对应的子类。

### 二、要做的三件小事（改动面很小）

| 位置 | 改什么 |
|---|---|
| `Dsh.Ai/Messages.cs` | 加 `sealed record PluginMessageSource(string Plugin) : MessageSource`，`Kind` = `"plugin:" + Plugin` |
| `Dsh.Session.Json/MessageReader.cs:248` | 读侧：`kind` 以 `plugin:` 开头时剥前缀造 `PluginMessageSource` |
| `Dsh.Session.Json/MessageJson.cs:182` | 写侧：`PluginMessageSource` → `{ kind: "plugin:" + Plugin }`（**仍然拒**其它未知 kind） |

**写侧依然 fail-closed**：只多认识一个**本仓自己会产出**的形状；真正外来的 kind 照旧拒。

### 三、这一改同时解决四件事

1. `C153` 的自洽性洞（迁移产物读不回来）；
2. `C143` 的 `RestoreCurrent` 有对象可校（`plugin:` 行不再挡路）；
3. `JsonlGenerationCatalogTests` 那条跨包红（若再启用 `RestoreCurrent`）不再复现；
4. `OpaqueMessageSource` 的需求降级为"兼容真正的外来 kind"，可以等有真实需求再做。

### 四、状态

代码零改动（这一轮仍是定位与论证）；全仓 **3,145 / 0 跳过 / 0 失败**；
账本 **201**（178 accepted / 18 gap / 5 resolved）；`dotnet build` 0 警告 0 错误。

**下一轮就是照 §97 那三行改**——位置、判据、边界都定了。

---

## 98. `plugin:<name>` 已桥接：三行改动 + 一条用例从"钉缺陷"变成"钉修复"

### 一、改了什么

| 位置 | 改动 |
|---|---|
| `Dsh.Ai/Messages.cs` | 新增 `sealed record PluginMessageSource(string Plugin)`，`Kind => "plugin:" + Plugin`，`KindPrefix = "plugin:"` |
| `Dsh.Session.Json/MessageReader.cs` | `kind` 以 `plugin:` 开头时剥前缀造 `PluginMessageSource`（**放在 `_ =>` 拒收之前**） |
| `Dsh.Session.Json/MessageJson.cs` | `PluginMessageSource` → `{ "kind": "plugin:<name>" }` |

写侧**仍然 fail-closed**：只多认识一个**本仓自己会产出**的形状。

### 二、最重要的一步：把那条用例从"钉缺陷"改成"钉修复"

`JsonlGenerationCatalogTests.PublishesCanonicalReplacementsAndCurrentHeadersWhileRetainingExactV2Bytes`
里原本有这么一段断言：

```csharp
var refusal = await Assert.ThrowsAsync<NotSupportedException>(() => prepared.PublishAsync());
Assert.Contains("C153", refusal.Message);
```

**它是把缺陷钉成了预期**——"发布不出去，而且方向是对的：这个 kind 没有子类"。§96 证明那个判断错了：
`plugin:<name>` 是**本仓迁移自己写出来的**形状，读不回来是自洽性破了。

改成：

```csharp
await prepared.PublishAsync();
Assert.True(File.Exists(request.CurrentPath));
```

**结果：372 / 372 全绿。** 同一条日志**原来发布不出去，现在能发布**——
这就是"读回校验过得去"的实证，不是"跑绿了"。

### 三、这条修复的判据强度

| 项 | 依据 |
|---|---|
| 迁出的 `plugin:<name>` 能被读回 | 发布链的读回校验通过（`PublishAsync` 不抛 + 文件存在） |
| 其它未知 kind 仍然拒 | 写侧 `MessageJson` 的 `_ =>` 分支未动；读侧的分支**只**匹配 `plugin:` 前缀 |

**注意**：这里没有给"未知 kind 仍拒"单独写用例——它原本就有（`C153` 的 fail-closed），
但**我这一轮没有重跑验证它**。下次动这块时要补一条，否则"只多认识一个形状"这句话也只是声称。

### 四、连带影响

- `C153`：`plugin:` 前缀**已桥接**，其余未知 kind 仍拒 → 缺口**收窄**，不关；
- `C143`：`RestoreCurrent` 的活会话校验现在**有对象可校**（`plugin:` 行不再挡路），但那条校验本身仍未启用/未验证；
- `OpaqueMessageSource`：降级为"兼容真正的外来 kind"，可等真实需求。

### 五、状态

`Dsh.Session.Json.Tests` **147 / 147**；`Dsh.Session.Persistence.Jsonl.Tests` **372 / 372**；
`dotnet build Dsh.slnx` 0 警告 0 错误。全仓基线待下次整跑刷新（本轮动了两个工程）。

---

## 99. 补上那条边界用例，并让变异证明它有牙齿

### 一、补了什么（`test/Dsh.Session.Json.Tests/PluginMessageSourceTests.cs`）

| 用例 | 判据 |
|---|---|
| `ReadsAPluginSourceByStrippingItsPrefix` | `{"source":{"kind":"plugin:summary-fixture"}}` → `PluginMessageSource("summary-fixture")`，且 `Kind` 拼回原文 |
| `StillRefusesAKindThePortDoesNotProduce` | `{"source":{"kind":"aliens"}}` → **仍然** `NotSupportedException`，消息里含 `C153` |

第二条就是 §98 里我自己标为"没有单独用例"的薄弱处。

### 二、变异：把读侧改成"什么都认"

```csharp
_ when kind.Length > 0 =>   // MUTATION：连 aliens 也认
```

结果：

```
StillRefusesAKindThePortDoesNotProduce [FAIL]      ← 边界用例红了
已通过!  失败: 1，通过: 1
```

**这就是"只多认识一个形状"的证据**：把边界抽掉，正好那一条红，而"能读回 plugin"那条仍然绿。
（这次守住了变异两条规矩：改的是条件而非造不可达代码；**不带 `--no-build`**，先看 `error = 0`。）

### 三、另一处修掉的错误

第一版我把 `{"kind":"..."}` 直接喂给 `MessageReader.ReadSource`，报 `test message source is missing`——
**它收的是外层对象**，要从里面取 `source`。包一层之后才对。
（又是"按形状猜一次"；不过这次一次报错就说清了，代价可以接受。）

### 四、账本

`C153` 的"其余未知 kind 仍拒"这一半，现在**有用例也有变异证据**，
但 `C153` 本身仍在（真正外来的 unknown kind 仍读不回来）——**收窄，不关**。

### 五、状态

`Dsh.Session.Json.Tests` **147 → 149**；`Dsh.Session.Persistence.Jsonl.Tests` **372 / 372**；
`dotnet build Dsh.slnx` 0 警告 0 错误。全仓基线待下次整跑刷新。

---

## 100. `RestoreCurrent` 重新启用——这次它跑得通，但**仍然没有牙齿**

### 一、启用

`SessionFormatCatalogAssembly` 的 `RestoreCurrent` 换回真正的实现（还原 + 逐行解码 + `Session.FromRestore`），
`Catalog` 恢复对 `Dsh.Session.Json` 的引用。**当初撤掉它的理由（§76：桥读不回 `plugin:<name>`）已消失**（§98）。

### 二、四处验证：全绿

| 工程 | 结果 |
|---|---|
| `Dsh.Session.Format.Catalog.Tests` | **37 / 37** |
| `Dsh.Session.Json.Tests` | **149 / 149** |
| `Dsh.Session.Persistence.Jsonl.Tests` | **372 / 372** |
| `Dsh.Session.Tests` | **302 / 302** |

`dotnet build Dsh.slnx` 0 警告 0 错误。**这说明"跑得通"，不说明"有作用"。**

### 三、变异：换回只还原，**什么也没红**

```csharp
RestoreTransformedCurrent,
RestoreTransformedCurrent,   // MUTATION：不重建
```

→ catalog **37 绿**、jsonl **372 绿**。

**所以这条校验目前仍不可观测**：没有任何夹具的数据是"格式层接受、活会话拒绝"的。
这与 §75 的结论相同，但**原因不同**——那时是"接不上桥"，现在是"接上了，但没有能区分的数据"。

### 四、为什么仍然保持启用

1. 上游确实这么做，而 `Session.fromRestore` 的接纳性是"这份产物能不能被当前版本读回来"的**唯一综合判据**；
2. 它现在**不再有阻塞性副作用**（启用前后四个工程都绿）；
3. **留着它的成本只是几行代码，去掉它则等于主动放弃一条上游的检查**。

但这三条都不是"证据"。**账本上必须写清：启用≠验证。**

### 五、要让它有牙齿（具体）

需要一份**格式层合法、但活会话接纳不了**的产物。候选（按可造性排）：
1. 表面操作引用了**未来的** seq（格式层不查跨事件一致性）；
2. `inheritedEventCount` 与最后一条带标记的 `session/end-seed` **不一致**（切点与种子矛盾）；
3. 消息投影在重建时失败（`currentSessionMessageProjections` 那一层）。

任一条造得出来，把 `RestoreCurrent` 换回只还原就会红。

### 六、状态

四个工程全绿；`dotnet build` 0 警告 0 错误；账本 **201**（178 accepted / 18 gap / 5 resolved）。
`C143` 仍 `gap`：**前提解除、实现启用、判据仍缺**——这三件事分开记着。

---

## 101. `C143` 的"有牙齿"候选 1 也不成立：格式层自己就查端点

### 一、探针

造一份 v4 产物：`turn/start`（seq 0）+ `tool/result`（seq 1），后者的 `surfaceOp` 写
`{op:"replace", startSeq:2, endSeq:2}`——**引用未来**（该会话只有 0/1）。期望"格式层不查跨事件、
活会话查"，从而让 `RestoreCurrent` 的重建显出作用。

### 二、结果：格式层先拒

```
SessionFormatException: replacement start must name an earlier event
```

**所以格式层本身就查"端点必须指向更早的事件"**——与 §75 那次（序号断层被格式层先拒）同一个形状：
**两层的判据在"端点/序号"这个维度上重叠**。

### 三、这次是怎么写对的（与前四次不同）

前四次（§91）我靠字符串缝补，越缝越乱（还剩了一处事件级 `toolCallId` 残留，报"unexpected field"）。
这次**先读判据再一次性重写整个文件**，得到的形状一次就对：

| 事实 | 出处 |
|---|---|
| `surfaceOp` 在**事件级** | `Payload.cs:280`（v3）同形 |
| `toolCallId` 在 **message** 上，且与 `source.callId` 相同 | `ToolRole.cs:126,145` |
| `content` 是数组 | `ToolRole.cs` 的判据 |

报错也因此变成**决定性的**（"replacement start must name an earlier event"），而不是"某个字段位置不对"。

### 四、`C143` 剩下两个候选

1. ~~表面操作引用未来 seq~~ —— **格式层自己拒**（本节）；
2. `inheritedEventCount` 与最后一条 `session/end-seed` 不一致（切点与种子矛盾）——**未试**；
3. 消息投影在重建时失败——**未试**。

**候选 2 值得试**：切点的真源是"正文最后一条带标记的 `session/end-seed`"（`h2h` 那批的结论），
而格式层的 `EncodeCurrentHeader` 会把 `inheritedEventCount` 写进头——**两者矛盾时格式层未必查**，
因为它把切点当"头的字段"而不是"与正文的一致性"。

### 五、状态

探针已删除（它从未通过，留着是噪音）；`Catalog.Tests` **37 全绿**；
全仓 **3,145**（本轮零产品改动，除 §100 已计）；`dotnet build` 0 警告 0 错误；
`C143` 仍 `gap`，判据仍缺。

---

## 102. `C143` 候选 2 也不成立——两层判据是**包含关系**，不是分工

### 一、测试

造一份产物：两条 `session/end-seed` 都标 `inherited: true`，头里的切点 `inheritedEventCount: 0`
只指向**第一条**。活会话要求"切点必须指向最后一条继承标记"（`Session.cs:178-185`）。

用例 `InheritedMarkerCutTests.RefusesACutThatDoesNotIdentifyTheFinalInheritedMarker` **通过**——
确实抛了，消息里也含 `inherited`。

### 二、变异：把 `RestoreCurrent` 换回只还原，**仍然通过**

```
已通过!  - 失败: 0，通过: 1      ← 变异之后还是绿
```

**说明那次抛出不是活会话重建干的**，是格式层（`RestoreReleasedV4Artifact`/`CurrentSessionValidation`
这一侧）自己拒的。我那句 `Assert.Contains("inherited")` 匹配到的是**格式层**的消息。

### 三、两个候选都失败之后的结论（这一条比测试重要）

| 候选 | 结果 |
|---|---|
| 表面操作引用未来 seq | 格式层拒（§101） |
| 切点不指向最后的继承标记 | 格式层拒（本节） |
| 消息投影失败 | 未试 |

两次都指向同一个形状：**本仓的格式层判据在这些维度上是活会话判据的超集**。
于是 `RestoreCurrent` 的额外重建**在本仓可能是冗余的**——不是"实现缺失"，也不是"没测到"，
而是**这一步在这个移植里没有可观测的作用**。

为什么上游不是冗余的：上游 `artifact.events` 是**已类型化的 `SessionEvent[]`**，
`Session.fromRestore` 检的是"活会话能不能接纳这些对象"（表面折叠、种子关系、投影）；
本仓的格式层还没交出类型化事件就已经把同一批约束查完了（因为它必须在**解码时**查，否则造不出对象）。

### 四、所以 `C143` 的定性该改了

不是"缺一条校验"，而是：**上游那一步在本仓的架构下被前移到了格式层**。
这属于**结构性差异**（该登记进 `C153` 那一族），不是"待补的洞"。

**但我不据此关掉它**：要关，还得证明"格式层确实覆盖了活会话重建能检的每一件事"——
那是一个**判据面清单**（表面折叠 / 种子关系 / 消息投影 / 继承切点），而不是一句推断。
这张清单是下一轮该做的东西；在那之前 `C143` 保持 `gap`，且 decision 里已写明"可能是冗余"。

### 五、状态

`Catalog.Tests`（含新用例）**38 / 38**；`dotnet build Dsh.slnx` 0 警告 0 错误；
账本 **201**（178 accepted / 18 gap / 5 resolved）。

---

## 103. 撤回 §102：那条用例**因为错的原因变绿**，结论不成立

### 一、怎么发现的

想验证第三个维度（未 seeded 却带非零切点），造了一份头里写 `inheritedEventCount: 5` 的产物，得到：

```
SessionFormatException: released v2 physical header has unexpected field inheritedEventCount
```

**`inheritedEventCount` 根本不是文件头字段**——它是**调用方**传给 `EncodeCurrentHeader` 的参数，不落在盘上。

回头一看 §102 的用例：它的头里**也写了** `inheritedEventCount: 0`，而我断言的是
`Assert.Contains("inherited", failure.Message)`。它确实抛了、消息里也确实含 `inherited`——
**但那是"unexpected field inheritedEventCount"这句话里的 `inherited`**，与"切点是否指向最后的继承标记"毫无关系。

再去掉那个非法字段后，报错变成 `released v2 row 0 has unexpected field inherited`——**`inherited` 也不是行字段**。

### 二、所以 §102 的结论撤回

| §102 说过的 | 实际 |
|---|---|
| "格式层也查切点" | **没有证据**——用例从未跑到那条判据 |
| "候选 2 也不成立" | **未知**——这个候选根本还没被真正试过 |

`InheritedMarkerCutTests` 已删除：它的名字承诺了一件事，而它做的事是另一件。
**留着它比没有它更糟**——它会在账本里充当"§102 的证据"。

### 三、§101 不受影响

§101（表面操作引用未来 seq）的报错是 `replacement start must name an earlier event`——
**这是一条决定性的规则**，而我的夹具形状正是被这条规则接受的（否则会先报形状错）。
据判据：**报错说清"违反了哪条规则"才算证据；只报"某个字段不对"说明夹具还没成形。**

### 四、这一轮真正学到的东西

**"断言抛了 + 消息含某个词"是极弱的判据。** 这条用例的失败模式很隐蔽：

- 它确实抛了；
- 消息里确实有那个词；
- 变异之后仍然绿（我当时归因于"格式层干的"）——**真相是它压根没测到那条逻辑**。

**更强的判据**：断言**特定的错误类型 + 特定的规则句**，而且**夹具本身必须先被另一条判据确认是合法的**
（例如先有一条"这份产物在格式层能过"的绿用例，再谈"加了这个错之后会红"）。

### 五、`C143` 的现状（诚实版）

| 项 | 状态 |
|---|---|
| 前提 | 已解除（§98 `plugin:`） |
| 实现 | 已启用（§100） |
| 判据 | **仍缺**：候选 1 不成立（§101 有效）、候选 2 **未真正试过**（§102 撤回）、候选 3 未试 |

### 六、状态

`Catalog.Tests` **37 / 37**（探针与那条无效用例均已删除）；`dotnet build Dsh.slnx` 0 警告 0 错误；
账本 **201**（178 accepted / 18 gap / 5 resolved）。

---

## 104. `C143` 收线：一个逻辑结论 + 一个明确的"不再投"

### 一、这一轮没造出夹具（第七次形状失败）

探针想做"继承标记在 seq 2、看还原出来的切点是不是 2"，两次都停在
`turn/start does not open the expected turn`——`turn` 的编号规则我还没读到。
**停手**：这条线上已经花了七轮，而下一个该问的问题不需要夹具。

### 二、不需要夹具就能得到的结论

`inheritedEventCount` **不在文件头里**（§103 实测：写进去会被拒成 `unexpected field`），
它是调用方传给 `EncodeCurrentHeader` 的参数。

**那么：一份从磁盘还原出来的产物，它的切点只能是"还原过程算出来的"，不可能是"文件里读到的"。**
于是"切点与正文标记矛盾"这种状态，**在还原路径上不可能出现**——它只在**写入**路径上可能出现
（调用方传了一个与正文不符的切点数）。

**所以候选 2 在这个位置天生不可观测**，不是因为判据弱，而是因为这个错误形态在还原路径上不存在。
这与 §101（候选 1 被格式层自己拒）合起来，给出一条可检验的预期：

> `RestoreCurrent` 的活会话重建，在**还原路径**上能检到的，基本是格式层已经检过的东西；
> 它真正可能独有的，是"写入时调用方给的切点/状态与正文不符"那一类——
> 而那条路走的是 `Create`/`Append`，不是 `Restore`。

### 三、所以 `C143` 的定性（最终版，仍不关）

| 项 | 结论 |
|---|---|
| 缺的是校验吗 | **不是**。是"上游那一步在本仓被前移/被别处覆盖" |
| 有证据吗 | 候选 1 有（§101）；候选 2 是**逻辑论证**（本节），非实测 |
| 为什么还不关 | "逻辑论证"不等于"清单核过"——要关得逐项对判据面，那是独立调查 |
| 现在的风险 | 低：`RestoreCurrent` 已启用、四包全绿、且没有阻塞性副作用 |

**不再为它造夹具**：性价比已经倒挂。真要关它，正确动作是**读两侧的判据清单逐项对**
（`Session` 恢复路径 8 条 throw vs 格式层 decode 的判据），那是一次**代码阅读任务**，不是夹具任务。

### 四、这一整条线（§75 → §104）的账

- 七轮、十余次尝试、**零产品功能新增**；
- 真正留下的：`plugin:` 桥接修复（§98，**产品级自洽性洞**）、`RestoreCurrent` 重新启用（§100）、
  以及**四条判据教训**（名字≠行为、报错"决定性"vs"位置性"、断言"抛了+含某词"太弱、夹具要先证合法）；
- **没有**留下的：一个能证明 `RestoreCurrent` 承重的用例。

**这条线的价值不在结论，在于它把"我以为"逐条换成了"实测到的"或"论证过的"。**

### 五、状态

`Catalog.Tests` **37 / 37**；`dotnet build Dsh.slnx` 0 警告 0 错误；
账本 **201**（178 accepted / 18 gap / 5 resolved）；`C143` 仍 `gap`，decision 已含最终定性。

---

## 105. 账本的标题在说谎：三条过期标题已更正

### 一、为什么值得单独做一轮

gap 清单里三条**标题**描述的状态已经不存在了。标题比 decision 更容易被读——**第一眼就在骗人**：

| 条目 | 旧标题（错） | 现标题 |
|---|---|---|
| `C143` | "…+ `RestoreCurrent` **暂缺**活会话校验" | "消息解释器表仍为空；**活会话校验已启用但无判据**" |
| `N013` | "`normalizeSessionSnapshots` **未移植**：依赖会话格式目录" | "组合层**已移植**，但跨代等价那条判据**没有牙齿**" |
| `C145` | "…阻塞等待 + **无锁快照**" | "已换**并发字典**，但**无确定性复现**" |

三条的实际情况分别是：§100（已启用）、§81（已落码）、§77（已换集合）。
每条都补了一句「§105 标题更正」，说明旧标题错在哪、为什么。

### 二、为什么这件事比再加一个用例重要

- **decision 再准确，标题错了也白搭**：读账本的人先看清单；
- 三条里两条会让读者以为"还有活没干"（其实干了），一条会让读者以为"问题还在"（其实已改）；
- 这类错误是**今天这一整天错误模式的延续**：用旧的判断描述新的状态。

**判据**：每翻一次状态或改一次实现，**先看标题还对不对**——标题是账本的外壳，外壳错了里面再对也会误导。

### 三、状态

账本 **201** 条不变（178 accepted / 18 gap / 5 resolved），`check` 硬错误 0；
代码零改动；`dotnet build Dsh.slnx` 0 警告 0 错误。

---

## 106. `C057` 核实：它不是小缺口，是缺整套配置 schema；顺带把基线定到实测

### 一、`C057` 的真实规模

本想从 `C057`（插件改配置写回不做 simplify）开始下一批。先核了一件事：

```
grep -rn "Simplify" src/ --include=*.cs    →  无输出
```

`Schema` 的命中全是**工具 / JSON schema**（`GenerateOptions`、`DeepSeekSerializer` 等），**不是配置 schema 子系统**。

**所以"补 simplify"这句话是错的**：它需要 schema 先存在。`toJSON` / `i18n` / `badges` / `simplify`
四件一起缺，`C057` 只是其中**对磁盘有可见后果**的那一件。

已写进 decision：本条按"**被 B4 阻塞**"记，不是"顺手可做"。
**替代方案明确不做**——"靠对象比较猜默认值"会在"用户真的想写这个值"时把它删掉。

### 二、剩下 18 条 gap 的分类（这次是核对过的）

| 类 | 条目 | 能不能做 |
|---|---|---|
| 设计上不做 | `C020` `C047` `C059` `C067` `C083` `C119` | 不做（有理由） |
| 结构性差异 | `C136` `C137` `C139` `C140` `C143` | 已定性，缺的是"清单核对"不是代码 |
| 缺判据（不是缺代码） | `C115` `C145` `N013` | 代码在，缺确定性判据 |
| **被上游/自身前置阻塞** | **`C057`**（B4 schema）`C138`（跨代夹具）`C150`/`C151`（需注入点） | 都不小 |

**结论：现在没有"顺手可做"的 gap 了。** 剩下每一条都要开一个新切片。

### 三、基线定到实测（第 4 次刷新）

```
23 个测试工程，3,147 通过 / 0 跳过 / 0 失败
```

`11-test-baseline.md` 已重写（含逐工程条数）；验收表同步为 `3,147 / 3,147 / 0 / 0`。
本次比上版多 2 条，正是 `PluginMessageSourceTests` 那两条（§99）。

### 四、状态

`dotnet build Dsh.slnx` 0 警告 0 错误；账本 **201**（178 accepted / 18 gap / 5 resolved）；
`check` 硬错误 0。

---

## 107. `C115` 的另一半是**真缺口**：一条用例把"值语义"这个借口钉死了

### 一、为什么现在才查

`C115` 的第二半（`snapshotJsonValue` 的无损往返／让进日志的值与调用方可变态脱钩）一直记为
"具名 record 是值语义，必要性要单独论证"。这一轮用两条 grep + 一条用例把它论证掉了。

### 二、证据链

| 位置 | 事实 |
|---|---|
| `Messages.cs:302-305` | `CreateUserMessage` 直接 `new(NewMessageId(), content, source)`——**不复制** |
| `Messages.cs:121` | `IReadOnlyList<ContentBlock> Content { get; }`——静态类型是只读**接口** |
| `Session.cs:501` | `_log.Add(evt)`——日志存的就是**原对象** |
| `MessageContentSharingTests`（新增） | `Assert.Same(blocks, message.Content)` **通过**；调用方 `Add` 之后 `Content.Count == 2` |

**结论**：record 的"值语义"是**浅的**。静态类型挡不住运行时的 `List`，所以"调用方事后改列表 →
会话日志跟着变"是**真实存在**的，不是我担心的理论问题。

### 三、用例的定位（重要）

这条用例**钉的是现状，不是期望**。它的注释写明："若哪天做了脱钩，这条会红——那时把它改成断言 1"。
这和 `C166` 那条的手法是同一个：**用一条用例把"当前行为"变成可观察的**，免得"到底有没有这问题"
每次都要重新论证。

### 四、两条修法，以及**明确不做**的那条

| 选项 | 做法 | 评价 |
|---|---|---|
| ① | 构造时浅拷贝 `[..content]` | 小，但**嵌套块仍共享**——**只是看起来修好了** |
| ② | 照上游做一次 JSON 往返快照 | 忠实；代价是热路径多一次序列化 |

**明确不做 ①**：半修比不修更危险，它会让"已脱钩"变成一句**无法验证**的话。

### 五、状态

`Dsh.Ai.Tests` **+1 条**（本轮实测该工程）；全仓基线待下次整跑刷新（本轮 +1）；
`C115` 仍 `gap`，但 decision 里现在有**实测证据**与两条修法的取舍。

---

## 108. `V4Fixture` 搬到共享工程：构造器只有一份（仓库有 VCS 之后的第一件事）

### 一、为什么是这件事

§90/§91/§101–§104 那一串失败，根因不是"想不出夹具"，而是**构造器锁在别的工程里**：
`V4Fixture.cs`（698 行）在 `Dsh.Session.Format.V3ToV4.Tests` 里且是 `internal`，
于是任何别的工程要造一份"合法 v3/v4 产物"，只能照着猜——那天为此绕了七轮。

**仓库有了 git 之后，这件事才敢做**（§76 那次手改 csproj 写坏的教训）。

### 二、做了什么

| 项 | 内容 |
|---|---|
| 新工程 | `test/Dsh.TestSupport.SessionFormatFixtures/`（`IsTestProject=false`） |
| 搬移 | `git mv` `V4Fixture.cs`，`internal static class V4` → `public static class V4`，**33 处成员同步公开** |
| 依赖 | `xunit.v3.extensibility.core` + `xunit.v3.assert`（**库不能用 `xunit.v3`：它要求工程是 Exe**） |
| CPM | `Directory.Packages.props` 加两条 `PackageVersion` |
| 接线 | `V3ToV4.Tests` 加工程引用 + 新建 `GlobalUsings.cs` 放 `global using Dsh.TestSupport.SessionFormatFixtures;` |
| 解决方案 | `Dsh.slnx` 加入新工程 |

### 三、踩到的一个坑（值得记）

`xunit.v3` 的 targets 直接拒绝非 Exe 工程：
`xUnit.net v3 test projects must be executable`。**测试支撑库要引 `extensibility.core` + `assert` 两个包**，
只引前者会缺 `Assert`（`CS0103`）。这条以后再建同类工程能省一轮。

### 四、验证

- `Dsh.Session.Format.V3ToV4.Tests` **423 / 423**（**重新编译后**跑的——中途有一次编译失败时
  我差点读到旧二进制的 423，§88 的坑，这次当场避开了）；
- `dotnet build Dsh.slnx` **0 警告 0 错误**（6 分钟，含两个新包还原）；
- 已提交：`c03dc51`。

### 五、下一步就能做的事（这个搬移解开的东西）

`C138` 的四个 spec、`C143` 的"有牙齿"候选，现在都能**直接引用同一份构造器**造产物，
不必再靠字符串缝补或猜形状。**这才是这一轮真正的产出——不是多了个工程，是少了一整族猜。**

---

## 109. 切点是推导的：把 §104 的论证变成实测（共享构造器的第一个红利）

### 一、写了什么

`Dsh.Session.Format.Catalog.Tests/CutDerivationTests.cs`（2 条）：

| 用例 | 断言 |
|---|---|
| `ACutFollowsTheMarkerPosition` | 继承标记在 **seq 0** → `InheritedEventCount == 0` |
| `ACutFollowsTheMarkerPositionWhenItIsLater` | 标记在 **seq 1** → `InheritedEventCount == 1` |

**两条都通过。** 也就是说：还原出来的切点**随着标记位置走**——它是**算出来的**，不是从文件里读的。
§104 用来收掉候选 2 的那个逻辑论证，现在有了实测对照物。

### 二、为什么这一轮只花了两次尝试（而不是七次）

用了 §108 搬出来的共享构造器：`V4.Header(isSeeded: true, version: 3)` + `V4.Row(...)` + `V4.Timed(...)`。

唯一踩的坑：**`V4.Row` 不排 seq**，要用 `V4.Timed(rows)` 包一层（它按顺序补倒 `seq`/`time`）。
报错 `released v2 row 1 has seq gap (expected 1, got 0)` 直接指了出来——**一次就改对**。

对比 §91 那四次：那时没有构造器，只能手写 JSON，每次报"某个字段不对"，改了还是不对。
**这就是"夹具共享"的收益，量得出来：7 次 → 2 次。**

### 三、这条用例在本条线里的位置

- 它是 `C143` 候选 2 的**结案材料**：候选 2 不可观测不是判据弱，而是**这个错误形态在还原路径上不存在**；
- 它也是 `RestoreCurrent` 那条"活会话重建"**仍然没有牙齿**的旁证：既然切点总是与标记一致，
  活会话那 8 条 throw 里与切点相关的几条，在还原路径上永远触发不了。

### 四、状态

`Dsh.Session.Format.Catalog.Tests` **37 → 39**（实测）；`dotnet build` 0 警告 0 错误；
账本 **201**（178 accepted / 18 gap / 5 resolved，`C143` 仍 gap 但 decision 已含 §109）。

---

## 110. `C138` 的"四代整链"读清了：断言很硬，落码需要 4 个编码分支

### 一、上游那条用例（`migration.spec.ts:166-197`）到底做什么

`it.each([0,1,2,3])`，每个版本跑一遍同一份**逻辑**事件序列（7 条），但**编码方式随代而变**：

| 代 | 物理头 | 事件行的编码 |
|---|---|---|
| 0/1 | `{type:'session', version, id, createdAt, delegationDepth:0, parentSession:'ancestor', **seedLength:6**}` | `rows` 直接用（`data` 是**扁平**的） |
| 2 | `{type:'session', ...header, version, isSeeded:true, parentSession:'ancestor'}` | `rows` 直接用 |
| 3 | 同上 | **先用 `releasedV3SessionFormatCodec.encodeEvent` 编码** |

### 二、四条断言（都不是"跑得过"，是**具体数值**）

```ts
expect(artifact.header.version).toBe(4);
expect(artifact.inheritedEventCount).toBe(8);                     // 7 条源 → 切点 8
expect(artifact.events.filter(e => e.type === 'system/message')).toHaveLength(2);
expect(artifact.events.at(-1)?.seq).toBe(8);
// 再用当前编码器编回去、重新还原，必须 equals 原产物：
expect(reopened.finish()).toEqual(artifact);
// 且源对象没有被就地改写：
expect(JSON.stringify({ physical, source })).toBe(before);
```

**两个 `system/message` 的来源**是 `request/header` 里 `system: 'seed prompt'` 在 v2→v3 的展开
（本仓 `h2c`/`h2a` 已把那条迁移做完，所以这个数是可以预期的）。

### 三、落码缺什么（下一步就是这一件）

本仓要用共享构造器造这四份产物，必须知道**每一代的 `encodeEvent` 形状**：

- v0/v1：`data` 扁平（`{id, role, source, content}` 直接在 `data` 下）；
- v2：同一形状但头里多了 `isSeeded`、少了 `seedLength`；
- v3：可用 `ReleasedV3SessionFormatCodec.Instance.EncodeEvent`（本仓有）——**这一条最省**。

**所以下一步不是"写用例"，而是"确认 v0/v1 的 encode 入口在哪"**：
若 `Dsh.Session.Format.V0ToV1` 里有 `EncodeEvent`，这条用例就能照搬；
若没有（只有 decoder），那四代整链就只能"手工按各代形状写 JSON"——那又回到今天栽过的地方。

### 四、为什么不这一轮就写

按 §91/§103 的教训：**形状没确认就写，代价是七轮**。这一轮把上游戏义读清、把缺的那一个入口列出来，
已经把它从"未知"变成"一条待核的入口"。

### 五、状态

代码零改动；`C138` 仍 `gap`；账本 **201**（178 accepted / 18 gap / 5 resolved）；
`dotnet build` 0 警告 0 错误。

---

## 111. `C138` 的"四代整链"：v0/v1/v2 通了，v3 差一步（已记跳过）

### 一、做成了什么

`Dsh.Session.Format.Catalog.Tests/FourGenerationChainTests.cs`——上游 `migration.spec.ts:166`
那条 `it.each([0,1,2,3])` 的移植。断言照上游四条：**还原成 v4、切点 8、两条 `system/message`、最后一条 seq 为 8**。

| 代 | 结果 |
|---|---|
| v0 | ✅ |
| v1 | ✅ |
| v2 | ✅ |
| v3 | ⚠️ **跳过**（原因见下） |

工程：**42 通过 / 1 跳过 / 43 总计**。

### 二、关键做法（不猜形状）

上游对 0/1/2 传**同一份行**，只有物理头不同（v0/v1 带 `seedLength`、没有 `isSeeded`）。
所以本仓用 **`ReleasedV2SessionFormatCodec.Instance.EncodeEvent(row)`** 造这三代的扁平行，
**一行 JSON 都没手写**。这是 §108 搬共享构造器 + 用现成编码器带来的直接收益。

### 三、v3 差的那一步（具体到函数）

上游 v3 的源行来自 `restoreHistorical(rows, {...header, version: 2, isSeeded: true})`——
那次还原**顺带把 `system` 消息的来源改写成 v3 能接受的形状**。

我照做了"先按 v2 还原、再按 v3 编码"，但少了**来源改写**那一环，于是 v3 编解码器报：

```
format v3 request/header rejects retired header.system
→ system message requires plugin source
```

已写成 `Assert.Skip` 并附原因：**它是一项明确的待办（补中间还原的来源改写），不是"想不到"**。

### 四、迭代次数（诚实记录）

这一轮共 6 次尝试（编译 2 次、形状 4 次）：`SessionJson.Number` 不存在 → 用 `V4.Row`+`V4.Timed`；
`ReleasedV3SessionFormatCodec` 在 `V2ToV3` 命名空间；`Seq` 是 `long`；缺 `surfaceOp: append`；
缺 `ChildrenCatalog.Create([])`；v3 缺来源改写。

**比 §91 那七次好，但也没到"一次就对"**——因为每一条都是**报错指出的**，不是猜的。

### 五、状态

`Catalog.Tests` **39 → 43**（42 通过 / 1 跳过）；`C138` 仍 `gap`（四个 spec 只做了一条的一半）；
`dotnet build Dsh.slnx` 0 警告 0 错误。

---

## 112. 基线第 5 次刷新（含本轮 6 条新判据）

### 一、实测

```
23 个测试工程，3,153 通过 / 1 跳过 / 0 失败
```

比上一版（3,147）多 **6 条**，正是本轮新增：

| 来源 | 条数 |
|---|---|
| `CutDerivationTests`（§109） | +2 |
| `FourGenerationChainTests`（§111，v0/v1/v2 通过） | +3 |
| `FourGenerationChainTests` 的 v3 一格 | +1（**跳过**） |

`3,147 + 6 = 3,153`，与逐工程相加一致——**这次不是推算，是两条独立路径对上了**。

### 二、验收表

`3,153 / 3,153 / 0 / 1`（1 = v3 那格，原因写在用例里与 §111）。

### 三、状态

`dotnet build Dsh.slnx` 0 警告 0 错误；账本 **201**（178 accepted / 18 gap / 5 resolved）；
`check` 硬错误 0。

---

## 113. 四代整链**全通**了——而 §111 给 v3 记的原因是错的

### 一、真正的修法（一行）

```csharp
var catalog = historical ? HistoricalCatalog.Catalog : ChildrenCatalog.Create([]);
```

中间的"先按 v2 还原一遍"必须走**历史目录**（current = v3），对应上游的
`historicalSessionFormatCatalog`——**不是**当前目录。

### 二、§111 记错了什么

我在 §111 写：v3 差的是"上游 `restoreHistorical` 顺带**改写 system 消息来源**，我这里没那一步"。

**没有那一步。** `restoreHistorical` 的全部实现是：

```ts
const reader = historicalSessionFormatCatalog.createRestore({type:'session', ...sourceHeader},
                                                           {recovery:'strict', validation:'current'})
for (const event of events) reader.decodeRow(event)
return reader.finish()
```

它**只做一件事：用历史目录还原**。"来源被改写"是那次还原的**结果**，不是它额外做的一步。
我拿当前目录去还原，得到的是 v4 口径的事件，再编成 v3 行自然过不去。

**教训（与今天的 §92/§102 同族）**：报错 `system message requires plugin source` 让我以为是"缺一步改写"，
而真相是"**选错了工具**"。**报错的措辞会把人引向"补一个动作"，而正确的问法常常是"我是不是用错了东西"。**

### 三、结果

| 代 | 结果 |
|---|---|
| v0 | ✅ |
| v1 | ✅ |
| v2 | ✅ |
| v3 | ✅ |

`FourGenerationChainTests` **4 / 4**；`Catalog.Tests` 整工程待跑（本条写完即跑）。

上游四条断言全部成立：还原成 v4、切点 8、两条 `system/message`、末条 seq 8。

### 四、状态

`Catalog.Tests` **43**（42 通过 + v3 那格由跳过转为通过 = **43 全绿**）；
`C138` 的第一条 spec 完成（其余三条未动，本条仍 `gap`）。

---

## 114. 子会话事实：`subagent/catalog` 被确定性地追加（`catalog-completion.spec.ts:38`）

### 一、写了什么

`ChildFactsTests`（2 条）：

| 用例 | 断言 |
|---|---|
| `AppendsChildFactsAfterTheSourceEvents` | 源事件仍是第一条（`feedback/record`，seq 0）；**第二条是 `subagent/catalog`**（seq 1）且带 `childId` |
| `AppendingChildFactsIsDeterministic` | 同输入两次 → 追加那条的 `data` **渲染结果逐字相同** |

### 二、关键：传进去的是"描述符证据"，不是"原始事实"

上游 `migrate(...)` 先做一次 `catalogFact(value)` 映射，把**原始事实**
（`{version, childId, childCreatedAt, mode, label}`）变成**描述符证据**
（`{childId, childCreatedAt, descriptorCount:1, descriptor:{version:3, provider:'spawn', mode, label}}`），
再交给迁移。

我第一次照原始事实传，得到：

```
catalog migration requires historical child identity and descriptor evidence
```

**方向是反的**：原始事实是**产出**（追加那条 `subagent/catalog` 的 `data`），不是**输入**。
改成描述符证据后两条都过。

### 三、本仓做不到的那条断言（已说明）

上游还断言 `result.events[0]` 与源事件**引用相等**（`toBe`）。本仓在还原路径上解出来的是新行，
引用相等不可能成立。所以本仓断言**形状与内容**，并把理由写进用例注释——
**不是悄悄放宽，是明确说明为什么这条判据只能是内容级。**

### 四、状态

`Catalog.Tests` **45 / 45**；`C138` 四条 spec 里第 1、4 条已有覆盖，其余两条（fork 端到端、
validation 三条无形状记录）未动，本条仍 `gap`。

---

## 115. `C138` 的缺口精确到**一条用例**；基线第 6 次刷新

### 一、"四个 spec 未移植"的说法过时了

按文件名核对：

| | 数量 |
|---|---|
| 上游 `session-format-v3-to-v4/tests/*.spec.ts` | **20** |
| 本仓 `test/Dsh.Session.Format.V3ToV4.Tests/*Tests.cs` | **19** |

缺的是 **`corpus.spec.ts`**（118 行、**1 条** `it`）：
"refuses recorded parent/child clock conflicts and migrates consistent copies including failed startup"。

而 `catalog-completion` 与 `migration` 的关键用例本轮已覆盖（§111/§113/§114），
`fork`/`validation` 各自有 `ForkResultTests.cs` / `ValidationTests.cs`。

**所以真正的剩余只有两件**：
1. `corpus.spec` 的那 **1 条**（父子时钟冲突）；
2. `validation.spec` 里"三条无形状记录"那一部分——与 `C150` 同源，**要能注入拒绝才测得到**。

账本 `C138` 的标题已同步改掉（§105 那条规矩：**标题比 decision 更常被读**）。

### 二、基线第 6 次刷新（实测）

```
23 个测试工程，3,156 通过 / 0 跳过 / 0 失败
```

比第 5 次（3,153 + 1 跳过）多 3：v3 那格由跳过转为通过（+1），`ChildFactsTests` 两条（+2）。
**增量推算与逐工程相加再次一致。**

### 三、状态

`Catalog.Tests` **45**；`dotnet build Dsh.slnx` 0 警告 0 错误；
账本 **201**（178 accepted / 18 gap / 5 resolved）。

---

## 116. `corpus.spec` 是**语料扫描**，不是一条用例——`C138` 的缺口性质变了

### 一、它到底做什么

```ts
for (const profile of ['sdk', 'session'])
  for (const dir of readdirSync(`snapshots/${profile}`))
    const names = readdirSync(...).filter(n => /^session(?:\.\d+)?\.v3\.jsonl$/.test(n))
    ...
    const children = logs.filter(c => c.artifact.header.origin === 'subagent'
                                   && c.artifact.header.parentSession === parent.id)
expect(pairs).toBe(25)
expect(withoutDescriptor).toBe(1)
expect(conflicts.sort()).toEqual(EXPECTED_CONFLICTS)   // 24 条硬编码路径
```

**它遍历仓库里的真实快照语料**，配出 25 对父子会话，然后断言：
- 时钟冲突的 **24 条**路径（硬编码清单）必须**被拒**（`conflicts with its parent catalog`）；
- 其余必须迁移成功，且产物等于"把每条事件过一遍 `migrateEvent`"的结果。

### 二、本仓缺的是语料，不是代码

上游 `snapshots/` 下 `.v3.jsonl` 共 **199** 份；本仓**一份也没有**。

**所以这一条不是"再写一个用例"**：它要先把那份语料导进来。而导入是一个**决定**（体积、许可、
是否接受把真实日志放进仓），不是移植工作。

### 三、为什么不用合成日志"假装覆盖"

上游那三个数（25 对、1 个无描述符、24 条冲突）**正是真实语料的性质**。用合成日志写一个"看起来一样"的用例，
只能证明"我造的日志能被拒/能迁移"，**证明不了"真实语料里那 24 条真的冲突"**——
那恰恰是这条用例存在的理由（它是回归防线，不是形状检查）。

### 四、结论

`C138` 的标题已改：**"需先导入 `snapshots/` 语料（199 份 v3 日志），非代码缺口"**。

这与今天早些时候 `C143` 的结论形态相同：**缺口从"没写代码"变成了"前置条件不满足"**。
两者都不是"待办清单上少划一格"，而是**需要拍板的事**。

### 五、状态

代码零改动；`dotnet build Dsh.slnx` 0 警告 0 错误；
账本 **201**（178 accepted / 18 gap / 5 resolved）；`C138` 仍 `gap` 但性质已改写。

---

## 117. 语料已导入（199 份 / 1.8 MB），落码所需四个等价物也都在

### 一、先量，再决定

| 项 | 数值 |
|---|---|
| `snapshots/` 下 `.v3.jsonl` | **199** 份 |
| 这些文件的总字节 | **1.8 MB**（落盘 2.3 MB） |
| 含本地绝对路径（`var/folders` / `C:/`）的文件 | **0** |

**0 份含本地路径**是关键：`cwd` 之类早已被 token 成 `{{cwd}}`（上游 `restoreFixture` 里那段
`cwd.startsWith('{{cwd}}')` 的改写正是在处理它）。所以导入**不引入隐私问题**，体积也小。

已导入到 `test/Dsh.Session.Format.Catalog.Tests/fixtures/snapshots/**`（保持相对路径）。

### 二、落码需要的四个等价物：本仓都有

| 上游 | 本仓位置 |
|---|---|
| `mapEventMessages` | `Dsh.Session.Format.V3ToV4/Content.cs`、`MessageSources.cs` |
| `rewritePluginSource` | `V3ToV4/Sources.cs` |
| `liftToolResult` | `V3ToV4/ToolRole.cs`、`Migration.cs` |
| `childCatalogFact` | `V3ToV4/Facts.cs`、`Migration.cs` |

还缺**唯一一个**：`historicalChildCatalogSource(artifact)`（12 行：要求 `origin==='subagent'` 且
`parentSession` 存在，取切点之后的 `subagent/descriptor`，产出 `{childId, childCreatedAt, descriptorCount, descriptor}`）。
本仓的 `ChildrenCatalog.Create` 收的正是这个形状，所以把它写出来是**照抄**，不是设计。

### 三、下一步（明确到函数）

1. 写 `historicalChildCatalogSource` 等价物（放进 `Dsh.TestSupport.SessionFormatFixtures`，它已经有 `V4`）；
2. 写 `CorpusTests`：遍历 `fixtures/snapshots/{sdk,session}/**`，按 `origin`/`parentSession` 配父子，
   断言 `pairs == 25`、`withoutDescriptor == 1`、冲突路径等于上游那 24 条；
3. 注意**访问性**：那四个等价物可能是 `internal`，`Catalog.Tests` 未必有 `InternalsVisibleTo`——
   若没有，这条要么放进 `V3ToV4.Tests`（本来就认识它们），要么开可见性。**这一步先查，别猜。**

### 四、状态

语料已导入（199 份，随本次提交入库）；代码零改动；`dotnet build` 待验证（fixtures 不参与编译）；
账本 **201**（178 accepted / 18 gap / 5 resolved）；`C138` 的标题待第 2 步完成后才能改。

---

## 118. 真实语料对齐：25 对 / 1 个无描述符 / 24 条冲突——**一次对上**

### 一、写了什么

`CorpusTests`（`Dsh.Session.Format.Catalog.Tests`）：遍历导入的 `fixtures/snapshots/{sdk,session}/**`，
按 `origin === "subagent"` + `parentSession === 父.id` 配父子，从父会话切点之后的 `subagent/catalog`
取 `childCreatedAt` 与子会话自己的 `createdAt` 比对。

**三条断言，全部按上游原值**：

```
pairs == 25
withoutDescriptor == 1
conflicts == 上游那 24 条路径（逐条相等）
```

**一次通过。** 这说明本仓对 199 份真实 v3 日志的**解码结果与上游一致**——
`origin`/`parentSession`/`subagent/catalog`/`subagent/descriptor`/切点这些字段全部对得上。

### 二、为什么先只写这半（不跑迁移）

上游那条用例做两件事：①配父子并收集冲突；②对一致的那些跑迁移再验一遍。

**①本身是完全独立的判据**（不经过 v3→v4 迁移），而且它的三个数是**语料的性质**。
先钉住这半，等于先证明"本仓读得懂这批真实日志"；②（迁移等价）再单独加，
失败时就不会分不清是"读不懂"还是"迁不对"。

### 三、机械修复四处（都不是设计问题）

| 报错 | 修法 |
|---|---|
| `SessionJsonObject` 无 `Set` | 用 `With(key, value)`（不可变对象） |
| `released v2 row 0 lacks required field seq` | 上游 `restoreFixture` 会给缺 `seq`/`time` 的行**补默认值**；照做 |
| `SessionJsonNull` 无无参构造 | `SessionJsonNull.Instance` |
| `CS0136` 局部变量重名 | 改名为 `fields`/`stamped` |

### 四、状态

`Catalog.Tests` **46 / 46**；全仓基线待下次刷新（本轮 +1）；
`C138` 的语料对齐已完成，**迁移等价那半仍欠**，故仍 `gap`。

---

## 119. `corpus.spec` 的判定全部复活：对齐 / 迁移等价 / 冲突拒收

### 一、三条断言都跑起来了

`CorpusTests` 现在 **3 条**，全部跑在**真实语料**上（199 份 v3 日志、25 对父子）：

| 用例 | 断言 |
|---|---|
| `PairsEveryRecordedParentWithItsChildrenAndFindsEveryClockConflict` | **25 / 1 / 24**（§118） |
| `MigratesConsistentPairsToTheMappedEvents` | 一致的对：迁移产物 == 源事件逐条过 `MapEventMessages` + `RewritePluginSource` + `LiftToolResult` |
| `RefusesPairsWhoseRecordedClocksConflict` | 冲突的对：迁移**必须抛** |

### 二、两个"我写错"的地方（都是期望值/触发点）

1. **期望值忘了先过迁移**：第一次比的是**源事件**，于是第一个不一致就是
   `source.kind` 在期望里是 `plugin`、在实际里是 `system-prompt`——**正确写法是 `parent.Events.Select(MigrateEvent)`**；
2. **冲突在 `Finish()` 才判**：我先只 `DecodeRow` 一行就期待抛，结果 `Record.Exception` 拿到 `null`。
   走完整条（decode 全部 + `Finish()`）才抛。

两条都不是产品缺陷，是**我漏了上游用例的步骤**。它们的报错都很直白，所以各一轮就改对了。

### 三、还差的一处（明确）

上游还有第三个断言分支：把子会话的 `createdAt` **对齐**成父目录里记录的值后，迁移仍要成功且等于
"产物 + version 4"。本仓没写——它需要一个"**只改时钟**的子会话变体"，用来证明**只有时钟参与冲突判定**。

`C138` 仍 `gap`，但缺口现在写得很小：**aligned 变体** + `validation.spec` 里那三条无形状记录（与 `C150` 同源）。

### 四、状态

`Catalog.Tests` **48 / 48**（实测；我先写了 49，被测试输出纠正）；`dotnet build Dsh.slnx` 0 警告 0 错误；
账本 **201**（178 accepted / 18 gap / 5 resolved）。

---

## 120. `corpus.spec` 完整移植（四条判定）；`C138` 只剩一条

### 一、补上 aligned 变体

`AlignedClocksMigrateEvenWhenTheRecordedCopyConflicts`：把冲突子会话的时钟**对齐**成父目录里记录的值，
迁移必须**成功**，且产物等于"父事件过一遍迁移"、头升到 v4。

**它证明"只有时钟参与冲突判定"**：同一份语料、同一批事件，只换时钟这一个值，拒收就变成功。
若别处还藏着参与判定的字段，这条会红。

实现上给 `V4.ChildSource` 加了个 `childCreatedAt` 覆盖参数（省略时仍取产物头的值）。

### 二、`corpus.spec` 现在四条判定全在

| # | 判定 |
|---|---|
| 1 | 对齐与冲突：**25 / 1 / 24** |
| 2 | 一致的对 → 迁移等价 |
| 3 | 冲突的对 → 必须抛 |
| 4 | **时钟对齐后 → 必须成功** |

`CorpusTests` 4 条，全部跑在**199 份真实日志 / 25 对父子**上。

### 三、`C138` 的剩余缩到一条

四条 spec 的现状：`migration` ✓（§111/§113）、`catalog-completion` ✓（§114）、`corpus` ✓（§118–§120）、
`fork` 有 `ForkResultTests.cs`、`validation` 有 `ValidationTests.cs`。

**只剩 `validation.spec` 里"三条无形状记录"那一部分**——它与 `C150` 同源：**要能注入"拒绝"才测得到**。
那不是夹具问题，是**注入点**问题。

### 四、状态

`Catalog.Tests` **49 / 49**（实测）；账本 `C138` 标题已改为只剩那一条；
`dotnet build Dsh.slnx` 0 警告 0 错误。

---

## 121. `C138` 结账：四条 spec 都已覆盖

### 一、按名字核对，缺口不成立

| spec | 覆盖在哪 |
|---|---|
| `migration` | §111 / §113（四代整链 **4/4**） |
| `catalog-completion` | §114（子会话事实确定性追加）；§118/§120 的语料用例也走 `ChildrenCatalog` |
| `corpus` | §118–§120 **完整**（25/1/24、迁移等价、冲突必抛、对齐必通），跑在 **199 份真实日志**上 |
| `validation` | 本仓 `ValidationTests.cs` **8 条** ↔ 上游 8 个 `it`，**逐条同名** |
| `fork` | `ForkResultTests.cs` |

"四个 spec 未移植"这个说法来自更早的批次笔记，**已经过期**。

### 二、判据强度分开写（这是本条的诚实部分）

- `corpus` / `migration` / `catalog-completion`：**本轮亲手移植并跑绿**，有具体数值（4/4、25/1/24、切点 8…）；
- `validation` / `fork`：**按测试方法名一一对应**得出的结论，**没有逐条核对语义**。

这条区别写进了 decision。若将来发现某条语义不同，**应该改回 `gap`，而不是说本条从未成立**——
把"名字对应"当成"语义对应"，正是今天 §102 栽过的那个坑（用例因为错的原因变绿）。

### 三、状态

账本 **201**：178 accepted / **17 gap** / **6 resolved**；验收表同步。
`Catalog.Tests` **49 / 49**；`dotnet build Dsh.slnx` 0 警告 0 错误。

---

## 122. `C151` 结账：那条"C# 会拆包"的判断**是错的**

### 一、先做一个决定性实验

`C151` 说："以 `AggregateException` 结束的 Task 在 await 时会被拆包，调用方只拿到第一层内层异常，errors 集合丢失。"

新用例 `TwoSimultaneousFailuresSurfaceTheWholeAggregate`：让**两个**句柄同时失败，看 `await` 交出什么。

```
AggregateException || first refused ; append seq mismatch for "second": expected 0 at index 0, got 1
```

**两条都在。** 集合没丢。

### 二、机制（为什么原判断错了）

`TaskAwaiter.GetResult` 只在任务里**恰好一个**内层异常时把它拆出来；而 **async 方法里显式 `throw` 的
`AggregateException`** 会被任务再包一层，于是"唯一的内层"正是那个聚合本身——拆出来的结果就是它，
`InnerExceptions` 原样保留。

旁证：相邻的单失败用例（`ServiceFlushAggregatesFailures...`）本来就断言 `AggregateException` 并一直通过；
如果原判断成立，它在单失败时就该拿到 `IOException` 而失败。

### 三、前提什么时候会重新成立（写清，免得将来误判）

若实现改用 `Task.WhenAll`：它的聚合在**单失败**时会被拆成内层异常。那时"调用方 `catch (AggregateException)`
抓不到"才成立——**但也只影响异常类型，不丢信息**。

### 四、状态

`Dsh.Session.Persistence.Jsonl.Tests` **372 → 373**；
账本 **201**：178 accepted / **16 gap** / **7 resolved**；验收表同步；
`dotnet build Dsh.slnx` 0 警告 0 错误。

---

## 123. `C145` 结账：竞态修好之后，"复现"不再是可用的判据

### 一、为什么不能靠复现

原缺口：销毁期遍历服务表是竞态的（阻塞等待 + 无锁快照）。换成 `ConcurrentDictionary` 之后，
`InvalidOperationException: collection modified` **在构造上不可能再发生**——所以"复现它"这条路永远走不通。

**能确定性判的是它的替代保证**：`SnapshotStore()` 返回**拷贝**。

### 二、两条用例（`ReflectSnapshotTests`）

| 用例 | 判据 |
|---|---|
| `SnapshotIsACopyThatLaterWritesCannotChange` | 取快照 → 注册 → **再取一次** → 第一份仍是 1 条 |
| `EnumeratingWhileOtherFibersRegisterDoesNotThrow` | 持续注册 + 2000 轮整份遍历快照，不抛 |

### 三、变异（第一版没红——这条教训比结果重要）

第一版只查"注册之后第一份没变"。变异（改成复用同一个 `List` 的活视图）**没有红**：
因为活视图是在**第二次调用 `SnapshotStore()`** 时才被清空重填的，而第一版没有在第二次调用之后再回头看第一份。

**改成"再取一次快照之后再断言第一份"**，变异立刻红（另一条仍绿）。这正是今天反复出现的形状：
**判据必须断言"那个具体的坏结果"，而不是一个近似的相关现象。**

### 四、附带

`ReflectService` 加了 `InternalsVisibleTo("Dsh.Cordis.Tests")`——`SnapshotStore` 是 internal 的拆除期原语，
不开放可见性就只能测代理指标。

### 五、状态

`Dsh.Cordis.Tests` **52 → 54**；`dotnet build Dsh.slnx` 0 警告 0 错误；
账本 **201**：178 accepted / **15 gap** / **8 resolved**；验收表同步。

---

## 124. `C150` 结案：那一支**不可达**，不是"没写判据"

### 一、核实到抛出类型

`ValidateStoredEvents` 的 `catch (SessionFormatUnsupportedException) { throw; }` 只包住 `Adopt(@event)`。
`Adopt` 的全部内容是两次校验：

```csharp
SessionEventValidation.ValidateEventData(@event, …);
SessionEventValidation.ValidateSurfaceMetadata(@event);
```

而 `SessionEventValidation.cs` 里**所有 `throw new` 都是 `InvalidOperationException`**（逐条看过）。
**所以这个 catch 永远不会命中。**

### 二、为什么上游能命中，本仓不能

上游的 `adoptSessionEvent` 对 **JS 对象惰性求值**——它的测试用 `{ get data() { throw passthrough } }`，
让格式拒绝在 adopt 期间才冒出来。本仓的事件进到这里之前**已经是类型化的 `SessionEvent`**：
解码发生在读路径，那里的格式拒绝**已经原样透传**（h2c 的翻译点 + 后端读路径）。

**这不是"移植漏了判据"，而是"这个形态在本架构里不存在"。**

### 三、处置

在代码处加了注释：**不可达 + 为什么不可达 + 仍保留作为前向保险**
（若将来某个校验器开始抛格式拒绝，这里依然不会把它误包装成"日志损坏"）。

账本 `C150` 从 `gap` 改判 **`accepted`**：它是**契约性保留**，两种处置（留着 / 删掉）都不影响可观察行为。
若维护者倾向删除，那也是一次正确的清理。

### 四、状态

`dotnet build Dsh.slnx` 0 警告 0 错误；
账本 **201**：**179 accepted** / **14 gap** / 8 resolved；验收表同步。

---

## 125. `C139` 分类更正：它本来就是 accepted

### 一、先核实条数

`C139` 的 decision 写着"两处各自照抄上游的形状，不抽公共函数……由 `SourcesTests` 的 59 条钉住"。
**但它的状态是 `gap`。**

实测：`dotnet test --filter FullyQualifiedName~SourcesTests` → **59 / 59 通过**（与写的 59 完全一致）。

### 二、所以是分类错了

`gap` 的含义应是"**上游有、本仓没有**"。这条是"**上游就是这样、本仓照抄，并且有 59 条判据钉住**"——
属于**接受项**。decision 里的理由早就写对了，**状态标错**。

已改 `accepted`，并把实测条数写进 decision。

### 三、这条错误的形状（值得记）

今天已经出现过三次同类：`C143`（标题写"暂缺"其实已启用）、`N013`（标题写"未移植"其实已落码）、
`C139`（状态写 `gap` 其实已接受）。

**共同点**：正文/理由是对的，**标签是旧的**。而读账本的人先看标签（§105）。

### 四、状态

账本 **201**：**180 accepted / 13 gap / 8 resolved**；`check` 硬错误 0；验收表同步。

---

## 126. 一次分类清扫：`C140` `C136` `C137` 都不是 gap——**gap 只剩 10 条**

### 一、清了三张错标签

| 条目 | 原状态 | 实际 | 依据 |
|---|---|---|---|
| `C140` | `gap` | **accepted** | decision 原文就写"照抄位置"；`Testing.cs` 在位 |
| `C136` | `gap` | **accepted** | 两种入口都在位（`Migration.cs:35` 的 `Declaration` + `.Create(children)`） |
| `C137` | `gap` | **accepted** | 两份实现是照抄上游的取舍，且有"与第一份无关"的 68 条对照 |

### 二、顺手纠正一个过期数字

`C137` 的 decision 写"61 条"，**实测 68 条**（后来批次又加过用例）。性质不变，数字改了。

### 三、清扫后的 gap 清单（10 条，全部是"上游有、本仓没有"）

```
C020  C047  C057  C059  C067  C083  C115  C119  C143  N013
```

- **设计上不做但确有缺口**：`C020`（HMR）、`C047`/`C059`（`!!js`）、`C067`（模块型配置）、`C083`（文件读路径）、`C119`（typert）；
- **被前置阻塞**：`C057`（B4 配置 schema）、`C143`（消息解释器表依赖未移植的包）、`C115`（要深拷贝 seam）；
- **缺判据**：`N013`（代码在，跨代等价那条没有牙齿）。

**这 10 条每一条都能说清"上游有什么、本仓没有什么"**——这才是 `gap` 该有的形态。

### 四、今天在账本上修的四类错

1. **标题过期**（`C143` 写"暂缺"其实已启用、`N013` 写"未移植"其实已落码）；
2. **状态标错**（`C139` `C140` `C136` `C137` 都是"已照抄"却记 `gap`）；
3. **数字过期**（`C137` 61→68、`C138` 说"四个 spec"其实只剩一条）；
4. **判据假绿**（§102 的用例因错的原因通过，已撤回）。

### 五、状态

账本 **201**：**183 accepted / 10 gap / 8 resolved**；`check` 硬错误 0；验收表同步；
`dotnet build Dsh.slnx` 0 警告 0 错误。

---

## 127. `N013` 的牙齿：手写 v4 行这条路走不通，改走"用编码器生成孪生"

### 一、这一轮试了什么

按 §92 定的方向（该用 **v2 vs v4**），在 `SessionSnapshotComparisonTests` 里加了
`AV2LogAndItsV4TwinNormalizeEqual`：两条日志都是**手写 JSON 串**，差别在
**`user/message` 的挂载位置**（v2 直挂 `data`、v4 收进 `data.message`）。

### 二、四次失败（每次都由格式层指名规则）

| 报错 | 含义 |
|---|---|
| `format v2 surface before first step cannot acquire a system head…` | `replace` 把 `turn/start` 换掉了 |
| 同上（改 `append` 后） | 消息在 `step/start` **之前**——v2 不允许 |
| `format v4 message requires a producer-owned source kind` | **v4 手写行对 `source` 有额外要求** |

（中间还有两次是我自己的字符串拼接把 C# 字面量弄坏的，与产品无关。）

### 三、结论：**手写 v4 行不是可靠路径**

v4 那一侧对 `source` 有"生产者所有"的校验，而这条校验的触发条件与 v2/v3 的源形不同——
**手写一串 v4 JSON 要同时猜中四五个约定，成本已经超过用编码器生成**。

正确路径（下一轮）：**v4 孪生用本仓的编码器生成**（`V4.Row` + 当前目录的 `EncodeCurrentEvent`，
或者干脆用 `V4.Restore` 造产物再逐行编码），**只手写 v2 那一侧**——v2 的形我已经能一次写对
（这一轮它先过了）。

### 四、诚实记账

- 改动已**全部回滚**（`git checkout`），`Dsh.TestSupport.SessionSnapshot` 回到 **6 / 6 全绿**；
- `N013` 仍 `gap`，decision 里补上"手写 v4 行此路不通 + 下一轮走编码器"；
- **没有留下任何红用例或半成品**。

### 五、状态

`dotnet build` 0 警告 0 错误；账本不变 **201**（183 accepted / 10 gap / 8 resolved）。

---

## 128. `N013` 的牙齿到位：v2 手写 + **v4 由编码器生成**，变异只红这一条

### 一、做法

```csharp
var v2 = HeaderOfGeneration(id, 2) + "\n" + TurnStart + "\n" + StepStart + "\n" + v2UserMessage;  // 手写
var v4 = EncodeAsCurrent(v2);   // 过一遍当前目录 → 再用 EncodeCurrentHeader/EncodeCurrentEvent 编回文本
Assert.Equal(normalized[0], normalized[1], StringComparer.Ordinal);
```

`v2UserMessage` 是 **v2 形状**：消息字段直挂 `data`；v4 那一侧由编码器产出 `data.message`。

### 二、变异（§89 的洞就在这里被补上）

把 `NormalizeSessionSnapshots` 里的 `PrepareForComparison(rawLog)` 换成 `rawLog`（**跳过迁移**）：

```
AV2LogAndItsEncoderGeneratedV4TwinNormalizeEqual [FAIL]   ← 新用例红
失败! - 失败: 1，通过: 6                                  ← 旧那条"两侧同形"和其余 5 条全绿
```

**「只有这条红」正是"有牙齿"的定义**：旧用例的同形夹具去掉迁移也不会红（§89 记过），
新用例挑的是一对**形状真的不同**的日志。

### 三、为什么 v4 那侧必须生成

§127 手写 v4 撞了四次：`replace` 换掉 `turn/start`、消息必须在 `step/start` 之后、
**v4 的 `source` 还有"生产者所有"的校验**。**编码器知道全部约定，手写要同时猜中四五个。**

### 四、状态

`Dsh.TestSupport.SessionSnapshot` **6 → 7 全绿**；
账本 **201**：183 accepted / **9 gap** / **9 resolved**；验收表同步；
`dotnet build Dsh.slnx` 0 警告 0 错误。

---

## 129. `C115` 第二半第一刀：进日志之前的**脱钩**（容器层）

### 一、把上游那一句拆成两件事

上游 `Session.append` 里只有一行 `dataSnapshot = snapshotJsonValue(data)`，它同时给两个结论：
**「这份数据不是 JSON」→ 拒**，以及**「进日志的是拷贝」→ 与调用方的可变态脱钩**。
本仓此前只做了前半（`JsonSerializable.Validate`，§72），于是：

```csharp
var blocks = new List<ContentBlock> { new TextBlock("a") };
session.Append(userMessage(blocks));   // _log.Add(evt)，存的是原对象
blocks.Add(new TextBlock("b"));        // ← 日志跟着变，而日志是要落盘给别人读的
```

**"具名 record 所以是值语义"这句话是错的**：record 的值语义只到第一层，
`IReadOnlyList<ContentBlock>` 的静态类型挡不住运行时的 `List`。

### 二、落码四件

| 位置 | 做了什么 |
|---|---|
| `JsonSerializable` | `Walk` → `Copy(value, depth, ancestors, out copy)`；`Validate` 与新增的 `Capture` 共用同一趟遍历（上游同样是"一次往返、两个结论"）。容器一律换成新的 `Dictionary`/`List`，**键序按遍历顺序保留**（它决定写盘字节序）。 |
| `Dsh.Ai.Messages.Message.Detach()` | 五种消息子类各一条重建规则：`Content` 换新数组，来源也重建（`ModelMessageSource.ReplayState` 里的 `ReplayEnvelope.Blocks` 换新列表）。**默认分支抛**：新增子类若带来新的可变面而这里静默返回原对象，脱钩会失效且没有用例会红。 |
| `SessionEventSnapshot.Capture(evt, subject)`（新文件，`internal`） | 一张清单，四类可变面：消息内容列表、`SourceEventSeqs`/`Stream`、`EpochHeader.Tools`/`LlmCallConfig.Stop`、两个无类型出口（走 `JsonSerializable.Capture`）。**默认分支抛**，"没有可变面"的类型必须显式登记在 `ImmutableSurfaceTypes`。 |
| `Session` 两处接线 | ① `AppendCore`：校验之后、提交之前脱钩（顺序与上游"先快照再校验"等价——`Capture` 里重新判一次同一张清单）；② `Create(seed)`：`restore` 不复制（对齐上游 `adoptSessionEvent` 的"独占"前提），非 restore 的种子连嵌套集合一起脱钩。 |

### 三、一条既有用例因"复制真的发生了"变红

`SessionTests.SeededReplay_ReproducesTheHistoryAndAppendsOneMarker` 原本写的是
`Assert.Equal(original.SnapshotEvents()[index], seed[index])`——**它成立的前提是"种子没被复制"**
（record 对 `Content` 做引用比较）。脱钩一落，它立刻红。

**红的原因正是证据**，不是回归。改法是逐字段比到内容块一级（块本身是标量 record，按值相等），
并在注释里写明"上游这里是 `toEqual`，本仓不能拿记录相等性充当深相等"。
顺带发现这条用例**当初的注释就已经写对了**（"上游断言的是深相等"）——
写对了注释、写错了断言，两者在"没有复制"时恰好同结论。

### 四、变异（三次，各红各的）

| 变异 | 结果 |
|---|---|
| `AppendCore` 里 `Capture(evt, subject)` → `evt` | **3 红**：content / meta / stream 三条 append 用例；种子用例与守卫用例仍绿 |
| `Create(seed)` 里 `Capture(...)` → `seed[index]` | **2 红**：`ASeedIsDetachedFromTheCallersListsToo` + 既有 `Fork_..._AndDetachesTheSeed`（后者原本靠"外壳不是同一对象"才绿） |
| `ImmutableSurfaceTypes` 去掉 `TurnStartEvent` | 守卫用例 **`EveryEventTypeIsEitherDetachedOrExplicitlyDeclaredImmutable` 红**（另有一批红是因为 `Capture` 对未登记类型抛——fail-closed 生效） |

三次都**改调用点/登记表**，不带 `--no-build`，先确认编译 0 错误。

### 五、守卫用例（新增的第 5 条）

脱钩判据面是一张清单（AOT + trim 下不反射遍历），清单最容易腐化的方式是
**"新增一种事件、没人判断它有没有可变面"**——那时脱钩静默失效且没有用例会红。
所以有一条用例枚举程序集里全部具体 `SessionEvent` 子类，断言：
① 每个类型都在 `DetachedTypes ∪ ImmutableSurfaceTypes` 里；② 两边不重叠（重叠意味着规则分叉）；
③ 登记表里没有孤儿（删掉事件类型后留下的名字）。
`DetachedTypes` 与 switch 分支并存是刻意的——**switch 是行为，清单是判据**，
而守卫用例抓的正是"两边都没改"这唯一靠人记住会漏的一步。

### 六、仍然共享的三处（所以 `C115` 仍是 gap）

`ReplayEnvelope.Response` / `ReplayEnvelope.Blocks` 的元素、`ToolSchema` 内部的
`IReadOnlyDictionary`、`AssistantStreamRecord` 里的 `StreamChunk`。
它们的静态类型要么是 `object`、要么由生产者独占构造；逐层复制需要"这是不是一棵 JSON 树"的判据，
而那个判据在 `Dsh.Session.Json`（**依赖方向不允许 `Dsh.Session` 引用它**）。
**不把这三处说成"已脱钩"**：`C115` 保留 `gap`，decision 里写清剩下的边界。

### 七、状态

`Dsh.Session.Tests` **302 → 307 全绿**（5 条新用例）；23 个测试工程 **3169 通过 / 0 跳过 / 0 失败**；
`dotnet build Dsh.slnx` 0 警告 0 错误；账本 **201**（183 accepted / **9 gap** / 9 resolved，`C115` 标题与 decision 已重写）。

⚠️ **报数再次踩到残缺汇总**：批量跑 `Dsh.Llm.Tests` 报 **77**，单独重跑 **96**（差 19）。
合计是**按逐工程、对可疑工程单独重跑之后**的 3169，不是批量脚本那一行相加的 2994。

---

## 130. 跨进程 e2e 基建 + 第一条**真两进程**用例（`lease.two-process`）

### 一、为什么现在做，以及为什么只做一条

`B3.1h2s` 当初把三条 e2e 一起判成"不移植"，理由是它们都要测试基建：
① 真实双进程；② 打包产物里的 worker 入口；③ 真实装载器与卸载时序。
三条代价不同：②在本仓根本没有对象（没有 worker，`C167`），③要等 B4 的装载器落地，
**只有①是今天就能做、而且做了立刻能补上一个判据空洞的**。

那个空洞很具体：`C165` 把锁身份从"描述符 `fstat` 对路径 `stat`"退成"路径对路径"，
而"**跨进程**排他"这条**在任何进程内用例里都不可能验证**——同一个进程里两次打开走的是
同一份共享状态，绿不代表任何事。既有那条 `JsonlLeaseCrossProcessTests` 用 PowerShell
假扮持有者，它证明的是"Windows 那条实现用的是命名信号量"这个**实现细节**：
产品哪天把锁挪到别的机制上，那条用例**仍然绿**。

### 二、夹具：一个真的跑产品的第二个进程

新增 `test/Dsh.TestSupport.LeaseHolder`（Exe，非测试工程，不进条数统计）：

```csharp
var service = new JsonlSessionService(JsonlPhysicalFileSystem.Instance, args[0], JsonlCompression.None,
                                      new HolderFormatAdapter());
var handle = await service.CreateAsync(header);
await handle.AppendAsync([ turn/start(seq 0), turn/end(seq 1) ]);
await handle.FlushAsync();
Console.Out.WriteLine("holding");   // ← 父进程等的是这一行，不是一段时间
await Task.Delay(Timeout.Infinite); // ← 永不关闭句柄，直到被杀
```

对上游 `tests/fixtures/lease-holder.mjs` 的对应关系是逐句的：`ctx.plugin(...)` + `create` +
`append` + `write('holding\n')` + `setInterval`。差别只有一处：本仓的生产接线（B4 装载器）
还没移植，所以格式适配器由夹具自己提供——`IJsonlGenerationFormatAdapter` 本来就该由
**创建后端的人**给，这不违反"不要第二份实现"。

### 三、用例四步（`JsonlTwoProcessServiceTests`）

| 步骤 | 断言 |
|---|---|
| ① | holder 活着时 `OpenAsync(Write)` 抛 `SessionAlreadyOwnedException` |
| ② | `OpenAsync(Read)` 不受影响，读到 `[0, 1]` |
| ③ | `Assert.False(holder.HasExited)`——否则 ① 可能只是"它已经退出了" |
| ④ | `Kill()`（`TerminateProcess` / `SIGKILL`）后**立即**写打开成功，追加 seq 2，读回 `[0, 1, 2]` |

**①与④互为对照**：只看①，任何原因造成的同一个异常（包括我们自己进程里没清干净的记账）
都能让它绿；④走同一条代码路径、同样的调用形态，结论却相反，于是①的拒绝只能归因到
"另一个进程此刻持有"。**不断言"多快"**：上游措辞是 "no waiting period"，观测量是
"能不能接管"，加毫秒上限会把用例变成机器负载的测量。

### 四、变异（两次，第二次推翻了我自己写的注释）

| 变异 | 结果 |
|---|---|
| 夹具在打印 `holding` **之前** `CloseAsync()`（等于不持锁） | ①红——**有牙齿**，而且红的是"服务面"而不是"夹具没跑起来" |
| 夹具去掉 `FlushAsync` | **仍然全绿** |

第二条是这一轮最有价值的发现：我在夹具与用例的注释里都写了"必须 flush 才能跨进程可见"，
**那是猜的**。实测这个后端的 append 落定就物化，`[0, 1]` 读得到。
处理方式不是删掉 flush，而是**改口**：flush 留着，理由换成契约——
`ISessionHandle.AppendAsync` 明确允许"后端在 Append 背后缓冲或攒批物理写"，
那时跨进程可见性只能由 flush 承诺，去掉它等于把判据挂在一个可以合法改变的实现细节上。
**"注释里的因果"和"跑出来的因果"是两件事**，这一条只能靠变异分出来。

### 五、定位与拆解（都踩过）

- **夹具路径**从测试自己的输出目录向上找 `Dsh.slnx`，再拼
  `test/Dsh.TestSupport.LeaseHolder/bin/<配置>/net10.0/`；配置从 `AppContext.BaseDirectory` 里取，
  `-c Release` 也能找到。不用 `..\..\..\`——点的个数随输出目录深度变化，改一次结构就静默指向别处。
- **测试工程对它只加 `ReferenceOutputAssembly="false"` 的 ProjectReference**：只要构建顺序，
  不要程序集引用（它是另一个进程，不是本进程要调用的代码）。
- 拆解时 `Kill(entireProcessTree: true)` + 30 秒上限，且**拆不掉不改变用例结论**。

### 六、状态

`Dsh.Session.Persistence.Jsonl.Tests` **373 → 374 全绿**；新工程进 `Dsh.slnx`
（非测试工程，基线表记 `—`，条数不变）；23 个测试工程 **3170 通过 / 0 跳过 / 0 失败**；
`dotnet build Dsh.slnx` 0 警告 0 错误。
`C165` 的判据 ③ 从此有**产品级**跨进程证据；另两条 e2e **仍不移植**，理由不变（`B3.1h2s`）。

---


## §131 目录装配的位置参数接反：`RestoreCurrent` 从未执行（`C143` 的差集终于造出来了）

### 一、起点：§104 留下的任务

`C143` 的定性是"上游那一步在本仓被前移"——**逻辑论证成立、判据面没核过**，所以一直是 `gap`。
§104 写下的下一个动作是"读两侧判据清单逐项对"。这一轮就是从那里开始的：
把活会话恢复路径的 throw 与格式层 decode 的判据并排看，找出"只有活会话有"的那一格。

### 二、先证伪一条：序号空洞这条差集**不成立**

第一版探针用"行序号不从 0 起"。结果两层报**同一句**：
`released v2 row 1 has seq gap (expected 1, got 2)`——因为 v4 编解码器复用 v2 的行扫描器，
格式层在解码阶段就拒了，走不到重建。探针删除，结论记进 §103 那一族
（**"两层都报同一句"就是"这条缝不存在"的直接证据**）。

### 三、真差集在 `Relationships.cs` 的一处提前 return

`Dsh.Session.Format.V3ToV4/Relationships.cs` 的 `Tool(...)` 开头：

```csharp
if (@event.Type == "tool/result" && @event.Get("surfaceOp") is not SessionJsonString { Value: "append" })
{
    RequireTurn(@event.Type);
    return;
}
```

即"非 append 的 `tool/result`"在格式层**只查"此刻有开着的轮次"**就返回了。
而活会话的 `SurfaceFolding.AssertToolResultRewrite` 对同一件事查三条：
**必须只替换一个当前节点**、**被替换的必须是工具结果**、**除内容之外不许改**。
`grep` 那三句错误文案，全仓只命中 `Dsh.Session`——格式层没有任何对应判据。

于是夹具很清楚：表面走到 `[1:a, 2:b]`，第四条用 `replace(1..2)` 把**两个节点**换成一个工具结果。
格式层放行，活会话必须拒（`shadowed.Count != 1`）。

### 四、用例写好了却**不红**——病灶不在夹具

`ToolResultReplacementParityTests` 的第一版红在"`validation: 'current'` 那一遍没抛"。
探针三步取证（§9 的做法：先让形状暴露，别猜）：

1. `tool/result` 那行编解码往返后的形状 —— `op=replace(1..2) src=1,2`，**完全正确**；
2. 直接把解码出来的四条事件喂 `SurfaceFolding.Fold` —— **抛了**，而且正是那句
   `must rewrite exactly one current node`；
3. 剩下的差别只在"谁调用了它"。

读 `SessionFormatCatalogAssembly.Options`：

```csharp
RestoreCurrentHeader,
RestoreTransformedCurrent,   // ← 第 5 个位置，类型是 Func<SessionFormatArtifact,…>
RestoreCurrent,              // ← 第 6 个位置
```

而 `SessionFormatCatalogOptions` 的声明顺序是
`RestoreCurrentHeader, RestoreCurrent, RestoreTransformedCurrent, CurrentEncoder`。
**第 5/6 个实参互换了。** 上游 `generated.ts` 是对象字面量（键名匹配、顺序无关），
C# 是位置记录——"逐字照抄上游的书写顺序"在这里正好把两个同型委托装反。

后果比"少一条校验"更难受：

| 调用方给的 | 实际执行的 |
|---|---|
| `validation: 'current'` | 只还原（`ReleasedV4Validation`）——**活会话重建一行没跑** |
| `validation: 'transformed'` | 还原 **+ 重建**（多跑了一步，方向相反） |

两条路都能读到东西，所以**没有任何用例会红**。§100 记的"已启用、无副作用"两句都不准：
它一行都没执行过，而它有副作用——**会拒迁移语料**（这一点在修好之后立刻显形，见第六节）。

### 五、修法与两次变异

改成命名实参，并把成因写在调用点上方（同型实参靠顺序传，是这一族错误的土壤）：

```csharp
RestoreCurrent: RestoreCurrent,
RestoreTransformedCurrent: RestoreTransformedCurrent,
```

| 变异 | 结果 |
|---|---|
| 换回接反的两个实参 | 差集用例**红**（`Assert.Throws` 没抛）——**接线本身有牙齿** |
| 拆掉 `SurfaceFolding` 里那句 `AssertToolResultRewrite(...)` 调用 | 同一处**红**——证明红的是**那三条规则**，不是别的检查先抛 |

用例两侧都断：`ReleasedV4Validation.RestoreReleasedV4Artifact` **放行 4 条**（格式层真的看过它），
`Restore(Current)` **抛**且断言到具体规则句。只断"抛了"证明不了活会话是唯一裁判——
格式层也可能先抛（§103 那次就是被这条绊倒的）。
⚠️ 还有一处差点写成假判据：对 **v4** 产物走 `validation: 'transformed'` 是 `identityArtifact`
（`SessionFormatCatalog.cs:159-167`，与上游 `catalog.ts:134-140` 一致），
拿它当"格式层接受"等于什么都没断言。所以"格式层放行"这半边**直接调校验器**，不经那条 identity 路径。

### 六、修好之后立刻顶出一个真缺陷：`C169`

六份 v0/v1/v2 语料（`CorpusTests` 两条、`CatalogChainTests` 的 PTC 链式用例 0/1/2 三档）全部转红：

```
System.NotSupportedException : message source kind "runtime-context" is not bridged (C153)
System.NotSupportedException : message source kind "ptc-mode" is not bridged (C153)
```

这不是新引入的，是**被接反的接线盖住的**。两类来源两种缺法：

- `runtime-context` 是**核心自己**产出的 kind，带上游 `ContextFormed` 整套 `form` 面
  （`instructions` / `catalog` / `snapshot`+`sections` / `notice`+`summary` / `relay` / `recall`）。
  本仓 `MessageSource` 按 §15 只做了 `kind`；
- `ptc-mode` 是**插件**用上游开放的 `MessageSourceMap` 声明的私有 kind，本仓把层次建成封闭的，只能拒（`C153` 那一族）。

处置（登记为 `C169`，`gap`）：

- 六处断言的是**迁移出来的值**，改用 `Transformed` 口径——上游自己的迁移子套件就是
  `restoreTransformedCurrent`（`session-format-v2-to-v3/tests/catalog.ts:16`）。行为与"修之前"**逐位相同**，
  只是不再假装自己验过重建。
- 新增 `UnbridgedSourceTests`：一条真观测——两个 kind 现在**确实读不回来**，且拒在哪个名字上。
  它是 **tripwire**：桥落地那天它会红，届时翻成"放行"并把 `C169` 改 `resolved`。
  **不写成 `Skip`**（跳过会静默躺在那里），**也不写成"缺陷即预期"的 `Assert.Throws` 了事**——
  断言里带上 kind 名，桥一接上就必然对不上。

### 七、状态

`Catalog.Tests` **49 → 53**（2 条差集/tripwire + 2 条 tripwire 参数化），
23 个测试工程 **3174 通过 / 0 跳过 / 0 失败**；`Persistence.Jsonl` 374、`SessionSnapshot` 7 均实测全绿；
`dotnet build Dsh.slnx` 0 警告 0 错误。台账 **202 条（183 accepted / 10 gap / 9 resolved）**。

`C143` 仍 `gap`，但性质变了：**它现在有判据**，而判据证明的恰好是
"本仓的活会话重建读不全迁移产物"——缺口挂在 `C169` 上，`C143` 自己只剩第一半
（`imageOffloadProjection`，依赖未移植的 `dsh-compaction-image-offload`）。

---
## §132 消息来源的 `form` 面与开放 kind：桥从"只认五个"改成"认得就建模、认不得就原样留着"（`C169` 收口）

### 一、为什么必须动这一层

§131 修好目录接线之后，六份 v0/v1/v2 语料 + PTC 链式夹具立刻报
`message source kind "runtime-context"/"ptc-mode" is not bridged`。
继续"拒"下去意味着**迁移语料一份都读不回来**，而 `RestoreCurrent` 也永远只能看着格式层干活。
所以这不是"多加两个 kind"，是**换一条政策**。

### 二、读了一遍上游才看清的事：`MessageSourceMap` 是开放的

`interface MessageSourceMap { user, model, tool, 'system-prompt' }` 只是**基础映射表**。
二十来个包各自 `declare module '@deepseek-ai/dsh-llm' { interface MessageSourceMap { … } }`
往里加私有 kind：

| 包 | kind |
|---|---|
| `core/agent-loop` | `runtime-context` |
| `core/tools` / `ptc` | `tool-call` / `ptc-mode` |
| `context/agent-instructions` | `agent-instructions` |
| `context/session-reference` | `session-reference` |
| `goal/goal` | `goal` |
| `experimental/webhook` | `webhook` |
| … | 还有十来个 |

所以"核心只产出四种来源"这句话**只对基础表成立**；`runtime-context` 是核心自己产出的。
逐个建成封闭子类不可能（那要移植二十个包），而把字段丢掉等于抹掉"这条日志带过什么"。

### 三、政策：两条轴分开处理

- **`kind` 与 `form` 是两个判别面，都精确解析。** `form` 是上游的 `ContextFormed` mixin，
  六个形态：`instructions` / `catalog` / `snapshot`(带 `sections`) / `notice`(带 `summary`) /
  `relay` / `recall`。`fields` 才是不解释的部分。
- **建模的**：`runtime-context`（核心 kind，`form` 面齐全）、`plugin:<name>`（迁移自己产出的）。
- **不透明的**：其余一律 `OpaqueMessageSource(kind, rawJson)`——**整段原样留着**，写回时原样交出去。

**"不透明"不等于"什么都认"。** 字段一个都不解释，但一个字节都不丢；判据因此从"抛不抛"
变成**"往返之后字节相等"**。半懂指的是"读了一半、剩下的扔了"，这里没有这个动作。

### 四、`form` 为什么不在基础类上

上游把 `ContextFormed` 只混进声明了它的来源类型。本仓照做：`Form` 只出现在
`PluginMessageSource` / `RuntimeContextMessageSource` / `OpaqueMessageSource` 上。
理由具体到两个类型：`UserMessageSource` 与 `SystemPromptMessageSource` 是**无字段单例**，
给基础类加一个 `init` 字段，"唯一实例"就不再成立（`with { Form = … }` 会造出第二个）。

代价是"对任意来源取 form"不再是一次属性访问，于是有一个集中判别：

```csharp
MessageSources.FormOf(source) => source switch {
    PluginMessageSource p => p.Form, RuntimeContextMessageSource r => r.Form,
    OpaqueMessageSource o => o.Form, _ => null };
```

⚠️ 这里踩了一次 C# 语法：`public override X? Form { get; init; }` **不成立**——
重写不能给 get-only 的基成员添一个 `init` 访问器（`CS0546`）。把 `init` 放到基类又会
放开那两个单例。这也是"`Form` 只在子类上"的第二个理由。

### 五、写出的顺序就是判据

`EncodeSource` 现在按 `kind` → `form` → (`sections` | `summary`) 的顺序写出，与上游生产者
构造对象的顺序、以及 v0/v1 校验器里 `["kind","form","sections"]` 的白名单顺序一致。
往返（编码再解码）要逐字节相等，顺序差一格就不等——所以这一条有判据兜着，不是靠自觉。

`OpaqueMessageSource` 的写回是**解析它自己那段文本**，不重新拼字段：
重拼就意味着"本仓少认识的键会被悄悄丢掉"。

### 六、顺手补上的两处

1. **`ContextSummaries.Bound`**（上游 `CONTEXT_SUMMARY_MAX_CHARS` / `boundContextSummary`）：
   120 码元上限，超出时**省略号占掉最后一个位置**（`slice(0, 119) + '…'`）。
   口径按 UTF-16 码元，所以**截断点可能落在代理对中间**，本仓照抄这个口径——
   这条字符串要落盘，与上游逐字节可比比"好看"重要。
   ⚠️ 写这条用例时第一版期望值算错了（把切点写在两码元字符前面，切不出孤立代理），
   按码元数重新数才对——**期望值不许按直觉写**，这一族已经记过很多次了。
2. **`C115` 那一族的第四次**：`SnapshotMessageSourceForm.Sections` 是**调用方给的列表**，
   而 `Message.Detach()` 只换了 `Content` 和 `ReplayState.Blocks`。补进 `DetachSource`：
   两个带 `snapshot` form 的来源各自 `with { Form = new([.. Sections]) }`。
   这一处尤其容易漏——它藏在来源里，不像 `content` 那样一眼看见。

### 七、判据与变异

| 判据 | 落点 |
|---|---|
| 六个 form 往返**逐字节**相等 | `MessageSourceFormTests.RoundTripsEveryContextFormByteForByte`（6 条） |
| `sections`/`summary` 该在不在 | 四条：snapshot 缺 sections、notice 缺 summary、非 snapshot 带 sections、非 notice 带 summary |
| `form` 词汇表是闭的 | `RejectsAnUnknownForm` |
| 基础四种来源不许带 form | `RejectsAFormOnASourceThatCannotCarryOne` |
| 不透明来源**一个字段都不丢** | `MessageSourceBridgeTests.PreservesAnUnmodelledSourceVerbatim`（往返字节） |
| 不透明来源也能读出 `form` | `ReadsTheFormOutOfAnUnmodelledSource` |
| 活会话重建能读这两类来源 | `SourceBridgeRebuildTests`（`runtime-context` / `ptc-mode`，**两侧都断**：格式层放行 + `Current` 放行） |
| 六份迁移语料**真的**跑重建 | `CorpusTests` 两处 + `CatalogChainTests` 的 PTC 用例 0/1/2 已从 `Transformed` 翻回 `Current` |

| 变异 | 结果 |
|---|---|
| 去掉不透明分支（未知 kind 仍拒） | **8 红**（Catalog 6 + Json 2） |
| `snapshot` 写出时丢掉 `sections` | 1 红（往返字节那条；读侧那条仍绿——输入里还有 sections，正是"只判读"会漏的方向） |
| `DetachSource` 去掉 sections 脱钩 | 1 红（`MutatingTheCallersSnapshotSectionsAfterAppendDoesNotChangeTheLog`） |

### 八、还漏了一个夹具步骤（不是产品问题）

`CorpusTests` 的加载器只补 `seq`/`time`，漏了上游 `restoreFixture` 的另一段：
`request/header` 里 `tools: "{{tools}}"` 是**脱敏占位符**，上游遇到它就**删掉整个键**；
更老的"名字数组"形状则补成 v4 的 schema 对象。补上之后语料才合规——
之前报 `request header tools must be an array` 是**语料不合规**，不是产品不认。
又一次：**漏掉的这一步之所以一直没被需要，是因为 `Current` 从没跑过。**

### 九、状态

`Ai.Tests` **227 → 231**、`Session.Tests` **307 → 308**、`Json.Tests` **149 → 163**、
`Catalog.Tests` **49 → 54**；23 个测试工程 **3194 通过 / 0 跳过 / 0 失败**（逐工程串行实测）；
`dotnet build Dsh.slnx` 0 警告 0 错误。`C169` 改 `resolved`；`C153` 的政策随之收窄（decision 已更新）。

---
## §133 `C115` 剩下的三处：判据一直在同一层，只是没人接上去

### 一、先纠一条记错的理由

`C115` 从 §129 起就写着："三处仍共享——`ReplayEnvelope.Response` 与 `.Blocks` 的元素、
`ToolSchema` 内部的 `IReadOnlyDictionary`、`AssistantStreamRecord` 里的 `StreamChunk`。
逐层复制需要'这是不是一棵 JSON 树'的判据，**而那层判据在 `Dsh.Session.Json`
（依赖方向不允许 `Dsh.Session` 引用它）**。"

这句话看着合理，实际是错的，而且错得很典型：**我用"某一层的裁判够不着"替代了"这一层有没有裁判"**。

- 落盘裁判确实在 `Dsh.Session.Json`（`ClrJson.ToJson`，上游 `walkJsonValue`），够不着，对。
- 但 **append 期的裁判一直就在 `Dsh.Session` 自己身上**：`JsonSerializable.Capture`——
  §71/§72 就为 `meta` 与 `data` 写的，它做的就是"校验与深拷贝同一趟"，
  容器一律换成新的 `Dictionary`/`List`。这与上游 `snapshotJsonValue` 是**同一个函数的两半**，
  也正是脱钩需要的那个东西。

所以这一面从来不是"够不着"，是"没人接上去"。三处的收口全部落在同一层、
用同一个判据、**没有新写第二份**——这本来就是最省的做法，只是我先写了一个更贵的方案（把判据下移或引入接缝）。

### 二、接线的四处

`SessionEventSnapshot`（`Dsh.Session`，internal）里新增四个私有函数：

| 位置 | 之前 | 现在 |
|---|---|---|
| `DetachEnvelope` | `Blocks` 换新数组，**元素仍是调用方的字典** | `Response` 与每个 `Blocks[i]` 都过 `JsonSerializable.Capture` |
| `CopyToolSchema` | `Tools` 换新数组，**每个 schema 的 `parameters` 仍是调用方的字典** | 顶层新建 `Dictionary`（保住 `ToolSchema.Parameters` 的类型与键序），每个值过 `Capture` |
| `DetachStream` / `DetachRecord` | `Stream = [.. stream]`，**记录的成员列表仍是调用方的** | 三种压缩段各重建（`Dt`/`Texts`/`Args` 换新数组），`RawChunkRecord` 递归到 chunk |
| `DetachChunk` | 整个 chunk 原样共享 | `FinishChunk` 的 `ReplayState` 走 `DetachEnvelope`；其余六种判过是标量后共享 |

目标分支一律**默认抛**（`_ => throw new InvalidOperationException`）：
`AssistantStreamRecord` / `StreamChunk` 都是公开的抽象记录，插件可以加子类；
加了子类而这里静默返回原对象，脱钩就悄悄失效且**没有用例会红**——
与 `Capture` 对事件子类的处置保持一致。

一处需要重建消息：`AssistantMessage` 的 `Source` 是抽象只读成员，`with` 改不了它。
做法是先拿 `Message.Detach()` 的结果（它换新了内容列表与来源里的列表），
再用构造函数 `new AssistantMessage(id, content, source with { ReplayState = ... })` 补深拷贝。
`Dsh.Ai` 那边的注释也改了：`Message.Detach` 现在明确写着"本层只换容器，
深拷贝由 `SessionEventSnapshot.Capture` 接着做完"——**不写清就会有人以为它已经全脱钩了**。

### 三、`C115` 第六次以同一形态出现

这是同一个错误的第六次：**容器换了，容器里的东西没换。**
前五次分别是消息 `Content`、`SourceEventSeqs`、`EpochHeader.Tools`/`Stop`、
`ReplayEnvelope.Blocks`、`SnapshotMessageSourceForm.Sections`。
共同点每一次都一样：**外层换新之后所有用例都绿**，因为没人去改"里面那个元素"。

所以这轮的判据不是"再补一条用例"，是**每条用例都把断言下到最里层那个键**：

- `MutatingTheCallersReplayEnvelopeAfterAppendDoesNotChangeTheLog` —— 断言 `response["id"]` 与 `blocks[0]["signature"]`（不是"列表长度"）；
- `MutatingTheCallersToolSchemaAfterAppendDoesNotChangeTheLog` —— 同时改顶层 `parameters` 与**嵌套的 `properties`**，两层都断；
- `MutatingTheCallersStreamRecordsAfterAppendDoesNotChangeTheLog` —— 压缩段的 `Texts`/`Dt`/`Args` 与 `finish` chunk 里的信封各断一处。

### 四、变异四次，各红各的

| 变异（改调用点，不带 `--no-build`，先确认编译 0 错） | 结果 |
|---|---|
| `DetachEnvelope` 的 `Response` 不深拷贝 | **2 红**（两条都经过这个函数：消息来源那条与流里 `finish` 那条） |
| `CopyHeader` 改回 `[.. header.Tools]` | 1 红（`...ToolSchemaAfterAppend...`） |
| `DetachRecord` 的 `TextChunksRecord` 分支改回共享 | 1 红（`...StreamRecordsAfterAppend...`） |
| `DetachChunk` 的 `FinishChunk` 分支改回共享 | 1 红（同一条用例的另一半断言） |

最后两条各自只红同一条用例的两半，这正是"一条用例覆盖两种记录"的代价；
换来的好处是"记录分支断没断"与"chunk 分支断没断"都能被单独观察到——
如果拆成两条用例，变异第一条时会有两条红，反而分不清是谁的通道断了。

### 五、唯一留下的共享面：`BlockEndChunk.Block`

`DetachChunk` 对 `BlockEndChunk` 只换 chunk 本身，`Block` 那个 `ContentBlock` 仍共享。
理由：本层七个具体子类的字段全是标量或标量记录（`ImageBlock` 里的 `ImageAttachmentRef`
也是全标量）。但 `ContentBlock` 是**开放**的——插件可以加一个带 `IReadOnlyList` 的子类，
那时这条共享就变成漏洞，而没有任何用例会红。

两条候选处置都不好：

- 抄一份七个类型名，其余 `throw`：插件块会让 append 直接失败，把"扩展点"变成"拒绝点"；
- 递归反射判字段：AOT + trim 下要么告警要么靠猜。

所以改成**看守清单**：`EveryContentBlockSubtypeIsOneTheLogShares` 断言
`Dsh.Ai` 里 `ContentBlock` 的具体子类型集合**恰好**是那七个。
集合一变就红，且报错文字直接说"重新判断 `C115` 还共享的那一面（`BlockEndChunk.Block`）"。
变异：从期望清单里删掉 `ToolCallBlock` → 红，报错文字与预期一致。

**这一处如实留在 `C115` 里，不标 `resolved`。** 收窄的是措辞，不是状态。

### 六、一个测试自己的错（第四次同型）

`MutatingTheCallersReplayEnvelopeAfterAppendDoesNotChangeTheLog` 第一版红在
`Assert.IsType<List<object?>>(envelope.Blocks)`：实际类型是 `<>z__ReadOnlyList<object>`。
产品是对的——`enum.Blocks is null ? null : [.. ...]` 的目标类型是 `IReadOnlyList<object?>?`，
集合表达式因此产出只读包装。

**又是"期望值按直觉写"**：我写 `List<object?>` 是因为脑子里那个容器是 `List`。
改成断言 `Assert.Single(envelope.Blocks!)` 里那个字典的键，并把这句写进注释——
集合的**运行时类型**从来不是这条判据要的东西。

### 七、状态

`Dsh.Session.Tests` **308 → 312**（4 条新用例：replay / tools / stream records / `ContentBlock` 守清单）；
23 个测试工程**逐工程串行**实测 **3198 通过 / 0 跳过 / 0 失败**；
`dotnet build Dsh.slnx` 0 警告 0 错误。
`C115` 仍是 `gap`，但标题与 decision 都改成"只剩 `BlockEndChunk.Block`"。

---

## §134 启动器参数解析：把 commander 的合成行为从源码读出来，再用上游实跑语料判

### 一、这一片做什么、不做什么

上游 `apps/cli/src/args.ts`（216 行）＋ `args.spec.ts`（257 行）是启动器唯一的参数层：
它只解析"启动哪个 profile、叠哪些 patch、要不要导出配置"，**第一个它不认识的 token 起全部原样交付**
给被启动的应用（所以 `dsh web -h` 打的是 web 应用自己的帮助）。

本片范围：

| 做 | 不做（留给下一片） |
|---|---|
| 新建 `src/Dsh.Cmdline`（零依赖） | `packages/boot/cmdline`（239 行，应用侧旗标家族） |
| `DshInvocation`（四种调用）＋ `DshParseResult`（调用 / 退出） | `apps/cli` 的接线（真读 profile、真装载、真 `Environment.Exit`） |
| 根命令与 `plugin` 子命令的完整扫描 | pnpm 的真正转发（本层只产出"该转发什么"） |
| 两段帮助正文固化为常量 | 帮助文本的排版器（刻意不写，见 `C170`） |

### 二、语料怎么来的（可重录）

语料 `test/Dsh.Cmdline.Tests/fixtures/args-oracle.jsonl` 由**上游真跑**生成，不是手写：
临时目录装 `commander@15.0.0`，用 `node 22.22.2 --experimental-strip-types` 直接跑上游的 `args.ts`，
把 `process.exit` / `stdout` / `stderr` 换成记账函数，逐条记下 `{argv, manage, exit, stdout, stderr}` 或
`{argv, manage, invocation}`。首行是 `_note` 元数据（来源 commit、运行方式、字段说明）。

录制脚本分两半不是随意的：

- `run.mjs` 生成 385 条主网格；
- `probes.mjs` 读回 `oracle.json` 再**追加**探针（去重键是 `[argv, manage]`）。

后补的探针一律追加在末尾，于是每次重录都能做一条硬检查：**既有行逐字节相同、位置不动**。
第一轮 415 条、扩到 442 条，三次重录这条检查都是绿的——否则"补语料"会变成"悄悄改期望值"。

**脚本已入库**（`test/Dsh.Cmdline.Tests/fixtures/oracle/`：`run.mjs` / `probes.mjs` / `to-jsonl.py` / `README.md`）。
不入库的话"可重录"只是一句话，语料与手写期望值就没区别了。三重验证：

1. 从**干净目录**（只有上游 `args.ts` ＋ 两个 `.mjs` ＋ `node_modules`）重放一遍，
   `to-jsonl.py` 报 `existing_rows_unchanged: True (442 rows)` —— 语料与脚本自洽；
2. 故意篡改一条 argv 再转，`to-jsonl.py` 打印第 6 行的新旧差异并**退 2、拒绝写文件** —— 守卫有牙齿；
3. 由此"手改语料"失去动机：改了下次重录就对不上。

### 三、从 commander 源码读出来的六条规则

这一层的规则不能靠"看着像"推——推错过。全部逐条读 `node_modules/commander/lib/command.js` 得到：

| 规则 | 出处 | 反直觉点 |
|---|---|---|
| 选项的值就是下一个 token | `option.required` 的 `args[i++]` | `--profile --dump-config` 的 profile 名是 `"--dump-config"`；"缺值"只在末尾没有下一个 token 时发生 |
| `--` 截断，`--` 自己不进交付段 | `if (arg === '--') { … dest.push(...args.slice(i)); break }` | 若 unknown 桶已开，`--` 会连自己一起进去（本支不可达，已在代码注明） |
| `plugin` 是子命令，且 `passThroughOptions` ＋ `allowUnknownOption` ＋ 重新打开的 `helpOption` | `args.ts` 的 `program.command('plugin')` 链 | 第一个操作数、或第一个未知选项之后，剩下的全部进转发 |
| **帮助只在 `unknown` 桶里触发** | `_outputHelpIfRequested(parsed.unknown)` | `plugin … add --help` 不打印（进了操作数桶，转给 pnpm）；`plugin … --filter x add --help` 打印（`--filter` 先把 unknown 桶打开） |
| 负数不是未知选项 | `negativeNumberArg`，前置条件 `this.commands.length === 0` | 所以**只有** `plugin` 分支有这条；根命令挂了子命令，`-5` 在根命令上是未知选项 |
| 短选项分组只认出表里的短名 | combo 分支 `this._findOption('-' + arg[1])` | `-Vx` 打印版本（`-V` 在 `command.options` 里）；`-hx` **不**打印帮助——help 存在 `_helpOption`，**不在那张表里** |

最后两条都是"语料说了算"：`-hx`／`-Vx` 这一对如果不是实跑，谁都会把它写成"`-` 开头一律算未知选项"。

### 四、语料第一次跑就抓到一个真 bug

`Expand`（`dsh <name>` → `--profile <name>`）造的数组长度写成 `argv.Count + 2`，实际只需要 `+ 1`：
末尾多出一格 `null`，`dsh tui --x` 一进扫描就 `NullReferenceException`。
**首轮 177 条红，其中一大片是这个 NRE**——它只在"第一个 token 是简写、后面还有参数"时出现，
而我自己手写的第一批探针恰好都是 `--profile` 开头的。

这正是语料比"想几条用例"强的地方：用例写的是我以为会错的地方，语料覆盖的是**所有**组合。

### 五、语料里六条"看起来矛盾"的行

`plugin --profile desktop add example-plugin` 出现了两次，一次是调用、一次是退 1 报
"profile desktop is managed exclusively by the Electron application"。第一反应是"语料坏了"。

实际是上游的**第三个参数** `manageDesktopProfile`（Desktop 的安装载体可以管理那个保留 profile），
录制时对每条用例跑了 `manage` 的两个取值。语料每行都带 `manage` 字段，是我的 `Oracle.Case` 一开始把它丢了。

教训与 §59 同族：**判"语料坏了"之前先读录制脚本**。数据看起来自相矛盾时，先假设"少看了一维"。

### 六、补录三批判据（"跑绿"不等于"被判过"）

第一版 415 条全绿之后，逐个函数问"它有没有被任何一条语料约束到"，发现 `Quote`
（错误文案里对参数做 `JSON.stringify`）**一条覆盖都没有**——语料里没有一个带引号或控制字符的参数。
补了三批：

| 批次 | 条数 | 覆盖的规则 |
|---|---|---|
| 转义 | 14 | `"` `\` `\t` `\n` `\r` `\b` `\f` U+0001 U+001F U+2028 U+2029 em dash `'`，以及"多参数逐个引号" |
| 负数 | 7 | `-5` `-1.5e3` `-.5`（是负数）／`-5.` `-1e` `-x`（不是）／`--` 之后 |
| 短选项分组 | 6 | `-hx` `-Vx` `plugin -hx` `plugin … -hx` `plugin … -Vx` `plugin -v` |

顺带验证了一个文件层假设：语料里真的有**裸 U+2028/U+2029**（`JSON.stringify` 不转义它们），
而 `File.ReadAllLines` 只按 `\r`/`\n` 切、**不**按 Unicode 行分隔符切——否则那两行会被劈开、
`JsonDocument.Parse` 直接抛。这条假设现在由"442 条条数断言"顺手兜着。

### 七、变异七次，各红各的

| 变异（改调用点，先确认编译 error=0） | 结果 |
|---|---|
| `TryTake` 的 `name + "="` 改成 `"=="`（`--profile=tui` 认不出） | **11 红** |
| `plugin` 不再从 unknown 桶里认 `--help` | 1 红（`… --filter x add --help`） |
| `plugin` 把操作数桶里的 `--help` 也当帮助 | 3 红（`… add --help`、`… add -h --profile x`、以及上面那条） |
| `Quote` 用大写十六进制 | 1 红（`a\u001fb` 那一行——只有它含 `a`–`f` 位） |
| `plugin` 不规范化 `desktop` 大小写 | 2 红（`--profile Desktop` / `DESKTOP`） |
| 根命令不再把 `-h` 归自己 | 7 红 |
| 去掉负数例外（`-` 开头一律算未知选项） | 3 红（三条合法负数） |
| 去掉短选项分组（`-Vx`） | 1 红 |

`Quote` 那条值得单独记：**大小写这种细节只有专门的语料才能判**。第一版 415 条语料对它是完全瞎的。

### 八、状态

新工程 `test/Dsh.Cmdline.Tests`：**444 条**（442 条语料各一条理论用例 ＋ 两条跨语料的用例：
"输出通道是纯 LF 且无 ANSI"、"语料条数与分支分布没被削掉"）。
全仓 **24 个测试工程 / 3,642 通过 / 0 跳过 / 0 失败**；`dotnet build Dsh.slnx` 0 警告 0 错误。

新增差异两条：`C170`（不引入 commander：手写扫描器 + 固化帮助文本）、
`C171`（解析结局是返回值而不是 `process.exit`）。**没有新增 `gap`**——这一层上游有的规则都落了。

B4 仍未完成：`packages/boot/cmdline`（应用侧旗标家族）、`apps/cli` 的接线、以及 loader 的装载面。

---

## §135 B4.1b `packages/boot/cmdline`：三个自由函数、两条接缝，和一条"没有牙齿"的用例

### 一、这一片是什么

上游 `packages/boot/cmdline/src/index.ts`（239 行）是启动器交给应用的**那一层**：
`provideCmdline` 把三样事实（内层参数、有界退出请求、启动就绪信号）放到宿主上下文上，
`parseCmdline` 用应用自己的旗标家族解析它们，`exitOnStdinEnd` 把 stdio 应用的寿命绑到 stdin 的 EOF 上。
三个都是模块级自由函数，落在 `@deepseek-ai/dsh-cmdline` 包里，**不含任何 profile / Loader / 配置知识**。

C# 没有模块级自由函数，而这三者的共同点正是"都作用在同一组服务上"，所以收在一个静态类 `Cmdline` 里：

| 上游 | 本仓 |
|---|---|
| `provideCmdline(ctx, host)` | `Cmdline.Provide(Context, CmdlineHost)` |
| `parseCmdline(ctx, program: Command)` | `Cmdline.Parse(Context, IAppProgram)` |
| `exitOnStdinEnd(ctx, label)` | `Cmdline.ExitOnStdinEnd(Context, string)` |
| `internals = { stdin, stdout, stderr }` | `CmdlineInternals`（三个接缝 ＋ `Schedule`） |
| `AppStdin` / `AppReady` / `AppExit` / `CmdlineArgs` | `IAppStdin` / `IAppReady` / `AppExit` / `ICmdlineArgs` |

**不做的那一半**：上游注释里"普通行用 `port: !!js ctx.webStartup.port ?? 3080` 读到服务"这条链路，
在本仓不可移植（`C047`：`!!js` 只解析不求值）。保留的是它的另一半——动作里发布服务、另一行 inject 看见，
由 `LoaderIntegrationTests` 两条判。

### 二、两条接缝：不是"顺手能测"，是"没有别的入口"

**`stdin` 默认空，是这一层最不显然的决定。** 上游默认 `process.stdin`。.NET 没有等价的"EOF 事件"：
观察 `Console.OpenStandardInput()` 的结束**必须读它**，而这一层的契约恰恰是"不读、输入属于协议传输"。
所以 `CmdlineInternals.Stdin` 默认 `null`、由宿主（`apps/cli`，B4 剩余）安装；没装就抛一句能读懂的话。
给一个"能用"的默认值，症状是**"EOF 永远不来"只在发布版出现**。

**`Schedule` 替代 `queueMicrotask`。** C# 没有对应物，等价的只有"稍后再跑"，而具体是线程池还是别的
会直接影响"刚绑上就被拆掉"那条竞态的时序。做成接缝之后，`DisposalBeforeTheDeferredCheckWins`
能把"绑定 → 拆卸 → 再跑那次检查"这个顺序**确定地**摆出来，而不是靠 sleep 赌。

接缝化还让一条判据变强了：上游用 `readableFlowing !== true` 证明"绑定寿命没把流打开"，
而本仓的 `IAppStdin` 上只有 `ReadableEnded` / `OnceEnd` / `OffEnd` 三样，**类型上读不了**。
于是判据换成更硬的一条——EOF 之前写进缓冲的字节一个都没少（`TheBindingLeavesBufferedInputForTheTransport`）。

### 三、十条变异：先要修的是脚本，不是产品

这轮变异跑了两遍，第一遍**十条全部 BUILD FAILED，且都报同一行** `Cmdline.cs(147,17) CS8183`。
原因不是产品：上一轮前台运行时被 SIGTERM 打断，把 M10 的变异留在了工作树里
（`stdin.OffEnd(OnEnd);` 被换成 `_ = OnEnd;` —— 方法组赋给弃元）。第二遍才是我以为在做的事。

同一个坑还有第二个形态，更阴：`shutil.copy2` **保留 pristine 的旧 mtime**，还原后的 `.cs` 比 `bin/` 里的产物还旧，
MSBuild 判定"无需重编"，那句 `RESTORE BUILD: ok` **什么都没做**，紧接着的测试跑的是上一次变异的二进制——
于是"还原后仍复现 M10 的红"看起来像偶发。**变异脚本的三条硬要求**（已落进脚本注释）：

1. 开跑前先建 pristine 快照，**并校验基线全绿**；基线是红的，后面的十条全是零信息；
2. 还原**整文件复制**，不要"反向字符串替换"（M10 的逆操作就是上面那条 `_ = OnEnd;`）；
3. 还原后**把 mtime 推到新的**（`os.utime`），否则增量编译让你对着旧二进制判决。

| 变异（改调用点） | 结果 |
|---|---|
| M1 快照改成共享引用（不复制） | 1 红：`TheSnapshotIgnoresALaterMutationOfTheHostsList` |
| M2 快照直接返回裸数组 | 1 红：`TheSnapshotCannotBeMutatedThroughACast` |
| M3 吞掉非退出异常 | 1 红：`AFailureThatIsNotAnExitRequestIsRethrown` |
| M4 去掉「要有动作」的前置检查 | 1 红：`AProgramWithoutAnActionIsRefusedBeforeItParsesAnything` |
| M5 缺服务时不报错、直接返回 | 2 红：`ParseFailsLoudWithoutTheLauncherValues` ＋ 只给参数那一条 |
| M6 EOF 到了就退、不等启动提交 | 2 红：`ExitWaitsForTheLauncherToCommitStartup` ＋ `ASingleEof…` |
| M7 不做「已经结束」的延迟检查 | 2 红：`AnAlreadyEndedStreamIsCaughtByTheDeferredCheck` ＋ `DisposalBeforeTheDeferredCheckWins` |
| M8 拆卸后仍认迟到的 EOF | 1 红：`DisposalBeforeTheDeferredCheckWins` |
| M9 不挡重复 EOF | **第一轮全绿** → 见下一节；补用例后 2 红 |
| M10 拆卸时不摘监听器 | 1 红：`EofRequestsExitZeroAndDisposalStopsListening` |

M1/M2 第一轮报的是 `fragment occurs 0 times`——快照类 `CmdlineArgsSnapshot` 在 `CmdlineHost.cs`，不在 `Cmdline.cs`，
是我把文件名写错了。**这条 `INVALID` 分支本身是上一版缺的闸**：上一版会在"片段找不到"时静默什么都不做，
然后把它记成"变异没引起红灯"。

### 四、M9 全绿：那条用例在测夹具，不在测产品

`ASingleEofRequestsExitOnlyOnce` 的名字承诺"有的流会连着报两次 EOF，第二次不该再挂就绪回调"。
但 `FakeStdin.End()` 是**先摘监听器再调**一次——第二次 EOF 根本到不了 `OnEnd`，
所以把 `ended = true` 改成 `false`（那道闸彻底失效）仍然全绿。

这正是第 24 条教训的又一次现场：**"跑绿"不等于"被判过"**，而这次连"用例名承诺了动作"都没兜住——
名字承诺的动作**在夹具里就没发生过**。补了两样：

- `FakeStdin.EndTwice()`：同一个监听器连调两次（`once` 是订阅语义，不是"只被调一次"的保证），
  `ASingleEofRequestsExitOnlyOnce` 改用它；
- `AnEndAndTheDeferredCheckOnTheSameStreamRegisterOnlyOnce`：**这才是 `ended` 真正挡的那条路**——
  绑定之前 EOF 就已经发生过（`ReadableEnded` 已真），于是补了一次延迟检查，而 `once('end')` 的监听器
  也可能同时被调到；两条路都过 `OnEnd`，后到的必须什么都不做，否则一次 EOF 换来两次退出请求。

补完 M9 红在两条上。

### 五、覆盖：20 个上游块、15 块对上、5 条逐条写明理由

上游 `tests/cmdline.spec.ts` 371 行、**20 个 `it`**（`parseCmdline` 8 ／ `provideCmdline` 5 ／ `exitOnStdinEnd` 7）。
本仓 26 条用例里 16 条与上游一一对应（"快照不可改"那条拆成"改调用方的列表"与"转型也改不动"两条），10 条是本仓自有。
**没对上的 5 条不是我偷懒，各有确切理由**：

| 上游用例 | 为什么不行 |
|---|---|
| `lets a row read the flag value the app resolved` | 靠 `port: !!js ctx.webStartup.port ?? 3080` 这种配置表达式读到服务；`C047`：`!!js` 只解析不求值 |
| `leaves a row on the value written beside the expression when no flag names one` | 同上（同一个配置表达式家族的"没给旗标"分支） |
| `recognizes the Loader object form of a provider-service injection` | 同上（`{ inject: … }` 对象形式那一半） |
| `rethrows a thrown value that is not an object at all` | C# 只能抛 `Exception` 派生类型，**造不出**"抛了个字符串"这种值 |
| `routes a pre-registered subcommand rejection through the launcher exit request` | 本仓没有子命令树——`IAppProgram` 是接缝，上游 `configureExitAndOutput` 那段递归无处安放（`C173`） |

前三条保留的那一半（动作里发布服务、另一行 inject 看见）由 `LoaderIntegrationTests` 两条判，不是整条丢掉。

### 六、状态

新工程 `test/Dsh.Boot.Cmdline.Tests`：**26 条**（`ParseTests` 9 ／ `ProvideTests` 5 ／ `ExitOnStdinEndTests` 10 ／
`LoaderIntegrationTests` 2）。全仓 **25 个测试工程 / 3,668 通过 / 0 跳过 / 0 失败**（逐工程串行实测，
其余 24 个工程条数与第 12 次逐位一致）；`dotnet build Dsh.slnx` 0 警告 0 错误。

新增差异两条：`C172`（stdio 接缝与"可等待 EOF"）、`C173`（`parseCmdline` 的参数换成 `IAppProgram` 接缝）。
**没有新增 `gap`**——这一层上游有的规则都落了，其中三条落在 `C047` / `C173` 已登记的政策上。

B4 仍未完成：`apps/cli` 的接线（真读 profile、真装载、真 `Environment.Exit`）与 loader 的装载面。
`CmdlineInternals.Stdin` 的默认值就是留给前者的接口——它必须在那里被装上，否则 stdio 应用永远等不到 EOF。

---

## §136 `packages/util/home-paths`：一个绝对路径、两套空值态度、三处平台差

### 一、为什么先做它

上游 197 行，一个模块只回答一个问题：**用户的 dsh 数据在哪儿**。三级优先级（显式路径 &gt; 环境变量 &gt; 默认值）、
两个互不继承的根（`~/.dsh` 与 `~/.agents`）、两种符号化显示（`~/.dsh` / `$DSH_HOME`），
外加一个为文件监视器服务的规范化函数。

选它当 B4 的第三片，是因为 `apps/cli` 剩下的东西全都压在它身上：`startup-diagnostics` 要把报告写进
`$DSH_HOME/logs`，`profile-boot` 要先知道 profile 目录在哪。而它零依赖、有 spec、判据能自己站稳——
先把地基量准，再谈接线。

### 二、三级优先级里，"空值"有两套相反的态度

| 输入 | 上游行为 | 为什么 |
|---|---|---|
| 显式 `configured = ""` | **算"给了"** → `resolve('')` → 当前工作目录 | `??` 只判 `undefined` |
| `DSH_HOME = ""` 或 `"   "` | **算未设** → 落 `~/.dsh` | `trim().length > 0` |

两条处置方向相反，而实现只差一个 `??` 与一个 `trim()`。上游只测了第二条；
本仓补了 `AnExplicitEmptyRootResolvesToTheWorkingDirectory`——它顺带证明了**我们不能偷懒直接调
`Path.GetFullPath`**（那个 API 对空串直接抛，而 Node 的 `resolve('')` 给当前目录）。

### 三、三处平台差，每处一条代码

| 差异 | Node | .NET | 不处理会怎样 |
|---|---|---|---|
| 空路径 | `resolve('')` → 当前目录 | `GetFullPath("")` 抛 `ArgumentException` | 显式空根直接崩 |
| 尾部分隔符 | `join` / `resolve` 会削 | `Join` / `GetFullPath` **可能留着** | 路径按字符串比的地方全错位：监视器匹配不上、缓存键分成两个、日志里多一个斜杠 |
| `realpath` | 一次解到最终目标 | `ResolveLinkTarget` 只回答"这条路径本身是不是链接" | 链接在**祖先**上时漏解（`alias/later/config.yml`），症状是"事件永远匹配不到我的路径"，且只在配了软链接的机器上出现 |

第四条不那么显眼：**两端 errno 名字不同**（`ENOTDIR` / `ERROR_DIRECTORY`），而 .NET 不把 errno 暴露成稳定契约。
所以判据从"异常码是不是 ENOTDIR"改成**"不是 `DirectoryNotFoundException`"**——把"存在但不是目录"
报成"不存在"，调用方会去建一个与现有文件同名的目录，然后永远失败。

### 四、`Directory.CreateSymbolicLink` 不抛异常，但什么也没创建

本轮最该记住的一条。写链接那条用例时，我把"API 没抛"当成了"链接建成了"，于是它在
`Assert.Equal` 上红成一句看不出原因的话（期望 `...\target`，实际 `...\alias`）。

用 `Get-ChildItem` 一看：目录里只有 `target`，`alias` 根本不存在。这台机器（未开发者模式 / 无
`SeCreateSymbolicLinkPrivilege`）上，`Directory.CreateSymbolicLink` **静默地什么都不做**。

于是用例多了一步：建完之后**先确认链接真的存在**（`Directory.Exists(alias) && LinkTarget is not null`），
不成立就 `Assert.Skip` 并写明原因。**判据要落在后果上，连"夹具准备好了没有"也一样**——
否则"跳过了"会看起来像"跑绿了"。

### 五、九条变异：八红一绿，绿的那条是诚实记录

| 变异 | 结果 |
|---|---|
| M1 忽略显式环境映射、总是读进程环境 | 4 红 |
| M2 空环境变量不再当未设 | 3 红 |
| M3 显式空串被当作未设 | 1 红 |
| M4 不认 `~\` 前缀 | 1 红 |
| M5 显示形式永远给默认标签 | 3 红 |
| M6 不检查存在祖先是不是可枚举目录 | 1 红 |
| M7 不削尾部分隔符 | **第一轮绿** → 见下 |
| M8 `cache` 忽略显式根 | 1 红 |
| M9 不做任何规范化 | **绿**（预期，见下） |

**M7 第一轮为什么绿**：断言写的是 `DshHomePath("") == Path.Join(home, "normalized")`——
而 `Path.Join(root, "")` 本来就等于 `root`，去掉 `Normalize` 照样绿。
真正会产生尾部斜杠的是"段自己带斜杠"，换成 `DshHomePath("a/")` 才红。
与 §135 的 M9 同族：**断言落在"输入本来就等于输出"的地方，等于没断言**。

**M9 为什么该绿**：链接解析那条用例在本机 `Assert.Skip` 了，于是"什么都不做"也能通过
缺失后缀与相对路径两条。这一条变异留在脚本里（不删），因为它记的是**零覆盖的事实**：
`CanonicalizeExisting` 的解链循环目前没有任何判据，换到有权限的环境（Linux CI / 开发者模式）才会显形。

### 六、覆盖与状态

上游 17 条执行用例（12 个 `it` ＋ 一张 5 行的 `it.each`）全部对上，另加 4 条自有：
显式空串、进程环境读法、两个根互不继承、显示不泄漏绝对路径。

新工程 `test/Dsh.HomePaths.Tests`：**26 条**（25 通过 / 1 跳过）。
全仓 **26 个测试工程 / 总计 3,694（3,693 通过 / 1 跳过）/ 0 失败**；`dotnet build Dsh.slnx` 0 警告 0 错误。
（**更正**：这里原先写成"3,694 通过 / 1 跳过"，把总计当成了通过——§137 收批时发现并改掉。）

新增差异一条：`C174`（环境变量读法、空路径、尾部分隔符、`realpath` 换逐段解链）。**没有新增 `gap`**。

---



## §137 `apps/cli/process-shutdown`：一个"谁说了算"的裁决，和三条不靠运气的保证

### 一、为什么是它，而不是接着做 `startup-diagnostics`

§136 结尾建议下一步做 `apps/cli` 的 `startup-diagnostics`。读了它的依赖就停下了：

- `import type { StartupError } from '@deepseek-ai/dsh-app-boot'`，而那个包 **3,025 行**
  （`index.ts` 1,266 ＋ `profile.ts` 823 ＋ 七个其余文件）；
- 报告正文靠 `util.inspect` 的**七个选项**（`depth: null` / `maxArrayLength: null` /
  `maxStringLength: null` / `showHidden` / `customInspect: false` / `getters: false` / `colors: false`），
  那是 Node 一个两千行模块的子集，而且判据是"渲染出来的字符串"——键对齐、换行阈值、
  `[Getter]` / `[Circular *1]` / `42n` / `Symbol(x)` 的写法全要逐字对。

两件前置都不小，且都不是 `apps/cli` 自己的东西。`process-shutdown.ts` 相反：**77 行、零 import、
零平台依赖**，spec 179 行 9 条，判据全落在状态机上。先把不需要前置的那片做掉。

### 二、这 77 行其实在裁决三件事

| 问题 | 上游的答案 | 反直觉之处 |
|---|---|---|
| 拆除能不能跑两遍？ | 不能：`pending` 一赋就不再改 | 但"再要一次"不是错误，是**汇合**：`second === first` |
| 退出码谁定？ | **第一次**调用定 | 后到的 `shutdown(1)` 的 1 被丢弃；信号先起头时，拆除完成后用的仍是信号的码（143），不是后来那个 0 |
| 已经"自然结束"了，信号还能强退吗？ | **能** | `complete` 只记退出码，进程还活着（还有别的句柄）；强退是最后手段 |

第二条最容易看漏，也是本批最有价值的一条判据（`ForcesExitAfterDisposalStartedByASignal`）：
`interrupt(143)` 先起头、`shutdown(0)` 后到，最后强退用的是 **143**。这不是 bug——
"信号 = 用户要立刻走"，"0 = 正常结束"，两个意图冲突时信号优先。

### 三、三条"不靠运气"

上游是单线程 JS，三处"顺带就对了"：

1. **拆除不在调用栈上跑**：`Promise.resolve().then(dispose)` 让 `dispose` 晚一轮微任务；
   于是 `shutdown()` 返回之后 `dispose` 还没进去。
2. **`pending` 先赋值**：因为 `.then()` 的回调晚一轮，赋值与"进 dispose"天然隔开。
   **这一轮是承重的**——`dispose` 里再调 `shutdown` 时，`pending` 必须已经在字段上，否则会开第二遍拆除。
3. **没有锁**：定时器回调与拆除完成回调都在同一个线程上。

本仓三处全部显式化：`CliInternals.Schedule`（生产线程池、用例手动开闸）、
`_pending` **在排拆除之前**赋值（注释里写明这是判据不是风格）、一把 `Lock`。

### 四、`Lock` 为什么必须有：三路调度器

| 情形 | 上游 | 本仓 |
|---|---|---|
| 宽限期到点 | `setTimeout` 回调（同一线程） | `System.Threading.Timer` 回调（**别的线程**） |
| 拆除完成 | 微任务 | `await` 续体（线程池） |
| 信号 | `process.on('SIGINT')` | 宿主线程 |

三路都能改 `_forceExited` / `_completed` / `_timeout`。没有锁时症状不是崩溃，而是**两次强退**或
**强退之后又"自然结束"**——两条都只在真跑起来、恰好撞上时出现。
规矩只有一条：**状态转移在锁内、外部回调在锁外**（默认 `forceExit` 是 `Environment.Exit`，
不能持锁进进程终止）。

### 五、五条本仓才有的用例

| 用例 | 为什么上游没有 |
|---|---|
| `TheGraceTimeoutForcesWithTheCodeTheRunStartedWith` | 上游那条边界用例用码 **0**——0 是"没赋值"与"赋成 0"的同一个答案，判不出定时器回调捕获错了码 |
| `CancellingTheGraceTimeoutPreventsALateForce` | 上游只判"到点强退一次"，没判"拆除提前完成之后句柄被撤掉"；`clearTimeout` 撤没撤，`vi` 的假定时器看不出来 |
| `AssignsTheSharedTaskBeforeDisposalCanReenter` | 上游没有重入用例：它靠微任务**顺带**成立，而本仓得显式保住 |
| `DoesNotEnterDisposalUntilTheScheduledTurn` | 上游用 `await Promise.resolve()` 隐式依赖"晚一轮"，本仓要把它变成可判的 |
| `ForcesExitWhenDisposalThrowsSynchronously` | `Func<Task>` 同步抛是 C# 独有通道；JS 的 `.then` 把它折进拒绝，所以上游一条用例覆盖两个入口 |

### 六、十三条变异：M9 走到第三代才红

| 变异 | 结果 |
|---|---|
| M1 已启动时 `interrupt` 不强退 | 3 红 |
| M2 信号起头的拆除不再强退 | 1 红 |
| M3 重复调用不返回同一个任务 | 3 红 |
| M4 宽限期常量改短 | 1 红 |
| M5 自然结束后不撤宽限句柄 | 1 红 |
| M6 已强退仍允许自然结束 | 2 红 |
| M7 强退不再只发生一次 | 1 红 |
| M8 拆除在调用栈上跑 | 2 红 |
| M9 `pending` 晚一轮才赋值 | **三代才红**，见下 |
| M10 拆除失败不强退 | 2 红 |
| M11 信号起头的拆除完成后当成自然结束 | 1 红 |
| M12 默认的收尾不写进程退出码 | 1 红 |
| M13 定时器回调捕获错码 | 1 红 |

**M9 的三代，每一代都不是产品的问题：**

1. **第一代 → 脚本编译失败**：删掉 `_pending` 的赋值，`CS0649`（字段从未赋值）。
   `BUILD-FAILED` 被单列成一类，就是因为"编译不过"最容易被读成"变异没引起红灯"。
2. **第二代 → 脚本挂住**：改成 `_pending = null`，于是 `DrainsOnTheFirstSignal…` 里第三次
   `ShutdownAsync` 拿到一个**永远没人完成**的任务，用例等到天荒地老。
   挂住既不是红也不是绿；更糟的是我只杀了它派生的进程，**python 脚本活着**继续跑 M10–M13，
   而我同时在手工还原 + 构建 → 两次运行竞写同一个 `bin/` → "基线红"看起来像产品 bug。
   现在 `run()` 带 `timeout=240`、把这种结局记成 `TIMEOUT`、并 `taskkill` 掉
   **`Dsh.Cli.Tests.exe`**（xunit v3 的测试工程本身就是可执行文件，不是 v2 的 `testhost.exe`），
   `main()` 再加一把 `O_CREAT|O_EXCL` 的单实例锁。
3. **第三代 → 判据没牙齿**：两处替换（把赋值挪进延后调用的 lambda 末尾）后编译通过、也不挂，
   但**重入用例仍然是绿的**。原因是夹具：`ManualSchedule.RunPending` 会把**排队期间新排进来**的动作
   也跑掉，于是 M9 下真的开了第二遍拆除，而第二遍读到的 `pending` 恰好已经赋值好了，
   把 `inner` **覆写**成"同一个任务"——断言在测第二次调用。
   补两条才红：`inner ??=`（只记第一次）＋ `Assert.Equal(1, disposeCalls)`（二次进入就是这一层要防的故障本身）。

这是 §135 的 M9（"名字承诺的动作在夹具里没发生"）的同族，但换了一层：
**判据读的是一个会被夹具自己覆写的槽**。造夹具时要问："我这个 helper 会不会把被测的那条通道
变成不可达，或者变成另一条通道？"

### 七、覆盖与状态

上游 9 条 `it` → 本仓 **10 条**（第 1 条"拆成功/拆失败"拆成两个判据）＋ **5 条**自有 = **15 条**，全绿、零跳过。

新工程 `test/Dsh.Cli.Tests`：**15 条**。全仓 **27 个测试工程 / 总计 3,709（3,708 通过 / 1 跳过）/ 0 失败**；
`dotnet build Dsh.slnx` 0 警告 0 错误。

新增差异一条：`C175`（微任务与定时器换成接缝、单线程状态机在 C# 要一把门闩）。**没有新增 `gap`**。

`apps/cli` 还剩：`bin.ts` 接线（真读 profile / 真装载 / 真退进程）、`profile-boot.ts`（353 行）、
`startup-diagnostics.ts`（前置：`app-boot` 3,025 行 ＋ `util.inspect` 子集）、`plugin.ts`、
`dump-config*.ts`。**下一步建议**：`profile-boot` 规模最大但依赖也最多；
先做 `dump-config` 的两件（48 ＋ 76 行）能把"配置叠加 + 文本输出"这条判据线接上，
而它正好是验收表里 ② 那一条（`--dump-config` 输出文本与语料一致）。

---

## §138 `apps/cli/dump-config`：一次拍平、位置 diff，和一个被自己写错的判据钉住的 bug

### 一、为什么先做 `dump-config.ts` 而不是 `bin.ts`

§137 结尾的建议就是这个顺序，理由在验收表里：`--dump-config` 是判据 ② 的落点——它把
"配置叠加"这件最容易走偏的事变成**一段可比对的文本**，而这段文本不需要真装载、不需要真进程。

上游两件：`dump-config.ts`（76 行，参数解析 ＋ 调渲染器）与 `dump-config-schema.ts`
（48 行，`--dump-config-schema`）。**只做了第一件**：第二件的全部工作是 `generateConfigSchema`
（把 zod schema 转成 JSON Schema），那是一整片独立的活，一件也没移植。

真正要做的那段在 `packages/boot/app-boot/src/index.ts:635` 的 `renderConfigDump`：
124 行，上游把它放在 app-boot 是因为那个包同时拥有 YAML 方言；本仓那套方言
（`YamlConfig` / `EntryDocument` / `EntryPatcher`）已经在 `Dsh.Config` 里，于是实现落在
`src/Dsh.Config/ConfigDump.cs`，登记为 `C176`。

### 二、注释是输出的一部分：四件容易走偏的事

| 事 | 上游的答案 | 走偏长什么样 |
|---|---|---|
| 多层怎么合 | 每一层的快照都是"**前 k 层拍平后一次** `applyEntryPatches`" | 逐层叠上去：第二层就能打到"普通 config 覆盖引入的组子行"——一棵真启动**永远不挂载**的树 |
| 来源怎么来 | **位置 diff**：拍两个快照按下标比，变了的记一层 | 记账（在补丁里埋来源）：补丁算法只改写/追加，来源会随重排静默错位 |
| 告警归谁 | 每层快照的告警列表是上一层的前缀延长，**新尾巴**属于刚加的那层 | 每次都从头报一遍（同一条告警出现 N 次） |
| 输出还是配置吗 | 是：`yaml.dump(...).trimEnd()` 拼起来 ＋ 末尾一个 `\n` | 多出空行（`wc -l` 会看见）、或空配置时不输出换行 |

"拍平"那条是**这一片最有价值的一句**：`Flatten(layers, count)` ＋ 一次 `Apply`，不是循环 `Apply`。
`applyEntryPatches` 的 id 索引在**一次调用开始时**建，所以看不见"层 a 用一个普通 config 替换换来
的子行"；逐层重算会在层间重建索引，让层 b 打中那个子行。变异 M1 就是把这一句改成逐层叠加，
结果正如预期红了——**这条语义在测试里有一条专门的用例**（`ComposesAllLayersAsOneFlattenedPatchListExactlyLikeBoot`）。

### 三、三层缺陷，其中两层是"只写对了一半"

这一片真正花时间的不是 124 行，是三个**已经在仓里、跑了很久都没红**的洞：

1. **`PatchWarning` 少了 `JSON.stringify` 的引号。** 上游模板是 cordis 的 printf 风格
   （`patch: entry %C not found`），`%C` 的渲染是 `JSON.stringify`，所以真实那行是
   `patch: entry "child" not found`。本仓原来写成不带引号——**而且用一条断言钉住了它**，
   注释还写着"和上游一模一样"。反证一直在 `config-dump.spec.ts:142`。
   这是本工程最贵的一类错：判据的期望值是**想来的**，不是**读来的**（已二十余次）。
   改法不是"加引号"，是**加一个 `Quote`**：`JSON.stringify` 该做的（`"`、`\`、`\b\f\n\r\t`、
   小写四位 `\u00xx`）做，不该做的（非 ASCII、`<`、`&`、U+2028/2029）原样。
2. **`EntryDocument.FormatRow` 不递归组子行。** 上游 `yaml.dump` 直接把普通对象序列化下去，
   于是"一行的 config 是另一批行"在 JS 里不需要显式处理；C# 里 `EntryOptions` 是 record，
   序列化器不认识它，会退化成 `ToString()`——写进文件的是 `EntryOptions { Id = child, ... }` 这种
   垃圾，下一次读回直接失败。探针 dump 一打出来就看见了。
3. **`EntryDocument.ParseRow` 也不递归。** `EntryPatcher` 下钻成组只认 `IReadOnlyList<EntryOptions>`，
   于是"按 id 打子行"**静默不命中**——不抛、不告警，只是没改。

第 2、3 条是同一个洞的两侧，而**只修一侧会一直是绿的**：写出去能读回来（`Format_ThenParse_ShouldRoundTrip`
两边都走坏的那条路），而"按 id 打子行"不命中只在 dump 的合成里才看得见。
所以判据也得两侧各一条，且要落在**最里层那个键**上（`parsed[0].Config[0].Config["v"] == 1`），
不是"列表长度是 1"。

### 四、规范形式比较必须走方言写回（`C177`）

上游逐行 `JSON.stringify(entry)` 比两个快照。C# 里没有等价物：`EntryOptions.Config` 是 `object`，
record 对集合字段是**引用比较**，而补丁每次产出新字典——直接比 record 会把"值没变"判成"变了"，
来源注释上多出一个**假来源**。`System.Text.Json` 也不是答案（默认转义非 ASCII、换 relaxed 编码器
又在 trim/AOT 下牵进反射）。

于是规范形式 = **走一遍方言写回**：`YamlConfig.Dump(EntryDocument.Format([row]))`。键序由
`EntryOptions.ToOrderedPairs` 固定、`!!js` 照样写出、比较它就是比较值。两个方向都要判：

- **深**：只改 config 内部也算改（变异 M2 把 config 从规范形式里摘掉 → 2 红）；
- **值**：值没变不算改（变异 M3 往规范形式里掺一个身份哈希 → 2 红）。

### 五、九条用例与十五条变异

上游 6 条 `it` 全部对上，另补 3 条自有（空配置的尾换行、没改动任何行的层不产生新段落、
跨层跳过告警各归各层各报一次）。第三条是**变异逼出来的**：M6（不从新增尾巴切）在第一版里
根本没有用例能红——上游夹具每层只跳过一条补丁，切不切都一样。

| 变异 | 结果 | 打在哪 |
|---|---|---|
| M1 逐层叠加而不是拍平后一次应用 | 2 红 | 拍平语义 |
| M2 规范形式漏掉 config 内容 | 2 红 | 规范形式要深 |
| M3 规范形式里掺进身份 | 2 红 | 规范形式要按值 |
| M4 基础段标签用全路径 | 4 红 | 段标签 |
| M5 追加行的来源记成基础文件 | 1 红 | 追加行来源 |
| M6 告警不从新增尾巴处切 | 1 红 | 告警归属（**为此补了一条用例**） |
| M7 每段尾部不 trim | 1 红 | 段间只能一个换行（**为此补了一条断言**） |
| M8 结尾不留换行 | 1 红 | 空配置也一个换行 |
| M9 每行各自成段 | 1 红 | 同源连续行合并 |
| M10 读失败措辞变了 | 1 红 | 前缀判据 |
| M11 顶层非数组的尾巴少了几个词 | 1 红 | 尾巴判据 |
| M12 告警参数不带引号 | 5 红 | **§138 的病根本身** |
| M13 控制字符十六进制改成大写 | **第一轮绿**，见下 | 转义大小写 |
| M14 写回时不递归组子行 | 2 红 | `FormatRow` |
| M15 读入时不递归组子行 | 2 红 | `ParseRow` |

### 六、M13 第一轮的绿，是夹具的哑参数（第三例）

往 `\u` 转义里丢一个控制字符、把 `x4` 改成 `X4`——**什么都没变**，因为夹具选的是 `0x01`，
十六进制是 `0001`，**全是数字**。改大小写在纯数字上不改变任何字符。

这已经是同族第三例：§136 的 RLE 夹具 `blockSize` 恰好是 1（"按类型取 1"与"按 blockSize 取"
同答案），§137 的 M9（判据读一个会被夹具覆写的槽），这里是**变异的两个取值在夹具上不可区分**。
判据是：造好变异先问一句"换个参数/换个字符，结论会变吗"——若不会，红不了不是产品的错。

改法：再补一个 `\u001f`（带字母），M13 立刻红。用例注释里把这件事写清楚了，因为
下一个往这条断言里加控制字符的人会重复它。

### 七、覆盖与状态

上游 6 条 `it` → 本仓 **9 条**（6 条对应 ＋ 3 条自有），`Dsh.Config.Tests` 从 **58** 条涨到 **67** 条，
全绿、零跳过。十五条变异全红、各打各的通道；`RESTORE BUILD: ok`、`RESTORE TEST: 67 通过`。

全仓 27 个测试工程 / 总计 3,718（3,717 通过 / 1 跳过）/ 0 失败；`dotnet build Dsh.slnx` 0 警告 0 错误。

新增差异两条：`C176`（渲染器落在 `Dsh.Config`；读/解析失败只判前缀与尾巴）、
`C177`（来源比较走方言写回，不用 `JSON.stringify`）。**没有新增 `gap`**。

`apps/cli` 还剩：`bin.ts` 接线（真读 profile / 真装载 / 真退进程，是全仓最后一段"真跑起来"的路径）、
`profile-boot.ts`（353 行）、`plugin.ts`、`dump-config-schema.ts`（前置：`generateConfigSchema`）、
`startup-diagnostics.ts`（前置：`app-boot` 3,025 行 ＋ `util.inspect` 子集）。

**下一步建议**：`profile-boot.ts`。它是 `bin.ts` 唯一的实质依赖（353 行，读 profile 目录 +
合成层），做完之后 `bin.ts` 剩下的就只是"把已有的接缝接上进程"——`IAppStdin` / `IShutdownTimer` /
`CliInternals.Schedule` 三处接缝都已在 §137、§136 落好，正好收口。

---

## §139 `app-boot` 的补丁文件层：三条写法会被锚定、两条不会，和一条空 `!!js` 规则

### 一、为什么不是 `profile-boot.ts`（上批建议它）

§138 结尾建议下一步做 `apps/cli/src/profile-boot.ts`（353 行），理由是"它是 `bin.ts` 唯一的实质依赖"。
读了它的 import 清单就停住了：**它从 `@deepseek-ai/dsh-app-boot` 取了 12 个符号**——
`boot` / `createRuntimeResolution` / `initProfile` / `installFailLoud` / `loadOverlayPatches` /
`loadProfile` / `reportSkippedBundles` / `PluginPackages` / `PROFILE_PATCH_FILENAME` /
`PROFILE_TEMPLATES` / `resolveProfileDir` / `ProfileContext` / `Profile` / `RuntimeResolution`，
而那个包是 **3,025 行**、一行都没移植。353 行是这个文件的长度，不是这一片的长度。

于是从 app-boot 里挑**唯一不需要 cordis 的那一层**：补丁文件的读取与解析
（`loadOptionalPatches` / `loadOverlayPatches` / `parsePatchList` / `anchorInsertedPluginNames`，
约 80 行）。它有两个好处：`profile.ts` 与 `profile-boot.ts` 都要用它；而且它正好关掉
`C176` 里那句保留条款——§138 的 dump 夹具当时只能手搓 `PatchOptions`，因为"文件 → 补丁"这段没移植。

上游 spec 是 `user-patches.spec.ts`（480 行、5 个 `describe`），但**只有第一个 `describe` 属这一层**
（`loadOptionalPatches`，6 条 `it`，其中一条 `it.each` 跑两遍 = 8 次执行）；其余四组都要真
`boot()` ＋ 真 Loader ＋ 真插件文件，属于装载面。

### 二、"跳过"与"抛"的分界（这一层的主判据）

| 情形 | 可选层（`cordis.patch.yml`） | 覆盖层（`--patch` / bundle 补丁） |
|---|---|---|
| 文件不存在 | **返回 null**（"没有这一层"） | **抛** `failed to read overlay`（调用方点了名） |
| 文件在，但读不动（同名的目录 / 权限） | 抛 | 抛 |
| YAML 解析不了 | 抛 | 抛 |
| 顶层不是数组 | 抛 | 抛 |
| 条目不是映射 | 抛（且说出"第几条、哪个文件"） | 抛 |

上游注释把理由写得很直白：*"a present patch file that cannot apply is a misconfiguration and must
fail loud at boot, never be silently skipped"*。**只有 ENOENT 算缺席**——所以"同名的是个目录"
那条用例（Windows 上抛 `UnauthorizedAccessException`）必须走到"抛"那一侧，而不是被吞掉。

### 三、锚定：三条写法会被改写，两条"看起来该改写"的不会

`insert` 里的插件名会被改写成 file URL——**基准是补丁文件所在目录**，不是当前工作目录：

| 写法 | 结果 | 为什么 |
|---|---|---|
| `C:/abs/rule.mjs` | 改写 | `isAbsolute` |
| `./rule.mjs` | 改写 | 字符串前缀 `./` |
| `../child.mjs` | 改写（锚到父目录） | 字符串前缀 `../` |
| `.\rule.mjs` | **不改写** | 上游判的是 `'./'`，反斜杠不在其列 |
| `C:rule.mjs` | **不改写** | `path.win32.isAbsolute('C:foo')` 是 **false** |
| `@scope/pkg` / `cordis:group` | 不改写 | 既非绝对也无相对前缀 |
| 补丁自己的 `name` | **不改写** | 那是"打得准不准"的断言名，改写会让它与目标行对不上 |

后两条"不改写"是这一片最容易写错的地方：一个把它当"相对路径"顺手改掉，一个拿
`Path.IsPathRooted` 去判（它对 `C:foo` 答 true）。组子行要**递归**改写，递归条件照抄上游：
`entry.group && Array.isArray(entry.config)`。

### 四、五处平台差（`C178`）

| # | 上游 | 本仓 | 坑 |
|---|---|---|---|
| ① | `error.code === 'ENOENT'` | 只认 `FileNotFoundException` / `DirectoryNotFoundException` | .NET 的异常类型比 errno 粗，其余 IO 必须继续上抛 |
| ② | `path.isAbsolute` | 照 Node 规则**手写** | `Path.IsPathRooted("C:foo")` 是 true（Node false）；`Path.IsPathFullyQualified("/foo")` 是 false（Node true）——**两个 BCL 函数各差一处** |
| ③ | `pathToFileURL` | `new Uri(path).AbsoluteUri` | 空格 / `#` / `%` 必须百分号转义；拼字符串会在 `#` 处截断 |
| ④ | `resolve(base, name)` | `Path.GetFullPath(Path.Join(...))` | JS 那边相对名靠 `resolve` 规范化 |
| ⑤ | 空 `!!js` 抛 | `YamlConfig` 抛 | 见下节 |

②的非 Windows 那一支在本机**零判据**（同 `C174` 的 M9），照 POSIX 规则如实写着并在注释里标了。

### 五、"空 `!!js` 该抛"这条规则是怎么定下来的

上游 `user-patches.spec.ts` 有一条用例同时喂两种坏文件，其中一种是 `a: !!js`（**没有正文**），
期望 `failed to parse patches`。js-yaml 那边的路径是：tag 定的是
`resolve: data => typeof data === 'string'`，而"没有正文"的标量让 resolve 拿不到字符串，
于是报"无法解析这个显式标签"。

**本仓原先不会抛**——`YamlConfig.ConvertScalar` 见了 js 标签就直接 `new JsExpression(scalar.Value)`，
空正文变成空表达式。把它补成规则时，判据必须落在 **Style** 上，而不是"值是不是空"：

- `a: !!js` —— Plain 空标量，**没写正文** → 抛；
- `a: !!js ""` —— DoubleQuoted，**作者明确给了空串** → 合法的空表达式。

所以那条用例里放了**对照组**。没有它，这条规则就分不清是在判"没正文"还是"值为空"——
而这两种情况在同一行代码上只差一对引号。变异 M13（去掉 Style 判断）就是冲着这处差别去的。

### 六、两个被用例当场抓到的实现错

1. **`Optional.Of(null)` 是"有值、值为 null"**，不是"没有值"。解析 `disabled` 时我无条件写了
   `Disabled = Optional<bool?>.Of(disabled)`，于是**表达式型**的那条补丁同时宣称"把 disabled 清空"
   （`HasValue` 为 true、值为 null）。用例 `ReadsDisabledAsEitherABooleanOrAnExpression` 的第二半
   当场红。修法不是加判断，是让两副面孔**结构上互斥**：表达式只设 `DisabledExpression`，布尔只设 `Disabled`。
   （变异 M15 把这一步退回去，红灯复现。）
2. **M4 第一版是 `throw;`** —— 于是 `catch (FormatException error)` 里的 `error` 成了"声明但从未使用"，
   `CS0168` 被警告即错误拦下，结局是 `BUILD-FAILED`。**编译不过既不是红也不是绿**，
   改法是保留"丢掉前缀"这个语义、但让 `error` 真被用到：`throw new FormatException(error.Message, error);`。

### 七、十七条变异，和一条刻意不写的

| 变异 | 结果 | 打在哪 |
|---|---|---|
| M1 可选层把缺席读成错误 | 1 红 | "没有这一层" |
| M2 可选层吞掉一切读失败 | 1 红 | 同名目录必须抛 |
| M3 覆盖层把缺席读成没有这一层 | 1 红 | 调用方点了名 |
| M4 解析失败丢掉前缀 | 1 红 | 诊断前缀 |
| M5 非数组的尾巴少两个词 | 2 红 | 文案尾巴 |
| M6 条目序号差一 | 1 红 | "第几条" |
| M7 锚定基准用当前目录 | 1 红 | 基准目录 |
| M8 `../` 不再锚定 | 1 红 | 前缀集合 |
| M9 反斜杠相对写法也锚定 | 1 红 | 前缀集合（反面） |
| M10 用 `Path.IsPathRooted` | 1 红 | `C:foo` |
| M11 不递归锚定组子行 | 2 红 | 递归条件 |
| M12 补丁自己的 `name` 也被锚定 | 2 红 | 断言名不受影响 |
| M13 空 `!!js` 丢掉 Style 判断 | 1 红 | Plain vs DoubleQuoted |
| M14 空 `!!js` 规则整个删掉 | 1 红 | 同上 |
| M15 `disabled` 的两副面孔合并 | 1 红 | §六.1 |
| M16 `insert` 不是列表时静默跳过 | 1 红 | 形状校验 |
| M17 认不出的键改成报错 | 1 红 | `C061` 的取舍 |

**刻意不写的一条**：不给"`Resolve` 是否规范化"写变异。把 `Path.GetFullPath` 删掉之后
URL 一模一样——`new Uri(...)` 自己就会压掉 `.`/`..` 段。那会是一个**红不了的变异**，
而红不了并不说明代码没问题，只说明那条判据读的东西不在那一层。写进脚本注释，免得下次再试。

### 八、覆盖与状态

上游 8 次执行 → 本仓 **14 条**（8 条对应 ＋ 6 条自有：反斜杠相对名、驱动器相对名、
覆盖层的措辞与缺席、认不出的键丢弃、`disabled` 两副面孔、`insert` 非列表），
`Dsh.Config.Tests` 从 **67** 涨到 **81**，全绿零跳过。十七条变异全红、各打各的通道；
`RESTORE BUILD: ok`、`RESTORE TEST: 81 通过`。

全仓 27 个测试工程 / 总计 3,732（3,731 通过 / 1 跳过）/ 0 失败；
`dotnet build Dsh.slnx` 0 警告 0 错误。

新增差异两条：`C178`（五处平台差 ＋ 空 `!!js` 规则）——accepted；
`C179`（**补丁文件里把组的 `config` 换成一串行，本仓拿到的是原始字典**，之后 insert 进该组会被
静默丢掉）——**gap**。这条是这一片唯一"看见了但没修"的洞，修法只有一处（在 `EntryPatcher` 里按
目标行是不是组来决定要不要把新 `config` 解析成行），且会改它"从不因数据抛异常"的契约，留给单独一批。

**下一步建议**：`profile.ts` 的文件层（`resolveProfileDir` / `PROFILE_TEMPLATES` / `initProfile` /
`loadProfileDirectory` / `loadProfile` / `readProfilePatches`），仍**跳过**它的运行时解析
（`createRuntimeResolution` / 符号链接投影，要真 `node_modules` 与 Node 的解析器）。
或者先修掉 `C179`（小，但动的是已交付的 `EntryPatcher`）——两者都比 `profile-boot.ts` 更靠得住，
因为那个文件的一半依赖在 `boot()` 上。

---

## §140 `C179` 收口：转换的闸门只能开在 `ApplyOverride`，而"新行进不进索引"是另一件事

上一节结尾留了两条路：`profile.ts` 的文件层，或者先修 `C179`。选了后者——它小、已交付、
而且是**静默丢行**（不报错、不告警、树上少几行）。这一节只讲"为什么修法只能是这一处"，
以及一条看起来该一起修、其实不该动的行为。

### 一、病灶两处，只有一处是病灶

`C179` 登记时写的是"两处受影响"：

1. `ApplyInsert` 里的 `target.Config as IReadOnlyList<EntryOptions> ?? []` ——
   往组里插入时**把刚被补丁换上去的子行当空的**。
2. `IndexRange` 里的 `row.Config is IList<EntryOptions>` —— 后续补丁打不到那些子行。

第 1 条是病灶：丢数据、无提示。第 2 条**不是**——它是上游的行为。上游 `applyEntryPatches` 里
`buildMap` 只在**开头**和**每次 insert 之后**跑（`buildMap(insert)`），覆盖换进来的行
从来不进 `entryMap`。上游 `renderConfigDump` 的注释把这句写在明面上：

> even patch-visibility corner cases (a later layer targeting a group child a plain config
> replacement introduced, **which the single-pass id index never sees**) compose identically

所以"打不到"要照抄，否则 `--dump-config` 打出来的层级 diff 会与真正启动时不同。
**登记时把两处并列，是没读那句注释**；这一节把它拆开。

### 二、为什么闸门只能开在 `ApplyOverride`

补丁文件里那条补丁**不写** `group: true`：

```yaml
- id: nested
  config:
    - id: child
      name: ./child.mjs
```

它在 JS 里能成立，是因为 `EntryOptions` 是**结构化类型**：`target.config = value` 赋进去，
那串字典就已经是"一串行"。本仓要从 `Dictionary` 变成 `EntryOptions`，就必须知道
**目标行是不是组**——而这个信息在 `PatchDocument` 里没有（补丁自己不说，目标行在别的文件里）。
只有 `ApplyOverride` 同时握着"目标行"和"补丁"。

闸门取的是**改完之后**的 `group`：`overrides.Group ?? target.Group`。
写 `target.IsGroup` 会漏掉"这一批里前一条把普通行提升成组、后一条往里插"那一支
（变异 M3 专打这一条）。反过来放宽成"除非明确不是组"（`is not false`）会把
**普通插件 config 里的对象数组**也读成行——那是插件自己的数据，不是配置树（M2）。

### 三、`TryRows`：不抛，且认不出的键**丢掉**

`EntryPatcher` 的契约是"从不因数据抛异常"（一份打歪的补丁只该换来一条告警）。
所以 `EntryDocument.TryRows` 读不动就返回 `null`，调用方留住原值：

- `config: [1, 2]` —— 元素不是映射 → `null` → 原样留着（上游也当不透明数据留着）。
- 某个已知键类型不对（`name: 5`）—— 同样 `null`。

**认不出的键在这里不报错**，与配置文件行那边（`C061`：报错）相反。理由是本仓
`EntryOptions` 字段固定：**丢掉一个键 vs 丢掉整段子行**，前者损失小得多。
上游两边都留着（`[key: string]: any`），这两条都写进 `C179` 而不是藏着。

### 四、六条变异，各打一条通道

| 变异 | 结局 | 打的是 |
|---|---|---|
| M1 转换整个删掉 | 6 红 | 回到 `C179` 之前（症状本体） |
| M2 闸门放宽成 `is not false` | 1 红 | 非组行的对象数组不该被读成行 |
| M3 闸门只看 `target.IsGroup` | 1 红 | "先提升成组、再插入"那一支 |
| M4 宽容位翻成严格 | 1 红 | 补丁行多一个键就整段放弃 |
| M5 把 `FormatException` 抛回去 | 1 红 | `EntryPatcher` 不抛异常的契约 |
| M6 转换完顺手 `IndexRange` | 2 红 | 替换进来的行**不该**进索引（连带 `ConfigDumpTests` 那条） |

M6 连带红了 `ConfigDumpTests.ComposesAllLayersAsOneFlattenedPatchListExactlyLikeBoot`——
说明"单遍索引看不见替换来的子行"在 dump 层本来就有判据，§138 那次写它时没想到会在这里复用。

**刻意不写的一条**：`TryRows` 开头那句"已经是行就原样交回"没有变异。去掉之后
`List<EntryOptions>` 与 `EntryOptions[]` 都会走 `ParseRows`，要么抛了被吞、要么交回原实例，
**两条路径最终都交回同一个实例**——红不了。同 §139 那条（`Resolve` 是否规范化），
红不了只说明判据读的东西不在那一层。

### 五、覆盖与状态

8 条新用例（`EntryPatcherTests` 7 ＋ `PatchDocumentTests` 1 条端到端，钉住"替换用的
`config` 里子行名**不**锚定"——锚定是 `insert` 独有的特权），`Dsh.Config.Tests` 81 → **89**，
全绿零跳过。六条变异全红、各打各的通道；`RESTORE BUILD: ok`、`RESTORE TEST: 89 通过`。

全仓 27 个测试工程 / 总计 **3,740**（3,739 通过 / 1 跳过）/ 0 失败；
`dotnet build Dsh.slnx` 0 警告 0 错误。台账 **212 条（193 accepted / 10 resolved / 9 gap）**，
`C179` 由 gap 改 accepted，check 硬错误 0。

⚠️ 这次跑基线时 `Dsh.Session.Tests` 在批量串行里**挂了 10 分钟**没有汇总行
（§130 同族；这次 `Dsh.Llm.Tests` 反而正常报 96）。掐掉单独跑 312 通过 / 255 ms。
另外中途把工具返回值的 `chars=0-3004`（**输出字符数**）当成了"前 24 个工程的合计"，
白算了一轮 3472 —— 教训写进 `11-test-baseline.md` 第 18 次的注记里。

**下一步建议**：`profile.ts` 的文件层（`resolveProfileDir` / `PROFILE_TEMPLATES` / `initProfile` /
`loadProfileDirectory` / `loadProfile` / `readProfilePatches`），仍**跳过**运行时解析
（`createRuntimeResolution` / 符号链接投影，要真 `node_modules` 与 Node 的解析器）。
`profile-boot.ts` 依然不建议碰：它的 12 个依赖全在 app-boot 上，而 app-boot 的
`boot()` 装配（含 cordis 容器）一件都还没移植。
另一个够小、够独立的口子：`app-boot` 的 `installFailLoud`（未捕获异常/未处理拒绝的出口），
判据是"进程退出码 + 打了一行什么"，不需要 cordis。

---


## §141 `app-boot` 的 profile 文件层：六次执行、五处差，和一个零判据的 `JsonConfig`

上一节结尾给的路口是"`profile.ts` 的文件层"。这一节记录它到底能切出多少、什么切不动，
以及顺手抓到的一个从 B 批就在、全仓零红的写回缺陷。

### 一、823 行里能切出来的那一半

`profile.ts` 有三簇东西，前置条件完全不同：

| 簇 | 什么 | 为什么能/不能做 |
|---|---|---|
| 文件层 | `resolveProfileDir` / `initProfile` / 清单读写 / bundle 的补丁文件列表 / 两个锚点的目录解析 / `composeEntries` | **能做**：纯路径与文件，判据是"写出去的字节"与"解析到哪个目录" |
| 装载层 | `loadProfileDirectory` / `loadProfile` | **做不了**：循环里有一句 `evaluatePluginCompatibility(...)`，要 node-semver 的 `satisfies(range, { includePrerelease: true })`；全仓 `grep -rn semver src/` 零命中 |
| 运行时解析 | `createRuntimeResolution` / `ProfileRuntimeResolution` / `removeLinkProjections` | **做不了**：要 Node 的 ESM/CJS 解析器与真符号链接 |

第二簇最诱人——它是 `bin.ts` 真正调用的东西。但把兼容性判定写成"恒通过"的接缝，
就是"一条永远绿的判据"：装了不兼容 bundle 的 profile 在本仓会照常启动，而上游会跳过它并
写进 `skippedBundles`。**所以宁可让这两个函数留在未移植一侧**，并在 `csproj` 注释里写明理由，
而不是给一个看起来能跑的空壳。

`profile.spec.ts` 814 行 29 条 `it` 里，**只有 6 次执行**落在这一簇：
`resolveProfileDir` 1、`initProfile` 1、manifest round-trip 1、`resolveBundleDir` 2、`composeEntries` 1。
其余 23 次分别归装载层（13）、运行时解析（9）、`removeLinkProjections`（3）。

### 二、五处差

1. **`basename` 与 `Path.GetFileName` 差尾分隔符。** `basename("C:/a/b/")` 是 `b`，
   `Path.GetFileName("C:/a/b/")` 是**空串**。清单名从这里出，漏了就是 `dsh-profile-`。
   `resolveProfileDir` 拼出来的路径不带尾分隔符，所以上游没有能红的判据——本仓补了一条
   （把带尾分隔符的目录直接交给 `initProfile`）。
2. **两个锚点的顺序是契约。** 安装在前、profile 在后：出厂 bundle 必须来自与运行中的 dsh
   同一份安装，否则一次 `pnpm add` 就能让插件与宿主拿两个不同的 cordis。上游的三向分支用例
   里两个名字各只在一侧存在，**顺序反过来也不会红**——补了一条同名双份的。
3. **`dsh.profile.bundles` 上游不校验类型。** 写成字符串时 `for (const x of bundles)` 会
   **逐字符迭代**，然后在某处炸得莫名其妙。本仓当场抛，说清楚是哪一段。
4. **`resolve.paths` 末尾还拼 Node 的全局目录**（`$HOME/.node_modules`、`$PREFIX/lib/node`）。
   不拼：每个候选都要"该目录下有 `package.json`"才算命中，那几个目录在本场景不存在。
5. **清单在 JS 里是对象。** 多余字段随 `{...manifest}` 一起写回；本仓若用强类型对象就会
   **吃掉**用户手写的 `scripts` / `private`。所以清单在内存里是 `Dictionary<string, object?>` 数据树，
   并有一条用例专门判"认不出的字段还在"。

另外两处**照抄**（看着像 bug，但是上游的行为）：`Read` 里 JSON 解析失败**不加** `<bin>:` 前缀
（上游让 `JSON.parse` 的 SyntaxError 原样冒出去）；`bundlePatchFiles` 的 `patch` 缺席与
`patch: [1]` 是同一条错误文本。

### 三、顺手抓到的：`JsonConfig` 一直在 Windows 上写 CRLF，而且零判据

写字节级判据（`initProfile` 写出来的 `package.json` 必须与 `JSON.stringify(…, 2) + '\n'` 逐字节相同）
第一次跑就红了：期望 `\n`、实际 `\r\n`。

根因是 `JsonSerializerOptions.NewLine` 的默认值就是 `Environment.NewLine`——**在 Windows 上是 `\r\n`**。
这条从 B 批就在：`EntryFileTree` 的 JSON 写回一直带着 CRLF。为什么全仓没红？

> **`JsonConfig` 一条判据都没有。** 十五个配置层用例读的都是"读回来对不对"，
> 没有一个读"写出去的字节长什么样"。

`JsonConfig.Dump` 的调用方只有 `EntryFileTree` 与（新加的）profile 写回，两边都没有字节级判据。
修法是一行 `NewLine = "\n"`，另补 5 条 `JsonConfigTests`（形状、数值类型、拒绝注释与尾逗号、
非 ASCII 转义的**已知差**、`!!js` 写成 `__jsExpr` 对象）。

非 ASCII 那一条**不修**：`System.Text.Json` 把非 ASCII 转成 `\uXXXX`，`JSON.stringify` 原样输出；
换 `UnsafeRelaxedJsonEscaping` 会在 trim/AOT 下牵进反射路径。用例把**当前**行为钉住——
谁哪天改对了，那条会红，逼着他来改 `C180` 而不是悄悄改掉。

### 四、十一条变异

| 变异 | 结局 | 打的是 |
|---|---|---|
| M1 名字校验丢掉 `node_modules` | 1 红 | Node 的保留名 |
| M2 名字校验丢掉 `..` | 1 红 | 穿透形状 |
| M3 `initProfile` 无条件重写清单 | 1 红 | "已有文件永不覆盖" |
| M4 `NewLine` 拿掉 | 2 红 | JSON 写回的换行（字节级） |
| M5 `BaseName` 不削尾分隔符 | 1 红 | `basename` 与 `GetFileName` 的差 |
| M6 两个锚点顺序反过来 | 1 红 | 安装优先 |
| M7 不跳过 `node_modules` 段 | 1 红 | Node 的查找顺序 |
| M8 精确元组放宽成前缀 | 1 红 | 归一化只认逐位相等 |
| M9 没事也写回清单 | 1 红 | "删到了才写回" |
| M10 字符串形态的 `patch` 不被接受 | 1 红 | 一个文件 vs 一组文件 |
| M11 层序反了 | 1 红 | 后一层覆盖前一层 |

跨两个源码工程（`Dsh.Config` / `Dsh.Boot.AppBoot`）与两个测试工程，所以脚本里每个变异
自带"该跑哪个测试工程"——跑全部两个会让 11 条变异变成 22 次往返，而每条只可能在一个工程里红。

**刻意不写的一条**：把 `composeEntries` 的默认告警汇从 `null` 换成 `warning => { }` 是**同义改写**，
两种写法都吞掉告警——红不了不说明判据没牙齿，只说明那个变异根本不改变行为。
要判"静默"只能拿真 boot 的重复告警去比，那是装载面的事。

### 五、覆盖与状态

新工程 `Dsh.Boot.AppBoot`（4 个源文件）＋ `Dsh.Boot.AppBoot.Tests` **24 条**
（`ProfileLayoutTests` 6 / `ProfileManifestTests` 8 / `BundleResolverTests` 5 / `EntryCompositionTests` 3
＋ 临时目录夹具），`Dsh.Config.Tests` 89 → **94**（`JsonConfigTests` 5 条），共 **+29**。
十一条变异全红、各打各的通道；`RESTORE TEST` 两个工程都回到 94 / 24。

全仓 **28 个测试工程 / 总计 3,769（3,768 通过 / 1 跳过）/ 0 失败**；
`dotnet build Dsh.slnx` 0 警告 0 错误。台账 **214 条（195 accepted / 10 resolved / 9 gap）**，
新增 `C180`（`JsonConfig` 的换行与非 ASCII）与 `C181`（profile 文件层的四处差），check 硬错误 0。

这次给每个工程加了 **150 秒 `timeout`**：`Dsh.Session.Tests` 表现正常（312 通过 / 237 ms），
没有复现 §140 那次的挂死——但它是偶发，不是已修。

**下一步建议**：**先做 node-semver 的子集**（`satisfies` ＋ `valid`，`includePrerelease` 语义），
它是 `loadProfileDirectory` / `loadProfile` / `plugin-compatibility.ts`（117 行）/
`profile-compatibility.ts`（141 行）四块的共同前置，一次能打开 13 次上游执行；范围要卡死
（只做 dsh 自己用到的范围语法：`^` `~` `>=` `<` `*` 与 `||`），并把 node-semver 的边界
（`0.x` 的 `^` 行为、预发布只匹配同 version tuple）逐条对。另一条更小、更独立：
`app-boot` 的 `installFailLoud`（未捕获异常/未处理拒绝的出口，判据是进程退出码 + 打了一行什么）。

---

## §142 SemVer 子集：判据不许手写一行

上一节结尾给的路口是"先做 node-semver 的子集"。这一节记录它为什么必须先做、判据从哪来，
以及三处**只有真 semver 才判得出来**的实现错。

### 一、为什么是这一片

`app-boot` 有四块都依赖 npm 的 `semver@^7.8.5`：`loadProfileDirectory` / `loadProfile`（装载面）、
`plugin-compatibility.ts`（117 行，判插件的 dsh 要求）、`profile-compatibility.ts`（141 行，判
"精确版本豁免"）。全仓 `grep -rn semver src/` 此前**零命中**，所以这四块一起卡着——
上一节把 `loadProfileDirectory` / `loadProfile` 留在未移植一侧，理由正是这个。

按上游实际调用面，只需要三件：`valid`（`semver.valid(x) !== null`）、`parse`（要 `.version` 与 `.build`
两段）、`satisfies`（要 `{ includePrerelease: true }`）。其余（`Range.set` / `minVersion` /
`validRange` / `rcompare` / `gt` / `gte` / `prerelease`）B4 用不到，写进 csproj 注释里明说，免得下次再猜。

**两个 `includePrerelease` 模式都实现了**。上游这四块只传 `true`，但 `false` 那一档另有一条
「预发布只匹配同 version tuple」的规则（`1.0.0-alpha` 不满足 `^1.0.0`）。它便宜（十几行），
而写成"恒通过"的接缝就是**一条永远绿的判据**——§141 已经在 `evaluatePluginCompatibility` 上
拒绝过一次这种做法。

### 二、判据的来源：真的 `semver@7.8.5` 算出来的表

这一层最大的风险不是实现难，而是**期望值写不出来**。手写等于凭直觉，而直觉在这里必错：
`semver.parse('v1.2.3')` 是**成功**的，`semver.satisfies('0.1.7-alpha.1', '>=0.1.7')` 是**假**，
`semver.satisfies('1.2.3', '')` 是**真**——三条都跟"看着像"相反。

所以这一层的期望值一行都不手写：`test/Dsh.Semver.Tests/generate-golden.mjs` 用真 `semver@7.8.5`
算出一张表（42 个版本 + 124 组顺序 + **2,720** 组范围），产物 `golden/semver-7.8.5.json` 随工程入库，
作为 `Content` 拷到输出目录。**脚本入库**这一条是老纪律：语料要能被重放，否则别人只能信我的结论。

表的形状也有讲究：
- 版本表同时给 `valid` / `version` / `build` / `exact` 四项——`exact` 复刻的是 `profile-compatibility.ts`
  的 `isExactPluginVersion`（`parse` 非空 **且** 原串逐字等于规范写法）。
- 顺序表把 SemVer 2.0.0 那条优先级链全部两两比一遍（11×11），再加三组构建元数据的对照。
- 范围表按「80 个范围 × 2 个模式 × 17 个版本」生成，C# 侧聚成 160 条用例（每条用例内逐版本比，
  失败消息里带上是哪个版本不对）。

### 三、三处实现错，全是"看着像"写反的

第一版 333 条用例、**3 红**，全在范围脱糖上：

1. **`^1.2.3` 的下界不该带 `-0`**。我按"`includePrerelease` 为真就都带"写成了
   `>=1.2.3-0 <2.0.0-0`，于是 `0.2.0-0` 满足了 `^0.2.0`——而上游是**不满足**。
   读 `replaceCaret` 才看清：`z` 只出现在两个 X 分支，三段齐全那一支不带。
2. **`~1.2` 的下界反而要带 `-0`**。上游注释写得很直白：「让 `~1.2` 与 `1.2.x` 等价」。
   我按"tilde 从不带 `z`"写，于是 `1.2.0-alpha` 不满足 `~1.2`——上游是**满足**。
3. **数字段的上限是 `MAX_SAFE_INTEGER`，不是 Int64**。我原先按"超出 Int64 判非法"写，
   而 golden 里的 `observations` 直接给出答案：`9007199254740991.0.0` 合法、`...992.0.0` 不合法。
   上游 `new SemVer` 里那句 `if (this.major > MAX_SAFE_INTEGER) throw` 才是真边界。
   这一条**不构成差异**（两边一致），但它长得像"溢出保护"，必须写进账本免得下次又按 Int64 写。

三处都不是逻辑难，是**规则反直觉**。这也正是"拿真东西算表"的价值：三次红都只花了一分钟定位。

另有一处不是实现错、而是**边界归属**：空串范围在 semver 里是合法的 `*`（`satisfies(v, '')` 给 true）。
上游 `plugin-compatibility.ts` 那句 `range.trim() !== ''` 是**调用方**的闸门——空串要算"不满足"。
把它焊进库里等于把调用方的策略当成语言规则，所以这一层保留 `*` 语义，并有一条用例
（`TreatsAnEmptyRangeAsAnyBecauseTheCallersGuardIsNotThisLibrarysJob`）把这件事钉在明面上。

### 四、十五条变异

| 变异 | 结果 | 打的是哪条通道 |
|---|---|---|
| M1 `^` 三段下界复用 `-0` | 1 红 | `0.2.0-0` / `^0.2.0` |
| M2 `~` 部分版本丢 `-0` | 1 红 | `1.2.0-alpha` / `~1.2` |
| M3 `>*` `<*` 退化成 ANY | 1 红 | 「什么都不允许」 |
| M4 `<=` 次版本进位偏一档 | 1 红 | `<=1.2` 的上界 |
| M5 连字符下界丢 `-0` | 1 红 | `1.2.3-alpha` / `1.2.3 - 1.2.3` |
| M6 去掉不带预发布模式的 tuple 规则 | 1 红 | `includePrerelease=false` |
| M7 去掉 `MAX_SAFE_INTEGER` 检查 | 3 红 | 版本表 + 边界用例 |
| M8 去掉长度上限 | 1 红 | 257 字符的版本 |
| M9 解析前不 trim | 2 红 | `" 1.2.3 "` |
| M10 比较子 `<` 放宽成 `<=` | 1 红 | 下界 |
| M11 预发布里「数字 < 字母数字」翻转 | 1 红 | `alpha.1` vs `alpha.beta` |
| M12 正式版与预发布改成相等 | 2 红 | `rc.1` vs `1.0.0` |
| M13 X 次序检查失效 | 1 红 | `1.x.3` |
| M14 空备选不再是 ANY | 2 红 | 空范围 |
| M15 `Satisfies` 不再吞非法范围 | 2 红 | `broken` / `file:../dsh` |

**刻意不写的一条**：连字符上界 `<=to` 与 `<to+1-0` 在现有版本集合上结论**完全相同**
（`<=2.3.4` 与 `<2.3.5-0` 对 `2.3.4` / `2.3.5-alpha` 都给同一边）。改它跑不出红，只说明那个变异
不改变可观测行为——写一条假的还不如不写，把理由写进脚本头注。

M7 的写法也踩了一次：第一版把三行比较整段删掉，`major`/`minor`/`patch` 变成"赋值未使用"
（`CS0219`，而本仓警告即错误）→ `BUILD-FAILED`。改成 `major > long.MaxValue`（语义恒假、
不是编译期常量、仍保留变量的使用）才对。

还有一处顺手修掉的**既有漂移**：`02-differences.md` 里 `C179`/`C180`/`C181` 三行是上一节**手写**的，
与 `differences.jsonl` 已经不一致（手写版短、jsonl 版全）。跑一次 `diff_register.py render`
把它拉回来——这也说明"登记表不得手改"那条纪律不是形式主义：手写一次就开始漂，而表格比 decision
更常被人读。

### 五、覆盖与状态

新工程 `Dsh.Semver`（2 个源文件：`SemVer` 值 ＋ `SemVerRange` 范围；三个入口 `Valid` / `TryParse` / `Satisfies` 挂在 `SemVer` 上，不另立 facade 类——`Dsh.Semver.Semver` 这种「命名空间段与类同名」的写法会把调用方的 `using` 搞成歧义）＋ `Dsh.Semver.Tests` **373 条**：
版本表 42 × 2 判（解析 / 精确）、顺序表 124、范围表 160（行内 17 个版本）、边界 5。

全仓 **29 个测试工程 / 总计 4,142（4,141 通过 / 1 跳过）/ 0 失败**；`dotnet build Dsh.slnx` 0 警告 0 错误。
台账 **215 条（196 accepted / 10 resolved / 9 gap）**，新增 `C182`，check 硬错误 0。
十五条变异全红，`RESTORE TEST: 373 通过`。

**下一步建议**：前置已经清空，`app-boot` 的装载面可以一次推进两块——
① `evaluatePluginCompatibility` / `pluginCompatibilityWarning`（`plugin-compatibility.ts` 117 行，
上游 **14 条 `it`**，判据是"返回了哪几个未满足项 + 豁免是否命中"），顺带 `getDshRuntimeVersion`
（要读 `package.json`，本仓已有 `ProfileManifest` 那套读法）；
② 然后是 `loadProfileDirectory` / `loadProfile`（`profile.spec.ts` 剩的 **13 次执行**，要 Node 解析器——
上一节已经把 `resolveBundleDir` 的候选拼法做完，但 `createRuntimeResolution` 仍是空的）。
`installFailLoud` 仍然不建议碰：它要 `util.inspect(err, { depth: 4, maxArrayLength: 50 })` 的等价物，
与 `startup-diagnostics` 是同一道坎，值得单独一片来做。

---

## §143 兼容性判定的读/判定面：三个「看着像」的地方，和一个零判据的顶层 `null`

上一节结尾给的路口是"`evaluatePluginCompatibility` 与 `getDshRuntimeVersion`"。这一节把它和
`profile-compatibility.ts` 的读侧一起做完，并记下**为什么写侧要切开**、以及三处"看着像这样、实际不是"。

### 一、为什么是这一片，以及为什么只做一半

`plugin-compatibility.ts`（117 行）与 `profile-compatibility.ts`（141 行）是同一个前置的第二个消费者：
两块都只用 `semver` 的 `valid` / `parse` / `satisfies`，§142 已经把这三件做完了，所以上一节说
"前置已经清空"就是冲它们说的。

但两块都**只做了一半**。`profile-compatibility.ts` 的后半（`setProfileVersionExemption`，4 条上游用例）
要 `withFileLock` ＋ `writeFileAtomic(mode: 0o600)`，也就是 `@deepseek-ai/dsh-atomic-write`——
273 行源码 ＋ 510 行测试，里面有一整套不该被糊过去的契约：随机后缀的临时兄弟文件、`wx` 独占创建、
改名覆盖、**持锁进程已死时的锁接管**、Windows 上 `EACCES`/`EBUSY`/`EPERM` 的指数退避重试。
把锁写成"直接写文件"能让那 4 条用例全绿，而绿的那个东西不是原子写。

所以这一节交付的是**判定**：`PluginCompatibility.Evaluate` / `Warning` / `ReadRuntimeVersion`、
`ProfileCompatibility.Read` / `ReadVersionExemptions` / `IsExactVersion` / `ValidateVersionExemption`。
写侧整块留给下一片，`csproj` 注释里写明。上游两份 spec 共 41 条 `it`，这里覆盖 **37 条**。

### 二、上游用例的对照：哪几条换了形状，以及为什么不能照抄

`plugin-compatibility.spec.ts` 是 **29 条 `it` / 87 次执行**（`it.each` 展开后的次数比条目数大三倍，
按"条数"记会严重低估），`profile-compatibility.spec.ts` 是 **12 条 / 27 次执行**。

三类在这边换形状：

**① 原型链那三条 → 不写。** 上游拿 `Object.create(...)` 造"继承来的" `peerDependencies`、
`engines`、豁免表，判的是 `Object.hasOwn`。C# 的字典**没有继承来的成员**，这条性质不可表达。
可以写一条"恒真"的用例让它绿——那正是假绿。改成让**名字过滤**承担同一件事
（只认 `@deepseek-ai/dsh` 与 `@deepseek-ai/dsh-*`），并把 `constructor` / `hasOwnProperty` /
`__proto__` 三个名字留成一条"没有后门"的用例：它们既能当身份，也能当豁免键。

**② `undefined` → 合并进"键缺席"。** JSON 里没有 `undefined`，C# 也没有。上游
`{ [field]: undefined }` 与"键不存在"在这边是同一件事，判定结果相同（都抛）。唯一受影响的是
诊断尾巴（`null` 对 `undefined`），所以 `ReadRuntimeVersion` 里留了一个 `Missing` 哨兵专门把它写成
`undefined`——文案不同，而文案是用户唯一能看到的东西。

**③ `getDshRuntimeVersion()` 的默认参数 → 变成必填参数 ＋ 一个读文件的函数。**
上游读的是相对自身模块的 `../package.json`，那个地方在 npm 包里确实是我们自己的清单；
本仓不是那个包，没有与之同步的版本号（同 `C070` 的取舍）。硬造一个默认路径会让"运行时版本"
变成随部署形态变化、谁也不知道从哪来的隐藏全局。于是：
`ReadRuntimeVersion(path)` 承担上游那 4 条读文件用例（清单非对象、`version` 缺失/非法、读失败、坏 JSON），
`Evaluate(manifest, exemptions, runtimeVersion)` 里版本是**必填**。

### 三、三处"看着像这样、实际不是"

**① 空范围是"不满足"，不是"什么都要"。** `semver` 自己把 `''` 当 `*`：范围表里 `Parse("")` 合法、
`ToString()` 是 `*`。所以上游那句 `range.trim() !== '' && semver.satisfies(...)` 是**调用方**的闸门，
不是库语义。写成"交给 semver 判"会让一个写着空范围的插件永远兼容——一个不知道自己想要什么的插件
被放行，正是这条判定要防的那类静默放行。判据把 `''` / `' '` / `'broken'` 与 `'^0.2.0'` 放进同一张表：
前三个是"这一层"的事，后一个是 semver 的事，混在一起才分得清哪条通道断了。

**② 豁免表里写的是版本，不是范围。** `isExactPluginVersion` 与 `Evaluate` 的 `exempted` 都是
**逐字相等**。判据特意放进去 `*` 与 `^0.1.0`：如果实现拿 `Satisfies` 去比对，这两个会命中，
于是"用户按下的那个精确授权"变成了"对所有版本都生效"。这类漏洞在文件里看上去一切正常。

**③ .NET 的 `$` 还匹配"末尾换行之前"。** 上游包名正则是
`^(?:@[a-z0-9][a-z0-9._-]*/)?[a-z0-9][a-z0-9._-]*$`（JS，无 `m` 标志，`$` 只匹配串尾）。
原样搬到 .NET，`"plugin\n"` 会**通过**——一个尾部换行就能把非法包名混进豁免表。
改成 `\A...\z`，并补一条只有本仓会犯的用例（`plugin\n@1.2.3` 必须抛）。

### 四、十九条变异

| 变异 | 结果 | 打的是哪条通道 |
|---|---|---|
| M1 空范围闸门失效 | 2 红 | `''` / `' '` |
| M2 预发布不参与匹配 | 5 红 | `^0.1.0` 对 `0.1.7-alpha.1` |
| M3 `engines` 满足时仍看 peers | 5 红 | 两字段"独占" |
| M4 `engines` 判完不短路 | 1 红 | 同上另一侧 |
| M5 名字过滤只剩精确包名 | 3 红 | `@deepseek-ai/dsh-session` |
| M6 满足的 peer 也算未满足 | 12 红 | "只返回未满足项" |
| M7 `engines.dsh` 为 `null` 放行 | 1 红 | 非字符串 |
| M8 运行时版本校验被跳过 | 1 红 | 校验顺序 |
| M9 身份字段不判全空白 | 1 红 | `" "` |
| M10 豁免命中即放行 | 2 红 | 精确相等 |
| M11 豁免状态措辞互换 | 1 红 | 告警文案 |
| M12 `workspace:` 不再等于运行时 | 1 红 | 三个协议值 |
| M13 `IsExactVersion` 拿 `Raw` 比 | 2 红 | `v1.2.3` |
| M14 包名锚点换成 `^ $` | 1 红 | 尾部换行 |
| M15 读不了的文件当成没有 | 1 红 | ENOENT 与非 ENOENT |
| M16 `rewritable` 恒为 true | 2 红 | 有坏记录不许改写 |
| M17 形状错误静默返回 | 1 红 | 文件级告警 |
| M18 版本列表不判精确 | 1 红 | `["^1.2.3"]` |
| M19 顶层 `null` 退回归零 | 1 红 | `JsonConfig.Dump(null)` |

两处过程记录：

- **M7 第一版编不过**（`CS0165`：`text` 可能未赋值）。上一节 M7 撞的是 `CS0219`（赋值未使用），
  这一节撞的是同族的另一半（模式匹配出来的变量在某个分支上没有值）。两条都指向同一件事：
  **变异也得是能编译的代码**，删掉/挪走一个 `if` 之前先想清楚它顺带承担了什么。
- **M5 的期望落点第一版写错**。我以为打断"名字过滤"会让 `IgnoresUnrelatedNames…` 变红，
  实测红的是 `ReturnsOnlyTheMismatches…`——因为那条用例里的 `@deepseek-ai/dshx`、`dsh`、`constructor`
  无论带不带前缀都过不了过滤。**变异的期望落点也要求实测**，顺手写等于把变异降级成装饰。

### 五、顺手抓到的一条既有缺陷：`JsonConfig.Dump(null)`

写 `Describe` 之前想当然地觉得"`JsonConfig.Dump` 能渲染任意值"，实测直接
`NullReferenceException`：`JsonNode` 用"节点是 null 引用"表示"没有这个节点"，
不是"这里是一个 JSON null"，于是 `Format(null).ToJsonString()` 是空引用。
嵌套位置一直是对的（给 `JsonObject` 的槽赋 `null` 就是 JSON null），所以这个缺口**只在顶层**——
而 §141 之前 `JsonConfig` 一条判据都没有，`C180` 就是这么长出来的，现在 `C184` 是第二条。

修法一行，判据三面：顶层 `null`、数组里的 `null`、对象里的 `null`。后两条是对照组：
把顶层的修法误推广到嵌套（比如让 `Format` 返回字符串 `"null"`）会让它们红。

### 六、覆盖与状态

`Dsh.Boot.AppBoot` 新增 `PluginCompatibility` / `ProfileCompatibility` 两个源文件，
`Dsh.Config.JsJsonText` 新增 `Record`（`JSON.stringify(record)` 的等价物，紧凑、有序——
顺序是契约，因为这条文本会原样出现在用户看到的不兼容告警里）。
测试 35 条：`PluginCompatibilityTests` 27、`ProfileCompatibilityTests` 8；
`it.each` 的展开用表驱动循环，逐例把上下文写进断言消息。

全仓 **29 个测试工程 / 总计 4,178（4,177 通过 / 1 跳过）/ 0 失败**；`dotnet build Dsh.slnx` 0 警告 0 错误。
台账 **217 条（198 accepted / 10 resolved / 9 gap）**，新增 `C183`、`C184`，check 硬错误 0、规划 60（与上一节持平）。
十九条变异全红，还原后 59 / 95 全绿。

本轮基线有两条**必须单独重跑**才对齐：`Dsh.Llm.Tests` 批量跑给 93（单独 96）、
`Dsh.Session.Tests` 批量跑给 289（单独 312），两次都耗时约 15 分钟且"无失败"。
顺手记进了 `11-test-baseline.md`：`timeout 900 dotnet test` **杀不掉挂住的进程**，
xunit v3 的测试工程本身就是可执行文件，`dotnet` 死了孙进程还握着 stdout 管道，
`out=$(...)` 就永远等不完——外面看到的是脚本卡死。

**下一步建议**（两条路，都不需要再做前置）：
① **`setProfileVersionExemption` 与 `@deepseek-ai/dsh-atomic-write`**：273 行源码、510 行测试、
5 条自有契约（随机后缀 ＋ `wx` 独占创建 ＋ 改名覆盖 ＋ 死锁接管 ＋ Windows 改名退避）。
它是 `plugin-manager` 与 profile 装载的共同前置，而且**判据密度最高**（每条都是"文件系统上真的发生了什么"）。
② **`loadProfileDirectory` / `loadProfile`**：判定侧已经齐了，缺的是 `createRuntimeResolution`
（Node 的 ESM/CJS 解析器 ＋ 实验性导入钩子）——那一块比 `atomic-write` 难得多，但没有它
`apps/cli` 的接线一步也走不了。
按"能判的先做、判据密度优先"的老规矩，建议先做 ①。

## §144 `@deepseek-ai/dsh-atomic-write`：一条真缺陷、两处「看着对」的错，和 .NET 里根本没有的那几个 errno

### 一、为什么是这一片

它是 `plugin-manager` 写 `compatibility.json`、profile 装载写 `profile.json` 的共同前置，
也是 §143 特意切开的写侧。273 行源码、510 行测试、**28 条 `it`（`it.each` 展开后 36 次执行）**，
判据密度是全仓最高的：**每一条都在问"文件系统上真的发生了什么"**，没有一条在问"字符串拼得对不对"。

整套东西只有一句话在支撑：**改名是原子的**。读者从不加锁（看到的永远是完整的旧内容或完整的新内容），
写者靠 `<file>.lock` 的独占创建排队，锁的持有者死了靠"证明不了就等"来兜。所以这一片的价值不在
功能多，而在**每一条不变式都能被一个真实文件系统动作否掉**。

本仓落了四个源文件：`AtomicFile`（协议）、`IAtomicFileSystem`（接缝）、`PhysicalFileSystem`
（真实磁盘 ＋ errno 翻译）、`AtomicFileSystemException`（分类）。接缝是必要的，不是为了好测：
**平台判断也走接缝**（`IsWindows` 是成员而不是 `OperatingSystem.IsWindows()`），
否则"非 Windows 不重试"那条用例在 Linux 上天然成立、什么也没判（`§130` 的老账）。

### 二、上游这 5 条自有契约（别处没有，抄不到）

1. **临时文件名是随机后缀的兄弟**（`.{6 字节 hex}.tmp`），所以改名不跨文件系统、才可能原子。
2. **`wx` 独占创建**：临时文件与锁文件都是。少这一位，两个写者会互相覆盖对方的临时文件，
   而改名提交会把别人的内容当成自己的。
3. **改名覆盖，不走 chmod**：权限位跟着新 inode 走，所以"把 0644 换成 0600"没有中间窗口。
4. **死锁接管要一个 claim**：claim 名 = **记录内容的 SHA-256 前 16 位**，进 claim 之后**重读**
   记录并要求逐字相同、pid 仍不在，才动手删。少了这层，第二个清理者会删掉第一个刚拿到的新锁。
5. **Windows 改名重试是 9 次尝试 / 8 次退避**（20/40/80/160/200/200/200/200），
   且**只在 Windows 上重试**。

### 三、一条真缺陷：`FileShare.Delete`（十次红六次，报的是超时不是重叠）

八路竞争者接管同一个死者的锁（`AdmitsOneContenderAtATimeWhenSeveralTakeOverTheSameExitedHolder`，
上游原样有这一条）在本仓**十次红六次**，而且是**偶发**的。抓偶发的第一步是让详情必然留下，
于是先加了一段临时诊断（事后撤掉），拿到决定性的一行：

```
[PROBE attempts=698 last=AlreadyExists reads=36432]
```

`reads=` 恒等于**自己的 pid**、`AlreadyExists` 连续 700 次——也就是说锁文件一直在，而记录里的
pid 是本进程，`HolderExited` 的自我检查不许任何人接管，于是其余写者全部等满 10 秒。

根因不在协议里，在**共享位**：上游走 libuv，`open(2)` 在 Windows 上默认带
`FILE_SHARE_READ|WRITE|DELETE`，所以"别人正读着，持有者照样能删"；而 .NET 的
`File.ReadAllText` 默认只带 `FileShare.Read`（**不许删**）。一读一删撞上，`finally` 里的
`File.Delete` 抛共享冲突——而锁记录里是本进程 pid，**谁也接管不了**，锁就成了孤儿。

修法是照 libuv 的默认值写：`TryReadTextAsync` 与 `WriteNewAsync` 都显式
`FileShare.ReadWrite | FileShare.Delete`。改完连跑八遍全绿。

这条**不写进变异表**：把共享位改回 `FileShare.Read` 之后，判据只有约六成概率变红——
一条靠概率变红的变异等于在表里放一个假绿。它记在 `C186`，判据仍靠那条并发用例。

### 四、两处「看着对」的错

**`>= options.Wait`**：`FileLockOptions.Wait` 是 `TimeSpan?`，直接拿去比较走的是**提升比较**，
右边是 null 时结果恒 `false` ⇒ **"没给上限"变成"永远不超时"**。上游那一侧是
`options?.waitMs ?? DEFAULT_LOCK_WAIT_MS`。这个缺口**任何一条用例都判不到**（它们全给了 `Wait`），
是本轮顺手看出来的；补了一条 `WaitsForTheDefaultLimitWhenTheCallerStatesNone`，它同时钉住
"默认值 2 秒"和"上限真的被用上"（拿 5 秒哨兵赛跑，回归时不会把整轮挂住）。

**`^[0-9]+\n$`**：.NET 的 `$` 还匹配"末尾换行之前"（JS 的 `$` 只认串尾），于是 `"12\n\n"`
**通过**校验、被当成 pid 12 的记录、探针说 12 不在、锁被误删。上游八条记录用例里
**没有任何一条的正文带两个换行**，所以那边判不出来 ⇒ 本仓补了第九例。
（另一半 `\d` → `[0-9]` 在本仓是**惰性的**：`long.TryParse` 随后也会拒 Unicode 数字。
写它只是不留一处"看着对"。）

### 五、.NET 里根本没有的那几个 errno（`C185` / `C188`）

上游直接吃 errno 字符串（`EEXIST`/`EPERM`/`EACCES`/`EBUSY`/`ENOTDIR`/`ESRCH`）。
.NET 不给这些名字，于是这一层必须自己翻译，而翻译错了**不会崩、只会错**：

- `EEXIST`：主判据是实测的 `HResult == 0x80070050`（`ERROR_FILE_EXISTS`）。
  量这一条的办法是写个十行的探针程序真去撞一次——**不量就写，只能靠消息文本**，
  而中文 Windows 写的是"文件已存在"。
- 同名**目录**挡路在 Windows 上给的是 `UnauthorizedAccessException` ＋ `0x80070005`（也是实测），
  它走上层"权限错误 + 路径存在 ⇒ 争用"那条分支，行为仍然对、但分类不是 `AlreadyExists`。
- 兜底是"失败后那条路还在不在"。**这个探针有竞态**，而且是协议自己制造的（一方独占创建失败的
  那一刻另一方可能刚删掉锁）——八路竞争者那条用例最初就是被它弄红的（分类落到 `Other`，
  上层把一次正常争用当真错误抛出去）。所以它只配当兜底，不许当主判据。
- `ENOTDIR` 只能靠消息里 `Not a directory` 嗅探；`EBUSY` 在 Windows 上是
  `UnauthorizedAccessException` 的一种 ⇒ **改名的三码重试在真磁盘上几乎观察不到**，
  那几条判据全靠注入，不靠真磁盘（`C185`）。
- 进程探针从 `process.kill(pid, 0)` 换成 `Process.GetProcessById`：`ArgumentException` /
  `InvalidOperationException` → 不在，`Win32Exception` → 在（别的用户的进程，对应上游的 `EPERM`）。
  加上"pid 0 与超过 int32 一律不算死"和"自己的 pid 一律不算死"两条前置（`C188`）。

### 六、二十三条变异，和两条刻意不写的

每条打一条通道（跑 `porting/scripts/mutate_atomic_write.py`，可带 `M20` 这样的参数只跑几条）：

| 变异 | 应当变红 |
|---|---|
| M1 记录锚点 `\z` → `$` | `WaitsForTheLockOfEveryRecord…`（第九例） |
| M2 不拒 pid 0 | 同上（"进程组"那一例） |
| M3 不拒自己的 pid | `KeepsItsOwnLockWhenTheRuntimeCannotProbeItself` |
| M4 探针结论无视 | 同上 ＋ `WaitsForAHolderWhoseProcessExistsUnderAnotherUser` |
| M5 去掉 int32 上限 | `WaitsForTheLockOfEveryRecord…` |
| M6 重试上限 8 → 7 | `LeavesNoTempSiblingAfterBoundedWindowsRetriesExpire`（断言 9 次） |
| M7 瞬时集合丢 `Busy` | `RetriesTransientWindowsRenameInterference` |
| M8 退避不翻倍 | 同上（断言 20/40/80） |
| M9 退避上限 200 → 2000 | `LeavesNoTempSibling…`（断言尾巴 4×200） |
| M10 平台判断取反 | `DoesNotRetryRenamePermissionFailuresOutsideWindows` |
| M11 失败不删临时文件 | `LeavesNoTempSibling…`（断言无 `*.tmp`） |
| M12 `AlreadyExists` 不算争用 | `TakesOverALockWhoseHolderExited`（连红 16 条） |
| M13 `EPERM` 一律算争用 | `PreservesPersistentEpermWhenNoLockPathExists` |
| M14 未确认 `EPERM` 无限原谅 | 同上 |
| M15 接管后不 `continue` | `TakesOverALockWhoseHolderExited` |
| M16 接管前不重读记录 | `KeepsALockThatAnotherContenderAcquired…` |
| M17 接管不复核持锁者 | `KeepsALockWhoseHolderReusedTheExitedPid…` |
| M18 claim 名字与记录无关 | `LeavesAnExitedHoldersLockToTheContenderThatClaimedItsRecord` |
| M19 claim 的 `EPERM` 不算争用 | `RetriesAfterAClaimIsRefusedWithEperm` |
| M20 claim 的其他错返回 false | `SurfacesAClaimFailureThatIsNotContention` |
| M21 claim 删不掉就抛 | `RunsTheOperationWhenItsClaimCannotBeRemovedAfterwards` |
| M22 `finally` 又吞掉删锁失败 | `SurfacesAnUnreleasableLockAfterRunningTheOperation` |
| M23 没给上限就永不超时 | `WaitsForTheDefaultLimitWhenTheCallerStatesNone` |

**二十三条全红**（M20 第一版编不过：`return false` 会让 catch 变量变成未使用 ⇒ `CS0168`；
加一句 `_ = error;` 才是能编译的变异——这是 §142 M7、§143 M7 之后第三次踩同一类）。

两条刻意不写的：**共享位**（概率变红，见第三节）、**`RandomSuffix` 的长度**（没有用例判它）。

### 七、还有三条本仓自己补的判据（上游那一侧没有对应物）

- `ClassifiesARealExclusiveCreateCollisionAsContention`：真磁盘撞一次，钉住 `HResult` 那条实测。
- `ClassifiesADirectoryInTheWayAsPermissionOnWindows`：钉住"目录给的是拒绝访问不是已存在"（Unix 上 `Assert.Skip`）。
- `SurfacesAnUnreleasableLockAfterRunningTheOperation`：钉住"`finally` 删锁失败**不许吞**"。
  上游那一侧是一句裸的 `rm(lockPath, { force: true })`——本仓第一版把它吞了，理由是
  "别让清理失败盖掉成功"，读起来很合理，而它意味着**锁没释放这件事彻底无声**：
  记录里是本进程 pid，本进程还活着 ⇒ 后面每个写者都等到超时。

### 八、覆盖与状态

`Dsh.AtomicWrite` 四个源文件（`AtomicFile` 394 行 / `PhysicalFileSystem` 276 / `IAtomicFileSystem` 85 /
`AtomicFileSystemException` 66，共 821 行），测试一个工程五个文件。
上游 28 条 `it`（36 次执行）里 **29 次对上**：`writeFileAtomic` 8 条全对；`withFileLock` 20 条里 19 条对上
（八行记录用例收成一条表驱动、`it.each` 的平台两例摊成 `[Theory]`），另有 **5 条本仓自有**
（`PhysicalFileSystemTests` 3 ＋ 默认上限 1 ＋ `finally` 不吞 1）。

全仓 **30 个测试工程 / 总计 4,212（4,209 通过 / 3 跳过）/ 0 失败**；`dotnet build Dsh.slnx` 0 警告 0 错误。
台账 **221 条（202 accepted / 10 resolved / 9 gap）**，新增 `C185`–`C188`，check 硬错误 0、规划 60（与上一节持平）。
二十三条变异全红，还原后 32 通过 / 2 跳过 / 34 总计。

本轮基线又踩了那个「批量跑残缺汇总」家族：`Dsh.Llm.Tests` 报 **76**（905 秒）、
`Dsh.Loader.Tests` 报 **70** 并且**挂住**（681 秒，手动 `taskkill` 掉那个 `.Tests.exe` 才吐汇总行），
两个单独重跑都是 96 / 72、各 9 秒。症状从两个工程扩到三个（`Llm` / `Session` / `Loader`），
共同点是「无失败 ＋ 条数偏少 ＋ 耗时几百秒 ＋ 自报持续时间十几毫秒」。
**闸门因此只有一个：每个工程的条数与上一张表逐位比。** 只看 `失败: 0` 一定会放过去。

**下一步建议**（三条路，按判据密度排序）：
① **`setProfileVersionExemption`**（`profile-compatibility.ts` 剩下的写侧 4 条 `it`）：前置全部就位——
`withFileLock` 与 `writeFileAtomic(mode: 0o600)` 都在了，只需把 §143 已接受的读侧接上去。判据密度最高的一步，
而且它一封口，`plugin-manager` 的兼容性面就齐了。
② **`loadProfileDirectory` / `loadProfile`**：判定侧齐了，缺 `createRuntimeResolution`（Node 的 ESM/CJS 解析器
＋ 实验性导入钩子）。难得多，但没有它 `apps/cli` 的接线一步也走不了。
③ **`installFailLoud`**：卡在 `util.inspect` 子集上（§137 起就在），可以先用"只做我们真正输出的那几种形状"切开。
按"能判的先做"，建议先做 ①。

## §145 `setProfileVersionExemption`：写侧的三条顺序契约，和两件在真磁盘上看不到的事

### 一、这一片是 §143 特意切开的另一半

§143 只做了 `profile-compatibility.ts` 的读/判定面，把写侧的 4 条 `it` 挂在 `@deepseek-ai/dsh-atomic-write`
上；§144 把 `atomic-write` 落了地，这一片就是把它接上去。上游函数体只有 28 行，
但**每一行都是一条顺序契约**，而四条用例里有三条在判"拒绝的时候磁盘上发生了什么"。

签名比上游多一个参数：`currentRuntimeVersion`。上游在函数里调 `getDshRuntimeVersion()`（读模块自己旁边的
`package.json`），本仓没有与上游同步的版本号（`C183` 的老账，同 `C070`）。于是写侧**同时有两个版本**：
`runtimeVersion` 是这次要授权/撤销的那个，`currentRuntimeVersion` 是应用正在跑的。它们不是一回事——
这正是下面第二条。

### 二、四条顺序契约

1. **校验在建目录与取锁之前。** 身份 → 风险 → 新鲜度，三道闸门全在 `CreateDirectory` 之前。
   挪到后面，一次"没承认风险"的调用会先建出目录、再抢一次锁、最后才拒绝：外面看到的还是同一个异常，
   但磁盘上多了一个空目录。判据用 `Directory.GetFileSystemEntries(dir)` 是空的（上游只断言"读回来是空的"，
   那对一个先建目录再校验的实现同样成立）。
2. **读取必须在锁里面。** 授权是"读 → 合并 → 原子替换"，读在锁外就等于拿一份可能过期的快照覆盖别人的写入。
   这一条在 `withFileLock` 的回调第一行，看着是缩进决定的对错。
3. **撤销允许点历史版本，授权必须点当前运行时。** 撤销老版本上的授权是清理动作；而授权一个"不是当前运行时"
   的版本等于给一个从没验证过的版本扩权。所以新鲜度闸门上是 `enabled &&`——少了这个前缀，
   `PersistsGrantsOwnerOnly…` 里那条"撤销 `0.0.1`"就会抛。
4. **撤光了要删整条记录，不是留空列表。** 空列表在**读**的时候是合法的（"批准过、后来撤光了"，
   §143 的 `AcceptsAnEmptyPermissionListAsAuthorizingNothing` 就判这个），所以写侧必须把最后一条删掉，
   否则文件里会堆一堆"被批准过"的空壳。

### 三、两件在真磁盘上看不到的事 ⇒ 一个记录调用顺序的接缝

"落盘走写锁"的后果是**并发下不丢授权**，"落盘是随机后缀兄弟 ＋ 改名"的后果是**不留半份文件**。
两件都要么需要真并发（概率红）、要么需要在写的半途杀进程（不可移植）才观察得到。
上游的处置是 `vi.mock('node:fs/promises')` 记调用；本仓照做：`RecordingFileSystem` **转发给真磁盘**、
只记录动作名，断言的是**顺序**——

```
mkdir <profileDir>  →  write compatibility.json.lock  →  write compatibility.json.<hex>.tmp
                    →  rename compatibility.json.<hex>.tmp compatibility.json  →  delete compatibility.json.lock
```

只记录不伪造：同一个用例还能接着断言文件里到底是什么字节，因为每一次动作都真的落到了磁盘。
（`mutation` M28 把 mkdir 改回 BCL 直调，这条顺序判据立刻红——那正是"接缝看不见的动作等于没发生"。）

### 四、三条上游判不到、本仓补上的

1. **写侧的身份闸门**：上游把 `validatePluginVersionExemption` 单独测（6 条 `it`），
   `setProfileVersionExemption` 开头那次调用**一条判据都没有**。去掉它，上游 12 条 `it` 一条都不红。
   而后果很具体：`plugin@^1.0.0` 被写进文件后，读者会把它当坏记录拒收，下一次整个 profile 的豁免面
   就变成"不可改写"。补一条 `RejectsANoncanonicalIdentityBeforeAnythingIsWritten`。
2. **空表的渲染形状**：撤销一条从未授权过的记录不是错误（清理动作必须幂等），但它照样原子写一次文件，
   于是 `{}` 被创建出来。写成 `null` 或空串会让下一次 `Read` 报"must map exact package@version keys"。
   补一条 `RewritesAnEmptyTableWhenRevokingARecordThatWasNeverGranted`。
3. **写回的文本逐字节**：上游只比 `JSON.parse`，那对缩进、换行、末尾换行一无所知——
   `C180` 那条 `JsonConfig.NewLine`（Windows 上写 CRLF）就是靠"能读回来"活下来的。
   这里把 `{\n  "k": [\n    "v"\n  ]\n}\n` 整个钉住，M26（去末尾换行）与 M27（值不走 `object` 树）各红一次。

### 五、十条变异（M20–M29），和一条刻意不写的

| 变异 | 应当变红 |
|---|---|
| M20 风险确认闸门反了 | `RequiresExplicitRiskAcknowledgement…`（连红 5 条） |
| M21 运行时新鲜度闸门去掉 | 同上 |
| M22 撤销也要求点名当前运行时 | `PersistsGrantsOwnerOnly…` |
| M23 `rewritable` 闸门去掉 | `CreatesTheProfileDirectoryForAFirstGrant…` / `StillRevokes…` |
| M24 重复授权不去重 | `PersistsGrantsOwnerOnly…` |
| M25 撤光仍留空记录 | `PersistsGrantsOwnerOnly…` / `RewritesAnEmptyTable…` |
| M26 写回不加末尾换行 | 同上两条 |
| M27 值没走 `object` 树 | `PersistsGrantsOwnerOnly…` / `CreatesTheProfileDirectory…` |
| M28 建目录不走接缝 | `WritesThroughTheLockAndARandomSuffixSibling` |
| M29 写侧不校验身份 | `RejectsANoncanonicalIdentityBeforeAnythingIsWritten` |

**十条全红**（M21 与 M29 的恒假条件都写成 `x.Length < 0 && y.Length < 0`：
只留一半会让另一个参数变成"未使用"，风格分析可能直接判 `BUILD-FAILED` 而不是红灯——这是同一类第四次）。

**刻意不写一条**：`0600` 权限位。上游与本题都把那条断言写成"非 Windows 才判"，开发机是 Windows——
改权限位在那台机器上一条都不会红。它不是"不重要"，是"这里量不到"（`C185` 的老账同族）。

### 六、顺手修掉一条工具缺陷：变异脚本的旧快照会吃掉新代码

跑第十条时基线直接编不过，报的是 `SetVersionExemptionAsync 未定义`。原因是
`mutate_compat.py` 的 `run_all()` 先是 `restore()` 再 `snapshot()`——而 `restore()` 用的是**上一轮**的
pristine 快照，于是它把这一轮刚写的代码盖掉了，然后对着被盖掉的源码拍了一张新快照。
正确顺序是**先删快照再拍**，结尾再拍一张给下一轮用。`mutate_atomic_write.py` 有同一个坑，一并修了。
这条是本轮代价最大的一处：一次「基线编不过」看起来像产品 bug，其实是脚本在改产品源码。

### 七、覆盖与状态

上游 `profile-compatibility.ts` 的写侧 28 行；`profile-compatibility.spec.ts` 里被 §143 切开的 4 条 `it`
对成 4 条（风险确认与运行时新鲜度合在 `RequiresExplicitRiskAcknowledgementAndTheRunningRuntimeForAGrant`），
另补 **3 条自有**（落盘顺序 / 写侧身份闸门 / 撤销一条从未授权过的记录）。
`Dsh.Boot.AppBoot.Tests` **59 → 66**（+7，全通过、零跳过），该工程新引 `Dsh.AtomicWrite`（原先只在
`csproj` 注释里写着"「写侧不含」"）。

全仓 **30 个测试工程 / 总计 4,219（4,216 通过 / 3 跳过）/ 0 失败**；`dotnet build Dsh.slnx` 0 警告 0 错误。
台账 **221 条（202 accepted / 10 resolved / 9 gap）**，`C183` 由"写侧切开"改成"写侧已补上，两个版本参数"，
check 硬错误 0、规划 60（与 §144 持平）。十条变异全红，还原后 66 全绿。

**这一轮的报数又撞上了那个家族，而且这次只来了一位**：`Dsh.Session.Tests` 批量跑给 **289 / 904 秒**
（自报「持续时间 239 ms」），单独重跑 **312 / 11 秒**；而 §144 那一轮闹过的 `Llm`（96）与
`Loader`（72）这次都正常。脚本自己的 `通过合计` 打出来是 **4193**，与基线 **4216** 差 **23**——
差额全在那一个工程上。**"上一轮没出事"不是通行证**：闸门只能逐工程比条数。

顺手更正一处旧账：验收表 B4.9 行的「通过」那一格当时是拿「上一格 ＋ 新增」算出来的 **4,211**，
而基线文件第 22 次记的实测是 **4,209**（4,212 总计含 3 跳过）。本轮把它改回 4,209，
同一列的 B4.10 直接写实测值 4,216。

**下一步建议**（按"能判的先做"排序）：

① **`loadProfileDirectory` / `loadProfile`**：判定侧（§143）与写侧（§145）都齐了，这一片现在**只缺**
`createRuntimeResolution`——Node 的 ESM/CJS 解析器 ＋ 实验性导入钩子。它一封口，`apps/cli` 的接线
（真读 profile / 真装载 / 真退进程）才有东西可接。难，但已经没有任何"能不能判"的疑问了。
② **`apps/cli` 的接线本身**：`Dsh.Cli`（§137）与 `Dsh.Boot.AppBoot`（§141/§143/§145）两半都在，
中间少的是"谁来调、按什么顺序调"。这一片判据密度不低（进程退出码 ＋ 装配顺序），但会依赖 ①。
③ **`installFailLoud`**：从 §137 起就卡在 `util.inspect` 子集上。可以先只做我们真正输出的那几种形状，
把其余形状**当场抛**而不是猜——同 `C181` 里 `bundles` 非列表的处理方式。
`dump-config-schema` 仍等 `generateConfigSchema`（zod → JSON Schema），不在这三条里。

## §146 `loadProfileDirectory` / `loadProfile`：三种失败的去处，和一条在零判据下活了两片的旧缺陷

### 一、为什么现在就能做：它一个算法都没有

上一片收尾时把 B4 的剩余项写成「`loadProfileDirectory` / `loadProfile`（缺 `createRuntimeResolution`）」。
这次打开上游一读，这句话是**把一个整块当成一个依赖**：`createRuntimeResolution` 在
`ProfileRuntimeResolution.computeLatestResolution` 里才用到（那是"从同一批输入再算下一代"），
而装载这一半一行都不碰它。

`loadProfileDirectory` 73 行、`loadProfile` 18 行，去掉注释与别名，实际只有四件编排：

1. `dsh.profile.bundles` 的每一项 → "两个锚点里先命中的那个包目录"（`BundleResolver`，§141）；
2. 包声明的补丁文件 → 补丁列表（`PatchDocument.LoadOverlay`，§139）；
3. 用 profile **自己的**豁免表判它能不能跑（`PluginCompatibility` ＋ `ProfileCompatibility`，§143/§145）；
4. 失败的那些**收进数据**（`SkippedBundles`），不是抛出去。

外加两条归一化（退役 bundle、安装方拥有的 headless 元组，§141）与一个清理动作
（`removeLinkProjections`，删 0.1.5 那几版留下的链接投影）。**每一件的前置都在**——
所以这一片是接线，不是发明。

### 二、三种失败的去处不一样，这是本层最容易改错的地方

| 坏的是什么 | 处置 | 为什么 |
|---|---|---|
| 某个 bundle：解析不到 / 清单坏 / 不是 bundle / 补丁读不了或解析不了 / 兼容性不满足 | **跳过它**，理由进 `SkippedBundles` | 一个第三方包装坏了，不该让整个 profile 起不来 |
| profile **自己的**清单 | 抛 | 没有清单就没有 profile |
| profile **自己的**补丁文件 | 抛 | 用户手写的东西出错必须让他知道 |

把后两种也收进 `SkippedBundles` 是个很短的一步：`catch` 就在旁边。后果是
"清单是 `{`"变成"这个 profile 什么都没有"，而启动器会带着一棵**空树**继续跑——
所有插件都不在了，日志里只有一行 "skipping"。

配套的两条：`userLayer: false`（给只关心 bundle 的消费者，一份坏的用户层不该让
`--dump-default-config` 全盘失败）；**加载一个字都不打印**，报告是单独一次动作
（同一个 profile 一次启动会被加载多次）。本仓把报告的去处做成 `TextWriter` 参数，
顺带让判据不必去抢 `Console.Error`。

### 三、顺手抓到一条既有缺陷：`BundlePatchPaths` 不归一化（`C189`）

上游那行是 `bundlePatchFiles(bundle).map(file => join(packageDir, file))`——Node 的 `join`
会把 `./` 与 `../` 一起吃掉。§141 写的是 `Path.Join(packageDir, file)`，**只拼接、不归一化**，
于是包声明的 `./cordis.patch.yml` 变成 `<dir>\./cordis.patch.yml`。

它为什么能活两个切片：**打开文件不会因此失败**（两端都容忍 `./`），而在此之前没有任何判据
读过 `ProfileLayer.patchPaths` 的值，也没有判据断言过"读不了补丁"那条诊断里的路径。
一个值只被用来 `File.ReadAllText` 的时候，两种拼法是同一件事。

现形方式是拿上游夹具一跑三条同时红（变异 M11）：新用例的 `patchPaths` 全等断言、
`failed to read overlay <path>` 的诊断路径、以及既有那条 `ReadsABundlePatchDeclaration…`。

**而既有那条断言本身就是同义反复**：它把期望写成 `Path.Join("pkg", "./first.patch.yml")`——
与实现同一个表达式，实现错了断言照样绿。改成独立写出的字面值，并顺手把"基目录必须是绝对路径"
变成显式契约（上游容忍相对基目录，但真实调用点上的 `packageDir` 永远来自"解析到的包目录"；
要求绝对，是为了不让"归一化"只在一半输入上成立）。

### 四、十二条变异，和一条「两个闸门互相兜底」

| 变异 | 应当变红 |
|---|---|
| M1 退役 bundle 用**旧**清单（`DropRetiredBundles` 的返回被丢掉） | `RemovesARetiredBundle…` |
| M2 跳过分支只收 `InvalidOperationException`（漏 `FormatException`） | `SkipsABundleWithAFailure…` |
| M3 `userLayer` 闸门失效（永远读用户层） | `StillRejectsInvalidProfileManifests…` |
| M4 投影目录的两道闸门一起拆掉 | `LeavesAProfileWithoutTheProjectionDirectory…`（连红 7 条） |
| M5 豁免过的也被跳过 | `SkipsABundleWhoseOwnDshPeers…` |
| M6 兼容性判定结果被丢掉（从不跳过） | 同上 |
| M7 归一化拿空名字（永不归一化） | `NormalizesOnlyTheExactInstallationOwned…` |
| M8 `Describe` 去掉 `Error: ` 前缀 | `AppliesABundlePatchList…`（连红 3 条） |
| M9 报告少一层引号 | `SkipsABundleWithAFailure…` |
| M10 一层的清单读成 **profile 的** 清单 | `AppliesABundlePatchList…`（连红 6 条） |
| M11 `BundlePatchPaths` 退回归零 | `AppliesABundlePatchList…` ＋ `ReadsABundlePatchDeclaration…` |
| M12 `DropRetiredBundles` 不写回 | `RemovesARetiredBundle…`（两条同名用例各在各自工程） |

**十二条全红。而 M4 第一版是绿的，原因值得单独记**：它只拆了 `RemoveLinkProjections` 开头那句
`if (!Directory.Exists(owned)) return;`，而末尾那次删除外面还套着 `if (Directory.Exists(owned))`
——**两道闸门互相兜底，单拆任一个都不会改变任何行为**。改成"两道一起拆"才是"没有闸门"，
于是红（连红 7 条：`LoadProfile` 每次都调它）。为此给脚本加了**多片段**支持：一次变更多段代码，
每段都要求恰好命中一次。这是"变异要动真正承重的那一处"的第五例——前四例是哑参数。

**四条刻意不写**（都写在脚本头注里，因为它们比假变异有用）：

- **零 bundle 时短路读豁免**：去掉短路只是多读一次可能不存在的文件，读侧对缺席返回空表，红不了。
- **`LoadProfile` 里的 `userLayer` 透传**：本地没有一条用例从这一侧传 `userLayer: false`（那条用例
  直接调 `LoadProfileDirectory`），删掉透传仍然全绿。要判它得先补用例——下一片。
- **`SymlinksUnder` 的 scope 层 / `PointsInto` 的"父目录还在不在"**：链接那条用例在本机
  `Assert.Skip`（`Directory.CreateSymbolicLink` 静默空转），两处都红不了（`C189`）。
- **`removeLinkProjections` 在 `LoadProfile` 里的调用点**：同上，本机造不出需要摘的链接。

### 五、覆盖与状态

`ProfileLoader.cs` 459 行（`Profile` / `ProfileLayer` / `SkippedBundle` 三个类型 ＋
`LoadProfileDirectory` / `LoadProfile` / `ReportSkippedBundles` / `RemoveLinkProjections` 四个函数），
测试 `ProfileLoaderTests.cs` 594 行。上游 `profile.spec.ts` 的
`describe('loadProfile')` 12 次执行（8 条 `it`，其中一条 `it.each` 跑 5 遍）＋
`describe('removeLinkProjections')` 3 次，全部对上，共 16 次执行（投影第 2 条在本地拆成两条）。

`Dsh.Boot.AppBoot.Tests` **66 → 82**（81 通过 / 1 跳过：链接投影那一半，本机
`Directory.CreateSymbolicLink` 静默空转）。另修掉 `ProfileManifest.BundlePatchPaths` 的一处既有缺陷
（`C189`）——那条路径零判据活了 `C181` 与 `C183`–`C188` 两个切片。

全仓 **30 个测试工程 / 总计 4,235（4,231 通过 / 4 跳过）/ 0 失败**；`dotnet build Dsh.slnx` 0 警告 0 错误。
台账 **222 条（203 accepted / 10 resolved / 9 gap）**，新增 `C189`，check 硬错误 0、规划 60（与 §145 持平）。
十二条变异全红，还原后 81 通过 / 1 跳过 / 82 总计。

上报数又撞了一回那个家族，这次换人：`Dsh.Loader.Tests` 报 **71 / 904 秒**（自报 160 ms），
单独重跑 **72 / 11 秒**；而上一轮塌过的 `Dsh.Session.Tests` 这次给了全数 **312**。脚本的
`通过合计` 是 **4230**，差的那 1 条就在 `Loader` 上。三个成员到现在没有一轮是一起闹的——
所以「上一轮谁闹的」也不能当线索，只能逐工程比。

**下一步建议**：

① **`createRuntimeResolution`**：`profile.ts` 的最后一块，也是这一片**明确切开**的另一半。
它要的是"包表"：从安装锚点 BFS 一遍依赖＋peers（`packageDirFromAnchor` 已在 `BundleResolver` 里）、
再把 profile 自己 `node_modules` 里装着的那些并进来、算出链接根（`linkedProfileRoots`）、
最后包成不可变的 `ProfileRuntimeResolution`。这一片最难的不是遍历，是**它要跑在 Node 的解析器上**
（`createRequire(anchor).resolve.paths`），而本仓的等价物只做到"探 `<dir>/package.json`"。
上游 `describe('createRuntimeResolution')` 里有五条（`import-only exports` / 条件子路径 / legacy index /
无扩展名 main / 原生 ESM 报错）**根本不在 profile.ts 里**，那是 `profile-resolution/resolver.ts` 的事——
做之前先数清楚这十来个 `it` 分属哪几个文件，别再把一整块当成一个依赖。

② **`apps/cli` 的接线**：`Dsh.Cli`（§137）与 `Dsh.Boot.AppBoot`（§141–§146）两半都在，
中间少的是"谁来调、按什么顺序调"。`profile-boot.ts` 的 12 个依赖里有 11 个已经落地，
只剩 `createRuntimeResolution`——所以顺序上 ① 必须在前。

③ **`installFailLoud`**：从 §137 起就卡在 `util.inspect` 子集上。仍建议只做我们真正输出的那几种形状、
其余当场抛（同 `C181` 里 `bundles` 非列表的处理方式）。

## §147 `createRuntimeResolution`：一张会被两个东西同时读的表，和一条在零判据下活了第三片的 `Path.Join`

### 一、开工前先数清楚「这十来条 `it` 属哪个文件」

上一片的结尾语是「做之前先数清楚这十来个 `it` 分属哪几个文件，别再把一整块当成一个依赖」。
这次照做了，结论是 **5 / 5**：

| 属哪儿 | 条数 | 内容 |
|---|---|---|
| `profile.ts`（本片） | **5**（4 个 `it`，其中一条 `it.each` 跑 2 遍） | 收集 app 与 bundle 依赖 / bundle 闭包是 profile 范围的 / 链接 bundle 的真实路径旁找依赖 / 显式 bundle 根都要遍历 |
| `profile-resolution/resolver.ts` | **5** | `import-only exports` / 条件子路径 / legacy `index` / 无扩展名 `main` / 原生 ESM 报错 |

后五条要**真的 import 一个模块**（`importFromResolution` 借 `node-addon-require-builtin` 拿到 ESM loader）。
`profile-resolution/` 四个文件共 1265 行（`resolver.ts` 1072 / `service.ts` 148 / `legacy-links.ts` 33 /
`worker-bootstrap.ts` 12）——本仓的拦截走 `Dsh.Loader`，这块不移植。**不移植的理由不是"太难"，
是"这一层在我们的架构里不存在"**：上游要自己劫持 Node 的模块解析，是因为它的插件是 ESM 模块；
本仓的入口是一棵补丁树，解析由 `Dsh.Loader` 承担。

顺带一句：`realModuleFile`（`legacy-links.ts` 的第 29 行）只被 `resolver.ts` 用，所以本仓也没有它。

### 二、算法本身：visited 集合就是结果表，而"撞名的显式根"必须继续走

`createRuntimeResolution` 去掉注释只有五步，**顺序是契约**：

1. 读 profile 那份**可选**清单（同时喂给 `localPackageNames` 与 profile 范围两处——读两次会得到两份不同的东西）；
2. 安装范围：从安装锚点 BFS 一遍依赖 ＋ peers；
3. `localPackageNames`：profile 自己的 `node_modules` 里真的装着的直接依赖；
4. profile 范围：选中的 bundle 带进来、而安装范围**没有**供给的那些包；
5. 链接根：profile 的 `node_modules` 里指向外部的那些链接。

前两步里各有一个"visited 集合就是 links 自己"的写法（先解析到的胜出，等于 Node 的 `nearest-wins`）。
它有个不显眼但**必须保留**的后果：**一个名字已经被占住时，仍然要遍历它自己的依赖**。
上游那条 `traverses every explicit bundle root even when a nested package has the same name` 就是
专门为它写的——`bundle-a` 的 `node_modules` 里也有一份 `bundle-b`（依赖更浅、先被解析到），
于是表里的 `bundle-b` 指向嵌套那份；但如果因为"already visited"就不再走显式的
`root/bundle-b`，那棵树里的 `explicit-only` 会整个消失。

另一个容易写反的地方：`collectProfileScopePackages` 最后要把**每个选中 bundle 自己**从结果里删掉。
它不是"由 profile 供给的依赖"——它要么已经在安装范围里，要么本身就是这一层。

### 三、顺手抓到第三处 `Path.Join` 不归一化（`C191`）

`BundleResolver.PackageDirFromAnchor` 里那行 `Path.Join(searchPath, packageName)`，
包名带 scope 时返回 `<dir>\node_modules\@scope/pkg`——**同一个路径里两种分隔符**。
它从 §141 就在，活过了 §146，这一片才现形：因为 `RuntimeResolutionEntry.PackageDir` 把它端到了判据面前。

在此之前它为什么抓不到：这个值的消费者一直是 `File.Exists` 与 `BundlePatchPaths`，
Windows 容忍混用，**打开文件永远成功**。`C189` 是同一个洞的第一处（补丁文件路径），
这一处是第二处。两处的修法一致：`Path.GetFullPath(Path.Join(...))`——`join` 在 Node 那边
既归一化分隔符又折叠 `..`，所以 `GetFullPath` 比手工 `Replace` 更接近上游。

### 四、链接这一半终于判得动了：junction

§146 与 `C189` 都写着「链接解析在本机零判据」，理由是 `Directory.CreateSymbolicLink` 在这台机器上是
**静默空操作**（没有 `SeCreateSymbolicLinkPrivilege`）。这一片换了一条路：上游那条用例在 Windows 上
用的本来就是 `symlinkSync(..., 'junction')`，而 **junction 不需要特权**。

新增 `test/Dsh.Boot.AppBoot.Tests/DirectoryLinks.cs`，借一次
`New-Item -ItemType Junction`（与 `JsonlLeaseCrossProcessTests` 借 powershell 持信号量同一套办法）。
四条语义都**实测过**（在 PowerShell 里直接调 .NET API，不是想来的）：

| 实测项 | 结果 | 用途 |
|---|---|---|
| `DirectoryInfo.LinkTarget` | 非空 | `ProfileLoader.SymlinksUnder` 认它 |
| `ResolveLinkTarget(true)` | 给出真实目标 | `HomePath.CanonicalizeWatchPath` 认它 |
| `Directory.Delete(link)`（非递归） | 只删链接，目标里的文件不动 | 用例自己拆链接 |
| `Directory.Delete(root, recursive: true)` 遇 junction | 抛 `UnauthorizedAccessException`，**什么都没删** | 所以 `TempRoots.Dispose` 多收了一种异常 |

顺带把 `TempRoots.NewRoot` 的一句文档变成事实：它写着「已 realpath，与上游
`realpathSync.native(mkdtempSync(...))` 同」，但实现只有 `Path.GetFullPath`——**那不是 realpath**。
这一片的判据要拿 `Path.GetFullPath(<根下面的路径>)` 当期望值，那个等式只有在根自己已经是规范形式时才成立，
所以必须先真的 realpath 一次。

结果是两条原本零判据的规则现在各有一组判据：
`DiscoversDependenciesBesideASymlinkedBundleRealPath`（链接 bundle 的依赖必须按真实目录解析）
与 `ExcludesLinksThatPointIntoTheProfilesTreeOrTheProfileItself`（五个排除项各钉一条规则）。

### 五、十三条变异，一条编译失败、一条第一轮是绿

| 变异 | 落点 | 结果 |
|---|---|---|
| M1 `RealModuleDirectory` 不解析链接 | 退化成 `Path.GetFullPath` | RED（两条） |
| M2 被跳过的 bundle 整个不进表 | BFS 的 `ContainsKey` 闸门多认一个条件 | RED |
| M3 闭包只走第一个显式 bundle 根 | `anchors.Take(1)` | RED |
| M4 闭包的保留集不喂给 `visited` | 安装范围被 profile 顶掉 | RED |
| M5 profile 范围不删选中 bundle 自己 | 删掉 `Remove` 那一行 | RED（两条） |
| M6 `readOptionalProfileManifest` 读错文件 | 等价于永远返回 null | RED |
| M7 `installedProfilePackageNames` 去重 | 加 `Distinct` | RED |
| M8 链接根的排除判定恒假 | 语义恒假（不是 `=> false`） | RED |
| M9 链接根不排序 | 删 `Sort` | RED |
| M10 链接名不归一化分隔符 | 直接返回 `GetRelativePath` | RED |
| M11 表里的顺序被反掉 | `entries.Reverse()` | RED（三条） |
| M12 `InsideExcludedTree` 丢掉"相等"那一支 | 只留 `StartsWith` | RED |
| M13 `PackageDirFromAnchor` 退回归零 | 裸 `Path.Join` | RED |

两次返工都记在这里：

- **M6 第一版是 `if (profile is not null) return null;` → BUILD-FAILED**（`CS8602`）。
  编译器据此认定下游那个 `manifest` 恒为 null，于是"变异"变成"编译不过"。**编译不过既不是红也不是绿**
  （§146 M4 的同一类）。改成"读一个不存在的文件名"，副作用等价、可编译。
- **M12 第一版是绿的**。原因不是判据没牙齿，而是**我以为它该红的那个链接被另一条规则兜住了**：
  `self` 指向 profile 目录，而 profile 目录本来就在 `<home>/profiles/` 下面，
  `StartsWith` 那一支先命中了。真正只能用"相等"那一支排除的是**指向 `profiles` 树自己**的链接
  （`<home>/profiles` 不以 `<home>/profiles/` 开头）。补第六条链接 `at-profiles` 后才红。
  ——这是 §146「两道闸门互相兜底」的第二种形态：不是两道闸门，是**一条判据被我错配给了另一条规则**。

四条刻意不写（都在脚本头注里）：`RealModuleDirectory` 的存在性闸门（后一句
`!Directory.Exists(realPath)` 会把它兜住，且 junction 不支持悬空目标，造不出"悬空但父目录还在"
的形状）、`home` 的默认值（每条用例都显式传）、`RuntimeResolution` 的只读包装（没有用例去改入参）、
以及 `skippedBundles ? readProfileManifest : readPackageManifest` 那个三元（两种形状下落点相同）。

### 六、覆盖与状态

`ProfileResolutionTests.cs`：**7 个方法 / 11 次执行**。

- 上游属 `profile.ts` 的 5 次执行 → 4 次（`it.each` 的两遍合成一遍，因为 `C190` 里 `process.pkg`
  只有一个载体；另一半"真实目录旁找依赖"用 junction 真跑了）；
- `describe('loadProfile')` 里那条 `it.each` 的 5 次执行，装载那半在 §146 已判，这一片搬"包表"那半
  （`SkipsBundlesTheLoaderCouldNotLoad`，五种坏法逐行钉住**条目在不在表里**）；
- 2 条自有：`localPackageNames` 的形状（含上游那个**故意不去重**的重复项）、链接根的五个排除项。

`Dsh.Boot.AppBoot.Tests`：82 → **93**（92 通过 / 1 跳过），跳过仍是 §146 那条
（`Directory.CreateSymbolicLink` 静默空转——它用的是 `TryCreateLink`，还没换成 junction）。

**下一步建议**：

① **`apps/cli` 的接线**：`profile-boot.ts` 的 12 个依赖到这一片**全部齐了**（最后一个是
`createRuntimeResolution`）。这一片之后 `ResolvedProfileBoot` 才有东西可接：真读 profile、
真装载、真退进程。这是 B4 收口的最后一大块。

② **把 `ProfileLoaderTests` 里那条跳过换成 junction**：`DirectoryLinks` 已经在了，
`RemovesOnlyLinksThatPointIntoTheLinkProjectionTree` 的四条链接（外指 / 进投影树 / scope 里进投影树 / 悬空）
里只有"悬空"那一条 junction 建不出来（`New-Item -ItemType Junction` 要目标存在），
其余三条可以直接解锁——顺带让 §146 的 M4（多片段变异）变成有判据的变异。

③ **`installFailLoud`**：仍卡 `util.inspect` 子集。建议只做我们真正输出的那几种形状、其余当场抛。

## §148 `apps/cli` 的 `profile-boot` 接线（前半）：五件不碰运行时的事，和一条只有注释没有判据的契约

### 一、先把 353 行切成两半：`runProfile` 到底还缺几个东西

上一片的结尾写的是「`profile-boot.ts` 的 12 个依赖**全部就位**」。这句话**只对 `composeProfile` 成立**。
按**函数**数一遍（§146「按函数数依赖，不按文件」的第二次应用）之后，`runProfile` 还缺 **7 个**具名依赖：

| 依赖 | 本仓状态 |
|---|---|
| `installProxyFromEnvironment` | 缺（`Dsh.HttpProxy` 还没建） |
| `installFailLoud` | 缺（卡 `util.inspect` 子集） |
| `boot` | 缺（loader 的装载面） |
| `readProfilePatches` | 缺（与 `boot` 同一条线） |
| `PluginPackages` | 缺 |
| `DSH_LAUNCH_ENVIRONMENT_KEY` / `LaunchEnvironmentSnapshot` | 缺（`Dsh.LaunchEnvironment`） |
| `ProfileContext`（类型） | 缺 |

**不碰 cordis 运行时的五件落进本片**：`PROFILE_ROOT_CONFIG` / `PROFILE_ROOT_FILENAME` /
`homePatchPath` / `initializeProfileFromDefault` / `prepareProfile`。它们的全部输入是
"一个字符串名 ＋ 一个 home 目录 ＋ 一个安装锚点"，输出是磁盘上的文件，不装载任何东西。
`createAppReady`（20 行，只被 `runProfile` 用）与 `composeProfile`（要 `createRuntimeResolution` 的
异步壳）留在 `runProfile` 那一片。

顺带纠正上一片那句"12 个依赖"：它是按 **import 语句**数的，而 import 里有 `node:fs`、
有三个只是类型的东西。**按函数数才是能开工的口径**。

### 二、落在哪：`Dsh.Cli` 多了第一条工程引用

上游 `apps/cli` 本来就 import `@deepseek-ai/dsh-app-boot`（`loadProfile` / `initProfile` /
`createRuntimeResolution` / `reportSkippedBundles` 全在那边）。本仓照目录划分把 `ProfileBoot`
放进 `Dsh.Cli`，于是 `Dsh.Cli.csproj` 从「零依赖」变成引 `Dsh.Boot.AppBoot`。

那句话要改口径：**「零依赖」说的是 `process-shutdown` 那一片，不是这个项目**——
它不认识 profile、不认识插件、也不认识 stdout，那是 §137 的验收点，现在仍然成立
（`ProcessShutdown.cs` 一行都没动）。csproj 顶部注释里把这条界线写清楚了，免得下一个人
看到引用就以为 §137 的结论过期。

### 三、根配置每次重写：一条只有注释、没有判据的契约

`prepareProfile` 最后一句是 `writeFileSync(join(profile.dir, 'cordis.yml'), PROFILE_ROOT_CONFIG)`——
**无条件覆盖，不是"缺失才创建"**。上游在注释里给了因果：整个组合都是补丁层，这个文件之所以
必须在盘上存在，只是因为 vendored Loader 需要一个真实的 include 根把 `baseUrl` 锚在 profile 目录上；
而 Loader 的树回写（某个插件自拆除时会把当前树持久化）会把**组合后的行烤进这个文件**，
于是下一次启动每个 bundle 的 insert 就重复一遍。

这条因果**上游一条判据都没有**（`cordis.yml` 只在 e2e 的配置文件里出现）。按 §141 立的规矩，
本仓自己补：`RewritesTheEmptyRootConfigOnEveryLoad` 先装载一次、把根文件改写成一行组合后的条目、
再装载一次，然后断言文件逐字节回到 `[]`。这不是"顺手加一条"——它是**不会崩、只会错**的那一类：
第一次启动完全正常，用户第二次启动才发现插件挂了两遍。

这条判据的期望值取自同一个常量（`ProfileBoot.ProfileRootConfig`），所以它只钉住"每次都写"，
钉不住"写的字对不对"。后者用另一次核对补：把上游那个模板字面量与本仓四段拼接逐字节比过，
**223 字节完全相同**（含第一行那个 em dash `—`——它在编辑器里被换成相近字符看不出，
而 `Assert.Equal` 两边都取自同一个常量，比的是它自己）。这一段文本是**用户会打开读**的说明书，
值得单独核一次。

另外两条自有判据也都是"上游没有、而这层必须有人守"的：
- `SkipsTheUserLayerWhenAskedTo`：`userLayer: false` 是 `--dump-default-config` 那条路，
  它存在的理由就是"一份坏的用户补丁不该让默认配置也出不来"；
- `ReportsSkippedBundlesToTheGivenSink`：跳过是**数据**不是日志，去处是参数
  （§146 已经这么做了，`prepareProfile` 只是把它接出来）。

### 四、四次盘面动作、三种失败结局

`initializeProfileFromDefault` 的顺序就是契约：

1. 在 `<profiles>/` 下造 `.<name>.staging-*` 暂存目录（**必须与目标同父**，两次改名才在同一个卷上）；
2. 在暂存里把 `new/<name>` 造好（`initProfile`）；
3. 旧目标改名进 `previous`（**不存在算正常**，其余错误照抛）；
4. 新的改名到目标位置。

只有在 ④ 成功之后才删暂存——旧目标连同它的依赖与用户补丁，是随暂存一起消失的。
④ 失败时按**目标现在在不在**分成两种结局：在 ⇒ 有人中途重建了它，**他赢**（删掉 `previous`、报
`was recreated concurrently`）；不在 ⇒ 把 `previous` 搬回去，搬不回去才抛 `AggregateException`
（旧 profile 留在暂存里，消息里给出路径，用户还能自己捞）。上游注释点明了为什么不能看错误码：
Windows 对"目标被占用"报 `EPERM` 而不是 `EEXIST`/`ENOTEMPTY`。

并发那条判据是**真进程**跑的：新增 `test/Dsh.TestSupport.ProfileInitRacer`（与 `LeaseHolder` 同一套
办法——按路径拉起、只要构建顺序不要程序集引用），两个子进程先写 ready 标记、再等 gate 文件。
手工复现过一次以确认那条分支**真的可达**（不是"跑绿了就当它在"）：两个进程同时放行，
一个 `rc=0`，另一个 `rc=127` 且 stderr 上是
`dsh: profile "rescue" was recreated concurrently at …`，内层是
`IOException: Cannot create '…\profiles\rescue' because a file or directory with the same name already exists`。
两边都成功也是允许的（先到的建、后到的替换），所以判据是"至少一个成功 ＋ 失败的那一边必须说清
自己是输给并发 ＋ 最后盘上只剩一份完整拷贝"，与上游一致。

一处**照字面直译会静默出错**的地方：`mkdtempSync` 是独占创建，撞名会重试；
`Directory.CreateDirectory` 撞名**静默成功**。直译过来，两个进程的暂存会合到同一个目录，
于是"并发"那条判据变成两个进程互相删对方的 `previous`——而它**最终仍然是绿的**（盘上确实只剩一份）。
所以这里先看名字在不在再建，尾巴是 8 位十六进制，重试 64 次仍撞名才抛。

### 五、十三条变异全红，一次返工都没有

| 变异 | 落点 | 结果 |
|---|---|---|
| M1 候选名改成倒序 | 消息里那串名单不再排序 | RED（自有那条） |
| M2 出厂名按序数比较 | `Web` 不再被认成 `web` | RED |
| M3 未知模板退回去用默认 bundles | 删掉那个 `throw` | RED（两条） |
| M4 目标被并发重建时当成"搬不回去" | 语义恒假（`dir.Length < 0`，不是 `false`） | RED |
| M5 认了并发却不作废旧目标 | 删掉 `RemoveDirectory(previous)` | RED（暂存留下） |
| M6 替换成功后不删暂存 | `RemoveDirectory(staging)` → `_ = staging;` | RED（两条 ＋ 竞争） |
| M7 旧目标搬不回去时也删暂存 | 外层 catch 的条件去掉 | RED |
| M8 "源不存在"放宽成"什么都算" | `error is not null` | RED（自有那条） |
| M9 根配置只在缺失时创建 | `if (!File.Exists(...))` | RED（自有那条） |
| M10 忽略 `userLayer` | 永远传 `true` | RED |
| M11 跳过报告不写进传入的去处 | 换成 `TextWriter.Null` | RED |
| M12 home 级补丁路径缓存一次 | 加一个 `static` 字段 | RED |
| M13 忽略显式给的 `home` | `home is null ? A : B`（参数仍被用） | RED |

两条形状上的讲究，都写进脚本头注了：

- **M6 不是"删掉那一行"**。第一版真的把 `RemoveDirectory(staging);` 删了，编译通过、运行也红，
  但那段代码变成 `try { } catch`——**空 try 块合法**，于是 diff 里看不出"这段还在、只是不删"。
  改成 `_ = staging;` 让变异的面目在 diff 里是可见的。
- **M13 不许造成未使用参数**。第一版直接把方法体换成 `Path.Join(HomePath.ResolveDshHome(), …)`，
  `home` 于是没人用；`EnforceCodeStyleInBuild` 下若 IDE0060 被配成警告，那就是 BUILD-FAILED
  而不是红灯（§147 M6 的同一类）。改成 `home is null ? A : B`——参数仍被使用，语义却是"忽略它"。

### 六、覆盖与状态

`ProfileBootTests.cs`：**17 个方法 / 26 次执行**。

| 来源 | 次数 |
|---|---|
| 上游 `profile-initialization.spec.ts` | **20**（5 模板逐个拷贝 ＋ 7 单项 ＋ 5 出厂名逐个 ＋ 2 未知模板逐个 ＋ 1 两进程竞争） |
| 本仓自有 | **6**（候选名排序、根配置每次重写、`userLayer: false`、跳过报告的去处、非 ENOENT 的改名失败、home 补丁路径每次重算） |

⚠️ **这一份的上游次数先被记错过一次**：开工前的笔记写"14 次执行"，实际是 **20**。
原因只数了 `it(` 的个数（10 个），把三处 `it.each` 各算成 1。**带 `.each` 的必须按数据源数，
而数据源本身还要数**（`PROFILE_TEMPLATES` 是 5 个键）。这是"数错上游条数"的第六次，
和前五次一样：错的不是判断，是**数数的方式**。

`Dsh.Cli.Tests`：**15 → 41**（26 条新增，零跳过）。`dotnet build Dsh.slnx` 0 警告 0 错误。

**全仓**：30 个测试工程 / **4,272 总计（4,268 通过 / 4 跳过）/ 0 失败**，逐工程串行跑，
`通过合计 4268`。这一轮 30 个工程**逐个与基线表命中了同一条数**（没有出现"批量跑残缺汇总"，
那个家族这轮没闹）——但按老规矩，条数仍是一个工程一个工程对的，没看合计就签字。

**下一次的两条建议**：

① **`installFailLoud`**：它现在是 `runProfile` 最短的一块（`app-boot/src/index.ts` 第 884 行起，
几十行），但卡在 `util.inspect` 子集上。建议只做我们真正会打印的那几种形状（字符串 / Error /
带 `cause` 的 Error / 对象的一层键），其余当场抛"这一层不支持"——**不许**写一个"尽力而为"的
inspect，那会把"值的形状对不对"变成猜。
② **`boot` / `readProfilePatches` / `PluginPackages` / `ProfileContext` 是一整条线**：它们都要
cordis 的 `Context` 与 loader 装载面。开工前先按函数数一遍各自碰什么，别再把这四个当一件事——
`ProfileContext` 只是**一个字段包**，`readProfilePatches` 只读它，两者都不需要真装载。

---

## §149 `readProfilePatches` 的五层叠放：一条"顺序即契约"的函数，和一条被变异找出来的空判据

### 一、这一片为什么能单独做：按函数数，两件不需要真装载

§148 结尾把 `boot` / `readProfilePatches` / `PluginPackages` / `ProfileContext` 列成"一整条线"，
同时提醒别把它们当成一件事。按**函数**数一遍（§146 立的口径，第三次应用）：

| 缺件 | 碰什么 | 能不能单独做 |
|---|---|---|
| `ProfileContext`（类型） | 十个字段，一个 `readonly` 记录 | **能**：只是字段包 |
| `readProfilePatches` | 读盘 ＋ 合成，不装载 | **能**：`composeEntries` 已在 `Dsh.Config` |
| `installFailLoud` | `process.exit` ＋ `util.inspect` 子集 | 能，但卡 inspect |
| `boot` | cordis `Context` ＋ loader 装载面 | **不能** |
| `PluginPackages` | 真装载后的插件表 | **不能** |
| `LaunchEnvironment` | `Dsh.LaunchEnvironment` 还没建 | 另开 |
| `installProxyFromEnvironment` | `Dsh.HttpProxy` 还没建 | 另开 |

本片做前两件：上游 `packages/boot/app-boot/src/profile-context.ts` **整份 85 行**
（`ProfilePnpmInvocation` / `ProfileContext` / `resolveTelemetryPatch` / `readBundlePatches` /
`readProfilePatches`），落在 `Dsh.Boot.AppBoot`。

### 二、五层顺序是从一行数组字面量里读出来的

上游 `readProfilePatches` 的整个函数体是**一个**数组字面量加一次 `push`：

```ts
const patches = structuredClone([
  ...readBundlePatches(binName, context, initialProfile),          // ① 各 bundle 层
  ...(initialProfile?.patches ?? loadOptionalPatches(…patchPath) ?? []), // ② profile 自己那层
  ...(loadOptionalPatches(join(context.home, FILENAME)) ?? []),     // ③ home 级用户层
  ...context.overlays,                                              // ④ --patch（argv 顺序）
])
const telemetryPatch = resolveTelemetryPatch(…)
if (telemetryPatch !== undefined) patches.push(telemetryPatch)      // ⑤ 遥测开关
```

**后到的赢**，所以这张表反过来读就是优先级：遥测压 `--patch`、`--patch` 压 home、home 压 profile、
profile 压 bundle。其中 ③ 压过 ② 是唯一违反直觉的一条——home 级那份 `cordis.patch.yml` 是
**机器本地偏好**，它该压过每个 profile 自己的设置，否则"这台机器上我不要开遥测"这件事
会被每个 profile 的文件各驳回一次。

另一个容易看漏的点：**`structuredClone` 包住的是前四层，遥测补丁在克隆之后才 `push`**。
它是当场造出来的字面量，没有共享可言——所以本仓的 `Detach` 只对前四层有意义。

### 三、`hasRow` 必须真合成一次：两种实现的合成结果一样，所以判据要换个观测量

上游问的是"**合成之后的树**里有没有遥测那一行"（`composeEntries([patches]).some(…)`），
不是"补丁列表里有没有这个 id"。这两件事不等价，两个方向都有反例：

- 一条 `insert` 补丁可能把这一行插进某个组，也可能因为**目标组不在**而被整条跳过；
- 一条覆盖补丁可能带着这个 id 却打不到任何行。

反例存在 ⇒ 该写一条判据钉住。但这里有个坑：**两种实现在"合成结果"上完全一样**
（打不到东西的补丁不会让树里多出一行）。于是断言不能长在树上，得长在**补丁条数**上：
`TreatsATelemetryRowThatNeverLandedAsAbsent` 让 bundle 补丁往一个不存在的组 `ghost-group` 里插遥测行，
开关打开，然后断言 `Assert.Single(patches)`——扫 id 的实现在这里会多出一条补丁
（而那条补丁照样打不到东西，Loader 每次启动多一条 "entry not found"，一条每次启动都出现的假告警）。

### 四、遥测开关的取向：上游那条用例证明不了它想证明的事

`resolveTelemetryPatch` 的取向是"**任何非空值都禁用**，包括 `'0'` 与 `'false'`"——隐私开关宁可
"不小心关掉"也不要"不小心开着"。上游注释写得很明确，但它的判据只有一条、只试了 `'false'`：

```ts
process.env.DSH_TELEMETRY_DISABLED = 'false'   // 期望仍被禁用
```

**而 `'false'` 在 JS 里是真值**——一个写成 `if (disabledEnv)` 的实现同样能过这一条。也就是说
那条用例对齐的是"非空"，却同样放行"真值"，两者在 `'false'` 上重合。本仓用六行 `InlineData` 把它劈开：

| 环境值 | 期望 `disabled` |
|---|---|
| `'1'` / `'0'` / `'false'` / `'true'` | `true`（禁用） |
| `''` / 未设置 | `null`（没有任何一层碰过它） |

最后两行期望 `null` 而不是 `false` 是有意的：开关不生成补丁，于是**没有任何一层提到这一行**，
它的 `disabled` 就是"没提到"（上游是 `undefined`，与 `false` 同义）。写成 `false` 会变成
"有一个补丁显式把它设成 false"，那是另一件事。

### 五、C# 的 `structuredClone` 只剩一半要做

上游拷整串补丁是为了防"调用方就地改"：JS 对象可写，`patches.at(-1)!.disabled = true` 会顺带
改掉启动器手里的 `context.overlays`。本仓的形状不同：

- `PatchOptions` / `EntryOptions` / `EntryOptionsPatch` 全是 `init`-only 记录 ⇒ 换字段只能 `with`
  出一个新实例，"改字段"那条路天然安全；
- **剩下的唯一可变共享是配置树**——`Config` 与三个服务声明（`Inject` / `Isolate` / `Intercept`）
  是字典/列表，改它们会穿透。

所以 `Detach` 只做这一半，而这一半有**两条路**（`Overrides.Config` 与 `Insert[i].Config`）。
按 §138「一个共享判据必须两侧都断」，两条各拷一次、各判一次：`ReturnsDetachedPatchesThatDoNotShare
TheirConfigTree` 握着自己造的字典去改返回值的两份副本，然后既断言入参**没变**、也断言返回值**真变了**
（不然后者可能只是因为它改的是别的对象）。

`CloneValue` 只认 YAML 能产出的形状（`null` / 字符串 / 布尔 / 整数 / 长整数 / 双精度 /
`JsExpression` / 映射 / 序列），其余**当场抛**。**不写**"尽力而为"的浅拷贝：那会让共享静默地
留在树里，而它的失效方式是"某次启动之后配置莫名其妙变了"——比抛一场难查得多。上游
`structuredClone` 对认不出的东西（函数、类实例）同样抛 `DataCloneError`，两边的态度本来就一致。

### 六、`??` 那条分支：上游零判据，而 `runProfile` 天天走

②层写的是 `initialProfile?.patches ?? loadOptionalPatches(binName, context.patchPath) ?? []`。
上游**所有**用例都不传 `initialProfile`，所以"给了已装载的 profile 就去读它"这条分支零覆盖。
本仓补一条 `UsesTheLoadedProfileLayerInsteadOfRereadingTheFile`：装载时盘上说 `true`，
装载之后把盘上改成 `false`，结果必须还是 `true`——去读文件的实现会拿到另一半。

同一句里还有一处细节：退回文件时用的是 **`context.patchPath`** 而不是 `profile.patchPath`。
前者是启动器声明的那个位置，后者是装载时看到的那个位置，两者只在"清单里改过 profile 目录"时分叉。
照抄字面量就不会错，但改写成"顺手用 profile 里那个"也不会立刻出事——所以注释里点名了。

### 七、十三条变异，**M1 第一轮是绿的**

| 变异 | 红在哪 |
|---|---|
| M1 bundle 层也读用户层 | `ReadsBundlePatchesWithoutParsingTheUserLayer` |
| M2 home 层排在 profile 层之前 | `LetsTheHomeLayerOutrankTheProfileLayer` ＋1 |
| M3 覆盖层压在 home 层之下 | `AppliesProfileThenHomeThenOverlayThenTelemetryInOrder` |
| M4 遥测补丁不是最后追加 | 同上 ＋1 |
| M5 遥测开关按真值判断 | `TreatsAnyNonEmptyTelemetrySwitchAsDisabled` |
| M6 组合里没有那一行也生成补丁 | `SkipsTheTelemetryPatch…` ＋ `TreatsATelemetryRowThatNeverLanded…` |
| M7 完全不脱钩 | `ReturnsDetachedPatchesThatDoNotShareTheirConfigTree` |
| M8 插入行的配置树不拷 | 同上 |
| M9 给了已装载的 profile 仍去读盘 | `UsesTheLoadedProfileLayerInsteadOfRereadingTheFile` |
| M10 home 层走必需层入口 | `TreatsAMissingHomeLayerAsAbsentAndABrokenOneAsFatal` ＋6 |
| M11 扫补丁里的 id 而不是真合成一次 | `TreatsATelemetryRowThatNeverLandedAsAbsent` |
| M12 home 层路径错用 profile 自己的补丁路径 | `LetsTheHomeLayerOutrank…` ＋ `TreatsAMissing…` ＋2 |
| M13 覆盖字段的配置树不拷 | `ReturnsDetachedPatchesThatDoNotShareTheirConfigTree` |

**M1 第一轮是绿的，而且它看起来完全有判据。** 那条用例（当时）在盘上放一份**合法**的用户补丁，
然后断言"补丁条数还是两个"。把 `userLayer: false` 改成 `true` 之后它照样绿——因为
`LoadProfileDirectory` 把用户层解析进 `Profile.Patches`，而 `readBundlePatches` 只拍平
`Profile.Layers`，**两份东西根本不碰面**。那条断言对 `userLayer` 这个参数零约束。

真正的后果不是"条数变了"，是"**同一份文件被解析两次**"（一份坏文件会报两遍，或者一处抛一处静默）。
换成"盘上放一份**坏**用户补丁，这个函数不许抛"之后才红，并且同一处留了对照
（同一份文件在 `ReadProfilePatches` 上确实抛——否则这条用例可能只是因为路径算错、根本没解析到它）。
这是"跑绿 ≠ 被判过"的又一例：判据看着在判那个参数，其实读的是另一个槽。

### 八、数字

`Dsh.Boot.AppBoot.Tests`：**93 → 108 总计**（**92 → 107 通过**，1 跳过不变；**新增 15 次执行**：
9 条 `[Fact]` ＋ 1 条 `[Theory]` 的 6 行 `[InlineData]`）。上游那一条顶层 `it` 里串了六句断言，
本仓按"一条判据只钉一条规则"拆开（§137 的做法）；另有四条上游没有的：`??` 分支、home 可选层的
两种"没有"、`hasRow` 的不落地反例、`userLayer` 的"不解析"。

⚠️ **这一格第一次算错过一次**：`11-test-baseline.md` 里那一行写的是 `| 92 | 1 |`，即**92 通过 ＋ 1 跳过**
（总计 93），而不是"92 总计"。按"92 总计"去加 15 会得出 108 报成 107。逐位比条数的前提是**先确认
表里每一列是什么**——这也是为什么下面那一段写的是"93 → 108"而不是"92 → 106"。

**一处零判据，如实记下**：`ProfilePnpmInvocation`（`Command` / `Args` / `Env` 三个字段）与本仓
`ProfileContext.PackageManager` 这个槽**没有被任何用例约束**——它们是纯字段包，没有任何行为可判。
上游同理（那个接口没有函数）。写进这里是为了下次有人问"这条链上还有没有零判据的东西"时，
答案是"有，但它是零行为的，不是漏测"。

`dotnet build Dsh.slnx` 0 警告 0 错误；台账 **227 条**（新增 `C194`），`check` 硬错误 0。

**全仓**：30 个测试工程 / **4,287 总计（4,283 通过 / 4 跳过）/ 0 失败**，逐工程串行跑，
脚本自报 `通过合计 4283 / 跳过合计 4 / 失败合计 0`，与逐工程相加一致。
**30 个工程逐个与基线表命中同一条数**（`Llm` 96 / `Loader` 72 / `Session` 312 三个都命中，
「批量跑残缺汇总」这一轮没闹）——条数仍是一个工程一个工程对的，没看合计就签字。

⚠️ **这一格第一次算错过**：`11-test-baseline.md` 里 `Boot.AppBoot` 那一行写的是 `| 92 | 1 |`，
即**92 通过 ＋ 1 跳过**（总计 93），不是"92 总计"。按后者加 15 会得出 108 却报成 107。
**逐位比条数的前提是先确认表里每一列是什么**——这个文件已经被读错两次（另一次是第 25 次漏刷新合计行）。

**下一步的三条建议**：

① **`boot` 那一片先数 `Context` 的用法面**，别按 import 数。它要的是 loader 的装载面（`ctx.plugin` /
`ctx.effect` / 树回写），而本仓的 `Dsh.Loader` 只到"补丁合成"为止——先确认差的是接缝还是整层。
② **`installFailLoud` 只做会打印的那三种形状**（字符串 / `Error` 带 `stack` / `[cause]:` 链），
其余当场抛。它的 `assembledActivationRejections` 与 `auditStartupEntries` 是**双向契约**，
而后者还没移植 ⇒ 先按 gap 记，不要写一个"总是空表"的接缝。
③ **`ProfileContext` 还差一个注入点**：上游 `declare module` 把 `profileContext` 挂到 cordis 的
`Context` 上。本仓挂在 `Dsh.Cordis` 之前要先问"一个插件怎么读到它"，那是接线后半的事。

---

## §150 `installFailLoud`：一行诊断、一次退出，和两件"看着能照抄、其实照抄不了"的东西

### 一、这一片的位置：`runProfile` 剩下最短的一块

§149 之后 `runProfile` 缺 6 个具名依赖。`installFailLoud` 是其中代码量最小的一个
（上游 `app-boot/src/index.ts` 第 838–933 行，95 行里还有一半是注释），所以先做它。
上游 `describe('installFailLoud')` **10 条 `it`**，本仓对上 **9 条**——第 4 条
（`does not report an activation rejection shared by entries in the boot audit`）要
`auditStartupEntries` ＋ 真 `Context` ＋ 真 Loader，本仓一件都没有。

### 二、诊断不是 `err.stack`（这一句决定了整个实现）

上游类型注释把理由写死了：
> The diagnostic is `util.inspect(err)`, not `err.stack`: a `node:fs` error's `code`, `syscall`,
> and `path` and any `cause` chain are enumerable properties that the stack line omits, and they
> are what a crash report needs. **Once a handler is installed Node prints nothing of its own, so
> this line is the only record of the failure.**

三件事连在一起：处理函数一装上，Node 自带的报告就没了 ⇒ 这一行是**唯一**记录 ⇒ 它必须带上
`stack` 里没有的那些属性。所以上游那条"uncaught exception"的用例断言的是
`syscall: 'open'` 与 `path: '/tmp/...'`，而不是只断言栈。

`.NET` 这边的载体很自然：可枚举属性 → `Exception.Data`（它本来就是给诊断用的那个袋子），
`cause` 链 → `Exception.InnerException`。两者都是 .NET 里"给人看的附加信息"的正规去处，
不是硬凑。

### 三、`util.inspect` 只做三种形状，其余**承认**

§148 结尾的建议原话是"不许写一个尽力而为的 inspect"。这一片照它做，并且把"不写"变成一条判据：

| 形状 | 本仓的写法 |
|---|---|
| 字符串 | 单引号（`util.inspect` 的规矩；上游断言的是 `syscall: 'open'`，引号是判据的一部分） |
| 异常 | `类型名: 消息` ＋ 栈 ＋ `Data` 里的键值 ＋ `[cause]: …`（递归） |
| 一层映射 / 序列 | `{ k: v }` / `[ a, b ]` |
| 其余 | 一行 `<undiagnosable value of type X: this layer does not describe it>`，**照常 exit(1)** |

最后一行是这一片自己的判据（上游没有）。它守的是"丢掉诊断可以、丢掉退出不行"：
一个"尽力而为"的近似打印会把"值的形状对不对"变成猜，而这里猜错没人能发现——
但**退出不能因此丢掉**，否则一个崩溃会变成一次"运行完成"。

### 四、两道"不许"：不许报第二份，也不许摘处理函数

`exiting` 闩（`Interlocked.Exchange`）保证**第一个失败才是被报告的那个**；而处理函数在释放期间
**保持挂着**。第二条容易被当成多余——它防的是一个具体的坏结局：摘掉之后，第二个并发失败会变成
"没人接"，Node 于是直接杀进程，而这时终端正被拆到一半。那恰好是 `release` 存在的理由。
两条合成一条判据：`ReportsOnlyTheFirstFailureAndKeepsHandlingLaterOnesDuringTheRelease`
既断言"只写了一行"，也断言"处理函数还是 2 个"。

顺序也有讲究：**诊断先打印，再跑释放**。反过来，一个挂住或自己抛掉的拆除动作会把真正的原因吞掉。

### 五、释放钩子：要等它，但不能被它绑住

`FAIL_LOUD_RELEASE_TIMEOUT_MS = 2000`。上游那个定时器**保持引用**是有理由的：
不 settle 的 disposer 会让 Node 的事件循环空下来，于是进程以 **0** 退出——一次崩溃变成一次
"运行完成"。本仓没有"事件循环空了就退出"这回事，等价物是**无论如何都走到 `Exit(1)`**。

**这一片第一版写错的就是这里**：

```csharp
await Task.WhenAny(running, Task.Delay(ReleaseTimeoutMs));
if (!running.IsCompleted) running = ObserveOnly(running);   // 返回的还是同一个任务
await running;                                                // ← 把超时又等回去了
```

`ObserveOnly` 只是挂一个"观察异常"的尾巴，**它不改变任务的完成状态**。于是"释放永不 settle"
这一支变成"进程也永不退出"——正好把这条机制要防的事做出来。症状会是挂住而不是变红，
所以用例里除了"最终退出了"还断言了**耗时**（`>= 1800ms` 且 `< 9000ms`）。

顺带记一条：释放钩子自己的异常必须被收成"完成"。它失败意味着"终端没还回去"，
而即将发生的 `Exit(1)` 才是结局；让它冒出去只会多一条没人看的噪声，
或者在 `UnhandledException` 那一支上把进程打死在诊断之前。

### 六、一个真 bug 被用例当场抓到：委托不是引用相等

第一版 `Install` 把处理函数写成**本地函数**，`uninstall` 里再把它转成委托传给 `Off`。
C# 里"方法组 / 本地函数 → 委托"**每次转换都是新实例**，于是按 `ReferenceEquals` 判的
`Off` 一个都找不到，`uninstall()` 静默地什么都没摘。用例 `ReturnsAnUninstallerThatRemovesBothHandlers`
当场红了（`Expected: 0, Actual: 2`）。

JS 里这不成问题：闭包是稳定对象，同一个函数永远 `===` 自己，所以上游的 `off` 用引用判是对的。
照抄那个**判断方式**就错了。修法两件一起：`Install` 把委托存进局部变量（保证同一实例），
两侧的"找到"改成 `Delegate.Equals`（同一个方法 ＋ 同一个 target）。

### 七、两处载体差 ＋ 一条 gap

- **`C195`（accepted）**：`util.inspect` 只在子集里等价；两条事件换成
  `TaskScheduler.UnobservedTaskException`（它在**终结器收走任务**时才触发，不是拒绝的那一刻）
  与 `AppDomain.UnhandledException`；`process.listenerCount` 没有对应物 ⇒ 上游那条"挂上一条、
  摘掉回到原值"的半条判据不可移植，本仓只判"能挂能摘不抛"，**不留一条假装在数的断言**；
  释放超时用真时间（一条用例真的等 2 秒），因为 .NET 没有内建假时钟。
- **`C196`（gap）**：`assembledActivationRejections` 那张影子表没有生产者
  （`auditStartupEntries` 未移植）。**不写"总是空表"的接缝**——一道永远不发动的闸门比没有闸门
  更糟，因为它看起来守着什么。当前行为如实是"每一个拒绝都致命"，等 `boot` 那一片一并接，
  届时要补**双向**判据（审计期间不报、审计之后同一个拒绝要报）。

### 八、十五条变异，M10 第一版编译不过

| 变异 | 红在哪 |
|---|---|
| M1 闩去掉 | `ReportsOnlyTheFirstFailure…` |
| M2 卸载空转 | `ReturnsAnUninstaller…` |
| M3 先退出再释放 | `AwaitsTheReleaseHookBeforeExiting` ＋4 |
| M4 释放异常不吞 | `StillExitsWhenTheReleaseHookRejects` |
| M5 不等释放 | `ExitsWithoutWaiting…` ＋2 |
| M6 超时 2000→500 | `ExitsWithoutWaiting…` |
| M7 标签互换 | `TurnsAnUncaughtException…` ＋1 |
| M8 字符串不加引号 | `RendersTheScalarShapes…` ＋2 |
| M9 不印属性 | `TurnsAnUncaughtException…` |
| M10 不印原因链 | `IncludesTheCauseChain…` |
| M11 不印栈 | `WritesOneLabelledLine…` ＋1 |
| M12 描述不了时不让路 | `AdmitsWhenItCannotDescribeTheValue` |
| M13 退出码 0 | `AwaitsTheReleaseHookBeforeExiting` ＋4 |
| M14 省略进程面时不接真进程 | `ReturnsAnUninstaller…` |
| M15 链接目标的解析退回 `Path.Join` | `ResolvesAnAbsoluteLinkTargetToItself` ＋ 那条链接投影用例 |

**M10 第一版是 `BUILD-FAILED`（`CS8604`）**：条件写成
`error.InnerException is not null && error.InnerException is null`，可空流分析于是认定下一行
`DescribeException(error.InnerException)` 拿到 null。改成 `… && error.Data.Count < 0`
（语义恒假、不干扰流分析）才既编译又变红。编译不过既不是红也不是绿（§147 M6 / §148 M13 同族）。

### 九、数字

`Dsh.Boot.AppBoot.Tests`：**108 → 125 总计**（107 → 125 通过，跳过 1 → 0；**新增 17 次执行**：
11 条 `[Fact]` ＋ 1 条 `[Theory]` 的 4 行 `[InlineData]`（`installFailLoud` 那 15 条），
另加 2 条不需要文件系统的链接目标解析判据；**加上那条不再跳过的链接投影用例**，
所以是"新增 17 ＋ 解冻 1"）。上游 10 条 `it` 对上 9 条，第 4 条归 `C196` 的 gap；
另补 1 条上游没有的（`AdmitsWhenItCannotDescribeTheValue`）。

`Dsh.HomePaths.Tests`：**25 → 26 通过**（那条符号链接用例不再跳过，它通过）。

**全仓**：30 个测试工程 / **4,304 总计（4,302 通过 / 2 跳过）/ 0 失败**，逐工程串行跑；
`Dsh.Llm.Tests` 批量跑报了两次残缺汇总（85 / 874 秒、84 / 106 秒），单独重跑 **96 / 5 秒**，
合计用 96。跳过只剩 `Dsh.AtomicWrite.Tests` 的两条权限位用例。

一处**零行为**的东西如实记下：`FailLoudProcess.CreateSystem` 里那段包装/摘除的**真进程**路径，
本仓只能判到"挂上再摘掉不抛"（见 `C195` 第三条）；它在真进程上的效果（装上去之后 Node 不再自己
打印）没有判据，而且是**判不了**的——那要一次真崩溃，而测试进程不能退出。

### 十、同一轮里抓到一条潜伏了四片的缺陷：`Path.Join` 不处理"第二个参数是绝对路径"

这一轮的全仓重跑里，`Dsh.Boot.AppBoot.Tests` 报了一条**红**，而它不是这一片写的代码：

```
Assert.False() Failure  Expected: False  Actual: True
  at ProfileLoaderTests.RemovesOnlyLinksThatPointIntoTheLinkProjectionTree() line 566
```

那条用例从 §146 起就带着 `Assert.Skip("this machine cannot create directory links …")`——
本机建不了符号链接，它一直自跳。**这一轮符号链接建成了**（环境变了，见下），于是它真的跑了，
当场红：投影链接 `node_modules/bridge` 摘不掉。

根因在 `PointsInto` 里求绝对路径的那一句：

```csharp
var resolved = Path.GetFullPath(Path.Join(Path.GetDirectoryName(link) ?? ".", target));
```

上游写的是 **`path.resolve(dirname(link), target)`**，而 `path.resolve` 在第二个参数是绝对路径时
**直接返回它**；`Path.Join` 不这么干。实测（PowerShell）：

| 表达式 | 结果 |
|---|---|
| `[IO.Path]::Join('E:\a\b', 'E:\c\d')` | `E:\a\b\E:\c\d` ← 垃圾 |
| `[IO.Path]::Combine('E:\a\b', 'E:\c\d')` | `E:\c\d` |
| `[IO.Path]::GetFullPath('E:\c\d', 'E:\a\b')` | `E:\c\d` |

而 `Directory.CreateSymbolicLink` 存下的 `LinkTarget` **正是绝对路径** ⇒ 拼出来的父目录不存在
⇒ 这个函数恒定返回 false ⇒ 一条投影链接都摘不掉（每次启动都留着上次的链接）。
好在错的方向是"不删"：它不会删错东西，只是该删的没删。

**修法**：`Path.GetFullPath(target, Path.GetDirectoryName(link) ?? ".")`（语义正好是 `path.resolve`）。

**更要紧的是判据。** 原来这条逻辑只有一个"要链接权限"的判据，等于**在不能建链接的机器上零覆盖**——
跳过的判据不算判据。所以顺手把那段纯路径逻辑抽成 `ProfileLoader.ResolveLinkTarget(link, target)`
（`internal`），补两条**不需要文件系统**的用例：绝对目标解析成它自己、相对目标按链接目录解析。
于是这个缺陷现在在任何机器上都判得动，M15 就是打它的。

⚠️ **这也是"跳过"这件事的真实代价**：一条带着原因的 `Assert.Skip` 让一个真缺陷在四片里
（§146→§150）一直是绿的。跳过要留痕是对的，但**留了痕之后还得有人问"这条能不能换个跑得动的形状"**。
这一片之后本机的两个跳过变成零个（`HomePaths` 那条也真跑起来了，它通过）。

## §151 `compatibility-preflight` 的准入层：先数"差的是接缝还是整层"，和一条把相对模块名放行的缺陷

### 一、先把 §150 留下的那个问题回答掉：整层早就在了

§150 结尾的建议①原话：

> `boot` 那一片先数 `Context` 的用法面，别按 import 数。它要的是 loader 的装载面
> （`ctx.plugin` / `ctx.effect` / 树回写），而本仓的 `Dsh.Loader` 只到"补丁合成"为止
> ——先确认差的是接缝还是整层。

按**函数**数下来（`app-boot/src/index.ts:1200-1266` 的 `boot` 与 `743-790` 的 `mountRootInclude`）：

| 上游用法 | 本仓对应物 | 状态 |
|---|---|---|
| `new Context()` / `ctx.baseUrl` / `ctx.provide` / `ctx.on(…, {global, prepend})` / `ctx.plugin` / `ctx.get` / `ctx.fiber.dispose` | `Context` / `Context.BaseUrl`（有 setter）/ `Provide` / `On` / `Plugin` / `GetService` / `Fiber.DisposeAsync` | **有** |
| `ctx.loader.create` / `.resolve` / `.await` / `.entries()` | `EntryTree.CreateAsync` / `Resolve` / `AwaitAsync` / `Entries` | **有** |
| `ctx.loader.builtins.group = Group` | `PluginTable.Register(Group.PluginName, Group.Define())` | **有** |
| `ctx.loader.builtins.include = Include`（可子类化改写 `import`） | `EntryFileTree`（`vendor/include` 的 `class Include` 本体）＋ `IPluginSource` | **有**（形状不同，见 `C022`） |
| `applyEntryPatches` / `entryListSchema` | `EntryPatcher.Apply` / `YamlConfig` + `JsExpression` | **有** |
| `prepareProfilePatches` | 无 | **缺 ← 这一片** |
| `auditStartupEntries` 家族（6 个函数） | 无 | 缺（`C196`） |
| `StartupError` | 无 | 缺 |
| `logger.exporter({levels})` | `LoggerService.AddSink(ILogSink)`（无按等级过滤） | 形状不同 |

**所以答案是"接缝 ＋ 两个小块"，不是整层。** 而且记录里那句「本仓的 `Dsh.Loader` 只到'补丁合成'为止」
**是过期的**：`src/Dsh.Loader/Loader.cs` 262 行接的是三个内部事件（`internal/plugin` 的注入与外卸载标记、
`internal/update` 的树回写与 reload 日志）、`EntryTree.cs` 316 行有 `CreateAsync/Resolve/AwaitAsync/Entries`、
`Group.cs` 是 `cordis:group` 的运行时形态、`src/Dsh.Config/EntryFileTree.cs` 就是 `class Include`、
`EntryPatcher` 就是 `applyEntryPatches`。`mountRootInclude` 真正缺的是**两条接缝**：
`bareModuleBaseUrl` 那套 import 策略（上游靠 `class HostResolvedRootInclude extends Include` 重写 `import`，
本仓是换一个 `IPluginSource`）与 `bootstrapIncludes` 那个 `WeakMap`（本仓 `ConditionalWeakTable`）。

⚠️ **一次记录过期要当场改掉。** 上面这句从 §146 起就在 `MEMORY.md` 里，它让"先确认差的是接缝还是整层"
这个动作看起来像是在赌——而实际上装载层五片前就齐了。教训不是"当时别写那一句"，
而是**"某层只到 X 为止"这类判断必须带一个可复查的落点**（这里应该是"数 `EntryTree` 公开成员"），
否则它会一直按当时的样子被读下去。

### 二、真正缺的按函数数：`compatibility-preflight.ts` 六个函数

| 函数 | 行 | 本仓 |
|---|---|---|
| `readManifest` | 3 | 新增（`Walk.ReadManifest`） |
| `patchWarning(ctx)` | 6 | 不需要（`PatchWarning.ToString()` 早就是 `%C` 渲染的 `JSON.stringify` 形状，见 §138） |
| `manifestOf(ctx, name, parentURL)` | 33 | 新增，三条 Node 模块解析路径里**只有一条**能原样搬 |
| `prepareProfileEntries` | 11 | 新增 |
| `preflight` | 81 | 新增（`Walk`：`Check` / `Denial` / `Deny` / `IncludedConflict`） |
| `prepareProfilePatches` | 8 | 新增 |

`resolvePluginResource` 与 `readPluginMeta`（`package-meta.ts` 200 行 / 10 函数）**没有**进来：
前者要 Node 内部的 ESM 解析器（`ModuleLoader.fromInternal().resolveSync`），后者是给 CLI 列插件用的
显示元数据，不在 `boot` 的关键路径上。

### 三、`manifestOf` 的三条路径：一条搬不了，一条是接缝，一条是纯文件系统

| 上游分支 | 本仓 |
|---|---|
| ① `#alias` → `resolvePluginResource`（读 `imports` ＋ 条件导出） | **搬不了**（`C198`）⇒ 没有意见 |
| ② `ctx.get('pluginPackages').packageOf(specifier, parentURL)` | 接缝 `PackageManifestLookup`（委托，见 `C199`） |
| ③ `createRequire(parentURL).resolve.paths(bare)` 逐个试 `node_modules/<bare>/package.json` | 目录扫描（那就是它在"只找 package.json"这个用途下的全部行为） |
| ④ `!isAbsolute && !'.' && !'file:'` ⇒ 没有意见 | 同（`IsPathShaped`） |
| ⑤ `realpathSync` 后从目录往上找 `package.json` | 同（`RealPath` ＋ `ScanAncestors`） |

**第 ② 条的那个"问不到也不能收工"是这一片唯一一处被变异逼出来的真偏差。** 第一版写成

```csharp
if (manifests is not null) { var path = manifests(name, parentUrl); return path is null ? null : ReadManifest(path); }
```

而上游是 `const pkg = packages?.packageOf(...); if (pkg !== undefined) return readManifest(...)`——**没有 return**。
差别落在一处：装了包表的宿主遇到一个**相对模块名**（`./node_modules/x/index.mjs`），
上游照样走 ⑤ 的路径走查，本仓提前收工 ⇒ 那一行永远是"没有意见"（放行）。
`WalksThePathEvenWhenThePackageTableDoesNotKnowTheName` 与变异 M26 就是这条。

**⑤ 的三种失败去处不同，`RealPath` 不能笼统 catch。** 实测（探针程序，非推断）：

| 情形 | `FileInfo.LinkTarget` | `ResolveLinkTarget(true)` | 上游 | 本仓 |
|---|---|---|---|---|
| 不存在 | `null` | 抛 `FileNotFoundException` | ENOENT ⇒ 无意见 | 抛 `FileNotFoundException` ⇒ 无意见 |
| 自指符号链接 | 非空 | 抛 **`IOException`** | ELOOP ⇒ 拒收 | 抛 `IOException` ⇒ 拒收 |
| 两个目录链接互指 | 非空 | 抛 **`IOException`** | 同上 | 同 |
| `package.json` 是个目录 | `null`（`file.Exists` 假、`dir.Exists` 真） | `null` | EISDIR ⇒ … | 返回路径本身，随后 `ReadAllText` 抛 `UnauthorizedAccessException` ⇒ 拒收 |

最后一行是与上游的**实质差别**，但方向对：上游 `realpathSync` 对目录是成功的，之后 `dirname` 走上一级，
于是"`package.json` 是目录"要等到 `readManifest` 的 `readFileSync` 才炸（EISDIR ⇒ 拒收）；
本仓在 `ReadManifest` 处炸（`UnauthorizedAccessException` ⇒ 拒收）。**判据落在"拒收"上，机制不同。**

### 四、`deny` 的两个字段各有各的必要性

```csharp
row with { Disabled = true, Group = row.IsGroup ? false : row.Group };
```

`disabled` 不用解释。**清 `group` 是必需的**：一个被禁用的组若还留着 `group: true`，装载器会照旧把它当
树载体挂上去，于是它里面的子行照样被加载——"禁用"变成只禁用外壳。变异 M1 打的就是这一句
（清掉之后 `DeniesAGroupShapedRowAndClearsItsGroupFlag` 与 `SkipsAnAlreadyDisabledRowButKeepsJudgingADisabledGroup` 都红）。

### 五、"读不出来"与"找不到"是两个方向（这一片最要紧的一条）

| 情形 | 上游 | 本仓 |
|---|---|---|
| 模块/文件不存在（ENOENT） | 没有意见 ⇒ **留给装载器报 import 失败** | 同 |
| 不是包名也不是路径形状 | 没有意见 | 同（`IsPathShaped`） |
| 清单读不出来（EISDIR / 坏 JSON / 坏 peer 形状） | **拒收** | 同（`Denial` 的 catch ⇒ `cannot be validated`） |
| 兼容性冲突（`engines.dsh` / peer 不满足、无豁免） | **拒收** | 同 |

把第一条也做成拒收，会让一个拼错的模块名伪装成一次兼容性拒收——用户于是去升级一个根本没装上的插件。
所以 `LeavesARowWithNoResolvableManifestToTheLoader` 与 `RefusesARowWhoseManifestCannotBeRead` 是**一对**，
两条一起才钉住这个方向；变异 M4（把 catch 改成放行）红的是后者，M22/M25（把走查改成"什么都不判"）红的是前者。

### 六、Include 的三道闸

1. **扩展名**：只有 `.yml` / `.yaml` / `.json`（大小写敏感，`extname` 就是敏感的）。
   指向 `.mjs` 之类的 Include 由 Include 插件自己动态决定装什么，这条走查没有意见。
2. **环**：`_includes` 集合在进栈时 `Add`、出栈时 `Remove`；已经在栈上的文件直接"没有意见"。
   两个 Include 互相指向是合法配置，而走查必须停。
3. **`initial`**：只有 **ENOENT** 才退回 `initial`（或"文件不存在"）。一个存在但内容坏掉的文件
   必须带着自己的解析错误炸出去，不能被当成"还没物化"进而被 `initial` 覆盖——与 §141 同一条纪律。

还有一个位置契约：**子行的解析基准是那个文件的 URL，不是它的目录**。
`new URL('./x.mjs', 'file:///a/b.yml')` 解出来是 `file:///a/x.mjs`，与本仓 `Path.GetFullPath(x, dirname)` 等价。

### 七、`structuredClone` 在 C# 只剩一半，而那半也得判

上游 `structuredClone(entries)`。本仓的行是不可变 record，"改一个字段"天然产出新实例；
**但组的 `config` 是一份可变的列表**，而拒收要往它里面替换元素。所以 `CloneRows` 只复制列表、不复制行
（与 `EntryPatcher.CloneRows` 同一条理由）。判据是 `ReturnsADetachedCopyOfTheRows`：**值与入参相同、
列表是另外一些**。

### 八、一条"内联补丁"的读法：`PatchDocument.FromData`

`config.patches` 在 JS 里本来就是 `PatchOptions[]`，本仓必须先读。新增的 `PatchDocument.FromData`
内部就是 `ParsePatch`（同一个函数、同一份校验），于是"文件里的补丁"与"配置里的补丁"不会变成两套解析。
差别（`C200`）：① 锚定基准是 include 文件所在目录（上游不锚定）；② 形状坏掉的内联补丁在这里就抛，
而不是留到挂载阶段才炸。

### 九、变异：22 条全红，四次返工

| 变异 | 打的是什么 | 结果 |
|---|---|---|
| M1 / M2 | 拒收不清 `group` / 已禁用的组也跳过 | RED（2 / 1） |
| M3 | 拒收不置 `disabled` | RED（10） |
| M4 / M5 | 判不了时放行 / 不看豁免标记 | RED（2 / 1） |
| M6 | 组递归了但不认结果 | RED（1） |
| M7 | 不筛 Include 扩展名 | RED（1） |
| M9 | 环保护写成"第一次就判没意见" | RED（3） |
| M10 / M11 / M12 | 非行列表也拒收 / 内联补丁不应用 / Include 里被拒的行不上报 | RED（1 / 1 / 2） |
| M13 / M14 | 返回原补丁层 / 空组合也返回插入补丁 | RED（1 / 1） |
| M15 / M16 | 不校验解析基准 / 非 profile 也去读 profile | RED（1 / 1） |
| M18 | scoped 包名切到第一个斜杠 | RED（1） |
| M19 | 不解析符号链接 | RED（1） |
| M20 / M22 | node_modules 从父目录开始 / 有裸包名也不扫 | RED（9 / 9） |
| M21 | 行列表不复制 | RED（1） |
| M25 | "不是路径形状就放行"去掉 | RED（1） |
| M26 | 包表问不到就收工 | RED（1） |

**四次返工，四次都是"判据打不到"。**

1. `ReturnsADetachedCopyOfTheRows` 的原形是 `KeepsTheSameChildListWhenNothingIsDenied`，
   它断言"没有拒收时组的 `config` 还是原来那一份"。**那条断言的前提就是错的**：上游先
   `structuredClone(entries)`，进入判定时那份 `config` 已经是副本，于是"引用还相等"永远不成立。
   改成"返回的是脱离的副本"才是这一层真有的性质。这是"判据读的东西在不在这一层"的第 N 次。
2. **M13 第一轮绿**：入参只有一层插入补丁时，"返回原补丁层"与"返回那一条插入补丁"长得一模一样
   （都是 1 条、都没有 id）。给入参加一层按 id 覆盖的补丁之后才分得开。
3. **M7 第一轮绿**：指向一个**不存在**的 `.mjs` 时，"筛扩展名"与"不筛"结局一样（都读不到 ⇒ 没有意见）。
   改成让那个 `.mjs` 真的存在、内容真的是一串被拒的行。
4. **M25 第一轮绿**：`node:fs` 不管筛不筛都解析不到文件。换成一条"旁边确实有同名文件、
   确实有清单、但没有 `./` 前缀"的行才判得出来。

**一条被变异证明是死代码的**：`BaseDirectoryOf` 原先写的是
`parentUrl.EndsWith('/') ? local : Path.GetDirectoryName(local) ?? local`，原来的 M17（把三元去掉）
跑出绿色——因为 `Path.GetDirectoryName(@"E:\a\b\")` 给的就是 `E:\a\b`（目录本身），
`GetDirectoryName(@"E:\a\b.yml")` 给 `E:\a`。**两种形状本来就都对**，那个分支已删掉。
判据 `ResolvesAgainstADirectoryUrlAndAFileUrlEach` 留着，守的是"两种基准都要解对"。

**一次编译不过**：M15 第一版 `CS8604`（`parentUrl is null && parentUrl is not null` 之后
可空流分析认定 `walk.Check(rows, parentUrl)` 拿到 null）。改成"不抛、退回空串"才既编译又红。
§150 M10 / §148 M13 / §147 M6 同族：**变异本身也得能编译**。

### 十、数字

`Dsh.Boot.AppBoot.Tests`：**125 → 164 总计**（125 → 164 通过，跳过 0），新增 **39 次执行**：
**26 条 `[Fact]` ＋ 2 条 `[Theory]` 的 13 行 `[InlineData]`**。

- 上游 `compatibility-preflight.spec.ts` 一共 **28 次执行**：顶层 11 条 `it` ＋ 1 条 `it.each` 的 4 行
  ＋ `describe('manifest resolution')` 的 11 条 `it` ＋ 1 条 `it.each` 的 2 行。
- 本仓对上的是 `describe('manifest resolution')` 那 **13 次里的 12 次**：第 13 次
  （`denies through the mounted package service`）要 `PluginPackages` 服务，本仓没有。
- 顶层那 **15 次全部没做**：它们走的是**真启动**（`boot(...)` → 真 Loader → 真 `import` 一个 `.mjs`
  并检查 `effects` 文件里有没有 `import:` / `apply:` 那一行），而那要 §152 之后的 `boot`。
  写不出来的判据不在这里假装。
- 自有的 **24 次执行**：14 条 `[Fact]`（peer 判定、豁免三种对不上、权限文件坏掉、组内子行、脱胎副本、
  入参不变、已禁用的行与组、Include 整行拒收、`mystery.mjs` 那一行、包表问不到照样走查、
  存在的 `.mjs`、一条插入补丁、两种基准）+ `SplitsAModuleName…` 的 10 行 `[InlineData]`。

**全仓**：30 个测试工程 / **4,343 总计（4,341 通过 / 2 跳过）/ 0 失败**，
逐工程串行跑并逐个与 `11-test-baseline.md` 比条数；`Dsh.Boot.AppBoot.Tests` 从 125 到 164
正好是这一片的 39 次执行，其余 29 个工程与基线逐位相同。

### 十一、下一步

`mountRootInclude` 现在只差两样：`bareModuleBaseUrl` 的 import 策略（换一个 `IPluginSource`）与
`bootstrapIncludes` 那张表——**准入层已经就位**（`prepareProfilePatches` 是它内部的第二句）。
`boot` 本身还差 `auditStartupEntries` 家族（`C196`）与 `StartupError`，那两块都是"要真树、要真 fiber 状态"
的活，与 `installFailLoud` 的第 4 条 `it` 是同一件东西。所以建议下一次按这个顺序：

1. **`auditStartupEntries` 那一族先数 `FiberState` 的用法面**（6 个函数里 4 个只是渲染诊断，真正读状态的是
   `inactiveEntries`）。它同时解掉 `C196` 与 `installFailLoud` 唯一缺的那条 `it`。
2. `mountRootInclude` 与 `boot` 放在同一片做，因为它们的接缝是同一个（`ctx.baseUrl` 的两次赋值 ＋ Loader 服务的取用）。
3. `dump-config-schema` 仍然等 `generateConfigSchema`，不要为了凑 B4 提前动它。

## §152 启动审计：一个"读状态"的函数，和一条被 BCL 悄悄改写的消息

### 一、这一片先回答"审计该放哪"

`Dsh.Boot.AppBoot` 的 csproj 上写着"不认识 Cordis、不认识 Loader 之外的运行时"，而
`inactiveEntries` 要读的正是 fiber 状态（`fiber.state` / `fiber.inject` / `fiber.ctx.get` / `fiber.await`）。
三条路摆在这儿：

| 走法 | 代价 |
|---|---|
| ① 给 `Dsh.Boot.AppBoot` 加一个 `Dsh.Cordis` 引用 | 违背记下来的边界，且这一层从此离不开运行时 |
| ② 把审计放进 `Dsh.Loader` | `requiredStartupEntryIds` 与 `binName` 是**应用**的策略，放进装载层是层次倒置 |
| ③ 审计读一个接缝（`IActivationAuditSource`） | 投影层可能说谎——除非**真对象自己实现它** |

选了 ③，并且**不做投影**：接口落在 `Dsh.Loader`，`Entry` 与 `EntryTree` 自己实现
（`ActivationAudit.AsAuditSource()` 只把两者接起来）。这样"读状态"这件事没有第二份实现，
转发错了必有一条真树判据红。

**接口不是我发明的形状。** 上游那份 spec 自己的夹具就是鸭子类型的：

```ts
const ctxWith = (entries: FakeEntry[]): Context => ({ loader: { entries: () => entries.values() } }) as unknown as Context
```

`FakeEntry` 只有七个成员：`fiber?` / `disabled?` / `options{id,name}` / `parent.tree.import`，
而 `fiber` 只有 `state` / `inject` / `ctx.get` / `await`。照这七个成员写接口，就是把上游
"实际用到的那一面"明文化。

⚠️ 一条**没有**照抄的东西：上游的 `Context` 是 `any`，本仓的接缝是真的接口。所以
"审计忘了读某个字段"在这里编译不过；上游那边只会静默拿到 `undefined`。

### 二、`formatActivationError`：两个渲染器，同一份输入，两种输出

这一片顺带把 `formatActivationError`（29 行）也搬了。它与 §150 的 `FailLoudDiagnostic`
读起来像同一件事，实际有三处必须分开：

| | `FailLoudDiagnostic`（§150） | `ActivationText.Describe`（这一片） |
|---|---|---|
| 上游对应物 | `util.inspect` 的子集 | `String(value)` ＋ `value.stack` |
| 字符串值 | 加**单引号**（`'abc'`） | **不加引号**（`abc`） |
| 结构 | 头 → 栈 → `Data` → `[cause]:` 递归 | 本身 → `cause` → 聚合成员，**每个异常只出现一次** |
| 用途 | 一行，进 stderr 后 `exit(1)` | 多行，进启动诊断／重载文本 |

两条判据把差别钉住：`DescribeRendersANonExceptionValueWithoutQuotes`（不加引号）与
`FailLoudDiagnosticTests` 里那条加引号的。**同一份输入两个输出，两个都是照上游抄的。**

### 三、被 BCL 改写的那句话（这一片最贵的一行）

`StartupError` 的 cause 是"把所有失败值收成一条链"，上游写的是
`new AggregateError(failures, 'Plugin activation failures')`。照字面译成
`new AggregateException("Plugin activation failures", exceptions)`，然后：

```
new AggregateException("activation failed", leaf, leaf).Message
  ⇒ "activation failed (leaf failure) (leaf failure)"
```

**带消息的 `AggregateException` 会把每个内层消息括号追加进自己的 `Message`。** 后果有三：
① 用户看得见的那段诊断里凭空多出几个括号；② 诊断里"同一个失败只出现一次"这条判据
数出三份（`RetainsNestedAndSharedErrorsInAFatalDiagnosticWithoutDuplicatingThem` 第一次跑就红，
`Count == 3`）；③ 这个改写在**类型名**上看不出来——`Exception.Message` 是 `virtual`，
上游没有这道坑，所以照抄上游的写法在本仓必然踩到。

处置：`ActivationAggregateException : AggregateException`，覆盖 `Message` 返回构造时那一句，
并给它配一条判据（`AggregatesItsOwnMessageInsteadOfAppendingTheMembers` 两侧都断：
BCL 原样的 `"activation failed (leaf failure) (leaf failure)"` 与我们的 `"activation failed"`）。

### 四、三处"造不出来"的输入，如实记

上游那份 spec 有三行在本仓**造不出来**，都不是"没做"，是语言差异：

1. **栈可以被删掉**（`delete error.stack`）。C# 里 `StackTrace` 只读，而异常一旦穿过
   `await`（`Task.FromException` → `await`）**一定**会有栈。所以"没有栈"这一支只能由
   `Describe(new Exception(...))`（没抛过）来判，而复合判据里一律**先剥掉栈帧再比**
   （`WithoutFrames`）。剥的是运行时噪声，不是契约。
2. **cause 可以是一个字符串**（`cause: 'plain cause'`）。`Exception.InnerException` 只装异常，
   于是那一支在复合判据里走的是"异常 cause"；非异常值的渲染规则另有一条
   （`DescribeRendersANonExceptionValueWithoutQuotes`）。能落到 `StartupOutcome.Error`
   上的非异常值只有我们自己产生的字符串（`failed to import` / `fiber state N`）。
3. **`error.stack` 自带 `Error: ` 前缀**（`"Error: msg\n    at …"`，消息与栈在同一段）。
   C# 的 `StackTrace` **不含消息**，于是有栈那一支拼成 `类型名: 消息` ↵ 栈；没栈时**只剩消息**
   （照 `stack ?? message` 的形状）。栈里的换行另归一成 `\n`——不归一的话，
   `Startup` 按 `\n` 切开之后每行末尾都留一个 `\r`。

### 五、`required` 集合为什么按引用

上游是 `new Set<Entry>`，JS 对象相等＝同一个对象。本仓的必需集合也在比"这一行是不是必需的那一行"，
而 **id 可以撞**：组内子行与顶层行写同一个 `id` 是完全合法的配置。按值相等会把两行合成一行，
症状是"必需标记打在错的那一行上、另一行显示成可选"——不会崩，只会误导。

### 六、判据与变异

`describe('auditStartupEntries')` 一共 **9 条 `it` ＋ 2 条 `it.each`（2 行）＋ 1 条 `it.each`（8 个必需 id）
＝ 20 次执行**，本仓对上 20 次；另补 9 次自有执行（渲染规则 6 条 ＋ `disposed` fiber、`importNow: false`、
bootstrap Include 各 1 条）＝ **29 次**。

自有那 9 条各自守一件事，都不是"凑数"：

- `DescribeWithoutAStackKeepsOnlyTheMessage` / `DescribePrefixedWithTheTypeNameOnceAnErrorCarriesAStack`
  / `DescribeWithStacksFalseUsesTheHeadOnly`：三条把 §四.3 那个格式契约**两侧**钉住。
- `DescribeRendersANonExceptionValueWithoutQuotes`：与 `FailLoudDiagnostic` 的差别。
- `ReloadTextDropsTheStack`：`reloadDiagnostic` 走 `stacks: false`，它会被 Web UI 与 agent 读。
- `PendingListsServicesAndSaysUnknownWhenThereAreNone`：`|| 'unknown'` 那一句。
- `TreatsADisposedFiberAsInactive`：上游把"销毁过的 fiber"与"根本没有 fiber"分开处置。
- `SkipsTheImportProbeWhenTheCallerAsksItTo`：`importNow: false`（唯一能看到它的入口是 `InactiveAsync`）。
- `RejectsTheBootstrapIncludeEvenWhenItsIdIsNotInTheGlobalList`：**那条接缝唯一的判据**——
  同一个失败，给了 `bootstrapInclude` 就致命，不给就只是一条告警。

另有三条真树判据在 `Dsh.Loader.Tests`（`ActivationAuditTests`），守的是"接缝读得对"：
Active 的行读成 `2`、声明了却没人提供的服务出现在 `Inject` 里且 `GetService` 给 null、
禁用的行**仍然在枚举里**（审计要自己跳过它——转发层替它跳过，"必需的条目被禁用"就再没人判得到）、
解析不到的名字 `HasFiber` 为假且 `ImportAsync` 抛 `PluginNotFoundException`。

**25 条变异全红**（`porting/scripts/mutate_audit.py`，M1–M27 去掉 M22/M26 两条被证伪的）。
每一条都打在"用户看得见的那句话"或"抛不抛"上，落点是它该红的那条用例：

| # | 变异 | 落点 |
|---|---|---|
| M1 | 禁用的行也照判 | `IgnoresActiveDisabledAndAbsentRequiredEntries` |
| M2 | 禁用表达式失败时不写阶段 | `ReportsAThrowingDisabledExpression` |
| M3 | Active 的行也当未激活 | `IgnoresActiveDisabledAndAbsentRequiredEntries` |
| M4 | 失败态不 await（失败根本不进诊断） | `WarnsOnceForImportApplyAndDependencyFailures` |
| M5 | 缺的服务算反了（`is not null`） | `WarnsOnceForImportApplyAndDependencyFailures` |
| M6 | 销毁的 fiber 与"没有 fiber"不分 | `TreatsADisposedFiberAsInactive` |
| M7 | `importNow` 用反 | `SkipsTheImportProbeWhenTheCallerAsksItTo` |
| M8 | 必需 id 拿模块名去比 | `CombinesRequiredAndOptionalFailuresWithoutASeparateWarning` |
| M9 | bootstrap Include 不算必需 | `RejectsTheBootstrapIncludeEvenWhenItsIdIsNotInTheGlobalList` |
| M10 | 告警的单复数不分 | `ReportsAThrowingDisabledExpression` |
| M11 | 缺服务的单复数不分 | `WarnsOnceForImportApplyAndDependencyFailures` |
| M12 | 等服务那张表列宽少一格 | `GroupsOriginalFailureStacksAndPendingServicesInOneStartupDiagnostic` |
| M13 | 等服务的顺序不排 | 同上（夹具里可选那条**故意排在最前**） |
| M14 | 必需标记不打印 | 同上 |
| M15 | 失败的阶段前缀不打印 | `ReportsAThrowingDisabledExpression` / `TreatsADisposedFiberAsInactive` |
| M16 | 同一个异常重复出现 | `RetainsNestedAndSharedErrorsInAFatalDiagnosticWithoutDuplicatingThem` |
| M17 | 聚合成员不展开 | `PreservesNestedActivationCauses` |
| M18 | cause 链不走 | `PreservesNestedActivationCauses` |
| M19 | 有栈也不打印栈 | `DescribePrefixedWithTheTypeNameOnceAnErrorCarriesAStack` 等四条 |
| M20 | 布尔按 .NET 写（`True`） | `DescribeRendersANonExceptionValueWithoutQuotes` |
| M21 | 聚合消息不钉住 | `AggregatesItsOwnMessageInsteadOfAppendingTheMembers` 等三条 |
| M23 | 失败值不进 cause | `CombinesRequiredAndOptionalFailuresWithoutASeparateWarning` |
| M24 | 少一条必需 id（`web-runtime`） | 同上的 8 行 `[InlineData]` 里那一行 |
| M25 | 诊断里不写模块名 | `WarnsOnceForImportApplyAndDependencyFailures` 等四条 |
| M27 | 转发层把 Module 报成 Id | `ProjectsAnActiveEntryOntoTheAuditShape`（`Dsh.Loader.Tests`） |

三条绿，各自的结论不同：

- **M7 第一轮是假绿。** 第一版把编译与跑测试合成一句 `dotnet test`（让它自己决定要不要编译），
  M7 报绿；手工把同一条变异贴上去再跑同一条用例是红的（`Assert.Null() Failure: Actual "failed to import"`）。
  根因是**增量编译**在"上一轮刚 restore 过、mtimes 挤在同一秒"时把变异吃掉了。
  改成 `dotnet build --no-incremental` ＋ `dotnet test --no-build` 之后 25/25 全红。
  这是 §150"变异脚本会造假结论"的第三个来源：前两个是 SIGTERM 留下变异、`copy2` 保留旧 mtime。
- **M22「等服务也进 cause」是同义改写**，已删。`StartupOutcome` 的两个工厂互斥（pending 的
  `Error` 恒为 `null`），所以 `!IsPending &&` 那个前置判断不改变任何结果。守卫留着（写的是意图）。
- **M26「转发层把没有 fiber 报成 Pending」不可观测**，已删。审计只在 `HasFiber` 为真时才读
  `FiberState`，所以"没有 fiber 时那一位是什么"根本没人读——给它写判据就是给实现细节写判据。

一条**刻意不写**：必需的集合换成"值相等"比较。`EntryAudit` 是普通类、没有值相等，
两种比较器在这条路径上结论相同 ⇒ 改它跑不出红。真风险（"组内子行与顶层行撞 id"被当成同一行）
由 `CombinesRequiredAndOptionalFailuresWithoutASeparateWarning` 的两位 `Required` 承担。

### 七、数字（实测，逐工程串行）

| 工程 | 之前 | 现在 | 差 |
|---|---|---|---|
| `Dsh.Boot.AppBoot.Tests` | 164 | **193** | ＋29（本片 20 次上游 ＋ 9 次自有） |
| `Dsh.Loader.Tests` | 72 | **76** | ＋4（转发层的真树判据） |

**全仓**：30 个测试工程 / **4,376 总计（4,374 通过 / 2 跳过）/ 0 失败**，
逐工程串行跑并与 `11-test-baseline.md` 逐位比过，其余 28 个工程一条没动
（`Dsh.Llm.Tests` 这一轮批量跑给了全数 96，没闹）。

### 八、下一步

`boot` 还差三块：`mountRootInclude`（`bootstrapIncludes` 那张影子表就是它建的，接上之后
`AuditAsync` 的 `bootstrapInclude` 参数才有人传）、`bareModuleBaseUrl` 的 import 策略、
`StartupError.startup` 那一页（`C202`）。`installFailLoud` 唯一缺的那条 `it`
（"审计已收的拒绝不再报一次"）仍然要 `C196` 的那张影子表，而本仓没有"进程拒绝检查点"这一层。

## §153 根 include 那一行：一条零直接用例的函数，和一条"想来的"判据

### 一、开工前先数：这一片到底有几件事

`mountRootInclude` 只有 26 行（`index.ts:743-790`），但里面是四件各在各处的事：

1. **换两个内置插件**（`ctx.loader.builtins.include` / `.group`）；
2. **算准入**（`prepareProfilePatches`，§151 已交付——**这一片给了它第一个真调用方**，
   在此之前它只在测试里有调用者）；
3. **建那一行**（`ctx.loader.create`）；
4. **记影子表**（`bootstrapIncludes.set`）。

还有两个"参数名承诺、函数不校验"的东西：`absoluteConfigPath`（名字说绝对，函数不 `resolve`）
与 `binName`（默认 `dsh`）。

**上游没有直接对照物**：在 `packages/boot/app-boot/tests/` 下 grep `mountRootInclude` 与
`bareModuleBaseUrl`，**零命中**——它只被 `boot()` 间接走到。所以这一片的判据不是"照上游 spec 抄"，
而是按函数里**每个分支**各补一条（这是 §148 那条"上游没有能红的用例时本仓自己补一条"的正面用法）。

### 二、`HostResolvedRootInclude` 在 C# 里长什么样

上游是个匿名子类，覆盖 `Include` 的 `import()`。而 `EntryTree.import()` 在本仓就是
`EntryTree.Plugins`（`IPluginSource`）——所以"覆盖 import"＝"建树时换一个源"，
做成 `EntryFileTree.Define(files, clock, plugins)` 的第三个参数，源本身是装饰器
`HostResolvedPlugins(ambient, host)`。

三个容易抄错的点，各配一条变异：

| 容易写成 | 上游其实是什么 | 变异 |
|---|---|---|
| 绝对路径走树自己的表 | 判定用**原始名**（`name.startsWith('.')`），绝对路径不以 `.` 开头 ⇒ **走宿主**，只是先转成 file URL | M11 |
| `cordis:` 也问宿主 | 两个内置插件从来没有磁盘上的包，问宿主必然问不到 | M10 / M9 |
| `startsWith` 大小写不敏感 | 上游逐字比较，`CORdis:group` 不是内置插件 | M12 |

`bareModuleBaseUrl` 在 .NET 里**不是一个 URL**：上游的 `internal.import(spec, base, {})` 是
"按安装宿主的模块解析规则去找"，对应物是"宿主提供的另一个 `IPluginSource`"。
上游还有一条兜底 `if (internal === undefined) return super.import(...)`——本仓**不写这条**：
没有宿主源就根本不装装饰器（装一个永远退回的装饰器与不装行为一样，只多一个要维护的分支）。

### 三、一条"想来的"判据（这一片唯一一次返工）

第一版判据叫 `HandsTheHostSourceToTheRootIncludeOnly`，断言嵌套的 `cordis:include` 拿到的
**还是原表**。红了，而且红得对：**上游换的是整个内置插件类**（`builtins.include = class extends Include`），
子类里没有一处"我是不是根"的判断，所以**每一棵** include 树都按同一个策略解析裸名。

函数名里的 `root` 说的是"它挂的是根那一行"，**不是**"覆盖只作用在根"。判据改名成
`HandsTheHostSourceToEveryIncludeRow`，结论写进 `EntryFileTree.Define` 的 remarks 与
`RootInclude` 的类注释。这是"跑红先问期望值哪来的"的第 N 次复现——而且这次连红都是我自己造的。

### 四、影子表不建

上游用 `bootstrapIncludes: WeakMap<Context, Entry>` 记住那条 entry，因为 HMR 要"从上下文把它取回来"。
本仓不建这张表：`MountAsync` 的**返回值**就是它，调用方拿着往下传（`AuditAsync` 的
`bootstrapInclude` 参数就是这么来的）。

理由不是"省事"：多一份影子表就多一个会不同步的地方；而"以 `Context` 为键反查"在 C# 里还要先
回答"键是可释放对象怎么办"（`ConditionalWeakTable` 能答，但那是给**确实**需要反查的场景）。
等 HMR 那一片真需要反查时再建，那时才知道它该键什么。

### 五、`config.path`：上游 file URL，本仓绝对路径（`C203`）

上游把 `pathToFileURL(absoluteConfigPath).href` 塞进 `Include.Config.path`；本仓塞
`Path.GetFullPath(...)`。`EntryFileTreeOptions.Path` 的主支本来就是路径（配置里手写的相对路径
也走这一支），`ResolveFileName` 两种形态都收、落到 `FileName` 之后完全相同——所以这个差只在
"谁去读 `config.path`"的地方可见（HMR 那一页）。

但那句 `pathToFileURL` 顺手做了**归一化**，这一半不能丢：这个值参与"HMR 时配置变了没有"的比对，
两次启动写进去的字符串形态不同（`./a/../b.yml` 与 `E:\b.yml`）会让它每次都判"变了"。
所以 `Build` 里先 `GetFullPath`，判据是 `NormalizesTheConfigPath`（M5 红）。

### 六、判据与变异（19 条，全红）

| 变异 | 打的是 | 命中的判据 |
|---|---|---|
| M1 | 根行的 id 不钉死 | `PinsTheRootIncludeIdAndPluginName` |
| M2 | 插件名换成 `include` | 同上 |
| M3 | 空补丁也带 `patches` 键（空表而非缺席） | `LeavesThePatchesKeyAbsentWhenThereIsNothingToPatch` |
| M5 | `config.path` 不归一 | `NormalizesTheConfigPath` |
| M6 | `config.path` 写成 file URL | 同上（`C203` 的形态由它钉住） |
| M7 | baseUrl 用配置文件本身 | `ComputesTheSameBaseUrlTheTreeUsesForItself` |
| M8 | baseUrl 去掉尾分隔符 | `EndsTheBaseUrlAtTheConfigDirectory` |
| M9 / M10 | 相对名 / `cordis:` 名也走宿主 | `SendsRelativeAndBuiltinNamesToTheTreesOwnTable` |
| M11 / M12 | 绝对路径走树自己 / 前缀大小写不敏感 | `SendsBareAndAbsoluteNamesToTheHostSource` |
| M13 | 不注册 `cordis:group` | `RegistersBothBuiltinsBeforeCreatingTheRow` |
| M14 | include 的注册顶到 `group` 这个名字上 | 同上（`create` 直接 `PluginNotFound`） |
| M15 | 建树时先问上下文要 `loader`（忽略传入的源） | `HandsTheHostSourceToEveryIncludeRow` |
| M16 | 没有宿主源也装装饰器 | `LeavesTheRootIncludeOnItsOwnTableWithoutAHostSource` |
| M17 | 算好的补丁层不进根 include | `AppliesThePreparedPatchLayersToTheRootInclude` |
| M18 | 插件表不可写也放行（顶一张临时表） | `RejectsAPluginSourceItCannotRegisterInto` |
| M19 | `MountAsync` 恒返回 `null` | `RegistersBothBuiltinsBeforeCreatingTheRow` 等四条 |
| M20 | 装饰器的 ambient 与 host 颠倒 | `HandsTheHostSourceToEveryIncludeRow` |

两条**跑出绿、已删**，原因不同，都值得记：

- **M4「`patches` 复制一份」**（`prepared` → `[.. prepared]`）跑绿，而且根因在我自己的判据上：
  复制的是**列表**、元素引用不变，`Assert.Same(layer, Assert.Single(options.Patches!))` 于是照样过。
  那条断言旁边还写着"不是复制一份"——**注释在说一件判据没在判的事**。而"复制"本身也不可观测
  （`EntryFileTree` 只读它，两种写法行为一样）⇒ 变异删掉，判据改成"层数与原样"。
- **「`parentUrl` 传路径而不是 baseUrl」**没有判据读得到：`Profile` 为空时
  `PrepareProfilePatches` 原样返回补丁、根本不看 `parentUrl`；`Profile` 非空时又要补丁里有相对
  模块名才可能产生可观测输出。真风险（准入判的目录与实际加载的目录分叉）改由
  `ComputesTheSameBaseUrlTheTreeUsesForItself` 从另一侧面承担——它钉住"`RootInclude.BaseUrl`
  与树自己算的是同一个值"，而 `MountAsync` 只从这一个函数取 `parentUrl`。

一条**顺序契约没有判据，因为它在 C# 里写不出来**：上游"准入必须在根 include import 任何东西
之前"是一条时间顺序，本仓 `prepared` 是 `Build(...)` 的入参 ⇒ "先 create 再 prepare" 编译不过。
这不算偷懒，是**判据读不到东西**（同 §152 M22 那一类）。真正要守的那半仍然守住了：
两个内置插件必须在 `create` 之前注册（M13 / M14）。

### 七、数字（实测，逐工程串行）

| 工程 | 之前 | 现在 | 差 |
|---|---|---|---|
| `Dsh.Boot.AppBoot.Tests` | 193 | **211** | ＋18（6 条形状 ＋ 2 条 `[Theory]` 的 7 行 ＋ 5 条真装配） |

**全仓**：30 个测试工程 / **4,394 总计（4,392 通过 / 2 跳过）/ 0 失败**，
逐工程串行跑，其余 29 个工程条数与 `11-test-baseline.md` 第 30 次**逐位一致**。

⚠️ 这一轮串行里**新出现一个挂住的**：`Dsh.Boot.Cmdline.Tests` 跑满 **901 秒**（`timeout 900` 到点、
没有汇总行），单独重跑 **26 通过 / 4 秒**，连跑三遍都是 **26 / 4 秒**。它不在
`Llm` / `Session` / `Loader` 那三个的老名单里——**名单是人记的，家族不是**。合计行里的 4,392
＝ 逐工程 4,366 ＋ 这一个的 26。

### 八、下一步

`boot` 的装配面只剩三块：`StartupError.startup` 那一页（`C202`——它在拆树之后才挂，要真
dispose 一棵树）、`runProfile` 的五个具名依赖、`dump-config-schema`（等 `generateConfigSchema`）。
`mountRootInclude` 接上之后，`AuditAsync` 的 `bootstrapInclude` 参数第一次有调用方传，
`installFailLoud` 缺的那条 `it` 仍然卡在 `C196`（本仓没有"进程拒绝检查点"这一层）。

## §154 出站代理策略：343 行里的两半，和一条"分不开就别假装分开"的边界

### 一、开工前先数：一个包，两个依赖面

`packages/util/http-proxy/src/` 下只有两个文件。**按文件数**会得出"整包一起做"；**按 import 数**
会得出"做不了，它要 undici"。按**函数**数是两件可以分开交付的东西：

- `policy.ts`（343 行，10 个函数）里**没有一个 import `undici`**——上游是特意这么写的，注释写明
  理由：`dsh-web-fetch-http` 在浏览器 worker 运行时里求值这个模块，那里没有 Node 传输。
- `install.ts`（315 行）整份的存在就是为了 `setGlobalDispatcher(new EnvHttpProxyAgent(...))`。

于是这一片交付 `policy.ts`，落成新工程 `Dsh.Http.Proxy`（零依赖，`InternalsVisibleTo` 只为了让
`SplitHostPort` 那条形状判据够得着）；`install.ts` 登记 `C208` gap，理由写在 csproj 注释里：
`setGlobalDispatcher` / `Agent` 覆盖 / `EnvHttpProxyAgent` 这一整套机制在 .NET 里没有对应物——
本仓的 HTTP 客户端是 `HttpMessageHandler`——要让那一半落地得先设计接缝，不在这里假装。

十个函数一个不多一个不少：`readEnv`、`acceptProxyUrl`、`isSupportedProxyUrl`、`resolveScheme`、
`withLoopback`、`splitHostPort`、`isLoopbackHost`、`bypassesProxy`、`resolveProxyPolicy`、
`proxyForUrl`。两条常量表（`POLICY_ENV_NAMES` / `PROXY_ENV_NAMES`）＋ 两条策略常量
（`LOOPBACK_NO_PROXY` / `DIRECT_POLICY`）作为 `static` 属性照搬。

### 二、两半必须真的分开，理由是上游自己写的

上游注释原话：装上去的 dispatcher 与 `dsh-web-fetch-http` 都问**同一个**判定，于是一个 URL 不会
一边被钉在解析出的地址上、另一边又被隧道出去。**两份匹配器就是两个会分叉的答案。**

本仓跟着这条约束，`Dsh.Http.Proxy` 里只有"判定"、没有"安装"：`ProxyForUrl` 是唯一出口，
`ResolveProxyPolicy` 只产出一份 `ProxyPolicy` 数据。将来接 `HttpMessageHandler` 时也必须回来调这两个
函数，而不是在 handler 里照着环境变量再写一遍——那正是上游点名的那个分叉。

### 三、`URL` 与 `URI` 的三处语义差（`C207`）

1. **scheme 带不带冒号。** 上游 `parsed.protocol` 是 `'http:'`，`SUPPORTED_PROTOCOLS` 里就写带冒号的；
   `Uri.Scheme` 是去掉冒号的小写，本仓集合里写 `"http"` / `"https"`。写错的症状很安静：**每一个**
   代理 URL 都落进"不支持 scheme"那一支，而诊断会说
   `uses the unsupported http:// scheme`——同一句话里 URL 和 scheme 都写着 `http`，看不出是多了个冒号。
2. **`URL.port` 是空串，`Uri.Port` 是 `-1`。** `bypassesProxy` 要算"有效端口"：
   `url.port !== '' ? url.port : url.protocol === 'https:' ? '443' : '80'`。`Uri.Port` 对**不认识的
   scheme**（`ws:`）给 `-1`、同时 `IsDefaultPort` 为真，两者都不能直接当端口用 ⇒ 手写 `PortOf`，
   按 `IsDefaultPort || Port < 0` 判，再按 `https` / 其它给 443 / 80。判错的症状是一条带端口的
   绕过条目在两条路上得出相反结论，而两边都"看起来在正常工作"。
3. **`URL.parse` 与 `Uri.TryCreate` 在畸形输入上不完全重合。** `URL.parse('host:port')` 成功——
   它把这个字符串读成 scheme `host:`，随后被支持集拒掉；`Uri.TryCreate` 直接失败。两条路都落到
   "rejected ＋ invalid 诊断"，**行为一致、只有消息文本可能不同**（前者的消息里会带 `host://`）。
   所以这一条登记为载体差而不是缺陷：没有判据读得到它，也不该有——除非哪天要逐字对齐诊断文案。

（`URL.parse('not a url')` 与 `Uri.TryCreate` 同结论：null / false。这一条不需要差异号。）

### 四、"被拒"与"空缺"必须分开

`ProxyCandidate` 是三个 `kind`（accepted / rejected / absent），不是一个 `string?`。理由上游写了，
值得再抄一遍：**用户为那个 scheme 指名了一个代理、而这个包不认它；此时退回另一个 scheme 的代理
会把请求送到他从没要求过的地方，而诊断还在说"它直连了"。**

`ResolveScheme` 因此有两道早退：accepted 直接给值，rejected 直接给 `null`，只有 absent 才走
`fallbacks`。`httpsProxy = ResolveScheme(envHttps, allValue, httpProxy)` —— HTTPS 最后才退到 HTTP
代理，但**绝不越过**"用户为 HTTPS 指名了、本包拒了"这一格。

两条判据守着它：`KeepsASchemeDirectWhenItsOwnValueWasRefused`（SOCKS 被拒，`ALL_PROXY` 还在）、
`KeepsASchemeDirectWhenItsOwnValueWasMalformedPastAllProxyToo`（畸形值被拒，`ALL_PROXY` 还在）。

### 五、环回是独立于绕过列表的一条规则

`ProxyForUrl` 的顺序是**先按 scheme 取代理 → 再看环回 → 最后看绕过列表**。环回在绕过列表之前，
所以用户写了一份不含环回的 `NO_PROXY` 并不能让本机流量走上代理。

`IsLoopbackHost` 单独成一条函数，而不是靠 `LOOPBACK_NO_PROXY` 那四个字面条目去匹配：只匹配字面
条目会漏掉 `127.0.0.2`、整个 `127.0.0.0/8`、`.localhost` 后缀、以及 IPv4 映射的两种写法
（`::ffff:127.0.0.1` 与 `::ffff:7f00:1` 是同一个地址）。整个 8 位段用一条生成式正则
（`OCTET` 三份），否则 `127.999.1.1` 会被读成环回。

⚠️ `LOOPBACK_NO_PROXY` 里 `::1` 与 `[::1]` **两个都要列**，理由与"本仓的匹配器不犯这个错"并不冲突：
拼出来的字符串要交给**下游**的匹配器（`install.ts` 那一半、undici），而它把裸 `::1` 读成
host `:` port `1`。本仓自己的 `SplitHostPort` 恰好一个冒号才切，所以两条路都在，两个写法都得留。

### 六、判据与变异（19 条，全红）

上游 `policy.spec.ts` 的 31 个 `it`（含 `.each` 语料共 **56 次执行**）全部对上，
另加 `matcher-parity.spec.ts` 那 9 行绕过语料并成一条 `[Theory]`。本仓 `ProxyResolverTests` **62 条**：

| 面 | 条数 | 说明 |
|---|---|---|
| 环回判定 | 10 ＋ 5 ＋ 2 | 环回 10 行、非本机 5 行、越界八位组与映射写法各 1 |
| 策略解析 | 13 | 无代理 / 两 scheme / 大小写折叠 / 空白算未设 / 只设 https / ALL_PROXY / 盖过 ALL_PROXY / https 退回 / `*` 原样 / 环回去重 / 两条"被拒不兜底" / 三条诊断 |
| 绕过列表 | 14 ＋ 5 ＋ 1 | 语料 14 行、IPv6 三条 ＋ CIDR ＋ 空条目、`SplitHostPort` 形状 |
| `ProxyForUrl` | 6 | 两个 scheme、被绕过的、环回、非 http scheme、直连策略 |
| 与文档词汇表一致 | 9 | `matcher-parity` 的语料 |

19 条变异全部红（`mutate_httpproxy.py`，`M14` 编号跳过，因为那条在写脚本时就被自己否掉了）：

| # | 变异 | 红的用例 |
|---|---|---|
| M1 | `ReadEnv` 只读小写 | `FoldsTheNamesWhenTheEnvironmentDoes` 等三条 |
| M2 | `ReadEnv` 把空白当成给了 | `TreatsABlankLowercaseValueAsUnset` |
| M3 | 不拒 SOCKS | `ReportsASocksProxyInsteadOfSilentlyIgnoringIt` |
| M4 | 支持集判反 | 同上 ＋ `RoutesEachSchemeThroughItsOwnProxy` 等 |
| M5 | 被拒的格子也走兜底 | 两条 `KeepsASchemeDirect…` |
| M6 | HTTPS 不退回 HTTP 代理 | `FallsHttpsBackToTheHttpProxyLast` |
| M7 | `ALL_PROXY` 不接受 | `BacksBothSchemesWithAllProxy` 等 |
| M8 | 绕过列表里的 `*` 不被原样保留 | `KeepsABypassListOfEveryHostUnchanged` |
| M9 | 环回条目不去重 | `DoesNotRepeatALoopbackEntryTheUserAlreadyListed` |
| M10 | 绕过条目上的端口不判 | `DecidesWhetherABypassListExemptsAUrl` |
| M11 | 不剥前导点 | 同上 ＋ `AgreesWithTheDocumentedBypassVocabulary` |
| M12 | 不认子域 | `DecidesWhetherABypassListExemptsAUrl` |
| M13 | 语料里的 `*` 条目不被认 | 同上 ＋ 词汇表那条 |
| M15 | `127` 前缀也算环回 | `RejectsAnOutOfRangeOctetInsteadOfReadingItAsLoopback` |
| M16 | `0.0.0.0` 不算本机 | `NeverRoutesALoopbackHostThroughAProxy` |
| M17 | IPv4 映射的十六进制写法不算本机 | `ReadsAnIpv4MappedAddressInEitherSpelling` |
| M18 | `.localhost` 后缀不算本机 | `NeverRoutesALoopbackHostThroughAProxy` |
| M19 | `ProxyForUrl` 不看环回 | 同上 |
| M20 | scheme 取错字段 | `RoutesEachSchemeThroughItsOwnProxy` 等三条 |

这一片**没有假绿要解释**：62 条判据是随实现一起写的、一次全绿，19 条变异一次全红。
唯一值得记的是 `M14` 被删在写脚本之前：原打算把 `PortOf` 换回裸 `Uri.Port`，但
`Uri.Port` 对 `http://host:8080` 给的就是 `8080`，只有"不认识的 scheme"才暴露——而
`bypassesProxy` 在 `ws:` 上根本没有入口（`ProxyForUrl` 只收 http/https）。要让它红就得造一条
只经过 `bypassesProxy` 的 `ws:` 用例，那是**给实现细节写判据**，不是给行为写。删掉。

### 七、数字（实测，逐工程串行）

| 工程 | 之前 | 现在 | 差 |
|---|---|---|---|
| `Dsh.Http.Proxy.Tests` | —（新工程） | **62** | ＋62 |

**全仓**：31 个测试工程 / **4,456 总计（4,454 通过 / 2 跳过）/ 0 失败**，
逐工程串行跑，其余 30 个工程条数与 `11-test-baseline.md` 第 31 次**逐位一致**。

### 八、下一步

`http-proxy` 的另一半（`install.ts`）卡在 `C208`：它要的是"把一份 `ProxyPolicy` 接到
`HttpMessageHandler` 上"，而本仓还没有那个接缝。接缝一旦定下来，这一半的正确做法是**回来调
`ProxyForUrl`**，不是照环境变量再写一遍（见第二节）。

除此之外还在队里的：`runProfile` 剩下的四个具名依赖、`config-schema`（24 个函数 / 35 次执行，
两处依赖 `ajv` / `regexpp`）、`StartupError.startup`（`C202`）、`dump-config-schema`。

## 附：测试工程规约（从仓外 MEMORY.md 迁入，§154）

- 测试支撑库**不能用 `xunit.v3`**（要求工程是 Exe）→ 引 `xunit.v3.extensibility.core` ＋ `xunit.v3.assert`；`Dsh.TestSupport` 零 ProjectReference。
- ⚠️ 新工程自己写 `GlobalUsings.cs`；`Assert.Equal(string,string,string)` 被 `IEnumerable<char>` 抢走 ⇒ 用 `Assert.True(x==y,msg)`；`TheoryData<…>` 不能按索引访问；csproj 的 XML 注释不能含 `--`；`Dsh.slnx` 手工插两处；改 `Console.SetError` 的用例不许并行；`Assert.SkipUnless` 不存在；`[Overlay(yaml)]` 会变成"列表的列表"。
- 形状事实（其余靠 grep）：`YamlConfig` 整数是 **long**；`SessionJsonObject` 用 `With`（无 `Set`）；`SessionJsonNumber.Value` 是 **double**；`V4.Row` 不排 seq（要 `V4.Timed`）；`user/message` 必须带 `surfaceOp:append`；冲突在 `Finish()` 才判。
- `InternalsVisibleTo`：`Dsh.Ai`/`Dsh.Cmdline`/`Dsh.Boot.AppBoot` → 各自 `.Tests`；`Dsh.Session` 的 internal 由 `Dsh.Session.Tests` 测；⚠️ **跨产品工程**也有一条：`Dsh.Config` → `Dsh.Boot.AppBoot`；§154 又加一条 `Dsh.Http.Proxy` → `Dsh.Http.Proxy.Tests`（为 `SplitHostPort` 的形状判据）。

## §155 `install.ts` 的另一半：一条被我数错五片的边界，和三个搬得动的函数

### 一、`C208` 当初登记成"整份 gap"，是我又数错了

§154 收尾时写着「`install.ts` 315 行整份为了 `setGlobalDispatcher`，在 .NET 没有对应物」。那句话
**把一个函数的问题记成了整个文件的问题**——和 §151 那条「`Dsh.Loader` 只到补丁合成为止」是同一个
毛病（教训 16：写"缺"的时候要写到符号）。

`install.ts` 有九个函数：

| 函数 | 依赖 | 本仓 |
|---|---|---|
| `proxyRouteFor` | 模块级 `active` / `installed` ＋ `Dispatcher` | → `PolicyWebProxy`（`C209`） |
| `applyPolicyEnv` / `snapshotProxyEnv` / `writeProxyEnv` | 写 `process.env` | 不做（`C210`） |
| `createPolicyDispatcher` | undici `Agent` / `Pool` / `ProxyAgent` 工厂 | → `PolicyWebProxy`（同一个载体差） |
| `installGlobalProxy` | 全局 dispatcher 的挂载/恢复/关闭 | **真 gap**（`C208` 收窄到这一层） |
| `proxyEnvironmentForChild` | 模块级状态（读） | → `ChildEnvironment`（纯函数） |
| `installProxyFromEnvironment` | 解析 ＋ 报告 ＋ 安装 | 前两步在 B4.19，安装那步归 `C208` |
| `clearedProxyEnv` | 无 | → `ChildEnvironment`（纯数据） |

按**文件**数是"整份做不了"，按**函数**数是"三个搬得动、三个不做、一个真 gap"。

### 二、`proxyRouteFor` 的对应物是 `IWebProxy`

上游要一个"按 origin 造连接"的 `Agent` 工厂；.NET 的 `SocketsHttpHandler` 直接问
`IWebProxy.GetProxy(uri)`，而且**每次请求问一次**——天生 per-origin，不需要工厂。所以
`createPolicyDispatcher` 与 `proxyRouteFor` 两件事在 .NET 合成一个类：`PolicyWebProxy`，
两个方法各调一次 `ProxyResolver.ProxyForUrl`。

**它必须显式装上去，这一点与上游同构、但后果更重。** 上游说得很清楚：装上去的 dispatcher 与
`dsh-web-fetch-http` 问同一个判定，所以一个 URL 不会一边被钉在解析出的地址上、另一边又被隧道出去。
本仓的版本是：**不装 `PolicyWebProxy` 不等于"没有代理"**——`HttpClient` 会退回
`HttpClient.DefaultProxy`，而它自己读一遍环境变量（不认 `ALL_PROXY`，`NO_PROXY` 的分隔符与
IPv4 段规则也不一样）。那正是"两份匹配器"的病，只不过这一次第二份是 BCL 自带、用户看不见。
所以这条写进了 csproj 注释与类注释两处。

两处细节值得记：

- **直连时 `GetProxy` 返回 `null` 而不是 `destination`。** `WebProxy` 的约定是"绕过了就把目标原样
  返回"，但 `SocketsHttpHandler` 的调用顺序是先问 `IsBypassed`、绕过就不再看 `GetProxy`；
  单独调 `GetProxy` 拿到 `null` 也表示直连。两种读法都通，而 `null` 不会让一个直连地址被误当成
  代理端点。
- **凭据是载体差。** 上游 `ProxyAgent({ uri })` 从 URI 里取 userinfo；.NET 的 handler 只认
  `PolicyWebProxy.Credentials`，默认 `null`（匿名）。判据两侧都断：默认是 null，而 userinfo 仍留在
  返回的 URI 上（调用方要看得到它才好决定）。

### 三、"写回进程环境"这一半不做（`C210`）

上游在安装时把规范化后的策略写进 `process.env`（两种大小写都写），处置时按一份"写之前"的快照
恢复；嵌套安装时只有最外层记"用户原本写了什么"。它的消费者是 `node:http` 的 `proxyEnv` 与每一个
spawn 出来的子进程。

本仓三个理由都不成立那条前提：所有环境读走**只读**的 `IEnvironment`；进程内没有第二个读环境变量的
HTTP 栈（`HttpClient` 由调用方拥有，用的是我们给的 `PolicyWebProxy`）；写回真实环境会让
`FakeEnvironment` 的隔离失效——而那个隔离是 `IEnvironment` 存在的全部理由。

三条判据随它一起消失（`publishes the policy through the proxy environment`、`the published
environment`、`the environment while a direct policy is layered over a proxied one`，共 4 次执行）。
其中一条的**知识点**值得留在库里：`writeProxyEnv` 必须在写任何一个名字之前先拍快照，因为
Windows 折叠大小写——写完小写再读大写，读回来的是刚写进去的值，于是"恢复"会把策略恢复回去。

### 四、`NODE_USE_ENV_PROXY` 没有读者（`C211`）

上游给它写 `1`，让 Node 22.21+/24+ 在读变量之前先解析 `HTTP_PROXY`/`HTTPS_PROXY`；如果这两个名字
里有一个是本包拒收的值（SOCKS、`ftp:`、畸形），就把这个标志位撤掉——否则子进程 Node 会在跑程序
之前退出（上游那条 `it.each` 是**实测**的：真 spawn 一个 Node 看它起没起来）。

本仓不 spawn Node（`IProcessRunner` 的消费者是非 Node 程序或测试脚本），所以这个键没有读者。
判据是"这个键根本不出现"，不是"它的值为空"——空值会让后来者以为这里只是填了空。

### 五、"删除"这件事需要一个接缝（`C212`）

`clearedProxyEnv()` 返回 `{ 名字: undefined }`，spawn 时 `undefined` 表示"把这个继承来的变量删掉"。
本仓的 `ProcessRequest.Environment` 原来是 `IReadOnlyDictionary<string, string>`——**没有"删除"这一位**。
而"设成空串"与"让它不存在"对 curl / git 不是一回事：空值的 `HTTP_PROXY` 会被当成"代理配成了空"。

修法不是加一张"要删哪些名字"的表，而是把值放宽到 `string?`——`ProcessStartInfo.Environment`
本身就用 `null` 表达删除。`SystemProcessRunner` 里因此**不能写分支**：索引器赋值 `null` 就是删除，
写一个 `if (value is null) Remove(...) else ...` 反而会在某天把删除悄悄变成设空。

⚠️ 真进程判据有两条坑，都是我自己踩的：

1. **观测方式不能是 `echo [%X%]`。** cmd 对**未定义**变量的行为是把 `%X%` 原样留着，对**空串**
   才展开成空——两种结果确实不同，但读输出的人会以为"那个名字没传进去"。改用
   `if defined X`，直接问"它在不在"。
2. **不能拿"空串"当第二个对照。** Windows 上 `SetEnvironmentVariable(name, "")` 本身就等于删除，
   所以空串在这条路径上与 `null` 不可区分——判它等于判平台，不是判我们的实现。"空串≠删除"这条
   语义由 `ChildEnvironment` 的值域表达，不靠真进程判据。

### 六、判据与变异（15 条全红）

上游 `install.spec.ts` 24 次执行按 **`it` 归属**分成三块，本仓对上第三块：

| 上游 | 次 | 本仓 |
|---|---|---|
| 装到全局 dispatcher 上、真 `fetch` 走一遍 | 9 | **做不了**（`C208`） |
| 写回 / 恢复 `process.env` | 4 | **不做**（`C210`） |
| `proxyRouteFor` | 3 | `PolicyWebProxyTests` 15 次（9 条 `[Fact]` ＋ 1 条 `[Theory]` 的 6 行） |
| `proxyEnvironmentForChild` | 4 ＋ `it.each` 3 行 | `ChildEnvironmentTests` 7 条 |
| `clearedProxyEnv` | 1 | 同上 1 条 |
| （新增接缝） | — | `Dsh.Cordis.Tests` 1 条真进程判据（`C212`） |

15 条变异全部红（`mutate_proxysurface.py`，跨两个源文件）：

| # | 变异 | 红的用例 |
|---|---|---|
| M1 | `GetProxy` 直连时返回 `destination` | `IsDirectForABypassedUrl` |
| M2 | `GetProxy` 不看判定，直接取策略里的代理 | `NeverBorrowsTheOtherSchemesProxy` |
| M3 | `IsBypassed` 恒 false | `IsDirectForABypassedUrl` |
| M4 | `IsBypassed` 恒 true | `AgreesWithItselfOnWhetherAUrlIsProxied` |
| M5 | `IsBypassed` 只看绕过列表（漏掉环回） | `IsDirectForALoopbackUrlUnderAPolicyThatProxiesEverything` |
| M6 | `Credentials` 默认给系统凭据 | `LeavesCredentialsUnsetWhileKeepingTheUserInfoOnTheUri` |
| M8 | `named` 恒 false | `HandsTheChildTheUsersOwnValue…` 等两条 |
| M9 | `named` 恒 true | `FillsASchemeTheUserNamedInNeitherCasing` |
| M10 | `noProxy` 也按"用户命名过"算 | `HandsTheChildTheUsersOwnValue…` |
| M11 | 未命名的大小写写成空串 | `RemovesTheCasingTheUserDidNotName…` |
| M12 | 不判 `Source == None` | `AddsNothingWhenThePolicyProxiesNothing` |
| M13 | `Resolved` 的 `noProxy` 取错格 | 两条 |
| M14 | `ClearedProxyEnv` 只覆盖 6 个策略名 | `ClearedProxyEnvNamesEveryProxyVariableForRemoval` |
| M15 | `ClearedProxyEnv` 的值给空串 | 同上 |
| M16 | 多写一个 `NODE_USE_ENV_PROXY` | `WritesNoNodeOnlyFlag` |

一条**跑绿、已删**：`M7 GetProxy 不拒空目标`（去掉 `ArgumentNullException.ThrowIfNull(destination)`）。
`ProxyResolver.ProxyForUrl` 自己第一句就是 `ThrowIfNull(url)`，所以外层删掉之后
`RejectsAMissingDestination` 照样过——**这道闸门被另一道兜底了**。行为不变 ⇒ 没有判据读得到那一行。
外层检查留着（公开方法显式拒绝 null 是意图），但不拿它当变异。

三处**我自己写错**的判据（都在跑红之后才发现，值得记）：

1. `HandsBothCasingsTheSameValueWhenTheSnapshotFolds` 第一版用 `https_proxy = socks` 造策略，
   而 SOCKS 会被拒 ⇒ 策略其实是 `Direct` ⇒ 返回空表、取键抛 `KeyNotFoundException`。**"被拒的值
   不能拿来造非空策略"**。
2. `ClearedProxyEnv` 的期望值我按上游 `PROXY_ENV_NAMES` 的顺序写，而判据是排序后比较 ⇒ 红。
3. 改成序数序之后**又红了一次**：`HTTPS_PROXY` 在 `HTTP_PROXY` **之前**（`'S'`0x53 < `'_'`0x5F），
   但小写 `http_proxy` 在 `https_proxy` **之前**（`'_'`0x5F < `'s'`0x73）——**同一个分隔符夹在
   大写与小写字母之间，两半方向相反**。这条已经写进用例注释，下次不用再错一遍。

### 七、数字（实测，逐工程串行）

| 工程 | 之前 | 现在 | 差 |
|---|---|---|---|
| `Dsh.Http.Proxy.Tests` | 62 | **86** | ＋24（`PolicyWebProxy` 15 次 ＋ `ChildEnvironment` 9 条） |
| `Dsh.Cordis.Tests` | 54 | **55** | ＋1（`ProcessRequest.Environment` 的删除语义，真进程） |

**全仓**：31 个测试工程 / **4,481 总计（4,479 通过 / 2 跳过）/ 0 失败**，
逐工程串行跑，其余 29 个工程条数与 `11-test-baseline.md` 第 32 次**逐位一致**
（`Boot.Cmdline` 这一轮 26 / 192 ms）。

### 八、下一步

`http-proxy` 到此只剩 `C208` 那一层（进程级安装），它需要一个调用方先决定"handler 在哪里造"——
在那之前本仓能给的已经是全部：判定（`ProxyResolver`）、路由（`PolicyWebProxy`）、
子进程环境（`ChildEnvironment`）。

`apps/cli` 接线的后半仍在队里：`runProfile` 按**函数**数还缺四个具名依赖
（`boot` / `PluginPackages` / `LaunchEnvironment` / `installProxyFromEnvironment` 的调用点——
最后一个现在有东西可装了，但装的落点还是 `C208`）、`StartupError.startup`（`C202`）、
`dump-config-schema`（等 `generateConfigSchema`）。

## §156 `boot` 那一行：一个新工程的理由，和一条让二十条判据一起假绿的投影

### 一、为什么必须新开一个工程

`boot` 的**第一行**是 `const ctx = new Context()`，最后一行是 `await auditStartupEntries(ctx, …)`——
一个位置同时要认 Cordis 与 AppBoot。而 `Dsh.Boot.AppBoot` 的 csproj 上明写着"不引 Cordis"
（`C199`/`C201` 两条差异的来源），`Dsh.Cli` 也不引，于是这个函数**在本仓无处可放**。
新工程 `Dsh.Boot.Host`（命名空间同名，入口 `Boot.RunAsync`，不叫 `Boot.Boot`）：

```
Dsh.Boot.Host  →  Cordis / Boot.AppBoot / Loader / HomePaths / Config / Infra
```

依赖方向单向，反过来一个都不许——这条写在 csproj 头注里，因为它是这个工程存在的**唯一**
理由；哪天有人把 Cordis 从 `AppBoot` 的引用里摘掉、再把这个工程并回去，那条注释就是判据。

`BootOptions` 十一项，其中四项上游没有：`Files` / `Clock` / `Plugins` / `HostPlugins`。
上游在这个函数里直接用 Node 的 `fs`、`Date` 与动态 `import()`，本仓这三样都是接缝。
**这不是"设计得更好"，是同一个行为在两种语言里的最少依赖集不同**——判据只能打在
"给了这份文件内容，它怎么走"上。

`Plugins` 收的是 `PluginTable` 而不是 `IPluginSource`：`RootInclude.MountAsync` 要往表里
注册两个内置插件（`cordis:include` / `cordis:group`），传只读源进去会运行期抛
`root include requires a writable plugin table`——那是一个**编译期就该拦住**的错（`C205`）。

### 二、26 次上游执行 → 21 次，五条在语言层面写不出来

`describe('boot')` 是 **17 个 `it` 声明 / 26 次执行**（14 条普通 `it` ＋ 三条 `it.each`：
3 ＋ 7 ＋ 2）。⚠️ 上一轮我在笔记里记的是"14 个"——那只是普通 `it` 的个数，
**又是"数错上游条数"这个复发毛病**，靠 `awk` 把两条 `it.each` 的数据源数出来才纠正。

| 上游 | 次 | 本仓 |
|---|---|---|
| retains import errors and inactive-entry metadata after disposing the startup tree | 1 | `RetainsImportErrors…` |
| retains warnings and errors from asynchronous failed-startup cleanup | 1 | `RetainsWarnings…`（两侧都断：告警与错误） |
| stops collecting startup diagnostics after a successful boot | 1 | `StopsCollecting…`（读 `SinkCount`） |
| boots a leaf config through the real Loader and settles the tree | 1 | `BootsALeafConfig…` |
| **can resolve bare plugins from the harness when the config project shadows their package name** | 1 | `ResolvesBarePluginNamesFromTheHost…`（**第一轮漏了**，见下） |
| runs host preparation before the Loader tree mounts | 1 | `RunsHostPreparationBefore…`（两侧：loader 已在、条目还空） |
| exposes dshHomePath to Loader config expressions | 1 | `ProvidesTheDshHomePath…`（不求值表达式，见 ④） |
| returns instead of asserting over a tree a surface disposed mid-startup | 1 | `ReturnsInsteadOfAsserting…`（造法见 §八） |
| returns when disposal completes before root entry creation returns | 1 | **搬不了**：要 `vi.spyOn(ctx.loader, 'create')`，而 `EntryTree.CreateAsync` 不是 virtual |
| keeps successful entries and warns about optional import, config, disabled, sync apply, async apply, and dependency failures | 1 | `KeepsSuccessfulEntries…` |
| `it.each` rejects a %s root configuration | 3 | `RejectsARootConfigurationThatCannotBeRead` 3 行 |
| `it.each` disposes startup after a required %s failure | 7 | `DisposesStartupAfterARequiredEntryFailure` **6 行**（`config expression` 那行搬不了，`C047`） |
| disposes successful entries and rejects when a required entry fails | 1 | `DisposesSuccessfulEntries…` |
| falls back to the deepest cause message when its stack was erased | 1 | `FallsBackToTheDeepestCauseMessage…` |
| reports a non-Error rejection from host preparation | 1 | **搬不了**：`throw` 只接 `Exception`，而 `Prepare` 的签名是 `Func<Context, Task>` |
| `it.each` rejects and disposes when an error cause is cyclic | 2 | **搬不了**：`InnerException` 构造时定格，环不可表达 |
| expands a stackless aggregate at the deepest activation cause | 1 | `ExpandsAStacklessAggregate…` |

21 ＋ 10 条自有 = **31 次执行**。差额 5 次＝三条"搬不了"（`CreateAsync` 非 virtual、
`throw` 只接异常、异常链造不出环＝1＋1＋2 次）＋ 七行 `it.each` 里的 `config expression`
那一行（`C047`）。逐条理由写在 `Dsh.Boot.Host.Tests.csproj` 的头注里。

⚠️ **`can resolve bare plugins from the harness…` 这一条我第一轮没移植、也没登记。**
它是 `boot` 第五个参数（`bareModuleBaseUrl` → `HostPlugins`）唯一的直接判据，也是
`HostResolvedPlugins`（§153）唯一的调用方判据——漏掉它，那条接缝在 `boot` 这一层等于没判过。
发现方式是**把 17 个 `it` 逐个往本仓对**（不是"看着差不多"）：26 次执行对到 21 次，
差额 5 次里有 4 次已经有书面理由，剩下那 1 次就是它。

事后补的那条判据**两侧都断**：给了宿主源 ⇒ 裸名由宿主回答、配置项目里那份同名插件不再加载；
**并且** `.` 开头的相对名仍走配置项目。只判前半句的话，"宿主源把一切都接过去"的实现照样绿
（在宿主表里也注册一份相对名就查得到）。绝对路径那一条判的是 `HostResolvedPlugins` 里最容易抄错
的那句：绝对路径不以 `.` 开头 ⇒ 走宿主。

### 三、`C202` 的另一半：`StartupError.Startup` 在拆树之后挂

上游 `cause.startup = { configurationPath, messages: startupLogs }` 在 `await ctx.fiber.dispose()`
之后；本仓同一位置填 `StartupDiagnostic`（`Dsh.Boot.AppBoot/StartupLogs.cs`）。
两个记录各有一处载体差：

- **`StartupLogRecord` 没有 `name`**（`C213`）。上游的 `name` 是 logger 实例名；本仓的日志服务是
  上下文上的单一实例，没有"这个 logger 叫什么"这一维。凭空造一个常量名字，等于在诊断里多一句
  谁也没设定过的话。
- **栈段是 `message\nstackTrace`**（`C214`）。V8 的 `err.stack` 自带 `Name: message` 头，.NET 的
  `StackTrace` 只有帧；`Render` 因此拼上消息，没栈时退回消息本身（一个从来没被 `throw` 过的异常
  在 C# 里 `StackTrace` 就是 `null`——上游要显式 `delete error.stack` 才拿得到的状态）。

⚠️ **`catch` 里那个顺序（先拆、再挂）在本仓不可观测。** `StartupDiagnostic` 拿的是同一个 `List`
实例（按引用），先挂后挂最后都是同一份内容；上游 `<app-boot>/src/index.ts:1248` 的
`messages: startupLogs` 也是按引用挂的。第一版注释写着"先挂 `Startup` 等于把清理日志切在门外"——
**那句话在两种语言里都不成立**，变异 M5 跑绿就是证据。注释已改成"照上游写，读起来更清楚，
不是契约"，真正把守"清理日志留得住"的是 `finally` 里那次 `removeLogSink()`（M4）。

### 四、一条让二十条判据一起假绿的投影（`C216`）

`AuditAsync(source, binName, warn, bootstrapInclude)` 认"承载根配置的那一行"用的是**引用相等**
（id 不能拿来判：组内子行与顶层行可以撞 id）。第一版的 `TreeAuditSource.AuditEntries()` 每次
`new EntryAudit(entry)`，而 `Boot` 又对 `include` 调了一次 `source.For(entry)` 造**另一个**——
两个投影永远不是同一个对象，于是：

> 根配置读不出来 ⇒ 那一行没被当成必需 ⇒ 降级成"一个可选插件没起来"的告警 ⇒ **启动假装成功**。

三条"根配置读不出来"的判据当场从"成功"变红（它们本来就该红）。修法是给投影器一张
`Dictionary<Entry, EntryAudit>`，`For` 与 `AuditEntries` 都走它。

**为什么 §152 那 20 条判据没抓到。** 它们的夹具是把同一个假条目**既放进源、又当参数传**，
引用自然相同——假源上这个 bug 不可见。所以守它的必须是**真树**判据，落在
`Dsh.Loader.Tests` 的 `GivesTheSameProjectionForTheSameEntryEveryTime`（变异 M23）。

### 五、收集器要活过整棵树：一个观测面与一个真线程安全问题

上游的 `diagnostics` 是**独立 Context、logger 指同一对象**，`finally` 里
`await diagnostics.fiber.dispose()` 把 exporter 一起摘掉。本仓 `Context` 的子实例共享父
`LoggerService`（`Context.cs:62`），而 `AddSink` 返回一个手动移除的 `Action`——**没有
`exporters.size` 那样的观测面**，于是"启动结束后不再收集"这条判据无处可读。
补 `LoggerService.SinkCount` 就是为了这个（M22 判它）。

**另一个是我在十连跑里撞上的生产缺陷：** `StartupLogSink` 往一个 `List<T>` 里 `Add`，而拆树是
**并发**的（每个 fiber 的清理各跑各的，`RollbackAsync` 之类还会从别的线程写日志）。
`List<T>.Add` 不是线程安全的，症状**不是崩溃而是偶尔少一条**：某次失败的启动里少了一句清理告警，
判据就成了偶发红（条数在 30/25/26/27/18 之间跳，`--logger trx` 才留下详情）。加 `Lock` 之后
十连跑稳定 30/30。上游是单线程事件循环，不需要这把锁——**这不是"抄漏了"，是宿主模型的差**。

### 六、`plugin tree failed to load` 在本仓不可达（`C215`）

上游能到那个标签，是因为 `mountRootInclude` 里有**同步**抛出的位置（`import()`）。
本仓三条路都不抛：配置读取发生在条目 fiber 里（→ `StartupError`）、准入拒收是**丢行**、
`AwaitAsync` 吞异常。实测删掉那行赋值**没有任何判据会红** ⇒ 保留结构（忠实上游）、
不开判据、登记成 gap。这是"跑绿 ≠ 被判过"的反面用法：**判不了的东西要写成 gap，不能写成绿**。

### 七、三条"不可观测"，两条改注释、一条换变异

1. **先挂 `Startup` 再拆树**（原 M5，**删**）：按引用挂，顺序不可观测。见 §三。
2. **去掉 `OnlyOnFaulted`**（原 M16，**换**）：此时续体在非 faulted 任务上取 `task.Exception`
   （null），`LoggerService.Error` 会 `ThrowIfNull`，那异常死在一个没人观察的 `ContinueWith` 里；
   .NET 不因未观察的任务异常终止进程，日志也不多一条 ⇒ **两种实现不可区分**。
   换成的 M15 挑的是一个**兄弟枚举成员**（`OnlyOnRanToCompletion`），那一个能红。
3. **提前返回那条守卫**（原 M14，**判据没判住**）：第一版用例只断言
   `Assert.Null(ctx.GetService(Loader.ServiceName, strict: false))`——把守卫删掉改成读局部
   `loader`，服务表照样是空的，断言照样过（实测跑绿）。改成在配置里放**一个必需且会失败的条目**
   之后，两种实现的**返回值**就分开了：越过守卫 ⇒ 审计 ⇒ 抛 `StartupError`；提前返回 ⇒ 拿到上下文。
   所以那个"会失败的必需条目"不是凑数，它是这条判据的另一半。

### 八、`Reflect.Set` 那个造法，和一条被它引出来的真事

"树在启动途中被拆掉"在测试里怎么造？第一版试的是**在 `prepare` 里拆根 fiber**——不能用：
拆掉之后 `boot` 还要在那棵废树上跑 `MountAsync`，留下的任务**永不完成**，于是测试 exe 不退出、
锁住 `bin` 里的 dll，下一次编译直接 `MSB3027`（症状是"条数偏少"＋"文件被锁"）。
改成把那个槽置空（`host.Reflect.Set(host, Loader.ServiceName, null)`，`prepare` 与装载器同 fiber
才不抛），观察上等价、且没有悬挂任务；"真拆树 ⇒ 服务就没了"下沉到 `Dsh.Loader.Tests` 的
`Loader_WhenItsContextIsDisposed_ShouldNoLongerBeInTheServiceTable`。两段合起来才是完整场景。

### 九、判据与变异（23 条全红）

`mutate_boothost.py` 跨**两个**测试工程（每条变异自带"该看哪个工程"，否则 `Loader` 那条投影身份判据永远看不到）。23 条全部红：

| # | 变异 | 红的用例 |
|---|---|---|
| M1 | `stage` 初值直接给"树装载失败" | `LabelsAHostPreparationFailure…` ＋ 两条 `Wrap` 的 |
| M2 | `dshHomePath` 服务名写错 | `ProvidesTheDshHomePath…` |
| M3 | 提供的委托不拼 home | 同上 |
| M4 | `finally` 不摘收集器 | `StopsCollecting…` ＋ `RetainsWarnings…` |
| M5 | `catch` 里不拆树 | `RetainsWarnings…` ＋ `DisposesStartupAfterARequiredEntryFailure` |
| M6 | 不挂 `Startup` 那一页 | `RetainsImportErrors…` ＋ `IgnoresLevels…` ＋ `RetainsWarnings…` |
| M7 | `Startup` 的配置路径写空 | `RetainsImportErrors…` |
| M8 | `Deepest` 不特判聚合 | `ExpandsAStacklessAggregate…` |
| M9 | `Deepest` 不沿 cause 链走 | `FallsBack…` ＋ 另两条 |
| M10 | `Render` 不看 `StackTrace` | `KeepsTheDeepestCauseStack…` |
| M11 | `Wrap` 的 detail 取最深 | `FallsBack…` ＋ `ExpandsAStacklessAggregate…` |
| M12 | 提前返回改判局部变量 | `ReturnsInsteadOfAsserting…` |
| M13 | `RestartObserver` 透传 `next()` 的结果 | `LeavesTheWaterfallAlone` |
| M14 | 把 `OnlyOnFaulted` 挑成 `OnlyOnRanToCompletion` | `ReportsAFaultedRestart…` |
| M15 | `RestartObserver` 不调 `next()` | `LeavesTheWaterfallAlone` ＋ `ReportsAFaultedRestart…` |
| M16 | `StartupLogSink` 连信息级也收 | `IgnoresLevelsNobodyReadsBackFromAStartupReport` |
| M17 | `StartupLogSink` 的级别词恒 `warn` | `RetainsWarnings…` |
| M18 | `StartupLogSink` 把异常摊成消息 | `RetainsImportErrors…` ＋ `RetainsWarnings…` |
| M19 | `Boot` 不设 `BaseUrl` | `SetsTheBaseUrl…` |
| M20 | `provide` 挪到 `prepare` 之后 | `ProvidesTheDshHomePath…` |
| M21 | `SinkCount` 恒 0 | `StopsCollectingStartupDiagnostics…` |
| M22 | `TreeAuditSource.For` 不缓存 | `GivesTheSameProjectionForTheSameEntryEveryTime`（`Loader.Tests`） |
| M23 | 不把宿主插件源传给根 include | `ResolvesBarePluginNamesFromTheHost…` |

三条**没列**（行为不可达）＋ 一条**删掉**（跑绿且绿得对）：见脚本头注，逐条写了理由——`plugin tree failed to load` 那次赋值（`C215`）、`AwaitAsync` 外面那道守卫、`AggregateStack` 不展开成员（BCL 已经把成员消息括号追加进 `Message`）、以及"先挂 `Startup` 再拆树"（按引用，不可观测）。

**这一轮脚本自己有三处假绿，都是我改出来的**：

1. **`| tail -45` 吞掉进度**：整批跑五十分钟时看不到跑到哪，卡住了也不知道。改成 `> log`。
2. **没有汇总行被记成 GREEN**：`probe()` 里 `code != 0 and " error " in out` 那一支之外，编译失败但输出里没有 `" error "` 的（或测试进程根本没起来）会拿**编译输出**去数失败用例，数出零个 ⇒ "没跑起来"记成"跑绿"。M11/M12/M13 第一轮就是这么绿的三条。现在先判"有没有 `已通过!`/`失败!` 汇总行"，没有就记 `BROKEN`。
3. **`subprocess.run(timeout=…)` 的超时形同虚设**：它超时后只 kill 直接子进程，而 MSBuild 的**孙节点**仍握着 stdout 管道，内部那次收尾 `communicate()` 没有超时参数 ⇒ 永久阻塞（M6 上卡了十五分钟）。改成 `Popen` ＋ `taskkill /T` 杀整棵树 ＋ 带三十秒上限的收尾。顺带试过"输出落文件"，**不行**：`dotnet test` 在非控制台句柄下什么都不写。

另外两处工程性闸门：**基线先验、快照后拍**（脏树会让基线直接红，而不是被吃成 pristine），以及**SIGTERM 处理函数**（前台被杀时 `finally` 不一定跑完，脚本退出前还原工作树）。

### 十、两处真并发缺陷（`DisposableList` / `LoggerService`），和一件没修好的事

十连跑不稳，查下去发现两处集合在多线程上被并发增删——**都是生产代码，不是测试问题**：

- `DisposableList<T>`（装 fiber 的 effect 句柄与 Runtime 下所有活着的 fiber）：枚举只做了"取键快照"，但底下的 `Dictionary`/`List` 本身不是线程安全的。拆树时 A 线程在遍历某个 Runtime 的 fiber 列表，B 线程正把自己从里面摘掉 ⇒ `InvalidOperationException`。上游不需要锁（单线程事件循环），本仓需要。
- `LoggerService` 的 `_entries` / `_sinks`：同上。`if (Count >= Max) RemoveAt(0)` 撞上别人刚删空就是 `ArgumentOutOfRange`；`_sinks.ToArray()` 撞上 `AddSink` 的移除动作就是撕裂的数组。

两处都加了 `Lock`，`Write` 的派发挪到锁外（sink 可能回头再写日志），`Errors` 改成返回快照（调用方都是"事后回头看一眼"，没有一个要活视图）。

⚠️ **加锁没有把偶发中止消掉。** 剩下的症状是**测试主机不再退出**（由外层 `timeout` 掐掉，自报"持续时间"几百毫秒）：整套跑十五次里四次，串行化之后十二次里一次，把本片新增的用例临时跳过仍然十二次里一次，任意单条用例单跑八次一次不挂。**查这件事要一份进程 dump**，本轮没做——它记在这里，不写成"已修"。同一族症状在 §145/§146 的 `Llm`/`Session`/`Loader` 与 §153 的 `Boot.Cmdline` 上都出现过，所以操作规则不变：**逐工程比条数，对不上就单独重跑**。

## §157 `composeProfile` 与就绪闩：一条"进程全局换参数"的边界，和一条改了两版才编译的变异（B4.22a）

### 一、为什么这一片只有两个函数

`apps/cli/src/profile-boot.ts` 剩下的面按**函数**数是三块：`composeProfile`（约 20 行）、
`createAppReady`（约 18 行）、`runProfile`（约 110 行）。前两块**不碰进程信号**，
第三块通篇是信号、清理聚合与"提交只在成功之后"——而它的三个依赖各有各的问题：

| 依赖 | 本仓状态 |
|---|---|
| `installProxyFromEnvironment` | `C208`：.NET 没有进程级 dispatcher，"装到哪"这个落点还没定 |
| `LaunchEnvironment`（`DSH_LAUNCH_ENVIRONMENT_KEY`） | 本仓**一个字都没有** |
| `PluginPackages` | 落在**未移植的** `profile-resolution/` 1265 行里（`service.ts` 148 行，核心是 Node 模块解析拦截） |

所以切在这里：**能整片做实的那一半先做**，`runProfile` 等这三个依赖。

⚠️ 顺带记一条**数法**：`PluginPackages` 那 148 行**不能**按"再写一个服务"去做。它的核心是
`installRuntimeInterception` / `registerWorkerResolution`——Node 的模块解析拦截；本仓靠
`ProfileContext` 把包表当**数据**传下去，拦截那一层不存在。所以 `runProfile` 里
`hostCtx.plugin(PluginPackages, { resolution })` 那一行，落地时大概是"新登记一条 gap ＋ 写明
没有消费者"，不是"补一个同名的类"。

### 二、`composeProfile` 的五个分支

上游这个函数只有五行，但它同时管五件事，每件都是一个**会静默做错**的分支：

1. **给了应用自有 profile 时绕过具名装载**（`resolvedProfile?.profile ?? prepareProfile(...)`）。
   走错的症状是"顺手把那个具名 profile 建出来了"——而具名不是出厂模板名时它直接抛
   `profile does not exist`，看起来像"用户配置写错了"。判据读的是**目录有没有被建出来**。
2. **应用自有那一路要补写根配置**。具名那一路由 `PrepareProfile` 写；绕过它之后没人写。
   漏掉不报错：那份文件会被 Loader 的树回写烤进**组合后的行**，下一次启动每个 bundle 的
   `insert` 就重复一遍。判据先把坏内容写进去，再读回来逐字比 `ProfileRootConfig`。
3. **安装锚点的两个来源有优先级**：`resolvedProfile?.installAnchor ?? INSTALL_ANCHOR`。
   拿错一方的症状是"包表里每个包都指向别人的 `node_modules`"，而那份表照常算得出来。
   判据要**两侧都断**：只判"用了应用那份"会让"两份都读"的实现照样绿。
4. **覆盖层按 argv 顺序拼**（`patchFiles.flatMap(...)`）。判据用"传参顺序与文件名顺序相反"，
   按名字排的实现会给出另一组 id。
5. **路径先归一再读**（`resolve(file)`）。⚠️ 这一条是 API 的选择题：对应物是
   `Path.GetFullPath(file, baseDir)`，**不是** `Path.Join(baseDir, file)`——后者在第二段是
   绝对路径时会把两段拼起来（`E:\a` ＋ `E:\b` ⇒ `E:\a\E:\b`），于是 `--patch E:\x.yml`
   永远读不到，而相对路径一条都不受影响。变异 M3 就是这一条，它一次红三条用例。

### 三、两个进程全局换成参数（`C217`）

上游读两个进程全局：`INSTALL_ANCHOR`（模块加载时算的"这份 dsh 装在哪"）与 `process.cwd()`
（相对覆盖层路径的基目录）。本仓两样都不可移植——前者在运行时没有"安装位置"这个概念
（`C193` 已登记为 gap，这里把它变成必填参数），后者是进程级状态（`Directory.SetCurrentDirectory`
是全局副作用，并行用例互相影响，改不回来还污染整轮）。

于是 `installAnchor` 必填、`cwd` 可选（为空时现取）。**这不是"设计得更好"**，与 §148 的
`runtimeVersion` 是同一件事：同一个行为在两种语言里的最少依赖集不同，判据只能打在
"给了这两个值，结果对不对"上。

### 四、`createAppReady` → `AppReadyLatch` 的五个可观测时刻

上游那个闭包只有两个方法，但它的**时序**是契约：

| 时刻 | 上游行为 | 本仓判据 |
|---|---|---|
| 提交之前注册 | 攒着 | `RunsListenersRegisteredBeforeCommitExactlyOnce` 前半 |
| 提交 | 各跑一次，按注册序 | 同上后半 |
| 再提交一次 | 空操作 | 同上末尾 |
| 提交之后注册 | **立刻**跑，返回 `() => {}` | `RunsALateListenerImmediatelyWithAnInertHandle` |
| 在提交里再注册 | 那一个只跑一次（靠 `ready` 已为真，不靠遍历） | `RunsAListenerRegisteredDuringCommitExactlyOnce` |

⚠️ **"在提交里再注册"这一条是快照与活视图的分水岭。** 上游取的是 `[...listeners]`；
若换成活视图，那一个会跑**两遍**（`onReady` 里立即执行 ＋ 活视图又遍历到）。C# 里活视图还会
直接抛 `InvalidOperationException`（`HashSet` 在枚举期间被改），所以 `[.. _listeners]` 既是
忠实也是必需——变异 M10（把 `_ready = true` 挪到循环之后）红的正是这条用例。

同族的一条：**在提交里摘掉同批的另一个，摘不掉**（快照已经取走）。这也写了一条用例
（`StillRunsEveryListenerInTheBatchWhenOneIsDisposedDuringCommit`）。

**加锁的理由是"两处可能在不同线程上"**（`Commit` 在启动流程的续体上，`OnReady` 在正在挂载的
插件里）。这一条**本仓没有判据**——造不出稳定的交错。写在这里是因为它决定了"为什么有锁"，
不是因为测过；把它当判据说就是假绿。

### 五、判据与变异（12 条全红）

| # | 变异 | 红的用例 |
|---|---|---|
| M1 | 覆盖层倒序 | `ComposesOverlaysInArgvOrder` |
| M2 | 只读第一个覆盖层 | 同上 |
| M3 | `Path.Join` 代替 `GetFullPath(path, base)` | 同上 ＋ `KeepsAnAbsoluteOverlayPathUnchanged` ＋ `PropagatesAMissingOverlayAsAFailure`（三条） |
| M4 | cwd 用进程的 | `ResolvesARelativeOverlayAgainstTheGivenBaseDirectory` |
| M5 | 不重写应用自有 profile 的根配置 | `RewritesTheRootConfigOfAnApplicationOwnedProfile` |
| M6 | 总是走具名装载 | `BypassesNamedProfileLoading…` ＋ 另两条 |
| M7 | 安装锚点用参数那份 | `TakesTheInstallAnchorFromTheApplicationOwnedProfileOnly` |
| M8 | `userLayer: false` | `ReadsTheProfilesOwnUserLayer` |
| M9 | 覆盖层诊断前缀恒 `dsh` | `PropagatesAMissingOverlayAsAFailure` |
| M10 | 提交时先跑监听器再置 ready | `RunsAListenerRegisteredDuringCommitExactlyOnce` |
| M11 | 已提交的监听器不立即跑 | `RunsALateListenerImmediatelyWithAnInertHandle` ＋ 上一条 |
| M12 | 注册句柄摘不掉 | `DoesNotRunADisposedListener` |

**一条没列**：删掉 `Commit` 里那句 `_listeners.Clear()`。它**不可观测**——提交之后 `_ready`
已为真，`OnReady` 走"立即执行"那条路、`Commit` 直接早退，那个集合再也不会被读到。写了就是
一条永远绿的变异，等于装饰。

**M12 改了两版才编译得过，两次都是"变异本身没编译"**：

1. `_ = owner;` ⇒ 主构造函数的 `listener` 参数变成"未读"，`CS9113`。
2. `if (listener is null) owner.Unsubscribe(listener);` ⇒ 流分析把 `listener` 窄成 null，
   `CS8604`（本仓警告即错误）。

最终用"语义恒假且不窄化"的形状：`if (Volatile.Read(ref _disposed) < 0) owner.Unsubscribe(listener);`
——`_disposed` 只会被置成 1，那个比较永远为假，而两个参数都被读到。

两次都被脚本记成 `BROKEN`（没有汇总行就不许判），**这道闸门是对的**：第一版根本没跑起来，
若按"失败用例数为 0"去判，它会记成一条绿的变异，而这正是 §156 里 M11/M12/M13 三条假绿的来源。

### 六、下一步

`runProfile` 本体：信号（`SIGTERM` → 0、`SIGINT` → 130）、清理聚合（先拆树后拆代理，两件都
失败才聚合）、`signalShutdown` 与"boot 之后还要 `state === ACTIVE` 且 loader 在"才 `commit`。
三个依赖的处理方式已在第一节记下；`installProxyFromEnvironment` 要先把 `C208` 的落点定下来
（"把 `PolicyWebProxy` 交给谁"），否则那一片只能先接成"不装代理"——而那是行为变化，不是载体差。

> **续（§158）：** 这条落点已经定下来了——`HttpClient.DefaultProxy`，`C208` gap → accepted。
> 于是 `runProfile` 的具名依赖是**两个**，不是三个。

## §158 `install.ts` 的落点：一次"没量过就登记"的翻案（B4.22b）

### 一、`C208` 那句"没有对应物"是怎么来的，又是怎么被推翻的

上一版的 `C208` 写着：`.NET 没有进程级 dispatcher，这一层只能 gap`。那是一个**没量过的结论**——
它把"没有同名的东西"当成了"没有同形的东西"。上游 `installGlobalProxy` 做的是
`setGlobalDispatcher(new ProxyAgent(...))`：一个**可写的进程全局**，管住"没自己指定代理"的
所有出站请求。.NET 里形状相同的那个东西叫 `HttpClient.DefaultProxy`。

先写探针（`DefaultProxyProbeTests`，五条跑完之后**删掉**，结论升级进 `DefaultProxyTests`），
五条各问一件事：

| 问 | 实测 |
|---|---|
| 显式给 handler 的 `Proxy` 生效吗（对照组：假代理自己是不是活的） | 生效 |
| `new HttpClient()`（默认 handler）取得到进程默认吗 | 取到 |
| `new HttpClient(new SocketsHttpHandler())`（消费者最常这么 new）取得到吗 | **取到** |
| `UseProxy = false` 能绕开它吗 | 绕开 |
| 把进程默认换成一个直连策略，隧道真停吗 | 真停 |

第三条是这次翻案的关键：消费者普遍自己 new 一个 handler 来设超时与连接池。若它们取不到进程默认，
"进程级安装"就只对 `new HttpClient()` 生效，覆盖范围会小到没有意义。

于是 `C208` 从 **gap → accepted**，落点就是 `HttpClient.DefaultProxy`；载体是
`ProcessProxyInstall.FromEnvironment`（上游 `installProxyFromEnvironment`）＋ `.Install`
（上游 `installGlobalProxy`）。

### 二、覆盖范围窄一格，这是登记的代价不是缺陷

undici 的 dispatcher 管住进程里每一个 `fetch`；`HttpClient.DefaultProxy` 只管**走默认代理解析**的
`HttpClient`。上一个表格的后两条就是这条边界的落点。"装了代理"与"每个请求都走代理"是两句话，
写进差异条目而不是含糊过去。

⚠️ **同一件事的反面也有一条**：**不装它不等于直连**。`HttpClient.DefaultProxy` 的初值是 BCL
自己读一遍环境变量算出来的（不认 `ALL_PROXY`、`NO_PROXY` 规则也不同）。所以"本包没装"的用户可见
含义是"退回 BCL 那套规则"，而不是"没有代理"——这句已在 §154 记过一次，这里是它的第二次出场，
因为"决定装不装"的那个 if 就在这一层。

### 三、两条分支都是契约，早退那条不是优化

1. **直连策略且什么都没装** ⇒ 进程默认**一个字都不动**。没有要停的隧道；换掉的代价是"明明没配代理，
   进程默认却被替成了我们自己造的直连对象"，用户之后自己设 `DefaultProxy` 会被我们释放时覆盖回去。
2. **直连策略装在已装的一层之上** ⇒ 换上一份**直连策略对象**。上游注释点名的
   `mode: 'off'` 不能是静默空操作：只改一个自己记的变量，`fetch()` 继续走代理而 `proxyForUrl()`
   报直连，两份答案相反。变异 M2 就是"只记策略不换对象"，判据读的是**请求有没有到代理**。

### 四、报告先于安装

诊断说的是"这个变量我没认"；先装再报的话，用户看到警告时策略已经在生效了——他会以为那次请求没走代理。
判据（`ReportsEveryDiagnosticBeforeAnythingIsInstalled`）在回调里读 `HttpClient.DefaultProxy`，
与调用前比必须是同一个对象。

### 五、判据的形状：假代理 ＋ 永不解析的目标域

"把静态属性设上去了"不等于"请求真的走了代理"，所以要真发请求。`LocalProxy` 是一个 `TcpListener`
加一次 accept（记下请求行、回 `hello`），目标用 `probe.invalid`——它永不解析，于是两个方向都可断：
**走代理 ⇒ 拿到 `hello`；直连 ⇒ `HttpRequestException`**。若把目标写成 `127.0.0.1`，走不走代理都能
连上，判据就分不开两侧了。

⚠️ `HttpClient.DefaultProxy` 是**进程级静态**：两个碰它的测试类并行会互相看到对方的策略，症状是
随机的红与随机的绿。所以两个类都进 `[CollectionDefinition(DisableParallelization = true)]` 的
`ProcessProxyCollection`（与 `Dsh.Cli.Tests` 的 `ProcessStateCollection` 同一个理由）。

### 六、七条变异，以及一条先绿后红的

| # | 变异 | 红在哪 |
|---|---|---|
| M1 | "什么都没装"那条早退永不成立 | `ADirectPolicyWithNothingInstalledLeavesTheProcessDefaultAlone` |
| M2 | 直连 over 已装只记策略、不换对象 | `ADirectPolicyOverAnInstalledOneStopsProxyingAndRestoresIt` |
| M3 | 释放不还原进程默认 | 三条 |
| M4 | 先装后报 | `ReportsEveryDiagnosticBeforeAnythingIsInstalled` |
| M5 | 只报第一条诊断 | 同上（**第一次跑是绿的**，见下） |
| M6 | 重复释放抛 | 四条 |
| M7 | 装上去的永远是直连 | 两条 |

**M5 第一次跑绿，原因是夹具而不是实现。** 那个用例的环境只有一个坏变量
（`HTTPS_PROXY=socks5://…`）⇒ 解析器只产出**一条**诊断 ⇒ "只报第一条"与"每条都报"在观测上同形。
而 `expected` 是从**被测的同一个解析器**算出来的：它能证明"转出去的东西与解析器给的一样"，
**证明不了"解析器应该给几条"**——上游从同一个常量算出期望值那句话没有判据（§148），这里常量
藏在夹具里，同一个错换了件衣服。修法两步：夹具再加一个坏变量（`ALL_PROXY=socks4://…`）让诊断变成
两条，并把条数写成字面量 `Assert.Equal(2, expected.Count)`。改完 M5 当场红，七条重跑仍全红。

### 七、下一步

`runProfile` 的具名依赖从三个降到**两个**（`LaunchEnvironment` 一个字都没有、`PluginPackages` 落在
未移植的 `profile-resolution/`，见 §157 第一节）。信号那半边（`SIGTERM` → 0 / `SIGINT` → 130、
清理聚合、`state === ACTIVE` 且 loader 在才 `commit`）仍是这一行的主体。

> **续（§159）：** `LaunchEnvironment` 已经落地（`src/Dsh.LaunchEnvironment`），
> 于是 `runProfile` 的具名依赖只剩**一个**：`PluginPackages`。

## §159 `launch-environment`：一个分层快照的小包，和三条只能靠常量兜住的契约（B4.22c）

### 一、上游 137 行 ＋ 15 次执行，为什么值得单独一个工程

按 §156 那条纪律先问"这个类型在本仓无处可放吗"。两个候选都不成立：

- **并进 `Dsh.Cli`**：那是**提供**方（`runProfile` 在任何条目挂载之前 `provide`）。并进去之后，
  任何要读一个环境变量的插件都得引用启动器——依赖方向反了。
- **并进 `Dsh.HomePaths`**：那个包回答"用户数据在哪"，这个包回答"这个值是哪一层给的"。上游也分成两个包，
  合在一起会让"换一个家目录"和"换一套环境分层"共享一个项目边界。

于是 `src/Dsh.LaunchEnvironment`：只引 `Dsh.Cordis`（`Of(ctx)` 要查服务表），**不引 `Dsh.Http.Proxy`**
（"代理从哪读环境"是那个包的事，不能反向依赖）。

### 二、五个会静默做错的分支

1. **信任顺序是常量，不是入参顺序。** 上游的层数组可以按任意顺序给，解析一律
   process → project-env → user-env。按入参顺序走会让"先给 user-env"变成"用户那份最可信"，
   而值是**对的形状、错的来源**——没有任何报错。
2. **`GetFrom` 的意义是"够不到"，不是"换个顺序"。** 上游注释点名：一个不该来自项目目录的路由字段，
   只能靠**不列它**来排除。判据必须两半都断——只断"没列的读不到"放过了"根本不过滤"，
   只断"重排不影响"放过了"按入参顺序取"（变异 M2 / M3 各红一半，正是这个原因）。
3. **每层要复制。** 上游注释那句"nothing mutates it afterwards"是这一层的全部理由：
   之后的 `chdir`、切工作区、恢复会话读到的都得是启动那一刻的值。判据改两件事（改一个值 ＋ 加一个键）——
   只改值的话，"加了键查不到"会放过"值被就地改掉"。
4. **空串是"有值"。** 这一层不许替调用方判"空串就是没设"：遥测开关（任何非空即禁用）、代理变量、
   SSH 标记对空串的态度各不相同（§149 / §154 / 这里是第三处）。统一成"没有"会让那三处的判据一起失真。
5. **Windows 上名字折叠，其它平台逐字。** 折叠发生在**存**的时候，查的时候同样折一次；
   同一层里 `PATH` 与 `Path` 各存一份会让优先级被拆成两半。用 `ToUpperInvariant` 而不是当前文化的
   `ToUpper`——JS 的 `toUpperCase` 不走区域设置，跟着文化走会让土耳其语环境把 `i` 折成 `İ`。

### 三、SSH 那条为什么只看进程层

`launchedThroughSsh` 决定"要不要信远端连接"。项目目录里那份 `.env` 谁都能写，它说"我在 SSH 里"
不能成为理由——所以传进 `GetFrom` 的层是 `[Process]`，不是"所有层"。再加一条："存在"不够，
必须**非空**（有些工具把标记清成空串而不是删掉）。两条各有一条变异（M7 / M8）。

### 四、三条只能靠常量兜住的契约

- **`C218` 快照是 sealed 类，不是接口。** 上游的 `LaunchEnvironmentSnapshot` 是 interface，
  配合模块增强，任何形状对得上的对象都能通过；本仓按**具体类型**从服务表取，于是只有
  `Create(layers)` 一个入口。代价写在条目里：宿主想给一份计算出来的快照，只能先摊平成层。
- **`C219` 服务键是字面量常量。** 上游靠 `declare module` 让 `ctx.get('launchEnviroment')` 在
  类型检查时就红；本仓没有模块增强。键写歪一个字时**两边都不报错**，`Of` 永远走"宿主没给"那条回落，
  所有开关读到的都是进程环境。唯一的兜法是**给那个字面量一条判据**（`UsesTheUpstreamServiceKey`）——
  一行字，但它挡的是一种没有症状的错。
- **`C217` 的第三次应用**：`process.env` 没有"活对象"的对应物，只取得到一次性快照；而这条在两边
  其实同形（上游的子进程与 `fs` 读的是另一份），判据只打"快照里是什么"。

### 五、11 条变异全红，一条**故意不写**

| # | 变异 | 红在哪 |
|---|---|---|
| M1 | 信任顺序倒过来 | `ResolvesAcrossEveryLayer…` |
| M2 | 不过滤 `sources` | `FiltersLayers…` ＋ 两条 SSH |
| M3 | 按调用方顺序遍历 | `FiltersLayers…` |
| M4 | 层不复制 | `CopiesEachLayer…` ＋ `FoldsNames…` |
| M5 | 空串当缺席 | `KeepsAnEmptyValue…` |
| M6 | 名字不折叠 | `FoldsNamesOnWindows…` |
| M7 | SSH 标记看所有层 | 两条 SSH |
| M8 | SSH 标记只看存在 | `KeepsAbsentOrEmpty…` |
| M9 | 退回空快照 | `FallsBackToTheInheritedEnvironment…` |
| M10 | 同层两次变成合并 | `ReplacesAWholeLayer…` |
| M11 | 只认 `SSH_CONNECTION` | `ClassifiesSshMarkers…` |

**不写的那一条**：`KeyOf` 无条件折叠（POSIX 上也折）。本机是 Windows，那个分支在这里是死代码，
写了就是一条永远绿的变异——它属于"判据在这一层读不到"，不是"判据没判住"。POSIX 那半边的判据写在
`FoldsNamesOnWindowsAndKeepsThemExactElsewhere` 的后半段，但在 Windows 上**那一支不是判据**，
真要在 POSIX 上判得在那边跑一次。这条写进脚本头注，不留在代码里当装饰。

⚠️ 顺带记一次自己踩的坑：变异跑完之后我用了一句打错的 `dotnet build`（多写了个 `Server=0`），
命令没生效，`--no-build` 于是跑的是**最后一条变异留下的二进制**，看到"17 条里 1 条红"。
症状与 §5 那条"增量编译吃掉变异"同族：**变异之后不重建就跑，读到的可能不是你以为的那份代码**。

### 六、下一步

`runProfile` 本体。具名依赖剩**一个**真缺口：`PluginPackages`（落在未移植的 `profile-resolution/`）。
信号那半边要一个新接缝——`PosixSignalRegistration` 不能真发（测试里发 SIGTERM 会把测试主机打死），
所以注册与回调都得可注入。

## §160 `runProfile` 本体：三个条件的"与"，和一条被另一道闸门兜住的绿（B4.22d）

### 一、这一片为什么没有上游 spec 可对

`apps/cli/src/profile-boot.ts` 的 `runProfile`（**110 行**）整条路径只在 `bin.ts` 里被真进程
间接走到，`apps/cli/tests/` 下没有 `profile-boot.spec.ts`。所以判据**按分支补**，一条分支一条，
不为凑数拆句：代理先于挂载、清理的顺序与两条失败路径、两个信号两个退出码、就绪闩三个条件、
宿主准备阶段的三样服务、遥测开关只认进程层、诊断前缀、安装锚点的优先级、bundle 名的顺序。

### 二、四处顺序契约，每一处都"写反了不报错"

1. **代理先于任何条目挂载。** Node 的 `fetch` 自己不看代理环境，晚一步就有一批请求直连出去。
   判据是两条记录的顺序（`InstallsTheProxyBeforeTheTreeIsComposed`）——所以那条变异必须
   **把安装挪到 `boot` 之后**才叫"顺序变了"（`M1` 是两处替换：删一处、插一处）。
2. **信号从启动窗口一开始就接管**，不是等 `boot()` 回来才装：一个先起来的 provider 可能在
   兄弟行还没挂完时就把消息发出去。这条在 C# 上多一层：`PosixSignalRegistration` 的回调里
   **必须 `context.Cancel = true`**，否则回调返回后进程立刻死，体面拆除一次都跑不到。
3. **就绪闩的三个条件是"与"**（未取消 ＋ 根 fiber `Active` ＋ loader 还在服务表里）。
4. **清理先拆树、后拆代理**：拆树时插件的清理还可能要发请求（flush 遥测、交还会话），
   那些请求必须还走在代理上。两件都不抛，所以把顺序写反**不会报错**，只会让这一小段流量
   绕过代理——`M2`（`ReleasesTheTreeBeforeTheProxy`）是这一片唯一为它加的用例。

### 三、接缝：三样东西必须可换，默认值必须是产品路径

真发 `SIGTERM` 会打死测试主机、真 `Environment.Exit` 会终结测试进程、真 `boot` 要一整棵配置树。
于是 `RunProfileSeams` 里 `Signals` / `ForceExit` / `Complete` / `Boot` / `InstallProxy` 都可换，
**默认值一律接真实现**——把默认值写成"什么都不做"会让产品在测试之外静默空转，而那是这一层
最坏的失效方式（还是绿的）。

`FakeSignals` 让"收到信号之后不许提交"变成**可跑**的用例；不换信号，这条判据只能靠真发信号，
而那在测试进程里做不到。

### 四、M8 第一次是绿的：判据被另一道闸门兜住了

`DoesNotCommitWhenASignalArrivesDuringStartup` 最初只 `Fire` 信号、**没有提供 `loader`**。
删掉信号那一半条件（`M8`）之后它照样绿——因为第三个条件本来就不成立，"没提交"跟信号无关。
这就是"三种绿"的第二种：**不是实现不可观测，也不是判据没判住，而是同一件事有另一道闸门
兜底**，于是判据读到的是另一条规则的后果。

修法不是改变异，是**改夹具**：让三个条件在夹具里同时成立（`ctx.Provide(Loader.ServiceName, …)`），
之后 `M8` 当场红。**与条件为"与"的判据，夹具必须让每一条都成立**，否则判住的是最弱的那个。

同族但方向相反的一条：就绪闩的第二个条件 `ctx.Fiber.State == FiberState.Active` **本仓造不出来**
——拆根 fiber 会连带摘掉它提供的服务，于是"fiber 不是 Active 但 loader 还在"这个状态在测试里
不存在，删掉这个条件后三条用例全绿。它属于"条件不可达"，写进脚本头注，不当判据。

### 五、聚合消息必须钉住（`C222`）

上游两处都是 `new AggregateError(failures, '…')`，`message` 就是那一句。C# 的
`new AggregateException(message, …)` 会把每个内层消息**括号追加**进 `Message`：
`dsh: profile startup and cleanup failed (tree blew up) (proxy release failed)`。这句话会跟着
fail-loud 打进 stderr，成为用户看到的头条。于是有 `ProfileAggregateException`（子类，覆盖
`Message`），与 `C202` 的 `ActivationAggregateException` 同因同法、落点不同。

⚠️ 这条变异（`M5`）当时**第一版写不出来**：把 `_message` 换成 `base.Message` 之后
`_message` 成了"赋值但从不读"的私有字段 ⇒ 本仓警告即错误 ⇒ `CS0414` ⇒ 脚本记 `BROKEN`。
第二版写成 `_message is null ? "" : base.Message`（仍读一次、仍返回 `base.Message`）才编译得过。
**变异自己也得能编译**，这是第五次踩。

### 六、`C220` 那一行是缺的，不是省的

上游 `prepare` 回调里还有一句 `await hostCtx.plugin(PluginPackages, { resolution })`。
`composeProfile` 算得出 `ComposedProfile.Resolution`，但**没人读它**——那个服务是未移植的
`profile-resolution/` 包的入口。登记成 `gap`（构造上少一个服务），不登记成"省略"。

### 七、17 条变异全红，两条**故意不写**

| # | 变异 | 红在哪 |
|---|---|---|
| M1 | 代理挪到 `boot` 之后 | `InstallsTheProxyBeforeTheTreeIsComposed`（另带两条） |
| M2 | 清理顺序反过来 | `ReleasesTheTreeBeforeTheProxy` |
| M3 | 单件清理失败被吞 | `AggregatesBothTheStartupAndTheCleanupFailure` |
| M4 | 聚合只带清理那条 | 同上 |
| M5 | 聚合消息不钉 | 同上 |
| M6 | `SIGTERM` 的码写成 130 | `DoesNotCommitWhenASignalArrivesDuringStartup` |
| M7 | `SIGINT` 的码写成 0 | 同上 |
| M8 | 信号掐过照样提交 | 同上（**改夹具之后**才红，见第四节） |
| M9 | loader 不在也提交 | `DoesNotCommitWhenTheTreeHasNoLoader` ＋ `CommitsReadiness…` |
| M10 | 上下文交给树的是另造的一份 | `TakesTheInstallAnchorFromTheApplicationOwnedProfile` |
| M11 | 安装锚点不看应用自有 profile | 同上 |
| M12 | 启动环境快照换成空的 | `ProvidesTheProfileContextTheSnapshotAndTheCmdline…` |
| M13 | 命令行参数换成空的 | 同上 |
| M14 | 遥测开关看所有层 | `ReadsTheTelemetrySwitchFromTheProcessLayerOnly` |
| M15 | 诊断行不带 `dsh: ` 前缀 | `PrefixesEveryProxyDiagnosticWithTheBinName` |
| M16 | bundle 名倒序进上下文 | `CarriesTheStartedBundleOrderIntoTheProfileContext` |
| M17 | 快照视图读不到值 | `UsesTheLaunchSnapshotAsTheSingleSourceForTheProcessProxy` |

**不写的两条**：就绪闩的 `Active` 条件（条件不可达，见第四节）、`Cancel()` 与 `Interrupt()` 的
先后（两个动作之后都能观察到"已取消"与"请求过退出"，中间的窗口没有观测量）。

`M13` 第一次记 `INVALID`（片段 0 次）：上游那句在本仓是**跨行**的（`new CmdlineHost(` 后面
另起一行才是 `options.Args,`），我按单行写的片段匹配不到。**别按记忆写片段，按文件里的换行写。**

### 八、下一步

`runProfile` 到此交付完毕（`C220` 那一行登记为 gap）。B4 面上剩 `dump-config-schema`
（前置 `generateConfigSchema`）与 `startup-diagnostics`（前置：`util.inspect` 子集），
然后是 B3 的循环与工具、B3.5 的 MAF 适配、B5。

**`dump-config-schema` 那一整条按依赖自底向上切成四片**（上游 `config-schema/` 六份
1,905 行 ＋ `apps/cli/src/dump-config-schema.ts` 48 行）：

| 片 | 上游 | 本仓 | 外部依赖 |
|---|---|---|---|
| a | `pattern.ts` 62 行 | `PatternPortability` | `@eslint-community/regexpp` ⇒ **自建** |
| b | `projector.ts` 455 行 | `SchemaProjector` | `ajv` ⇒ **自建子集校验器** |
| c | `document.ts` 169 行 | `ConfigSchemaDocument` | — |
| d | `collect.ts` 249 行 ＋ `index.ts` 36 行 ＋ CLI 壳 48 行 | `ConfigSchemaCollector` ＋ `dump-config-schema` | Node `ModuleLoader` ⇒ `IPluginSource`（已存在） |

先做 a 的理由不是"它小"，而是**它决定了 b 写出来是什么形状**：`projector` 里
`core.pattern = source` 与那条 `regular-expression syntax or Unicode semantics require
native validation` limitation 二选一，而 `complete` 与退出码跟着它走。


## §161 正则可移植性：一条上游零覆盖的判据，和两个"永远到不了"的分支（B4.23a）

### 一、这一片上游一条用例都没有

`config-schema/pattern.ts` 62 行，回答的是"插件在 `Schema.string().pattern(/re/)` 里写的
那条正则，能不能原样写进 JSON Schema 的 `pattern` 关键字"。

**判据是零**：`app-boot/tests/config-schema.spec.ts` 601 行里 `pattern` 一次都没出现，
`apps/cli/tests/dump-config-schema.expected.e2e.ts` 420 行里也没有。上游只靠真进程
（`dsh --dump-config-schema`）间接着跑它。所以本仓这 **27 次执行全部是按 `pattern.ts`
的算法反推出来的**，反推过程写进了每条用例的备注——不是"照实现读一遍"。

> 这一条与 §148 是同一族：**常量藏在夹具里**的变体。上游既没有期望值也没有语料，
> 唯一的裁决者是 `pattern.ts` 那 62 行本身。凡这种地方，备注里必须写清"这个值是怎么来的"，
> 否则后来的人（包括我）只能反过来读实现，判据就成了装饰。

### 二、它到底在判什么：一个不对称的代价

JSON Schema 的 `pattern` 是 **ECMA-262 带 `u` 标志**的语义；插件写的正则可能**不带 `u`**。
两者在星文平面（astral）字符上分岔：不带 `u` 时 `😀` 是**两个**字符（高低代理各一），
带 `u` 时是**一个**码点。于是 `^.$` 在两种语义下接受的输入不同——把它原样写进 JSON Schema
等于**替插件改了它的接受集**。

判不下来时该往哪边倒，是这个函数的全部选择：

- 判**不可移植** ⇒ 多一条 limitation ⇒ `partial` ⇒ `complete: false` ⇒ 退出码 1。
  用户看得到，也查得到（诊断里带 path 与原因）。
- 判**可移植**而实际不是 ⇒ 一份**会说谎的 schema**：它声称某个值合法，而插件自己不认。

两条路的代价不对称，所以拿不准的一律往"不可移植"倒。这条写进了类备注，
也写进了 `C223` 的 cause 里。

### 三、`.NET` 没有正则 AST，于是自带一个（`C223`）

上游 `await import('@eslint-community/regexpp')` 拿的是正则的**语法树**。
.NET 的 `System.Text.RegularExpressions` 只给匹配器、不给语法树（`RegexParser` 是 internal），
而本仓的第三方依赖只有 `ZstdSharp.Port` 一个。于是自带一个递归下降解析器：

能解析：字面量（按码点／按码元两种走法）、`\xHH` `\uHHHH` `\u{…}` `\cX` `\0` `\f\n\r\t\v`、
字符类与区间、量词（含惰性与 `{n}` `{n,}` `{n,m}`）、`^ $ \b \B`、分组与选择。

判不可移植：`\p{…}` `\P{…}`、反向引用 `\1`、命名分组 `(?<x>a)`、命名反向引用 `\k<x>`、
前瞻后顾。**三条结论与上游不同**（`\p{L}` 带 `u` 时上游给 true，本仓给 false），
登记在 `C223`，用例备注里也标了"上游会给什么"。

### 四、两个"永远到不了"的分支，删掉而不是照抄

**① 不带 `u` 时 `{` / `}` / `]` 可以当字面量**（Annex B 的宽容规则）。
我一开始照抄了，还写了一条用例钉它（`TreatsStrayBracesAsLiteralsOnlyWithoutTheUnicodeFlag`，
期望 `a{` 不带 `u` 时**可移植**）。**那条用例第一次就红了**——判据是对的，我的期望值错了。

拿 Node 实测一遍才看清：

```
"a{"   u:ERR  plain:ok        "]  "   u:ERR  plain:ok
"}  "   u:ERR  plain:ok        "\a "   u:ERR  plain:ok
"a{2,1}" u:ERR plain:ERR      "("     u:ERR  plain:ERR
```

关键是**顺序**：上游先做带 `u` 的解析，语法错当场 `return false`，**根本轮不到**
后面那次解析与指纹比较。所以"只有不带 `u` 才接受"的构造**一律**不可移植，与标志无关。

既然如此，实现里那段"不带 `u` 时把 `{` 当字面量"的回退就是**永远到不了**的——
照抄它只会多一段死代码。删掉，并把理由写进代码注释。

> 同族的第二例是 §158 的 `C215`（`plugin tree failed to load`）：一个永远到不了的分支，
> 判据只能恒真。**判据跑不到的分支不该留在实现里假装被覆盖。**

**② `signature(native) === signature(unicode)` 那半句保留，但它不是一条判据。**
本仓没有实现 Annex B，于是两种解析一旦不同，差异必然落在 astral 码点或代理块上——
而那两者 `bmpOnly` 也都判 false。换句话说这条比较在当前实现里是**冗余**的。
保留它是照抄上游的顺序与形状（哪天补了 Annex B，`\u{1F600}` 不带 `u` 会变成
"字面量 u ＋一串字符"——全是 BMP——那时它才真正起作用），但**不给它配变异**——
一条永远绿的变异比没有更糟，它会让人以为这里被判住了。

### 五、三条必须成对钉的"分岔"

| 分岔 | 一侧 | 另一侧 | 只写一侧会怎样 |
|---|---|---|---|
| 孤零零的宽集合 | `.` ⇒ 可移植 | `^.$` ⇒ 不可移植 | `.*` 还能靠宽集合量词那条路通过 ⇒ "删了特例"也绿 |
| 标志 | `(a)` ⇒ 不可移植 | `(a)`＋`u` ⇒ 可移植 | 删掉 `if (flags === 'u') return true` 照样绿 |
| 宽集合量词的次数 | `\D*` ⇒ 可移植 | `\D*\W*` ⇒ 不可移植 | 与"词边界"那条共用一行代码，删任一条都有另一条仍红 |

第三行那条尤其阴：`broadRepetitions` 与 `wordAssertion` 是**同一个 `if` 的两个条件**，
只写一条用例的话，判住的是最弱的那一半（§160 的 M8 是同一个形状的错误）。

### 六、12 条变异全红，三条**故意不写**

```
M1  标志位不挡                      M7  BroadSet 认成不取反的那三个
M2  删掉带 u 的那条捷径             M8  区间不查代理块
M3  字符类取反也放行                M9  单个字符不查代理块
M4  宽集合量词不限次数              M10 SchemaPattern 重载读错字段
M5  宽集合量词不管词边界            M11 解析不过时返回"可移植"
M6  删掉孤零零宽集合那条特例        M12 量词区间不查顺序
```

**不写**：① 指纹比较（第四节）；② Annex B 的字面量回退（实现里没有那段代码）；
③ `\p{L}` / `(?<x>a)` / `(a)\1` 的"可移植"那一侧（本仓不存在那一侧，
改变异只会把已经红的弄得更红）。

`M10` 值得单独说一句：它改的是 `IsPortable(SchemaPattern)` 那个重载读的**字段**
（`pattern.Source, pattern.Flags` → `pattern.Flags, pattern.Source`）。
只测字符串重载的话，"适配层读错了字段"永远不会被发现——而 `SchemaPattern`
就是上游 `meta.pattern` 的形状（`{source, flags}`），投影时读的就是它。

### 七、下一步

**B4.23b：`projector.ts`（455 行）** —— 把一棵 `SchemaNode` 投影成 JSON Schema。
`Dsh.Schema.SchemaNode` 就是上游那个 Schemastery 图的完整对应物（`meta` 的
`role`/`extra`/`hidden`/`disabled`/`collapse`/`link`/`comment`/`required`/`volatile`/
`default`/`min`/`max`/`step`/`pattern`/`description`/`loose` 一个不缺），
所以这一片是**可移植**的。第二个外部依赖是 `ajv`（`validator.validate(core, fallback.value)`，
拿生成的 schema 去校验字面默认值）——同样要自建，但它是个封闭子集
（`type` / `const` / `properties` / `items` / `anyOf` / `not` …），比正则解析器好办。
**缺 `badges`**（上游 `copy('badges', meta.badges)`，本仓 `SchemaMeta` 没有这个字段）⇒ 那条不动。

---

## §162 B4.23b `projector.ts`：三个保守标志、两个自建前置件，和两条被自己的判据抓到的真 bug

上游 `packages/boot/app-boot/src/config-schema/projector.ts`（**455 行**）把一棵
ScheMastery 图投影成 JSON Schema 2020-12。它**不执行**任何原生逻辑：不跑 `transform`
回调、不填默认值、不做类型转换、不调插件自己的校验器。它只回答一个问题——
**这条原生约束能不能用 JSON Schema 如实表达**；不能就在 `limitations` 里明说"这段得跑原生校验"。

本片落 `Dsh.Boot.AppBoot`：`SchemaProjector` ＋ `ConfigProjection`（`MissingAcceptance` /
`ConfigProjection` 两个类型），判据落 `Dsh.Boot.AppBoot.Tests`（**45 条**）。

### 一、先造两个轮子，因为上游有两个外部依赖

上游这一片 import 了三样东西，只有第一样在 C# 里有对应物：

| 上游 | 本仓 | 结论 |
|---|---|---|
| `@deepseek-ai/schemastery` 的图 | `Dsh.Schema.SchemaNode` | **可移植**（`meta` 一个字段不缺的做法在 B4.23a 已验证） |
| `ajv/dist/2020.js` | `JsonSchemaMatch`（自建，2020-12 子集） | 封闭子集，比正则解析器好办 |
| （JSON 值模型） | `JsonMap`（自建，有序可共享） | 不能用 `System.Text.Json.Nodes.JsonObject` |

**`JsonObject` 为什么不行**：它要求一个节点只能有一个父亲。而投影里同一个子 schema
会被两个字段共用（递归定义、`properties` 与 `additionalProperties` 指向同一个），
`DeepClone` 也不行——那会把"共用"变成"两份"，`$ref` 的复用就没了。
`JsonMap` 是"有序 ＋ 可共享 ＋ 浅拷贝"的最小对象模型：`Set` 是 upsert（**位置不动**）、
`Copy` 是浅拷贝（子对象共用）、`TryGet` 能分出"键存在且值为 null"与"键不存在"
（`Object.hasOwn` 那条判据要靠它）。
⚠️ **`Dictionary` 的"恰好保序"不是契约**：删键留空槽、下次插入复用槽位，
于是"删 b 再加 b"会落在原位置而不是末尾——所以 `JsonMap` 自己维护 `List` ＋ 槽位表，
不用 `Dictionary` 的枚举顺序。

**`JsonSchemaMatch` 必须先有自己的判据**（13 条）：它在投影器里承担
`acceptsMissing` 的判定（上游 `validator.validate(core, fallback.value)`），
在测试里又承担"投影出来的 schema 认不认某个输入"。**它错了，投影器的判据会跟着一起错**。
它按规范办，有四处容易写反：关键字只约束类型对得上的实例（`{minimum:3}` 对字符串通过）；
`minLength` 数**码点**；`pattern` **非锚定**；`if` 本身从不拒（只决定走哪一支——
写成"不成立就拒"会让 `document.ts` 那条"按插件名选 schema"把所有别的插件都挡掉）。

### 二、三个保守标志，判错的代价都不对称

| 标志 | 含义 | 谁在读它 |
|---|---|---|
| `exact` | 这个节点的 schema 与原生语义**完全**一致 | 自己的 `acceptsMissing`；父节点的 `required` |
| `effectful` | 可能跑回调／归一／是不认识的原生类型 | 父节点的 `exact`；"容器里的 effectful 子节点" |
| `mutating` | 可能把改过的值**写回输入** | `union` 会不会退回 `true` |

`mutating` 与 `effectful` 差的那一格是全片最微妙的地方：**只有容器写得回输入**。
一个裸的 `transform(string)` 改的是自己的返回值，写不回去，于是 `union` 里的 `anyOf` 照旧成立；
而 `transform(object({x: transform(string)}))` 能——前一个分支一旦失败并改了输入，
后面分支看到的就是另一份数据，静态 `anyOf` 会说谎，只能退回 `true` 并报一条 limitation。
两种情况**都必须有判据**：只写"能改写"那一侧时，把 `Mutating` 换成 `Effectful` 的变异照样绿
（M4 证明现在不是这样）。

### 三、两个真 bug，都是判据先红、代码后改

**① 可枚举的对象被当成数组。** `JsonMap` 实现了
`IEnumerable<KeyValuePair<string, object?>>`（为了按键序序列化），于是认数组的那个
`switch` 末尾的 `case IEnumerable` 把它收了进去——`type: "array"` 认下了一个 JSON 对象。
上游用 `type` 区分 `tuple` 与 `dict`/`object`，判错这一格会把对象当元组校验。
**现有用例挡不住**：`JsonSchemaMatchTests` 里那条 `items: false` 对空对象**修复前后都通过**，
只是原因不同——修之前是"元素个数为 0"，修之后是"不是数组"。两种实现合成同一个结果，
判据就只剩装饰（§149 的同一形状）。于是补了一条**专门为这个 bug** 的用例
（`TreatsAnEnumerableObjectAsAnObjectRatherThanAnArray`），把"两种原因"写进备注。

**② 对象节点的隐式默认值不是 JSON。** `SchemaNode.Object()` / `Dict()` 的
`Meta.Default` 是 `Dictionary<string, object?>`（上游是 `{}`），而 `ValidateJson` 只认
`JsonMap` 与 `List<object?>`。后果不是崩，是**静默降级**：每个对象节点丢掉 `default`、
`acceptsMissing` 变成 `unknown`、父对象的 `required` 跟着全空——症状是
**一份缺字段的配置被放过去了**。一次红了 5 条（`PreservesOmissionAndNullAcceptance` /
`DerivesRequiredParentFieldsFromFallbackValidation` / `PreservesEffectiveCachedLazyMetadata` /
`KeepsDescendantLimitationsAtTheirOwningField` / `RetainsVolatileMetadata`），
改法是让"JSON 形状"认 `IDictionary` 与 `IEnumerable`（`Children()` 一处收口）。

### 四、递归：`active` 里必须是**原始节点**

上游的递归检测靠"回到 `active` 集合里那个对象"。lazy 会让这件事变得隐蔽：
`visit(lazyNode)` 把 **lazy 节点自己**放进 `active`，然后 `visit({...inner, meta})` 用的是
**新对象**（所以它不在 `active` 里），于是子树走到那个 lazy 时命中的是**原始** lazy 节点 ⇒
递归成立。本仓用两种缓存键复现这个形状：严格模式一个（每个节点一个不透明 token，
避免与普通模式串味），带 `meta` 覆盖的访问一个（每次新建 token，等于上游的 `{...node}`）。
把这两者混成一个键，症状是 `builder` 被无限调用（递归 schema 直接爆栈）。

⚠️ **`Set` 的写时复制会让上游那条用例在本仓"写不出来"**：上游 `recursive.set('left', recursive)`
是**就地**改共享的 `dict`，所以 `recursive` 随后真的指向自己；本仓 `Set` 返回克隆（`C040`），
`recursive` 永远还是空对象。判据必须改成"先把字段表交给节点、再往里塞"。
**红的是判据的写法，不是实现**——但如果不假思索地照抄上游那两行，得到的是
"`definitions` 空着"这种看起来像实现 bug 的现象。

### 五、`SchemaMeta` 的账（`C224`）与 `ajv` 的原型链（`C225`）

**`C224`（gap）**：上游的 `meta` 是开放对象，键只在被写过之后才存在；本仓是固定字段的
record，`null` 表示"没写"。`projector.ts` 至少五处靠这个区分。退化四处：本地化
`description`（`{en,zh}`）、`badges`、`role` 的第二个参数、`default: null` 与
`default: undefined` 的区别。另两处是推出的近似，方向都往保守倒：lazy 的元数据合并
（内层非默认优先）、`PropagatesMetadata`（外层非默认、内层还是默认 ⇒ 多报一条 limitation）。
上游对应**七条 `it` 在本仓无法表达**，逐条在判据文件类备注里列了落点，**不写"等价替代"**。

**`C225`（accepted）**：上游 `accepts()` 用 `ajv` 默认配置（`ownProperties: false`），
它校验 `properties` 时走**原型链**：`{}` 的 `toString` 继承自 `Object.prototype`、不是
`undefined`，于是 `const({toString:null})` 把 `{}` 判成不通过。JSON Schema 只说
"实例里出现该成员时校验"。**按规范判**，并把这一格写进用例备注（上游要 false，本仓给 true）。
上游自己也踩到过：同一条用例里为了判 `__proto__` 那一格另开了
`new Ajv2020({strict:false, ownProperties:true})`。

### 六、15 条变异全红，两条**故意不写**

```
M1  没有默认值时不再判可缺席        M9  正则可移植性闸门被短路
M2  type 里无限去重（null 写两遍）  M10 lazy 元数据传播只认内外都写了
M3  父对象 required 由"可缺席"推出  M11 volatile 的位置检查反过来
M4  联合分支用 effectful 顶替 mutating  M12 exact 不看本节点的 limitation
M5  元组下限取全部位                M13 字典严格模式只认 strict
M6  数组忽略元素自带的默认值        M14 默认值不再拿去跑校验
M7  对象常量 required 不排除 null 值成员  M15 委托被当成 JSON 值
M8  对象常量的额外成员写成 string
```

**不写**：① 注解成环那条（删掉 `active.Add` 的检查 ⇒ **栈溢出**，进程直接没了，
既不是 RED 也不是 BROKEN，是一条会把整轮跑废的假结论）；② `expressions` 的
`valuePosition=false` 两条（`not` 与 `propertyNames`）——本仓现有用例都不在这些位置
放表达式，改了没有观测量，得等 `document.ts` 把整份文档拼起来才有那个位置。

⚠️ 跑完变异的**第一个动作是重建**：脚本会还原源码但不会重建，紧接着 `dotnet test --no-build`
读到的是最后一条变异（M15）的二进制。这次因此先 `dotnet build --no-incremental` 再跑，
实测 `303 通过 / 2 跳过 / 305 总计`（= 基线 236 + 22 个基础件 + 45 条投影器）。

### 七、下一步

`document.ts`（169 行）：把若干 `ConfigProjection` 拼成一份带 `$schema` / `$defs` /
`x-cordis` 的文档，并放一次 `loaderExpression` 定义。它要**合并 `$defs` 并检测命名冲突**
（每个投影前缀不同，但 `x-cordis.entries[].configRef` 要指对），
另外 `complete` 的算法在这里（`limitations` 非空 ⇒ 该条 `partial` ⇒ `complete: false`）。

## §163 B4.23c `document.ts`：一份能读懂自己局限的 schema，和一个"静默通过"的真 bug

**这一片交付**：`src/Dsh.Boot.AppBoot/ConfigSchemaDocument.cs`（`ConfigSchemaDocument` ＋
`ConfigSchemaEntry` / `ConfigSchemaDiagnostic` / `ConfigSchemaDump` 四个类型），判据落
`test/Dsh.Boot.AppBoot.Tests/ConfigSchemaDocumentTests.cs`（**20 条**），变异脚本
`porting/scripts/mutate_document.py`（**22 条全红**）。上游是 `config-schema/document.ts` **169 行**。

### 一、这一层没有自己的 `describe`

`config-schema.spec.ts` 601 行只有两个 `describe`：`generateConfigSchema`（2 个 `it`）与
`collectConfigSchemas`（40 多个 `it`）。**`buildConfigSchemaDocument` 只在文件头被 `import` 一次，
直接被调用的地方只有 4 处**（第 491 / 556 / 571 / 581 行）。也就是说这一层的判据**散在整条链上**：
绝大多数 `it` 是 `collect → document` 走到底再看 `x-cordis`。

这正是那条老教训的又一例——**"一条 `describe` 不是一个面"**：按 `describe` 数依赖会把这一层
数成 0 条，按 `it` 数又会把它数成 40 多条（其中大半属于收集期）。本片的切法是**按函数**：

| 属于本片（文档决定） | 属于下一片（收集决定） |
|---|---|
| `$defs` 的键序与内容、`entry`/`patch` 的规则表、`dormant` 分支、`complete`、诊断重排与渲染、`unknownConfig` 的回落 | 发现树的遍历、include 展开与补丁索引、`status` 的初值、limitation 文字、`native` 从哪儿来 |

所以判据用**手搭的条目**（`Entry("/0", "server", native: …)`）重现左列，右列留给 `collect.ts`。

### 二、`$defs` 的键序是契约，对照物是黄金输出

上游的 `definitions` 是普通对象，插入顺序就是输出顺序，而 `--dump-config-schema` **逐字节打印**它。
顺序是：固定七条（`loaderExpression` / `entryMetadata` / `entryList` / `patchList` / `unknownConfig` /
`includeConfig` / `includePatch`）→ 每份投影的 `configN` 及其递归定义 → `entry` → `patch`。

这一条**不是从实现里读出来的**，是从上游 `apps/cli/tests/expected/dump-config-schema.json` 里
读出来的（`$defs` 键列表、`x-cordis` 五键、顶层八键、`entryMetadata` 的八项、`includeConfig` 与
`includePatch` 的键序都在那份文件里能逐字看到）。`x-cordis.entries[]` 的键序同理——
`path, id?, name?, status, configRef`——但 **`tree` 的位置那一格是推的**：黄金输出里没有带 `tree` 的行，
而 `collect.ts` 是在 `{ path, id?, name?, status }` 之后补 `entry.tree`、文档层再补 `configRef`，
所以 `tree` 在 `configRef` **之前**。备注里写明了这一点，不把它说成"实测"。

### 三、三张规则表，各有各的"两侧"

**① `entry`**：每个插件名一条 `if { properties: { name: { const: X } }, required: ['name'] }`。
同名有多种解析时，`config` 的判据是 `anyOf` 里那几条 `$ref` 的**并**——模块解析取决于条目所在的树，
文档层不知道哪一份会被用上，所以既不随便挑一个，也不要求全满足，并让整份文档 `complete: false`。
规则里还嵌了一条 `dormant`：

```
then: { if: { properties: { disabled: { anyOf: [{const:true}, $ref loaderExpression] },
                           group: { not: { const: true } } },
             required: ['disabled'] },
        else: { …config 的 anyOf…, required: ['config'] },
        then: …同一个 validated… }
```

三个名字（普通插件 / `cordis:group` / `cordis:include`）**都要打**：只判普通插件时，
「休眠的容器不建子节点 ⇒ 子节点的声明也不校验」那半条（`if (!choices.All(trees.Contains)) then.then = validated`）
根本走不到。反过来还要一条**"不拒绝缺席的投影不产生 `dormant` 分支"**——少了它，
把 `requiredConfigs` 写成恒真也能让前者全绿。

**② `patch`**：对**根树当前索引**里的每个 id 生成一条规则，三条件缺一不可：id 相等、**不是 insert**、
**name 为空或等于原名**。第三条是"改名补丁按新名字走"，否则一份改了名的补丁会被按旧 schema 判死。
索引里有一条目标、但收集结果里没有它（`outputByEntry` 查不到）时回落到 `unknownConfig`；
目标条目**没有字面插件名**时干脆不生成规则——留着旧约束同样错。

**③ `complete`** 是三段 `&&`：没有 error 级诊断、没有 `partial`/`unsupported`/`error` 条目、
没有同名多解析。§160 M8 的同形（"与"条件的判据必须让每一条都成立），所以三条**分别**打一遍，
另加两条对照：只有 warning 不算缺陷、`absent` 不算缺陷（否则"这个插件没声明 Config"会被当成坏消息）。

诊断最后按条目位置**稳定**重排（无 `path` 的排最前，上游给它们位置 `-1`）。这里有一个夹具坑：
**同一个循环推出来的诊断本来就跟条目同序**，于是"删掉排序"读不出差别——第一版夹具就是这样，
排序其实没被判。改成往调用方的诊断里塞一条**带 `path` 的**（它先于循环推入、却属于后面那个条目），
排序才有观测量。

### 四、一个真 bug：两套引用表示一混，就是一条"静默通过"

第一轮跑下来 19 条里红了 9 条。探针（把 `$ref` / `anyOf` / `else` 分支逐层拿去求值）一路 True，
只在**整条规则**上 False——于是把规则打印出来看，`$ref` 是：

```json
{ "$ref": "#/$defs/#/$defs/entryList" }
```

`Ref(name)` 收的是**裸名字**（`Ref("entryList")` → `#/$defs/entryList`），而 `choices` 里存的是
**完整引用**（`#/$defs/entryList` 本身）；两处一混就把前缀拼了两遍。上游那里恰好不会错，因为
`ref()` 只收裸名字、而 `choices.map(reference => ({ $ref: reference }))` 是**直接**塞引用——两套表示
在源码里长得不一样，混不起来；本仓把它们都写成了 `Ref(...)`，看着一样了，语义却相反。

**为什么这个 bug 特别值得记**：悬空 `$ref` 在 JSON Schema 里**不是错误**，是**静默通过**（本仓的
`JsonSchemaMatch` 也这么实现：解析不到就 `return false`，只是拒绝，不抛）。如果判据只判"文档长得对不对"，
这条永远绿；判据必须是"拿一份真值去跑"。同一族的还有"递归投影的 `$defs` 没并进文档"——那更隐蔽，
因为根值本身就是一条 `$ref`，所以判据要拿一份嵌套值真的跑一遍，不能只数 `$defs` 的键。

### 五、`C226`：载体差，不是行为差

`buildConfigSchemaDocument` 上游是 `async`（`await import('ajv')` ＋ `await createPatternCheck()`）、
条目是**就地改写**（`const { native, ...output } = entry` 之后给 `output.status` / `output.configRef` 赋值）、
缓存是 JS `Map`（按引用认键）。本仓：`Build` **同步**（投影器由调用方传入，不给就 `new`，与上游
"每次生成一份独立投影状态"一致）、条目是 `class` ＋ `init` 属性另造输出对象、
`outputByEntry` **显式**用 `ReferenceEqualityComparer.Instance`。最后这一项不能省：
换成值相等会在"两行结构一样"时把补丁约束挂错行——上游靠的是 `Map` 的身份语义，
而 C# 里 `class` 的默认相等恰好也是引用（这一点**侥幸**，写下来才不是侥幸）。

### 六、22 条变异全红，两条不写，一条判红了却不作数

```
M1  完整引用又走一遍 Ref（本片真发生过的 bug）  M12 诊断不按位置重排
M2  补丁 config 引用走 Ref                    M13 诊断 path 缺席也写 null
M3  树身份写反                                M14 诊断级别恒 warning
M4  无 native 回落成 entry 而不是 unknownConfig M15 投影失败不改条目状态
M5  名字表不看有没有名字                      M16 投影自带的 $defs 不并
M6  acceptsMissing 判反                       M17 补丁规则不看 insert
M7  缺席即拒不进 requiredConfigs              M18 tree 排到 configRef 之后
M8  非容器才加 then 那半条去掉                M19 entryMetadata 少一个键
M9  多解析的 warning 不推                     M20 unknownConfig 文案改一个字
M10 complete 不看 error 诊断                  M21 patchList 的 items 指向 entry
M11 complete 不看条目状态
```

**不写**：① `targets` 里跳过"没有名字"的目标——删掉它只会生成一条 `enum ['', null]` 的规则，
而"未知配置"本身就接受一切，判据读不出差别（要有观测量得先有一条"名字缺失 + 已知 config"的落点，
上游也没有）；② `positions` 取"最后一次出现"而不是第一次——只有两条条目共用同一个 `path` 时才分得出来，
而上游的 `path` 由发现树保证唯一。

**判红了却不作数的那条**：想把"不改写调用方列表"变异掉，于是把
`new List<…>(initialDiagnostics)` 换成硬转 `(List<…>)initialDiagnostics`。结果 **19 条用例红了**——
但红的是 `InvalidCastException`（夹具传进来的集合表达式是数组，不是 `List`），**不是判据在判**。
按纪律作废并记进脚本头注：这条不变式由**参数类型** `IReadOnlyList<>` 保证，本仓代码里没有可变异的分支。

**这一轮还踩了一个新坑（第五个"假结论来源"的变种）**：变异脚本跑到一半被硬杀（`taskkill /F` 让 SIGTERM
处理器跑不到），源码停在某条变异上，而我只删了锁文件、没还原——下一轮验基线时红了 1 条，那条红是
**上一轮的 M14 留下的**，不是判据坏了。修法：`run_all()` 在验基线**之前**先从 `PRISTINE` 还原
（pristine 才是"本来该有的样子"），并在头注里写明为什么。

还有一处**预测错了**：§162 末尾写"`document.ts` 要合并 `$defs` 并检测命名冲突"。实际**不需要检测**——
每个投影的前缀是 `config<N>`（`N` 是已投影的份数），它自己的定义再带 `<prefix>Recursive<N>`，
天然不撞。照那句预测去写会多一段永远走不到的分支（§161 那种"永远到不了"的第二个例子）。

### 七、下一步

`collect.ts`（249 行）：发现树 `walk` / `walkInclude`、`carrier` 的三种身份判定（`Group` / `Include` /
`EntryGroup.key`）、模块 import、`ancestors` 环检测、`applyEntryPatches` 的告警转发、末尾的
`indexTargets`（根树补丁索引，后到覆盖先到）。**它是这条线最后一块有难度的**——上游
`describe('collectConfigSchemas')` 那 40 多个 `it` 几乎全部落在它身上。之后 `index.ts`（36 行，
`generateConfigSchema`：profile bundle 诊断 ＋ `composeEntries` ＋ `createRuntimeResolution`）与
`--dump-config-schema` 的 CLI 壳（48 行）就只剩接线。

⚠️ 报数时注意：这一轮临时写的扫描脚本用了 `ls */bin/**/*.Tests.exe`，而
`Dsh.TestSupport.SessionSnapshot` 的 exe **没有 `.Tests` 后缀** ⇒ 整份被跳过、合计少 7 条。
枚举**产物**和枚举**工程**是两件事，都得按 csproj 走（`11-test-baseline.md` 第 41 次那一段记了判据）。

## §164 B4.23d `walkInclude`：一份文件的两个读者，和一条"以它开头"的假绿

**这一片交付**：`src/Dsh.Boot.AppBoot/IncludeInspection.cs`（`IncludeInspector`，上游 `collect.ts`
里的 `walkInclude` ＋ `includePatches` / `entryList` 两个校验器），判据落
`test/Dsh.Boot.AppBoot.Tests/IncludeInspectionTests.cs`（**14 个方法 / 31 次执行**），变异脚本
`porting/scripts/mutate_include_inspection.py`（**20 条，20/20 全红**）。差异登记 `C227`。
顺手把 `EntryDocument.TryRows` 从 `internal` 提到 `public`（第二个调用方就是这里）。

### 一、为什么先切 `walkInclude` 而不是 `walk`

`collect.ts` 249 行只有一个函数对外（`collectConfigSchemas`），里面是五个闭包：`carrier`、
`walkInclude`、`walk`、`indexTargets`、`report`/`warn`。按**函数**数依赖，`walkInclude` 只依赖
`includePatches` ＋ `entryList` ＋ `applyEntryPatches`（都已在仓），反过来 `walk` 依赖 `walkInclude`
（`kind === 'include'` 时调它）——所以展开器先落地，`walk` 之后接上时不必回头改它。

上游落在这两个校验器与 `walkInclude` 上的 `it` 一共 **11 条 ＋ 1 条共用**（`it.each` 展开后
**26 次执行**）：读文件 1、initial 1、环/缺文件/坏正文 1、坏正文不漏值 2、读失败 2、环（链接）1、
非字面量配置 7、动态补丁结构 6、`group: null` 1、合成失败 3、被跳过的插入 1，另外
"畸形子行保留兄弟"那 1 条一半在这边。本片钉住 **24 次**，明确不做 2 次（链接环 / interception），
理由在 `C227` 与脚本头注里。

### 二、它是"第二个读者"，所以必须有与两侧无关的对照

启动路径上读同一份文件的是 `EntryFileTree`（`Dsh.Config`），它建树、会写盘、还会热重载；本类不建不写。
两份实现读同一个格式，是本仓自己那条纪律的例外——**"同一条规则两处实现时，第二份要配一条不依赖任何
一侧的判据"**。这里那条判据是 `ReadsTheSameRowsAsTheBootTree`：同一个文件分别过 `EntryFileTree` 那条
读法（`JsonConfig`/`YamlConfig` ＋ `EntryDocument.Parse`）和本类，逐字段比对行。任一边少读一个键
（比如看见 `group: true` 却没把子行读成行）都会在那一格露出来。

两条实现真正的分歧只有一条，且是刻意的：**文件缺席时上游的插件会把 `initial` 写出去，本类只在内存里展开**。
上游为这条专门写了一个用例名（`expands initial entries in memory without writing missing include files`），
判据也照它写：展开完再 `File.Exists` 一次，必须是 `false`。

### 三、四件容易做错、错了不报错的事

**① 子行的基址是 include 文件自己的目录。** 上游 `new URL('.', pathToFileURL(filename)).href`；
本仓 `Path.GetDirectoryName(filename)`。用父目录会得到一个只在嵌套两层以上才暴露的静默错误（M2 一次红 3 条）。

**② 环检测的集合必须 `try/finally`。** "同一个文件被两处 include"是合法的，只有"自己包含自己"是环。
少了 `finally` 里的删除，一次失败会让那个文件在本次收集里永远被当成环——上游 `ancestors.add/delete`
就是为这条写的（M3）。

**③ 路径解析不能用 `Path.Join`。** 它不处理"第二个参数是绝对路径"（给 `E:/a/E:/c`），而 include 的
`path` 完全可以是绝对的。对应物是 `Path.GetFullPath(path, baseDirectory)`（M9）。

**④ `initial` 的缺席与 `null` 是两句不同的话。** 缺席 ⇒ `include file not found: …`；写了 `null` ⇒
`expected a literal entry list; …`。本仓用一个私有哨兵 `Absent` 把两者分开（`null` 表示"写了空"）。
上游靠 `=== undefined` 天然分开，本仓的 `object?` 不行，这条得自己补（M6 与 M15 各打一侧）。

### 四、两趟校验：字面量归字面量，合成归合成

`includePatches` 只拦"是不是字面量"（列表、映射、`id`/`name`/`group` 的字面量性、`insert` 是数组），
元素内容读不出来是 `applyEntryPatches` 的事。两句话对用户的意义完全不同：一句是"你写了个表达式，
schema 不执行它"，一句是"这棵树看不见了"。本片照这个切分：`ValidatePatches`（前一趟，在文件读到之前
不跑）与 `Compose`（后一趟，`FromData` ＋ `Apply` 都在里面）。

**表达式必须拦在第一趟**，因为第二趟的报告里有键名与值，而表达式源里可能写着用户的秘密——
上游用例名就是 `without printing its expression`。判据也因此有两半：消息逐字相等 ＋
`DoesNotContain("PRIVATE_CONFIG_SECRET")`。

### 五、`M7` 的一次假绿：判据写成"以它开头"

"解析器的原话不进诊断"这条判据第一版写的是
`Assert.StartsWith("invalid YAML include ", message)`。变异把消息改成
`invalid YAML include <file>: {error.Message}` 之后**它照样绿**——"以它开头"允许后面追加任何东西。
改成**逐字相等**才红。

这一条值得单独记：**用户可见的那句话要整句钉住**（§148 的老账），而"前缀"是一种看起来钉住了、
其实只钉了左边界的写法。顺带一个反直觉的收获：`YamlConfig` / `JsonConfig` 的解析器原话**本来就不含**
配置值（YamlDotNet 只说行列、`System.Text.Json` 只给位置），所以"秘密外泄"那条断言在本仓
**永远是绿的装饰**——它挡不住任何变异，真正判住这件事的是那句逐字相等。

### 六、变异：20 条，20 条全红

| 通道 | 打到的判据 |
|---|---|
| M1 / M13 / M18 | 配置缺席的消息、补丁列表的形状、后缀消息里的 JSON 引号 |
| M2 | 子行基址（一次红 3 条：嵌套、绝对路径、相对路径） |
| M3 / M4 | 环集合的删除、环消息里的文件名 |
| M5 | 读失败的过滤条件（权限错误混成"文件不存在"） |
| M6 / M15 | `initial` 的两侧：`null` 当成缺席、缺席当成 `null` |
| M7 | 解析器原话进诊断（改判据之后才红，见第五节） |
| M8 | 后缀白名单（一次红 13 条，因为夹具全用 `.yml`） |
| M9 | `Path.Join` 代替 `GetFullPath(path, base)` |
| M10 / M17 | 补丁告警不转发、原始补丁整体不应用 |
| M11 / M12 / M14 | `group` / `id` / `insert` 元素的字面量性 |
| M16 / M20 | 合成失败消息的后半句、源不是数组当成空表 |
| M19 | 已成形 `EntryFileTreeOptions` 被拒 |

**三条不写**（"本仓造不出差别"，不是"判据没判住"）：目录链接造成的环（没有 `realpath`）、
`interception.dispose()`（没有拦截可释放）、"插到不存在的 id 上、于是畸形插入元素根本没被看过"
（本仓的 `insert` 是强类型列表，门口就拒）。三条都在 `C227` 与脚本头注里写明。

### 七、下一步

`walk`（55 行）：`carrier` 的三种身份（**当时预判**本仓只剩两种：引用等于表里的 `cordis:group` /
`cordis:include`，而"未识别载体"那条分支在上游是抛错、在本仓不可表达。**§165 实测下来这个预判错了一半**：
载体标记必须自己做，而"认不出"那一格跟着一起变得可表达了——见 §165 第二节）、
`status` 的五态与 `absent` 初值、`entryList(config)` 的组递归、`dormant` 那条"禁用且非容器 ⇒ config 可缺席"、
`indexTargets`（根树 id 索引，后到覆盖先到，读不到的 id 要 **delete**），最后接
`ConfigSchemaDocument.Build`。之后 `index.ts`（36 行）与 `--dump-config-schema` 的 CLI 壳（48 行）只剩接线。

## §165 B4.23e `walk`：载体身份必须自己做，和一条弄不红的判据

**这一片交付**：`src/Dsh.Boot.AppBoot/ConfigSchemaCollection.cs`（`ConfigSchemaCollector` ＋ 私有的 `Run`，
上游 `collect.ts` 的 `walk` 55 行 ＋ `indexTargets` 11 行 ＋ 收集入口那几行），判据落
`test/Dsh.Boot.AppBoot.Tests/ConfigSchemaCollectionTests.cs`（**16 个方法 / 18 次执行**：15 条 `[Fact]`
＋ 1 条 `[Theory]` 的 3 行），变异脚本 `porting/scripts/mutate_collection.py`（**24 条，24/24 全红**，
且**跨三个文件**）。顺手给 `Dsh.Cordis.Plugin` 加了 `Carrier`（`TreeCarrier` 四态），
`Group.Define()` 与 `EntryFileTree.Define(…)` 各设一个值。差异登记 `C228`（**gap**，见第六节）。

### 一、切片：`collect.ts` 只剩三块，这一块最大

上游 `describe('collectConfigSchemas')` 是 **39 个 `it` 块**（`it.each` 展开后 50 次左右），
这一片吃 **15 个块**（另有一条只取它由收集层决定的那一半）。按**函数**数的结果：

| 函数 | 行数 | 落点 |
|---|---|---|
| `carrier` ＋ 两个校验器 ＋ `walkInclude` | ~78 | ✅ §164（`IncludeInspector`） |
| `walk` ＋ `indexTargets` ＋ 入口 | ~66 | ✅ 本片 |
| `buildConfigSchemaDocument` | 169 | ✅ §163 |

**9 个块在本仓不可表达**，逐条都在判据文件类备注或脚本头注里写明：`does not invoke native validation…`
（`SchemaNode` 没有 `toJSON`/resolve 钩子可挂）、`reports non-Error lazy builder failures…`（C# 异常都是对象）、
`recognizes external canonical Include/Group…` 两条（跨副本，`C227`）、`keeps valid siblings…` 与
`keeps healthy group and include siblings after malformed child rows` 两条（畸形行，`C227` ③）、
`does not validate contents of an insertion that Loader skips`（`insert` 是强类型列表）、
`does not retain a stale patch constraint after an invalid duplicate-id row`（同上）、
`releases interception…`（无拦截）。**不写它们不是偷懒**：写了也只能写成"本仓不会有这个输入"，
那是一种永远绿的装饰。

### 二、载体身份：§164 的预判错了一半

上一节末尾我写过"`carrier` 的三种身份在本仓只剩两种，'未识别载体'那条分支不可表达，不写"。
**实际做下来：载体标记必须自己做，而"认不出"那一格跟着一起变得可表达。**

上游的判定是三步：`plugin === Group` / `plugin === Include`（**引用相等**，比的是模块导出那个类对象）
⇒ 否则看 `plugin[EntryGroup.key]`（`Symbol.for('cordis.group')`，`Group`/`Include` 两个类上都写着
`static readonly [EntryGroup.key] = true`）⇒ 有标记但两个都不是 ⇒ **抛**"unrecognized Loader tree carrier"。

本仓的两步都塌了：

**① 引用相等不成立。** `Group.Define()` 每次调用都 `new Plugin(...)`——它不像 JS 那样"模块只实例化
一次、导出就是那个唯一的类对象"。于是"这个插件是不是组"**不可能**用 `ReferenceEquals` 判：
表里注册的那份与行里解析出来的那份是**同一个对象**（`IPluginSource` 从表里取），
可一旦宿主用两个不同的 `Define()` 结果注册了两个名字（上游那条 `group-package` 别名用例正是这个形状），
引用相等就判不出来。

**② 但没有标记就只剩名字，而名字不是身份。** 上游那条用例
`walks native groups but not ordinary plugin config arrays` 里，一个**名字叫 `group-package`** 的插件
就是原样的 `Group` 类 ⇒ 它的 `config` 要被当成子行。按名字判（`name is "cordis:group"`）会漏掉这种别名，
而漏掉的后果是"子树里的行一条都不在 schema 里"，**不报错**。

所以标记落到 `Plugin` 上：

```csharp
public enum TreeCarrier { None, Group, Include, Unrecognized }
public TreeCarrier Carrier { get; init; }   // Plugin 上，默认 None
```

`Group.Define()` 设 `Group`，`EntryFileTree.Define(…)` 设 `Include`。这两处是本仓唯一会自动带上标记的地方，
对应上游那两行 `static readonly [EntryGroup.key] = true`。

**③ `Unrecognized` 这个值不是凑数。** 它是"标了是载体、但不是这两种"——上游那条 `throw` 的落点。
本仓的插件是委托（`C036`），没有"继承载体基类就自动带标记"这条路径，于是这一格只能由**声明方自己写**。
写自定义载体的人不写它，症状与上游忘了写 `static [EntryGroup.key]` 一模一样：子树静默不收集。
写了它，收集层就报一句 `unrecognized Loader tree carrier; use cordis:group or cordis:include for native
child collection`——**判据钉的就是这一句**（`ReportsUnrecognizedCarriersInsteadOfOmittingTheirChildren`）。

顺带一个位置问题：`TreeCarrier` 只能住在 `Dsh.Cordis`（`Plugin` 在那儿），而它读起来像
`Dsh.Loader` 的概念。分层的方向没被破坏（`Plugin` 是声明的形状），代价是这个名字出现在低一层，
类备注里写明了它对应的上游标记。

### 三、三种失败的去处不同，第三条不许改 `status`

这是本文件最容易做错的一处，因为它**看起来不一致**：

| 失败 | `status` | 诊断 | 上游依据 |
|---|---|---|---|
| 解析声明失败（不认识的插件名 / 源自己炸了） | `error` | error，带 path | `catch` 里两个都写 |
| 声明了 `Config` 但不是原生节点 | `unsupported` | error，带 path | `entry.status = 'unsupported'` ＋ `report` |
| **载体认不出 / 子行读不出来** | **不动**（`absent` 或 `schema`） | error，带 path | **`carrier()` 那个 try 不碰 `entry.status`** |

第三条是上游的原样行为，也是它的道理：那一行的**声明**是好的（它可能连 `Config` 都没有），
坏的是"它下面那些行看不见了"。写进 `status` 会让"这个插件没声明 Config"与"这棵树读不动"
变成同一个词，而 `x-cordis.complete` 的三个条件里这两个的处置并不相同。

判据把它当**两件事**分别钉：M12 让载体失败的 `catch` 顺手把 `status` 改成 `error`（红在
`ReportsUnrecognizedCarriers…` 的 `Assert.Equal(Absent, entry.Status)`），M13 让"认不出"不抛
（红在同一个用例的 `Assert.Single(diagnostics)`）。**两条各打一侧**，只写一侧删判断照样绿。

### 四、`dormant` 的四个条件

```csharp
row.Config is null && row.Group is not true && (row.Disabled is true || row.DisabledExpression is not null)
```

四个条件对应四句不同的话，**写反任何一个都不报错**（只是少报或多报一条诊断）：

- **`row.Config is null`**：没写 config。写了 config 的行永远要往下走（哪怕它被禁用——上游照样读它）。
- **`row.Group is not true`**：`group: true` **强制**它被初始化。上游 loader 的 `get disabled()`
  第一行就是 `if (this.options.group) return false`——容器恒为启用，于是"禁用"在它身上不成立，
  config 就不能缺。这一条是 `dormant` 里唯一"反直觉"的：一个被禁用的组**仍然**要求 config。
- **`Disabled is true`** 与 **`DisabledExpression is not null`**：表达式求不出值 ⇒ **不能保证**它会被
  初始化 ⇒ 也就不该要求 config。把它当成"没禁用"会要求 config，于是一条
  `disabled: !!js …` 的组行会被报"config 缺了"，而它其实可以不写。

`RecordsDormantCarriersAsChildlessTreesAndNamesTheMissingConfigOtherwise` 一次判四条（M5/M6/M7/M8
各红其中一条），并且**两句消息分别钉住**：`entry list config is missing` 与
`include config is missing`——缺的是一个组的子行，还是一个 include 的文件名，用户要往两个地方补。

### 五、`indexTargets`：后到覆盖、读不到要删、按引用认行

三句话，每句一个判据：

**① 后到覆盖先到。** 同一个 id 出现两次时，补丁约束指向**最后一个**。
判据不读 `$ref` 字符串（那会变成"我生成的东西与我期望的字符串相同"），而是**拿生成的文档当校验器**
真跑一遍：`same` 落在 `/1`（string）身上 ⇒ `{id:'same', config:'value'}` 通过、`config:3` 被拒。
M20 把 `_targets[id] = entry` 改成 `TryAdd`（先到先得）⇒ `config:3` 变通过 ⇒ 红。

**② 读不到的 id 要删。** 一个 `group: true` 但**不是载体**的组：索引会走进它的 `config`（用户以为
那里的 id 存在），而 `walk` 不会——那是"用户以为存在的 id"与"实际收集到的行"之间唯一的裂缝，
所以 `else _ = _targets.Remove(id)`（M17 把它改成 `ContainsKey` ⇒ 红）。

**③ 按引用认行，不是按值。** `EntryOptions` 是 `record`，默认相等是**值相等**。而 `_byOptions`
是从"行"到"条目"的桥：`walk` 里写进去的是**那一行对象**，`indexTargets` 读的是同一批对象。
换成值相等，一个**结构完全一样、但从没被走过**的子行会被认成别处那个走过它——补丁于是留下一条
指向早已走不到的路径的约束。判据故意让那个子行与 `/0` 逐字段相同（`{id:'same', name:'number'}`），
M18 去掉 `ReferenceEqualityComparer.Instance` ⇒ 红。

⚠️ 这一条与 §163 的 `outputByEntry` 是同一条纪律的两个落点（那边按引用认**条目**，这边按引用认**行**），
而两处都只有"让两份结构一模一样"才判得出来。

### 六、`C228`：`group: true` 这个窄口

写夹具时撞出来的：上游的行是结构化类型，`{ name: 'cordis:group', config: [{ name: 'x' }] }` 里那段
`config` **天然**就是一批 `EntryOptions`，所以"这一行是不是容器"只取决于解析出来的插件。
本仓的 `EntryDocument.ParseRow` 只在行上写着 `group: true` 时才把 `config` 那段数组读成
`EntryOptions`——于是 `cordis:group` 不写这个键，`config` 就还是"字典的列表"：

- 启动期 `Group.ParseConfig` 只收 `IReadOnlyList<EntryOptions>` ⇒ 抛；
- 收集期 `EntryList` 只收同一个类型 ⇒ 报 `expected a literal entry list; config expressions are not evaluated`，子行不展开。

两个入口**一致**，这是好消息；与上游不同，这是坏消息，所以登记成 **gap**（`C228`），不登记成"已接受"。
修法不是猜（"config 是一段映射数组就当成行"会把普通插件的对象数组读成子行），而是把"要不要按行读"
从配置文件前端挪到"先解析插件、再由载体决定"——`Dsh.Config` 与 `Dsh.Loader` 的接缝，需要单独一片。
判据 `ReportsAGroupWhoseChildrenWereNeverReadAsRows` 钉住现状，**改那一处的人会撞到它**。

顺带一句：`group: true` 在上游还有两个别的用途（容器恒为启用、config 变化必定重建），所以这个键
本来就该写——问题只在"不写就整段读不出来"这一格。

### 七、一条**弄不红**的判据

`UsesTheLastRootTreeIdAndKeepsIncludeLocalIdsOutOfTheIndex` 里那条
`Assert.False(config: true)`（boolean 是 include 内部那个 `same`，不许进根树索引）**任何变异都弄不红**。
理由是结构性的：include 子行的 `config` 不是一份行列表（它是文件名 ＋ initial），所以
`indexTargets` 那段 `row.IsGroup && row.Config is IReadOnlyList<EntryOptions>` **够不到**它们。
没有可改的代码 ⇒ 没有可写的变异。

它是**给将来改动留的护栏**（有人把 include 的子行也塞进 `_byOptions` 就会红），不是给现在这段代码的判据。
写在这里是因为账要平：24 条变异覆盖不到它，别在报"全红"的时候把它算进去。

### 八、变异：24 条，24/24 全红（跨三个文件）

| 通道 | 打到的判据 |
|---|---|
| M1 / M23 | 组行认出来却不往下走、`Group.Define()` 丢标记（各红 5 条） |
| M2 | 组的子行基址重置成 profile 根 |
| M3 / M4 | 组与 include 的段名（`/config` 与 `/include`） |
| M5 / M6 / M7 / M8 | `dormant` 的四个条件各打一条 |
| M9 / M10 / M11 | `absent` / `unsupported` / 那句话 |
| M12 / M13 | 载体失败改不改 `status`、认不出的载体抛不抛（同一用例的两侧） |
| M14 / M15 | 空名字进文档、缺 id 写成空串 |
| M16 / M20 | 行→条目那张表不收、索引先到先得 |
| M17 / M18 / M19 | 索引不删、按值认行、索引不进组（三条都红在同一个用例上） |
| M21 | 诊断列表别名调用方那个（判据是**入参长度**，不是返回値——`Build` 反正会重排出一个新列表） |
| M22 | 子行的失败被吞掉（红 6 条） |
| M24 | `EntryFileTree.Define(…)` 丢标记（红 7 条） |

**五条不写**，都在脚本头注里逐条写了理由：跨副本载体（`C227`）、畸形行那四个失败分支＋
`if (!record(row)) continue`（名义类型）、"include 内部 id 不进索引"（第七节，没有可改的代码）、
`interception.dispose()`（无对应物）、`_ancestors` 改成每次新建（红的方式是**栈溢出**，不是断言失败）。

**M22 / M23 / M24 分别红了 6 / 5 / 7 条**，这在本片是好事：它们打的是"结构性的一句话"（失败被吞 / 标记丢了），
而每一处都有一条用例在等它。反过来看**每条用例至少被一条变异约束**：18 次执行里，
只有第二节那条 `ReportsAGroupWhoseChildrenWereNeverReadAsRows` 仅由 M1/M22/M23 顺手带上——
它是 `C228` 的现状钉子，不是新行为。

### 九、一次不明原因的单条失败（记账，不是结论）

收批复验的**第一次**跑（紧跟在 `dotnet build Dsh.slnx --no-incremental` 之后、变异脚本刚跑完的同一棵树里）
报 `Total: 374, Failed: 1`。**详情没留下**——我当时只 `tail -3` 取了汇总行，`[FAIL]` 那一段没进日志。
这是流程错误，不是运气问题：抓偶发的前提是"让详情必然留下"（`--logger trx` 或整份输出落文件），
我照抄了以前只看汇总行的习惯。

之后同一棵工作树、同一份二进制连跑 **20 次全绿**（`Failed: 0`，每次 `Total: 374 / Skipped: 2`）：

- 紧接重建后 3 次；
- 再 5 ＋ 10 次（每次整份输出留档）；
- **重建该工程 → 立即跑** 两轮（专门试"刚写完二进制就跑"这个条件）。

能想到的三种解释都**没能复现**：① 变异脚本的 `restore()` 只还原 `.cs`、不重建，重建后应该干净
（`git status` 也只显示本片自己的改动）；② 那条用例依赖前一次跑剩下的临时目录——`TempRoots`
每次 `NewRoot()` 都是新的 GUID 目录，`-parallel none` 也没有并发互踩；③ 文件链接／junction 那条
（`Skip` 仍是 2，说明没翻面）。

**结论：查不到根因，按"未查到"记账。** 不计入基线（基线的 374 来自 20 次全绿的实测），
也不写"已修复"。下次它再出现时**先把整份输出留下来**再谈。

### 十、下一步

`collect.ts` 只剩 `index.ts`（36 行）与 `--dump-config-schema` 的 CLI 壳（48 行）：前者是
`generateConfigSchema`（`skippedBundles` 的 error 诊断 ＋ `composeEntries` ＋ `createRuntimeResolution`
＋ 调本片这个收集器），后者是 `apps/cli` 里那几十行接线。`index.ts` 的判据是上游
`describe('generateConfigSchema')` 那 **2 个 `it`**（ordered composition / resolution 失败时不开始收集），
落点应当在 `Dsh.Boot.AppBoot.Tests`（`ConfigSchemaGenerator`）——本仓没有 `installRuntimeInterception`，
"失败不开始收集"那一半要换成"解析源抛 ⇒ 一条诊断都不产生"的等价形状，**别照抄**。

之后是 `startup-diagnostics`（前置：`util.inspect` 子集）、架构护栏 0/6、B3 循环与工具、B3.5 MAF、B5。

## §166 `generateConfigSchema`：两条诊断的两级，和一件本仓还没有的东西（B4.23f）

**这一片交付**：`src/Dsh.Boot.AppBoot/ConfigSchemaGeneration.cs`（`ConfigSchemaGenerator` ＋
`ConfigSchemaGenerationSeams`，上游 `config-schema/index.ts` **36 行**），判据落
`test/Dsh.Boot.AppBoot.Tests/ConfigSchemaGeneratorTests.cs`（**5 个方法 / 5 次执行**），
变异脚本 `porting/scripts/mutate_generation.py`（**16 条，16/16 全红**，只动一个文件）。
差异登记 `C229`（**gap**：插件源必填，因为仓内没有「包表 → 插件源」的实现），见第七节。

### 一、切片：36 行里有三行是「别人的」

上游这个函数只有两个 `it`（`owns ordered composition, skipped-bundle diagnostics, and runtime
resolution without mutating layers` 与 `propagates resolution setup failure without starting collection`），
36 行里真正属于它的只有四件事：

| 上游那几行 | 本仓 | 状态 |
|---|---|---|
| `for (const { packageName } of profile.skippedBundles)` → error 诊断 | `GenerateAsync` 前半 | ✅ 本片 |
| `composeEntries(layers, message => diagnostics.push({level:'warning', …}))` | `EntryComposition.Compose` | ✅ §138 已有 |
| `await createRuntimeResolution({ installAnchor, profile })` | 接缝（默认接 `ProfileResolution.CreateRuntimeResolution`） | ✅ 本片 |
| `collectConfigSchemas(profile, entries, resolution, diagnostics)` | `ConfigSchemaCollector` | ✅ §165 已有 |

**上游两条 `it`，本仓 5 次执行。** 第一条一次断了六件事，本仓按「失败时要能一眼看出是哪一件」拆成四条：
合成与诊断（A）、包表那一次调用（C）、层不被改写（D）、以及一条**本仓自己补的**「不读 `profile.layers`」（B）。
第二条是 E（包表失败 ⇒ 一个插件源都不打开）。**拆开不是加分**：一条 `it` 里六个断言，红了以后
`Failed: 1` 只告诉你有问题，不告诉你是哪一件；上一片（§165）那条「一条 `describe` 不是一个面」
说的是同一件事的另一半。

### 二、两条诊断的级别不同，顺序也是契约

同一份 `diagnostics` 里混着两种来源，**级别不同、追加时机不同**：

- **被跳过的 bundle ⇒ `error`**，而且**没有 `path`**。它不属于任何一行（那是"这个 bundle 没装上"），
  所以进不了按条目位置的重排（`path` 缺席的诊断排在 `-1`）；它让整份文档 `complete: false`——
  一个 bundle 没装上，这份 schema 就确实少了一块。
- **合成期的告警 ⇒ `warning`**，同样没有 `path`（那是补丁自己的事）。少打一条补丁会让 schema 少一条约束，
  但其余部分仍然成立，所以它**不能**把 `complete` 拉下来。

**顺序**：bundle 的 error 在 `composeEntries` **之前**追加，于是用户先看到"缺了一个包"、再看到
"某条补丁没打到"。两条都没有 `path`，末尾那趟稳定排序不会换它们，顺序全靠追加时机——
M3（不报 bundle）与 M4（丢掉告警）各打一侧，红的是同一个用例的不同断言。

⚠️ **包名要过 `JSON.stringify`**（本仓 `JsJsonText.Quote`）：名字里带引号或反斜杠时，
整句话仍然得是**一句**可读的话，而不是被名字里的引号截断。M1（去掉 Quote）与 M15（少一个句点）
一起把这条消息钉成**整句相等**——上一片那条「`StartsWith` 允许后面追加」的假绿就是这么来的（§164）。

### 三、包表在收集之前算，而它的失败只有一种观测量

上游那条 `propagates resolution setup failure without starting collection` 断的是
`expect(installRuntimeInterception).not.toHaveBeenCalled()`——也就是「一个插件都还没开始加载」。
本仓没有那个拦截器（`C227` ①），**等价的可观测面是"插件源有没有被打开"**：

```csharp
var resolution = _seams.CreateRuntimeResolution(installAnchor, runtimeVersion, profile, home);
var plugins = _seams.OpenPlugins(resolution);   // 包表抛出去就到这里为止
```

所以 `OpenPlugins` 不是"顺手加的一个接缝"，它是 E 的**唯一**落点：M16 把它挪到包表之前
（并且拿 `null!` 喂它）⇒ E 红（`OpenedResolutions` 非空）、C 同时红（拿到的不是那一份）。

**顺序的另一半不可观测，所以不写判据**：`composeEntries` 与"算包表"谁在前，成功时结果一样，
失败时都不产出文档。上游的顺序在这一层没有观测量——给不可观测的先后编一条用例，只会得到一条
永远绿的装饰。

### 四、`layers` 是参数，不是从 profile 里读的（本仓补的一条）

这条是本片唯一**不来自上游**的判据（B）。上游夹具虽然给 `profile.layers` 塞了一层，但那一层的
`patches` 是空的，于是「生成器读 `layers` 还是读 `profile.layers`」两边结果一样——**那一格不可观测**。

而这不是吹毛求疵：`profile.layers` 只有 bundle 那几层，用户层 / home 层 / `--patch` 覆盖
**都不在里面**（`profile.patches` 只装用户层）。读错的那一版会**少掉用户写的所有行而不报错**——
schema 里那些行一条都不在，用户看不到任何异常。M12 把 `layers` 换成
`[.. profile.Layers.Select(layer => layer.Patches)]` ⇒ B 红（诱饵行出现了），A 也一起红（条目变三条）。

### 五、三条不写

- **`expect(dispose).toHaveBeenCalledOnce()`**（拦截器释放）：收集期在本仓不装模块解析拦截
  （`C227` ①），没有可释放的东西。写一句「没有东西要释放」是绿装饰。
- **`composeEntries` 与「算包表」的先后**：理由见第三节，不可观测。
- **「调用方给的层不被改写」（D）**：断言照抄了（它是上游那条用例的六分之一），但它是**护栏**，
  不是被变异约束的判据。上游必须先 `structuredClone` 是因为它的 `applyEntryPatches` 会**就地**往
  目标行的 `config` 数组里 push；本仓 `EntryPatcher` 用 `row with { Config = merged }` 换对象，
  天生不改输入 ⇒ **删掉其中任何一行都不会让 D 变红**，只有把它改写回就地 push 才会。
  所以 D 不计入"每条判据都被变异约束"的账——**账要平**，别在全红的报数里把它算进去。

### 六、变异：16 条，16/16 全红（单文件）

| 通道 | 打到的判据 |
|---|---|
| M1 / M15 | 被跳过 bundle 那条消息（引号、整句） |
| M2 | 那条诊断的级别：error → warning |
| M3 / M6 | 根本不报 bundle；生成器攒的诊断不交给收集器 |
| M4 / M5 | 合成告警丢掉 / 记成 error |
| M7 / M8 | 包表的两个输入（锚点、版本） |
| M9 / M14 | 包表算两遍；插件源打开两遍 |
| M10 | 插件源从**另一份**包表打开 |
| M11 | 交给收集器的 profile 名写成安装锚点 |
| M12 | 合成用 `profile.layers`（B，同时带红 A） |
| M13 | 那条诊断带上 `path`（空串） |
| M16 | 先开插件源再算包表（E） |

**每条用例被谁约束**：A 由 M1–M6/M11–M13/M15，B 由 M12，C 由 M7–M10/M14/M16，E 由 M16；
**D 没有任何变异**（第五节）。

### 七、`C229`：CLI 壳还差什么（顺带纠正 §165 九 的一句）

§165 第九节写的是「`index.ts` ＋ `--dump-config-schema` 的 CLI 壳只剩接线」。**这一半错了**，做下来才发现：

上游 `dump-config-schema.ts` 48 行里，除了 `prepareProfile`（本仓有）与本片这个生成器，还要两样东西：

1. **`collectConfigDumpLayers(loaded, false, patches)`**——它属于 `dump-config.ts`，把 bundle 层、
   用户层、home 层、argv 覆盖拼成一个**带标签**的层数组。本仓 §138 只移植了渲染器
   （`Dsh.Config.ConfigDump`），这个"层从哪来"的函数**没有**；`--dump-config` 的 CLI 包装同样没有
   （`ConfigDump.Render` 至今只有用例在调）。
2. **一个真的插件源**：上游 `createRuntimeResolution()` 返回的对象自带 `ModuleLoader`，所以
   `generateConfigSchema` 的签名里没有"插件源"。本仓的 `RuntimeResolution` 是纯数据，
   「按包表加载出一个 `Plugin`」这件事仓内**没有实现**（`C036` 只定了 `IPluginSource` 这个形状，
   `C204`/`C205` 只覆盖根 include 那一路）。于是这里的 `OpenPlugins` 只能**必填**。

**为什么不给它一个默认值**：默认值等于假装这件事已经做完了，而症状会是「每个裸包名都解析不到」的
一份 schema——满屏 `unknownConfig`、`complete: false` 但**看起来生成了**。那是绿色的错。
所以 `C229` 登记成 **gap**，`--dump-config-schema` 的 CLI 壳**不做**：一条只能靠假插件源跑通的
CLI 判据证明不了用户的任何一件事。

### 八、下一步

`C229` 的两个前置（包加载器 ＋ `collectConfigDumpLayers`）都不是小活，而 B4 面上还剩
`startup-diagnostics`（前置：`util.inspect` 子集，`C195` 已给出"只做三种形状"的先例）。
按依赖，下一步走 `startup-diagnostics`；`--dump-config-schema` 的 CLI 壳等包加载器移植完再收口
（`C229` 与 `C220` 同族：都是"那个服务在仓内还没有消费者/实现"）。
之后是架构护栏 0/6、B3 循环与工具、B3.5 MAF、B5。

## §167 `util.inspect` 子集：三条只有实测才知道的规则，和一个被 AOT 逼出来的设计（B4.23g）

**这一片交付**：`src/Dsh.Boot.AppBoot/JsInspect.cs`（`IDiagnosticMembers` ＋ `IDiagnosticObject` ＋
`JsInspect`，上游 `startup-diagnostics.ts` 前半那 14 行 `inspect` 调用的等价物）、
`StartupError` 补上 `IDiagnosticMembers`（`[startup]` / `[entries]` 那两页）、
`StartupReport` ＋ `StartupReport.IsoTimestamp`（报告顶层七个键）；判据落
`test/Dsh.Boot.AppBoot.Tests/JsInspectTests.cs`（**8 个 `[Fact]` / 8 次执行**），
变异脚本 `porting/scripts/mutate_inspect.py`（**18 条**）。差异登记 `C230`（已接受，见第四节）。

### 一、切片：68 行里"写成什么"和"放不放得进盘"是两件事

上游那个文件 68 行，做的是两件事：用 `inspect` 把报告写成一段文本，然后把它写进
`$DSH_HOME/logs/startup-<时刻>-<uuid>.log`（`0o700` 目录、`0o600` 文件、`flag: 'wx'`、
失败就整份打到 stderr）。这一片只做前半。

分开的理由不是"太大"，是**红了要能一眼看出是哪一半坏了**：上游那条用例两头都断
（它读回文件再逐个子串判），文件读不出来与格式化坏了在它那里都是 `Failed: 1`。
这个问题在本仓已经踩过两次（§166 那条一次断六件事的 `it`、§165 的"一条 `describe` 不是一个面"）。

落地那一半（写文件、权限、`wx`、回落、`writeStderr` 的完成握手）在下一片 `reportStartupFailure`。

### 二、`getters: false` 在 C# 里等于"根本不反射"，而这是编译器逼出来的

上游这一组选项里有一条容易看漏：`getters: false`。Node 的行为是"**不调用** getter，但仍然知道
有个 getter"，于是打成 `lazy: [Getter]` 占位。本仓第一版照"读隐藏属性"的直觉写：

```csharp
error.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
```

`EnableTrimAnalyzer` 当场给 `error IL2075`：`Exception.GetType()` 的返回值没有 `PublicProperties`
注解。**这个错误是好消息**——它说的是"你在反射一个运行时才确定的类型"，而 AOT 下那条路本来就不该走；
就算能走，反射一个公共属性**就是调用它的 getter**，与 `getters: false` 正相反。

于是设计改成**让类型自己说**：

| 上游那个选项的意思 | 本仓 |
|---|---|
| `showHidden: true`（不可枚举属性也打） | `IDiagnosticMembers`（异常上带方括号的成员） ＋ `Exception.Data`（`C195` 定的普通成员载体） |
| `customInspect: false`（不认 `util.inspect.custom`） | `IDiagnosticObject`——**只认声明过的那一种视图**，其余一律 `<类型全名>` |
| `getters: false` | 根本不反射 ⇒ 连 `[Getter]` 都不知道（`C230` ①） |

顺手**删掉了一支代码**："getter 抛了就写 `[Throws]`"。它本来就是反射的产物，不反射就不存在——
留下的活代码只有"认不出的形状写类型名"这一句，而它有自己的判据（喂一个 getter 会炸的类型，
整句必须等于 `<…+Explosive>`：反射了就红，不反射才绿）。

### 三、三条只有实测才知道的规则

上游那一条用例断言了 `[Circular`，但没断言**编号是什么**、`<ref>` 长什么样、
"同一个对象出现在兄弟位置"算不算环。这三件都不能从代码读出来（`util.inspect` 的实现不在这份上游里），
只能拿 Node 跑同一组选项量。

**量出来三条，第一版三条全错。**

| 规则 | Node 实测 | 第一版 |
|---|---|---|
| 重访标记 | 每一处出现都写 `<ref *N> 本体`（不是只在定义处写一次） | 没有 `<ref>`，`[Circular *2]` 成了悬空引用 |
| 编号口径 | 按**成环先后**从 1 编 | 按"第几个被打开" |
| 判环范围 | **祖先链**（兄弟位置共享同一个对象不算环，两处都完整展开） | 全局"见过没有" |

第一条与第三条的输入在实测里是这样：

```
{ X: <ref *2> { child: <ref *1> { self: [Circular *1] }, back: [Circular *2] }, Y: <ref *1> { self: [Circular *1] } }
{ x: { v: 1 }, y: { v: 1 } }
```

第二行是"共享但不是环"：两处都完整展开、都不带 `<ref>`。第一行的 `X` 是 `*2` 而不是 `*1`——
`X` 先生出来，但 `Y` 先成环。

⚠️ **"按打开顺序"那条的错法特别隐蔽**：换成最简单的 `{ a: { self: a }, b: { self: b } }`，
两种口径都给 `a`=1、`b`=2，看不出区别。必须是"先打开的对象后成环"那个形状才暴露——
这就是"造夹具先问换个输入结论会不会变"（`C228` 那片的同一条），只不过这次要换的输入是**形状**
而不是参数。

**实现是"一趟渲染 ＋ 末尾替换"**：渲染时在每处容器前埋占位符（`\u0001R<编号>\u0002`），
`State.Finish` 再统一决定换成 `<ref *N> ` 还是空串、把 `[Circular]` 换成带编号的。
理由是第 2 条：编号要到整棵树走完才知道，而 `<ref *N>` 得写在**第一次**出现的地方。
若改成"先扫一遍找环、再渲染一遍"，两遍的走法就有走岔的余地（同一份逻辑写两处，本仓已经为这个
付过几次账）。

### 四、`showHidden` 的等价物，和它覆盖不到的四格

上游那条用例的断言列表里，有六格与"看不见的东西"有关：`[hiddenDetail]`、`[Getter]`、
`Symbol(diagnostic-field)`、`42n`、`[Circular`、`transport: 'closed'`。本仓的落点：

| 上游 | 本仓 | 判据 |
|---|---|---|
| `[hiddenDetail]`（`defineProperty` 的非枚举数据属性） | `IDiagnosticMembers` 的 `[Key]` | `[HiddenDetail]: 'non-enumerable detail'` |
| `42n` 的 `bigint` | `BigInteger` | `count: 42n` |
| `[Circular` | `[Circular *N]` ＋ `<ref *N>` | 整句相等（第三节） |
| `transport: 'closed'` | 普通对象 | `transport:` 与 `closed` |
| `Symbol(diagnostic-field)` | **打不出来** | — |
| `[Getter]` | **打不出来** | — |

后两格的性质不同：`symbol` 是本仓**没有这个东西**（`Exception.Data` 的非字符串键按 `ToString`
打成普通键，这是有意的——见 `C230`）；`[Getter]` 是**能力缺口**：Node 不调用 getter 但仍然知道有它，
本仓不反射连"有它"都不知道。**类型可以自己声明**（`yield return new("lazy", "[Getter]")`），
只是自动发现做不到。这一句写在这里，是为了下次有人拿两份报告逐行对时知道该看 `C230` 而不是去加反射。

另外两格是排版，不是内容：折行阈值取 **80**（Node 默认 128，且 Node 按终端宽度算）——
本仓没有"终端宽度"这个概念，挑一个能读的数并写明，比假装逐字节一样诚实；序列**一行一个元素**
（Node 把短元素摆成四列，`values` 那 105 个元素在它那里是 27 行、这里是 105 行）。

### 五、`[cause]` 与 `[errors]` 是成员，不是段落

第一版把两者写成成员块**之后**的两段（`\n[cause]: …`）。实测 Node 是这样：

```
  error: StartupError: dsh: startup failed: … {
    [stack]: [Getter/Setter],
    [message]: '…',
    [cause]: AggregateError: Plugin activation failures
        at … {
      [errors]: [ … ]
    },
    [startup]: { … },
    [entries]: [ … ]
  }
```

`[cause]`、`[errors]`、`[startup]`、`[entries]` **在同一个块里**，缩进一致——因为它们本来就是
Error 的非枚举属性，`showHidden` 把它们当成员打。差别不只是缩进：`{` 跟头同一行、`}` 与头对齐，
把 `[cause]` 挪出去会让整个形状变样。

三件事跟着定下来：

1. **成员里的键名不过引号规则**。`[startup]` 里的方括号不是标识符字符，按普通规则会被写成
   `'[startup]'`。但**不能**在 `Key()` 里判"以方括号包起来就当成品"——用户的 `Data` 里可以真有一个
   叫 `[foo]` 的键。这件事只能在造这一格的地方说清楚，于是有了 `Member(Key, Value, Verbatim)`。
   判据是 `DoesNotContain("'[")`：报告里出现任何一个带引号的方括号键都算错。
2. **`[cause]` 与 `[errors][0]` 常常是同一个异常，两处都打**。上游就是这样
   （`AggregateError(x, m, { cause: x })` 在报告里出现两次），而 `<ref *N>` 让"这两处是同一个"读得出来。
   本仓的 `ActivationAggregateException` 也一样（`InnerException` 就是第一个成员）。
3. **`[startup]` 在 `[entries]` 之前**，且 `Startup` 缺席时整页不写。前者照实测，后者是因为
   `Startup` 只在 `boot` 的 `catch` 里才挂上——写一个 `null` 会让读者以为"这一页是空的"。

### 六、报告顶层七个键，和一个叫 `nodeVersion` 的位置

`reportStartupFailure` 里那句是 `inspect({ timestamp, dshVersion, nodeVersion, platform, arch, profile, error })`——
**七个字面量键**，顺序也写死。本仓做成 `StartupReport`（`IDiagnosticObject`），值由调用方给
（`home`、profile 名、版本号是启动器的事，这一层只管排版；把取值塞进来它就要认识 `DSH_HOME` 了）。

两处要注意：

- **`timestamp` 必须先转 UTC**。`ToString("…Z")` 打的是"这个钟面时间"，把 `+08:00` 的时刻直接写进去
  是一句**差八小时、而且看起来完全正常**的谎话。格式是 `yyyy-MM-dd'T'HH:mm:ss.fff'Z'`
  （上游 `toISOString()` 的等价物），日志文件名也用它（上游把冒号换成短横）——所以它只能有一个实现。
- **键叫 `nodeVersion`，值放运行时版本**。改键名会让两份报告无法逐行对照，改属性名会让读代码的人
  以为这里真有 Node。折中是 `RuntimeVersion` 属性、`nodeVersion` 键（`C230` ⑤）。

### 七、变异：18 条，覆盖 8 条用例的每条断言簇

| 通道 | 打到的判据 |
|---|---|
| M1 | 编号按"第几个被打开"而不是成环先后 |
| M2 | 不打 `<ref *N>` 前缀 |
| M3 | 判环用"见过"而不是祖先链 |
| M4 / M16 | 方括号键被引号规则改写成 `'[…]'`（`DoesNotContain("'[")`） |
| M5 | 栈少补那一格缩进 |
| M6 / M7 | `[cause]` 不带方括号 / `[errors]` 整条不打 |
| M8 / M18 | 时刻不转 UTC / 格式漏毫秒 |
| M9 | 报告七键里 `platform` 与 `arch` 互换 |
| M10 | `[startup]` 与 `[entries]` 互换 |
| M11 / M12 | 键一律不加引号 / `-0` 打成 `0` |
| M13 / M14 | 数组截断到 100 / 字符串截断到 1000 |
| M15 | 认不出的形状不带尖括号 |
| M17 | 序列写成 `[a,b]` |

**每条用例被谁约束**：`Keeps…` 由 M2/M6/M7/M10/M13/M14/M16/M17，`WritesReportHeader…` 由 M9/M18，
`WritesTimestamps…` 由 M8/M18，`NumbersCycles…` 由 M1/M2，`ExpandsShared…` 由 M3，
`NamesUnrecognized…` 由 M15，`QuotesKeys…` 由 M11/M12，`IndentsStack…` 由 M5。**八条都有变异约束。**

⚠️ **M1 第一次写错了两件事**，值得记下来：为了"按打开顺序编号"，第一版写成
`foreach (var pair in _ids) numbers[pair.Value] = pair.Value + 1;`——它同时把"哪些对象该打
`<ref>`"也改了（`numbers` 里现在有全部编号），于是打红了 5 条。变异也要一次只改一个变量：
改成 `_circular[index] + 1`（成员资格不变、只改编号值）之后才只打那两条该红的。
**打红得多不是覆盖好**，是变异自己夹带了第二个改动。

⚠️ **没有给"折行阈值"写变异**：把 80 改成 128 只会让某些行合并，没有任何判据读行数——
"改不动的东西不该有变异"。给它写一条只会得到一条永远绿的记录。

### 八、写不出来的三条（不是忘了写）

1. **`[Getter]` / `Symbol(…)` / `[length]` 的"不存在"**：可以写 `DoesNotContain("[Getter]")`，
   但那是恒真——唯一能让它变红的动作是"加反射"，而反射正是这一层的设计要挡掉的。判据要能被
   **正当的改动**弄红，不能只被"违反设计"弄红。
2. **栈里出现造夹具的函数名**（上游 `at startupError`）：上游断言得到是因为 V8 的 `stack` 在
   `new Error()` 时就填好了；.NET 的 `Exception.StackTrace` 在"构造了但没抛"时是 `null`。
   这一格不是差异，是**夹具形状不同**——本仓那条用例因此自己抛一次，断的是"栈被缩进到该在的列"
   （M5），而不是"栈里有某个函数名"。
3. **逐行的折行位置**：要一致就得把 Node 的 128 抄进来，而 Node 那个数还与终端宽度有关。
   抄 128 只会让每一行都超出本仓任何一处的可读宽度（第四节）。

### 九、下一步

`startup-diagnostics.ts` 的后半：`reportStartupFailure` 本体（`logs/` 目录 `0o700`、文件 `0o600`、
`flag: 'wx'`、文件名用 `IsoTimestamp` 加 `randomUUID`、写失败就整份打回 stderr、`writeStderr` 的完成握手
——上游另外三条 `it` 断的就是这三件事：并发两个失败得到两个文件、目录建不出来时打完整报告、
`write` 的回调不完成就不 resolve）。

之后 `--dump-config-schema` 的 CLI 壳等包加载器（`C229`），再往后是架构护栏 0/6、B3 循环与工具、
B3.5 MAF、B5。

## §168 `reportStartupFailure` 本体：四步的顺序、一次读钟，和一个被平台顺手判掉的变异（B4.23h）

### 一、切片：68 行的后半，和它头上那三条 `it`

§167 写了 `startup-diagnostics.ts`（68 行）分两半：**写成什么**与**放不放得进盘**。前半（那一次
`inspect` 调用的七个选项 ＋ 报告顶层七键）在 B4.23g 交付。这一片是后半：

- `src/Dsh.Boot.AppBoot/StartupReporting.cs`（**285 行**）：`ReportStartupFailureAsync` 本体 ＋
  `WriteStderrAsync` ＋ 三个纯函数（`RuntimeVersion` / `PlatformName` / `ArchName`）＋
  `StartupDiagnosticContext` / `StartupReportingSeams` 两个 record。
- `test/Dsh.Boot.AppBoot.Tests/StartupReportingTests.cs`：**14 条**（13 条在 `StartupReportingTests`，
  1 条在 `StartupReportingStderrTests`，后者禁并行——它换掉的是全局 `Console.Error`）。

上游那个文件上的六条 `it`，B4.23g 吃了三条（内容、环、隐藏成员），这一片吃另外三条：
「并发两个失败得到两个文件」「目录建不出来就把整份报告打回终端」「`write` 的回调不完成就不 resolve」。
另补五条自有：权限位、**交下去的模式**、路径归一、文件名与 `timestamp` 同一时刻、独占创建不覆盖。

### 二、四步的顺序是契约，而写反哪一步都不报错

上游 `reportStartupFailure` 只做四件事：① 先把错误那一句话打到终端；② 算七键报告；
③ `mkdir(recursive, 0o700)` ＋ `writeFile(flag: 'wx', mode: 0o600)`；④ 成功说
`Full diagnostics: {path}`、失败把整份报告打回来。

**这四步没有一步会因为顺序变了而报错**，变的只是用户看到的东西：先写盘后说话 ⇒ 目录建不出来时
终端上一句话都没有；回落时不打完整报告 ⇒ 用户拿着 `could not write startup diagnostics` 却再也
看不到那份诊断。

还有一处差一个字符的契约：成功是 `Full diagnostics: {path}`（冒号后**一个空格**），失败是
`Full diagnostics:\n{report}`（冒号后**直接换行**）。上游那条用例正是靠
`not.toContain('Full diagnostics: ')` 区分两者，本仓照抄——用户看到的差别是"后面跟着路径"还是
"后面跟着整份报告"。

### 三、① 在 `try` 之外：判据既不是"抛了"也不是"目录没建"

上游把第一句 `await write(...)` 放在 `try` **之前**，理由写在语法里：终端写不出去必须**上抛**，
不能被当成"写盘失败"再触发一次注定也失败的回落写。

第一版判据是两条：`Assert.ThrowsAsync<IOException>` ＋ `Assert.False(Directory.Exists(logs))`。
跑 M2（把 ① 挪进 `try`）**是绿的**——异常被 `catch` 接住、被当成"写盘失败"，于是回落那句再打一次
终端（第二次照样抛），异常同样上抛、目录同样没建。**前两句全绿。**

⚠️ 更糟的是用例的备注原本写着"把第一次 `write` 挪进 `try` 之后，异常会被当成写盘失败，
于是目录建了、盘也写了"——**那句话是错的**，实测目录没建、盘也没写。这正是那条纪律的又一例：
注释里可能写着判据没在判的事，而"没实测过的因果"作者自己也会照着它去设计判据。

补上第三条断言「**终端只被调了一次**」（把 `_ => throw …` 换成记 attempts 的块 lambda）之后 M2 才红；
而"① 挪到写盘**之后**"这个方向由「目录不存在」那句判（M3）。**两条判据各管一个方向，
缺一条就有一种错法彻底看不见。**

### 四、一次读钟，两处用；而真时钟下这条判据等于没有

`const now = new Date()` 之后 `timestamp` 键与文件名各用一次，**必须是同一个值**。两次 `GetUtcNow()`
的差值只有几毫秒，报告仍然能读、文件名仍然合法，"看起来完全正常"。

第一版夹具是**恒定时钟**（永远返回同一个时刻）——那等于把这条判据关掉：实现读两次也照样吻合。
换成 `TickingTimeProvider`（**第一次**给固定时刻，之后每读一次走 1 ms）之后，M6（文件名再读一次钟）
立刻红。**夹具的"稳定"容易把判据一起稳定掉。**

### 五、把"本机走不到的分支"提到参数上

`PlatformName(bool isWindows, bool isMacOs)` 与 `ArchName(Architecture)` 都是**纯函数**，理由与
§161 的 `PatternPortability`、§166 的 `layers` 同一条：直接在方法体里问 `OperatingSystem` /
`RuntimeInformation`，本机（Windows / x64）只能走到一条分支，剩下"永远到不了"——**删掉 `darwin`
那一格或把 `ia32` 改成 `x86`，不会有任何用例变红**。参数化之后 M11 / M12 各红一条。

`process.arch` 的十一个取值**逐字来自 Node 文档**，不是按 .NET 枚举名想出来的；其中四处不一一对应：
`X86` → `ia32`（不是 `x86`）、`LoongArch64` → `loong64`、`Ppc64le` → `ppc64`（Node 不分大小端）、
`Armv6` → `arm`（Node 不区分 ARM 版本）。`Wasm` / `Mips64` 走回落——一个 Node 二进制编译不到它们上，
所以"值不同"在 Node 侧没有对照物。

### 六、`C231`：四处载体差与一处有意收紧

写盘失败那句是 `String(writeError)`：JS 给 `"Error: message"`，本仓给 `"IOException: message"`
（同形状、名字更具体），**绝不用 `Exception.ToString()`**——那会把整段栈贴进"正在看最后几行输出"
的人的屏幕。另外三处是载体差（`process.version` 不带 `v`、`freebsd`/`aix`/`sunos` 一律报 `linux`、
Windows 上 0600/0700 不起作用），一处是有意收紧（`catch` 不吃 `OperationCanceledException`）。
逐条落点见 `C231`。

⚠️ **`ToString()` 这种错法是"信息更多"的那一类**，看起来不像错：M10 第一次跑是 **GREEN**。
补的判据是落回那一段的**行结构**——`chunks[1].Split('\n')[2]` 必须是 `Full diagnostics:`。
换成 `ToString()` 之后那一格是栈帧，"失败原因压在一行里"这件事才被判住。

### 七、变异：19 条，19/19 全红

| 通道 | 打到的判据 |
|---|---|
| M1 | ① 不 `await` |
| M2 | ① 挪进 `try`（回落再接一次） |
| M3 | ① 挪到写盘之后 |
| M4 | 成功那句去掉前导换行 |
| M5 | 回落那句"冒号换行"写成"冒号空格" |
| M6 | 读两次钟 |
| M7 | 文件名里的冒号不换连字符 |
| M8 | `Path.Join` 取代 `Path.GetFullPath` |
| M9 / M19 | 文件权限加 `GroupRead` / 目录权限漏掉执行位 |
| M10 | 失败原因用 `Exception.ToString()` |
| M11 | `X86` 报 `x86` |
| M12 | `darwin` 那一格没了 |
| M13 | 运行时版本加 `v` |
| M14 / M15 | 回落不带整份报告 / 回落后不 `return` |
| M16 | 报告不带开头那句警告 |
| M17 | 文件名不用接缝给的编号 |
| M18 | 默认去处从 stderr 换成 stdout |

**每条用例被谁约束**：`PrintsTheSummaryThenTheSavedPath` ← M4/M7/M16；`WaitsForTheSink…` ← M1；
`PropagatesSinkFailure…` ← M2/M3；`PrintsTheWholeReport…` ← M3/M5/M10/M14/M15；
`GivesConcurrentFailuresDistinctFiles` ← M7；`RefusesToOverwrite…` ← M5/M14/M15/M17；
`NamesTheFile…` ← M6/M7/M17；`CollapsesDotSegments…` ← M4/M7/M8；`PassesOwnerOnlyModes…` ← M9/M19；
`NamesTheThreePlatforms…` ← M12；`TranslatesEveryArchitecture…` ← M11；`ReadsTheRealRuntimeFacts` ← M13；
`WritesSummaryAndPathToStandardErrorByDefault` ← M18。**十四条都有变异约束**（两处附加说明见第八节）。

⚠️ **M18 / M19 是跑完第一轮（17 条）之后补的**，补的理由是逐条问"它被哪条用例约束"时发现两个空档：
`WritesSummary…` 只被 M7 间接打红过（写盘全坏 ⇒ 走回落 ⇒ 文本形状变了），那不是"默认值"这条判据
在判；目录 `0o700` 那一格只有 M9 动文件、没有变异动它。**"17/17 全红"不等于"每条断言都有变异"**
——覆盖账要按断言逐条问，不能按条数看。

### 八、两处"打红了，但不是判据在判"

1. **M7 在 Windows 上红 8 条**。文件名里的 `:` 让每一次 `writeFile` 都失败 ⇒ 全部走回落 ⇒
   `Assert.Single(Directory.GetFiles(…))` 一起炸。那不是"名字里不许有冒号"这条判据在判，
   是**平台顺手替我们判的**；同一个变异在 Linux 上只会红两条。这类红可以记账，不能算覆盖。
2. **`RestrictsReportPermissionsToTheOwner` 在 Windows 上只判住"文件存在"那半句**，权限位本身
   **没有任何变异约束**（M9/M19 红的都是替身那条）。这就是它写 `if (!OperatingSystem.IsWindows())`
   而不写 `Assert.Skip` 的代价：不跳，但也判不动——补它的是 `PassesOwnerOnlyModesToTheFileSystem`
   （只看交下去的是什么，不看内核有没有照做）。两条缺一条都留洞，而**在 Windows 上真正闭合的只有后一条**。

### 九、下一步

`startup-diagnostics.ts` 的 68 行**到此两份全落地**（前半 §167 / 后半本节）。`apps/cli` 这条线上
只剩 `--dump-config-schema` 的 CLI 壳，而它等两件东西：包加载器（`C229`）与 `collectConfigDumpLayers`
（`dump-config.ts` 那一半还没移植）。

再往后：架构护栏 0/6（`Dsh.Architecture.Tests` 工程还不存在）、B3 循环与工具、B3.5 MAF、B5 协议服务。

## §169 架构护栏（`T007` ＋ `T008`）：把"零匹配通过"变成可证明的红（B4.24）

### 一、切片：六条规则里今天能动的只有两条

`03-acceptance.md` 那一格原来是 `0 / 6`（本片之后 `2 / 6`），六条是 `T006`（MAF 只被 `Dsh.Agent.Maf` 引用）、`T007`（六个参考
项目不出现在任何构建引用里）、`T008`（反射只出现在工具发现与策略查找）、`C033`（三后端会话日志契约
基类）、`C034`（62 种会话事件 `Kind` 与类型一一对应）、`T009`（录制 `.jsonl` ＋ 假 `HttpMessageHandler`）。

四条被未开工的批次卡住：`T006` 等 B3.5 引入 MAF；`T009` 等 B5 的协议面；`C033`/`C034` 等 `Dsh.Session`
的三个存储后端与事件 `Kind` 的反序列化。**没有落点的规则写不出判据**——写了也只是"扫零个然后通过"。
所以这一片只做 `T007` ＋ `T008`：**2 / 6**。

新工程 `test/Dsh.Architecture.Tests`：**7 个 `.cs` / 797 行** ＋ 67 行 csproj，**13 个方法 / 27 次执行**
（9 条 `[Fact]` ＋ 4 条 `[Theory]`，行数 6 / 5 / 4 / 3）。测试工程数 33 → **34**。

### 二、不引 ArchUnitNET：判在元数据上

`Directory.Packages.props` 有一句硬纪律："参考 D 的依赖生态，一个都不引"。ArchUnitNET 就是参考 D 的
依赖 ⇒ `T008` 改用 BCL 自带的 `System.Reflection.Metadata` ＋ `System.Reflection.PortableExecutable`
（`Microsoft.NETCore.App.Ref/10.0.12/ref/net10.0/` 里就有）：零新包、不碰 CPM、不撞 `N007`。

判在元数据上而不是源码文本上，理由在本仓就有两个方向都错的例子：

- `grep "GetProperty("` 命中 `Dsh.Ai.DeepSeek/DeepSeekTranslator.cs:49` 的 `node.GetProperty("type")`
  ——那是 `JsonElement`，父类型不是 `System.Type`；
- `grep "using System.Reflection"` 命中 `obj/` 里每个程序集生成的 `*.AssemblyInfo.cs`。

`MetadataReader` 读的是**编译后真正留下的引用**：父类型解析到 `System.Type` 才算反射，解析到
`JsonElement` 就不算——**这一层区分只有元数据做得到**，也正是"文本匹配会判错、元数据能判对"的活证据。

### 三、`PEReader` 的两条硬约束（都只有实测才知道）

1. **`MetadataReader` 不许活着离开 `PEReader` 的作用域。** 它读的是 PEReader 持有的那块非托管内存；
   PEReader 一释放，再读得到的是 `AccessViolationException`——**不是**能 catch 的异常，整个测试进程
   直接死，只剩 xunit 的栈。第一版写成 `using var reader = new PEReader(...); return reader.GetMetadataReader();`，
   症状是"跑一半进程没了"。⇒ 三条查询统一走 `Inspect<TResult>(Stream, Func<MetadataReader, TResult>, TResult)`，
   把读取关在作用域里。
2. **`PEStreamOptions.LeaveOpen` 只保证不关流，不保证回卷。** PEReader 读的时候推进流位置，同一份流上
   第二次建 PEReader 从上次停的地方开始读 ⇒ `BadImageFormatException: Unknown file format`。症状极具
   欺骗性：单次调用一切正常，`Offending`（两句各读一次）必炸。⇒ `Inspect` 进来先 `pe.Position = 0`
   （M12 就是把这个回卷去掉）。

### 四、`GetType().Name` 编译到 `MemberInfo.get_Name`：8 个程序集假红

第一版 `T008` 红 8 个程序集（`Dsh.Cli` / `Dsh.Config` / `Dsh.Cordis` / `Dsh.Loader` / `Dsh.Schema` /
`Dsh.Session` / `Dsh.Session.Format` / `Dsh.Session.Json`）。写了个临时探针把 MemberRef 表打出来才看清：
它们的"反射"只有一处 `MemberInfo.get_Name`。而源码里根本没有 `MemberInfo`——`System.Type` 继承
`MemberInfo` 且 `Name` 是对它的 `override`，编译器把虚调用绑到**最基**声明。**读一次 `Type.Name` 不是
"反射发现东西"**，trim 下也是安全的；不排除则规则对 `GetType().Name` 这种到处都是的写法恒红。

两处排除，一处载重一处留洞：

- **`*Attribute`（载重）**：SDK 给**每个**程序集生成 `[assembly: AssemblyInformationalVersion]` ⇒ 不排除
  则 32 个程序集恒红。**这条排除必须有正对照**：`Dsh.Ai` 用的是 `CustomAttributeExtensions`（不以
  `Attribute` 结尾），排除之后仍被看见 ⇒"排除"与"看得见"同时被钉住（`AttributeTypesAloneDoNotCount`
  断两件事：`ReflectionTypeReferences` **非空**、`OffendingTypes` **为空**；少了前半句，排不排除都看不出来）。
- **`MemberInfo`（留洞）**：从别处拿一个 `MemberInfo` 再在它上面取属性（`member.GetCustomAttributes(...)`）
  不会被看见。但拿到那个 `MemberInfo` 基本都得走 `System.Type` 的发现家族，第二句判据会先红。
  **洞写在注释里，不假装没有。**

粒度是**程序集**，不是类型：TypeRef/MemberRef 表不告诉你"是哪个类型用的"。这条规则的允许列表本来就按
程序集写，粒度正好够；要逐类型归因就得解 IL 逐个扫 `call`/`newobj` 的 token，工作量与收益不成比例。

### 五、规则代码住在测试工程里 ⇒ 这一片变异的是"判据自己"

前 22 片的变异都改 `src/` 里的实现。这一片的被测实现**就是判据本身**（`IndependenceScanner` /
`ReflectionScanner` 住在 `test/` 下），于是"全仓今天恰好干净"完全证不了规则会不会红：**规则写松了，
真扫一遍照样绿。** 补三件东西：

1. **合成输入**：每条禁令各喂一份 csproj（6 行）；每种元素形状各喂一份（`ProjectReference` / `Using` /
   slnx 的 `Project`）。
2. **正对照**：`Dsh.Ai` 必须扫出 `System.Reflection.CustomAttributeExtensions`；**本工程自己**必须扫出
   `System.Type.GetProperty`。
3. **钉住事实**：`ReflectiveAssembliesToday = ["Dsh.Ai"]`。允许列表表达"意图"，这一行表达"事实"，两者
   都要对——将来 `Dsh.Ai.ChatClient` 用了反射，意图允许它（前缀命中）而事实变了 ⇒ 红，逼出一次显式决定。

⚠️ 第二句判据（`System.Type` 上的发现家族）**在本仓 `src` 里今天没有真实用户**：没有任何
`typeof(X).GetProperty(...)`，唯一的 `GetProperty` 是 `JsonElement` 的。**一条没有正对照的判据等于没写**
——把第二句整个删掉，全仓扫描仍然全绿。所以正对照只能由测试工程自己提供：
`SelfCheckProperty() => typeof(DshRepository).GetProperty("Binder")?.Name`，并断 `Assert.Null(...)`。
第一版写的是 `Assert.Equal(nameof(DshRepository.Root), …)`，红了一次才明白：`Root` 是 `internal`，而
`GetProperty` 默认只查 public——**正对照不必"找到东西"，只需要"元数据里留下了这次调用"**。

### 六、两条会把规则弄死、然后被人关掉的错法

- **子串匹配**：禁令里有 `Cordis.`，本仓自己的工程叫 `Dsh.Cordis` / `Dsh.Cordis.Tests` ⇒ 上线第一天
  全红。**一条会被关掉的规则比没有更糟。** 所以比 `StartsWith`（M3 把它换成 `Contains`）。
- **整串比前缀**：`ProjectReference` 写成 `..\..\..\openclaw.net\src\OpenClaw.Core\OpenClaw.Core.csproj`
  时"永远不中"，而**"永远不中"看起来和"没有违规"一模一样**。所以路径型引用先取最后一段、去掉
  `.csproj` 再比（M2）。⚠️ 只在**含分隔符**时走这条路：包名的点（`Microsoft.Agents.AI`）会被
  `Path.GetFileNameWithoutExtension` 当成扩展名吃掉。
- 反向同理：**"提及"不是"引用"**。`Description`、注释、`NoWarn` 里到处是这些名字，规则要是连提及都判，
  第一天就全红。只认六个能建立依赖的元素：`ProjectReference` / `PackageReference` /
  `GlobalPackageReference` / `Reference` / `Using` / slnx 的 `Project`。

### 七、装载集合是唯一真源（`GuardInventoryTests`）

`src` 里新加一个工程、护栏忘了加那一行 ⇒ 那个工程永远不被看见，**而且没有任何东西会红**。所以判据双向：
`src/*/*.csproj` 每一个都要在 `AppContext.BaseDirectory` 找得到（少了 ⇒ 护栏对它是瞎的），输出目录里每
一个 `Dsh.*.dll` 也要能反查到 `src`（多了 ⇒ 有人绕过 `src` 引了别处的东西）。那份 32 行
`ProjectReference` 就是清单，`DshRepository.SourceAssemblyNames()` 与 `Dsh.slnx` 之外的全仓构建文件互相
反查——**"忘了更新护栏"于是不会变成静默的空扫描**。

不引用 `Dsh.TestSupport*`：那一族是夹具 exe，不是被测对象。

### 八、变异：15 条，15/15 全红

| 通道 | 打到的判据 |
|---|---|
| M1 | 少一条禁令（`Cordis.`） |
| M2 | 路径型引用不取文件名 |
| M3 | 前缀匹配退化成子串 |
| M4 / M5 / M6 | `ProjectReference` / `Using` / slnx `Project` 不在引用面里 |
| M7 / M8 | 去掉 `*Attribute` 排除 / 去掉 `MemberInfo` 排除 |
| M9 | `System.Type` 的发现家族清单空掉 |
| M10 / M11 | 允许列表少 `Dsh.Ai` / 钉住的名单多一格 |
| M12 | `Inspect` 不回卷流位置 |
| M13 | 工程文件少引一个 `src` 工程 |
| M14 | 反射命名空间只认 `System.Reflection.Emit` |
| M15 | 禁令表多一条 `Microsoft.` |

**每条判据被谁约束**：`TheRepositoryReferencesNoneOfTheSixReferenceProjects` ← M3/M15；
`EveryBanHasATeethOnPackageReferences` ← M1；`LegalPackagesAreNotReported` ← M15；
`OursOwnProjectNamesAreNotReported` ← M3；`PathShapedProjectReferencesAreResolvedToTheirFileName` ← M2/M4；
`UsingDirectivesArePartOfTheReferenceSurface` ← M5；`SolutionEntriesArePartOfTheReferenceSurface` ← M6；
`OnlyTheAllowedSourceAssembliesUseReflection` ← M7–M13；`TheScannerSeesTypeLevelReflectionWhereItDefinitelyExists`
← M14；`TheScannerSeesDiscoveryMembersOnSystemType` ← M9；`AttributeTypesAloneDoNotCount` ← M7/M12/M14；
`TheGuardSeesExactlyTheSourceProjects` ← M13。**13 条判据里 12 条有变异约束。**

M14 / M15 是第一轮 13 条全红**之后**补的：逐条问"它被谁约束"时发现两个空档——正对照 ① 与防误报那半边
都没有约束。**"13/13 全红"不等于"每条判据都被约束"**，与 §168 的 M18/M19 是同一个教训，这次在同一轮里
就补上了。

⚠️ **剩下那一条弄不红，明写**：`MentionsOutsideAReferenceElementAreNotViolations` 的任何**单一**变异都
打不到——元素名过滤与 `StartsWith` 是两道各自独立的守卫，要让它红必须同时犯三个错（去掉元素名过滤 ＋
取 `element.Value` ＋ 改子串匹配）。它防的是"整份文件当文本扫"这种一次性重写，**是护栏不是判据，不计入
覆盖账**（同 §165 的 `indexTargets` 那条、§166 的 `LeavesTheSuppliedLayersUntouched`）。

### 九、变异自己也会挑错：M13 的"没红"

M13 第一版删的是 `Dsh.Scope` 的 `ProjectReference`——**跑出来是绿的**。原因不是判据漏了：`Dsh.Scope`
被 `Dsh.Session` 引用，删掉这行之后 dll 照样从传递依赖进输出目录，`missing` 是空的。改成 `Dsh.Cli`
（没有任何工程引用它）才红。**"变异没红"有两种：一种是判据没判住，一种是变异挑的东西本来就观测不到。**

M2 / M9 有另一类风险：把条件改成 `return trimmed;` 会让后面三行变成不可达代码（CS0162），
`DiscoveryMembers.Count < 0` 会让 `member` 只赋不用（IDE0059）——本仓**警告即错误**，那样的变异死在编译
上，红是红的，但**不是判据把它抓住的**。⇒ 两条都改用"语义恒真／恒假但非常量"的写法
（`trimmed.Length >= 0`、`… && member.Length < 0`）。

### 十、`C232`：粒度与两处排除

三处与"理想形态"的差距登记为 `C232`（已接受；台账按 `C` 号自动分配，不是预想的 `N` 号）：① 粒度是程序集不是类型；② 排除 `*Attribute`；
③ 排除 `MemberInfo`，并留下"先拿 `MemberInfo` 再取属性看不见"的洞。三条都有实测理由，也都有对应的
正对照 —— 这是"能读懂自己局限的规则"，不是"漏了一条"。

### 十一、下一步

护栏 **2 / 6**。剩下四条：`T006`（等 B3.5 引入 MAF）、`T009`（等 B5 协议面）、`C033`/`C034`（等会话
存储三后端与事件 `Kind` 反序列化）。

`apps/cli` 只剩 `--dump-config-schema` 的 CLI 壳，等 `C229` 的包加载器与 `collectConfigDumpLayers`。
再往后是 B3 循环与工具、B3.5 MAF、B5 协议服务。

## §170 `sessionProjections` 活驱动：`Object.is` 的三档、960 个场景，和一个"静默少一条通知"的真 bug（B3.1i）

### 一、切片：B3 第一片的依赖链先把 B2 遗留的 `session-projection` 补上

B3 的候选有五块：`agent-loop`（2,478 行 src / 14,168 行 spec）、`tools`（5,782 行）、`system-prompt`
（691 ＋ 927 行）、`session-projection`（715 ＋ 793 行）、`inbox` ＋ `runtime-context`（408 ＋ 329 行）。
先量一遍再看依赖：`inbox` 与 `runtime-context` 都读 `ctx.sessionProjections`，而本仓只有 B2 落的
session/format/persistence —— **投影注册表这一层还没移植**。于是 B3 的第一片不是"循环"，而是补这一层
（`B3.1i`）。

`packages/session/session-projection/tests/registry.spec.ts` 有 **29 个 `it`**。本片吃 **22 个**：
活驱动 10（含 960 场景矩阵）、注册生命周期 6（含 fiber 归属）、快照取舍 4、检查点写侧 2。
剩 7 条的下落写清楚：**1 条**是 generator effect（`yield` 出来的 disposer 在 composite 里继续活着
⇒ `B3.1i2`）。⚠️ **这一句当时后面跟着的"C# 没有对应形状"是错的**：`B3.1i2` 实测有对应形状，
机制是"入栈序"而不是 `EffectHandle`；判据落在 `KeepsAYieldedRegistrationLiveUntilTheCompositeFinishesUsingIt`，
来龙去脉见 §172。**6 条**是持久化读阶梯（`restore` / `viewCheckpoint` / `hydrate` ⇒ `B3.1j`）。`restoreFloor` 属于写侧（决定"读多少"），本片先落。

两个新工程：`src/Dsh.Session.Projection`（`ProjectionUnit.cs` 214 行 ＋ `SessionProjectionRegistry.cs`
634 行）、`test/Dsh.Session.Projection.Tests`（1,358 行 / **31 条用例**）。测试工程数 34 → **35**。

### 二、`Object.is` 的三档，和数字那一档的两种背书（本片唯一的真 bug）

上游拿 `Object.is` 判两件事：**状态**变没变（决定算不算视图）、**视图**变没变（决定发不发通知）。
JS 的规则是三档：对象比引用；数字比值，且 `NaN` 等于自己、`+0` **不**等于 `-0`；其余按值。
本仓状态收窄成 `JsonNode`，三档照抄成：同引用 ⇒ 相等；两个都是 `JsonValueKind.Number` ⇒ 比值；
其余 ⇒ 不等。

**数字那一档踩了一个只有实测才看得见的坑。** 第一版写：

```
node is JsonValue value && value.TryGetValue<double>(out var number) ? number : double.NaN
```

`JsonValue.TryGetValue<T>` 是**精确类型**匹配，不是数值提升。而本仓的 `JsonValue` 至少有两种背书：
`JsonValue.Create(1L)` 给 `long`、`JsonNode.Parse("1")` 给 `JsonElement`——**两种都读不出来**，
一律退化成 `NaN`。后果不是报错，是 `Same(1L, 2L)` ⇒ `SameNumber(NaN, NaN)` ⇒ **`true`**：
两个不同的整数被判成"没变"，于是**静默少一条通知**。

为什么注册表那 26 条用例一条都没抓到：整值单元与矩阵单元的状态都是**对象**，走的是引用那一档；
整值状态（`CountingUnit`）恰好是个纯宿主单元（没有视图）⇒ 状态变了也不会通知，少不多都看不出来。
抓它的是新加的 `ProjectionIdentityTests.NumbersCompareByValueAcrossBothBackings`：四条断言里
"相等"与"不相等"两个方向都要有——只判"相等"时，把数字一律读成 `NaN` 也照样绿（`NaN` 等于 `NaN`）。
同一条用例里还把 `Create(3L)` 与 `Parse("3")` 交叉成 2×2 矩阵，两种背书与两个方向一起钉住。

修法是把四种背书都读一遍（`double` / `long` / `decimal` / `JsonElement`）。⚠️ `decimal` 与
`JsonElement` 两支今天在 `src` 里都没有真实用户，但少一支就是"某天某个单元把状态从 `Parse` 里取来、
于是它的通知开始丢"——这类洞不值得留着赌。

### 三、960 个场景：期望值按同一套规则重算一遍

上游有一条用例把"4 条状态的身份序列 × 每个状态的视图身份序列 × 初始基线已知/未知 × 三段监听器开关"
枚举成 **960** 个场景，期望值在循环里**按同一套规则重算**再比对。它抓的是"视图缓冲轮转"这一整族错误：
少轮转一次、多留一格、把"没算"当成"没变"——每一种都只在某些序列上红。

本仓的构造差有两处，都是"状态是 `JsonNode`"逼出来的：

1. 上游用 `Map<state, view>`（对象身份当键）；`JsonNode` 不能当字典键（相等是引用相等、哈希是实现细节）
   ⇒ 换成两张下标表：`事件下标 → 状态下标`、`状态下标 → 视图身份下标`。
2. **初始状态必须是另一个节点。** 上游的 `initialState` 不属于那张状态表，于是第一条事件一定算"变了"。
   本仓第一版让 `Init` 返回 `states[0]`（同一引用）——于是当序列以状态 0 开头时，第一条事件被判成"没变"，
   随后每一格的"上一格"都是空的。差别在 960 格里有 **404 格**对不上。

`checked == 960` 这一格本身也是判据：枚举生成器写错（少一种受限增长串）时条数先变，而不是让 960 个
场景悄悄少跑几个、然后"零不一致"通过。

### 四、夹具把"要判的事"抹掉了两次

两条都是同一类错误的两个方向，值得单独记：

1. **`StableViewUnit` 第一版把两条事件都写成"换 token"。** 上游的构造是：`turn/start` 只加 `revision`
   （`value` 的引用**不变**），`test/mark` 换 `value`（引用**变**）。我照"事件名"随手映射成
   `StepStartEvent → "step-N"`、`TurnStartEvent → 保留`，正好反了 ⇒ "同引用被压掉"那格的期望值永远对不上。
   **判据没错，是夹具把要判的那件事本身抹掉了。**
2. **`BadViewUnit` 第一版 `Apply` 返回同一引用。** 视图只在"状态变了"之后才算，于是那条用例根本走不到
   `parse`——"通知路径校验不校验"这一格永远是绿的。修成每次真的推进状态之后，才轮到 `parse` 决定红不红。

### 五、`ctx.effect` 的归属：cordis 的"服务按访问上下文重绑"在 C# 里没有对应物

上游的注册是 `this.ctx.effect(...)`，而 `inner.sessionProjections.register(...)` 里的 `this.ctx`
**是 `inner`**——cordis 的取服务会按"谁在访问"重绑 `this.ctx`。C# 没有这层重绑，于是"注册归哪条 fiber"
必须由调用方递进来：

```
public Action Register(ProjectionUnit unit, Context? caller = null)
public Action OnChanged(ProjectionChangeListener listener, Context? caller = null)
```

形式与 `SessionStore.Create(Context? caller = null)` 一致。归错 fiber 是**静默**的：键还在、
客户端继续读到一个本不该存在的值，而单会话用例全绿。判据 `RegistrationsAndListenersFollowTheOwningFiber`
必须**两件事都判**——卸载 fiber 之后既不通知（监听器 effect 摘掉了）、快照里也没有这个键
（注册 effect 摘掉了）。只看一件时，另一件写错照样绿。

### 六、两条"本片注定弄不红"的判据（明写，不计入覆盖账）

1. **`AdvanceCell` 里的视图缓冲轮转。** 它的触发条件是"cell 落后于会话"，而活驱动保证每一条已提交事件
   都过一遍每个已注册单元 ⇒ cell 永远不落后。第一个能让它跑起来的是 `hydrate`（从检查点水位建 cell）
   ⇒ `B3.1j`。M9 就是这条：**绿**。
2. **`CachedSnapshot` 的 `asOfSeq` 取最小值。** 要判它得有两个水位不同的 cell，而本片造不出来
   （同上一条：活驱动让所有 cell 同步）。现有那条用例只有一个已物化的 cell，`min` 与 `max` 给出同一个数。

### 七、`WeakMap<Session, UnitCell>` → `ConditionalWeakTable<Session, UnitCell>`

cell 是"挂在会话对象上的隐藏字段"，不该延长会话的生命。`ConditionalWeakTable` 语义对得上，但 API 少两块：
**没有 `ContainsKey`、没有索引器**，只有 `TryGetValue` / `Add`。后果是"过一遍所有 cell"这种路径在本仓
只能按会话查——与上游一致（上游同样只能逐会话 `get`），所以这不是妥协，而是同一个形状。

### 八、变异：25 条，**24 红 / 1 绿**

脚本 `porting/scripts/mutate_session_projection.py`（本片变异改的是 `src/`，与 §169 相反）：

| # | 变异 | 落点 |
|---|---|---|
| M1 | 负 `stateVersion` 不拒 | `RejectsANegativeStateVersionAtRegisterTime` |
| M2 | 版本不符仍共享 | `RefusesToShareAKeyAcrossAStateVersionChange` |
| M3 | 释放时不减引用计数 | `KeepsTheUnitUntilTheLastRegistrantReleasesIt` ＋ `RegisterDisposer…` |
| M4 | 归零仍不摘键 | 同上两条 |
| M5 | 状态没变也算视图 | `UpdatesHostOnly…` ＋ 960 矩阵 |
| M6 | 没有监听器也算视图 | `DoesNotComputeAViewWhileNoChangeListenerExists` ＋ 2 |
| M7 | 视图缓冲不轮转 | `PublishesTheFirstObservedView…` ＋ 960 矩阵 |
| M8 | `Promote` 不清当前格 | `PublishesTheFirstViewAfterAnUnobservedStateChange` ＋ 960 矩阵 |
| M9 | `AdvanceCell` 不轮转 | **绿**（见第六节） |
| M10 | 空日志的 `asOfSeq` 不是 -1 | `ServesInitDerivedStateAndAsOfSeqMinusOneForAnEmptyLog` |
| M11 | 快照不按键子集过滤 | `SnapshotAcceptsAKeySubset…` ＋ `SnapshotMaterialises…` |
| M12 | 快照不物化全部状态 | `SnapshotMaterialisesEveryStateEvenForUnselectedKeys` |
| M13 | 检查点给活动引用 | `CheckpointStatesAreDetachedClones` |
| M14 | 检查点版本写 0 | `CheckpointsEveryUnitWithItsStateVersionAndWatermark` |
| M15 | `restoreFloor` 不减一 | `RestoreFloorAnchorsOneBelowTheLowestUsableWatermark` |
| M16 | `restoreFloor` 不看版本 | 同上 |
| M17 | `ViewCell` 不校验视图 | `FailsLoudWhenAUnitViewViolatesItsOwnSchema` |
| M18 | 通知路径不校验视图 | `KeepsAnInvalidViewAwayFromTheChangeFeedWithoutLosingTheEvent` |
| M19 | 数字档退化成引用比较 | `NumbersCompareByValueAcrossBothBackings` ＋ `PositiveAndNegativeZero…` |
| M20 | `Number` 只认 double 背书 | 同上两条（第二节那个真 bug） |
| M21 | `±0` 判成相等 | `PositiveAndNegativeZeroAreNotIdentical` |
| M22 | 未注册的键返回 true | `RegisterDisposer…` 等三条 |
| M23 | `CachedSnapshot` 缺 cell 时去折历史 | `CachedSnapshotServesOnlyMaterialisedCellsAndOmitsMissingOnes` |
| M24 | 纯宿主单元也进快照 | `UpdatesHostOnlyUnitsWithoutPublishingThemToWireListeners` |
| M25 | effect 挂在注册表自己的 fiber 上 | `RegistrationsAndListenersFollowTheOwningFiber` |

四条跑出来才发现要改的（都记在脚本注释里）：

- **M5 的落点与用例名不一致。** 我以为会打 `NotifiesOnChanged…SkipsSameReferenceApplies`，实际没红——
  因为"无关事件不通知"被**两道独立守卫**各挡一次：状态身份（`changed`）与视图身份（`Same(prev, current)`）。
  去掉前一道，后一道仍然把通知挡住（`WholeValueUnit` 的视图就是状态本身，同引用）⇒ 这族变异只打得到
  `UpdatesHostOnly…`（它判的是"无关事件一条通知都没有"）与 960 矩阵。
- **M12 第一版是绿的。** 单元注册在事件**之前**时，活驱动顺手就把 cell 建好了，"快照物化"这一格不起作用。
  把第二个单元挪到事件**之后**才红——"注册时机"是这条判据的载重条件，不写在夹具里等于没判。
- **M24 第一版 INVALID。** `if (registration.Unit.Wire is null) { continue; }` 在 `Snapshot` 与
  `CachedSnapshot` 里各有一份，片段不唯一 ⇒ 连带前面 `foreach` 那一行与后面 `CellFor` 那一句，才唯一。
- **M3 / M4 打同两条用例**：一个判"计数减了"、一个判"归零才摘"，是同一枚硬币的两面。这类重叠不算浪费，
  但覆盖账要按**用例**数，不能按变异条数数（§169 那条教训的延续）。

### 九、一个与上游无关的坑：测试进程输出接管道时偶发不退出

跑第 1 轮 25 条变异时，M2 与 M12 各报 **600 秒 TIMEOUT**（无输出、无汇总行），而它们单独重跑都正常变红。
顺着查下去发现一件与移植无关、但会毒化每次基线的问题：

- 同一个测试二进制，`out=$(exe … | grep …)` 这种**接管道**的跑法：**30 次里 2 次**整个进程不退出；
- 改成 `> file 2>&1` 的**文件重定向**：连跑 **60 次**一次也没有。

不是某条用例挂住：加 `-longRunning 5 -diagnostics` 抓到的是一条**正常**用例被报"已跑 9/14/…/55 秒"
（两次捕获到的用例不同，一次是 `CheckpointsEveryUnitWithItsStateVersionAndWatermark`），
而那条用例单独跑 20 次全在 0.4 秒内完成。症状是"测试都跑完了、进程不退出"。

处置：两处脚本改成文件重定向——`mutate_session_projection.py` 的 `run()`（原来是
`capture_output=True`，等价于管道）与 `run-tests-serially.sh`（原来是 `out=$(timeout 900 dotnet test … 2>&1)`）。
后者的历史记录里有两次"**901 秒**残缺汇总"，症状与这条同形，很可能就是同一个东西。
**根因未查明**（疑在 xunit v3 的 reporter 写管道那条路径），能确定的只有规避手段。

### 十、验收点

1. `Dsh.Session.Projection` 只被 `Dsh.Cordis` / `Dsh.Schema` / `Dsh.Session` 依赖，AOT ＋ trim 干净；
2. 活驱动把每条已提交事件过每个已注册单元，cell 惰性建立（晚注册、老会话、hydrate 后首次读三条路）；
3. `Object.is` 三档逐条判据（同引用 / 数字两种背书 / `±0` / 数字与非数字）；
4. 变化通知只在**状态变了且有监听器**时算视图，只在**视图引用变了**时发；没监听器时一次都不算；
5. 注册与订阅归调用方递进来的 fiber，fiber 卸载后键与监听器一起消失；
6. 快照按 `keys` 取舍但**物化全量**；缓存快照只给已物化的 cell；
7. 检查点给深拷贝 ＋ `stateVersion` ＋ 水位；`restoreFloor` 锚在最低可用水位、不可用落 0、无单元返回 `null`；
8. 上面的变异全红（M9 例外，已明写）。

### 十一、差异 `C233`

四处载体差：状态收窄成 `JsonNode`；`TryGetState` 的 `out` 布尔取代 `undefined`；`CachedSnapshot` 用
`null`；`Object.is` 落在 `ProjectionIdentity.Same`（数字那一档要读得出四种背书）。另附两条：
`Register`/`OnChanged` 的 `Context? caller`、以及 `WeakMap → ConditionalWeakTable` 的 API 缺口。

### 十二、状态与下一步

B3 第一片落地：上游 29 个 `it` 里 **22 个**。接下来按依赖顺序：`B3.1j` 读阶梯（6 条 `it`：`restore` /
`viewCheckpoint` / `hydrate`），然后是 `inbox`（244 行 / 278 行 spec）与 `runtime-context`（164 / 51）——
它们是 `agent-loop` 的两个入参，`agent-loop/index.ts` 本身 929 行，之后才是 `tools`（5,782 行）与
`system-prompt`（691 行）。B4 那边剩的两条护栏（`T006` / `T009`）仍等 B3.5 与 B5。

## §171 投影的读阶梯：一行的"可用"看三件事，和两条一开始就没有牙齿的判据（B3.1j）

### 一、切片：上游 29 个 `it` 的最后 6 条

`registry.spec.ts` 剩 7 条：1 条 generator effect（`B3.1i2`），6 条读阶梯 —— 就是本片。三段实现
（`viewCheckpoint` / `restore` / `hydrate`）＋ 7 条用例（6 条上游 ＋ 1 条本仓补的
`HydrateNeverRollsAnAlreadyFurtherCellBack`），另外把 `B3.1i` 里被窄化命名的那条
`SuppliesTheExactInheritedCutToLive…` 补全成上游的三条路径（活驱动 / `restore` / `hydrate`）。
`restoreFloor` 在 §170 已落（它属于写侧的"读多少"）。

测试工程不变（`test/Dsh.Session.Projection.Tests` 31 条 → **38 条**），所以 AOT 那一格不动。

### 二、`restore` 的一行"可用"是三个条件的合取

上游写在一行里，但三条各自挡一种**静默**错：

1. **版本对得上** —— 挡"用旧单元折出来的状态接着折"。挡不住时的症状不是报错，是**值偏大**：
   旧状态起点不同，折出来的却是个合法数字。
2. **不早于 `baseSeq - 1`** —— 挡"行比供给的那段还老"。挡不住时起点下标是负的（C# 直接
   `IndexOutOfRangeException`，TS 那边 `events[-1]` 是 `undefined`、于是"跨过缺失序号"那条抛），
   两种都不是"值错了"而是"崩了"——**但真实路径上根本走不到**：`restoreFloor` 保证调用方读的
   那段一定从锚点开始。
3. **不越过供给的末端** —— 挡"日志被崩溃修复截短到某行水位以下"。这一条是**唯一**有真实触发点的
   一条，也是"锚点比自己低一条"那个设计的全部理由：从锚点读回来的空尾部会让 `endSeq` 落到
   水位之下，于是"日志到这儿结束"与"日志被截短了"才分得开。

三条里只有第三条在整份重读时会被绕开（`baseSeq == 0` 时不可用行**允许**从 `init` 重折，
因为那时整份前缀都在手上）。

### 三、两条判据一开始就没有牙齿

**第一处：`viewCheckpoint` 的版本判定。** 上游那条 `it` 的夹具把"版本不符"那一格放在
`countUnit`（纯宿主）上，而实现里"没有 `wire` 就跳过"排在版本判定**之前** ⇒ 那一格是因为
**另一个原因**缺席的。变异 M1（把版本判定删掉）跑出来是**绿的**，原因不是"判据没判住"
而是"被删的规则根本轮不到"。改用 `StableViewUnit`（有视图）当那一格之后 M1 当场红。

同族的第二处更隐蔽：schema 漂移那条 `it` 用 `marksUnit`，而它的**视图合约比状态合约更严**
（`{marks: string[]}` vs `{marks: string[]} | null`）⇒ "状态校验被删掉"与"把状态直接丢给
视图校验"抛出的是**同一句话**，判据分不出是哪一个 `parse` 在起作用（M11 会在那种夹具下保持绿）。
换成 `StableViewUnit`（状态要求 `revision >= 0`，视图对 `revision` 一无所知）之后，
"状态校验被删掉"会让它算出**一个合格的视图**，于是"该抛没抛"露出来。

**第二处：`restore` 那条"拒绝"的变异挑错了落差。** 第一版把 `baseSeq.Value > 0` 改成
`> 1`——只有 `baseSeq == 1` 时才有差别，而三条用例的 `baseSeq` 是 3、3、9 ⇒ 绿。
绿的原因是**变异没落到被判的路径上**，与 §169 的 M13（删 `Dsh.Scope` 的引用）同一个形状。
改成 `< 0`（永不拒绝、一律静默重折）之后三条全红。

**结论写下来**：绿了先问"这个变异在这条路径上可达吗"，再问"判据是不是被另一道闸门兜底了"。

### 四、同一次折叠的两半：`ProjectionRestoreResult`

`restore` 返回 `{ snapshot, checkpoint }`。两半必须来自**同一次**折叠——分开算会让"写回的行"
与"这一帧的值"差一个水位，下次还原就从偏了一格的水位接着折，于是某个键永久少一条事件，
而所有单点用例全绿。本仓给它一个名字（`ProjectionRestoreResult`），理由只是"不让调用方拿到一半"。

刷新后的行**不脱钩**（与 `Checkpoint` 相反）：它们只用于写回，上游同样直接给出折叠中的状态对象。

### 五、`hydrate` 的两道关

1. **"已经完整"那一档**：每个 cell 的水位都等于末端时不再折，只算视图。这是"发布之后又 hydrate
   一次"的路径（cell 是发布时建的，水位正好落在末端）。
2. **不许把更靠前的 cell 退回去**：冷读给的是切点上的状态，若某个 cell 已经更靠前
   （并发路径下发布先跑了一步），用旧状态覆盖就是**把值往回退**——而"退回去"在日志里看不出痕迹。

第二道关**只能靠 `cachedSnapshot` 判**：`TryGetState` 会先把 cell 推进到会话游标，
于是"退回去又被重新推进"与"根本没退"给出同一个值。这是"两种实现合成结果一样时观测量换成
中间产物"的又一例（cell 自己的水位是那个中间产物）。上游有这道守卫但没有用例，
本仓补了 `HydrateNeverRollsAnAlreadyFurtherCellBack`。

### 六、两处"本仓自己补的判据"

上游没有对应用例，但那段代码带着独立的规则，没判据就等于没有：

- **跨过缺失序号**：`restore` 逐条校验 `event.seq == baseSeq + index`。上游没有用例
  （变异 M9 会绿），本仓补在 `RestoreFolds…` 里——**两个行都必须可用**，否则先抛的是
  "重读"那句，这条判不到缺号。
- **行比锚点还老**：`restore` 的三条可用条件里第二条，上游没有用例（M6 会绿）。补在
  `RestoreOverASuffix…` 里。

### 七、变异 15 条：13 红 / 2 绿

| 编号 | 变异 | 结果 |
| --- | --- | --- |
| M1 | `viewCheckpoint` 不看版本 | 红（**改夹具之后**，见三） |
| M2 | `viewCheckpoint` 的坏状态改成抛 | 红 |
| M3 | `viewCheckpoint` 不排除纯宿主 | 红（两段同改） |
| M4 | `restore` 中途起读不拒绝不可用行 | 红（**改落差之后**，见三） |
| M5 | 可用判定漏掉末端上界 | 红 |
| M6 | 可用判定漏掉起点下界 | 红 |
| M7 | 折叠起点多算一条 | 红（3 条） |
| M8 | 刷新行的水位写成 `baseSeq` | 红（空尾部那格） |
| M9 | 不校验缺号 | 红 |
| M10 | 纯宿主状态也写进视图 | 红（4 条） |
| M11 | 不校验可用行的状态 | 红（换夹具之后） |
| M12 | `cachedSnapshot` 的共享水位取最大 | **绿：本片不可观测** |
| M13 | `advanceCell` 不轮转视图缓冲 | **绿：本片不可观测**（§170 M9 的同一条） |
| M14 | `hydrate` 允许倒退 | 红 |
| M15 | `restore` 的可用判定漏掉版本 | 红 |

**M12 为什么绿**：`Drive` 对每个注册项逐条推进，所有 cell 的水位因此**恒等**，
`min` 与 `max` 只在"hydrate 装进来的切点更早 + 另一个 cell 更靠前"这种混合态下才不同，
而那个混合态被 M14 守的那道关挡住了。**M13 为什么绿**：触发者是"cell 落后于会话"，
而活驱动保证它永远不落后；`restore` / `hydrate` 的 cell 都装在它们自己的切点上。两条都不计入覆盖账。

### 八、踩到的两个工具坑

1. **`Path.write_text` 会把 `\n` 翻成 `\r\n`** ⇒ 变异期间磁盘上是 CRLF，`restore()` 复制回 LF。
   `read_text` 走通用换行，所以多段同改照样匹配；但**被 SIGTERM 打断时会留下"CRLF ＋ 一条变异"
   的源码**——本片第一次重跑 M1/M4/M15 就撞上了（前台被杀，锁文件留在那儿，
   `src/` 里留着 M4 的 `baseSeq.Value < 0`）。下次先看工作树有没有变异残留，再从 pristine 还原。
2. **后台跑脚本要重定向到文件**，别让工具层接管道：这一片第一次用 `| tail` 又被信号掐掉了。

### 九、差异 `C234`

四处载体差：`Partial<Map>` → 只读字典；zod 的"抛/捕获"拆成 `Parse` / `TryParse` 两个入口
（这条最重要：它把一段隐式控制流变显式，分界写死为"数据不合格 ⇒ 跳过；校验器规范化出非 JSON ⇒ 抛"）；
匿名返回具名化；`WeakMap.set` → `ConditionalWeakTable.AddOrUpdate`。

### 十、验收点

1. 三段实现（`ViewCheckpoint` / `Restore` / `Hydrate`）与上游逐行对完，含三处"不脱钩/脱钩"的差别；
2. 一行的可用性三条各自有判据（版本、下界、上界），其中两条是本仓补的；
3. `restore` 的拒绝与刷新行、空尾部切点 `baseSeq - 1` 都有判据；
4. `viewCheckpoint` 的"跳过"与"抛出"分界有判据（靠"状态合约比视图合约更严"的夹具）；
5. `hydrate` 的三条路径（完整、装载、不许倒退）都有判据，其中倒退那条只能靠 `cachedSnapshot`；
6. 继承切口在活驱动 / `restore` / `hydrate` 三条路各判一次；
7. 变异 15 条 13 红、2 绿明写；
8. 全仓实测重跑（第 49 次）与基线表逐位对上。

### 十一、状态与下一步

`session-projection` 上游 29 个 `it`：**28 个落地**，剩 1 条 generator effect（`B3.1i2`）。
接下来按依赖顺序：`inbox`（244 行 src / 278 行 spec）与 `runtime-context`（164 / 51）——
它们是 `agent-loop` 的两个入参；`agent-loop/index.ts` 929 行，之后才是 `tools`（5,782 行）与
`system-prompt`（691 行）。B4 剩的两条护栏（`T006` / `T009`）仍等 B3.5 与 B5。
（**§172 之后这一句要读成 29 / 29**：剩下那 1 条已落地。）

## §172 `B3.1i2`：`session-projection` 收尾的一条，和一次打在错层上的变异

### 一、这一条要判什么

上游 `packages/session/session-projection/tests/registry.spec.ts` 第 533 行，29 个 `it` 的最后一条：

```ts
inner.effect(function* () {
  yield inner.sessionProjections.register(marksUnit())
  yield () => { observed = inner.sessionProjections.stateOf(session, 'test/marks') }
})
```

跑完两句断言：观察者读到的 `observed` 是 `{ marks: ['live'] }`（**注册还活着**），
而 `stateOf` 已经是 `undefined`（**卸完已摘**）。真正要判的第一件事是
**这一批内部"后 yield 的先跑"**——另两句只判"顺序生效了没有"。

### 二、`C233` 那句"没有对应形状"是错的

本仓的形状是插件体**返回** `Effect.Disposers([release, observe])`。先前判"没有对应形状"的理由是
"`yield` 出来的 disposer 在 composite 里继续活着"听着像生成器独有的能力。**探针推翻了它**：
断言故意写 `"PROBE"` 看实测值，得到 `{"marks":["1"]}`，**连跑 15 次一致**。

机制不是巧合，是两段代码的位置决定的：

- `Fiber.Effect`（`register` 走这条）在 body **之前** `_disposables.Push(handle)`；
- `CollectBodyAsync(_runner.Execute())`（插件体返回的那批）在 body **之后** 逐条 `Push`。

⇒ 插件体的条目更靠栈顶、先被拆；`register` 的句柄在下面一层、后拆 ⇒ 观察者读到活值。
上游 `yield` 的语义正是"后 yield 的先跑"，两边对得上。

### 三、⚠️ 第一次变异打在 `EffectHandle` 上，跑绿

第一版把 `EffectHandle.DisposeCoreAsync` 的倒序循环改成正序
（`for (var index = 0; index < snapshot.Length; index++)`），期望 `KeepsAYielded…` 红。**结果绿**，
而且 DLL 确实是新编的（单独 `--no-incremental` 重建后又手工跑了一遍整个工程，39 条全过）。

查因：**插件体这一路根本不建 `EffectHandle`**。

```csharp
case EffectType.Disposers many:
    foreach (var fn in many.Items) { _disposables.Push(new DisposerSlot(fn)); }
```

一条一个 `DisposerSlot`，直接压在 fiber 的 `DisposableList` 上；而 `register` 建的 `EffectHandle`
**永远只有一条**（`Fiber.Effect` 的 body 只 `return` 一个 `Effect.Disposer`）⇒ 倒序与正序在长度 1 上同义。
这一条变异挑的东西**本来就观测不到**——与 §169 删 `Dsh.Scope` 的 `ProjectReference` 是同一个形状：
"变异没红"的第二种原因是**它没落在被判的路径上**，不是判据没判住。

### 四、真机制在 `DisposableList.Clear()`

`Clear()` 的 remarks 里写着契约：**返回逆序快照**；`UnloadAsync` 拿这个快照跑
`Task.WhenAll(snapshot.Select(...))`，而这一批条目全是同步的 ⇒ `WhenAll` 按快照序**同步启动、同步跑完**。
所以"后写的先跑"由 `Clear()` 提供，与 `EffectHandle` 无关。把 `Clear()` 的循环改成正序：

```
M16 同一批 disposer 改成正序 → RED | failed=[KeepsAYieldedRegistrationLiveUntilTheCompositeFinishesUsingIt]
```

**只红这一条**，没有连带。两条并排记：

| 变异 | 打在哪 | 结果 |
|---|---|---|
| M16 `DisposableList.Clear()` 正序 | 真机制 | **RED**，命中且只命中这一条 |
| M17 `EffectHandle.DisposeCoreAsync` 正序 | 看起来最像的那层 | **GREEN**，本片不可观测（`register` 的句柄只有一条） |

脚本为这两条多支持了一个源目录（`src/Dsh.Cordis`）：`snapshot()` / `restore()` 改成按目录桶走，
补丁的源文件写作 `cordis:EffectHandle.cs`。⚠️ 这一对是**唯一**改 `src/Dsh.Cordis` 的变异，
而它红了**只说明"这条用例依赖那个顺序"**（下一节）。

### 五、顺序本身另有判据，M16 不替它作证

`Dsh.Cordis.Tests` 里有一条 `Effect_WhenDisposed_ShouldRunDisposersInReverseOrder`（本脚本不跑那个工程）。
所以 M16 红证明的是"**这条用例依赖那个顺序**"，**不证明"顺序有人在看"**——两件事不能合并记账，
否则删掉 `Clear()` 的逆序只会在本工程留一条红，而 `Dsh.Cordis.Tests` 的那条才是主判据。

### 六、判据的 remarks 跟着改

第一版 remarks 写着"同一批内部是逆序（`EffectHandle` 从尾到头跑），把这一批改成正序这条就红"——
**两句都错**（机制错、变异落点错）。现在写的是实测过的那条链：逐条 `Push` → `Clear()` 逆序快照 →
`Task.WhenAll` 按快照序同步启动，并把"M17 绿、M16 红"这一对直接写进 remarks。
这正是本仓的老毛病：**注释里写着一个没验证过的因果，比不写更糟**——它会把下一个人的变异引到错层上。

### 七、差异 `C235`

`generator effect` 的载体：边 yield 边登记 ⇒ 插件体返回清单。两条边界写进条目：
① 同一批内部的逆序与 `EffectHandle` 无关（M16 / M17 就是它的判据）；
② 清单要等 body **返回**才交出去 ⇒ body 中途抛错时这一批一条都不跑（结构化事实）；
上游生成器在这一支跑不跑已 yield 的条目**未实测**，故不作对比结论。

### 八、验收点

1. 上游第 29 个 `it` 落地，`registry.spec.ts` **29 / 29**；
2. 探针先跑（故意断言 `"PROBE"` 看实测值）→ 连跑 15 次确认不是偶发 → 才落正式用例；
3. 机制读到位（`Fiber.Effect` 的 `Push` 位置 / `CollectBodyAsync` / `DisposableList.Clear` /
   `UnloadAsync`），remarks 里不写没实测的因果；
4. **判据能被弄红**：M16 红且只红这一条，M17 绿并明写不可观测；
5. 顺序契约另有判据，不并入本片的账；
6. 全仓实测重跑（第 50 次）与基线表逐位对上，且**表内逐行相加第一次等于合计**
   （4,822 ＋ 5 ＝ 4,827；`AppBoot` 那一格原来是 387 的老数）。

### 九、状态与下一步

`session-projection` **收完**：上游 29 个 `it` 全部落地，工程 **39 条**用例。
接下来按依赖顺序：`inbox`（244 行 src / 278 行 spec）与 `runtime-context`（164 / 51）——
它们是 `agent-loop` 的两个入参；`agent-loop/index.ts` 929 行，之后才是 `tools`（5,782 行）与
`system-prompt`（691 行）。B4 剩的两条护栏（`T006` / `T009`）仍等 B3.5 与 B5。

## §173 `B3.2`：`inbox` —— 一次"全绿但每一步都在抛"，和一次写反的扫描顺序

### 一、这一片要判什么

上游 `packages/core/agent-loop/src/inbox.ts` **244 行**、`tests/inbox.spec.ts` **278 行 / 7 个 `it`**。
它其实是三件事挤在一个文件里：

1. **折叠**（`inboxProjectionDefinition`）：把 `agent/inbox/spliced` 折成两条待处理队列，
   并在**重建时**拒掉说不通的坐标与跨列表重复的身份；
2. **门面**（`ReactLoopInbox`）：`clear` / `claim` / `append` / `prepend` / `replace` / `remove` / `splice`，
   每一次改动都归一化坐标、落一条事件、再发通知；
3. **通知**：`agent/inbox/{inserted,discarded,claimed}`，**不可拦截**，一个监听器抛错不许影响别人。

三件事的失败形态完全不同：折叠错了的症状是"昨天的日志今天读不回来"；门面错了的症状是
"用户看到自己发出去的话被吞了"或"取消通知静默消失"；通知错了的症状是"监听器之间互相拖累"。

### 二、分层：不为四个类型新开工程，但事件载荷必须落在 L4

上游把 `InboxTarget` / `InboxState` / `Inbox` / `AgentEventDispatch` 四个契约放在 `packages/core/agent`，
事件映射用模块增强声明进 `SessionEventMap`。本仓没有跨程序集的类型合并（`C110`），于是：

- **契约类型与实现一起落在 `Dsh.AgentLoop`**（`04-layers-and-seams.md` 的 L5 那一格写的就是它）。
  新建第二个工程去装四个类型不是分层，是把上游的目录结构照搬。
- **`agent/inbox/spliced` 的强类型 record 落在 L4 的 `Dsh.Session`**。理由是依赖方向：
  `Dsh.Session.Json`（L4 桥层）要能编解码它，而让 L4 反向认识 L5 会当场打破方向。
  代价是 L4 认识"inbox"这个词 ⇒ `C236`。
- **消息 ↔ `JsonNode` 的桥**（`SessionMessageNode`）落在 `Dsh.Session.Json`：投影状态必须是
  JSON 纯值，而消息的落盘形状只有那一层知道。实现是"渲染成文本再解析"——慢，但形状的
  **唯一真源**留在 `MessageJson` / `MessageReader`（`C238`）。

`Dsh.AgentLoop` 的引用面是 `Dsh.Ai` / `Dsh.Session` / `Dsh.Session.Json` / `Dsh.Session.Projection`，
**没有 `Dsh.Cordis`**：`ReactLoopInbox` 不认识 `Context`，通知只经 `IAgentEventDispatch` 出去
（真正的实现在 `AgentEventDispatch`，它才需要上下文）。
（这是 `B3.2` 那时的引用面。`B3.3` 为 `runtime-context.ts` 的 `ctx.on('session/event')` 加了
`Dsh.Cordis`——**是另一个文件带进来的，不是 inbox 需要它**，见 §174 第二节。）

### 三、⚠️ 第一条接缝漏了：每次 append 都在抛

第一批 12 条判据写完就跑，结果是**红**，而且红得很奇怪：日志里每一条失败带的都是**同一句话**

```
session event "agent/inbox/spliced" at seq 0: event type "AgentInboxSplicedEvent"
has no snapshot rule; either detach its mutable fields or register it as having none
```

`Session.append` 对每条事件走 `SessionEventSnapshot.Capture`，那张表要求"要么有脱钩规则、
要么显式登记为没有可变面"，否则构造期抛。我给这个新事件**一样都没做**，
于是每条用例的第一次 append 就炸了。补上规则（`Inserted` 逐条 `Detach()`）之后 12 条一次全绿。

⚠️ 那次的日志被 SIGTERM 截断，所以这里不报"几条失败"这种数；能确证的是**失败消息只有这一句**
（`grep -c "no snapshot rule"` 与失败行数相等）。**"每一条都因为同一句话红"意味着问题在被测代码
之外的那层接缝上**，而不是判据写法——顺着这句话查，比逐条改断言快得多。

补规则之后还有两件事跟着来，都不是可选的：
① `AgentInboxSplicedEvent.Inserted` 必须是 `init`（脱钩靠 `with` 表达式）；
② 才可能有 M27（`Inserted = splice.Inserted`，即"引用不复制"）这条变异，也才有
`DetachesTheInsertedListFromTheCaller` 这条判据。**后者只能从 `splice` 这一路看得见**——
门面自己的 `append` 每次都造新列表，判断"调用方共享"这件事在那一路上永远不成立。

### 四、扫描顺序：注释和实现一起写反了

折叠与门面各有一处"跨两条列表查重复身份"。我按"**被改的那条在前、另一条在后**"写了实现，
注释也照着写了。上游不是这个规则：

```ts
target === 'next-turn' ? [...next, ...state['next-step']] : [...state['next-turn'], ...next]
```

两支**都是 `next-turn` 在前**（就是整份状态的自然顺序，与这次改的是哪一条无关）。
`mutate` 里那两支同理。报错文案取"先撞上的那个 id"，所以顺序不是排版——
两条列表各撞一次时，换顺序会报出另一个 id。

这条**上游没有判据**，于是本仓自己补了一条，夹具必须让两条列表**各撞一次**：
`next-turn = [queued]`、`next-step = [step]`，往 `next-step` 插 `[queued, step]`。
自然顺序先扫到 `queued`（与 `next-turn` 撞）；按"被改的那条在前"扫会先撞上 `step`。
**写侧与折叠侧各判一次**——两处是两份实现，只判一处的话另一处写反仍然全绿。

### 五、变异 33 条：32 红 / 1 绿并明写不可观测

脚本 `porting/scripts/mutate_inbox.py`，**两条通道**（`inbox` 18 条判据 / `json` 169 条）。
覆盖：折叠的四个坐标分支与两处身份检查、外层文案与内层原因、写侧归一化的四支、
`removedCount` / `outcome` 的缺席条件、`clear` 的顺序与条数、`claim` 的三位、
通知的先后与载荷、`append` 的位置、"注册没了"的那两半、编码器的键序、
append 期的脱钩、wire schema 的三支、通知的逐条隔离、读侧的两处拒收。

唯一绿的是 **M4**（把 `splice.Start > inbox.Count` 放宽 5 格）：查因不是判据弱，而是那一支
**与第四个合取项逻辑重复**——`removedCount >= 0` 时 `start > count` ⇒ `start + removedCount > count`，
而 `removedCount < 0` 被第三个合取项先拒。上游那句 `start > len || start + removedCount > len`
有同样的冗余，本仓照抄不删（删了一个结果也不改），并在脚本里明写"这一支不配变异"（§161 的同一条纪律）。

另外两条是从"变异跑不成"里改出来的：M8 第一版只删 `, error);`，结果 CS0168
（`error` 声明未用）⇒ **变异自己编不过**；本仓警告即错误，得补一句 `_ = error;`。
M32/M33 是读侧的，必须换工程跑——见下一节。

### 六、上游没判的地方，本仓补了 8 条

`inbox.spec.ts` 那 7 个 `it` 一次都没碰 `claim`（唯一真的**消费**队列的方法），也没有判过：

| 自补判据 | 不判会怎样 |
| --- | --- |
| `claim` 的顺序 / 不丢弃 / 带回合号 | 模型先看下回合提示再看本步插话；用户以为消息被吞 |
| 两条列表的扫描顺序 | 报出另一个 id（见 §四） |
| 空操作不落事件 | 日志每次多一条空 splice，投影不变，没有任何东西会红 |
| 坐标守卫其余四支 | 只断言外层抓不住（内层换成越界异常，外层仍是同一句） |
| 同一次改动里"丢弃先于插入" | 监听器先看见新消息、后看见它替换掉的那条 |
| `inserted` 与调用方脱钩 | 日志在 append 之后自己变长 |
| 一个监听器抛错不拖累别人 | 后续监听器全被饿死，而通知"消失"没有痕迹 |
| wire schema 的规范化（剥未知键、元素不校验） | 检查点里存进上游不会存的东西；或拒掉上游读得下去的日志 |

### 七、读侧是另一个工程在判

`inbox` 那 18 条走的全是**强类型事件**：会话在内存里存 record，折叠拿到的也是 record，
`SessionEventReader` **一次都不会被调到**。于是编解码那半边单独落在
`test/Dsh.Session.Json.Tests/InboxSpliceJsonTests.cs`（6 条）：键序、可选键缺席、两种形状的
逐字节往返、未知 `target`、未知 `outcome`、`inserted` 里不是消息的元素。M32 / M33 就是它的牙齿。

⚠️ 顺手记一个猜错的形状：第一版断言写成 `"inserted":[{"role":"user"`，实测消息的键序是
`content` / `source` / `role` / `id`（用户消息的 `role` 在**第三位**）。断言猜形状这种事，
这一片又中了一次。

### 八、差异 `C236`–`C239`

- **`C236`** 事件类型与 `InboxTarget` 落在 L4 `Dsh.Session`（上游落在 `core/agent`）——
  理由是 `Dsh.Session.Json` 不能反向依赖 L5；
- **`C237`** 载荷键序 `target, start, removedCount?, inserted, outcome?`：`removedCount` 在
  `inserted` **之前**，而两个可选键"生产者写了才写"（编码器不替生产者归一化，显式 `0` 原样保留）；
- **`C238`** 三处载体差：① 每次读都解码一份新快照（上游给的是活对象）⇒ 别在热路径上每步读整份；
  ② `Math.trunc` / `NaN→0` 两支在 C# 表达不出（参数是 `int`），`splice(NaN, NaN, …)` 那条
  上游用例只能传 `0`，**同一件事的结果、少了那条守卫**；③ `JsonNode` 不能有两个父节点 ⇒
  折叠里每次都要 `DeepClone` 留下的元素（上游 `toSpliced` 共享引用），代价 O(列表长度)；
- **`C239`** 通知载荷只送"消息 ＋ 可选回合号"（上游带 `agent` 主体并按 carrier 过滤），
  `IAgentEventDispatch` 只暴露 `emit`（`serial`/`waterfall` 留给后面、现在暴露等于给两个
  没有调用点的方法留下"已经接好"的假象），且 `threw` / `rejected` 合并成一句 `failed`
  ——`EmitContained` 的回调对两种情况都只给 `Exception`，分不出来的是"同步抛还是异步拒"。

### 九、验收点

1. 上游 7 个 `it` **全部落地（7 / 7）**，另补 8 条自判据（`Dsh.AgentLoop.Tests` **18 条**）；
2. 读侧另开 6 条（`Dsh.Session.Json.Tests` 163 → **169**），并有 M32 / M33 两条牙齿；
3. **判据能被弄红**：33 条变异 **32 红 / 1 绿并明写不可观测**（M4 与第四个合取项重复）；
4. 三条判据是从"绿得可疑"里挖出来的：缺脱钩规则（§三）、扫描顺序（§四）、
   坐标守卫"只断外层抓不住"（§六）；
5. 新工程同时进了 `Dsh.slnx` 与 `Dsh.Architecture.Tests` 的装载集合（护栏那次是**当场红**的）；
6. 全仓实测重跑（第 51 次）：**4,846 通过 / 5 跳过 / 0 失败（总计 4,851）**，40 个工程（36 个真测试工程 ＋ 4 个 `TestSupport*` 夹具 exe 报 `NO-SUMMARY`），逐位与基线表对账、表内逐行相加仍等于合计。

### 十、状态与下一步

`inbox` **收完**（上游 7 / 7）。`Dsh.AgentLoop` 开张（第 34 个 src 工程），
`Dsh.AgentLoop.Tests` 是第 40 个测试工程。

接下来仍是 `agent-loop` 的另一个入参 `runtime-context`（164 行 / 51 行 spec），
然后 `agent-loop/index.ts`（929 行）、`tools`（5,782 行）、`system-prompt`（691 行）、
`agent`（1,656 行）。B4 的两条护栏（`T006` / `T009`）仍等 B3.5 与 B5。

⚠️ 那句"51 行 spec"是**错的**：只数到了 `runtime-context.spec.ts` 一个文件，
`system-prompt-projection.spec.ts`（222 行 / 8 个 `it`）也判这个文件——见 §174 第一节。

## §174 `B3.3`：`runtime-context` —— 一个"判不了自己名字"的 spec，和一次被 shell 吃掉的登记

### 一、这一片要判什么，以及上一片把它数错了

上游 `packages/core/agent-loop/src/runtime-context.ts` **164 行**，里面是**两个类**：

- `SystemPromptProjection`（107 行）：决定渲染好的系统提示词怎么落到会话表面上——追加还是替换头、
  要不要把还活着的尾节点清空；它**只算不提交**；
- `RuntimeContextProjection`（50 行）：跟着"最后一条留存的运行时上下文快照"走，恢复一次、
  然后订阅 `session/event`；同样只算不提交。

§173 的第十节写着"接下来是 `runtime-context`（164 行 / 51 行 spec）"。**那个 51 行只数到了一个文件。**
按 `it` 数依赖：

| spec 文件 | 行数 | `it` |
| --- | ---: | ---: |
| `tests/runtime-context.spec.ts` | 51 | **1** |
| `tests/system-prompt-projection.spec.ts` | 222 | **8** |

第二条 `grep SystemPromptProjection` 一次就查到，落在 `tests/system-prompt-projection.spec.ts`——
它直接 `new SystemPromptProjection(session)`，是这个类**唯一**的判据。若照 51 行那份动手，
**107 行里三分之二的代码一条判据都不会有**，而"覆盖率"看上去还挺正常。

这是同一条教训的第二次：**按函数/`it` 数依赖，不按文件名数**。§173 里它表现为"一条 `describe` 不是一个面"，
这里表现为"一个源文件不只有一个 spec"。

### 二、落位与依赖面：`Dsh.Cordis` 是另一个文件带进来的

两个类都住 `src/Dsh.AgentLoop/`（L5，上游同在 `@deepseek-ai/dsh-agent-loop`），不新建工程。
代价是 `Dsh.AgentLoop.csproj` 多了一条 `Dsh.Cordis` 引用——因为 `RuntimeContextProjection`
的构造函数要 `ctx.On(SessionStore.EventEvent, …)` 才能跟着权威事件走。

⚠️ **这条引用不属于 `inbox`。** §173 第二节写着"`Dsh.AgentLoop` 的引用面…没有 `Dsh.Cordis`"，
那句话当时是对的（`ReactLoopInbox` 不认识 `Context`），现在整句话过期了。改法不是删掉它，
而是把它标成**那一片的事实**、并指向本节——**一个工程的引用面会随文件多起来而变，"某一片当时的引用面"
不是永久真理**。

`SystemPromptProjection` **不碰 `Context`**：它每次调用都重读一遍会话表面，没有任何状态要跟。

### 三、⚠️ 上游那 1 个 `it` 判不了它名字里的两件事

`runtime-context.spec.ts` 那一条的名字是 *"restores the latest visible owned snapshot and ignores other sessions"*。
逐字读它，会以为"最新"和"忽略别的会话"都被判住了。实际两件都没判住：

**① "最新"分不出来。** 那个用例追加了两条快照（`retained`、`shadowed`），但**第二条被压缩遮蔽了**，
于是恢复时表面上只有一条可见快照。**"新到旧找第一条"与"旧到新找第一条"给出同一个答案。**
本仓补的 `RestoresTheNewestVisibleSnapshotNotTheOldest` 让两条都可见，方向写反就会挑中老那条
（变异 M10 实测红）。

**② "忽略别的会话"是没有正对照的否定断言。** 那一格断言的是"另一个会话写了一条快照，本会话的
`project('retained')` 仍返回 `undefined`"。一个**压根没订阅**的实现（构造里那个 `ctx.on` 删掉、
或句柄没交出去）给出同一个结果——它绿得毫无信息。本仓补的 `FollowsANewSnapshotOnTheSameSession`
才是正对照：同会话来了新快照，`project(同一段文本)` 必须返回 `undefined`（认下了）；
没认下就返回一条消息（变异 M13 / M19 都打在这里）。

这是本仓第四次遇到"否定断言要有正对照"（前三次：`off()` 的引用相等、通知路径的"没被调用"、
护栏里"载重的排除必须配正对照"）。**否定断言的反面必须有人证明它是可达的**，否则它只是在
描述"什么都不会发生"。

### 四、系统提示词的三个细节：三态的 `text`、最新而不是头、返回顺序

**① 一个系统节点的 `text` 是三态（不是两态）。**

```ts
const text = content.length === 0 ? '' : textOf(event.data.message)
// textOf: 恰好一个块且是文本块 ⇒ 那句话；否则 undefined
```

- `''` —— 内容块列表为空 ⇒ **休眠**（不提供有效文本，也不要求反复替换）；
- `undefined` —— 活着但**读不出一句话**（多块、或唯一那块不是文本）⇒ **必须被归一化**；
- 非空串 —— 就是那句话。

把 `undefined` 也算休眠，多块提示词和推理块节点就会永远留在表面上——而它们派生成
"内容奇怪或没有内容"的消息，模型每次请求都看得见。上游第 1 个 `it` 判的就是这件事。

反过来，**"多块"也不等于"第一块"**：把 `textOf` 简化成"找第一个文本块"，
"渲染结果恰好等于第一块"的那一次会被判成没变 ⇒ 那个节点永远归一化不了。**上游 8 条没有一条判这个**，
本仓补了 `DoesNotTreatTheFirstBlockOfAMultiblockNodeAsItsText`（变异 M9 打在这里）。

**② 有效提示词是"最后一个还活着的节点"，不是头。**

```ts
const latest = nodes.findLast(node => node.text !== '') ?? head
if (latest.text === rendered) return []
```

连续序列第一次改提示词是**追加**：表面上变成 `[v1, user, v2]`，此时头是 `v1`、有效的是 `v2`。
拿头去比新文本，`v1 !== v2` ⇒ 每次请求都再追加一个系统节点。上游第 6 个 `it` 的
"`Project('v2') == []`"那一格判的就是它（变异 M4）。

**③ 归一化那一支的返回顺序是契约。**

```ts
const updates = nodes.slice(1).filter(node => node.text !== '')
  .map(node => this.replace(node.seq, ''))
if (head.text !== rendered) updates.push(this.replace(head.seq, rendered))
```

先清**每一条**还活着的尾（自头往后），**最后**替换头。两条替换互不重叠 ⇒ 顺序在功能上没差别，
但日志里的先后与上游就不一样了；而"只清最新那条"会让中间那版提示词留在表面上，
下一次"能读历史"的路由恢复时它又成了"有效提示词"——模型看到的是**中间那一版**。
上游第 7 / 8 个 `it` 判到了"头 ＋ 一条尾"的两格，本仓补的 `EmptiesEveryActiveTailNotJustTheLatest`
把它扩到"两条尾 ＋ 顺序"。

另有一个**不写出来就一定会写错**的地方：`head.text !== rendered` 里左边是 `string | undefined`。
C# 写成 `head.Text == rendered` 会走字符串的**序数相等**（`null != "v1"` 为真），这一支是对的；
但写成 `head.Text ?? "" == rendered` 就把 `null` 当成空串 ⇒ 多块头永远归一化不了（变异 M2）。

### 五、变异：23 条 22 红，一条绿是"不可观测"、一条是"变异自己编不过"

脚本 `porting/scripts/mutate_runtimecontext.py`：一个源目录（`src/Dsh.AgentLoop`）、
一条通道（`Dsh.AgentLoop.Tests`）。逐条红线：

| 变异 | 打的判据 |
| --- | --- |
| M1 休眠的尾也清 / M6 去掉"渲染为空" / M8 空内容读成 `null` | `EmptiesAllActiveNodesWhenClearingAnInHistoryPrompt` 等 |
| M2 头文本 `null` 当空串 / M9 多块取第一块 | `ClearsMultiblock…` / `DoesNotTreatTheFirstBlock…` |
| M3 尾扫描从 0 起 / M5 尾扫描倒序 / M7 路由能力判反 | 顺序与分支那几条 |
| M4 "最后一个活着的"退化成头 | `AppendsAChangedPromptAfterCachedHistory…` |
| M10 恢复从旧到新 | `RestoresTheNewestVisibleSnapshotNotTheOldest` |
| M11 "标记有过"挪进可见性判断 | `DistinguishesNeverExistedFromNoneRetained` |
| M12 不判"归本投影管" / M13 不判会话身份 / M14 不看 `sourceEventSeqs` / M15 遮蔽也不清 | 订阅那四条 |
| M16 三态压成一态 / M17 不写那句"没有" / M18 清空也带 `form` / M19 只比存在性 | 三态与清空那两条 |
| M20 `Dispose` 空实现 / M21 恢复不看表面 / M23 替换不带被遮蔽节点 | 卸载、恢复、表面层 |

**M22（先订阅再恢复）实测绿。** 查因不是"判据没牙"：恢复阶段**一条事件都不产生**，
两条顺序给出同一份状态。上游把它写成先恢复，本仓照抄——但源码里那句
"恢复必须在订阅之前，否则会把刚收到的那条覆盖掉"是**没实测过的因果**，已按实测改写成
"顺序照上游、本仓测不出差别、不当判据用"。**照抄与判得住是两件事，注释里不能混着写。**

**M16 第一版 BUILD FAILED（CS0414）。** 第一版直接把 `!_seen &&` 删掉，于是 `_seen`
赋值后再没被读过——本仓警告即错误。留下的写法让 `_seen` 被读一次、条件恒等于 `current.Length == 0`。
与 §173 的 M8（CS0168）同族：**变异自己也得先能编译**，否则"红"是编译失败的红。

### 六、上游没判的地方，本仓补了 11 条

`system-prompt-projection.spec.ts` 的 8 条 ＋ `runtime-context.spec.ts` 的 1 条，一共 9 个 `it`。
补的 11 条（4 ＋ 7）一条一格：

| 自补判据 | 不判会怎样 |
| --- | --- |
| `DoesNotTreatTheFirstBlockOfAMultiblockNodeAsItsText` | 多块节点的"文本"被当成第一块 ⇒ 永远归一化不了 |
| `ProjectsWithoutOwningTheCommit` | 顺手把事件也追加了 ⇒ 连跑三次写三条，而九条上游用例一条都不管这个 |
| `KeepsTheHeadWhenNormalizingAnAlreadyMatchingPrompt` | 每个新序列多写一条"v1→v1"，头节点序号静默换人 |
| `EmptiesEveryActiveTailNotJustTheLatest` | 中间那版提示词留在表面上，恢复后它就是"有效提示词" |
| `FollowsANewSnapshotOnTheSameSession` | 没订阅也能让"忽略别的会话"绿（§三 ② 的正对照） |
| `ClearsTheRetainedNodeWhenAReplacementCitesIt` | 压缩之后快照永久消失，而日志里"写过"的记录还在 |
| `KeepsTheRetainedNodeWhenAReplacementCitesSomethingElse` | 把"引用了留存节点"这层判断去掉 ⇒ 每次压缩都丢快照 |
| `DistinguishesNeverExistedFromNoneRetained` | 新会话收到"更早的快照不再生效"——它从没被告知过 |
| `WritesTheClearedMarkerWithoutContributions` | 清空那句带上空的 `sections`，读侧以为"由零个贡献方装配" |
| `RestoresTheNewestVisibleSnapshotNotTheOldest` | 用老那版快照判"已写过"（§三 ①） |
| `StopsFollowingAfterDispose` | `Dispose` 空实现 ⇒ 监听器永不摘、对象泄漏，而长驻进程里没人发现 |

⚠️ 有一条**不配判据**：`TextOf` 对"多块快照"返回 `null` 而不是 `""`。清空时渲染结果换成那句
`Current runtime context: none…`（非空），于是 `null` 与 `""` 都不等于它——**两条路写出同一件事**。
（同一个 `null`／`""` 在 `SystemPromptProjection` 那边就**必须**分得开：`""` 是休眠、`null` 是活着。）
判"不可观测"而不是"判据弱"，与 §161 / §173 M4 同一条纪律。

### 七、⚠️ 两条工具上的坑，都是"静默"的

**① `diff_register.py new` 的参数里有反引号，被 shell 吃掉了。**
第一次登记 `C240` 时直接敲在命令行上，于是 `ctx.on('session/event', …)` 变成了空串、
`` `IEffectHandle` `` / `` `IDisposable` `` / `` `_subscription` ``全部消失，而脚本**照常打印"已登记 C240"**。
存储层没有任何东西会红——一条正文残缺的条目与一条正文完整的条目长得一样。
修法：把参数写进一个 `.py` 文件，用 `subprocess.run(argv 列表)` 调脚本（不经 shell）。
**含反引号或 `$` 的文本给 shell 必须走文件 ＋ python 拼接**——这条教训已经写进 `MEMORY.md`，
这次是它第一次以"工具自己的参数"形式复现。

**② `--created` 的默认值写死成 `2026-10-23`。**
于是每一次 `new` 都记成那一天：台账里"最近加的条目"看起来比老的（`2026-10-27`）还早，
而 `check` 只校验测试路径，不管日期。已改成 `datetime.date.today().isoformat()`；
`update` 也补上了 `--created`（否则一条写错日期的条目只能删号重登，而**编号正是别处引用的东西**）。
C240 就是靠这条新参数改回的 `2026-10-30`。

### 八、差异 `C240`、`C241`

- **`C240`**：上游 `ctx.on(...)` 的 effect 归*调用方的 agent 级 fiber*，谁也不用记住那个句柄；
  本仓 `Context.On` 同样返回 `IEffectHandle`，但没有东西替调用方持有它 ⇒
  `RuntimeContextProjection` 实现 `IDisposable` 并把句柄存进 `_subscription`。
  与 `SessionPreparation` 同法（C# 的 `using` 就是上游"随 fiber 卸载"）。
- **`C241`**：两处契约类型的载体差。① 上游 `intent: SurfaceIntent<'system/message'>` 是**条件类型**
  ⇒ "追加却带了 `sourceEventSeqs`"在编译期就不成立；本仓拆成 `SurfaceOp` ＋ 可空的
  `SourceEventSeqs`，"替换才有值"成了约定，配套关系交给表面层（`Session.Append` 要求
  `replace` 的 `sourceEventSeqs` 覆盖全部被遮蔽节点——变异 M23 就是被那一层抓红的）。
  ② 上游 `SystemPromptDecisionInput` 是 interface，本仓是 `readonly record struct`；
  `default` 恰好等于上游的 `REPLACING` 常量（两个 `false`）。

### 九、验收点

1. 两个 spec 文件的 **9 个 `it` 全部落地（9 / 9）**：`SystemPromptProjectionTests` **12 条** ＋
   `RuntimeContextProjectionTests` **8 条**（`Dsh.AgentLoop.Tests` 18 → **38**）；
2. **判据能被弄红**：23 条变异 **22 红 / 1 绿并明写不可观测**（M22），另有一条第一版 **BUILD FAILED**（CS0414）；
3. 三条判据是从"绿得可疑"里挖出来的：上游那 1 个 `it` 的"最新"（§三 ①）、"忽略别的会话"缺正对照（§三 ②）、
   多块 ≠ 第一块（§四 ①）；
4. 一处**注释与实测不符**已改：`RuntimeContextProjection` 构造里"恢复必须先于订阅"那句因果
   （不可观测 ⇒ 改成"照抄上游、不当判据用"）；
5. `Dsh.AgentLoop` 的引用面多了 `Dsh.Cordis`，§173 第二节那句过期描述已就地标注并指向本节；
6. 全仓实测重跑（第 52 次）：**4,866 通过 / 5 跳过 / 0 失败（总计 4,871）**，36 个测试工程
   （40 个 `test/*/*.csproj`，4 个 `Dsh.TestSupport*` 夹具报 `NO-SUMMARY`），
   与基线表逐位比对**不一致 0 处**、表内逐行相加等于实测合计。

### 十、状态与下一步

`runtime-context` **收完**（上游 9 / 9）。`Dsh.AgentLoop` 到此为止有 `inbox` 与两处投影，
共 **38 条**判据。

接下来是 `agent-loop` 的本体：`index.ts`（929 行）、`tool-calls.ts`（290 行）、
`assistant-stream.ts`（140 行）、`tools`（5,782 行）、`system-prompt`（691 行）、
`agent`（1,656 行）。B4 的两条护栏（`T006` / `T009`）仍等 B3.5 与 B5。

⚠️ 报数这一轮又见那个挂住的家族，而且**只少一条**：`Dsh.Loader.Tests` 901 秒报 77（真实 78）。
另记一条新的漏法：**分批跑会整块漏掉某一段**（`Dsh.Scope.Tests` 因区间从 23 起被跳过，
事后补跑 22 / 0），而漏掉的那一段**不会自己报错**——逐工程与表比对才是唯一闸门。

## §175 进度百分比：三个口径，和一次差点写错的「数字过期」

### 一、问题

"移植完成了百分之多少"没有唯一答案——**分子与分母都可以选**。本节把三个口径都算出来，
并把每个数字的**来源**写死，免得下次换一个人重算时得出另一个数然后去改账本。

### 二、分母：`00-reference.md` 的批次表，可复算

| 批次 | 内容 | 行数 |
|---|---|---|
| B0 | 插件内核（cordis / schemastery / cosmokit / loader / util） | 6,967 |
| B1 | LLM 适配与流 | 8,943 |
| B2 | 会话日志与持久化 | 16,860 |
| B3 | 循环·工具·提示词 | 11,175 |
| B4 | 装配与 headless CLI | 10,360 |
| B5 | 协议服务 | 4,100 |
| **脊柱 B0–B5** | | **58,405** |
| T | 测试基建 | 7,201 |
| U | 产品 UI（**明确不做**） | 168,434 |
| — | 其余（`scripts/` ＋ 未纳入批次的产品能力） | 580,734 |
| | **全仓生产源码** | **646,340** |

`python porting/scripts/count-scale.py --repo E:/GitHub/deepseek-harness` 逐行复算过，
**六个批次与三个合计一个不差**。

⚠️ **一次差点写错的结论**：先用 `packages/llm/*/src` 通配量出 B1 = **14,352**，
与表里的 8,943 差 5,409，第一反应是"表过期了"。**不是。** `count-scale.py` 用的是**逐个包列的清单**
（B1 只有 `llm` / `llm-deepseek` / `llm-deepseek-api-key` / `llm-retry` / `token-meter` 五个），
`packages/llm/*` 还含 `llm-pi-ai`、`llm-deepseek-account`、`plugin-package-inventory-deepseek`、
`deepseek-llm-api-extensions` —— 那四个**不在 B1 范围里**。
**"我量的数和账本不一样"要先问口径，再问时效**；两者混淆就会去改一个本来正确的表。

### 三、分子：按批次逐块加，B3 按文件加

| 批次 | 状态 | 分子（行） |
|---|---|---|
| B0 / B1 / B2 / B4 | 已完成 | 6,967 ＋ 8,943 ＋ 16,860 ＋ 10,360 = **43,130** |
| B3 | 已完成 `core/scope`（471）＋ `agent-loop/inbox.ts`（244）＋ `agent-loop/runtime-context.ts`（164）＋ `core/system-prompt`（691） | **1,570** |
| B5 | 未开工 | 0 |

B3 的 11,175 可分解为 `agent`(1,656) ＋ `agent-default-model`(97) ＋ `agent-loop`(2,478) ＋
`scope`(471) ＋ `system-prompt`(691) ＋ `tools`(5,782)，**逐位相加正好 11,175**——
这条验算是"分母没被别的批次污染"的唯一证据。

### 四、三个读数（都写口径）

| 口径 | 算式 | 结果 |
|---|---|---|
| **按脊柱行数**（推荐） | 44,700 / 58,405 | **76.5 %** |
| 按批次数（等权，B3 折算 14.0 %） | (4 ＋ 0.140) / 6 | 69.0 % |
| 相对全仓生产源码 | 44,700 / 646,340 | 6.9 % |
| 若把 T 测试基建计进分母与分子 | 51,901 / 65,606 | 79.1 % |

**口径差异的全部来源**：① `U 产品 UI`（168,434 行 / 26.1 %）与 `其余`（580,734 行，含
`experimental/*` 的 `inspector` 16,086、`webworker-runtime` 14,155）**不在首批范围**，
它们是"分母里有、永远不进分子"的部分；② `T` 测试基建已建但"完成度"没有可数的判据，
计入与不计入都站得住；③ **行数不是工作量**——B3 剩的 10,296 行里有 `tools`（5,782，含
`ptc.ts` 792 行与两份类型表 1,151 行），而 B0 的 6,967 行里 `vendor/cordis` 只有 2,696 行
却依赖 351 个包。**按行数算进度会系统性低估难点批次。**

⚠️ **上表每收完一个"整文件"重算一次。** §177 收尾时它还是 B3.3 的快照（75.4 %），因为 `system-prompt` 的 691 行
按整文件口径没落完；§178 收完 `refreshContext` 与 `scoped.spec.ts` 之后，`system-prompt`（691）正式进分子，
于是 B3 的分子从 879 变成 **1,570**、脊柱读数从 75.4 % 变成 **76.5 %**（B3 自身 7.9 % → **14.0 %**）。
**这不是"进度涨了两个点"，是同一批代码换了个记法**——下一片 `agent.ts`（1,656）同样要等它整份收完才进分子。

### 五、B3 还剩多少

**9,605 行**：`agent-loop` 本体 2,070（`index.ts` 929 / `agent.ts` 705 / `tool-calls.ts` 290 /
`assistant-stream.ts` 140 / `constants.ts` 6）、`tools` 5,782、
`agent` 1,656、`agent-default-model` 97。（`system-prompt` 691 行已在 §178 收完，从这份清单里划掉；
验算：11,175 − 1,570 = 9,605。）

### 六、一句话

**脊柱 76.5 %、B3 自身 14.0 %、相对全仓 6.9 %** —— 三个数都对，取决于分母。
对外只报第一个时，必须带上"不含 UI 与 experimental"这半句。

## §176 `B3.4a`：`system-prompt` 的渲染层 —— 一片"只收纯函数"的切法，和一次红错了对象的变异

### 一、为什么先切这一片

`packages/core/system-prompt/src/index.ts` 是**单文件 691 行**。按"一个文件一片"的惯例它该是一整片，
但它的判据分在**三个** spec 里：

| spec | 行数 | `it` 数 | 展开执行 |
|---|---:|---:|---:|
| `tests/system-prompt.spec.ts` | 812 | 53 | 含 `.each` |
| `tests/scoped.spec.ts` | 247 | 14 | — |
| `tests/tool-order.spec.ts` | 115 | 12 | 15 |

**79 个 `it` / 约 95 次执行**，一次收不完。于是切分的依据从"文件"改成
**"判据能不能先立住"**：

- **B3.4a（本节）**：纯函数那半 —— `renderPrompt` / `renderContextSections` /
  `joinContextSections` / 插值器，＋ `SectionOrder`（32 项）/ `ContextOrder`（7 项）两张位置表；
- **B3.4b**：服务本体 —— `assemble` ＋ `section` / `context` / `suppressRuntimeContext` /
  `tools` / `variable` 五个注册方法 ＋ `toolOrder` 的校验与 `orderTools` ＋ `complete` 分区还原
  ＋ `ctx.waterfall` 接线；
- **B3.4c**：`refreshContext` ＋ `scoped.spec.ts`。

**⚠️ 下一片不能是 `agent-loop/index.ts`（929 行）**，尽管它更"整"。依赖顺序是
`system-prompt` → `agent.ts` → `agent-loop/index.ts`：`index.ts` 的 `prepare()` 直接
`new ReactLoopAgent(...)`，而 `agent.ts` 第 32 行
`import { joinContextSections, renderContextSections, renderPrompt } from '@deepseek-ai/dsh-system-prompt'`。
渲染层不先立住，那 929 行会在第一句就卡死。

**引用面按片长，不按包长**：`Dsh.SystemPrompt.csproj` 只引 `..\Dsh.Ai`（`ToolSchema` 用它），
**不引** `Dsh.Scope` —— `ScopedLayers` 只出现在服务本体里，那是 B3.4c 的事。

### 二、上游留的三个空档

**① `interpolate: false` 在"分区"那侧一条 `it` 都没有。** 它只在 `assemble()` 的 `it.each`
里被间接覆盖（属 B3.4b）。自补 `KeepsALiteralSectionUninterpolated`，并把两处
`interpolate: false` 拆成**两条变异**（M13 / M14：分区那处、上下文那处）——两条各自红，
证明这是**两个独立判断**，不是一处开关。

**② "值里的 `{{b}}` 不再被扫"那条缺正对照。** 一个把替换结果当结尾的实现同样通过它。
补 `SubstitutesAdjacentReferences`（相邻两个引用）与 `KeepsScanningTheLiteralAfterASubstitution`
（替换之后再出现的引用要接着扫）——指针前进量写错的两个方向各一条。

**③ 分区表那条 `it` 自己的清单就漏了两项**（`TOOL_COMPUTER_USE`、`MCP_SERVERS`）。
本仓那条判**全表 32 项**，并在 remarks 里明写上游清单的漏项。

### 三、`.NET` 的 `$` 第二次咬人

上游 `VARIABLE_NAME = /^[a-z][a-z0-9_]*$/`。照抄成 `^…$` 在本仓**不会红**，但会把
`{{a\n}}` 从"malformed"挪到"unknown"这条路上——**两条路都抛，上游零用例会红**，
于是这个偏差可以一路躺到 B4。必须 `\A…\z`（登记 `C244`）。
第一次是 `C183` ⑤ 的包名锚点，同一个坑。

配套的钉子：`{{constructor}}` 被拒在**本仓结构上恒真**——`OrderedDictionary.TryGetValue`
没有继承来的成员可找，JS 那边的原型链问题在这里不存在（`C245`）。**记下来当钉子，不当判据用**：
一条永远绿且永远绿得对的断言，写进判据会让覆盖率账本虚高。

`C242`（`AssembleContext` 的可扩展性：上游靠声明合并，本仓派生一层）与
`C243`（位置表名字：上游编译期 `keyof` → 本仓运行期抛 `ArgumentOutOfRangeException`）
都是载体差，都 accepted。

### 四、22 条变异：一条红错了对象

`porting/scripts/mutate_promptrender.py` 22 条，**全红 / 0 绿 / 0 编译失败**。
其中 M2 第一版**红了但不是它名字里的那件事**：

```
第一版：整块删掉  if (text.Length > 0) { rendered.Add(text); }
         → 7 条红，含 SubstitutesAdjacentReferences 等无关项
        （实际测的是"一个分区都不加"）

改成：只去掉 if (text.Length > 0)，保留 rendered.Add(text);
         → 红 DropsEmptySectionsWithoutLeavingExtraSeparators
            ＋ FiltersOutEmptySectionTextFromRenderPrompt，expected-hit 两条全中
```

**"红了"不等于"判据判住了"**——红一片无关项和一个都没红，在这个意义上是一类事故：
都不知道自己测的是哪一句。

另有一条老纪律再次适用：**变异自己也得能编译**。M10 删掉 `if` 会让 `value` 变成未使用
（CS0219 / CS8602），于是写成 `variables.Count < 0 && value is null` —— 条件恒假但变量在用。

### 五、落地与报数（第 53 次实测）

- 新工程 `src/Dsh.SystemPrompt`（35 个 src 工程之一）＋ `test/Dsh.SystemPrompt.Tests` **22 条**
  （上游 13 次执行 ＋ 9 条自有）；
- `Dsh.slnx` 与 `test/Dsh.Architecture.Tests.csproj` **同时改**——加 `src` 工程不进护栏的
  `ProjectReference` 会当场两条红（§169）；
- `dotnet build Dsh.slnx` 0 警告 0 错误（1 分 30 秒）；41 行逐工程串行，
  **4,888 通过 / 5 跳过 / 0 失败（4,893）**；
- 比对脚本对着上一版表逐工程比条数：**不一致 0 处**，新增工程 22 / 0。
  区间从**实测名单**里切，跑完再与 `test/*/*.csproj` 做差集（0 处）——
  §173 那次「区间从 23 起、`Dsh.Scope.Tests` 22 条整块漏跑」的教训还在表里。

### 六、下一步

B3.4b（服务本体）→ B3.4c（`refreshContext` ＋ `scoped.spec.ts`）→ `agent.ts`（1,656 行）
→ `agent-loop/index.ts`（929 行）。B4 的两条护栏（`T006` / `T009`）仍等 B3.5 与 B5。

## §177 `B3.4b`：`system-prompt` 的服务本体 —— 四条"上游用例判不到"的判据缺口

### 一、这一片是什么

`system-prompt` 的服务本体：`Assemble`、五个注册方法（`Section` / `Context` /
`SuppressRuntimeContext` / `Tools` / `Variable`）、`toolOrder` 的校验与排序、
`complete` 分区的还原、以及把装配挂上 `system-prompt/assemble` 瀑布。

判据吃了上游两个 spec：`system-prompt.spec.ts` 里**要真服务**的 **36 个 `it`**（39 次执行，
其中那张四行的 `it.each` 占 4 次）与 `tool-order.spec.ts` 的**全部 12 个 `it`（15 次执行）**。
`scoped.spec.ts` 的 14 个与 `refreshContext` 那 4 个（5 次执行）留给 B3.4c。

### 二、三处必须先定的载体

**① `assemble` 同步化。** 上游是 `async`，`await` 的唯一对象是 `ctx.waterfall`；
源码那一行自己写了理由：*Keep configuration failures on the declared asynchronous error path*。
C# 没有"同步抛出 vs rejection"这条分界，`Context.Waterfall` 也是同步的，于是
`Assemble` 返回 `PromptAssembly`、监听器最后收到 `Func<object?> next`。**刻意不加
`WaterfallAsync`**：没有第二个消费者，加它等于给一个没有判据的分支造 API（`C246`）。

**② 注册方法多收 `Context? caller`。** 上游五个方法都用 `this.ctx`，而 cordis 的 `this.ctx`
是**按访问上下文重绑**的。本仓没有这层重绑，于是 `Section(section, caller)` 之类多一个参数，
缺省退回服务自己的上下文（`C247`）。取错这一格**不报错**——注册还在，只是从"跟着插件卸载"
变成"跟着服务活着"。

**③ 四小处载体差**（`C248`）：`structuredClone` → 手写 JSON 纯值快照；
`JSON.stringify` → 手写 `PromptQuote`（不转义非 ASCII）；`Array.prototype.sort` 的稳定性
→ 补收集下标当第二排序键；`Error` / `TypeError` → `InvalidOperationException` /
`ArgumentOutOfRangeException`。

### 三、四条"上游用例判不到"的判据缺口

28 条变异第一轮跑出 **5 条 GREEN**。逐条查下来，**四条是判据缺口**（不是实现不可观测），
一条是平台不可观测。这四条正是这一片主要的收获：

| 缺口 | 上游为什么判不到 | 补的判据 |
|---|---|---|
| **抑制器的撤销动作** | "装配时按抑制过滤"这一侧上游**一条用例都没有**；`refreshContext` 那批（B3.4c）会用 `restore()`，但它判的是刷新不是装配 | `LiftsSuppressionWhenTheSuppressorIsDisposed`：注册前有、抑制时没有、**释放后又有** |
| **瀑布值即返回值** | 上游的 `return transformed` 只被判过"值对不对"，没被判过"**是不是同一个实例**" | `ReturnsTheWaterfallValueItselfWhenNothingNeedsRestoring`：短路返回自己造的装配，断言 `Assert.Same` |
| **排序稳定性** | 上游那条同名用例只有 3 条工具——`List.Sort` 在 16 条以下走插入排序（恰好稳定），夹具的**规模**把判据一起稳定掉了 | `KeepsCollectionOrderForManyToolsThatShareAName`：24 条交替同名，期望值由 `Enumerable.OrderBy`（保证稳定）算出 |
| **参数快照** | 上游 525 的提供者**每次现造一个** `parameters: {}`，于是"没拷参数"在全套上游用例里都看不出来 | `CopiesParametersSoAListenerMutationDoesNotReachTheProvider`：提供者复用同一张表（真实提供者的写法），并配**正对照**（监听器确实改到了自己那份） |

第五条 GREEN 是 **M15**：第一版把 `CompareOrdinal` 换成 `CurrentCulture`，实测仍然全绿——
本仓 `InvariantGlobalization=true`，文化排序退化成序数排序，两者逐位相同。
这不是判据没牙齿，是**这一支在本仓不可观测**；于是改打**方向**（降序）而不是改判据。
**"改了变异而不是改判据"要写清楚理由**，否则下一次有人会把那条不可观测的写法当成"已经被判过"。

⚠️ 另外两条第一轮就红的变异值得记一笔，因为它们是"红对了地方"的反例教材：
**M14**（瀑布的 `next` 给一份空装配）红了 **35 条**——那不是判据弱，是这条变异本身就打在
所有走 `next()` 的路径上；**M9**（多条 complete 不再报错）额外红了
`QuotesActiveCompleteSectionNamesAsJsonLiterals`，因为那条用例也走"两条 complete"这条路。

### 四、三个必须分开打的判断

`complete` 那段的末尾逻辑里有三个独立判断，任何一条写成恒假，另外两条都会让大部分用例保持绿：

- **M9** 多于一条 complete ⇒ 抛（判据 `RejectsMultipleEffectiveCompleteSections`）；
- **M10** 存的是**装配前**的副本（监听器把正文改成 `mutated` 之后还原的必须是原文）；
- **M11** 装配之后把 complete 还原成唯一分区（同时把瀑布加进来的分区丢掉）；
- **M17** 没有要还原的东西就**原样返回**（判的是对象同一性，见上表）。

### 五、落地

- `src/Dsh.SystemPrompt` 新增四个文件：`SystemPrompt.cs`（服务本体）、`PromptLayer.cs`
  （五张表 + 两种重名诊断）、`ToolOrder.cs`（校验、排序、参数快照、诊断引号）、
  `SystemPromptConfig.cs`；引用面加上 `Dsh.Cordis` 与 `Dsh.Scope`（B3.4a 只引 `Dsh.Ai`）。
- `test/Dsh.SystemPrompt.Tests` 新增 `SystemPromptServiceTests.cs` 与 `ToolOrderTests.cs`。
- ⚠️ B3.4a 的注释里写着"调用点仍是 `Text = context => …`"——**那是错的**：
  C# 不允许 lambda 走用户定义转换，`Text = context => "x"` 编译不过。这一片补了
  `PromptText.Dynamic(…)` 并把注释改成实测事实。

## §178 `B3.4c`：`system-prompt` 收尾 —— 一个"按作用域路由"的缺口，和上游自己说反的一句话

### 一、这一片是什么

`system-prompt` 691 行的最后一片：`refreshContext`（上游 3 个 `it`，其中一个两行 `it.each`，
共 **4 次执行**）与 `scoped.spec.ts` **全部 14 个 `it`**。加上 B3.4a 的 12 个与 B3.4b 的 48 个，
上游三个 spec 的 **79 个 `it` 全部落地**，`Dsh.SystemPrompt.Tests` 22 → 82 → **103** 条。

### 二、刷新只动一条通道——"没变"怎么写才不是废话

`refreshContext` 的契约是"上下文按当前提供者重新求值，其余三条通道保持已接受的样子"（请求准入
要的是最新事实，不要重算提示词）。于是它最容易写成一组**永远成立**的断言：分区还在、工具还在、
变量还在——一个"再装配一次再把上下文覆盖回去"的实现同样满足这三句。

四条判据各自钉一件事，且都配了能变化的对照：

| 判据 | 钉的是什么 | 对照 |
|---|---|---|
| `RefreshesContextWithoutReassemblingSectionsToolsVariablesOrWaterfallAdditions` | 三条通道**是同一个实例**（`Assert.Same`），工具**正文**停在 `before` | 上下文那条的正文确实从 `before` 变成了 `after` |
| 同上，四个计数器 | 装配瀑布、工具提供者、变量提供者各**只跑一次** | 刷新跑第二遍会变成 2 |
| `DoesNotMutateTheAcceptedContextListInPlace` | 入参的**清单**是空的、返回的清单不是它 | 返回的清单里有一条 |
| `InsertsMissingRequiredContextsBetweenExistingEntriesByOrder` | 缺席的必需条目按**位置**插进去 | 按注册顺序追加会得到 `[a, b]` 而不是 `[b, a]` |

⚠️ **`>` 还是 `>=` 只差一个字符，而它只被一条用例判。** 上游用严格大于判插入点，
`InsertsAMissingRequiredContextAfterAnEntryWithTheSameOrder` 用一个"位置相同"的夹具把它分开——
没有这一条时，M6 会把 `>` 改成 `>=` 而全仓仍然全绿（其余两条用例的插入点位置都严格更大）。
**"同位置"在真实部署里少见到没人写用例，所以这个字符只能靠一条专门的夹具守住。**

### 三、真正的缺口：装配瀑布没有按作用域路由

`scoped.spec.ts` 最后一条：`an agent.ctx assemble listener shapes only its own scope's assemblies`。
上游 `assemble` 分发瀑布时传的不是 `this`，而是 `scopeTarget(this, scope)` —— 一个在自身上挂
`[Context.filter]` 的接收者；cordis 分发时逐个监听器上下文问"放不放行"。

**本仓的 `Assemble` 直接 `_ctx.Waterfall(...)`，等于没有路由。** 症状不是报错：注册在某个作用域
上的监听器会**对全局装配也生效**，于是"每个 agent 各自整形自己的提示词"静默失效——所有 agent
看到的是最后一个监听器的整形结果。判据 `AnAgentCtxAssembleListenerShapesOnlyItsOwnScopesAssemblies`
两侧都断（作用域装配里有它、全局装配里没有），并数**被调用的次数**（恰好 1）——
只判前一句的话，一个"把监听器接到全局"的实现通过；只判后一句的话，一个**根本没接上**的实现通过。

修法是把已有的 `Dsh.Scope.ScopedCarrier`（"路由身份 + 准入判定"）挂到分发上下文上：
`_ctx.Filtered(carrier.Admits)`。**作用域为空时也要过滤**——否则未打标的装配会把打了标的监听器
一起收进来，那正好是把上一条错法换了个方向。载体差记在 `C249`。

### 四、上游 spec 自己的注释与代码说的不是一件事

`scoped.spec.ts` 那条变量的用例，注释写着 *Re-minting a scope with the SAME key starts clean*，
代码却铸的是另一个名字（`child2`）。两件事不是一回事：换名字重铸干净，可能只是"新键没有旧内容"；
**同键重铸干净**才证明"层被回收了"。本仓两条都判，并在用例备注里写明这处不一致——
`SameLayerVariableDuplicatesThrowAndTheLayerIsCleanAfterDisposal` 的后半段就是上游注释声称、
而代码没测的那一半。

### 五、变异（16 条）

一条通道、只动新代码（`RefreshContext` 与 `Dispatch`）：**16 条全红 / 0 绿 / 0 编译失败**。

值得记的是三组"必须分开打"的：

- **M3 / M4** 打在同一个 `if` 的两半：`suppressed`（抑制生效时跳过）与 `provider?.Required != true`
  （这条是不是必需）。任何一半写成恒假，另一半都会让其余用例保持绿。
- **M15 / M16** 打在路由的两半：载体**带不带键**、分发**过不过滤**。前者丢了键 ⇒ 作用域监听器
  哪次都收不到（"没接上"），后者不过滤 ⇒ 全局也被整形（"接错了"）。两条红在同一条用例上，
  但红的**方向相反**——这正是那条用例两侧都断的意义。
- **M8 / M9 / M10** 是三条通道各一份"不再共享实例"。**"N/N 变异全红"不等于覆盖**：
  这三条之所以都写，是因为一个只把 `Sections` 换成拷贝的实现，`Assert.Same` 那三句里只红一句，
  而它到底是"漏了工具"还是"漏了变量"从红的条数上看不出来。

⚠️ **M11 红了 7 条**（`Contexts = contexts` → `Contexts = assembly.Contexts`）。这不是判据弱，
是这条变异**删多了**：它把整条新清单丢掉，于是每一条断言上下文的用例都红。同族事故的另一头是
"一条都没红"，两者都不知道自己测的是哪一句。

### 六、落地与报数（第 55 次实测）

- `src/Dsh.SystemPrompt` 加 `RefreshContext` ＋ `Dispatch`（`ScopedCarrier` 路由），
  引用面不变（`Dsh.Scope` 在 B3.4b 已经在）；
- `test/Dsh.SystemPrompt.Tests` 加 `SystemPromptRefreshTests.cs`（7 条：上游 3 个 `it` / 4 次执行
  ＋ 3 条自有）与 `SystemPromptScopeTests.cs`（14 条，上游 `scoped.spec.ts` 全部）；
- `dotnet build Dsh.slnx` 0 警告 0 错误（**1 分 09 秒**）；41 行逐工程串行分四批，
  **4,969 通过 / 5 跳过 / 0 失败（4,974）**；
- 逐工程比对：**唯一差异 `Dsh.SystemPrompt.Tests` 82 → 103**，其余 36 个工程逐位一致；
- ⚠️ **那个挂住的家族这一轮闹了三次，其中两次是我自己的操作造成的假数**：`Dsh.Llm.Tests` 在批量里
  报 **90**（901 秒被杀）、重跑一次报 **86**（300 秒被杀）、再跑一次才对 **96**。
  `[FATAL ERROR] Xunit.Sdk.TestPipelineException` 三次都在。
  ⚠️ 更值得记一笔的是**日志里出现了同一批工程的第二遍**（两次运行的耗时字段不同：一次
  `Llm` 6 秒 96 条，一次 901 秒 90 条）——`合计不许手算两次`。做法是**逐工程取汇总行、
  对不上的那一位单独重跑**，再拿基线表逐行相加对撞（4,948 ＋ 21 = 4,969，两侧一致）。

### 七、下一步

`system-prompt` 整块收完（79 / 79 个 `it`）。下一片是 `agent.ts`（**1,656 行**）→ 然后才是
`agent-loop/index.ts`（929 行，第一句就 `import` 渲染三件套）。B3 剩下的：`tools`（5,782）、
`agent`（1,656）、`agent-default-model`（97）、`agent-loop` 本体 2,070。

---

## §179 `B3.4d`：`packages/core/agent` 的前三片 —— 一条"红了但不是预判那三条"，和两处"只有走到底才发作"的缺口

### 一、这一片是什么

上游 `packages/core/agent` 共 **1,656 行 `src` / 47 个行为 `it`**（另有 `verify-export-jsdoc.spec.ts`
41 条，是导出 JSDoc 的校验器，不是行为判据）。按"判据能不能先立住"切成两片：

| 片 | 上游文件 | 行 | `it` | 判据能不能独立立住 |
|---|---|---|---|---|
| **B3.4d（本片）** | `consumed-work.ts` / `dispatch.ts` / `model-selection.ts` | 109 / 176 / 132 | 11 / 3 / 4 | **能**：只要 `Session`、`SystemPrompt`、作用域载体，全都不碰注册表 |
| **B3.4e（下一片）** | `index.ts`（`AgentRegistry`）/ `archive-admission.ts` / `agent-initiator.spec.ts` | 691 / 38 / — | **14** / 3 / 12 | `archive-admission` **不要**（它收一个查询委托）；其余 **26** 条都要注册表立着 |
| — | `types.ts` / `runtime-types.ts` / `projection.ts` | 104 / 395 / 11 | — | 类型词汇，随用它的那一片走 |

⚠️ **`index.ts` 是 14 条，不是 9 条。** 第一版把它数成 9，只数了 `describe('AgentRegistry')` 那一块；同一个文件里还有 `describe('AgentRegistry factory seam')` 的 **4** 条（`setFactory` / `create` / `resume` 的接缝）与 `describe('explicit cancellation contract')` 的 **1** 条（`expectTypeOf` 判 `cancel` 的形参类型，**纯类型断言、运行时无对应物**，按 `C245` 的先例当钉子不当判据）。于是 `packages/core/agent` 剩下的不是 24 条而是 **29** 条（14 ＋ 12 ＋ 3），47 = 18（本片）＋ 29。**"一个源文件也不只有一个 spec"这条又犯了一次**（第二节）。

本片总计 **18 个上游 `it` 全部落地**（其中 1 条按"改方向而不是改判据"处理，见第五节）**＋ 5 条自有 = 23 条**，
`Dsh.AgentLoop.Tests` **38 → 61**。

**为什么不按行数切。** `index.ts` 691 行看着是最大的一块，但它的 **14** 条判据（注册表 9 ＋
工厂接缝 4 ＋ 取消契约 1）**每一条都要 `AgentRegistry` 先立着**；而 `consumed-work` 一条都不要。
先把能立住的三片吃掉，B3.4e 就只剩下"一个注册表 ＋ 发起者"。

⚠️ **这一格返工过一次：第一版写的是"注册表 9 ＋ 发起者 12 ＋ 归档准入 3 = 24"，两处都错。**
`index.ts` 是 **14** 条（漏了工厂接缝那 4 条与取消契约那 1 条）；而归档准入那 3 条**根本不要注册表**——
`installTurnArchiveAdmission(ctx, lookup)` 收的就是一个查询委托，给它一个字典就能立判据。
于是"剩下 24 条"实际是 **29 条**（14 ＋ 12 ＋ 3），47 = 18 ＋ 29。

**一片工程不多开。** 三个文件都落进已有的 `Dsh.AgentLoop`（`04-layers-and-seams.md` 的 L5 那一格写的就是
`Dsh.AgentLoop` ↔ `packages/core/{agent,agent-loop}`）。这一片给它加了两条引用：`Dsh.Scope`（作用域载体）
与 `Dsh.SystemPrompt`（装配结果的变量通道）——都不是"顺手加的"，第二节与第四节的缺口都长在这两条边上。

### 二、`foldConsumedWork`：一张"回合 × 结束方式"的表

上游那句注释把问题说得很清楚：**一个走到第一步之前就停下来的回合，留下的 `turn/end` 与"拒绝"、"空认领"
产生的平衡空回合形状完全一样。** 只看回合，要么把被砍短的活记成做完了，要么把每一个空操作都判成有罪。
缺的那个事实在 inbox 自己的记录里。于是判据只能按"这一格靠什么区分"来排，不能按用例标题排：

| 判据 | 钉的是什么 | 换个实现会怎样 |
|---|---|---|
| `ReportsTheLatestTurnThatEnteredAModelStep` | 走进过一步的回合**无条件**算交代（不看认领） | 把 `stepped` 那一支删掉，`max-tokens` 这种结束就没人认 |
| `ReportsATurnThatClaimedItsInputAndThen…Failed / …Stopped` | 领过输入 + `error` / `aborted` 算交代 | 见第三节：这三条**互相兜底**，牙齿其实长在别处 |
| `ReportsATurnWhoseClaimedInputAPreStepRejectionDiscarded` | `blocked` 也算——否决丢掉了领到的消息 | 把 `blocked` 排除，那份活永远没人认 |
| `IgnoresAClaimItsOwnTurnEmptied` | `completed` **不算**——认领被改写过 | 把 `completed` 也算上，每个空操作都成了有罪 |
| `IgnoresATurnStoppedFailedOrRejectedWithoutTakingAnyInput` | 没领过输入 = 没消耗活 | 认领那一位写松，这个回合就被冤枉 |
| `ReportsWorkCancelledOutOfTheInboxAfterTheLastAccountingTurn` | 取消出队是"没有回合能交代"的那一半 | 只看回合，这份活彻底消失 |
| `KeepsAReplacementPendingRatherThanCountingItAsDropped` | `canceled` + 留下替换 ≠ 丢下 | 不看 `inserted`，替换也记成丢弃 |
| `LetsALaterAccountingTurnAbsorbAnEarlierDrop` | 交代回合**吸收**更早的丢弃 | 不重置，一次旧丢弃挂到天荒地老 |
| `IgnoresAnEnqueueInsideATurnEvenWhenTheTurnThenFails`（**自有**） | 只插不删的拼接不是认领 | 见下文 |

⚠️ **最后那条是本仓补的，因为上游那 11 条一条都判不到它。** 上游第一句就是
`if (removedCount === undefined) break`，我把它删掉跑了一遍：**11 条全绿**——它们里面没有一条
在**开着的回合内部**入队。差别是真的而且静默：一个监听器在回合中间往队列追加一条输入、那个回合随后被
否决，没有这道守卫时那次入队被当成认领，于是这个回合成了"消耗过活的回合"，而它什么都没领（M1 专治这一条）。

### 三、M3 红了，但不是我预判的那三条 —— 夹具互相抵消

`foldConsumedWork` 最容易错的不是那七个分支，是**认领记给哪个回合**。变异 M3 把
`claimed.Add(turn)` 改成 `claimed.Add(turn + 1)`，我预判第三节那三条"领了输入"的用例会红。

实测：**那三条全绿**，红的是 `IgnoresATurnStoppedFailedOrRejectedWithoutTakingAnyInput` 与
`CreditsAClaimWithNoOpenTurnToNoTurnAtAll`。

原因是夹具自己把错误吸收了。`SteppedTurn(turn)` 的形状是"开回合 → 认领 → 一步 → 关回合"：
- 回合 1 的认领被记成 **2**；
- 回合 2 的认领被记成 **3**，但 `claimed` 里**还留着 1 号回合漏下来的 2**；
- 于是"回合 2 领了输入然后失败"这条用例，`claimed.Remove(2)` 命中的是**上一回合漏下来的那个号**，
  结论照样正确。

这条发现的价值不在 `foldConsumedWork`，在**读用例的方式**：`it` 的标题写的是场景，判的是那个场景
**与别的用例的差集**。三条"领了输入"的用例真正判的是"领过 + 某种结束 ⇒ 有交代"，**判不出"认领记给谁"**；
"记给谁"由另外两条判——一条问"没领过算不算"，一条问"没有开着的回合算不算"。把这两条删掉，
M3 就真的无处可红。

这与 §171 的"两枪"同族但方向相反：那次是**一条 `it` 里的两个错各自都让同一条用例红**，这次是
**一条用例的错误被另一条用例的夹具兜住**。两者都只有跑变异才看得见——按标题推覆盖，两次都会推错。

⚠️ 顺带一条更硬的：**M6（`||` → `&&`）红了 8 条**。把"走进过一步"与"认领过且交代"改成"两者都要成立"
之后，几乎所有用例都红——这说明这条判断不是一个窄分支，而是一条**合取**；也说明"红的面大"不等于
"判据强"，它只说明这条路径被八条用例共用。

### 四、`Task<T>` 与 `Task<object>` 不协变：三个分支缺一即炸

`agentEvents` 的那条 `waterfall` 在本仓落地时撞上一个 TS 那边不存在的问题。监听器委托的返回类型是
`object?`，于是：
- 一个 `async` 监听器落地成 `Task<object>`；
- 最内层行为是 `Task<PreStepDecision>`；
- **两者不协变，互相转不过去。**

第一次写的是单分支 `(Task<PreStepDecision>)value`，四条上游用例**全绿**——因为只有一个监听器时
最外层就是最内层。真正把它炸出来的是我自己补的那条"通知排在被改写之后"的用例：它挂了两个监听器，
内层是异步的，于是转型当场抛 `InvalidCastException`。

修法是 `AgentEvents.SettleAsync<T>` 的三个分支（`Task<T>` / `Task<object>` / 同步值），
**并且它是 `public` 的**：每个挂在中间的监听器（`model-selection` 的前步那条就是）都会遇到同一个问题，
让每处各写一遍 `switch` 的结果是"第一个写的人漏掉一个分支，而那条路径平时不经过"。
变异 M12 删掉 `Task<object>` 那一支，红的正好是"内层有异步监听器"或"请求瀑布"的两条——另两条仍然绿，
因为它们那条路径上只有 `Task<T>`。**三种形状各自要有一条路径真的走过去。**

### 五、上游那条"注入的主体赢"在本仓没有对应物 —— 改方向，不改判据

`agent.spec.ts` 的第三条：载荷里混进一个 `agent` 字段，派发器注入的那个必须赢。它之所以需要判，
是因为上游用 `{ ...payload, agent }` 的展开顺序来保证它。

本仓的载荷由 `AgentEvents` 的**强类型方法自己造**（`EmitStatus` / `SerialTurnStoppingAsync` /
`PreStepAsync` / `RequestAsync`），调用方**没有地方**塞一个 `agent` 进去。"盖不掉"于是变成了一句
结构上就不成立的话——这不是"判据没牙齿"，是**这一支在本仓不可观测**（§177 M15 同族）。

按第五节那条纪律处理：**改打方向，并把理由写进代码注释**。换成判同一件事的真需求——主体与派发键必须是
同一个代理：两个代理各铸一个作用域、各挂一个监听器，对一个发通知，另一个不该听见，而听见的那一条
看到的载荷主体必须是发的那一个（`DeliversEachAgentEventOnlyToListenersInsideItsOwnScope`，两侧都断，
全局监听器作正对照）。M8（不过滤）与 M9（载体丢键）各自红这一条。

### 六、判据里没有的那一格：那句话要能**落盘**

`model-selection` 的通知是**耐久**的（写进会话日志、被模型读到）。上游那边"能产出"就等于"能落盘"：
来源的 `kind` 只是 `MessageSourceMap` 上的一个键，编解码器认识整张表。本仓的桥是**逐个类型的 `switch`**，
`MessageJson.EncodeSource` 认不出的来源类型直接抛 `NotSupportedException`（`C153` 那一族）。

**这是一个只有走到底才发作的缺口**：十四条用例全绿、`dotnet build Dsh.slnx` 0 警告，
然后第一次真的切模型、那句通知要落盘时当场抛。补法照 `C169` 的先例：
`Dsh.Ai` 加 `ModelSelectionMessageSource`（封闭子类 + `Form`），再补三处
——`MessageSources.FormOf`、`MessageJson.EncodeSource`、`MessageReader.ReadSource`。

⚠️ **三处里读侧那一处更安静。** 少了它日志照旧往返，回来的是不透明来源：字节没丢，
但"这是一条切模型通知"没了，任何 `is ModelSelectionMessageSource` 静默变假。
所以补了一条**回环判据** `RoundTripsTheSwitchNoticeThroughTheSessionJsonBridge`（写出去 → 读回来 →
类型/`Kind`/summary/正文四项都比），M23 / M24 各红这一条。

（`Dsh.Session.Json.Tests` 不在这条通道里——那条回环判据有意住在 `Dsh.AgentLoop.Tests`：
"这句话是耐久的"是**生产者**的性质，不是桥的性质。）

### 七、24＋2 条变异：两组"必须分开打"

**26 条全红 / 0 绿 / 0 编译失败**，两个通道（`Dsh.AgentLoop` 24 条、`Dsh.Session.Json` 2 条）。
必须分开打的有两组：

- **M4 / M5** 打的是同一行 `AccountsForClaim(…) => reason is not CompletedTurnEnd` 的两个方向
  （"`completed` 算不算"与"`blocked` 算不算"）。任一侧写成恒真/恒假，另一侧的用例会一起变红——
  合起来打就分不出是哪一半坏了。
- **M8 / M9** 打的是路由的两半（"过不过滤"与"带不带键"）。M9（载体丢键）之后**未打标的监听器仍然全局收得到**，
  只有"另一个 agent 的作用域不该听见"那半掉；M8（完全不过滤）两半一起掉。红在同一条用例上，**方向相反**。

三条值得单独记的：

- **M3 红了 2 条，但不是预判的三条**（第三节）；
- **M6 红 8 条**：合取条件的典型形状，"红得多"不代表判据窄；
- **M12 只红 2 条**（预判 3 条）：`Task<object>` 那一支只有"内层是异步监听器"或"请求瀑布"才走到（第四节）。

### 八、报数与验收（第 56 次）

`dotnet build Dsh.slnx` **0 警告 0 错误**（1 分 52 秒），然后分四批跑（1–14 / 15–28 / 29–35 / 36–41），
**41 行**＝ **37** 个测试工程 ＋ 4 个 `Dsh.TestSupport*` 夹具 exe（`NO-SUMMARY`）。

| | 通过 | 跳过 | 总计 |
|---|---:|---:|---:|
| 第 55 次（§178 收尾） | 4,969 | 5 | 4,974 |
| **第 56 次（本片）** | **4,992** | **5** | **4,997** |

逐工程与基线表比对，报「实测工程数 37 / 基线工程数 37，**唯一差异 `Dsh.AgentLoop.Tests` 38→61**，
基线里有而实测没有：空」；表内逐行相加 4,969 ＋ 23 = 4,992 与实测逐位一致（4,992 ＋ 5 = 4,997）。

⚠️ **这一轮没有撞上那个挂住的家族。** `Llm` 96 / `Session` 312 / `Loader` 78 / `Boot.Host` 31 /
`Boot.Cmdline` 26 全部与表一致，最长的工程 8 秒（`AppBoot`）。跳过仍是 **5**（`AtomicWrite` 2 ＋
`AppBoot` 2 ＋ `HomePaths` 1），全部环境相关。

**规模**：`src/` **35** 工程 / **317** 个 `.cs` / **80,303** 行；`test/` **41** 工程 / **359** 个 `.cs` /
**88,067** 行（行数已排除 `obj/` `bin/`）。相对 §178：`src` ＋4 文件 ＋937 行、`test` ＋4 文件 ＋935 行。

**进度三个读数这一轮不动**（脊柱 **76.5 %** / B3 自身 **14.0 %** / 相对全仓 **6.9 %**）：`agent` 1,656 行只吃掉
417 行，**整文件口径下不进分子**（§175 的规矩是"整份收完才进"，§177 那次就是这么守住 75.4 % 的）。
B3 剩的 **9,605 行**也照旧——**保守记法**：没整份收完的文件不减账。

**差异登记**：**287 条（accepted 260 / gap 17 / resolved 10）**，本片新增四条——`C250`（融合分发的强类型载荷）、
`C251`（失败日志写成 `Error: 消息`）、`C252`（`ModelSelectionMessageSource` ＋桥的两支）、
`C253`（`IAgent` 合成一个接口）；`C239` 同时收窄成"只剩循环那一片要收的窄缝"。

### 九、下一步

`packages/core/agent` 还剩 **29 个 `it`**（不是 24——见第一节的更正）：`index.ts` **14** 条
（注册表 9 ＋ 工厂接缝 4 ＋ 取消契约 1）＋ `agent-initiator.spec.ts` **12** 条
（`AsyncLocalStorage` → `AsyncLocal<T>`）＋ `archive-admission.ts` **3** 条（38 行）。

再按"判据能不能先立住"切一次：归档准入那 3 条**只要一个查询委托**（本片已经证明——
`InstallTurnArchiveAdmission` 收的就是 `Func<SessionId, IAgent?>`），发起者那 12 条判的是
"因果归属"（谁发起的这条异步链），与注册表本体的生命周期是两条线。

之后才是 `agent-loop/index.ts`（929 行，第一句就 `import` 渲染三件套，不能先做）。
B3 剩下的：`tools`（5,782）、`agent`（1,656，本片吃掉 417）、`agent-default-model`（97）、
`agent-loop` 本体 2,070。

---

## §180 `B3.4e`：归档准入 —— 一片"只要一个查询委托"的切法，和两条判据补上的两个静默错

### 一、这一片是什么

上游 `packages/core/agent/src/archive-admission.ts` **38 行**、`tests/archive-admission.spec.ts` **92 行 / 3 个 `it`**。
它就是两个监听器：

| 事件 | 模式 | 这一族做什么 |
|---|---|---|
| `workspace/session-activity` | 瀑布 | 代理在跑 ⇒ 把 `{ kind: 'turn' }` **前置**到 `next()` 的结果之前 |
| `workspace/session-stop` | 并行 | 代理在跑 ⇒ `cancel({ kind: 'user' })`，**不传 `keepInbox`** |

**为什么它能在`AgentRegistry`之前单独切出来。** 上游的签名是
`installTurnArchiveAdmission(ctx, lookup: (sessionId) => Agent | undefined)`——它收的是一个**查询委托**，
不是一个注册表。给一个字典就能立判据。这也是 §179 那张表返工的原因：那里把三块写成
「注册表 9 ＋ 发起者 12 ＋ 归档准入 3 = 24，全要注册表先立着」，而 **`index.ts` 实际是 14 条**
（注册表 9 ＋ 工厂接缝 4 ＋ 取消契约 1），归档准入那 3 条**一条都不要注册表** ⇒ 剩下是 **29** 条。
更正写在 §179 第一节。

本片 **3 条上游全部落地 ＋ 2 条自有 = 5 条**，`Dsh.AgentLoop.Tests` **61 → 66**。

⚠️ **上游那三条都是经过注册表走的**（`await ctx.plugin(AgentRegistry)` 之后 `ctx.agents.register(...)` 铺场景）。
本仓这一片把它们改成直接喂查询委托——判的每一件事（报不报、在不在最前、停不停、fiber 拆了还答不答）
都只跟这个函数有关，注册表只是它的装配者。注册表本体那 14 条在下一片。

### 二、两件事方向相反，而它们不是一件事

`session-activity` 问的是"**还能不能归档**"，`session-stop` 收的是"**已经决定归档，连活一起停**"。
上游把这两件事分成两条事件，而不是给一条事件加一个 `stop` 参数——理由是它们**回答方式**不同：
前者有返回值（一组活动），后者没有；前者可能被调用方**忽略**（用户取消归档），后者一发生就发生了。

这个区分不是洁癖，它是一条**判据缺口**：上游那 3 条里**没有一条**断言"答一次不动手"。
把两个监听器合成一个（答的时候顺手按停止键）能让那 3 条全绿。补的
`AskingWhatRunsNeverStopsAnything` 就是这条：问四次（跑着的两次、空闲的一次、查不到的一次），
两个代理的取消记录必须都是空；**末尾真的停一次**是正对照——只断言"问完没有取消"会让一个
根本没接上停止监听器的实现通过。变异 M10 红这一条（外加 `StopsAnsweringOnceTheRegisteringFiberIsDisposed`
的最后一句）。

### 三、`const running = …` 为什么排在 `await next()` 前面

上游写的是：

```ts
const running = lookup(sessionId)?.status === 'running'
const rest = await next()
if (!running) return rest
return [own, ...rest]
```

这个顺序不是随手写的。**内层提供方跑起来的时候状态可能已经变了**（它自己可能就是把那个回合收掉的人），
而这次答复讲的是"**问到这一刻**还有什么在跑"。把查询挪到 `next()` 之后，答案随内层实现漂移——
不报错，只是偶尔少报一条。

⚠️ **上游那 3 条判不到它**：三条用例里没有一个内层提供方会改状态。补的
`AnswersWithTheStatusSnapshotTakenBeforeTheInnerProvidersRun` 让内层提供方在跑的时候把代理翻成空闲：
快照在前 ⇒ 答复里仍有 `turn`；快照在后 ⇒ 空表。变异 M1 只红这一条——**没有它，这个顺序零约束**。

另一半点在 `if (!running) return rest`：**不跑的时候也要 `await next()`**。早返回会让内层提供方的条目
整批消失，于是"这个会话没有代理在跑"被读成"这个会话什么在跑都没有"——而它的任务可能正在跑
（`job` / `subagent` / `schedule` 那几族各有自己的提供方）。上游第 1 条里 `ask(quiet) == [{kind:'probe'}]`
就是这么判的；M6（早返回一张空表）红同一格。

### 四、词汇落在哪一层（`C254`）

上游把 `SessionActivity` 与两条事件名放在 `packages/workspace/workspace`。本仓**还没有那个工程**，
而这两个事件名的两端（发布方是 Workspace 注册表、订阅方是代理注册表）都必须认识它们。

放进 L5 的 `Dsh.AgentLoop` 会让将来那个注册表反向依赖 L5。于是照 `C236` 的先例落到 L4 的 `Dsh.Session`——
**同因不同果**：那一次是**落盘**逼的（`InboxTarget` 要能被 `Dsh.Session.Json` 编解码），
这一次是**依赖方向**逼的。

⚠️ **`Kind` 用开放字符串，刻意不抄 `InboxTarget` 那一套封闭结构体。** `InboxTarget.Value` 要求逐字节钉住，
是因为它会原样落进 `agent/inbox/spliced`；这一组值只活在进程内的一次瀑布答复里，不写日志、不过线，
**没有线格式契约**。把没有契约的东西做成有契约的形状，代价是多一份"必须同步"的常量表。

上游那个 `SessionActivityKindMap` 是**空的 interface**，由各提供方 `declare module` 各自合并；
C# 没有跨程序集的声明合并（`C110`），做成封闭结构体就只能装今天有的 `turn`，
`job` 一进来要么改结构体要么绕开它——两种都比开放字符串差。

### 五、11 条变异：三组"必须分开打"

**11 条全红 / 0 绿 / 0 编译失败**（`RESTORE TEST: Total: 66, Errors: 0, Failed: 0, Skipped: 0`）。

必须分开打的三组：

- **M2 / M3** 打的是同一行判断的两个方向（"在跑"恒真 / 恒假）。任一侧写死，另一侧的用例会一起变红。
- **M4 / M5** 打的是同一段合成的两半（自己的条目接在后面 / 把内层整批丢掉）。两半都只红同一条用例，
  但**红法不同**：M4 是顺序错，M5 是少一条。合起来打就分不出是哪一半。
- **M7 / M8 / M9** 打的是同一条停止监听器的三个字段（`keepInbox` / 原因 / 判不判状态）。
  三个都只红 `CancelsARunningTurn…` 那一条——**一条用例同时钉住三个字段**，
  所以那一条里三个断言都不能省（`Assert.Null(cancel.Options)` 不能省成"取消发生了"）。

三条值得单独记的：

- **M1 只红 1 条**（`AnswersWithTheStatusSnapshotTakenBeforeTheInnerProvidersRun`）——
  上游 3 条对"快照位置"零约束，这条自有判据是它唯一的牙齿；
- **M3 红 3 条、M2 红 1 条**：恒假把"跑着也不报"变成全灭（三条都要求报 `turn`），
  恒真只打掉"不跑就不报"那一半。**同一个合取的两侧不对称**，所以两侧要各打一次；
- **M10 红 2 条**（预判 1 条）：顺手按停止键还顺带弄红了 `StopsAnsweringOnceTheRegisteringFiberIsDisposed`
  的最后一句（拆 fiber 之前那次"问"已经取消了 watched）。**一条错的实现被两条判据同时抓住**是好事，
  但它也说明"红的面大"不构成覆盖证据。

### 六、报数与验收（第 57 次）

`dotnet build Dsh.slnx` **0 警告 0 错误**（1 分 54 秒），分四批跑（1–14 / 15–28 / 29–35 / 36–41），
**41 行**＝ **37** 个测试工程 ＋ 4 个 `Dsh.TestSupport*` 夹具 exe（`NO-SUMMARY`）。

| | 通过 | 跳过 | 总计 |
|---|---:|---:|---:|
| 第 56 次（§179 收尾） | 4,992 | 5 | 4,997 |
| **第 57 次（本片）** | **4,997** | **5** | **5,002** |

逐工程与基线表比对，报「实测工程数 37 / 基线工程数 37，**唯一差异 `Dsh.AgentLoop.Tests` 61→66**，
基线里有而实测没有：空」；表内逐行相加 4,992 ＋ 5 = 4,997 与实测逐位一致（4,997 ＋ 5 = 5,002）。

⚠️ **这一轮也没有撞上那个挂住的家族**（37 个工程全部给了汇总行）。跳过仍是 **5**（`AtomicWrite` 2 ＋
`AppBoot` 2 ＋ `HomePaths` 1，全部环境相关）。

**规模**：`src/` **35** 工程 / **319** 个 `.cs` / **80,509** 行；`test/` **41** 工程 / **360** 个 `.cs` /
**88,301** 行（行数已排除 `obj/` `bin/`）。相对 §179：`src` ＋2 文件 ＋206 行、`test` ＋1 文件 ＋234 行。

**差异登记**：**288 条（accepted 261 / gap 17 / resolved 10）**，本片新增一条 `C254`（归档准入的词汇载体）。

**进度三个读数仍不动**（脊柱 **76.5 %** / B3 自身 **14.0 %** / 相对全仓 **6.9 %**）：`agent` 1,656 行累计吃掉
455（417 ＋ 38），**整文件口径下不进分子**；B3 剩的 **9,605 行**照旧（保守记法：没整份收完的文件不减账）。


### 七、下一步

`packages/core/agent` 还剩 **24 个 `it`**：`index.ts` **14** 条
（注册表 9 ＋ 工厂接缝 4 ＋ 取消契约 1）＋ `agent-initiator.spec.ts` **12** 条。
这两块都要 `AgentRegistry` 立着，但**判的东西不同**：注册表那 14 条判"登记与生命周期"
（条目、公告、回滚、延迟摘除），发起者那 12 条判"**因果归属**"（谁发起的这条异步链，
`AsyncLocalStorage` → `AsyncLocal<T>`）——后者是进程内的环境传播，与注册表只共享一个 `lookup`。
按 §179/§180 的切法，它们多半还要再切一次。

之后才是 `agent-loop/index.ts`（929 行，第一句就 `import` 渲染三件套）。
B3 剩下的：`tools`（5,782）、`agent`（1,656，已吃掉 455）、`agent-default-model`（97）、
`agent-loop` 本体 2,070。

---

## §181 B3.4f 第一片：`agent` 的发起者作用域（12 条）

### 一、这一片收什么

上游 `packages/core/agent/tests/agent-initiator.spec.ts` **265 行 / 12 个 `it`**，被测的源不是单独的文件，
而是 `src/index.ts` 里 `AgentRegistry` 的 initiator 那半（约 208–353 与 604–688 行）。

**为什么要先切这一片。** `agent` 还剩 24 条：`index.ts` 14 条（注册表 9 ＋ 工厂接缝 4 ＋ 取消契约 1）
与发起者 12 条。它们**判的东西不同**：注册表那 14 条判"登记与生命周期"（条目、公告、回滚、延迟摘除），
发起者这 12 条判"**因果归属**"（谁发起了这条异步链）。后者只要一条 `AsyncLocal<T>` 加一个三态机，
**一条判据都不需要条目表**——按 §179/§180 的切法（边界看"判据能不能先立住"，不看行数），它先立。

新文件 `src/Dsh.AgentLoop/AgentRegistry.cs`（**354 行**，只有发起者那半；注册表本体随后补进同一个类）
与 `test/Dsh.AgentLoop.Tests/AgentInitiatorTests.cs`（**438 行 / 12 条**）。
`Dsh.AgentLoop.Tests` **66 → 78**。

### 二、`AsyncLocalStorage` → `AsyncLocal<T>`：三个原语各对应什么

| 上游 | 本仓 | 注意 |
|---|---|---|
| `store.run(value, fn)` | 存旧值 → 设新值 → `finally` 还原 | **还原必须在同步段** |
| `store.run(undefined, fn)` | 同一条路传 `null` | `null` 与"没值"共用一格 |
| `store.disable()` | **没有对应物**（`C255`） | 改成三态机 ＋ 读路径守门 |

- **`run` 的还原时机是这一片最容易写错的一处。** 留到"任务完成"再还原就晚了：那时调用方早已继续往下跑，
  读到的会是内层的发起者。上游 `AsyncLocalStorage.run()` 的退出语义就是**同步 finally**；而续体不是靠
  存储活着，是靠 `await` 那一刻捕获的执行上下文自己带着走——所以同步段还原**不会**让内层续体丢掉归属。
  `PreservesExactSynchronousAndTaskReturnIdentitiesAcrossAwait` 里 `await Task.Yield()` 之后那句
  `RequireInitiator()` 判的就是这件事。
- **`InitiatorRun` 的链只服务"重入摘除"，不服务恢复。** 恢复靠 `finally` 里的局部变量；
  把恢复目标记在 `InitiatorRun` 上的话，"排空时把链摘掉"会连调用方的恢复目标一起摘掉。
- **`Promise.withResolvers<void>` → `TaskCompletionSource`**（`RunContinuationsAsynchronously`），
  **计数用 `Interlocked`、状态迁移用 `volatile`**：上游单线程，本仓会有真并发，两个重叠边界本来就是要并行的。
- **`Service` 基类与 `ctx.inject(['typert'])` 不在这一片。** 本仓没有 `Service` 基类（服务就是
  `ctx.Provide` ＋ 一个静态 `Plugin`），也没有 typert——那块留给注册表那 14 条。

### 三、三条方向改动（上游机制在本仓不存在）

| 上游用例 | 它真正判的 | 本仓改判成 | 为什么不可观测 |
|---|---|---|---|
| `tracks a branded Promise without calling its overridable then property` | 不调 `result.then` | 排空等的是**任务结算**，不是"调用返回了" | `Task` 上**没有可覆写的观察者入口**：`ContinueWith`/`GetAwaiter` 都不是虚方法 |
| `preserves a settled branded Promise when its species blocks observer construction` | 物种构造失败也要放掉边界 | 已结算的边界**当场放且只放一次**（＋正对照） | `Task` 没有 `Symbol.species`，挂观察者不会因"构造派生对象"失败 |
| `drains cross-realm Promise boundaries before disposal` | 品牌检测跨 realm | 归属**跟着执行上下文流过线程池** | C# 没有 realm，`is Task` 天然跨一切 |

⚠️ **第一条是本片最容易写成假绿的地方**：如果照抄"不调 `then`"，本仓根本写不出那条断言——
`Task` 上没有 `then` 可调。改成"等结算"之后它才有牙齿，`M4`（排空不等）红 5 条里就有它。

**另外补了一句上游没判过的**：`StopsNewBoundaries…` 里断言**排空中读仍然可用**。
上游只断言过"销毁之后读会抛"，从没断言过"关闭中读不抛"——而那正是 `Closing` 与 `Disposed`
分成两格的理由。把 `AssertInitiatorsReadable` 放宽成"非 `Active` 就抛"会让这条红（`M6` 那一族）。

### 四、11 条变异：9 红 / 2 绿

| M | 打的是什么 | 结果 | 说明 |
|---|---|---|---|
| M1 | 同步段不还原发起者 | 红 5 | 身份、嵌套、抛出、重叠、卸载五条都靠它 |
| M2 | `WithoutInitiator` 变成"继承父" | 红 1 | 只有嵌套那条判"清空" |
| M3 | 排空时不摘自己的边界链 | 红 3 | 三条自死锁用例全红（`Promptly` 让"挂住"变成失败断言） |
| M4 | 排空不等还活着的边界 | 红 5 | |
| M5 | 排空完成不置 `Disposed` | 红 6 | `C255` 的牙齿 |
| M6 | 关闭中仍接受新边界 | 红 1 | 只有 `StopsNewBoundaries…` 判这一格 |
| M7 | 已结算的边界不再释放 | 红 **1** | 已结算那条路**只有一条用例在判** |
| M8 | 同步段也放一次 | 红 4 | 预判绿、实际红——见下 |
| M9 | 删掉幂等守卫 | **绿** | 当前没有双放路径 |
| M10 | M8 ＋ M9 合打 | 红 11 | 计数变负 ⇒ 全灭 |
| M11 | 排空函数里不关作用域 | **绿** | 另一个清理条目兜底 |

五个值得单独记的：

- **第一版 M7 是哑的。** 我把条件改成 `result is Task task && !task.IsCompleted`，以为"已结算的不释放"——
  可条件不成立时**仍然落到下面的 `else`** 去释放，两路等价 ⇒ 什么都没改（§173 M4 的原样复发）。
  改成"已结算就提前 `return`"之后才红，而且**只红 1 条**。
- **M8 的预判是错的。** 我以为"同步段也放一次"会被幂等守卫吃掉（绿），实际它**直接取消了排空**：
  边界在 `operation()` 返回的那一刻就被放掉，`dispose` 不再等 ⇒ 四条"dispose 必须等"的用例红。
  守卫吃掉的是另一件事（M9 那半：已结算路径上的双放）。**预判的理由错了，结论也错了**——
  这正是"先跑变异再写结论"的理由。
- **M9 绿说明幂等守卫当前是防御性的**：代码里没有"同一个 run 被两条路同时碰到"的现成路径，
  所以删掉它什么都不变。它是为 M10 那种合成错准备的——**两枪合打红 11 条**，而 11 条里只有 1 条
  是它真正判的（`ReleasesASettledBoundaryExactlyOnce`）⇒ **"红了"不等于"判住了"** 再现一次。
- **M11 绿是"另一道闸门兜底"**：`Fiber.UnloadAsync` 用 `Task.WhenAll` **并发**跑组内清理条目，
  所以 `Effect.Disposers` 里那条 `CloseInitiators()` 和 `DisposeInitiatorsCoreAsync` 第一句
  各关一次，删掉任何一处都还有另一处。上游也写了两次（`yield` 的逆序 ＋ 函数体第一句），
  但上游那份**逆序是保证的**、本仓不是 ⇒ 顺序契约必须落在函数体里，不能依赖调度器。
- **三条自死锁用例（M3）全部以"失败的断言"结束，没有一条挂住**：`Promptly` 把"到点没完成"
  变成 `Assert.Same(task, winner)` 红。这是 §171 那条"超时之后不许再 await 那个不完成的任务"的落地。

### 五、三条差异

- **`C255` 发起者存储没有 `disable()`**（accepted）。上游 `disable()` 禁的是**读**不是值——
  已经流进旧续体的那份上下文清不到。本仓用状态守门达到同一可观测效果，判据仍是上游那条
  `invalidates retained references`。
- **`C256` 边界按类型识别，不按品牌**（gap）。上游 `isPromise` 认任意 thenable（跨 realm 也认），
  本仓只认 `Task`：返回 `ValueTask` 或自定义 awaitable 的边界**不会被排空**。
- **`C257` `internal/status` 的"祖先卸载提前关闭"未移植**（accepted）。本仓那条事件由状态变化的
  fiber 自己的上下文分发、向上冒泡，子上下文听不到祖先；而子 fiber 随父一起卸载，关闭仍会发生。

### 六、报数与验收（第 58 次）

`dotnet build Dsh.slnx` **0 警告 0 错误**（1 分 48 秒），分四批跑（1–10 / 11–20 / 21–30 / 31–41），
**41 行**＝ **37** 个测试工程 ＋ 4 个 `Dsh.TestSupport*` 夹具 exe（`NO-SUMMARY`）。

| | 通过 | 跳过 | 总计 |
|---|---:|---:|---:|
| 第 57 次（§180 收尾） | 4,997 | 5 | 5,002 |
| **第 58 次（本片）** | **5,009** | **5** | **5,014** |

⚠️ **这一轮那个挂住的家族又闹了一次**：`Dsh.Session.Projection.Tests` 串行里跑满 **901 秒**、
报了汇总行、写着 `失败: 0`，条数是 **34**（基线 **39**）。先 `taskkill //F //IM testhost.exe`
再单独重跑得 **39 / 0 / 39（330 ms）**。所以**日志原样相加是 5,004，补上这 5 条才是 5,009**——
只对"合计"的话，这个数看起来完整、其实少 5 条。跳过仍是 **5**（`AtomicWrite` 2 ＋ `AppBoot` 2 ＋ `HomePaths` 1）。

**规模**：`src/` **35** 工程 / **320** 个 `.cs` / **80,863** 行；`test/` **41** 工程 / **361** 个 `.cs` /
**88,739** 行（行数已排除 `obj/` `bin/`）。相对 §180：`src` ＋1 文件 ＋354 行、`test` ＋1 文件 ＋438 行。

**差异登记**：**291 条（accepted 263 / gap 18 / resolved 10）**，本片新增 `C255`–`C257`。

**进度三个读数仍不动**（脊柱 **76.5 %** / B3 自身 **14.0 %** / 相对全仓 **6.9 %**）：`agent` 1,656 行
累计吃掉 455 ＋ 354（`AgentRegistry.cs`），**整文件口径下仍不进分子**；B3 剩的 **9,605 行**照旧。

### 七、下一步

`packages/core/agent` 只剩 `index.ts` 的 **14 条**（注册表 9 ＋ 工厂接缝 4 ＋ 取消契约 1，
最后那条是纯类型断言）。⚠️ **第一条整条建立在 `ctx.inject(['typert'])` 上**
（`contributes Agent lookup and scoped Context providers while Typert is live`），本仓没有 typert ⇒
按 §177 M15 / §179 第五节的纪律**改打方向并把理由写进代码注释**，不写成判据。
其余判"条目表"（`enter`/`announce`/`detach` 的推迟与回滚）、`roots()`、`setFactory` 的重复注册与
`symbols.original` 规范化——那些都要 `AgentRegistry` 的条目表立起来，正好接在本文这个类后面。

之后才是 `agent-loop/index.ts`（929 行，第一句就 `import` 渲染三件套）。
B3 剩下的：`tools`（5,782）、`agent`（1,656）、`agent-default-model`（97）、`agent-loop` 本体 2,070。

## §182 B3.4f 第二片：`agent` 的注册表本体（14 条）——一条"判据没有牙齿"的实测，和一次全红都落在预判处的变异

### 一、这一片收什么

上游 `packages/core/agent/tests/agent.spec.ts` 剩下的 **14 个 `it`**：`describe('AgentRegistry')` **9** ＋
`describe('AgentRegistry factory seam')` **4** ＋ `describe('explicit cancellation contract')` **1**（纯类型断言）。
被测的源与 §181 是**同一份文件的另外半边**（`src/index.ts`，691 行）。

| 文件 | 变化 |
|---|---|
| `src/Dsh.AgentLoop/AgentRegistry.cs` | 354 → **740 行**（＋386：条目表、工厂槽、`AgentEntry`） |
| `src/Dsh.AgentLoop/AgentFactory.cs` | **新**，114 行（`SessionStartSource` / 两组选项 / `AgentHandle` / `AgentFactory`） |
| `src/Dsh.AgentLoop/AgentEvents.cs` | ＋38 行（两条事件名 ＋ 两个载荷） |
| `test/Dsh.AgentLoop.Tests/AgentRegistryTests.cs` | **新**，700 行 / **14 条** |

`Dsh.AgentLoop.Tests` **78 → 92**。"判据先立"的切法到这里收尾：发起者那 12 条不需要条目表，
条目表这 14 条不需要发起者状态，两半只共享一个"谁在跑"的查询。

### 二、条目表：四个"写反也不报错"的顺序契约

- **标记写在分发之前。** `announced` 与 `announcing` 在 `announce` 一开始就置真。于是
  ① 创建监听器里重入 `announce` 当场拒（`already announced`）；
  ② 一条**只交付了一半**的创建仍然被成对的 `agent/disposed` 配平（`M2` / `M5`）。
  把标记挪到分发之后，①会被 `announcing` 兜住、②会被"根本没交付"的假设吃掉——
  两道闸门互为兜底，所以**只打其中一条会绿**（与 §181 M11 同型，本片没有重复造这一枪）。
- **撤下推迟到分发收尾。** 分发期间要求撤下只置 `DetachRequested`，真正的删除与销毁在
  `finally` 里做。写反的症状不是报错，是"下一个创建监听器看不见这个代理"（`M3` / `M4` 各红 1 条）。
- **未公告的插入不发销毁。** 那是一条不可能的边：没有外部观察者见过它（`M2` 红 1 条）。
- **回滚必须自己写。** `Effect.Deferred` 在失败时**不回滚**——它连清理条目都还没产出来。
  于是 `RegisterCoreAsync` 里必须有 `try { await Announce } catch { detach(); throw; }`，
  少了它就是"表里留着一个创建失败的代理，而且声明出去的那条边没有配对"（`M6` 红 2 条）。

### 三、三处换判法（不是"判不了就跳过"）

| 上游用例 | 它真正判的 | 本仓改判成 | 为什么不可观测 |
|---|---|---|---|
| `contributes Agent lookup and scoped Context providers while Typert is live` | 两条 typert 查找器（`agent` 的 lookup ＋ context host）随注册表活、随条目撤 | 同一条活条目查询的**三个相位**：有条目 → 撤下 → owner 卸载，两次查找同时变空 | 本仓没有 typert 协议（`C081` / `C119` 同一族的**第二处**，那次缺的是 `session` 查找器），两个查找器连对象都不存在 |
| `canonicalizes an already traced Service before tracing it for the caller` | 折回 `symbols.original`，不叠两层代理 | 登记的就是**那一个实例**、调到的只可能是它、撤下之后槽是真空的 | 没有 tracker／proxy 层（`C260`），"折回"这件事写不出来 |
| `exposes the closed typed cancellation cause at the Agent seam` | 编译期 `Parameters<Agent['cancel']>[0]` 等于那个封闭联合 | `IAgent.Cancel` 的**元数据**：两个参数、第一个是 `AgentCancelCause`、第二个可选 | 编译期类型相等在 C# 没有运行期载体；会悄悄退步的只有"参数被放宽"与"插了第三个位置参数"两处（`M19`） |

⚠️ **第一条的牙齿在"三个相位"上，不在"两条查找"上。** 本仓只有一张 `_store`，判不出
"有没有第二个真源"——那句写进代码注释，不当判据用（与 §181 记 `C245` 那类"恒真"条目同一处置）。

**另外补了两处上游只在注释里写的事**：①"未公告的插入不发销毁"（上游那行是 `v8 ignore next`，
由第 8 条的替代者钉住）；②`register` / `setFactory` 的 effect 归属（`C261`）——上游靠 cordis 的
`this.ctx` 重绑，本仓显式收 `caller`，而**取错这一格不报错**，所以必须有一条真插件 fiber 的用例。

### 四、19 条变异：18 红 / 1 绿（绿的是诊断，而它说明一件事）

| M | 打的是什么 | 结果 | 说明 |
|---|---|---|---|
| M1 | 过期撤下按 id 删 | **绿** | 见下：那条路走不到 |
| M2 | 未公告也发销毁 | 红 1 | 第 8 条的生命周期列表 |
| M3 | 分发期间不推迟撤下 | 红 1 | 只有第 9 条判推迟 |
| M4 | 不写 `Announcing` 标记 | 红 1 | 同上（重入 announce 那条另有 `announced` 兜底） |
| M5 | 撤下不发销毁边 | 红 **5** | 四条生命周期判据 ＋ 第 9 条（它也断言 `disposed`） |
| M6 | 创建失败不回滚 | 红 2 | 部分交付 ＋ 异步拒绝 |
| M7 | 重复 id 不拒 | 红 1 | |
| M8 | 不校验代理/会话身份 | 红 1 | |
| M9 | `roots()` 反过来取 | 红 2 | `Roots()` 在两条用例里被读 |
| M10 | `isOwnedBy` 不看 owner | 红 1 | |
| M11 | 创建公告发完就走 | 红 2 | 另有一条**没红**，见下 |
| M12 | 工厂槽销毁时不清空 | 红 2 | HMR ＋"槽里没有幽灵" |
| M13 | 第二个工厂不拒 | 红 1 | |
| M14 | `announce` 不校验是不是那一个 | 红 1 | |
| M15 | `register` 忽略调用方上下文 | 红 1 | `C261` 的第一条判据 |
| M16 | `setFactory` 忽略调用方上下文 | 红 1 | `C261` 的第二条判据 |
| M17 | `threw` 写成 `rejected` | 红 1 | 两句话的区分只有一条用例在判 |
| M18 | 销毁失败不再逐条隔离 | 红 1 | |
| M19 | 取消契约多一个位置参数 | 红 1 | **必须同时改接口与唯一的实现者**，只改一边是 BUILD-FAILED |

五个值得单独记的：

- **M1 绿是本片最有价值的一条实测。** 上游那条用例的名字叫
  `stale/idempotent detach cannot remove a replacement`，做法是"撤下第一条 → 插进替代者 →
  **再撤一次第一条**"。可那个撤下闭包是**单发**的（`entered` 翻成假就再进不去），
  第三次调用**到不了** `DetachEntered` ⇒ 把条目身份判定换成"按 id 删"，全套 14 条**照样全绿**。
  上游自己也把那行标成 `v8 ignore next`（注释："`enter()` 在单发能力还活着时会拒掉替代者"）。
  结论：**那半句名字没有判据在管它**，它是防御性护栏。已在用例的 remarks 里改写成
  "这条判据真正的牙齿在①~④"，并把这个变异永久登记为**诊断变异（预期绿）**。
  ——这不是"判据写弱了"，是**上游那条用例本身就判不到它自己名字里的那半件事**。
- **M11 少红一条，是"预判错在红在哪"**（与 §181 M8 同类）。我以为"发完就走"会让
  `RollsBackTheEntryAndPairs…` 也红，实际没有：那个监听器是**同步抛**，
  `Emit` 里照样把异常抛出来，回滚与配对照旧发生。真正只靠"逐个等待"才成立的是
  ①第二个监听器排在第一个收尾之后（`AwaitsEachCreationListener…`）②**返回失败任务的**创建被拒
  （`RollsBackAnAsynchronous…`）。**预判清单写宽了，实现是对的**。
- **三条 extra 不是红错了地方。** M5 多红第 9 条（它也断言 `disposed`）、M9 多红第 2 条
  （它两次读 `Roots()`）、M12 多红"槽里没有幽灵"（撤下后再登记本该成）——三条都真的在判那一格，
  所以记作"预期清单漏写"，不记作误伤。
- **M19 必须一次改两个文件。** `IAgent.Cancel` 加一个位置参数，`TestAgent` 那个唯一实现者就得跟；
  只改接口是 **BUILD-FAILED**（而 BUILD-FAILED 什么都不能说明）。脚本因此把快照扩到
  `AgentStubs.cs`——这是本片第一处与 §181 模板的结构性差别。
- **第一轮基线被脚本自己判成红。** 直接跑测试 exe 打的汇总行是**英文**
  （`Total: 92, Errors: 0, Failed: 0, Skipped: 0, Not Run: 0`），只有 `dotnet test` 才打中文那句；
  `summary()` 第一版只认中文 ⇒ 绿的基线被读成 `BASELINE IS RED -- aborting`，
  而紧跟着打印的那行明明写着 `Failed: 0`。**"红了"与"判住了"之间还隔着一层"判据读的东西对不对"**。

### 五、四条差异

- **`C258` 创建/恢复选项只到"身份 ＋ 运行时父"两格**（**gap**）。上游还有 `meta` /
  `inheritedEventCount` / `seed` / `agentOptions` / `signal` / `setup`，全是工厂那一侧的组装输入，
  注册表这 14 条一条都不碰——等 `agent-loop` 那片真要用时再补，那时每格有自己的判据。
- **`C259` `register` / `setFactory` 返回 `IEffectHandle` 而不是清理函数本体**（accepted）。
  代价要写清：上游 `await ctx.agents.register(x)` 是**被拒的 Promise**，本仓是 `handle.Settled` **故障**
  ——不 await 它的人看不到创建失败，而 `EffectHandle.DisposeCoreAsync` 还会把那个故障吞掉（只负责收尸）。
- **`C260` 工厂接缝没有 traced proxy 可折回**（accepted）。`symbols.original` / `getTraceable` /
  `Reflect.apply` 三件都没有对应物，判据换成"登记的就是那一个实例、槽里没有幽灵"。
- **`C261` `register` / `setFactory` 多收调用方上下文**（accepted）。与 `C247` 同族、同代价：
  默认值把"忘了传 `caller`"变成静默错误。两条判据都走真插件 fiber（`M15` / `M16` 各自红）。

### 六、报数与验收（第 59 次）

`dotnet build Dsh.slnx` **0 警告 0 错误**（1 分 39 秒），分四批跑（1–10 / 11–20 / 21–30 / 31–41），
**41 行** ＝ **37** 个测试工程 ＋ 4 个 `Dsh.TestSupport*` 夹具 exe（`NO-SUMMARY`）。

| | 通过 | 跳过 | 总计 |
|---|---:|---:|---:|
| 第 58 次（§181 收尾） | 5,009 | 5 | 5,014 |
| **第 59 次（本片）** | **5,023** | **5** | **5,028** |

**逐工程与基线表逐位比对，只有一格动**：`Dsh.AgentLoop.Tests` 78 → **92**（＋14），
其余 36 个工程与第 58 次**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、
`Loader` **78 / 0**、`Llm` **96 / 0**、`Session` **312 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**），
`5,009 ＋ 14 = 5,023`。基线表**逐行相加 = 5,023 / 5**，与实测合计**逐位相等**（这一次两处都验了）。
⚠️ **这一轮没有撞上那个挂住的家族**（最慢 `Dsh.Boot.AppBoot.Tests` 16 秒、第二慢 `AtomicWrite` / `Cli` /
`Session.Persistence.Jsonl` 各 10 秒），但**上一轮刚被它咬过**——逐工程比条数这一步不能省。

**规模**：`src/` **35** 工程 / **321** 个 `.cs` / **81,393** 行；`test/` **41** 工程 / **362** 个 `.cs` /
**89,445** 行（行数已排除 `obj/` `bin/`）。相对 §181：`src` ＋1 文件 ＋530 行、`test` ＋1 文件 ＋706 行。

**差异登记**：**295 条（accepted 266 / gap 19 / resolved 10）**，本片新增 `C258`（gap）与 `C259`–`C261`（accepted）。

**进度**：`agent` 这个包 1,656 行，本片把 `index.ts`（691 行）**整份收完**（注册表两半都落地）。
⚠️ **三个读数按既有记法仍不动**（脊柱 **76.5 %** / B3 自身 **14.0 %** / 相对全仓 **6.9 %**）：
那份记法是"整文件口径"，而 `agent` 还有三个纯声明文件没进分子（`runtime-types.ts` 395 / `types.ts` 104 /
`projection.ts` 11 = **510 行**）。**若改按"已收完的文件"计**，`agent` 已收 38 ＋ 109 ＋ 176 ＋ 132 ＋ 691 = **1,146 行**，
读数会变成脊柱 **77.7 %**（45,391 / 58,405）、B3 自身 **20.2 %**（2,261 / 11,175）、相对全仓 **7.0 %**
——**两套数都写出来，因为换口径不叫"进度涨了"**（§175 的同一条教训）。B3 剩 **8,914 行**
（`tools` 5,782 ＋ `agent-loop` 本体 2,070 ＋ `agent` 510 ＋ `agent-default-model` 97 ＋ 455 的四小片按保守记法不动）。

### 七、下一步

`packages/core/agent` 只剩 **510 行 / 三个纯声明文件**：`runtime-types.ts`（395）、`types.ts`（104）、
`projection.ts`（11）。它们没有自己的 spec，落点跟着**消费者**走：`runtime-types` 里的驱动器输入要等
`agent-loop/index.ts` 那一片，`types.ts` 已经随 `IAgent` 收进来了（`C253`）。
所以下一片直接进 **`packages/core/agent-loop/src/index.ts`（929 行）**——第一句就 `import` 渲染三件套，
要先把 `system-prompt` / `model-selection` / `inbox` 的接缝在同一个上下文里串起来，
**这是 B3 里第一条"跨包装配"的路径**，不是单文件。

B3 剩下的：`tools`（5,782）、`agent-loop` 本体 2,070、`agent` 510、`agent-default-model`（97）。

## §183 B3.4g：`agent-loop/index.ts` 的工厂外壳（55 次执行）——两处 `Task`/`Promise` 的语义差，和一次"读到的是真值、但那个 0 不是判据"

### 一、这一片收什么

上游 `packages/core/agent-loop/src/index.ts` **929 行**，本片收 **第 1–340 行减去 210–259**：

- **收**：`INACTIVE_STATES`、`turnBoundaryProjectionSchema` ＋ `turnBoundaryProjectionDefinition`、
  `throwCollectedFailures`、`FactoryOwnership`（整类）、`raceAbort`、`raceAbortCall`、
  `assertAgentOptions`、`DEFAULT_MAX_PARALLEL_TOOL_CALLS`、`LauncherAgentIdentity` /
  `ConfiguredAgentIdentities` / `CONFIGURED_AGENT_IDENTITIES_KEY` / `applyLauncherIdentities`、
  `Config`、`validateConfiguredAgents`。
- **不收**：210–259 那一段——`StoredSession` / `PreparedAgent` 两个接口与那条 `declare module`
  （`agent-loop/config-start-failed` 事件名的落点）。它们的消费者是 `prepare` 与 `create`。
  **空接口声明不是判据**：先落下去只会在下一片造一个"已经在用"的假象。
- **切法**：这一整段全是"**造出代理之前**"的东西——没有一处需要 `ReactLoopAgent` /
  `SessionPreparation` / `SessionPersistence`。所以本片能在 `class AgentLoop`（第 341 行）之前收口，
  而那 **589** 行（341–929）连构造函数都还没动。

| 文件 | 行数 | 用例 |
|---|---:|---:|
| `src/Dsh.AgentLoop/AbortSignal.cs`（新） | 107 | — |
| `src/Dsh.AgentLoop/AbortRaces.cs`（新） | 177 | — |
| `src/Dsh.AgentLoop/AgentLoopFailures.cs`（新） | 65 | — |
| `src/Dsh.AgentLoop/FactoryOwnership.cs`（新） | 258 | — |
| `src/Dsh.AgentLoop/AgentLoopConfig.cs`（新） | 201 | — |
| `src/Dsh.AgentLoop/TurnBoundaryProjection.cs`（新） | 306 | — |
| `test/Dsh.AgentLoop.Tests/AbortRacesTests.cs`（新） | 214 | **10** |
| `test/Dsh.AgentLoop.Tests/AgentLoopAdmissionTests.cs`（新） | 196 | **12** |
| `test/Dsh.AgentLoop.Tests/FactoryOwnershipTests.cs`（新） | 245 | **13** |
| `test/Dsh.AgentLoop.Tests/TurnBoundaryProjectionTests.cs`（新） | 235 | **20** |

`Dsh.AgentLoop.Tests` **92 → 147**（＋**55 次执行** = 44 条 `[Fact]` ＋ 3 条 `[Theory]` 的 2 ＋ 2 ＋ 7 行）。

**上游对照面**：`tests/config-session-id.spec.ts` **541 行 / 16 个 `it` 声明 / 17 次执行**
（`describe('config-driven session id')` 15 个，其中 `it.each(['resolve','reject'])` 两行；
`describe('startup reporting after factory teardown')` 1 个）。本片只吃"构造之前"的**三条**：
第 1 条（启动器身份怎么盖）、第 3 条的**否定半条**（两键互斥）、第 4 条（重复身份）。
第 2 条（`sessionId: ''` 被 `expected string length >= 1` 拒）**不在这一层**——它是
`static Config` 上那条 zod `min(1)` 的活，跟构造函数一起落下一片。
`FactoryOwnership` 与 `turnBoundary` 上游**没有一条判据只判它们**（前者只经注册表／作用域／
会话句柄间接走到，后者夹在 `resource-lifecycle.spec.ts` 里）⇒ 判据按分支补，与 §182 同一处置：
**上游没有能红的用例时，本仓自己补一条**。

### 二、六处设计决定

1. **`CancellationToken` 放不下"原因"，所以自建一对类型**（`C262`）。上游这一族每条判据比的都是
   **那个实例**（`rejects.toBe(reason)`），而 `Task.WaitAsync(token)` 抛的永远是
   `OperationCanceledException`。于是 `AbortController` / `AbortSignal` 是一对自有类型，原因存
   `object?`，**令牌只作底层原语**（`IsAborted` 以令牌为准，不以"有没有原因"为准）。
   **顺序是契约**：`Abort(reason)` 先 `Interlocked.CompareExchange` 抢首发、**再** `Cancel()`；
   写反了，挂在令牌上的回调读到 `null`（`M12` 红 5 条）。`M13`（后来的中止覆盖原因）只红 1 条——
   **只有首发算数**这半句只有一条用例在判。
2. **取消的任务不算拆解失败**（`C262` 后半）。JS 里被取消也是 rejected，`Promise.allSettled` 会把
   它算进失败；.NET 把 `Task.IsCanceled` 与 `Task.IsFaulted` 分开 ⇒ 本仓只认后者。
   **这条方向是"更宽"**，写进登记表，不当作遗漏。
3. **三类工作分开收**（`FactoryOwnership`）：`Track`（活代理的拆除动作，拆解时**调用**）、
   `TrackStartup`（代理之前就开始了的启动工作，拆解时**等**）、`TrackWrapper`（公开 create/resume
   的续体，**等但失败不算**——调用方早就拿到那个拒绝了）。三者混成一个集合，最直接的后果就是
   `M31`，而它**只红 1 条**：别的用例判不到"这是谁的失败"。
4. **撤销按条目身份删，不按委托相等删。** 上游 `Set` 的 `delete(dispose)` 是**引用相等**；
   C# 里两个 `Func<Task>` 只要目标与方法相同就**相等**，`List.Remove` 会把两份并成一份 ⇒
   同一个方法登记两次会少一条（`M23`：`TrackingTheSameMethodTwiceKeepsTwoEntries`）。
5. **`turnBoundary` 是纯宿主投影**：`wire = null`；四类事件（`turn/start`、`turn/end`、`step/start`、
   `step/end`）改它，其余**返回同一引用**（`M36`）。`StateVersion = 2` **不是"第二版"**，
   是上游**已经发出去的那个号**（`M33`）——写成 1 不会报错，只会让下一版读错旧行。
6. **schema 的"键缺席"与"键是 `null`"是两件事。** `JsonNode` 的索引器把缺席读成 `null` ⇒
   少一个 `lastTurn` 的状态能过校验，下次折叠时悄悄补 0（`M38` / `M39`，症状是"重启后这个会话的
   步起点变成第 0 步"）。另加**两种数字背书**：`JsonValue.Create(1L)` 给 `long`、
   `JsonNode.Parse("1")` 给 `JsonElement` ⇒ 只认 `long` 会把上游读得下去的检查点拒掉（`M41`）。

### 三、两处换判法

| 上游的写法 | 本仓 | 为什么必须改 |
|---|---|---|
| `Promise.race([operation, aborted])` | `Task.WhenAny` **之后 `await` 赢家** | `WhenAny` **只告诉你谁先完成、不替你取结果**。直接 `await` 它，操作失败会被读成"等待成功返回了那个任务"，异常就那样被丢掉（`M32` 只红 `WaitingSurfacesTheJobFailure` 一条）。⚠️ 另一处**有意不判**：落败那一半后来失败时，C# 的未观察任务异常默认不进崩溃路径（`Promise.race` 给两支都挂了处理函数）——**这条差异在本仓不可观测**，所以改判据是假动作，理由写进 `AbortRaces` 的类备注 |
| `void pending.then(releaseAbandoned, () => undefined)` | `_ = ReleaseAsync(pending, release)` | 语义照抄（只吞"操作失败"那一支、回收函数自己的异常不吞）。**判据这边有两个坑**：① **不能 `await` 那条回收任务**——真出现"没人回收"时它会**挂住**，而挂住既不是红也不是绿（整个测试进程一起停在那儿）⇒ `AValueThatArrivesAfterCancellationIsReleasedExactlyOnce` 让 `released` 跑一场 `WhenAny(released, Delay(10s))` 再断言；② **不能"写完就立刻读计数"**，见第四节 M18 |

### 四、42 条变异：42 红 / 0 绿 / 0 编译失败

快照覆盖整个 `src/Dsh.AgentLoop/*.cs`（六个文件）。第一轮有 3 条 TIMEOUT、2 条 BUILD-FAILED、
2 条绿；逐条处置后**全部红**。

| M | 打的是什么 | 红 | M | 打的是什么 | 红 |
|---|---|---:|---|---|---:|
| M1 | 启动器身份只填不清（fresh 支） | 1 | M22 | 非活跃写成 `!Active` | 2 |
| M2 | 启动器身份只填不清（resume 支） | 1 | M23 | 撤销摘掉全部条目 | 1 |
| M3 | 未命中也返回新对象 | 1 | M24 | 拆除动作倒序调用 | 2 |
| M4 | 没有启动器身份时返回空表 | 1 | M25 | 拆解不中止信号 | 1 |
| M5 | 不判两键互斥 | 1 | M26 | 拆解不叫醒等待者 | 1 |
| M6 | 空串的 resume 也算身份 | 1 | M27 | 拆解不等启动工作 | 1 |
| M7 | 空串的 session 不算身份 | 1 | M28 | 拆解不收集失败 | 2 |
| M8 | 重复身份后到覆盖先到 | 2 | M29 | 单条失败也聚合 | 1 |
| M9 | 重复报错的两个名字反过来 | 2 | M30 | 聚合消息交给 BCL 改写 | 1 |
| M10 | 输出上限放过 0 | 1 | M31 | 包装续体的失败也算拆解失败 | 1 |
| M11 | `maxTokens` 消息被 `paramName` 污染 | 1 | M32 | 等待只看 `WhenAny` 不 `await` 赢家 | 1 |
| M12 | 先取消再写原因 | 5 | M33 | 状态版本写成 1 | 1 |
| M13 | 后来的中止覆盖原因 | 1 | M34 | `turn/end` 顺手清掉步起点 | 2 |
| M14 | 中止错误总是包一层 | 4 | M35 | `step/end` 也写步起点 | 1 |
| M15 | 包一层时丢掉原因 | 1 | M36 | 无关事件也造新树 | 1 |
| M16 | 已中止也照样起操作 | 1 | M37 | 复制不深拷贝 | 6 |
| M17 | 中止之后不回收产物 | 1 | M38 | schema 用索引器读（缺席当 `null`） | 1 |
| M18 | 失败的操作也回收（用默认值） | 1 | M39 | schema 不要求 `lastTurn` 存在 | 1 |
| M19 | 同步抛被吞成默认值 | 1 | M40 | 内层边界对象不剥键 | 2 |
| M20 | `IsActive` 不看 `accepting` | 1 | M41 | 数字只认 `long` 背书 | 1 |
| M21 | `IsActive` 不看 fiber 状态 | 1 | M42 | 小数不判（截断成整数） | 1 |

五个值得单独记的：

- **M18 第一版是绿的，而那个绿是真的读数、不是判据。** 变异是"操作自己失败时也调回收函数"，
  预期红 `AFailedOperationIsNotReleasedJustBecauseItWasAbandoned`。第一版判据在
  `gate.TrySetException(...)` 之后**立刻** `Assert.Equal(0, released)` ——它读到 0，因为
  `ReleaseAsync` 是一条**没人等的续体**、那一刻还没跑。**那个 0 是真值，但它不构成判据**
  （变异改的东西还没落地）。修法不是放宽判据，是给判据一个**确定的落地点**：先
  `await Assert.ThrowsAsync(() => gate.Task)`（让完成状态真的传播），再给 50 ms 窗口。
  这一条正对着本仓那句老话——**跑绿先问"期望值哪来的"**，这次的答案是"来自一个还没发生的事件"。
- **M41 的牙齿只在一格上。** 预期原先写了 `TheStateSchemaAcceptsNumbersParsedFromText`，
  实跑**没红**：那棵树里的数字是整数字面量，`TryGetValue<long>` 本来就认。double 那一支的牙齿
  只在"**整数值但写成小数**"（`2.0`）上 ⇒ 补一条
  `TheStateSchemaAcceptsAnIntegralNumberWrittenWithAFraction` 并把预期收窄到它。
  **"漏红"看起来像判据没牙齿，其实是预期写宽了**——这两种要分开处置。
- **M19 / M20 第一版编译不过**：只改一行留下未使用的 `error`（**CS0168**）、把 `_accepting`
  变成只写字段（**CS0414**）⇒ M19 改整块 `catch`、M20 改成块体并显式 `_ = _accepting;`。
  **变异自己也得能编译**，BUILD-FAILED 什么都不能说明。
- **M6 / M24 / M29 第一轮 TIMEOUT**（各跑满 300 s），单独重跑**三条全红**——撞上的是本仓那个
  "挂住的家族"，不是判据问题。`taskkill //F //IM testhost.exe` 之后单跑即可。
- **M41 与 M42 是一对，各打一个方向**（`missed` / `extra` 都是空）：M41（只认 `long` 背书）红的是
  "整数值写成小数"那条**接受**路径（`FRACTION`）；M42（不判小数）红的是同一批数据里"小数被接受"
  那条（`BADSHAPE`）。只打一条会剩下另一半没被约束——这是"否定断言必须配正对照"在 schema 上的形状。

### 五、三条差异

- **`C262` 取消原因在 `CancellationToken` 上不可表达**（accepted）。两件事写进同一条：
  原因是 `object`、是异常时**原样抛那个实例**；`DisposeAsync` 收集失败时**取消不算失败**
  （方向更宽，理由见第二节第 2 条）。落点 `AbortRacesTests.cs`（10 条）。
- **`C263` `maxTokens` 的"安全整数"那半句在 `int` 上不可表达**（accepted）。方向**更严**：
  上游拒掉的 `1e300` 在本仓编译不过。消息逐字照抄且**不给 `paramName`**——
  `ArgumentException(message, paramName)` 会把 ` (Parameter 'options')` 追加进 `Message`，
  而那句话是被整句断言的（`M11` 就红在这里）。落点 `AgentLoopAdmissionTests.cs`。
- **`C264` `AgentLoop` 配置的范围校验还没落到加载层**（**gap**）。⚠️ 这条**有真实后果**：
  `sessionId: ""` 今天能进构造函数，而它在 `validateConfiguredAgents` 里被当成一个**精确身份**
  ——两条空串报"重复身份"，一条空串则一路走到建会话那一步才炸。等 B4 的插件装载管线
  （`static Config` 那条 zod `min(1)` 的等价物在那儿）。

### 六、报数与验收（第 60 次）

`dotnet build Dsh.slnx` **0 警告 0 错误**（1 分 58 秒）之后分四批跑，
**41 行** ＝ **37** 个测试工程 ＋ 4 个 `Dsh.TestSupport*` 夹具 exe（`NO-SUMMARY`）。

| | 通过 | 跳过 | 总计 |
|---|---:|---:|---:|
| 第 59 次（§182 收尾） | 5,023 | 5 | 5,028 |
| **第 60 次（本片）** | **5,078** | **5** | **5,083** |

**逐工程与基线表逐位比对，只有一格动**：`Dsh.AgentLoop.Tests` 92 → **147**（＋55），
其余 36 个工程与第 59 次**逐位一致**。基线表**逐行相加 = 5,023 / 5**，与 `5,023 ＋ 55 = 5,078`
**逐位相等**（两处都验了）。

⚠️ **日志原样相加是 5,062，差 16 条，两处都要单独重跑**：`Dsh.AtomicWrite.Tests` 批量里
**失败 1 条**（`AdmitsOneContenderAtATimeWhenSeveralTakeOverTheSameExitedHolder`，
`Access to the path … is denied`）＋ 通过 31 ⇒ 单独重跑 **32 / 2 / 0（34）**；
`Dsh.Llm.Tests` 批量里报 **81** ⇒ 单独重跑 **96 / 0（96）**。两处都是"批量跑出怪数就单跑"
那一族的常规处置（`Llm` 是老的，`AtomicWrite` 这次是**并发抢锁**——它判的正是"同一时刻只放一个
接手者"，批量里有别的 testhost 在跑就会撞）。
⚠️ **顺手修掉一处账本错**：`11-test-baseline.md` 的 **合计** 那一行还写着第 58 次的 `5,009`，
而它的**逐行相加已经是 5,023**（§182 把格子改成了 92、漏了改这一行）。这是"格尾对≠这一格对"
的**反面**：这次格子是对的、合计落后了——而它刚好能被"逐行相加对撞合计"抓出来。已改成本轮的 5,078。

**规模**：`src/` **35** 工程 / **327** 个 `.cs` / **82,507** 行；`test/` **41** 工程 / **366** 个 `.cs` /
**90,335** 行（已排除 `obj/` `bin/`）。相对 §182：`src` ＋6 文件 ＋1,114 行、`test` ＋4 文件 ＋890 行。

**差异登记**：**298 条（accepted 268 / gap 20 / resolved 10）**，本片新增 `C262` / `C263`（accepted）
与 `C264`（gap）⇒ 295 → 298、266 → 268、19 → 20。`diff_register.py check` 硬错误 0。

**进度**：三个读数按**整文件口径不动**（脊柱 **76.5 %** / B3 自身 **14.0 %** / 相对全仓 **6.9 %**）
——`index.ts` 还剩 639 行，这一片**不进分子**；"已收完的文件"那套读数（77.7 / 20.2 / 7.0）同理不更新。
B3 剩 **8,624 行**（`tools` 5,782 ＋ `agent-loop` 本体 **1,780**（其中 `index.ts` 剩 **639**）＋
`agent` 510 ＋ `agent-default-model` 97 ＋ 四小片 455）。

### 七、下一步

`index.ts` 剩下的 **589 行**（341–929）：构造函数（投影 effect ＋ `setFactory` ＋ 两个
`systemPrompt.variable` ＋ 配置启动）、`prepare`、`create` / `createStoredSession` /
`appendUnstoredSuffix` / `createAgent` / `setupAndPublish` / `initializeAgent` / `resume` / `resumeWith`，
外加 210–259 那两个接口与 `agent-loop/config-start-failed` 事件名。

它们的判据全都要等**真代理**（`ReactLoopAgent` 那一侧），所以下一片从"构造函数之前的最后一步"
切进去：`static Config` 的 zod 面——`sessionId` / `resumeSessionId` 的 `min(1)`、
`maxParallelToolCalls` 的整数范围。那一段还有**一条上游判据在等它**（`config-session-id.spec.ts`
的第 2 条），也是 `C264` 那个 gap 在加载层的落点。

B3 剩下的：`tools`（5,782）、`agent-loop` 本体 1,780、`agent` 510、`agent-default-model`（97）。

## §184 B3.4h：`static Config` 的 schemastery 面（16 条）——schema 收得下、类型装不下的另一半，和"两颗缺省常量"这颗双闸门

### 一、这一片收什么

上游 `index.ts` **第 344–356 行**（13 行）：`class AgentLoop` 的 `static Config` 声明本体。
它不碰注册表、不碰构造函数——但它是 341–929 那段里**唯一能在没有任何真代理之前立住判据的东西**：
`config-session-id.spec.ts` 第 2 条（`sessionId: ''` 被 `expected string length >= 1` 拒）
等的就是这一层，`C264` 的 gap 也只有这一半今天就收得了。

| 文件 | 行数 | 用例 |
|---|---:|---:|
| `src/Dsh.AgentLoop/AgentLoopConfigSchema.cs`（新） | 150 | — |
| `test/Dsh.AgentLoop.Tests/AgentLoopConfigSchemaTests.cs`（新） | 244 | 16 |
| `porting/scripts/mutate_config_schema.py`（新） | 345 | — |
| `src/Dsh.AgentLoop/AgentLoopConfig.cs`（改备注） | — | — |
| `src/Dsh.AgentLoop/Dsh.AgentLoop.csproj`（＋`Dsh.Schema` 引用） | — | — |

### 二、四处设计决定

1. **公共入口不新造**：`SchemaNode.Validate` 已经是 standard-schema 的 `~standard.validate`，
   `Parse` 直接调它——上游 `schema(data)` 是公共 API，本仓的对应物是"声明 ＋ 解析"两个成员，
   不给 `SchemaResolver`（internal）另开一扇门。
2. **缺省 10 写两遍是刻意的**：schema 的 `.Default(10)`（缺键时补）与
   `AgentLoopConfig.MaxParallelToolCalls` 的属性初始化器（record 直接构造时生效）是两条
   不同的进入路径——同一规则写两遍＝双闸门，`TheSameDefaultConstantSurvivesEitherCopyBeingRemoved`
   判 record 层那份，`AMissingParallelCountFallsToTheSchemaDefaultThroughTheVolatileWrap`
   判 schema 层那份，变异 M3 与 M12 分别打掉。
3. **空串 resume 原样进结构体**：schema 故意没有 `min(1)`（上游两句不对称的判据在
   `validateConfiguredAgents` 的备注里），所以 `AnEmptyResumeIdIsAcceptedByTheSchema`
   判的是 schema 层**接受**这半边——准入判据（§182）只判过"等于没写"的后果。
4. **缺席键不进结果字典**：resolver 对缺席的可选键不给条目（上游是 `undefined` 不是
   显式 null），`ReadAgents` 一律 `TryGetValue`——第一次跑 9 条红全在这（`KeyNotFoundException`）。

### 三、一处换判法（消息断言）

resolver 的错误消息带 JSON 路径前缀（`$.agents[0].sessionId expected string length >= 1 but got 0`），
而上游加载路径里路径也在消息里——判据改成 `Contains` 切片而不是整句 `Equal`，
六个消息断言全部如此。**"路径前缀"本身没有单独判据**：它属于渲染格式，等 B4 接上加载路径时
那条 `invalid config:` 前缀的整句断言会一起落。

### 四、12 条变异：12 红 / 0 绿 / 0 编译失败

M1/M2/M3/M4 打 `maxParallelToolCalls` 的 min/step/default/volatile；M5/M6/M9 打
`sessionId` 的 min、`id` 的 required、`reasoningEffort` 的 min；M7/M8 打 `maxTokens` 的
max/step；M10 打 VolatileRef 解包、M11 打 int32 守卫阈值（提到 `long.MaxValue`）、
M12 打 record 层缺省常量。两处 TIMEOUT（M1/M10）都是批量里的残留 testhost——
`taskkill` 后单跑全红，与 §183 的 M6/M24/M29 同症。

### 五、两条差异

- **C265（accepted）**：超过 `int.MaxValue` 但 schema 收得下的整数（`maxTokens` 到 2^53−1）
  在解析入口显式拒（`exceeds int32 range`），不是静默截断。C263 的另一半：那边判
  "上游拒的这边编译不过"，这边判"上游收的这边 int 装不下"。判据分两半——schema 层接受
  （对照）与 Parse 拒（守卫），M7 与 M11 各打一边。
- **C264（gap 收窄）**：schema 声明与解析入口已落、16 条判据直接驱动；gap 只剩
  "装载层还没调用 `Parse`"——B4 接上时收账。

### 六、报数与验收（第 61 次）

全仓 **5,094 通过 / 5 跳过 / 0 失败（5,099）**、37 个测试工程（41 行，4 个 `NO-SUMMARY` 夹具 exe）；
唯一动格 `Dsh.AgentLoop.Tests` 147 → **163**（＋16），与基线逐位对撞吻合，表内逐行相加＝合计。
差异 **299 条（269/20/10）**。规模：`src/` 35 工程 / 328 `.cs` / 82,657 行；`test/` 41 / 367 / 90,579 行。
进度两套口径不动（`index.ts` 没写完 ⇒ 不进分子）。

### 七、下一步

`index.ts` 剩 **576 行**（341–929 减去本片 13 行）＋ 210–259 两个接口。判据要等真代理的部分
只能整片等；下一片从构造函数可观测的两件事切：**投影 effect 的注册/回收顺序**（§183 已落
`FactoryOwnership` 与投影单元，构造函数只是把它们接上）与 `agent-loop/config-start-failed`
事件名（210–259 的落点）。`agents` 启动循环里 `resumeSessionId === ''` 那半句
（"空串 resume 等于没写"在启动分支上的落点）也在那一片。

B3 剩下的：`tools`（5,782）、`agent-loop` 本体 1,767、`agent` 510、`agent-default-model`（97）。

## §185 B3.4i：配置启动失败的上报 ＋ `agent-loop/config-start-failed`（13 条）——两个渲染器被当成一个，和"基线红了才拍快照"

### 一、这一片收什么

上游 `index.ts` 的 **`reportConfiguredStartupFailure`（424–447，24 行）**＋ `declare module` 里那条
**事件声明**（约 239–249 行）。它是 341–929 那一段里第二块**不需要真代理**的东西：输入只有
配置标签、动作（`restore` / `resume`）、精确身份、失败原因；其余是"写一句日志 + 派发一次事件"。
`config-session-id.spec.ts` 里"失败的启动要通知按身份等的消费者"那半条端到端判据，
等的就是这一层能被单独判住。

| 文件 | 行数 | 用例 |
|---|---:|---:|
| `src/Dsh.AgentLoop/AgentLoopStartup.cs`（新） | 161 | — |
| `test/Dsh.AgentLoop.Tests/AgentLoopStartupTests.cs`（新） | 242 | 13 |
| `porting/scripts/mutate_startup_report.py`（新） | 369 | — |

### 二、四处设计决定

1. **事件名是常量、载荷是记录**（`C266`）：上游靠 `declare module` 给 `Events` 加带类型签名，
   本仓没有声明合并 ⇒ 名字拼错一个字母<b>两边都不报错、只是永远没人收到</b>，所以
   `UsesTheUpstreamEventName` 判的就是那个字面量；载荷字段 `required`，少填编译不过（更严的一半）。
2. **派发自己写循环，不用 `ctx.Emit`**：上游是 `ctx.events.dispatch('emit', args)` 之后自己遍历——
   一条坏监听器不能拖累别人、也不能把异常抛回一条本来就在收尾的路径。本仓用
   `ResolveListeners` 取快照再逐条调用，顺带得到"派发期间新注册的监听器不参与这次派发"。
3. **所有权闸门在最前面**（`if (!IsActive()) return;`）：拆解期间被取消的启动尝试<b>一条日志都不留</b>，
   否则正常停机在日志里会读成一串故障。判据带正对照（同一上报器换一份活着的所有权 ⇒ 两样都发生）。
4. **`error: unknown` → `object?`，`null` 渲染成 `undefined`**（`C267`）：上游 `String(undefined)` 是
   `undefined`，而本仓的 `RenderChain(null)` 会给 `null`。这句话是日志里唯一能区分
   "这次没带原因"与"原因就是字符串 null"的地方。

### 三、一次判据先红、实现没错：`errorChain` ≠ `String(error)`

第一版五条判据把消息写成 `failed: Error: boom`。实测渲染出来是 `failed: boom`——
上游这里用的是 **`errorChain`**（普通 `Error('boom')` 渲染成 `boom`，<b>不带</b>前缀），
而 `AgentEvents.Describe` 那条路走的是 `String(error)`，前缀是它的一部分。
**两个渲染器被当成一个**：这不是实现错，是判据把"另一个函数的输出"当成了期望值。
改的是期望值，实现里补了一条备注把两者的差别钉住（含变异 M3/M4 把消息改坏时的落点）。

### 四、12 条变异：12 红 / 0 绿 / 0 编译失败

M1 事件名拼错；M2 去所有权闸门；M3 restore 写成 resume；M4 丢配置标签；M5 同步监听器不再被隔离；
M6 不再观察返回任务的失败；M7 `rejected`/`threw` 互换；M8 不再把 null 渲染成 `undefined`；
M9 载荷原因写 null；M10 先派发后写警告；M11 监听器警告丢配置标签；M12 不再拆 `AggregateException`。

三处处置：**M5 第一版 BUILD-FAILED**——只删 `catch` 会留下没有 `catch/finally` 的 `try`（CS1524），
改成整块换掉；**M8 第一轮 TIMEOUT**（残留 testhost，单跑红）；**M3/M4 红得多**
（消息一坏，凡是断言整句的判据一起红），核对每条都落在预期集合内。

### 五、两处新的踩坑记录

- **被 SIGTERM 打断的那一轮会把脏源码拍进 pristine**：`finally` 没跑、源码留在变异态，
  下一轮若先 `snapshot()`，"还原"就把变异当原样（这正是 MEMORY 第 5 条"旧 pristine 吃新代码"的
  **反面**：脏源码被新 pristine 吃进去）。处置：脚本顺序改成**基线绿了才拍快照**，且基线红时
  pristine 保持上一份干净源码；这次的 5 条红就是基线自检抓住的。
- **锁文件同理**：中断留下的 `mut-startup.lock` 让下一轮直接 `ANOTHER RUN IN PROGRESS`。

### 六、两条差异

- **C266（accepted）**：事件名与载荷是显式常量/记录，不是声明合并；代价是静默，判据钉字面量。
- **C267（accepted）**：`error: unknown` → `object?`，`null` 渲染成 `undefined`；并记明
  `errorChain` 与 `String(error)` 是两个渲染器。

### 七、报数与验收（第 62 次）

全仓 **5,107 通过 / 5 跳过 / 0 失败（5,112）**、37 个测试工程（41 行，4 个 `NO-SUMMARY` 夹具 exe）；
唯一动格 `Dsh.AgentLoop.Tests` 163 → **176**（＋13）。
⚠️ **这一轮 `Dsh.Llm.Tests` 又撞上挂住的家族**：跑满 901 秒、报 **92**（基线 96）、且写着 `失败: 0`
⇒ `taskkill` 后单跑 **96 / 186 ms**，`5,103 ＋ 4 = 5,107`。**逐位比条数才看得出来**——只看合计会以为少跑了几条。
差异 **301 条（271/20/10）**。规模：`src/` 35 工程 / 329 `.cs` / 82,822 行；`test/` 41 / 368 / 90,822 行。
进度两套口径不动（`index.ts` 没写完 ⇒ 不进分子）。

### 八、下一步

`index.ts` 剩 **540 行**（341–929 减去 §184 的 13 行、本片的 24 行 `reportConfiguredStartupFailure` 与 12 行 `interface Events` 声明）＋ 210–259 那两个接口。
剩下能"先立住"的只有构造函数的**投影 effect 注册/回收顺序**（要 `AgentLoop` 类本身，等 `create`
一族）；其余全部要真代理（`ReactLoopAgent` / `SessionPreparation` / `SessionPersistence`）。
所以下一片要么开始收 `create` 一族的接缝，要么按"整块等"记一笔再切 `tools`（5,782 行，判据自立）。

B3 剩下的：`tools`（5,782）、`agent-loop` 本体 1,731、`agent` 510、`agent-default-model`（97）。

---

## §186 工具链基线：`net10.0` / C# 14 → `net11.0` / C# 15（.NET 11 RC3，用户指令 2026-10-31）

### 一、为什么动

用户两句指令（原话）：**「.NET 11 有C# 声明，升级到.NET 11 RC3」**，并附了
`dotnet/core/whats-new/dotnet-11/overview` 与 `csharp/whats-new/csharp-15#union-types` 两条链接。
落成两件事：工具链升到 `net11.0` / `LangVersion 15`；本片新写的工具层用 C# 15 的 `union` 声明
（用法与探针见 §187 四）。

**这不是"跟参考项目"**：六个参考里只有 E（aihappey-agents）用 `net11.0`，而它的做法是
`rollForward: disable` + 追预发布渠道。本仓这次是用户拍板，落地方式是**单点锁定 + 可一行回退**。

### 二、本机实况（先量再动）

- `dotnet --list-sdks` 只有 `10.0.401`（`sdk-manifests` 只有 `10.0.100`），没有 11 的 runtime。
- 探针工程（`net11.0` + `LangVersion 15`）在旧 SDK 上直接：
  `error NETSDK1045: 当前 .NET SDK 不支持面向 .NET 11.0。`
- 版本核对（release-metadata）：RC3 = SDK `11.0.100-rc.3.26522.148`、runtime
  `11.0.0-rc.3.26522.148`、C# `15.0`、`win-x64` zip 约 321 MB。

### 三、装法（三条路里前两条都不通）

1. `dotnet-install.sh` 在 Git Bash 下直接失败：
   `dotnet_install: Error: OS name could not be detected: UName = MINGW64_NT-10.0-26200`。
2. 下官方 zip 后 `tar -xf` 不认：`This does not look like a tar archive`。
3. `Expand-Archive` 报"完成"，但 **`dotnet.exe` 没被解出来**——zip 根上确实有（共 5,467 条目），
   用 `python zipfile.extractall` 才补齐。

装在 **`~/.dotnet`**（用户级，不动 `C:\Program Files\dotnet`，也不需要管理员）。
**代价必须写下来**：从此刻起本机是两个 dotnet root，跑构建要
`export DOTNET_ROOT="$HOME/.dotnet"; export PATH="$HOME/.dotnet:$PATH"`，
否则看到的是"SDK 11 没装"（`global.json` 找不到 `11.0.100-rc.3`）。这条同时写进 `README.md`
与仓外 `MEMORY.md`。

### 四、改了哪些（逐条实测过）

| 位置 | 改动 |
|---|---|
| `global.json` | `10.0.401` → `11.0.100-rc.3.26522.148`（`rollForward: latestPatch`） |
| `Directory.Build.props` | `net10.0` → `net11.0`；`LangVersion 14` → `15`（理由段重写成"记住它是 RC、可一行退回"） |
| `Dsh.Session.Format.V2ToV3` / `V3ToV4` 的 csproj | 这两个工程显式写了 `TargetFramework`，一并改 |
| 17 个 `porting/scripts/mutate_*.py` | `RUNNER` 的 `bin/Debug/net10.0` → `net11.0`（TFM 字面量散在 17 个脚本里，本身是一笔维护税，记在这里） |
| `00-reference` / `03-acceptance` / `05-roadmap` §3 / `06-target-reference` / `09-reference-thalos` / `10-reference-aihappey` / `12-reference-cordisnet` | 13 处**现状陈述**（脚本 `_retarget_net11.py` 逐条 `count==1`）。参考项目自己的 TFM 行**不改**——那是它们的事实 |

**全仓没有一处 `#if NET10_0`**：退回 10.0 只需改 `global.json` 与 `Directory.Build.props` 两行。

### 五、结果

`dotnet build Dsh.slnx`（76 工程全量重建，7 分钟）：**0 警告 / 0 错误**。
`TreatWarningsAsErrors` 下这条比数字本身重要——C# 15 的编译器没有在既有 5,000+ 条代码上新增一条诊断。

### 六、C# 15 里"用到的"与"不用的"

用到：`union`（§187 四，`SchemaWalkTask`）。

不用的，各自理由：

- **`closed` 层次结构**：本仓的几个联合（`StreamChunk`、`SessionEvent`）是**跨工程**封闭的，
  而 `closed` 只封到"声明程序集内"，套上去反而把派生限制写在了错的边界上。
- **集合表达式参数 `[with(capacity: …)]`**：只在"给集合构造器传参"时需要，本片没有那种点；
  现有 `[..]` 写法一处都不用改。
- **标号 `break` / `continue`**：走法已经是显式栈，没有嵌套循环要穿。
- **内存安全预览**（`updated-memory-safety-rules`）：要 `LangVersion preview` + 特性开关，
  而本仓**零 `unsafe`**，这条路用不上。

### 七、顺带发现（**不做**，另开一片）

.NET 11 的 `System.IO.Compression` 内置了 Zstandard。本仓唯一第三方依赖 `ZstdSharp.Port`
因此第一次有了退役路径。**但不许顺手换**：§40 那三条实测口径（必须显式 `checksumFlag=1`、
`UnwrapStream` 会跨帧续解、坏校验返回 `InvalidData` 而撕裂输入返回 `NeedMoreData`）全部绑在
现在这份实现的返回码上；换 BCL 要重测那三条，还要重跑 `h2d` 的帧扫描器判据。记为后续候选。

---

## §187 B3.6a：`tools` 的 JSON Schema 受支持子集（新工程 `Dsh.Tools`，17 条）

### 一、切法：包里也有"判据自立"与"要真代理"两半

§185 八的判断是：`agent-loop/index.ts` 剩 540 行里能"先立住"的只剩构造函数那几行投影 effect 的
注册/回收顺序（要 `AgentLoop` 类本身），其余全部要真代理。于是按"整块等"切
`packages/core/tools`（5,782 行）。

包里同样不能整块吃：`index.ts`（1,993）是工具注册表与执行器，判据要真 `Context`、真会话日志、
会记账的审批面；而 `json-schema.ts`（656）是**纯函数**——输入一棵外来 JSON 树，输出一串带路径的
违规文案，不依赖本仓任何子系统。第一片只吃它的前半：上游
`describe('the enforced raw JSON Schema subset')` 那 **13 个 `it`**。

### 二、`unknown` 的对应物是"原始容器树"，不是另造一棵类型树

上游 `JsonSchemaNode` 的注释原话是 *"The optional fields express the external wire schema"*——
它是**线上形状**，而 `assertSupportedJsonSchema` 是 `asserts` 谓词（运行期零动作、值不变）。
本仓照这个关系办：

- 原始树 = `IReadOnlyDictionary<string, object?>`（`C042`，与 `ToolSchema.Parameters` 同一约定）；
- `JsonSchemaNode` 是**薄壳**（`Raw` 就是那棵树、同一个引用），拿不到句柄就等于没断言过（`C269`）。

**为什么不改成强类型 record**（这是本片唯一一次真正的设计取舍）：上游一整批判据靠
`Object.hasOwn` 分岔——`{ properties: undefined }` 与 `{ }` 是两件事，`{ type: undefined }` 与
`{ enum: undefined }` 也是；压成 `bool?` / `X?` 就把"在场"与"缺席"合成一个值，而那正是违规文案
按什么分岔的依据。代价是类型系统帮不上忙（`Raw` 是 `object?`），收益是**每个 `ContainsKey` 都能
逐条对着上游的 `hasOwn` 读**。

### 三、违规顺序是判据（尾任务）

上游用任务栈而不是递归，并且**尾任务的违规排在子节点之后**：

```
{ type: 'object', properties: undefined, required: ['missing'] }
⇒ ["schema.properties must be an object of schemas",
   "schema.required names \"missing\" which is not in properties"]
```

照抄这个顺序不是洁癖：`violations[0]` 是调用方最常读的那一条，而 `required` 那条说的是
"名字不在 `properties` 里"——先看到它会把作者引到"去补 properties 的名字"，实际错的是
`properties` 本身不是个对象。判据 `FormatsTheRejectionWithTheUpstreamWordingAndCode` 与
`ValidatesObjectPropertiesRequiredNamesAndOpenness` 两侧都钉住这个顺序（变异 M18 打它）。

### 四、`union` 声明：把"上游多一种 kind"变成**编译错误**

上游 `SchemaWalkTask` 本来就是可辨识联合（四种 `kind`）。C# 15 的 `union` 是它的对应物：

```csharp
private union SchemaWalkTask(EnterTask, LeaveTask, OneOfTailTask, ObjectTailTask);
```

**探针实测**：给 union 加第五种事例类型、但不加分支 ⇒

```
error CS8509: switch 表达式不处理其输入类型的所有可能的值(它不是穷举)。
              例如，模式“Dsh.Tools.JsonSchemaGuard.ProbeTask”未包含在内。
```

这正是选它、而不是选抽象基类的理由：基类的类型集合是开放的，漏一个分支只会表现为
"那条违规没被报出来"——一条永远红不了的静默缺口。

两个必须写下来的细节：

1. **只有 `switch` 表达式有穷尽性检查，`switch` 语句没有。** 所以走法写成表达式，四个分支各
   返回一个**没人读的 `bool`**；注释里写明这是为穷尽性付的价，不假装它有语义。
2. **union 的默认值是"没有内容"**，所以补 `null => throw` 而不是 `_`——`_` 会把将来新增的
   事例类型一起接受掉（官方文档的原话就是"首选 `null` 手臂而不是 `var` 丢弃臂"）。

### 五、判据：17 条（对上游 13 个 `it`）

| 上游 `it` | 本仓判据 | 处置 |
|---|---|---|
| accepts every JSON root and every supported node | `AcceptsEveryJsonRootAndEverySupportedNode` | 1:1（9 个根） |
| retains an object-root guard only at consumers that need it | `RetainsAnObjectRootGuardOnlyAtConsumersThatNeedIt` | 1:1，另加"句柄就是同一棵树" |
| rejects non-schema nodes, unknown types, and type arrays | `RejectsNonSchemaNodesUnknownTypesAndTypeArrays` | 1:1（`[]` 改 `object?[0]`） |
| enforces oneOf vocabulary and its minimum branch count | `EnforcesOneOfVocabularyAndItsMinimumBranchCount` | 6 行留 6 行；稀疏/补偿稀疏/`ExoticBranches`/`Proxy` 4 行不成立 |
| rejects unknown and misplaced keywords… | `RejectsUnknownAndMisplacedKeywordsInsteadOfAcceptingThem` | 1:1（六个关键字的**顺序**也钉住） |
| reports every independent schema violation | `ReportsEveryIndependentSchemaViolation` | 1:1（只判条数 3） |
| validates object properties, required names, and openness | `ValidatesObjectPropertiesRequiredNamesAndOpenness` | 7 行留 6 行（稀疏 `required` 不成立） |
| requires type-correct scalar enum and const values | `RequiresTypeCorrectScalarEnumAndConstValues` | 9 行留 8 行（稀疏 `enum` 不成立）＋ 数值盒子一条自有 |
| validates annotation types and lossless JSON payloads | `ValidatesAnnotationTypesAndLosslessJsonPayloads` | **反方向一条**：上游 `default: undefined` 要拒，本仓 `default: null` 要**过**（`C004`） |
| accepts lossless annotation containers from another JavaScript realm | `AcceptsAnnotationContainersOfAnyConcreteDictionaryType` | **换方向**：本仓的对应物是"换了具体实现类的字典"（`ReadOnlyDictionary`） |
| rejects cyclic/exotic… but permits sibling reuse | `RejectsCyclicStructureButPermitsSiblingReuse` | 11 行留 4 行（原型伪造/吊销代理/无构造器原型/不可枚举键/symbol 键/两个 `Proxy` 陷阱不成立） |
| asserts deeply nested raw unions without using the call stack | `AssertsDeeplyNestedRawUnionsWithoutUsingTheCallStack` | 1:1，深度同为 5,000 |
| uses own-property semantics for required declarations | `UsesOwnKeySemanticsForRequiredDeclarations` | 1:1（`toString`） |

自有 4 条：`RejectsANullUnionBranchWithItsBranchPath`（换成"某一支是 null"，路径要点到下标）、
`ReportsAThrowingAnnotationContainerAsALossyPayload`（会抛的字典 ⇒ 异常变违规）、
`FormatsTheRejectionWithTheUpstreamWordingAndCode`（整句 + `Code` + `Name` + `; ` 连接）、
`RecognisesTheJsonAlphabetThroughTheThreeShapeGuards`（三个守卫的正面，含值类型数组）。

**三条处置的理由都写在测试工程的 csproj 头注里**：不成立（C# 构造不出来）、反了方向（`C004`）、
少了（`C270`）。

### 六、变异：24 条，全红

`porting/scripts/mutate_json_schema.py`。M1 oneOf 下限 2→1；M2 类型数组走错那条文案；
M3 对象根守卫去掉；M4 不认识的键只 `continue`；M5 关键字放错位置不再拒；M6 同级关键字顺序颠倒；
M7 `properties` 文案改一句；M8 `required` 混非字符串放行；M9 `required` 名字不再查；
M10 `additionalProperties` 非布尔放行；M11 空 `enum` 合法；M12 负零当合法数字；
M13 数值相等退回 `Equals`；M14 `const` 不在 `enum` 里放行；M15 `description` 不比类型；
M16 注解的 `try/catch` 去掉；M17 环检测去掉；M18 尾任务提前；M19 分支路径不点下标；
M20 数组只认 `IReadOnlyList`；M21 记录只认具体 `Dictionary`；M22 多条用 `, ` 连接；
M23 注解关键字少一个；M24 非有限数放行。

**24 红 / 0 绿 / 0 编译失败**，还原后 17/17。几处值得一提：

- **M18 红 3 条**（顺序一坏，凡是断言整句的判据一起红）——逐条核对都落在预期集合内，不是"删多了"。
- **M23 红 3 条**：`default` 从不认识的注解键掉进"不支持的键"，连 `AcceptsEveryJsonRoot…` 都红
  （它的第 9 个根就带 `default`）。这说明"关键字表"与"接受面"是同一件事的两面。
- **M13 只红 1 条**：数值盒子身份只被"`enum: [1]` + `const: 1L`"那一句判到。写这句之前它是空的。

**刻意不写的两条**（写进脚本头注）：① 深度 5,000 那条没有对应变异——把它改成递归等于重写整个走法，
改出来的东西已经不是这份实现；它守的是"不许改成递归"，而改成递归的失败形态是**测试宿主整个消失**
（.NET 栈溢出不可捕获），只能靠代码结构守。② `SchemaWalkTask` 少一个分支是**编译错误**（CS8509），
不是能红的变异——探针那一次就是证据。

### 七、两处实测纠正

1. **`object?` 在运行期被擦除。** 原先在注释里写"`Dictionary<string, object>`（值非 nullable）会被拒"，
   并配了一条反面判据。**实测是通过的**：可空引用类型只是注解，`object?` 与 `object` 是同一个 CLR 类型，
   `is` 判类型不判注解。⇒ 注释重写、反面判据换成 `Dictionary<string, string>`（`IReadOnlyDictionary<,>`
   对值参数**不**协变），并补一条正对照（`Dictionary<string, object>` 确实通过）。
   这正是"注释里没实测过的因果不许写"那条纪律的现场版。
2. **"会抛的容器"要抛在枚举上，不能抛在下标器上。** 上游那两条判的是 `Proxy` 的 `ownKeys` 陷阱
   （遍历键时炸）。第一版把夹具写成"下标器抛"，结果异常在别处先被读到，判据退化成"哪一处先读"
   ——那不是契约。改成 `GetEnumerator()` 抛之后，异常才真的落在 `Is(record[keyword])` 那一句上。

### 八、三条差异

`C268`（accepted）：`isJsonValue` 在本仓有两份（事件载荷 / schema 注解），合并条件写着。
`C269`（accepted）：断言函数没有对应物 ⇒ 入口返回句柄，`FromRaw` 是公开的伪造通道（上游靠
`as unknown as JsonSchemaNode`）。`C270`（accepted）：三个形状守卫里一半判据在本仓无可判之物，
外加 `object?` 擦除那条实测更正。

### 九、报数（第 63 次）

`dotnet build Dsh.slnx` **0 警告 / 0 错误（1 分 06 秒）**；`test/*/*.csproj` **42 行**逐工程串行
（**38 个测试工程** ＋ 4 个 `Dsh.TestSupport*` 夹具 exe 报 `NO-SUMMARY`）。

**5,124 通过 / 5 跳过 / 0 失败（总计 5,129），38 个测试工程。** 基线（第 62 次）是 `5,107 / 5`，
加上 `Dsh.Tools.Tests` 的 **17** 条正好 `5,124`；**表内逐行相加与实测合计逐位相等**。

⚠️ **这一轮那个挂住的家族闹了三位，而且比以前顽固**：`Dsh.Boot.Host.Tests` 串行里跑满
**901 秒**报 **4**（单跑 **31 / 1 秒**）、`Dsh.Loader.Tests` 901 秒报 **76**（单跑 **78 / 202 ms**）、
`Dsh.Llm.Tests` 901 秒报 **70**（单跑 **也没能稳定恢复**，另立 §189）。日志原样相加是 **5,069**，
补 `27 + 2 + 26 = 55` 才是 **5,124**——**只看合计不会报错，只有逐工程与基线表比条数才看得出来**。

⚠️ **报数方式这一轮换了**：第一次整套 `run-tests-serially.sh` 跑到第 16 分钟被工具掐断（循环一起死，
`testhost.exe` 成了孤儿继续占着管道），于是前 9 个用它跑、其余改成 `run-tests-range.sh`
分 10–18 / 19–27 / 28–35 / 36–42 四段（**追加**不 truncate）。**口径没变**（每段仍只认各工程自己的
`已通过!` / `失败!`），但**合计是人逐段相加再与基线表逐行对撞的**。

⚠️ **第一次跑到第 8 个工程（`Dsh.Boot.AppBoot.Tests`）就红了 2 条**（397 / 2），而实现一个字没动——
那不是升级弄坏了产品，是两条判据把"释放钩子还在飞"赌在 `Task.Yield` 上，见 **§188**（已修，改后
批量里也是 399 / 2 / 0 / 401）。

## §188 第 63 次报数里 AppBoot 的两条红：把"还在飞"赌在 `Task.Yield` 上（判据修好，实现没动）

### 一、现象：397 / 2，而实现一个字都没动

第 63 次报数（工具链刚升到 `net11.0` / C# 15，§186）第一遍跑到 `Dsh.Boot.AppBoot.Tests` 就红了：
`失败: 2，通过: 397，已跳过: 2，总计: 401`——它自己的基线是 **399 / 2 / 0**。两条：

```
FailLoudTests.AwaitsTheReleaseHookBeforeExiting            FailLoudTests.cs:117
FailLoudTests.AwaitsTheReleaseHookForAnUncaughtException   FailLoudTests.cs:257
Assert.Empty() Failure: Collection was not empty.  Collection: [1]
```

两处都是"这一刻退出还不该兑现"的那一句读到了已兑现的 `[1]`。`src/Dsh.Boot.AppBoot/FailLoud.cs`
一行没改。

### 二、"10 次 10 红"说明不了任何事

`--filter AwaitsTheReleaseHook` 连跑 10 次，**10 次都红、每次 ~100 ms**。但"次次都输的竞态"与
"确定性变了"在重复次数上长得一模一样：判据里赌的是"线程池的续体比测试线程慢"，两种成因都能让
它每次都红。要量的是**时刻与线程**，不是次数。

### 三、探针：9 ms 与 0.7 ms

临时探针（`ITestOutputHelper` ＋ `Interlocked` 序号，跑完即删）记下每一次回调的时刻与线程：

```
#1 @ 1.595 ms t6 主线程：即将调用 handler（t6）
#2 @ 5.848 ms t6 WriteStderr
#3 @ 7.831 ms t6 release 体：进入
#4 @ 8.552 ms t4 release 续体：Yield 之后      ← 释放钩子跑在**另一个**线程上
#5 @10.283 ms t6 Exit(1)   <-- 兑现
#6 @10.320 ms t6 主线程：handler 已返回
```

三件事，逐条都有落点：

1. **释放钩子确实是异步的**：`Task.Yield` 的续体在 t4 上跑，不是测试线程；
2. **它跑得比 `Rejection` 返回还快**：序号 #4（8.552）与 #5（10.283）都排在 #6（10.320）之前
   ⇒ "释放跑完 ＋ 退出兑现"发生在 `handler(...)` **返回之前**；
3. **量级差得太多**：`handler(...)` 那一次调用本身要 **~9 ms**（首调 JIT ＋ 拼诊断行 ＋
   `DescribeException`），而 `Task.Yield` 的续体只要一次线程池跳 **~0.7 ms**。

所以那句 `Assert.Empty(proc.Exits)` 不是"运气不好"，是**对这个夹具不成立**：它断言"释放还没跑完"，
而 `Task.Yield` 的释放永远比触发它的那次调用先结束。换夹具再验一次（同一探针，释放换成闸门）：

```
#3 @12.562 ms t6 handler 已返回；此刻 exits = []   ← 闸关着，退出确实没有兑现
#4 @12.900 ms t6 release 完成
#5 @13.460 ms t6 Exit(1)   <-- 兑现
#6 @13.495 ms t6 开闸之后立刻（同一句里）
```

同一个实现、只换夹具，"退出不许兑现"就是**确定**成立的 ⇒ 红的是判据，不是产品。这与另外两条
既有事实也一致：`FailLoud.ExitAfterReleaseAsync` 的注释里早写着"超时那一支不能再 await 它"，
而 `ExitsWithoutWaitingWhenAReleaseHookNeverSettles`（夹具是**永不完成**的
`TaskCompletionSource`）一直绿。

### 四、改法：闸门 ＋ 顺序 ＋ "等的是释放不是定时器"

两条用例的夹具从 `Task.Yield` 换成 `TaskCompletionSource`：

- 闸关着时 `Assert.Empty(proc.Exits)` 是**确定成立**的前置，不再是赌；
- `gate.SetResult()` 之后才等退出，再判 `Assert.Equal([1], proc.Exits)` 与
  `Assert.Equal(["released"], order)`——**顺序**（先释放、后退出）第一次真的被判住；
- 另加一条"开闸到退出的耗时必须小于 `ReleaseTimeoutMs`"：只判"最终退出了"的话，一个改成
  "不管有没有释放都先睡满 2 秒"的实现照样能过，而这条以前没有任何判据。

改后两条连跑 10 次 **10 绿**（95–114 ms），整工程 **399 / 2 / 0 / 401**（9 s），逐位等于基线；
重新报数时批量里也是 399 / 2 / 0 / 401。

⚠️ **那句断言的两处注释本来就自相矛盾，而两处都写得很自信**：用例里写着"这一句是『等』这件事的
判据本身"，`mutate_failloud.py` 的注意事项里写着"靠它判不出来（异步路径还没跑）"——真正的判据
是紧接着的 `order`。§182 M1 的同族：**判据名字里那件事也可能没人管**，而且"没人管"这件事当时
已经被写下来过一次，却没有回头改判据。

### 五、变异：15 红 / 0 绿，M3 的落点前移了

`mutate_failloud.py` 的 15 条**全红 / 0 绿 / 0 编译失败**，还原后 **399 / 2 / 0 / 401**。命中面与
§150 记的**逐位一致**（M3 五条、M5 三条），变的只有 M3 红在哪一行：

- **M3（先退出再跑释放）**：旧夹具下只能红在 `Assert.Equal(["released"], order)`；闸门版下
  `Assert.Empty(proc.Exits)` 先看到 `[1]`（M3 是在 `Report` 里同步 `Exit(1)`，时序上没有余地）
  ⇒ 落点前移到这句，`order` 那一句在同一轮里**不会被执行**（断言当场终止）。
- **M5（不等释放、超时被绕过）**：三条（`ExitsWithoutWaitingWhenAReleaseHookNeverSettles` 的耗时
  ＋ 两条闸门用例同样先红在 `Assert.Empty`）。

⚠️ **闸门顺手带出的两条新判据目前还没有对应的变异**：`Assert.Equal(["released"], order)` 与
"开闸到退出的耗时上限"在现有 15 条里都只能陪着别人红。下一轮补 **M16**：把
`var running = RunReleaseAsync(release);` 换成 `var running = Task.Delay(ReleaseTimeoutMs);`
（**释放钩子从不被调用、只等满超时**）——那时 `order` 为空、耗时也超界，两条新判据各有一次单独命中。
先记在这里，不当成"已验证"。

⚠️ 另一条只有"手验"才知道的事：`Assert.Empty(proc.Exits)` 在**永不完成**的夹具下是绿的
（`ExitsWithoutWaitingWhenAReleaseHookNeverSettles` 到现在还过），所以三条"等释放"用例里只有两条
需要改；第三条（`ReportsOnlyTheFirstFailureAndKeepsHandlingLaterOnesDuringTheRelease`）也吃
`Task.Yield`，但它没有在触发之后立刻断言退出，因此既没红、也不需要改。

### 六、教训

1. **"10 次 10 红"既不是竞态的证据，也不是确定性的证据。** 分清这两者只能靠时刻与线程：这一次
   是 `ITestOutputHelper` ＋ `Interlocked` 序号把"谁在什么时刻、在哪个线程上"钉出来的。
2. **判据里的"还没"必须有个确定的落地点。** "还在飞"这种前提只能由**夹具**提供（闸门），不能由
   一个"大概要过一会儿"的 `await Task.Yield()` 提供——后者在时间上是 0.7 ms，比它要守的那段代码
   短一个数量级。
3. **升级工具链之前，先问"这条判据赌的是什么"。** 这次的红与 .NET 11 的语义无关（`Task.Yield`、
   `Task.WhenAny` 的行为都没变），变的是那 9 ms 与 0.7 ms 的比例——而判据从一开始就建立在这个
   比例上。**把时序运气写进判据，等于给未来埋一次"升级就红"。**

## §189 `Dsh.Llm.Tests` 的挂住：并行与串行都会挂在半路（未查明，只记实测）

### 一、现象

第 63 次报数里 `Dsh.Llm.Tests` 在批量串行里跑满 **901 秒**、报 **70**（基线 96）、且写着
`失败: 0`。按老办法单跑——**这次单跑也回不来**：连续 7 次尝试分别报 57 / 67 / 70 / 74 / 78 /
83 / 87 / 92 条后不再退出（`timeout` 掐掉，`exit=124`）。**这个家族以前是"批量怪数、单跑就好"，
这一轮起不成立了。**

### 二、拿到的实测

- **关并行也不是稳定绿**：`./Dsh.Llm.Tests.exe -parallel none` 四次里两次
  `Total: 96, Failed: 0`（0.5 秒）、两次挂住；`-maxThreads 4` 两次都挂。
- **96 条用例本身是对的**：能跑通的那两次都是 `Total: 96, Errors: 0, Failed: 0, Skipped: 0`。
- **`--blame-hang --blame-hang-timeout 45s` 点到三条"当时正在跑"的用例**：
  `CallConfigResolutionTests.PreparedStream_ShouldDispatchThroughTheCapturedGeneration`、
  `AdapterStreamTests.Stream_WhenTheRouteDoesNotSupportToolUpdates_ShouldDropDeveloperMessages`、
  `RegistrationTests.AdaptersUpdated_WhenAListenerRejectsAsynchronously_ShouldBeContained`。
  三条**各自单跑都过**（各 1 条、几百毫秒）。
- **二分到一个必然复现的组合**：`ModelInfoTests` ＋ `RegistrationTests` 两个类**并行必挂**
  （连开三次三次都挂）；而 `EndToEndStreamTests` ＋ `ModelInfoTests`、`EndToEndStreamTests` ＋
  `RegistrationTests` 都过；`CallConfigResolutionTests` ＋ `AdapterStreamTests` ＋
  `RegistrationTests` 三类的 58 条也过。两个类各自单跑同样过。
- **夹具有一处 sync-over-async**：`LlmFixture.Dispose()` 是
  `Context.Fiber.DisposeAsync().GetAwaiter().GetResult()`，它的注释写着"清理全是同步的 Disposer，
  所以不会死锁"。插桩实测：**38 次 Dispose 里有 28 次 `DisposeAsync()` 返回时还没完成**——
  "清理全是同步的"这个前提至少不总成立。

### 三、试过但**没有**解决的改法（已还原）

把阻塞等待挪到另一条线程上（`Task.Run(() => pending.AsTask()).GetAwaiter().GetResult()`）：
那一对从"3/3 挂"变成"2/3 过"，但**整套并行仍然 3/3 挂** ⇒ 不是根因，改动已还原
（不留一个自称修好、实际没修的改动）。

### 四、结论与影响

**根因未查明**。能确定的只有：一棵全新的 `Context`、单线程、同一条用例，单独跑得过、与另一条
用例同进程跑就挂——说明挂的不在"某个函数算错了"，而在"某处等的东西没人来"。

**这一格怎么记**：按能跑通的那次记 **96 / 0**，同时在验收账里明写"**这一格不是稳定绿**"
（第 63 次起）。下一次不要再用"二分到用例"这种手段往下推——已经二分到了两条各自都能过的用例，
再往下没有信息量；该拿**托管栈**（`dotnet-dump` / `dotnet-stack` 看那个 hang dump 里线程都堵在
哪一行），或者先把 `LlmFixture.Dispose` 改成 `IAsyncDisposable` ＋ `await using` 再复测。

## §190 B3.7：把"需要用联合表达"的地方改写成 C# 15 的 `union`（改 3 处、不换 31 处、判据 +3）

**用户指令**（2026-10-31，附语言参考 `csharp-15#union-types`）：*"对照现有代码仓库中 需要用联合表达 的代码
都重构成用 c# 15 支持的联合"*。这一片的工作量**不在改代码，在判定**：本仓有 34 个抽象类型，
真正"需要用联合表达"的只有 3 个，其余 31 个各有不能换的理由，而**这些理由必须能被下一个人复核**。

### 一、先立判定标准（否则这条指令会退化成"见 `switch` 就换"）

判据本体就是文档那句：*"如果只用接口或抽象类来分组类型进行模式匹配，联合会给你穷尽检查"*。
反过来三条排除，**每一条都在本仓有活体**：

1. **序列化载体**（落盘 / 过线 / 有 wire 契约）。联合是值类型、事例不是子类，JSON 层的类型分派
   （`SessionEventJson` / `ScalarJson` / `StreamJson`）全部要重写，收益为负。`SessionEvent`
   （**269 处引用 / 65 个文件**）、`SessionJsonValue`、`DeepSeekWireBlock` 属这一族。
2. **插件扩展点**。联合是**封闭集**，改了就没有"插件加一种"。`ContentBlock` / `StreamChunk` /
   `FinishReason` / `MessageSource` / `MessageSourceForm` / `ProjectionUnit` / `AgentEventPayload`
   的注释里明写着 merge-extensible（"插件加一个 provider 特有原因"）。
3. **有共享成员 / 有身份语义 / 有行为**。`RetryOutcome` 的单例是为了 `Assert.Same` 与引用比较
   （注释里写着）；`ResolvedRetryPolicy` / `RetryPolicyConfig` / `LlmRetryEventData` 带共享字段；
   `MutableRecord` / `Node` / `Effect` 有行为。

还有一条是这一轮**实测**出来的，写不进直觉里（见第四节）：**跨 `object?` 边界的协议值**。

### 二、普查：34 个抽象类型 → 改 3 个

改的三个，共同点是"**事例集封闭、无成员、无共享行为、不跨程序集、不落盘，唯一用途就是分组后按形态分派**"：

| 类型 | 位置 | 事例 |
|---|---|---|
| `DshParseResult` | `src/Dsh.Cmdline/DshArgs.cs:25` | `Invocation` / `Exit`（2） |
| `DshInvocation` | `src/Dsh.Cmdline/DshInvocation.cs:25` | `ProfileBoot` / `ConfigDump` / `ConfigSchemaDump` / `PluginForward`（4） |
| `SurfacePlan`（internal） | `src/Dsh.Session/SurfaceFold.cs:147` | `Append` / `Replace` / `Project`（3） |

不换的 31 个按上一节三族分完，余下两个单列：`PreStepDecision`（跨 `object?` 边界，实测否掉）、
`TurnEndReason` / `AgentCancelCause`（**有真判据在守"集合要开放"**——`StorageContractTests` 里
`AdoptsAMergeExtendedTurnEndReasonOutsideTheClosedBuiltInSet` 与它的替身 `PluginTurnEnd : TurnEndReason`；
改成联合那条用例**连编译都过不去**，而那正是"扩展点没了"的证据）。

### 三、三处改写，以及两处**被迫**改的判据

事例类型仍嵌在同一名字下（`DshParseResult.Invocation` 这些名字一个没变），
`new DshParseResult.Exit(code)` 靠**隐式联合转换**照旧成立，`switch` 里的 `case DshInvocation.ProfileBoot boot:`
也照旧——联合的模式匹配测的是 `Value`，不是实例类型。

被迫改的是判据，而且两处都不是风格问题：

1. **`Assert.IsType<DshParseResult.Exit>(result)` 必须读 `result.Value`。** 联合是值类型，装箱之后
   类型恒为 `DshParseResult` ⇒ 直接 IsType 报的是
   `Expected: typeof(DshParseResult+Exit) / Actual: typeof(DshParseResult)`，**一次红 442 条**，
   而红的原因和"哪一支"毫无关系。改读 `Value` 之后那条"必须是这一支"的严格性一点没减。
2. **`switch` 表达式里的 `_ =>` 必须写成 `null =>`。** 丢弃臂会让"以后新增一支"**不再报警**；
   而联合的 `default` 值是"没有内容"，`null` 臂恰好就是那个要显式处理的情形。这一改在
   `ArgsOracleTests.ModeOf` / `ProfileOf` / `FromDefaultProfileOf` 三处各留一条注释。

`DshInvocation` 里还顺手把 `_ => null` 拆明白了：`PluginForward` 显式一支，因为它是唯一不带
`fromDefaultProfile` 的形态——原来那个 `_` 把它和别人糊在一起。

### 四、两次实测：一次否掉一个类型，一次否掉一条判据

**① `PreStepDecision` 不能用联合（实测）。** 它只有两个事例、没有成员，看着是最合格的候选。
改成联合之后：

```
System.InvalidCastException : Unable to cast object of type 'Dsh.AgentLoop.EnterPreStep' to type 'Dsh.AgentLoop.PreStepDecision'.
   at Dsh.AgentLoop.AgentEvents.SettleAsync[T](Object value) in ...\AgentEvents.cs:line 296
```

原因是**这套 API 的协议值是 `object?`**：前步监听器的返回值类型是 `object?`（`SettleAsync<T>` 要同时认
`Task<T>`、`Task<object>` 与直接值三种形状），而 `case T direct` 是**类型测试**不是转换——
**事例不是子类，装箱的事例过不了 `is T`**，随后 `(T)(await boxed)` 直接炸。
要让它工作只有两条路：每个监听器手写一次显式转换（等于在扩展点上埋一个静默陷阱），
或者在 `SettleAsync` 里加反射（本仓反射只许出现在允许列表里）。**两条都比"2 个事例的穷尽性"贵** ⇒ 回滚。
这一条同时解释了判定标准里那条"跨 `object?` 边界的协议值不能换"是怎么来的——**跑出来的，不是想出来的**。

**② "假联合"编不出来（CS9385）。** 想给"三件齐"那条判据做变异：手写一个只贴 `[Union]` 的 `struct`。
结果 BUILD-FAILED：

```
error CS9385: 联合类型必须至少包含一个联合创建成员。
```

也就是说**编译器自己**就要求创建成员（以及随之而来的 `Value`），所以"缺一件的联合"到不了运行期。
这条如实记进判据注释：**那条判据弄不红，不计入覆盖账**——与 `GuardInventoryTests` 里那条
"任何单一变异都弄不红"的先例同族。

### 五、新护栏：`UnionScanner` ＋ `UnionShapeTests`（+3 条，架构工程 27 → 30）

判据住在 `test/Dsh.Architecture.Tests`，**读元数据不读源码文本**（`UnionScanner.cs` 173 行：
`PEReader` → `MetadataReader` → ①类型上的 `[System.Runtime.CompilerServices.Union]`、②实现的
`System.Runtime.CompilerServices.IUnion`、③名为 `Value` 的属性）。文本匹配在这一格会两个方向都错：
`JsonSchemaGuard.cs` 的注释里就有好几处 `union` 这个词，而一个声明可能跨行写。

三条判据**两面都钉**，缺一面就剩一种绿：

1. `TheDiscriminatedSetsThatShouldBeUnionsAreUnions`——该是联合的清单**恰好**是那四个
   （含 §187 已有的 `SchemaWalkTask`）。只钉这一面的话，有人把第十个类型也改成联合，没有任何判据会问一句"凭什么"。
2. `EveryUnionCarriesTheRuntimeMarkers`——三件齐。**这条弄不红**（第四节②），注释里写明。
3. `TheTypesThatMustStayAbstractRecordsAreNotUnions`——**14 个"明确不许"的类型**一个都不是联合，
   每条在注释里带着理由。它在两个方向上都干活：有人翻案时红；同时它是扫描器的**负对照**
   （正对照只证明"看得见联合"，这一句证明"不会把抽象记录误认成联合"）。

变异三条：**M1**（`DshParseResult` 改回抽象记录）红，诊断把"实测 / 钉住"两行并排列出来；
**M3**（把真联合塞进禁用名单）红，报出名字；**M2**（假联合）BUILD-FAILED `CS9385`。

### 六、第 64 次报数：5,132 / 5,127 / 0 / 5（38 个测试工程）

37 个工程**逐位与第 63 次一致**，唯一的差异就是本片的 `Dsh.Architecture.Tests` 27 → **30**。
两条独立验算走出同一个数：实测逐项相加 `5,096 ＋ 31（Boot.Host 沿用基线）= 5,127`，
基线合计 `5,124 ＋ 3 = 5,127`。

这一轮有两件与代码无关、但值得记的事：

**① `Dsh.Boot.Host.Tests` 一格没拿到，先做了对照再下结论。** 它报 **20 / 11**（都带
`TestPipelineException`、进程不退出），`-parallel none` 直接跑 exe 停在 `Starting:` 之前。
在本仓，"某个工程报了个怪数"有两种可能，而**猜哪一种都是错的**：于是把本轮四个文件回滚到 HEAD
再跑两次——**同样挂（6 / 22）** ⇒ 与本次改动无关 ⇒ 这一格沿用基线 31，并在验收账里写明"本轮未测"。

**② `-parallel none` 是这一轮确认的处置手法。** `Dsh.Loader.Tests`（`dotnet test` 两次 74 / 76、
进程不退出、报残缺汇总）、`Dsh.Scope.Tests`（21 / 14）、`Dsh.Llm.Tests` 三个，在串行跑测试 exe 时
**一次拿到基线且 `exit=0`**（78 / 22 / 96）。§189 里"二分到两条各自都能过的用例，再往下没有信息量"
这句可以往下挪一格：**先试串行，串行还挂才值得拿托管栈**。但串行不是万能的——`Boot.Host` 串行同样挂。

**③ `timeout` 会把我自己掐了。** 脚本内 `timeout 900` 把我这一侧的调用拖过工具上限，跑到
`Loader` / `Llm` 那两段时 shell 直接 SIGTERM、日志 0 行。改成"逐项目 ＋ `timeout 75` 硬上限 ＋
只认汇总行"，先跑完能跑的，挂住的最后单独用 `-parallel none` 收——这与 §63/64 记的
"掐断的批量跑会留孤儿 testhost"是同一族问题的两半。

### 七、这一片的教训

1. **`git checkout -- <file>` 吃掉了未提交的改动。** 做 `PreStepDecision` 的变异实验时用它回滚，
   把同一文件里**本片刚改的 union 一起还原了**——白改一遍，重贴。**回滚实验一律先 `cp` 副本，
   不动 `git`。**（这与 §183 记的"被 SIGTERM 打断的轮次把脏源码拍进 pristine"同族：都是拿版本控制当备份。）
2. **联合的三条硬规矩**（都已写进类型注释）：`Assert.IsType` 要读 `Value`；`_ =>` 要写成 `null =>`；
   值类型意味着 `default` 的 `Value` 是 `null`，每个 `switch` **表达式**都要有 `null` 臂。
3. **"编译器能拦的，判据就弄不红"**——不是判据设计得不好，是这一格不需要判据。
   如实写进注释比假装它是一条有牙齿的护栏更有用。
4. **判定比改写贵。** 本片真正的产出不是那 3 个 `union`，而是 `C272` 里那 31 条"为什么不换"——
   没有它，下一个人会在同一个地方重来一遍，而且很可能换错一个（`PreStepDecision` 就是最像的那个）。


## §191 B3.6b：`json-schema.ts` 的值校验半边（判据 +18，变异 27 条 26 红）

§187 把 `json-schema.ts` 切成了两半：**守卫**回答"这棵 schema 能不能用"，**值校验**回答"这个值
符不符合那棵 schema"。前半在 B3.6a 落下（13 个 `it`），这一片收后半
（`describe('validateJsonSchemaValue')`，**12 个 `it`**）。落成 `src/Dsh.Tools/JsonSchemaValueValidation.cs`
（622 行）＋ 判据 `test/Dsh.Tools.Tests/JsonSchemaValueValidationTests.cs`（561 行 / 18 条）。

### 一、为什么接这一半，而不是回头去啃 `agent-loop` 的 `create` 族

上一片收尾时留了两条路：开 `create` 族的接缝，或按"整块等"切 `tools`。`create` 族（`prepare` /
`createAgent` / `setupAndPublish` / `initializeAgent` / `resume` / `resumeWith`，上游 497–929）
**每一句都要一个真的 `ReactLoopAgent`、一个真的会话写句柄、一个真的注册表公告**——
那三样本仓都还没有，于是"接缝"只能切成"给未来的代理写一堆假接口"，判据全是自证。

`json-schema.ts` 的后半不一样：输入是一棵**已经断言过**的 schema ＋ 一个任意 CLR 值，输出是
一串带路径的违规文案。**它是一个纯函数**，判据不依赖任何子系统，而 `Dsh.Tools` 已经在前半
建好了 `JsonSchemaNode` 那层壳与一批谓词。同一个包里"判据自立"的那一半先吃完，是 §186 定的切法。

### 二、三条翻译决定（都不是风格问题）

**① 帧不是 `union`——这是对 §190 判定标准的一次"反向使用"。** 值校验的走法是上游那张
`ValueFrame` 栈：同一帧先处于 `Start`（读关键字）、再处于 `Children`（跑孩子），两种相位
**共享**同一份聚合状态（已收的违规、已匹配的分支数、还没跑的孩子）。而异常处理要求
"往上找到最近一个会接的帧"——那是一个**按栈同形扫描**的动作。把帧拆成三种类型再联合，
相位切换就得搬状态，异常扫描还得对每一支各写一遍。缺的**不是判别集，是一个可变记录**
（`ValueFrame` ＋ `FramePhase` / `FrameKind` 两个 enum）。`UnionShapeTests` 的禁用名单不需要动：
新增的不是联合。

**② `catches` 的判据是"这一层没有认不出的 `type`"，不是"这一层是容器"。** 上游写的是
`!(nodeType !== undefined && !SCHEMA_TYPES.includes(nodeType))`。它挡的是这样一件事：
一个**伪造的**节点（`{ type: 'tuple' }`，`JsonSchemaNode.FromRaw` 那条故意不设防的通道）
抛出的"走不到的分支"**不许**被值校验的 `catch` 咽成一条"这个值不是无损 JSON"——
那会把"本仓的 bug"降级成"调用方给的值不合法"，而上游的 `assertNever` 兜底判据正是为了让
前者响亮地抛。两条变异分别打两边：M20（`catches` 恒真）红在伪造那条，M19（恒假）红在
"会抛的容器"那条。

**③ 文案里的值走 `JSON.stringify`，于是 `Dsh.Tools` 多了一条 `Dsh.Cosmokit` 引用。**
`must be one of ["a","b"]` 与 `must be 1e+21` 都是判据：字符串要 `JSON.stringify` 的转义集合
（`JsText.Quote` 已经在 `Dsh.Ai` 里），数字要 ECMA-262 的 `Number::toString`（`JsNumbers.Format`
在 `Dsh.Cosmokit` 里，`Dsh.Ai` 零依赖所以拿不到）。**不复制第三份**是 `C268` 那条账的直接后果
——同一个渲染写两遍，某天就会分成两种 `1e+21`。渲染器本身是显式栈：伪造的节点可以把任意深
的容器塞进 `enum`。

### 三、判据：18 条（对上游 12 个 `it`）

| 上游 `it` | 本仓判据 | 处置 |
|---|---|---|
| validates scalar, array, object, and null roots | `ValidatesScalarArrayObjectAndNullRoots` | 1:1（7 个根） |
| rejects wrong scalar types and lossy numbers | `RejectsWrongScalarTypesAndLossyNumbers` | 1:1（含 `NaN` 与 `-0.0`） |
| enforces scalar enum and const together | `EnforcesScalarEnumAndConstTogether` | 1:1（`const` 在 `enum` 之后判） |
| validates object requiredness, nested values, and raw open defaults | `ValidatesObjectRequirednessNestedValuesAndRawOpenDefaults` | 1:1（5 条，顺序也钉） |
| treats present undefined as missing when required, then rejects other lossy objects | `TreatsAPresentNullAsMissingWhenRequiredThenAcceptsItOnAnOpenObject` | **前半变宽、后半反向**（`C273`），另补一条把"lossless 对象"闸门留住 |
| returns a violation instead of throwing for a container with a hostile getter | `ReturnsAViolationInsteadOfThrowingForAContainerWithAHostileGetter` | 1:1（夹具改成"读某个键就抛"的字典；抛在**下标器**上，因为上游炸在 `frame.value[key]`） |
| validates dense arrays per index and rejects lossy arrays | `ValidatesDenseArraysPerIndexAndRejectsLossyArrays` | 4 行留 4 行，"稀疏"换成"元素装不进 JSON"（本仓数组天然稠密，`C270`） |
| validates exact-one oneOf semantics, including overlap | `ValidatesExactOneOfSemanticsIncludingOverlap` | 1:1（`matched 0` / `matched 2` 两句都钉） |
| validates deeply nested exact-one unions without using the JS call stack | `ValidatesDeeplyNestedExactOneUnionsWithoutUsingTheCallStack` | 1:1，深度同为 5,000 |
| an unconstrained schema accepts only lossless JSON values | `AnUnconstrainedSchemaAcceptsOnlyLosslessJsonValues` | 6 接受 ＋ 5 拒绝；`undefined` 一项消失（`C273`），`Map` 换成 `Dictionary<string,string>` |
| uses own properties for requiredness, recursion, and closed-object checks | `UsesOwnPropertiesForRequirednessRecursionAndClosedObjectChecks` | 1:1（`toString` / `constructor`），原型继承换成"说不在、读得出"的字典 |
| keeps assertNever as a forged-schema backstop | `KeepsUnreachableVariantAsAForgedSchemaBackstop` | 1:1，且**钉整句 ＋ `Code`**（`C274`） |

自有 6 条：`LabelsTheImplicitRootAsArguments`（空串是"匿名根"哨兵 ⇒ `arguments`，而**路径里不换**）、
`OmitsTheLeadingDotForPropertiesAtAnImplicitRoot`（隐式根下不加前导点，只影响第一段）、
`ComparesScalarLiteralsAcrossNumericBoxes`（`enum: [1]` 与 `1.0` 是同一个数）、
`RendersEnumAndConstWithJsonStringifyText`（`["a"]` 与 `1e+21`）、
`AcceptsEveryListImplementationAsAnArray`（值类型数组也是数组，反方向：只实现 `IEnumerable` 的不是）、
`ReportsRequiredViolationsThenChildrenThenUndeclaredProperties`（三段顺序）。

**后两条自有的来历值得记**：写变异时才发现的空档。`{type:'object'}` 收尾那句"must be a lossless
JSON object"在上游由 `{ x: undefined }` 触发，而本仓把那条用例反向了（`null` 是合法 JSON）⇒
**那句话一度没有任何判据**（M10 会绿）。三段顺序同理：上游每条对象用例只触发一段，没有一条
同时触发三段（M7 会绿）。两条都是"判据名字里那件事没人管"的老毛病，靠变异扫描抓出来。

### 四、变异：27 条，26 红 / 1 绿 / 0 编译失败

`porting/scripts/mutate_json_schema_values.py`。M1 oneOf 下限；M2 不报命中数；M3 required 不判 null；
M4 缺项路径不用 `PropertyPath`；M5 诊断路径不回落到 `arguments`；M6 多余属性不报；M7 多余属性插到最前；
M8 `additionalProperties` 反向；M9/M10 两句"对象"文案互换；M11 `const` 不判；M12/M13 相等退回 `Equals`；
M14 负零放行；M15 `number` 两句话合并；M16 `integer` 不要求整数；M17 数组不点下标；M18 无约束不判无损；
M19 `catches` 恒假；M20 `catches` 恒真；M21 伪造类型不抛；M22 数字不用 `Number::toString`；
M23 字符串不带引号；M24 属性路径总加点；M25 数组只认 `List<object?>`；M26 oneOf 把"有违规"也算命中；
M27 `SafelyIsLossless` 不接异常。

- **M21 第一版 BUILD-FAILED（`CS8070`）**：把 `throw` 换成 `Finish([])` 之后，`default:` 是最后一个
  标签、后面没有 `break`，编译器不让控制流离开 switch。**变异自己得能编译**——这是这一族第三次
  （§185 `CS1524`、§187 `CS9385`）⇒ 改成 `Finish([]); break;`，红在伪造那条。
- **M27 是故意留的绿**：`SafelyIsLossless` 自己 `try` 一次、外面那圈帧的 `catch` 再兜一次，
  拆任一道都产出**同一句**违规（同一个路径、同一个文案）⇒ 绿。这不是"判据没牙齿"，是同一后果
  的两个实现位置；本仓看不到"谁接住的"，所以没有判据能分开打掉它们。**如实记账，不当覆盖算。**
- **M14 / M25 会红到 §187 的判据**（`RequiresTypeCorrectScalarEnumAndConstValues` /
  `RecognisesTheJsonAlphabetThroughTheThreeShapeGuards`）：它们打的是**共享谓词**
  （`IsJsonNumber` / `TryReadArray`）。这正是"一处实现、两侧消费"的代价，也是它的证据。

**刻意不写的两条**：① 5,000 层那条没有对应变异——把显式帧改成递归等于重写走法，而递归的失败
形态是**测试宿主整个消失**（.NET 栈溢出不可捕获），只能靠代码结构守；② `switch (typeName)`
少一支不是联合、没有 `CS8509`，它的红点是 M21。

### 五、第 65 次报数：5,150 / 5,145 / 0 / 5（38 个测试工程）

37 个工程与第 64 次**逐位一致**，唯一差异是本片的 `Dsh.Tools.Tests` 17 → **35**（+18）。
两条独立验算同数：实测逐项 `5,114 ＋ 31（Boot.Host 沿用基线）= 5,145`；基线 `5,127 ＋ 18 = 5,145`。

这一轮报数本身出了一件值得记的事：

**① "被 `timeout` 掐断但已经吐出汇总行"也算残缺汇总。** `Dsh.Cordis.Tests` 跑了 **77 秒**，
日志里有一行漂亮的 `已通过! … 通过: 54`——而收集脚本的 `timeout 75` 已经返回 124，只是
**汇总行先写进了文件**，脚本按"有汇总行就算数"把它收了进来（基线 55，差 1 条）。串行跑测试
exe 一次拿回 **55 / 40 秒 / exit=0**。⇒ 判据应该是"耗时该小于上限"，不是"有没有汇总行"。

**② 串行不是"一次就成"，是"这一种跑法能成"。** `Dsh.Llm.Tests` 批量报 55；串行第一次
**150 秒挂住、无汇总行**，第二次 **96 / 0.5 秒 / exit=0**。§189 那句"先试串行"要再补一格：
同一个 exe 连跑两次是常规动作。

**③ 沙箱重试会把同一批追加两遍。** 中途一次命令被沙箱拦下后重跑，`LOG` 里因此出现两遍
15–28 号工程（且**两遍的 Llm 数不同**：43 / 55，都是残缺汇总）。合计一口气多出 1,400 多条，
"逐位比条数"当场发现 ⇒ **去重要按序号取最后一次**，否则"合计对不上"会指向错误的方向。

### 六、这一片的教训

1. **"这个期望值是哪个函数产的"再记一次。** `{type:'boolean', const:true}` 校验 `false` 时，
   文案里是**声明的那个值**（`must be true`）而不是传进来的那个——我第一版按直觉写了 `must be false`，
   一条判据当场红。上游没有这条用例（它的 `const` 都是字符串）。
2. **判据名字里那件事可能真没人管。** 那两句"lossless 对象"与三段顺序都是写变异时才发现的空档；
   如果只按上游 12 个 `it` 抄一遍就收工，覆盖率看起来一样，牙齿少两颗。
3. **"同一后果两道闸门"要如实记绿。** M27 绿不是失败，是这一层有两个实现位置；把它写成"已覆盖"
   才是失败。
4. **切法比进度重要。** 这一片的价值不在那 622 行，而在"为什么帧不是联合"那段注释——它是 §190
   判定标准的**反面用例**，下一个人读到 `union` 三个字时才不会顺手把状态机也换掉。

## §192 B3.6c：`schema.ts` 的编译层（判据 +12，变异 28 条 26 红 / 1 挂住 / 1 预期编译失败）

`schema.ts`（632 行）在 §186 的切法里被分成四块：①类型面（1–175，`ValueSchemaSpec` 九个接口
＋ `InferValue` / `InferArgs` 那族推理）；②**编译器**（177–475：词表、`authorError`、
`copyAnnotations`、`assertAuthorKeys`、三个判别集、`runSchemaCompiler`、两个入口）；③
`ToolArgsError` ＋ `validateArgs`（460–480）；④`DefineToolOptions` / `defineTool`（482–632）。
这一片收 ②③，落成 `src/Dsh.Tools/AuthorSchema.cs`（721 行）＋ 判据
`test/Dsh.Tools.Tests/AuthorSchemaTests.cs`（493 行 / **12 条**）；④ 与 `index.ts` 一起
「整块等」——`defineTool` 的每一句要 `ToolDefinition` / `ContentBlock` / `ToolCallView` /
`ToolExecution`，那四样都在还没落的文件里。

### 一、切点：编译层是"纯翻译"，判定留给守卫

上游的编译层**不判**"`enum` 的值类型对不对""`const` 在不在 `enum` 里""`oneOf` 至少两支"——
这三条都留给 `assertSupportedJsonSchema`。本片照这个分工办，理由不是洁癖：值校验也吃原始
schema（PTC 生成器直接构造一棵，不经过作者面），编译层若顺手判一遍，同一个约束就会有两份
判据，而某天只会有一处被改。于是 `CompileValueSpec` / `CompileParameterSpec` 的最后一步就是
`JsonSchemaGuard.AssertSupportedJsonSchema(...)` —— 编译层把"作者写的东西"翻成"一棵原始树"，
守卫再判这棵树上不上得了台面。

### 二、三条翻译决定（都不是风格问题）

**① 三个判别集写成 C# 15 的 `union`。** `NodeDestination`（4 支：root / property / item /
one-of）、`PropertyMapDestination`（2 支）、`CompileTask`（5 支：value / property-map /
property / property-map-tail / leave）都是「一个值属于封闭的一组事例」：没有共享成员、没有身份
语义、不落盘、不跨 `object?` 协议边界，`switch` 只在本文件内分派。落成联合之后"上游多一种
`kind`、本仓漏一个分支"变成 `CS8509`。`UnionShapeTests.UnionsToday` 4 → **7**，
`MustNotBeUnions` 不动。
**这与 §191 的值校验帧恰好互补**：那里的帧是"一台状态机的一步"（同一帧先 `Start` 后
`Children`，两相位共享聚合状态，异常扫描要求所有帧同形），所以它是可变记录。同一张判据的两面：
**"一个值属于封闭的一组事例" ⇒ 联合；"一台状态机的一步" ⇒ 可变记录。**

**② 槽里装的是原始树，不是句柄。** 上游 `CompileRoot<JsonSchemaNode>` 的 `JsonSchemaNode`
就是那棵树本身；本仓的 `JsonSchemaNode` 是断言之后的**具名句柄**（`JsonSchemaNode.cs` 的类
注释写着"它不是校验结果，也不复制任何东西"）。若把句柄塞进槽里，树里就会藏一层包装，而
`AssertSupportedJsonSchema` 收到的必须是**原始容器**（它按 `IReadOnlyDictionary<string, object?>`
判形状）。于是 `CompileHolder<Dictionary<string, object?>>` 装原始树，句柄只在出口包一次。

**③ 编译器是显式栈，且 `seen` 是"当前路径"而不是"全局已见"。** 上游用任务栈是为了 5,000 层
嵌套的 `oneOf` 不爆调用栈（.NET 的栈溢出**不可捕获**，症状是测试宿主整个消失）；由于是同一张
栈，它顺带给出两条容易被实现丢掉的语义：**进一层加一个、出那一层摘掉**（兄弟复用同一个子
schema 是合法的），以及**尾任务排在所有属性之后**（`required` 一定在 `properties` 之后装）。
两条各有一条判据：`SharesARepeatedSubSchemaWithoutReportingItAsCircular`、
`CollectsRequiredNamesInDeclarationOrderAndOmitsTheKeywordWhenEmpty`。

### 三、判据：12 条（对上游 10 个 `it`）

| 上游 `it` | 本仓判据 | 处置 |
|---|---|---|
| compiles every value root and the author-only json node | `CompilesEveryValueRootAndTheAuthorOnlyJsonNode` | 1:1（9 个根；`json` → 空 schema 是关键一格） |
| keeps the implicit parameter root open while preserving explicit object openness | `KeepsTheImplicitParameterRootOpenWhilePreservingExplicitObjectOpenness` | 1:1 ＋ 补一句"根**不**声明 `additionalProperties`" |
| rejects runtime-forged author forms rather than compiling them lossily | `RejectsRuntimeForgedAuthorFormsRatherThanCompilingThemLossily` | 14 → 13 ＋ 1 条反向正对照（`C277`）；**且逐条钉住"恰好那一条"违规** |
| rejects cyclic author schemas | `RejectsCyclicAuthorSchemas` | 1:1（两句整句，不是 `Contains("circular")`） |
| compiles deeply nested author unions without using the JS call stack | `CompilesDeeplyNestedAuthorUnionsWithoutUsingTheCallStack` | 1:1，深度同为 5,000 |
| preserves a property literally named `__proto__` as schema data | `KeepsAPropertyLiterallyNamedProtoAsSchemaData` | **天然成立、补判据钉住**（`C276`） |
| infers scalar literals…（类型级） | — | 不成立（`C275`） |
| bounds inference…（类型级） | — | 不成立（`C275`） |
| infers required and optional parameter keys（类型级） | — | 不成立（`C275`） |
| makes invalid author forms compile-time errors（类型级） | — | 不成立（`C275`） |

自有 6 条：`CopiesTheFourAnnotationKeysVerbatim`（四个注解键、`default: null` 在场即拷）、
`RejectsEveryKeyOutsideTheDeclaredVocabulary`（词表按形态收窄，8 条拒绝 ＋ 正对照）、
`CollectsRequiredNamesInDeclarationOrder…`（**声明序**不是字典序；全可选时**没有** `required`
键）、`SharesARepeatedSubSchema…`、`ValidateArgsLabelsTheImplicitRootAsAnAnonymousRoot`（空 path
是匿名根哨兵）、`BuildsToolArgsErrorWithTheJoinedViolations`（`"; "` 拼接 ＋ `INVALID_ARGS`
＋ `Name`）。

**比上游多钉的一格**：上游对 14 种伪造形式只判 `toThrow(JsonSchemaError)`——只要抛了就过，
哪怕抛的是**另一条**规则。作者面与子集面的措辞本来就不同（`… is not supported by the value
schema DSL` vs `… must be explicitly true or false`），于是"拒绝的理由"也能成为判据，本仓逐条钉住。

### 四、变异：28 条，26 红 / 1 挂住 / 1 预期编译失败 / 0 绿

`porting/scripts/mutate_author_schema.py`（一条通道 `Dsh.Tools.Tests`，只动
`AuthorSchema.cs`）。M1 词表不检查；M2 `required` 不判 true-or-absent；M3 `required` 不收集；
M4 尾任务恒写 `required`；M5 尾任务不装到对象节点；M6 `leave` 不摘 `seen`；M7/M8 两个方向的
循环检测恒通过；M9/M10 注解只拷一个 / `null` 不拷；M11 `additionalProperties` 判定反向；
M12 不写进节点；M13 `items` 不编译；M14 `oneOf` 不挂分支表；M15 `oneOf` 分支允许 `required`；
M16 去掉 `type`／`oneOf` 互斥；M17/M18 `enum`／`const` 不落地；M19 `json` 把 `type` 也写进输出；
M20 分支表不预铺 `null`；M21 收集序反向；M22 参数根不装 `required`；M23 `ValidateArgs` 传
`"value"`；M24/M25 `ToolArgsError` 的拼接与失败码；M26 属性路径不带键名；M27 property 只挡
`null`；M28 union 多一支。

- **M20 是本片最值钱的一条**：C# 的 `List` **按下标赋值不会增长**（JS 的数组会），上游那句
  `target[index] = node` 在空数组上合法，照抄到这里是 `ArgumentOutOfRangeException`——判据当场
  一次性红了 3 条。改成"先按分支数铺满 `null`"之后才绿。这是 BCL 与 JS 差异清单的**新一类**：
  前面记的是"默认值／两种表示／它改写你给的字／正则锚点"，这一条是**同一写法两种语义**。
- **M8 的判定是 TIMEOUT 不是红。** 去掉值节点的环形检测之后编译层**不再终止**
  （`{type:'array', items: self}` 一轮一轮往栈上压任务），`RejectsCyclicAuthorSchemas` 永远
  等不到结果。判据的价值不只在"能红"，也在"红不了就挂住"——挂住与绿在这份账里是两件事。
- **M11 第一版是"形状不对"的变异**：只去掉 `!input.TryGetValue(...)` 的那个 `!`，`||` 于是
  变成"有键就抛"，红在 6 条**合法**对象用例上、期望的那一条一条都没中（`expected-hit=[]`）。
  改成 `&&`（"缺键才放行"）之后才红在伪造那条。**`expected-hit` 是判据**：红了一堆无关判据
  不等于打中了目标。
- **M28 是预期 BUILD-FAILED**：往 `PropertyMapDestination` 的联合里加一支而 `switch` 没有
  对应臂 ⇒ 编译错误。它证明的正是"漏一支在联合上是编译错误"（抽象记录层次上只是一次静默
  跳过），同族先例是 §187 的 `CS9385`。**这一格不计入红账。**
- **M15 有一条判据是写变异时才补的**：上游伪造清单里没有"`oneOf` 分支带 `required`"这一条，
  于是 `AllowRequired: false` 那个参数**没有任何判据看着它** ⇒ 补进词表判据之后才红。
  "判据名字里那件事可能没人管"的第 N 次复现。

刻意不写：5,000 层那条没有对应变异（改成递归＝重写走法，失败形态是宿主消失）；
`switch (rawType)` 少一支不是联合、没有 `CS8509`，它的落点是 `default:` 兜底那句。

### 五、第 66 次报数：5,162 / 5,157 / 0 / 5（38 个测试工程）

条数只动一个工程：`Dsh.Tools.Tests` 35 → **47**（+12）。两条独立验算同数：
实测逐项 `5,062 ＋ 31（Boot.Host 沿用基线）＋ 96（Llm 沿用基线）－ 86 － 6` 与
基线 `5,145 ＋ 12 = 5,157` 都指向 **5,157**。

这一轮撞上了三次同一个家族的三种形态：

**① "被 `timeout` 掐断但汇总行先写进文件"又来了，这回抓它的是耗时。** 分批脚本给每个工程
`timeout 100`（§189 记的：脚本内 `timeout 900` 会把工具调用一起拖死），于是：
`Dsh.Boot.Host.Tests` **101 秒报 6**（基线 31）、`Dsh.Cordis.Tests` **101 秒报 54**（基线 55）、
`Dsh.Llm.Tests` **101 秒报 86**（基线 96）。三条都写着"通过"、都带漂亮的汇总行——
**判据只能是"耗时该小于上限"**，不是"有没有汇总行"。

**② 同一个 exe，`dotnet test` 挂住而直接跑不挂。** `Dsh.Cordis.Tests` 直接跑 exe
**2.2 秒 / 55 / exit=0**，而 `dotnet test` 那次跑满 100 秒只报 54。同一批里它还出现过一次
**4 秒 / 55**（沙箱重试把 13–18 号追加了两遍，两遍的数不同）——**这不再是"某个工程慢"，而是
`dotnet test` 的收尾会挂。**

**③ `Dsh.Llm.Tests` 这一轮三次都挂住**（直接跑 exe 3 次都停在 `Starting:`，200 秒）。
§189／§191 记的是"串行第一次挂、第二次成"，这一轮不是：**同一个 exe 连跑三次没成**。
所以它的 96 仍然**沿用基线**。`Dsh.Boot.Host.Tests` 同理（第 64、65、66 三次都没测到，
第 64 次做过"回滚到 HEAD 再跑"的对照）。两个工程沿用基线是**有判据的**，不是图省事：
两个 csproj 的 `ProjectReference` 里都**没有** `Dsh.Tools`（也没有 `Dsh.Cosmokit`），本片改动的
两个工程到不了它们。

⚠️ 这一轮还复现了 §191 记的"重跑追加两遍"：13–18 号那批被沙箱拦下后重试，日志里因此有两份，
**两遍的 Cordis 数还不同**（4 秒 55 / 101 秒 54）⇒ 去重按序号取最后一次，再拿基线表逐位对撞。
合计一次会多出 370 条，正是"逐位比条数"当场发现的。

### 六、这一片的教训

1. **"照抄上游写法"要按 BCL 的语义读一遍。** `List` 不是 JS 数组（按下标赋值不增长）、
   `Dictionary` 不是 JS 对象（没有原型链 ⇒ `__proto__` 那条威胁**自动不存在**，但仍值得留一条
   判据钉住"当前容器"）。同一份上游代码，一处在 C# 会炸（M20），一处天然就更安全（`C276`）。
2. **变异自己也得是"那件事"的变异。** M11 第一版红 6 条、期望 0 中——那不是"判据有牙齿"，
   是"变异打歪了"。`expected-hit=[]` 要当红灯看。
3. **"红不了"有两种**：判据没牙齿（要补判据），或者失败形态是挂住（要如实记 TIMEOUT）。
   M8 是后者；把它写成"已覆盖"才是错。
4. **切法的价值还是大于行数。** 这一片真正的产出是那两段注释——"三个判别集为什么是联合"
   与"槽里为什么装原始树"，它们是 §190／§191 那张判据的第三、第四个落点。

## §193 B3.6d：`ts-types.ts` 的 TypeScript SDK 投影（判据 +17，变异 29 条 28 红 / 1 预期编译失败）

`ts-types.ts`（334 行）是 PTC 模式的代码生成：把注册的工具 schema 投影成模型编程所依据的那份
TypeScript SDK 文本（`tools:sdk` 提示词段）。上游模块头注把这一层的关系说得最直——`schemas()`
（原生 function calling）与本模块（生成的 `declare const tools` API）是**同一份存储的两种投影**：
"这个工具的参数长什么样"只有一处定义，两种投放方式各自把它渲染成自己那一侧要的形式。
这一片落成 `src/Dsh.Tools/TsTypes.cs` ＋ 判据 `test/Dsh.Tools.Tests/TsTypesTests.cs`（**17 条**）。

上游 `tests/ts-types.spec.ts` **13 个 `it`** 全部 1:1 落地。这一片没有一条"按不成立处置"的用例：
它是纯投影，判据不依赖本仓任何其它子系统（依赖面只有 `ToolSchema` / `assertSupportedJsonSchema` /
`JsonSchemaNode`），所以上一个文件里"四条纯类型级没有对应物"那种事在这里一条也不会有。

### 一、三条翻译决定

**① 文档树里的 `string | TypeDocument` 是联合；渲染帧不是——同一张判据的两面第一次同处一文件。**

`DocumentPart`（2 支）落成 `union`：一段类型文本要么是**字面量**、要么是**嵌套文档**，展平函数
必须逐支处理，多一支就是 `CS8509`。而 `SchemaRenderFrame` 是**一台状态机的一步**：同一帧先处于
`FramePhase.Start`、再处于 `Children`，两相位共享同一份聚合状态（排好的孩子、跑到第几个、已收到
的孩子文档、对象的属性清单）。改成三种帧类型的联合就得在相位切换时搬状态，而搬错一格的表现是
"少了一个属性"或"缩进多两层"——都是绿着的错。这与 §191 的 `ValueFrame` 同族、与 §192 的三个
`NodeDestination` 恰好相反。`UnionShapeTests.UnionsToday` 7 → **8**。

**② 键名判定用逐字符扫描，不用正则**（`C278`）。上游是 `/^[A-Za-z_$][A-Za-z0-9_$]*$/`；照抄到
.NET 会中一个隐蔽的招：**.NET 的 `$` 还匹配末尾换行之前的位置**（JS 的不），于是 `"glob\n"` 会被
判成合法标识符、裸写成一个跨行的键——产出非法 TS，症状是模型侧一句看不懂的语法错。写成扫描之后
这一格在结构上不存在，顺带也不必在 AOT 下解释正则。

**③ 排序必须稳定**（`C280`）。上游 `[...schemas].sort(…)` 在 V8 里稳定（ES2019 起规范要求），
于是"同名不同 schema"的两条按**入参顺序**渲染；本仓用 `OrderBy` 而不是 `List<T>.Sort`——后者
是不稳定排序，而它在 **≤16 个元素**时走插入排序、**恰好**不显形。这正是"夹具的默认规模把问题
绕过"的那一族。

一处**顺手做掉的去重**：`const` / `enum` 的标量渲染收进 `JsonSchemaGuard.RenderJsonScalar`。
值校验的违规文案（§191）与这一层的类型字面量问的是同一个问题（"一个 JSON 标量写成什么文本"），
各写一份就会在某个下午分成"`1e-5` 还是 `0.00001`"两种答案。数字经 `double`，于是 `long` 超出
2^53 时静默丢低位——那不是本仓退步，是**上游没有这个值**（登记在 `C278`）。

### 二、判据 17 条 = 上游 13 个 `it` 1:1 ＋ 4 条自有

| # | 上游 `it` | 本仓判据 |
|---:|---|---|
| 1 | maps every unified schema construct | 21 行表格逐行照抄（含 `const` 压过 `enum`、联合做数组元素加括号） |
| 2 | renders objects with required/optional keys, nested shapes, and per-property docs | 1:1，且**走作者面编译**（`CompileParameterSpec`）——判的是"`required: true` 与 `description` 一路活到生成的接口里" |
| 3 | is total: unsupported or hostile constructs degrade to unknown, never throw | 1:1，并把"**没抛**"与"返回 `unknown`"分开判（两个正对照） |
| 4 | escapes a comment-closer inside a description | 1:1，夹具里放**两处** `*/` ⇒ 顺带钉住"替换是全局的" |
| 5 | renders deeply nested unions without using the JavaScript call stack | 1:1，5,000 层；长度那一句是"真的走完全部层数"的唯一证据 |
| 6 | declares every tool in lexicographic order with quoted keys | 1:1（见下面那条补强的判据） |
| 7 | lists the program before its description | 1:1 |
| 8 | keeps generated bindings inside a run_code program | 1:1（含那句逐字的 `run_code({…})`） |
| 9 | keeps REPL output syntax distinct from function bodies | 1:1 |
| 10 | only shows a bash example accepted by the declared binding | 1:1（6 条拒绝 ＋ 1 条正对照） |
| 11 | uses a returned result in function-body mode | 1:1 |
| 12 | is deterministic: byte-identical regardless of input order | **只留前半句**（见下） |
| 13 | renders an empty declaration for an empty tool set | 1:1，另判"不许留空行" |

**⚠️ 上游第 12 条的后半句在本仓是哑的。** 它写的是 `renderToolsSdk([bash, bash])` 连调两次比相等
——同一份输入走同一段代码，除非它读时钟，否则恒等。本仓把那一格换成**有牙齿**的形式：
`KeepsEqualNamesInArgumentOrderBecauseTheSortIsStable` 用 **20 条**同名不同描述的工具，判
"描述出现的先后"而不是"有没有出现"（两种排序下集合相同，只有顺序不同）。这一格也是本片唯一
**赌算法**的变异（M13），实测见第四节。

四条自有：

- `RendersKeysBareOnlyWhenTheyAreRealIdentifiers` —— 10 条键名（`bash` / `_private` / `$element` /
  `a1` / `9lives` / `""` / `a b` / `my-mcp.tool` / `中文` / **`glob\n`**），**正反对成对**：
  既判"该引号的引号了"，也判"裸写形态（真的换行）不在输出里"。
- `KeepsEqualNamesInArgumentOrderBecauseTheSortIsStable` —— 20 条同名（> 16）。
- `CollapsesADescriptionToOneLineBeforeEscapingTheCommentCloser` —— 折叠**真的**发生、首尾空白
  **真的**没了、逃逸在折叠**之后**（顺序反了会让 `*/` 被拆成两段而漏掉）。上游只钉了逃逸那一半。
- `DegradesOneUnsupportedToolInsteadOfThrowingTheWholeSection` —— 一个工具的参数落在子集之外时
  只有它退化成 `unknown`，其余照常渲染。**它钉的是 `.Raw` 必须取**：把断言的句柄直接喂给
  `JsonSchemaToTs`，会让**每个**工具的参数静默变成 `unknown`（全绿，而模型拿到的 SDK 里一个
  参数都没有）。

### 三、变异 29 条：28 红 / 1 预期编译失败 / 0 绿 / 0 挂住

一条通道（`Dsh.Tools.Tests`），只动 `TsTypes.cs`。逐条红了之后**从 pristine 还原并重建**，
还原后 **64 / 0**。

- **M29 是"预期编译失败"，不是事故**：往 `DocumentPart` 的联合里加一支（`FrameKind`）而两处
  `switch` 表达式没有对应臂 ⇒ **`CS8509` ×2**（`TypeDocumentFrom` 与 `FlattenTypeDocument`）。
  它证明的正是 §190／§193 想要的东西：**漏一支在联合上是编译错误**（抽象记录层次上只是一次
  静默跳过）。同族先例：§187 的 `CS9385`（手写假联合编不出来）、§192 的 M28。
- **M13 是本片唯一"赌算法"的变异**，而它这次赢了：`OrderBy` → `List.Sort` 在 20 条同名工具上
  **当场红在 `KeepsEqualNamesInArgumentOrder…`**（内省排序在 n > 16 时走分治、分区步不稳定）。
  ⚠️ 但"20 条一定翻车"仍然是对实现细节的假设，不是语言保证——如实写在脚本头注里，不把它当成
  "稳定性已被语言保证"的证据。
- 故意不写两条（都写在脚本头注）：深度 5,000 那条没有对应变异（改成递归的失败形态是**测试宿主
  整个消失**）；入口那个 `catch (Exception)` 没有对应变异（改成只接 `JsonSchemaError` 在正常
  输入下结论不变，是哑变异——它的价值由判据 3 的两个正对照承担）。

### 四、第 67 次报数：5,174 / 5 / 0（5,179），38 个测试工程

**条数只动一个工程**：`Dsh.Tools.Tests` 47 → **64**（**+17**），其余 37 个工程**逐位一致**；
`5,157 ＋ 17 ＝ 5,174`。两条独立验算同数（实测逐项相加 5,174；基线 `5,157 ＋ 17 = 5,174`）。

⚠️ **这一轮四个工程撞上"挂住/被掐断"的家族，处置各不相同，都不是"信汇总行"**：

| 工程 | `dotnet test`（75 秒硬上限） | 直接跑 exe | 采信 |
|---|---|---|---|
| `Dsh.Boot.Host.Tests` | **75 秒**，报 13（第一遍 76 秒报 22） | **75 秒、无汇总行** | 基线 **31** |
| `Dsh.Llm.Tests` | **76 秒**，报 84 | 101 / 60 / 56 秒三次全停在 `Starting:` | 基线 **96** |
| `Dsh.Cli.Tests` | **75 秒**，报 16 | **5 秒 / 70 / exit=0** | 实测 **70** |
| `Dsh.Loader.Tests` | **76 秒**，报 64 | **1 秒 / 78 / exit=0** | 实测 **78** |

**判据仍旧是"耗时该小于上限"**，不是"有没有汇总行"——上面四个全都**写了汇总行**，四行里有两行
是残缺的。两处沿用基线**有判据**：`Dsh.Boot.Host.Tests` 与 `Dsh.Llm.Tests` 的 csproj（及其传递
依赖 `Dsh.Llm` / `Dsh.Boot.Host` / `Dsh.Boot.AppBoot`）**都不引用** `Dsh.Tools` 或 `Dsh.Cosmokit`。

⚠️ **同一批被追加了两遍**：日志里 10–17 号出现了两次（两遍的 `Boot.Host` 分别是 22 / 13、
`Cli` 分别是 70 / 16）。这与 §192 记的"沙箱重试把同一批追加两遍"同族——**去重按序号取最后一次
再逐位对撞**，否则合计一次多出几百条，而"合计对不上"会指向错误的方向。

### 五、四条教训

**① "判据名字里那件事"复发的第三例，而且它当场绿着。** `DeclaresEvery…` 当时对参数面只有一句
`text.IndexOf("bash: {") > 0`，可是**bash 的输出本身就是对象** ⇒ `ToolOutputMap` 里也有 `bash: {`
这两个词。于是 M15（参数渲染不取 `.Raw`，每个参数退化成 `unknown`）在这条断言下**看不见**，
落到的是 `Degrades…`（单独判参数面）与 `Collapses…`（属性上的 JSDoc 没了）。处置是**补判据**
而不是改期望：加一条只可能由 `ToolArgsMap` 产出的整行断言 ＋ 一条 `DoesNotContain("  bash: unknown;")`。
**同一个字面量出现在两处输出里时，"判它出现了"是双闸门。**

**② 预期写宽写窄各一次，实测按命中回填。** M2 原以为会红 `RendersObjects…`——那份夹具的对象
**全是开放的**，加后缀的变化看不见；M7 原以为会红 `Collapses…`——它判的是 JSDoc 的**内容**不是
缩进；M4／M6／M23 反过来写窄了。**`expected-hit` 与实跑 `failed=` 对不上时，先问"是不是这条
判据根本读不到那一层"，再问"是不是变异打歪了"。**

**③ 三处判据是"判据自己写错"，不是实现错。** 两条（`MapsEvery…` 的 21 行表、`Bash()` 夹具）都
红在**作者面不等于原始 JSON Schema**：作者面的对象节点里 `required` 是**属性级布尔**
（`("required", true)`），写成原始那一层的名字数组会被作者面词表拒掉
（`schema.required is not supported by the value schema DSL`）。第三处是注释闭合符：夹具里
`packages/*/tool-*/` 有**两处** `*/`，期望值只逃了后一处。三处都按"上游那句话到底读的是哪一层"
改夹具/期望，没有改实现。

**④ 一处"看起来该红却没红"最终被解释清楚了，靠的是把兜底找出来。** M15 第一轮 not-in-DECLARE
的原因不是判据没牙齿，而是**同一个字面量在另一份输出里也有**。这条与 §184 的"删多了红一堆无关"
是同一枚硬币的另一面：**红的集合要能逐条解释，绿的也要。**

## §194 B3.6e：`py-types.ts` 的 Python SDK 投影（判据 +56，变异 35 条 33 红 / 1 绿 / 1 预期编译失败）

`py-types.ts`（**817 行**）是 PTC 模式在 Python 那一侧的同一件事：把注册的工具 schema 投影成
模型编程所依据的那份 Python SDK 文本。它有两个导出——`jsonSchemaToPy`（单个 schema → 一个 Python
类型注解，全函数、失败退化 `Any`）与 `renderToolsSdkPy`（整段 SDK：`import` 行、
`class …TypedDict` 声明、`async def` 方法、`tools[...]` 下标访问），同 §193 的 `ts-types.ts`
是**同一份存储的两种投影**。上游 `tests/py-types.spec.ts` **1,170 行 / 53 个 `it`**
（`describe('jsonSchemaToPy')` 5 个 ＋ `describe('renderToolsSdkPy')` 48 个）**全部 1:1 落地**，
没有一条"按不成立处置"。

落成 `src/Dsh.Tools/PyTypes.cs`（**1,069 行**）＋ 三张自带的表（见第二节）＋
判据 `PyTypesTests.cs`（**1,523 行 / 54 条**）、`NfkcTests.cs`（**8 条**）、`JsCaseTests.cs`（**5 条**）。

### 一、这一片真正花时间的地方不是渲染，是"Python 到底接受什么名字"

53 条 `it` 里**有 12 条**只问一件事：某个字段名/工具名到底能不能裸写。上游为此写了三层谓词
（`isBareIdentifier` 的 XID 判定、`isLegalAttribute` 的改名改编与 `__debug__` 判定、软关键字放行），
它们全都建立在 **JavaScript 引擎自带的 Unicode 数据库**上。本仓在 B3.6e 的前两片先补了这一层：

- `XidTables.g.cs` ＋ `XidProperties`（**22 条判据**）——`XID_Start` / `XID_Continue` 两张生成表
  与二分查询。**为什么不问 BCL**：.NET 没有 XID 谓词，`char.IsLetter` 与 `Rune.GetUnicodeCategory`
  都不是 XID（`Other_ID_Start`／`Other_ID_Continue` 那一族在类别上分散），按类别拼出来的谓词
  会在 `·`（U+00B7）与 `U+2118` 这类字符上与引擎分岔——而这几格恰好是 C 系语言里最常见的"看起来
  像标点却是标识符字符"。
- `Nfkc.cs` ＋ `NfkcTables.g.cs`（**8 条判据**）与 `JsCase.cs` ＋ `JsCaseTables.g.cs`（**5 条判据**）
  ——第二节展开。

**三张表同一个姿态**：从**上游判据跑的那个引擎**（Node 22.22.2 / Unicode 17.0）逐码位枚举生成，
生成器入库（`porting/scripts/gen_xid_tables.mjs` / `gen_nfkc_tables.mjs` / `gen_case_tables.mjs`），
**表是产物、不是手写常量**。这与 §187 的 `JsText` 表、§142 的 SemVer 对照表是同一条纪律：
判据的期望值来自引擎，表也必须来自同一个引擎，否则"表和判据一起错"是双绿灯。

### 二、三条语言差异——每一条的表现都不是"报错"，而是"静默发出错的代码"

**① `InvariantGlobalization` 让 `string.Normalize` 变成空操作**（`C281`）。

本仓开着 `InvariantGlobalization`（`C015`／`C016` 的决定，为的是 ICU 版本不随宿主漂），代价是
**`string.Normalize(FormKC)` 把入参原样返回**。上游有三处读 NFKC：`isBareIdentifier` 的
"归一后不变"判据、`camelCase` 的拼接归一、`childClassName` 的接缝归一。照抄的后果实测如下：
`"\uFB01eld"`（连字 `ﬁ` 开头）被判成"NFKC 稳定"⇒ `ﬁeld: str` 当成合法 TypedDict 字段发出，
而 CPython 编译出来的是 `field`——**SDK 用一个 harness 从不接受的拼法公布了那个键**。
它不抛、不改长度、只在判定那一格放行，所以 53 条里那些"看起来无关"的用例（接缝归一、类名
join、折叠碰撞）才是唯一会红的地方。

自带表：3,728 个单码位映射压成 676 段 ＋ 1,237 个多码位展开 ＋ 693 个合成对（Hangul 走算术，
11,172 个音节不进表）。**已登记的缺口**：算法省掉 ccc 正规排序与阻断规则（.NET 在 invariant
模式下不提供 ccc，Node 也不暴露），于是"同一基字上多个组合记号且书写顺序不规范"这一类输入会与
引擎不同；两种结果都是合法标识符，`DoesNotReorderCombiningMarksWithinOneBase` 钉的是当前行为。

**② JS 的 `toUpperCase` 是全量映射，.NET 只有简单映射**（`C282`）。

`char.ToUpperInvariant('ﬁ')` 是 `ﬁ` 本身、`"ﬁnd".ToUpperInvariant()` 是 `ﬁND`，而 JS 给
`FI`／`FI`+`nd`。方向比上一格更容易搞错：全量映射**改变长度**，简单映射不会 ⇒ 照抄的差不是
"差一个字母"而是"差一个字符数"，于是上游 `ﬁnd` 的类名基 `FInd` 变成 `find`，而分配器从不产出
小写开头的名字。`JsCase.ToUpper` 只查表（1,171 个单字符映射压成 676 段 ＋ 102 个多字符展开），
**一次也不落回 BCL**。顺带闭合一条旧差异：`U+019B` 在 .NET 10 上映射为自身，.NET 11 的 ICU
已到 Unicode 16、这一格自动对齐；换成本表之后两类都不再依赖 BCL 的 Unicode 版本。

**③ 两处 Θ(depth²)：上游靠 V8 的 ConsString，C# 的插值/拼接当场物化**（`C283`）。

- `RenderType` 的联合拼接：10 万层的 `oneOf` 链上，每层一次 `string.Join` 就是每层一次全量拷贝。
  落成 **`union TypeText`（`LeafText` / `PrefixText` / `JoinText`）＋ 显式栈 `Materialize`**：
  先搭骨架、只在最后物化一次。`UnionShapeTests.UnionsToday` 8 → **9**——它与 `DocumentPart`
  同一张判据（"一个值属于封闭的一组事例"），多出的一支 `PrefixText` 是"一元前缀套子"，
  叶子的前缀恒空。
- 校验器的诊断路径：`$"{path}.oneOf[{index}]"` 在 V8 里是 ConsString（构造 O(1)、只在报违规时
  物化），C# 的插值当场拼 ⇒ 10 万层约 100 亿字符。落成私有 `SchemaPath` 父指针链，`Child` 只挂
  一段、`ToString` 才拼。**可观测行为逐字不变**，`JsonSchemaSubsetTests` 一条没改、全绿——那
  17 条断言违规文本与顺序的判据就是它的回归网。

⚠️ **这条差异的失败形态是"宿主消失"，不是"变红"**：本片实测 `Dsh.Tools.Tests` 从 3.8 秒变成
跑不完（被 SIGTERM）。所以"跑不完"要当红看，而且必须能解释到是哪一层——它现在是 3.86 秒。

### 三、判据 53 条 = 上游 53 个 `it` 1:1，另加 14 条自有（本片净增 56）

`PyTypesTests` 原 11 条 → **54 条**（**+43**），`NfkcTests` **8** ＋ `JsCaseTests` **5**（**+13**），
`Dsh.Tools.Tests` 97 → **153**（**+56**）。第 54 条是变异跑完之后**补出来**的（见第四节 M18）。

**为什么这 13 条不能省**：三张表都是"从渲染器反推会分不清是表错还是渲染错"的东西。与
`XidPropertiesTests` 同族——`NfkcTests` 判 `Apply` 本身（ASCII 快路径、孤立代理不被换成
`U+FFFD`、Hangul 算术合成、多码位展开、三张表升序），`JsCaseTests` 判 `ToUpper` 本身
（单字符表、多字符展开、代理项原样、`U+019B → U+A7DC` 这一格"表来自引擎"）。判据名一律写成
"表的哪一格"，不写"渲染成什么"。

⚠️ **三条上游用例的期望值必须抄字面量、不许按"应该"写**：`EscapesQuotesAndBackslashesInDescriptions`
那一格的期望里有 `"""` 包 `\\` 再包 `"""`（三引号三个、反斜杠两个），第一版我数成了四个引号。
改成构造写法 `new string('"', 3) + … + new string('\\', 2) + new string('"', 3)` 之后，
"数引号"这类手误在结构上不存在了。同族：`EmitsExactDigitsForABeyondSafeRangeIntegerLiteral`
（`BigInteger` 的十进制展开）、`PassesNelAndTheLineAndParagraphSeparatorsThroughRaw`（U+0085 /
U+2028 / U+2029 原样过去，CPython 不把它们当行终结符）。

### 四、变异 35 条：33 红 / 1 绿（不可观测）/ 1 预期编译失败 / 0 挂住

一片三条通道（`PyTypes.cs` / `Nfkc.cs` / `JsCase.cs`），判据跑同一个 exe。逐条红了之后**从
pristine 还原并重建**，还原后 **153 / 0**。片段校验 `--check` 先过一遍（35 条、0 问题）；
`expected-hit` 与实际 `failed=` 逐条对撞，**对不上的每一格都要有一个解释**。

| M | 变异 | 结果（红在哪条判据上） |
|---:|---|---|
| 1 | `camelCase` 重复拼接（本片那个真 bug 的还原） | 红 17 条 |
| 2 | 永不加 `Tool` 前缀 | 红 3 条 |
| 3 | 加前缀之后不再归一 | 红 1（`NormalizesTheSeam…`） |
| 4 | `IsBareIdentifier` 去掉 NFKC 稳定条件 | 红 2 |
| 5 | 首字符判据用 `XID_Continue` | 红 2 |
| 6 | 软关键字进 `Reserved` | 红 1 |
| 7 | 去掉"改名改编"判据 | 红 1 |
| 8 | `Reserved` 去掉 `__debug__` | 红 1 |
| 9 | 方法形态去掉"下划线开头"判据 | 红 1 |
| 10 | `Pad` 一级两个空格 | 红 19 条 |
| 11 | `IsClosed` 放宽成"读出来不是 `true`" | **绿（不可观测，见下）** |
| 12 | 封闭空对象退化成任意 dict | 红 2 |
| 13 | 开放空对象也声明成 TypedDict | 红 6 |
| 14 | `MaxListNesting` 180 → 200 | 红 2 |
| 15 | `MaxClassNameBase` 120 → 4000（等于不封顶） | 红 4（含 4,000 层那条） |
| 16 | 截断时不丢落单的代理半 | 红 1 |
| 17 | `childClassName` 不归一 | 红 2 |
| 18 | 碰撞扫描不跳过已占用的序号（`while` → `if`） | 第一轮绿 ⇒ **补判据后红 1** |
| 19 | `oneOf` 分支名不带序号 | 红 2 |
| 20 | `const` 不渲染 | 红 5 |
| 21 | 大整数不走 `BigInteger` | 红 1 |
| 22 | 字符串字面量不走 `JsText.Quote` | 第一版 **BUILD-FAILED** ⇒ 修好替换串后红 1 |
| 23 | docstring 不做反斜杠/引号转义 | 红 3 |
| 24 | 不转义控制字符 | 红 1 |
| 25 | 不转义孤立代理 | 红 1 |
| 26 | `IsEcmaWhitespace` 换成 `char.IsWhiteSpace` | 红 1 |
| 27 | docstring 放到签名之前 | 红 1 |
| 28 | 恒补 `pass` | 红 1 |
| 29 | 排序整段去掉 | 红 2 |
| 30 | `typing` 行恒列全部符号 | 红 3 |
| 31 | 联合分隔符不带空格 | 红 6 |
| 32 | `Nfkc` 不看多码位展开表 | 红 3 |
| 33 | `Nfkc` 去掉 Hangul 的 L＋V 合成 | 红 3 |
| 34 | `JsCase` 不看多字符展开表 | 红 2 |
| 35 | `TypeText` 联合多一支 | **BUILD-FAILED（预期）**：`CS8509` |

**M18 第一轮绿着——判据名字对，判据够不着。** 上游那条
`skips an already-taken counter suffix when a sibling object occupies it` 的夹具只占掉**一个**
后缀（`phase` / `phase2` / `Phase`），而 `while` 跳一格与 `if` 只跳一格在**恰好一次碰撞**下给出
同一个名字。补的判据 `CountsPastSeveralTakenSuffixesInsteadOfSkippingOne` 让三个兄弟占掉
`…Phase` / `…Phase2` / `…Phase3`，第四次分配必须从 2 数到 **4**；写成 `if` 会**发出两个同名类**
——后一个覆盖前一个，模型看到的字段表少一半。这与 §189 的"夹具的默认规模把问题绕过"是同一族，
只是这次的默认规模藏在**上游的夹具**里，不是本仓的。

**M11 绿，而且本仓不可观测——理由是硬的，不是"没测"。** `value is false` 与 `value is not true`
只在 `additionalProperties` 取 `null`／数字／对象形时给出不同结论，而受支持子集守卫**要求它
必须是布尔**（`JsonSchemaGuard`：`is not bool` ⇒ 违规），生产路径上能进 `IsClosed` 的节点都已经
断言过。两侧都不可达 ⇒ **不当覆盖算**，与 §191 的 M27（同一后果两道闸门）同族。

**M22 第一版是"变异自己编不过"的第三次复发。** 替换串写成了 `$"\"{text}\","`（少了收尾引号），
报 `CS1039 字符串未终止`——**变异也得能编译**，与 §185 的 `CS1524`、§192 的 `M21 CS8070` 同族；
而且两次都是"引号/反斜杠的层数"这类手误。修好后只红了 `LeansOnJsonStringify…`（1 条），
`expected-hit` 里的 `QuotesAToolNameThroughTheSameJsonStringify…` **没红**——因为工具名那条走的
是另一处调用点（`renderToolsSdkPy` 里那句 `JsText.Quote(schema.Name)`），M22 只改了 `PyScalar`
那一处。**预期写宽了**，与 §193 的 M2 / M7 同族，按实测回填而不是改判据。

**M15 那格是这一轮最值得记的"红对了"。** 改之前我最不确定它会不会真红：`MaxClassNameBase`
120 → 4000 在 4,000 层的单字段链上意味着每层名字长一个字段、所有名字之和 Θ(depth²)——赌的其实是
"4,000 层足够让 Θ(n²) 显形"，那是对**规模**的假设，不是语言保证。实测红了 **4 条**——4,000 层的
`CapsClassNameLengthSoADeepSingleFieldChainStaysLinear`、6 万层的
`NamesADeepOneOfObjectChainInLinearTime`、`CapsTheClassNameForAToolWhoseNameExceedsTheBaseLimit`
与 `DropsASurrogateHalf…`——但这仍然是"当前夹具规模下会红"，不是"永不会绿"。

### 五、第 68 次报数：5,265 / 5 / 0（5,270），38 个测试工程

**条数只动一个工程**：`Dsh.Tools.Tests` 97 → **153**（**+56**），其余 37 个工程**逐位一致**；
两条独立验算同数（实测逐行相加 5,265；基线 `5,209 ＋ 56 = 5,265`）。

⚠️ **那个挂住的家族这一轮四位同时撞上限（90 / 91 秒、无汇总行），其中三位单独重跑拿回真值**：

| 工程 | 批量 | 单独跑 exe | 采信 |
|---|---|---|---|
| `Dsh.Cordis.Tests` | 91 秒、无汇总行 | **0.42 秒 / 55 / exit=0** | 实测 55 |
| `Dsh.Scope.Tests` | 91 秒、无汇总行 | **0.24 秒 / 22 / exit=0** | 实测 22 |
| `Dsh.Llm.Tests` | 91 秒、无汇总行 | **0.295 秒 / 96 / exit=0** | 实测 96 |
| `Dsh.Boot.Host.Tests` | 90 秒、无汇总行 | 80 秒仍无汇总行 | 基线 31 |

**`Dsh.Llm.Tests` 是这一族里第一个从"连跑三次都不成"翻回 0.3 秒全绿的**——所以"它在不在那份
名单上"从来不是判据，**"单独重跑对不对得上"才是**。`Dsh.Boot.Host.Tests` 沿用基线**有判据**：
该 csproj 与传递依赖都不引 `Dsh.Tools`。

⚠️ **`Dsh.Architecture.Tests` 这一轮真红了一条，而它红得对**：`UnionShapeTests` 报"实测比钉住的
多一个 `Dsh.Tools.PyTypes+TypeText`"——落了第九个联合却忘了改钉住的那份清单。这条护栏（§190 立的）
就是想逼出这一次显式决定：补进清单 ＋ 写一行理由（3 支，多出的 `PrefixText` 是一元前缀套子，
叶子的前缀恒空），随后 **32 / 0**。**护栏第一次真的咬到人，而且咬的是自己人。**

### 六、六条教训

**① "判据名字里那件事"这一族第四次复发，而这次它藏在上游的夹具里。** M18 的判据名写着
"跳过已被占用的后缀"，可它的夹具只造出**一次**碰撞 ⇒ `while` 与 `if` 同结果。三次的处置都一样：
**补判据**（不是改期望），而且补的那条要能把"连续"这件事判出来。

**② "绿"要分两种，判据是"能不能指出不可达的那条路"。** M11 绿，但能说清"两个谓词只在守卫拒掉的
输入上分岔"；M27（§191）绿，但能说清"同一后果两道闸门"。说不清的绿一律当"没牙齿"处理。

**③ 变异自己得能编译——第三次因为引号层数翻车。** `$"\"{text}\","` 少一个收尾引号就是
`CS1039`。这类手误在论文里是笔误、在脚本里是"变异作废"，**只有 `--check` 与真编译能抓**。

**④ 一个 bug 只被"离它很远"的那条判据抓住，是判据集合的正常形态。** NFKC 合成对按**合成结果
序**发出、二分却按 (first, second) 找 ⇒ 症状是"某个组合记号不合"，而它唯一的症状落在
`NormalizesTheSeamTheToolPrefixCreates`（"加前缀之后要再归一一次"）上。**没有这条判据，表错和
渲染错无法区分**——这也是三张表各配自有判据的真正理由。

**⑤ "跑不完"要当红看，而且必须能解释到哪一层。** 校验器诊断路径的 Θ(depth²) 不改变任何输出
文本，只让 `Dsh.Tools.Tests` 从 3.8 秒变成跑不完（被 SIGTERM）。它不是优化：**上游靠 V8 的
ConsString，本仓必须显式做这件事**，否则每深一层就多一次全量拷贝。

**⑥ 被 `timeout` 打断会把源码留在变异态。** `finally` 不跑 ⇒ 源码停在 M22 的变异体上、锁文件
留着（下一次直接 `ANOTHER RUN IN PROGRESS`）。而 `git status` **帮不上忙**：本片的新文件都还是
未跟踪状态，`M` 只出现在改过的旧文件上。处置是删锁 ＋ 拿 pristine 逐文件 `diff -q` 对撞后覆盖，
**不要** `git checkout --`（本仓教训 17）。

## §195 B3.6f：`ptc-calls.ts` 的取消与结算（判据 +13，变异 16 条 15 红 / 1 绿）

`ptc-calls.ts` 只有 **64 行**，是 B3 里最小的一片；它守的东西也只有一句话：
**换了沙箱策略之后，新调用不许和它取消掉的那些前驱重叠。** 上游 `tests/ptc-calls.spec.ts`
**4 个 `it`** 全部 1:1 落地，落成 `src/Dsh.Tools/PtcCalls.cs`（226 行含注释）＋
`test/Dsh.Tools.Tests/PtcCallsTests.cs`（**8 条**：上游 4 ＋ 自有 4）。

这一片真正的工作量不在那 64 行，而在它的**两个前提**：取消原语（原本住在同为 L5 的
`Dsh.AgentLoop`）和 `sandbox/mode` 事件（L4 上多了一种事件类型、就要多承认四处登记）。
所以本片的判据散在三个工程里：`Dsh.Tools.Tests` **8**、`Dsh.AgentLoop.Tests` **+3**、
`Dsh.Session.Json.Tests` **+2**。

### 一、为什么"重叠"必须由一个注册表来挡：它在日志里看不出来

两个不同策略的调用同时落在文件系统上，**日志里完全正常**——两条 `tool/call` 各自成功、
各自的 `tool/result` 都对，只有某一次写盘的结果不对。所以这条不变量只能在**放行的那一刻**
守：一句"把 mode 改成只读"必须让在飞的那些调用停下来，而新调用要等到它们**连清理都做完**。

四处顺序各自有对应的红（变异 M2/M3/M5/M7/M8/M9 各打一处）：

1. **先等前驱、再读模式、再登记。** 反过来（先读模式再等）会让新调用带着**切换之前**的模式
   起跑，而 `call.mode` 唯一的用途就是"后面这次变更要不要取消我"。⚠️ 这个顺序**在返回值上
   看不出来**——上游那条判据返回的是当时现读的 `mode()`，两种写法同结果；抓它的是本仓自有的
   `ReadsTheModeAtAdmissionSoLaterChangesToThatValueDoNotCancel`（等待期间改到 X，准入之后
   再写一次 X：正确实现读到 X、同值不取消；读了旧值的会把自己取消）。
2. **结算写在 `finally` 里，不是"成功之后"。** 失败的调用不结算就会永远留在册上，于是下一次
   "等前驱"等的是一个早就结束的调用——症状是**永远不返回**。
3. **先摘条目、再 `done.SetResult()`。** 顺序对调会让被放行的等待者读到"它还在"。
4. **"等前驱"是 `for (;;)` 而不是一次 `await`。** 每轮醒来重扫一遍，直到没有"已取消但未结算"
   的为止。

⚠️ **本仓的第二轮复查不可达，这是结论而不是"大概"。** 任何调用只有在"没有已取消未结算的
前驱"时才被放进来，而一次 `sandbox/mode` 会把这一会话下**所有模式不同的**在飞调用一起取消；
能被"同模式"留下的一批必然与那次改模式无关 ⇒ **"已取消集合"一旦非空就等于整个集合**，
等待期间不可能出现"快照里没有"的条目。所以那句循环写的是这条不变量本身，**别为它编判据**——
上游 §194 的 M18 就是"判据名对、够不着"。真正有牙齿的是自有的
`WaitsForEveryCanceledPredecessorNotJustTheFirst`：一次事件取消**两个**，继任者要等两个。

另外三处不是照抄、而是 C# 逼出来的：

- **`Call` 是 class 不是 record。** 它按**身份**进集合、也按身份被摘。写成 record 会拿到值相等，
  两次同模式的调用就"相等"了，`Remove` 会摘错那一个（§179 记过同族的坑）。
- **`OnSessionEvent` 先拍快照再中止。** 上游直接遍历那个 `Set`（Node 单线程、回调排微任务）；
  本仓的 `AbortController.Abort` **同步**跑挂在令牌上的回调，被中止的一侧可能就在回调里把
  条目摘掉 ⇒ 边遍历边改抛 `Collection was modified`。拍一份数组是唯一能保命的写法，
  且不改变可观测行为（决策用的仍是"当时在册的那些"）。
- **`global: true` 的订阅**照抄上游：注册表面向**所有会话**的 `sandbox/mode`。这条在本仓
  **不可观测**（判据里两个会话共用一个 `Context`），如实记在变异 M10 那一格。

### 二、取消原语上移到 L1：一次真实的依赖方向决定

`PtcCalls` 落在 L5 的 `Dsh.Tools`，而它需要的一切取消语义（原因存在信号上、`abort(reason)`、
`throwIfAborted`、两路合成）原本住在 `Dsh.AgentLoop` ——**同为 L5**。于是只有两条路：造一条
L5→L5 的横向边，或者复制一份。两条都不能要（横向边在分层图里没有位置；复制是"同一概念两种
表示"的教科书案例）。`AbortSignal.cs` 整体搬到 L1 `Dsh.Infra`，两个 L5 工程各引一条**向下**的边。

搬的同时补了两格（都登记了差异号）：

| 新格 | 上游 | 本仓 | 差异 |
|---|---|---|---|
| `ThrowIfAborted()` | 抛 `reason` 原值（可以是字符串） | 是 `Exception` 就**原样抛那个实例**，不是就包一层 | `C284` |
| `Any(a, b)` | `AbortSignal.any([...])`，丢弃即可（规范对源是**弱**引用） | 返回 `AbortSignalLink`（`readonly struct` ＋ `IDisposable`），调用方 `using` | `C285` |

`C285` 的理由不是洁癖：`CancellationToken.Register(Action)` 是**强**引用，源活得比合成信号久时
每次合成都会在源上留一个永不摘下的回调——一次会话里几千次工具调用就是几千个回调，而
**没有任何行为差异**能让判据看出来。

判据 **+3**（`AbortRacesTests` 10 → 13）：`Same` 判实例（不是比 message——上游那条
`rejects.toThrow('caller canceled')` **包一层照样绿**）、包装分支真的抛、合成信号三件事
（已中止的一侧直接传过来 / 任一侧中止就中止（**两侧各判一次**，防"只注册一侧"）/ 释放之后
不再跟随）。

⚠️ **一条"删不掉"的分支**：`Any` 里"已经中止的一侧立刻传过去"删了结果相同——`Register` 在
已取消的令牌上会**同步**回调。它是性能细节，所以没有对应变异；理由写进实现，不造假变异。

### 三、`sandbox/mode` 三层打通：一种事件类型要承认四处

上游这个事件早就存在（`Dsh.Session.Format.V0ToV1` 的键表、`V3ToV4` 的扩展身份、
`KnownSessionEventTypes.All` 的 62 个里都有 `sandbox/mode`），但本仓一直没有**它的载荷类型**。
本片补齐：

1. **词表（L4）**：`SandboxMode` **枚举**，不是 `union`——判据沿用 `programFormat` 那一条
   （"一个开关只可能取三个值"不是判别集，没有载荷、没有事例类型）。落盘拼法只写一遍
   （`ToWire` / `TryParse`），解析**严格**：认不出就抛，不落回默认值（落回只会把"日志里有第四种
   模式"静默改写成"它是只读"，重放出来的会话看起来完全正常）。
2. **事件**：`SandboxModeEvent(SandboxMode Mode, bool IsDelegation)`。`IsDelegation` 是布尔而不是
   三值枚举，因为上游的 `source?: 'delegation'` 只有**一个**合法值 ⇒ 它只有"在"与"不在"两态。
3. **编解码**：写一侧按"在不在场"写 `source`；读一侧认不出的 `mode` / `source` 各抛一次。
4. **两本清单**：`EventLossless` 从七种变八种；`SessionEventSnapshot.ImmutableSurfaceTypes`
   加一格（一个枚举加一个布尔，没有可共享的容器）。

⚠️ **第 4 条漏了会当场红，而不是静默。** `Dsh.Session.Tests` 的守卫
`EveryEventTypeIsEitherDetachedOrExplicitlyDeclaredImmutable` 反射枚举全部具体事件类型，
要求每一个都在"有脱钩规则"或"已声明没有可变面"两张表之一。本片第一次跑它就红了，点了
`SandboxModeEvent` 的名——**这条护栏第二次真的咬到人**（第一次是 §194 的 `UnionShapeTests`）。

### 四、判据 8 条（上游 4 ＋ 自有 4）＋ 另外两个工程的 5 条

| # | 判据 | 来源 | 钉的是什么 |
|---|---|---|---|
| 1 | `CommitsPolicyImmediatelyCancelsExistingCallsAndWaitsForCleanupBeforeReadingTheMode` | 上游 it 1 | 同模式不取消、别的会话不算、新调用读到**等完之后**的模式 |
| 2 | `ReleasesFailedCallsAndAllowsSamePolicyCallsToOverlap` | 上游 it 2 | 失败要释放；同模式可以重叠在飞 |
| 3 | `HonorsCancellationWhileWaitingForACanceledPredecessor` | 上游 it 3 | 等前驱期间调用方取消 ⇒ 抛**那条 message**，且一次都不进 |
| 4 | `UnloadsTheRegistryOnlyAfterCallsStopAndRefusesLateAdmission` | 上游 it 4 | 中止真的到了在飞调用；置位之后迟到的调用也拒 |
| 5 | `WaitsForEveryCanceledPredecessorNotJustTheFirst` | 自有 | 一次事件取消两个，继任者等**全部**（杀 `WhenAny`） |
| 6 | `ReleasesACanceledCallThatFailsSoSuccessorsAreNotBlockedForever` | 自有 | 被取消的调用**失败**时也要结算（上游那条失败调用没被取消，杀不到结算） |
| 7 | `ForwardsCallerCancellationIntoTheSignalHandedToTheCall` | 自有 | 交出去的是两路合成，原因取**先到**的那一个（`Same` 实例） |
| 8 | `ReadsTheModeAtAdmissionSoLaterChangesToThatValueDoNotCancel` | 自有 | 模式是**准入那一刻**读的（顺序写反的唯一可观测症状） |

第 6、7 条是这一片最值得记的：**它们各自补上了上游判据的一个盲区。**
上游 `releases failed calls` 的失败调用**没有被取消**，于是它根本不在"已取消未结算"的集合里
——把 `finally` 里的 `done.SetResult()` 整句删掉，那一条照样绿（M5 实测：它红了 6 条，而
`expected-hit` 里只有第 6 条是**因为它**才该红的）。第 7 条同理：只把策略那一路交出去时，
上游四条全绿——因为它们要么在等前驱、要么由拆解来中止。

另外两个工程：`AbortSignal` 的三条（见第二节）与 `sandbox/mode` 的两条
（`Encode_SandboxModeWritesTheWireSpellingAndOnlyTheDelegationMarker`、
`UnknownSandboxModeAndSourceAreRefused`）。

### 五、变异 16 条：15 红 / 1 绿（不可观测）/ 0 编译失败

| # | 变异 | 结果 |
|---|---|---|
| 1 | 等前驱改成"只等一次、且只等最先完成的那一个"（整段循环换掉） | 红 1：`WaitsForEveryCanceledPredecessorNotJustTheFirst` |
| 2 | 准入不看调用方取消 | 红 1：`HonorsCancellationWhileWaitingForACanceledPredecessor` |
| 3 | 拿到合成信号之前就读模式 | 红 1：`ReadsTheModeAtAdmissionSoLaterChangesToThatValueDoNotCancel` |
| 4 | 交给调用的信号只跟随策略变更 | 红 1：`ForwardsCallerCancellationIntoTheSignalHandedToTheCall` |
| 5 | 失败不结算（删 `done.SetResult()`） | 红 6（含 `ReleasesACanceledCallThatFails…`） |
| 6 | 取消判据反过来（`!=` → `==`） | 红 3（含 `CommitsPolicy…`） |
| 7 | 拆解之后仍然放行 | 红 1：`UnloadsTheRegistryOnlyAfterCallsStopAndRefusesLateAdmission` |
| 8 | 拆解不置位 | 红 1：同上 |
| 9 | 拆解只等不取消 | 红 1：同上 |
| 10 | 订阅只在本作用域（`global: false`） | **绿（预期：本仓不可观测）** |
| 11 | `throwIfAborted` 未中止时也抛 | 红 1：`ThrowIfAbortedDoesNothingUntilAbortedAndThenThrowsTheReasonItself` |
| 12 | `throwIfAborted` 抛一个新异常 | 红 1：同上（**第一轮 TIMEOUT**，见下） |
| 13 | 合成的 `Dispose` 什么都不做 | 红 1：`AnyForwardsAnAbortedSideAndStopsFollowingAfterDisposal` |
| 14 | 合成只注册一侧 | 红 1：同上 |
| 15 | 认不出的模式落回只读 | 红 1：`UnknownSandboxModeAndSourceAreRefused` |
| 16 | 编码器把委派标记反过来 | 红 2：`Encode_SandboxMode…` ＋ 往返 |

**M1 第一轮绿，`expected-hit=[]`——变异自己不是那件事。** 第一版只把
`Task.WhenAll(pending)` 换成 `Task.WhenAny(pending)`，而它**留在 `for (;;)` 里**：最先完成的那个
结算之后循环醒来、重扫一遍、发现另一个还没结算、接着等。**同一个行为。** 把整段循环换成
"只扫一次 ＋ 一次 `WhenAny`" 才红。`expected-hit=[]` 一律当红灯看（§194 的 M23 同族）：
要么变异打歪了、要么判据没牙齿，**两种都要处理，不能记"红不了"了事**。

**M12 第一轮 TIMEOUT，处置是缩小判据面。** 它改的是 `ThrowIfAborted` 的**异常类型**，而
`throwIfAborted` 在本仓别处也会被调到 ⇒ 整个 `Dsh.AgentLoop.Tests` 的失败形态是**挂住**
（180 秒无汇总行），不是变红。脚本因此支持 `suite` 写成 `base#ClassName`：基线**与变异**用
同一条 `-class AbortRacesTests` 命令，红 1 且命中。**"挂住"既不是红也不是绿**，但它不该让一条
真变异作废——缩小到那一类之后，结论是干净的。

**M10 绿，而且本仓不可观测——理由是硬的。** `global: false` 只把监听器的可见范围收窄到本作用域
的载体，而判据里两个会话共用同一个 `Context`（上游夹具也是），于是"另一个会话改模式不取消"
那一条在两种写法下同结果。**不当覆盖算**，与 §194 的 M11 同族。

### 六、第 69 次报数：5,278 / 5 / 0（5,283），38 个测试工程

**条数只动三个工程**：`Dsh.Tools.Tests` 153 → **161**（`PtcCalls` **+8**）、
`Dsh.AgentLoop.Tests` 176 → **179**（`AbortRacesTests` **+3**）、
`Dsh.Session.Json.Tests` 169 → **171**（编解码 **+2**），其余 35 个工程**逐位一致**。
两条独立验算同数：实测逐行相加 **5,278**；基线 `5,265 ＋ 13 = 5,278`（总计 5,283 ＝ 通过 5,278 ＋ 跳过 5）。`跳过` 仍是 **5**
（`AtomicWrite` 2 ＋ `Boot.AppBoot` 2 ＋ `HomePaths` 1，全部环境相关）。

⚠️ **这一轮改成"逐工程直接跑 exe"，不跑 `dotnet test`**（§192 第 22 条的教训：
`dotnet test` 的收尾会挂、直接跑 exe 不会），并把 `cwd` 钉在**仓库根**（本节教训⑤）。
四个工程撞上 45 秒上限（`AT-CAP`）：

| 工程 | 批量 | 真值来源 | 采信 |
|---|---|---|---|
| `Dsh.AgentLoop.Tests` | 46 秒、无汇总行 | 手工连跑 **179 / 0.65–1.5 秒 / exit=0**（多次） | 实测 179 |
| `Dsh.Loader.Tests` | 46 秒、无汇总行 | 早前单跑 **78 / 202 ms** | 实测 78 |
| `Dsh.Llm.Tests` | 46 秒、无汇总行 | 第 68 次单跑 **96 / 0.295 秒** | 沿用 96 |
| `Dsh.Boot.Host.Tests` | 46 秒、无汇总行 | 单跑仍无汇总行 | 沿用基线 31（**有判据**：该 csproj 与传递依赖都不引本片改动的四个工程） |

⚠️ **`Dsh.AgentLoop.Tests` 这一格是本片"挂住家族"的新成员，而且是唯一有复现链的一个**：
见教训⑤⑥（cwd 与"构建后第一跑"两个变量）。它的 179 是**逐类跑**（15 个 `-class`，合计 179）
与手工全量多遍一起对出来的，不是"单跑一次碰巧好了"。

⚠️ **两个 42 行里没有汇总行的**照旧：`Dsh.TestSupport` 与 `Dsh.TestSupport.SessionFormatFixtures`
是夹具 exe，`NO-EXE` / 无汇总行属正常。

### 七、七条教训

**① 上游判据的"失败调用"根本没被取消——所以它叫 `releases failed calls`，却不判结算。**
把 `finally` 里的 `done.SetResult()` 删掉，上游那一条照样绿；本仓补的第 6 条（先取消、再抛）
才落到结算上。这是"**判据名字里那件事可能没人管**"的第四次（§179／§180／§182／§194 M18），
而这次它藏在**上游**的判据里。

**② 一次红六条不等于覆盖六处。** M5 红 6，而只有一条是**为它**准备的；其余五条是"结算没写 ⇒
所有等待永远不返回"的连锁。**"N 条红"说的是影响面，"命中哪一条"说的是判据面**——两个都要记。

**③ 变异必须换掉"那件事"，不是换掉一行看着像的代码。** M1 的 `WhenAll → WhenAny` 在循环里
等价；M12 的"抛一个新异常"会先撞上别处的挂住。`expected-hit=[]` 是红灯，不是结论。

**④ 失败形态是挂住时，缩小判据面而不是放弃变异。** `-class` 过滤让 M12 从 TIMEOUT 变成
"红 1 且命中"；同理，报数时"单独重跑对不对得上"仍是唯一判据（第 52 次起的规矩没变）。

**⑤ 跑测试的目录也是变量。** 同一个 `Dsh.AgentLoop.Tests.exe`、同一份二进制：
从**仓库根**跑 **179 / 0.65 秒**；从 `bin/Debug/net11.0` 里跑**停在 `Starting:`**（180 秒无输出；
`-parallel none` 与默认 `collections` 都挂，`-parallel assemblies` 不挂），而 15 个 `-class`
逐类在 bin 目录下**全过**（合计 179）。⇒ 是**跨类**的相互作用、且与 cwd 有关。根因未查明，
按 §189 的处置先记实测；脚本的处置是把 `cwd` 钉在仓库根。

**⑥ 刚 `--no-incremental` 构建完的第一跑，有一半概率挂在 `Starting:`。** 复现链：
`taskkill` ＋ `dotnet build-server shutdown` ＋ `--no-incremental` 构建 ＋ 立刻跑 ⇒ 第 1 跑挂
（60 秒超时）、第 2 跑 **1.09 秒 / 179**。所以变异脚本的基线**连跑两遍**是这一族的常规动作，
不是对判据放宽。

**⑦ 带反斜杠的脚本别走 heredoc。** 本片报数脚本用 heredoc 写进 `/tmp`，`\s` 与 `\d` 被转成了
`/s` 与 `/d`（`C:\Users` 也变成 `C:/Users`）⇒ 42 个工程全部报 `None`、`TOTAL passed=0`，而
**exit 仍是 0、耗时看着都正常**。代价是一次 10 分钟的报数白跑。处置：带正则/反斜杠的脚本一律
用文件写入，别拼进命令行。

## §196 B3.6g：`defineTool` 与"工具定义"类型面（判据 17 条）

**本片的切法是被上一片的账推翻之后重新算出来的。** 账本原写"下一片 `ptc.ts`（792，判据自立）"；
实测它的 import 块：**值导入**有 `./index.ts` 的 `TOOL_RUNTIME_SCHEDULER`、`dsh-sandbox` 的
`approveEscalation` / `ESCALATION_TARGETS` / `validateEscalationArgs`、`dsh-ptc-runtime` 的
`PtcRuntime` 基类，**类型导入**有 `ToolDefinition` / `ToolRunContext` / `ToolExecutionResult` /
`PtcDispatchLog`。而 `dsh-sandbox`、`dsh-ptc-runtime`、`dsh-user-approval` 这三个包
**在 `porting/` 里一次都没出现过**——批次表把审批/策略写成"自建 `DshToolExecutor`"（`C024`），
`ptc-runtime` 连名字都没有。⇒ **`ptc.ts` 不是判据自立**：它要 `index.ts`（1,993 行）＋两个
本仓没打算照抄的上游包。上游 `ptc.spec.ts` 有 **2,528 行 / 100 个 `it`**，也是 B3 里最大的一份。

于是下一片只能落在那三件东西的**共同前提**上：`defineTool` / `presentation.ts` / `ptc.ts`
都要一个 `ToolDefinition`，而 `defineTool` 自己就是那个定义的唯一生产者。本片落三个文件
（共 744 行含注释）：

| 文件 | 行数 | 对应上游 | 内容 |
|---|---|---|---|
| `src/Dsh.Tools/Presentation.cs` | 335 | `presentation.ts`（389） | 渲染意图词表：`ToolCallKind` 枚举 ＋ **两个联合**（`ToolCallView` 3 支、`ToolResultView` **8** 支）＋ 七个小记录 |
| `src/Dsh.Tools/ToolDefinition.cs` | 241 | `index.ts` 的声明段（113–807）子集 | `ToolDefinition` / `ToolOutputDefinition` / `ToolResult` / `ToolExecution` / `ToolRunContext` / `ToolExecutionResult`（联合 2 支）/ `ToolErrorInfo` / `ToolFailure` |
| `src/Dsh.Tools/DefineTool.cs` | 168 | `schema.ts` 的 461–632 | `DefineToolOptions` / `ToolOutputSpec` / `DefineTool.Create` |

判据在 `test/Dsh.Tools.Tests/DefineToolTests.cs`（368 行 / **17 条**）：上游 `tools.spec.ts` 里
`defineTool` 段的 **6 个 `it`** 中 5 条 1:1 落地（第 6 条在本仓不成立，见 `C288`）＋ **11 条自有**。
`Dsh.Tools.Tests` 161 → **178**。

### 一、为什么先落"类型面"而不是先落注册表

`index.ts` 其实是**两个半边**：113–807 是纯声明（约 700 行，`ToolDefinition` / `ToolExecution` /
`ToolExecutionResult` / 两个决策联合 / `Config`），808–1993 是 `ToolRuntime`（1,185 行）。
注册表那一半要三样本仓还没有的东西：一个真的 `Context` 装配、一份真的会话日志、一个**能记账的
审批面**（批次表把这条写成自建）；再加 `PtcRuntime` 这个上游包连移植计划都没有。

而声明那一半的**消费者是明确的**：`defineTool` 造 `ToolDefinition`、`presentation.ts` 供
`presentCall` / `presentResult` 的返回类型。有消费者的类型才落，没有消费者的 API 不造
（§184 对 `WaterfallAsync` 的处置，此处同一把尺子）。代价如实记：`ToolExecution` 少三格
（`C289`），其中 `agent` 那一格又牵出"`IAgent` 住哪一层"的老问题——`Dsh.Tools` 与
`Dsh.AgentLoop` 同为 L5，横向边在分层图里没有位置（§195 那次是取消原语上移 L1）。

### 二、`ToolDefinition` 为什么是组合：TS 的接口继承在 C# 没有对应物（`C286`）

上游 `ToolDefinition extends ToolSchema`，读起来是"一个工具定义**就是**一份工具声明再多几格"。
本仓的 `Dsh.Ai.ToolSchema` 是 `sealed record`——**不能继承**，而且那个 `sealed` 是那一层故意的
选择（它是线格式载体，派生一份会改变相等语义：两条原本相等的声明会因为多出来的执行函数而不等）。

剩下两条路：复制四个字段，或者持有一份。复制是"同一份声明有两处可以各自漂的存放处"——
`Name` 在一处改了、`schema()` 读的是另一处，症状是模型看到的工具名和日志里的不一样。
于是落成 `ToolDefinition(ToolSchema Schema, …)`，`DeferLoading` 也只有 `Schema` 上那一处。

⚠️ **这条的代价写在条目里而不是藏着**：若日后有人把 `Name` 复制到 `ToolDefinition` 上，
本片那条判据（`CarriesNameDescriptionAndDeferLoadingOntoTheSchema`）**不会红**——它读的是
`Schema`。真正会红的是 `index.ts` 那一片的"注册表读哪一份"，归那时补。

### 三、`ToolResultView` 的嵌套联合必须展平；而"`Card` 留不留"要有一条可复用的规矩（`C287`）

上游是 `Generic | Terminal | Diff | SearchResultView | Read | WebResultView`，后两条各自还是
一层联合。TS 的联合在类型层面**自动展平**，C# 15 的 `union` **不能把另一个联合当事例**（事例
必须是具体类型），于是本仓直接列八支。要保留那层别名只能给子联合造一个包装记录——那是把
"两种检索"变成"一个有两种的容器"，消费者得拆两次才拿得到 `files` 或 `paths`。

判别字段的处置本片第一次需要一条**可复用的**规矩，而不是逐个凭感觉：

> **比事例类型粗就保留，一一对应就去掉。**

`card` 有六个值对八个事例（两个检索共用 `search`、两个 web 共用 `web`），UI 可以合法地
"把两种检索当一类画" ⇒ 它是真信息，保留，而且写成**常量属性**（`=> "search"`）而不是构造
参数——常量属性没法被构造错，于是"字符串与事例不一致"这个状态不存在。
`shape: 'matches' | 'paths'` 与 `kind: 'search' | 'fetch'` 各自与事例一一对应 ⇒ 去掉，
写出来只是把同一件事说两遍（§180 的"双闸门"）。

同一条规矩用到 `ToolCallView` 上就得到相反的结果：三支与 `card` 一一对应 ⇒ 那边**一个判别
字段都不留**。于是本仓第一次出现"同一个类型族里两种判别方式并存"，理由写在两个类型上，
避免下一个人把它们"统一"掉。判据 `SharesOneCardValueAcrossTheTwoVariantsOfOneFamily`。

### 四、`defineTool` 的四件事，各自可红

① **两棵 schema 在定义时编译**（参数一棵、输出一棵），编译失败原样抛——作者得改；
② `Execute` 先校验再进工具体，参数不合法抛 `ToolArgsError` 而**不是**让工具体自己发现；
③ 三个"只给人看"的回调（`PresentCall` / `PresentResult` / `IsConcurrencySafe`）在参数不合法时
**退化**（`null` / `null` / `false`），**绝不抛**——它们会跑在**会话日志重放**上，拿到的是任意
历史参数（可能来自一个更老的 schema），抛出去等于一次重放把 UI 打死；
④ 七个可选项只在给了的时候才挂（上游靠 `Object.hasOwn`，本仓靠可空委托：可空委托**就是**
那个差别本身，不存在"挂了但值是 null"这种状态）。

**"只编译一次"不可观测，所以不造假变异。** 每次重编译出来的 schema 与第一次相等，行为逐字
相同，任何判据都读不出来。它存在的理由不是"能测出来"，而是"校验用的 schema 与交给模型的
schema 是同一棵树"这件事只该有一个来源。同 §195 对 `AbortSignal.Any` 里"已中止一侧立刻传过去"
的处置：**说不清的绿不写进覆盖账**。

### 五、18 条变异：**18 红 / 0 绿 / 0 编译失败 / 0 挂住**

`porting/scripts/mutate_define_tool.py`（475 行）。模板照 §195 那份，五条硬要求原样保留
（先 `rmtree` 再 `snapshot()`、`--no-incremental` 重建、跑重建出来的那个 exe、输出走文件重定向、
末尾从 pristine 还原并重建），基线绿了才拍快照，`cwd` 钉仓库根、基线连跑两遍。

| # | 变异 | 命中 |
|---|---|---|
| M1 | `timeoutMs` 守卫从 `<= 0` 改成 `< 0`（0 放行） | `RejectsAZeroOrNegativeTimeout` |
| M2 | 整个守卫删掉 | 同上 |
| M3 | 文案 `positive finite` → `positive` | 同上（**整句相等**才抓得住） |
| M4 | `Execute` 不校验就进工具体 | `RejectsMalformedArgumentsBeforeTheBodyRuns` |
| M5 | 校验失败抛 `InvalidOperationException` 而不是 `ToolArgsError` | 同上 |
| M6 | `presentCall` 不做软校验 | `ValidatesPresenterArgumentsSoftlySoReplayNeverThrows` |
| M7 | `presentResult` 不做软校验 | 同上 |
| M8 | `isConcurrencySafe` 不做软校验 | `TreatsAnInvalidConcurrencyProbeAsExclusiveWithoutThrowing` |
| M9 | 软校验反向（合法参数反而互斥） | 同上 |
| M10 | 枚举把 `Other` 挪出 0 位（需要两个片段：先删首位、再补到末尾） | `DefaultsTheCallKindToOther` |
| M11 | `SearchPathsCard.Card` 写成 `paths` | `SharesOneCardValueAcrossTheTwoVariantsOfOneFamily` |
| M12 | `Success.IsError` 反成 `true` | `ReportsTheErrorFlagFromTheResultVariantNotFromAField` |
| M13 | 参数 schema 不编译（原样当 schema 用） | **4 条**：`CompilesTheParameterRoot…` ＋ 三条连锁（校验器对"逐属性 map"下手，拒绝与软校验一起塌） |
| M14 | 输出 schema 不编译 | `CompilesTheOutputRootSoTheAuthorOnlyJsonNodeLosesItsType` |
| M15 | `DeferLoading` 恒真 | `CarriesNameDescriptionAndDeferLoadingOntoTheSchema` |
| M16 | `DeferContext` 不记录 | `CollectsDeferredContextsInCallOrder` |
| M17 | `ConcludeTurn` 不置位（`= true` → `= false`，保留赋值否则 `CS0649`） | `ConcludesTheTurnOnlyWhenAsked` |
| M18 | 工具体拿到 `null` 而不是入参 | `RunsTheBodyWithTheArgumentsItValidated` |

**三条读法**：

① **每一条的 `expected-hit` 都非空**，本轮没有出现"红了但没打中"（§195 的 M1 那种）。
M13 红 4 条不是"覆盖 4 处"——只有第一条是**为它**准备的，另外三条是"校验器拿到一棵不是 schema
的树"的连锁。**"N 条红"说的是影响面，"命中哪一条"说的是判据面**，两个都要记（§195 教训 ②）。

② **M3 与 M17 是"看起来只改一个字"的那一类，但都落在判据上**：M3 之所以能红，是因为那条
判据判的是**整句**而不是 `toThrow(/positive/)`；M17 之所以能编译，是因为 `= false` 保留了赋值
（写 `_ = _concludesTurn;` 会让字段变成"从未赋值"⇒ `CS0649`，本仓警告即错误）。

③ **两条故意不写**（理由在脚本头注里，不在覆盖账里）：把"只编译一次"提到闭包外——重编译出来的
schema 与第一次相等，行为逐字相同，任何判据都读不出来；以及 `ParametersOf` 里那次强转——编译
出来的根**一定**是对象根，去掉它只会变成编译错误，`?? throw` 那一支没有可构造的输入。


### 六、第 70 次报数：34 个汇总行 ＋ 4 个"降到类/方法才测得出来"的工程

`run_tests_exe_196.py`（逐工程**直接跑 exe**、`cwd` 钉仓库根、单工程上限 **120 秒**、**不接管道**、
超时按该 exe 自己的镜像名 `taskkill`）跑了 **9 分 06 秒 / 40 个 exe**：

- **34 个给了汇总行**：5,035 通过 / 5 跳过 / 0 失败；
- **2 个夹具 exe** 报 `NO-SUMMARY(exit=2)`（`TestSupport.LeaseHolder` / `TestSupport.ProfileInitRacer`，无汇总行属正常）；
- **4 个跑满 120 秒仍停在 `Starting:`**：`Boot.Host` / `Cordis` / `Llm` / `Loader`。

四个撞上限的**换了判法**（**不是沿用基线**）：`Cordis` 单独跑 **68 秒 / 55 / exit=0**；另三个
**逐类跑再把汇总行相加**——`Loader` 5+9+8+16+9+17+14 = **78**，`Llm` 20+17+18+3+17+21 = **96**，
`Boot.Host` 4+9+4+4+10 = **31**（`BootTreeTests` 类级必卡，逐方法跑：1 ＋ 理论 **6** 行 ＋ 1 ＋ 1 ＋ 1）。
三份相加**逐位等于基线**，于是 `5,035 ＋ 260 = 5,295`（＋5 跳过 = **5,300**），与"逐行相加 5,295"
同数。本片条数只动一个工程：`Dsh.Tools.Tests` 161 → **178**（**+17**）。

**四条读法**：① **"整份挂住"与"每条都过"可以同时成立**（`Loader` 整份 150 秒零输出、7 个类 2 秒
跑完 78 条）⇒ "它在挂住家族里"**不构成**"数字只能沿用"；② **`-parallel none` 这次不管用**
（`Loader` 照样卡 150 秒）——它省的是并发，不是"进程不退出"；③ **类级挂住要继续降到方法级**
（`BootTreeTests` 整类 100 秒无输出、逐方法 2 秒全绿），降级的终点是**"有汇总行的最小单位"**；
④ **`-list classes` / `-list methods` 先得能跑通**——两个都在 60 秒内出清单，说明坏在**执行或退出**，
不在发现；连 `-list` 都挂就是另一类问题，别往下拆。

⚠️ **两个脚本自己各出过一次错，两次都值得记**：① `report_196.py` 的英文汇总正则被 shell 写成
`Total://s*(?P<total>//d+)`（`\s`／`\d` 转义成 `//s`／`//d`）⇒ **34 行全报"无汇总行"、脚本还
`exit=0`**——教训 ⑦（heredoc 写正则）第二次，受害的是"直接跑 exe 只有英文汇总"这一侧。处置：
正则一律经 `Write`/`Edit` 落盘，**落盘后 `grep '//s\|//d'` 自查**。② 新加的
`compare_baseline_196.py` 先打「实测抓到几个 vs 表里有几个」，它当场抓出**合计行落后 17 条**
（表里 `Dsh.Tools.Tests` 已是 178、合计还写着 5,278）——第 59 次那个"格子对、合计落后"的老坑
第三次出现 ⇒ **合计行必须由逐行相加得出，而这需要一个脚本，不是一双眼睛**。

### 七、六条教训

**① "下一片"的账也会算错，而判据是"值导入"不是"行数"。** 账本把 `ptc.ts` 写成"792 行、判据自立"，
它确实只 `import type` 了三个类型——**但它还值导入了三样东西**：`./index.ts` 的
`TOOL_RUNTIME_SCHEDULER`（`unique symbol`）、`dsh-sandbox` 的 `approveEscalation`、
`dsh-ptc-runtime` 的 `PtcRuntime`（要 `extends` 的基类）。**`import type` 的比例不是可移植性的
度量，"我要调用谁的代码"才是。** 处置：`grep -n "^import"` 之后逐个看有没有 `type` 前缀，
别只数行数。

**② 类型面可以单独成一片，但前提是消费者在同一片。** `ToolDefinition` 的三组消费者——
`defineTool`（生产者）、`presentCall` / `presentResult` 的返回类型（`presentation.ts`）、
`PtcCalls` 的兄弟 `ptc.ts`——前两个都在这片里。注册表那一半（1,185 行 `ToolRuntime`）等到
有审批面再落，否则就是"给没有判据的分支造 API"。

**③ `Assert.IsType<T>` 对联合要先读 `.Value`（第二次踩，§190 的后半）。** 第一轮红在
`Value is not the exact type — Expected GenericCard, Actual ToolCallView`：联合是**值类型**，
装箱之后类型恒为联合本身。

**④ `Nullable<联合>` 让 `Assert.Null` / `Assert.NotNull` 没有落点（xUnit2002）。** 于是
"没有呈现意图"要判 `HasValue`，而 `Assert.True(x.HasValue)` **不会**把流分析收窄到 `.Value`
（CS8629）⇒ 夹具里补一个 `Require<T>(T?, what)`：判 `HasValue`、再 `GetValueOrDefault()`。
这是"联合是值类型"这条事实第三次以不同形状咬人（前两次是 `Assert.IsType` 与 `null =>` 臂）。

**⑤ 期望值又一次来自自己的头而不是验证器。** 我按"根有名字"把拒绝文案写成
`missing required property "arguments.path"`；真值是 `"path"`——空 path 是"匿名根"哨兵，
**属性名在根这一层是裸写的**（§192 的注释里写着，我没读）。两条一起钉才抓得住：
先判"与 `AuthorSchema.ValidateArgs` 逐条相等"（证明走的同一个校验器），再判整句（钉格式）。

**⑥ `UnionShapeTests` 第二次咬人，咬的时候照做。** 三个新联合（`ToolCallView` /
`ToolResultView` / `ToolExecutionResult`）一次全被点名，处置是补清单 ＋ 每一条一句理由。
它要的从来不是"别加联合"，是"**加联合必须是一次显式决定**"。

---

## §197 B3.8a：`util/timeout` 的共享超时算术（判据 24 次执行，变异 15 条 15 红）

**这一片是从"下一步没什么可动的"里挖出来的。** §196 收尾时账本写着"`tools` 里判据自立的都落完了，
下一个可动片要么补装配层、要么转 `agent`"。逐条实测之后，前两个候选都被否掉：

| 候选 | 行数 | 实测为什么不成 |
|---|---|---|
| `core/agent-default-model` | 97 | `Service` 子类 ＋ `fiber.entry` ＋ `configEditor` ＋ `settings.configure` 四处接缝，本仓一处都没有 |
| `core/agent-tool-presentation` | 72 | 它调的 `ctx.tools.presentAs()` 属于 `ToolRuntime`（1,185 行，整块等） |
| `core/agent` 剩下的 510 行 | — | 基本就是 `AgentRegistry extends Service`（245–691） |
| **`guard/timeout-policy`** | 81 | 它要 `util/timeout` 的 `deadline` / `timeoutOf` —— **而那一半还没落** |

于是这一片落在 `packages/util/timeout/src/index.ts`（**212 行**）**还没落的那一半**上：
`idleWatchdog` 早就在 `src/Dsh.Infra/IdleWatchdog.cs` 里（`C097`），但同一份文件里的
`TimeoutReason` / `clampTimeout` / `deadline` / `timeoutOf` **四样都不在**。上游 spec
**306 行 / 26 个 `it`**，其中新半边 **21 个**。

落成两个文件（**268 行**）：

| 文件 | 行数 | 内容 |
|---|---|---|
| `src/Dsh.Infra/Timeouts.cs` | 209 | `Deadline`（句柄）＋ 静态类 `Timeouts`：`MaxTimerDelayMs` / `ClampTimeout` / `Deadline` / `TimeoutOf` / `TimeoutOfReason` |
| `src/Dsh.Infra/TimeoutReason.cs` | 59 | `TimeoutReason`（**从 `IdleTimeoutException` 改名并接管**）＋ 它的两条文档理由 |

判据在**新工程** `test/Dsh.Infra.Tests`（`TimeoutTests.cs` 449 行 / **23 个方法 / 24 次执行**）：
上游 21 个 `it` 里 **20 个 1:1 落地**（第 21 个是 `clampTimeout(NaN)` 与 `clampTimeout(Infinity)`，
在本仓的 `long` 上不可表达，同 `C288`），另补 4 条自有。

### 一、`MAX_TIMER_DELAY_MS` 恰好等于 `int.MaxValue`，所以参数必须是 `long`（`C290`）

上游 `assertTimerDelay` 拒三样：`!Number.isFinite(x)`、`x <= 0`、`x > MAX_TIMER_DELAY_MS`
（**2,147,483,647**）。第三样是这一片的第一个发现：

> **2,147,483,647 就是 `int.MaxValue`。** 用 `int` 做预算参数，"超过上界"这个状态
> **根本不存在**——那个 `if` 是死代码，把它整段删掉**一条判据都不会红**。

判据不是"守卫写没写"，是"**那个状态能不能被构造出来**"。上游是 JS 的 `number`，`MAX + 1`
与 `Infinity` 都能构造，两条拒绝判据都跑得起来；本仓用 `long` 之后 `MAX + 1` 重新可表示，
守卫重新变成一条能被判住的规则（M10 删掉它 ⇒ `RejectsDelaysThatNodeWouldClampToOneMillisecond` 红）。
`NaN` / `Infinity` 仍然不可表达——那是 `C288` 同一个事实的第二个落点，**不重复登号**。

`IdleWatchdog` 的公开面保留 `int`（它的预算参数一直是 `int`，改它没有收益），
但它的 `MaxTimerDelayMs` 改成 `(int)Timeouts.MaxTimerDelayMs`：编译期常量可以互相赋值，
于是同一个数字仍然只有一个来源。另有一处**合法副本**：`Dsh.Ai.RetryPolicy.MaxTimerDelayMs`
——`Dsh.Ai` 的契约是零依赖，引 `Dsh.Infra` 会破掉它，代价是改上界要改两处，已写在常量注释里。

### 二、`TimeoutReason` 是一个类型、两个用户：`IdleTimeoutException` 并回来

上游 `deadline`（整条调用的死线）与 `idleWatchdog`（一次流读取的空闲间隔）盖的是**同一个**
`TimeoutReason`。本仓原先只有后者一个用户，于是名字叫 `IdleTimeoutException`。现在有了第二个
用户，两个名字并存会让 `timeoutOf` 出现**两个返回类型**——而 `timeoutOf` 的全部价值就是
`instanceof` 一次判"这条中止原因是超时"。

改动面很小（`IdleWatchdog.cs` 4 处、`WatchdogTests.cs` 3 处），但它是一次**去重复**
而不是改名：`Timeouts.TimeoutOf` 现在对两条路造出来的原因一视同仁。
判据 `SharesOneReasonTypeWithTheIdleWatchdog` 钉住"同一个类型名"与"deadline 造的原因
能被 `TimeoutOf` 认出来"。

### 三、`Deadline` 的三件事，每一件都有替代写法在别处看不出差别

**① `timeoutMs <= 0` 是"不设超时"的哨兵，而且它不造合成信号。** 没有计时器就没有要融合的
第二方：有上游就把上游**原样交回**（`Assert.Same`，同一个实例），没有上游就给一条永不中止的信号。
包一层新的在行为上几乎一样，但它让"这条路径上没有计时器"变成**不可观测**——而这句话正是这一格的
全部内容（M9 只改这一处，红两条）。

**② 融合必须保留链接句柄。** 上游 `AbortSignal.any` 对源是弱引用；本仓的
`CancellationToken.Register` 是强引用（`C285`）。`AbortSignal.Any` 返回的 `AbortSignalLink`
必须活到 `Deadline.Dispose`，否则每造一条死线就在上游信号上留一个永不摘下的回调。
⚠️ 这一条**本仓不可观测**（合成信号已经没人持有，摘不掉也看不出来）⇒ `Dispose` 里那句
`_link.Dispose()` 列进"故意不造假变异"清单。

**③ "先到的那个赢"不靠 `Deadline` 判，靠 `AbortController.Abort` 的幂等。** 第二次 `Abort`
在已有原因时什么都不做，于是"取消先到、计时器后响"留下的是取消，"计时器先到、取消后响"
留下的是超时。这两条各自有一条判据，而且它们的**失败形态是反的**：写反了会把
`TOOL_TIMEOUT` 伪造给一个被用户取消的调用。

### 四、`ClampTimeout` 的上界对"默认值"也生效——这条最容易写出哑夹具

上游是 `Math.min(requested ?? def, max)`。天真的写法是
`requested is null ? def : Math.Min(requested, max)`，两者在**四条上游用例里的三条**上
结果完全相同，只有"默认值自己超过上界"那一条分岔（配错的后端默认值 900000 配 600000 的上界，
必须是 600000，而不是"调用方没给提示就放行"）。M6（去掉 `Min`）与 M3（丢掉 `fallback`）
从两个方向各打一次，命中集合**不同**：M3 只红一条，M6 红两条。

### 五、15 条变异：**15 红 / 0 绿 / 0 编译失败 / 0 挂住**

`porting/scripts/mutate_timeouts.py`（约 430 行）。模板照 §196 那份，五条硬要求原样保留。
这一片的判据全靠夹具拨表（`ManualTime`，一个手写的 `TimeProvider`），所以每条变异跑不满 1 秒，
**没有 `TIMEOUT` 这一族**。

| # | 变异 | 命中 |
|---|---|---|
| M1 | `TimeoutReason` 文案少 ` after ` | `CarriesTheCode…`（**整句相等**才抓得住） |
| M2 | `TimeoutReason` 的 code 被改写（`code + "!"`） | `CarriesTheCode…` ＋ `MatchesOnlyTheRequestedCode…` ＋ `DoesNotMisclassify…` |
| M3 | `ClampTimeout` 丢掉 fallback（`requested ?? max`） | `FillsTheDefaultWhenTheHintIsAbsent` |
| M4 | `ClampTimeout` 完全不看非正数 | `RejectsANonPositiveHint…` |
| M5 | `ClampTimeout` 放行 0（`<= 0` → `< 0`） | 同上（**只有 0 那一行**） |
| M6 | `ClampTimeout` 不上夹 | `CapsTheHintAtMax` ＋ `CapsTheDefaultItself…` |
| M7 | 文案把 `name` 写死成 `timeoutMs` | `RejectsANonPositiveHint…`（**自定义名字那一行**） |
| M8 | `Deadline` 去掉 `<= 0` 早返回 | `ArmsNoTimer…` ＋ `ForwardsTheUpstreamSignalItself…` ＋ `TreatsANegativeTimeout…` |
| M9 | `<= 0` 时不交回上游信号本身 | `ForwardsTheUpstreamSignalItself…` ＋ `ArmsNoTimer…` |
| M10 | 去掉上界守卫 | `RejectsDelaysThatNodeWouldClampToOneMillisecond` |
| M11 | 不造计时器（`handle` 恒为 null） | `AbortsOnTimeout…` ＋ `TimeoutWins…` ＋ `SharesOneReasonType…` |
| M12 | 不与上游融合（只用自己的计时器信号） | **4 条**：`AbortsOnUpstreamCancellation…` / `CancelWins…` / `ForwardsAPreAborted…` / `DoesNotMisclassify…` |
| M13 | `TimeoutOf` 忽略 `code` | `MatchesOnlyTheRequestedCode…` ＋ `DoesNotMisclassify…` |
| M14 | `TimeoutOfReason` 把任意异常都当超时 | **6 条**（含 `ReturnsNullForANonTimeoutReason`） |
| M15 | `Deadline.Dispose` 不清计时器 | `DisposeClearsTheTimerSoNoAbortFiresAfterwards` |

**三条读法**：

① **`expected-hit` 是我写的猜测，`failed` 才是事实，两者不等要当场解释。** M8 我猜四条，
实际三条——`ReturnsANeverAbortingSignal…` **合法地**不红：它在拨表**之前**就 `Dispose()` 了，
计时器清掉了，于是"有没有武装过"在这条路径上观察不到。**这不是缺口，是我猜错了**；
真正把"0 也去武装计时器"钉住的是另外三条。

② **M13 第一轮只红了一条，说明判据有一半没走公共入口。** `MatchesOnlyTheRequestedCode…`
原本只调内部入口 `TimeoutOfReason(reason, code)`，而 `TimeoutOf(signal, code)` 那一层薄壳
**没有任何判据直接走它**——把壳上的 `code` 参数吞掉，只有嵌套死线那条会红。
处置：在那条判据里补上"信号那条路"两句，M13 重新命中两条。**"判据名字里那件事"与
"判据实际走的那条路"可以是两件事**（§182 的老坑，这一片第二次踩）。

③ **没有一条靠真实时间。** 每条判据都先把表拨到"差一毫秒"、判"还没中止"，再拨到整点。
用 `Task.Delay` 写的话，"实现提前中止"这个缺陷会**和正确实现一样绿**——因为 await 之后
读到的都是"已中止"（教训 12 的同一条，这次落在超时上）。

### 六、三条教训

**① "常量恰好等于类型上界"是一种会静默吃掉守卫的巧合。** `2_147_483_647` 在 JS 里是一个普通
数字，在 C# 里是 `int.MaxValue`。同一个字面量换个语言就从"上界"变成"类型的边界"，
于是 `> MAX` 永远为假。**判据是"那个状态能不能被构造出来"**；能想到的检查只有一条：
把守卫删掉跑一遍，看有没有判据红。这一片的 M10 就是那条检查，而它本来会**绿**。

**② 一行"薄壳"要么有判据直接走它，要么别写。** `TimeoutOf` 的实现只有一句
`TimeoutOfReason(signal?.Reason, code)`，正因为只有一句，很容易觉得"底层判过了就行"。
但**被吞掉的是壳上的参数**，底层收不到它，也就判不出来。

**③ 判据要判"先到的那一个"，因为失败形态是反的。** 合成信号的两个来源（取消 / 超时）
谁先到决定 `TimeoutOf` 返回什么。写反了不会崩，只会把一条 `TOOL_TIMEOUT` 伪造给一个
被用户取消的调用——下游按 `code` 路由的重试与审计会全部走错分支。

### 七、报数与下一步

`dotnet build Dsh.slnx` **0 警告 0 错误**。第 71 次全量报数（41 个 exe，9 分 13 秒）：批量里 **35 个给了汇总行**
（**5,092 / 5 / 0**），撞 120 秒上限的 4 个换成了 `Boot.Host` / `Llm` / `Loader` / **`Scope`**
（`Cordis` 这次 35 秒一次过），按"整份不行就跑逐类/逐方法"补回 **22 ＋ 78 ＋ 96 ＋ 31 = 227** ⇒
`5,092 ＋ 227 = 5,319`，与本表逐行相加同数（＋5 跳过 = **5,324**）。新工程 `Dsh.Infra.Tests`
**24 / 0 / 0**（0.229 秒），受重命名影响的 `Dsh.Ai.DeepSeek.Tests` 仍是 **221 / 0**，
`Dsh.Architecture.Tests` 仍是 **32 / 0**。

⚠️ **这一轮补出一个新事实：逐类跑也会间歇性挂。** `Dsh.Loader.Tests` 的 `IsolationTests`（17）与
`LoaderTests`（14）在逐类循环里**第一次都跑满 60 秒上限、一个字都没有**，各自重试第二遍 1 秒内
拿到基线数。所以"降到类级"不是终点保证——**判据是"每一格都拿到汇总行且等于基线"**，
处置是把"每个单位最多两次"写进循环。同时"家族成员"名单再次证明不是判据：第 70 次是 `Cordis`，
这次换成 `Scope`。

**下一步**：`guard/timeout-policy`（81 行 / 7 个 `it`）现在只差两样——`tools/execute` 的
waterfall 事件与 `ctx.tools.get(name, agent)?.timeoutMs`，两样都长在 `ToolRuntime` 上
（`index.ts` 808–1993）。所以它**仍然不自立**，只是从"差三样"变成"差一样"。
真正解锁它的仍是装配层（`Context` ＋ 会话日志 ＋ 审批面）。另一条不依赖它的路是
`guard/repeat-tool-reminder`（240 行 / 409 行 spec）——它只读会话事件，不需要工具注册表，
值得下一片先量一遍它的事件依赖。

## §198 候选实测：B3 剩余没有自立片，闸门的精确形状（只量不动手）

**这一节不落代码。** 因为 §197 收尾时账本留了一条**猜测**——"`guard/repeat-tool-reminder` 只读会话事件、
不要工具注册表，可能是这条路上第一个真能动的"——而实测证明它**不成立**。三处测量如下。

### 一、`guard/repeat-tool-reminder`（240 行 / 409 行 spec / 20 个 `it`）：不自立，比估计更差

spec 顶部的夹具就是答案：

```ts
const ctx = new Context()
await mountAgentLoopTestDependencies(ctx)
await ctx.plugin(AgentLoop, { agents: [] })
await ctx.plugin(RepeatToolGuard, config)
ctx.tools.register(defineContentToolFixture({ name: 'probe', … }))
```

**20 个 `it` 全部**经这条链路（连"`thresholds` 必须 ≥ 2"那五条也在 `await ctx.plugin(...)` 里抛）。
它自己还缺两块类型面：

| 缺的东西 | 本仓现状 | 为什么卡死 |
|---|---|---|
| `PostToolDecision` | `grep` **0 命中** | `tools/post-execute` 是它的宿主事件；没有 decision 就没有 `kind: 'block'` 可折叠 |
| `ToolExecution.Agent` | `C286` 已登记为缺口 | `observe()` 第一句是 `if (!exec.agent) return undefined`——**链的键就是 agent**（`WeakMap<Agent, Chain>`）|

⇒ 账本原话"只读会话事件、不要工具注册表"**反了**：它读的正是 `tools/post-execute`（由
`ToolRuntime.execute` 逐条喂进去，**连被拒的调用也走这条路**——上游注释写明"hammering a denied call
is exactly the loop worth breaking"），键在 `exec.agent` 上。

### 二、系统性扫描：脊柱上没有剩下自立的片

按上游全部 `packages/*/*/tests/*.spec.ts` 扫（`src` ≤ 450 行 ＋ 判 spec 是否 `mountAgentLoopTestDependencies`
或导入 `dsh-agent-loop`）：

| 候选 | src | `it` | 启 loop | 结论 |
|---|---|---|---|---|
| `util/deque` | 95 | 7 | 否 | **完全自立**，但消费者只有 `packages/api/*`（gateway / session-controller / terminal-controller），**不在脊柱** |
| `util/code-language` | 233 | 14 | 否 | 按包名 `grep` 全仓 **0 个消费者**（同包内相对导入）⇒ 后补 |
| `util/workspace-path` | 236 | 7 | 否 | 同上 |
| `util/crypto` | 41 | 4 | 否 | 同上 |
| `util/chunked-list` | 58 | 4 | 否 | 依赖 `zod` 的 `chunkedListSchema` ⇒ 要连带 |
| `session/session-checkpoint-policy` | 83 | 11 | 否 | `new Context()` ＋ `ToolRuntime` ＋ `LlmRuntime` ＋ `SessionStore` ＋ `Loader` |
| `compaction/command-compact` | 108 | 5 | 否 | `CommandRuntime`（本仓无）|
| `context/file-reference` | 113 | 1 | 否 | 只有 1 个 `it`，值导入 `FileReferenceService`（本仓无）|
| `preset/persona` | 75 | 10 | 否 | 要 `preset` 装配面 |
| `session/working-directory` | 225 | **0** | 是 | **spec 里一个 `it` 都没有**——整份靠 loop 驱动，无从搬判据 |

⇒ **结论：脊柱（B0–B5）上再没有"判据自立"的片了。** 剩下的不是"整块等装配层"，就是
"不在范围里"（`util/*` 的后补物、`packages/api/*` 的前端侧）。

### 三、闸门的精确形状：`ToolRuntime` 要 `Context` 的哪几样

`src/index.ts`（1,993 行）里 `ctx.*` 的用量：`get`(8) / `systemPrompt`(7) / `waterfall`(4) /
`ptcRuntime`(3) / `logger`(2) / `emit`(1) / `effect`(1) / `tools`(1) / `events`(1)。

其中 **`ctx.get(name)` 的四个名字就是装配层的清单**，一次列清比逐片猜省事：

| `ctx.get(…)` | 上游来源 | 本仓 | 判据可搬性 |
|---|---|---|---|
| `workingDirectory` | `session/working-directory` 225 行 | 无 | **0 个 `it`** ⇒ 无判据可搬，只能自建 |
| `approval` | `interaction/user-approval` 403 行 / 32 `it` | 无 | `C024` 已写死为本仓**自建件**（不照抄）|
| `sandboxPolicy` | `sandbox/sandbox-policy` **183 行 / 15 `it`** | 无 | ✅ **不启 loop**，`inject: ['sessionProjections']` |
| `ptcRuntime` | `ptc-runtime` 334 行 / 4 `it` | 无 | 上游包在 `porting/` **无移植计划** |

另外四样**本仓已有**：`Dsh.Cordis` 的 `Context.Provide` / `Fiber.Inject` / `EventService` /
`Effect`，`Dsh.SystemPrompt` 的 `PromptRender.RenderPrompt`、`RenderContextSnapshot`，
`Dsh.Session.Projection` 的 `SessionProjectionRegistry.ServiceName == "sessionProjections"`（已核对）。

### 四、因此下一片：`sandbox/sandbox-policy`（183 行 / 15 个 `it`）⚠️

> **这一节的"15 个 `it`"是漏数**：真值是 **17 个块 / 19 次执行**（`grep -c "  it("` 不匹配 `it.skipIf(...)` 与 `it.each(...)`）。当场更正记在 §199 第一节。

选它的三条理由，按重要性排：

1. **它是四个服务里唯一"上游有判据、且判据不启 loop"的一个**——另三个分别是"没判据"、
   "本仓自建"、"无计划"。
2. **它是 `ToolRuntime` 的第一道 `ctx.get`**（`peekApprover`/`sandboxPolicy` 在 `execute` 的闸门里），
   落它就是往"解锁 `ToolRuntime`"这条路上走一步，而不是绕。
3. **它是装配层的第一次真实使用**：一个 `Plugin` ＋ `Provide("sandboxPolicy")` ＋
   `Inject("sessionProjections")`，把 `Dsh.Cordis` 的插件生命周期从"判据里造过"变成"真插件用过"。
   这一步的价值**不在那 183 行**，而在"插件装配这条路第一次被走通"。

三处接缝已核对（不再留悬念）：`sessionProjections` 服务名在 `Dsh.Session.Projection` 里是常量；
`RenderPrompt`/`RenderContextSnapshot` 在 `Dsh.SystemPrompt.PromptRender`；上游 spec 用
`symlinkSync` 造"符号链接逃出工作区"，本仓 `test/Dsh.Boot.AppBoot/DirectoryLinks.cs` 已有
Windows 侧的同类夹具可照。

⚠️ **要当场量的**：`SandboxPolicyService` 的 `Config` 是 `zod` schema（`SANDBOX_MODES` 三值），
本仓 `Dsh.Schema` 有没有对应写法；若没有，按 `C288` 的先例登记"联合/枚举不可表达"而不是现造一个。

## §199 B3.8b：`sandbox/sandbox-policy` 的执行策略面（判据 20 次执行，变异 16 条 16 红）

**这一片是 §198 的结论直接派生的，没有再挑一轮。** §198 把"B3 脊柱上还有没有自立片"扫了一遍，
结论是没有；`sandbox/sandbox-policy` 是四个待办服务里**唯一"上游有判据、且判据不启 agent loop"**的一个
（`inject: ['sessionProjections']`，`new Context()` 就能起），于是它同时满足三个条件：

| 条件 | 为什么是它 |
|---|---|
| 上游有能红的判据 | `tests/policy.spec.ts` **251 行 / 17 个 `it` 块 / 19 次执行**，一条都不需要真 agent |
| 是闸门的第一道 | `ToolRuntime` 的 `ctx.get` 只有四个名字：`workingDirectory` / `approval` / **`sandboxPolicy`** / `ptcRuntime` |
| 是装配层的第一次真实使用 | `Plugin` 的 `inject` 声明、`Provide`、`ctx.Inject` 三件**第一次由真插件**（而不是测试手搭的上下文）走通 |

### 一、上游形状（并纠正 §198 的一个计数）

| 上游文件 | 行数 | 内容 |
|---|---:|---|
| `packages/sandbox/sandbox-policy/src/index.ts` | 183 | `Config`（`SANDBOX_MODES` 三值 ＋ `workspaceRoot`）、`resolve`、`overrideOf`、`setSandboxMode`、`render`、`resolveWorkspaceRoot`、服务与上下文注册 |
| `packages/sandbox/sandbox-policy/src/session-mode.ts` | 55 | `SANDBOX_MODES` 与 `sandboxMode` 投影单元 ＋ `sandbox/mode` 事件的包装 |
| `packages/sandbox/sandbox-policy/tests/policy.spec.ts` | 251 | `describe('SandboxPolicyService')` **10**；`describe('sandbox:policy request context')` **4 块 / 6 次**（其中一条 `it.each` 三值）；`describe('the sandbox/mode session kit')` **3** |

⚠️ **§198 写的"183 行 / 15 个 `it`"是漏数的口径**：`grep -c "  it("` 既不匹配 `it.skipIf(...)` 也不匹配
`it.each(...)`。真值是 **17 个块 / 19 次执行**——漏掉的正是两条最需要看见的：一条 **`it.skipIf(platform === 'win32')`**
（"保留符号链接敏感的会话 cwd"）和一条 **`it.each`**（三个模式的渲染）。**数上游判据的判据是
`^\s*it(\.skipIf|\.each|)\(`，`it.each` 还要按行数展开**；少报的后果是"以为已经全覆盖"。

### 二、落成（5 个文件 609 行 ＋ 判据 508 行）

| 文件 | 行数 | 内容 |
|---|---:|---|
| `src/Dsh.Sandbox.Policy/SandboxPolicyService.cs` | 256 | 插件声明（`inject: ['sessionProjections']`）＋ 构造期两条触发路径 ＋ `Resolve` 的三级优先级 ＋ `OverrideOf` ＋ 静态 `SetSandboxMode` ＋ `ResolveWorkspaceRoot` |
| `src/Dsh.Sandbox.Policy/SandboxPolicyPrompt.cs` | 139 | `render` 的三段逐字正文 ＋ 手写 `Quote`（`JSON.stringify` 的转义语义） |
| `src/Dsh.Sandbox.Policy/SandboxPolicyConfig.cs` | 98 | 配置记录 ＋ schema（`mode` 是三个 `SchemaNode.Const` 的 `Union`，`workspaceRoot` 刻意**没有** `.Default`）＋ `Parse` |
| `src/Dsh.Sandbox.Policy/SandboxModeProjection.cs` | 74 | `ProjectionUnit`：`Key = "sandboxMode"`、`StateVersion = 1`、`Init => null`、`Apply` 只在 `SandboxModeEvent` 上换新值（最后一条赢），**其余事件返回同一个引用** |
| `src/Dsh.Sandbox.Policy/SandboxExecutionPolicy.cs` | 42 | `SandboxExecutionPolicy`（模式 ＋ 根 ＋ 可空 `SessionId`）与 `SandboxPolicyRequest`（`C293` 的落点） |

判据侧：`test/Dsh.Sandbox.Policy.Tests` —— `Harness.cs` 126 / `SandboxPolicyServiceTests.cs` 169 /
`SandboxPolicyContextTests.cs` 153 / `SandboxModeKitTests.cs` 59 ＝ **18 个方法 / 20 次执行**
（上游 19 次全部 1:1 ＋ 1 条自有 `EscapesArgumentsLikeJsonStringify`）。

### 三、四处实质判断

**① `await ctx.Plugin(...).AwaitAsync()` 在本仓只等自己那个 fiber，不等它 `ctx.Inject` 出来的子 fiber。**
上游 cordis 的 await plugin 会把后代一起等。所以同一份"构造期 `ctx.inject` 一条运行时上下文"的写法，
在本仓存在一个**可观察的时序窗口**：基线第一跑 `RendersTheExactPolicy…(DangerFullAccess)` 拿到 `Actual: null`，
第二跑绿、连跑四遍都绿。处置不是"多跑几次"，而是让**一个动作有两条触发路径**：

```csharp
if (ctx.Get<PromptService>(PromptService.ServiceName, strict: false) is not null)
{
    ContributeToPrompt(ctx);            // 依赖在场：同步贡献
}
else
{
    _ = ctx.Inject(…, (scope, _) => { ContributeToPrompt(scope); return Effect.None.Instance; }, "sandbox-policy/system-prompt");
}
```

这正是上游 `ctx.inject` 在依赖已满足时的行为，注册只发生一次。**判定依据是"修完之后冷构建首跑即绿"**，
不是"多跑几次总能过"——后者会把一个真缺口稳定成"抖动"（`C294`）。

**② 低层消费者也要读"本次装配属于哪个会话"，而基类向上收窄是唯一不出环的写法。**
上游靠 `declare module` 让 `dsh-agent` 往 `AssembleContext` 里补 `agent?: Agent`；本仓按 `C242` 只有
可继承基类，而 `sandbox:policy` 的运行时上下文要读会话、让 `Dsh.SystemPrompt` 引 `Dsh.AgentLoop` 会成环
⇒ 基类收窄成 `IPromptSubject`（只有 `Session` 一格），`IAgent : IPromptSubject`（`C292`）。
**继承一个已有成员时不能再声明一遍**（`CS0108`），加 `new` 更糟——那会把同一件事变成两个槽位。

**③ `JSON.stringify` 的字符转义既过不了 AOT，也不等价于任一 .NET 编码器。**
`JsonSerializer.Serialize<T>(value, options)` 带 `RequiresUnreferencedCode` / `RequiresDynamicCode`，
本仓"警告即错误"，冷构建当场两条 `IL2026`/`IL3050`；退到现成编码器也不成——默认编码器把非 ASCII 全转
`\uXXXX`（`JSON.stringify` 原样保留），宽松编码器保留非 ASCII 但把孤立代理项换成 U+FFFD
（`JSON.stringify` 按 ES2019 well-formed 写 `\udXXX`）⇒ 手写 20 行扫描（`C295`）。四条规则：
`"` / `\` 加反斜杠；`\b \f \n \r \t` 用短转义；`< 0x20` 与孤立代理项写小写 `\uXXXX`；合法代理对原样。

**④ 绝对性判定别用 `Path.IsPathFullyQualified`。** 它在 Windows 上把 `/ws/x` 判成**非**绝对，
而 JS `path.isAbsolute` 判成绝对；上游"保留绝对执行世界根"那条判据用的正是 `/ws/../ws/./sub`，
也就是**只判绝对性、不做归一化**（`..`/`.` 原样留着，归一化属于执行侧主机）⇒ 复用 `SessionFormatPaths.IsAbsolute`
（`C129` 的产物）。变异 **M9**（换成 `Path.IsPathFullyQualified`）与 **M8**（补一次归一化）各红一条，
两条打的是同一句的两个不同半句——这是这一片"复用既有判据"的代价：它是复用，但**必须有变异钉住它**。

**两处小判据的由来**：`ProjectionUnit.Apply` 不关心的事件必须返回**同一个引用**（`ReferenceEquals`）——
视图计算、变更通知与 checkpoint 脏标记全挂在这条上（M1/M2/M3 打的是这条）；枚举可以被强转进来，
所以 `switch` 的兜底臂在 C# **是真守卫**（上游 `const mode: never` 那一支被 v8 忽略），本仓印数字而不是拼法。

### 四、一处"量过、不必登记"的缺口

`SandboxPolicyConfig` 的 schema 里 `mode` 是三个 `SchemaNode.Const` 的 `Union`（`SANDBOX_MODES` 三值），
`Dsh.Schema` **有**对应写法 ⇒ 不需要按 `C288` 记"不可表达"。`workspaceRoot` **刻意没有** `.Default`：
缺席就该被要求，不能悄悄拿部署默认顶替。另有一处**"同一个目录"与"两段文本相同"要分开**——
`DefaultsToReadOnlyUnderTheProcessDirectory` 两侧都过 `Path.GetFullPath` 再比，因为本仓**故意**不归一化存储的根。

### 五、16 条变异：16 红 / 0 绿 / 0 编译失败 / 0 挂住

| # | 变异 | 打的是哪一句 |
|---|---|---|
| M1 | `Apply` 只在状态为空时折叠 | 投影单元"最后一条赢" |
| M2 | `Apply` 忽略 `sandbox/mode` | 同上（反方向：永不折叠） |
| M3 | `Init` 返回 read-only | "没有切换过就是 null" |
| M4 | `Resolve` 丢掉批准覆盖 | 三级优先级的**第一级** |
| M5 | `Resolve` 丢掉会话覆盖 | 三级优先级的**第二级** |
| M6 | `Resolve` 让配置的根压过会话 cwd | 根的来源次序 |
| M7 | `ResolveWorkspaceRoot` 不校验绝对性 | 加载期拒绝 |
| M8 | `ResolveWorkspaceRoot` 做归一化 | "只判绝对性、不改字" |
| M9 | 用 `Path.IsPathFullyQualified` 判绝对 | `C129` 的复用是否承重（Windows 上的分岔） |
| M10 | read-only 正文少句末句号 | 逐字正文（判据判整句） |
| M11 | workspace-write 正文不引用根 | 根确实进了正文 |
| M12 | `Quote` 不转义反斜杠 | 转义规则 1 |
| M13 | `Quote` 不转义孤立代理项 | 转义规则 3 |
| M14 | 配置缺省模式改成 workspace-write | schema 的 `.Default` |
| M15 | 无主体时仍渲染部署默认策略 | "没有会话就没有诊断" |
| M16 | 上下文注册到全局层 | 贡献挂在 `caller`（子 fiber）而不是全局 |

三条读法：

1. **M16 的牙齿在 `caller` 参数上**（`caller);` → `null);`）。它红的是 HMR 那条——
   `DisposesTheServiceAndContextContributionFromAChildFiber`。这条也是"注册到全局层"这个错误
   在本仓**唯一可观测**的形态：不传 `caller` 时插件照样工作，只是卸载之后贡献还在。
2. **M4 与 M5 必须分开**：三级优先级写成 `request.Mode ?? OverrideOf(session) ?? DefaultMode`，
   一个变异只打一级，红的是不同的判据（批准覆盖那条 / 逐会话那条）。把三级写成一行 `??` 链的
   风险正是"少一级也全绿"——除非每一级都有判据。
3. **M10/M11 能红是因为判据判整句**，不是判 `Contains("workspace-write")`。上游那三条 `it.each`
   断言的是**完整正文**，本仓照抄这个形状，所以少一个句号也会红。

### 六、这一片新学到的四条

1. **数上游判据的判据是 `^\s*it(\.skipIf|\.each|)\(`**，`it.each` 按行数展开。`grep -c "  it("`
   会同时漏掉 `it.skipIf` 与 `it.each`——§198 的"15 个"就是这么来的，而**少报的方向是"以为已全覆盖"**。
2. **`AwaitAsync` 不等子 fiber**（`C294`）：症状是冷构建首跑红、第二跑绿。这类"只在第一跑出现"的
   失败**不能**用"重跑一次就好"处置——判定依据只能是"改完之后冷构建首跑即绿"。
3. **AOT 警告会把"照抄上游"的最后一层遮掉**：`JSON.stringify` 的等价物在本仓不存在，是两条
   `IL2026`/`IL3050` 逼出来的手写实现（`C295`）。上游 API 名对得上，不等于语义对得上。
4. **Windows 上 `it.skipIf` 的那条不能被当绿**：上游"保留符号链接敏感的会话 cwd"在 Windows 上是**跳过**，
   本仓改成不碰磁盘的等价物（`/tmp/dsh-policy/lexical/link/..`），三个平台都真跑。

### 七、报数（第 72 次）与下一步

`dotnet build Dsh.slnx` **0 警告 0 错误（1 分 00 秒）**；受影响的四个工程全绿
（`Sandbox.Policy` **20 / 0**、`Architecture` **32 / 0**、`SystemPrompt` **103 / 0**、`AgentLoop` **179 / 0**）。
全仓 **5,339 通过 / 5 跳过 / 0 失败（5,344）**，**40 个测试工程**；批量 37 个工程 **5,134 / 5**，
撞 90 秒上限的 `Boot.Host` / `Llm` / `Loader` 按逐类/逐方法补回 **205**（31 ＋ 96 ＋ 78）；
本轮新事实：**`Boot.Host` 的 `BootTreeTests` 在类级拿到 0 条**（有汇总行、数字为 0），逐方法才拿到那 10 条
⇒ 这一族到此四连：整份 → 逐类 → 逐方法 → 同一条命令重试第二遍。规模 `src/` 37 工程 / **355** `.cs` / **91,471** 行、
`test/` 44 / **388** / **97,306** 行。

`ToolRuntime` 的四道 `ctx.get` 补齐了一道（`sandboxPolicy`），剩三道——`workingDirectory`（本仓有
`workspace/*` 事件但**没有判据可搬**）、`approval`（`C024` 自建）、`ptcRuntime`（无移植计划）。
所以 `guard/timeout-policy`（81 行 / 7 个 `it`）**仍只差** `tools/execute` 的 waterfall 与
`ctx.tools.get(name, agent)?.timeoutMs` 两样，`ptc.ts`（792）与 `agent-loop` 本体（1,731）仍是"整块等"。
⇒ 下一步要么动装配层，要么按 §198 的做法**先读 spec 的夹具**再挑片——**别按包名、也别按行数猜**。

## §200 候选实测：`interaction/user-approval` 是下一个自立片（只量不动手）

§199 收尾时账本写着"要么动装配层、要么先读 spec 的夹具再挑片"。这一节按后半句做：
**只量，不落代码**，把下一片的形状、缺口与风险先钉死。

### 一、`interaction` 五个包逐个量夹具

| 包 | src | spec | `it` 块 | 夹具（spec 顶部那几行） | 结论 |
|---|---:|---:|---:|---|---|
| **`user-approval`** | 403（310 ＋ 93） | 520 | **32** | `new Context()` ＋ `ctx.plugin(ApprovalService)`；agent 是手搭桩，只用到 `session.append` / `seq` / `eventAt`；policy 那半边用**真 `Session`** | **自立** ✅ |
| `permission-presets` | 554 | 669 | 32 ＋ 11 | 要 `SessionStore` ＋ `SessionProjectionRegistry`，且 `approvalDefault?: ApprovalPolicy` **值导入 approval** | 在 approval **之后** |
| `tool-ask-user` | 208＋ | 681 | — | 要工具注册（`ctx.tools.*`） | 等 `ToolRuntime` |
| `user-questions` | 2,236 | 903＋108 | — | 要 projection ＋ `timed-wait` | 更后 |
| `commands` | 1,368 | 676 | — | 要 `CommandRuntime` | 等装配层 |

⇒ **`user-approval` 先做**，而且它正好是 `ToolRuntime` 四道 `ctx.get` 的**第二道**（`approval`）——
本仓今天在 `C024` 里是**自建**的。这一片的意义是：把一个"自建决定"换成"有 32 条上游判据的移植"。

### 二、上游面（32 条分两摊）

- `describe('ApprovalService.request')` **21 条**：开回合前置条件（2）、fail-closed 与审计对（2）、
  借用同一个 request 对象（1）、append 之后观察者抛错要容纳（2）、append 失败要抛（1）、
  单决策槽与 `next()` 委派（2）、作用域派发（2）、抛错/非词表返回值归一（2）、
  取消四态（4）、每请求新 id（1）、HMR 摘监听器（1）、以及几条策略闸门。
- `describe('approval policy (the approval/policy fold)')` **11 条**：折叠、词表拒绝（在 append 之前）、
  无 schema 构造默认 `ask`、同步抛的 answerer 也归一、`never` 不咨询任何人、
  **`never` 在服务之前 prepend 的 answerer 面前也不可绕过**、会话覆盖双向压过部署默认、
  切换策略要排一条给下一步的模型可见消息、两条缓存安全上下文、随服务卸载。

几条最狠的（写实现时按这几条对）：

1. `borrows the exact readonly request for scoped dispatch and audit` —— 同一个对象既派发又记账，
   不是"复制一份字段"。
2. `contains an approval/asked observer throw after append and still completes the pair` ——
   **append 之后**的观察者抛错不能毁掉这一对（本仓 `Session.Append` 是否也这么宽容，要实测）。
3. `the gate decides FIRST even against an answerer registered BEFORE the service (prepend)` 与
   `never is unbypassable even by an answerer PREPENDED after the service mounts` —— 上游把这两条
   写在注释里："监听器形状的闸门做不到，只有服务自己的 request 路径能"。
4. `discards a late REJECTION after abort without an unhandled rejection` —— 取消之后**晚到的拒绝**
   不能变成未观察异常。

### 三、本仓缺口清单（逐项核到文件/行）

| 需要 | 现状 |
|---|---|
| `ApprovalPolicy` / `ApprovalOutcome` / `ApprovalRequestId` | **无** ⇒ 按 `SandboxMode` 的先例落 L4（`src/Dsh.Session/SandboxMode.cs` 就是模板：进日志的封闭词表落 L4） |
| 三条事件记录 | `KnownSessionEventTypes` 已登记 `approval/asked|decided|policy`，`format-v0-to-v1` 的 `ReleasedV0Keys` 也已按线格式校验，但**没有类型化 `record`** ⇒ 补三支 |
| 线格式编解码 | `Dsh.Session.Json` 里 `approval` **零命中** ⇒ 两个方向各加一支（不登记就"真落盘那一刻"才抛，`C252` 的形状） |
| `session.append` / `seq` / `eventAt` | 有：`Session.Append<T>` / `Seq: SessionLogOffset` / `EventAt(SessionSeq)` |
| `agent.inject(msg)` | 映射到 `IInbox.Append(InboxTarget, UserMessage)`（`InboxContract.cs:70`）——**选哪个 target 必须由判据钉住** |
| `scopeTarget(agent, agent)` | 有 `ScopedCarrier`（`C249`），调用点显式 `_ctx.Filtered(carrier.Admits)` |
| `ctx.waterfall(…)` | `EventService.Waterfall(Context? dispatch, name, args, next)` |
| `signal.addEventListener('abort', …)` | **没有**：本仓 `AbortSignal` 只有 `Token` / `IsAborted` / `Reason` / `ThrowIfAborted` ⇒ 用 `Token.Register`，并登记语言差异 |
| `systemPrompt.context({ name, order, text })` | `PromptService.Context(PromptContext, caller)`；`PromptOrders` 里 **`APPROVAL_POLICY = 115` 早就留好了** |
| `assemble({ agent })` 读 `contexts` | 有（`AssembleContext.Agent` 就是 §199 补的那格） |
| 消息来源 `{ kind: 'user-approval' }` | **要新登记**：`MessageJson.EncodeSource` / `ReadSource` 两个 `switch` 各一支（不登记 = 只有真落盘那一步才炸，`C252` 已咬过两次） |
| `extends Service` | 本仓没有 `Service` 基类 ⇒ 用 `Plugin` ＋ `Provide`（§199 已走通的那套） |

### 四、下一片的实现顺序

1. **L4 词表 ＋ 三条事件记录 ＋ 线格式**（`Dsh.Session` / `Dsh.Session.Json`）——先把"折叠"那 11 条的地基铺好。
2. **`src/Dsh.Approval`**：`ApprovalService`（`Plugin` ＋ `Provide`）、`Request` / `SetPolicy` /
   `OverrideOf` / `EffectivePolicy` / `Decide`。
3. **提示词贡献**：`approval:policy`，order 115，无会话时正文为空字符串（不是"不贡献"）。
4. **判据 32 条** ＋ 自有若干（`Token.Register` 的取消语义、`InboxTarget` 的选择、`Append` 的观察者宽容度）。
5. **变异 15 条起**，必打的三条：`callId` / `reason` 缺席时**不进载荷**（上游用条件展开而不是写 `null`）、
   `never` 闸门的位置（挪到派发之后）、取消竞速里"晚到的答案要丢弃"。

### 五、两条已知风险（先写在这里，免得落码时忘记）

1. **`agent.inject` 的落点**：上游是"排进下一步的模型可见输入"。本仓要选 `InboxTarget`——
   选错**不会红**，只会让切换通知出现在下一回合而不是下一步 ⇒ 必须有判据直接钉 target 的值。
2. **`never` 的不可绕过性**：上游的注释说明它只能由服务自己的 request 路径实现（监听器形状的闸门
   会被 `prepend: true` 的监听器排到前面）。两条判据（服务前/服务后各 prepend 一个 answerer）要**分别**打。

**报数不变**：这一节没有代码改动，全仓仍是 **5,339 / 5 / 0（5,344）**、40 个测试工程、差异 329 条。

## §201 B3.8c 第一步：`user-approval` 的词表、事件、线格式与服务本体（判据与变异待补）

按 §200 的实现顺序走完第 1–3 步，**判据与变异还没写**，所以这一节不宣布"片完成"，只记落成与两处实测。

### 落成

| 文件 | 行数 | 内容 |
|---|---:|---|
| `src/Dsh.Session/ApprovalVocabulary.cs` | 268 | `ApprovalRequestId`（名义 id）、`ApprovalOutcome` 四值 ＋ 落盘拼法、`ApprovalPolicy` 两值 ＋ 落盘拼法（照 `SandboxMode.cs` 的先例落 L4） |
| `src/Dsh.Session/SessionEvents.cs` | +78 | 三个事件名常量 ＋ `ApprovalAskedEvent` / `ApprovalDecidedEvent` / `ApprovalPolicyEvent` |
| `src/Dsh.Session/SessionEventSnapshot.cs` | +4 | 三条登记进 `ImmutableSurfaceTypes` |
| `src/Dsh.Session.Json/SessionEventJson.cs` / `SessionEventReader.cs` | +96 | 编解码各三支（`callId`/`reason` 按**缺席**写；`source` 按在不在场写） |
| `src/Dsh.Ai/Messages.cs` | +30 | `UserApprovalMessageSource`（`kind = user-approval`）＋ `MessageSources.FormOf` 一支 |
| `src/Dsh.Session.Json/MessageJson.cs` / `MessageReader.cs` | +8 | 来源的编解码各一支（不登记 ⇒ 策略切换那句通知在落盘那一刻才炸，`C252`） |
| `src/Dsh.Approval/ApprovalService.cs` | 421 | 插件声明（`Provide("approval")`）、`RequestAsync`、`SetPolicy`、`OverrideOf`、`EffectivePolicy`、静态 `SetApprovalPolicy`、`DecideAsync` 的竞速与容纳、`approval:policy` 上下文贡献 |
| `src/Dsh.Approval/ApprovalConfig.cs` / `ApprovalRequest.cs` | 96 ＋ 62 | 配置 schema 与请求载荷 |

`dotnet build Dsh.slnx` **0 警告 0 错误**；受影响的四个判据工程全绿（`Architecture` **32**、`Session.Json` **171**、`Session` **312**、`Persistence.Jsonl` **374**）。

### 两处实测（都不是设计，是发现）

1. **`Dsh.Session.Tests` 当场红了一条，而且红得对**：`EveryEventTypeIsEitherDetachedOrExplicitlyDeclaredImmutable`
   报 `ApprovalAskedEvent, ApprovalDecidedEvent, ApprovalPolicyEvent` **没有快照决定**。这正是那条护栏的用途——
   新增事件类型不登记，"脱钩静默失效且没有用例会红"。三个类型都是名义 id ＋ 字符串 ＋ 布尔的封闭记录，
   登记进 `ImmutableSurfaceTypes` 而不是补脱钩分支。
2. **`IAgent.Inject` 在本仓已经有了**（`AgentContract.cs:178`，契约同上游的"排进下一次前步、不唤醒"）。
   §200 写的"映射到 `IInbox.Append(NextStep, …)`"因此不必落地——但**它今天没有真实现者**
   （`ReactLoopAgent` 未落）⇒ "进了 next-step 且不唤醒"这半只有假代理能记录，真实现的判据随那一片补。
   这条记进 `C297`。

### 还差什么

判据 **32 条**（上游两个 `describe` 的 ~~21 ＋ 11~~ **20 ＋ 12**，全部 1:1——分项数 §202 已更正，总数 32 不变）、变异 **15 条起**、三本账的报数。
按 §200 的风险清单，两条必须打：`callId`/`reason` 缺席不进载荷；`never` 闸门在派发之前（服务前/服务后各 prepend 一个应答者）。

## §202 B3.8c 第二步：`user-approval` 的判据 39 条、线格式 18 条、变异 20 条（片收）

§201 落的代码这一节补齐牙齿。结论先说：**32 条上游判据全部 1:1 落地、7 条自有、18 条线格式、
20 条变异 20 红 / 0 绿 / 0 编译失败 / 0 挂住**，`Dsh.Approval.Tests` **39 / 0**、
`Dsh.Session.Json.Tests` 171 → **189**。片收。

### 一、先纠一个记了三节的分项数

§200 与 §201 一路把上游两个 `describe` 记成 **21 ＋ 11**。真值是 **20 ＋ 12**（总数 32 没错）。

```bash
# 错的口径：总数对，分项错
grep -cE "^\s*it(\.skipIf|\.each|)?\(" tests/approval.spec.ts        # 32
# 对的口径：按 describe 分组各自数
awk '/^describe\(/{name=$0} /^\s*it(\.skipIf|\.each|)?\(/{count[name]++} END{for(n in count) print count[n], n}' tests/approval.spec.ts
#   12 describe('approval policy (the approval/policy fold)')
#   20 describe('ApprovalService.request')
```

**教训：总数对不代表分项对。** 21 ＋ 11 与 20 ＋ 12 都是 32，任何"合计等于 32"的自检都抓不出来；
只有按 `describe` 分组重数一次才露。以后凡是要在文档里写分项（判据归哪个 `describe`、哪一片吃了几个 `it`），
**必须按分组数，不能拿总数减去记下来的另一项**。

落成：

| 文件 | 行数 | 判据 | 构成 |
|---|---:|---:|---|
| `test/Dsh.Approval.Tests/ApprovalRequestTests.cs` | 695 | **23** | 上游 `describe('ApprovalService.request')` **20 条 1:1** ＋ 3 条自有 |
| `test/Dsh.Approval.Tests/ApprovalPolicyTests.cs` | 430 | **16** | 上游 `describe('approval policy …')` **12 条 1:1** ＋ 4 条自有 |
| `test/Dsh.Approval.Tests/Harness.cs` | 300 | — | 假代理 ＋ 装配 ＋ 审计读取 |
| `test/Dsh.Approval.Tests/GlobalUsings.cs` | 1 | — | `global using Xunit;` |
| `test/Dsh.Session.Json.Tests/ApprovalEventJsonTests.cs` | 221 | **18** | 11 个方法（两张 `[Theory]`） |

### 二、7 条自有判据各自钉住哪个实现分支

上游没有它们，不是因为上游漏了，而是**那个差别在 JS 里构造不出来**。逐条写清楚是哪一行：

| 判据 | 钉的实现分支 | 上游为什么没有 |
|---|---|---|
| `Request_AcceptsASynchronousOutcomeFromAnAnswerer` | `SettleAsync` 的 `case ApprovalOutcome direct:` | JS 的 `waterfall` 返回值可以是**裸值**，不需要那一支 |
| `Request_AcceptsAnOutcomeBoxedInsideATaskOfObject` | `Task<object?>` 的解箱那一句 | 上游 `await` 自动穿透 Promise，`Promise<Promise<T>>` 摊平成一层 |
| `Request_NormalizesACastEnumerationOutsideTheVocabulary` | `Normalize` 的 `ApprovalOutcomes.All.Contains(outcome)` | **`(ApprovalOutcome)7` 是"类型正确、词表之外"的合法 C# 值**，JS 里连"类型正确"这半都不存在 |
| `SetPolicy_StatesBothDirectionsInTheSwitchNotice` | 通知正文按方向取 `never→ask` / `ask→never` 两条 | 上游只判了一个方向 |
| `SetPolicy_WritesNoPolicyEventWhenTheValueIsUnchanged` | `SetPolicy` 开头"值没变就返回" | 上游没判幂等 |
| `Context_ContributesEvenWhenThePromptServiceArrivesAfterTheService` | `C294` 的**反方向**（提示词服务后挂 ⇒ 延迟注入那条 fiber 也得贡献） | 上游 cordis 的 `inject` 连后代一起等，不存在这个窗口 |
| `Request_AnAlreadyAbortedSignalOutranksTheNeverPolicy` | 两个提前返回的**先后**（`signal.IsAborted` 在 `never` 之前） | 上游没有"策略 ＋ 信号"同时到场那条 |

前三条是同一件事的三个面：**JS 的值只有一个"是什么"，C# 的值有三个"装在什么里"**（裸值 / `Task` / 装箱）。
第三条尤其值得记——它比上游多出一种越界方式，而多出来的那种恰恰是**唯一不需要撒谎就能构造出来的**。

### 三、线格式那 18 条为什么住在 `Dsh.Session.Json.Tests`

上游那条判据（`describe('ApprovalService.request')` 的第 4 个 `it`："可选键缺席时不进载荷"）
判的是**写出去的字节**。本仓如果只在强类型事件上判，`callId` / `reason` 的缺席**永远读不到**——
`ApprovalAskedEvent(null, null)` 和"键在、值是 null"在 C# 里是同一个对象。

于是三条变异各自落在不同层，缺一层就有一条打不出来：

- **M3**（`ApprovalService` 构造事件时不传 `CallId`/`Reason`）⇒ 值丢了，`R_FAIL_CLOSED` / `R_BORROW` 红；
- **W1**（`SessionEventJson` 无条件写两个键）⇒ 值没丢，键多了，只有 `Encode_AskedWritesIdAndToolNameAndOmitsTheAbsentOptionals` 红；
- **W2**（把 `reason` 写在 `callId` 前面）⇒ 键集合一模一样，只有 **顺序** 变了 ⇒ 只有 `Encode_AskedWritesTheOptionalsInTheUpstreamOrder` 红。

W2 那一条是本片唯一"判据判的是字节顺序"的地方：上游的字段顺序就是契约（`C295` 的转义之外，
位置也是），而它在 C# 里没有任何类型层面的表达。

**18 次执行 = 11 个方法**，其中两张 `[Theory]`：结局四值、策略两值。

### 四、夹具：`Session` 是封闭类型，假会话造不出来

上游 spec 的 `fakeAgent` 自己拼一个 `{ seq, eventAt, append }` 字面量，连 `Session` 都不需要。
本仓 `Session` 是封闭类型 ⇒ 夹具只能给**真会话**。两处因此改了路子：

1. **"观察者抛错"与"append 失败"必须走 `SessionStore.Create`。** 只有经存储出来的会话才挂发布钩子；
   裸 `Session.Create` 的 `Append` 不会调监听器 ⇒ 那两条判据在裸会话上是**哑的**（绿而没牙齿）。
   为此 `Harness.StoreMountedAsync()` 与 `TestAgent(rawId, session, seed)` 第二个构造才存在。
2. **"append 在提交点之前失败"只能用重入守卫造。** 上游用磁盘写失败；本仓审批载荷没有可失败的校验。
   做法是在 `session/event` 分发里再 `RequestAsync` 一次 ⇒ `Session` 在日志增长之前抛 `cannot reenter`。
   判据同时判两件事：**抛了**，且**日志里没有半边**（`Assert.Empty(Harness.Audit(session, 1))`）。
   后一半才是牙齿——只判"抛了"的话，一个"先写 asked 再抛"的实现在同一条断言下是绿的。

`C299` 记的就是这一条：**失败面是造出来的，不是遇上的**。造出来的失败面要额外证明"它落在提交点之前"，
否则整条判据只是在判"我造的那个失败"。

### 五、20 条变异的判决表

两个源目录（`src/Dsh.Approval` ＋ `src/Dsh.Session.Json`）、两个 suite
（`approval` 39 条 / `wire` 189 条）。先基线绿，再拍 pristine，改完 `--no-incremental` 重建，跑重建出来的那个 exe，
输出重定向到文件。

| 变异 | expected-hit | 判决 |
|---|---|---|
| M1 `RequestAsync` 删掉"必须在打开的回合里" | `R_THROW_IDLE` `R_THROW_CLOSED` | RED |
| M2 `HasOpenTurn` 忘掉 `turn/end` 分支 | `R_THROW_CLOSED` | RED |
| M3 asked 事件不带 `callId`/`reason` | `R_FAIL_CLOSED` `R_BORROW` | RED |
| M4 decided 事件用新 id（配对断掉） | 4 条 | RED |
| M5 `never` 闸门挪到派发之后 | `P_NEVER` `P_PREPEND` | RED |
| M6 已中止信号的提前返回删掉 | `R_ABORTED` `P_ABORTED_NEVER` | RED |
| M7 信号赢了之后结算成 `rejected` | `R_MID_ABORT` `R_LATE_REJECT` | RED |
| M8 `SettleAsync` 的"同步结局"分支删掉 | `R_SYNC_OUTCOME` | RED |
| M9 `Task<object?>` 一律当"没有决定" | `R_BOXED_OUTCOME` | RED（第一遍 TIMEOUT，单跑复现） |
| M10 `Normalize` 恒等 | `R_CAST_ENUM` | RED（同上） |
| M11 派发处的同步抛不接 | `P_SYNC_THROW` | RED |
| M12 作用域载体的键用 `agent.Id` | `R_BORROW` `R_SCOPES` `R_KEYED` | RED |
| M13 派发不过作用域过滤器 | `R_SCOPES` `R_KEYED` | RED |
| M14 `SetPolicy` 去掉"值没变就返回" | `P_NOTICE` `P_IDEMPOTENT` | RED |
| M15 `OverrideOf` 改成第一条赢 | `P_FOLD` `P_OVERRIDE` | RED |
| M16 上下文恒渲染 `ask` 正文 | `P_COMPLETE` `P_LATEST` | RED |
| M17 无装配主体时渲染 `ask` 正文 | `P_COMPLETE` | RED |
| W1 编 asked 时无条件写两个可选键 | `W_ABSENT` | RED |
| W2 编 asked 时先写 `reason` 再写 `callId` | `W_ORDER` | RED |
| W3 读 decided 时越界结局落回 `unavailable` | `W_DECODE_OUTCOME` | RED |

**两处"判据写错、实现没错"：**

1. **M7 的 `expected-hit` 第一版是猜的（4 条），实测只命中 2 条。** 已中止的信号在 `DecideAsync` 开头就返回了，
   根本走不到竞速那一行 ⇒ 那两条靠 M6 打。处置是**把 expected 改成实测的 2 条并写明理由**，
   不是删掉那两条预期、也不是为了"命中数好看"放过。`expected-hit` 是猜测、`failed` 是事实，不等就要当场解释。
2. **M9 / M10 第一遍报 TIMEOUT。** 单跑各自 RED、有汇总行、`expected-hit` 非空 ⇒ 不是判据的问题，
   是 `subprocess.run(timeout=)` 只结束 python 这一侧看到的句柄，**孤儿 `testhost.exe` 占着文件**
   让**下一条**变异也拿不到汇总行。脚本 TIMEOUT 分支补 `taskkill /F /IM testhost.exe` 收尸。
   这正是"挂住会传染"的老账（§195 M12 那一族），这一片第一次把它写进脚本而不是靠人肉善后。

**两条故意不写的**（写进脚本头，免得下次有人以为是漏了）：

- **取消竞速里 `TrySetResult` 换成 `SetResult`。** `settled.Task` 在 abort 时已经完成，`SetResult` 抛在
  `ContinueWith` 的续体里并被丢弃 ⇒ **一条判据都不会红**。"晚到的答案被丢弃"在这个承载物上由构造保证，
  可观察的那一半改成 M7（结算成什么）与 M6（要不要先看信号）。
- **`MessageJson` 删掉 `user-approval` 那一支。** 它会落进 `_` 默认臂并**抛**，那条判据必然红——
  这不是"判据有牙齿"的证据，是"根本没编出来"。写进表只会记一条噪音。

### 六、登号 C296–C301

| 编号 | 事由 | 判据落点 |
|---|---|---|
| `C296` | 上游的 `ApprovalRequestEvent` 与 `ApprovalRequest` 合成一个：本仓没有跨进程审批面 | `ApprovalRequestTests.cs` |
| `C297` | 越界策略抛 `ArgumentOutOfRangeException` 而不是 `TypeError`，但那句话仍要判据钉住 | `ApprovalPolicyTests.cs` |
| `C298` | `IAgent.Inject` 今天没有真实现者：那半契约只有假代理能记录 | `ApprovalPolicyTests.cs` |
| `C299` | "append 在提交点之前失败"只能用重入守卫构造 | `ApprovalRequestTests.cs` |
| `C300` | 监听器读不到分发载体：作用域键的判据改判**后果** | `ApprovalRequestTests.cs` |
| `C301` | "unhandled rejection"在 .NET 没有对等物 | `ApprovalRequestTests.cs` |

`C300` 值得单独说一句：上游 `carrierKeyOf(this) === agent` 判的是**分发载体本身**，本仓的 `EventCallback`
只收参数数组、读不到载体 ⇒ 改成判键的**后果**：自己收得到、祖先收得到、**同一个 id 的另一个代理收不到**。
最后一格才是牙齿（M12 把键换成 `agent.Id` 时正是它红）。

`C301` 同理：一条没人 `await` 的失败任务只在 GC 时触发 `TaskScheduler.UnobservedTaskException`，
既不崩也观测不到 ⇒ 该判据只判可观测的一半（结局仍 `cancelled`、审计仍一对）。

### 七、报数（第 73 次）

`dotnet build Dsh.slnx` **0 警告 0 错误（1 分 36 秒）**。

逐工程直接跑 exe、`cwd` 钉仓库根、输出重定向到文件、超时按镜像名 `taskkill`：

- **38 格一次拿到汇总行**：`Total 5,252 / Failed 0 / Skipped 5`；
- 三个撞上限的按降级链补回：`Dsh.Llm.Tests` 类级 **6 类一次过**（20＋17＋18＋3＋17＋21 = **96**）、
  `Dsh.Scope.Tests` 类级 2 类（11＋11 = **22**）、`Dsh.Boot.Host.Tests` 类级 4＋9＋4＋4 再降
  `BootTreeTests` 逐方法 = **31**；
- 两个夹具 exe（`LeaseHolder` / `ProfileInitRacer`）照旧 `NO-SUMMARY(exit=2)`。

`5,247 ＋ 96 ＋ 22 ＋ 31 = 5,396`；**41 个测试工程 / 5,396 通过 / 5 跳过 / 0 失败（5,401）**。
与第 72 次对撞：**只动两格** —— `Dsh.Approval.Tests` **39 / 0**（新工程）、`Dsh.Session.Json.Tests`
171 → **189**，其余 39 格逐位一致（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、
`AgentLoop` **179 / 0**、`Tools` **178 / 0**、`SystemPrompt` **103 / 0**、`Architecture` **32 / 0**、
`Cordis` **55 / 0**、`Loader` **78 / 0**、`Sandbox.Policy` **20 / 0**）。

⚠️ **这一轮的新事实：有汇总行、数字也可以是错的。** `Dsh.Boot.Host.Tests` 整份跑**当场**给了
`Total: 20, Failed: 0, Skipped: 0`（基线 31），exit=0、没有 TIMEOUT、没有残缺的痕迹——
**唯一能判它的是"这一格的数不等于基线"**。这是这一族第五种形态：整份挂住 → 逐类挂住 → 逐方法挂住 →
重试第二遍就好 → **给了一个小一号的数**。四连不够，判据只有一条：**每格等于基线**。

⚠️ **降级链的脚本自己错过一次**：第一版按"四个空格开头"过滤 `-list classes` 的输出，
而 xunit v3 的 `-list` **没有缩进、行尾带 `\r`** ⇒ 拿到 0 个类、整条降级链空转（打印"降到类级：0 个类"
然后相加得 0）。**`-list` 能跑通说明发现阶段是好的**，但"能跑通"与"解析出东西"是两件事——
循环里要断言单位数 > 0。

### 还差什么

B3.8c 收。B3 的脊柱上只剩三块整的：`tools/index.ts`（`ToolRuntime` 1,185 行，要真 `Context`、会话日志与审批面）、
`ptc.ts`（792 行，无计划）、`agent-loop` 的 `create` 族（只差 `ReactLoopAgent`）。
**`approval` 这一片两端都齐了**（请求侧 `RequestAsync`、决策侧 `DecideAsync`、策略侧 `SetPolicy` ＋ 上下文贡献），
缺的是"**谁在生产请求**"——那件事长在 `ToolRuntime` 上，等它那一片接。

## §203 B3.9a：`ToolRuntime` 的注册表半边（判据 30 条、变异 17 条 17 红、`C302`–`C306`）

§202 收尾时把"下一片"缩到一个名字上：审批那一片缺的不是实现，而是「**谁在生产请求**」——那件事长在
`ToolRuntime` 上。这一节落它的**前半**：注册表视图 ＋ 执行的第一步。

结论先说：`Dsh.Tools.Tests` 178 → **208 / 0**（本片 **+30**），上游两条 spec 的 18 条 1:1 落地、
`tools.spec.ts` 6 条 1:1、`ptc.spec.ts` 2 条提前落、**自有 4 条**；**17 条变异 17 红 / 0 绿 /
0 编译失败 / 0 挂住**，每条 `expected-hit` 非空。片未收——管线那半在后片（`C304`）。

### 一、为什么能先切一半：读夹具定界，不按行数猜

上游 `packages/core/tools/src/index.ts` **1,993 行**。切法不是按包名（只有一个包）、也不是按行数，
而是读两条 spec 顶部的夹具：

```ts
async function mount(): Promise<Context> {
  const ctx = new Context()
  await ctx.plugin(SystemPrompt, {})
  await ctx.plugin(ToolRuntime)
  return ctx
}
```

两步。没有代理循环、没有会话日志、没有审批面。而执行管线的判据（`describe('scoped execution dispatch')` 13 条）
要「策略 ＋ 审批 ＋ 沙箱 ＋ 调度器」四样同时在场。**同一个文件里有两条自立门槛不同的半边**，
按行数或包名都切不出来，只有读夹具能——这条读法 §198 已经用过一次，这次是它的正例。

### 二、`caller` 这一刀：cordis 的服务是代理，CLR 的实例不是（`C303`）

这一片唯一一处「结构上不得不与上游不同」的地方，也是首跑 16 红里 10 条的共同原因。

上游 `class ToolRuntime extends Service`，`super(ctx, 'tools')` 在 cordis 里装的是一层**代理**：

```ts
// vendor/cordis/src/service.ts
const tracker: Tracker = { associate: name, property: 'ctx' }
self.ctx = ctx
defineProperty(self, symbols.tracker, tracker)
```

tracker 声明的就是「`ctx` 这个属性按**访问者**替换」——同一个实例被任何上下文取到，方法体里的
`this.ctx` 都是**那个取它的**上下文。于是 `scope.ctx.tools.register(...)` 里的 `this.ctx` 自动是作用域的 ctx，
注册自然落进那一层，`scopeOf(this.ctx)` 也读得到作用域键。

本仓 `Provide` 的是**单实例**（状态必须共享，否则作用域里的注册谁也看不见），而 CLR 上没有「按访问者换属性」。
于是「落哪一层」只能由调用方点名 ⇒ 四个写入口收一个**必填**的 `Context caller`，另加
`ToolScope At(Context)` 提供上游 `ctx.tools` 形状的转发视图（四个一行薄壳，校验全在被转发的那一侧）。

**不给默认值，这一条是踩出来的。** 第一版写 `Context? caller = null`，于是 `caller ?? _ctx` 在漏传时
**静默落进全局层**——首跑 16 红里有 10 条就是这么红的（症状：作用域注册被全局视图看见、
作用域上的 `restrict` 报「要求在作用域里」）。现在这条由 **M1** 钉住：把 `caller` 换成 `_ctx`，
**13 条判据同时红**。

### 三、判据账（按 `describe` 分组各数一遍）

| 上游 spec | `describe` | 上游 | 本片 1:1 | 处置 |
|---|---|---:|---:|---|
| `scoped.spec.ts` | `scoped tool registration` | 5 | **4** | 1 条类型级 |
| `scoped.spec.ts` | `restrict()` | 5 | **5** | — |
| `scoped.spec.ts` | `restrict() over an inherited scope layer` | 3 | **3** | — |
| `scoped.spec.ts` | `scoped execution dispatch` | 13 | **0** | 整段管线，后片（`C304`） |
| `execution-mode.spec.ts` | `ToolRuntime.executionMode` | 10 | **6** | 4 条各自的理由见下 |
| `tools.spec.ts` | `ToolRuntime.get` | 2 | **2** | — |
| `tools.spec.ts` | `ToolRuntime` | 89 | **4** | `preserves deferred loading…`／`registers tools, exposes schemas…`／`returns isError results for unknown tools and throwing tools`（**一拆二**） |
| `ptc.spec.ts` | — | — | **2** | 保留名注册拒绝（370–371）／`resolveMaxParallelSubCalls` 守卫（1996），**提前落** |

**自有 4 条**：`RegisterRejectsANonPositiveTimeout`（注册表自己的守卫，与 `defineTool` 那层的文案不同）、
`SchemasDetachTheParametersTheyHandOut`（`C302` 的替换，见第四节）、
`AScopedProjectionOnlySeesThatScopesSurface`（作用域投影的**正对照**）、
`ADeploymentDefaultOfPtcCollapsesModelDirectCallsButNotNestedOnes`（折叠的两个方向）。

**`executionMode` 那 4 条不成立的四条各不相同**，不能混成一句"类型级"：

1. `keeps final-result observers synchronous`（`scoped` 5 条之一）：判的是 `Events['tools/result']`
   的回调返回类型是 `undefined` 而不是 `Promise`。本仓 `EventCallback` 的返回类型本来就不是 `Task` ⇒ **结构上恒真**。
2. `ToolExecutionMode is the object-tagged union`：`{kind:'parallel'} | {kind:'exclusive'}` 两个事例都不带载荷
   ⇒ 本仓用枚举（先例：`InboxTarget`、`programFormat`）。
3. `treats a truthy non-boolean raw result as exclusive`：`'yes'` 这个中间态在 `Func<object?, bool>` 上**不可表达**（`C305`）。
4. `isConcurrencySafe never reaches the model-facing schemas() projection`：由**组合**保证（`C302`），
   换成参数表脱钩那条自有判据。
5. （第 5 条）`classifies invalid … arguments as exclusive without throwing`：等价物在 `DefineTool.Create`
   的包装里（`Validate(args).Count == 0 && concurrencySafe(args)`），本片不重复；它的在场有旁证——
   M11（`classify(null)`）会连带让 `ReturnsParallelOnlyForAnExplicitTrueClassifier` 红，因为 `Validate(null)` 抛。

### 四、`schemas()` 交出去的必须是**脱钩**的参数表

上游 `schemaOf(definition, detachParameters)` 两个消费者给的答案不同：`schemas()` / `sdkSchemas()` 传 `true`，
提示词提供者传 `false`（装配那一侧自己会再拷一次）。本仓照搬这个分叉，而且它**不是可省的**：

- `defineTool` 在创建时快照参数（`C305`），**裸注册不会**——上游
  `it('requires every raw registration to declare its canonical output')` 说明裸注册是一等路径。
- 所以判据只能用**裸注册**做：`Tool("raw") with { Schema = new ToolSchema(..., 参数表) }`，
  取一份 `Schemas()`，再改内层那个字典，断言**交出去那份没变**、且**注册表里那份变了**（正对照）。
  M14（`detach: false`）与 M15（深拷贝退化成浅拷贝）各打一边，都只红这一条。

深拷贝本身搬了家：`Dsh.SystemPrompt.ToolParameters.Snapshot` → `Dsh.Ai.JsonValues.Snapshot`（`C306`）。
两个消费者分居 `Dsh.Tools` 与 `Dsh.SystemPrompt`，**共同的唯一**项目引用是 `Dsh.Ai`（`ToolSchema` 就在那儿）；
写第二份会让"深拷贝到什么深度"有两个答案。

### 五、17 条变异的判决表

两个源目录（`src/Dsh.Tools` ＋ `src/Dsh.Ai`）、一个 suite（`tools`，208 条）。先基线绿，再拍 pristine，
改完 `--no-incremental` 重建，跑重建出来的那个 exe，输出重定向到文件。

| 变异 | 打在哪儿 | 实测红 |
|---|---|---|
| M1 `Layered` 落回 `_ctx` | 层的归属 | **13 条**（作用域注册／遮蔽／撤销／五个 `restrict`／继承层／作用域投影） |
| M2 自己的注册也过过滤 | `ToolBuild` 的 own 分支 | 3（`KeepsTheChildsOwn…`、`RestrictMasks…`、`RestrictAppliesToTheLive…`） |
| M4 一层多条过滤只看第一条 | `ToolLayer.Admits` | 1（`RestrictionsIntersect…`） |
| M5 保留名不拒 | `Register` | 1 |
| M6 `timeoutMs` 非正数不拒 | `Register` | 1 |
| M7 重名文案两级对调 | `ToolLayer` 构造器 | 1 |
| M8 折叠判别式写成 `nested` | `Collapses` | 1 |
| M10 `executionMode` 不接分类器的抛 | `try/catch` | 1 |
| M11 `executionMode` 不给分类器参数 | `classify(exec.Arguments)` | 3 |
| M12 未知工具的错误码换掉 | `ToolNotFoundError` | 1 |
| M13 失败内容不带 `Error: ` 信封 | `Fail` | 2 |
| M14 `schemas()` 不脱钩 | `SchemaOf(detach:)` | 1 |
| M15 深拷贝退化成浅拷贝 | `JsonValues` | 1 |
| M16 投影时丢掉 `deferLoading` | `SchemaOf` | 1 |
| M17 `maxParallelSubCalls` 守卫删掉 | 构造函数 | 1 |
| M18 注册句柄不撤销 | `Layered` 的返回值 | 1 |
| M19 可命名集合换成全部已知名字 | `ToolViewBuilder` 的返回 | 1 |

**两处 `expected-hit` 比实测少一格**（按纪律记事实，不改预期去凑）：
M2 多红了 `RestrictAppliesToTheLiveGlobalRegistry…`（自己那一层的注册被过滤 ⇒ 它那两条 `*-local` 消失）、
M11 多红了 `ReturnsParallelOnlyForAnExplicitTrueClassifier`（`Validate(null)` 抛 ⇒ 一律独占）。

**故意不写的**（`mutate_toolruntime.py` 文件头逐条写了理由）：
① `presentAs` 与 `guard` **一条判据都打不到**——上游它们的裁决在 `scoped execution dispatch`（守卫在管线里才被裁决）
与 PTC 传输那半边，本片不落 ⇒ 删掉 `presentAs` 的冲突检查、`Guard` 的 `notify: false`、
`ToolLayer.IsEmpty` 里的 `Mode is null`，一条都不红。这是「本仓此刻不可观测」，记 GREEN、不计覆盖。
② `ToolNotFoundError` 的 `reachableFrom` 文案同理（只有 PTC 折叠才产出）。
③ `compiles the readonly filter values at registration` 与 `applies snapshotted filters to the live global registry`
两条**没有变异**：要改 `CompiledToolRestriction` 的语义才红，那不是一行替换，判据留着但本表不假装覆盖。

### 六、缺口登记（`C302`–`C306`）

| 号 | 一句话 |
|---|---|
| `C302` | 继承 → 组合：`ToolDefinition` 持有 `ToolSchema` 一份，`Name` 是转发属性 |
| `C303` | cordis 服务是「按访问上下文换 `this.ctx` 的代理」；本仓单实例 ⇒ 写入口必须显式 `caller` |
| `C304` | 本片只落注册表半边：管线 13 条、`presentAs` 非 native 分支、`reachableFrom` 文案整段缺席 |
| `C305` | 「真值但不是布尔」的分类器结果不可表达 ⇒ 一条上游判据无落点 |
| `C306` | `snapshotJsonValue` 落进 `Dsh.Ai`（两个消费者唯一的共同引用） |

### 七、这一片留给下一片的

- **`ExecuteAsync` 的六段管线**（pre / guard / around / post / finalize / result）＋ 六种规范化：`C304` 的主体，
  上游 `tools.spec.ts` 那 89 条里的绝大多数、`scoped.spec.ts` 的 13 条都在这里。
- **`guard` 的注册语义**已经落了（`ToolLayer.GuardReason`、`notify: false`），但没有一条判据 —— 裁决点全在管线。
- **`presentAs` 的 PTC 分支**：要 `ctx.ptcRuntime`、SDK 与折叠两段提示词。
- 剩下整块：`ptc.ts`(792)、`agent-loop` 本体 1,731 / `agent` 510 / `agent-default-model` 97 /
  `guard/timeout-policy`(81，只差 `tools/execute`)。

## §204 B3.9b：`ToolRuntime` 的执行管线六段（判据 19 条、变异 15 条 15 红、`C307`–`C311`）

§203 收尾时把"下一片"写死在 `C304`：管线那半边不是可选项，审批那片缺的"谁在生产请求"就长在这里。
这一节落它。

结论先说：`Dsh.Tools.Tests` 208 → **227 / 0**（本片 **+19**），**15 条变异 15 红 / 0 绿 /
0 编译失败 / 0 挂住**。片**未收**：`finalizeContent` 与 `projectContent` 两条能力面没有判据能装
（第六节），`presentAs` 的 PTC 分支、`tools/execute` 包装器换信号仍留给超时策略那片。

### 一、六段折成四步，但"下一步是什么"必须显式

上游 `execute()` 的顺序是：`pre-execute` → 审批 `ask` → 守卫 → `dispatch`（环绕 ＋ 工具体）→
`post-execute` → 收尾（投影 ＋ `finalizeContent` ＋ 物化）→ 通知 `tools/result`。它把
`prepare` 的产物做成一个联合：`ready` / `dispatch` / `post-result` / `final-result`，`execute`
按它 switch。本仓照搬这个形状：

```csharp
private enum StepKind { Ready, Dispatch, PostResult, FinalResult }
private sealed record ScheduledStep(StepKind Kind, ToolRunContext Run, ToolExecutionResult? Result);
```

于是 `ExecuteAsync` 只有四行形状：

```csharp
var prepared = await PrepareExecutionAsync(exec);
switch (prepared.Kind)
{
    case StepKind.Dispatch:
    {
        var dispatched = await DispatchExecutionAsync(prepared.Run);
        return dispatched.NeedsPostExecute
            ? await FinalizeExecutionAsync(prepared.Run, dispatched.Result)
            : FinishExecution(prepared.Run, dispatched.Result);
    }
    case StepKind.PostResult: return await FinalizeExecutionAsync(prepared.Run, prepared.Result ?? throw MissingResult());
    default:                   return FinishExecution(prepared.Run, prepared.Result ?? throw MissingResult());
}
```

**为什么值得照搬这个"绕"的形状**：它是"这条调用走到哪一步"的唯一可陈述答案。写成一串 `await`
之后，"策略瀑布自己抛 ⇒ 跳过 post-execute"（`NeedsPostExecute: false`）这个分支就只能藏在
`try/finally` 的嵌套里，而它恰恰是本片**唯一**一条"两种失败必须分开"的语义（见第三节）。

**取消检查出现三次**，位置各有理由，写进注释而不是让读者猜：进闸门之前（工具体从没跑过 ⇒
`ABORTED_BEFORE_DISPATCH`）、审批回来之后（审批被撤回等于这次调用被撤回）、守卫之后（策略跑得久，
期间调用方可能已经放弃）。**已经开始的工具体不放弃**：跑到静默再换结论，`finally` 里既摘信号注册、
又把包装器给的那条信号换回去（环绕包装器在 `next()` 之后还会以为自己写的那个字段是自己写的）。

### 二、两个决定不能是联合，一个联合不能当约束（`C307` / `C308`）

**`PreToolDecision` / `PostToolDecision` 第一版是按联合写的，一条判据都过不了。** 两级瀑布的监听器
签名是 `Func<object?[], object?>`——决定要**穿过 `object?` 边界**回到运行时。联合是值类型、靠隐式
转换进出，装箱之后只剩 `Value` 与标签，`case PreToolDecision.Deny deny` 不命中（事例不是子类）。
上游 `instanceof` 的能力前提是"事例是子类或对象身份"，联合两条都不满足 ⇒ 落成 `abstract record`
＋ `sealed record` 派生事例，并登记进 `UnionShapeTests.MustNotBeUnions`（加联合是一次显式决定，
**加进"不许是联合"也必须是一次显式决定**，否则下一个人会以为是漏改）。

**`MarkCanonical<T>(T result) where T : ToolExecutionResult` 报 `CS0701`**——联合不能作泛型约束。
去掉约束之后撞第二层：`case T direct` 对判据里**手写**的 `ToolExecutionResult.Success` 不命中
（编译器由隐式转换生成的那一支才是"联合值"）。处置：`MarkCanonical(object, object)` ＋
`ConditionalWeakTable` 按引用记账，另加 `SettleResultAsync` 认三支（联合值 / `Success` 事例 /
`Failure` 事例）各走各的物化。

### 三、判据账（19 条）

| 组 | 条数 | 内容 |
|---|---:|---|
| `pre-execute` 的作用域过滤与守卫顺序 | **5** | 作用域只闸自己的代理（`seen == ["a"]`）／守卫在瀑布之后且重复注册各自撤销／全局守卫单调复合／先注册的守卫能被迭代到／作用域守卫替换"同一代最后一条"要延后一轮 |
| 身份与参数 | **2** | 一条管线里令牌与物化参数只算一次／非无损 JSON 参数在**策略之前**失败且只发一次作用域结论 |
| `post-execute` 的三支 | **5** | 抛错的工具仍进 post 与最终观察者／`block` 变错误并丢掉工具攒的上下文／`block` 只暴露它自己给的上下文／替换值要走工具自己的输出契约／替换值违约变 `INVALID_TOOL_OUTPUT` |
| `ask` 与审批接缝 | **2** | 没有审批服务时的降级文案／四批复各映射一个决定 |
| 取消 | **4** | 派发前取消选 `ABORTED_BEFORE_DISPATCH` 且策略一圈没看见／工具体开跑之后取消换结论但保留上下文／**包装器不调 next 自造结论**仍按派发前结算／**取消不覆盖工具自己的失败结论** |
| 折叠 | **1** | PTC 模式下模型直呼在策略之前终止（正对照：嵌套派发照常过策略） |

上游对应：`scoped.spec.ts` 的 `describe('scoped execution dispatch')` 那 **13 条**里 **9 条**按字面搬
（pre 5 ＋ 取消 2 ＋ 身份/参数 2），另 **4 条测的是 JS 的属性取值器**（`get arguments() { reads += 1; throw }`、
"值中途漂移"、"读了几次"）——本仓 `ToolExecutionInput` 是记录，那些状态**构造不出来**（`C311`）。
`tools.spec.ts` 的执行段搬了 6 条（抛错 / `block` / 替换值 / 替换违约 / `ask` 两条）。
**自有 4 条**各自消除一处双闸门或哑变异，理由写在第四节。

### 四、这一片最贵的三课

**① 双闸门：上游自己写了两遍同一件事，判据必须判"事件在哪儿发生"。**
取消的结算在派发段末尾（`callerCancelled && !isError` ⇒ `cancellationResult`）与收尾段末尾各有一道，
**上游也是两道**。于是"M7 删掉派发段那一道"第一轮**绿**——收尾段会把同一个成功结论再换一次，最终
结论看起来一模一样。处置不是删一处，而是把判据钉在**分发点上**：

```csharp
_ = ctx.On(ToolEvents.PostExecute, args =>
{
    postCodes.Add((((ToolExecutionResult)args[1]!).Value as ToolExecutionResult.Failure)?.Error.Info?.Code);
    return ((Func<object?>)args[^1]!)();
});
…
Assert.Equal([ToolOutcomes.AbortedBeforeDispatchCode], postCodes);
```

同理 `block` 那条：原本只有"没给上下文 ⇒ 一个都没有"，而"把工具攒的也漏出来"在两支上产出**完全
相同**的结论 ⇒ 哑判据。补一条"block 自带一条上下文 ⇒ 结论里只有那一条"，M10 才咬得住。

**② 哑变异：换参数结论不变，等于没变异。** M10 第一版是
`block.AdditionalContexts is { Count: > 0 } ? [.. block.AdditionalContexts] : null` →
`block.AdditionalContexts`：对非空输入两者同形，**绿**。改成"合并工具那条"才红。
这是老教训的第二次显形（§194 M18），这次把它写进脚本头的判据：**先问"这两种写法在哪些输入上分岔"**。

**③ 判据会挂住，而挂住比红更贵。** M2（把 `pre-execute` 的最内层翻成拒绝）第一轮是 `TIMEOUT`：
`ACallCancelledAfterTheBodyStarted…` 的 `await started.Task` 在"工具体永不执行"时永远不完成，
**整份 17 条判据一起没有汇总行**。上游那条判据是裸 `await`，本仓改成
`WaitAsync(TimeSpan.FromSeconds(10))`——不是为了放宽语义（10 秒比正常耗时大三个数量级），是为了让
"工具体一次都没开跑"**红**，而不是把判决表变成一片 TIMEOUT。改完 M2 红 13 条。

还有一条**不是新教训、但我又踩了**：作用域键按**引用**索引（§203 的 `MintAgentScope` 注释写明了）。
新判据第一版自己 `new AgentKey("a")` 铸了个值相等的替身 ⇒ 作用域监听器静默不跑，`wrapperCalls == 0`。
症状不是红，是"夹具看起来对、判据绿得可疑"。改成用 `Mint` 返回的**同一个实例**。

### 五、15 条变异的判决表

一个 suite（`tools#ToolRuntimePipelineTests`，227 条里的 19 条）。先基线绿，再拍 pristine，
改完 `--no-incremental` 重建，跑重建出来的那个 exe，输出重定向到文件。

| 变异 | 打在哪儿 | 实测红 |
|---|---|---|
| M1 守卫删掉 | `PrepareExecutionAsync` 的 allow 分支 | **5**（预期 4，多 `OneTokenAnd…`——它的夹具也装了守卫） |
| M2 最内层翻成拒绝 | `pre-execute` 的默认决定 | **13**（预期 6，多 7 条：折叠／三条守卫／替换违约／失败保留——工具体一律不跑） |
| M3 非无损参数不拒 | `CreateExecution` 的 `TrySnapshot` | 1 |
| M4 令牌每次读都新建 | `ToolExecution.Token` | 1 |
| M5 折叠调用也交给策略 | `!collapsed` 短路 | 1（`ACollapsedModelDirectCall…`） |
| M6 取消恒选"派发前" | `CancellationResult` 的 `BodyInvoked` | 1（`AnAroundWrapper…`） |
| M7 取消不替换成功结论 | 派发段末尾那一道 | 1（同上） |
| M8 派发结论不进 post-execute | `NeedsPostExecute` | **6**（预期 5，多 `AnAroundWrapper…`——它判 post 看见什么） |
| M9 工具上下文不合并 | `DispatchExecutionAsync` 的 `withContexts` | 2 |
| M10 拦截把工具攒的上下文也带出来 | `PostExecuteAsync` 的 block 分支 | **2**（预期 1，多原 `ABlockDecisionTurns…`——它的 `Assert.Null` 不再成立） |
| M11 替换值被忽略 | `CreateSuccessResult(run, tool, accept.Value)` | 1 |
| M12 无审批服务时默认放行 | `AskAsync` 的降级分支 | 1 |
| M13 审批被拒文案换掉 | `ApprovalOutcome.Rejected` 那一支 | 1 |
| M14 `tools/result` 不带过滤器 | `NotifyResult` 的分发上下文 | 1 |
| M15 取消连失败结论一起替换 | `&& !ToolOutcomes.IsError(...)` | 1 |

**四处 `expected-hit` 比实测少**（按纪律记事实、不改预期去凑）：M1 ＋1、M2 ＋7、M8 ＋1、M10 ＋1；
四处都是"变异打得太宽，连带把邻接判据的正常路径也切断了"，不是覆盖变多。

**故意不写的五条**（脚本头逐条写了理由）：① `finalizeContent` 恰好一次——本仓没有一条判据装过这个
回调，删掉不红；② `Materialize` 的两层兜底构造不出失败面（`C310`）；③ `projectContent` 的"用一次就丢"
只有裸注册挂得上；④ `tools/execute` 包装器换信号与融合还原属超时策略那片；⑤ 渲染器异常归一要有
一个会抛的渲染器。

### 六、缺口登记（`C307`–`C311`）

| 号 | 一句话 |
|---|---|
| `C307` | 两个决定是「抽象记录 ＋ 派生事例」，不是联合：它们要过 `object?` 边界 |
| `C308` | 联合不能作泛型约束（`CS0701`），`case T` 也接不住手写事例 ⇒ `MarkCanonical` 非泛型 ＋ `SettleResultAsync` 认三支 |
| `C309` | 审批接缝收 `object` 而不是 `IAgent`：把 `Dsh.Tools → Dsh.AgentLoop` 的反向边掰直 |
| `C310` | `Materialize` 的两层兜底在本仓构造不出失败面（不计覆盖） |
| `C311` | 四条上游管线判据测的是 JS 的属性取值器，记录类型没有那个状态（不计覆盖） |

另有两处**能力面已落、判据未落**，如实记在这里：

- `FinalizeContent`（每条规范结局在物化之前恰好一次）：`DefineTool.Create` 那条构造路径不暴露它，
  本仓没有任何工具声明过 ⇒ 删掉 `FinishExecution` 里那一次调用，一条判据都不红。
- `ProjectContent` 的"用一次就丢"：只有裸注册能挂 `ProjectContent`，本片判据都走 `DefineTool.Create`。

### 七、这一片留给下一片的

- **`ToolRuntime` 的 `tools/execute` 包装器半边**：超时策略要按名字包一层，靠的正是
  `execution.Signal` 那一格可写 ＋ `FuseSignals` 的融合与 `finally` 还原。这两件已落地，无判据。
- **`presentAs` 的 PTC 分支**（要 `ctx.ptcRuntime`、SDK 与折叠两段提示词）、`reachableFrom` 文案。
- 剩下整块：`ptc.ts`(792) ＋ `agent-loop` 本体 1,731 / `agent` 510 / `agent-default-model` 97 ＋
  `guard/timeout-policy`(81，只差 `tools/execute`)。

---

## §205 B3.9c：`guard/timeout-policy` 的协作式工具超时（判据 13 条、变异 12 条 12 红、零新差异）

B3 的最后一块自立片。上游 `packages/guard/timeout-policy`：`src/index.ts` **81 行**，
`tests/timeout-policy.spec.ts` **244 行 / 12 个 `it`**（六组：delegation 3、signal restoration 1、
TOOL_TIMEOUT replacement 4、contract 1、disposal 1、real-load-path 2）。

### 一、它做的事只有一件，但边界值是两层的

摘要是上游自己写的：*"arms that deadline and maps its own expiry to `TOOL_TIMEOUT` without racing
or abandoning the tool promise"*。三句话拆开：

1. **不竞赛**。工具声明了 `timeoutMs`，就等于承诺会把 `exec.signal` 转发给一个"取消后能到达静默"的实现。
   于是这里**不**用 `Task.WhenAny` 去抢——抢出来的"超时"会留下一个还在写文件的工具体，
   而模型已经拿到失败。判据 8 钉的正是这件事：死线先赢、调用方随后也中止、工具最后交回一条
   **成功**（`cleanup complete`），结论仍然是超时——判定发生在"工具跑到静默"的那一刻。
2. **只改一个码**。`TOOL_TIMEOUT` 同时是内部死线的**分类码**与替换结论上的 `error.code`。
   回收原因时带码（`TimeoutOf(signal, TOOL_TIMEOUT)`），于是外层另一条包装器的死线先响时读成
   "普通上游取消"而不是自己的超时。
3. **环绕点只能是 `tools/execute`**。`pre-execute` 上只能拒绝、不能替换；只有瀑布里 `next()` 之后的
   返回点，才知道工具已经跑到静默，也才有权力把结论换掉。

新建 ``src/Dsh.Guard.TimeoutPolicy``（`TimeoutPolicy.cs`，含注释 153 行）＋
``test/Dsh.Guard.TimeoutPolicy.Tests``（`TimeoutPolicyTests.cs` ＋ `GlobalUsings.cs`）。
四条实现决定：

- **插件是"类 ＋ 静态声明"**（照 `ToolRuntime` 的形状）：`Plugin` 声明带 `inject = { tools }`，
  工厂里 `new TimeoutPolicy(ctx)`；类持有 `ToolRuntime` 与 `TimeProvider`。**时间源是构造参数**——
  上游靠 `vi.useFakeTimers()` 替换全局计时器，本仓的等价接缝就是它。
- **没有声明预算的工具原样放行，一个字都不改**（不换信号、不造死线、不判结论）。给它造一条
  "永不中止"的死线在行为上几乎一样，但它会让"这条路径上没有计时器"从**事实**变成**推断**。
- **还原写进 `finally`，还原的是"进来时读到的那条"**，不是某个记下来的调用方信号——外面还可能有
  别的包装器，它换上去的那条才是这个位置的上游。不还原的话，`post-execute` 看到的是一条
  **可能已经中止**的超时信号，"调用方有没有放弃"就被一个过期的计时器污染了（判据 4）。
- **替换结论走 `ToolOutcomes.Failure(message, info)`**：内容自动带 `Error: ` 信封、`ToolFailure.Message`
  不带——上游那一份文本有两个消费者，写成一个常量就会让日志里出现只有模型才该看到的信封。

顺带把 `ToolRuntime` 的私有 `SettleResultAsync` 提到 `ToolOutcomes` 上（public）：**环绕包装器自己
也要摊平内层**（它拿到 `next()` 之后必须先把"内层交回来的那个东西"摊开才能读），留在注册表里当私有方法
的话，每个包装器都会各写一份三支判断——而三支判断**漏一支的症状是运行期炸**，不是编译期。

### 二、判据账：13 条（上游 12 条 1:1 ＋ 自有 1 条）

| 组 | 上游 | 本仓 |
|---|---|---|
| delegation（unconfigured / fast / derived signal） | 3 | 3 |
| signal restoration | 1 | 1 |
| TOOL_TIMEOUT replacement（死线赢 / provider 自己的错 / 取消先到 / 超时先到） | 4 | 4 |
| contract（`TOOL_TIMEOUT` 常量） | 1 | 1 |
| disposal（HMR 安全） | 1 | 1 |
| real-load-path（无默认导出 ／ 经加载器起得来） | 2 | 2（均改判） |
| **自有** | — | **1** |

**两处改判，理由是同一条：那个陷阱在本仓不存在。** 上游第 11／12 条判的是 ESM 的
`{ default: module }` —— 加载器的 `unwrapExports` 会把 `name` / `inject` 丢掉，于是"声明还在、
规则不见了"。本仓的插件是**声明对象**（`C036`：没有 default 与具名导出之分，`C050` 已把
`unwrapExports` 整块收敛掉），那个形状**构造不出来**。能构造、也确实是同一件事的是
**依赖表在不在**：少了 `tools` 那一格，插件会在一个没有注册表的进程里激活、然后从构造函数里抛。
正对照是同一只 ctx 上**直接构造会抛** —— 于是那次"没抛"只可能是 fiber 根本没激活
（判到 `FiberState.Pending`，与第 12 条判到的 `Active` 成对）。第 12 条本身保留：
`ctx.Plugin(TimeoutPolicy.Plugin)` 起得来、并且真的包住了一个有预算的工具。

**自有那一条钉的是上游"写了注释却没判过"的事。** `timeoutOf` 按码限定这件事，上游的文档注释
说得非常清楚（*"keeps a nested outer deadline … from being misread as this plugin's own timeout"*），
但它的 12 个 `it` 里**没有一条构造得出来**——第 7 条那位调用方给的原因是字符串 `'user cancelled'`，
不是 `TimeoutReason`，所以"带不带码"读出来都是 `null`。
`KeepsTheRegistryOutcomeWhenAnOuterDeadlineFiredFirst` 把那条注释变成判据：外层装一个自己的
100ms 死线（码 `OUTER_TIMEOUT`）、内层预算 500ms 不会响；拨到 150ms 之后，结论必须停在注册表
的 `ABORTED` 上，**不能**是 `TOOL_TIMEOUT`。变异 T4（去掉那个码参数）只红这一条，别的全绿。

### 三、12 条变异：12 红 / 0 绿 / 0 编译失败 / 0 挂住

脚本 `porting/scripts/mutate_timeoutpolicy.py`，`--check` 12 条 0 problems。
**两个源目录**（`Dsh.Guard.TimeoutPolicy` ＋ `Dsh.Tools`）、**两个判据工程**：这个包装器的行为
一半在它自己、一半在注册表，而 §204 明确把那两句挂账到本片。

| # | 变异 | 实测红 |
|---|---|---|
| T1 | 没声明预算的工具也补一条默认死线（`?? (int?)60_000`） | 1（`…NoDeclaredBudget…`） |
| T2 | 不换信号（`exec.signal` 上不去死线） | 6（derived / cooperative / abort-throwing / timeout-first / boots / disposal） |
| T3 | `finally` 里不还原调用方信号 | 1（`Restores…`） |
| T4 | 回收原因时不带自己的码 | 1（`KeepsTheRegistryOutcome…`） |
| T5 | 无论死线响没响都替换结论 | 4（fast / caller-abort / boots / outer） |
| T6 | 超时文案里的数字翻倍 | 3（cooperative / abort-throwing / timeout-first） |
| T7 | 替换结论的错误类名换掉 | 2（cooperative / abort-throwing） |
| T8 | 码常量的**值**换掉（`TIMEOUT`） | 1（contract） |
| T9 | 依赖表里去掉 `tools` | 1（declaration） |
| T10 | 插件体不构造那个类 | 2（disposal / boots） |
| D1 | 注册表不融合调用方信号 | 1（`ACallerAbortStillReachesTheBody…`，装在 `Dsh.Tools.Tests`） |
| D2 | 派发体跑完不把包装器那条换回去 | 1（`AnAroundWrapperStillSeesItsOwnSignal…`） |

**两条第一轮不对，都不是"变异不够狠"，是判据/期望写错**：

1. **T1 第一版 BUILD-FAILED。** `?.TimeoutMs ?? 60_000` 让 `timeoutMs` 变成**非空** `int`，
   于是 `if (timeoutMs is null)` 报 `CS0037`、`timeoutMs.Value` 报 `CS1061`。改成 `?? (int?)60_000` 之后
   红得干净 —— 顺带说明一件事：**变异自己要能编译**，否则那是"编译失败"，不是"判住了"。
2. **D1 第一版 GREEN，而且这个绿是信息。** 删掉 `FuseSignals` 的融合，`PreservesRegistryAborted…`
   照样绿——因为**本仓的死线自己就装着调用方信号**（`Timeouts.Deadline` 把上游融进合成信号），
   调用方的中止经由死线照样到达工具体。融合只在"包装器换上一条**与调用方无关**的信号"时才可观测，
   而那需要一个自定义包装器 ⇒ 补 `ACallerAbortStillReachesTheBodyWhenTheWrapperSignalDoesNotCarryIt`
   （装在本片的 `Dsh.Tools.Tests` 里，因为夹具都在那儿）。**这条是这一片最值钱的发现**：上游那句
   "融合回调用方那条"在真实插件面前是**冗余**的，它的必要性要单独构造。

T2 的预期从 4 条改成 6 条：`Boots…` 与 `RemovesItsExecuteListener…` 同样在断言"工具体看到的是哪条
信号"，我一开始只数了 4 条读 `NotSame` 的判据。

### 四、最贵的两课

- **"死线自带上游"让上游的一半逻辑不可观测。** §204 收尾时写着"删掉 `FuseSignals` 的融合、
  或删掉 `finally` 里的还原，本片一条都不红"——前半句在本片**仍然不红**（除非专门构造包装器），
  后半句由 D2 红在 `AnAroundWrapperStillSeesItsOwnSignal…`。教训：**"这句代码属于哪一片"与
  "哪一片的判据打得动它"是两件事**；写交接时要说的是后者。
- **"按码回收"是这一层唯一的细活，而它只在嵌套时显形。** 上游 12 条判据全都跑在单层死线上，
  带码与不带码**读出来一样**。判据的价值不在"覆盖实现"，在"覆盖注释里那句为什么"。

### 五、零新差异

本片**没有新增 `C` 号**，三处都归已有条目：ESM 的默认导出／`unwrapExports` → `C050`；
`timeoutMs` 的可表达范围（`int?` vs `number`，`MAX_TIMER_DELAY_MS` 恰等于 `int.MaxValue`）→ `C288` / `C290`；
插件入口只有委托一种形态 → `C036`。差异账仍是 **345 条（C 311）**。

### 六、留给下一片的

- **`tools/execute` 包装器的第三个用户**：`packages/session/session-checkpoint-policy` 也挂在这个
  瀑布上（"工具跑完就落一个 checkpoint"）。它与本片共用同一套"换信号 / 不换信号"的接缝。
- **`ptc.ts`（792 行）**：PTC 传输与 SDK 投影，要 `ctx.ptcRuntime` 与折叠两段提示词。
- **`agent-loop` 本体 1,731 行 / `agent` 剩 510 行 / `agent-default-model` 97 行**。
- **B3.5 MAF 外壳 / B4 收尾（credentials、settings、CLI 输出面）/ B5 协议服务。**


---

## §206 B3.9d：`session-checkpoint-policy` 的语义耐久检查点

### 一、它只做一件事，但要在四个服务之间挑三个位置

上游 `packages/session/session-checkpoint-policy/src/index.ts` **83 行**、spec **260 行 / 11 个 `it`**。
模块注释第一句就把立场写清楚了：*"Semantic durability checkpoints for model requests, top-level tool
dispatch, and completed agent steps."* 三条监听器加起来只有一个动作
（`await ctx.sessions.flush(session)`），真正的设计问题是**在哪一刻等**、以及**等不到的时候谁不许被调用**。

1. **模型请求边界（`llm/stream`）。** 上游那句 *"Delay construction of the downstream model stream
   until the complete logged request prefix is durable"*——检查点的拒绝必须让适配器**一次都不被请求**。
   实现形态是异步生成器：`await flush(...); yield* next()`，函数体要到第一次被拉取才跑。
2. **顶层工具派发边界（`tools/execute`）。** 只对 `agent !== undefined && parent === undefined` 生效：
   嵌套派发复用外层那次已经做过的检查点。落盘之后**必须重新读一次信号**——等待是异步的，
   调用方可能正好在这一段里放弃；不看一眼就派发，会让一次已经放弃的调用照样跑出副作用。
3. **步骤边界（`agent/pre-step`）。** 每次请求之前把上一步提交的那批落盘；第一步那次是刻意的空操作。

落成 `src/Dsh.Session.CheckpointPolicy/CheckpointPolicy.cs`（**280 行**）＋
`test/Dsh.Session.CheckpointPolicy.Tests`（`CheckpointPolicyTests.cs` 527 ＋ `Stubs.cs` 145 ＋ 1）。
**四条实现决定**：

- **依赖表里是四个服务，一个不少**（上游 `inject = ['llm','sessionPersistence','sessions','tools']`）。
  但构造函数**只取 `sessions` 一次**：另外三个是监听点（事件名来自它们的包），不是要读的对象。
  把它们也 `Get` 一遍的后果是"某个服务被替换成第二个实例"这种本该无声的事，变成一条启动期异常。
- **`exec.agent` 下转型收窄到 `IPromptSubject`**（`C312`）。上游 `agent.session` 由类型保证；本仓
  `ToolExecution.Agent` 是 `object?`。这里要的不是"一个代理"，只是"一个能给出会话的主体"，
  于是收窄到最小契约——将来任何能驱动会话的主体都能当 `exec.agent`，实现侧不必实现半个代理。
- **"未派发就取消"用 `ToolOutcomes.AbortedBeforeDispatch()`，不另拼一份。** 上游那个函数逐字拼
  `AbortError` / `ABORTED_BEFORE_DISPATCH` 与 `Error: ` 信封；同一份东西 §204 已经落在注册表里。
  在这里另拼一份的后果是两份文案慢慢分岔，而模型看到的是同一种失败。
- **检查点自己抛错时什么都不额外做。** 这条瀑布的派发段把监听器异常收敛成
  `ToolOutcomes.Failure(error)`（判据 8 断言 `Error: disk unavailable` 且工具体没跑），
  那正是上游"不跑体、给一条错误结论"的形状；再包一层 `try` 会让"注册表怎么收敛"与
  "这条策略怎么收敛"变成两个答案。

### 二、判据账：14 条（上游 11 条 1:1 ＋ 自有 3 条）

| 组 | 上游 | 本仓 |
|---|---|---|
| request boundary（延迟拉取 / chunk 透传 / 无会话 / 脱离的会话 / 拒绝不派发） | 4 | **5**（4 ＋ 自有 1） |
| tool boundary（顶层 / 取消落在门里 / 拒绝成错误结论 / 嵌套复用 / **没有主体** / **非会话主体**） | 4 | **6**（4 ＋ 自有 2） |
| step boundary（前步） | 1 | **1** |
| lifecycle（fiber 卸载 / Loader 形状） | 2 | **2**（1:1 ＋ 改判 1） |
| **合计** | **11** | **14** |

**逐格相加：上游 4＋4＋1＋2 = 11；本仓 5＋6＋1＋2 = 14。** 上游 spec 的三组是 request 4 ／
tool and step **5** ／ lifecycle 2，这里把 tool 与 step 拆成两行（本仓 tool 组多了两条自有）。

⚠️ **这张表第一版错了两格、合计差 1**（request 写 4、lifecycle 写 1、自有单列 3 ⇒ 相加 13，
而抬头与实测都是 14）：`PassesTheDownstreamChunksThroughUnchanged` 被算进"自有"却没算进
request 组，于是**同一条判据在表里被减掉了一次**。处置不是把数字凑到 14，是**把自有按组归位**
（3 条自有分别住在 request 1 条、tool 2 条），"自有"不再单列一行——单列就会与组内计数重复。
这是 §205 收尾自查补的那条纪律（**表格刷完做一次"逐格相加＝合计"**）在**第二天就复发**的一次。

**一处改判：第 11 条那个陷阱在本仓不存在。** 上游判的是 ESM 的默认导出（`{ default: module }` 让
加载器丢掉 `name` / `inject`）；本仓插件是声明对象（`C036`，`C050` 已把 `unwrapExports` 收敛掉）。
改成两半：**声明里写着什么**（名字 ＋ 四个服务名的集合）与**声明真的在拦人**（服务齐了判
`FiberState.Active`；抽掉 `tools` 判 `Pending`，且同一个会话推一次请求**一次检查点都不发生**）。
注意这里的正对照与上一片不同：本片构造函数只取 `sessions`，所以**"直接 new 会抛"不是正对照**
——能证明"没激活"的只有 `Pending` ＋ "监听器确实没挂上"这两条一起。

**3 条自有各钉一个上游没断过的口子**（按组归位：request 组 1 条、tool 组 2 条）：

1. `PassesTheDownstreamChunksThroughUnchanged`——上游那个 `drain()` **把每个 chunk 都丢掉**，
   于是"包裹层把 chunk 吞了"在它 11 条里一条都不红。而这是最贵的缺陷：检查点对了、顺序也对了，
   模型收到一条空回复。判两半：终态 chunk 到得了，而且**就是下游那一份**（`Assert.Same` 那个单例）。
2. `ATopLevelCallWithoutAnAgentDelegatesWithoutCheckpointing`——上游条件是
   `agent === undefined || parent !== undefined`，但只有 `parent` 那半有判据（第 8 条）。
   "没有主体"这半是"一次没有会话可检查的调用"的**唯一**入口（脚本引擎直呼、宿主补发结果）。
3. `TreatsANonSubjectAgentAsAProgrammingError`（`C312`）：本仓独有的一格。

### 三、15 条变异：15 红 / 0 绿 / 0 编译失败 / 0 挂住

| # | 变异 | 命中 |
|---|---|---|
| T1 | 没有会话 id 也去查一次（守卫删掉） | `DelegatesARequestWithoutALiveSession…`（红在异常） |
| T2 | 会话已脱离也照样包（`session is null` 那半删掉） | `DelegatesAnAlreadyDetachedSessionId…` |
| T3 | 下游流在检查点**之前**被拉完 | `AwaitsTheLiveSessionCheckpoint…` ＋ `DoesNotDispatchTheAdapter…` |
| T4 | 检查点拒绝被吞掉 | `DoesNotDispatchTheAdapterWhenTheCheckpointRejects` |
| T5 | 包裹层把 chunk 全吞了 | `PassesTheDownstreamChunksThroughUnchanged` |
| T6 | 嵌套派发也做检查点 | `ReusesTheOuterCheckpointForANestedToolDispatch` |
| T7 | 没有主体也做检查点 | `ATopLevelCallWithoutAnAgent…` |
| T8 | 检查点之后不复查信号 | `DoesNotDispatchWhenCancellationLands…` |
| T9 | 取消码换成"已派发后取消"那个 | 同上 |
| T10 | `exec.agent` 不是主体时静默放行 | `TreatsANonSubjectAgentAsAProgrammingError` |
| T11 | 步骤边界不等检查点 | `CheckpointsDuringPreStepProcessing` |
| T12 | 步骤边界不摊平内层 | 同上 |
| T13 | 工具边界不等检查点（删掉那句 `FlushAsync`） | `AwaitsTheCheckpointBeforeATopLevelToolBody`（**另 3 条跟着红**，见下） |
| T14 | 工具检查点拒绝被吞（`try` / `catch`） | `TurnsARejectedCheckpointIntoAnErrorResult…`（**另 1 条跟着红**） |
| T15 | 声明里少一个服务依赖（`tools` 那格删掉） | `KeepsTheLoaderSafeDeclarationShape` |

**一条判据、一处落点。** 去重之后 **15 条变异打到 13 条判据**，14 − 13 = 1 条没有变异。

**两处落点不唯一，都是真事实、不是脚本噪声**：

- **T13 红了 4 条**：删掉工具边界那句落盘，等于拆掉了那 4 条的共同前置——取消（判据 7）、
  非主体（判据 14）、拒绝成结论（判据 8）的夹具都用「落盘进行中」这个窗口造时机。它们的红是
  **同一个因**，所以 `expected-hit` 只写最小集 `K_TOOL`，另 3 条如实记在这里。
- **T14 红了 2 条**：`try` 包住的正是 `FlushAsync(SessionOf(execution.Agent!))` 这一整句，
  于是「会话主体下转型失败」抛出的 `InvalidOperationException` 也被同一个 `catch` 吞掉 ⇒
  判据 14（非主体就抛）跟着红。要只打判据 8，得把 `SessionOf(...)` 提到 `try` 外面——那已经
  不是"拒绝被吞"这一个变量了，**一次只改一个变量**这条更硬，所以保留现状并记明。

**一处无变异可打**：判据 11（监听器随 fiber 卸载）要红的错法是"注册到活得比 fiber 久的静态
服务上"，而 `Context.On` **只**提供 fiber 作用域这一条路（`global:` 管的是上下文过滤，不是
生命周期）⇒ 如实记账，不计覆盖。

⚠️ **这张表原本只有 12 行**，而 `03-acceptance.md` 的收尾格当时写着「14 条判据里 **13 条可打红**」
——**那句话在写下的那一刻不成立**：12 条变异只打到 **10 条**判据（判据 6、8、12 三次没有变异，
再加上已论证的判据 11）。它是收尾复查时逐条对数发现的，处置是**补变异**（T13/T14/T15）而不是
把结论改小：三条都打得动，说明缺的是脚本不是判据。补完之后 13 条才真的成立。

### 四、第一轮的两处 GREEN——两条都不是失败，都是信息

1. **"把 `next()` 提到 `await flush` 之前"是哑变异，而且上游也会绿。** `next()` 只是取回一个生成器
   对象，函数体要到第一次 `MoveNextAsync` 才跑 ⇒ **"构造"这个时刻在 JS 和 C# 里都不可观测**。
   上游注释那句 *delay construction of the downstream model stream* 实际约束的是**拉取**。
   改成"先 `await foreach` 收进缓冲、再检查点"之后 T3 才红。
   **教训：读上游的注释要先问"这句话在它的语言里可观测吗"。**
2. **"检查点之后不复查信号"被另一道闸门兜底。** 注册表在 `DispatchBodyAsync` 开头就有
   `signal.IsAborted ⇒ AbortedBeforeDispatch`，删掉策略那一句，**结论与事件顺序都不变**。
   处置不是删判据、也不是删代码（代码与上游 1:1），而是给判据补一条能分出两者的断言：
   **内层包装器一次都没被叫**——策略自己拦住时它不运行，注册表兜底时它已经运行过。
   §204 的 M7 是同一个家族（取消的结算写了两遍），这是它的第二次显形。

### 五、那 2 条 e2e 为什么收不了

上游另有 `tests/crash-recovery.e2e.ts`（120 行 ＋ 60 行子进程脚本）：起一个子进程挂上**整个
agent loop**（`ctx.agents.create` ＋ `followup`），在 failpoint 上 `SIGKILL` 掉它，然后读回
持久日志判"请求前缀完整"与"工具结果被修成 `unknown`"。**收不了的理由有两层**：① 它需要
`agent-loop` 本体，而那一片还没做（B3 剩余）；② 上游自己在 Windows 上就是
`describe.skipIf(process.platform === 'win32')`。所以这一片**不假装**有这两条判据：
它们记在这里，等 agent loop 落地之后再连着 `SIGKILL` 的编排一起做。

### 六、一处新差异（`C312`），其余归已有条目

差异账 **345 → 346 条（`C 312`）**。新号只有一处：`exec.agent` 是不透明 `object?`，这个插件是
把那个载荷还原成语义对象的**第二个**消费者，而且处置与 `C309` **相反**（那里降级成
`Unavailable`，这里抛）——因为静默跳过等于丢掉一次耐久检查点，症状只在硬杀重放时可见。
ESM 的默认导出／`unwrapExports` → `C050`；插件入口形态 → `C036`；`object?` 这条反向边本身 → `C309`。

### 七、收尾量出来的一处流程缺口：新测试工程没进 `Dsh.slnx`

这一片的 `Dsh.slnx` 只加了 `src/Dsh.Session.CheckpointPolicy`，**忘了加
`test/Dsh.Session.CheckpointPolicy.Tests`**。它没被发现的原因是**报数不走 slnx**：判据是逐工程
直接跑 exe（`bin/` 里那份单独构建过、跑得出 14 / 0），于是"整份 `dotnet build Dsh.slnx` 0 警告
0 错误"这句话虽然是真的，却**没有编译到那个新工程**。用两条命令才量出来：

```
grep -c '<Project' Dsh.slnx                 → 86，而 src 40 ＋ test 47 = 87
for d in test/*/; do grep -q "test/$(basename $d)/" Dsh.slnx || echo 漏; done
```

补上之后 87 = 40 ＋ 47。**纪律**：新增工程要改**三处**——slnx 条目、`Architecture.Tests` 的
`ProjectReference`（`src` 工程才需要）、以及这一片的构建/报数口径；前两处任一漏掉时
**测试照样能绿**，这就是它比"判据不红"更难发现的地方。

### 八、留给下一片的

- **`ptc.ts`（792 行）**：PTC 传输与 SDK 投影，要 `ctx.ptcRuntime` 与折叠两段提示词。
- **`agent-loop` 本体 1,731 行 / `agent` 剩 510 行 / `agent-default-model` 97 行**——以及本条
  挂账的那 2 条 e2e 要等它。
- **B3.5 MAF 外壳 / B4 收尾（credentials、settings、CLI 输出面）/ B5 协议服务。**

## §207 B3.9e：`ptc-runtime` 的服务定义面（判据 14 条、变异 14 条 14 红、`C313`）

### 一、切法：为什么现在能切这一片

上游 `packages/ptc-runtime/ptc-runtime`：`src/types.ts` **169 行** ＋ `src/index.ts` **165 行**；
判据 `tests/reserved.spec.ts` **57 行 / 4 个 `it`** ＋ `tests/service.spec.ts` **93 行 / 5 个 `it`**
（两个 `describe`，**9 个 `it` 全部 1:1**）。

选它是 §198 那张装配清单的**最后一道**：`ToolRuntime` 的四道 `ctx.get`（`workingDirectory` /
`approval` / `sandboxPolicy` / `ptcRuntime`）已经落了三道，只剩 `ptcRuntime`。而它的 spec
**不启 agent loop**——`service.spec.ts` 的 `setup()` 只有 `new Context()` ＋ `ctx.plugin(StubRuntime)`，
夹具是一个**最小子类**（上游注释：*"the Service Definition package ships no provider, so the
contract is exercised through the smallest subclass that honors it"*）。这正是 §198 那条判据：
**能不能自立看 spec 的夹具**，不看包名、不看行数、更不看账本里的猜测。

**它落的是"服务定义"，不是 provider。** 上游把实现分散在 `ptc-runtime-node`（6,253 行）与实验性的
`ptc-runtime-python`（10,335 行）里，两者都没移植（B6+）。今天这一层存在的全部意义是：`ptc.ts`
（792 行）的 schema 生成与派发桥能对着**一个类型**写，而不是对着一个还没定的形状猜。

落成 `src/Dsh.Ptc.Runtime` 三个文件 **638 行**（`PtcTypes.cs` 325 / `PtcRuntime.cs` 174 /
`PortableIdentifiers.cs` 139）＋ `test/Dsh.Ptc.Runtime.Tests`（`PtcRuntimeTests.cs` 265 ＋
`Stubs.cs` 84 ＋ `GlobalUsings.cs` 1）。判据 **14 条 = 上游 9 条 1:1 ＋ 自有 5 条**。

### 二、五处实质判断

1. **八个失败分类是枚举，不是 C# 15 的联合**（同 `C279` 对 `programFormat` 的处置）。八格
   **都没有自己的载荷**，变体之间唯一的区别是"哪一类"，文字说明统一在 `Message` 一格上；包成
   八个空 record 只多出八次装箱与一次入参判定。**但"能折叠"只到这一层为止**：上游注释那句话
   很硬——*"a budget expiry is not an exception, an abort is not a timeout, and a substrate death
   is neither"*——超时／取消／底座死掉三者互不包含，每一格要求调用方换一个下一步（加预算 /
   什么都不做 / 换执行底座）。所以**不能**先折成"成功/失败"两态再补一个原因。
2. **`PtcRunSpec` 组合而非继承**（`C302` 同一个取舍）。上游是 `interface PtcRunSpec extends
   PtcRunRequest`，只把 `cwd` 与 `timeoutMs` 变必填；C# 记录的"继承"要付一份重复字段声明（同一份
   属性两处真相）。组合之后"收窄"由类型自己说清（`Cwd` 非空、`TimeoutMs` 已解析），代价是读的人
   多写一层 `spec.Request.Program`。**"run 从不自己补一个缺的工作目录或缺的死线选择"** 这句上游
   注释是这条取舍的正当性：到了 `RunAsync` 这一层，这两格必须已经是答案。
3. **`TimeoutMs` 必须是三态**（`C004`）。上游 `timeoutMs?: number | null`：**省略**＝用 provider
   默认、**显式 null**＝这次不要死线、数字＝就这么多。`double?` 只能表达后两种，而"省略"被读成
   "没有死线"的症状是**一次本该被掐掉的程序跑到天荒地老**；反过来把两种都读成"用默认"，症状是
   取消不了。
4. **新增一张拼法表 `ToWire` / `TryParse`，上游没有。** 上游的 `kind` 是字面量联合，没有运行期
   拼法表——但 `ptc.ts` 把 `kind` **渲染进给模型看的那句话**里，所以模型读到的是 `worker-exit`
   这种小写连字符，不是枚举名。**解析是严格的**：认不出的拼法**抛**而不是落回 `Exception`
   ——落回去等于把"某个 provider 报了个新类别"静默改写成"程序抛错了"，而这两种结论对模型意味着
   完全不同的下一步。
5. **`SandboxEnforcement` 这个两值联合落在 L4 的 `Dsh.Session`，不跟着 `Dsh.Ptc.Runtime`。**
   上游它与 `SandboxMode` 同在 `packages/sandbox`（"谁来执行"的家）；本仓还没有执行侧（B6+），
   但这两个词**今天就有消费者**：`PtcRunSandbox` 要用它们回答"这次执行受什么约束、后端自报做到了
   多少"。**词表跟着消费者走，而不是跟着还没落地的执行包走**——这也是 `SandboxMode` 当初住在
   `Dsh.Session` 的同一个理由。语义边界写进了类型备注：**这是自报，不是证明**（上游原话是
   "the completeness the chosen backend reports"，并明写它**不是**策略被执行的证据）；缺省
   `null` 表示完全放开——那时没有任何东西被限制，也就无所谓完整不完整。

### 三、判据账：14 条（上游 9 条 1:1 ＋ 自有 5 条）

| 组 | 上游 | 本仓 | 说明 |
|---|---|---|---|
| `seam-owned portable identifier exclusions`（四个排除集合） | 4 | **4** | 逐字 1:1，含上游那几条正对照（`tools` 不在两个集合里、`code` 不是协议成员） |
| `PtcRuntime service seam`（注册 / 失败是字段 / 预中止 / 卸载 / 重名） | 5 | **5** | 逐字 1:1 |
| 自有：集合与默认值上**上游没断过**的那几格 | — | **5** | 见下 |
| **合计** | **9** | **14** | 4 ＋ 5 ＋ 5 = 14 |

**逐格相加 4 ＋ 5 ＋ 5 = 14**，与实测 `Total: 14` 和抬头三处同数。

**5 条自有，各钉一片上游没断过的东西：**

1. `DunderMemberDoesNotAcceptATrailingNewline`——上游写 `/^__.+__$/`，JS 的 `$`（无 `m`）只匹配
   串尾，.NET 的 `$` 还匹配**末尾换行之前**。照抄 `$` 会让 `"__x__\n"` 被判成 dunder 形式
   （`C244` 那条老坑的同族；锚点一律 `\A…\z`）。配一条正对照：同一个名字去掉换行是匹配的
   ——否则这条在"正则永远不匹配"时也绿。
2. `DoesNotReserveTheHostLanguageKeywords`——上游 `PORTABLE_RESERVED_WORDS` 的注释写了"并集 =
   每个**目标语言**的保留字"，但**没有一个 `it` 判过"宿主语言的关键字不在里面"**。这是最容易发生的
   一次"善意修改"：顺手把 `namespace` / `record` / `partial` 加进去，症状是一份在两个后端上都合法的
   绑定表被一个只与实现语言有关的理由拒掉。正对照：`class` 仍在。
3. `DefaultsTheCapabilitiesUpstreamNeverAsserts`——上游那 5 条只判了 `language` / `isolation` /
   `sandboxMode` / `programFormat` 与"`release` 不抛"这五格，**`executionInstructions` 与
   `timeout` 删掉一条判据都不会红**。两个默认值（空串、`null`）各有一个"读成别的意思"的错法：
   空串是"谁最懂这个底座谁写"，`null` 是"我这一格没有选项可给"而不是"默认零"。
4. `FailureKindsRoundTripTheirWireSpellings`——8 个分类全过一遍往返 ＋ 逐字钉住两个最容易写错的
   （`worker-exit` / `sandbox-unavailable`）＋ 认不出的拼法不落回 `Exception`。
5. `RejectsAFailureKindOutsideTheVocabulary`——"类型正确、词表之外"的合法 C# 值
   （`(PtcFailureKind)99`）要抛，而不是猜一个拼法。**这一格在 JS 里不存在**（字面量联合之外的值
   编译期就进不来），是本仓独有的一格。

**一处量出来的数字（不是抄的）**：四个集合与上游是否逐字一致，用脚本核对过——上游那块注释里也
写着 `'type'` 与 `'_'`（*"'type' and '_' are soft keywords…"*），naive 正则会多抓 2 个
（73 vs 71）⇒ **71 才是真值**，本仓也是 71，两个方向的差集都为空。**"逐字照抄"这句话只有在
量过之后才成立。**

### 四、14 条变异：14 红 / 0 绿 / 0 编译失败 / 0 挂住

| # | 变异 | 命中 |
|---|---|---|
| T1 | 绑定全局集合少 `__debug__` | `ReservedBindingGlobalsCoversEachBackendOwnedSlot` |
| T2 | 错误成员集合多 `code` | `ReservedErrorMembersCoversTheJsErrorAndPythonExceptionProtocolMembers` |
| T3 | dunder 正则允许空中间（`.*`） | `DunderMemberMatchesDunderFormNamesOnly` |
| T4 | dunder 正则用 `$` 而不是 `\z` | `DunderMemberDoesNotAcceptATrailingNewline` |
| T5 | 保留字集合少 `lambda` | `ReservedWordsIsTheUnionOfEcmaScriptAndPythonReservedWords` |
| T6 | 保留字集合多 `namespace` | `DoesNotReserveTheHostLanguageKeywords` |
| T7 | 基类构造不注册服务 | **5 条同时红**（见下） |
| T8 | `ReleaseAsync` 默认实现改成抛 | `RegistersAsPtcRuntimeAndServesTheAbstractApi` |
| T9 | `ProgramFormat` 默认改成 `repl` | 同上 |
| T10 | `ExecutionInstructions` 默认不是空串 | `DefaultsTheCapabilitiesUpstreamNeverAsserts` |
| T11 | `Timeout` 默认不是 `null` | 同上 |
| T12 | `worker-exit` 拼写成 `worker_exit` | `FailureKindsRoundTripTheirWireSpellings` |
| T13 | 词表之外的枚举值不抛、猜一个拼法 | `RejectsAFailureKindOutsideTheVocabulary` |
| T14 | `TryParse` 对认不出的拼法返回真 | `FailureKindsRoundTripTheirWireSpellings` |

**按去重后的判据名数：14 / 14**——14 条判据每一条都被至少一条变异打红。**但"唯一因"只有 12 个**，
这个差别必须写清楚，否则覆盖账会显得比实际强：

- **T7 一个因打红 5 条**：服务根本没注册，于是"能取到""卸载后消失""第二次注册被拒"
  "失败是结果字段""预中止 ⇒ abort 结论"五条**同时失去前提**。后两条（对外宣称的判据 6/7）是本片
  **唯一没有自己那个因**的判据——它们判的是 **provider 侧**的行为（失败要落在 `result.Error`
  上而不是 `RunAsync` 的拒绝、预中止要给出 `Abort` 结论并带上那条原因），而本仓一个 provider 都
  没有，那个错法只能写在夹具里（改夹具不叫变异，同 §195 对 `AbortSignal.Any` 的处置）。它们今天是
  **形状钉子**：等执行侧那片落地之后，它们的变异才存在。
- **T8 / T9 都只红 `RegistersAsPtcRuntimeAndServesTheAbstractApi`**：那一格判的是**整句**
  （5 个默认值 ＋ `release` 不抛 ＋ 一次真派发），于是三个不同变量落在同一条判据上。这是"整句断言"
  换来的，代价是三条变异共用一格——**不是覆盖虚报，是三个变量只有这一格看得见**。

**一处与上游一样没被断过的地方**：`Resolve` 是**同步**方法，上游那句
`@throws When an explicit choice is invalid or unsupported by this provider` 只写在注释里，
**9 条判据一条都不判它**（"显式给了预算却被静默换成默认值"是这个 provider 才会犯的错，
而本仓一个 provider 都没有）。所以本仓也没有一条变异能打"解析失败要抛"这句契约——
如实记账，不计覆盖。

### 五、报数（第 78 次）

`dotnet build Dsh.slnx` **0 警告 0 错误（1 分 29 秒）**；**44 个测试工程 / 5,488 通过 / 5 跳过 /
0 失败（5,493）**。相对第 77 次**只多一个新工程** `Dsh.Ptc.Runtime.Tests` **14 / 0**，其余 43 格
**逐位一致**。

两条路同数：`5,034（39 个有汇总行的工程，`report_196.py` 自己验算）＋ 454（五格降级
179 ＋ 31 ＋ 70 ＋ 96 ＋ 78）= 5,488`；`5,474 ＋ 14 = 5,488`。跳过仍是 **5**（`AtomicWrite` 2 ＋
`AppBoot` 2 ＋ `HomePaths` 1）。

⚠️ **这一轮撞 90 秒上限的是五个**（`AgentLoop` / `Boot.Host` / `Cli` / `Llm` / `Loader`），比上一轮
多两个：`AgentLoop` 与 `Cli` 平时是 0 秒与 1 秒，这次整份跑都停在 `Starting:`。单独重跑：
`AgentLoop` 第一遍 0.67 秒得 **179**，`Cli` 第二遍 5.7 秒得 **70**；另外三个走降级链。
降级链里 `Llm` 的 `AdapterStreamTests`（类级挂 ⇒ 逐方法 20）与 `Loader` 的 `IsolationTests`
（类级挂 ⇒ 逐方法 17）又一次**只有逐方法**才拿到数 ⇒ **"降到类级"仍然不是终点保证**（§197 那条
第二次显形），判据只剩一条：**这一格的数等于基线**。

⚠️ 收尾对了一次工程数：`grep -c '<Project' Dsh.slnx` = **89**，`src` 41 ＋ `test` 48 = 89 ✓
（§206 那处流程缺口这次没有复发：新测试工程与 `src` 工程都在写判据之前就进了 slnx，
`Architecture.Tests` 的 `ProjectReference` 只对 `src` 工程需要）。

### 六、一处新差异（`C313`），其余归已有条目

差异账 **346 → 347 条（`C 313`）**。新号只有一处：`PtcRunRequest.SandboxPolicy` 是 `object?`
——上游是 `SandboxExecutionPolicy`（与 `SandboxMode` 同包），本仓那个记录在 **L5** 的
`Dsh.Sandbox.Policy`（`C293` 记了理由），而服务定义包按分层必须在 **L4**（`Dsh.Tools` 要引它，
本仓不允许同层横向边）⇒ **L4 引不到 L5**。记 **gap** 而不记 accepted，因为今天这一格**没有
消费者**：上游 9 条判据一条都不传 `sandboxPolicy`，真正读它的是两个还没移植的 provider。
等第一个 provider 落地时只有两条路：把 `SandboxExecutionPolicy` 下移到 L4，或在
`Dsh.Ptc.Runtime` 里定义一个只含 `Mode` 的最小契约让消费者投影。**现在收窄只能靠猜。**

归已有条目的三处：`Optional<double?>` 三态 → `C004`；`SandboxEnforcement` 与 `SandboxMode` 同住
L4 → 跟着 `C293` 的词表安置理由走；`PtcRunSpec` 组合而非继承 → `C302` 同一个取舍。
`diff_register.py check`：347 条，硬错误 **0**。

### 七、留给下一片的

- **`ptc.ts`（792 行）**：PTC 传输与 SDK 投影。前置件**这次齐了两件**——`ctx.ptcRuntime` 的类型面
  （本片）与注册表的 `PresentAs` / PTC 折叠判别（§203）；缺的是**折叠两段提示词**与派发桥。
- **`agent-loop` 本体 1,731 行 / `agent` 剩 510 行**——以及 §206 挂账的那 2 条 `SIGKILL` e2e。
- **B3.5 MAF 外壳 / B4 收尾（credentials、settings、CLI 输出面）/ B5 协议服务。**

## §208 候选实测：`ptc.ts` 要切成四片，且有**三件 registry 侧前置**（只量不动手）

§207 收尾时账本写着"`ptc.ts`（792 行）的前置件齐了两件，缺的是折叠两段提示词与派发桥"。按 §198
的做法，动装配层之前**先读 spec 的夹具**：这一读把"一片"读成了"一片 ＋ 三件前置 ＋ 四个子片"。

### 一、spec 比源大三倍，而且判据全压在桥的**两侧**

`packages/core/tools/src/ptc.ts` **792 行**，`tests/ptc.spec.ts` **2,528 行**——
**109 个 `it` 声明 / 111 次执行**（两处 `it.each`：一为 2 行语料、一为 2 种语言），分 7 个
`describe` ＋ 1 条顶层用例：

| `describe` | `it` 声明 | 执行 | 它真正压住的东西 |
|---|---:|---:|---|
| `mode-aware wire contribution` | 25 | 26 | 提示词贡献（`native` 全 schema／`ptc` 只 `[run_code]` ＋ SDK 段）、SDK 正文与顺序、花括号字面量、作用域遮蔽 |
| `the run_code dispatch bridge` | 45 | 45 | 绑定桥：序列化、abort、JSON 归一、错误映射、事件、静默 |
| `per-program execution controls` | 13 | 13 | `timeoutMs` / `sandbox_permissions` / `justification` 的校验与审批 |
| `the sub-dispatch scheduler (native concurrency contract)` | 10 | 10 | 并行 / 独占、commit 顺序、静默与「排队未启动被放弃」 |
| `per-agent presentation` | 9 | 9 | `presentAs` 的按作用域投影 |
| `PTC standing file policy and sandbox outcomes` | 4 | 4 | 常驻文件策略与 `PtcRunSandbox` 的三个字段 |
| `PTC state ownership` | 2 | 2 | `stateOwners` 的按归属者隔离 |
| 顶层（`logs detached frozen nested metadata…`） | 1 | 1 | `presentationMeta` 的快照冻结与重放 |
| **合计** | **109** | **111** | |

### 二、夹具实测：`setup()` 只装四件，但其中一件本仓没有

```
ctx = new Context()
provideWorkingDirectoryFixture(ctx)          // ← 本仓没有 workingDirectory 服务
ctx.plugin(SystemPrompt)                     // ✅ 103 条判据
ctx.plugin(ToolRuntime, { mode, maxParallelSubCalls })  // ✅ 229 条
ctx.plugin(FakeRuntime)                      // ✅ 本片刚落（14 条）
```

**`workingDirectory` 是这四件里唯一缺的**。但实测下来它**不是**阻塞项：上游 `ptc.ts` 自己
**一次都没读过** `workingDirectory`（全文 grep 只有第 725 行的 `sandboxPolicy`）；它是由
registry 侧实现、以闭包 `resolveWorkingDirectory` 交给桥的。上游那份夹具本身只有 7 行
（`packages/test-support/agent-loop-testkit/src/working-directory-fixture.ts`：`defaultDirectory`
＋ `get(session)` ＋ `ensure(agent)`）。⇒ 本仓要么在注册表侧提供一个等价闭包（本仓的 cwd 来源是
`PtcRunRequest.Cwd` 与会话 header），要么把这格显式记成 gap。**这一格必须在 B3.9f 定下来**，
因为 `run_code` 的 `cwd` 是程序唯一能看见的目录。

### 三、三件 registry 侧前置（都不在 `ptc.ts` 里，但没有它们桥写不出来）

| 缺口 | 本仓现状 | 需要什么 |
|---|---|---|
| **staged 调度接口** | §204 的 `prepare → dispatch → finalize → finish` 四步**全是 `private`**；上游用 `registry[TOOL_RUNTIME_SCHEDULER]`（一个 `unique symbol`）把同一组能力只交给同包的桥 | 提升成 `internal` 的 staged 句柄：`StartAsync`（追 start 事件 ＋ 跑 pre-execute/守卫 ＋ 启动体）、`Classify`（启动前重读 `executionMode`）、`Abandon`、`CommitAsync`（post-execute ＋ 上下文延迟 ＋ settle 事件）。⚠️ **C# 的 `private` 是 per-class 不是 per-assembly**：上游"同一个包所以拿得到"这个理由在本仓**不成立**，必须显式 `internal` |
| **`tools/ptc-dispatch-log` 瀑布 ＋ `PtcDispatchLog`** | **0 命中**。`tool/ptc-dispatch` / `tool/ptc-dispatch-start` 这两个名字只在 **L4 会话事件词表**（`KnownSessionEventTypes` 与 V2→V3 迁移）里，**没有任何生产者** | 新 ctx 事件名常量 ＋ `PtcDispatchLog` 载荷 ＋ registry 的私有 invoker `ShapeDispatchLog`（含"监听器抛了就用原内容"的收敛） |
| **`resolveWorkingDirectory`** | 见上（无 `workingDirectory` 服务） | 见上：等价闭包或显式 gap |

**已有的三件不必重造**：`PtcCalls`（§195，桥里 `new PtcCalls(ctx)` 直接用）、
`ApprovalService`（§202，`peekApprover`）、`SandboxPolicy`（§199，`resolveSandboxPolicy`）。
⚠️ 后两者都是 **L5**，而 `Dsh.Tools` 也是 L5 ⇒ 本仓不允许同层横向边，接线方式要么走
`object?`（同 `C309`／`C313`），要么把契约下移。**这一条在 B3.9f 之前必须再量一遍**。

⚠️ 另量出一条**现在就该记的事实**：`src/Dsh.Tools/Dsh.Tools.csproj` 的 `ProjectReference` 是
7 条（`Dsh.Ai` / `Dsh.Cordis` / `Dsh.Cosmokit` / `Dsh.Infra` / `Dsh.Session` / `Dsh.Scope` /
`Dsh.SystemPrompt`）——**`Dsh.Ptc.Runtime` 不在里面**。§207 把它放在 L4 的理由正是"`Dsh.Tools`
（L5）要引它"，但那条引用**还没加**（今天没人用它）。B3.9f 的第一件事就是把这行补上，
而它同时是"L4 确实够用"的第一次实证。

### 四、切成四片

| 片 | 内容 | 判据来源 | 前置 |
|---|---|---|---|
| **B3.9f** | registry 侧三件前置（staged 接口、dispatch-log 瀑布、cwd 决策）＋ `run_code` 的保留名占位收口 | **上游无判据**（`index.ts` 1323–1340 是私有件）⇒ 自建，每件一条"能看见它"的判据 | — |
| **B3.9g** | `run_code` 的**定义面 ＋ 装配面**（§210 重划）：flavor 表、`controlParameters`、`escalationGuidance`、`resolveFlavor`、两个投影时求值的 getter、`jsonNormalizeArgs`、`renderValue`、`CodeRunFailedError`；`View` 追加保留名、`WireSchemas` 两支、`SdkSchemas`、两个提示词段、`RequirePtcRuntime`／`RequirePtcTransport` | `mode-aware wire contribution` **25／27** ＋ 2320 ＝ **26／28**（§210） | B3.9f |
| **B3.9j** | **插入片**（§212）：沙箱升级面 `EscalationRules`——两个可请求目标、`widerModes` 梯子、`validateEscalationArgs`、驳回/提示标记、权限描述、`approveEscalation` 的五步失败关闭 | `escalation.spec.ts` **13／14**（**不属于 `ptc.ts` 那 109 条**，是本片自带的账；另 4 条自有） | B3.9g（`run_code` 的参数表要公告它） |
| **B3.9h** | 桥本体 ＋ 调度 ＋ 运行控制：绑定枚举、子调用 id、日志、结果延迟、abort、调度器、`timeoutMs`／`sandbox_permissions`／`justification` 的校验与审批 | bridge **45／48** ＋ scheduler **10／10** ＋ controls 余下 **12／23** ＝ 67／81 ＋ g 让掉的 **1** ＝ **68／82**（§212 第七节） | B3.9g ＋ B3.9j（已落） |
| **B3.9i** | 收口：`presentAs` 的首批判据、常驻文件策略、状态归属、`presentationMeta` 冻结 | `per-agent presentation` **9** ＋ `PTC standing file policy…` **4** ＋ `PTC state ownership` **2** ＋ 顶层 **1** = **16** | B3.9h |

**为什么不是"一片做完"。** 111 次执行里 **55 次（45 ＋ 10）压在调度与桥上**，而桥的前置件一件
判据都没有（上游那段是 `index.ts` 的私有方法）。把 111 条塞进一片的后果是：前置件那半只能靠
"桥的判据顺带绿了"来证明，正是 §205 那条"交接时要写哪一片的判据打得动它"的反面。

**为什么 `per-agent presentation` 排在最后。** `PresentAs` 已经落地却**零判据**（§203 明写
"删掉不红，记 GREEN 不计覆盖"）；这 9 条正是它的第一批判据，但它们同时依赖桥（`presentAs`
决定的是 `run_code` 与 SDK 段的投影）。先有桥，这 9 条才判在"投影"上而不是"装配没炸"上。

### 五、下一步

从 **B3.9f** 开始。它没有上游判据，所以它的验收标准要自己写死：**staged 接口的四个动作各有一条
"少做一步就红"的判据**（尤其 `CommitAsync` 的提交顺序与 `Abandon` 的"排队未启动不记 start"），
以及 dispatch-log 瀑布的**收敛**（监听器抛了就用原内容，同 §204 对 `tools/result` 的处置）。

## §209 B3.9f：`run_code` 桥的三件前置（判据 18 条、变异 18 条 18 红、`C314`–`C316`）

§208 把 `ptc.ts` 切成四片，这一片是其中的**前置片**：定义面（B3.9g）、桥本体（B3.9h）与收口
（B3.9i）都要先有它。上游**没有判据可用**（`index.ts` 的调度四步与两个闭包都是 `private`，
`ptc.spec.ts` 那 111 次执行一条都没直接打过它们），所以本片 16 条判据全部自建，钉的是
**"桥少调用一步、多调用一步、或者落到错的事件上就红"**；另 2 条是可见性护栏（第六节）。

### 一、先纠一处草拟：上游那个接口是四个方法，而且**没有** `Abandon`

§208 第三节按注释草拟成 `StartAsync` / `Classify` / `Abandon` / `CommitAsync` 四件。读到真接口
（`index.ts` 466–482）之后是三件不同的事实：

| 草拟 | 上游实际 | 处置 |
|---|---|---|
| `StartAsync` | `prepare(exec)` → `ScheduledToolPreparation` | 落成 `PrepareStagedAsync`（闸门全段 ＋ "下一步走哪一段"） |
| （未写） | `dispatch(exec)` → `ScheduledToolDispatch` | 落成 `DispatchStagedAsync`（只跑环绕派发 ＋ 体） |
| `Classify` | **不存在**：`executionMode(exec)` 是**公开**方法（§203 已落），桥在派发前自己读一次 | 不新增；桥直接用 `ExecutionMode` |
| `Abandon` | **不存在** | 不新增。"排队未启动被放弃"是**桥的记账**（不记 `tool/ptc-dispatch-start`），归 B3.9h |
| `CommitAsync` | `finalize` 与 `finish` **两个**方法 | 落成 `FinalizeStagedAsync` 与 `FinishStaged`（差一条 `post-execute`，见第三节） |

两条纪律在这里各起一次作用：**"行为只照上游"**（草拟顺从读到的事实）与 **"一个布尔参数会把
类型换成参数"**（`finalize`/`finish` 分成两个入口，而不是 `Commit(result, postExecute: false)`）。

### 二、staged 接口：六个 `internal` 门面，能力面不多不少

上游用 `TOOL_RUNTIME_SCHEDULER`（一个 `unique symbol`）把这一组能力只交给同包的 `ptc.ts`，并在
注释里写死了它的身份：*"Ordinary callers use `ToolRuntime.execute`; this is **not** a plugin
extension point"*。本仓没有 symbol-keyed 成员，而 **`private` 是 per-class 不是 per-assembly**
（§208 量的），于是这条边只能显式 `internal`：

| 上游 | 本仓（`ToolRuntime` 上的 `internal`） | 它做什么 | 判据 |
|---|---|---|---|
| `prepare` | `PrepareStagedAsync` | 造执行身份 → 取消 → `pre-execute` → 审批 → 守卫 → 取消，返回三个出口之一 | S2 / S6 / S7 / S8 |
| `dispatch` | `DispatchStagedAsync` | 只跑环绕派发 ＋ 工具体，再把结论归一化 | S3 |
| `finalize` | `FinalizeStagedAsync` | `post-execute` ＋ 内容收尾 ＋ `tools/result` 通知 | S4 / S7 |
| `finish` | `FinishStaged` | 同上但**不**跑 `post-execute` | S4 |
| `shapeDispatchLog`（`private`，经闭包交出） | `ShapeDispatchLogAsync` | 跑 `tools/ptc-dispatch-log` 瀑布并收敛 | D1–D5 |
| `resolveWorkingDirectory`（同上） | `ResolveWorkingDirectoryAsync` | 三条分支算出 `cwd` | C1–C3 |

**三个出口的语义就是桥要的判别式**：`Dispatch`（闸门全过，可以派发）、`PostResult`（结论已定，
但策略还看得见）、`FinalResult`（结论已定且是终局）。四类输入落在哪一支：

| 输入 | 出口 | 为什么 |
|---|---|---|
| 闸门放行 | `Dispatch` | 只有这一段可以并发 |
| 被否决 / 被取消 / 被守卫拦下 | `PostResult` | 策略仍有权解释这次判定 |
| 派发前就已被放弃 | `FinalResult` | 一次没启动的调用不该惊动策略 |
| 闸门里抛了（坏监听器） | `FinalResult` | 管线失败，不是派发结论 |

**三支里有两个"看起来像终局"的差别是成对钉的**（S6 与 S7）：把任一方向改成"非 Dispatch 就是
终局"，另一条会红。S8 单独钉"坏监听器不得被递进策略"。

**S1 判的是"分段的总和等于一次跑完"**：同样的事件序列、同样的结论。⚠️ 它**看不见阶段边界挪动**
——M1（prepare 顺手派发）让它绿着，变的只是"哪一段在哪个门面里跑"（实测，见第六节）。

**S5 判的是"门面自己不排序"**：两个子派发交错，第二个先跑完，按提交序收尾 ⇒ `post-execute`
看见提交序；正对照把提交序倒过来，看见的顺序也跟着倒过来。⚠️ 这一条最初写成"先两次
`PrepareStagedAsync` 再派发"，于是 M1 让它在 prepare 上**挂住**（TIMEOUT，不计覆盖）⇒ 整段套了
20 秒的界，挂住变成一次明确的失败（纪律："判据会挂住 ⇒ 给有界等待让它变红"）。

### 三、`tools/ptc-dispatch-log`：一条只改"日志里那一份"的瀑布

事件名是常量 `ToolEvents.PtcDispatchLog`（`ToolEvents` 从"五个事件"改成"六个"），载荷是本仓的
`PtcDispatchLog` 记录。四件事各有一条判据：

1. **没有监听器就是原内容，而且是同一份**（D1）。不是"重新投影一份等价内容"——上游返回的就是
   那个数组本身，投影一份会让下游的 `Assert.Same` 一类观察失去意义。
2. **换掉的只是日志那份**（D2）：返回值变了，事件载荷里那份没变。上游注释写死了
   *"Only the logged copy is affected"*：程序已经拿到完整值，模型看到的是 `run_code` 的外层结论，
   两者都不经过这里。
3. **监听器抛了就落回原内容，且这次派发不失败**（D3）。收敛不是容错，是语义：一个坏监听器让整条
   路径抛的症状是**这次子派发干脆不落盘**，日志少一条、几周后才显形。
4. **路由键是外层调用的主体**（D4）：子调用没有自己的代理。三个方向都钉：同主体收得到、别的主体
   收不到、没有主体时打标的监听器也收不到。正对照是全局监听器三次都听见了。

外加一条**分家判据**（D5）：这条瀑布**不是** `tools/result`。把 `spill` 一类的东西挂到 `Result`
上看起来更省事，代价是"它们会开始改写原生工具结果"——上游恰好没让它们改。D5 两个方向都判：
原生调用时 dispatch-log 一次不被叫，跑瀑布时 `tools/result` 一次不被叫。

⚠️ **一处刻意的不同**：上游记日志用 `logger.warn`、文案是 `tools: ptc-dispatch-log listener
failed for <name>: …`；本仓用 `Logger.Error` 并把子调用 id 写进去
（`tool "<name>" (<subCallId>): tools/ptc-dispatch-log listener failed: …; logging the original
settled content`）。日志文案不是线格式契约，而子调用 id 是排障时唯一能把一条记录对回某次程序运行
的东西。**收敛的结论与文案的后半句逐字照抄。**

### 四、cwd：三条分支照抄，接缝只开被消费的那一格（`C315`）

§208 要求"这一格必须在 B3.9f 定下来"，因为 `run_code` 的 `cwd` 是程序唯一能看见的目录。落法：

| 分支 | 行为 | 判据 |
|---|---|---|
| 没有主体（原生部署 / 没人认领的程序） | 返回 `null`，**连服务都不问** | C1 |
| 有主体、部署里没有 `workingDirectory` | 抛 `dsh-tools: run_code with an Agent requires workingDirectory` | C2 |
| 有主体、服务在场 | 问 `ensure(agent, signal)`，信号是**本次运行**那条（不是外层的） | C3 |

**接缝只开一格**：上游那个服务是 `{ defaultDirectory, get(session), ensure(agent, signal) }`，
而 `core/tools` 全文只读 `ensure` 一次 ⇒ `IWorkingDirectorySeam.EnsureAsync(agent, signal)` 声明在
`Dsh.Tools`（依赖方向 = 服务 → 工具，同 `C309` 的审批接缝），服务名沿用上游字面量
`workingDirectory`。另两格属于那个包自己：在这里照抄等于把"默认目录怎么算"与"会话 header 的 cwd
怎么取"的第二个答案写进工具层。**缺口只到"服务本体未移植"为止**（`C315`），闭包与文案不再打折。

⚠️ C2 那条判据断言的是**整句文案**，所以 M13（把 `workingDirectory` 改成 `a working directory`）
就是它的牙齿：一个字都不能漂。⚠️ C3 断言"收到的信号是 `call` 那条"，而夹具里执行的信号是另一条
——M14（换成 `run.Execution.Signal`）正是靠这一格分岔。

**这一片还顺手做了 §208 记的那件实证**：`src/Dsh.Tools/Dsh.Tools.csproj` 补上
`ProjectReference ..\Dsh.Ptc.Runtime\…`（此前 7 条里没有它）。于是"`Dsh.Ptc.Runtime` 落 L4 是因为
`Dsh.Tools`（L5）要引它"这句话**第一次有了引用**；方向向下、且 `Dsh.Ptc.Runtime` 不引
`Dsh.Tools`，架构护栏 34 条全绿。

### 五、第四件（`run_code` 的保留名占位）：决定**不造占位工具**

§208 第四件是"保留名占位收口"。这一件的结论是**什么都不做，但把为什么写下来**：

- **不造占位**：一个名为 `run_code` 的假定义会向模型宣告一个跑不起来的工具（`mode: ptc` 的可见面
  里它是唯一的可调用工具）。上游的传输件是 `createRunCodeTool(...)`——完整的那一个，
  建在第一次被需要时（`requirePtcTransport`）。
- **名字的四面墙已经在 §203 落齐**：`Register`（全局与 `At(...)` 作用域同一条路径）、
  `restrict` 的 allow 与 deny 两个方向。判据是 `RegisterRejectsTheReservedTransportName` 与
  `RestrictFailsLoudOnAnUnscopedCallAnEmptyFilterAndNamesItDoesNotInherit`，§203 的 M5 打红。
- **"占位者"那一半归 B3.9h**：上游那条用例（`ptc.spec.ts` 381–387）的后半段要求的正是
  **传输件恰好一条、描述里含 `Execute a TypeScript program`、`get(RUN_CODE_NAME, agent)` 与
  `get(RUN_CODE_NAME)` 是同一个实例**。今天没有主体可判——把它写进 B3.9f 只会得到一条
  "断言此刻不存在"的判据，而那类判据在桥落地那一刻必须被删掉。

### 六、可见性护栏：`internal` 一旦变 `public`，什么都不会红

`ToolRuntime.ExecuteAsync` 是公开的单次语义入口；那六个门面是**桥的**，不是插件扩展点。但把
`internal` 改成 `public` 之后：编译过、16 条判据全绿、18 条变异全红——**没有任何东西会响**。
于是 `Dsh.Architecture.Tests` 加了两条**读元数据**的判据（`ToolSeamVisibilityTests`）：

| 判据 | 钉什么 |
|---|---|
| V1 | `ToolRuntime` 上的 `internal` 方法**恰好**是那六个；每一个都 `IsAssembly` 且非 `IsPublic` |
| V2 | `StagedStep` 与 `ToolStage` 两个形状类型 `IsNotPublic` |

两个方向都钉：只钉"这六个是 internal" ⇒ 有人加第七个分片没人问；只钉"没有多出来的" ⇒ 改成
public 照样绿。**清单恰好相等 ＋ 逐个 `IsAssembly`**，任何一次挪动都要显式改那份清单。

### 七、判据账（16 ＋ 2）与 18 条变异

`Dsh.Tools.Tests` **229 → 245**（＋16）、`Dsh.Architecture.Tests` **32 → 34**（＋2）。
分项按 `describe` 式分组各数一遍：staged **8**、dispatch-log **5**、cwd **3**、元数据 **2** ＝ 18。

| 变异 | 打在哪儿 | 实测红 | 计数 |
|---|---|---|---:|
| M1 prepare 顺手派发 | `PrepareStagedAsync` 的 `Dispatch` 支 | S2 / S3 / S5 | 3 |
| M2 dispatch 一律终局 | `NeedsPostExecute` 被丢掉 | S1 / S3 / S4 | 3 |
| M3 finalize 不跑 post-execute | `FinalizeStagedAsync` → `FinishExecution` | S1 / S4 / S5 / S7 | 4 |
| M4 finish 也过策略 | `FinishStaged` → `FinalizeExecutionAsync` | S4 | 1 |
| M5 prepare 把否决归一成终局 | `StepKind.PostResult` 支 | S7 | 1 |
| M6 放弃当成还有一圈 | `CallerCancelled` 那支 | S6 | 1 |
| M7 闸门里抛出的不兜住 | `PrepareExecutionAsync` 的 catch | S8 | 1 |
| M8 瀑布的返回值被丢掉 | `ShapeDispatchLogAsync` 的返回 | D2 | 1 |
| M9 监听器抛了不收敛 | 那个 `catch` 加一条恒假的 `when` | D3 | 1 |
| M10 瀑布不按主体过滤 | 去掉 `_ctx.Filtered(carrier.Admits)` | D4 | 1 |
| M11 瀑布挂到 `tools/result` 上 | 事件名换成 `ToolEvents.Result` | D2 / D4 / D5 | 3 |
| M12a 无主体也问服务 | 删掉 `Agent is not { }` 的短路 | C1 | 1 |
| M12b 谁都不问工作目录 | 整个方法直接返回 `null` | C2 / C3 | 2 |
| M13 文案改一个词 | `requires workingDirectory` → `requires a working directory` | C2 | 1 |
| M14 ensure 收到的不是本次运行的信号 | `signal` → `run.Execution.Signal` | C3 | 1 |
| M15 落盘的是重新投影的一份 | 默认 `next` 换成 `new List<…>(content)` | D1 | 1 |
| M16 门面改成 public | `ShapeDispatchLogAsync` 的 `internal` → `public` | V1 | 1 |
| M17 形状类型改成 public | `ToolStage` ＋ `StagedStep` 成对放宽 | V2 | 1 |

**18 条变异 18 红 / 0 绿 / 0 挂住 / 0 编译失败**（终跑：一次基线绿 → 逐条重建 → 跑类过滤器 →
末尾还原后再绿）。**覆盖按去重后的判据名数：18 / 18**，唯一因 18 个——没有哪两条变异共用同一个因，
也没有哪条判据只靠别人顺带绿。

**三处实测修正（都是信息，不改判据去凑）**：

1. **M1 的预判多算了一条**：以为 S1 也会红，实测绿。原因是 M1 只是把"哪一段在哪个门面里跑"挪了，
   事件序列与结论**逐位相同** ⇒ S1 判得到"总和等于一次跑完"，判不到"边界挪动"。预期改成
   S2/S3/S5，并把这句话写进 M1 的注释。
2. **M16 第一版 BUILD-FAILED**（`CS0050`：`Task<StagedStep>` 的可访问性低于方法）。这条本身是
   发现：**两个返回 `StagedStep` 的门面，编译器不让它们变 public**——除非连形状一起公开。于是
   M16 改打 `ShapeDispatchLogAsync`（签名全是公开类型），那四个才是**只能靠人守**的一半。
3. **M17 第一版也是 BUILD-FAILED**（`CS0051`：`StagedStep` 的构造与 `Deconstruct` 参数类型
   `ToolStage` 可访问性更低）⇒ 必须**成对**放宽两个类型才能编译。这条同样是发现：V2 那条判据
   的牙齿只在"一次放松一整道边"的改法上——而那恰好是最可能发生的那种改法。

⚠️ **一处仍然没有变异的判据**：V2 之外的第二条"清单恰好相等"与"逐个 `IsAssembly`"是**同一个
判据里的两个断言**（V1 一个名字），M16 一次打红它整条；它们不各自记账。

### 八、下一步

**B3.9g**（`run_code` 的定义面：flavor 表、`controlParameters`、`escalationGuidance`、
`resolveFlavor`、`jsonNormalizeArgs`、`renderValue`、`CodeRunFailedError`）的前置已经齐了。
它的判据是 `mode-aware wire contribution` **26** ＋ `per-program execution controls` **13**。
⚠️ **这一行已被 §210 重划**：那 26 是"执行次数"且上游真值是 27，`per-program execution
controls` 的 13 条全落在 `execute()` 上、不归本片。以 §210 第三节为准。

## §210 B3.9g 的前置实测：判据账重算（111 → 127），且"定义面"不能独立成片（只量不动手）

§209 收尾写着"B3.9g 的判据是 `mode-aware wire contribution` **26** ＋ `per-program execution
controls` **13**"。按 §198 的老规矩，动手之前先把这两列**逐格量一遍**。量出来的第一件事是：
**上游的判据账一直是错的**，而且错的方式正是 §205 记过的那种——表格里有一列没人验算。

### 一、`it.each` 的行数之前没数：111 不是 127

§208 的判据表只有"`it` 声明"那一列是真数过的（109，与 §205 的 109 一致）；"执行"那一列是
**推算**出来的：`109 + 2`，理由是"两处 `it.each`：一为 2 行语料、一为 2 种语言"。实测
`packages/core/tools/tests/ptc.spec.ts` 有 **9 处 `it.each`**，逐处取数组的字面量行数：

| 行 | `it.each` 的语料 | 行数 |
|---|---|---:|
| 180 | `{ mode: 'ptc', language }` × typescript/python | 2 |
| 465 | `['typescript', 'python']` | 2 |
| 1668 | 四种输出组合（logs／result／两都有／空） | 4 |
| 2261 | 两个 sandbox 结果 | 2 |
| 2346 | `[0, -1, NaN, +Infinity, '1000', null]` | **6** |
| 2376 | 四种升级配对 | 4 |
| 2392 | `['rejected', 'cancelled', 'unavailable']` | 3 |
| 2423 | `['caller', 'policy']` | 2 |
| 2498 | `['function-body', 'repl']` | 2 |

9 处声明产出 28 次执行 ⇒ **多出 18 次**，于是合计是 **109 声明 / 127 执行**，不是 111。
分项（`^\s*it(\.skipIf|\.each|)?\(` 逐 `describe` 各数一遍，再把上表的行数补进去）：

| `describe` | 声明 | 执行 | 多出的 18 次在哪 |
|---|---:|---:|---|
| `mode-aware wire contribution` | 25 | **27** | 180(2) ＋ 465(2) |
| `the run_code dispatch bridge` | 45 | **48** | 1668(4) |
| `per-program execution controls` | 13 | **24** | 2346(6) ＋ 2376(4) ＋ 2392(3) ＋ 2423(2) |
| `the sub-dispatch scheduler (native concurrency contract)` | 10 | 10 | — |
| `per-agent presentation` | 9 | 9 | — |
| `PTC standing file policy and sandbox outcomes` | 4 | **5** | 2261(2) |
| `PTC state ownership` | 2 | **3** | 2498(2) |
| 顶层 | 1 | 1 | — |
| **合计** | **109** | **127** | **18** |

⚠️ **这处错在哪儿**：§208 那一列给 controls 写了"13 / 13"，而那 4 个 `it.each` 一数就是 24。
"逐格相加＝合计"这条纪律当时只对**声明**列做过，**执行**列是照抄的推算值。以后凡是写"执行次数"，
必须把每一处 `it.each` 的行数单独列出来（如上表），否则它在字面上与真值分不开。
**没有跑 `pnpm vitest`**：上游仓 `node_modules` 未装（`ls node_modules/.bin/vitest` 空），
所以这一列是**按源码数的**，可复现的方法是"点出 9 处 `it.each`、逐个数数组字面量"。

### 二、三个结构性发现（决定怎么切，而不是决定写多少）

**① 装配面整段没移植，而 25 条里 19 条压在它上面。**
本仓 `ToolRuntime.WireSchemas`（`src/Dsh.Tools/ToolRuntime.cs:1427`）现在是"把可见表全量投影"，
`mode` 一个字都没读；`tools:sdk` / `tools:ptc-only` 两个提示词段**零注册**（`grep -c "tools:sdk"
src/` 只有 `TsTypes`/`PyTypes` 的渲染函数与 `PromptOrders` 的序号 5000）；`requirePtcRuntime`、
`requirePtcTransport`、`sdkSchemas` 三个方法不存在；`View` 也没有"最后追加保留名"那一格
（上游 `index.ts:1218–1225`）。⇒ 25 条里只有 6 条（490/521/534/551/465/505）读的是**定义面**，
其余 19 条读的是装配（提示词贡献、SDK 正文、作用域遮蔽、`toolOrder` universe、HMR 释放）。

**② 定义面在 C# 表达不出"惰性"。**
上游用 `Object.defineProperty(definition, 'description' / 'parameters', { get })`
（`ptc.ts:770–790`）让**投影那一刻**才求值，于是同一份定义在挂上 ruby 运行时之后**读**才抛
（判据 534），在没挂运行时的时候**读**就降级成 TypeScript（判据 551）。本仓
`ToolDefinition.Schema` 是 `ToolSchema` 的**值快照**（`C286`：`Dsh.Ai.ToolSchema` 是 sealed
record，"读 schema"就是读那一份）。冻结在注册时刻的后果是：534 会在 `get()` 里抛（判据要求
"读 `description`"才抛）、521 的 python 分支会因为注册早于运行时挂载而永远是 TS。⇒ 需要**一格
委托**（投影时求值），见第三节的 `C317`。

**③ `per-program execution controls` 13 条全都落在 `execute()` 上，而沙箱升级那一层零移植。**
它们断言的是 `runtime.lastRequest`（"程序有没有真的启动"）与 `result.isError`，而 5 条要
`APPROVAL` 面：`validateEscalationArgs` / `approveEscalation` / `ESCALATION_TARGETS`
（`packages/sandbox/sandbox/src/escalation.ts`，208 行）在本仓 **`grep -c Escalation src/` = 0 命中**。
`Dsh.Sandbox.Policy` 只有**策略服务**（`C293` 明写"执行侧还没有移植计划"）。⇒ 这 13 条不是
"定义面"的判据，把它们记在 g 名下会让 g 的验收标准落在一个不存在的模块上。

### 三、按"哪一片的判据打得动它"重划（不是按文件行数切）

| 片 | 内容 | 判据（声明／执行） | 前置 |
|---|---|---|---|
| **B3.9g**（重划） | `run_code` 的**定义面 ＋ 装配面**：三段 flavor、`controlParameters`、`escalationGuidance`、`resolveFlavor`、两个投影时求值的 getter、`jsonNormalizeArgs`、`renderValue`、`CodeRunFailedError`；`View` 追加保留名、`WireSchemas` 两支、`SdkSchemas`、两个提示词段、`RequirePtcRuntime`、`RequirePtcTransport` | wire **25／27** ＋ 2320（它读的全是 `tools.schemas()`，其 `execute` 尾巴走"运行前校验"就够）＝ **26／28** | B3.9f |
| **B3.9h** | 桥本体 ＋ 调度 ＋ 运行控制：绑定枚举、子调用 id、日志、结果延迟、abort、调度器、`timeoutMs`／`sandbox_permissions`／`justification` 的校验与审批 | bridge **45／48** ＋ scheduler **10／10** ＋ controls 余下 **12／23** ＝ **67／81** | B3.9g ＋ 沙箱升级面 |
| **B3.9i** | 收口：`presentAs` 的作用域投影、常驻文件策略、状态归属、`presentationMeta` 冻结 | **16／18** | B3.9h |
| | | **109／127** | |

⚠️ **这张表是 §210 当时的分法，两处已被 §212 修正**：后来多出一片 **B3.9j**（沙箱升级面，
`escalation.spec.ts` 13／14，**不在这 109 条里**），而 `never exposes run_code to programs`
那条从 g 让给了 h ⇒ **h 是 68／82 而不是 67／81**、i 是 17／19 而不是 16／18（g 让掉的另一条
`treats expert assembly…`）。最新的判据账以 §212 第七节为准，本表的 109／127 是"`ptc.ts` 那一份"的口径。

**为什么 2320 归 g 而不是 h。** 它的五条断言读的全是 `tools.schemas()` 拿到的 schema：
`Default 120000; capped at 600000`（`controlParameters` 按 `runtime.timeout` 换描述）、
`sandbox_permissions`（`runtime.sandboxMode` 在场才出现）、`Nested tools retain their own
policies`（`escalationGuidance`）、`Programs start with an empty environment.`
（`runtime.executionInstructions`）、以及那句 cwd 说明（`runtime !== undefined` 才追加）。
python 那半段是"没有 timeout 就没有 `timeoutMs`；描述里没有 instructions；描述里有 cwd 那句"。
它只有**尾巴三行**碰 `execute`，而那三行断言的是"`timeoutMs` 在这个运行时上不可用"⇒
`result.isError` 且 `lastRequest` 未设置——**运行前校验**就足以给出，不需要跑程序。

**为什么 g 的 `execute` 只落"运行前校验"。** 上游 `execute` 的第一步是
`args.description.trim().length === 0` → `invalid description: …`，第二步 `requireRuntime()`，
第三步才进 `run()`（escalation → timeout → 审批 → cwd → 调度）。g 落前两段 ＋ `timeoutMs`
两条校验；程序真启动的那一段（`runtime.resolve/run`）与它下面的一切归 h。**这一刀的判据在
h 那侧**：`it('executing run_code under a missing runtime is a structured isError, not a crash')`
与 2320 的尾巴都打在这一层上。⚠️ 交接时要写清：g 的 `execute` 是**半截**，h 补的不是"几个 if"
而是"`runtime.RunAsync` 以下整条管线"；两片之间 `run_code` 的**可观测行为**是"能在 schema 里
看见、调用会失败"——这正是 534/551 所要求的"读 schema 时要抛/要降级"的同一种诚实。

### 四、本片要动的两处结构（先记下来，落的时候登号）

1. **`ToolDefinition` 加一格委派**（`C317`）：`Func<ToolSchema>?` 形状的"投影时重算"，
   `SchemaOf` 读它。理由见第二节 ②。⚠️ 这一格**不能**用默认参数掩盖：上游那两个 getter 是
   *enumerable 的既有属性*，本仓的可空委托就是"挂没挂"本身（`C286` 的同一条）。
2. **`ToolView` 要能装下保留名而 `RestrictableNames` 装不下它**：上游 `view()` 末尾
   `visible.set(RUN_CODE_NAME, requirePtcTransport())`，而 `knownNames`/`restrictableNames`
   在它之前就冻结了——于是 `run_code` **可见但不可被 `restrict()` 命名**（判据 397 的
   前半句）。本仓 `ToolViewBuilder.Build` 现在把三者一起产出，追加保留名必须**只动 `Visible`**。

### 五、下一步

按第三节的 g 开工：先落定义面（纯函数，判据 490/521/534/551/465/505 ＋ 2320 的 schema 半段），
再落装配面（`View` 追加、`WireSchemas` 两支、`SdkSchemas`、两个提示词段、两处响亮失败），
最后是 `execute` 的运行前校验。判据 **26 声明 / 28 执行**，一条都不外借。

## §211 B3.9g：`run_code` 的定义面＋装配面（判据 24 条、变异 17 条 17 红、`C317`）

§210 把 §208 的切法重划过一次：这一片**不是**"定义面"，是"定义面＋装配面"，因为那 25 条上游
判据里 **19 条压在装配上**，而装配在本仓此前是"把可见表全量投影"（没有 `mode` 这一支）。判据
来源按重划后的账：`mode-aware wire contribution` **24／26**（25 条里让掉 2 条，见第五节）＋
`per-program execution controls` 的 **2320**（1／1）＝ **24 声明／26 执行**，实测
`Dsh.Tools.Tests` **271**（245 ＋ 26），全绿。

### 一、落了什么

| 件 | 位置 | 一句话 |
|---|---|---|
| 三段 flavor ＋ `FlavorFor` | `RunCodeDefinition.cs` | TS／TS-function-body／Python；两段文本同源，模型不会照着"写异步函数体"去写、又被"写完整程序"校验 |
| `DescriptionParamDescription` | 同上 | `description` 参数的文案，与语言无关 |
| `Controls` ＋ `ControlParameters(runtime)` | 同上 | `timeoutMs`／`sandbox_permissions`／`justification` 按运行时的两格能力裁剪（没有运行时 ⇒ 交基础表） |
| `EscalationGuidance(runtime)` | 同上 | 一句话、两个落点：描述末尾（事先知情）与失败文本末尾（事后别重放） |
| `ResolveFlavor(peek)` | 同上 | 没运行时降级 TS；`Object.hasOwn` 守卫换成 `ContainsFlavor` 并**自己拥有**"报了未知语言"那一格 |
| `RenderValue` / `RenderJsonValue` | 同上 | 迭代式渲染（显式栈），缩进超过 10 字符整棵子树压平 |
| `Render` | 同上 | 日志 ＋ 返回值 ＋ 沙箱两句；全空时 `(run_code completed with no output)` |
| `Create(execute, peek)` | 同上 | 静态 spec 编译一次（校验与语言无关）＋ `EmitSchema` 挂上投影时重算 |
| `View` 追加保留名 | `ToolRuntime.cs` | 只进 `Visible`，不进 `knownNames`／`restrictableNames` |
| `WireSchemas` 两支 | 同上 | native＝全表；ptc＝**先** `RequirePtcRuntime`（权威错误是渲染器表那条）**再**投影，只留 `run_code`，`knownNames` 也只有它 |
| `SdkSchemas` / `SdkRenderers` / `SdkSection` / `CollapseSection` | 同上 | SDK 正文按语言选渲染器（`Interpolate = false`）、折叠规则排 800（在每个工具的引导段之前） |
| `RequirePtcRuntime` / `PeekRuntime` | 同上 | 两处响亮失败：没有运行时（指名两种修法）／语言没有渲染器（列出已知两种） |
| `RunCodePreflightAsync` | 同上 | `execute` 的**前三段**：描述非空 → 要运行时 → 预算两条；之后是一条 `NotSupportedException`（诚实标出桥未移植） |

### 二、三处结构决定（都是"上游有、本仓没有那个承载物"）

**① `ToolDefinition` 多一格 `EmitSchema`（`C317`）。** 上游的 `description` / `parameters` 是
`Object.defineProperty` 的**可枚举 getter**，"投影那一刻"才求值：同一份定义在挂上 ruby 之后
**读**才抛（534）、没挂运行时**读**就降级（551）。本仓的 `Schema` 是值快照，冻结在注册时刻
——冻结的症状不是"文案旧了"，而是那两条判据失去落点（该抛的那次在 `get()` 里就抛、该降级的
那次永远读不到运行时）。落成 `Func<ToolSchema>?`，只有 `run_code` 挂它。

**② `ToolView` 的三个集合必须分账。** 上游 `view()` 末尾把 `run_code` 塞进 `visible`，而
`knownNames` / `restrictableNames` 在那之前就冻结了——于是它是"看得见、可以在 `toolOrder` 里
被点名、但不可以被 `restrict()` 命名"的。本仓原先把三者一起产出，这一片给 `Build` 加了
`reserved` 参数，**只**动 `Visible`（判据：`KeepsRunCodeInTheToolOrderUniverse…` 判前者，
`ReservesTheNameAgainstScopedShadows…` 判后者）。

**③ `EscalationTargets` 不能写成静态字段。** 它被 `Controls` 的静态初始化引用，而静态字段按
**声明序**初始化：写在后面时 `Controls` 里读到的是 `null`（`enum: null` 的参数表会在装配时才
炸）。改成每次现算的表达式属性——三处消费都是"读一下就丢"。

### 三、判据的两处"让掉"，与它们各自的归属

| 上游判据 | 为什么不在这片 | 归谁 |
|---|---|---|
| `never exposes run_code to programs (no recursive dispatch path)` | 断言的是**绑定表**长什么样（程序手里有没有那个句柄），没有桥就没有观察面 | B3.9h（桥本体） |
| `treats expert assembly output as authoritative in mode ptc` | 走 `system-prompt/assemble` 瀑布的权威性，与工具侧一行代码都不相干（这一片只提供"贡献什么"，不提供"别人改过怎么办"） | B3.9i（收口） |

于是全片账重新对齐：g **24／26**、h **68／82**、i **17／19**，合计仍是 **109／127**。

### 四、一处**假变异**（M1 第一轮）

M1 原写"把 `new List<ToolSchema>(view.Visible.Count)` 改成 `(0)`"，跑出来 **GREEN**。原因：
那一格只是**容量**，后面 `foreach` 照样 `Add` ⇒ 两种写法在任何输入上都同形，是**哑变异**。
改成"`every.Add(...)` → `_ = ...`"（只投影不装表）才红。§204 记过同一课：**先问两种写法在
哪些输入上分岔**，再写变异。

### 五、下一步

**B3.9h**（桥本体 ＋ 调度 ＋ 运行控制，**68／82**）的三件前置**已经齐了**：staged 四步
（§209）、`tools/ptc-dispatch-log` 瀑布（§209）、`cwd` 接缝（§209），加上本片的"`execute` 是
半截、桥补 `runtime.RunAsync` 以下整条管线"这个明确的接缝。⚠️ 但它还缺**一件本仓完全没有的
东西**：沙箱升级面（`validateEscalationArgs` / `approveEscalation` / `ESCALATION_TARGETS`，
`packages/sandbox/sandbox/src/escalation.ts` 208 行，本仓 `grep -c Escalation src/` = 0）——
`per-program execution controls` 的 12 条里有 5 条要它。开工前先按 §198 量一遍那 208 行，
再决定是"先落升级面（新片 B3.9j）"还是"把 h 的 12 条再拆一半"。

### 六、变异表（17 条 17 红 / 0 绿 / 0 编译失败 / 0 挂住）

| 变异 | 打哪儿 | 打红的判据 |
|---|---|---|
| M1 | native 支只投影不装表 | `NativeModeContributesEverySchema…` |
| M2 | ptc 支不筛保留名 | `PtcModeContributesExactlyRunCode…` |
| M3 | `knownNames` 交过滤前的全集 | `RejectsTheAssemblyWhenToolOrderNamesANativeTool…` |
| M4 | `View` 不追加保留名 | `PtcModeContributesExactlyRunCode…`（并连带 15 条） |
| M5 | 限制面放行保留名 | `ReservesTheNameAgainstScopedShadows…` |
| M6 | SDK 声明不排除 `run_code` | `PtcModeContributesExactlyRunCode…` |
| M7 | 不查渲染器表 | `RejectsEveryAssemblyWhenTheLanguageHasNoRegisteredRenderer` |
| M8 | SDK 段参与插值 | `PreservesLiteralBracesInTheSdkText` |
| M9 | 折叠段永不发正文 | `PtcModeStatesTheRunCodeOnlyRule…` |
| M10 | 投影不重算（`EmitSchema` 被忽略） | `EmitsATypescriptFlavoredSchema…`（并连带 4 条） |
| M11 | 不拼运行时自己的程序说明 | `AdvertisesConfiguredTimeoutValues…` |
| M12 | 不拼 cwd 那句 | `AdvertisesConfiguredTimeoutValues…` |
| M13 | 上限写成默认值 | 同上 |
| M14 | 预算能力判断成不可达 | 同上 |
| M15 | flavor 守卫恒真 | `ResolvesTheFlavorLazilyAndFailsLoud…` |
| M16 | 降级目标换成 Python | `DegradesTheFlavorToTypescript…` |
| M17 | 函数体与 REPL 判反 | `EmitsATypescriptFlavoredSchema…` |

**按去重判据名数**：17 条打到 **10 个**不同判据（`Advertises…` 独占 4 条、`PtcModeContributes…` 3 条）。
`Advertises…` 那 4 条是**同一个因的不同后果**（三个字段 ＋ 描述的两段），不算"一个变异打红四处覆盖"。

### 七、这一轮额外抓到的三件事

1. **`run_code` 的"native 不呈现"那半今天不可达。** `CollapseSection` / `SdkSection` 只在
   部署默认不是 native 时**注册**（上游构造器同样），于是"native 作用域渲染空串"这条分支
   在 `PresentAs`（B3.9i）落下之前没有落点。M9 第一版正是打这一侧 ⇒ **GREEN**；改成打 ptc
   那一侧才红。同 `C310` 的处置：如实记"构造不出失败面"，归 B3.9i。
2. **一个变异会把整份跑成"无汇总行"。** M12（删 cwd 那句）第一轮的结果是
   `FAIL: Advertises…` ＋ `<NO SUMMARY>` ——判据进程没给出汇总行。按纪律**不计覆盖**，改过之后
   单独重跑才拿到干净的红。⚠️ "整份无汇总行"这件事本身还没查清（可能是某条判据抛了断言之外的
   异常），列进下一片开工时的第一件事。
3. **一处环境债**：上一轮的变异脚本被 120 秒上限 SIGTERM 掐断在 M12 之后，**源码带着 M12 的
   改动**留在工作树里，而 `RunCodeDefinition.cs` 是**未跟踪文件**（`git status` 看不出来、
   `git checkout` 也救不了）⇒ 紧接着的一整轮变异是在脏树上跑的，全部数字作废、重跑。
   **教训**：变异脚本必须自己验"开工前这一份是 pristine"（比对 `sha256`），并且整轮要放在后台跑。
   同族的另一半这一片也踩了：**还原之后没有重建就报数** ⇒ 那一份 exe 还是 M14 的产物，
   `Total: 271, Failed: 1`；重建后 **271 / 0**。"还原不重建"是五源里的第四条，记在这里。

## §212 B3.9j：沙箱升级面（判据 13／14 ＋ 自有 4、变异 21 条 21 红、`C318`／`C319`）

§211 第五节把下一步的两件事写死了：① 按 §198 量 `escalation.ts` 那 208 行再决定切法；
② 查清"整份无汇总行"。两件这一片都做了——第二件的答案是**它根本不是测试进程的问题**（第六节 ②）。

### 一、先量（结论：它不是"h 里的几个 if"，是另一份 spec）

| 量什么 | 结果 |
|---|---|
| `packages/sandbox/sandbox/src/escalation.ts` | **208 行**，8 个导出符号（`WIDER_MODES`／`ESCALATION_TARGETS`／`validateEscalationArgs`／`sandboxDenialMarker`／`escalationHintMarker`／`sandboxPermissionsDescription`／`EscalationOutcome`／`approveEscalation`）＋ 4 个类型 |
| `tests/escalation.spec.ts` | **135 行**；逐 `describe` 数：ladder **2**、`validateEscalationArgs` **2**、markers **3**、`approveEscalation` **6 块 / 7 次**（一条 `it.each(ESCALATION_TARGETS)` 两值）⇒ **13 声明 / 14 执行** |
| 消费者 | `ptc.ts` 只要 **3** 个（`ESCALATION_TARGETS`／`validateEscalationArgs`／`approveEscalation`）；另 5 个的消费者是 bash／pwsh／fs 三族（`grep` 数过，**三族都还没移植**） |

⚠️ **第一次心算成 14／15**（把 `approveEscalation` 数成 7 个块）。逐 `describe` 数一遍才纠正——
"分项按 `describe` 各数一遍"这条纪律 §200 记过一次，这是第二次。
判据落在**另一个 spec 文件**（不是 `ptc.spec.ts`）、消费者另有三族、且 h 只要其中 3 个符号 ⇒
**独立成片**：h 的 12 条 controls 判据要它，但它自己的 14 次执行不该埋在 h 的 68 里。

### 二、切法被一条分层规则钉死：新工程 `src/Dsh.Sandbox.Escalation`（L4）

- `Dsh.Sandbox.Policy` 是 **L5**（`C293` 明写），`Dsh.Tools` 也是 L5 ⇒ **同层不得横向**
  （§195 把 `AbortSignal` 下移 L1 就是这条）⇒ 升级面只能落在**下方**。它与 `SandboxMode`
  同先例（`src/Dsh.Session/SandboxMode.cs` 就是当年从 `packages/sandbox` 搬下来的那一格）。
- 依赖三条、都是"词表与基础设施"：`Dsh.Session`（`SandboxMode`／`ApprovalOutcome`）、
  `Dsh.Ai`（`ToolCallId` ＋ `JsText`）、`Dsh.Infra`（`AbortSignal`）。
  **刻意不引 `Dsh.Approval`**：上游把审批通道写成**结构化函数形状**而不是 `ApprovalService`
  类型，就是为了这个包不认识审批、也不认识代理。
- 类名是 `EscalationRules` 而不是 `Escalation`：命名空间 `Dsh.Sandbox` 下再放一个同名类型，
  会让任何下辖命名空间（判据工程的 `Dsh.Sandbox.Escalation.Tests`）里写
  `Escalation.ApproveAsync` 时被解析成**命名空间**（`CS0435`）。

### 三、落了什么

| 件 | 位置 | 一句话 |
|---|---|---|
| `WiderModes(mode)` | `Escalation.cs` | 严格更宽的阶梯；**没有更宽时返回 `null`**（上游是 `undefined`，写成空列表会让"到顶"与"不给目标"同形） |
| `Targets` | 同上 | 封闭目标词表**两个值**（只读是地板） |
| `ValidateArguments` | 同上 | 配对校验三支；空白按 **JS 的 `trim()`**（`JsText.Trim`）判 |
| `DenialMarker` / `HintMarker` / `PermissionsDescription` | 同上 | 三段给模型看的文案，逐字（拒绝标记走 `SandboxModes.ToWire`，不是枚举名） |
| `EscalationRequest` / `EscalationDisplayReason` / `EscalationAsk` / `EscalationApproval` / `IEscalationApprover` | 同上 | 形状照抄；两格可空**都是 `required`**（`null` 各自是一种不同的失败，`C303` 的课） |
| `ApproveAsync` | 同上 | 失败关闭的五步：重复 ⇒ 早退不问；不严格更宽 ⇒ 抛；缺通道 ⇒ 抛；缺代理 ⇒ 抛；问 ＋ 四种结局各一句文案 |

### 四、顺手修掉 B3.9g 的一个真缺陷（`run_code` 公告了三个升级目标）

g 里那一格写的是 `EscalationTargets => [.. SandboxModes.All.Select(SandboxModes.ToWire)]`
——**三个值**，把只读（地板）也公告成了一个可以请求的升级目标。上游是**两个**。
它当时没被任何判据抓住，原因很干净：那张表的判据（`the target enum is the closed set`）
住在 `escalation.spec.ts` 里，而 g 只搬了 `ptc.spec.ts`；`run_code` 的参数表本身
一条判据都没有数过 `enum` 里的**内容**（2320 只判 `toContain('sandbox_permissions')`）。
处置：表回到升级面（`EscalationRules.Targets`），`RunCodeDefinition.EscalationTargets` 只是
线格式投影，并**两侧各补一条判据**（`TheTargetEnumIsTheClosedSet…` ＋
`AdvertisesExactlyTheTwoEscalationTargetsWithReadOnlyAsTheFloor`）。
⚠️ 这条缺陷的形状值得记住：**"表在这儿、判据在另一个文件里"** 是最容易长出"自己发明一个值"的土。

### 五、判据：13／14 全部 1:1 ＋ 自有 4 ＝ **17 个方法 / 18 次执行**

- 三处**判得更严**（不是改判）：上游用 `toThrow(/…/)` 与 `toContain(…)` 的地方一律改整句逐字
  ——三句拒绝文案、提示行（含长破折号）、参数描述、宽窄两句、四种结局四句。片段断言下，
  "前缀写错"或"尾巴多加一句"上游都绿。
- **4 条自有各钉一片上游没断过的东西**：
  ① `ReportsNoWiderModeForAValueOutsideTheVocabulary`（C# 的枚举一个转型就能造出词表外的值）；
  ② `TreatsOnlyABomJustificationAsBlank`（JS 认为 U+FEFF 是空白、.NET 的 `Trim()` 不认 ⇒
  一句只有 BOM 的理由会变成"非空"；反方向用 U+0085 做对照）；
  ③ `ForwardsTheCallSignalOnlyWhenTheToolHasOne`（上游 spec 一条都没读 `signal`，
  那行 `...approval.signal ? {signal} : {}` 在它那里删掉是绿的）；
  ④ `RefusesAnOutOfRangeEffectiveModeInsteadOfInventingAWireSpelling`（有效模式落在词表外时，
  那句文案要一个线格式拼法，而拼法不存在 ⇒ 宁可抛 `ArgumentOutOfRangeException`）。
- 另一条 1:1 换了**构造方式**：上游的 `'bogus' as never` 在本仓是 `(ApprovalOutcome)7`
  （`C308` / `C318` 同族的"类型正确、词表之外"）。文案也一并钉住（`unknown approval outcome: 7 …`）。

### 六、变异：21 条 21 红 / 0 绿 / 0 编译失败 / 0 挂住

| 变异 | 打哪儿 | 打红的判据 |
|---|---|---|
| M1 | 只读的阶梯少一级 | `ReadOnlyEscalates…`（并连带 6 条——没有一次真的放宽，整条审批路径都走不到） |
| M2 | 工作区可写也能"升"到只读 | `ANarrowerOrUnsupportedTargetFailsClosedWithoutAsking` |
| M3 | 阶梯到顶返回 `[]` 而不是 `null` | `ReadOnlyEscalates…` ＋ `ReportsNoWiderModeForAValueOutsideTheVocabulary` |
| M4 | 目标词表加回只读（g 的原缺陷） | `TheTargetEnumIsTheClosedSet…` |
| M5／M6 | 配对校验各删一支 | `RejectsOneFieldWithoutTheOtherAndABlankJustification` |
| M7 | 空白判定换 .NET 的 `Trim` | `TreatsOnlyABomJustificationAsBlank` |
| M8 | 拒绝标记用枚举名 | `TheDenialMarkerNamesTheMode` |
| M9 | 提示行少了末尾那半句 | `TheHintMarkerNamesTheFamilySubject` |
| M10 | 参数描述不接动作名词 | `ThePermissionsDescriptionNamesTheFamilySubject` |
| M11 | 删掉"重复模式早退" | `RepeatingTheEffectiveMode…`（两行 Theory 各红一次） |
| M12 | 删掉严格更宽的守卫 | `ANarrowerOrUnsupportedTargetFailsClosedWithoutAsking` |
| M13 | 缺通道／缺代理两句文案互换 | `AMissingApprovalServiceAndAnAgentlessCall…` |
| M14 | 审计理由丢了目标模式 | `GrantsTheRequestedMode…` |
| M15 | 中文那句的全角冒号换半角 | 同上 |
| M16 | 不转发取消信号 | `ForwardsTheCallSignalOnlyWhenTheToolHasOne` |
| M17 | 被拒当成放行 | `MapsEachNonGrantOutcomeToItsDistinctVerbatimText` |
| M18 | 词表外的结局落回放行 | `AnOutcomeOutsideTheClosedVocabulary…` |
| M19 | 批准后返回有效模式而不是请求的模式 | `GrantsTheRequestedMode…` |
| M20 | 词表外的有效模式用数字顶替拼法 | `RefusesAnOutOfRangeEffectiveMode…` |
| M21 | "缺理由"写成"有模式" | `AcceptsNeitherFieldOrBoth…`（**接受侧的对照**：M5／M6 只打拒绝侧，碰不到它） |

**按去重判据名**：**18 个执行名全部至少被打到一次**（17 个方法；`Repeating…` 的两行各算一个）。
**唯一因**：21 个——M14／M15／M19 三种不同的因打同一条，M5／M6 打在配对校验的两支。
M1 一个因打红 7 条是**同一个因的不同后果**（阶梯里那一格是所有"真放宽"用例的必经之路），
不算"一条变异覆盖七处"。

**这一轮的四处教训（全是"数字对不上"的源头）**：

1. **假绿：跑法坏了。** 第一版脚本传 `-class Dsh.Sandbox.Escalation.Tests`——那是**命名空间**，
   xunit 一条用例都不选、汇总行报 `Total: 0`，而脚本把"没有失败"判成 GREEN ⇒ **20 条变异 20 绿**。
   症状就摆在脸上：**"全绿"本身不可能**。现在整份跑（18 条、0.2 秒，比挑类还快），
   并把 `Total: 0` 直接判成"跑法坏了、整轮作废"。
2. **§211 那个"整份无汇总行"的真凶找到了。** 汇总行解析按逗号切字段再找 `startswith("Total:")`，
   而第一段是 `Dsh.Sandbox.Escalation.Tests  Total: 18`——它以**工程名**开头 ⇒ `total` 永远 0，
   `failed` 反而正常。症状因此是"红得对、但被标成 `<NO SUMMARY>`"，看起来像测试进程的异常。
   §211 第七节第 2 条据此挂账"未查清"，这一片查明是**解析器 bug**，两个脚本（`mut_runwire.py`
   与 `mut_escalation.py`）都改成正则整行取。
3. **"还原不重建"又踩一次。** M1 之后源码已还原，但 exe 还是 M1 的产物，于是"干净跑"报 6 红。
   处置：每次变异开工前先重建、并核 `total == 0` 的跑法。
4. **`\\s`／`\\d` 写进脚本又炸一次。** 用 heredoc 拼正则时落盘成 `Total://s*`（`\\s` → `//s`），
   整条正则失效——**"含转义的一律用 Edit 写、不用 heredoc"** 这条纪律再记一遍
   （这次改成 `[0-9]+` 与 ` +`，一个反斜杠都不带）。

### 七、判据账重新对齐（把 §211 那两格的算法写清，免得下一片再算一次）

`per-program execution controls` 那 8 个 `describe` 的量法见 §210。本片落定之后：

| 片 | 组成 | 合计 |
|---|---|---|
| **B3.9g**（已落） | wire 25／27 里吃 **23／25**（让掉 2 条）＋ controls 的 2320 **1／1** | **24／26** |
| **B3.9j**（本片） | `escalation.spec.ts` **13／14**（**不属于 `ptc.ts` 那 109**，是本片自带的账） | **13／14** |
| **B3.9h** | bridge **45／48** ＋ scheduler **10／10** ＋ controls 余下 **12／23** ＝ 67／81 ＋ g 让掉的 `never exposes run_code to programs` **1／1** | **68／82** |
| **B3.9i** | presentation 9／9 ＋ standing 4／5 ＋ ownership 2／3 ＋ 顶层 1／1 ＝ 16／18 ＋ g 让掉的 `treats expert assembly…` **1／1** | **17／19** |
| | | **109／127** |

24 ＋ 68 ＋ 17 ＝ **109**、26 ＋ 82 ＋ 19 ＝ **127**，与 §210 的实测表逐格自洽。
g 让掉的那两条**先记在 h 与 i 名下**（它们是那两片各自要落的判据，不是丢弃），所以这里没有
"让掉"这一栏。若按"每片只算自己真跑过的"来数，h 是 67／81、i 是 16／18，合计会少 2
——**两个口径都对，但必须说清是哪一种**；§211 与本片用的都是"记在下游名下"这一种。

### 八、下一步

**B3.9h**（68／82）的三件前置（staged 四步、dispatch-log 瀑布、cwd 接缝）＋ 本片落的升级面，
**全齐了**。开工头一件是把 `IToolApprovalSeam`（`Dsh.Tools`，`C309`）适配成
`IEscalationApprover`——那一格上 `displayReason` 会被丢弃（`C319`），而升级面的判据已经钉住了
"递下去的那两句逐字正确"，丢弃发生在适配器里，属于另一个接缝。
⚠️ h 的 82 里还有一条 `SIGKILL` e2e 家族要等 `agent-loop` 本体（§206 挂账）。


## §213 第 81 次报数：三个工程的"挂住"不是超时，是竞态（`C320`），量法换成 `degrade_retry.py`

§212 收尾要求"先把三个残缺数补齐再动下一片"。补齐这件事本身变成了一次诊断，结论改写了
`11-test-baseline.md` 里反复出现的那句"名单每轮换人"。

### 一、先证伪"慢"

三个工程（`Boot.Host` 31 / `Llm` 96 / `Loader` 78）在整份跑里被 `TEST_TIMEOUT=180` 掐断，
给出的是残缺数 **3 / 52 / 75**。按纪律单独重跑两次，**都停在 `Starting:` 不出汇总行**。
原来的解释是"这几个工程慢"。这一轮换了个量法证伪它：

| 探针 | 结果 |
|---|---|
| 整份跑、`cwd` 钉仓库根、输出落文件 | 停在 `Starting:`，`timeout 90` 到点被杀 |
| `time` 包住整份跑 | **`user 0m0.108s` / `sys 0m0.312s`**，90 秒里 CPU 时间 0.4 秒 ⇒ 不是"在算" |
| `stdin < /dev/null` | 仍停在 `Starting:` ⇒ 不是等输入 |
| `-parallel none` | 仍停在 `Starting:` ⇒ 不是并行/线程池打满 |
| `-class Dsh.Boot.Host.Tests.BootDiagnosticsTests` | **1.1 秒**，`Total: 4` |
| `-class …BootErrorTests`（同一个 exe，紧接着） | **45 秒不给汇总行** |
| 该类的 11 个方法逐个 `-method` | **全部 1 秒内过**（`1,1,1,1,1,1,3,1,1,1,1`） |
| 整份跑加 `-verbose` | `BootErrorTests` 的 9 条 **0.37 秒**跑完 |

单类挂、逐方法全过、加个 `-verbose` 又全过 ⇒ **挂不挂与判据无关，与这一次的调度有关**。
"第二跑 0 秒"那类历史记录（§196／§209）也是同一件事：第二跑恰好躲开了。

### 二、托管转储给出的现场

`dotnet-dump collect -p <pid>` ＋ `clrstack -all`：

- `ThreadCount: 8`，主线程（`0x5c28`）阻塞在
  `XunitAutoGeneratedEntryPoint.Main` → `TaskAwaiter<int>.GetResult()` → `Task.SpinThenBlockingWait`。
  这一层是 xunit v3 生成的入口，正常。
- 唯一在做事的 worker（`0x11020`，`Cooperative`）栈顶是
  `Dsh.Cordis.Fiber+<AwaitAsync>d__54.MoveNext()`（`Fiber.cs:280` 的
  `while (Inertia is { } waiting) await waiting`），下面依次是
  `UnloadAsync`（`Fiber.cs:540`，`SetExistingTaskResult`）→ `Task.RunContinuations`。
- `dumpasync` 把调用链摊开（**注意它的告警：.NET 11 的 runtime-async 让异步栈不完整**）：

  ```
  Dsh.Cordis.Fiber+<AwaitAsync>d__54
    Dsh.Cordis.Fiber+<RestartAsync>d__55
      Dsh.Cordis.Fiber+<DisposeAsync>d__57
        Dsh.Boot.Host.Boot+<RunAsync>d__3
          Xunit.Assert+<RecordExceptionAsync> → <ThrowsAsync<StartupError>>
            Dsh.Boot.Host.Tests.BootErrorTests+<RejectsARootConfigurationThatCannotBeRead>
  ```

⇒ 挂住的是 **`Fiber.DisposeAsync` 的 `Runtime is null` 那一支**：它走 `RestartAsync()`
（`SetEpoch(INACTIVE)` → `Refresh()` → `AwaitAsync()`），而 `Refresh()` 会用注入表重算一个
**活的** epoch，`SetEpoch` 于是把 `Inertia` 设成 `ReloadAsync()` ——**把正要销毁的 fiber 加载起来**；
加载途中 epoch 又翻回非 INACTIVE，`UnloadAsync` 收尾时那句
`if (_runner.Epoch == EpochInactive) Inertia = null` 便永远看不到 INACTIVE。
`AwaitAsync` 等的是一个不收敛的迁移。

**这不是"上游没断过的那一半"，是 JS→C# 的调度差异**：JS 的 `async` 至少推迟一个微任务，
"迁移任务完成"与"迁移指针被赋值"天然有序；C# 的 async 方法在第一个未完成 `await` 之前**同步跑完**。
`ReloadAsync`／`UnloadAsync` 两处的 `await Task.Yield()` 注释已经把这件事写清楚了，
但 `DisposeAsync → RestartAsync → Refresh` 这条**三跳**链上没有同类保护，一次 yield 挡不住
中间那次 epoch 翻转。归档 **`C320`（gap，未修）**，修法与有界判据写在条目里：
本片不改 Cordis 状态机（会牵动 `Dsh.Cordis.Tests` 55 条与 Loader/Boot 的拆树语义），单独立片。

⚠️ **仓里早就有这条的脚印**：`test/Dsh.Tools.Tests/ToolRuntimePipelineTests.cs` 的
`ApprovalFixture` 结尾写着"主动 `Fiber.DisposeAsync()` 会在这里变成一条与判据无关的等待
（实测：整类连跑时约一半的运行挂在这一句上）"——当时按"测试的毛病"绕开了（不释放上下文），
现在的转储说明**它是 Cordis 层的**：同一个 `DisposeAsync → RestartAsync → AwaitAsync`。
`C320` 落地后那句绕行注释应当可以删掉并换成一条判据。

### 三、量法换成 `degrade_retry.py`

`degrade_baseline.py` 有两个洞，这次都补进去了：

1. **每级只试一次**。既然挂住是竞态，一次拿不到就把"能跑出来的数"当成"跑不出来"。
   新脚本每级重试 3 次（`DEGRADE_ATTEMPTS`），并把"第几次才给汇总行"打出来 ——
   实测确实用上了：`BootDiagnosticsTests` 第 2 次、`BootTreeTests` 第 2 次、
`Llm.AdapterStreamTests` 第 2 次、`Llm.ModelInfoTests` 第 2 次。
2. **`Total: 0` 没有判红**。`-class` 传成命名空间时 xunit 一条都不选、汇总行是 `Total: 0`，
   脚本会把"没有失败"读成 GREEN —— §212 那次 20 条变异 20 绿的假绿正是这个形状。
   新脚本对 `total == 0` 直接返回 `None`（这一级没测到），不给它机会冒充通过。

### 四、这一轮的实测（逐单位相加 ＝ 基线）

| 工程 | 逐单位 | 相加 | 基线 |
|---|---|---|---|
| `Dsh.Boot.Host.Tests` | 4 ＋ 9 ＋ 4 ＋ 4 ＋ 10（五个类；`BootDiagnostics`／`BootTree` 是第 2 次才给） | **31** | 31 ✓ |
| `Dsh.Llm.Tests` | 20 ＋ 17 ＋ 18 ＋ 3 ＋ 17 ＋ 21（`DirectoryAndDiscoveryTests` 类级 3 次都挂 ⇒ 逐方法 16 个相加 18） | **96** | 96 ✓ |
| `Dsh.Loader.Tests` | 5 ＋ 9 ＋ 8 ＋ 16 ＋ 9 ＋ 17 ＋ 14（七个类一次过） | **78** | 78 ✓ |

第 81 次合计两条路同数：`5,346（42 个有汇总行的工程）＋ 205 = 5,551`、
`5,506（第 79 次）＋ 18（新工程）＋ 27（`Tools` 245 → 272）= 5,551`；跳过 **5**、失败 **0**、
工程数 **45**（src 42 ＋ test 49 ＝ 91，与 `grep -c '<Project' Dsh.slnx` 逐位对上）。

### 五、教训

- **"挂住"要先证伪"慢"**：一条 `time` 就能分开"在算"与"在等"。不分开就永远在写"这一轮又换人了"。
- **别用更小的超时去"快速过一轮"**：`TEST_TIMEOUT=180` 把三个"不慢但会挂"的工程变成三个残缺数，
  而残缺数的样子（无失败、条数偏少）**看起来和通过一模一样**。要么按整份口径跑，要么就用降级链。
- **转储比猜有用**：`dotnet-dump collect` ＋ `clrstack -all` 一次就把"哪一层在等"钉死了；
  `dumpasync` 在 .NET 11 上只给调用链、不给完整的等待对象（它自己会告警）。
- **判据会挂住这件事，反过来也会挂住报数**。这一条以前只写在判据纪律里（给有界等待让它变红），
  现在有了生产侧的例子：`C320` 的修法之一就是"把不收敛变成一次响亮的失败"。

## §214 B3.9h 第一片：审批接缝适配器（判据 4 条、变异 5 条 5 红、`C319` 的丢弃点正面判住）

§212 第五节写的开工头一件事就是它：把 `IToolApprovalSeam`（`Dsh.Tools`，`C309`）适配成
`IEscalationApprover`（`Dsh.Sandbox.Escalation`，L4）。这一片只做适配器这一条边，
桥本体（`peekApprover` 之后的调用、调度、运行控制）留在下一片。

### 一、为什么适配器只能住在这里

两头的接口分属两个工程：`IToolApprovalSeam` 在 `Dsh.Tools`（L5），`IEscalationApprover` 在
`Dsh.Sandbox.Escalation`（L4）。同层不得横向（§195），L4 也看不到 L5 ⇒ **唯一**同时看得见两者的
地方就是消费者 `Dsh.Tools`。升级面自己的注释已经把这句话写死了（"接口住在这里，适配器住在
消费者"），上游也是这么分的：工具层闭包住 `ctx.approval.request(...)` 再递给 `approveEscalation`，
沙箱包既不认识审批包、也不认识代理包。

```csharp
public Task<ApprovalOutcome> AskAsync(EscalationAsk ask) =>
    seam.RequestToolApprovalAsync(ask.Agent, ask.ToolName, ask.CallId, ask.Reason, ask.Signal);
```

五个字段四个原样过，`DisplayReason` **没有去处**——这一行就是 `C319` 的丢弃点。
`Peek(ctx)` 与 `ToolRuntime` 里那句审批查找是**同一个查找**（同一个服务名、同样 `strict: false`）：
升级提问与工具审批不该在"装没装"上给出两个答案。

### 二、判据（4 条，`Dsh.Tools.Tests` 272 → 276）

| 判据 | 钉的是 |
|---|---|
| `ForwardsTheCallIdentityAndTheAuditReasonVerbatim` | 代理是**同一个引用**、工具名不改、调用 id 不丢、审计理由逐字、信号是**同一个对象** |
| `DropsTheLocalizedDisplayReasonAtTheAdapterBoundary` | 接缝收到的 `reason` 是审计理由、**不是** `displayReason.en`；没有调用 id 时原样传 `null` |
| `PeekReturnsNullWhenNoApprovalServiceIsMounted` | 机会式消费的"读不到"那一支 |
| `PeekFindsTheMountedSeamAndRoutesThroughIt` | 读得到时把提问送到同一个接缝上 |

**"丢掉"必须有判据，而且必须是半条反过来的那种。** 只写"递下去的是审计理由"是半条：把
`DisplayReason.En` 误接成 `reason`，那句断言照样绿——两个候选值都是非空字符串。所以两个字符串
在夹具里**故意写成两句不同的话**，再加一条 `Assert.NotEqual(DisplayEnglish, seen.Reason)`。
M1 红 3 条（两个正向判据各一处 ＋ 这条），正是它该有的形状。

### 三、变异 5 条 5 红

| # | 变异 | 结果 |
|---|---|---|
| M1 | `displayReason.en` 顶替 `reason` | **RED(3)** |
| M2 | 丢掉调用 id（审批记录与这次工具调用接不上） | RED(1) |
| M3 | 丢掉信号（取消到不了这次提问） | RED(1) |
| M4 | 没装审批服务时也给一个空壳 approver（`: null` → `: new SeamEscalationApprover(null!)`） | RED(1) |
| M5 | `Peek` 查错名字（`"approval-service"`）⇒ 升级提问与工具审批走不到同一条通道 | RED(1) |

**M4 的第一版是哑变异**：把 `Get(..., strict: false)` 改成 `strict: true`，结论**不变**。
去读契约才明白——`strict` 不是"找不到就抛"，它筛的是"**已就绪的实现**"；服务**未提供**时两种
取值都返回 `null`（`Context.cs:200` 的 XML 注释就写着"未提供或类型不符时为 null"）。
§211 记过同族："换参数结论不变 ⇒ 先问两种写法在哪些输入上分岔"。这一条尤其容易骗过 `--check`：
片段唯一、能编译、跑完还绿，只有**去读那一行代码的契约**才知道它什么也没改。

### 四、下一步（B3.9h 剩下的部分）

本片落了 `peekApprover` 的落点（`SeamEscalationApprover.Peek`），但桥还**没有**调用它：
`run_code` 的 `execute` 目前只到运行前校验（§211）。下一片按上游 `ptc.ts` 380–420 行的顺序接上：
`timeoutMs` 正数校验 → `standingPolicy` → `approveEscalation`（用 `Peek`）→ `resolveWorkingDirectory`
→ `throwIfAborted` → run-scoped abort controller。判据账见 §212 第七节（h 68／82）。

## §215 B3.9h 第二片：`run_code` 桥的 `run()` 前六步（判据 8 条、变异 5 红 1 无牙齿、`C321`）

§214 落了适配器，但桥还没有调用它。这一片把上游 `ptc.ts` 380–406 行（`execute` 里 `run()` 的
前六步）接上，**调度与派发留给下一片**。

### 一、顺序是契约（顺手修掉 B3.9g 的一个真缺陷）

上游 `run()` 的第一句是 `validateEscalationArgs`，**预算两条在它之后**：

```
validateEscalationArgs(args.sandbox_permissions, args.justification)
if (timeoutMs !== undefined && runtime.timeout === undefined) throw 'timeoutMs is not available …'
if (timeoutMs !== undefined && (!Number.isFinite || <= 0)) throw 'invalid timeoutMs …'
```

B3.9g 那一版把预算两条提到了最前面。差别不在风格：一次**同时**写坏 `sandbox_permissions`
与 `timeoutMs` 的调用，上游报"升级参数要配对"，我们报"这个运行时没有预算选项"——后者会让模型
以为该去删参数，而真正要修的是升级请求。这一片按上游改回来，并补三条判据把顺序钉住
（两者都坏 ⇒ 升级；只有预算坏 ⇒ 预算；只有升级坏 ⇒ 升级。少了后两条，"永远报升级"也会绿）。

### 二、两个服务读不到时是**响亮失败**，不是降级

上游那四个闭包里有三个是"读到就用、读不到就抛"：

| 闭包 | 读不到时 |
|---|---|
| `peekApprover()` → `ctx.get('approval')` | 不抛。升级面自己的第三步失败关闭（§212） |
| `resolveSandboxPolicy` → `ctx.get('sandboxPolicy')` | `dsh-tools: confined PTC runtime requires sandboxPolicy` |
| `resolveWorkingDirectory` → `ctx.get('workingDirectory')` | `dsh-tools: run_code with an Agent requires workingDirectory` |
| `peekRuntime()` → `ctx.get('ptcRuntime')` | 不抛（schema 投影那一侧用） |

两条前者的文案是**整句判据**（上游 `ptc.spec.ts` 2230／1619 行断言的是
`toEqual([{ text: 'Error: …' }])`，不是 `toContain`）。差别值得记一笔：`workingDirectory`
那一支只在**有代理**时才读——无代理的程序没有目录状态，上游用 `if (exec.agent === undefined)
return undefined` 挡掉了整支。

### 三、词表搬了一层（`C321`）

`SandboxExecutionPolicy` 与 `SandboxPolicyRequest` 从 L5 的 `Dsh.Sandbox.Policy` 搬到 L4 的
`Dsh.Sandbox.Escalation`。理由是 §195 与 §212 合起来的必然结果：工具层要读 `.Mode` 并
`with { Mode = approvedMode }` 之后原样传下去，而它看不见同层的兄弟；回到 L4 之后**一条边都
不用加**（`Dsh.Tools` 已经引了 `Dsh.Sandbox.Escalation`），策略包反而多一条向下的引用。
上游这两个记录本来就与 `escalation.ts` 同一个包——搬下来是补齐，不是发明。

`ISandboxPolicySeam.Resolve(object? agent)` 收的是**代理键**，不是 `{ session }`：上游读得到
`exec.agent.session`，本仓的 `Agent` 是不可解释的作用域键（`C309`），"键 → 会话"交给实现。

### 四、判据 8 条（`Dsh.Tools.Tests` 276 → 284）

| 判据 | 来源 | 钉的是 |
|---|---|---|
| `RefusesAConfinedRuntimeWithoutAPolicyOwnerBeforeDispatch` | 上游 2230 **1:1** | 整句文案 ＋ `lastRequest` 未写（"没派发"的唯一证据） |
| `ResolvesThePolicyForAnAgentlessProgram` | 上游 2243 **改一格** | 接缝收到的代理是 `null`（程序还没启动，断言前移到接缝） |
| `RefusesAnAgentOwnedProgramWithoutADirectoryOwner` | 上游 1619 **1:1** | 整句文案 ＋ `lastRequest` 未写 ＋ 绑定一次都没调 |
| `RejectsEscalationArgumentsBeforeTheBudget` | **自有** | 顺序：三条一起才排除"永远报升级" |
| `RejectsAnEscalationOnARuntimeWithoutAStandingPolicy` | 自有（上游有这句文案、没这条判据） | "这个运行时不支持"与"你写错了"分岔 |
| `KeepsTheStandingPolicyRootWhenTheEscalationIsApproved` | 自有 | 审批收到这次调用的身份；策略按代理读；目录按代理读、信号同一对象 |
| `FailsClosedWithoutAnApprovalChannelAndSkipsTheDirectoryStep` | 自有 | 失败关闭**之后**不再读目录（按调用次数判，不按文案） |
| `StopsBeforeDispatchWhenTheCallIsAlreadyCancelled` | 上游 `throwIfAborted` | 取消的调用不会被派发（**钉不到内层那一句**，见下） |

### 五、变异 5 红 ＋ 1 条没有牙齿（如实记）

| # | 变异 | 结果 |
|---|---|---|
| B1 | 预算两条挪回升级参数之前 | RED(1) |
| B2 | `地板缺失`那句丢掉后半截 | RED(1) |
| B3 | 读策略时不传代理（永远无代理分支） | RED(1) |
| B4 | 无代理时也要工作目录 | RED(1) |
| B5 | 升级时不接审批通道 | RED(1) |
| B6 | 派发前不再检查取消 | **NO-TEETH** |

⚠️ **B6 是 §204 记过的"双闸门"再现**：删掉桥里的 `ThrowIfAborted()` 判据照样绿，因为外层执行
管线在准备阶段就已经拒掉取消的调用——两处都写同一条规则，删任一处都不红。按那时的处置：判据
留着（它钉的"取消的调用不会被派发"是真事实），但**明写它钉不到内层那一句**，并进下面的缺口表。

⚠️ **B2 的第一版编译不过**：把 `if (standingPolicy is null) throw` 整段删掉会让下一行
`standingPolicy.Mode` 触发 `CS8602`，而本仓警告即错误 ⇒ 变异得换成"改文案"。这是"变异自己要
能编译"那条纪律的第二种形态：不是 `?? 60_000` 那种类型收窄，而是**删掉守卫会让下一行的可空
分析变红**。

### 六、缺口表（B3.9h 余下）

| 缺口 | 为什么今天判不了 | 归哪一片 |
|---|---|---|
| "换模式但保住根与会话" | 换过的策略还没有消费者（要交给 `PtcRunRequest.SandboxPolicy`） | 派发片 |
| 桥内 `ThrowIfAborted` | 外层管线先拒（双闸门） | 派发片（能在运行中取消时） |
| `workingDirectory` 的**值** | 同上：`cwd` 只被读、还没被用（`_ = cwd`） | 派发片 |
| `calls.run` 的 run 专属信号 | 上游 `calls.run(session, signal, …)` 还没移植，桥暂时直接用调用自己的信号 | `PtcCalls` 片 |
| 调度、`maxParallel`、`shapeDispatchLog` | 桥的下半段 | 下一片 |

### 七、这一片的实测

`dotnet build Dsh.slnx` 0 警告 0 错误；`Dsh.Tools.Tests` **284 / 0**、`Dsh.Sandbox.Policy.Tests`
**20 / 0**（词表搬家没动它）、`Dsh.Sandbox.Escalation.Tests` **18 / 0**、`Dsh.Architecture.Tests`
**34 / 0**（新的向下边合法）。判据账：h 这一片吃 **8 / 82**。

## §216 B3.9h 第三片：派发桥本体与调度（判据 16 条、六个差异号、`C325` 是一条真缺陷）

§215 把 `run()` 的前六步接上了审批通道，但程序里的 `tools.xxx()` 还没有落点。这一片是上游
`ptc.ts` 409–750 行的整段落点：排队、有序提交、独占屏障、背压、abandon、run 专属取消，外加让这些
能成立的换向层，以及一处**一直没被触发过的真缺陷**（`C325`）。

### 一、调度形状照抄，三处 JS→C# 的落点换成**相反**的写法

上游的形状是：两条队列（`pendingQueue` 派发队 / `commitQueue` 提交队）、一个在飞池、一条有序驱动
道。驱动道一轮做三件事之一：**提交队头**（若已落定）→ **派发队头**（若槽位够）→ 否则睡到被叫醒。
三者皆空即静默（上游注释：`One run reaching the empty-queues/empty-pool state is quiescence`）。
形状照抄，但三处细节必须写成**相反的**顺序——照字面抄会挂死：

| 上游 | 本仓 | 照字面抄会怎样 |
|---|---|---|
| `flight.finally(…)` 再 `inFlight.add(…)` | **先入池、再观察**（`TrackFlight`） | `await` 对**已完成**的 `Task` 是同步的 ⇒ 出池跑在入池之前 ⇒ 池里永久一条幽灵 ⇒ 驱动道再也看不到空池，`drainDispatches` 挂死 |
| `wake` 在状态检查之后取 | **先造唤醒、再看状态**（`signal` → `_wake` → 判断） | 检查完之后、挂上之前落定的那一条会把唤醒丢掉 ⇒ 驱动道永久睡下去（`C320` 同形） |
| `Promise.all(logWork)` | `Task.WhenAny(_logWork)` | 背压等的是"降到上限**以下**"，不是"全写完"：`while (_logWork.Count > _maxParallel) await Task.WhenAny(_logWork)` |

还有一处不是语言差异、而是**载体差异**：`PendingDispatch` 在本仓是 `class` 而不是 `record`。它按
**身份**进两条队列、按身份被唤醒与移除；值相等会让"两条同参数的派发"在队列里被认成同一条
（§179 记过同族的坑）。

另外两条形状钉子：

- **开工这一刻重分类**（`head.Classify()` 在出队时调，不在入队时）。上游注释写明理由：排队期间
  注册表可能改了，改了之后按新的算——这是"失败即独占"那条的延伸。
- **屏障覆盖 `post-execute`**：`_exclusiveActive = false` 写在 `CommitAsync()` **之后**，不是派发
  返回之后。独占调用要拦到整条有序管线跑完，否则后面的 `start` 会在它的 `post-execute` 里插进来。

### 二、四种"运行结束"，文案必须分得开

上游在四个点上判 `runOver()`，文案各不相同。合并成一句会让"这次工具有没有副作用"变得不可判：

| 时机 | 文案 | 副作用 | 谁写 |
|---|---|---|---|
| 排队之前 | `run_code run is over ({reason}); {name} not dispatched` | 没有 | `DispatchAsync` 开头 |
| 排队中被丢弃 | `run_code run is over ({reason}); {name} tool call abandoned` | 没有 | 驱动道（`head.Abandon()`） |
| 拿到结论后才发现 | `run_code run is over ({reason}); {name} result discarded` | **有**（工具真的跑了） | `DispatchAsync` 返回前 |
| 运行整体失败 | `code run failed ({kind}); {message}` ＋ `Captured output:` ＋ 沙箱那行 | — | `FailureText` |

`run()` 的 `finally` 里那两句的顺序同样是契约：先 `_runController.Abort()`（在飞的那条要停），
再 `DrainAsync()`（事件要在返回之前写完）。少了前者，在飞的那条永远不结束；少了后者，事件会在
`run_code` 返回**之后**才落盘。上游 1563 那条判据把这件事判成"返回时事件已经在册"，本片照抄。

### 三、六个差异号（五个新的，外加一条上一片欠的）

| 号 | 差在哪 | 为什么这么定 |
|---|---|---|
| `C322` | `object?` 与 `JsonNode?` 之间多一层换向（`Dsh.Ai/JsonNodes`） | 上游只有一个 `unknown` ＋ 满处手写的 `isJson…` 检查；C# 是两套世界（`JsonNode` 树 / `object?` 图）。换向必须只有一处，否则每处各写一遍、各漏一种 |
| `C323` | 会话从 `IAgentSessionSeam` 来，不从 `exec.agent.session` 读 | 代理是**作用域键**（`C309`），"键 → 会话"只有装配层知道（§195） |
| `C324` | 无人观察的 flight 异常记进注册表日志，不冒到进程级 | 上游让未捕获的 Promise 拒绝走进程级；.NET 那条路要等 GC 才显形，"几周后才发现某个子派发一路抛"没有诊断价值 |
| `C325` | **`RunCodeOutput` 加 `ToJson()`**——记录本身过不了输出契约 | 注册表先 `TrySnapshot` 再按 `OutputSchema()` 校验，而 `sealed record` 过不了第一关 ⇒ 每一次成功都报 `value is not lossless JSON` |
| `C326` | 内容块进日志要摊成 JSON 树（`ContentJson`/`BlockJson`/`ImageJson`/`ErrorJson`） | `UnknownSessionEvent.Data` 那条无类型出口只收 JSON 树；`ContentBlock` 是封闭联合（记录） |
| `C327` | 派发参数不深冻结：工具**能**改自己那份 | 没有 `Object.freeze`（`C011`／`C075`）。日志那份不受影响靠"两次快照"，但"工具入参可写性"与上游不同 |

⚠️ **`C325` 是本片修掉的真缺陷，不是新写的代码。** §211 定义了 `RunCodeOutput`（三格记录），
§215 把它接在返回值上，但那两片的判据**一条都没走到"成功输出"那一步**——§211 判的是定义面与
schema 投影，§215 判的是三个拒绝面与接缝。所以 `run_code` 从移植以来**没有一次成功过**，而 284
条全绿。这一片十一条判据同时红、报 `value is not lossless JSON`，才把它顶出来。处置：记录保持三格
（`Logs`/`Result`/`Sandbox`），新增 `internal ToJson()` 交出那棵树；`Render` 也改成收那棵树
（`JsonNodes.To` 还原成 `JsonNode` 再 `RenderValue`）。

### 四、判据 16 条（`Dsh.Tools.Tests` 284 → 300）

上游 `the run_code dispatch bridge` 那一组（`ptc.spec.ts` 937–2062）今天量过：**45 条声明 / 48 例**
（1 条 `it.each` 4 行——与 §212 记账里的 `bridge 45／48` 是同一个数）。本片吃其中 **16 条声明**
（1361 与 1837 合成一条判据 ⇒ **15 个方法**）＋ **自有 1 条** ＝ 16 个方法、16 次执行：

| # | 判据 | 来源 | 钉的是 |
|---|---|---|---|
| 1 | `BridgesTheCallsAndLogsOneEventPerDispatch` | 985 **1:1** | 两次调用都跑通、只交回规范输出、每次派发**一条**事件（不是两条） |
| 2 | `ExposesAnOpaqueParentTokenToNestedDispatches` | 1016 **改一格** | 外层执行对象与嵌套派发的 `Parent` 是两个引用，且后者读不出外层身份 |
| 3 | `ForwardsANestedTerminalConclusionOntoTheRunResult` | 1043 **1:1** | 两半：透传 ＋ `post-execute` 把成功改成失败时**不能**结束回合 |
| 4 | `SerializesConcurrentDispatchesInSubmissionOrder` | 1083 **1:1** | 三条互斥派发的执行区间互不相交，且 `active` 峰值是 1、顺序是提交序 |
| 5 | `RejectsTheProgramSideCallWithTheToolErrorText` | 1121 **1:1** | 程序侧拿到的拒绝文案就是工具的错误文本 |
| 6 | `ContainsAThrowingDispatchLogListener` | 1178 **1:1** | 坏监听器被收住，落盘的仍是原内容 |
| 7 | `DefersSubCallAdditionalContextsOntoTheOuterResult` | 1376 **1:1** | 子调用上下文按提交序延迟到外层结果 |
| 8 | `DefersImageBearingFinalContentOntoTheOuterResult` | 1412 **1:1** | 带图像的最终内容走 `ptc-mode` 上下文，不塞进工具结果 |
| 9 | `ConvertsAFailedRunIntoTheStructuredFailureText` | 1508 **1:1** | 三段整句（分类＋消息 / `Captured output:` / 沙箱那行） |
| 10 | `CodeRunFailedErrorIsAHarnessErrorWithItsCode` | 1523 **1:1** | 错误类自己的码与名字（`CODE_RUN_FAILED`／`CodeRunFailedError`） |
| 11 | `AbortsTheInFlightDispatchAndAbandonsTheQueuedOne` | 1529 **1:1** | 只有第一条开工；它**看见**取消（子派发拿到的是 run 专属信号）；外层拿取消分类 |
| 12 | `ReachesQuiescenceWhenTheRuntimeRejectsAfterStartingADispatch` | 1563 **1:1** | `finally` 的两句顺序：先 abort（在飞的看见取消）、再 drain（返回时事件已写完） |
| 13 | `RunsWithoutAnOwningAgentAndSkipsEventLogging` | 1598 **1:1** | 无主体照样跑，事件一条不落 |
| 14 | `ExposesAProtoNamedToolAsAnOrdinaryBinding` | 1861 **1:1** | `__proto__` 是普通自有成员，程序调得到 |
| 15 | `OmitsRunCodeFromTheProgramBindings` | **自有**（上游只有 `continue` 一句，无判据） | 程序里没有 `run_code` 自己——否则能再开一个不受本次预算与策略约束的程序 |
| 16 | `DispatchesAndLogsIndependentArgumentSnapshots` | 1361 ＋ 1837 **合成** | 工具改自己那份不影响日志那份；少判任一半都有假绿路径 |

**两处改格的缘由**（都写进了方法注释）：

- **#2**：上游的手段是"挂 `tools/execute` 包装器换信号 ＋ `Object.freeze(exec.parent)`"，判的是
  "冻住之后包装器还能把信号换回来"。本仓的 `ToolExecution.Token` 本来就是 `new object()`，那条路
  没有落点（`C310` 记过本仓没有 `Object.freeze`），所以判它**想守住的那件事**：两个引用不同、
  内层读不出外层身份。
- **#16**：上游两条判据（1361 判两次快照、1837 判工具改不动），本仓合成一条：工具**改得动**自己
  那份（`C327`），日志那份必须原样。合起来才封住"一次 `From` 复用"这条假绿路径。

### 五、变异 16 条：15 红、1 条语义等价，外加三个脚本缺陷与一条挂住的判据

这一节花的时间比写桥还多，因为**变异脚本自己出了两次假绿**。三轮的过程照实记：

| 轮 | 口径 | 结果 | 为什么不算 |
|---|---|---|---|
| 第 1 轮 | 只跑 `-class PtcRunBridgeTests` | M1–M10 有结论，M3／M5／M6 报 **GREEN** | 那三条打的是 `RunCodeBridgeTests` 里的判据，**根本没被执行**（`-class` 限定范围 ⇒ 假绿） |
| 第 2 轮 | 跑**整个工程**（300 条） | M1 挂到 180 秒上限；M4 变红之后整份跑再也出不来 | "整工程"在这个仓不成立：一条桥判据红之后，后续测试卡住不出汇总行 |
| 第 3 轮 | 两个类各跑一次、逐类断言 `Total > 0` | **15 红 / 1 绿 / 0 挂住** | 采用 |

三轮里修掉的四个东西（都写进脚本头注，免得下次再犯）：

1. **范围必须覆盖每一条目标判据**：`SUITE` 两个类各跑一次，逐类 `Total > 0`（§212 的教训：`-class` 传错名字时 xunit 一条都不选，而"没有失败"会被读成 GREEN）。
2. **超时要能杀进程树**：`shell=True` ＋ `capture_output=True` 的超时在 Windows 上只杀 `cmd`，孙进程 `Dsh.Tools.Tests.exe` 仍握着管道 ⇒ `communicate()` 永远等不到 EOF。**这一轮真的挂死 19 分钟**（§213 记过同一条，这次是脚本自己犯）。改成输出进临时文件 ＋ 超时 `taskkill /F /T`。
3. **日志要落文件**：`... | tail -50` 起后台的话，挂住那一轮之后的进度全丢（第 1 轮只捞回 M1–M10）。
4. **起始必须原始**：被强杀会把变异留在盘上，而之后所有结论都是对着**变异体**算的。这一片真撞上：M6 与 M13 同时残留，下一轮 M6 直接报"片段命中 0 次"。现在有 `--restore` 与 pristine 副本，非原始状态直接拒跑。

#### 判据里那条无界的等待（真缺陷，已修）

第 1 轮挂在 M11 上，挂住的是
`ReachesQuiescenceWhenTheRuntimeRejectsAfterStartingADispatch` 里那句 `await started.Task`：

> M11 把 `Parent: _outer.Execution.Token` 改成 `null`，嵌套派发就被 `Collapses(...)`
> （`!nested && ptc && name != run_code`）判成"模型直呼"，直接走折叠拒绝
> （`only run_code is callable directly`）——派发**一次都不会开工**。而那条判据在等"开工"
> 这个事件，一条永不发生的事件。

这是"**变异打穿夹具**"的第三种形态：变异改的不是判据的断言，而是判据的**前置**。判据名字里
那件事压根不发生，于是它既不能变红也不能收敛。处置：`Task.WhenAny(started.Task, Task.Delay(5_000))`，
等不到就是红（§213 的纪律：**给有界等待让它变红**）。

#### 16 条的结论

| # | 变异 | 结果 |
|---|---|---|
| M1 | 分类器恒判并行（互斥调用因此会重叠） | RED(2) |
| M2 | 程序永远拿到 `null`（成功值不换向） | RED(3) |
| M3 | 把"模式变了"判反（升级后照旧复用旧环境） | RED(1) |
| M4 | 失败文本丢掉 `Captured output` 那一段 | RED(1) |
| M5 | 不把工作目录交给运行时 | RED(1) |
| M6 | 把**常驻**策略交给运行时（升级被吞掉） | RED(1) |
| M7 | 不写 `tool/ptc-dispatch` 记录 | RED(4) |
| M8 | 不透传嵌套的终局结论 | RED(1) |
| M9 | 把图像内容延迟的条件写反 | RED(1) |
| M10 | 不把子调用的附加上下文转运到外层 | RED(1) |
| M11 | 嵌套派发不带父令牌 | RED(13) |
| M12 | 收敛不驱驱动道 | RED(1) |
| M13 | 结算时不中止 run 自己的信号 | RED(1) |
| M14 | 派发日志瀑布收到的是空内容 | RED(2) |
| M15 | 不把 `run_code` 自己从程序可见集里排掉 | RED(1) |
| M16 | 派发与日志共用一份参数快照 | **GREEN（语义等价）** |

去重后的落点 **12 条判据名**。两个极端都在这一张表里：

- **一个因打红 13 条**（M11）：`Parent` 是"折叠判别"的一部分，改掉它等于让所有嵌套派发改走模型直连那条路。落点多，但**只有一个因**——按 §207 的口径记 1 个。
- **一条变异没有任何因**（M16）：`var logged = dispatched;` 之后 `logged` 只用于写日志、`dispatched` 只用于进 `ToolExecutionInput.Arguments`，而注册表在 prepare 阶段又做了一次
  `JsonValues.TrySnapshot(input.Arguments, out detached)` ⇒ **工具拿到的是第三份**。
  换句话说桥里的两次 `Norm(rawArgs)` 对"工具改参数"这件事本来就多余；那条判据真正的防区是
  **未来某一版把 prepare 的快照去掉**时日志不会被工具改脏。它是一颗"形状钉子"，不是"有自己那个因"的判据——照 §207 的处置：留着、写明、**不计覆盖**。

所以 16 条变异里**有牙齿的 15 条、唯一因 15 个**（M11 那 13 条红只算 1 个因，M3／M5／M6 三个因共用一个落点仍算 3 个）。

### 六、缺口表（桥组剩 28 条 ＋ 三处自己挖出来的）

上游那一组还剩 **28 条**（45 − 本片 16 − §215 的 1620）：按行号列全，不写"其余若干"。

| # | 上游行 | 缺什么 | 为什么今天判不了 | 归哪一片 |
|---|---|---|---|---|
| 1 | — | **`PtcCalls` 没有生产调用方** | §195 落了 `PtcCalls`（8 条判据全绿），§212 的计划写着"桥里 `new PtcCalls(ctx)` 直接用"；今天全仓 grep `new PtcCalls` **只命中它自己的测试**。后果：`sandbox/mode` 切换不会中止正在跑的程序，也不会让下一个调用等它清理完 | `PtcCalls` 接线片（下一片） |
| 2 | 938 | 同一次运行里两条派发各自持有一份不可变 schema 快照 | 需要"排队期间改注册表"的夹具 | 与 #1 同片（都会动派发入口） |
| 3 | 1141 | 背压的**正面**：日志写不动时程序照样拿得到值 | `RecordAsync` 走会话 append，没有可卡住的后端接缝 | 日志接缝片 |
| 4 | 1193 / 1224 / 1280 / 1315 | `tools/pre-execute` 四件：监听器抛错仍结算、deny 回到程序、未捕获 deny 让程序失败、取消映射成标准拒绝 | 本仓 staged 已有 pre-execute（§209），但"拒绝/取消如何变回程序侧的绑定拒绝"没接 | B3.9i |
| 5 | 1343 / 1754 | 非无损 JSON 的四种形状（`undefined`、getter 抛、Proxy、`BigInt`） | CLR 上构造不出（`C322`）——`JsonNode` 本身保证了这个前提，判据无从落笔 | 记"形状钉子"，不排片 |
| 6 | 1786 | 比结构化克隆调用栈更深的参数树 | 可判（5,000 层数组），只是本片没做 | 参数边界片 |
| 7 | 1446 / 1479 | 1412 的两个反面：嵌套 `post-execute` 移除图像后**不该**延迟；运行失败后上下文**仍要**保留 | 本片 1412 只判了正例 | 下一片 |
| 8 | 1884 / 1907 | 渲染面：非字符串根走 pretty JSON、深嵌套不递归也不二次方缩进 | §215 的 `Render` 只判到"逐条 `RenderValue`" | 渲染片 |
| 9 | 1648 / 1661 / 1668（4 例）/ 1687 / 1703 / 1721 | 呈现面六条：execute-card 标题、纯空白描述、无 presenter 的四例耐久内容、spill 预览、canonical 失败内容、完整子结果逐字 | 需要呈现层（`PresentAs`／result presenter） | 呈现片 |
| 10 | 1928 / 1952 / 2037 | 取消三条：**运行前**就中止要短路到运行时之前、迟到的绑定拒绝仍报取消、折叠调用走 `ABORTED_BEFORE_DISPATCH` | 本片判的是"运行中取消"；这三条判的是不同入口 | 取消面片 |
| 11 | 1972 / 1991 / 1999 / 2007 / 2016 | 事件与模式五条：dispatch 事件不派生模型消息、`maxParallelSubCalls` 非正数拒绝、默认值、默认 native、native 下 `UNKNOWN_TOOL` | 都是 `create` 一族的构造面 | 模式片 |
| 12 | 1610 | 缺运行时是**结构化 isError**，不是崩溃 | §211 判过 schema 投影那一半，执行面这条没判 | 一条即可 |

外加三处本片自己挖出的洞（都登了号）：

| 洞 | 说明 |
|---|---|
| `C324` 的日志面 | `WatchAsync` 的 catch 分支没有判据：`MountedAsync` 里没有可记录的日志接缝。这条分支的**后果**（收敛）有判据，**报告**没有 |
| `C322` 的 NaN／−0 | `NumberOrThrow` 挡掉的三个值（NaN、±Infinity、−0）没有直接判据，只有间接覆盖 |
| `C327` 的工具入参可写性 | 与上游不同（工具改自己那份会成功），但这一格没有模型可见后果，判据只钉"日志那份不变" |

### 七、这一片的实测

`dotnet build Dsh.slnx` **0 警告 0 错误（1 分 53 秒）**；`Dsh.Tools.Tests` **284 → 300 / 0**
（**+16**，全部落在新文件 `PtcRunBridgeTests.cs`），`PtcRunBridgeTests` 单跑 **16 / 0**、
`RunCodeBridgeTests` **8 / 0**；`Dsh.Architecture.Tests` **34 / 0**（`Dsh.Tools → Dsh.Ai` 是既有向下
的边，新增的 `JsonNodes` 没有添新边）。合计 `5,563 ＋ 16 =` **5,579**（＋5 跳过 = **5,584**）。

这一片做的是**整份重跑**（第 84 次，`11-test-baseline.md`）：45 个测试工程逐工程直接跑 exe、硬上限
120 秒，**只有 `Dsh.Tools.Tests` 这一格变了**，其余 44 格逐位等于第 81 次的值。**4 格撞上限**
（`Boot.Host` / `Llm` / `Loader` / `Scope`）全部走 `degrade_retry.py` 逐类重试补回，且逐位等于基线
（31 / 96 / 78 / 22）——`Loader.IsolationTests` 与 `Scope.ScopeGraphTests` 都是第 2 次才拿到数。
`grep -c '<Project' Dsh.slnx` = **91** = `src` 42 ＋ `test` 49 ✓（本片没开新工程）。

判据账：桥组 **45** 条里本片吃 **16** 条（§215 另吃 1620 一条 ⇒ 桥组剩 **28**）。h 那本账的另外两块
（`scheduler 10／10`、`controls 余下 12／23`）本片没动，所以**不在这里重算 h 的总数**——等接线片把
`PtcCalls` 那条断了的路补上再一起对。

## §217 B3.9h 收尾片：把 `PtcCalls` 接进 `run_code`（判据 10 例、变异 9 条 9 红、无新差异号）

§216 第六节缺口表的第一行是"**`PtcCalls` 没有生产调用方**"。这一片只做这一件事：把 `sandbox/mode`
那条断了的路接回来，并给它补上此前**一条判据都没有**的三个落点。

### 一、缺口：一个 8 条判据全绿、却没有任何下游的模块

§195 落了 `PtcCalls`（`ptc-calls.ts` 64 行的等价物），八条判据全绿；§212 的计划写着"桥里
`new PtcCalls(ctx)` 直接用"。今天全仓 grep `new PtcCalls` **只命中它自己的测试**。

后果不是"少一处调用"：一句 `sandbox/mode` 不会中止**正在写盘**的程序，也不会让下一个调用等它
清理完——而那条不变量（"换了策略之后，新调用不与它取消掉的前驱重叠"）正是这个类存在的唯一理由。

这是 §216 那句话的第二个化身。上一次是"`run_code` 一次都没成功过，而两边判据全绿"（`C325`），
这一次是"一个模块一次都没被接上，而它自己的判据全绿"。两次判据都没有说谎：它们判的是**自己
那一层**。所以那句纪律要扩成两问：**"成功那条路有人走过吗"** 与 **"这个模块有下游吗"**。

### 二、包的位置照上游 751 行：裹的是整个 `run` 闭包，不是桥

上游最后那两行（`ptc.ts` 751–752）：

```ts
      return runtime.sandboxMode === undefined || exec.agent === undefined ? run(exec.signal)
        : calls.run(exec.agent.session.id, exec.signal, () => options.resolveSandboxPolicy(exec).mode, run)
```

`run` 从 383 行开始、到 750 行结束——里面有升级审批、工作目录、`throwIfAborted`，以及派发桥。
所以 `calls.run` 取消的是**整段运行**，不只是程序本体。

**第一版写错了，而 16 条桥判据一条都没红。** 当时的写法是把 `calls.run` 包在**桥里**
（`PtcRunBridge` 加 `calls`／`modeNow` 两个构造参数、多一个 `RunThroughCallsAsync`），理由是
"桥才是跑程序的那一层"。两种包法的差别只在两处：**审批**与**工作目录**不在包里。而这两处当时
一条判据都没有——桥内部那条 `_runController` 自己就把"程序被取消"接住了，于是桥那一层的判据在
两种包法下都绿。

⇒ **"包一层"的位置错，被包在里面的那一层自己能兜住的地方全绿，兜不住的才露出来。** 这一片补的
三条判据（审批的 policy 格、目录查询、程序本体）正好是"兜不住"的那几处；变异 M1／M2／M3 分三次
把它们各自打红。

落点表（`ToolRuntime.RunCodeExecuteAsync` 第 ③ 步）：

| 上游 | 本仓 |
|---|---|
| `runtime.sandboxMode === undefined \|\| exec.agent === undefined` | `runtime.SandboxMode is null \|\| execution.Agent is not { } owner` |
| `run(exec.signal)` | `RunProgramAsync(args, run, execution, runtime, CallSignal(execution))` |
| `calls.run(exec.agent.session.id, …)` | `_calls.RunAsync(SessionOf(owner).Id, …)` |
| `exec.signal` | `CallSignal(execution)` |
| `() => options.resolveSandboxPolicy(exec).mode` | `() => ResolveSandboxPolicy(owner).Mode`（准入那一刻才读） |
| `run` | `signal => RunProgramAsync(args, run, execution, runtime, signal)` |

`RunProgramAsync` 是那个闭包的等价物（§215 的 ④–⑦ ＋ §216 的 ⑩），它收的 `callSignal` 现在可能
是**合成的**那条：审批的 `Signal = callSignal`、`ResolveWorkingDirectory(agent, callSignal)`、
桥的 `RunAsync(callSignal)` 三处**一句没改**，行为却跟着变了。新增的 `SessionOf(owner)`（`C323` 的
会话接缝）是这一片唯一的新接缝，文案与桥里那一份逐字相同：**"取不到会话"不能降级成"不登记"**。

### 三、判据 10 例（`Dsh.Tools.Tests` 300 → 310）

9 个方法、10 次执行（第 1 条是 `[Theory]` 两格，照上游那个 `it.each`）。

| # | 判据 | 来源 | 钉的是 |
|---|---|---|---|
| 1 | `CancelsAnOutstandingApprovalWithoutLaunchingTheProgram`（2 例） | 上游 2423 `it.each` **1:1** | 审批等着的时候被取消——**调用方**与**策略变更**两格：`isError`、没有派发、审批收到的信号确实中止了 |
| 2 | `CancelsTheRunningProgramWhenTheSandboxModeChanges` | **自有**（上游没有这一格） | 程序在飞时换模式 ⇒ `request.Signal` 中止，且**原因**就是 `sandbox mode changed` |
| 3 | `KeepsTheProgramRunningWhenTheModeIsSetToTheSameValue` | 上游 `ptc-calls.spec.ts` 21 行中段 | 正对照：同值不算换策略 |
| 4 | `IgnoresAModeChangeInAnotherSession` | 上游 `ptc-calls.spec.ts` 29 行 | 正对照：取消按会话 id 找——**登记用的就是接缝给的那个会话** |
| 5 | `ReachesTheProgramWhenTheCallerAbortsMidRun` | **自有** | 正对照：合成信号的**调用方**那一路（`AbortSignal.Any` 的第一个参数） |
| 6 | `WaitsForTheCanceledPredecessorToFinishCleaningUpBeforeAdmittingTheNext` | 上游 `ptc-calls.spec.ts` 21 行主体（接缝化） | 清理被卡住期间只派发一次／时间线 `start#2` 在 `cleanup#1` 之后／准入带的是新模式 |
| 7 | `ReadsTheModeOnlyAfterThePredecessorHasSettled` | **自有** | "模式在等待**之后**读"——用**再收窄一次**去问 `Call.Mode`（理由见第五节） |
| 8 | `CancelsTheWorkingDirectoryLookupWhenTheSandboxModeChanges` | **自有** | 目录查询也在包里（第 ⑧ 步的挂点） |
| 9 | `RefusesAnAgentOwnedProgramWithoutASessionSeam` | **自有** | 缺接缝是响亮失败，不是"静默地不登记" |

三条正对照（#3／#4／#5）在这里不是"多写的"：没有它们，#2 可以被"任何 `sandbox/mode` 都取消"
满足、#6 可以被"永远不取消"满足。**"没发生"只能靠等**，所以它们各自付 150 毫秒的窗口
（`SettledWindow`，注释里写明为什么不能用 `Task.Yield()`）。

### 四、变异 9 条：9 红 / 0 绿 / 0 挂住

落点是两个文件（`ToolRuntime.cs` 四条 ＋ `PtcCalls.cs` 五条），所以脚本按"每条自带文件名"改写，
`--check`／`--restore` 也按文件各查一遍。范围仍是**两个类**各跑一次（`RunCodeCallsTests` ＋
`RunCodeBridgeTests`）——M2／M3 会把 `RunCodeBridgeTests` 里的一条旧判据一起打红，那是**同一个因**
（见下面的第二条读法）。

| # | 变异 | 结果 |
|---|---|---|
| M1 | 交给 `run` 的信号换成外层那条（审批／目录／程序三层同时失去策略那一路） | 红 5：`CancelsTheRunningProgram…` / `CancelsAnOutstandingApproval…(policy)` / `CancelsTheWorkingDirectoryLookup…` / `WaitsForTheCanceledPredecessor…` / `ReadsTheModeOnlyAfter…` |
| M2 | 审批挂回外层信号 | 红 2：目标 ＋ `KeepsTheStandingPolicyRoot…`（旧判据的 `Assert.Same` 兜底） |
| M3 | 目录查询挂回外层信号 | 红 2：同上（同一个因的另一半） |
| M4 | 准入不等被取消的前驱结算（删整段等待循环） | 红 2：`WaitsForTheCanceledPredecessor…` ＋ `ReadsTheModeOnlyAfter…` |
| M5 | 策略变更不看会话（全表所有调用一起取消） | 红 1：`IgnoresAModeChangeInAnotherSession` |
| M6 | 模式比较写反（`!=` → `==`） | 红 6：含 `KeepsTheProgramRunningWhenTheModeIsSetToTheSameValue`（**一个因**，见下） |
| M7 | 合成信号只留策略那一路（调用方那一路换成自己） | 红 2：`ReachesTheProgramWhenTheCallerAbortsMidRun` ＋ 审批的 `(caller)` 格 |
| M8 | 取不到会话就造一个兜底会话 | 红 1：`RefusesAnAgentOwnedProgramWithoutASessionSeam` |
| M9 | 模式在**等前驱之前**读 | 红 1：`ReadsTheModeOnlyAfterThePredecessorHasSettled` |

**复现一次**：第一轮（脚本尚未记判据名）与第二轮（记名，`hits_by_number`）结论逐条相同 ——
9 红 / 0 绿 / 0 挂住。第二轮把名字记进日志是这一片加的：**"红几条"能验算，而"红的是哪几条"
才判得出"是不是同一个因"**。

四点值得记：

- **一个因打红 6 条**（M6）：`call.Mode != change.Mode` 写成 `==`。它同时是"同值该继续跑"与
  "异值该停"两个方向的因，所以 6 条判据一起红——按 §207 的口径记 **1 个因**。
- **M2／M3 各红 2 条，第二条都是 `RunCodeBridgeTests.KeepsTheStandingPolicyRootWhenTheEscalationIsApproved`**
  ——它第 221 行那句 `Assert.Same(ask.Signal, directories.Signal)`（§216 落它时判的是"审批与目录
  收到的是同一条信号"）此刻当了兜底：M2 只把审批那处换回外层信号、M3 只换目录那处，任一处的引用
  一换，这句就红。**旧判据不是白写的**，但要花一次变异才知道它守的是哪一格。
- **M1 一个因打红 5 条，而且第 4／5 条看着像"排队"的判据**：M1 把交给 `run` 的信号换成外层那条，
  于是审批、目录、程序三层同时失去策略那一路，`WaitsForTheCanceledPredecessor…` 与
  `ReadsTheModeOnlyAfter…` 里的"第一次调用被取消"这条前置也就不成立了。**它们红而不是挂住，
  是因为本文件的等待全都有界**（`Within` 10 秒）——§216 那次 M11 挂住 19 分钟正是不设界的后果。
- **没有 TIMEOUT**。§216 那次 19 分钟的教训（变异打穿夹具 ⇒ 判据挂住）在这一片没复发：本文件每
  一处等待都有界（`Within` 10 秒、`SettledWindow` 150 毫秒）——M1 之后有几条判据**等不到**那次
  取消，是上限把它们变成红，而不是让整类停在 `Starting:` 上等 19 分钟。

### 五、两层假绿：一次是变异写错，一次是判据观察面选错

M9 报了两轮 GREEN 才红，两层都不是"判据没牙齿"这么简单：

1. **第一层：变异写错（语义等价）。** 第一版把 `mode()` 提到 `new Call(...)` 的**上一行**——仍在
   等待之后。这与 §216 的 M16 同类，但更隐蔽：M16 是"多写了一次快照、结论不变"，这一次是
   "挪了一行、挪得不够远"。**变异自己也要判"两种写法在哪些输入上分岔"。**
2. **第二层：判据的观察面选错。** 第二版把 `mode()` 真提到 `while` 之前，**仍然 GREEN**。查下来
   是判据自己错了：它读 `request.SandboxPolicy`，而那是第 ⑥ 步**运行期再读一次**的结果，两种
   写法都拿到最新值。`mode()` 的值只进 `PtcCalls.Call.Mode`，它唯一的消费者是"同值不取消"那次
   比较。改成"放行之后再**收窄一次**"：按最宽登记的那次必须停，按只读登记的（先读后等）会以为
   自己本来就在只读、继续在文件系统上跑。
3. **第三层（顺带量出来的）**：`dotnet build` 通过不等于语义到位。第一版 M9 的 `mode()` 被提到
   `new Call(...)` 上一行之后，`mode()` 与登记之间多了 `signal.ThrowIfAborted()` 与 `_disposed`
   两个判空——一次也没有人在中间改模式，所以它等价。**"挪动"要挪到能改变时序的那个位置。**

⚠️ 可以直接搬走的经验：**判"顺序"要挑只由那个顺序产出的观察面。** 同一份服务被两个模块各读一次
时，后读的那次会把先读的差别抹平——而那正是最容易被顺手写成判据的地方（本片第一版就是这样）。

### 六、一处旧判据改口径：`Assert.Single` → 恰好两次

`RunCodeBridgeTests.KeepsTheStandingPolicyRootWhenTheEscalationIsApproved` 原来写
`Assert.Same(key, Assert.Single(policy.Agents))`（策略只被读一次）。接上 `calls.run` 之后变成**两次**：

1. 准入委托 `() => ResolveSandboxPolicy(owner).Mode`；
2. `RunProgramAsync` 的第 ⑥ 步 `standingPolicy = ResolveSandboxPolicy(execution.Agent)`。

上游本来就是两次读（`() => options.resolveSandboxPolicy(exec).mode` ＋ `standingPolicy = resolveSandboxPolicy(exec)`），
所以这不是回归，而是**上游的形状终于露出来了**。改成"恰好两次、且每次都是同一个代理"——它比原来
更强：把 `owner` 换成别的东西（或让准入委托走无参那一支）现在会红。

### 七、缺口表（§216 的 28 条，本片吃掉第一格）

| 状态 | 上游行 | 内容 | 归哪一片 |
|---|---|---|---|
| ✅ 已关 | — | `PtcCalls` 没有生产调用方 | 本片 |
| 未动 | 938 | 同一次运行里两条派发各持一份不可变 schema 快照 | 派发入口片 |
| **新挖** | 1610 附近 | **拆解那一格没有接缝级判据**：`PtcCallsTests` 判过"拆解只在调用停下之后完成"，但 `run_code` 这一层要主动拆 `Context` 的 fiber，撞 `C320`（`Fiber.DisposeAsync` 的竞态，§213）⇒ 那条判据会变成"整类无汇总行"。等 `C320` 单独立片再搬 | `C320` 片 |

其余 26 条（pre-execute 四条、参数边界两条、图像两反面、渲染两条、呈现六条、取消三条、模式五条、
缺运行时一条、背压正面一条）原样留在 §216 第六节，没有重排。

### 八、这一片的实测

- **判据**：`Dsh.Tools.Tests` **300 → 310**（新文件 `RunCodeCallsTests.cs` **772 行**含注释，9 个方法 / 10 次执行）。
- **变异**：9 条 **9 红 / 0 绿 / 0 挂住**，落点去重 **9 条**判据名（每条变异都打中它点名的那一条）⇒ 覆盖 9／9。
- **整份第 85 次**：**45 个测试工程 / 5,589 通过 / 5 跳过 / 0 失败**（总计 5,594）。43 格当场给汇总行，
  两格撞 120 秒上限（`Boot.Host` 121 秒 / `Llm` 120 秒）走 `degrade_retry.py` 补回 **31 / 96**（顺带
  `Loader` **78**），三格相加 **205**，`5,462 ＋ 205 = 5,589`，逐格等于基线。
- **构建**：`dotnet build Dsh.slnx` **0 警告 0 错误（2 分 09 秒）**；`grep -c '<Project' Dsh.slnx` = **91**
  = `src` **42** ＋ `test` **49** ✓。
- **改动面**：`src` 两个文件（`ToolRuntime.cs` **+81 / −23**、`PtcRunBridge.cs` **+8 / −1**，后者只是把
  `RunAsync` 收回单参数）＋ 一个测试文件（`RunCodeBridgeTests.cs` **+19 / −2**：接缝 ＋ 判据改口径）
  ＋ 新判据文件 ＋ 变异脚本。`PtcCalls.cs` **一行没改**——它本来就对，缺的是下游。
- **差异号**：**无新增**。这一片用的两条换向早就在账上：`C284`（`ThrowIfAborted` 只能抛 `Exception`）、
  `C285`（`AbortSignal.any` 的注册要显式撤销）。

## §218 B3.9h 缺口片：派发前决定的三条路（判据 6 例、变异 8 条 8 红、无新差异号）

§217 之后 h 那本账还剩 26 条（§216 第六节的表）。这一片吃掉最集中的一组：`tools/pre-execute`
的四条（上游 1193／1224／1280／1315）＋ 派发入口上那一格**绑定期声明**（938）。开工第一件事
就撞上一处**移植漏掉的字段**——它不是判据缺口，是**面缺口**。

### 一、缺口：`exec.schema` 根本不存在

上游 `ToolExecutionInput.schema` 的注释只有一句：「Binding-time tool schema for a PTC inner
call; frozen by its producer and never logged.」它只有两个消费者（`index.ts:1426` 把它搬进
`ToolRunContext`，判据 938／1224 读它），所以 §216 移植桥时没带、也没红。

**这是"没有下游"的第三种形态。** `PtcCalls` 是「8 条判据全绿、没有调用方」；这一格是
「上游有、本仓连字段都没有」——共同点是**上游判据没被移植时，缺口不会自己喊**。这一次是
判据先写：1224 编译不过，才发现 `execution.Schema` 不存在。**判据写不出来的地方就是缺口，
比"判据绿了"更值得记。**

补的落点三处，都很小：`ToolExecutionInput` 与 `ToolExecution` 各一格（`Parent` 之后，默认
`null`）、`ToolRuntime.RunOf` 转发、桥里那一句 `Schema: schema`。

**顺手删掉一个陷阱。** §215 在输入记录上留过 `ToExecution()`（"转成执行视图"），全仓零调用；
这一片给它补 `Schema` 转发之后发现它更要命：它把 `Arguments` **原样**交出去，而真正的路径
必须先过 `JsonValues.TrySnapshot` 才能造身份。一个"看起来能做这件事、实际会跳过快照"的
便利方法比没有更危险，所以删了——不是补一条判据去走它。

### 二、判据 6 例（`Dsh.Tools.Tests` 310 → 316）

| 上游行 | 判据 | 判的是 |
|---|---|---|
| 938 | `KeepsEachConcurrentRunBoundToItsOwnImmutableSchemaSnapshot` | 两条**并发**运行各自绑定自己那一份：`seen` 的顺序是倒的（第二条先派发），参数树内层也各自分开 |
| 自有 | `KeepsTheBoundSnapshotDetachedFromTheToolDeclaration` | **就地**改工具声明，已绑定的运行看不到（上游靠 `Object.freeze`，本仓靠 `Schemas()` 的 detach） |
| 1193 | `SettlesTheSubCallWhenAPreExecuteListenerThrows` | 监听器抛错 ⇒ 程序拿到那句消息、工具体没跑、`post-execute` **没被问** |
| 1224 | `DeliversAPreExecuteDenyAsABindingRejection` | 拒绝到底是以**绑定拒绝**回到程序的；日志带 `AutoReviewDeniedError` ／ 原样 `reason`（含前后空格与换行）；start 与 settle 都**不带** `schema`／`description`／`parameters` |
| 1280 | `FailsTheProgramOnAnUncaughtPreExecuteDeny` | 程序不接 ⇒ 运行失败，但外层 `info?.code` **不是** `AUTO_REVIEW_DENIED`（身份没被冒名顶替） |
| 1315 | `MapsAPreExecuteCancellationToTheCanonicalBindingRejection` | `cancel` 走的是规范取消结局：固定文案 ＋ `AbortError` ／ `ABORTED_BEFORE_DISPATCH`，不是一条策略拒绝 |

**938 与"自有"那条是一对，缺一不可。** 只留 938，"把声明原对象交出去"一路绿（它只证明
绑定在派发之前）；只留"自有"那条，"派发时才读注册表"一路绿。两条的变异也是正交的（M3／M8，
见下表）——这正是 §216 第五节记过的"语义等价不算覆盖"的反面：**同一句话的两种错法要两条判据**。

两条 1:1 的地方照抄字面量：拒绝理由是整句 `not on my watch`、取消文案是整句
`tool call aborted before dispatch`、身份是 `AutoReviewDeniedError` / `AUTO_REVIEW_DENIED` /
`AbortError` / `ABORTED_BEFORE_DISPATCH`。**取消那条的文案尤其不能改成 `Contains`**：它证明的
是"取消没有理由"——一次把 `Cancel` 折成 `Deny` 的实现会让这句变成策略给的话。

### 三、变异 8 条：8 红 / 0 绿 / 0 挂住

落点是**三个文件**（`ToolRuntime.cs` 三条、`PtcRunBridge.cs` 三条、`ToolDefinition.cs` 两条走
`RunOf`），所以脚本每条自带文件名，`--check`／`--restore` 按文件各查一遍。范围是**三个类**各跑
一次（`RunCodePreExecuteTests` 六条 ＋ `PtcRunBridgeTests` 十六条 ＋ `ToolRuntimeStagedTests`
十六条）：后两个不是目标，它们的作用是让"改一处、别处也红"看得见。

| # | 变异 | 结果 |
|---|---|---|
| M1 | 桥不把声明交给内层派发（`Schema: null`） | 红 3：938 ／ detach ／ 1224 |
| M2 | 造执行身份时丢掉声明（`RunOf` 不转发） | 红 3：同上（**同一个因的第二个落点**） |
| M3 | 声明改成**派发时**读注册表 | 红 2：938 ／ detach |
| M4 | `pre-execute` 抛错之后仍然过 `post-execute` | 红 2：1193 ＋ §209 的旧判据 |
| M5 | 取消折成一条策略拒绝 | 红 1：1315 |
| M6 | 拒绝丢掉结构化身份（`info` 不进失败结果） | 红 2：1224 ／ 1280 |
| M7 | 日志里的 `reason` 被丢掉（只留 `{name, code}`） | 红 2：1224 ／ 1280 |
| M8 | 投影时不 detach（快照与工具声明共享参数容器） | 红 1：detach 那条 |

**复现一次**：M3 第一轮是 `BUILD-FAIL`（`static` 匿名函数捕获局部变量，`CS8820`），修掉之后
整份重跑，8 条结论与第一轮那 7 条逐条相同。`--check` 只查片段唯一性、**不查类型**——"变异自己
要能编译"这条纪律，唯一可靠的验证方式是真编译。

四点值得记：

- **M1／M2 一个因打红三条**：声明缺了，938 的 `Assert.NotNull`、detach 那条的取值、1224 的
  `seen.Name` 全塌。**两条落点都要有变异**：只测桥那一句，"造身份时丢声明"照样绿——今天
  真出过事的正是后面这一句（§216 漏的就是转发链）。
- **M3 是这一片唯一"只有本片判据能杀"的变异**：其余五条判据与"绑定时还是派发时读"无关，
  只有 938 与 detach 分得开。反过来说，**这两条判据守的东西在别处一条判据都没有**。
- **M4 的第二条红是 §209 的 `AThrowingPreExecuteListenerIsAPipelineFailureThatPostExecuteNeverSees`**：
  同一件事在注册表层早有一条判据。本片这条**不是重复**——它多判了"程序侧看见什么"（那句
  `gate exploded` 回到 Promise 里）与"settle 事件在册"，但"跳过 post-execute"那一半确实是旧的
  兜住的。交接时该写清"哪一半是新钉子、哪一半是旧钉子"。
- **M8 只红一条，而且只有在"就地改声明"这个输入上分岔**：重新赋值（上游 938 的手法）两种写法
  同值。所以那条自有的判据不是"多写一条保险"，它守的是一个**没有它就没有观察面**的错法。

### 四、这一片吃掉的行号（逐行点过，不是减法）

§216 第六节的表按行求和是 **29**（标题写 28）；这一片按上游 `^\s*it(\.skipIf|\.each|)?\(`
在 `describe('the run_code dispatch bridge')`（937–2062 行）里逐行点：**45 条**。已吃：

| 片 | 行号 | 条数 |
|---|---|---|
| §215 | 1620 | 1 |
| §216 | 985 ／ 1016 ／ 1043 ／ 1083 ／ 1121 ／ 1178 ／ 1361＋1837 ／ 1376 ／ 1412 ／ 1508 ／ 1523 ／ 1529 ／ 1563 ／ 1598 ／ 1861 | 16 |
| §218 | 938 ／ 1193 ／ 1224 ／ 1280 ／ 1315 | 5 |
| **合计** | | **22** |

⇒ 桥组**剩 23 条**（见第六节的表，逐条列了行号与"为什么今天判不了"）。

### 五、缺口表（桥组剩 23 条 ＋ 三处自己挖出来的洞）

| # | 上游行 | 缺什么 | 为什么今天判不了 | 归哪一片 |
|---|---|---|---|---|
| 1 | 1141 | 背压的**正面**：日志写不动时程序照样拿得到值 | `RecordAsync` 走会话 append，没有可卡住的后端接缝 | 日志接缝片 |
| 2–3 | 1343 ／ 1754 | 非无损 JSON 的四种形状（`undefined`、getter 抛、Proxy、`BigInt`） | CLR 上构造不出（`C322`）——`JsonNode` 本身保证了这个前提 | 记"形状钉子"，不排片 |
| 4–5 | 1446 ／ 1479 | 1412 的两个反面：嵌套 `post-execute` 移除图像后**不该**延迟；运行失败后上下文**仍要**保留 | 1412 只判了正例 | 图像／上下文片 |
| 6 | 1610 | 缺运行时是**结构化 isError**，不是崩溃 | §211 判过 schema 投影那一半，执行面这条没判 | 一条即可 |
| 7–12 | 1648 ／ 1661 ／ 1668（4 例）／ 1687 ／ 1703 ／ 1721 | 呈现六条：execute-card 标题、纯空白描述、无 presenter 的四例耐久内容、spill 预览、canonical 失败内容、完整子结果逐字 | 需要呈现层（`PresentAs`／result presenter） | 呈现片 |
| 13 | 1786 | 比结构化克隆调用栈更深的参数树 | 可判（5,000 层数组），只是还没做 | 参数边界片 |
| 14–15 | 1884 ／ 1907 | 渲染面：非字符串根走 pretty JSON、深嵌套不递归也不二次方缩进 | §215 的 `Render` 只判到"逐条 `RenderValue`" | 渲染片 |
| 16–18 | 1928 ／ 1952 ／ 2037 | 取消三条：**运行前**就中止要短路到运行时之前、迟到的绑定拒绝仍报取消、折叠调用走 `ABORTED_BEFORE_DISPATCH` | 本片判的是"派发前决定"，这三条判的是另外三个入口 | 取消面片 |
| 19–23 | 1972 ／ 1991 ／ 1999 ／ 2007 ／ 2016 | 事件与模式五条：dispatch 事件不派生模型消息、`maxParallelSubCalls` 非正数拒绝、默认值、默认 native、native 下 `UNKNOWN_TOOL` | 都是 `create` 一族的构造面 | 模式片 |

外加三处自己挖出来的洞（都登了号）：

| 洞 | 说明 |
|---|---|
| `C324` 的日志面 | `WatchAsync` 的 catch 分支没有判据：`MountedAsync` 里没有可记录的日志接缝。这条分支的**后果**（收敛）有判据，**报告**没有 |
| `C322` 的 NaN／−0 | `NumberOrThrow` 挡掉的三个值（NaN、±Infinity、−0）没有直接判据，只有间接覆盖 |
| `C327` 的工具入参可写性 | 与上游不同（工具改自己那份会成功），但这一格没有模型可见后果，判据只钉"日志那份不变" |

§215 留的 `ToolExecutionInput.ToExecution()`（薄壳、零调用、且会跳过快照）本片**删掉**，不再
占一行缺口。

### 六、这一片的实测

- **判据**：`Dsh.Tools.Tests` **310 → 316**（新文件 `RunCodePreExecuteTests.cs` **629 行**含注释，
  6 个方法 / 6 次执行，第 1 条与第 5 条是"同一句话的两种错法"那一对）。
- **变异**：8 条 **8 红 / 0 绿 / 0 挂住**，落点去重 **5 条**判据名（每条都打中自己点名的那一条；
  M1／M2 多打的两条与 M6／M7 多打的那条，都是**同一个因**）。
- **整份第 86 次**：**45 个测试工程 / 5,595 通过 / 5 跳过 / 0 失败**（总计 5,600）。41 格当场给汇总行，
  **四格**撞 120 秒上限（`AgentLoop` / `Approval` / `Llm` / `Loader`——第 85 次是 `Boot.Host` / `Llm`，
  **撞上限的成员每轮换人**）走 `degrade_retry.py` 逐类重试补回 **179 / 39 / 96 / 78**，四格相加
  **392**，`5,203 ＋ 392 = 5,595`，逐格等于基线。唯一变动就是 `Dsh.Tools.Tests` 那一格（310 → 316）。
- **构建**：`dotnet build Dsh.slnx` **0 警告 0 错误（2 分 50 秒）**；`grep -c '<Project' Dsh.slnx` = **91**
  = `src` **42** ＋ `test` **49** ✓（没开新工程）。
- **改动面**：`src` 三个文件 —— `ToolDefinition.cs` **+39 / −8**（两格新字段 ＋ 删掉 `ToExecution()`）、
  `ToolRuntime.cs` **+2 / −1**（`RunOf` 转发）、`PtcRunBridge.cs` **+2 / −1**（`Schema: schema`），
  外加一个判据文件与一个变异脚本。**桥本体、调度、`PtcCalls` 一行没改**：这一片补的是"策略层看得见
  什么"，不是"程序怎么跑"。
- **差异号**：**无新增**。用到的两条早就在账上：`C011`／`C075`（没有 `Object.freeze`，冻结一律换成
  不可变记录 ＋ 投影时 detach）、`C317`（`EmitSchema` 是"属性 getter"的落点）。

## §219 B3.9h 缺口片：取消面的三个入口（判据 4 例、变异 5 条 5 红、差异号 `C328`）

§218 之后 h 那本账还剩 23 条。这一片吃掉"取消三条"（上游 1928／1952／2037）——它们判的是
**同一个问题在三个时刻**：信号在运行时被叫起来之前响、在程序跑到一半时响、以及一次注定失败的
直呼在已经取消之后到达。文案只差四个词（`before dispatch`），而三条路落在三段不同的代码上。

真正花时间的不是写判据，是**第一轮变异有两条没牙齿**：本仓（照上游）把"取消就不派发"这句话
写了**三遍**、把"取消取代成功"写了**三遍**。删其中任一处，下一处兜住，判据全绿。

### 一、初版变异：三条目标里两条没牙齿

第一轮 5 条变异跑出 **2 红 / 2 绿 / 1 WRONG-TARGET**。逐个查：

- **M1（删准备段开头那句 `callerCancelled`）目标是 1928，结果 1928 绿、§209 的老判据红。**
  准备段的**末尾**还有一句一模一样的 `return CallerCancelled(run) ? …AbortedBeforeDispatch… : …Dispatch…`，
  它把"pre-execute 期间信号响了"接住了；而派发体开头还有第三道 `if (signal.IsAborted)`。
  **三处串联，删任一道都由下一道兜住。**
- **M3（删派发体末尾那句 `signal.IsAborted ? Aborted(…) : result`）整条绿。**
  `NormalizeDispatchResult` 之后有 896 行那句、`FinalizeExecutionAsync` 里还有 1060 行那句，
  三处都写"取消且不是失败 ⇒ 改写成 `ABORTED`"，而且 `CancellationResult` 按 `bodyInvoked` 选支，
  与派发体末尾那句**逐位等价**。
- **M4（删派发体开头那句 `if (signal.IsAborted)`）绿，这一条是预期的。** 它守的是
  "准备段放行之后、工具体之前信号才响"，而调用方取消会被前面两道拦住、包装器换信号在正常
  路径上不发生——**唯一能造出这个时刻的是环绕包装器**，今天一条判据都没有。补了一条。

修法是：M1 与 M3 各扩成"同一条规则的全部落点一起删"（**一个因、三处落点**），M4 的那条改成
"补判据"而不是"改变异"。扩完之后 5 条全红。

**教训写在第七节：一道闸门有几处，要靠变异去数，读代码数不准。**

### 二、判据 4 例（`Dsh.Tools.Tests` 316 → 320）

| # | 上游 | 判据 | 观察面 |
|---|---|---|---|
| 1 | 1928 | `ShortCircuitsAPreAbortedOuterSignalBeforeThePtcRuntime` | `LastRequest` 是 `null`（**运行时一次都没被调用**）＋ `echo` 零次＋结论是 `ABORTED_BEFORE_DISPATCH` |
| 2 | 1952 | `ReportsCancellationAfterRejectingALateBindingWithoutDispatchingIt` | 绑定被拒的原文 ＋ `echo` 零次 ＋ 整体结论是 `ABORTED`（不是 `before dispatch`） |
| 3 | 2037 | `RoutesAPreAbortedCollapsedCallThroughAbortedBeforeDispatch` | 同一次直呼**不中止**时是 `UNKNOWN_TOOL`（正对照）＋ 中止时是 `ABORTED_BEFORE_DISPATCH` |
| 4 | 自有 | `AWrapperAbortedSignalStopsTheBodyBeforeItStarts` | 包装器换上一条已中止的信号 ⇒ 工具体零次（M4 的落点） |

**第 1 条的正对照是替身自己。** 上游那段注释写着「The fake honors the seam contract for an
already-aborted signal」——替身运行时拿到已中止的信号会如实返回 `PtcFailureKind.Abort`，
于是"短路了"与"没短路、由运行时报错"这两条路的结论分得开。少了它，一个"进了运行时才发现
信号响了"的实现也能把结论写成一模一样的一句。

**第 2 条的期望值有两次修正**，第二次是打红之后才对的（见第七节）。

顺手抽出共享夹具 `RunCodeHarness`（243 行）：`RunCodePreExecuteTests` 的 `Setup`／`MountedAsync`／
`ScriptedRuntime`／`RecordingSession`／`FixedDirectory`／`Within`／`TextOf` 全部搬进去，两处
`using static`。§218 那个文件从 629 行缩到 457 行，六条判据逐条仍绿。**取消面横跨三个入口，
后面呈现片、模式片还要用同一份装配**，复制一份等于给下一个人留两处要同步改的地方。

### 三、变异 5 条：5 红 / 0 绿 / 0 挂住

| # | 变异 | 结果 |
|---|---|---|
| M1 | 取消不再短路派发（准备段两道 ＋ 派发体开头那道，**三处一起删**） | 红 3：目标 ＋ 新补的那条 ＋ §209 的 `ACallCancelledBeforeDispatch…SkipsPolicy` |
| M2 | 折叠那格不再看信号（已中止的直呼也报未知工具） | 红 1：目标 |
| M3 | 跑到一半被取消算成功（派发体末尾 ＋ 派发后 ＋ 收尾段，**三处一起删**） | 红 3：目标 ＋ `AnAroundWrapperThatConcludes…` ＋ `ACallCancelledAfterTheBodyStarted…` |
| M4 | 派发体不再看融合后的信号 | 红 1：新补的那条（**第二轮才有这个目标**，第一轮是绿） |
| M5 | 三种"运行已结束"的文案合并（`not dispatched` → `result discarded`） | 红 1：目标 |

**目标 4 条**（三条 1:1 ＋ 一条自有），每条变异都打中自己点名的那一条；整轮下来被打红的不同
判据名 **7 条**，多出来的三条是 §205／§209 的老判据——M1／M3 删掉的那一处，正是它们依赖的
前置，属**同一个因**（同一条规则的另一处落点被删，依赖它的判据一起红），不是新覆盖。

**"红几条"能验算，"红的是哪几条"才判得出是不是同一个因**——第一轮 M1 报的是
`WRONG-TARGET(1: …)`，靠那一行名字才看出来"目标绿了、兜底的那条红了"。

### 四、这一片吃掉的行号（逐行点过）

| 上游行 | 判据原文 | 本仓对上的断言 |
|---|---|---|
| 1928 | `short-circuits a pre-aborted outer signal before the PTC runtime` | 整条 `toEqual({content, isError, error})` ＋ `runtime.lastRequest === undefined` ＋ `calls === []` 三样全抄 |
| 1952 | `reports cancellation after rejecting a late binding without dispatching it` | `error` 整体 ＋ `content[0].text` 逐字 ＋ `calls === []`；**多补**了绑定被拒那句的原文 |
| 2037 | `routes a pre-aborted collapsed call through ABORTED_BEFORE_DISPATCH` | 上游只判 `info.code`；本仓加 `name` 与文案，并补一条不中止的正对照 |

桥组计数：45 条里已吃 **25 条**（§218 的 22 ＋ 本片 3）⇒ 剩 **20 条**。

### 五、缺口表（剩 20 条）

§218 那张表里的第 16–18 行（取消三条）本片已吃，其余不动：

| # | 上游行 | 缺什么 | 归哪一片 |
|---|---|---|---|
| 1 | 1141 | 背压的**正面**：日志写不动时程序照样拿得到值 | 日志接缝片 |
| 2–3 | 1343 ／ 1754 | 非无损 JSON 的四种形状 | 记"形状钉子"，不排片（`C322`） |
| 4–5 | 1446 ／ 1479 | 嵌套 `post-execute` 移除图像后**不该**延迟；运行失败后上下文**仍要**保留 | 图像／上下文片 |
| 6 | 1610 | 缺运行时是**结构化 isError**，不是崩溃 | 一条即可 |
| 7–12 | 1648 ／ 1661 ／ 1668（4 例）／ 1687 ／ 1703 ／ 1721 | 呈现六条 | 呈现片 |
| 13 | 1786 | 比结构化克隆调用栈更深的参数树 | 参数边界片 |
| 14–15 | 1884 ／ 1907 | 渲染面：非字符串根走 pretty JSON、深嵌套不递归也不二次方缩进 | 渲染片 |
| 16–20 | 1972 ／ 1991 ／ 1999 ／ 2007 ／ 2016 | 事件与模式五条 | 模式片 |

外加 §218 那三处自己挖的洞（`C324` 的日志面、`C322` 的 NaN／−0、`C327` 的工具入参可写性），
本片**新增一处**：

| 洞 | 说明 |
|---|---|
| 三道串联的闸门 | 「取消就不派发」在准备段写了两遍、派发体开头第三遍；「取消取代成功」写了三遍。删任一处都不红 ⇒ **判据只能钉行为，钉不到"哪一道拦住了"**。本片新增的第 4 条判据钉的是唯一能造出第三道那个时刻的路径（包装器换信号），前两道**至今没有各自的判据**，只能靠"三处一起删"证明它们合起来是必要的 |

### 六、这一片的实测

- **判据**：`Dsh.Tools.Tests` **316 → 320**（新文件 `RunCodeAbortTests.cs` **188 行**含注释，
  3 个方法 / 3 次执行；`ToolRuntimePipelineTests` 加 **1 条**自有判据）。
- **夹具**：抽出 `RunCodeHarness.cs`（**243 行**），`RunCodePreExecuteTests.cs` 从 **629 缩到 457**
  （−172 行），六条判据逐条仍绿——抽完先单跑这一类确认，再动新文件。
- **变异**：5 条 **5 红 / 0 绿 / 0 挂住**；目标是 4 条判据名（3 条 1:1 ＋ 1 条自有），整轮被打红的
  不同判据名 **7 条**（多出的三条是 §205／§209 老判据，同一个因）。**第一轮是 2 红 / 2 绿 / 1 错靶**
  （见第一节），修完 M1／M3 才复现出 5 红。
- **整份第 87 次**：**45 个测试工程 / 5,599 通过 / 5 跳过 / 0 失败**（总计 5,604）。41 格当场给汇总行，
  **四格**撞 120 秒上限（`Boot.Host` / `Cordis` / `Llm` / `Loader`——第 86 次撞的是
  `AgentLoop` / `Approval` / `Llm` / `Loader`，**撞上限的成员每轮换人**），走 `degrade_retry.py`
  逐类重试补回 **31 / 55 / 96 / 78**，四格相加 **260**，`5,339 ＋ 260 = 5,599`，逐格等于基线。
  ⚠️ `Boot.Host` 第一次补回的是 **30**（`BootTimingTests` 报 **3**），单跑三次都是 **4** ——
  又是"给了汇总行、数字小一号"，**降级链给数之后仍要逐位对基线**。
- **构建**：`dotnet build Dsh.slnx` **0 警告 0 错误（3 分 29 秒）**；`grep -c '<Project' Dsh.slnx` = **91**
  = `src` **42** ＋ `test` **49** ✓（没开新工程）。
- **改动面**：**`src` 一行没改**。改的全在 `test/`：新建两个文件（判据类 188 行 ＋ 共享夹具 243 行）、
  `RunCodePreExecuteTests.cs` **+2 / −174**、`ToolRuntimePipelineTests.cs` **+43**（一条判据）。外加一个
  变异脚本与一处 `.gitignore`。**这一片证明的是"这三个入口的行为本来就是对的，缺的只是判据"**——
  与 §216／§218 那两片（都动了 `src`）是不同的性质。
- **差异号**：**+1**（361 → **362**）：`C328` —— `abort()` 无参在本仓不可表达（`Abort` 必填原因）。
  它是在写 2037 那条判据时撞上的：上游 `aborted.abort()` 在本仓编译不过。

### 七、教训

- **"一道规则写了几遍"要用变异去数。** 第一轮 5 条里 2 绿 1 错靶，全部因为同一个原因：读代码时
  我把"准备段那句 `callerCancelled`"当成了唯一的短路点。**兜底写得多的地方，删一处永远是绿的**，
  而"删了绿"这条结果**分不出**"这格没判据"与"下一道兜住了"——唯一的分辨法是**继续删**，
  或者去看被打红的是哪一条。
- **上游没断言的地方，期望值仍只有一个正确来源。** 1952 的上游把绑定被拒的那句 `message` 塞回
  `value` 就完了，从头到尾没断言它。我按"它应该等于取消文案"写了断言，跑出来是
  `run_code run is over (cancelled-mid-run); echo not dispatched`。**"上游没判"不等于"随便写"**：
  该抄的是 `ptc.ts:542` 那行字面量。这条判据因此多钉了一件事——三种"运行已结束"的文案分得开，
  模型才分得清"我有没有副作用"。
- **判据的观察面要选"只有一条路能造成它"的东西。** 1928 的 `LastRequest is null` 比结论文案硬：
  文案谁都能编，而"运行时被调用过"会在替身里留痕。同理第 4 条判"工具体零次"而不是判文案——
  `ABORTED_BEFORE_DISPATCH` 与"工具真跑了"同时出现才是那条判据要拦的事故。
- **共享夹具不是整洁问题，是判据问题。** 抽 `RunCodeHarness` 时改的全是机械引用，但抽完立刻
  发现 `RunCodePreExecuteTests` 的 `MountedAsync` 里会话 id 写死成 `ptc-pre-execute`——
  三个入口共用一份装配之后，谁都能给这一格起名字，于是"这条事件属于哪次运行"才看得出来。

## §220 B3.9h 缺口片：呈现模式与「事件不派生」（判据 4 例、变异 4 条 4 红、差异号 `C329`）

§219 之后 h 那本账还剩 20 条。这一片吃「事件与模式五条」（上游 1972／1991／1999／2007／2016），
写出来是**四条**：1991（`maxParallelSubCalls` 非正数）本仓早有判据
（`ToolRuntimeRegistryTests.ADeploymentConfigWithANonPositiveSubCallCapIsRejectedAtConstruction`），
重复写一遍只是把同一句话换个壳。

真正花时间的还是变异——但这次的教训比"写了几遍"更狠：**那条规则的第一道闸门根本不在代码里，
它在类型系统里**，所以第一版 M1 改得再准也一定绿。

### 一、第一版 M1 为什么一定绿：一道闸门长在类型上

第一版 M1 改的是最像落点的地方——`SessionSurfaceGuards.DeriveEventMessage` 的兜底分支：

```csharp
            _ => null,                                                    // 原样
            _ => evt is UnknownSessionEvent ? Messages.CreateUserMessage([]) : null,   // 变异
```

判据 `DoesNotDeriveAModelMessageFromAPtcDispatchEvent` 仍然绿。追下去是**三段串联**：

1. **类型**：`UnknownSessionEvent` 在类型上就没有 `SurfaceOp` 那一格（`C113` 把上游
   "`session.append(type, data)` 省略第二参数"这件事做成了类型）——于是它连"可以进表面"的资格都没有；
2. **折叠**：`SurfaceFold.PlanFor` 只有 `surfaceOp is { } op` 才往下走，否则 `return null` ⇒
   这条事件不进 `Nodes`；
3. **派生**：`Session.DeriveMessages` 遍历的正是 `_surfaceManager.Nodes`，
   于是**派生器根本没被问到这条事件**。

前两段任何一段还在，第三段的变异都不会被触发。修法是 M1 改成**两处一起改**（折叠放行 ＋ 派生器编
一条消息），改完立刻红。§219 的教训是"一道规则写了几遍，只能用变异去数"；这一片补上另一半：
**"删了绿"的第二种原因是"这个值根本到不了你删的那一层"**——而这一种**删多少次都不会红**，
唯一的分辨法是顺着值往回走一遍。

这一格因此记成「双闸门 ＋ 类型承载」：判据钉的是"这条事件过后模型只看得见那条 user 消息"，
**钉不到"哪一道拦住的"**，三道里还有一道在编译器里，改代码改不动它。

### 二、判据 4 例（`Dsh.Tools.Tests` 320 → 324）

| # | 上游 | 判据 | 观察面 |
|---|---|---|---|
| 1 | 1972 | `DoesNotDeriveAModelMessageFromAPtcDispatchEvent` | `DeriveMessages()` 只有 1 条，且 `Role == user`（**正对照：那一条是那条真 user 消息**） |
| 2 | 1999 | `ADeploymentDefaultOfPtcRegistersRunCodeUnderItsDefaultCap` | `Get(run_code)` 非空 ＋ `MaxParallelSubCalls == 10` |
| 3 | 2007 | `ADeploymentWithoutConfigDefaultsToNativeSoRunCodeIsNotRegistered` | 一份全默认配置 ⇒ `Get(run_code)` 为 `null` |
| 4 | 2016 | `DeniesAModelDirectCallUnderPtcWithTheRouteInTheMessage` | `name` ＋ `code` ＋ **整句** message（逐字抄 `ptc.ts` 模板）＋ `Error: ` 前缀的 content |

**1999／2007 上游判的是两半，本仓原先只有一半。** 那两条用例同时判投影面（提示词里有没有 `tools:sdk`
段）与可见性面（`registry.get(RUN_CODE_NAME)`）——`RunCodeWireTests.NativeModeContributesEverySchema…
NoSdkSectionNeedingNoRuntime` 只钉住了投影面。两条链各自都有实现，一个"投影里没有、但 `get` 拿得到"
的实现照样绿，而**模型直呼时走的正是 `get` 那条**（同 §195「有判据 ≠ 有下游」）。

**2016 的文案就是判据的全部意义。** 这个名字**确实**声明给了模型（它就在 SDK 目录里），一句光秃秃的
`unknown tool "write"` 读起来像部署坏了；上游注释的原话是 "The denial carries the route instead"。
期望值逐字抄模板，不用 `toContain`——顺带把 `Error: ` 前缀也判上：模型读到的是 content，不是 `Message`。

**1972 的载荷照着上游写全，因为它"看起来像一条消息"**：`name`、`arguments`、`content` 三样都在，
一个"按 content 猜消息"的派生器正是被这些字段骗到的。正对照是那条 user 消息——只判"长度是 1"而不判
"那一条是谁"，一个把 `tool/ptc-dispatch` 当 user、又把真 user 丢掉的实现照样绿。

### 三、变异 4 条：4 红 / 0 绿 / 0 挂住

| # | 变异 | 结果 |
|---|---|---|
| M1 | 未知事件既进表面、又派生成一条 user 消息（**双闸门一块打穿**） | 红 1：目标（第一轮是绿，见第一节） |
| M2 | 并行上限的默认值 10 → 8（守卫仍在，装载照样成功） | 红 1：目标 |
| M3 | 默认呈现模式 `Native` → `Ptc`（不给配置也把 `run_code` 装进去） | 红 19：目标 ＋ `ToolRuntimeRegistryTests` **18 条** |
| M4 | 直呼被拒时不再带路由（错误码不变，只有文案变） | 红 1：目标 |

**目标 4 条（4 条 1:1）**，每条变异都打中自己点名的那一条。M3 那 18 条不是新覆盖：它们判的都是
"直呼能一路跑到工具体"，默认模式一翻，**全部在折叠那儿被拒**——属**同一个因**（一处默认值，
18 条判据同时翻面），只是这 18 条把"默认是 native"当成了前置，没当成断言。

**"红几条"能验算，"红的是哪几条"才判得出是不是同一个因**：M3 报 `RED(19)`，19 条里只有 1 条是目标，
另 18 条换个角度看正是"默认值这一格**确实**只有一条判据"的证据。

脚本这一片也改了：**一条变异可以是一组片段，且可跨文件**（`MUTATIONS` 的第三项是
`(文件键, 原文, 变异)` 列表）。上一版只允许"一个文件一个片段"，双闸门就只能拆成两条变异来跑——
而那样**两条都绿**，反而会得出"这条判据没牙齿"的错误结论。

### 四、这一片吃掉的行号（逐行点过）

| 上游行 | 判据原文 | 本仓对上的断言 |
|---|---|---|
| 1972 | `does not derive a model message from a ptc dispatch event` | `deriveMessages()` 长度 1 ＋ 那一条是那条 user 消息（正对照） |
| 1991 | `rejects a deployment whose maxParallelSubCalls is not positive` | 由旧判据 `…NonPositiveSubCallCapIsRejectedAtConstruction` 关格，本片不重写 |
| 1999 | `registers run_code when the deployment default is ptc` | `get(RUN_CODE_NAME)` ＋ `maxParallelSubCalls === 10` |
| 2007 | `does not register run_code when the deployment default is native` | `get` 为 `null`；投影面那一半由 §195 的旧判据继续钉住 |
| 2016 | `denies a model direct call under ptc with the route in the message` | 整句 message 逐字 ＋ `name` ＋ `code` ＋ `Error: ` 前缀 |

桥组计数：45 条里已吃 **30 条**（§218 的 22 ＋ §219 的 3 ＋ 本片 5，其中 1991 由旧判据关格）
⇒ 剩 **15 条**。

### 五、缺口表（剩 15 条）

| # | 上游行 | 缺什么 | 归哪一片 |
|---|---|---|---|
| 1 | 1141 | 背压的**正面**：日志写不动时程序照样拿得到值 | 日志接缝片 |
| 2–3 | 1343 ／ 1754 | 非无损 JSON 的四种形状 | 记"形状钉子"，不排片（`C322`） |
| 4–5 | 1446 ／ 1479 | 嵌套 `post-execute` 移除图像后**不该**延迟；运行失败后上下文**仍要**保留 | 图像／上下文片 |
| 6 | 1610 | 缺运行时是**结构化 isError**，不是崩溃 | 一条即可 |
| 7–12 | 1648 ／ 1661 ／ 1668（4 例）／ 1687 ／ 1703 ／ 1721 | 呈现六条 | 呈现片（**下一片**） |
| 13 | 1786 | 比结构化克隆调用栈更深的参数树 | 参数边界片 |
| 14–15 | 1884 ／ 1907 | 渲染面：非字符串根走 pretty JSON、深嵌套不递归也不二次方缩进 | 渲染片 |

外加 §218 那三处自己挖的洞（`C324` 的日志面、`C322` 的 NaN／−0、`C327` 的工具入参可写性）与
§219 的一处（三道串联的闸门），本片**新增一处**：

| 洞 | 说明 |
|---|---|
| 1972 那道闸门有一半在类型里 | 类型（`UnknownSessionEvent` 没有 `SurfaceOp`）→ 折叠（`surfaceOp is not { } op ⇒ null`）→ 派生器（`_ => null`）三段串联。判据钉得住行为，钉不住"哪一道拦住的"；而且**只有前两段一起拆，第三段的变异才被触发**，所以这一格也不可能有"各自的判据" |

### 六、这一片的实测

- **判据**：`Dsh.Tools.Tests` **320 → 324**（新文件 `ModelPresentationTests.cs` **179 行**含注释，
  4 个方法 / 4 次执行）。
- **变异**：4 条 **4 红 / 0 绿 / 0 挂住**；目标是 4 条判据名（4 条 1:1），整轮被打红的**不同判据名 22 条**
  （4 ＋ M3 的 18，同一个因）。**第一轮是 3 红 / 1 绿**（M1，见第一节）。
- **整份第 88 次**：**45 个测试工程 / 5,603 通过 / 5 跳过 / 0 失败**（总计 5,605）。41 格当场给
  汇总行，**四格**撞 120 秒上限（`Boot.Cmdline` / `Boot.Host` / `Llm` / `Loader`——第 87 次撞的是
  `Boot.Host` / `Cordis` / `Llm` / `Loader`，**每轮换人**；`Boot.Cmdline` **第一次**进这张名单），
  走 `degrade_retry.py` 逐类重试补回 **26 / 31 / 96 / 78**，四格相加 **231**，
  `5,372 ＋ 231 =` **5,603**，逐格等于基线（`compare_baseline_196.py` 只报 `Dsh.Tools.Tests` 一行）；
  另一条路同数：`5,599 − 320 ＋ 324 = 5,603`。
- **基线的加减法**：合计 5,599 → **5,603**，只动一格（`Dsh.Tools.Tests` 320 → **324**）。
  ⚠️ 这一轮我自己把 `Dsh.Boot.Cmdline.Tests` 的基线写成了 **444**——那是 **`Dsh.Cmdline.Tests`** 的数，
  两张表里的名字只差一个前缀；正确值是 **26**（＝ 10 ＋ 2 ＋ 9 ＋ 5），发现后杀掉重跑。
- **构建**：`dotnet build Dsh.slnx` **0 警告 0 错误（2 分 26 秒）**；`grep -c '<Project' Dsh.slnx` = **91**
  = `src` **42** ＋ `test` **49** ✓（没开新工程）。
- **改动面**：**`src` 一行没改**（与 §219 同性质）。全在 `test/`：新建 `ModelPresentationTests.cs`
  179 行；外加一个变异脚本（293 行）与 `.gitignore` 一处。**这一片同样证明"行为本来就是对的，
  缺的只是判据"**——四条里有三条（1999／2007／2016）连一行实现都不用动。
- **差异号**：**+1**（362 → **363**）：`C329` —— 「没有配置」这个输入不可表达。上游 `new ToolRuntime(ctx)`
  的第二参数可省略，本仓必填；`new ToolRuntimeConfig()` 就是"全部默认"。它在写 2007 那条判据时撞上
  （照上游写 `new ToolRuntime(ctx)` 编译不过，`CS7036`）。
- **`.gitignore`**：旧规则是 `porting/scripts/mut-*-pristine/`（连字符命名），这几片的脚本改成
  `.mut_xxx.pristine/` 与 `.mut_xxx.out`，一直以未跟踪状态挂在 `git status` 里 ⇒ 加 `porting/scripts/.mut_*`。

### 七、教训

- **"变异没打中"的第一问是"这个值到得了这一层吗"。** 1972 那条我第一版改的是派生器的兜底分支——
  最像落点的地方——结果绿。原因是事件根本进不了 `Nodes`，派生器不会被问到它。**判据太松**与
  **值到不了**是两件事，长得一模一样（都绿），分辨法只有一条：顺着值往回走，看它在哪一段被挡住。
  这一格最极端的形态是**闸门长在类型里**：`UnknownSessionEvent` 没有 `SurfaceOp` 那一格，
  改代码改不动它，只能两处代码一起拆才看得见。
- **上游一条用例判两半，本仓就得分两条判据补。** 1999／2007 同时判投影面与 `get`，本仓原先只有投影面。
  "投影里没有、但 `get` 拿得到"是个**真能编译、真能跑绿**的实现，而模型直呼走的正是 `get`。
  两条链各自有实现 ⇒ 各判一次，别指望一条绿带另一条。
- **文案就是判据。** 2016 的错误码与名字都没变，变的只有 message——模型读到的是 content，
  所以连 `Error: ` 前缀一起判。上游注释写 "The denial carries the route instead"，那句注释就是
  这条判据的规格说明。
- **"输入形状"的差异也要登号。** `C329`：省略与"一份全默认"在 C# 里不可区分，于是默认值必须只在
  一处定义，**并且另有判据把默认值本身钉住**（`MaxParallelSubCalls == 10`）。少了后半句，默认值
  漂移时两条用例都绿——那正是"更严"的实现换来的新风险。
- **脚本的能力决定结论的对错。** 上一版脚本一条变异只允许一个片段，双闸门只能拆成两条来跑，
  两条都绿 ⇒ 会得出"这条判据没牙齿"。**给脚本加"多片段、可跨文件"不是为了省事，是为了让
  "一个因、全部落点一起删"这件事在物理上做得出来**（§219 就吃过这个亏，这一片才补上）。

## §221 B3.9h 缺口片：呈现面——卡片标题与结论内容（判据 9 例、变异 9 条 9 红、无新差异号）

§220 之后 h 那本账还剩 15 条，这一片吃「呈现六条」（上游 1648／1661／1668 的四支／1687／1703／1721），
**六条 `it` 写出来是九次执行**。它们判的是同一次调用的两面：**待执行**那一面（卡片标题是模型自己写的
`description`、程序本体走 `rawInput`），以及**完成**那一面（结论里到底是什么字）。

这一片与 §219／§220 不同：它**第一次动 `src`**——上游的 `presentCall` 在本仓连一格都没有。

### 一、开工先撞的仍是"面缺口"：`presentCall` 根本不存在

`RunCodeDefinition.Create` 只给了 `Output` 与 `Execute` 两格。上游那四行

```ts
presentCall: args => ({ card: 'generic', title: args.description, kind: 'execute', rawInput: args.code })
```

在本仓没有任何落点，判据连写都写不出来（和 §218 的 `ToolExecutionInput.schema` 同型）。
补的落点只有一处、十四行，但有两件事值得记：

- **`rawInput` 是程序本体那个字符串，不是整张参数表。** 上游注释写着 "the program itself rides
  rawInput"；一个把 `args` 整个塞进去的实现，在 UI 上会把 `description` 也当成程序的一部分显示两遍。
  M1 就是这一格。
- **`card:'generic'` 这一格在本仓不是一个字段。** 调用视图的联合里一个事例对应一张卡，判别字段写出来
  只是把同一件事说两遍（`C287` 的那条规矩）——于是 `Assert.IsType<GenericCard>` **就是**那句
  `card:'generic'`。这条不是"少判了一格"，是那一格在本仓不存在。

顺带把 §196 就已确立的软校验接上：`DefineTool.Create` 的 `PresentCall` 包装是
`Validate(args).Count == 0 ? presentCall(args) : null`，与上游 `schema.ts:614` 那段逐字对应
（呈现跑在**重放任意历史参数**的路上，绝不能抛）。所以新加的这十四行**只管四格内容**，
不重复写"参数不合法怎么办"。

### 二、判据 9 例（`Dsh.Tools.Tests` 324 → 333）

| # | 上游 | 判据 | 观察面 |
|---|---|---|---|
| 1 | 1648 | `PresentsTheModelAuthoredDescriptionAsTheExecuteCardTitle` | `Title` == 模型写的描述、`Kind` == `Execute`、`RawInput` == **程序本体字符串** |
| 2 | 1661 | `RejectsAWhitespaceOnlyDescription` | 只有空白的描述 ⇒ `Error: invalid description: expected a non-empty string` |
| 3–6 | 1668（四支） | `KeepsTheDurableContentWithoutAResultPresenter` | 日志／返回值／两者／都没有（`(run_code completed with no output)`）四段字 ＋ **没有结果 presenter** |
| 7 | 1687 | `KeepsAPostPolicySpillPreviewInTheDurableContent` | 溢出预览**原样**成为结论内容 ＋ 没有结果 presenter |
| 8 | 1703 | `KeepsCanonicalFailureContentDurable` | `Error: code run failed (output-limit): …\nCaptured output:\n…` 整句 ＋ 没有结果 presenter |
| 9 | 1721 | `LogsTheCompleteSubResultContentVerbatim` | 外层结论是 `mixed-value`，派发日志里是**两块**（300 字长文本 ＋ 推理块） |

**上游三条反复判 `'presentResult' in tool === false`，这不是顺手写的。** 有 presenter 时宿主帧会把原始
结果再带一遍；`run_code` 的结果可能是一大段日志，于是同一份内容在协议上出现两次。"故意不给结果
presenter"是一条**要被钉住的实现决定**，不是"还没做"——所以第 3–8 条每条都带这一格（M6 一个变异
同时打红六条）。

**1661 上游只判 `toContain('invalid description')`，本仓判整句。** 那条消息由
`RunCodeExecuteAsync` 的第一句抛出、被管线包上 `Error: ` 信封；判整句比判子串硬——把"空串"与
"只有空白"两种输入的文案合成一句，子串照样绿（M5 正是把这两个输入合并的变异）。

### 三、变异 9 条：9 红 / 0 绿 / 0 挂住

| # | 变异 | 结果 |
|---|---|---|
| M1 | 卡片把整张参数表当 `rawInput`（description 也进了程序区） | 红 1：目标 |
| M2 | 卡片类别不是 `execute` | 红 1：目标 |
| M3 | 删掉"什么都没输出"那句占位 | 红 1：1668 的**空输出那一支** |
| M4 | 段与段之间不再换行 | 红 2：1668 的**两支都有那一支** ＋ `BridgesTheCallsAndLogsOneEventPerDispatch` |
| M5 | 空白描述放行（与空串合并成一个判断） | 红 1：目标 |
| M6 | 给 `run_code` 挂一个结果 presenter | 红 6：1668 的四支 ＋ 1687 ＋ 1703（**一个因、六个落点**） |
| M7 | 失败文本丢掉 `Captured output:` 那一段 | 红 2：目标 ＋ §216 的 `ConvertsAFailedRunIntoTheStructuredFailureText`（**同一个因**） |
| M8 | 派发日志只留第一块（推理块丢掉） | 红 1：目标 |
| M9 | `post-execute` 换上的内容被丢掉（回落到派发产物） | 红 1：目标 |

**目标是 6 条判据名（9 次执行），9 条变异全部打中自己点名的那一条。** 被打红的不同判据名 **8 个**
（多出的两个是 §204／§216 的老判据，都属同一个因）。

**M3 第一轮是 BUILD-FAIL，原因是脚本自己写坏了。** M3 的 `new` 片段在 Python 三引号里写了
`"\n"`，于是落进源文件的是**真换行**（`string.Join("` 换行 `", parts)`）⇒ `CS1003`。变异脚本的
片段一律用 `r"""…"""`——这一条在 §218 就记过（heredoc 与三引号已炸四次），这是第五次，
只是这次炸在变异脚本而不是文档脚本上。

**M9 是本片最有信息量的一条：它跨四个类只红了一条。** 一开始只跑三个类（本片 ＋ 桥 ＋ 线格式），
红一条不足为奇；把 §204 的 `ToolRuntimePipelineTests` 也加进来重跑，**仍然只红这一条**。查下去是
`PostToolDecision.AcceptContent` 带**非空内容**的用法全仓只有两处：本片这条判据，和桥里那条
（`content` 传 `null`、只用 `AdditionalContexts`）。也就是说 **§204 的"post-execute 换内容"这一支
当时一条判据都没有**——`ReplaceValue`（换值、重投影）有三条判据，换内容一条也没有。本片那条 1687
是它目前唯一的判据。这条记进缺口表。

### 四、这一片吃掉的行号（逐行点过）

| 上游行 | 判据原文 | 本仓对上的断言 |
|---|---|---|
| 1648 | `presents the model-authored description as the execute-card title over the program input` | 四格逐字（`card` 由事例类型承载） |
| 1661 | `rejects a whitespace-only description with a structured isError` | 整句 `Error: invalid description: …`（上游只判子串） |
| 1668 | `keeps %s in durable content without a result presenter`（4 支） | 四段字逐字 ＋ `Assert.Null(PresentResult)` |
| 1687 | `keeps a post-policy spill preview in durable content without a result presenter` | 预览原样 ＋ `Assert.Null(PresentResult)` |
| 1703 | `keeps canonical failure content durable without a result presenter` | 整句三段 ＋ `Assert.Null(PresentResult)` |
| 1721 | `logs the complete sub-result content verbatim, non-text blocks and long text included` | 派发日志两块（`text` 300 字 ＋ `reasoning`）逐字 |

桥组计数：45 条里已吃 **36 条**（§218 的 22 ＋ §219 的 3 ＋ §220 的 5 ＋ 本片 6）⇒ 剩 **9 条**。

### 五、缺口表（剩 9 条）

| # | 上游行 | 缺什么 | 归哪一片 |
|---|---|---|---|
| 1 | 1141 | 背压的**正面**：日志写不动时程序照样拿得到值 | 日志接缝片 |
| 2–3 | 1343 ／ 1754 | 非无损 JSON 的四种形状 | 记"形状钉子"，不排片（`C322`） |
| 4–5 | 1446 ／ 1479 | 嵌套 `post-execute` 移除图像后**不该**延迟；运行失败后上下文**仍要**保留 | 图像／上下文片 |
| 6 | 1610 | 缺运行时是**结构化 isError**，不是崩溃 | 一条即可 |
| 7 | 1786 | 比结构化克隆调用栈更深的参数树 | 参数边界片 |
| 8–9 | 1884 ／ 1907 | 渲染面：非字符串根走 pretty JSON、深嵌套不递归也不二次方缩进 | 渲染片 |

外加 §218／§219／§220 那几处自己挖的洞（`C324` 的日志面、`C322` 的 NaN／−0、`C327` 的工具入参可写性、
三道串联的闸门、1972 那道闸门有一半在类型里），本片**新增一处**：

| 洞 | 说明 |
|---|---|
| `post-execute` 的换内容支没有判据 | `PostToolDecision.AcceptContent` 带非空内容的用法全仓只有本片那条判据一处真正在用。M9 跨四个类只红一条 —— 这不是"判据太少"，是**这一支从来没有过判据**：`ReplaceValue`（换值）有三条，换内容零条。§204 那张表把"三支各改一处"写进了注释，但只有两支有牙齿 |

### 六、这一片的实测

- **判据**：`Dsh.Tools.Tests` **324 → 333**（新文件 `RunCodePresentationTests.cs` **234 行**含注释，
  6 个方法 / 9 次执行，其中一条是四支的 `[Theory]`）。
- **`src`**：`RunCodeDefinition.cs` **+14 / −0**——只补 `PresentCall` 那一格。**这是 §219／§220 之后
  第一次动 `src`**，也是"面缺口"的第三次（§218 的 `Schema`、§197 那次 `EmitSchema`、这一处）。
- **变异**：9 条 **9 红 / 0 绿 / 0 挂住**；目标是 6 条判据名（9 次执行），整轮被打红的**不同判据名 8 个**
  （多出的两个同因）。**第一轮 M3 是 BUILD-FAIL**（脚本的三引号把 `\n` 落成真换行），改成 raw 字符串后红。
- **整份第 89 次**：**45 个测试工程 / 5,612 通过 / 5 跳过 / 0 失败**（总计 5,617）。41 格当场给
  汇总行，**四格**撞 120 秒上限（`Boot.Host` / `Cli` / `Llm` / `Loader`——第 88 次撞的是
  `Boot.Cmdline` / `Boot.Host` / `Llm` / `Loader`，**每轮换人**；`Cli` 是第一次进这张名单），
  走 `degrade_retry.py` 逐类重试补回 **31 / 70 / 96 / 78**，四格相加 **275**，
  `5,337 ＋ 275 =` **5,612**，逐格等于基线（`compare_baseline_196.py` 只报 `Dsh.Tools.Tests` 一行）；
  另一条路同数：`5,603 − 324 ＋ 333 = 5,612`。
- **构建**：`dotnet build Dsh.slnx` **0 警告 0 错误（2 分 51 秒）**；`grep -c '<Project' Dsh.slnx` = **91**
  = `src` **42** ＋ `test` **49** ✓（没开新工程）。
- **差异号**：**+0**。这一片补的是"上游有、本仓没有"的**面**，不是语言差异；`card:'generic'` 那一格
  归约成事例类型，是 `C287` 早已登记的那条规矩的应用。

### 七、教训

- **"面缺口"会挑最像已实现的地方出现。** `run_code` 有定义、有输出渲染、有 schema 投影，唯独没有
  呈现；而呈现恰恰是"模型看不见、人看得见"的那一层——没有判据就没人会发现它缺席。三次面缺口
  （`Schema`、`EmitSchema`、`PresentCall`）都在同一族文件上，说明**判据是照行为写的、面是照上游抄的**，
  抄漏一格不会有人喊。
- **"故意没有 X"也要有判据。** 上游三条用例都在判 `'presentResult' in tool === false`。这不是防回归，
  是防"顺手补一个 presenter 让 UI 更好看"——那会让同一份原始内容在协议上出现两次。把"没有"写成
  断言值一格，比写在注释里强。
- **一条变异跨几个类都只红一条，先别高兴。** M9 起初只跑三个类就红了目标，看起来"有牙齿"；把 §204
  的类加进来重跑，**还是只红一条**——这才说明 §204 那一支本来就没有判据。**"红了一条"与"这条规则
  只有一条判据"是两件事**，多跑一个类是最便宜的区分手段。
- **脚本自己的语法错误会伪装成"变异没牙齿"。** M3 的 `\n` 在 Python 三引号里变成真换行，构建直接挂；
  如果不看那行 `CS1003`，很容易读成"删掉占位符也不红"。**BUILD-FAIL 必须与 GREEN 分开记**，
  而且必须先排除"片段写坏了"这一种。

## §222 B3.9h 缺口片：渲染面——pretty JSON 与深嵌套（判据 2 例、变异 5 条 5 红、差异 +3）

§221 之后 h 那本账还剩 9 条，这一片吃「渲染两条」（上游 1884 的八支 ＋ 1907 的深嵌套）。
两条判的是同一条链的**末端**：程序 `return` 的那个值怎么变成**模型读到的那段字**。
它和 §221 的呈现面互为反面——呈现是「人看见的卡」，渲染是「模型看见的字」。

与 §219／§220 一样，判据是照上游行为写的；但这一片**不得不动 `src`**，而且动的不是渲染器
（那是 §211 就写好的、本来就是显式栈），是它**够不着的那一层**：`Dsh.Ai` 的值换向与快照。

### 一、上游那两条判的是什么

| 上游行 | 判据名 | 断言面 |
|---|---|---|
| 1884 | `renders every non-string JSON root as pretty JSON while preserving strings raw` | 八支：对象／空对象／嵌套／数组／空数组／**null**／字符串／**缺席** |
| 1907 | `renders deeply nested JSON without recursive traversal or quadratic indentation` | `isError === false`／前缀 `[\n  [\n    [`／`"leaf"`／结尾 `]`／长度 < 11,000 |

1884 的每一支都在挡一种「照抄 `JSON.stringify` 就错」的写法：

- **字符串根不许加引号**——一个 `return "done"` 的程序，模型读到的是 `done`，不是 `"done"`
  （后者会被读成「返回值里带引号」）；
- **空对象／空数组是一行**——先换行再判空会输出 `{\n}`；
- **`null` 根渲染成 `null`**；
- **缺席不是 `null`**——没有返回值时是那句 `(run_code completed with no output)`。

1907 的四条断言各挡一种坏法：前缀挡「根本不缩进」、`contains("leaf")` 挡「中途放弃」、
结尾挡「截断」、**长度上界挡「缩进随深度线性增长」**——最后一条是主断言：照 ECMAScript
`space` 的语义，5,000 层的缩进量是 O(depth²)，总文本会到千万字符量级。

### 二、判据（`Dsh.Tools.Tests` 333 → 335）

新文件 `test/Dsh.Tools.Tests/RunCodeRenderTests.cs`（**134 行**含注释，2 个方法 / 2 次执行）。

| # | 上游 | 判据 | 观察面 |
|---|---|---|---|
| 1 | 1884 | `RendersEveryNonStringJsonRootAsPrettyJsonWhilePreservingStringsRaw` | 六支 `Assert.Equal` 逐字 ＋ 缺席那一支（占位句 ＋ `Success`）＋ 上游同一句里的 `{ logs: [] }` |
| 2 | 1907 | `RendersDeeplyNestedJsonWithoutRecursionOrQuadraticIndentation` | 四断言逐条：（`Success`）／前缀／`"leaf"`／结尾／`Length < 11_000` |

**第八支（`return null`）在本仓写不出来**，那是 `C332`：`PtcRunResult.Value` 是 `JsonNode?`，
"返回 null"与"没有返回值"是同一个值。判据里留了注释和编号，不假装写过。

**多出来的那一格（`{ logs: [] }`）是上游原文里就有的**：`expect(absent.value).toEqual({ logs: [] })`。
它不是顺手抄的：这条断言把 `C332` 的边界钉在**协议**上——成功值里不许出现 `result` 这个键
（写个 `result: null` 上游那条 `toEqual` 也会红），于是"两件事在类型上同形"没有退化成
"在协议上也同形"。本仓落成 `Assert.Equal(["logs"], carried.Keys)` ＋ `Assert.Empty(...)`。

### 三、为了让 5,000 层跑得动，改的不是渲染器

判据第一版直接崩在 `Stack overflow`——**不是红，是进程死掉、连 `Total:` 汇总行都没有**。
四次失败各是一类：

| 轮 | 现场 | 性质 |
|---|---|---|
| 1 | `JsonNodes.From` 的 `MapFrom` / `ListFrom` 递归 | 栈溢出，宿主消失 |
| 2 | `JsonValues.TrySnapshot` 递归 | 同上 |
| 3 | `A value of type 'System.Int32' cannot be converted to type 'System.Double'` | `C331`（`TryGetValue<T>` 不转换） |
| 4 | `Unable to cast object of type 'System.String' to type 'List<Object>'` | `From`/`To` 把"标量也返回非 null"当成容器去填 |

**渲染器本身一条都没跑到。** `RenderJsonValue` 在 §211 就是显式栈（`Stack<RenderTask>`），
可判据崩在它**上游**：值从 `JsonNode` 换成本仓形状要过 `JsonNodes`，快照要过 `JsonValues`，
这两层是递归的。于是这一片改的是那两层：

- `JsonNodes.From` / `To` —— 各自拆成「造空容器 ＋ `Fill*` 显式栈」；判容器用 `IsContainer(root)`，
  不再用"返回值非 null"（那正是第 4 次事故）；数值另立 `NumberFrom`（`C331`）。
- `JsonValues.TrySnapshot` —— 抽出 `Leaf(object?, out object?)`（标量原样／容器空壳／`JsonNode`
  深克隆／其余 false），主循环用 `Stack<(object Source, object Target)>`。**「一遇不认识的形状就
  整棵作废」的语义不变**：`Leaf` 返回 false 就地 `snapshot = null; return false`。

净改动：`JsonNodes.cs` **+250 / −48**、`JsonValues.cs` **+68 / −23**（`git diff --numstat` 量的），
`RunCodeDefinition.cs` **0**（这一片没收工时就写了"不动 `src`"，收工时那句话只对渲染器成立）。

### 四、变异 5 条：5 红 / 0 绿 / 0 挂住

落点全在 `RunCodeDefinition.cs` 的渲染器上——`Dsh.Ai` 那三处**没有可写的一行变异**（见下）。

| # | 变异 | 结果 |
|---|---|---|
| M1 | 字符串根也走 `JsText.Quote` | 红 4：目标 ＋ `RunCodePresentationTests` 三条（同一个因：内容里的字符串根被加了引号） |
| M2 | 空数组先换行再判空（`"]"` → `"\n]"`） | 红 1：目标 |
| M3 | 缩进四格（`JsonIndent = "    "`） | 红 2：目标 ＋ 深嵌套（它的前缀钉了 `[\n  [\n    [`） |
| M4 | 不压平（`MaxJsonIndentChars = 10_000`） | 红 1：深嵌套 |
| M5 | 容器里的字符串值不加引号 | 红 2：目标 ＋ 深嵌套（`Contains("\"leaf\"")`） |

目标是 **2 条判据名**，被打红的**不同判据名 4 个**（多出的两条属同一个因，不是新覆盖）。

**M5 第一轮 `--check` 报「命中 0 次」**：片段里 `case JsonValueKind.String:` 我抄成 8 格缩进，
真实位置在 **24 格**上（`switch` 里再 `switch` 的第三层）。修法是把片段按源文件的真实缩进重写，
不是去改断言。**「片段命中数不为 1」的第一问是「我抄的是哪一层的缩进」**，不是「这句话不在文件里」。

**这一片没有为 `Dsh.Ai` 那三处写变异，如实记：** 递归版的失败形态是栈溢出（宿主消失），不是变红——
把显式栈改回递归，"变异"的结果是整份跑不完。这与 §192「跑不完要当红看」是同一件事，但它
**没法记成覆盖**，所以进缺口表，不进这张表。

### 五、这一片吃掉的行号（逐行点过）

| 上游行 | 判据原文 | 本仓对上的断言 |
|---|---|---|
| 1884 | `renders every non-string JSON root as pretty JSON while preserving strings raw` | 七支逐字 ＋ `{ logs: [] }`；第八支 `null` 记 `C332` |
| 1907 | `renders deeply nested JSON without recursive traversal or quadratic indentation` | 四断言逐条（前缀那一条**同时**钉住了两格缩进） |

桥组计数：45 条里已吃 **38 条**（§218 的 22 ＋ §219 的 3 ＋ §220 的 5 ＋ §221 的 6 ＋ 本片 2）
⇒ 剩 **7 条**：

| # | 上游行 | 缺什么 | 归哪一片 |
|---|---|---|---|
| 1 | 1141 | 背压的**正面**：日志写不动时程序照样拿得到值 | 日志接缝片 |
| 2–3 | 1343 ／ 1754 | 非无损 JSON 的四种形状 | 记"形状钉子"，不排片（`C322`） |
| 4–5 | 1446 ／ 1479 | 嵌套 `post-execute` 移除图像后**不该**延迟；运行失败后上下文**仍要**保留 | 图像／上下文片 |
| 6 | 1610 | 缺运行时是**结构化 isError**，不是崩溃 | 一条即可 |
| 7 | 1786 | 比结构化克隆调用栈更深的参数树 | 参数边界片 |

外加本片自己挖的两处：

| 洞 | 说明 |
|---|---|
| `Dsh.Ai` 的三处迭代**没有变异可打** | 递归版的失败形态是宿主消失，不是变红；改回去只会让整份跑不完。判据（1907）确实守着它，但"守"这件事在本片只能靠**崩溃现场**证明，不能靠红/绿记账 |
| `return null` 那一支没有判据 | `PtcRunResult.Value` 是 `JsonNode?`，两种事同形（`C332`）。要补得先改运行时契约：全仓 **48** 处 `new PtcRunResult(` 要跟，Python／JS 适配器都要能表达「缺席」 |

### 六、这一片的实测

- **判据**：`Dsh.Tools.Tests` **333 → 335**（新文件 `RunCodeRenderTests.cs` **134 行**含注释，
  2 个方法 / 2 次执行）。
- **`src`**：`Dsh.Ai/JsonNodes.cs` **+250 / −48**、`Dsh.Ai/JsonValues.cs` **+68 / −23**
  （`git diff --numstat` 量的）；**`Dsh.Tools` 一行没改**——渲染器本来就是显式栈。这一片动的是
  `Dsh.Ai`，不是 `Dsh.Tools`。
- **变异**：5 条 **5 红 / 0 绿 / 0 挂住**；目标 2 条判据名，被打红的**不同判据名 4 个**
  （M1 顺带打红 §221 的三条，同一个因）。M5 第一轮 `--check` 报命中 0 次（缩进抄错一层），
  按源文件真实缩进重写片段后即红。
- **重跑过一次**：第一轮跑完后又给 1884 那条补了上游原有的 `{ logs: [] }` 两格断言；判据变严后
  **整轮重跑**，结论不变（5 红 / 0 绿 / 0 挂住）——"比原来更严"这句话也要跑过才算数。
- **整份第 90 次**：**45 个测试工程 / 5,614 通过 / 5 跳过 / 0 失败**（总计 5,619）。47 个 exe 里
  **40 格**当场给汇总行（**4,955 通过 / 3 跳过**），**五格**撞 120 秒上限（`Boot.AppBoot` /
  `Boot.Host` / `Cordis` / `Llm` / `Loader`——**每轮换人**；`AppBoot` 是**第一次**进这张名单，
  第 85–89 次那四格都没有它），走 `degrade_retry.py` 逐类重试补回 **399 / 31 / 55 / 96 / 78**
  （相加 **659**）⇒ `4,955 ＋ 659 =` **5,614**，逐格等于基线（`compare_baseline_196.py` 只报
  `Dsh.Tools.Tests` 一行：333 → 335）。另一条路同数：`5,612 − 333 ＋ 335 =` **5,614**。
- **构建**：`dotnet build Dsh.slnx --no-incremental` **0 警告 0 错误（5 分 39 秒，全量）**；
  同一棵树上增量 **2 分 20 秒**，收尾改完两行注释后再增量一次 **55 秒**——三个数都记，
  免得下一个人拿增量时间去对全量的账。
  `grep -c '<Project' Dsh.slnx` = **91** = `src` **42** ＋ `test` **49** ✓（没开新工程）。
- **差异号**：**+3**（`C330` 两处换向都不许走调用栈 ／ `C331` `TryGetValue<T>` 不转换 ／
  `C332` `JsonNode?` 分不出缺席与 null，**gap**）；账本 **363 → 366**。

### 七、教训

- **递归的失败形态是宿主消失，不是变红。** 两次 `Stack overflow` 都是"跑着跑着什么都没有了"：
  没有 `[FAIL]`、没有 `Total:`、没有 PID 可杀。**看到"跑一半什么都没有"的第一问是"是不是栈溢出"**，
  而它与"挂住"是两回事——挂住是等（CPU 时间≈0，`taskkill` 有对象），栈溢出是没了（只留一行
  `Stack overflow.`，进程已退）。
- **端到端判据会把锅甩给最远的那一层。** 渲染器是迭代的，却一条都没跑到；崩在它上游的两层。
  判据红了先问「**这条路径上还有谁**」，而不是「我改的那一处对不对」——后者会让人在渲染器里
  找一个根本不存在的递归。
- **上游那一句里顺带的断言也要抄。** `{ logs: [] }` 看似只是"值是空的"，实际挡的是
  「缺席被写成 `result: null`」——它是 `C332` 在**协议**上的护栏，正好补上类型里表达不了的那一半。
- **写不出来的断言要写成「写不出来 ＋ 登号 ＋ 注释指向号」。** 第八支（`null` 根）不是漏了，
  是本仓的类型装不下这件事；把它写成"能写的近似"（比如判 `null` 渲染成占位句）会把这个洞
  永久埋掉——那正好是 `C332` 想防的事。
- **判据里的字面量要留着上游的来路。** `11_000` 我没有取整成 10,000：它是"没压平就红"的哨兵，
  而压平是从第 5 层就开始的（`(depth+1)*2 > 10`），改个整十数会让这个上界看起来像随手写的。

## §223 B3.9h 缺口片：缺运行时是结构化失败，不是崩溃（判据 2 例、变异 4 条 4 红、无新差异号）

上游 1610 只有一句：`executing run_code under a missing runtime is a structured isError, not a crash`。
它判的不是"有没有做这件事"，而是**这件事失败时的形状**：一次配置错误必须落成
`ToolExecutionResult.Failure`（模型读到 `Error: …`），而不是让 `InvalidOperationException`
从 `execute` 里穿出去。

### 一、两处"缺运行时"，两条不同的路

| 上游 | 走哪条路 | 本仓判据 | 状态 |
|---|---|---|---|
| 443／448 | **读提示词**：`assemble()` 抛 | `RunCodeWireTests` 两条（§210／§211 已落） | 有 |
| 1610 | **执行**：`runCode(...)` 结算成 `isError` | `RunCodeRuntimeAbsenceTests`（本片） | 缺 → 补 |

两条判的是**同一个字符串的两面**：装配那条看"抛出来的异常消息"，执行那条看"物化之后的失败内容"。
它们不是重复——把异常在 `execute` 里接住并物化成 `Failure` 之后，装配那条照样绿；反过来也一样。
只要少一条，`run_code` 在缺运行时的部署上就有一种失败形态没人看过。

### 二、判据（`Dsh.Tools.Tests` 335 → 337）

新文件 `test/Dsh.Tools.Tests/RunCodeRuntimeAbsenceTests.cs`（**2 个方法 / 2 次执行**）。

| # | 上游 | 判据 | 观察面 |
|---|---|---|---|
| 1 | 1610 | `FailsStructurallyInsteadOfCrashingWhenNoRuntimeIsMounted` | `Failure`（异常没穿透）＋ **整句**消息（两种修法都在）＋ 内容带 `Error: ` 信封 ＋ `Info` 为 `null` |
| 2 | 自有（正对照） | `RunsTheSameProgramOnceARuntimeIsMounted` | 装上运行时之后同一个程序走通（`Success`），且失败文案不再出现 |

**上游只判 `toContain('requires a PTC runtime')`，本仓判整句。** 那句话同时给出两种修法
（装一个 provider，或把模式改回 native）；子串断言在"只剩一种修法"时照样绿——M1 就是这个变异。

**第四格（`Info` 为 `null`）是自有的。** 上游的 `error` 上没有这一层；本仓的失败带可路由身份
（`ToolErrorInfo`），而一次配置错误**不该**被模型当成 harness 错误去按 `code` 分流——两者的
纠错动作完全不同。M4 打的就是这一格。

**正对照为什么必须有。** 第 1 条只判"失败 ＋ 文案"，一个把整条 `run_code` 路径写坏的实现同样
产出失败；正对照要求同一条路在正常运行时装上运行时能走完，失败文案里也不再出现那句话。

### 三、变异 4 条：4 红 / 0 绿 / 0 挂住

| # | 变异 | 结果 |
|---|---|---|
| M1 | 缺失文案只剩一种修法（`or set tools mode to "native"` 删掉） | 红 2：目标 ＋ `RejectsEveryAssemblyWhenANonNativeModeHasNoRuntime`（同一句的另一处判据，**同一个因**） |
| M2 | 失败内容去掉 `Error: ` 信封 | 红 1：目标（范围内只两个类；§221 的 1703 也判 `Error: ` 前缀，同一个因，未在范围内跑） |
| M3 | 运行时检查挪出 `execute`（没有运行时时直接 NRE） | 红 1：目标（结论仍是失败，但文案对不上——**这一格的牙齿在"哪句话"上**） |
| M4 | 普通异常也发一个可路由身份 | 红 1：目标（第 ④ 格） |

目标是 **1 条判据名**，四条全部打中它；M1 顺带打红另一处（同因）。

⚠️ **M2 的落点比这张表看到的多。** 范围只有两个类，而 `Error: ` 信封被 §216／§221 的判据
（`ConvertsAFailedRunIntoTheStructuredFailureText`、`KeepsCanonicalFailureContentDurable` 等）
逐字判过；把它们加进来会一起红。本片不为"看起来红得多"而跑整工程——桥判据一红，整份就跑不完。

### 四、吃掉的这一条（缺口表 7 → 6）

| 上游行 | 判据原文 | 本仓对上的断言 |
|---|---|---|
| 1610 | `executing run_code under a missing runtime is a structured isError, not a crash` | 整句消息 ＋ `Failure` ＋ `Error: ` 信封 ＋ `Info == null`，另加正对照 |

桥组计数：45 条里已吃 **39 条**（§218 22 ＋ §219 3 ＋ §220 5 ＋ §221 6 ＋ §222 2 ＋ 本片 1）
⇒ 剩 **6 条**：

| # | 上游行 | 缺什么 | 归哪一片 |
|---|---|---|---|
| 1 | 1141 | 背压的**正面**：日志写不动时程序照样拿得到值 | 日志接缝片 |
| 2–3 | 1343 ／ 1754 | 非无损 JSON 的四种形状 | 记"形状钉子"，不排片（`C322`） |
| 4–5 | 1446 ／ 1479 | 嵌套 `post-execute` 移除图像后**不该**延迟；运行失败后上下文**仍要**保留 | 图像／上下文片 |
| 6 | 1786 | 比结构化克隆调用栈更深的参数树 | 参数边界片 |

### 五、这一片的实测

- **判据**：`Dsh.Tools.Tests` **335 → 337**（新文件 `RunCodeRuntimeAbsenceTests.cs` **114 行**含注释，
  2 个方法 / 2 次执行，其中 1 条是自有正对照）。
- **`src`**：**0 改动**。行为早在 §210 的 `RequirePtcRuntime` 里就对了，缺的只是**执行**那条路上的判据。
  这是 §219／§220／§222 之后第四片"零 `src`"。
- **变异**：4 条 **4 红 / 0 绿 / 0 挂住**；目标是 **1 条判据名**，四条全部打中它，M1 顺带打红装配那条
  （同一个因）。**整轮在最终判据上跑过两遍**：第一轮之后给夹具的插件激活加了有界等待
  （`Within`，超时变红），加完重跑，结论不变。
- **整份第 91 次**：**45 个测试工程 / 5,616 通过 / 5 跳过 / 0 失败**（总计 5,621）。47 个 exe 里
  **41 格**当场给汇总行（**5,074 通过 / 5 跳过**），**四格**撞 120 秒上限（`Boot.Host` / `Llm` /
  `Loader` / **`Tools`**）走 `degrade_retry.py` 逐类重试补回 **31 / 96 / 78 / 337**（相加 **542**）⇒
  `5,074 ＋ 542 =` **5,616**，逐格等于基线（`compare_baseline_196.py` 只报 `Dsh.Tools.Tests` 一行：
  335 → 337）。另一条路同数：`5,614 − 335 ＋ 337 =` **5,616**。
  ⚠️ **`Tools` 是第一次进这张名单**：单跑三次都是 **337 / 4–7 秒**，逐类降级也逐位等于 337
  （24 个类相加）。按 §213 的口径记**竞态**，不当成"这一片让它变慢"；同轮 `Boot.Host` 与第 90 次
  一模一样地又挂了一次（**每轮换人**这条观察本身也在换）。
  ⚠️ 这一格的数据是在加有界等待**之前**量的——判据数与断言都没变，但把这件事记在这里，
  免得下一个人以为"加了 `Within` 之后跑过一次整份"。
- **构建**：`dotnet build Dsh.slnx` **0 警告 0 错误（3 分 05 秒）**；`grep -c '<Project' Dsh.slnx` = **91**
  = `src` **42** ＋ `test` **49** ✓（这一片没开新工程，测试工程加一个文件）。
- **差异号**：**+0**。这一片补的是"上游有、本仓已有行为但没有判据"的那一格，不是语言差异。

### 六、教训

- **"装配"与"执行"是两条路，同一个字符串要判两次。** 443／448 判的是 `assemble()` 抛不抛，
  1610 判的是调用被结算成什么。前者绿了不说明后者绿：接住异常的地方在 `execute` 外面，
  两边隔着整条管线。**判断据覆盖时先问"这条规则在几个时刻被观察到"**。
- **上游的子串断言在"一句话给两种修法"时牙齿不够。** `toContain('requires a PTC runtime')`
  在把"改回 native"那半删掉之后照样绿，而那半正是照提示去修配置的人要读的。
- **只判"失败"的判据会被"任何失败"满足。** 正对照不是形式主义：没有它，把整条路径写坏
  （M3 的 NRE 就是）同样给出一条失败，第 1 条会一直绿。
- **同一条规则的两个观察面各自要有自己的变异。** M1 同时打红装配与执行两条，是"同一个因、
  两个落点"的标准形态；如果只有装配那条红、执行那条绿，说明执行那条判的不是这句话。

## §224 B3.9h 缺口片：深度不是判据——5,000 层参数派发与落盘（判据 7 例、变异 5 条 5 红、差异 +2）

上游 1786 只有一句话：`dispatches and durably logs binding arguments deeper than the structured-clone
call stack`。它造一棵 5,000 层、每层只有一个元素的数组，从程序侧交给 `tools.deep_args`，然后判三件事。

### 一、上游那条判据在判什么

| 观察面 | 上游断言 |
|---|---|
| 工具**看得见** | 走到底层数 `observedDepth == 5_000`、叶子 `'leaf'`（证明不是截断到某一层） |
| 程序**拿得回** | `result.value` 是 `{ logs: [], result: 5000 }` |
| 日志**记得下** | 会话里那条 `tool/ptc-dispatch` 的 `arguments.nested` 同样 5,000 层、同叶子 |

第三个断言才是重心。JS 的 `structuredClone` 在深层树上爆的是栈，于是"派发得出去"与"记得下来"会
**分开坏**——前者靠一次深拷贝，后者靠另一次；判据只要少写第三个，把日志那一路写成截断也照样绿。

### 二、本仓的对等风险不是栈，是四道 64

| 层 | 上游实现 | 本仓修前 | 本片 |
|---|---|---|---|
| append 期快照 `JsonSerializable.Copy` | `walkJsonValue`：显式任务栈、**无上限** | 递归 ＋ `MaxDepth = 64` | **改显式栈、删上限** |
| 落盘转换 `ClrJson.Convert` | 同上 | 递归 ＋ `MaxDepth = 64` | **改显式栈、删上限** |
| 渲染 `SessionJsonText.Render` | `JSON.stringify` | 已是显式栈（注释：深度是输入） | 不动 |
| 解析 `SessionJsonText.ReadDocument` | `JSON.parse` | 已是显式栈 | 不动 |
| 深比较 `SessionJsonValue.DeepEquals` | `deepEqualJson` 递归 | 递归 | 不动（与上游同形） |
| 深比较 `JsonlGeneration.SameValue` | 同上 | 递归 ＋ 64 层判**不一致** | 不动（`C334`） |
| 出站渲染 `ContainerJson` | 同上 | 递归 ＋ `MaxDepth = 64` | 不动（`C333`） |

**这四道 64 里只有两道在被判的那条路上。** `run_code` 的派发路径走 append 快照（事件入日志）
与落盘转换（写 JSONL），另外两道一个在 provider 请求侧、一个在校验侧。修掉前两道之后，
同一棵 5,000 层的树在会话侧全程通得过——而**出站**那一层仍会拒它，这条不对称登记在 `C333`。

**两处的形状不同，才需要两套写法。** 快照的目的地是可变的 `Dictionary`／`List`：父容器造出来
就能挂上去、孩子到了往里写（先造父）；落盘的目的地是不可变的 `SessionJsonObject`／
`SessionJsonArray`：只能等孩子全部到齐再造父容器（后造父，帧栈 ＋ 完成值）。前者与
`JsonNodes.From` 同形，后者与 `SessionJsonText.ReadDocument` 同形。

**两处都保留了"离开时摘祖先"这一步。** 它守的不是环，而是**DAG**：同一棵子树出现在两个位置
是合法的 JSON，只有自引用才该拒。少这一步，所有**深树**判据一条都不会红（它们都只有一个引用），
红的是"同一棵子树出现两次"那条——`M2`／`M5` 各打一边。

### 三、判据（7 例，净 **+6**；另**删掉**一条本仓自造的）

| # | 出处 | 落点 | 观察面 |
|---|---|---|---|
| 1 | 1786 | `Dsh.Tools.Tests/RunCodeDeepArgumentsTests` | 三面齐全：工具走到底 5,000 层、`{ logs: [], result: 5000 }`、日志那份逐层对得上 |
| 2 | 自有 | `Dsh.Session.Tests/SessionEventSnapshotTests.ATreeDeeperThanTheOldDepthLimitIsAppendedAndDetached` | 5,000 层 `meta` 进得了日志，且**脱钩**（append 完改叶子那一层，日志仍是原值） |
| 3 | 自有 | `…TheLoggedTreeKeepsTheCallersKeyOrder` | 非字母序的三个键，进日志后仍是那个序 |
| 4 | 自有 | `…TheSameSubtreeAppearingTwiceIsNotACycle` | 两个引用各成一份（JSON 往返不保身份），都不是环 |
| 5 | 自有 | `Dsh.Session.Json.Tests/ClrJsonTests.DeeplyNestedTreesAreConvertedWithoutADepthLimit` | 5,000 层转换到底（逐层走 `Get("n")` 数到 5,000） |
| 6 | 自有 | `…DeeplyNestedTreesSurviveTheTextRoundTrip` | 渲染 ＋ 解析两段各自也走到底 |
| 7 | 自有 | `…SharedSubtreesAreConvertedRatherThanTreatedAsCycles` | 与"环要拒"配成一对 |
| — | **删** | `…DepthLimitIsEnforced` | 它判的是**反的**（70 层断言抛）——把自己发明的 64 层上限当成了规则 |

**第 2／5／6 条各管一件事。** 第 2 条判"进日志 ＋ 脱钩"，第 5 条判"转换"，第 6 条判"写出文本再
读回来"——三段是三个独立实现（`Copy`／`ClrJson`／`SessionJsonText`），任何一段退回递归都会分头坏。

**`Within` 是本片加进夹具的。** 上游那条判据在本仓有一个"挂住"形态：`append` 抛在驱动道里，
`PendingDispatch.Outcome` 永远不会落定，于是裸 `await` 不是变红、是整份没有汇总行（`M1` 的实测
形态）。加了一条 `Within<T>` 重载（10 秒有界、超时抛）之后，同一个变异变成一条 `[FAIL]`。

### 四、变异 5 条：5 红 / 0 绿 / 0 挂住

| # | 变异 | 结果 |
|---|---|---|
| M1 | 快照层把深度上限装回来（`pending.Count > 64` ⇒ false） | 红 2：第 2 条 ＋ 第 1 条（同一个因、两个落点） |
| M2 | 快照层不再维护祖先集合（共享子树被判成环） | 红 1：第 4 条 |
| M3 | 快照层的字典孩子改成正序入栈（键序反过来） | 红 1：第 3 条 |
| M4 | 落盘转换把深度上限装回来（`frames.Count > 64` ⇒ 抛） | 红 2：第 5、6 条（同一处闸门的两个观察面） |
| M5 | 落盘转换装配完不退出祖先集合 | 红 1：第 7 条 |

目标是 **5 条判据名**，五条各打中自己那条；M1／M4 各多打一条**同因**——不是"覆盖更多"。

⚠️ **M3 是这一轮唯一"看起来该绿"的变异。** 正序入栈之后列表元素顺序一点不变（按下标写），
只有字典的插入序反了；如果第 3 条判的是"两棵树逐值相等"，它会绿。它挑的是**非字母序＋键序**，
而且断言就写在 `Keys` 上，所以红。

### 五、吃掉的这一条（缺口表 6 → 5）

| 上游行 | 判据原文 | 本仓对上的断言 |
|---|---|---|
| 1786 | `dispatches and durably logs binding arguments deeper than the structured-clone call stack` | 5,000 层：工具走到底 ＋ `{ logs: [], result: 5000 }` ＋ 日志那份逐层对得上 |

桥组计数：45 条里已吃 **40 条**（§218 22 ＋ §219 3 ＋ §220 5 ＋ §221 6 ＋ §222 2 ＋ §223 1 ＋ 本片 1）
⇒ 剩 **5 条**：

| # | 上游行 | 缺什么 | 归哪一片 |
|---|---|---|---|
| 1 | 1141 | 背压的**正面**：日志写不动时程序照样拿得到值 | 日志接缝片（下一片） |
| 2–3 | 1343 ／ 1754 | 非无损 JSON 的四种形状 | 记"形状钉子"，不排片（`C322`） |
| 4–5 | 1446 ／ 1479 | 嵌套 `post-execute` 移除图像后**不该**延迟；运行失败后上下文**仍要**保留 | 图像／上下文片 |

### 六、这一片的实测

- **判据**：三个工程同动——`Dsh.Tools.Tests` **337 → 338**（新文件 `RunCodeDeepArgumentsTests.cs`）、
  `Dsh.Session.Tests` **312 → 315**、`Dsh.Session.Json.Tests` **189 → 191**（新增 3 条、删 1 条）。
  净 **+6**，实写 **7** 条新判据。
- **`src`**：**3 个文件**。`Dsh.Session/JsonSerializable.cs` **+156/−88**（`Copy` 重写成显式栈 ＋
  删 `MaxDepth`）、`Dsh.Session.Json/ClrJson.cs` **+230/−111**（`Convert` 重写成"帧栈 ＋ 完成值"）、
  `Dsh.Session.Persistence.Jsonl/JsonlGeneration.cs` **+9/−5**（只改注释：那个 64 的理由随着写入侧
  取消上限而失效，改写成"守的是这次递归比较自己的栈"）。**这是 B3.9h 里第一次同时动
  `Dsh.Session` 与 `Dsh.Session.Json`。**
- **变异**：5 条 **5 红 / 0 绿 / 0 挂住**；目标 **5 条判据名**。
- **整份第 92 次**：**45 个测试工程 / 5,622 通过 / 5 跳过 / 0 失败**（总计 5,627）。47 个 exe 里
  **41 格**当场给汇总行（5,400 总计），**四格**撞 120 秒上限（`Boot.Host` / `Llm` / `Loader` /
  **`Scope`**——`Scope` 第一次进这张名单；`Boot.Host` 这次连 240 秒都不给数）走 `degrade_retry.py`
  逐类重试补回 **31 / 96 / 78 / 22**（相加 **227**）⇒ `5,400 ＋ 227 =` **5,627**，逐格等于基线
  （`compare_baseline_196.py` 只报三行，就是上面那三格）。另一条路同数：`5,616 ＋ 6 =` **5,622**。
- **构建**：`dotnet build Dsh.slnx` **0 警告 0 错误（3 分 38 秒）**；`grep -c '<Project' Dsh.slnx` = **91**
  = `src` **42** ＋ `test` **49** ✓（没开新工程）。
- **差异号**：**+2**，两条都是 `gap`——`C333`（出站请求那条渲染路仍停在 64 层：同一个值能派发、
  能落盘，却写不进 provider 请求）、`C334`（校验期的深比较在 64 层判"不一致"，而上游没有上限）。

### 七、教训

- **一个上限的"理由"会过期，而且过期之后它自己不会响。** `ClrJson` 那句注释写的是"与上游
  `walkJsonValue` 一样用显式上限"——上游**根本没有**上限，那句是自己发明的；而
  `JsonlGeneration` 的 64 是**照着它**推出来的("写入侧拒得更深，所以这里也停在同一上限")。
  取消第一个之后，第二句立刻变成假话：**改一个上限，要把引用它的理由一起改**。
- **递归的失败有两种罚法，都不会给出好看的红。** 一种是拒（5,000 层的合法参数被拒，文案还说
  "不是 JSON 可序列化的值"——按这句话查不出原因）；另一种是**挂**（`append` 抛在驱动道里，
  `Outcome` 永不落定）。前者要靠"深树判据"，后者要靠**有界等待**：没有 `Within`，`M1` 的形态是
  TIMEOUT、不计覆盖，而这一片的核心规则就少一条证据。
- **"改完之后别处还挡着"要先数一遍。** 同族四道 64，只有两道在被判的路上；拆掉这两道之后，
  另外两道的不对称才第一次可见（`C333`／`C334`）。**判据钉的是行为，钉不到"还剩几道闸门"**——
  这一格只能靠读代码数出来，所以它写进了本节的第二节那张表。
- **删掉上限之前先证明"环还拒得住"。** 显式栈把深度与栈解耦，唯一还需要结构保证的是
  **终止性**：环必须被祖先集合拒掉，而**DAG**（同一子树两处引用）必须放行。这两件事在实现里
  只差"离开时摘祖先"一步，所以两个落点各配了一条判据（第 4／7 条）。
- **本仓自己写的判据也会是错的。** `DepthLimitIsEnforced` 判了 70 层要抛，看起来很"守规矩"，
  实际上是把一个**发明**当成了规则。上游没有这条；判据的来源只能是上游，不能是"当前实现的行为"。
## §225 B3.9h 缺口片：背压的正面——值照常到手，后面的子调用起不来（判据 4 例、变异 7 条 7 红、差异 +2）

上游 1141 的标题就是判据：`bounds pending log writes without withholding settled values from the
program`。它把 `maxParallelSubCalls` 压到 1，再让日志瀑布的第 1、2 次调用各等一个 `Promise`，
于是同一件事有了**两个可观察时刻**——"程序拿到值"必须已经发生，"日志写下去"必须还没发生。

### 一、上游那条判据在判什么

| 观察面 | 上游断言 |
|---|---|
| 值**照常到手** | `await echo({value:'one'})` / `'two'` 都是 `echo:one` / `echo:two`——两条日志还堵着 |
| 日志**已经开工** | `logs == 2`，且会话里 `tool/ptc-dispatch` **一条都没有** |
| 第三次**起不来** | 再发一次 `echo`，一轮微任务之后 `calls` 仍是 `[{one},{two}]`；放开第一条日志 ⇒ 它才到 |
| 收尾 | `run_code` 成功，`tool/ptc-dispatch` 共 **3** 条 |

### 二、两个方向，坏的与好的

这条判据容易被读成"测试背压有没有生效"，其实它同时钉住了**两个方向**：

- **坏的形态**是"日志写不动把程序也卡住"。那样 PTC 相对多轮工具调用就没有好处了——程序每发一次
  子调用都要等一条记录落盘。这一条由 ①（值照常到手）与 `M4`（把等待挪到 `Settle` 之前）钉住。
- **好的形态**是"值照常到手，但**后面的子调用起不来**"。上限不是"同时只能一个子调用"，而是
  **待写日志的条数**：每条 settle 记录都攥着一整条结论，池子上限因此也是"滞留结果"的上限。

桥里的落点只有五行（`PtcRunBridge.CommitAsync`）：

```csharp
Settle(result, parts);                                  // 先给值（不挡程序）

while (bridge._logWork.Count > bridge._maxParallel)      // 再记账：超过上限就在**有序道**里等
{
    await Task.WhenAny(bridge._logWork).ConfigureAwait(false);
}
```

`M4` 把这两行调个头，就退化成坏形态；`M1`／`M3`／`M5` 分别动边界、动"等一条还是等全部"、
动"上限从哪来"。

### 三、这一片先撞上的不是背压，是两处"赌"

**①`await Task.Yield()` 在 C# 里推不动那条链（`C335`）。** 上游用 `await Promise.resolve()`
当同步点：JS 是单线程，一轮微任务正好把"程序发起子调用 → 入队 → 分类 → 开工 → 工具体跑起来 →
监听器跑过"推完。本仓这条链要过驱动道的若干次线程池调度，`Task.Yield()` 只让出**一次**。
实测两种坏法都出现过：正向断言随机红（`Expected: 3, Actual: 2`），反向断言随机绿（看起来像
"被背压拦住了"，其实只是还没轮到）。处置写进 `RunCodeHarness` 的 remarks：

| 断言方向 | 工具 | 为什么 |
|---|---|---|
| "某条**该**开工" | `WaitForEchoCalls` / `WaitForFlag`（有界轮询，超时即失败） | 时钟论证不可靠 |
| "某条**不许**开工" | `Quietly()`（200 ms 安静窗口） | 等一个不会发生的事件无从等起 |
| 窗口**够不够长** | 变异 `M2`（删掉背压循环 ⇒ 这条判据在同一个窗口里变红） | 窗口长度由变异证明，不由秒表声明 |

**②`echoCalls` 是并发写的。** 工具体跑在驱动道的线程池线程上，并列派发时有两三条同时写；
`List<T>.Add` 不持锁会丢一条，而丢的那条**看起来正好是"被背压拦住了"**——一个假绿。夹具里
`Add` 加了锁，读侧改成"等一个确定时刻再读"。

**③顺着①查下去，查出一个真缺陷（`C336`）。** 那条 `Expected: 3, Actual: 2` 一直红在末行的
事件计数上，20 次里 1 次。一次性探针（两个线程用 `ManualResetEventSlim` 集齐才一起 append）
**第一轮就复现**：

```
InvalidOperationException: session event seq 0 is not contiguous; expected 1
```

两条 `append` 都读到 `_log.Count == 0`、都算成 `seq 0`；后到的那条被 `ValidateNext` 拒掉，
而调用方那一层（`PtcRunBridge.DrainAsync`）**只记日志不传话** ⇒ 日志里静默少一条记录。
快照侧同病：`_eventsSnapshot ??= _log.ToArray()` 与它的失效写在两处，长度与数组分开读会撕裂成
"长度说 3、内容只有 2"。**上游永远遇不到**（单线程 ⇒ 序号读改写天然原子），本仓从 `run_code`
把耐久记录交给线程池那天起就带着它。修法：`Session` 加一把可重入的 `Lock _gate`，罩住
`AppendCore`（序号 ＋ 校验 ＋ 提交 ＋ 观察者）与 `SnapshotEvents`；重入**写**仍由
`PublicationEntry()` 那句 "cannot reenter while another append is being published" 拒掉
（两处既有判据钉着那句文案）。

### 四、判据（4 例）

| # | 出处 | 落点 | 观察面 |
|---|---|---|---|
| 1 | 1141 | `Dsh.Tools.Tests/RunCodeBackpressureTests.BoundsPendingLogWritesWithoutWithholdingSettledValuesFromTheProgram` | 四格全：值到手／两次日志已开工且零事件／第三次不许开工／开闸后到手 ＋ 末行 3 条事件 |
| 2 | 自有正对照 | `…DispatchesTheThirdCallWhenThePendingLogBoundAllowsIt` | 上限放回 10：两条日志都还堵着时第三条**必须**开工 |
| 3 | 自有 | `Dsh.Session.Tests/SessionConcurrencyTests.TwoAppendsArrivingTogetherBothLandInTheLog` | 两条同时到达都进日志、序号 0／1、两条都在（50 轮） |
| 4 | 自有 | `…ASnapshotTakenDuringAnAppendNeverDisagreesWithItself` | 追加进行中并发读快照：`Count` 不小于它自己读到的 `Seq` |

**第 2 条为什么必须有。** 上游的 `maxParallelSubCalls: 1` 是写死的，它只证明"上限 1 时拦住"。
而"拦住"也可能是**整个实现是串行的**——那种实现同样能让第 1 条的 ③ 绿，但让 PTC 的并发白给。
第 2 条把上限放开，要求第三条在两条日志都还堵着的时候就开工：**边界是待写日志的条数**。

**第 3／4 条为什么算进这一片。** 它们是第 1 条红出来的东西：不修就得把第 1 条的末行改成"至少 2 条"
（那等于把一条真缺陷写成通过）。判据修前**两条都红**（`Expected: 2, Actual: 1` /
`Expected: -1, Actual: 0`），修后都绿——这是本片最贵的产出。

### 五、变异 7 条：7 红 / 0 绿 / 0 挂住

每条变异跑**两个方法**（目标 ＋ 对照），逐次断言 `Total == 1`：目标必须红，对照必须 GREEN
（用 `-class` 跑就分不清红的是哪一条，§216 的坑）。

| # | 变异 | 目标 | 对照 |
|---|---|---|---|
| M1 | 边界差一（`>` ⇒ `>=`）：待写到上限即卡死提交道 | 红 | 绿 |
| M2 | 删掉背压循环（滞留在写 I/O 无界增长） | 红 | 绿 |
| M3 | `WhenAny` ⇒ `WhenAll`（开一扇门不够） | 红 | 绿 |
| M4 | 把等待挪到 `Settle` **之前**（日志把程序卡住） | 红 | 绿 |
| M5 | 上限写死成 1（配置不再决定边界） | 红（第 2 条） | 绿 |
| M6 | 去掉追加侧闸门 | 红（第 3 条） | **红**（同一个因） |
| M7 | 去掉快照侧闸门 | 红（第 4 条） | 绿 |

⚠️ **M6 的对照也红，不是连带噪音，是同一个因。** 两把锁护的是同一份状态（`_log` ＋ 两个缓存）：
去掉追加侧那把之后，单线程的写仍会和持锁的读者撕裂 ⇒ 第 4 条照样红。所以 M6 的"对照绿"这一格
**写不出来**，如实记成"同一个因的两个落点"。

⚠️ **两种红都要能出现。** M1／M3／M4 的形态是**程序永久等待**（背压卡在有序道里，`Outcome` 永不
落定），靠第 1 条里的 `RunCodeHarness.Within`（10 秒有界）变成一条 `[FAIL]`；M2／M5 是常规断言红。
没有那个有界等待，M1／M3／M4 会是 `TIMEOUT`——**不计覆盖**。

### 六、吃掉的这一条（缺口表 5 → 4）

| 上游行 | 判据原文 | 本仓对上的断言 |
|---|---|---|
| 1141 | `bounds pending log writes without withholding settled values from the program` | 值照常到手 ＋ 两次日志已开工且零事件 ＋ 第三次不许开工 ＋ 开闸后到手 ＋ 末行 3 条事件 |

桥组计数：45 条里已吃 **41 条**（§218 22 ＋ §219 3 ＋ §220 5 ＋ §221 6 ＋ §222 2 ＋ §223 1 ＋
§224 1 ＋ 本片 1）⇒ 剩 **4 条**：

| # | 上游行 | 缺什么 | 归哪一片 |
|---|---|---|---|
| 1–2 | 1343 ／ 1754 | 非无损 JSON 的四种形状 | 记"形状钉子"，不排片（`C322`） |
| 3–4 | 1446 ／ 1479 | 嵌套 `post-execute` 移除图像后**不该**延迟；运行失败后上下文**仍要**保留 | 图像／上下文片 |

### 七、这一片的实测

- **判据**：两个工程同动——`Dsh.Tools.Tests` **338 → 340**（`RunCodeBackpressureTests.cs` 两条）、
  `Dsh.Session.Tests` **315 → 317**（`SessionConcurrencyTests.cs` 两条）。合计 **+4**。
- **`src`**：**2 个文件**。`Dsh.Session/Session.cs` ＋72/−11（`Lock _gate` ＋ 两处 `lock`，
  其余是 remarks）、`Dsh.Tools` **0 改动**（背压行为早在 §210 就在位，本片只给它上判据）。
  ⚠️ 这一条要写清楚：**本片没有为了判据改桥**，改的是 `Session` 的线程安全。
- **夹具**：`RunCodeHarness.cs` ＋110/−4（`Quietly` / `WaitForFlag` / `WaitForEchoCalls`、
  `MountedAsync` 的 `maxParallelSubCalls`、`echoCalls` 的锁）。
- **变异**：7 条 **7 红 / 0 绿 / 0 挂住**；目标 **4 条判据名**（M1–M4 打第 1 条、M5 打第 2 条、
  M6 打第 3 条、M7 打第 4 条）。
- **压测**：修 `Session` 之前，`RunCodeBackpressureTests` 连跑 20 次红 1 次
  （`Expected: 3, Actual: 2`）；修后连跑 **50 次 0 失败**（20 ＋ 30）。
- **整份第 93 次**：**45 个测试工程 / 5,626 通过 / 5 跳过 / 0 失败**（总计 5,631）。41 格当场给汇总行
  （5,366 通过），四格撞 90 秒上限且当场给的是**残缺数**（`Boot.Host` 3 ／ `Cordis` 48 ／
  `Llm` 63 ／ `Loader` 76）走 `degrade_retry.py` 逐类重试补回 **31 / 55 / 96 / 78**（相加 260，
  逐位等于基线）⇒ `5,366 ＋ 260 =` **5,626**，逐格等于基线（`compare_baseline_196.py` 只报两行）。
  另一条路同数：`5,622 ＋ 2 ＋ 2 =` **5,626**。
- **构建**：`dotnet build Dsh.slnx` **0 警告 0 错误（4 分 31 秒）**；`grep -c '<Project' Dsh.slnx` = **91**
  = `src` **42** ＋ `test` **49** ✓（没开新工程）。
- **差异号**：**+2**，两条都是 `accepted`——`C335`（一轮微任务在 C# 没有等价物：正向换有界轮询、
  反向换安静窗口、窗口长度由变异证明）、`C336`（`Session.Append` 不是线程安全的：并发追加抢同一个
  序号，后来者被静默丢掉）。

### 八、教训

- **"照抄上游的等待方式"是移植里最隐蔽的坑之一。** 上游那句 `await Promise.resolve()` 不是
  "睡一下"，而是一个**语义上的同步点**；C# 里没有对应物，抄过来就变成赌。判据的第一版因此
  **既能假红也能假绿**：正向假红（早得离谱）、反向假绿（看着像拦住，其实没轮到）。
  **反向断言的"没发生"必须由变异背书**，不能由秒表背书。
- **一次偶发的红值得追到底。** 20 次红 1 次的那条，第一反应是"测试有竞态，改判据"；实际是判据
  抓到了一处**核心类型的线程安全缺陷**（`C336`）。探针只花了十分钟，而"把它改成至少 2 条"会让
  这个缺陷在这里再躺几个月。
- **夹具里的共享可变状态同样要上锁。** `echoCalls` 丢一条的效果与"背压拦住"**长得一模一样**——
  假绿的形状往往是"它与我正在判的那件事同名"。
- **"先给值、再记账"这句话要连它的时序一起翻。** 上游把 `resolve(value)` 放在 `logWork.add(...)`
  之前，JS 里"之后"只是同一段同步代码；C# 里 `TrySetResult` 带 `RunContinuationsAsynchronously`
  ⇒ 程序的下一行可以**真的**与"记账"并发。所以"值到手 ⇒ 记账已跑过"在这条路上是假话，
  而本片的第 1 条判据恰好要在两者之间看东西：那里必须**等**，不能假设。
- **闸门可以长在别人的类型里，而报数只看得见自己的红。** `DrainAsync` 那句"只记日志不传话"
  是上游的语义（一条记录写不进去不该让 `run_code` 失败），它没错；错的是**底下那一层不再保证
  记录写得进去**。判据红在上面，缺陷在下面两层——查的时候要先问"这一层能不能自己少一条"。
## §226 B3.9h 缺口片：子调用的上下文走哪条路——该丢的别留，该留的别丢（判据 2 例、变异 4 条 4 红、无新差异号）

B3.9h 最后两条上游用例（1446／1479）判的是**同一条通道的两端**：子调用带回来的"附加内容"
什么时候变成下一次请求的上下文。上游把这两条写得很短，但它们各自钉住一个**方向**——
一条判"被拿掉的图像不许延迟"，一条判"程序失败了，之前带回来的上下文不许丢"。

### 一、上游那两条在判什么

| 上游行 | 场景 | 断言 |
|---|---|---|
| 1446 | 工具返回一张图；`post-execute` 对它给 `block` 或 `accept(content 换成一段文本)`；程序把抛错吞掉 | `result.additionalContexts` **是 undefined** |
| 1479 | 工具 `echo` 成功，`post-execute` 给它一条 `additionalContexts`；随后程序**返回失败** | `isError` 为真，且 `additionalContexts` **恰好一条**：`id` 任意、`role: 'user'`、内容 `'nested context'`、`source: { kind: 'test' }` |

1446 在一条 `it` 里跑**两种决定**（两次执行）。这不是"多测一点"——`block` 与 `replace` 落在
两条不同的分支上：前者把结论换成失败，后者把内容换掉。一个"先延迟、后判决定"的实现，
两种决定各漏一次，**只判一种就会漏一半**。

### 二、本仓的落点，以及它为什么本来就对

图像那条出口在桥里（`PtcRunBridge.CommitAsync`）：

```csharp
var parts = Parts(result);                    // result 是**决定之后**的结论
if (!parts.IsError && parts.Content.Any(static block => block is ImageBlock))
{
    bridge._outer.DeferContext(bridge.ImageContext(subCallId, parts.Content));
}
```

`block` 之后 `parts.Content` 是纠错文本、`replace` 之后是替换文本——那道判断**天然看不到图**。
不需要额外的 `!parts.IsError`（它对本片这两条是冗余的，见 M1 的说明）。

保留那条在管线里（`ToolRuntime.DispatchExecutionAsync`）：

```csharp
var withContexts = run.DeferredContexts.Count == 0
    ? normalized
    : MarkCanonical(run, ToolOutcomes.WithContexts(normalized, MergeContexts(run.DeferredContexts, …)));
```

它**不看结论是成功还是失败**——`run.DeferredContexts` 是桥在派发期间攒的，与 `normalized` 的
成败无关。于是"程序失败之后上下文还在"是这条合并的**副产品**，不是专门写的分支。

⇒ 这一片 **`src` 0 改动**（§219／§220／§223 之后第四片零 `src`）。两条判据一次就绿，
而这正是它需要被变异审一遍的理由。

### 三、判据（2 例）

| # | 出处 | 落点 | 观察面 |
|---|---|---|---|
| 1 | 1446 | `Dsh.Tools.Tests/RunCodeContextTests.DoesNotDeferImagesRemovedByANestedPostExecuteDecision` | `block` 与 `replace` 各一遍：`AdditionalContexts` 必须是 `null` |
| 2 | 1479 | `…KeepsSubCallContextsWhenTheRunFailsAfterTheNestedDispatch` | 失败结论上**恰好一条**消息：`id` 非空、`role == user`、内容逐字、来源 `kind == test` |

**第 2 条判的是"同一个对象流到了结论上"。** 只判"有一条上下文"挡不住"重建一条新的"——
所以四格都判了：`id` 非空（重建的实现往往拿不到原 id）、`role`、内容、来源。

### 四、变异 4 条：4 红

| # | 变异 | 目标 | 对照 |
|---|---|---|---|
| M1 | 图像判断的条件恒真（`Content.Count >= 0`，等于删掉那道内容判断） | 红（第 1 条） | **红**（第 2 条，同一个因） |
| M2 | 用**决定之前**那份内容判断（`parked.Result`） | 红（第 1 条，只红 `replace` 那一支） | 绿 |
| M3 | 失败就不合并延迟上下文 | 红（第 2 条） | 绿 |
| M4 | 只并结论自己那份（丢掉 `run.DeferredContexts`） | 红（第 2 条） | 绿 |

**M1 的对照为什么也是红的。** 条件恒真 ⇒ **每一条**子调用都延迟一条图像上下文，而第 2 条要的是
"恰好一条" ⇒ 它多出一条。这是同一个因的两个观察面，不是连带噪音——**如实记，不硬凑"对照全绿"**。

**M2 只红 `replace` 那一支。** `block` 之后 `parts.IsError` 为真，`parked.Result` 那份内容虽然带图
也进不去；`replace` 之后内容换掉了、`parked.Result` 仍然带图 ⇒ 漏。**两支各由一条变异覆盖**，
这与上游"一条 `it` 两种决定"的形状正好对上。

⚠️ **M4 第一版是哑变异。** 我写的是 `ToolOutcomes.ContextsOf(normalized) ?? []`，看着像"只留结论自己
那份"，实际上那只是给 `MergeContexts` 的**第二个实参**加了个兜底——第一个实参 `run.DeferredContexts`
还在，语义一点没变，跑出来 GREEN。真删要删掉整个第一个实参。**"看起来像在删"与"真的删掉"差一个
参数位置**；`--check` 只查片段唯一性，这类错它看不见，只有绿的变异能暴露它。

### 五、吃掉的这一条（缺口表 4 → 2）

| 上游行 | 判据原文 | 本仓对上的断言 |
|---|---|---|
| 1446 | `does not defer images removed by a nested post-execute decision` | 两种决定下 `AdditionalContexts` 都是 `null` |
| 1479 | `keeps sub-call contexts when run_code fails after the nested dispatch` | 失败结论上恰好一条用户消息（四格全判） |

桥组计数：45 条里已吃 **43 条**（§218 22 ＋ §219 3 ＋ §220 5 ＋ §221 6 ＋ §222 2 ＋ §223 1 ＋
§224 1 ＋ §225 1 ＋ 本片 2）⇒ 剩 **2 条**：1343 ／ 1754（非无损 JSON 的四种形状，记"形状钉子"、
不排片，`C322`）。**h 那本账到此只剩这一格。**

### 六、这一片的实测

- **判据**：只动一格——`Dsh.Tools.Tests` **340 → 342**（新文件 `RunCodeContextTests.cs`，2 条）。
- **`src`**：**0 改动**。两条判据一次就绿，这一片的产出是"上游最后两条有了牙齿"。
- **变异**：4 条 **4 红 / 0 绿 / 0 挂住**；目标 **2 条判据名**（M1／M2 打第 1 条、M3／M4 打第 2 条）。
  探针 `porting/scripts/mut_run_code_context.py`（逐条跑目标 ＋ 对照，对照的预期可标"应该也红"）。
- **整份第 94 次**：**45 个测试工程 / 5,628 通过 / 5 跳过 / 0 失败**（总计 5,633）。**三格**撞 90 秒
  上限且当场是残缺数（`Boot.Host` 28 ／ `Cordis` 50 ／ `Llm` 46）走 `degrade_retry.py` 逐类重试补回
  **31 / 55 / 96** ⇒ `5,446 ＋ 182 =` **5,628**，逐格等于基线（`compare_baseline_196.py` 只报一行，
  就是 `Tools` 340 → 342）。另一条路同数：`5,626 ＋ 2 = 5,628`。
- **构建**：`dotnet build Dsh.slnx` **0 警告 0 错误（3 分 11 秒）**；`grep -c '<Project' Dsh.slnx` = **91**
  = `src` **42** ＋ `test` **49** ✓（没开新工程）。
- **差异号**：**不变**（这一片补的是判据，不是语言差异）。

### 七、教训

- **判据一次就绿，才更要问"改动它该红吗"。** 两条判据从写出来到全绿用了十分钟；四条变异花的时间
  比它长，而那才是这一片真正的证据。**"绿"本身不说明任何事**。
- **哑变异不是手滑，是形状没想清。** M4 的那一版看起来在删一组实参，实际只给第二个实参加了兜底。
  写变异时先默念一遍**参数位置**：`Merge(a, b)` 里删 `a` 与给 `b` 加兜底，源码上只差几个字符，
  语义上一个天一个地。`--check` 查不出这个，**只有"它居然绿了"能查出来**。
- **"该丢"与"该留"要成对判。** 它们走同一条通道，但漏的方式相反：一个漏在"决定之后还看旧内容"，
  一个漏在"失败就重建结论"。只判一头，另一头的实现错误会一直躺着——上游把这两条写在相邻的
  两个 `it` 里，不是随意的。
- **一个判断读哪一份数据是契约。** 图像那道判断读的是**决定之后**的 `parts`，而不是
  `parked.Result`（决定之前）。这一格在代码里只差一个变量名，在行为上差一整条上游用例
  （M2 就是把它换回去）。
- **"上游最后一条"往往是"最没有新东西"的那条。** 这一片没有新差异号、没有 `src` 改动，收获全是
  判据与两条变异的形状——**收尾片的产出形态就是这样**，不要因为"没改代码"就以为白跑。

## §227 竞态片：`C320` 的真相是「陈旧指针」——空转只是它的一半（判据 5 例、变异 6 条 6 红、差异 +2）

`C320` 在账上躺了五片，写法一直是"三跳死等、CPU≈0"。这一片把现场重新读了一遍，结论**推翻了**：
挂住的形态是**同步空转**，根因是**一个已经完成的任务被写回了指针**。而修的时候又露出第二层——
同一根陈旧指针还能让"该发生的迁移一次都不发生"，且**不报错**。所以这一片有**两轮**：第一轮
把空转变成"能返回"，第二轮把"能返回"变成"做对了"。

### 一、旧诊断错在哪

| 旧说法 | 实测 |
|---|---|
| "CPU 时间接近 0"（90 秒里 `user 0.108s`） | 另一次复现（整份 `Dsh.Boot.Host.Tests` 停在 `Starting:`）**6 秒里烧掉 9.7 秒 CPU** ⇒ 是空转，不是死等 |
| "`RestartAsync` 三跳，`UnloadAsync` 的收尾永远看不到 INACTIVE" | `dumpasync --stats` 只列出 `AwaitAsync`／`RestartAsync`／`DisposeAsync` **各一个**，**没有任何进行中的 `UnloadAsync`／`ReloadAsync`** |
| 转储"停在 `AwaitAsync` 的 while 循环里"（这条对） | 根 fiber 的 `State=Loading`、`Inertia` 指向一个 `ReloadAsync` 状态机盒子，且 `m_result` **已经落了** |

三条合起来是一句话：**指针指着一个早就跑完的迁移**，于是 `while (Inertia is { } w) await w`
每一轮 `await` 都同步返回，循环在原地把 CPU 烧光、进度永远为零 ⇒ 整份没有汇总行。

### 二、机理

```csharp
Inertia = ReloadAsync();   // 外层：赋值
// ReloadAsync 内部第一句：await Task.Yield();
```

`await Task.Yield()` 只把**方法体**推迟到线程池，**不保证方法体晚于赋值**。池子里有闲置线程时，
方法体整段跑完（收尾把 `Inertia` 清成 null），赋值随后又把那个**已完成**的任务写回指针。
JS 那边不会有这个形状：`async` 函数体至少推迟一个微任务，赋值与迁移体天然有序。

内存追踪（`DSH_FIBER_TRACE`，环形缓冲 ＋ 命中才落盘）抓到的确切交错：

```
unload-tail   （写指针 Inertia = ReloadAsync()）
reload-tail   （迁移体收尾，Inertia = null）
await uid=0 … done=True
```

⚠️ **临时追踪一开就把竞态压住了**。第一版是"每步写文件"，跑了三次都没复现；改成内存环形缓冲、
只在命中窗口时落盘，第一跑就抓到。**观察手段本身会改变被观察的时序。**

### 三、第一轮：把空转变成"能返回"——然后整份连跑红了两次

第一轮的修法是纯防御：两个等待循环在 `await` 之后调 `ClearSettledInertia(waiting)`
（"指针还指着刚等完的那一次就清掉"）。5 条新判据全绿、`Boot.Host` 从"5 次 5 挂"变成 **5/5 绿**。
然后按纪律量抖动率：同一台机器、同一份 exe、12 次连跑 ⇒ **8 绿 / 2 红 / 2 挂**，
而 pristine 是 **10 绿 / 0 红 / 2 挂**。

两次红都是同一条**既有**上游判据：

```
Dsh.Cordis.Tests.ServiceReadinessTests.Plugin_WhenProvidedValueIsReplaced_ShouldReloadWithTheNewValue
    Expected: ["S1", "S2"]     Actual: ["S1"]
```

**新判据全绿 ＋ 既有判据变红**，读法只有一个：修好的是"停下来"，坏掉的是"停下来之后做了什么"。
`RestartAsync` 的实现是 `SetEpoch(Inactive)` → `Refresh()` → `await AwaitAsync()`，而
`SetEpoch` 的早退条件是"已有迁移在跑就让它接管"。指针陈旧时：

1. `SetEpoch(Inactive)` 看见 `Inertia` 非空 ⇒ 早退，**卸载没开始**；
2. `Refresh()` 再 `SetEpoch(新 epoch)`，还是非空 ⇒ 早退，**加载也没开始**；
3. `AwaitAsync` 等的那个任务早就完成了 ⇒ 第一轮的清理把它清掉、循环退出 ⇒ **重启成功返回**。

于是"重启"变成空操作：插件体一次都没重跑，`seen` 只有 `["S1"]`。**这比原来的挂死更坏**——
挂死会有人来查；空操作不报错，只是行为悄悄少了半截。

### 四、第二轮：把"有没有迁移在飞"这件事抽出来

```csharp
public Task? Inertia { get; internal set; }          // 原始指针（可能是陈旧的）
public Task? PendingMigration =>                     // 语义版：已完成的不算在飞
    Inertia is { IsCompleted: true } ? null : Inertia;
```

三处"在飞？"的判断全部改读 `PendingMigration`：`SetEpoch` 的早退、`TeardownAsync` 的显式卸载前置、
以及 `Dsh.Scope` 的 `QuiesceAsync`（那里有一模一样的 `while (fiber.Inertia is { } inertia) await inertia`，
同一个死循环风险，`Scope` 里那处是**被这一片顺手发现的第二个宿主**）。

⚠️ **两个等待循环反而必须读裸指针**（`while (Inertia is { } waiting)`）。第一版把它们也改成
`PendingMigration`，结果 `DisposingAPendingFiberThatAlreadyOwnsEffects…` 立刻红在 `Assert.Null(fiber.Inertia)`：
读语义版意味着"指针陈旧时循环根本不进" ⇒ **那件"清掉陈旧指针"的事永远没人做**，而判据要的正是
"销毁完成后指针必须是 null"。**同一个概念，两个消费者要的相反：判断要不要干活要语义版，
收干现场要裸指针。**

`IsCompleted` 在这里是合法的：三处判断都在 `await` **之前**；放进等待循环的"等完之后"那一侧就恒真了
（第一片的 M3 实测过一个死的 `IsCompleted`）。

### 五、判据 5 例（`test/Dsh.Cordis.Tests/FiberDisposalTests.cs`）

| # | 场景 | 观察面 |
|---|---|---|
| 1 | 根 fiber（`Runtime` 为空）销毁 **400 轮** | 每轮 `Inertia` 必须为 `null` |
| 2 | 子 fiber（挂插件 → `AwaitAsync` → 销毁）**400 轮** | 同上 |
| 3 | PENDING 且已持有 effect 的 fiber 销毁 **400 轮** | 每轮先判 `Pending`；销毁后 effect 真跑过 ＋ 指针空 |
| 4 | **伪造陈旧指针**后 `RestartAsync` | 插件体必须再跑一次（`["S1","S1"]`）＋ 指针空 |
| 5 | **伪造陈旧指针** ＋ PENDING 已持有 effect，销毁 | effect 必须被卸掉 ＋ 指针空 |

三条循环判据都写成 `await Task.Run(...).WaitAsync(Bound)`（`Bound = 5s`）。

⚠️ **不加 `Task.Run` 连测试都跑不出来**：空转是**同步**的，`DisposeAsync` 在调用线程上就转起来了，
第一次试验把整个进程卡在 `Starting:`。第 4／5 条同理——**回归之后 `RestartAsync` 会在循环里同步空转，
连 `Task` 都返回不出来**，`.WaitAsync` 没有可以包住的东西。

⚠️ **第 4／5 条为什么伪造而不是靠连跑撞。** 真实窗口单次概率约百分之一二：靠 400 轮去撞它，
是抽签不是判据（第一轮实测整份 12 次才红 2 次）。指针是可写的内部成员，把"竞争之后的状态"直接摆出来，
判据就变成**确定性的**——**它判的不是"竞争会发生"，是"竞争发生之后契约仍然成立"**。这也正是两条变异
（M5／M6）能稳定变红的原因。

⚠️ **第 1 条第一版只在最后判一次 `Inertia`**，M4 因此在它上面 GREEN。收严成**逐轮**断言之后才红——
400 轮的用处不是"多跑几遍"，而是把"偶尔留下一个陈旧指针"变成**必然被看见**。

### 六、变异 6 条：6 红（`porting/scripts/mut_fiber_migration.py`）

| # | 变异 | 目标 | 对照 |
|---|---|---|---|
| M1 | 删 `AwaitAsync` 循环的清理 | 红（2，子 fiber） | 绿（3） |
| M2 | 删 `TeardownAsync` 循环的清理 | 红（3，PENDING） | 绿（1） |
| M3 | 清完指针**不再等**（删 `await waiting`） | 红（3：effect 没卸完） | 绿（1） |
| M4 | `while` → `if`（够不着第二跳） | 红（1，根 fiber） | 绿（2） |
| M5 | `SetEpoch` 早退改回裸指针 | 红（4：重启变空操作） | 绿（5） |
| M6 | `TeardownAsync` 卸载前置改回裸指针 | 红（5：effect 永远没人卸） | 绿（1） |

**M2／M3 打中的是上游写了注释、本仓零判据的那一格**：`TeardownAsync` 的 PENDING 分支——已加载的
子 fiber 由 `SetEpoch(INACTIVE)` 自己驱动卸载，根本不走那段代码，所以 M2 第一版打在**已加载**子 fiber
上是 GREEN。

**M3 的第一版也是绿的**：把 `ClearSettledInertia(waiting)` 挪到 `await` 之前（清掉再等同一个任务）
语义没变 ⇒ 哑变异。改成"清掉后不再等"才红。**"看起来像在删"与"真的删掉"在这一族里已经骗了我们两次**
（§226 的 M4 是给第二个实参加了兜底）。

### 七、三条"改顺序"的路，都试过，都更差

直觉修法是让赋值不可能晚于迁移体（`BeginMigration(body, state)`：指针先就位、状态再写、迁移体最后跑）。
问题在于**这一族的抖动率本身就是判据的一部分**：

| 版本 | 12 次连跑（或实际跑到的次数） |
|---|---|
| pristine（未改） | **10 绿 / 0 红 / 2 挂** |
| A：指针先就位 ＋ 异步续延 | 5 次里 **2 红**（`State` 落后一步） |
| B：A ＋ 内联续延 | **10 绿 / 1 红 / 1 挂** |
| C：指针 → 状态 → 迁移体 三步顺序 | 9 次 **3 绿 / 2 红 / 4 挂**（中途终止） |
| 第一轮（只清指针） | **8 绿 / 2 红 / 2 挂** |
| 第二轮（清指针 ＋ `PendingMigration`） | **10 绿 / 1 红 / 1 挂**（那一次红是 `C337`：`Fiber_WhenPluginBodyThrows…` 期望 `Failed` 拿到 `Unloading` —— 本片没碰 `State`，已单独立账） |

A 版还踩出一个**真回归**：`Fiber_WhenPluginBodyThrows_ShouldEndInFailedStateAndSurfaceTheError` 拿到
`Unloading`、根 fiber 拿到 `Loading` —— 那正是 `C337` 记的那件事（收尾算出的 `Failed` 被外层那句
`State = Unloading` 盖回去）。**改顺序会把一个已存在的竞态放大成常态。**

### 八、实测

- **判据**：`Dsh.Cordis.Tests` **55 → 60**（＋5，新文件 `FiberDisposalTests.cs`）。
- **`src`**：**两个文件** —— `Dsh.Cordis/Fiber.cs`（`PendingMigration` ＋ 两处判断 ＋ 两处清理）、
  `Dsh.Scope/Scope.cs`（`QuiesceAsync` 读 `PendingMigration`）。`Dsh.Scope` 这一处是**顺手发现的第二个宿主**。
- **变异**：6 条 **6 红 / 0 绿 / 0 挂住**，每条对照判别性绿。
- **抖动率**：见上表末行，判据是**不比 pristine 差**。
- **`Boot.Host`**：整份从"5 次 5 挂"变成 **5/5 绿（31/31）**。
- **整份**：**第 95 次整份**：45 个测试工程 / **5,633 通过 / 5 跳过 / 0 失败**（总计 **5,638**）。
  这一轮**没有一格撞上限**（`Boot.Host` 0 秒 31、`Cordis` 1 秒 60、`Llm` 0 秒 96、`Loader` 0 秒 78），
  45 格全是当场汇总行；两格当场是 `Failed: 1`（`AgentLoop` **179**、`Tools` **342**，条数都对），
  单独重跑分别回到 **179/0**（连跑 3 次）与 **342/0**（改动前/后各连跑 10 次全绿）⇒ 按 §213 记**偶发红**，
  不入基线、也不归因本片（那两条判据与 Cordis 无关：一条是 around 包装器在监听器里取消，
  一条在 `AgentLoop` 里）。**只动一格**：`Dsh.Cordis.Tests` 55 → **60**（本片 **+5**），其余 **44 格逐位一致**。
  逐行相加 `5,631 ＋ 2 =` **5,633**。构建 `dotnet build Dsh.slnx` **0 警告 0 错误（2 分 06 秒）**，
  `grep -c '<Project' Dsh.slnx` = **91** = `src` **42** ＋ `test` **49** ✓（没开新工程）。
- **差异号**：**370 → 371**。`C320` 改 `accepted`（诊断重写 ＋ 修法与判据全部换掉）；新建 `C337`
  （`State` 被外层盖回中途态，gap，单独立片）。

### 九、教训

- **"新判据全绿"不是修好了的证据，整份连跑的红率才是。** 第一轮的 5 条判据全绿、`Boot.Host` 从全挂
  变成全绿，而整份 12 次里红了 2 次——红的那条还是**既有的上游判据**。要是收工在这里，账本上会写着
  "修好"，实际是把一个可见的挂死换成了一个不可见的空操作。
- **把挂死换成静默空操作，是负向修复。** 挂死会有人查；`RestartAsync` 什么都不做却正常返回，
  只有"期望两条、实际一条"的断言能看见它，而那条断言是别人五年前写的。
- **同一个概念有几个消费者，就要改几处。** "有没有迁移在飞"被三处问（等待循环、`SetEpoch`、
  `TeardownAsync`），第一轮只改了等待循环那一处，于是"停下来了，但没干活"。
- **同一处，两个消费者要的可以相反。** 判断"要不要干活"要语义版（已完成的算没有），
  收干现场要裸指针（清指针这件事只能由循环做）。实测反例：把循环也改成语义版，PENDING 那条立刻红。
- **判据可以是"摆出现场"，不必"等出竞争"。** 伪造一次陈旧指针，就把一个百分之一二的抽签变成确定性判据；
  它判的是契约在那种状态下仍然成立，这也正是变异能稳定打中它的原因。
- **顺手发现的第二个宿主也要修。** `Dsh.Scope.QuiesceAsync` 里那行 `while (fiber.Inertia is { } inertia)`
  与 `AwaitAsync` 是同一个形状——它不在这片的目标里，但它就是同一个缺陷的第二个入口。

## §228 竞态片：终态被外层盖回中途态（`C337` 收口）（判据 1 例、变异 3 条 3 红、外加一条自己会挂的判据）

`C337` 是 §227 修 `C320` 时掉出来的第二块：迁移**跑完了**，`State` 却还写着 `Loading`／`Unloading`。
症状是既有判据随机红——`Fiber_WhenPluginBodyThrows_ShouldEndInFailedStateAndSurfaceTheError`
期望 `Failed` 拿到 `Unloading`。它当时被单独立账，理由写得很清楚：**先量抖动率，再改顺序**。
这一片就是量完之后的修，顺带逮住了"整份挂住"家族里的第一条**自家判据**。

### 一、窗口在哪

`UpdateState` 的形状是"先算、后写"：

```csharp
State = callback() ?? ComputeState();   // callback 里 Inertia = ReloadAsync()
```

`callback()` 里 `Inertia = ReloadAsync()` 一返回，迁移体已经在线程池上了；`State = Loading`
要等 `callback()` 返回之后才落。中间那段是**几条指令**，但只要池子里有闲置线程，迁移体就能整段
跑完（收尾算出 `Active`／`Failed` 写下去），外层的 `Loading` 随后把它盖回去 ⇒ 终态丢失、不报错。

四个起点是同一个形状：`SetEpoch`、`ReloadAsync` 的收尾、`UnloadAsync` 的收尾、
`TeardownAsync` 的显式卸载。

### 二、修法：闸门，而不是"再 yield 一次"

```csharp
private void BeginMigration(FiberState midState, Func<Task, Task> body)
{
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    Inertia = body(gate.Task);   // 体停在 await gate 上，一行都还没跑
    try
    {
        SetState(midState);      // 中途态落地
    }
    finally
    {
        gate.SetResult();        // 闸门**无条件**放行
    }
}
```

顺序是死的：**起体（停在闸门上）→ 写指针 → 写中途态 → 放行**。于是

- "迁移体的任何一次写"都排在"外层的两次写"之后 ⇒ `C337` 从源头消失；
- 指针不可能指向一个已经跑完的任务 ⇒ `C320` 的陈旧指针**运行期不再生成**，
  §227 那套 `ClearSettledInertia`／`PendingMigration` 退化成纯防御（判据仍伪造它，仍然有效）。

`ReloadAsync`／`UnloadAsync` 的形参从"没有"变成 `Task gate`，首句 `await Task.Yield()` 换成
`await gate`；`ReloadAsync` 在 `await` **之前**拍快照那两句保持原位。`RunContinuationsAsynchronously`
是必须的：没有它，`SetResult` 会**在本方法的栈上**把迁移体接着跑下去——那等于没放闸，还多一层重入。
`finally` 也是必须的：`SetState` 会跑 `internal/status` 的观察者与依赖者通知，任何一处抛异常都不能
把迁移体永远关在门外（否则 fiber 卡在 `Loading` 且没人能动它）。

顺带把状态写入收敛成一个入口 `SetState(FiberState)`（广播、通知依赖者都在里面），原来的
`UpdateState(Func<FiberState?>)` 删掉——**状态只有一个写入点**这件事本身就是要修的契约。

### 三、判据 1 例（`FiberStateOrderTests`）

400 轮，每轮"挂一个 `Effect.None` 的插件 → `AwaitAsync`"，用一条 `internal/status` 观察者
和插件体往同一个日志里写，断言 **`status:Loading` 的位置早于 `body`**。

判的是**日志里的先后**，不是最终状态：上游那条（期望 `Failed`）只在撞上时才红，而顺序判据钉的是
"中途态先于插件体"这个**因果**——它才是这次修复真正建立的东西。

⚠️ **第一版判据自己红了一次，原因是夹具**：`List<string> log` 被状态观察者（可能来自别的线程）
并发写，判据这边 `IndexOf`／枚举 ⇒ `Collection was modified`。修法是**加锁 ＋ 拍快照再断**。
本仓第二次踩这个坑（§225 的 `echoCalls` 是第一次）——**夹具里的共享可变状态会造出与被测缺陷
长得一模一样的红**，这次是"自己的判据把自己的判据打红"。

### 四、变异 3 条：3 红（`porting/scripts/mut_fiber_state.py`）

| # | 变异 | 目标 | 对照 |
|---|---|---|---|
| M1 | 去掉闸门（`body(Task.CompletedTask)` ⇒ 体当场整段跑完） | 红（顺序判据） | **也红**（`Fiber_WhenStateChanges_ShouldEmitInternalStatusWithThePreviousState`，同一个因） |
| M2 | 放行早于写中途态（真正的竞争形状） | 红（顺序判据） | 绿 |
| M3 | 不写中途态 | 红（上面那条 `internal/status` 判据） | **也红**（顺序判据里 `status:Loading` 不存在） |

M1 与 M3 的对照红都是**同一个因**，如实记、不凑"对照全绿"：M1 把"中途态晚于插件体"变成**必然**
（体同步跑完），于是连"曾经出现过 Loading"都没有；M3 干脆不写中途态。两条都是"这张网破了个大洞"。

**M2 是唯一一条不保证确定性的变异**——它复现的是竞争本身，不是竞争之后的状态。实测**红了**，
400 轮里撞上了：**这一族的判据靠轮数买确定性是可行的，但前提是每一轮都断言**，不是最后断言一次。

### 五、抖动率（这一片的判据就是这个数）——顺带逮住"整份挂住"的一条自家判据

同一台机器、同一份 exe、每次 24 连跑，红只认判据名：

| 版本 | 24 次连跑 |
|---|---|
| §227 版（修前基线） | **18 绿 / 5 红 / 1 挂**（红的就是 `Fiber_WhenPluginBodyThrows…`，即 `C337`） |
| §228（闸门），`ReflectSnapshotTests` 未动 | **21 绿 / 0 红 / 3 挂** |
| §228 ＋ 写侧上界 ＋ 先等"开写" | **24 绿 / 0 红 / 0 挂** |

中间那行看着像"修好一个、挂多两个"，于是把挂住的那一轮抓了托管转储（`dotnet-dump collect`）：

```
OS Thread Id: 0xf448
  Dsh.Cordis.Tests.ReflectSnapshotTests+<EnumeratingWhileOtherFibersRegisterDoesNotThrow>d__1.MoveNext()
```

**是判据自己挂的**，不是闸门：那条判据让**写侧无限注册**、读侧每轮拷一份整表 ⇒ 表长到几十万之后
2000 轮 × 整表拷贝变成 **O(n²)**，机器一忙写侧就跑在前面，整份挂住、连汇总行都没有。
对照臂同样挂（1/24），所以它与本片无关——但**它一直在给"挂住家族"贡献名单**，而账本五片以来
一直把那格记成"环境噪声"。修法是给写侧一个上限（`index < 20_000`）：判的是"并发注册时遍历不炸"，
与"注册多少条"无关。

⚠️ **上限本身还不够，第一版只加上限反而多了一种红。** 50,000 那一版跑出过一次末尾
`Assert.True(Count > 0)` 红：线程池排得慢时写侧**一次都还没执行**，读侧 2000 轮（几十毫秒）就跑完、
`stop` 已置上 ⇒ 表是空的、并发根本没发生。所以第二版加的不是数，是**前提**：读侧开跑之前先有界
（5 秒）等"写侧真的开写"，等不到就 `Assert.Fail` 说清"这条判据的前提没有成立"。**"并发判据"要先
证明并发发生了**——否则它红的时候说的是线程池，绿的时候什么也没说。

⚠️ **这条判据的形态值得记一笔**：它当年为了"制造并发"把写侧写成 `while (!stop)`，而读侧的代价随
写侧增长——**判据的运行时是写侧吞吐的函数**。这类判据不会稳定地红，只会**偶发地挂**，而"挂"
在报数纪律里最贵（无汇总行）。

### 六、实测

- **判据**：`Dsh.Cordis.Tests` **60 → 61**（＋1，新文件 `FiberStateOrderTests.cs`）；另**改了一条既有判据**
  （`ReflectSnapshotTests` 的写侧上界，见上）——这条改动没有增删判据，只让它别再挂住整份。
- **`src`**：`Dsh.Cordis/Fiber.cs` 一个文件——`BeginMigration` ＋ `SetState`（唯一写入点）＋
  两个迁移体改成"等闸门"＋ 四个起点收敛到一个入口，`UpdateState` 删除。
- **变异**：3 条 **3 红 / 0 绿 / 0 挂住**（M1／M3 的对照也是红，同一个因）。
- **抖动率**：见上表第三行（24 绿 / 0 红 / 0 挂）。
- **整份**：**第 96 次整份** —— 45 个测试工程 / **5,634 通过 / 5 跳过 / 0 失败**（总计 **5,639**）。
  只动一格：`Dsh.Cordis.Tests` 60 → **61**（本片 **+1**），其余 **44 格逐位一致**；
  逐行相加 `5,633 ＋ 1 =` 5,634。**这一轮之后又连跑 16 次整份**（6 ＋ 10）全部 `5,634 / 5 / 0`、
  无一格红、无一格挂（新的连跑脚本 `E:/tmp/run_full.py`：与 `run_tests_exe_196.py`
  同口径，只是给红格**另存原始输出**）。
- **构建**：`dotnet build Dsh.slnx` **0 警告 0 错误（1 分 43 秒）**；
  `grep -c '<Project' Dsh.slnx` = **91** = `src` **42** ＋ `test` **49** ✓（这一片没开新工程）。
- ⚠️ **第 96 次那一轮 `Dsh.Boot.AppBoot.Tests` 当场 `Failed: 1`**（`Total: 401` 不变，所以是
  "一条通过变红"而不是"少一条"）。之后 **15 次单工程连跑 ＋ 16 次整份连跑全绿**，判据名**没抓到**
  ——报数脚本只往 TSV 里写汇总行，原始输出被下一个工程覆盖 ⇒ 按 §213 记**偶发红**、
  不入基线、不归因本片（那 31 次里它再没红过）；顺手给 `run_tests_exe_196.py` 补上了
  "红格另存原始输出"，**下不为例靠脚本，不靠记性**。
- **差异号**：**不变（371）**。`C337` 从 `gap` 改 `accepted`；这一片没有引入新的语言差异——
  它是 §227 那条差异（C# 的 async 方法体不保证晚于调用方的赋值）的**第三个后果**，
  三个后果现在都有判据：空转（`C320`）、静默跳过（`C320` 第二轮）、状态落后（`C337`）。

### 七、教训

- **"再 yield 一次"治不了这个病。** `Task.Yield()` 保证的是"让出一次调度"，不是"我一定晚于你"；
  唯一能建立顺序的是**一个双方都认的同步点**（闸门）。三处 `await Task.Yield()` 的注释从 §218 起
  就写着"不能省"，它保住的只是"不会同步跑完"，保不住"晚于赋值"。
- **修竞态要修在"生成它的那一句"上。** §227 的防御（清陈旧指针、`PendingMigration`）是读取方的补丁；
  这一片把写入方的顺序钉死之后，那两条仍然留着，但不再是唯一的防线。
- **判据的夹具也要按被测代码的标准对待。** 一个裸 `List` 让判据自己红了一次，而它红的样子
  与"缺陷复发"一模一样——**先怀疑夹具，再怀疑修复**。
- **"挂住"要抓转储再归因。** 这一片如果只看红/挂的数，会得到"闸门把挂从 1 抬到 3"的结论，
  而现场说得清清楚楚：挂在另一条判据的无界写侧上。**数会撒谎，栈不会。**
- **`C337` 的账立得对。** 它没在 §227 里顺手改，而是写了"先量抖动率再改顺序"；这一量才发现
  基线是 5/24，而"看起来更对"的三种改法当年分别是 2/5、1/12、4/9。**在噪声里改顺序，等于赌。**
- **报数脚本丢掉的不是数字，是判据名。** 第 96 次整份里 `AppBoot` 那一格 `Failed: 1`，
  之后 31 次连跑（15 次单工程 ＋ 16 次整份）全绿——**偶发红当场没留下名字，事后就只能记"偶发红"**。
  所以这一片顺手改了脚本：红格另存原始输出。**"每次都记全"这种要求靠不住，靠得住的是让脚本
  没有别的选择。**

## §229 B3.9i 首批：`presentAs` 的第一批判据——按作用域换呈现（判据 9 例、变异 9 条 9 红、`C304` 两处缺口收口）

`presentAs` 是 §203 落的，落的时候明写"**删掉不红**"：那时它只有登记语义、没有消费者。
§210／§211 那两批 wire 判据全走**部署默认**（`mode` 配置字段），一条都没走"某个代理自己声明"
这条入口。于是"按作用域换呈现"这件事，从移植到现在**第一次被测**。

### 一、缺口不是"没判据"，是"那条分支直接抛"

`PresentAs` 里原本有这样一段：

```csharp
if (mode != ToolPresentationMode.Native)
{
    throw new NotSupportedException(
        $"tools.presentAs({mode}): the PTC presentation transport is not ported yet (C304)");
}
```

理由写在注释里：非 native 还要挂 SDK 与折叠两段提示词，而它们读 `ctx.ptcRuntime`，而 PTC 传输整体
不在那一片。§210／§211 之后传输有了，这段就该拆——`C304` 的缺口表第 ② 条记的正是它。

上游 `presentAs` 的形状是三件事，不是一件：

```ts
layer.mode = mode                          // ① 按作用域声明
if (mode !== 'native') {
  yield ctx.systemPrompt.section(this.collapseSection())   // ② 折叠那段
  yield ctx.systemPrompt.section(this.sdkSection())        // ③ SDK 那段
}
```

而那两段分区的**正文**按调用作用域求值（本仓建的时候就是这么写的：`Text = Dynamic(ctx => …)`），
所以"部署已是 ptc 时再注册一份"不会分岔——上游注释原话也是这个意思（*shadows the global registration
with an identical body, which costs nothing*）。

### 二、修法：三样一起登记、三样一起拆

```csharp
var restoreMode = Layered(layer => { …; layer.Mode = mode; return () => layer.Mode = null; },
                          "tools.presentAs()", caller);
if (mode == ToolPresentationMode.Native) return restoreMode;

var collapse = _prompts.Section(CollapseSection(), caller);
var sdk = _prompts.Section(SdkSection(), caller);

return () => { sdk.Dispose(); collapse.Dispose(); restoreMode(); };   // 后进先出
```

三步顺序本身是契约：**先写 mode，再注册两段**（两段正文读 `ModeFor(scope)`）；撤销时**反过来**拆。
`Native` 只登记 mode，与上游一致（native 下两段全局本来就没有，注册一份空串分区没有意义，
而且"存在但为空"与"不存在"在判据里是两件事——见第 5 条）。

⚠️ **两段分区只在该部署默认不是 native 时全局注册**（构造器那三行）。这个不对称正是第 1／5 条
判据的落点：native 部署下自选 ptc 的代理必须靠 `PresentAs` 自己那两份，而它卸载之后必须
**连分区一起消失**——只清 `layer.mode` 的话，分区还在（正文渲染成空串），那条判据就会红。

### 三、判据 9 例（`test/Dsh.Tools.Tests/PerAgentPresentationTests.cs`）

上游 `describe('per-agent presentation')` 的 9 个 `it` 全部 1:1，每条都**同时**判宣布面与可调面：

| # | 上游行 | 场景 | 观察面 |
|---|---|---|---|
| 1 | 2064 | 部署 native，一个代理自选 ptc | 该代理的提示词只有 `run_code` ＋ SDK 里有 `echo`；直呼 `echo` 得 `UNKNOWN_TOOL` 且**工具体一次没跑**；全局视图仍是 `[echo]`、**没有** `tools:sdk` 分区 |
| 2 | 2089 | 预设的常驻作用域声明一次，代理父接到它 | 沿父链拿到 ptc（`Get` ＋ 装配 ＋ `ExecutionMode == Exclusive` ＋ 直呼被拒）；**并排的兄弟**仍是 native（`Get` 为空、装配 `[echo]`、直呼成功 `echo:loner`） |
| 3 | 2143 | native 部署 | `run_code` 在**呈现过的**代理那里可解析、在没呈现过的代理与全局视图里都为 `null` |
| 4 | 2160 | 部署 ptc，代理自选 native | 工具表 `[echo]`；`tools:sdk` 分区**存在但正文为空串**（渲染成空才让退出者的提示词里没有 SDK） |
| 5 | 2173 | 自选 ptc 之后撤销 | 工具表 `[echo]`；`tools:sdk` 与 `tools:ptc-only` 两个分区**都不存在**（不是空串） |
| 6 | 2184 | 同一作用域第二次声明 | 抛 `conflicts with "ptc" already declared`（哪怕同值） |
| 7 | 2192 | 全局声明 | 抛 `requires a scoped context` |
| 8 | 2198 | native 部署下注册 `run_code` | 抛 `is reserved` |
| 9 | 2206 | 部署 native ＋ 没有运行时 ＋ 代理自选 ptc | 该作用域的装配抛 `mode "ptc" requires a PTC runtime`；**同一进程**的全局装配照常出 `[echo]`（正对照） |

第 2 条与第 1 条不是重复：第 1 条走"代理自己声明"，第 2 条走"父接一个声明过的作用域"——
后者才是预设组合（`dsh-agent-tool-presentation`）真正产生的形状，而它多出一个失效面：
读**部署默认**而不是"本作用域有效模式"的折叠判定，会在这一条上宣布 `[run_code]` 却照样执行
那次 native 调用。上游那条判据的第 4 个断言（`executionMode == exclusive` ＋ 直呼被拒）就是为它写的。

### 四、变异 9 条：9 红（`porting/scripts/mut_per_agent.py`）

| # | 变异 | 目标 | 对照 |
|---|---|---|---|
| M1 | 非 native 不再注册两段分区 | 1（没有 SDK） | 绿（3） |
| M2 | 撤销时只还原 mode、不拆分区 | 5（分区还在） | 绿（4） |
| M3 | 折叠判定改读**部署默认** | 1（旁路） | 绿（4） |
| M4 | `view()` 无条件追加传输 | 3（native 派发表里也有 `run_code`） | 绿（7） |
| M5 | 第二次声明改成覆盖 | 6 | 绿（5） |
| M6 | 删掉"必须有作用域"的前置 | 7 | 绿（1） |
| M7 | 删掉保留名守卫 | 8 | 绿（1） |
| M8 | SDK 段对 native 也渲染 | 4 | 绿（1） |
| M9 | `ModeFor` 忽略作用域链 | 2（父链整体失效） | 绿（6） |

⚠️ **M4 与 M9 的第一版对照都是 `LetsAnAgentOptOutOfAPtcModeDeployment`，两条都被波及**——
那个对照自己也走 `assemble`，于是"传输无条件进视图"与"忽略作用域链"都会把它一起打红，
报成 `RED-BUT-COLLATERAL`。**这不是缺陷，是选错了对照**：对照要挑一条**不经过被改那条路**的判据。
换成第 7／6 条（只判抛不抛）之后两条都判别性绿。**"对照绿"本身也是一条判据，它说的不该是"运气好"。**

### 五、实测

- **判据**：`Dsh.Tools.Tests` **342 → 351**（**+9**，新文件 `PerAgentPresentationTests.cs`）。
- **`src`**：`Dsh.Tools/ToolRuntime.cs` 一个文件——`PresentAs` 拆掉 `NotSupportedException`，
  非 native 补上两段分区注册与"三样一起拆"的撤销句柄（＋构建器那三行注释改口径）。
- **变异**：9 条 **9 红 / 0 绿 / 0 挂住 / 0 编译失败**，每条对照判别性绿。
- **整份**：**第 97 次整份重跑** —— 45 个测试工程 / **5,643 通过 / 5 跳过 / 0 失败**（总计 **5,648**）。
  只动一格：`Dsh.Tools.Tests` 342 → **351**，其余 **44 格逐位一致**；逐行相加 `5,634 ＋ 9 =` 5,643。
  45 格全是当场汇总行、没有一格撞上限。
- **构建**：`dotnet build Dsh.slnx` **0 警告 0 错误（2 分 29 秒）**；
  `grep -c '<Project' Dsh.slnx` = **91** = `src` **42** ＋ `test` **49** ✓（没开新工程）。
- **差异号**：**不变（371）**。`C304` 的缺口 ② ③ 记上"§229 收口"——这一片没有引入新的语言差异，
  它补的是"上游有判据、本仓有行为、却没有观察面"的那一类缺口。

### 六、教训

- **"这个 API 有判据吗"要问两遍：谁在生产、谁在读。** `PresentAs` 从 §203 就有实现，
  从 §210 就有消费者在读它写下的 `layer.Mode`——但**写入方那条路**（非 native 抛异常）
  一直没有判据，于是"功能没接完"这件事在账上只表现为一个 `C304` 的括号。
- **非对称的注册点要当判据用。** "两段分区只在部署默认不是 native 时全局注册"这个不对称，
  看起来像实现细节；它恰好让第 1 条（必须由 `PresentAs` 补）与第 5 条（必须由撤销句柄拆）
  成为**两条不同的判据**——**撤销只清一半，红的是第 5 条而不是第 1 条**。
- **对照要挑不经过被改那条路的判据。** 两条 `RED-BUT-COLLATERAL` 都是因为对照自己也走 `assemble`；
  换掉之后同一批变异变成判别性绿。**"对照绿了"只有在它能分辨"改对了"与"改错了"时才算证据。**
- **上游那 9 条本身就在教怎么判作用域。** 每一条都把"宣布面"（`assemble`）与"可调面"（`execute`）
  一起断言，注释里写明了理由：只判提示词的话，"宣布 A、放行 B"的旁路全绿。本片照抄这个形状，
  于是第 1／2 条同时钉住了"别读部署默认"这个最贵的错误。

## §230 B3.9i 收尾：结论怎么渲染、环境归谁回收、装配谁说了算（判据 7 次执行、变异 7 条 7 红、`C338` 收口）

i 段剩的 7 次执行（常驻文件策略 3、状态归属 3、顶层 1）在这一片落完。三组判据互不相干，
共同点是：**它们都不是在要新行为**——`src` 侧对应的三段代码早就写好了，缺的是**观察面**。

### 一、三组各自缺什么

| 组 | 上游 | 本仓这片之前的状态 |
|---|---|---|
| 常驻文件策略 | 2255、2266（`describe('PTC standing file policy and sandbox outcomes')` 的后两条） | 前两条（2230／2243）§216 已落；后两条判的是**结论怎么被渲染**，一条判据也没有 |
| 状态归属 | 2500、2515（`describe('PTC state ownership')`） | `StateOwner` 一路带着（§215 起），**`ReleaseAsync` 一次也没被调过** |
| 顶层装配 | 274（§210 让给 i 段的"顶层 1"） | `Assemble` 的瀑布早就在，没人从**工具侧**看过它 |

### 二、修法 ①：结论渲染 —— 顺手挖出一个"输出校验拒掉自己的成功结论"

上游 2255 那句话的意思很简单：程序**成功**了，也要把沙箱的两句说出来（"这台机器只能部分强制"
＋"只读沙箱真的拒了一次操作"）。前者写丢了，模型会以为自己的写入被完整执行；后者写丢了，
模型会把一次被拒当成程序 bug 反复重试——两条都是"程序成功、结论骗人"。

这段渲染（`Render`）本仓早就有。**判据第一次跑就红**，红的不是渲染，是输出**校验**：

```
Error: tool "run_code" returned invalid output:
  "value.sandbox.mode" must be one of ["workspace-write","danger-full-access"]
```

输出 schema 里 `sandbox.mode` 那一格用了 `EscalationTargets`——那是**升级目标**（两个值，
不含只读，因为只读是地板）。上游 `ptc.ts:363` 那一格是**三个值**
（`['read-only', 'workspace-write', 'danger-full-access']`）。两张表只差一个词，症状是
"最常见的那一档（只读）交上来的成功结论被自己的输出校验拒掉"，而模型收到的是一句 schema 报错。

**为什么它能活到现在。** 输出 schema 的牙齿在 `execute` **返回之后**才咬，而 B3.9 那批判据里的
假运行时都不报沙箱（`Sandbox` 为 `null` ⇒ 这一格根本不出现）。只有"程序成功 ＋ 结论带沙箱"
这一条路会踩到它——所以补它的判据必须走**成功**那条路，而这正是这一组唯一的新东西。

修法是新增一格 `SandboxModeWireValues`（`SandboxModes.All` 的线格式投影），与
`EscalationTargets` 分开，并在两处注释里写清"只差一个字、却是两张不同的表"。

失败程序那一段（2266）本来就是按**实际有的格**拼的（`SandboxText`），这一片只是把它钉住：
两个变体各钉一半——`danger-full-access`／没有 `enforcement`／没有拒绝那一格钉"**缺格不许自己编**"，
`read-only`／`enforcement: full`／有拒绝那一格钉"有的格必须都在"。

### 三、修法 ②：环境回收要过一道接缝（`C338` 收口）

上游 `ptc.ts:711` 在 `runtime.run` 之前挂一句 `agent.ctx.effect(() => () => runtime.release(agent))`：
`stateOwner` 让同一个代理的多次 `run_code` 共用一份活在运行时进程里的环境，而那份环境
**模型看不见、删不掉**，唯一回收点是代理的上下文卸载。

本仓的代理是一个**不可解释的作用域键**（`object`），它身上没有 `ctx`；`Dsh.Tools` 也不引
`Dsh.Agent`（L4 工具不许知道上层组装）。于是新增 `IPtcStateOwnerSeam`——这是同族的第三个接缝
（前两个是 `IAgentSessionSeam`、`IWorkingDirectorySeam`）：

```csharp
internal void RetainEnvironment(object agent, PtcRuntime runtime)
{
    if (_ctx.Get<IPtcStateOwnerSeam>(StateOwnerServiceName, strict: false) is not { } seam) return;
    var retained = _stateOwners.GetValue(agent, static _ => []);
    lock (retained)
    {
        if (retained.Contains(runtime)) return;      // 同一主体同一提供者只登记一次
        seam.Retain(agent, () => runtime.ReleaseAsync(agent));
        _ = retained.Add(runtime);                   // 先登记、再记表
    }
}
```

三条纪律各有判据支撑：① **缺服务时什么都不做**（不抛）——降级成"环境跟进程走"，
也就是本片之前的行为，"没有宿主"与"回收坏了"才分得开；② 去重按"主体 × 提供者"
（`ConditionalWeakTable<object, HashSet<PtcRuntime>>` ＋ `lock`）——一次运行里同一个代理会连着
发起多次 `run_code`，而**回收必须恰好一次**；③ 先登记、再记表——反过来的话，`Retain` 里
同步触发的回收会留下一条已放开的记录，第二次就不再登记。

⚠️ 剩下的那一半仍是缺口：**没有宿主时没人回收**。本仓今天的 `agent` 全在测试里，
真实宿主要等 B3.9j 把代理组装接上。

### 四、判据 7 次执行（三个新文件）

| 文件 | 执行 | 上游 | 判的是什么 |
|---|---|---|---|
| `RunCodeSandboxOutcomeTests.cs` | 1 | 2255 | 成功结论：结构化值三格 ＋ 整句文本（两句之间一个换行、句末一个句点） |
| 〃 | 2 | 2266 | 失败结论：`File sandbox: <mode>` 必在；`enforcement: full` 与 `operation denied` **按有没有那一格**出现（两变体各钉一半） |
| `PtcStateOwnershipTests.cs` | 2 | 2500 | `function-body` 与 `repl` 两格：同一代理两次运行带同一 `stateOwner`；上下文销毁时 `ReleaseAsync` **恰好一次**且参数是那个代理；之后的无代理运行**不带** |
| 〃 | 1 | 2515 | 求值说明来自 provider，与语言、与求值形态都无关（三否定 ＋ 一正对照） |
| `PtcAssemblyAuthorityTests.cs` | 1 | 274 | `prepend: true` 的 `system-prompt/assemble` 监听器能把 `tools:sdk` 与 `run_code` 一并拿掉，且没有一层加回去（先判"没有监听器时两样都在"） |

两个 `programFormat` 都判的理由：两者的差别只在"环境怎么被复用"（REPL 的最后一个表达式是返回值），
而"谁拥有它、什么时候放开"必须两种形态一致——只判一种的话，另一种可以悄悄不走 `stateOwner`。

### 五、变异 7 条：7 红（`porting/scripts/mut_ptc_i_tail.py`）

| # | 变异 | 目标 | 对照 |
|---|---|---|---|
| M1 | 成功渲染丢掉"部分强制"那句 | 2255 那条 | 绿（失败渲染那条） |
| M2 | 输出 schema 的 `sandbox.mode` 退回升级表 | 2255 那条（**就是刚修的那个真缺陷**） | 绿（失败路径不进输出校验） |
| M3 | `SandboxText` 无条件带 `enforcement: full` | 2266 那条（第一变体） | 绿（成功渲染那条） |
| M4 | `RetainEnvironment` 拿到接缝也不登记 | 2500 那条（两格都红） | 绿（2515 那条） |
| M5 | 删掉去重（每次运行都登记一遍） | 2500 那条（回收两次） | 绿（2515 那条） |
| M6 | `Assemble` 忽略瀑布结论（监听器照跑、返回值丢掉） | 顶层那条 | 绿（2255 那条） |
| M7 | 桥里删掉 `runtime.run` 之前的登记调用 | 2500 那条（两格都红） | 绿（2515 那条） |

M4 与 M5 是**两个不同的错法**：一个"从不登记"、一个"登记太多次"。只判"回收过"的话两者都绿，
`Assert.Equal([agent], Released)` 里那个"恰好一次"才是判别点。

### 六、实测

- **判据**：`Dsh.Tools.Tests` **351 → 358**（**+7**，三个新文件）。
- **`src`**：`RunCodeDefinition.cs`（枚举分表 ＋ 注释）、`PtcRunBridge.cs`（登记调用）、
  `ToolRuntime.cs`（`StateOwnerServiceName` ＋ `_stateOwners` ＋ `RetainEnvironment`），
  外加新文件 `PtcStateOwnerSeam.cs`。
- **变异**：7 条 **7 红 / 0 绿 / 0 挂住 / 0 编译失败**，每条对照判别性绿。
- **整份**：第 98 次整份重跑 —— 45 个测试工程 / **5,650 通过 / 5 跳过 / 0 失败**（总计 **5,655**）。
  只动一格：`Dsh.Tools.Tests` 351 → **358**，其余 **44 格逐位一致**；逐行相加 `5,643 ＋ 7 =` 5,650。
- **构建**：`dotnet build Dsh.slnx` **0 警告 0 错误（2 分 23 秒）**；
  `grep -c '<Project' Dsh.slnx` = **91** = `src` **42** ＋ `test` **49** ✓（没开新工程）。
- **差异号**：**371 → 372**，新增 `C338`（`agent.ctx.effect` 无等价物 ⇒ 接缝；状态 `accepted`，
  另一半"没有宿主时没人回收"写明等 B3.9j）；`diff_register.py check` 硬错误 0。

### 七、教训

- **"上游判过"与"本仓算得出来"是两件事。** 这三组判据都不在要新行为：代码早就在那儿，
  缺的是观察面。补观察面的第一件事往往是**发现那一格本来就是错的**（`sandbox.mode` 只有两个值）。
- **输出 schema 的牙齿长在"成功"那条路上。** 一整代判据的假运行时都不报沙箱，于是这一格
  形同虚设；判据只要走失败路径就永远咬不到它。**"校验器有判据"≠"校验器真的在跑"**。
- **`object` 作用域键把"能力"和"寿命"拆开了。** 上游 `agent.ctx` 是字段，两件事天然同源；
  本仓要一道接缝。缺接缝时**降级**（跟进程走）而不是抛——否则"没有宿主"和"回收坏了"
  在判据里长得一样。
- **"恰好一次"要单独判。** 去重与登记是两个错法；只判"回收过"，两者都绿。
- **跨工程判据也能被单点变异打红**（M6 改的是 `Dsh.SystemPrompt`，目标在 `Dsh.Tools.Tests`）——
  前提是那条路真的经过它。要证明的是"经过"，不是"同一个工程"。
- **对照第三次用上同一条纪律**：挑不经过被改那条路的判据。M1／M2 的对照走失败渲染、
  M3 的对照走成功渲染——两边各判一条出口，谁也不挡谁。

## §231 `agent-loop` 本体第一片：一次尝试怎么折成一条流、一串帧（判据 5 次执行、变异 9 条 9 红、`C339` 登记）

`B3.9i` 收口之后，`B3` 剩下的账是 `agent-loop` 本体 **1,731 行**。按老规矩"先落不依赖循环本体的文件"
（§174 的 `inbox.ts` 就是这么落的），第一片挑 `packages/core/agent-loop/src/assistant-stream.ts`——
**140 行、一个类**（`AssistantStreamAttempt`，四个 getter ＋ 六个动作）。

### 一、它为什么能单独落

上游这个类只依赖三件**已经落好**的东西：`AssistantStreamAccumulator`（持久压缩）、`BlockAssembler`
（块装配）、`LlmAttemptId`（身份）。它不知道循环、不知道注册表、不知道工具派发——循环只是**调用它**
并把帧转发出去。于是"先落类、后接循环"不会造出一次性代码。

⚠️ 但它在**上游没有专属 spec**：那 140 行的行为全部经 `loop.spec.ts:78／130／163／196` 与
`cancel.spec.ts:608／660` 的**整条循环**观察，而循环本体（`agent.ts` 705 行）还没落。所以这五条判据
**直接喂这个类**（先例是 §180 的归档准入），每条头注写明它对应上游哪一条、以及哪一部分要等循环。

### 二、一个 chunk 三个消费者，顺序是死的

上游 `push` 三行、本仓四条语句，做的是同一件事：**同一个 chunk 只快照一次**，然后

| 顺序 | 消费者 | 缺了它会怎样 |
|---|---|---|
| 1 | `AssistantStreamAccumulator.Push` | 持久流少了这一条（`assistant/attempt` 里的记录与实际不符） |
| 2 | `BlockAssembler.Push` | 装配出来的消息缺这一段（判据里 M7 就是这个） |
| 3 | `emit(frame)` | UI 那一行停在半句 |

本仓把顺序写进注释的理由是**第 3 步会同步回调订阅方**：判据里就有一条在回调里读日志／取消代理，
那时"这一条已经进了流"必须已经成立。同理**序号在发帧之前占位**——订阅方若在回调里查 `index`，
它看到的必须已经是这一条的号。

### 三、帧：三个联合事例 ＋ 一处不能写联合

`AssistantStreamFrame(Started, Delta, Ended)` 是 C# 15 的联合（判别词 `'start' | 'chunk' | 'end'`），
`AssistantStreamOutcome(Committed, Abandoned)` 也是。两条判断各有判据：

- **帧是联合**：一个值属于封闭的一组、各有内容、消费方按事例分派；漏一支编译期就是 `CS8509`。
- **载荷 `AgentAssistantStreamPayload` 不是联合**：它要过 `object?` 边界（瀑布监听器的参数是
  `object?[]`），联合事例**不是子类**（`C307`），`case T` 根本不成立。帧活在载荷**里面**，所以
  联合只出现在内层——这条理由与 `AgentEventPayload` 同源，写进了两处注释与 `UnionShapeTests` 的清单。

两处细节：① **`AssistantStreamOutcome.Abandoned` 什么也不带**——"放弃了但有一个序号"这种状态
构造不出来，这也是它写成联合的理由；② **`Committed.EventType` 由 `AssistantSettlements.ToWire` 算**，
落盘拼法只写一遍（读 `SessionEventTypes` 常量），写成 `string` 会多出一种"类型正确、词表之外的拼法"
而帧**不进日志**，那种状态没有任何地方能发现它。

⚠️ `C339`：事例**不能叫 `Chunk`**——它有一个属性 `Chunk`，而 C# 禁止成员与封闭类型同名（`CS0542`）。
取舍是保住**字段名**（判据与消费者读的是 `frame.Chunk`，逐字对应上游那个字段）、改事例类型名
（`Delta`，只在 C# 源码里出现，不落盘、不过线）。反过来的做法会让每条判据都读一个上游从未有过的名字。

### 四、判据 5 次执行（`AssistantStreamAttemptTests.cs`）

| # | 上游 | 判的是什么 | 缺了它会长出哪种错法 |
|---|---|---|---|
| 1 | `loop.spec.ts:78` | 帧 `revision` 1..N **密集**；chunk 帧 `index` 0..N-1 密集；`end.index == N`；结局带**已提交**的序号与事件类型；`Expand(Stream)` 逐字等于帧里那些 chunk | 结算时忘记要号 ⇒ "最后一行永远收不掉"，无异常 |
| 2 | `loop.spec.ts:130` | 追加抛错时发 `Abandoned` 帧**并**把异常继续抛（同一句 `settlement rejected`），流还在但不再有持久落点 | 不发帧 ⇒ 永远停在"进行中"；不抛 ⇒ 驱动器再写一遍 `turn/end` |
| 3 | `loop.spec.ts:163` | `external-block` 装配失败 ⇒ 弃；帧仍是 `[1,2,3,4]`、末帧 `index == 2` | 装配失败被当成"空消息"提交 |
| 4 | `loop.spec.ts:196` | 重试：两个 `Started` 的 `attemptId` 是 `…:1`／`…:2`，两个 `Ended` 的事件类型顺序是 `assistant/attempt` → `assistant/message`，`revision` **跨尝试**连续 | 每次尝试各数一遍 ⇒ 订阅方看到两条都从 1 开始 |
| 5 | `cancel.spec.ts:608／660` | 被打断的尝试：前缀**只有非空文本**（空白文本块与工具调用块都不许进）、用量跟着前缀、`finish` 缺省 `stop`、`ReplayState` 原样留下 | 把半截的工具调用交出去 ⇒ 伪造一个不会有结果的结果 |

第 5 条是本片**补上游盲区**的地方：上游 `assembler.ts:169` 那句
`(block?.type === 'text' || 'reasoning') && block.text.trim() !== ''` 与 "Tool calls are omitted"
只写在**注释与实现**里，判据里没有对照物。本仓把两件事都摆进夹具（一个只有空白的文本块、一个
工具调用块），再加一条**正对照** `Blocks().Count == 3`——证明"两个出口不是同一个"。

### 五、变异 9 条：9 红（`porting/scripts/mut_assistant_stream.py`）

| # | 变异 | 目标 | 对照 |
|---|---|---|---|
| M1 | `Start()` 不发帧 | 第 1 条 | 绿（第 5 条，不读 `revision`） |
| M2 | `Push` 的 `index` 恒 0 | 第 1 条 | 绿（第 5 条） |
| M3 | 结算失败时不发"放弃"帧 | 第 2 条 | 绿（第 1 条） |
| M4 | 结算失败时吞掉异常 | 第 2 条 | 绿（第 1 条） |
| M5 | 末帧复用上一个 `revision` | 第 1 条 | 绿（第 2 条） |
| M6 | `Stream` 恒空 | 第 1 条 | 绿（第 3 条） |
| M7 | `Push` 不喂装配器 | 第 1 条 | 绿（第 4 条） |
| M8 | `InterruptedBlocks` 改调 `Blocks` | 第 5 条 | 绿（第 1 条） |
| M9 | `AssistantSettlements.ToWire` 两值对调 | 第 4 条 | 绿（第 3 条） |

M3／M4 是**两个不同的错法**：一个"不发帧"、一个"不抛"。只判"抛了"或只判"发了帧"都只盖住一半。

### 六、实测

- **判据**：`Dsh.AgentLoop.Tests` **179 → 184**（**+5**）；`UnionShapeTests` 登记两个新联合
  （`UnionsToday` 12 → 14），`Dsh.Architecture.Tests` 条数不变（34）。
- **`src`**：新增 `AssistantStreamAttempt.cs`（198 行）、`AssistantStreamFrames.cs`（127 行）；
  改 `AgentEvents.cs`（第七个事件名 ＋ `AgentAssistantStreamPayload` ＋ `EmitAssistantStream`，同步 `void`）、
  `Ids.cs`（`LlmAttemptId`，同 `ToolCallId` 形状）。
- **变异**：9 条 **9 红 / 0 绿 / 0 挂住 / 0 编译失败**，对照逐条判别性绿。
- **整份**：第 **99** 次整份 —— 45 个测试工程 / **5,655 通过 / 5 跳过 / 0 失败**（总计 **5,660**）。
  只动一格：`AgentLoop` 179 → **184**，其余 **44 格逐位一致**；逐行相加 `5,650 ＋ 5 =` 5,655。
- **构建**：`dotnet build Dsh.slnx` **0 警告 0 错误（1 分 49 秒）**；
  `grep -c '<Project' Dsh.slnx` = **91** = `src` **42** ＋ `test` **49** ✓（没开新工程）。
- **差异号**：**372 → 373**，新增 `C339`（帧事例改名，`accepted`）；`diff_register.py check` 硬错误 0。

### 七、教训

- **"先还原源码"不等于"跑的是原始代码"。** 上一轮变异被 `MSB4025` 中断，`finally` 只把 `.cs`
  写回去、**没有重建**，DLL 里留着 M1。下一轮的"起始基线"于是红在一个**不存在的产品缺陷**上：
  丢掉的正好是两个 `Started` 帧，而序号 1／4 已经发出去了 —— 与被测缺陷的形状一模一样。
  判据是 mtime（源码 `16:03:28` > `Dsh.AgentLoop.dll` `16:03:19`）；修法是**基线前无条件重建**。
- **变异不红，第一问是"夹具让这两条路真的分岔了吗"。** M8 第一轮绿：被打断的尝试里只有一个
  已闭合的文本块，`InterruptedBlocks()` 与 `Blocks()` 恰好等价。补了空白文本块与工具调用块
  之后才判别——**判据的判别力有一半在夹具里**，不在断言文字里。
- **判据摆得出"上游没断过的那一半"。** 第 5 条的三条排除（空文本、工具调用、未闭合块）全是
  上游只写在实现与注释里的东西；补它们不需要新行为，只需要**一个能让两条出口分岔的夹具**。
- **联合与载荷的判断标准不是"看起来像不像一组"**，而是**它要不要过 `object?` 边界**：
  过得了就写联合（有穷尽性检查），过不了就收成记录（`case T` 不成立）。
- **同步 `void` 也是判据的一部分**：`agent/assistant-stream` 上游声明是 `(payload) => void`。
  返回 `Task` 会让调用方以为可以等——而等待一个不改变任何状态的等待只是把流式路径变成串行。

## §232 `agent-loop` 本体第二片：工具调度怎么排——分组、屏障、重分类、模型序（判据 6 次执行、变异 5 条 5 红、`C340` 收口）

`tool-calls.ts` 有 **290 行**，但它在做**两件不同的事**：怎么**排**（分组、屏障、滚动池、
重分类、按模型序提交）与怎么**收**（取消时补合成结果、失败时收干已经派发的）。
这一片只落前半边；后半边留给 §233，连同它的四条取消判据与四条静默判据。

### 一、分组的三条规矩

| 规矩 | 什么时候读 | 不这么做会长出什么 |
|---|---|---|
| 一个互斥调用自成一个屏障，并行安全的调用可以重叠 | **每一组开始之前** | 整批当成一组 ⇒ 读写交错 |
| 兄弟能不能并行，**每次启动前重读** | 每启动一个调用之前 | 屏障里换了工具，后面的兄弟仍按旧分类抢跑 |
| 重叠上限来自配置，**每组读一次** | 每组开始 | 上限写死或读到一半变了 |

第一条读的是"这一组从哪儿开始"，第二条读的是"下一个还能不能进池"。**这两次读不是重复**：
第一条决定组边界，第二条决定池子要不要停——上游把第二次读放在 `fillPool` 里、
`nextToStart > 0` 的条件下，正是这个分工。

### 二、跨程序集那一步（`C340` 收口）

上游 `tool-calls.ts` 第一行就 `import { TOOL_RUNTIME_SCHEDULER } from '@deepseek-ai/dsh-tools'`，
然后 `ctx.tools[TOOL_RUNTIME_SCHEDULER].prepare/dispatch/finish/finalize`——同一个包里用
`unique symbol` 把同一组能力只交给 `tool-calls.ts` 与 `ptc.ts`。本仓那四个门面是
`ToolRuntime` 上的 `internal` 方法，`PtcRunBridge` 用得很顺（同一个程序集），而调度器在
`Dsh.AgentLoop`：**`internal` 是 per-assembly，不是 per-package**。

修法与同族三个接缝方向相反：不是"本层缺东西让宿主补"，而是"本层有一组能力按需要开出去"。
`IToolSchedulerSeam` 一一对应四个阶段 ＋ `ExecutionMode`，`ToolRuntime` 在 `tools:scheduler`
注册它；**开出去的是能力、不是形状**——`StagedStep`／`ToolStage` 仍留在程序集内
（`TheStagedStepTypesAreNotPublic` 继续守着），接缝自己的步骤类型是三支公开联合
`ToolSchedulerStep`。它与上游的差别只有"用什么机制藏"：

- 上游：`unique symbol` ⇒ 拿不到那个 symbol 就看不见。
- 本仓：`ctx.Provide` 的服务名 ⇒ 取到接口才能调，`internal` 的四段不暴露形状。

`Dsh.AgentLoop → Dsh.Tools` 这条引用与上游一致（`agent-loop` 的 `peerDependencies` 里本来就有
`dsh-tools`），所以这一步不是"新造一条边"，是**把上游本来就有的边补上**。

### 三、判据 6 次执行（`ToolCallSchedulerTests.cs`）

| # | 上游 | 判的是什么 | 缺了它会长出哪种错法 |
|---|---|---|---|
| 1 | `109` | 三个并行兄弟**一起**开始（一个都没放行时三条都在跑），顺序＝模型顺序 | 串行实现也"最后都完成" |
| 2 | `126` | 互斥调用两侧各成一组：`r-start-A1 / r-end-A1 / w-A2 / r-start-A3 / r-end-A3`；六条事件序号密集 | 读写交错 |
| 3 | `153` | 屏障里的调用换掉工具之后，**后面的兄弟被重新分类**（第三条等到屏障过了才动） | 批次开始时读一次 ⇒ 第三条抢跑 |
| 4 | `194` | 一条结果让下一个调用变互斥 ⇒ **不再补位**（上限 2 时第三条等到池子排空才作为屏障开始） | 池子按旧分类继续灌 |
| 5 | `230` | 后完成的那条先落定，**一条结果都不许提交**；两条都落定后顺序是 `c1`、`c2` | 谁先完成谁先写 ⇒ 模型看到的结果对不上自己的调用顺序 |
| 6 | `253` | 派生历史里的工具消息也按模型顺序配对 | 日志顺序对、历史错 |

第 4 条里的"结果观察者"在本仓的等价物是**提交那一刻的回调**：上游挂 `tools/result`，
它在提交路径上；假接缝把它放在 `finalize` 里，位置相同。

### 四、变异 5 条：5 红（`porting/scripts/mut_tool_calls.py`）

| # | 变异 | 目标 | 对照 |
|---|---|---|---|
| M1 | 永远一条调用成一组 | 第 1 条 | 绿（第 2 条：全是单调用组，顺序不变） |
| M2 | 重分类判断反了（"还能并行就停"） | 第 4 条 | 绿（第 3 条：单元素组够不到那一支） |
| M3 | 池子上限无效 | 第 4 条（**同一个因的另一种错法**） | 绿（第 5 条） |
| M4 | 提交时用错调用块（最后一个已启动的） | 第 5 条 | 绿（第 2 条：顺序提交时两者相等） |
| M5 | 结果不引用它的调用事件序号 | 第 3 条 | 绿（第 1 条） |

⚠️ **M2／M4 第一版都是 `RED-BUT-COLLATERAL`**，换过落点才判别：

- M2 第一版写成"启动前不重新读"（条件恒假会触发 `CS0162`，改成判断反转）。反转之后**任何**
  并行组都只启动一条 ⇒ 对照第 1 条同因红。放弃这个写法，改"判断反转、对照换第 3 条"。
- M4 第一版写"提交游标跳过未落定的位次"，那个因会撞上**每一条**带闸门的判据（提交游标是
  它们共用的路）⇒ 没有可用对照。换成更窄的一格：提交时用 `group[started - 1]` 而不是
  `group[committed]`——顺序提交时两者相等（第 2 条绿），乱序完成时第一条结果引用成 `c2`（第 5 条红）。

两条合起来的教训：**"这个因打红几条"与"这个因有没有判别性"是两件事**。一个因打红五条、
而其中四条是"共用一条路"的连带，那它证明的是"路是共用"，不是"每条判据都在判自己的事"。

### 五、实测

- **判据**：`Dsh.AgentLoop.Tests` **184 → 190**（**+6**）；`UnionShapeTests` 登记
  `Dsh.Tools.ToolSchedulerStep`（`UnionsToday` 14 → 15），`Dsh.Architecture.Tests` 条数不变（34）。
- **`src`**：新增 `ToolSchedulerSeam.cs`（接口 ＋ 三支联合 ＋ `internal` 适配器）、
  `ToolCallScheduler.cs`（约 420 行）；改 `ToolRuntime.cs`（`SchedulerServiceName` ＋ 注册 ＋
  staged 注释里"只开给桥"那句）与 `Dsh.AgentLoop.csproj`（`Dsh.Tools` 引用）。
- **变异**：5 条 **5 红 / 0 绿 / 0 挂住 / 0 编译失败**；覆盖按去重名数 **4**（M2／M3 同一条）。
- **整份**：第 **100** 次 —— 45 个测试工程 / **5,661 通过 / 5 跳过 / 0 失败**（总计 **5,666**）。
  只动一格：`AgentLoop` 184 → **190**，其余 **44 格逐位一致**；逐行相加 `5,655 ＋ 6 =` 5,661。
- **构建**：`dotnet build Dsh.slnx` **0 警告 0 错误（1 分 32 秒）**；
  `grep -c '<Project' Dsh.slnx` = **91** = `src` **42** ＋ `test` **49** ✓。
- **差异号**：**373 → 374**，新增 `C340`（`accepted`）；`diff_register.py check` 硬错误 0。

### 六、教训

- **"共用的路"会让对照失效。** 提交游标是全部六条判据都要经过的一格，于是任何打在它上面的
  宽变异都只能报 `RED-BUT-COLLATERAL`。判别性要求变异**窄到只碰一条路**（M4 改成"用错调用块"），
  而不是"打在共用路上、再挑一条看起来最像的判据当对照"。
- **`if (false)` 不是变异**（`CS0162`，警告即错误）。要么写一个真的可能为真的条件，
  要么换语义——"判断反转"比"条件恒假"更容易编译通过，也更容易波及别的判据。
- **"测试需要一个假接缝"本身就是判据的一部分**：接口在 `Dsh.Tools`，测试工程因此要引它；
  而真运行时那四段已经在 `Dsh.Tools.Tests` 判过，所以这里的假接缝**不是在替代判据**，
  是在把"顺序归谁"这件事单独拎出来判。
- **本仓日志序号从 0 起**（上游 `SessionSeq` 也是），第一版判据写成 `[1..6]` 当场红——
  期望值要么抄上游字面量，要么抄本仓的**已判过**的行为，不能凭"看起来整齐"。

## §233 `agent-loop` 本体第三片：工具调度怎么收——取消、补位、收干、抛第一个（判据 6 次执行、变异 6 条 6 红、无新差异号）

`tool-calls.ts` 的另一半边：**取消之后每一条没跑的调用也要有一条结果**，**失败之后不许把在跑的
子派发留在身后**。这一片 **`src` 一行没改**——§232 写调度器时顺手把这半边写对了；真正缺的是
**观察面**，而且缺得刚好让变异看不见（§四）。

### 一、取消的三个分岔

| 取消在哪一刻到达 | 这一条调用怎么收 | 谁补的合成结果 |
|---|---|---|
| 进 `prepare` 之前（信号已经中止） | **一条都不许启动**，`prepare` 也不许进 | `RunGroupAsync` 的 `aborted` 分支按 `started..group.Count` 逐条补 |
| `prepare` 里（pre-execute／审批里被取消） | 真运行时第六道闸门是取消本身 ⇒ 拿到 `FinalResult`，不是 `Dispatch` | 同上；**兄弟连 `prepare` 都不许再进** |
| 派发中（工体已经在跑） | **收干它**，结论照常提交 | 已启动的照旧按模型序提交，剩下的逐条补 |

三个分岔里最容易写错的是第二个：`prepare` 里 await 过（pre-execute 可以 await），取消完全可能在
这中间到达，而它**不会**抛异常——于是"忘了再问一次"的实现会把兄弟一条条灌进去，每条都进 `prepare`、
每条都被闸门短路，日志**逐字相同**（§四 M7）。

并行组被取消时返回 `consumed: group.length`：整组都算消费掉。只把"已启动的两个"算作消费的话，
排在组里的互斥调用会作为**新屏障**再跑一遍——它**真会执行**，而重放时那条调用已经有一条取消结果了。

### 二、失败时"静默"的四个动作

| 动作 | 不这么做会长出什么 |
|---|---|
| **不再派发新的** | 失败之后池子继续灌，多跑几条注定要作废的调用 |
| **收干已经派发的** | 带着一个在跑的子派发把异常递上去 ⇒ 它的结论落进**下一圈**的日志 |
| 抛**第一个**失败 | 收干时兄弟也失败了 ⇒ 抛出去的是最后一个，根因被埋掉 |
| **保留已提交的** | 把整批一起撤掉会让模型看到"什么都没发生"，而工体真的跑过了 |

补偿结果（`TOOL_NOT_STARTED`／`TOOL_OUTCOME_UNKNOWN`）与 `turn/end` 的原因是**步主**的活，
不是调度器的：调度器只负责"停、收、抛"，日志补偿由 `agent.ts` 统一发。这一片判到"停/收/抛"为止。

### 三、判据 6 次执行（`ToolCallSchedulerTests.cs`）

| # | 上游 | 判的是什么 | 缺了它会长出哪种错法 |
|---|---|---|---|
| 1 | `459` | 进来时已中止：`prepare` 一次没进、工体一次没跑、两条合成结果的三格（`isError`／`AbortError`／`ABORTED_BEFORE_DISPATCH`）都对 | 真派发了再取消也"有结果"⇒ 只判"有结果"的话实现可以照跑 |
| 2 | `490` | 有序 `prepare` 里被取消：`Prepares()` 只有 `["c1"]`——**兄弟连门口都不许进** | 闸门替它挡住 ⇒ 日志看起来一样 |
| 3 | `522` | 取消之后不再补位（`starts` 是 `['1','2']`、`Prepares()` 也只到 `c1`／`c2`）；四条结果按模型序；两条附加上下文按模型序交出去 | 池子按旧分类继续灌；上下文按"谁先完成谁先交" |
| 4 | `590` | 并行组中止之后，排它后面的互斥调用**不许再跑**，但要有一条取消结果 | 它作为新屏障再跑一遍 |
| 5 | `808` | 失败之后不派新的、**等兄弟收干**才抛、抛的是**第一个** | 带着在跑的派发就抛；抛最后一个 |
| 6 | `634` | 收尾段失败：已提交的那一条**留在日志里**，异常原样抛出 | 整批撤掉／失败被折成一条结果 |

第 1 条的合成结果三格是抄上游字面量的：`Error: tool call aborted before dispatch`。

### 四、变异 6 条：6 红（`porting/scripts/mut_tool_calls_tail.py`）

| # | 变异 | 目标 | 对照 |
|---|---|---|---|
| M6 | 不看"进来时信号已经中止" | 第 1 条 | 绿（第 2 条） |
| M7 | 池里每次启动之后不复查取消 | 第 2 条 | 绿（第 1 条） |
| M8 | 某次提交之后不复查取消 | 第 3 条 | 绿（第 2 条） |
| M9 | 不等已派发的收干就抛 | 第 5 条 | 绿（第 6 条） |
| M10 | 收干时记最后一个失败（**两处一起改**） | 第 5 条（同一个因的另一种错法） | 绿（第 6 条） |
| M11 | 收尾段失败被折成一条取消结果 | 第 6 条 | 绿（第 1 条） |

覆盖按去重名数 **5**（M9／M10 同一条）。两轮 `NOT-RED` 都是**变异自己的问题**，但两条教训不同：

- **M8 第一轮绿**：取消之后的 `c3`／`c4` 照样被端到 `prepare`，而假接缝（像真运行时一样）在那里
  发现信号已中止，直接返回"还没派发就结束"⇒ **工体一次没跑、日志逐条相同**。这和 M7 是同一件事的
  两面：`starts` 只能看见"工体跑了"，看不见"被端到门口"。修法是给第 3 条补 `Prepares()` 断言
  （pre-execute 与审批**已经跑过**了，而用户刚刚取消），**不是**换一条更容易红的判据。
- **M10 第一轮绿**：`schedulerFailure ??= error` 在源码里出现**两遍**——派发段的 `catch` 与收干那一段的
  `catch`。只把外层改成 `=` 是空操作：内层先落子，收干时兄弟的失败照样被 `??=` 挡掉。**修法是一个因、
  两处一起改**（`MUTATIONS` 里给 M10 两个落点），不是"双闸门 ⇒ 判据判不出来"。

### 五、实测

- **判据**：`Dsh.AgentLoop.Tests` **190 → 196**（**+6**）；`UnionShapeTests` 不变（15），
  `Dsh.Architecture.Tests` 条数不变（34）。
- **`src`**：**0 改动**（这一片只证明"已经写对的那半边确实在被判"）。
- **变异**：6 条 **6 红 / 0 绿 / 0 挂住 / 0 编译失败**；覆盖按去重名数 **5**。
- **整份**：第 **101** 次 —— 45 个测试工程 / **5,667 通过 / 5 跳过 / 0 失败**（总计 **5,672**）。
  只动一格：`AgentLoop` 190 → **196**，其余 **44 格逐位一致**；逐行相加 `5,661 ＋ 6 =` 5,667。
- **构建**：`dotnet build Dsh.slnx` **0 警告 0 错误（2 分 38 秒）**；
  `grep -c '<Project' Dsh.slnx` = **91** = `src` **42** ＋ `test` **49** ✓（没开新工程）。
- **差异号**：**374 不变**（没有新的语言差异：取消与收干两条规矩与上游逐句对应；`Prepares()` 是判据的
  观察面，不是实现差异）。

### 六、教训

- **"没有结果"与"没有开始"是两件事，而第三种还要再加一层**：取消路径上"工体没跑"已经不足以区分
  实现，因为闸门会替它挡住；要判的是"**有没有被端到 `prepare` 门口**"。判据的观察面不够时，
  补的是**接缝的观察格**，不是把断言写得松一点。
- **双闸门第二次咬人，而且这次咬的是变异**：同一个规则写两遍（§227 的 `PendingMigration` 是消费者
  写两遍，这里是 `??=` 写两遍）⇒ 只改一处等于没改。**"删了绿"与"改了一处还是绿"是同一个形状**：
  先问"这条规则在几处写着"，再一次全改。
- **`src` 0 改动的一轮不是空转**：`C325` 的教训是"有判据 ≠ 有下游"，这一片反过来——"有实现 ≠ 有判据"。
  把"已经写对的半边"逐条判出来，才使得**下一次改动它**有人拦得住；否则 §232 写的那段代码在
  自己身上是删掉也不红的。

## §234 `agent.ts` 支撑面补判：`request/context` 的活动折叠（判据 3 次执行、变异 3 条 3 红、`src` 0 改动、无新差异号）

`agent.ts`（705 行）开工前的最后一格支撑面。上游 `request-header.spec.ts` 的
`Session.requestContext` describe **六条**，本仓此前只有一条——这一片把缺的三条补进
`Dsh.Session.Tests.SessionTests`：

| # | 上游 | 判的是什么 | 缺了它会长出哪种错法 |
|---|---|---|---|
| 1 | `:105` | 种子日志**首读折完取末条**：水位从 0 起、种子已在日志里，首读必须消费整段种子 | 水位被初始化成种子长度 ⇒ 种子里的 context 永远折不进来 |
| 2 | `:115` | 读后追加 unrelated **不变**；再追加**逐字段替换**（没有能力字段的记录也照样是"最新那份"，不是合并） | 按字段合并 ⇒ 旧 contextWindow 阴魂不散 |
| 3 | `:128` | 两读之间**批量**折叠：中间夹无关事件不许漏掉后面的 context | 每次读只看最后一条 ⇒ 批量里倒数第二条的更新被丢 |

上游那条 "exposes a frozen record"（`:139`）**无靶子**：JS 要 `Object.isFrozen` 挡住可变对象，
本仓 `RequestContext` 是不可变 record——形状缺口，不登号。`reads undefined before any record`
由既有的 `KeepsTheLatestRouteMetadata` 前半段判着。

### 变异（`porting/scripts/mut_request_context.py`）

| # | 变异 | 目标 | 对照 |
|---|---|---|---|
| M1 | 水位条件反了（`<` → `>=`，读后追加永远看不见） | 第 3 条 | `RequestHeader_FoldsIncrementally` |
| M2 | 取第一条而不是最后一条（`??=`） | 第 1 条 | 同上 |
| M3 | 无关事件截断折叠（遇非 context 就 `break`） | 第 3 条 | 同上 |

三条的对照都是**同一个类里的另一条折叠**（请求头折叠）：同形状、不经过被改的那条路——
对照绿证明 DLL 是新的、红只来自被改的折叠。

### 实测

- 判据：`Dsh.Session.Tests` **317 → 320**（**+3**）。
- **`src` 0 改动**（同 §233 的形状：把"已经写对的"逐条判出来——`Session.RequestContext()`
  的增量折叠早就在，但"删掉它哪条判据会红"此前没有答案）。
- 变异：3 条 **3 红 / 0 绿 / 0 挂住**。
- 整份：第 **102** 次 —— 45 个测试工程 / **5,670 通过 / 5 跳过 / 0 失败**（总计 **5,675**）。
  只动一格：`Session` 317 → **320**，其余 **44 格逐位一致**；逐行相加 `5,667 ＋ 3 =` 5,670。
- 构建：0 警告 0 错误（**2 分 34 秒**）；`slnx` 91 = 42 ＋ 49（没开新工程）。
- 差异号：**374 不变**。

### 教训

- **活动折叠的"增量"本身不可观测，可观测的是它漏什么**：水位不推进（每次全量重折）与
  正确实现输出逐字相同——判据只能钉"读后追加看得见""批量不漏""种子不跳"这三格错法，
  别指望判出"它省了 O(n)"。
- **对照选"同类的另一条折叠"**比选"另一条判据"更窄：`RequestHeader_FoldsIncrementally`
  与被改的折叠共享全部夹具、只差目标方法——它绿，红就只能来自被改的那一行。

## §235 `agent-loop` 本体第四片：驱动器本体——相位机、驱动道、五入口、`turn` 边界（判据 25 次执行、变异 16 条 16 红、`C341`–`C346`）

上游 `packages/core/agent-loop/src/agent.ts`（**705 行**）里的**边界**那半边。模型那半边
（`step`／`prepareRequest`／`buildRequest`）留给 §236 —— 这一片只落边界，模型调用经
`IAgentTurnRunner` 这道缝接进来。

### 落点

| 文件 | 形状 |
|---|---|
| `src/Dsh.AgentLoop/AgentPhase.cs`（新） | 相位家族：**可变的抽象记录三子类**（`IdleAgentPhase`／`RunningAgentPhase`／`MaintenanceAgentPhase`） |
| `src/Dsh.AgentLoop/ReactLoopAgent.cs`（新） | 驱动器本体：`status`／`setPhase`／五个入站入口／`runMaintenance`／`wakeDriver`／`whenIdle`／`kick`／`turn` 的边界部分 |
| `src/Dsh.AgentLoop/AgentEvents.cs`（改） | 新增 `agent/error`（上游 `runtime-types.ts:393`） |
| `src/Dsh.AgentLoop/ReactLoopInbox.cs`（改） | 加一把 `Lock _gate`（`C342`） |

**相位为什么不是 C# 15 联合**：上游那个 `Phase` 是三支字面量联合，但驱动器**在原地改它**
（`phase.turn = turn`／`phase.step = step`／`phase.abort = new AbortController()`）——
值类型联合改不动自己 ⇒ 本仓照抄那个形状（抽象记录 ＋ 运行时按相位分支），
`UnionsToday` 保持 **15** 不变。

**取消原因为什么住在相位上**：.NET 的 `CancellationToken` **不带原因**（原因在
`CancellationTokenSource` 上，而且只有取消方自己知道它）⇒ 原因记在**发起取消的那一侧**
（驱动器自己），由它随 `turn/end` 落盘；「先到的原因赢」靠**只写一次**实现。

### 判据（22 条，`Dsh.AgentLoop.Tests` 196 → **221**）

上游 `cancel.spec.ts` **37 条**里能由边界回答的，本片落了 **13 条**，其余需要模型流
（流中途取消、重试保留失败尝试、工具调用恢复…）留给 §236。

| # | 上游 | 判的是什么 |
|---|---|---|
| 1 | `:147` | 空转的取消**不许**武装标记（"F2 泄漏守卫"） |
| 2 | `:135` | 被取消的回合以 aborted 收口**且关上了**；同时断言 **`agent/error` 为空** |
| 3 | `:1040` | 「先到的原因赢」——上游先给 **parent** 再给 user，断言 parent |
| 4 | `:243` | 不带 keepInbox 的取消把闩住的那次唤醒连同收件箱一起清掉 |
| 5 | `:192` | keepInbox 的取消把排队的活**停在**那里，等下一次唤醒 |
| 6 | `:333` | 唤醒式发送**同步**开了一个回合 ⇒ 紧跟着的取消把它关掉，而它一步都没跑 |
| 7 | `:311` | **拆卸从不闩**（拆卸不等任何模型回合） |
| 8 | `:473` | 取消落在步中 ⇒ 活跃回合以 aborted 收口、排队的尾巴**全被丢掉**、只开过一个回合 |
| 9 | `:888` | 运行中的状态监听器取消 ⇒ **回合压根不开**（没有 `turn/start`） |
| 10 | `loop.spec.ts:385` | 维护中再开维护 ⇒ 抛 "already has active work" |
| 11 | `loop.spec.ts:400` | 维护中的唤醒**闩住**，等收敛时重放 |
| 12 | — | **上游盲区自补**：驱动回合正活跃时开维护 ⇒ 同一个守卫 |
| 13 | — | **上游盲区自补**：中止后的唤醒**闩住**并于收敛时重放（"维护中闩住"的兄弟那支） |

另有 12 条判驱动器自身的边界：唤醒式发送不唤醒驱动器、前步可否决、前步可改写、
状态只在**真的变了**才发通知、空批次仍占住回合边界、claim 之后／瀑布之后两处信号检查、
`whenIdle` 的双读、**运行中的状态监听器取消 ⇒ 回合压根不开**、**取消落在步中 ⇒ 尾巴全被丢掉**、
**"中止后的唤醒"闩住并于收敛时重放**（"维护中闩住"的兄弟那支）、**维护守卫也挡住"驱动回合正活跃"**、
**被中止不是失败 ⇒ 不发 `agent/error`**。

### 变异（`porting/scripts/mut_react_loop_agent.py`，16 条 **16 红**）

M1 唤醒式发送后不重新分类目标／M2 取消时把收件箱也清掉／M3 取消时不清闩／
M4「先到的原因赢」改成「后到的赢」／M5 维护中也闩住 disposed（**两处一起改**）／
M6 维护收敛时不重放／M7 驱动收敛时不重放／M8 `whenIdle` 双读改单读／
M9 状态没变也发 `agent/status`／M10 空批次不占边界／M11 前步被拒不收口成 blocked／
M12 claim 之后不复查信号／M13 瀑布之后不复查信号／
**M14 中止的分类看异常类型而不是看信号**／**M15 回合开之前不复查信号**／
**M16 取消时不把排队的尾巴丢掉**（上游那条判据的盲区）。

### 实测

- 判据：`Dsh.AgentLoop.Tests` **196 → 221**（**+25**，其中新文件 25 条）。
- 变异：16 条 **16 红 / 0 绿 / 0 挂住**，对照全绿。
- 整份：第 **104** 次 —— 45 个测试工程 / **5,695 通过 / 5 跳过 / 0 失败**（总计 **5,700**）。
  只动一格：`AgentLoop` 196 → **221**，其余 **44 格逐位一致**；逐行相加 `5,670 ＋ 25 =` 5,695。
- 构建：0 警告 0 错误（**1 分 45 秒**）；`slnx` 91 = 42 ＋ 49（没开新工程）。
- 差异号：374 → **380**（`C341`–`C346`）。

### 教训

- ⚠️ **判据要抄上游的字面量，不是抄「我以为的那一支」**：上游「先到的原因赢」那条先给的是
  **parent** 不是 user。本仓原先先给 user——判据照样是绿的（两条都是"先到的赢"），
  但它钉的是上游没钉的地方，**更要紧的是**变异脚本里那条窄落点跟着抄错 ⇒ 变异落在
  **永远走不到**的分支上 ⇒ NOT-RED（`C346`）。
- ⚠️ **判别力一半在夹具里**：上游那个 mock 在中止时抛的是**普通** `Error('aborted')`，
  不是取消异常；而上游 `turn()` 的 catch 问的是「**信号有没有被中止**」。
  本仓按 .NET 直觉写成 `catch (OperationCanceledException)` ⇒ 把那一格记成"错误回合"，
  还多发一条上游没有的 `agent/error`。改 catch 之后**判据仍然是绿的**——
  因为假 runner 抛的也是取消异常 ⇒ 两种 catch 都命中（`C344`）。
- ⚠️ **`Task.Yield()` 造不出上游的 `hang` 靶子**：`Task.Yield()` 让出到**线程池**，
  续体可能被别的线程抢跑 ⇒ 「请求已发出」那个窗口根本不存在 ⇒ 取消落在驱动器收工之后。
  上游的靶子是 `MockAdapter(['hang'])`：**真的挂住**（`C345`）。
- ⚠️ **"没跑"这个观察面看不出"队列清没清"**：上游 `:473` 那条只判"尾巴**没跑**"，
  而尾巴在队列里、驱动器停了 ⇒ 一样没跑 ⇒ 「取消不清队列」那个变异打不红上游那条。
  本仓补那一格（判**队列空了**），才有 M16。
- ⚠️ **重新分类那一格必须用目标会被改写的入口**：`Followup` 的目标本来就是"下一回合"，
  重新分类对它**没有差别** ⇒ 判据要用 `Steer`（`next-step`）。

## §236 `agent-loop` 本体第五片：请求构建那半边——`prepareRequest` ＋ `buildRequest`（判据 23 条、变异 14 条 14 红、`C347`–`C351`）

上游 `agent.ts`（**705 行**）里 `step()` 的前半边。后半边（消费流、工具派发、
`agent/request-error` 的重试）留给 §237 —— 这一片建出请求就交给 `IAgentTurnRunner`，
假 runner 记下它、立刻收口。于是**「一次唤醒 ＝ 一个回合 ＝ 一个请求」**，
上游那些"同一回合走三步"的判据在这里落成"两个回合"的版本。

### 落点

| 文件 | 形状 |
|---|---|
| `src/Dsh.AgentLoop/RequestProposal.cs`（新） | `requestProposal` 的两支种子 ＋ `From(EpochHeader)` 摘掉适配器物化的字段 |
| `src/Dsh.AgentLoop/PreparedStep.cs`（新） | `PreparedStep(PromptAssembly, EnterPreStep?)` ＋ `Rejected` |
| `src/Dsh.AgentLoop/RequestErrorAction.cs`（新） | `agent/request-error` 的封闭两态（**不写联合**，`C348`；判据在 §237） |
| `src/Dsh.Llm/ILlmCallSource.cs`（新） | 能力门：`PrepareCallAsync` ＋ `StreamAsync` ＋ `NoAdapterCode`（`C347`） |
| `src/Dsh.AgentLoop/ReactLoopAgent.cs`（改） | `PrepareRequestAsync`／`BuildStepRequestAsync`／`BuildRequest`／`LogToolChanges`／`ToolsChanged`；`DecideStepAsync` 改为**先装配、再进瀑布** |
| `src/Dsh.AgentLoop/AgentEvents.cs`（改） | 新增 `agent/request-error`（瀑布 ＋ `AgentRequestErrorPayload`） |
| `src/Dsh.Ai/Messages.cs` ＋ `Dsh.Session.Json`（改） | 新增 `ToolRegistryMessageSource`（`kind == "tool-registry"`）读写映射 |

**装配为什么挪进 `DecideStepAsync`**：上游 `preStep()` 先 `assemble` 出提示词、再进
`agent/pre-step` 瀑布，而运行时上下文并进消息是瀑布**最内层**的行为。提前并进去的话，
一个否决了这一步的监听器会先把它写进日志（§235 已有这一格）。

**请求为什么在 `step/start` 之后才建**：上游那个顺序是
`step/start` → `prepareRequest` → `buildRequest` → dispatch。一次请求失败时，
日志里已经有"这一步开了"，于是读者看得见"哪一步发的请求没成功"，
而不是"这一步根本没发生"。判据 `TheRequestIsDispatchedAfterTheStepIsOpened` 钉的是
`stepIndex < headerIndex` —— **方向与直觉相反**。

### 判据（23 条，`Dsh.AgentLoop.Tests` 221 → **244**）

上游 `request-reconstruction.spec.ts` **29 条**里能由"请求构建"回答的那些、
`tool-updates.spec.ts` **2 条**里的一半，本片落 **23 条**；余下需要真流的 6 条留给 §237。

| # | 上游 | 判的是什么 |
|---|---|---|
| 1 | `:111` | 第一个请求记**一个** `initial` 头，不带 `startsSeries` |
| 2 | `:111`／`:85` | 后一个请求是前一个的**真前缀延伸**，而且整段日志只有一个 `initial` 头 |
| 3 | `:127` | 前步显式要新序列 ⇒ 头 `['initial', 'series']`，请求照样前缀延伸 |
| 4 | `:148` | 头变了**而且**要新序列 ⇒ `['initial', 'change']` 且第二条 `startsSeries: true` |
| 5 | `:268` | 适配器自己的 `maxTokens` 在 dispatch **之前**就记进头（含 `adapterDefaults`） |
| 6 | `:286` | 换 provider ⇒ 重新物化**新路由的**默认值（不是把 256000 带过去） |
| 7 | `:319` | 调用方自己的 `maxTokens` 跨路由保留，`adapterDefaults` 两代都缺席 |
| 8 | `:210` | 适配器声明的推理强度先物化、次回合换成调用方给的、头的理由跟着变 |
| 9 | `:210` 尾 | 续跑实例的头记 `resume` |
| 10 | `:210` 后半 | 同一个模型才继承那个**不是**适配器物化的强度（抄字面量 `max`／`high`） |
| 11 | `contract-regressions:440` | 没有 provider/model ⇒ 报一句清楚的错，且**一个请求都不发** |
| 12 | — | `agent/request` 瀑布可以替无路由的代理补上 provider/model |
| 13 | `:469` | 没注册适配器的那条路由**被容忍**：头记的是提议本身，整步不判死 |
| 14 | `:922` | 容量只记一次；它**只记日志**（反射判类型：不是 `CitingSurfaceSessionEvent`） |
| 15 | `:941` | 换模型 ⇒ 容量记第二条 |
| 16 | `:962` | 适配器不声明容量也要记一条（"没有容量"≠"还没问过"），且去重 |
| 17 | `:974` | 下一条路由没有容量 ⇒ 再记一条且容量**缺席**（不是把旧值留着） |
| 18 | — | 请求在**步开了之后**才建（`stepIndex < headerIndex`） |
| 19 | — | 请求带派生历史、会话身份与这一回合的信号 |
| 20 | — | 请求带工具历史快照 |
| 21 | `:745` | 瀑布期间注入的话**不**改这一次请求，它落到下一次 |
| 22 | `tool-updates:50` | 新增挂**新头**的序号、移除**不挂**；什么都没变的那趟不再记（第一个请求也不记） |
| 23 | `tool-updates:50` | 工具历史的更新身份取自日志里那条开发者消息，逐趟条数 `0/1/2/2` |

第 11 条抄的是 `contract-regressions.spec.ts:440` 的 `has no provider/model` 那句字面量；
第 22／23 条同出自 `tool-updates.spec.ts` 的第一条（那条的 `developerContent(request) === []`
落在派发层，见 `C351`）。

### 变异（`porting/scripts/mut_request_reconstruction.py`，14 条 **14 红**）

M1 续跑的头记成 `initial`／M2 头变了的那支丢掉 `startsSeries`／M3 头没变但起新序列的那支不记头／
M4 头的「变了没变」判反／M5 用**提议**而不是**已物化**的配置建请求／M6 不容忍 `NO_ADAPTER`／
M7 不报「没有 provider/model」／M8 上下文去重只看 provider／M9 上下文不去重／
M10 提议不剥适配器物化的 `maxTokens`／M11 每个请求都被当成新序列的开始／
M12 移除也挂头序号／M13 开发者消息记成空内容／M14「同一代模型才继承强度」判反。

### 实测

- 判据：`Dsh.AgentLoop.Tests` **221 → 244**（**+23**，新文件 `RequestReconstructionTests.cs`）。
- 变异：14 条 **14 红 / 0 绿 / 0 挂住**，对照全绿。
- 差异号：380 → **385**（`C347`–`C351`）。

### 教训

- ⚠️ **同一个函数可以既"是这一片的核心"又"这一片观测不到"**：`ToolsChanged` 看起来是
  `buildRequest` 的一部分，实际它只喂 `SystemPromptDecisionInput.StartsSeries`（提示词怎么折叠），
  **不进 `request/header` 的 `startsSeries`**。第一版变异打它 ⇒ NOT-RED，而且不是判据不够，
  是**那个值到不了这一层**。改之前先问"这个值到得了被判路径吗"。
- ⚠️ **对照要选一条"不经过被改那条路"的**：M6（不容忍 `NO_ADAPTER`）第一版的对照是
  `TheRequestWaterfallCanSupplyTheModel` —— 那条**也没有适配器** ⇒ 一起红（`RED-BUT-COLLATERAL`）。
  M11 第一版的对照是 `ALaterTurnAppendExtendsThePreviousTurn` —— 那条**看头理由** ⇒ 一起红。
  两次都是"对照自己也走被改那条路"。
- ⚠️ **"上游判了"不等于"在这一层判"**：`developerContent(request) === []` 判的是**适配器收到的
  那一份**（`projectToolUpdates` 在 dispatch 时摘掉开发者消息），而 `request.messages` 里**仍然**
  有那条开发者消息。第一版照着字面量判 ⇒ 直接红，而红的原因不是本仓错了，是**层次搞错了**
  （`C351`）。
- ⚠️ **一条判据可能"怎么改都不红"**：`TheToolsChangedCheckIgnoresTheFirstRequest` 断言的两件事
  （不记开发者消息、只有一个头）都由别的落点承担 ⇒ 删掉它，把意图并进 `tool-updates` 那条。
  留着只会让覆盖数虚高。
- ⚠️ **接缝开在消费侧会让依赖倒过来**：第一版把 `ILlmCallSource` 定义在 `Dsh.AgentLoop`、
  在 `Dsh.Llm` 写适配器 ⇒ `Dsh.Llm`（L3）要引用 `Dsh.AgentLoop`（L5）。
  门只能开在**提供能力**的那一侧，而且门上只能是能力（`PrepareCallAsync`／`StreamAsync`），
  不是驱动器概念（`C347`）。
- ⚠️ **`SystemPrompt` 这个类型名与命名空间同名**（`Dsh.SystemPrompt.SystemPrompt`）⇒
  用别名 `using PromptService = Dsh.SystemPrompt.SystemPrompt;`，否则每个文件都要写全名。
- ⚠️ **`EventCallback` 返回 `object?`，async lambda 转不过去**（`CS4010`）⇒ 异步监听器写成返回
  `Task<object?>` 的辅助方法，注册走 `Context.On(name, callback)` 两参形式。
- ⚠️ **改文档时锚点也会子串命中**：本轮用 `s.index("| # | 上游 | 判的是什么 |")` 去改自己刚追加的表，
  命中的是 §231 那张同名的表 ⇒ 一次吃掉 370 行。**改追加区的唯一安全做法是"从文件末尾往回找"
  或"先在内存里拼好再整段追加"**，改完用 `git diff --stat` 看一眼行数增量对不对。

### 下一片

`agent.ts` 的后半边：`AssistantStreamAttempt` 的消费、工具派发、`agent/request-error` 的重试
（判据要真的喂 chunk）→ `index.ts` 余约 596 行 → `agent` 余 510 行。
