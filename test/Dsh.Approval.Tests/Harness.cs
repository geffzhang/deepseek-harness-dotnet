namespace Dsh.Approval.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>判据用的代理替身（上游 spec 里那个只喂 <c>session.append</c> 与索引读的对象字面量）。</summary>
/// <remarks>
/// <para>
/// <b>它有一份**真的**会话。</b> 上游的替身是自己拼一个 <c>{ seq, eventAt, append }</c> 的假会话；
/// 本仓 <see cref="Session"/> 是封闭类型、<c>Sealed</c>，替身给不出一个"长得像会话"的东西——
/// 于是夹具改用真会话 ＋ 真 <see cref="Session.Append"/>。这不是退让：上游那条 <c>appended</c>
/// 数组要判的东西（谁被写进来了、什么顺序、载荷长什么样）在真会话上照样读得到，
/// 而且顺带把 <see cref="Session.Append"/> 的校验与观察者隔离一起纳入了判据的覆盖。
/// </para>
/// <para>
/// <b>没实现的成员一律抛，不返回空实现。</b> 与 <c>AgentStubs</c> 同一条理由：服务只用到
/// <c>Session</c>（以及 <c>setPolicy</c> 那一处的 <see cref="Inject"/>），别的成员若被安静地实现，
/// "服务其实读了一遍 <c>Status</c>"这种事就永远不会红。<see cref="Inject"/> 是**记下来的**，
/// 因为"这句通知排进下一步且不唤醒"只能由它观察。
/// </para>
/// </remarks>
internal sealed class TestAgent : IAgent
{
    private readonly List<UserMessage> _injected = [];

    /// <summary>造一个代理替身，并把 <paramref name="seed"/> 依次追加进它的会话。</summary>
    /// <param name="rawId">代理 id（同时也是会话 id）。</param>
    /// <param name="seed">要预置的事件；<b>直接用真事件构造</b>，不走 <c>Session.Create</c> 的种子路径。</param>
    public TestAgent(string rawId, params SessionEvent[] seed)
        : this(rawId, Session.Create(new SessionId(rawId)), seed)
    {
    }

    /// <summary>造一个**寄居在别人给的会话上**的代理替身。</summary>
    /// <param name="rawId">代理 id。</param>
    /// <param name="session">已有会话（通常是存储创建的那一份）。</param>
    /// <param name="seed">还要再追加的事件。</param>
    /// <remarks>
    /// <b>会话必须能由外面给进来，不是图省事。</b> 上游那两条"观察者抛错"与"append 失败"
    /// 的判据都要求会话**在存储里**（只有经过存储的会话才挂发布钩子，
    /// 才有一条 <c>session/event</c> 可监听）。替身自己造会话的话，那两条判据会退化成
    /// "构造一个异常再断言它被吞了"。
    /// </remarks>
    public TestAgent(string rawId, Session session, params SessionEvent[] seed)
    {
        Id = new SessionId(rawId);
        Session = session;
        foreach (var @event in seed)
        {
            Session.Append(@event);
        }

        Ctx = new Context();
    }

    /// <inheritdoc />
    public SessionId Id { get; }

    /// <inheritdoc />
    public AgentOptions Options { get; init; } = new();

    /// <inheritdoc />
    public Session Session { get; }

    /// <inheritdoc />
    public IInbox Inbox => throw new NotSupportedException("the approval seam never reads the inbox");

    /// <inheritdoc />
    public AgentStatus Status => AgentStatus.Idle;

    /// <inheritdoc />
    public Context Ctx { get; }

    /// <summary>被 <see cref="Inject"/> 排进下一步的消息，按调用顺序。</summary>
    public IReadOnlyList<UserMessage> Injected => _injected;

    /// <inheritdoc />
    public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
        throw new NotSupportedException("the approval seam never cancels an agent");

    /// <inheritdoc />
    public Task WhenIdleAsync() => throw new NotSupportedException("the approval seam never waits for idle");

    /// <inheritdoc />
    public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
        throw new NotSupportedException("the approval seam never runs maintenance");

    /// <inheritdoc />
    public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
        throw new NotSupportedException("the approval seam injects, it never sends to a queue bound");

    /// <inheritdoc />
    public void Followup(UserMessage message) =>
        throw new NotSupportedException("the approval seam injects, it never queues a followup turn");

    /// <inheritdoc />
    public void Steer(UserMessage message) =>
        throw new NotSupportedException("the approval seam injects, it never steers");

    /// <inheritdoc />
    public void Inject(UserMessage message) => _injected.Add(message);
}

/// <summary>装配夹具：上游 <c>mounted()</c> / <c>promptMounted()</c> / <c>fakeAgent()</c> / <c>sessionAgent()</c> 的对等物。</summary>
internal static class Harness
{
    /// <summary>上游 <c>requestOf</c> 的默认工具名。</summary>
    public const string DefaultTool = "echo";

    /// <summary>挂审批服务（上游 <c>mounted()</c>，不含 <c>systemPrompt</c>）。</summary>
    /// <param name="policy">部署默认策略；<see langword="null"/> 表示不写这一项，交给 schema 的缺省。</param>
    /// <returns>装配好的上下文。</returns>
    public static async Task<Context> MountedAsync(ApprovalPolicy? policy = null)
    {
        var ctx = new Context();
        await ctx.Plugin(ApprovalService.Plugin, ConfigOf(policy)).AwaitAsync();
        return ctx;
    }

    /// <summary>挂 <c>systemPrompt</c> ＋ 审批服务（上游 <c>promptMounted()</c>）。</summary>
    /// <param name="policy">部署默认策略。</param>
    /// <returns>装配好的上下文。</returns>
    /// <remarks>
    /// <b>提示词服务先挂。</b> 顺序在这里是判据的一部分：服务构造时若看得见它就走"同步贡献"那条路，
    /// 看不见就走延迟注入（`C294` 的处置）。两条路的可观察结果必须一样，而"一样"要靠
    /// <see cref="ApprovalPolicyTests"/> 里那个**反方向**的用例（后挂提示词）来判。
    /// </remarks>
    public static async Task<Context> PromptMountedAsync(ApprovalPolicy? policy = null)
    {
        var ctx = new Context();

        // 本仓的 SystemPrompt 没有 Plugin 入口：构造器就是装载点（它自己 Provide 服务）。
        _ = new PromptService(ctx, new SystemPromptConfig());
        await ctx.Plugin(ApprovalService.Plugin, ConfigOf(policy)).AwaitAsync();
        return ctx;
    }

    /// <summary>取审批服务。</summary>
    /// <param name="ctx">装配好的上下文。</param>
    /// <returns>服务。</returns>
    public static ApprovalService Approval(Context ctx) =>
        Assert.IsType<ApprovalService>(ctx.Get<ApprovalService>(ApprovalService.ServiceName));

    /// <summary>取提示词服务。</summary>
    /// <param name="ctx">装配好的上下文。</param>
    /// <returns>服务。</returns>
    public static PromptService Prompt(Context ctx) =>
        Assert.IsType<PromptService>(ctx.Get<PromptService>(PromptService.ServiceName));

    /// <summary>造一个**停在打开的回合里**的代理（上游 <c>fakeAgent()</c> 的默认种子）。</summary>
    /// <param name="rawId">id。</param>
    /// <returns>替身。</returns>
    public static TestAgent Agent(string rawId = "agent") =>
        new(rawId, new TurnStartEvent(1), UserMessage("seed"));

    /// <summary>造一个**从没开过回合**的代理（上游 <c>fakeAgent([])</c>）。</summary>
    /// <param name="rawId">id。</param>
    /// <returns>替身。</returns>
    public static TestAgent IdleAgent(string rawId = "idle") => new(rawId);

    /// <summary>造一个**回合已经关掉**的代理（上游 <c>fakeAgent([turn/start, turn/end])</c>）。</summary>
    /// <param name="rawId">id。</param>
    /// <returns>替身。</returns>
    public static TestAgent ClosedAgent(string rawId = "closed") =>
        new(rawId, new TurnStartEvent(1), new TurnEndEvent(1, new CompletedTurnEnd()));

    /// <summary>造一条 <c>user/message</c> 事件（替身种子里的"无关事件"）。</summary>
    /// <param name="text">正文。</param>
    /// <returns>事件。</returns>
    public static UserMessageEvent UserMessage(string text) =>
        new(Messages.CreateUserMessage([new TextBlock(text)])) { SurfaceOp = SurfaceOp.Append };

    /// <summary>造一个待决请求（上游 <c>requestOf</c>）。</summary>
    /// <param name="agent">提问的代理。</param>
    /// <param name="toolName">工具名。</param>
    /// <param name="callId">工具调用 id；<see langword="null"/> 表示提问方没有。</param>
    /// <param name="reason">人读原因；<see langword="null"/> 表示没给。</param>
    /// <param name="signal">取消信号。</param>
    /// <returns>请求。</returns>
    public static ApprovalRequest Request(
        IAgent agent,
        string toolName = DefaultTool,
        string? callId = null,
        string? reason = null,
        AbortSignal? signal = null) =>
        new()
        {
            Agent = agent,
            ToolName = toolName,
            CallId = callId is null ? null : new ToolCallId(callId),
            Reason = reason,
            Signal = signal,
        };

    /// <summary>取会话里 <c>approval/</c> 一族的事件（审计那一对 ＋ 策略覆盖）。</summary>
    /// <param name="session">会话。</param>
    /// <param name="fromSeq">从哪个位置开始取；用来跳过夹具的种子事件。</param>
    /// <returns>按日志顺序排列的审批事件。</returns>
    public static IReadOnlyList<SessionEvent> Audit(Session session, int fromSeq = 0) =>
        session.SnapshotEvents(new SessionLogOffset(fromSeq))
            .Where(@event => @event.Type.StartsWith("approval/", StringComparison.Ordinal))
            .ToArray();

    /// <summary>挂会话存储 ＋ 审批服务（上游那两条"观察者抛错"/"append 失败"的判据要的装配）。</summary>
    /// <returns>上下文与存储。</returns>
    /// <remarks>
    /// <b>只有经过存储的会话才挂发布钩子。</b> 上游那两条判据都 <c>ctx.plugin(SessionStore)</c>，
    /// 不是为了 <c>ctx.sessions.create</c> 这个便利，而是因为 <c>session/event</c> 的容纳
    /// 与告警<b>住在存储里</b>。
    /// </remarks>
    public static async Task<(Context Ctx, SessionStore Store)> StoreMountedAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(ApprovalService.Plugin, ConfigOf(null)).AwaitAsync();
        return (ctx, Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName)));
    }

    /// <summary>把一个代理替身挂到已有会话上（不追加任何种子事件）。</summary>
    /// <param name="rawId">代理 id。</param>
    /// <param name="session">已有会话。</param>
    /// <returns>替身。</returns>
    public static TestAgent Over(string rawId, Session session) => new(rawId, session);

    /// <summary>装一个只收警告的去处（上游 <c>vi.spyOn(ctx.logger, 'warn')</c>）。</summary>
    /// <param name="ctx">上下文。</param>
    /// <returns>已挂上的去处。</returns>
    public static RecordingSink WatchWarnings(Context ctx)
    {
        var sink = new RecordingSink();
        ctx.Logger.AddSink(sink);
        return sink;
    }

    /// <summary>把瀑布的 <c>next</c> 从监听器参数里取出来（它是参数数组的最后一格）。</summary>
    /// <param name="args">监听器收到的参数。</param>
    /// <returns>推进链的委托。</returns>
    public static Func<object?> Next(object?[] args) => (Func<object?>)args[^1]!;

    /// <summary>把配置拼成交给插件装载的字典（上游 <c>mounted({ policy })</c>）。</summary>
    /// <param name="policy">策略；<see langword="null"/> 表示不写这一项。</param>
    /// <returns>配置字典。</returns>
    public static Dictionary<string, object?> ConfigOf(ApprovalPolicy? policy)
    {
        var config = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (policy is { } value)
        {
            config["policy"] = ApprovalPolicies.ToWire(value);
        }

        return config;
    }

    /// <summary>装配主体（上游 <c>{ agent }</c> 那个只回答"哪个会话"的对象）。</summary>
    /// <param name="session">装配主体驱动的会话。</param>
    /// <returns>主体。</returns>
    internal sealed class Subject(Session session) : IPromptSubject
    {
        /// <inheritdoc />
        public Session Session { get; } = session;
    }
}

/// <summary>只收警告的日志去处（上游 <c>ctx.logger.warn</c> 的替身）。</summary>
internal sealed class RecordingSink : ILogSink
{
    private readonly List<string> _messages = [];

    /// <summary>收到的警告文案，按到达顺序。</summary>
    public IReadOnlyList<string> Messages
    {
        get
        {
            lock (_messages)
            {
                return [.. _messages];
            }
        }
    }

    /// <inheritdoc />
    public void Write(LogEntry entry)
    {
        if (entry.Level != LogLevel.Warning)
        {
            return;
        }

        lock (_messages)
        {
            _messages.Add(entry.Message);
        }
    }
}
