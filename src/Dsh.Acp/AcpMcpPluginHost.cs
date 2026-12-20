namespace Dsh.Acp;

using System.Runtime.CompilerServices;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Scope;
using Dsh.Tools;
using ModelContextProtocol.Client;

/// <summary>真 MCP 客户端插件的可选接缝（上游 <c>apply(ctx, config)</c> 的注入点）。</summary>
/// <param name="TransportFactory">替代官方 SDK 传输工厂的接缝；缺席走 stdio／HTTP 真传输。</param>
public sealed record AcpMcpPluginOptions
{
    /// <summary>替代官方 SDK 传输工厂的接缝；缺席走 stdio／HTTP 真传输。</summary>
    public Func<AcpMcpClientConfig, IClientTransport>? TransportFactory { get; init; }

    /// <summary>
    /// 替代默认 <see cref="Task.Delay(int, CancellationToken)"/> 的重连等待接缝
    /// （毫秒、取消信号）；缺席走真实延迟。
    /// </summary>
    public Func<int, CancellationToken, Task>? ReconnectDelay { get; init; }

    /// <summary>监督器时钟（连接稳定窗口）；缺席走 <see cref="TimeProvider.System"/>。</summary>
    public TimeProvider? TimeProvider { get; init; }

    /// <summary>
    /// 单次关闭屏障的上限毫秒（上游 <c>GENERATION_CLOSE_TIMEOUT_MS = 5_000</c>）。
    /// </summary>
    public int GenerationCloseTimeoutMs { get; init; } = 5_000;

    /// <summary>
    /// 工具结果图片准入的宿主服务（上游插件上下文上的 <c>attachments</c>／<c>llm</c>
    /// 与执行身份路由）；§1094 起缺席时由挂载端点从 agent 作用域的 <c>attachments</c>／<c>llm</c>
    /// 服务自动派生，显式给的值优先。
    /// </summary>
    public AcpMcpImageAdmissionServices? ImageAdmission { get; init; }
}

/// <summary>
/// 真 MCP 客户端插件：把一条已校验的连接配置接成「预约命名空间 → 监督连接与工具世代 →
/// 响应重连／<c>list_changed</c> → 卸载释放」（上游 <c>dsh-mcp-client/src/index.ts::apply</c>
/// 与本仓 <see cref="AcpSession.ComposeSetup"/> 的挂载端点）。
/// </summary>
/// <remarks>
/// <para>
/// <b>§1084 收挂载骨架，§1085 收连接监督器本体，§1086 收服务端上下文注入。</b> 上游
/// <c>apply</c> 把 <c>registerServerContext</c>（<c>mcpResources</c>／<c>systemPrompt</c>）
/// 装进同一个 fiber：命名空间预约、真连接、初始工具同步、断线重连循环、<c>listChanged</c>
/// 刷新、资源与归属指令发布以及卸载释放现在都已落在同一条挂载路径上。
/// </para>
/// <para>
/// <b>命名空间的归属按作用域而不是按进程。</b> 上游 <c>scopeOf(ctx) ?? ctx.root</c> 的等价物是
/// <see cref="ScopeGraph.Of"/>（本仓作用域键沿 <see cref="Context.Parent"/> 继承）；两个 Agent
/// 因此可以各挂同名服务，同一 Agent 内的重复声明则在第一个实例之前就被拒，先挂的那个不受影响。
/// 预约在插件实例存续期间一直持有（**包括首连失败后由监督器继续重连的状态**），直到 fiber 卸载。
/// </para>
/// <para>
/// <b>首连失败按 <c>failOnStartupError</c> 分流。</b> 为 true 时连接／工具同步的任何失败都让
/// 挂载失败（消息对齐上游 <c>initial connection or tool synchronization failed</c>，原异常作
/// InnerException），工具、预约与连接一并回滚；为 false 时记错误日志后返回，监督器按重连策略
/// 继续在后台重试（工具在重连同步成功前不注册）。
/// </para>
/// <para>
/// <b>卸载走 effect 与 <c>internal/plugin</c> 两条路径，共用同一个 <see cref="Lazy{T}"/>。</b>
/// 两条路径都导向监督器的 <see cref="AcpMcpConnectionSupervisor.DisposeAsync"/>：停掉重连、
/// 关闭当前连接、等在途尝试与同步链静默，再注销全部工具并释放命名空间预约。上游在 fiber
/// 卸载时还会先发 <c>internal/plugin</c> 以释放仍在启动握手中的连接请求，本仓保留同一顺序。
/// </para>
/// </remarks>
public static class AcpMcpPluginHost
{
    private static readonly object ReservationGate = new();
    private static readonly ConditionalWeakTable<object, HashSet<string>> Reservations = new();

    /// <summary>造一个可直接交给 <see cref="AcpSession.CreateAsync"/>／宿主选项的挂载端点。</summary>
    /// <param name="options">传输工厂、重连等待与时钟等可选接缝。</param>
    /// <returns>每次调用挂载一条服务配置的委托。</returns>
    public static AcpMcpPlugin Create(AcpMcpPluginOptions? options = null) =>
        (agentCtx, config) => MountAsync(agentCtx, config, options);

    /// <summary>
    /// 挂载一条服务配置：预约命名空间 → 启动连接监督器 → 等首连尝试落定（失败按
    /// <c>failOnStartupError</c> 抛错或记日志）→ 挂卸载效果。
    /// </summary>
    /// <param name="agentCtx">拥有客户端与工具的 agent 作用域。</param>
    /// <param name="config">已由 <see cref="AcpMcp"/> 校验的客户端配置。</param>
    /// <param name="options">传输工厂、重连等待与时钟等可选接缝。</param>
    /// <returns>首连与初始同步结束（或按 <c>failOnStartupError</c> 记录失败）后完成。</returns>
    /// <exception cref="InvalidOperationException">
    /// 同一作用域里服务名已被占用，或首连失败且配置要求致命失败。
    /// </exception>
    public static async ValueTask MountAsync(
        Context agentCtx,
        AcpMcpClientConfig config,
        AcpMcpPluginOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(agentCtx);
        ArgumentNullException.ThrowIfNull(config);

        // 上游在预约之前解析重连策略：程序化构造的错配置先让本实例失败，不动已有实例。
        var policy = AcpMcpClient.ResolveReconnectPolicy(
            config.Reconnect, $"mcp-client({config.ServerName}): reconnect");

        var owner = ScopeGraph.Of(agentCtx) ?? agentCtx.Root;
        Reserve(owner, config.ServerName);

        var effectiveOptions = options ?? new AcpMcpPluginOptions();
        if (effectiveOptions.ImageAdmission is null)
        {
            // §1094：上游 resolveImageAdmission 在工具执行时读 ctx.get('attachments')／ctx.get('llm')；
            // 本仓在挂载端点从 agent 作用域解析一次真服务快照（作用域继承宿主服务），显式选项优先。
            effectiveOptions = effectiveOptions with
            {
                ImageAdmission = AcpHostImageAdmission.FromServices(
                    agentCtx.Get<AttachmentStore>(AttachmentStore.ServiceName, strict: false),
                    agentCtx.Get<LlmRuntime>(LlmRuntime.ServiceName, strict: false)),
            };
        }

        var state = new StopState();
        var stop = new Lazy<Task>(
            () => StopAsync(owner, config.ServerName, state),
            LazyThreadSafetyMode.ExecutionAndPublication);

        IEffectHandle? connectionEffect = null;
        IEffectHandle? unloadListener = null;
        AcpMcpConnectionSupervisor? supervisor = null;
        AcpMcpServerContextHandles? contextHandles = null;
        AcpMcpConnectionOutcome? outcome;
        try
        {
            // effect 与卸载监听都在等连接之前挂上：启动请求卡住时 fiber 卸载也能先关传输。
            connectionEffect = agentCtx.Effect(
                () => new Effect.Disposer(() => new ValueTask(stop.Value)),
                "mcp-client.connection");
            unloadListener = agentCtx.Events.On(
                agentCtx,
                "internal/plugin",
                args => args.Length > 0 && ReferenceEquals(args[0], agentCtx.Fiber) && agentCtx.Fiber.Uid is null
                    ? stop.Value
                    : null,
                global: true);

            var tools = agentCtx.Get<ToolRuntime>(ToolRuntime.ServiceName, strict: false)
                ?? throw new InvalidOperationException("mcp-client: tools service is not available");
            supervisor = new AcpMcpConnectionSupervisor(
                agentCtx, config, policy, effectiveOptions, tools);
            if (!state.TryAttach(supervisor))
            {
                await supervisor.DisposeAsync().ConfigureAwait(false);
                return;
            }

            // 上游在 `startConnection` 之后立刻 `registerServerContext`：资源提供者与字面
            // 归属指令随插件 fiber 存在；服务缺席时注入等待，不报错。两条注入在启动失败
            // 回滚时随监督器一起撤下。
            var connection = supervisor;
            contextHandles = AcpMcpServerContext.Register(
                agentCtx,
                config.ServerName,
                connection.Resources,
                () => connection.Instructions);

            outcome = await supervisor.Ready.ConfigureAwait(false);
            if (state.IsStopped)
            {
                // 卸载已经接管这次挂载：等待中的首连失败属于取消，不再按启动失败报告。
                await RollbackAsync(
                    owner,
                    config.ServerName,
                    connectionEffect,
                    unloadListener,
                    contextHandles,
                    supervisor).ConfigureAwait(false);
                return;
            }
        }
        catch (Exception error)
        {
            await RollbackAsync(
                owner,
                config.ServerName,
                connectionEffect,
                unloadListener,
                contextHandles,
                supervisor).ConfigureAwait(false);
            if (config.FailOnStartupError)
            {
                throw new InvalidOperationException(
                    $"mcp-client({config.ServerName}): initial connection or tool synchronization failed",
                    error);
            }

            agentCtx.Logger.Log(
                LogLevel.Error,
                $"mcp-client({config.ServerName}): initial connection or tool synchronization failed: {error.Message}");
            return;
        }

        if (outcome.Error is not null)
        {
            if (config.FailOnStartupError)
            {
                await RollbackAsync(
                    owner,
                    config.ServerName,
                    connectionEffect,
                    unloadListener,
                    contextHandles,
                    supervisor).ConfigureAwait(false);
                throw new InvalidOperationException(
                    $"mcp-client({config.ServerName}): initial connection or tool synchronization failed",
                    outcome.Error);
            }

            // 非致命首连失败：监督器保留并进入重连循环；这里只留一条可检索的启动错误。
            agentCtx.Logger.Log(
                LogLevel.Error,
                $"mcp-client({config.ServerName}): initial connection or tool synchronization failed: {outcome.Error.Message}");
        }
    }

    private static void Reserve(object owner, string serverName)
    {
        lock (ReservationGate)
        {
            if (!Reservations.TryGetValue(owner, out var names))
            {
                names = new HashSet<string>(StringComparer.Ordinal);
                Reservations.Add(owner, names);
            }

            if (!names.Add(serverName))
            {
                throw new InvalidOperationException(
                    $"mcp-client: serverName \"{serverName}\" is already in use by another mcp-client instance — pick a unique serverName in cordis.yml");
            }
        }
    }

    private static void Release(object owner, string serverName)
    {
        lock (ReservationGate)
        {
            if (Reservations.TryGetValue(owner, out var names))
            {
                _ = names.Remove(serverName);
            }
        }
    }

    private sealed class StopState
    {
        private readonly object _gate = new();
        private int _stopped;
        private AcpMcpConnectionSupervisor? _supervisor;

        public bool IsStopped
        {
            get
            {
                lock (_gate)
                {
                    return _stopped != 0;
                }
            }
        }

        public bool TryAttach(AcpMcpConnectionSupervisor supervisor)
        {
            ArgumentNullException.ThrowIfNull(supervisor);
            lock (_gate)
            {
                if (_stopped != 0)
                {
                    return false;
                }

                _supervisor = supervisor;
                return true;
            }
        }

        public AcpMcpConnectionSupervisor? BeginStop()
        {
            lock (_gate)
            {
                _stopped = 1;
                var supervisor = _supervisor;
                _supervisor = null;
                return supervisor;
            }
        }
    }

    private static async Task StopAsync(object owner, string serverName, StopState state)
    {
        var supervisor = state.BeginStop();
        try
        {
            if (supervisor is not null)
            {
                await supervisor.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            Release(owner, serverName);
        }
    }

    private static async Task RollbackAsync(
        object owner,
        string serverName,
        IEffectHandle? connectionEffect,
        IEffectHandle? unloadListener,
        AcpMcpServerContextHandles? contextHandles,
        AcpMcpConnectionSupervisor? supervisor)
    {
        if (contextHandles is not null)
        {
            await contextHandles.DisposeAsync().ConfigureAwait(false);
        }

        if (unloadListener is not null)
        {
            await unloadListener.DisposeAsync().ConfigureAwait(false);
        }

        if (connectionEffect is not null)
        {
            // effect 的 disposer 就是 stop：它负责停监督器并释放命名空间预约。
            await connectionEffect.DisposeAsync().ConfigureAwait(false);
        }

        if (supervisor is not null)
        {
            await supervisor.DisposeAsync().ConfigureAwait(false);
        }

        Release(owner, serverName);
    }
}
