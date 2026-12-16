namespace Dsh.Acp.Tests;

using System.Text;
using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Session;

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
                new Dsh.AgentLoop.AgentOptions()));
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
}
