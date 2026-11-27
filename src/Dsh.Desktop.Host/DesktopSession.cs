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
/// <b>视图只拿到这个对象，不拿到 <c>Context</c>。</b> 它把"建代理、发消息、收事件"三件事
/// 封在一个具名对象里，窗口只需 `SendAsync(text)` 与 `Events()`——
/// 这样"界面显示了什么"仍然能在不起核心的判据里钉住（`RenderEvents` 吃的是一支值列表）。
/// </para>
/// <para>
/// <b>懒建代理。</b> 启动时不建：真机没有配置模型时，用户仍该看见工作区与工具；
/// 而且建代理会在会话日志里留下 `turn/start` 之前的那些事件，把它们算进第一句话的时间线会多出噪声。
/// </para>
/// </remarks>
public sealed class DesktopSession
{
    private readonly Context _ctx;
    private readonly string _workspace;
    private readonly string _provider;
    private readonly string _model;

    /// <summary>这个会话在桌面里的稳定身份。</summary>
    public string Id { get; }
    private readonly object _gate = new();
    private readonly List<DesktopTurnEvent> _events = [];
    private AgentHandle? _handle;
    private DesktopTurnRunner? _runner;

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
        session._runner.Replay(handle.Agent.Session.SnapshotEvents());
        session._events.AddRange(session._runner.Events());
        return session;
    }

    /// <summary>到目前为止的整条时间线（按到达序）。</summary>
    /// <returns>快照。</returns>
    public IReadOnlyList<DesktopTurnEvent> Events()
    {
        lock (_gate)
        {
            return _events.ToArray();
        }
    }

    /// <summary>发一句，并把这一轮新产生的事件追加到时间线。</summary>
    /// <param name="text">用户正文。</param>
    /// <returns>这一轮收敛。</returns>
    public async Task SendAsync(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);

        if (_runner is null)
        {
            var agents = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
                ?? throw new InvalidOperationException("agents is not mounted; desktop cannot start a session");

            var handle = await agents.CreateAsync(_ctx, new CreateAgentOptions
            {
                // 核心会话身份与桌面身份分开：桌面 id 是给人看的标签，核心 id 是日志/投影的键。
                SessionId = new SessionId($"desk-{Id}"),
                AgentOptions = new AgentOptions { Provider = _provider, Model = _model },
                Meta = new SessionCreationMeta { Cwd = _workspace },
            }).ConfigureAwait(false);

            _handle = handle;
            _runner = new DesktopTurnRunner(_ctx, handle.Agent);
        }

        var before = _runner.Events().Count;
        await _runner.SendAsync(text).ConfigureAwait(false);

        // 只追加**这一轮**新增的：下一轮 `runner.Events()` 会带着上一轮的旧事件，
        // 全量并进去会让时间线出现两份第一轮（而用户看到的是"我问一句它答了两遍"）。
        var fresh = _runner.Events().Skip(before).ToArray();
        lock (_gate)
        {
            _events.AddRange(fresh);
        }
    }
}
