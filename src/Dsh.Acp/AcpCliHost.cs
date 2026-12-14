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
    public static async Task<int> RunAsync(
        Context? context = null,
        Stream? input = null,
        Stream? output = null,
        AcpProcessHostOptions? options = null)
    {
        var ownsContext = context is null;
        var ctx = context ?? new Context();
        try
        {
            await InstallRequiredServicesAsync(ctx).ConfigureAwait(false);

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
            if (ownsContext)
            {
                await ctx.Fiber.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>装 ACP 插件声明必需的两个核心服务；顺序固定，缺一个就 fail loud。</summary>
    private static async Task InstallRequiredServicesAsync(Context ctx)
    {
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync().ConfigureAwait(false);
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync().ConfigureAwait(false);
    }
}
