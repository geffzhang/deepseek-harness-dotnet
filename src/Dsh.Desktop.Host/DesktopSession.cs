namespace Dsh.Desktop.Host;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// 一个桌面会话（`C399` / P2.3）：第一句话才建代理，之后每句话都走同一个代理与同一条时间线。
/// </summary>
/// <remarks>
/// <para>
/// <b>视图只拿到这个对象，不拿到 <c>Context</c>。</b> 它把"建代理、发消息、收事件"
/// 封在一个具名对象里；窗口通过 <see cref="StreamAsync"/> 订阅实时流，
/// 也能用 <see cref="Events"/>／<see cref="Timeline"/> 取历史快照。
/// </para>
/// <para>
/// <b>懒建代理。</b> 启动时不建：真机没有配置模型时，用户仍该看见工作区与工具；
/// 而且建代理会在会话日志里留下 `turn/start` 之前的那些事件，把它们算进第一句话的时间线会多出噪声。
/// </para>
/// <para>
/// <b>实时流在回合进行中发事件。</b> 旧实现等 `SendAsync` 收敛后才从 runner 复制全量列表，
/// 测试/界面因此只能看到"一轮结束后的结果"。现在 runner 每收到一支就发布一支，
/// 会话统一编号、保留快照、再扇出给订阅者。
/// </para>
/// </remarks>
public sealed class DesktopSession : IDesktopApprovalDetails
{
    private readonly Context _ctx;
    private readonly string _workspace;
    private readonly string _provider;
    private readonly string _model;
    private readonly DesktopEventStream _stream = new();
    private AgentHandle? _handle;
    private DesktopTurnRunner? _runner;
    private readonly SemaphoreSlim _admission = new(1, 1);
    private Task? _closing;

    /// <summary>这个会话在桌面里的稳定身份。</summary>
    public string Id { get; }

    /// <summary>从一个装好的宿主创建会话。</summary>
    /// <param name="boot">启动结果。</param>
    /// <param name="provider">模型提供方路由（缺省是桌面部署那条）。</param>
    /// <param name="model">模型名。</param>
    /// <param name="id">桌面侧的身份；缺省生成一个新的。</param>
    public DesktopSession(
        DesktopBootResult boot, string provider = "desktop", string model = "desktop", string? id = null)
    {
        ArgumentNullException.ThrowIfNull(boot);
        ArgumentException.ThrowIfNullOrEmpty(provider);
        ArgumentException.ThrowIfNullOrEmpty(model);

        Id = string.IsNullOrEmpty(id) ? $"session-{Guid.NewGuid():N}" : id;
        _ctx = boot.Context;
        _workspace = boot.Workspace;
        _provider = provider;
        _model = model;
    }

    /// <summary>
    /// 从持久化会话恢复出一个桌面会话（`C403`）：身份来自盘上的头，**不新建代理**。
    /// </summary>
    /// <param name="boot">装好的宿主。</param>
    /// <param name="coreId">盘上的会话 id。</param>
    /// <param name="desktopId">桌面侧的标签。</param>
    /// <param name="provider">模型提供方路由。</param>
    /// <param name="model">模型名。</param>
    /// <returns>已经带着历史时间线的会话。</returns>
    public static async Task<DesktopSession> RestoreAsync(
        DesktopBootResult boot,
        SessionId coreId,
        string desktopId,
        string provider,
        string model)
    {
        ArgumentNullException.ThrowIfNull(boot);
        var agents = boot.Context.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?? throw new InvalidOperationException("agents is not mounted; desktop cannot resume a session");
        var handle = await agents.ResumeAsync(boot.Context, new ResumeAgentOptions
        {
            ResumeSessionId = coreId,
            AgentOptions = new AgentOptions { Provider = provider, Model = model },
        }).ConfigureAwait(false);

        var session = new DesktopSession(boot, provider, model, desktopId);
        session._handle = handle;
        session._runner = new DesktopTurnRunner(boot.Context, handle.Agent);

        // ⚠️ 先回放再挂实时发布口：回放不是"新的实时事件"，不能让后来的订阅者收到两遍。
        session._runner.Replay(handle.Agent.Session.SnapshotEvents());
        foreach (var evt in session._runner.Events()) session._stream.Publish(evt);
        session.Attach(session._runner);
        return session;
    }

    /// <summary>到目前为止的整条时间线（按到达序）。</summary>
    /// <returns>快照；调用方改动它不会影响会话。</returns>
    public IReadOnlyList<DesktopTurnEvent> Events()
    {
        return _stream.Snapshot().Select(envelope => envelope.Event).ToArray();
    }

    /// <summary>带序号的历史快照；序号连续即表示没有丢事件或重事件。</summary>
    public IReadOnlyList<DesktopStreamEvent> Timeline() => _stream.Snapshot();

    /// <summary>
    /// 聊天侧拥有的审批明细（§1217，上游 <c>ui-chat</c> 的 <c>ApprovalCommand</c>）：
    /// 在当前会话的聊天快照（事件流）里找与 <paramref name="callId"/> 关联、仍在运行的
    /// 工具调用并解析其参数里的 <c>command</c>；实时与回放走同一条流。
    /// </summary>
    /// <param name="callId">待决票据关联的工具调用标识。</param>
    /// <returns>命令文本；没有关联运行中调用或参数没有命令时为 <see langword="null"/>。</returns>
    public string? DetailFor(string callId) =>
        DesktopApprovalCommand.DetailFor(Events(), callId);

    /// <summary>订阅实时事件；默认先把历史快照按序投递给这个订阅者。</summary>
    /// <param name="onNext">每条事件的回调。</param>
    /// <param name="onError">异常结束回调。</param>
    /// <param name="onCompleted">正常结束回调。</param>
    /// <param name="replayHistory">是否先投递历史快照。</param>
    /// <param name="cancellationToken">取消后结束订阅。</param>
    /// <returns>退订句柄。</returns>
    public IDisposable Subscribe(
        Action<DesktopStreamEvent> onNext,
        Action<Exception>? onError = null,
        Action? onCompleted = null,
        bool replayHistory = true,
        CancellationToken cancellationToken = default) =>
        _stream.Subscribe(onNext, onError, onCompleted, replayHistory, cancellationToken);

    /// <summary>异步枚举事件流；提前退出枚举即退订。</summary>
    /// <param name="replayHistory">是否先投递历史快照。</param>
    /// <param name="cancellationToken">取消枚举。</param>
    public IAsyncEnumerable<DesktopStreamEvent> StreamAsync(
        bool replayHistory = true,
        CancellationToken cancellationToken = default) =>
        _stream.StreamAsync(replayHistory, cancellationToken);

    /// <summary>
    /// 发一句。事件在回合进行中就发布；返回的 Task 仍表示这一轮完整收敛。
    /// </summary>
    /// <param name="text">用户正文。</param>
    /// <param name="cancellationToken">取消等待并给这一轮补一支 <see cref="DesktopTurnEvent.Canceled"/>。</param>
    /// <exception cref="OperationCanceledException">等待被取消。</exception>
    public async Task SendAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);

        var before = -1;
        Task? turn = null;
        try
        {
            await _admission.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_closing is not null, this);
                if (_runner is null)
                {
                    var agents = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
                        ?? throw new InvalidOperationException("agents is not mounted; desktop cannot start a session");
                    _handle = await agents.CreateAsync(_ctx, new CreateAgentOptions
                    {
                        SessionId = new SessionId($"desk-{Id}"),
                        AgentOptions = new AgentOptions { Provider = _provider, Model = _model },
                        Meta = new SessionCreationMeta { Cwd = _workspace },
                    }).ConfigureAwait(false);
                    _runner = new DesktopTurnRunner(_ctx, _handle.Agent);
                    Attach(_runner);
                }

                before = _stream.Snapshot().Count;
                turn = _runner.SendAsync(text);
            }
            finally { _admission.Release(); }

            await turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            try { _handle?.Agent.Cancel(new UserAgentCancel()); }
            catch { /* 取消失败也要让订阅收口，不能把原取消异常换掉 */ }
            if (before >= 0) PublishTerminalIfMissing(before, new DesktopTurnEvent.Canceled());
            throw;
        }
        catch (Exception error)
        {
            if (before >= 0)
            {
                PublishTerminalIfMissing(
                    before, new DesktopTurnEvent.Failed(error.GetType().Name, error.Message));
            }

            throw;
        }
    }

    /// <summary>停止接收输入，等待本会话的后代清理完毕，再释放父代理；不关闭共享宿主。</summary>
    public async Task CloseAsync()
    {
        Task closing;
        await _admission.WaitAsync().ConfigureAwait(false);
        try { closing = _closing ??= CloseCoreAsync(); }
        finally { _admission.Release(); }
        await closing.ConfigureAwait(false);
    }

    private void Attach(DesktopTurnRunner runner) => runner.Published += OnRunnerEvent;

    private void Detach(DesktopTurnRunner runner) => runner.Published -= OnRunnerEvent;

    private void OnRunnerEvent(DesktopTurnEvent evt) => _stream.Publish(evt);

    private void PublishTerminalIfMissing(int before, DesktopTurnEvent terminal)
    {
        var hasTerminal = _stream.Snapshot()
            .Skip(before)
            .Any(envelope => envelope.Event is DesktopTurnEvent.Completed
                or DesktopTurnEvent.Canceled
                or DesktopTurnEvent.Failed);
        if (!hasTerminal) _stream.Publish(terminal);
    }

    private async Task CloseCoreAsync()
    {
        if (_handle is not { } handle)
        {
            _stream.Complete();
            return;
        }

        var failures = new List<Exception>();
        async Task Attempt(Func<Task> stage)
        {
            try { await stage().ConfigureAwait(false); }
            catch (Exception error) { failures.Add(error); }
        }

        await Attempt(() =>
        {
            handle.Agent.Cancel(new UserAgentCancel());
            return handle.Agent.WhenIdleAsync();
        }).ConfigureAwait(false);
        await Attempt(() => _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!
            .DrainDescendantsAsync([handle.Agent])).ConfigureAwait(false);
        await Attempt(() => _ctx.Get<SessionStore>(SessionStore.ServiceName)!
            .FlushAsync(handle.Agent.Session)).ConfigureAwait(false);
        await Attempt(handle.Dispose).ConfigureAwait(false);
        if (_runner is { } runner)
        {
            Detach(runner);
            runner.Unsubscribe();
            _runner = null;
        }

        _handle = null;
        if (failures.Count == 0) _stream.Complete();
        else if (failures.Count == 1)
        {
            _stream.Fault(failures[0]);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failures[0]);
        }
        else
        {
            var aggregate = new AggregateException(failures);
            _stream.Fault(aggregate);
            throw aggregate;
        }
    }
}
