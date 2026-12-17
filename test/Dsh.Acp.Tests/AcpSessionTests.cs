namespace Dsh.Acp.Tests;

using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// §1074 判据：<see cref="AcpSession"/> 会话模块本体——组合期 setup 把模型的初始选择与
/// 声明的 MCP 服务都装进 agent 作用域（发布前），并持有代理句柄到释放为止。
/// </summary>
public sealed class AcpSessionTests
{
    private static async Task InstallMinimalChainAsync(Context ctx)
    {
        _ = await AgentFactoryBootstrap.InstallAsync(ctx);
    }

    /// <summary>
    /// 上游 <c>AcpSession.create</c> 的组合期 setup：MCP 客户端在 agent 发布<b>之前</b>
    /// 挂到 agentCtx（不是别的 ctx）；场景同时带路由时两格都完成。
    /// </summary>
    [Fact]
    public async Task CreateMountsDeclaredMcpServerIntoAgentScopeBeforePublish()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            Context? mountedCtx = null;
            AcpMcpClientConfig? mountedConfig = null;
            var wasPublishedDuringSetup = true;
            var servers = new AcpMcpServer[]
            {
                new AcpMcpStdioServer(
                    "Fancy server!",
                    Environment.ProcessPath!,
                    new[] { "server.js" },
                    [new AcpMcpEntry("TOKEN", "secret")]),
            };

            var session = await AcpSession.CreateAsync(
                ctx,
                agents,
                "session-mcp",
                cwd,
                new Dsh.AgentLoop.AgentOptions { Provider = "scope-provider", Model = "scope-model" },
                servers,
                (agentCtx, config) =>
                {
                    mountedCtx = agentCtx;
                    mountedConfig = config;
                    wasPublishedDuringSetup = agents.Get(new SessionId("session-mcp")) is not null;
                    return default;
                });

            Assert.Equal("session-mcp", session.SessionId);
            Assert.Same(session.Agent, agents.Get(new SessionId("session-mcp")));
            Assert.True(session.Owns(session.Agent));
            Assert.False(wasPublishedDuringSetup);
            Assert.Same(session.Agent.Ctx, mountedCtx);

            var stdio = Assert.IsType<AcpMcpStdioConfig>(mountedConfig);
            Assert.Equal("Fancy_server_fc5fd8aa", stdio.ServerName);
            Assert.Equal(Environment.ProcessPath, stdio.Command);
            Assert.Equal("server.js", Assert.Single(stdio.Args));
            Assert.Equal("secret", stdio.Env["TOKEN"]);
            Assert.Equal(cwd, stdio.Cwd);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// 任一声明不合法时 setup 在发布前拒绝：异常原样上抛（含可翻译的声明错误），
    /// agent 一个都不发布——与上游"一个配置都不会被挂载"同因。
    /// </summary>
    [Fact]
    public async Task CreateRejectsInvalidMcpDeclarationWithoutPublishingAnAgent()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var servers = new AcpMcpServer[]
            {
                new AcpMcpStdioServer("fixture", "relative.js", Array.Empty<string>(), []),
            };

            var error = await Assert.ThrowsAsync<AcpMcpConfigException>(
                () => AcpSession.CreateAsync(ctx, agents, "session-bad-mcp", cwd, null, servers));

            Assert.Contains("command must be an absolute path", error.Message, StringComparison.Ordinal);
            Assert.Null(agents.Get(new SessionId("session-bad-mcp")));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// 组合期 setup 的缺席规则：无路由且无声明时没有可装的格（返回 null，工厂不跑 setup）；
    /// 任一边在场就产出非空回调。
    /// </summary>
    [Fact]
    public void ComposeSetupIsAbsentOnlyWhenBothRouteAndServersAreAbsent()
    {
        var cwd = Path.GetTempPath();
        var server = new AcpMcpStdioServer(
            "fixture", Environment.ProcessPath!, Array.Empty<string>(), []);

        Assert.Null(AcpSession.ComposeSetup(null, [], cwd));
        Assert.Null(AcpSession.ComposeSetup(new Dsh.AgentLoop.AgentOptions(), [], cwd));
        Assert.NotNull(AcpSession.ComposeSetup(
            new Dsh.AgentLoop.AgentOptions(), [server], cwd));
        Assert.NotNull(AcpSession.ComposeSetup(
            new Dsh.AgentLoop.AgentOptions { Provider = "p", Model = "m" }, [], cwd));
    }

    /// <summary>
    /// 上游 <c>owns(agent)</c> 与 <c>disposeAgent()</c> 两格：会话模块只认自己那个代理实例，
    /// 释放后代理从注册表消失；另一个会话的代理不受影响、也不被误认。
    /// </summary>
    [Fact]
    public async Task DisposeReleasesTheOwnedAgentAndOwnsOnlyThatInstance()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var first = await AcpSession.CreateAsync(ctx, agents, "session-a", cwd, null, []);
            var second = await AcpSession.CreateAsync(ctx, agents, "session-b", cwd, null, []);

            Assert.True(first.Owns(first.Agent));
            Assert.False(first.Owns(second.Agent));

            await first.DisposeAsync();

            Assert.Null(agents.Get(new SessionId("session-a")));
            Assert.NotNull(agents.Get(new SessionId("session-b")));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }
}
