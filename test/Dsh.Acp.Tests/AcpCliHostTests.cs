namespace Dsh.Acp.Tests;

using System.Text;
using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.SystemPrompt;

/// <summary>
/// ACP 薄入口判据：<c>dsh --profile acp</c> 接受档装好必需服务后走真流，
/// EOF 后排空响应；调用方拥有的上下文不被入口顺手拆掉。
/// </summary>
public sealed class AcpCliHostTests
{
    private sealed class FailingInputStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("stdin failed"));

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static List<JsonObject> Frames(byte[] bytes) =>
        Encoding.UTF8.GetString(bytes)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(chunk => JsonNode.Parse(chunk)!.AsObject())
            .ToList();

    [Fact]
    public async Task CliHostInstallsRequiredServicesAndAnswersInitializeOnEof()
    {
        var ctx = new Context();
        var request = "{\"jsonrpc\":\"2.0\",\"id\":\"init-cli\","
            + "\"method\":\"initialize\",\"params\":{\"protocolVersion\":0}}\n";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(request));
        using var output = new MemoryStream();
        try
        {
            var code = await AcpCliHost.RunAsync(ctx, input, output)
                .WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(0, code);
            Assert.NotNull(ctx.Get<SessionStore>(SessionStore.ServiceName, strict: false));
            Assert.NotNull(ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false));
            Assert.Equal(FiberState.Active, ctx.Fiber.State);

            var response = Frames(output.ToArray()).FirstOrDefault(frame =>
                frame["id"]?.GetValue<string>() == "init-cli");
            Assert.NotNull(response);
            Assert.Equal(1, response!["result"]!["protocolVersion"]!.GetValue<int>());
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1072：生产 acp profile 的 agent-loop 一行真接后，session/new 经 §1071 的
    /// create 工厂调用点走真 <see cref="AgentRegistry.CreateAsync"/>，造出活代理并带上配置投影。
    /// 薄入口关闭开关时同一条 session/new 不造代理——两种语义由开关分叉。
    /// </summary>
    [Fact]
    public async Task CliHostSessionNewCreatesAgentThroughTheRealFactory()
    {
        var ctx = new Context();
        var cwd = Path.GetTempPath();
        var profile = AcpProfileConfig.Create(provider: "factory-provider", model: "factory-model");
        var request = "{\"jsonrpc\":\"2.0\",\"id\":\"new-factory\",\"method\":\"session/new\","
            + "\"params\":{\"cwd\":" + System.Text.Json.JsonSerializer.Serialize(cwd) + "}}\n";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(request));
        using var output = new MemoryStream();
        try
        {
            var code = await AcpCliHost.RunAsync(ctx, input, output,
                new AcpProcessHostOptions(ProfileConfig: profile),
                installAgentFactory: true).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, code);

            var response = Frames(output.ToArray()).FirstOrDefault(frame =>
                frame["id"]?.GetValue<string>() == "new-factory");
            Assert.NotNull(response);
            var sessionId = response!["result"]!["sessionId"]!.GetValue<string>();

            // 真工厂留下的活代理：id 就是 wire 的 sessionId，选项带 profile 投影。
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var agent = agents.Get(new SessionId(sessionId));
            Assert.NotNull(agent);
            Assert.Equal("factory-provider", agent!.Options.Provider);
            Assert.Equal("factory-model", agent.Options.Model);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1072：不开开关时 acp 仍是薄入口——session/new 不造代理，工厂槽空着。
    /// 这条把"真接工厂"限定为 profile 装配位的可选能力，不污染直连 host 的判据。
    /// </summary>
    [Fact]
    public async Task CliHostWithoutFactoryLeavesSessionWithoutAnAgent()
    {
        var ctx = new Context();
        var cwd = Path.GetTempPath();
        var request = "{\"jsonrpc\":\"2.0\",\"id\":\"new-thin\",\"method\":\"session/new\","
            + "\"params\":{\"cwd\":" + System.Text.Json.JsonSerializer.Serialize(cwd) + "}}\n";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(request));
        using var output = new MemoryStream();
        try
        {
            var code = await AcpCliHost.RunAsync(ctx, input, output).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, code);
            var response = Frames(output.ToArray()).FirstOrDefault(frame =>
                frame["id"]?.GetValue<string>() == "new-thin");
            Assert.NotNull(response);
            var sessionId = response!["result"]!["sessionId"]!.GetValue<string>();
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            Assert.Null(agents.Get(new SessionId(sessionId)));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1072：resume 工厂调用点接到真入口——<see cref="AcpCliHost.WireFactory"/> 产出的
    /// AgentResumer 调的是 <see cref="AgentRegistry.ResumeAsync"/>；缺持久化后端时它抛的是
    /// AgentLoop 的 "session persistence is not configured"，不是 handler 的 "not implemented"。
    /// 这把"resume 真接"与"没接"区分开，不必端到端造一条可恢复会话（close 不撤活代理，
    /// gate 会把 resume 挡在工厂之前，那属于更深的资源管理边界）。
    /// </summary>
    [Fact]
    public async Task WireFactoryResumerReachesTheRealAgentLoop()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
        var wired = AcpCliHost.WireFactory(new AcpProcessHostOptions(), ctx, agents);
        Assert.NotNull(wired.AgentCreator);
        Assert.NotNull(wired.AgentResumer);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => wired.AgentResumer!("resume-real", Path.GetTempPath(),
                new Dsh.AgentLoop.AgentOptions(), []));
        Assert.Contains("session persistence is not configured", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("not implemented", error.Message, StringComparison.Ordinal);
        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>装 §1072 最小工厂链，供接线判据复用。</summary>
    private static async Task InstallMinimalChainAsync(Context ctx)
    {
        _ = await AgentFactoryBootstrap.InstallAsync(ctx);
    }

    [Fact]
    public async Task CliHostPropagatesInputFailureToTheCaller()
    {
        var ctx = new Context();
        using var input = new FailingInputStream();
        using var output = new MemoryStream();
        try
        {
            var error = await Assert.ThrowsAsync<IOException>(
                () => AcpCliHost.RunAsync(ctx, input, output));
            Assert.Equal("stdin failed", error.Message);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1073：真工厂 create 时，工厂 setup 把 profile 投影出的选择装进 agent 作用域——
    /// 在 agent.Ctx 上跑 agent/request 瀑布，配置被整份改写成所选 provider/model。
    /// 这是上游 <c>AcpSession.create</c> 的 <c>modelControl.install(agentCtx)</c> 第一后果。
    /// </summary>
    [Fact]
    public async Task FactorySetupInstallsProfileSelectionIntoAgentScope()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var wired = AcpCliHost.WireFactory(
                new AcpProcessHostOptions(), ctx, agents);
            await wired.AgentCreator!("setup-scope", Path.GetTempPath(),
                new Dsh.AgentLoop.AgentOptions { Provider = "chosen-provider", Model = "chosen-model" }, []);

            var agent = agents.Get(new SessionId("setup-scope"));
            Assert.NotNull(agent);
            var routed = await RoutedRequestAsync(agent!, new LlmCallConfig { Provider = "seed", Model = "seed" });
            Assert.Equal("chosen-provider", routed.Provider);
            Assert.Equal("chosen-model", routed.Model);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1073 负对照：profile 没有 provider/model 时 setup 不装监听器，agent 作用域的请求配置原样交回。
    /// 没有这条，"装了选择"与"没装"会同样通过。
    /// </summary>
    [Fact]
    public async Task FactorySetupLeavesRequestUntouchedWithoutARoute()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var wired = AcpCliHost.WireFactory(
                new AcpProcessHostOptions(), ctx, agents);
            await wired.AgentCreator!("no-route", Path.GetTempPath(),
                new Dsh.AgentLoop.AgentOptions(), []);

            var agent = agents.Get(new SessionId("no-route"));
            Assert.NotNull(agent);
            var seed = new LlmCallConfig { Provider = "seed", Model = "seed" };
            var routed = await RoutedRequestAsync(agent!, seed);
            Assert.Equal(seed, routed);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// 先在 agent 作用域跑一次装配件让选择被拍下（install 的快照半边），
    /// 再走一次 agent/request 瀑布取回整份改写后的调用配置（install 的路由半边）。
    /// 两半都只有 setup 真装进 agentCtx 时才成立。
    /// </summary>
    private static async Task<LlmCallConfig> RoutedRequestAsync(IAgent agent, LlmCallConfig seed)
    {
        var prompt = agent.Ctx.Get<SystemPrompt>(SystemPrompt.ServiceName)
            ?? throw new InvalidOperationException("test ctx lost systemPrompt service");
        _ = prompt.Assemble(new AssembleContext { Scope = agent, Agent = agent });
        return await AgentEvents.For(agent.Ctx, agent).RequestAsync(
            1, 0, CancellationToken.None, () => Task.FromResult(seed));
    }

    /// <summary>
    /// §1074：生产开关打开时，session/new 声明的 MCP 服务在工厂 setup 里挂到 agent 作用域——
    /// 宿主端点拿到的 ctx 就是该会话代理的 Ctx，配置是已校验的 stdio 客户端配置。
    /// </summary>
    [Fact]
    public async Task CliHostSessionNewMountsDeclaredMcpServerInsideAgentSetup()
    {
        var ctx = new Context();
        var cwd = Path.GetTempPath();
        Context? mountedCtx = null;
        AcpMcpClientConfig? mountedConfig = null;
        var profile = AcpProfileConfig.Create(provider: "mcp-provider", model: "mcp-model");
        var request = "{\"jsonrpc\":\"2.0\",\"id\":\"new-mcp\",\"method\":\"session/new\","
            + "\"params\":{\"cwd\":" + System.Text.Json.JsonSerializer.Serialize(cwd)
            + ",\"mcpServers\":[{\"name\":\"fixture\",\"command\":"
            + System.Text.Json.JsonSerializer.Serialize(Environment.ProcessPath!)
            + ",\"args\":[\"server.js\"]}]}}\n";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(request));
        using var output = new MemoryStream();
        try
        {
            var code = await AcpCliHost.RunAsync(
                ctx,
                input,
                output,
                new AcpProcessHostOptions(
                    ProfileConfig: profile,
                    McpPlugin: (agentCtx, config) =>
                    {
                        mountedCtx = agentCtx;
                        mountedConfig = config;
                        return default;
                    }),
                installAgentFactory: true).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, code);

            var response = Frames(output.ToArray()).FirstOrDefault(frame =>
                frame["id"]?.GetValue<string>() == "new-mcp");
            Assert.NotNull(response);
            var sessionId = response!["result"]!["sessionId"]!.GetValue<string>();

            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var agent = agents.Get(new SessionId(sessionId));
            Assert.NotNull(agent);
            Assert.Same(agent!.Ctx, mountedCtx);
            var stdio = Assert.IsType<AcpMcpStdioConfig>(mountedConfig);
            Assert.Equal("fixture", stdio.ServerName);
            Assert.Equal(Environment.ProcessPath, stdio.Command);
            Assert.Equal("server.js", Assert.Single(stdio.Args));
            Assert.Equal(cwd, stdio.Cwd);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1074：不合法的 MCP 声明在组合期 setup 里被拒，session/new 报协议 invalid params，
    /// 并且一个代理都不发布（装配失败先回滚，不留半建代理）。
    /// </summary>
    [Fact]
    public async Task CliHostSessionNewRejectsInvalidMcpDeclarationWithoutPublishingAnAgent()
    {
        var ctx = new Context();
        var cwd = Path.GetTempPath();
        var profile = AcpProfileConfig.Create(provider: "mcp-provider", model: "mcp-model");
        var request = "{\"jsonrpc\":\"2.0\",\"id\":\"new-bad-mcp\",\"method\":\"session/new\","
            + "\"params\":{\"cwd\":" + System.Text.Json.JsonSerializer.Serialize(cwd)
            + ",\"mcpServers\":[{\"name\":\"fixture\",\"command\":\"relative.js\",\"args\":[]}]}}\n";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(request));
        using var output = new MemoryStream();
        try
        {
            var code = await AcpCliHost.RunAsync(
                ctx,
                input,
                output,
                new AcpProcessHostOptions(ProfileConfig: profile),
                installAgentFactory: true).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, code);

            var response = Frames(output.ToArray()).FirstOrDefault(frame =>
                frame["id"]?.GetValue<string>() == "new-bad-mcp");
            Assert.NotNull(response);
            Assert.Equal(-32602, response!["error"]!["code"]!.GetValue<int>());
            Assert.Contains(
                "command must be an absolute path",
                response["error"]!["message"]!.GetValue<string>(),
                StringComparison.Ordinal);

            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            Assert.Empty(agents.List());
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1074：session/close 释放会话模块持有的代理句柄——关闭后注册表里不再有这个代理
    /// （同一条 session/new 不 close 时活代理仍在，见 §1072 判据）。
    /// 这是上游 <c>AcpSession.close</c> 里 <c>disposeAgent()</c> 那一格。
    /// </summary>
    [Fact]
    public async Task CliHostSessionCloseDisposesTheOwnedAgent()
    {
        var ctx = new Context();
        var cwd = Path.GetTempPath();
        var profile = AcpProfileConfig.Create(provider: "close-provider", model: "close-model");
        var request = "{\"jsonrpc\":\"2.0\",\"id\":\"new-close\",\"method\":\"session/new\","
            + "\"params\":{\"cwd\":" + System.Text.Json.JsonSerializer.Serialize(cwd) + "}}\n"
            + "{\"jsonrpc\":\"2.0\",\"id\":\"close-it\",\"method\":\"session/close\","
            + "\"params\":{\"sessionId\":\"sess_000001\"}}\n";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(request));
        using var output = new MemoryStream();
        try
        {
            var code = await AcpCliHost.RunAsync(
                ctx,
                input,
                output,
                new AcpProcessHostOptions(ProfileConfig: profile),
                installAgentFactory: true).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, code);

            var frames = Frames(output.ToArray());
            var created = frames.FirstOrDefault(frame => frame["id"]?.GetValue<string>() == "new-close");
            Assert.NotNull(created);
            Assert.Equal("sess_000001", created!["result"]!["sessionId"]!.GetValue<string>());
            var closed = frames.FirstOrDefault(frame => frame["id"]?.GetValue<string>() == "close-it");
            Assert.NotNull(closed);
            Assert.NotNull(closed!["result"]);

            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            Assert.Null(agents.Get(new SessionId("sess_000001")));
            Assert.Empty(agents.List());
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1096：<see cref="AcpCliHost.WireFactory"/> 的默认创建工厂把请求取消令牌交给
    /// <see cref="AcpSession.CreateAsync"/>（桥成 <c>CreateAgentOptions.Signal</c>）：
    /// 已取消的请求不发布代理。
    /// </summary>
    [Fact]
    public async Task WireFactoryCreatorForwardsRequestTokenToRealAgentCreation()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = Path.GetTempPath();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var wired = AcpCliHost.WireFactory(new AcpProcessHostOptions(), ctx, agents);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => wired.AgentCreator!(
                    "wire-cancel-create", cwd, new Dsh.AgentLoop.AgentOptions(), [], null, cts.Token));

            Assert.Equal(cts.Token, error.CancellationToken);
            Assert.Null(agents.Get(new SessionId("wire-cancel-create")));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1096：<see cref="AcpCliHost.WireFactory"/> 的默认恢复工厂把请求取消令牌交给
    /// <see cref="AcpSession.ResumeAsync"/>（桥成 <c>ResumeAgentOptions.Signal</c>）：
    /// 已取消的请求在装载持久化前中止、不发布代理。
    /// </summary>
    [Fact]
    public async Task WireFactoryResumerForwardsRequestTokenToRealAgentResume()
    {
        var root = Path.Combine(Path.GetTempPath(), "dsh-wire-resume-" + Guid.NewGuid().ToString("N"));
        var cwd = Path.GetTempPath();
        var ctx = new Context();
        try
        {
            _ = await AgentFactoryBootstrap.InstallAsync(ctx, root);
            var persistence = ctx.Get<SessionPersistence>(SessionPersistence.ServiceName)!;
            var handle = await persistence.CreateAsync(new SessionHeader
            {
                Id = new SessionId("wire-cancel-resume"),
                CreatedAt = 10,
                Cwd = cwd,
                IsSeeded = false,
            }, null);
            await handle.FlushAsync();
            await handle.CloseAsync();

            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var wired = AcpCliHost.WireFactory(new AcpProcessHostOptions(), ctx, agents);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => wired.AgentResumer!(
                    "wire-cancel-resume", cwd, new Dsh.AgentLoop.AgentOptions(), [], null, cts.Token));

            Assert.Equal(cts.Token, error.CancellationToken);
            Assert.Null(agents.Get(new SessionId("wire-cancel-resume")));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
