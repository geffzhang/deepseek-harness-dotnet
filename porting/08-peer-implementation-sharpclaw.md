# 同族对照实现：SharpClawCode（实现参考 C）

> 五个 C# 参考里，它是**唯一和我们撞同一堵墙的**：同一组织（`clawdotnet`）、同一语言、同一 MAF 版本线（1.23.0），已经用 C# 走过一遍"编码 Agent 运行时"这条路——而且它是**唯一直接实现 `AIAgent` 而非使用 `ChatClientAgent`** 的参考。所以它的价值不在"能借什么"，而在"**哪里会摔，以及摔了之后长什么样**"。
>
> | 参照物 | 角色 | 锁定 |
> |---|---|---|
> | `deepseek-harness` | **行为源**（做什么） | `687f282e` |
> | `openclaw.net` | **实现参考 A**（C# 怎么写、AOT 约束、工程基线属性组合） | `108eb8c3` |
> | `agent-framework/dotnet`（MAF） | **实现参考 B / Agent 底座**（Agent 生命周期、流式契约、装饰链） | `a8e284c`，**以包 1.23.0 为准** |
> | `SharpClawCode` | **实现参考 C**（同族同版本已成型的写法、已验证的 API 形状、已踩的坑） | `4ee795ef` |
>
> **它与本仓的唯一"硬连接"是版本**：基线曾为 `Microsoft.Agents.AI` 1.23.0 与它一致（2026-11-09 本仓已升 1.28.0），因此 `SharpClawAgentSession : AgentSession`（`base(AgentSessionStateBag)`）这类调用点是 1.23.0 真实签名的活证据。除此之外一切自建。

## 一、指纹

| 项 | 值 |
|---|---|
| 仓库 | `E:\GitHub\SharpClawCode`（origin: `clawdotnet/SharpClawCode`） |
| 锁定版本 | `main` @ `4ee795ef0b96c361b5b80447da1ccedf4e0789b7`（2026-10-15，`fix: prepare first release publication (#46)`） |
| tree hash | `21e3b04973f96c7770636100769ce43e1961986c` |
| 历史提交数 / 受控文件 | 91 / 953 |
| 工作区状态 | clean |
| 规模 | **793 个 `.cs` / 63,370 行**（`src` + `tests`，排除 `obj`/`bin`） |
| 版本 | `0.1.0-preview.1` |
| 定位 | C# / .NET 原生**编码 Agent 运行时**（"think claude code meets opencode in C#"），含可嵌入宿主 SDK |
| 指纹文件 | `reference-lock.sharpclaw.json` |
| 许可证 | MIT |

### 与 dsh 的相似度（这是它值得当参照物的原因）

| 维度 | dsh | SharpClawCode |
|---|---|---|
| 品类 | 编码 Agent harness（headless CLI + SDK + 插件） | 编码 Agent 运行时（CLI + REPL + SDK + 插件） |
| 持久化 | JSONL 追加事件日志 | NDJSON 追加事件日志 + 快照 |
| 工具 | 注册表 + 审批 + 沙箱策略 | 注册表 + 权限引擎 + 审批服务 |
| 模型 | 供应商适配器 + 流事件 | `IModelProvider` + `ProviderEvent` 流 |
| 协议 | ACP + JSON-RPC | ACP（NDJSON stdio） |
| Agent 底座 | 自研循环 | **MAF + 自研内核** |
| 规模 | 脊柱 65,606 行 | 63,370 行 |

**两边几乎同量级、同品类、同语言目标**。这意味着它踩过的坑大概率就是我们要踩的坑——这是它最大的价值，也是它最大的危险（**因为它"看起来就该能直接用"**）。

## 二、它已经证明了的四件事（对我们的设计是外部验证）

这四条不是"可以抄的代码"，是"我们的判断有同行背书"：

| 我们的决策 | SharpClaw 的做法 | 结论 |
|---|---|---|
| `DshAgent` **直接实现 `AIAgent`**（不用 `DelegatingAIAgent`）— `D1` | `SharpClawFrameworkAgent : AIAgent`，构造函数收一个 `runAsync` 委托 | ✅ 判断成立：这是把自研循环挂上 MAF 最省事、最诚实的形状 |
| **不启用 `FunctionInvokingChatClient`**，自建工具循环 — `C027` | `ProviderBackedAgentKernel` 自己消费 `ProviderEvent` 里的 tool-use、自己分派、自己回灌 | ✅ 判断成立：真做编码 Agent 时，通用的函数调用循环不够用 |
| **桥层隔离** MAF，让框架版本变化不外溢 — `D1` | `AgentFrameworkBridge` 明确写"version independence: framework updates don't force refactoring across SharpClaw" | ✅ 判断成立，且他们把这个理由写进了文档 |
| 模型适配器用**自己的流事件**而非 M.E.AI 的 `ChatResponseUpdate` — `N005` | `IModelProvider.StartStreamAsync` 返回 `ProviderEvent` 序列，`ProviderEvent` 自带 `Kind` / `IsTerminal` / `Usage` / tool-use 字段 | ✅ 判断成立：`ProviderEvent` 与 `StreamEvent` 是同一个思路的两个实例 |

> 这四条外部验证有价值：它们说明 `07-agent-runtime-maf.md` 里的 D1 / D3 不是纸上推演，而是别人已经交付过的形状。

## 三、可复用的「结构性范式」（借形状，不借代码）

| 范式 | 出处 | 我们怎么借 |
|---|---|---|
| **AIAgent 三件套实现** | `SharpClawFrameworkAgent`：`CreateSessionCoreAsync` / `SerializeSessionCoreAsync` / `DeserializeSessionCoreAsync` + `RunCoreAsync` / `RunCoreStreamingAsync` | 照抄这五个核心重写点（连同 `IdCore` 共六个）的**职责划分**——会话创建、状态序列化、运行、流式；序列化目标换成 dsh 日志前缀哈希（`C026`） |
| **桥的职责边界** | `AgentFrameworkBridge`：翻译上下文 → 装 Agent → 编排执行 → 组装 `AgentRunResult` | 照抄"翻译 / 组装 / 返回"三段式；中间的 Agent 换成 `DshAgent` |
| **自建工具循环的位置** | `ProviderBackedAgentKernel`：认证预检 → 供应商解析 → 组装消息 → 流式取回 → 抽 tool-use → 分派 → 回灌 → 判是否继续 | 借"位置"（在桥之下、供应商之上），**不借实现**（串行、无截断闸门，见 `C030`） |
| **流事件字段集** | `ProviderEvent(Kind, IsTerminal, Content, Usage, ToolUseId, ToolName, ToolInputJson, BlockType)` | 作为 `StreamEvent` 字段完备性的对照清单：我们的字段只多不少（还要 `index` 与 `Partial`） |
| **追加日志的写入形状** | `NdjsonEventStore.AppendAsync`：序列化 → 取路径 → `AppendLineAsync` | 借写入路径（一行一条、原子追加）；**读取路径不借**（`C028`） |
| **会话目录布局** | `SessionStorageLayout`：`{workspace}/.sharpclaw/sessions/{id}/{snapshot,events.ndjson,checkpoints,mutations}` | 借"目录即契约"的思路；路径语义换成 dsh 的（会话目录名、附件、挂载点） |
| **权限两层** | `IPermissionPolicyEngine`（规则链）+ `IApprovalService`（人机确认）+ `SessionApprovalMemory`（进程内记忆） | 借"策略与确认分离"的结构；dsh 的审批事件仍是行为契约，必须自己发 |
| **ACPI 的 NDJSON 循环骨架** | `AcpStdioHost`：一行一请求、一行一响应、显式 `while` 循环（明确拒绝引 `StreamJsonRpc`，理由写在 `migrations-deferred.md`） | 借骨架；方法表按 dsh 重建（`N008`） |
| **场景测试的四件套** | `JsonScenarioLoader` / `ScenarioOracleFactory` / `ScenarioGateEvaluator` / `ScenarioRunner` + `ScenarioReportWriter` | 借"场景是数据、判定是插件、报告是产物"的切分；dsh fixture 适配器按此结构写（T 批） |
| **确定性假供应商** | `DeterministicMockModelProvider`：用请求 Metadata 里的 `parityScenario` 键选剧本 | 与上游 `llm-replay` 同一思路，可作为 `ReplayLlmAdapter` 的次要参考 |

## 四、七处「看起来能复用、其实不能」

这是本文最重要的一节。以下七处，直接借代码会**静默**改变行为——不报错，只是和 dsh 不一样。

| 编号 | 表面相似 | 实际差异 | 借了会怎样 |
|---|---|---|---|
| `C028` | 都往 NDJSON 追加事件、都按行读 | SharpClaw 读时**跳过畸形行只记 warning**；dsh 遇未知**必需**事件类型**拒绝解释整份日志**，尾部损坏丢弃并**报告** | 数据丢失变成不可观测；恢复时"少了半轮"且查不出原因 |
| `C029` | 都有 `RunCoreStreamingAsync` | SharpClaw 先跑完整轮再 `ToAgentResponseUpdates()` 拆成假增量；dsh 要真增量 | 首字节时延消失；截断判断失去时机依据 |
| `C030` | 都有工具循环 | SharpClaw `foreach + await` 串行分派；dsh 三幕剧（预检串行 / 执行并行上限 10 / 结果按源序合成） | 并行这个**可观察行为**消失；事件交错顺序与语料不符 |
| `C031` | 都有"内容块" | SharpClaw `ContentBlock` 是带 8 个可空字段的扁平记录（可表达非法状态）；dsh 是 7 类闭合联合 | 非法状态进入系统；每层都要靠约定校验，缺陷在远处才暴露 |
| `C032` | 都有"会话快照 + 事件日志" | SharpClaw **双写**快照与事件（外加 `active-session.json` 第三处）；dsh **只有日志是真相** | 两份状态漂移，且两侧都不报错（与 `C026` 同一条纪律的两个入口） |
| `N007` | 都用 MAF | openclaw 钉 **1.10.0**，SharpClaw 钉 **1.23.0**；`AIAgent` 的受保护成员形状在变 | 一份代码对不上两个包；或"编译过了但语义是旧版" |
| `N008` | 都有 ACP host | SharpClaw 只有 `initialize / session/new / session/load / session/prompt / models/list`，**明说**取消可靠性无保证；dsh 要 `authenticate / session/list / session/resume / session/cancel` 且 `cancelled` 与错误可区分 | 客户端调不存在的方法；取消变成"看起来发了其实没保证" |
| `T005` | 都有 JSON 输出 | SharpClaw `OutputFormat.Json` = 一次调用一个 JSON 结果；dsh `stream-json` = 一行一事件的 JSONL 过程流 | headless 消费端（CI、脚本）拿到的根本不是同一个东西 |

> **一句话总结**：SharpClaw 的设计目标是"够用的编码 Agent"，dsh 的设计目标是"可被逐字节验证的协议实现"。前者的每一个"务实简化"，在后者的验收标准下都是一条差异。

## 五、工程基线冲突（不能混编）

| 项 | `openclaw.net`（参考 A） | `SharpClawCode`（参考 C） | 本项目取（**自定**） |
|---|---|---|---|
| `LangVersion` | 14 | **13.0** | **14**（取 A 的值；不能把 C# 13 写法带进来） |
| AOT | `TrimMode=link`、`IsAotCompatible`、`InvariantGlobalization` | **未声明**（无 trim/AOT 配置） | **取 A 的组合**：全部项目 `IsAotCompatible=true`（`C022`）。SharpClaw 代码**未经验证**，逐段借用前必须过 AOT 车道 |
| 测试框架 | xunit.v3 3.2.2 + NSubstitute 5.3.0 | xunit 2.9.3 + FluentAssertions 8.11.0 | **取 A**：xunit.v3 + NSubstitute。不引 FluentAssertions（C 的写法会把断言风格带偏） |
| CLI 解析 | 自研 `CliArgs` | `System.CommandLine` 2.0.12 | **取 A**：自研最小解析器（`05-roadmap.md` 技术选型） |
| 控制台渲染 | 禁用 `OpenClaw.Tui`（`T004`） | `Spectre.Console` 0.55.0 | **两边都不用**：机器可读通道必须纯文本（`T001`/`T004`/`T005`） |
| `Microsoft.Extensions.AI` | 10.7.0 | **10.10.0** | **取 C 的线（10.10.x）**：它与 1.23.0 的传递依赖对得上；A 的 10.7.0 是 1.10.0 时代的搭配 |
| `Microsoft.Agents.AI` | 1.10.0 | **1.23.0** | **当时取 C（1.23.0）；2026-11-09 起取 1.28.0 与 openclaw.net 对齐**，`N007` 基线唯一 |

> **这张表最能说明「参考制」是怎么回事**：上一版这一列全是「跟宿主」（A 一边倒）。当时**逐项挑**——`LangVersion`/AOT/测试栈取 A，M.E.AI 与 MAF 版本取 C（与 1.23.0 配套）。⚠️ 2026-11-09 起本仓基线改为 1.28.0（与 openclaw.net 对齐）、M.E.AI.Abstractions 10.11.0，本表的版本两格已不是当前口径；保留原值是为了不假装已按 1.28.0 复核过。

**结论**：SharpClawCode 与我们的工程基线**不是同一套**。它的代码不能以项目引用方式进入解决方案——那会把 C# 13、无 AOT 声明、旧测试栈、Spectre 一起带进来。同理，它也不是"版本参照"：我们取它的 **MAF 版本**，不取它的**编译期约束**。

## 六、三借三不借（本文的执行规则）

**借**

1. **借形状**：类型职责划分、接口分段、重写点清单（例如 `AIAgent` 的六个重写点）。
2. **借判断**：他们写进文档的理由（为什么不用 `FunctionInvokingChatClient`、为什么桥要隔离框架、为什么拒绝 `StreamJsonRpc`）——这些理由省掉我们一轮试错。
3. **借测试骨架的切分**：场景=数据、判定=插件、报告=产物。

**不借**

1. **不借实现**：任何写入**行为路径**的代码（日志读取、工具循环、流式转换）一律自写，逐条对照 `C028`–`C032`。
2. **不借 DTO**：`ContentBlock`、`ProviderEvent`、`RuntimeEvent` 都不作为共用类型透传（`C031` 及 `N005`）。
3. **不借工程配置**：不引它的 `Directory.Build.props`/`Directory.Packages.props`，不把它的项目加进 `Dsh.slnx`（同理不引 `OpenClaw.*`）。

> **为什么 `Protocol` 项目（119 个文件 / 4,945 行，全仓最大）也不借**：它看起来是最"中立"的一件事，实际上 `ProtocolJsonContext` 的字段顺序、枚举字符串名、`RuntimeEvent` 的 `Kind` 词表全部是**线路契约**。借来就把 dsh 的线路形状换成了 SharpClaw 的——这是最隐蔽的一次性事故，因为一切都能编译、测试也全绿，只是与上游语料对不上。

## 七、它替我们提前暴露的三个难题

不是差异，是"必然要面对、而它已经给了线索"的问题：

1. **多轮工具循环的上限**：`AgentLoopOptions.MaxToolIterations` 默认 **25**，超出后往输出里塞一句 `[Tool-calling loop reached the maximum of N iterations. Output may be incomplete.]`。这是"用文本告知失败"的务实做法。dsh 的做法是把终止原因编码为结构化终态事件——**我们要的是后者**，但"必须有上限且必须显式告知"这条经验值得继承。
2. **供应商回退与认证预检**：`ResolveCandidates` + 逐个认证探测 + `ProviderFailureKind` 分类（`MissingProvider` / `AuthenticationUnavailable` / `StreamFailed`）。dsh 侧对应 `llm-retry` 与错误形状，分类维度可作对照表。
3. **空流兜底**：SharpClaw 在"供应商返回空内容"时返回占位响应（`CreatePlaceholderResult`）。dsh 不允许编造内容，只能报错或返回空终态。**这是一处明确的取舍分歧**：占位响应对用户友好，对语料比对是灾难。我们取 dsh。

## 八、同步策略（实现参考 C）

| 项 | 策略 |
|---|---|
| 频率 | 每 **月** `check` 一次（不必每周：它不影响我们的行为基线；但它钉的 MAF 版本与我们相同，版本漂移要留意） |
| 跟进触发条件 | ① 它把 `Microsoft.Agents.AI` **升级到新版本**（这直接预告我们下一次基线升级会遇到什么）；② 它公开了新的失败模式（issue / 文档里的"gotcha"）；③ 它把某个我们正在纠结的问题解决了 |
| 不需要跟进 | 它的功能扩张（MCP 热插拔、Web、Memory、Skills 等）——那是它的产品路线，不是我们的范围 |
| 高危面 | `SharpClawFrameworkAgent` 的 `AIAgent` 重写点、`ProviderBackedAgentKernel` 的循环形状、`NdjsonEventStore` 的损坏处理、`ContentBlock`、`AcpStdioHost` 方法表、`Directory.Packages.props` 的 MAF/M.E.AI 版本 |

```bash
python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/SharpClawCode" \
  --dest porting/reference-lock.sharpclaw.json
```

## 九、一句话结论

**SharpClawCode 是一份"同行评审"，不是一份"可复用库"。**

它证明了我们的 MAF 接线思路是对的（四个重写点、桥隔离、自建工具循环），也把七处"务实简化"摆在了明面上——那些正是 dsh 与它的分界线。**读它，是为了知道坑在哪；不读它，是为了不把坑搬过来。**
