namespace Dsh.Acp;

using System.Runtime.CompilerServices;
using Dsh.Cordis;
using Dsh.Scope;
using Dsh.Tools;
using ModelContextProtocol.Client;

/// <summary>真 MCP 客户端插件的可选接缝（上游 <c>apply(ctx, config)</c> 的注入点）。</summary>
/// <param name="TransportFactory">替代官方 SDK 传输工厂的接缝；缺席走 stdio／HTTP 真传输。</param>
public sealed record AcpMcpPluginOptions
{
    /// <summary>替代官方 SDK 传输工厂的接缝；缺席走 stdio／HTTP 真传输。</summary>
    public Func<AcpMcpClientConfig, IClientTransport>? TransportFactory { get; init; }
}

/// <summary>
/// 真 MCP 客户端插件：把一条已校验的连接配置接成「连接 → 工具同步 → 作用域内注册 → 卸载释放」
/// （上游 <c>dsh-mcp-client/src/index.ts::apply</c> 与本仓 <see cref="AcpSession.ComposeSetup"/>
/// 的挂载端点）。
/// </summary>
/// <remarks>
/// <para>
/// <b>§1084 只收挂载这一格。</b> 上游 <c>apply</c> 还把 <c>registerServerContext</c>
/// （<c>mcpResources</c>／<c>systemPrompt</c>）和 <c>startConnection</c> 的重连监督循环／
/// <c>listChanged</c> 刷新装进同一个 fiber；本片只落命名空间预约、真连接、初始工具同步、
/// 卸载释放与首连失败处置，断线重连与服务端上下文注入留后续刀。
/// </para>
/// <para>
/// <b>命名空间的归属按作用域而不是按进程。</b> 上游 <c>scopeOf(ctx) ?? ctx.root</c> 的等价物是
/// <see cref="ScopeGraph.Of"/>（本仓作用域键沿 <see cref="Context.Parent"/> 继承）；两个 Agent
/// 因此可以各挂同名服务，同一 Agent 内的重复声明则在第一个实例之前就被拒，先挂的那个不受影响。
/// </para>
/// <para>
/// <b>首连失败按 <c>failOnStartupError</c> 分流。</b> 为 true 时连接／工具同步的任何失败都让
/// 挂载失败（消息对齐上游 <c>initial connection or tool synchronization failed</c>，原异常作
/// InnerException），工具、预约与连接一并回滚；为 false 时记错误日志后返回，不留下半个连接。
/// 初始工具同步在上游也按这一位选择 <c>throw</c>/<c>contain</c> 的注册冲突处置，这里照搬。
/// </para>
/// <para>
/// <b>卸载走 effect 与 <c>internal/plugin</c> 两条路径，共用同一个 <see cref="Lazy{T}"/>。</b>
/// 当前管线下任意一条都足以停掉连接，另一条是上游对应的备份路径；而 <c>generation</c> 的
/// disposer 服务的是将来的 <c>listChanged</c> 换代（fiber 卸载时作用域层自带撤销），首挂
/// 判据无法单独分辨它。两处都保留，变异脚本不硬造重复判据。
/// </para>
/// </remarks>
public static class AcpMcpPluginHost
{
    private static readonly object ReservationGate = new();
    private static readonly ConditionalWeakTable<object, HashSet<string>> Reservations = new();

    /// <summary>造一个可直接交给 <see cref="AcpSession.CreateAsync"/>／宿主选项的挂载端点。</summary>
    /// <param name="options">传输工厂等可选接缝。</param>
    /// <returns>每次调用挂载一条服务配置的委托。</returns>
    public static AcpMcpPlugin Create(AcpMcpPluginOptions? options = null) =>
        (agentCtx, config) => MountAsync(agentCtx, config, options);

    /// <summary>挂载一条服务配置：预约命名空间 → 真连接 → 初始工具同步 → 挂卸载效果。</summary>
    /// <param name="agentCtx">拥有客户端与工具的 agent 作用域。</param>
    /// <param name="config">已由 <see cref="AcpMcp"/> 校验的客户端配置。</param>
    /// <param name="options">传输工厂等可选接缝。</param>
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
        _ = AcpMcpClient.ResolveReconnectPolicy(
            config.Reconnect, $"mcp-client({config.ServerName}): reconnect");

        var owner = ScopeGraph.Of(agentCtx) ?? agentCtx.Root;
        Reserve(owner, config.ServerName);

        AcpMcpConnection? connection = null;
        IReadOnlyDictionary<string, Action>? generation = null;
        var state = new StopState();
        var stop = new Lazy<Task>(
            () => StopAsync(owner, config.ServerName, connection, generation, state),
            LazyThreadSafetyMode.ExecutionAndPublication);

        IEffectHandle? connectionEffect = null;
        IEffectHandle? unloadListener = null;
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

            connection = await AcpMcpClient.ConnectAsync(
                config, options?.TransportFactory).ConfigureAwait(false);
            if (Volatile.Read(ref state.Stopped) != 0)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                return;
            }

            var tools = agentCtx.Get<ToolRuntime>(ToolRuntime.ServiceName, strict: false)
                ?? throw new InvalidOperationException("mcp-client: tools service is not available");
            var registered = await AcpMcpToolBridge.SyncToolsAsync(
                connection,
                tools,
                agentCtx,
                new AcpMcpToolBridgeOptions
                {
                    ServerName = config.ServerName,
                    ToolCallTimeoutMs = config.ToolCallTimeoutMs,
                    RegistrationFailure = config.FailOnStartupError
                        ? AcpMcpRegistrationFailure.Throw
                        : AcpMcpRegistrationFailure.Contain,
                }).ConfigureAwait(false);
            if (Volatile.Read(ref state.Stopped) != 0)
            {
                foreach (var dispose in registered.Values)
                {
                    dispose();
                }
            }
            else
            {
                generation = registered;
            }
        }
        catch (Exception error)
        {
            await RollbackAsync(
                owner, config.ServerName, connection, connectionEffect, unloadListener).ConfigureAwait(false);

            if (config.FailOnStartupError)
            {
                throw new InvalidOperationException(
                    $"mcp-client({config.ServerName}): initial connection or tool synchronization failed",
                    error);
            }

            agentCtx.Logger.Log(
                LogLevel.Error,
                $"mcp-client({config.ServerName}): initial connection or tool synchronization failed: {error.Message}");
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
        public int Stopped;
    }

    private static async Task StopAsync(
        object owner,
        string serverName,
        AcpMcpConnection? connection,
        IReadOnlyDictionary<string, Action>? generation,
        StopState state)
    {
        if (Interlocked.Exchange(ref state.Stopped, 1) != 0)
        {
            return;
        }

        if (generation is not null)
        {
            foreach (var dispose in generation.Values)
            {
                dispose();
            }
        }

        if (connection is not null)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        Release(owner, serverName);
    }

    private static async Task RollbackAsync(
        object owner,
        string serverName,
        AcpMcpConnection? connection,
        IEffectHandle? connectionEffect,
        IEffectHandle? unloadListener)
    {
        if (unloadListener is not null)
        {
            await unloadListener.DisposeAsync().ConfigureAwait(false);
        }

        if (connectionEffect is not null)
        {
            await connectionEffect.DisposeAsync().ConfigureAwait(false);
        }

        if (connection is not null)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        Release(owner, serverName);
    }
}
