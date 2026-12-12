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
这件事做过一遍，而且用的是同一套 Avalonia 12 ＋ TKCode.Arc。这里借鉴的是 Octopus 自己的 ACP
图形界面经验，**不意味着上游 DeepSeek Harness 桌面通过 ACP/SDK 连接核心**，也不决定本仓桌面与核心的进程边界。

## 一、信息架构（借：导航骨架与实体层级）

它的层级是 **项目／项目组 → 标签 → 会话 → 时间线**，而不是我们默认会写的"会话列表 → 对话"。
差别的实质：**项目是持久的一等实体**，会话是它下面可丢弃的活动；切换项目时后台会话仍在跑。

要借的三条判断：
1. **项目是一等实体，会话不是。** 我们的 `Dsh.Desktop` 如果做"会话列表"起步，后面一定会被
   要求"按项目分组"——那时要重排导航与状态归属。不如一开始就按项目。
2. **Octopus 的双模式是两个视图共用一个会话，这是它自己的交互模型。** 它在真终端与 ACP
   图形界面间可来回切，会话不重建；这可以启发会话切换与视图状态设计，但不能推导出本仓
   headless/RPC 与桌面必须共享同一个会话，也不能据此决定进程边界。上游 DeepSeek Harness
   桌面通过本机子进程和 IPC 启动 Host；本仓 Avalonia 则经 `Dsh.Desktop.Host` 在桌面进程内装配核心，
   使用桌面自己的 `DesktopSession`。两者都不是 Avalonia 通过 ACP/SDK 远程调用核心。
3. **分屏与布局按项目记忆。** 不是全局记忆：同一个用户在 A 项目习惯左右分屏、B 项目习惯单栏。
   这条对我们是"布局状态的归属"问题，早定早省事。

## 二、状态呈现（借：封闭事件并集 ＋ 回放/实时共用投影）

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

有三条可借鉴的原则，但实现形状要以本仓当前边界为准：
1. **持久化事件是事实来源，UI 消费投影。** 本仓仍以追加会话日志为持久化真相（`S003`）；
   `DesktopEventStream` 是每个 `DesktopSession` 的实时交付与历史快照投影，不替代会话日志。
   视图消费 `DesktopTurnEvent`，不直接依赖核心 `Context`。
2. **回放与实时共用渲染路径。** Octopus 在事件上带 `IsReplay`；本仓 §1014 的 `DesktopStreamEvent`
   带会话内递增 `Sequence`，订阅时用 `replayHistory` 选择是否先投历史快照，并没有 `IsReplay` 字段。
   当前快照与实时事件进入同一订阅队列、沿同一追加路径处理；若将来 UI 行为确需区分两者，再显式扩展事件元数据，不要假定字段已经存在。
3. **多路输出需要来源身份。** Octopus 的 `Channel` 能区分主回答、思考等输出；本仓当前
   `DesktopTurnEvent` 没有 `Channel`，而是按会话隔离事件流并按 Agent 身份筛选核心事件。
   若未来在同一时间线并行呈现多个 agent/channel，应先增加并测试明确的来源标识，不能把各路增量混合。

## 三、组件组合（借：卡片与审批的数据形态）

`src/Octopus.App/AgentGui/` 的文件名本身就是一张组合清单：
`AgentGuiTabViewModel` / `AgentGuiTimelineItems` / **`AgentGuiPendingApproval`** / `AgentWorkflowModels`。

- **工具调用卡片**：可折叠 ＋ 内联 Diff。我们的 `ToolResultView` 已经有 8 种卡片
  （`GenericCard`/`TerminalCard`/`DiffCard`/`ReadCard`/`SearchMatches`/`SearchPaths`/`WebSearch`/`WebFetch`），
  与它一一对得上——**这说明 §680 那套卡片设计没错，不用重设计**。
- **审批是一个"待决数据"，不是一次弹窗调用**：`PendingApproval` 作为可持久、可回放的对象存在。
  这条形态曾帮助定位本仓缺口；目前沙箱升级审批 `C394` 已由 §691 关闭，待决/结算事件与时间线卡片
  `C402` 已由 §692 关闭。Octopus 在这里仍是形态参考，不是尚待实现的任务。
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
| Octopus 的 ACP 协议与 DTO | 不复制它的 wire contract 或 `AcpProtocolModels`。本仓自己的 RPC、SDK/ACP 契约按 B5 独立维护；Avalonia 当前通过进程内 `Dsh.Desktop.Host` 使用核心，不通过 ACP/SDK 调用。 |
| 61 款智能体探测、远程接管、加密中继、JS 插件引擎 | 范围外；且各自都是完整子系统，会把 `Dsh.Desktop` 撑成第二个产品 |
| 它的 `.NET 10` 基线与 `TKCode.Arc 1.3.1` | 我们是 net11.0 ＋ 1.3.2-preview.6。**版本不必对齐**，但**不得共用包/工程**（它是应用程序，不是库） |
| 它的 DTO 与 JSON 上下文 | `AcpProtocolModels` 等是它自己的协议面；抄过来等于把 ACP 变成我们的第二套契约 |

## 六、对本仓桌面设计的结论与落地状态

1. **竖切按"项目 → 会话 → 时间线"三格组织**；项目/会话切换与恢复已在 §694–§702 落地。
2. **视图订阅桌面会话服务的投影，不接触核心 `Context`。** 当前链路为
   `Dsh.Desktop → Dsh.Desktop.Host → 核心`；`DesktopHost` 在桌面进程内经 `Boot.RunAsync` 装配，
   桌面拥有自己的会话与事件流，不是与 CLI/RPC 共用一个活会话，也不是远程 ACP/SDK 调用。
3. **实时与历史复用同一条时间线追加路径。** §1014 已落地 `DesktopEventStream`：
   每会话独立、有序序号、可选择先重放历史，并向订阅者实时扇出；Avalonia 收到 `TextDelta` 后增量更新
   同一行。宿主判据 89/89、窗口判据 9/9，`Dsh.slnx` 冷构建零警告、零错误。
4. **工具卡片复用 `ToolResultView` 的呈现类型；审批使用待决/结算事件与卡片。**
   `C394`/`C402` 已关闭，不再列作待办。

以上是桌面应用服务与交互骨架的落地，不代表完整 Avalonia 视觉移植已完成。`client/ui-primitives`
近期新增的纯规则/投影也仍需按具体界面切片接入和验证；B5 SDK/ACP 是独立协议面，不是开始桌面 UI
开发的前置条件。详见 `03-acceptance.md` §691–§704、§1014。
