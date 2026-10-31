# 实现参考 E：aihappey-agents（协议投影与 HTTP 边界回放）

> 七个参考里它最小（23,508 行），也最"反向"：它把一个 agent 运行时**投影成 OpenAI 兼容的 HTTP API**，并把 agent 定义写成 provider 词汇的 JSON。dsh 恰好相反——把运行时投影成自己的 JSON-RPC / ACP 协议，配置是插件树。
>
> 所以它对本仓的价值不在"照着做"，而在两个地方：**① 它的回放落在 HTTP 边界而不是 `IChatClient` 边界，这对我们锁线路形状更严；② 它是一个"看起来很像、方向刚好相反"的样本，正好用来校准"我们为什么不这么做"。**

| 参照物 | 角色 | 锁定 |
|---|---|---|
| `deepseek-harness` | **行为源**（唯一裁决） | `687f282e` |
| `openclaw.net` | **实现参考 A**（C# 写法、工程基线属性组合） | `108eb8c3` |
| `agent-framework/dotnet` | **实现参考 B / Agent 底座**（基线 `Microsoft.Agents.AI` **1.23.0**） | `a8e284c` |
| `SharpClawCode` | **实现参考 C**（同族同版本写法与坑） | `4ee795ef` |
| `Thalos.NET` | **实现参考 D**（架构护栏、契约测试） | `89d4bffa` |
| **`aihappey-agents`** | **实现参考 E（本文）**：HTTP 边界回放、agent 投影方向 | `4263d835` |

## 一、指纹

| 项 | 值 |
|---|---|
| 仓库 | `E:\GitHub\aihappey-agents`（origin: `aihappey/aihappey-agents`） |
| 锁定版本 | `main` @ `4263d835e9d4ed7ea1fd3a991176902e7e749b82`（2026-10-22 22:22 +0200） |
| tree hash | `8f1c6b72e98e7c95c0adf2dc168e168a85d3ab96` |
| 历史提交数 / 受控文件 | 248 / 164 |
| 工作区状态 | clean |
| 规模 | **119 个 `.cs` / 23,508 行**；10 个项目（`core/` 8 + `samples/` 3，其中 1 个测试项目） |
| 目标框架 / SDK | `net11.0` / SDK `11.0.100-rc.1.26425.128`（`rollForward: disable`、`allowPrerelease: true`） |
| 依赖版本 | `Microsoft.Agents.AI` **1.25.0**（含 `.Workflows`、`.Workflows.Declarative`）、`Microsoft.Extensions.AI` **10.11.0**、`ModelContextProtocol` 2.3.0、`YamlDotNet` 18.1.0、`NJsonSchema` 11.6.1 |
| 指纹文件 | `reference-lock.aihappey.json` |
| **可构建性** | **不能独立构建**。`AgentHappey.Core` 与 `AgentHappey.Tests` 都引用 `..\..\..\aihappey-ai\Core\AIHappey.{Vercel,Responses}\*.csproj`，而 `E:\GitHub\aihappey-ai` **在本机不存在**。→ 只能作**源码读本**，不能作"能跑起来的行为证据" |

> **这一条必须写在最前面**：一个不能构建的参考，永远不能被引用为"某行为已被验证"。它能提供的只有**代码形状**与**注释里的经验**，不能提供**运行结果**。我们在 `00-reference.md` 给它的定位因此比前四个都弱一档。

## 二、它是什么

```
core/AgentHappey.Core            ← AgentChatClient : IChatClient（agent 被投影成 chat client）
                                    ChatRuntimeOrchestrator、Responses 映射、MCP/Skills/Plugins 编目
core/AgentHappey.Common          ← Agent 模型（provider 词汇：model/models/instructions/owned_by/responseFormat）
core/AgentHappey.Async           ← 异步响应生命周期（background responses）：本地实现 + Azure 实现
core/AgentHappey.Gateway.HeaderAuth ← /v1/responses、/v1/chat/completions、/v1/models 控制器 + 头认证
core/Agents/AgentHappey.Agents.JSON  ← JSON/YAML 定义的 agent 来源（JsonModelSource）
core/Agents/AgentHappey.Agents.Blob  ← Blob 来源
core/AgentHappey.Tests           ← 6 个 fixture 测试分部类 + Fixtures/{api-chat,responses}/raw/*.jsonl
```

它的三句话自我描述：YAML/JSON 定义 agent → 连接模型/工具/MCP/Skills/Plugins → 用**一致的运行时**通过 **OpenAI 与 AI SDK 兼容的 API** 暴露。编排模式直接采用 MAF 的五种：Sequential / Concurrent / Handoff / GroupChat / Magentic。

## 三、可借的四种形状

### 3.1 HTTP 边界回放：把 provider 的**原始字节流**存成 `.jsonl`

这是本文唯一"比我们现有方案更严"的地方，也是它值得进参考清单的理由。

它的做法：`Fixtures/responses/raw/*.jsonl` 存的是**录制下来的原始流**（文件名即场景：`basic-response-stream.jsonl`、`openai-with-reasoning-responses-stream.jsonl`、`google-with-reasoning-responses-stream.jsonl`、`openai-client-tool-search-call-stream.jsonl`…）。测试里用一个假的 `HttpMessageHandler` 喂回这些字节：

```csharp
// AgentChatClientFixtureTests.OpenAIReplay.cs（形状，非原文）
using var http = CreateHttpClient(request =>
{
    requests.Add(JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result).RootElement.Clone());
    return CreateJsonResponse($$"""{"id":"resp_replay","model":"openai/gpt-fixture","output":{{ReplayOutput}}}""");
});
```

关键点：**它同时记录了"发出去的请求"与"收回来的流"**，于是可以双向断言——下游看到的 chunk 序列对不对，**上游发的 body 形状对不对**（字段名、字段顺序、`reasoning` 的位置、`annotations` 是否出现）。

> **本仓的两级回放**（这是本文最实在的产出）：
>
> | 级别 | 输入 | 断言什么 | 现在靠什么 | 该补什么 |
> |---|---|---|---|---|
> | **L1 线路级** | provider 的原始 SSE / JSONL 字节 | **适配器解析 + 出站 body 形状**（`WireShape.*.Tests` 的 6 类协议面） | 上游 `llm-mock-server`（跑一个进程） | 可直接照 aihappey：**假 `HttpMessageHandler` + 录制 `.jsonl`**，不起进程、不进 CI 网络 |
> | **L2 行为级** | dsh 的 `.jsonl` golden | dsh 事件序列与最终消息 | `corpus/` + `Dsh.TestSupport` | 维持现状 |
>
> 两级的**期望值来源**仍然只能有一个：dsh（`corpus/README.md` 的第一条纪律）。aihappey 的 `.jsonl` 是**它的** provider 录音，一条都不能进我们的 `corpus/`——它们只示范"录什么、怎么喂"，不提供"期望是什么"。

### 3.2 投影方向：agent 作为 `IChatClient`（与我们的方向互为对偶）

`AgentChatClient : IChatClient` —— 一个**完整的 agent**（带 MCP 工具、技能、插件、多模型路由）被塞进 `IChatClient` 这个窄接口。于是任何 M.E.AI / MAF 消费者都能把它当"一个模型"用。

对照本仓与参考 D：

| 实现 | 方向 | 表达的是 |
|---|---|---|
| **本仓** `DshAgent : AIAgent` | agent 实现 `AIAgent`（**宽**接口，六个重写点） | "我是一个 agent，生命周期与流式契约由 MAF 定义" |
| `Thalos.NET` | `ChatClientAgent` 是 agent，运行时在**外面**包一层 | "MAF 的 `ChatClientAgent` 就够，我在外面加端口" |
| **`aihappey-agents`** | agent 实现 `IChatClient`（**更窄**的接口） | "我宁可被当成一个模型，这样谁都能用我" |

> **对本仓的用处是校准而不是采纳**：`C025` 决定"MAF 管生命周期、dsh 管回合"，因此 `DshAgent` 必须是 `AIAgent`——这是行为源的约束，不是接口美学。但如果将来要**把 dsh 挂到别人的编排里**（`05-roadmap.md` 的 B6+ 子代理/工作流），`IChatClient` 投影是成本最低的接入面。这个故事记在 `Dsh.Hosting`（可选项目）的理由里，**现在不做**。

### 3.3 共享 `HttpClient` 不许改：凭据按请求绑定

`AgentChatClient` 里有一段"保留但空实现"的方法，是本文第三条值得抄的东西：

```csharp
public void EnsureHeaders()
{
    // Retained for source compatibility. Never mutate a shared HttpClient:
    // credentials and agent identity are applied to individual requests.
}
```

它的 `GetInferenceHeaders` 每次请求现算：`ProviderCredentialHeaders.ForModel(headers, modelId)` 再叠加 `X-Agent-Name`。

> **本仓对应**：`N001`（显式设头、显式版本）与多账号路由（`account-routing.spec.ts` 的移植）。**必须写进 B1 的硬约束**：`Dsh.Ai.DeepSeek` 的凭据绑定在**请求消息**上，不在 `HttpClient` 上——`IHttpClientFactory` + 池化的 `HttpClient` 一旦被 `DefaultRequestHeaders` 改过，多账号就会串号，而且串号是**静默的**（第一次请求成功，第二次换了账号仍成功，只是记到了别人账上）。它还专门有 `AgentChatClientFixtureTests.CredentialIsolation.cs`。

### 3.4 长任务与 SSE 的形状

- `AgentHappey.Async/AsyncResponses/*`：一整套"后台响应"生命周期（`AsyncResponseLifecycle`、`IAsyncResponsesService`、本地队列 worker、Azure 实现、`Disabled` 实现）。**同一接口四种实现**（Local / Azure / Disabled / HeaderAuth 变体）这个切法是可借的。
- `Diagnostics/ChatSseWriter.cs`：SSE 写出器；`StreamingContentMapper.cs`：内容 → 流事件映射。

> 对本仓：`Dsh.Sdk` 的**通知**（JSON-RPC notification）与 ACP 的 `session/cancel` 都需要"长任务的进度流"形状。**借"同一接口、启用/禁用两种实现"的切法**（`DisabledAsyncResponsesService` 是个好东西：能力关闭时不是 `null`，而是一个明确拒绝的实现），不借它的 HTTP 形状。

## 四、五处不能借

| # | 它的东西 | 为什么不能借 |
|---|---|---|
| E1 | **`net11.0` + SDK 11.0.100-rc.1（预发布、`rollForward: disable`）** | **部分采纳（2026-10-31）**：本仓升到 `net11.0` + SDK `11.0.100-rc.3.26522.148`，但**不是**照它的做法——`rollForward: latestPatch`（它 `disable`）、退回去只改两行、且这次升级是用户指令而非「跟预发布渠道能拿到好处」。它把构建可复现性交给 rc 渠道这件事仍**不借** |
| E2 | **无 CPM、版本内联、无 `Directory.Build.props`** | 本仓 CPM + 单一版本源（`N007` 还依赖这一点：`Microsoft.Agents.AI` 必须全局只出现一次）。它每个 csproj 各写一遍版本 |
| E3 | **`NoWarn=OPENAI001;SKEXP0001;MAAIW001;MAAI001`** | `MAAIW001` / `MAAI001` 是 **MAF 的实验性 API 警告**。它靠关警告来用实验面；本仓 `TreatWarningsAsErrors=true` 下这条路不存在。**这是一条真实的差异，不是风格分歧**：它用的 API 我们可能根本不打算用 |
| E4 | **provider 词汇当内部契约**：`Agent` 模型的字段是 `model` / `models` / `instructions` / `owned_by` / `responseFormat` / `tags`，`/v1/responses` 是唯一对外面 | 与 `N005` **正面冲突**。dsh 的内部词汇是 7 类 `ContentBlock` + `StreamEvent`（含 `Partial` 快照与 `index`），M.E.AI 词汇只在适配器边界出现；把 OpenAI Responses 的形状当内部模型，等于**丢掉 dsh 的增量语义**（Responses API 没有 tool-add/remove 块，也没有"每个 chunk 带完整快照"） |
| E5 | **它的 `AgentChatClient` 的流式实现** | 它把 provider 的 Responses 事件流映射成 `IChatClient` 的 update 流。这条路径**不表达 dsh 的截断纪律**（`finish_reason=length` 时整轮工具都不执行）与**三幕剧源序合成**（`C027` / `C030`）。它的目标读者是 OpenAI 兼容客户端，不是逐字节等价的协议实现 |

## 五、方向性对立：协议优先 vs provider 优先

这张表是本文的核心结论，也是本仓每次"要不要为了兼容某个生态而改内部模型"时该回来看的东西。

| 问题 | dsh（本仓跟随） | aihappey-agents |
|---|---|---|
| 谁是权威词汇 | dsh 自己的（`ContentBlock` / `StreamEvent` / 62 种会话事件） | OpenAI Responses 的（`output[]`、`type`、`phase`、`annotations`） |
| 配置是什么 | 插件树（profile / bundle / patch 四层叠加） | agent 定义的 JSON/YAML（字段即 provider 参数） |
| 对外暴露什么 | 自己的 JSON-RPC + ACP；headless 是 stream-json 过程流 | 尽量贴合 OpenAI 的 `/v1/responses`、`/v1/chat/completions`、`/v1/models` |
| 会话是什么 | 追加事件日志（v4、62 事件、迁移链） | 后台响应记录 + 请求上下文 |
| 成功的定义 | 与上游**逐字节**一致 | 与 OpenAI 客户端**可互操作** |
| 适配层在哪 | 边界薄适配（`DshChatClient`），内部一整套 dsh 语义 | 内部**就是**适配层（agent 长得像 chat client） |

> **为什么这张表重要**：两种方向都能做出能用的产品，但它们的**验收标准不可互换**。aihappey 的测试问"客户端能不能正确理解我们的响应"；我们的测试问"我们的响应与 dsh 是否逐字节相同"。前者允许"更好的形状"，后者不允许。
>
> 本仓若哪天开始觉得"用 OpenAI Responses 形状当内部模型更方便"，那就是 `N005` 正在被推翻——**这需要一次显式的用户决策，不能靠代码演进悄悄完成**。

## 六、三借三不借

**借**

1. **借回放的落点**：线路形状测试录 provider 原始字节（`.jsonl`）、用假 `HttpMessageHandler` 喂回，同时断言出站 body 形状。
2. **借凭据纪律**：共享 `HttpClient` 不可变；凭据与身份按请求绑定；并有专门的凭据隔离测试。
3. **借能力关闭的形状**：`Disabled*` 实现（明确拒绝）而不是 `null` 或静默降级——与 `00-reference.md` 的"fail fast 并给明确诊断"同向。

**不借**

1. **不借 TFM / SDK / 打包方式**：本仓已升到 `net11.0`（§186），但**理由不是它**——它的 E1 是「跟预发布 SDK 换新语法」，本仓是用户指令，且落地方式是单点锁定 + 可一行回退；CPM 与打包方式仍不变。
2. **不借内部词汇**：provider 词汇只允许出现在 `Dsh.Ai.DeepSeek` 的 wire 层与 `Dsh.Sdk` 的对外映射，**不得进入 L2–L4 的任何类型**（`N005`）。
3. **不借它的流式与工具循环实现**：截断纪律与三幕剧没有对应物（`C027` / `C030`）。

## 七、同步策略（实现参考 E）

| 项 | 策略 |
|---|---|
| 频率 | 每 **季** `check` 一次（最低优先级：不可构建、方向相反、规模小） |
| 跟进触发条件 | ① 它的 `Fixtures/*/raw/*.jsonl` 出现**新的流形状**（新 provider、新 reasoning 表达）→ 作为"线路形状要考虑哪些变体"的提示，不是语料；② 它记录了新的凭据/流式陷阱；③ MAF 出现 1.26+ 而它先跟进了 |
| 不需要跟进 | 它的产品能力（多 agent 编排、MCP 工具面、Azure 集成、SharePoint 工具） |
| 高危面 | `core/AgentHappey.Tests/Fixtures/*/raw/*.jsonl`（流形状样本）、`ChatClient/AgentChatClient*.cs`（凭据与路由）、`AgentHappey.Common/Models/Agent.cs`（provider 词汇当契约的样本） |
| 已知限制 | **不可独立构建**（缺 `E:\GitHub\aihappey-ai`）。任何引用它的判断都要标注"源码级，非运行验证" |

```bash
python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/aihappey-agents" \
  --dest porting/reference-lock.aihappey.json
```

> **一条自检**：本文没有一条"本仓应当照它改"的行为决策，只有一条"回放该落在哪一层"的方法决策（§3.1）。如果哪天它开始影响 dsh 的行为裁决，那说明"协议优先"这条底线松了——回到 `00-reference.md` 的第一张表重新读一遍。
