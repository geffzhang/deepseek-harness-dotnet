namespace Dsh.Acp;

using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// ACP 薄入口：把 <c>dsh --profile acp</c> 接受档直接装成进程级 ACP 桥。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>packages/bundle/acp-app</c> 在 profile 树里发布 <c>acpAppStartup</c>，
/// <c>packages/acp/acp</c> 再用 <c>process.stdin/stdout</c> 建连接。本仓的 profile 树仍缺
/// base bundle 的大批插件表，所以本类不假装整棵树已可用：它只装 ACP 桥声明必需的两个服务
/// （<c>sessions</c> / <c>agents</c>），再把调用方给的两端流交给 <see cref="AcpProcessHost"/>。
/// </para>
/// <para>
/// <b>这是真 stdio 入口，不是全量 profile 启动。</b> 生产路径默认接标准输入/输出；
/// headless 判据注入内存流。§1053 起 acp-app 补丁层的 sessionListPageSize/personaPrefix，
/// §1054 起的 provider/model（经部署事实决定 initialize 图片能力位）、§1055 起的会话初始路由，
/// 以及 §1056 起同一配置投影成的 agentOptions，都由
/// <see cref="AcpProfileConfig.UpstreamAcpApp"/> 经 <see cref="AcpProcessHost"/> 真接到桥；
/// prompt 执行器、图片目录、用量事实与模型目录仍按宿主接缝注入，这里不替宿主造业务能力。
/// </para>
/// </remarks>
public static class AcpCliHost
{
    /// <summary>
    /// 跑一次 ACP 进程入口，输入 EOF 后排空在途响应再返回 0；输入失败时原样上抛。
    /// </summary>
    /// <param name="context">宿主上下文；为空时自建并在结束时拆掉。</param>
    /// <param name="input">进程输入；为空时接标准输入。</param>
    /// <param name="output">进程输出；为空时接标准输出。</param>
    /// <param name="options">宿主业务接缝，原样转给桥。</param>
    /// <param name="installAgentFactory">
    /// §1072：是否在本入口装上游 base bundle 的 <c>agent-loop</c> 一行（真工厂），并把 §1071 的
    /// create/resume 工厂调用点接到 <see cref="AgentRegistry.CreateAsync"/> /
    /// <see cref="AgentRegistry.ResumeAsync"/>。缺省 false 保持薄入口只装两个必需服务；
    /// 判据与生产 profile 各自显式打开。
    /// </param>
    public static async Task<int> RunAsync(
        Context? context = null,
        Stream? input = null,
        Stream? output = null,
        AcpProcessHostOptions? options = null,
        bool installAgentFactory = false)
    {
        var ownsContext = context is null;
        var ctx = context ?? new Context();
        Fiber? factoryFiber = null;
        try
        {
            await InstallRequiredServicesAsync(ctx).ConfigureAwait(false);

            if (installAgentFactory)
            {
                factoryFiber = await AgentFactoryBootstrap.InstallAsync(ctx).ConfigureAwait(false);
                var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
                    ?? throw new InvalidOperationException("agent factory bootstrap did not register the agents service");
                options = WireFactory(options, ctx, agents);
            }

            await using var host = new AcpProcessHost(
                ctx,
                input ?? Console.OpenStandardInput(),
                output ?? Console.OpenStandardOutput(),
                options);
            await host.WaitForExitAsync().ConfigureAwait(false);
            await host.Runtime.Host.DrainAsync().ConfigureAwait(false);
            return 0;
        }
        finally
        {
            // 工厂 fiber 的寿命跟着宿主上下文：本入口自建 ctx 时一起拆；
            // 调用方拥有 ctx 时由它决定何时撤工厂（判据据此在返回后观察真造出的活代理）。
            if (ownsContext)
            {
                if (factoryFiber is not null)
                {
                    await factoryFiber.DisposeAsync().ConfigureAwait(false);
                }
                await ctx.Fiber.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 把 §1071 的两个工厂调用点默认接到真工厂；调用方已显式给的委托优先，不被覆盖。
    /// </summary>
    /// <remarks>公开给判据直接观察接线后果（resume 端到端受 close 不撤活代理的 gate 阻挡）。</remarks>
    public static AcpProcessHostOptions WireFactory(
        AcpProcessHostOptions? options,
        Context ctx,
        AgentRegistry agents)
    {
        options ??= new AcpProcessHostOptions();
        return options with
        {
            AgentCreator = options.AgentCreator ?? (async (sessionId, cwd, agentOptions) =>
            {
                _ = await agents.CreateAsync(
                    ctx,
                    new CreateAgentOptions
                    {
                        SessionId = new SessionId(sessionId),
                        Meta = new SessionCreationMeta { Cwd = cwd },
                        AgentOptions = agentOptions,
                        Setup = SelectionSetup(agentOptions),
                    }).ConfigureAwait(false);
            }),
            AgentResumer = options.AgentResumer ?? (async (sessionId, cwd, agentOptions) =>
            {
                _ = await agents.ResumeAsync(
                    ctx,
                    new ResumeAgentOptions
                    {
                        ResumeSessionId = new SessionId(sessionId),
                        AgentOptions = agentOptions,
                        Setup = SelectionSetup(agentOptions),
                    }).ConfigureAwait(false);
            }),
        };
    }

    /// <summary>
    /// §1073：上游 <c>AcpSession.create/resume</c> 的工厂 <c>setup</c> 回调里
    /// <c>modelControl.install(agentCtx)</c> 一格——在 agent 的两个 id 发布<b>之前</b>把选择装进
    /// agent 作用域，使该会话的提示词装配写 provider/model 变量、请求改写走所选路由。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 上游装的是会话级可变选择（<c>set_config</c> 之后下一次请求跟着换路由）。本仓按最小真接
    /// 一刀只装 profile 投影出的初始选择：它由 agentOptions 构造，装配那一刻快照进
    /// <see cref="ModelSelectionRef.Assembled"/>，于是"初始路由进 agent 作用域"这条可观察后果成立。
    /// 会话级的后续可变联动仍由宿主 <c>AcpModelControl</c> 那条线负责，不在本格。
    /// </para>
    /// <para>
    /// install 句柄挂到 agentCtx 的 effect 上，随 agent 拆除幂等释放；与 <c>ModelSelectionInstaller</c>
    /// 内部三个监听器同寿命，不重复释放。
    /// </para>
    /// </remarks>
    private static AgentSetup? SelectionSetup(AgentOptions? agentOptions)
    {
        if (agentOptions is null
            || agentOptions.Provider is null
            || agentOptions.Model is null)
        {
            return null;
        }

        var selection = new ModelSelectionRef
        {
            Current = new ModelSelection
            {
                Provider = agentOptions.Provider,
                Model = agentOptions.Model,
                ReasoningEffort = agentOptions.ReasoningEffort,
            },
        };
        return (agentCtx, _agent) =>
        {
            var installed = ModelSelectionInstaller.Install(agentCtx, selection);
            _ = agentCtx.Effect(
                () => new Effect.Disposer(() =>
                {
                    installed.Dispose();
                    return ValueTask.CompletedTask;
                }),
                "acp.selection.setup");
            return Task.FromResult<IAgentSetupCommit?>(null);
        };
    }

    /// <summary>装 ACP 插件声明必需的两个核心服务；顺序固定，缺一个就 fail loud。</summary>
    private static async Task InstallRequiredServicesAsync(Context ctx)
    {
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync().ConfigureAwait(false);
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync().ConfigureAwait(false);
    }
}
