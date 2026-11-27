# Octopus：桌面宿主的第一参考（读本，不是依赖）

> `E:/GitHub/Octopus`（`AIDotNet/Octopus`）：跨平台终端管理与 AI 编码智能体工作台。
> .NET **10** / Avalonia **12.2.0** / TKCode.Arc **1.3.1** / NativeAOT，41 个工程，12 个测试工程。
>
> **它是读本，不是依赖**（`00-reference.md` §5.2 同一条纪律）：不引项目、不引包、不共用 DTO。
> 借的是**信息架构、状态呈现、组件组合、测试策略**四件事的形状与判断——不是代码。
> 与 §5.2 的六份参考一样，它只提供"这个位置该长什么样"，不提供"这里该写什么"。

## 为什么它比 TKCode.Arc 更该先读

TKCode.Arc 给的是**控件**；Octopus 给的是**控件怎么被组织成一个能跑智能体的工作台**——而后者
恰好是 P2/P3 真正的工作量所在（`C396`：投影层，不是控件库）。它已经把"ACP 会话在 UI 上长什么样"
这件事做过一遍，而且用的是同一套 Avalonia 12 ＋ TKCode.Arc。

## 一、信息架构（借：导航骨架与实体层级）

它的层级是 **项目／项目组 → 标签 → 会话 → 时间线**，而不是我们默认会写的"会话列表 → 对话"。
差别的实质：**项目是持久的一等实体**，会话是它下面可丢弃的活动；切换项目时后台会话仍在跑。

要借的三条判断：
1. **项目是一等实体，会话不是。** 我们的 `Dsh.Desktop` 如果做"会话列表"起步，后面一定会被
   要求"按项目分组"——那时要重排导航与状态归属。不如一开始就按项目。
2. **双模式不是一个开关，是两个视图共用一个会话。** 它在真终端与 ACP 图形界面间可来回切，
   会话不重建。我们的对应物是 **headless/RPC 与桌面视图共享同一个会话**——这决定 P2 是
   "在进程内挂核心"还是"再开一条会话链路"。答案是必须共用。
3. **分屏与布局按项目记忆。** 不是全局记忆：同一个用户在 A 项目习惯左右分屏、B 项目习惯单栏。
   这条对我们是"布局状态的归属"问题，早定早省事。

## 二、状态呈现（借：封闭事件并集 ＋ `IsReplay`）

`src/Octopus.Acp/Protocol/AcpSessionRuntime.cs` 里最值得抄的是**形状**：

```csharp
public abstract record AcpRuntimeEvent          // 封闭并集，不是松散的 object
{
    public bool IsReplay { get; init; }         // 回放与实时走同一条渲染路径
    public string? SessionId { get; init; }
}

public sealed record AcpTextDeltaEvent(string Channel, string Text, string? MessageId) : AcpRuntimeEvent;
public sealed record AcpToolCallEvent(AcpToolCallUpdate Update) : AcpRuntimeEvent;
public sealed record AcpPlanEvent(IReadOnlyList<AcpPlanEntry> Entries, string? Markdown = null) : AcpRuntimeEvent;
public sealed record AcpUsageEvent(AcpContextUsage Usage) : AcpRuntimeEvent;
// …modes / commands / config / models / title / session-info 各自一个事件
```

三条判断，条条对上我们已有的东西：
1. **事件流是唯一真源，UI 是投影。** 这与本仓"追加日志 → 投影"的模型同构（`S003`）。
   所以我们**不需要为 UI 另造一套状态**：把会话日志的投影喂给视图模型即可。
2. **`IsReplay` 是一个字段，不是一个模式。** 回放与实时共用一条渲染路径，只在少数"要不要动效/
   要不要请求"的地方读它。我们 `C395`（prompt 段）与工具卡片都该按这个形状写。
3. **增量带 `Channel`。** 同一会话可能有"主回答/思考/子代理"多条流；没有 channel 的 `textDelta`
   会让多个 agent 的输出搅在一起——这是本项目最容易在 P3 才发现的坑。

## 三、组件组合（借：卡片与审批的数据形态）

`src/Octopus.App/AgentGui/` 的文件名本身就是一张组合清单：
`AgentGuiTabViewModel` / `AgentGuiTimelineItems` / **`AgentGuiPendingApproval`** / `AgentWorkflowModels`。

- **工具调用卡片**：可折叠 ＋ 内联 Diff。我们的 `ToolResultView` 已经有 8 种卡片
  （`GenericCard`/`TerminalCard`/`DiffCard`/`ReadCard`/`SearchMatches`/`SearchPaths`/`WebSearch`/`WebFetch`），
  与它一一对得上——**这说明 §680 那套卡片设计没错，不用重设计**。
- **审批是一个"待决数据"，不是一次弹窗调用**：`PendingApproval` 作为可持久、可回放的对象存在。
  这正是 `C394`（沙箱升级分支没有提供者）缺的那一块：我们现在只会"拒绝"，没有"挂起等批准"的形态。
  **借这条形态，`C394` 从"没有提供者"变成"缺一个待决对象 + 一张卡片"。**
- **表单问答（elicitation）** 与审批分开：一个是"需要用户填内容"，一个是"需要用户点头"。

## 四、测试策略（借：分层拆工程 ＋ `[AvaloniaFact]`）

- 测试按**关注点**拆工程（`Octopus.Acp.Tests` / `Octopus.App.Tests` / …），不是一个巨型测试工程——
  这与本仓"每个工程一个测试工程"的现状一致，不需要改。
- **App 层用 `[AvaloniaFact]`**（`Avalonia.Headless.XUnit`），并且**不截图比对**：
  断言的是视图模型状态与控件树结构。这与 `C396` 规则③完全一致——**别人也是这么做的**，
  不是我们为了省事降低标准。

## 五、明确不借的

| 不借 | 理由 |
|---|---|
| ACP 协议本身 | 我们走自己的 RPC 契约（`Dsh.Rpc.Contract`）。ACP 只作为**将来**可选对外协议——若要接那 49 款智能体 CLI 再评估，不在 P2 范围 |
| 61 款智能体探测、远程接管、加密中继、JS 插件引擎 | 范围外；且各自都是完整子系统，会把 `Dsh.Desktop` 撑成第二个产品 |
| 它的 `.NET 10` 基线与 `TKCode.Arc 1.3.1` | 我们是 net11.0 ＋ 1.3.2-preview.6。**版本不必对齐**，但**不得共用包/工程**（它是应用程序，不是库） |
| 它的 DTO 与 JSON 上下文 | `AcpProtocolModels` 等是它自己的协议面；抄过来等于把 ACP 变成我们的第二套契约 |

## 六、对 P2 的直接结论

1. **P2 的竖切按"项目 → 会话 → 时间线"三格搭**，不要做"会话列表"起步。
2. **视图模型订阅会话日志的投影**，不新造状态；`IsReplay` 从一开始就进事件记录。
3. **工具卡片直接复用 `ToolResultView` 的 8 种**（已验证与 Octopus 的一一对应）。
4. **审批做成"待决数据 + 卡片"**，同时把 `C394` 的缺口从"没有提供者"改写成"缺待决对象"——
   这是本文件最有价值的一条：它把一个模糊的 gap 变成一个有形状的任务。
