# 行为基线账（第一本账）

参照物：`deepseek-ai/deepseek-harness`@`687f282e`（详见 `reference-lock.json`）

## 状态声明（先读这段）

**本账目前是"施工图"，不是"成绩单"。** 首批交付只出方案与台账，没有实现代码，因此四类证据的实际状态是：

| 证据类型 | 状态 | 说明 |
|---|---|---|
| 测试移植 | 0 / 319 待移植 | 上游测试清单已逐包盘清，见第 1 节 |
| 差分语料 | 0 条已录 | 语料来源已锁定（上游 712 个 `.jsonl` 黄金文件），见第 2 节 |
| 线路形状 | 0 项已锁 | 四类协议面已识别并定位到源码，见第 3 节 |
| 示例入编译 | 0 个 | 目标解决方案尚未创建，见第 4 节 |

**进度指标只能这样填**：`已移植 / 待移植 / 改写 / 未覆盖`，不接受"基本完成"。

---

## 1. 测试移植

上游测试文件总量：**2,004**（`packages/` + `apps/`，含 `.e2e.ts`）；全仓 2,155。脊柱批次（B0–B5）覆盖其中 **310** 个，测试基建（T）另有 **12** 个。

### 1.0 T 测试基建 —— 自建，只在形状上参照六个参考

落位变更后，`Dsh.TestSupport` 是**本仓自建**项目，不进 `OpenClaw.Net.slnx`、不引 `OpenClaw.Testing`、不引 `SharpClaw.*` / `Thalos.*` / `AgentHappey.*` / `Cordis.NET.*`。六个参考项目在这里**只提供形状**，不提供代码、不提供依赖。

| 上游资产 | 参考在本仓对应物上的投影 | 本仓做法 | 说明 |
|---|---|---|---|
| 场景编排 + 断言 + 报告 | OpenClaw `ScenarioHarness.cs`、`ScenarioLoader.cs`、`ScenarioOracles.cs`、`ScenarioQualityGate.cs`、`ScenarioReports.cs` | **自建** | 读这些文件的**职责切分**，不搬实现；dsh 场景是 `.jsonl` 而非它们的 scenario JSON |
| 模型流回放 | OpenClaw `TrajectoryReplay : IChatClient`（含 `_diverged` 偏离检测） | **自建** | 形状借它：一个 `IChatClient` 假后端 + 偏离即报。实现要按 dsh 的 chunk 语义重写 |
| 回放 fixture | OpenClaw `TrajectoryReplayFixture`（schema v1：`Prompt` + `Responses[].ToolCalls[]`） | **自建** | 与 dsh 会话 JSONL **不同格式**；`DshSessionFixtureImporter` 是本仓自己的类型 |
| 回放导入器边界校验 | OpenClaw `TrajectoryReplayImporter.cs`（大小/条数上限、脱敏管道） | **自建，借范式** | 照它的上限策略与脱敏顺序写 dsh 版 |
| 归一化规则 | 上游 `session-snapshot` 的 `normalizeSessionLog` / `normalizeStdout` / `scrubModelRequestBulk` | **自建，逐条移植** | 六个参考**都没有等价物**；这是 T 批真正的工作量 |
| 场景/判定/报告三段切分 | SharpClawCode `ScenarioOracleFactory` 与 `ScenarioGateEvaluator` 分离 | **自建，借切法** | 它把"场景是数据、判定是插件、报告是产物"切得比 OpenClaw 更清楚 |
| **可继承的契约测试基类** | Thalos.NET `src/Thalos.NET.Testing/*ContractTests.cs`（6 个抽象基类 + `FakeTimeProvider` 注入 + "转换恰好一次"） | **自建，借形式** | 用在"三个存储后端必须满足同一套会话日志契约"上（`C033`）；**不借**它的 `SessionState` 状态机 |
| **架构护栏项目** | Thalos.NET `tests/Thalos.NET.Tests.Architecture/*`（ArchUnitNET + Roslyn 扫描，含"空扫描通过"自检） | **自建，借形式** | `tests/Dsh.Architecture.Tests`：分层依赖、反射收敛、独立性扫描、事件映射完备（`T006`–`T008`、`C034`） |
| **线路级回放** | aihappey-agents `Fixtures/{api-chat,responses}/raw/*.jsonl` + 假 `HttpMessageHandler` | **自建，借落点** | 与 `llm-mock-server` 并存：L1 验适配器解析与出站形状，L2 仍用 dsh golden（`T009`） |
| 源生成 JSON 上下文 | OpenClaw `ScenarioJsonContext`、`CoreJsonContext` | **自建** | dsh 类型新增独立 context（`C022` 要求），不复用对方的 context |

**T 批的退出判据**：
1. `DshSessionFixtureImporter` 能把上游 `.jsonl` golden 转成本仓的回放 fixture，并跑通一次流；
2. 归一化规则与上游逐项一致（拿上游原始样本跑归一化，输出必须与上游归一化结果逐字节相同）；
3. 全部新增项目 `IsAotCompatible` 且构建 0 警告（`TreatWarningsAsErrors` 不允许例外）；
4. 场景报告可机读、可回归——同一批场景重跑结果稳定，偏离项必须定位到具体事件序号；
5. 测试命名遵循 `MethodName_WhenCondition_ShouldExpectedBehavior`。

> **为什么两个现成场景框架都不直接用**
>
> - **OpenClaw.NET** 的 `ScenarioHarness` 工程基线（AOT + 源生成）与本仓一致，但它的场景模型、oracle 词汇、报告格式都是**面向它自己的运行时**设计的；直接接进来等于把它的领域概念引入 `Dsh.TestSupport`，与"行为只照 dsh"冲突。
> - **SharpClawCode** 的工程基线是 **C# 13 + 无 AOT 声明 + xunit 2.9.3**，与本仓（C# 14 + AOT + xunit.v3）不同（见 `08-peer-implementation-sharpclaw.md` 第五节）；且它的场景期望值录的是**它自己的**运行时行为，不是 dsh 的（见 `corpus/README.md`）。
>
> **T 批的成本随之上升**：从"写适配器"变为"自建框架 + 移植归一化"，这是 `05-roadmap.md` 中 T 批从 4–6 人日回到 **12–18 人日**的原因之一。
>
> **参考 D/E 不是第三、第四个场景框架**，它们不改变这个判断：`Thalos.NET.Testing` 提供的是**契约测试基类 + 脚本化 `IChatClient`**（无场景模型、无报告、无归一化），`aihappey-agents` 提供的是**线路级录制夹具**（更下层）。两者各自补了 T 批的一块，但都没有"场景编排 + 断言 + 报告"这一整套——所以框架仍然要自己写，只是**每块都有了可参照的形状**。

### 1.1 B0 插件内核 —— 最危险的一批

| 上游测试 | 目标测试 | 状态 | 说明 |
|---|---|---|---|
| **（无）** `vendor/cordis` | `Cordis.Tests/ContextResolutionTests.cs` | **需自建** | vendor 树内**零测试**；语义只能从 `src/fiber.ts`(754) `src/events.ts`(352) `src/reflect.ts`(418) 反推，并由 351 个下游包间接覆盖 |
| **（无）** `vendor/schemastery` | `Schemastery.Tests/*.cs` | **需自建** | 同上，零测试；被 167 个包依赖，配置校验差异会静默污染所有插件 |
| 下游间接覆盖 | 借 `core/agent-loop/tests/scope-lifecycle.spec.ts` 等做回归哨兵 | 待移植 | 代理语义、effect 回滚顺序没有直接断言，只有消费端行为 |

> **结论：B0 的测试成本被严重低估。** 上游这两个包靠"下游 351 个包的行为"当事实标准，移植时没有现成断言可搬。B0 必须自建行为测试，并把"effect 回滚顺序""服务解析可见性""配置校验错误文案"三件事写成显式测试——它们是每次插件装载都会走到的路径。

### 1.2 B1 LLM 适配与流（42 个测试文件）

| 上游测试 | 目标测试 | 状态 | 说明 |
|---|---|---|---|
| `llm/llm/tests/assistant-stream.spec.ts` | `Llm.Tests/AssistantStreamTests.cs` | 待移植 | 流式增量与快照累积，最核心的等价面 |
| `llm/llm/tests/assembler.spec.ts` | `Llm.Tests/AssemblerTests.cs` | 待移植 | chunk 记录粗化/合并，直接决定黄金文件是否逐字一致 |
| `llm/llm/tests/content.spec.ts` | `Llm.Tests/ContentBlockTests.cs` | 待移植 | 内容块联合类型（text/reasoning/image/file/tool-call/tool-add/tool-remove） |
| `llm/llm/tests/adapter-failure.spec.ts` | `Llm.Tests/AdapterFailureTests.cs` | 待移植 | 失败编码为数据而非抛异常 |
| `llm/llm/tests/error.spec.ts` / `retry-policy.spec.ts` | `Llm.Tests/RetryPolicyTests.cs` | 待移植 | 重试判定与退避；`llm/retry` 的 `llm/retry` / `llm/retry-started` 事件顺序 |
| `llm/llm-deepseek/tests/adapter.spec.ts`（23 个） | `Llm.DeepSeek.Tests/*.cs` | 待移植 | wire 形状 + `max_tokens`/`reasoning_*` 字段选择 |
| `llm/llm-deepseek/tests/adapter.e2e.ts` | 改为线路形状测试 | **改写** | 原测试打真实端点；改为对着 `llm-mock-server` 的等价假后端 |
| `llm/llm-deepseek/tests/account-routing.spec.ts` | `Llm.DeepSeek.Tests/AccountRoutingTests.cs` | 待移植 | 多账号路由；凭据刷新并发陷阱见 C 系列差异 |

### 1.3 B2 会话日志与持久化（87 个测试文件）

| 上游测试 | 目标测试 | 状态 | 说明 |
|---|---|---|---|
| `core/session/tests/canonical-envelopes.spec.ts` | `Session.Tests/CanonicalEnvelopeTests.cs` | 待移植 | 事件信封的规范形式——写入字节一致性的根 |
| `core/session/tests/json.spec.ts` | `Session.Tests/JsonTests.cs` | 待移植 | 字段顺序、缺省值、unknown field 策略 |
| `core/session/tests/fork.spec.ts` | `Session.Tests/ForkTests.cs` | 待移植 | 会话分叉点（恢复后语义） |
| `core/session/tests/repair.spec.ts`(211 行源码) + `seq-ranges.spec.ts` | `Session.Tests/RepairTests.cs` | 待移植 | 尾部损坏修复；**遇到损坏要报错，不许猜** |
| `core/session/tests/derived-cache.spec.ts` / `message-projections.spec.ts` | `Session.Tests/ProjectionTests.cs` | 待移植 | 派生视图不做第二份真相 |
| `session-persistence-jsonl/tests/jsonl.spec.ts`（24 个） | `Session.PersistenceJsonl.Tests/*.cs` | 待移植 | 逐行读写、zstd 帧、头行 |
| `session-persistence-jsonl/tests/current-event-admission.spec.ts` | `Session.PersistenceJsonl.Tests/EventAdmissionTests.cs` | 待移植 | 未知事件类型拒绝解释整份日志 + `ignorable` 例外 |
| `session-format-v0..v4` 各包测试 | `Session.Format.Tests/MigrationV0ToV4Tests.cs` | 待移植 | 5 段迁移链，必须能读历史日志 |
| `session-snapshot/tests/normalize.spec.ts` | `TestSupport.SessionSnapshot.Tests/*.cs` | **前置依赖** | 比对归一化规则；不先移植它，后面所有黄金文件比对都不可信 |

### 1.4 B3 循环·工具·提示词（50 个测试文件）

`core/agent-loop/tests/` 是全仓行为最密集的地方（27 个文件），几乎是移植期的"规格书"：

| 上游测试 | 目标测试 | 状态 | 说明 |
|---|---|---|---|
| `agent-loop/tests/loop.spec.ts` | `AgentLoop.Tests/LoopTests.cs` | 待移植 | 主循环推进 |
| `agent-loop/tests/inbox.spec.ts` | `AgentLoop.Tests/InboxTests.cs` | 待移植 | 双队列（steering / follow-up）轮询时机 |
| `agent-loop/tests/cancel.spec.ts` | `AgentLoop.Tests/CancelTests.cs` | 待移植 | 取消路径；取消必须与超时**可区分**（C008） |
| `agent-loop/tests/resume.spec.ts` | `AgentLoop.Tests/ResumeTests.cs` | 待移植 | 断点恢复 |
| `agent-loop/tests/request-freeze.spec.ts` | `AgentLoop.Tests/RequestFreezeTests.cs` | 待移植 | 请求快照冻结语义 |
| `agent-loop/tests/request-reconstruction.spec.ts` | `AgentLoop.Tests/RequestReconstructionTests.cs` | 待移植 | 由会话日志重建请求 |
| `agent-loop/tests/tool-calls.spec.ts` | `AgentLoop.Tests/ToolCallTests.cs` | 待移植 | 三幕剧：顺序预检 → 并行执行 → 按源顺序合成 |
| `agent-loop/tests/system-prompt-projection.spec.ts` | `AgentLoop.Tests/SystemPromptProjectionTests.cs` | 待移植 | 提示词分区装配顺序 |
| `agent-loop/tests/shutdown-drain.spec.ts` | `AgentLoop.Tests/ShutdownDrainTests.cs` | 待移植 | 停机排空 |
| `agent-loop/tests/scope-lifecycle.spec.ts` | `AgentLoop.Tests/ScopeLifecycleTests.cs` | 待移植 | 作用域注册的生命周期（同时是 B0 的哨兵） |
| `agent-loop/tests/serial-listener-review.spec.ts` | `AgentLoop.Tests/SerialListenerTests.cs` | 待移植 | `serial` 分发顺序 |
| `agent-loop/tests/properties.spec.ts` | `AgentLoop.Tests/PropertyTests.cs` | 待移植 | 属性测试；C# 侧用 FsCheck 或手写生成器 |
| `core/tools/tests/execution-mode.spec.ts` / `execution-signal-types.spec.ts` / `ptc*.spec.ts`（12 个） | `Tools.Tests/*.cs` | 待移植 | 执行模式、`ABORTED` / `ABORTED_BEFORE_DISPATCH` 哨兵、PTC 派发 |
| `core/system-prompt/tests/tool-order.spec.ts` | `SystemPrompt.Tests/ToolOrderTests.cs` | 待移植 | **工具声明顺序**直接进 prompt，顺序变了模型行为就变了 |
| `core/agent/tests/*.spec.ts`（6 个） | `Agent.Tests/*.cs` | 待移植 | Agent 接口与实时注册表 |

### 1.5 B4 / B5（105 + 23 个测试文件）

`apps/cli/tests/profiles/**` 是端到端黄金文件测试（`headless.expected.e2e.ts`、`keyless-smoke.e2e.ts`、`full-loop.e2e.ts`），它们的价值不在"搬测试"，而在**直接当差分语料用**（见第 2 节）。协议层的 `sdk` / `acp` 测试改为线路形状测试。

### 测试移植统计（当前）

| 批次 | 上游测试文件 | 已移植 | 需改写 | 需自建 | 未覆盖 |
|---|---|---|---|---|---|
| B0 | 0（vendor 无测试） | 0 | 0 | 2 套 | 全部 |
| B1 | 42 | 0 | 1 | 0 | 41 |
| B2 | 87 | 0 | 0 | 0 | 87 |
| B3 | 50 | 0 | 0 | 0 | 50 |
| B3.5 | 0（**无上游对应物**） | 0 | 0 | 7 项（见下） | 全部 |
| B4 | 105 | 0 | 0 | 0 | 105 |
| B5 | 23 | 0 | 23 | 0 | 0 |
| T | 12 | 0 | 0 | 0 | 12 |
| **合计** | **319** | **0** | **24** | **2 套 + 7 项** | **295** |

> **B3.5 为什么是"自建 7 项"而不是"移植"**：MAF 外壳没有上游行为可对照——`dsh` 里不存在"AgentRuntime 底座"这个概念（它自己就是循环）。所以 B3.5 的测试只能是**自建的结构性断言**：回合归属、缓存可丢弃性、前缀改写失效、自定义内容块往返、装饰链形状、遥测旁带性、车道能力矩阵（逐项见 `03-acceptance.md` 的 B3.5 专属验收表）。这 7 项不是"更好的测试"，是**唯一可能的测试**。

> **T 批的读法**：这 12 个上游测试里，只有归一化相关的必须真正移植；场景编排/回放/报告的**测试**由 `Dsh.TestSupport` 自己写（对应它自己的框架代码，见 1.0 节）。这也是 T 批人日在"嵌宿主"方案下是 4–6、在自建方案下回到 **12–18** 的原因——框架与框架的测试一起变成自己的活。

> **319 与 322 的差**：`count-scale.py` 报"B0–B5 + T 共 322 个测试文件"，本表合计 319。差的 3 个是 B0 批里**非 vendor** 部分（`cosmokit`/`loader`/`util` 侧）的测试，本表 B0 行按"`vendor/cordis` 与 `vendor/schemastery` 零测试"的口径填 0。两个数都对，口径不同；引用时请连口径一起引。

---

## 2. 差分语料

**来源纪律：语料只能由参照实现生成。** 本项目不需要"从零录"——上游已把录音交给版本控制：

| 上游资产 | 数量 | 用法 |
|---|---|---|
| `apps/cli/tests/profiles/headless/tests/expected/*/session.expected.jsonl` | 全部 712 个 `.jsonl` 的子集 | C# headless 跑同一脚本 → 产出 session 日志 → 与黄金文件逐行比对 |
| `.../expected/*/stream-json.expected.jsonl` | 同上 | stdout 流形状（含事件顺序、字段名） |
| `packages/test-support/llm-replay` 的 fixture 格式 | 由 JSONL 会话回放 | C# 侧实现 `ILlmAdapter` 的 replay 变体，读**同一份** fixture |

### 计划中的语料目录（`corpus/`）

命名：`<case>.input.json` / `<case>.expected.json`；每条语料名字必须说明"它在守什么"。

| 语料 | 守护的行为 | 录制来源 | 状态 |
|---|---|---|---|
| `llm-text-stream` | 纯文本流的 chunk 序列与最终消息 | 上游 `assembler.spec` + `stream-json.expected.jsonl` | 待录 |
| `llm-reasoning-stream` | reasoning 增量与 `reasoning_content` 提取 | `headless-profile/reasoning.stderr.expected.txt` | 待录 |
| `llm-tool-call-stream` | 工具调用参数边生成边解析 | `goal-tools/stream-json.expected.jsonl` | 待录 |
| `llm-truncated-tool-call` | 截断时半截 JSON **不得执行**，全部返回错误 | 需上游构造（`retry-snapshot` 家族） | 待录 |
| `session-roundtrip` | 事件写入→读出，字节与语义双向一致 | `session.expected.jsonl` | 待录 |
| `session-unknown-required-event` | 未知必需事件类型 → 拒绝解释整份日志 | `current-event-admission.spec.ts` | 待录 |
| `session-unknown-ignorable-event` | `ignorable` 事件 → 跳过但保留 | 同上 | 待录 |
| `session-tail-corruption` | 尾部半条记录 → 丢弃尾部 + 报告，不猜 | `repair` 相关测试 | 待录 |
| `session-fork-resume` | 分叉点与恢复位置 | `fork.spec.ts`、`resume.spec.ts` | 待录 |
| `config-dump-web` | `--dump-config` 的完整插件树文本 | 上游实跑 `dsh --profile web --dump-config` | 待录（体积大，单独仓库放） |
| `config-patch-precedence` | 四层 patch 覆盖优先级 | `app-boot` 测试 | 待录 |
| `stdio-bom-leading` | 流首 UTF-8 BOM 剥离 | 需上游构造 | 待录 |
| `bom-split-across-chunks` | BOM 跨 chunk（首 chunk 仅 `0xEF`） | 需上游构造 | 待录 |

> 前 9 条能从上游黄金文件**免费获得**；后 4 条（截断、BOM×2、config-dump）需要用参照实现现录。**BOM 两条是必录项**——它们是 `difference-catalog` 里排名第 2 的高频事故，而 .NET `Decoder` 与 WHATWG `TextDecoder` 行为不同。

### 归一化必须先于比对

`packages/test-support/session-snapshot`（5,867 行）定义了比对前的归一化：`normalizeSessionLog`、`normalizeStdout`、`scrubModelRequestBulk`、`normalizeSessionSnapshot`。**移植顺序上它排在 B2 之前**（见 `05-roadmap.md` 的 T 批前置）。若不先复现归一化，712 个黄金文件里每一处空白/路径/时间戳差异都会被误判成"移植 bug"。

---

## 3. 线路形状测试

只断言业务字段是不够的——必须断言**字段名、字段顺序、类型、默认值**。

| 协议 / 接口 | 锁定内容 | 源码位置 | 测试位置（计划） |
|---|---|---|---|
| DeepSeek Chat Completions | `max_tokens` vs `max_completion_tokens` 选择、`reasoning_content` 位置、工具结果 `name`、复用/缓存标记、流式 SSE 帧形状 | `packages/llm/llm-deepseek/src`、`docs/deepseek-llm-api-wire-extensions.md` | `WireShape.DeepSeek.Tests`（对 `llm-mock-server`） |
| 会话 JSONL 持久化 | 头行结构、事件信封字段顺序、`ignorable`、zstd 帧边界、版本迁移 | `packages/session/session-persistence-jsonl/src`、`docs/persistence-schema.json` | `WireShape.SessionJsonl.Tests` + schema digest 比对 |
| SDK JSON-RPC | 客户端→服务端请求方法表、服务端→客户端通知（`session.event` / `session.status` / `subagent.started` / `subagent.finished`） | `packages/sdk/protocol/src/types.ts` | `WireShape.SdkRpc.Tests` |
| ACP | `initialize` / `authenticate` / `session/new` / `session/list` / `session/resume` / `session/prompt` / `session/cancel`、`cancelled` 与错误的区分 | `packages/acp/acp/src/index.ts`、`codec.ts` | `WireShape.Acp.Tests` |
| 配置合并 | `--dump-config` 输出文本（行序、缩进、id 排序） | `packages/boot/app-boot` | `WireShape.ConfigDump.Tests` |
| 系统提示词装配 | 分区插入顺序、工具 schema 序列化顺序 | `packages/core/system-prompt/src` | 语料 `system-prompt-assembly` |

**跨语言红线**：所有跨进程/跨语言整数必须落在 **±(2^53−1)** 内，越界即拒绝（`SessionSeq` / `SessionLogOffset` 在上游已用 `Number.isSafeInteger` 卡住，C# 侧用 `long` 时必须补等价校验）。见 `02-differences.md` C005。

---

## 4. 示例与文档入编译

| 示例 | 是否在构建内 | 覆盖的接缝 |
|---|---|---|
| `samples/HeadlessReplay`（计划） | 必须 | LLM 调用入口（replay 实现，零凭据） |
| `samples/HeadlessHttp`（计划） | 必须 | 传输层（stdio / HTTP） |
| `samples/MinimalLoop`（计划） | 必须 | 循环入口，只用 `Dsh.Ai` + `Dsh.Agent` 两层 |
| `samples/PluginHost`（计划） | 必须 | 插件宿主与 effect 回滚 |

纪律：示例一律进解决方案；公共 API 一改示例即编译失败。**示例目录不许 `#if` 排除。**

---

## 5. 覆盖缺口（诚实登记）

| 未覆盖部分 | 原因 | 风险 | 计划 |
|---|---|---|---|
| `vendor/cordis` 代理语义（`ctx.xxx` 动态属性） | JS `Proxy` 在 C# 无对应物；上游零测试 | **高**：351 个包的解析路径都经过它，语义偏差会全局扩散 | 改为显式服务解析 + 服务表；差异登记 C001；用"服务解析可见性"专项测试锁定等价点 |
| `vendor/schemastery` 校验错误文案 | 上游零测试，文案散在各种 `ValidationError` 用法里 | 中：错误文案会被用户看到、被测试断言 | 语料 `config-validation-error`，从参照实现录错误文本 |
| `packages/client`（90,566 行）+ `apps/web` + `apps/desktop`（弃用 Electron） | 明确不做 UI | 低（本阶段） | 若将来要做，另立项目，但 RPC 协议面已在 B5 锁定 |
| `packages/experimental`（56,642 行） | 实验性、频繁变动 | 中 | 批次外，按需跟进 |
| zstd 压缩日志 | 上游用 Node zstd（`src/zstd.ts`） | 中：C# 需第三方 `ZstdSharp` 或原生绑定，压缩字节可能不完全一致 | 等价口径 = **解压后内容一致**，压缩字节差异登记为"已接受"（C0xx） |
| TUI 渲染 | 上游 headless 只输出 stream-json，无 TUI 依赖 | 低 | 不需要移植字形宽度/差分渲染 |
| Python SDK（`python/sdk`） | 走 `dsh --profile sdk` 子进程协议 | 低 | 不移植，靠 B5 协议兼容即可对接 |

---

## 6. 基线建立顺序（先建证据，再写实现）

```
T-1  归一化（session-snapshot 的 normalize 规则）      ← 所有比对的度量衡
T-2  replay 适配器（读上游 JSONL fixture）             ← 所有循环测试的燃料
T-3  mock 服务端（HTTP 假后端 + 录制/回放）            ← 线路形状测试的对照端
  ↓
B0  内核 + 自建行为测试（无上游断言可搬）
B1  LLM + 语料比对（此时已能"零凭据跑通一次流"）
B2  会话 + 710+ 黄金文件回放
B3  循环 + 工具管线（借用 B1/B2 的全部语料）
B4  headless CLI + 端到端黄金文件
B5  协议服务（SDK / ACP）
```

**判据**：B1 收尾时，若"零凭据跑通一次完整模型流并与语料逐字一致"做不到，则接缝切错了位置，停下来改接缝，不要往下推。
