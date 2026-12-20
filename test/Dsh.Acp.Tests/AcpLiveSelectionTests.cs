namespace Dsh.Acp.Tests;

using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.SystemPrompt;

/// <summary>
/// §1075 判据：会话级可变选择合一——<c>set_config_option</c> 写入的控制器选择与装进
/// agent 作用域的是同一份 <see cref="ModelSelectionRef"/>，同一会话下一回合的
/// 装配变量与请求路由真的跟着换；不同会话各自持有自己的控制器。
/// </summary>
public sealed class AcpLiveSelectionTests
{
    /// <summary>可读可写的输入流：按阶段 Feed，等待响应期间不断连。</summary>
    private sealed class StagedInputStream : Stream
    {
        private readonly Channel<byte[]> _chunks = Channel.CreateUnbounded<byte[]>();
        private byte[]? _current;
        private int _offset;

        public void Feed(string text) => _chunks.Writer.TryWrite(Encoding.UTF8.GetBytes(text));

        public void Finish() => _chunks.Writer.TryComplete();

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            while (true)
            {
                if (_current is { } current && _offset < current.Length)
                {
                    var count = Math.Min(buffer.Length, current.Length - _offset);
                    current.AsMemory(_offset, count).CopyTo(buffer);
                    _offset += count;
                    return count;
                }

                if (!await _chunks.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    return 0;
                }

                _current = await _chunks.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                _offset = 0;
            }
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>一回合里 agent 作用域实际看到的路由：装配变量 + 改写后的请求配置。</summary>
    private sealed record ObservedRoute(
        string? VariableProvider,
        string? VariableModel,
        string Provider,
        string Model);

    private sealed class Harness : IAsyncDisposable
    {
        private readonly Context _ctx;
        private readonly StagedInputStream _input;
        private readonly MemoryStream _output;
        private readonly AcpProcessHost _host;
        private readonly List<ObservedRoute> _observed = [];

        private Harness(
            Context ctx,
            StagedInputStream input,
            MemoryStream output,
            AcpProcessHost host)
        {
            _ctx = ctx;
            _input = input;
            _output = output;
            _host = host;
        }

        public int ObservationCount => _observed.Count;

        public ObservedRoute Observation(int index) => _observed[index];

        public static async Task<Harness> CreateAsync()
        {
            var ctx = new Context();
            await ctx.Plugin(SessionStore.Plugin).AwaitAsync().ConfigureAwait(false);
            await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync().ConfigureAwait(false);
            _ = await AgentFactoryBootstrap.InstallAsync(ctx).ConfigureAwait(false);
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var input = new StagedInputStream();
            var output = new MemoryStream();
            var catalog = new AcpModelCatalog(
                () => [new LlmProviderInfo("alpha", "Alpha")],
                id => new ValueTask<IReadOnlyList<LlmModelInfo>>(
                    id == "alpha"
                        ? [
                            new LlmModelInfo { Provider = "alpha", Id = "a1", Name = "a1" },
                            new LlmModelInfo { Provider = "alpha", Id = "a2", Name = "a2" },
                        ]
                        : []),
                (selection, _) => new ValueTask<LlmCallConfig>(new LlmCallConfig
                {
                    Provider = selection.Provider,
                    Model = selection.Model,
                    ReasoningEffort = selection.ReasoningEffort,
                }),
                (provider, model, _) => new ValueTask<LlmResolvedModelInfo>(
                    new LlmResolvedModelInfo { Provider = provider, Id = model, Name = model }));

            Harness? harness = null;
            var options = new AcpProcessHostOptions(
                ProfileConfig: AcpProfileConfig.Create(provider: "alpha", model: "a1"),
                ModelCatalog: catalog,
                PromptExecutor: async (sessionId, _, _) =>
                {
                    var agent = agents.Get(new SessionId(sessionId))
                        ?? throw new InvalidOperationException($"no agent for {sessionId}");
                    var prompt = agent.Ctx.Get<SystemPrompt>(SystemPrompt.ServiceName)
                        ?? throw new InvalidOperationException("agent ctx lost systemPrompt service");
                    var assembled = prompt.Assemble(new AssembleContext { Scope = agent, Agent = agent });
                    var routed = await AgentEvents.For(agent.Ctx, agent).RequestAsync(
                        1, 0, CancellationToken.None,
                        () => Task.FromResult(new LlmCallConfig { Provider = "seed", Model = "seed" }))
                        .ConfigureAwait(false);
                    harness!._observed.Add(new ObservedRoute(
                        assembled.Variables.TryGetValue("provider", out var provider) ? provider : null,
                        assembled.Variables.TryGetValue("model", out var model) ? model : null,
                        routed.Provider,
                        routed.Model));
                    return new AcpPromptResult("end_turn");
                });
            var wired = AcpCliHost.WireFactory(options, ctx, agents);
            harness = new Harness(ctx, input, output, new AcpProcessHost(ctx, input, output, wired));
            return harness;
        }

        public async Task<string> NewSessionAsync(string requestId)
        {
            var response = await SendAsync(
                requestId, "session/new", new JsonObject { ["cwd"] = Path.GetTempPath() })
                .ConfigureAwait(false);
            return response["result"]!["sessionId"]!.GetValue<string>();
        }

        public async Task<ObservedRoute> PromptAsync(string requestId, string sessionId)
        {
            var before = _observed.Count;
            _ = await SendAsync(requestId, "session/prompt", new JsonObject
            {
                ["sessionId"] = sessionId,
                ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
            }).ConfigureAwait(false);
            Assert.Equal(before + 1, _observed.Count);
            return _observed[before];
        }

        public async Task<JsonObject> SendAsync(string id, string method, JsonObject parameters)
        {
            _input.Feed(new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = method,
                ["params"] = parameters,
            }.ToJsonString() + "\n");
            return await WaitForResponseAsync(_output, id).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync()
        {
            _input.Finish();
            await _host.DisposeAsync().ConfigureAwait(false);
            await _ctx.Fiber.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task<JsonObject> WaitForResponseAsync(MemoryStream output, string id)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var frames = Encoding.UTF8.GetString(output.ToArray())
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(chunk => JsonNode.Parse(chunk)!.AsObject());
            var found = frames.FirstOrDefault(frame => frame["id"]?.GetValue<string>() == id);
            if (found is not null)
            {
                return found;
            }

            await Task.Delay(5).ConfigureAwait(false);
        }

        throw new TimeoutException($"no response frame for {id}");
    }

    /// <summary>
    /// 同一会话：session/new 的初始路由进 agent 作用域；set_config_option 换模型后，
    /// 下一次 prompt 的装配变量与请求改写都走新路由（不是只在配置响应里改了字）。
    /// </summary>
    [Fact]
    public async Task SetConfigOptionChangesTheNextPromptRouteOfTheSameSession()
    {
        await using var harness = await Harness.CreateAsync();
        var sessionId = await harness.NewSessionAsync("new-live");

        var first = await harness.PromptAsync("prompt-before", sessionId);
        Assert.Equal("alpha", first.VariableProvider);
        Assert.Equal("a1", first.VariableModel);
        Assert.Equal("alpha", first.Provider);
        Assert.Equal("a1", first.Model);

        var changed = await harness.SendAsync("set-model", "session/set_config_option", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["configId"] = "model",
            ["value"] = "[\"alpha\",\"a2\"]",
        });
        Assert.NotNull(changed["result"]);

        var second = await harness.PromptAsync("prompt-after", sessionId);
        Assert.Equal("alpha", second.VariableProvider);
        Assert.Equal("a2", second.VariableModel);
        Assert.Equal("alpha", second.Provider);
        Assert.Equal("a2", second.Model);
    }

    /// <summary>
    /// 正对照：控制器按 sessionId 隔离——给会话 A 换模型不影响会话 B 的装配与请求路由。
    /// 没有这条，把控制器做成全局一份也会通过上一条。
    /// </summary>
    [Fact]
    public async Task SwitchingOneSessionDoesNotMoveAnotherSessionsRoute()
    {
        await using var harness = await Harness.CreateAsync();
        var first = await harness.NewSessionAsync("new-first");
        var second = await harness.NewSessionAsync("new-second");

        _ = await harness.SendAsync("set-first", "session/set_config_option", new JsonObject
        {
            ["sessionId"] = first,
            ["configId"] = "model",
            ["value"] = "[\"alpha\",\"a2\"]",
        });

        var moved = await harness.PromptAsync("prompt-first", first);
        var untouched = await harness.PromptAsync("prompt-second", second);
        Assert.Equal(("alpha", "a2"), (moved.Provider, moved.Model));
        Assert.Equal(("alpha", "a1"), (untouched.Provider, untouched.Model));
    }
}
