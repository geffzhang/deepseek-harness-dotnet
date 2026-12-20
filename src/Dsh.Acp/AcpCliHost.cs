namespace Dsh.Acp;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Attachment.Local;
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
    /// <param name="sessionsRoot">
    /// §1076：会话持久化根目录（上游 base bundle 的 <c>session-persistence-jsonl</c> 一行，
    /// <c>root: dshHomePath('sessions')</c>）；随 <paramref name="installAgentFactory"/> 一起
    /// 装进最小链。省略时不装持久化后端（resume 仍明确报未配置）。
    /// </param>
    /// <param name="attachmentConfig">
    /// §1093：本地附件存储配置（上游 base bundle 的 <c>attachment-local</c> 一行）；省略走默认
    /// （<c>DSH_HOME/attachments/v1</c>）。它必须在 <c>LlmRuntime</c> 之前挂载。
    /// </param>
    public static async Task<int> RunAsync(
        Context? context = null,
        Stream? input = null,
        Stream? output = null,
        AcpProcessHostOptions? options = null,
        bool installAgentFactory = false,
        string? sessionsRoot = null,
        AttachmentLocalConfig? attachmentConfig = null)
    {
        var ownsContext = context is null;
        var ctx = context ?? new Context();
        Fiber? factoryFiber = null;
        try
        {
            await InstallRequiredServicesAsync(ctx, attachmentConfig).ConfigureAwait(false);

            if (installAgentFactory)
            {
                factoryFiber = await AgentFactoryBootstrap.InstallAsync(ctx, sessionsRoot).ConfigureAwait(false);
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
    /// 把 §1071 的两个工厂调用点默认接到真工厂（§1074 起经 <see cref="AcpSession"/> 组合并接管句柄）；
    /// 调用方已显式给的委托优先，不被覆盖。
    /// </summary>
    /// <remarks>公开给判据直接观察接线后果。</remarks>
    public static AcpProcessHostOptions WireFactory(
        AcpProcessHostOptions? options,
        Context ctx,
        AgentRegistry agents)
    {
        options ??= new AcpProcessHostOptions();
        // §1084/§1094：宿主默认挂真 MCP 客户端插件（连接 + 工具同步 + 卸载释放 + 图片准入）；
        // 显式给的端点优先；默认插件把 §1094 的选项（传输工厂、重连、时钟、图片准入）透传进挂载。
        var mcpPlugin = options.McpPlugin ?? AcpMcpPluginHost.Create(options.McpPluginOptions);
        return options with
        {
            // 把实际生效的插件回填到选项里：宿主与各调用点看到的是同一份接线结果。
            McpPlugin = mcpPlugin,
            // §1096：请求取消随会话创建/恢复原样传给真工厂（桥成 agents.create/resume 的 signal）。
            AgentCreator = options.AgentCreator ?? (async (sessionId, cwd, agentOptions, mcpServers, selection, cancellationToken) =>
                await AcpSession.CreateAsync(
                    ctx, agents, sessionId, cwd, agentOptions, mcpServers, mcpPlugin, selection, cancellationToken)
                    .ConfigureAwait(false)),
            AgentResumer = options.AgentResumer ?? (async (sessionId, cwd, agentOptions, mcpServers, selection, cancellationToken) =>
                await AcpSession.ResumeAsync(
                    ctx, agents, sessionId, cwd, agentOptions, mcpServers, mcpPlugin, selection, cancellationToken)
                    .ConfigureAwait(false)),
        };
    }

    /// <summary>装 ACP 插件声明必需的两个核心服务与本地附件存储；顺序固定，缺一个就 fail loud。</summary>
    private static async Task InstallRequiredServicesAsync(Context ctx, AttachmentLocalConfig? attachmentConfig)
    {
        // §1093：上游 acp profile = base bundle + acp-app；base bundle 的 attachment-local 一行
        // 必须在 LlmRuntime 之前挂（后者缺席时会放占位服务，同作用域不能再 Provide）。
        _ = LocalAttachmentStore.Install(ctx, attachmentConfig);
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync().ConfigureAwait(false);
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync().ConfigureAwait(false);
    }
}
