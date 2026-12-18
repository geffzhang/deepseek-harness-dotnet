namespace Dsh.Acp.Tests;

using System.Text.Json;
using System.Threading.Channels;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

/// <summary>
/// §1082 判据：真 MCP 客户端（<see cref="AcpMcpClient"/>）的传输构造、连接与工具发现。
/// </summary>
/// <remarks>
/// <para>
/// <b>判据走真 SDK 内存传输。</b> <c>McpClient.CreateAsync</c> 与 <c>McpServer</c> 经一对
/// 进程内 <c>ITransport</c> 走真 JSON-RPC 握手／<c>tools/list</c>／<c>tools/call</c>；
/// 传输构造（stdio／HTTP）另用选项映射钉住，避免测试依赖外部服务端进程。
/// </para>
/// <para>
/// <b>公开名 oracle 不是复算实现。</b> 两个哈希后缀由 Python <c>hashlib.sha256</c>
/// 独立算出字面量，换成别的摘要或漏掉 NUL 分隔都会红。
/// </para>
/// </remarks>
public sealed class AcpMcpClientTests
{
    /// <summary>
    /// 干净名逐字保留；含非法字符时替换并把 12 位 SHA-256 身份摘要补进前缀；
    /// 两个规范化后撞名的原始名仍得到不同公开名；超长名裁到 64 字符以内。
    /// </summary>
    [Fact]
    public void PublicToolNameKeepsCleanNamesAndHashesNormalizedIdentities()
    {
        Assert.Equal("mcp__fixture__add", AcpMcpClient.PublicToolName("fixture", "add"));
        Assert.Equal(
            "mcp__fixture__admin_reset_2d9bb2dfe9aa",
            AcpMcpClient.PublicToolName("fixture", "admin.reset"));

        // 规范化后同为 mcp__fixture__a_b，但身份不同 ⇒ 摘要后缀必须分开。
        var dotted = AcpMcpClient.PublicToolName("fixture", "a.b");
        var slashed = AcpMcpClient.PublicToolName("fixture", "a/b");
        Assert.Equal("mcp__fixture__a_b_f8dfab898645", dotted);
        Assert.Equal("mcp__fixture__a_b_63aa69f30757", slashed);
        Assert.NotEqual(dotted, slashed);

        var longName = AcpMcpClient.PublicToolName("fixture", new string('x', 60));
        Assert.Equal("mcp__fixture__xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx_5ed4c21731ea", longName);
        Assert.Equal(64, longName.Length);
    }

    /// <summary>
    /// 重连策略省略用默认值；逐项越界与顺序颠倒都带路径拒绝。
    /// </summary>
    [Fact]
    public void ResolveReconnectPolicyAppliesDefaultsAndRejectsInvalidBounds()
    {
        var defaults = AcpMcpClient.ResolveReconnectPolicy(null, "policy");
        Assert.Equal(new AcpMcpResolvedReconnectPolicy(true, 500, 30_000, 10), defaults);

        var custom = AcpMcpClient.ResolveReconnectPolicy(
            new AcpMcpReconnectConfig(Enabled: false, InitialDelayMs: 250, MaxDelayMs: 1_000, MaxAttempts: 3),
            "policy");
        Assert.Equal(new AcpMcpResolvedReconnectPolicy(false, 250, 1_000, 3), custom);

        (AcpMcpReconnectConfig Config, string Fragment)[] cases =
        [
            (new AcpMcpReconnectConfig(InitialDelayMs: 0), "initialDelayMs must be a positive finite number"),
            (new AcpMcpReconnectConfig(MaxDelayMs: 0), "maxDelayMs must be a positive finite number"),
            (new AcpMcpReconnectConfig(InitialDelayMs: 2_000, MaxDelayMs: 1_000),
                "initialDelayMs must be less than or equal to maxDelayMs"),
            (new AcpMcpReconnectConfig(MaxAttempts: 0), "maxAttempts must be a positive integer"),
        ];
        foreach (var (config, fragment) in cases)
        {
            var error = Assert.Throws<ArgumentException>(
                () => AcpMcpClient.ResolveReconnectPolicy(config, "mcp-client(fixture): reconnect"));
            Assert.Contains("mcp-client(fixture): reconnect", error.Message, StringComparison.Ordinal);
            Assert.Contains(fragment, error.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// 子进程环境从脱敏后的父环境起步：凭据形状名与 <c>DSH_*</c>（大小写不敏感）被剔除，
    /// 值为 null 的条目丢弃；显式配置在脱敏<b>之后</b>合入，因此能覆盖并保留同名凭据。
    /// </summary>
    [Fact]
    public void MergeChildEnvironmentScrubsParentThenAppliesExplicitEntries()
    {
        var parent = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["PATH"] = "/usr/bin",
            ["HOME"] = "/home/tester",
            ["DEEPSEEK_API_KEY"] = "leak",
            ["TOKEN"] = "leak",
            ["github_token"] = "leak",
            ["DB_PASSWORD"] = "leak",
            ["CLIENT_SECRET"] = "leak",
            ["DSH_HOME"] = "/home/tester/.dsh",
            ["dsh_lower"] = "leak",
            ["EMPTY"] = null,
        };
        var extra = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TOKEN"] = "explicit-token",
            ["CUSTOM"] = "1",
        };

        var merged = AcpMcpClient.MergeChildEnvironment(parent, extra);

        Assert.Equal("/usr/bin", merged["PATH"]);
        Assert.Equal("/home/tester", merged["HOME"]);
        Assert.Equal("explicit-token", merged["TOKEN"]);
        Assert.Equal("1", merged["CUSTOM"]);
        Assert.False(merged.ContainsKey("DEEPSEEK_API_KEY"));
        Assert.False(merged.ContainsKey("github_token"));
        Assert.False(merged.ContainsKey("DB_PASSWORD"));
        Assert.False(merged.ContainsKey("CLIENT_SECRET"));
        Assert.False(merged.ContainsKey("DSH_HOME"));
        Assert.False(merged.ContainsKey("dsh_lower"));
        Assert.False(merged.ContainsKey("EMPTY"));
    }

    /// <summary>
    /// stdio 选项逐项映射（名称、命令、参数表、工作目录、显式环境），并且不继承进程环境
    /// ——否则 SDK 会把未脱敏的父环境原样带进子进程。
    /// </summary>
    [Fact]
    public void CreateStdioOptionsMapsConfigWithoutInheritingProcessEnvironment()
    {
        var executable = Environment.ProcessPath!;
        var cwd = Path.GetTempPath();
        var config = new AcpMcpStdioConfig(
            "fixture",
            executable,
            ["server.js", "--flag"],
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["TOKEN"] = "explicit",
                ["CUSTOM"] = "yes",
            },
            cwd,
            FailOnStartupError: true);

        var options = AcpMcpClient.CreateStdioOptions(config);

        Assert.Equal("mcp-client(fixture)", options.Name);
        Assert.Equal(executable, options.Command);
        Assert.Equal(["server.js", "--flag"], options.Arguments);
        Assert.Equal(cwd, options.WorkingDirectory);
        Assert.False(options.InheritEnvironmentVariables);
        Assert.NotNull(options.EnvironmentVariables);
        Assert.Equal("explicit", options.EnvironmentVariables!["TOKEN"]);
        Assert.Equal("yes", options.EnvironmentVariables["CUSTOM"]);
        Assert.Equal(60_000, config.ToolCallTimeoutMs);
        Assert.Equal(32_768, config.MaxInstructionBytes);
        Assert.Null(config.Reconnect);

        var emptyCwd = AcpMcpClient.CreateStdioOptions(config with { Cwd = string.Empty });
        Assert.Null(emptyCwd.WorkingDirectory);
    }

    /// <summary>
    /// Streamable HTTP 选项映射：绝对端点、原始大小写请求头、明确选 Streamable HTTP 模式
    /// （不是 AutoDetect 的 SSE 回退）。
    /// </summary>
    [Fact]
    public void CreateHttpOptionsMapsEndpointHeadersAndStreamableMode()
    {
        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Authorization"] = "Bearer token",
            ["X-Custom"] = "value",
        };
        var config = new AcpMcpHttpConfig(
            "web", "https://example.test/mcp", headers, FailOnStartupError: true);

        var options = AcpMcpClient.CreateHttpOptions(config);

        Assert.Equal("mcp-client(web)", options.Name);
        Assert.Equal(new Uri("https://example.test/mcp"), options.Endpoint);
        Assert.Equal(HttpTransportMode.StreamableHttp, options.TransportMode);
        Assert.NotNull(options.AdditionalHeaders);
        Assert.Equal("Bearer token", options.AdditionalHeaders!["Authorization"]);
        Assert.Equal("value", options.AdditionalHeaders["X-Custom"]);
        Assert.Equal(2, options.AdditionalHeaders.Count);
    }

    /// <summary>
    /// 真 SDK 连接：初始化后可读取归属指令、按公开名列工具并调用工具；
    /// 释放幂等。
    /// </summary>
    [Fact]
    public async Task ConnectAsyncRunsRealSdkSessionAndListsDiscoveredTools()
    {
        var (clientTransport, serverTransport) = MemoryTransport.CreatePair();
        var schema = JsonDocument.Parse(
            "{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"number\"},\"b\":{\"type\":\"number\"}}}")
            .RootElement.Clone();
        await using var server = StartServer(
            serverTransport,
            instructions: "Use add for sums.   ",
            tools: [new Tool { Name = "add", Description = "Adds two numbers.", InputSchema = schema }]);

        var connection = await AcpMcpClient.ConnectAsync(
            StdioConfig(),
            _ => new MemoryClientTransport(clientTransport));
        try
        {
            Assert.Equal("fixture", connection.ServerName);
            Assert.Equal("### MCP server: fixture\n\nUse add for sums.", connection.Instructions);

            var tools = await connection.ListToolsAsync();
            Assert.Equal(1, clientTransport.ToolsListRequests);
            var tool = Assert.Single(tools);
            Assert.Equal("add", tool.RawName);
            Assert.Equal("mcp__fixture__add", tool.PublicName);
            Assert.Equal("Adds two numbers.", tool.Description);
            Assert.Equal(JsonValueKind.Object, tool.InputSchema.ValueKind);
            Assert.Null(tool.OutputSchema);

            var result = await connection.Client.CallToolAsync(
                "add",
                new Dictionary<string, object?> { ["a"] = 1, ["b"] = 2 });
            Assert.False(result.IsError ?? false);
            var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
            Assert.Equal("42", text.Text);
        }
        finally
        {
            await connection.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    /// <summary>
    /// 服务端未声明 <c>tools</c> 能力时列工具返回空表，且根本不发 <c>tools/list</c>。
    /// </summary>
    [Fact]
    public async Task ListToolsReturnsEmptyWithoutCallingWhenServerHasNoToolsCapability()
    {
        var (clientTransport, serverTransport) = MemoryTransport.CreatePair();
        await using var server = StartServer(
            serverTransport,
            instructions: null,
            tools: [],
            toolsCapability: false);

        await using var connection = await AcpMcpClient.ConnectAsync(
            StdioConfig(),
            _ => new MemoryClientTransport(clientTransport));

        Assert.Equal(string.Empty, connection.Instructions);
        Assert.Null(connection.Client.ServerCapabilities?.Tools);
        Assert.Empty(await connection.ListToolsAsync());
        Assert.Equal(0, clientTransport.ToolsListRequests);
    }

    /// <summary>
    /// 服务端指令超过 <c>maxInstructionBytes</c> 时连接失败并先释放客户端传输；
    /// 重连配置在打开任何传输之前就拒绝。
    /// </summary>
    [Fact]
    public async Task ConnectRejectsOversizedInstructionsAndMisconfiguredReconnectFirst()
    {
        var (clientTransport, serverTransport) = MemoryTransport.CreatePair();
        await using var server = StartServer(
            serverTransport,
            instructions: new string('i', 64),
            tools: []);

        var oversized = StdioConfig() with { MaxInstructionBytes = 16 };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => AcpMcpClient.ConnectAsync(oversized, _ => new MemoryClientTransport(clientTransport)));
        Assert.Contains("exceed maxInstructionBytes (16)", error.Message, StringComparison.Ordinal);
        Assert.True(clientTransport.Disposed, "failed connect must dispose the client transport");

        var factoryCalls = 0;
        var misconfigured = StdioConfig() with
        {
            Reconnect = new AcpMcpReconnectConfig(InitialDelayMs: 0),
        };
        var reconnectError = await Assert.ThrowsAsync<ArgumentException>(
            () => AcpMcpClient.ConnectAsync(misconfigured, _ =>
            {
                factoryCalls++;
                return new MemoryClientTransport(clientTransport);
            }));
        Assert.Contains("initialDelayMs", reconnectError.Message, StringComparison.Ordinal);
        Assert.Equal(0, factoryCalls);
    }

    private static AcpMcpStdioConfig StdioConfig() =>
        new(
            "fixture",
            Environment.ProcessPath!,
            [],
            new Dictionary<string, string>(StringComparer.Ordinal),
            Path.GetTempPath(),
            FailOnStartupError: true);

    private static ServerFixture StartServer(
        MemoryTransport serverTransport,
        string? instructions,
        IList<Tool> tools,
        bool toolsCapability = true)
    {
        // SDK 服务端只要挂了 ListToolsHandler 就会宣告 tools 能力，因此未声明能力的服务端
        // 必须连处理器也不挂——此时客户端若还发 tools/list，传输层计数会抓到（服务端报方法不可用）。
        var handlers = new McpServerHandlers();
        if (toolsCapability)
        {
            handlers.ListToolsHandler = (_, _) =>
                ValueTask.FromResult(new ListToolsResult { Tools = tools });
            handlers.CallToolHandler = (_, _) => ValueTask.FromResult(new CallToolResult
            {
                Content = [new TextContentBlock { Text = "42" }],
            });
        }

        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "fixture", Version = "1.0.0" },
            ServerInstructions = instructions,
            Capabilities = new ServerCapabilities
            {
                Tools = toolsCapability ? new ToolsCapability() : null,
            },
            Handlers = handlers,
        };
        var server = McpServer.Create(serverTransport, options);
        return new ServerFixture(server);
    }

    /// <summary>服务端夹具：随测试释放取消运行循环。</summary>
    private sealed class ServerFixture : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _running;

        public ServerFixture(McpServer server)
        {
            _running = server.RunAsync(_cts.Token);
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try
            {
                await _running.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 取消/传输关闭都算正常收尾；夹具不把收尾异常算到判据头上。
            }

            _cts.Dispose();
        }
    }

    /// <summary>一对进程内传输：各有一个收件通道，发送即写进对端。</summary>
    private sealed class MemoryTransport : ITransport
    {
        private readonly Channel<JsonRpcMessage> _incoming =
            Channel.CreateUnbounded<JsonRpcMessage>();
        private MemoryTransport? _peer;

        public string SessionId => "memory";

        public ChannelReader<JsonRpcMessage> MessageReader => _incoming.Reader;

        public bool Disposed { get; private set; }

        /// <summary>本传输上发出的 <c>tools/list</c> 请求数（正对照与"不发请求"判据的观测点）。</summary>
        public int ToolsListRequests { get; private set; }

        public static (MemoryTransport Client, MemoryTransport Server) CreatePair()
        {
            var client = new MemoryTransport();
            var server = new MemoryTransport();
            client._peer = server;
            server._peer = client;
            return (client, server);
        }

        public Task SendMessageAsync(
            JsonRpcMessage message,
            CancellationToken cancellationToken = default)
        {
            if (message is JsonRpcRequest request && request.Method == "tools/list")
            {
                ToolsListRequests++;
            }

            message.JsonRpc = "2.0";
            return _peer!._incoming.Writer.WriteAsync(message, cancellationToken).AsTask();
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            _incoming.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>把预先连好的内存传输交给 <c>McpClient</c> 的接缝。</summary>
    private sealed class MemoryClientTransport(MemoryTransport transport) : IClientTransport
    {
        public string Name => "memory";

        public Task<ITransport> ConnectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ITransport>(transport);
    }
}
