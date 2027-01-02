namespace Dsh.Desktop.Host;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// 一轮对话的运行与投影（`C399` / P2.2b）：发一句，把核心的真实事件收成
/// <see cref="DesktopTurnEvent"/> 那五支。
/// </summary>
/// <remarks>
/// <para>
/// <b>它不另造一套事件源。</b> 文本增量来自 `agent/assistant-stream` 的实时帧，
/// 工具调用／回执来自 `session/event` 的持久事件，回合结束来自 `TurnEndEvent`。
/// 三者都是核心已经在发的东西——这里只做订阅与收窄，不在视图侧"猜"发生了什么。
/// </para>
/// <para>
/// <b>卡片走的是执行时那一份定义。</b> `ToolRuntime.Get(name, scope)` 与派发共用同一张可见表，
/// 再用它的 `PresentResult` 把 `ToolResultEvent.Meta` 收窄成卡片；
/// 自己按 `name == "read"` 造一张 `ReadCard` 会在工具换了呈现方式时静默画错。
/// </para>
/// </remarks>
public sealed class DesktopTurnRunner
{
    private readonly IAgent _agent;
    private readonly ToolRuntime _tools;
    private readonly object _gate = new();
    private readonly List<DesktopTurnEvent> _events = [];
    private readonly Queue<DesktopTurnEvent> _pending = [];
    private bool _draining;
    // ⚠️ `ToolResultEvent` 自己**不带工具名**——它只有 `ToolCallId`。名字与原始参数都要从
    //    先前那条 `ToolCallEvent` 借；存两份而不是只存名字，是为了卡片与执行共用同一份参数文本。
    private readonly Dictionary<string, (string Name, string Arguments)> _callsById = new(StringComparer.Ordinal);
    // 订阅本身是 IDisposable：cordis 的事件句柄和小扇出的退订句柄都要在这里收着。
    private readonly List<IDisposable> _subscriptions = [];

    /// <summary>
    /// 每条新事件按到达序发布一次；会话层据此做实时扇出。
    /// </summary>
    /// <remarks>
    /// 回调在专用排空循环里、锁外调用：既保证并发 Append 也按入队序发布，
    /// 又不让 UI 回调在核心事件总线锁内重入。
    /// </remarks>
    public event Action<DesktopTurnEvent>? Published;

    /// <summary>挂到一个活代理上。</summary>
    /// <param name="ctx">启动上下文（从这里读 `tools` 服务）。</param>
    /// <param name="agent">已经发布的代理。</param>
    public DesktopTurnRunner(Context ctx, IAgent agent)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(agent);

        _agent = agent;
        _tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)
            ?? throw new InvalidOperationException("desktop turn runner requires the tools service");

        // ⚠️ 三个订阅都按**身份**过滤：一个进程里可以同时有多个代理，而事件总线是共享的。
        // 漏掉过滤的表现不是报错，而是"这一轮显示出了另一轮的文本"——那比空白更难查。
        _subscriptions.Add(ctx.On(AgentEventNames.AssistantStream, args =>
        {
            if (args[0] is not AgentAssistantStreamPayload payload || !ReferenceEquals(payload.Agent, agent))
            {
                return null;
            }

            switch (payload.Frame)
            {
                case AssistantStreamFrame.Started started:
                    Append(new DesktopTurnEvent.StreamStarted(started.Turn, started.Step));
                    break;
                case AssistantStreamFrame.Delta delta when delta.Chunk is TextDeltaChunk text:
                    Append(new DesktopTurnEvent.TextDelta(text.Text));
                    break;
            }

            return null;
        }));

        // 审批桥在**工具执行之前**发待决对象；这一支不来自会话事件，得单独接。
        if (ctx.Get<DesktopApprovalFeed>(DesktopApprovalFeed.ApprovalFeedServiceName, strict: false)
            is { } approvalFeed)
        {
            _subscriptions.Add(approvalFeed.Subscribe(Append));
        }

        _subscriptions.Add(ctx.On(SessionStore.EventEvent, args =>
        {
            if (args.Length < 2 || !ReferenceEquals(args[0], agent.Session) || args[1] is not SessionEvent evt)
            {
                return null;
            }

            switch (evt)
            {
                case UserMessageEvent user:
                    Append(new DesktopTurnEvent.UserText(string.Concat(
                        user.Message.Content.OfType<TextBlock>().Select(block => block.Text))));
                    break;
                case ToolCallEvent call:
                    _callsById[call.CallId.Value] = (call.Name, call.Arguments);
                    Append(new DesktopTurnEvent.ToolCall(call.Name, call.Arguments, CallIdText(call.CallId)));
                    break;
                case ToolResultEvent result:
                    var callRecord = CallOf(result);
                    Append(new DesktopTurnEvent.ToolResult(
                        callRecord.Name, CardOf(result, callRecord, agent), CallIdText(result.Message.ToolCallId)));
                    break;
                case TurnEndEvent:
                    Append(new DesktopTurnEvent.Completed());
                    break;
            }

            return null;
        }));
    }

    /// <summary>
    /// 把**已落盘的历史事件**投影成与实时完全相同的那几支（`C403`）。
    /// </summary>
    /// <param name="events">会话日志里的事件（按落盘序）。</param>
    /// <remarks>
    /// ⚠️ **回放与实时共用 `CardOf` 与同一支封闭并集**，不做第二套渲染：
    /// 两套渲染迟早会在某一张卡片上分岔，而症状是"重开后这张卡长得不一样"。
    /// 状态事件不投影——时间线是给人看"做了什么"，不是日志转储；用户消息要投影（§704）。
    /// </remarks>
    public void Replay(IEnumerable<SessionEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        foreach (var evt in events)
        {
            switch (evt)
            {
                case UserMessageEvent user:
                    Append(new DesktopTurnEvent.UserText(string.Concat(
                        user.Message.Content.OfType<TextBlock>().Select(block => block.Text))));
                    break;
                case ToolCallEvent call:
                    _callsById[call.CallId.Value] = (call.Name, call.Arguments);
                    Append(new DesktopTurnEvent.ToolCall(call.Name, call.Arguments, CallIdText(call.CallId)));
                    break;
                case ToolResultEvent result:
                    var callRecord = CallOf(result);
                    Append(new DesktopTurnEvent.ToolResult(
                        callRecord.Name, CardOf(result, callRecord, _agent), CallIdText(result.Message.ToolCallId)));
                    break;
                case AssistantMessageEvent assistant:
                    foreach (var block in assistant.Message.Content)
                    {
                        if (block is TextBlock text)
                        {
                            Append(new DesktopTurnEvent.TextDelta(text.Text));
                        }
                    }

                    break;
                case TurnEndEvent:
                    Append(new DesktopTurnEvent.Completed());
                    break;
            }
        }
    }

    /// <summary>发一句，并等到这一轮安顿下来。</summary>
    /// <param name="text">用户正文。</param>
    /// <returns>这一轮收敛。</returns>
    public async Task SendAsync(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        _agent.Followup(Messages.CreateUserMessage([new TextBlock(text)]));
        await _agent.WhenIdleAsync().ConfigureAwait(false);
    }

    /// <summary>到目前为止收到的事件（按到达序）。</summary>
    /// <returns>快照；调用方改动它不会影响这一轮。</returns>
    public IReadOnlyList<DesktopTurnEvent> Events()
    {
        lock (_gate)
        {
            return _events.ToArray();
        }
    }

    /// <summary>把一次回执的持久元数据收窄成卡片。</summary>
    /// <param name="result">落盘的工具回执事件。</param>
    /// <param name="call">它回答的那次调用（名字只在这里）。</param>
    /// <param name="agent">观察作用域（与执行时同一张可见表）。</param>
    /// <returns>卡片；没有呈现回调时为 <see langword="null"/>。</returns>
    private ToolResultView? CardOf(
        ToolResultEvent result, (string Name, string Arguments) call, IAgent agent)
    {
        var definition = _tools.Get(call.Name, agent);
        if (definition?.PresentResult is null)
        {
            return null;
        }

        // ⚠️ **必须把落盘的原始 JSON 解析回参数对象。** `DefineTool` 给 `PresentResult` 套了一层
        //    `Validate(args)`：参数不合法时它**软退化成 null**，而不是抛。于是"传了原始 JSON 字符串"
        //    的表现恰好是"卡片为空"——一个和"meta 丢了"完全相同的症状。
        //    `JsonNodes.From` 与执行路径用的是同一套 JSON→对象规则（整数读成 long）。
        var args = string.IsNullOrEmpty(call.Arguments)
            ? null
            : JsonNodes.From(JsonNode.Parse(call.Arguments));
        return definition.PresentResult(
            args,
            new ToolResult([], result.Error is not null, result.Meta));
    }

    /// <summary>工具调用标识进事件（§1217）：缺席或空 id 归一成 <see langword="null"/>。</summary>
    private static string? CallIdText(ToolCallId callId) => callId.IsEmpty ? null : callId.Value;

    /// <summary>按回执里的 call id 找回那次调用。</summary>
    /// <param name="result">回执事件。</param>
    /// <returns>调用名与原始参数；找不到时给一对空值（那意味着日志不完整）。</returns>
    private (string Name, string Arguments) CallOf(ToolResultEvent result) =>
        _callsById.TryGetValue(result.Message.ToolCallId.Value, out var call)
            ? call
            : (string.Empty, string.Empty);

    internal void Unsubscribe()
    {
        foreach (var subscription in _subscriptions) subscription.Dispose();
        _subscriptions.Clear();
    }

    private void Append(DesktopTurnEvent evt)
    {
        lock (_gate)
        {
            _events.Add(evt);
            _pending.Enqueue(evt);
            if (_draining) return;
            _draining = true;
        }

        Drain();
    }

    private void Drain()
    {
        while (true)
        {
            DesktopTurnEvent evt;
            lock (_gate)
            {
                if (_pending.Count == 0)
                {
                    _draining = false;
                    return;
                }

                evt = _pending.Dequeue();
            }

            var handler = Published;
            if (handler is null) continue;
            try
            {
                handler(evt);
            }
            catch
            {
                // 单个视图订阅者不能把核心事件总线打断；会话流自己负责隔离订阅者异常。
            }
        }
    }
}
