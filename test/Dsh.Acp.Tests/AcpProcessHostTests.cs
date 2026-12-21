namespace Dsh.Acp.Tests;

using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;

/// <summary>
/// 进程级装配判据：真 stdio 字节流 + 真 Context 服务 + 宿主 prompt 执行器，
/// 不再拿一组手工委托假装"生产路径已经接上"。
/// </summary>
public sealed class AcpProcessHostTests
{
    /// <summary>可读可写的输入流：Feed 不会立刻 EOF，让在途 prompt 不被断连取消。</summary>
    private sealed class ChunkedInputStream : Stream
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

    private static Context MakeContext()
    {
        var ctx = new Context();
        _ = new SessionStore(ctx);
        _ = new AgentRegistry(ctx);
        return ctx;
    }

    private static List<JsonObject> Frames(byte[] bytes) =>
        Encoding.UTF8.GetString(bytes)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(chunk => JsonNode.Parse(chunk)!.AsObject())
            .ToList();

    private static JsonObject? ById(IEnumerable<JsonObject> frames, string id) =>
        frames.FirstOrDefault(frame => frame["id"]?.GetValue<string>() == id);

    private static async Task<JsonObject> WaitForFrameAsync(
        MemoryStream output,
        Func<JsonObject, bool> predicate,
        TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (DateTime.UtcNow < deadline)
        {
            var found = Frames(output.ToArray()).FirstOrDefault(predicate);
            if (found is not null) return found;
            await Task.Delay(5);
        }

        throw new TimeoutException("no matching wire frame was published");
    }

    private static async Task<JsonObject> WaitForResponseAsync(MemoryStream output, string id)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var frame = ById(Frames(output.ToArray()), id);
            if (frame is not null) return frame;
            await Task.Delay(5);
        }

        throw new TimeoutException($"no response frame for {id}");
    }

    private static AssistantMessageEvent AssistantEvent(string text) =>
        new(
            1, 1,
            new AssistantMessage(
                new MessageId("m-process"), [new TextBlock(text)], new ModelMessageSource("mock", "mock")),
            [], null)
        {
            SurfaceOp = SurfaceOp.Append,
        };

    [Fact]
    public async Task StdioProcessHostAnswersInitializeAndCompletesOnEof()
    {
        var ctx = MakeContext();
        var inputBytes = Encoding.UTF8.GetBytes(
            "{\"jsonrpc\":\"2.0\",\"id\":\"init-1\",\"method\":\"initialize\",\"params\":{\"protocolVersion\":0}}\n");
        using var input = new MemoryStream(inputBytes);
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output);
        try
        {
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            var response = ById(Frames(output.ToArray()), "init-1");
            Assert.NotNull(response);
            Assert.Equal(1, response!["result"]!["protocolVersion"]!.GetValue<int>());
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task PromptExecutorReceivesRealStdioPromptAndMessageGoesToStdout()
    {
        var ctx = MakeContext();
        var seen = new TaskCompletionSource<(string SessionId, string Text)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        AcpPromptExecutor executor = (sessionId, prompt, _) =>
        {
            var text = prompt.OfType<JsonObject>()
                .Select(block => block["text"]?.GetValue<string>())
                .FirstOrDefault(value => value is not null);
            seen.TrySetResult((sessionId, text ?? string.Empty));
            return Task.FromResult(new AcpPromptResult("end_turn", "pong"));
        };

        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(
            ctx, input, output, new AcpProcessHostOptions(PromptExecutor: executor));
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            input.Feed(
                "{\"jsonrpc\":\"2.0\",\"id\":\"init-2\",\"method\":\"initialize\",\"params\":{\"protocolVersion\":0}}\n");
            input.Feed(
                "{\"jsonrpc\":\"2.0\",\"id\":\"p-2\",\"method\":\"session/prompt\",\"params\":"
                + "{\"sessionId\":\"" + sessionId + "\",\"prompt\":[{\"type\":\"text\",\"text\":\"hello\"}]}}\n");

            var observed = await seen.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();
            Assert.Equal(sessionId, observed.SessionId);
            Assert.Equal("hello", observed.Text);

            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            var frames = Frames(output.ToArray());
            var response = ById(frames, "p-2");
            Assert.NotNull(response);
            Assert.Equal("end_turn", response!["result"]!["stopReason"]!.GetValue<string>());
            var update = frames.First(frame =>
                frame["method"]?.GetValue<string>() == "session/update"
                && frame["params"]!["update"]!["sessionUpdate"]?.GetValue<string>() == "agent_message_chunk");
            Assert.Equal(sessionId, update["params"]!["sessionId"]!.GetValue<string>());
            Assert.Equal("pong", update["params"]!["update"]!["content"]!["text"]!.GetValue<string>());
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task SessionEventProjectsToStdoutThroughTheProcessHostSink()
    {
        var ctx = MakeContext();
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output);
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var session = ctx.Get<SessionStore>(SessionStore.ServiceName)!
                .Create(id: new SessionId(sessionId));

            ctx.Emit(SessionStore.EventEvent, session, AssistantEvent("from-event"));
            await host.Runtime.OutputTail.DrainAsync();

            var update = Frames(output.ToArray()).First(frame =>
                frame["method"]?.GetValue<string>() == "session/update"
                && frame["params"]!["update"]!["sessionUpdate"]?.GetValue<string>() == "agent_message_chunk");
            Assert.Equal(sessionId, update["params"]!["sessionId"]!.GetValue<string>());
            Assert.Equal("from-event", update["params"]!["update"]!["content"]!["text"]!.GetValue<string>());
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public void ProcessHostFailsLoudWhenRequiredHostServicesAreMissing()
    {
        var ctx = new Context();
        using var input = new MemoryStream();
        using var output = new MemoryStream();

        var missingSessions = Assert.Throws<InvalidOperationException>(
            () => new AcpProcessHost(ctx, input, output));
        Assert.Contains("sessions service", missingSessions.Message);

        _ = new SessionStore(ctx);
        var missingAgents = Assert.Throws<InvalidOperationException>(
            () => new AcpProcessHost(ctx, input, output));
        Assert.Contains("agents service", missingAgents.Message);
    }

    [Fact]
    public async Task IdleCancelReachesTheRegisteredAgentThroughTheProcessHost()
    {
        var ctx = MakeContext();
        var cancelled = new TaskCompletionSource<AgentCancelCause>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output);
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var agent = new CancelRecordingAgent(new SessionId(sessionId), ctx, cancelled);
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);

            input.Feed(Notification("session/cancel", new JsonObject { ["sessionId"] = sessionId }));

            var cause = await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsType<UserAgentCancel>(cause);
            Assert.Empty(Frames(output.ToArray()));
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task UnknownSessionCancelNeverReachesAnyRegisteredAgent()
    {
        var ctx = MakeContext();
        var cancelled = new TaskCompletionSource<AgentCancelCause>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output);
        Action? detach = null;
        try
        {
            // 代理注册表里有这个 id，但 ACP 会话注册表没有；桥的 Contains 门必须先挡掉。
            var agent = new CancelRecordingAgent(new SessionId("gone"), ctx, cancelled);
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);

            input.Feed(Notification("session/cancel", new JsonObject { ["sessionId"] = "gone" }));
            // 通知没有响应帧；后随请求是顺序锚点，保证取消已经分派完。
            input.Feed(Request("probe-unknown", "initialize", new JsonObject { ["protocolVersion"] = 0 }));
            var probe = await WaitForResponseAsync(output, "probe-unknown");

            Assert.Equal(1, probe["result"]!["protocolVersion"]!.GetValue<int>());
            Assert.False(cancelled.Task.IsCompleted);
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ActivePromptCancelDoesNotAlsoCancelTheRegisteredAgent()
    {
        var ctx = MakeContext();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource<AgentCancelCause>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        AcpPromptExecutor executor = async (_, _, token) =>
        {
            started.TrySetResult();
            var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = token.Register(() => released.TrySetResult());
            await released.Task;
            return new AcpPromptResult("cancelled");
        };

        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(PromptExecutor: executor));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var agent = new CancelRecordingAgent(new SessionId(sessionId), ctx, cancelled);
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);

            input.Feed(Request("p-active", "session/prompt", new JsonObject
            {
                ["sessionId"] = sessionId,
                ["prompt"] = new JsonArray(
                    new JsonObject { ["type"] = "text", ["text"] = "hello" }),
            }));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            input.Feed(Notification("session/cancel", new JsonObject { ["sessionId"] = sessionId }));
            var response = await WaitForResponseAsync(output, "p-active");
            await host.Runtime.Host.DrainAsync();

            Assert.Equal("cancelled", response["result"]!["stopReason"]!.GetValue<string>());
            Assert.False(cancelled.Task.IsCompleted);
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AdapterTopologyChangePublishesCompleteConfigOptionsToTheActiveSession()
    {
        var ctx = MakeContext();
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], new CatalogAdapter("mock"));
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(
            ctx, input, output,
            new AcpProcessHostOptions(
                ModelCatalog: RuntimeCatalog(llm),
                ProfileConfig: AcpProfileConfig.Create(provider: "mock", model: "mock")));
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());

            // 真 LlmRuntime.RegisterAdapter 会 emit llm/adapters-updated；桥应重新发现
            // 完整目录并把新 provider 组发给已活跃会话（bridge.spec.ts:533）。
            _ = llm.RegisterAdapter(["other"], new CatalogAdapter("other-model"));

            var frame = await WaitForFrameAsync(output, candidate =>
                candidate["method"]?.GetValue<string>() == "session/update"
                && candidate["params"]!["sessionId"]?.GetValue<string>() == sessionId
                && candidate["params"]!["update"]!["sessionUpdate"]?.GetValue<string>() == "config_option_update"
                && candidate["params"]!["update"]!["configOptions"]!
                    .AsArray().Any(option =>
                        option?["id"]?.GetValue<string>() == "model"
                        && option!["options"]!.AsArray().Any(group =>
                            group?["group"]?.GetValue<string>() == "other")));

            Assert.Equal(sessionId, frame["params"]!["sessionId"]!.GetValue<string>());
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AdapterTopologyChangePublishesToEveryActiveSession()
    {
        var ctx = MakeContext();
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], new CatalogAdapter("mock"));
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(
            ctx, input, output,
            new AcpProcessHostOptions(
                ModelCatalog: RuntimeCatalog(llm),
                ProfileConfig: AcpProfileConfig.Create(provider: "mock", model: "mock")));
        try
        {
            var ids = new[]
            {
                host.Runtime.Host.Sessions.Create(Path.GetTempPath()),
                host.Runtime.Host.Sessions.Create(Path.GetTempPath()),
            };

            _ = llm.RegisterAdapter(["other"], new CatalogAdapter("other-model"));

            await WaitForFrameAsync(output, _ => output.ToArray().Length >= 2 && Frames(output.ToArray())
                .Count(frame =>
                    frame["params"]!["update"]!["sessionUpdate"]?.GetValue<string>() == "config_option_update"
                    && ids.Contains(frame["params"]!["sessionId"]?.GetValue<string>())) >= 2);

            var targeted = Frames(output.ToArray())
                .Where(frame =>
                    frame["params"]!["update"]!["sessionUpdate"]?.GetValue<string>() == "config_option_update")
                .Select(frame => frame["params"]!["sessionId"]!.GetValue<string>())
                .ToHashSet(StringComparer.Ordinal);
            Assert.Equal(ids.ToHashSet(StringComparer.Ordinal), targeted);
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AdapterTopologyChangeNeverRepublishesAClosedSession()
    {
        var ctx = MakeContext();
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], new CatalogAdapter("mock"));
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(
            ctx, input, output,
            new AcpProcessHostOptions(
                ModelCatalog: RuntimeCatalog(llm),
                ProfileConfig: AcpProfileConfig.Create(provider: "mock", model: "mock")));
        try
        {
            var closed = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var active = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            Assert.True(host.Runtime.Host.Sessions.Close(closed));

            _ = llm.RegisterAdapter(["other"], new CatalogAdapter("other-model"));
            await WaitForFrameAsync(output, candidate =>
                candidate["params"]!["sessionId"]?.GetValue<string>() == active
                && candidate["params"]!["update"]!["sessionUpdate"]?.GetValue<string>() == "config_option_update");
            await Task.Delay(100);

            Assert.DoesNotContain(Frames(output.ToArray()), frame =>
                frame["params"]!["sessionId"]?.GetValue<string>() == closed
                && frame["params"]!["update"]!["sessionUpdate"]?.GetValue<string>() == "config_option_update");
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task HungTopologyDiscoveryDoesNotBlockPromptOrClose()
    {
        var ctx = MakeContext();
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], new CatalogAdapter("mock"));
        var hung = new HungCatalogAdapter();
        AcpPromptExecutor executor = (_, _, _) =>
            Task.FromResult(new AcpPromptResult("end_turn"));
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(
            ctx, input, output,
            new AcpProcessHostOptions(
                PromptExecutor: executor,
                ModelCatalog: RuntimeCatalog(llm),
                ProfileConfig: AcpProfileConfig.Create(provider: "mock", model: "mock")));
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var started = DateTimeOffset.UtcNow;
            _ = llm.RegisterAdapter(["hung"], hung);
            await hung.Started.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(2));

            input.Feed(Request("hung-prompt", "session/prompt", new JsonObject
            {
                ["sessionId"] = sessionId,
                ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "go" }),
            }));
            input.Feed(Request("hung-close", "session/close", new JsonObject { ["sessionId"] = sessionId }));

            var prompt = await WaitForResponseAsync(output, "hung-prompt");
            var close = await WaitForResponseAsync(output, "hung-close");
            Assert.Equal("end_turn", prompt["result"]!["stopReason"]!.GetValue<string>());
            Assert.NotNull(close["result"]);
        }
        finally
        {
            hung.Release();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task DisposedBridgeStopsListeningToAdapterTopologyChanges()
    {
        var ctx = MakeContext();
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], new CatalogAdapter("mock"));
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(
            ctx, input, output,
            new AcpProcessHostOptions(
                ModelCatalog: RuntimeCatalog(llm),
                ProfileConfig: AcpProfileConfig.Create(provider: "mock", model: "mock")));
        await host.DisposeAsync();

        // 卸载后桥的会话表已清空；再造一条活跃记录，只有"订阅还没摘"才会误发。
        var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
        _ = llm.RegisterAdapter(["other"], new CatalogAdapter("other-model"));
        await Task.Delay(100);

        Assert.DoesNotContain(Frames(output.ToArray()), frame =>
            frame["params"]!["sessionId"]?.GetValue<string>() == sessionId
            && frame["params"]!["update"]!["sessionUpdate"]?.GetValue<string>() == "config_option_update");
        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>§1061：注册一个与 ACP 会话同 id 的真代理，让桥的 agentOf 能认出它。</summary>
    private static Action RegisterErrorAgent(Context ctx, SessionId id)
    {
        var agent = new CancelRecordingAgent(
            id, ctx,
            new TaskCompletionSource<AgentCancelCause>(TaskCreationOptions.RunContinuationsAsynchronously));
        return ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
    }

    private static AgentEvents ErrorEvents(Context ctx, SessionId id) =>
        AgentEvents.For(ctx, ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Get(id)!);

    private static JsonObject PromptParams(string sessionId) => new()
    {
        ["sessionId"] = sessionId,
        ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "go" }),
    };

    [Fact]
    public async Task QueuedAgentErrorRejectsTheTurnThroughTheRealEvent()
    {
        var ctx = MakeContext();
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        AcpPromptExecutor executor = (sid, _, _) =>
        {
            // 真事件源：消息已入队后才发本代理的失败（上游 turns.spec.ts:190）。
            ErrorEvents(ctx, new SessionId(sid)).EmitError(
                1, 1, new InvalidOperationException("plugin pre-step failed"));
            return Task.FromResult(new AcpPromptResult("end_turn"));
        };
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(PromptExecutor: executor));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            detach = RegisterErrorAgent(ctx, new SessionId(sessionId));

            input.Feed(Request("err-queued", "session/prompt", PromptParams(sessionId)));
            var response = await WaitForResponseAsync(output, "err-queued");

            Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
            Assert.Equal("turn failed: plugin pre-step failed", response["error"]!["message"]!.GetValue<string>());
            Assert.Null(response["result"]);
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AgentErrorBeforeTheMessageIsQueuedNeverStrikesTheTurn()
    {
        var ctx = MakeContext();
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            PromptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn"))));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            detach = RegisterErrorAgent(ctx, new SessionId(sessionId));

            // 准入期（还没有在途 prompt）的失败不应被随后开始的 prompt 认领。
            ErrorEvents(ctx, new SessionId(sessionId)).EmitError(
                1, 1, new InvalidOperationException("boot failed"));

            input.Feed(Request("err-early", "session/prompt", PromptParams(sessionId)));
            var response = await WaitForResponseAsync(output, "err-early");
            Assert.Equal("end_turn", response["result"]!["stopReason"]!.GetValue<string>());
            Assert.Null(response["error"]);
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AgentErrorFromAnUnownedImpostorNeverStrikesTheTurn()
    {
        var ctx = MakeContext();
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        // impostor 与真代理共用 prompt 的 sessionId（同 id、不同引用），只有这样
        // 去掉 ownership gate 才会把错误串到这条在途 prompt 上——判据才有牙齿。
        SessionId? impostorId = null;
        IAgent? impostor = null;
        AcpPromptExecutor executor = (_, _, _) =>
        {
            AgentEvents.For(ctx, impostor!).EmitError(1, 1, new InvalidOperationException("impostor failed"));
            return Task.FromResult(new AcpPromptResult("end_turn"));
        };
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(PromptExecutor: executor));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            impostorId = id;
            impostor = new CancelRecordingAgent(
                id, ctx,
                new TaskCompletionSource<AgentCancelCause>(TaskCreationOptions.RunContinuationsAsynchronously));
            detach = RegisterErrorAgent(ctx, id);
            var owned = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Get(id);
            Assert.NotNull(owned);
            Assert.NotSame(owned, impostor);

            input.Feed(Request("err-impostor", "session/prompt", PromptParams(sessionId)));
            var response = await WaitForResponseAsync(output, "err-impostor");
            Assert.Equal("end_turn", response["result"]!["stopReason"]!.GetValue<string>());
            Assert.Null(response["error"]);
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task LateAgentErrorAfterSettlementNeverStrikesTheNextPrompt()
    {
        var ctx = MakeContext();
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var emissions = 0;
        AcpPromptExecutor executor = (sid, _, _) =>
        {
            if (Interlocked.Increment(ref emissions) == 1)
            {
                ErrorEvents(ctx, new SessionId(sid)).EmitError(
                    1, 1, new InvalidOperationException("turn one failed"));
            }
            return Task.FromResult(new AcpPromptResult("end_turn"));
        };
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(PromptExecutor: executor));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            detach = RegisterErrorAgent(ctx, new SessionId(sessionId));

            input.Feed(Request("err-first", "session/prompt", PromptParams(sessionId)));
            var first = await WaitForResponseAsync(output, "err-first");
            Assert.Equal("turn failed: turn one failed", first["error"]!["message"]!.GetValue<string>());

            // 上一条已结算；迟到的错误没有在途 prompt 可认领，下一条必须干净。
            ErrorEvents(ctx, new SessionId(sessionId)).EmitError(
                2, 2, new InvalidOperationException("late failure"));
            input.Feed(Request("err-second", "session/prompt", PromptParams(sessionId)));
            var second = await WaitForResponseAsync(output, "err-second");
            Assert.Equal("end_turn", second["result"]!["stopReason"]!.GetValue<string>());
            Assert.Null(second["error"]);
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AgentErrorAfterBridgeDisposeIsIgnored()
    {
        var ctx = MakeContext();
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            PromptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn"))));
        await host.DisposeAsync();

        // 卸载后手工放一条"在途"记录并报本代理失败；订阅正确摘掉时 Observe 永远不会被调用。
        var id = new SessionId("disposed-session");
        var detach = RegisterErrorAgent(ctx, id);
        host.Runtime.PromptErrors.Begin(id.ToString());
        host.Runtime.PromptErrors.MarkQueued(id.ToString());
        ErrorEvents(ctx, id).EmitError(1, 1, new InvalidOperationException("after dispose"));

        Assert.Null(host.Runtime.PromptErrors.Take(id.ToString()));
        Assert.DoesNotContain(Frames(output.ToArray()), frame =>
            frame["method"]?.GetValue<string>() == "session/update");
        host.Runtime.PromptErrors.End(id.ToString());
        detach();
        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>§1062：状态可控的真代理，才造得出"运行中取消"与"真回 idle"两个不同观察点。</summary>
    private sealed class StatusControlledAgent(
        SessionId id,
        Context context,
        AgentStatus initialStatus,
        TaskCompletionSource<AgentCancelCause> cancelled) : IAgent
    {
        private AgentStatus _status = initialStatus;

        public SessionId Id { get; } = id;
        public AgentOptions Options { get; } = new();
        public Session Session { get; } = Session.Create(id);
        public IInbox Inbox => throw new NotSupportedException("status double holds no inbox");
        public AgentStatus Status => _status;
        public Context Ctx { get; } = context;

        public void Transition(AgentStatus status) => _status = status;

        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            cancelled.TrySetResult(cause);

        public Task WhenIdleAsync() => Task.CompletedTask;

        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
            throw new NotSupportedException("status double runs no maintenance");

        public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
            throw new NotSupportedException("status double sends no message");

        public void Followup(UserMessage message) =>
            throw new NotSupportedException("status double schedules no followup");

        public void Steer(UserMessage message) =>
            throw new NotSupportedException("status double steers no turn");

        public void Inject(UserMessage message) =>
            throw new NotSupportedException("status double injects no context");
    }

    /// <summary>执行器只在取消令牌落下后才收口，给完成门留出可观察的等待窗口。</summary>
    private static AcpPromptExecutor CancelDrivenExecutor(TaskCompletionSource started) =>
        async (_, _, token) =>
        {
            started.TrySetResult();
            var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = token.Register(() => released.TrySetResult());
            await released.Task;
            return new AcpPromptResult("cancelled");
        };

    [Fact]
    public async Task RunningCancelWaitsForTheRealIdleEventBeforeResponding()
    {
        var ctx = MakeContext();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource<AgentCancelCause>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            PromptExecutor: CancelDrivenExecutor(started)));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            var agent = new StatusControlledAgent(id, ctx, AgentStatus.Running, cancelled);
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);

            input.Feed(Request("cancel-idle-wait", "session/prompt", PromptParams(sessionId)));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            input.Feed(Notification("session/cancel", new JsonObject { ["sessionId"] = sessionId }));

            var response = WaitForResponseAsync(output, "cancel-idle-wait");
            var early = await Task.WhenAny(response, Task.Delay(400));
            Assert.NotSame(response, early);

            // 真代理回 idle 才是结算点；不能挂着等 5 秒兜底超时。
            agent.Transition(AgentStatus.Idle);
            AgentEvents.For(ctx, agent).EmitStatus(AgentStatus.Idle);
            var settled = await Task.WhenAny(response, Task.Delay(1500));
            Assert.Same(response, settled);

            var wire = await response.WaitAsync(TimeSpan.FromSeconds(1));
            Assert.Equal("cancelled", wire["result"]!["stopReason"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AnIdleStartedCancelNeedsNoStatusEventToSettle()
    {
        var ctx = MakeContext();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource<AgentCancelCause>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            PromptExecutor: CancelDrivenExecutor(started)));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            var agent = new StatusControlledAgent(id, ctx, AgentStatus.Idle, cancelled);
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);

            input.Feed(Request("cancel-from-idle", "session/prompt", PromptParams(sessionId)));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            input.Feed(Notification("session/cancel", new JsonObject { ["sessionId"] = sessionId }));

            // 从 idle 发起的取消当场结算，不发任何 agent/status 事件。
            var response = await WaitForResponseAsync(output, "cancel-from-idle")
                .WaitAsync(TimeSpan.FromMilliseconds(800));
            Assert.Equal("cancelled", response["result"]!["stopReason"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ARunningStatusDoesNotSettleTheCancelledPrompt()
    {
        var ctx = MakeContext();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource<AgentCancelCause>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            PromptExecutor: CancelDrivenExecutor(started)));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            var agent = new StatusControlledAgent(id, ctx, AgentStatus.Running, cancelled);
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);

            input.Feed(Request("cancel-running-status", "session/prompt", PromptParams(sessionId)));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            input.Feed(Notification("session/cancel", new JsonObject { ["sessionId"] = sessionId }));

            // 取消后仍在 running（维护任务）不能提前结算。
            AgentEvents.For(ctx, agent).EmitStatus(AgentStatus.Running);
            var response = WaitForResponseAsync(output, "cancel-running-status");
            var early = await Task.WhenAny(response, Task.Delay(1000));
            Assert.NotSame(response, early);

            agent.Transition(AgentStatus.Idle);
            AgentEvents.For(ctx, agent).EmitStatus(AgentStatus.Idle);
            var settled = await Task.WhenAny(response, Task.Delay(1500));
            Assert.Same(response, settled);
            Assert.Equal("cancelled", (await response)["result"]!["stopReason"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AnUnownedIdleStatusDoesNotSettleTheCancelledPrompt()
    {
        var ctx = MakeContext();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource<AgentCancelCause>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            PromptExecutor: CancelDrivenExecutor(started)));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            var agent = new StatusControlledAgent(id, ctx, AgentStatus.Running, cancelled);
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            // 同 id、不同引用：去掉 ownership gate 时这条冒充者的 idle 会串到在途取消。
            var impostor = new StatusControlledAgent(
                id, ctx, AgentStatus.Running,
                new TaskCompletionSource<AgentCancelCause>(TaskCreationOptions.RunContinuationsAsynchronously));
            Assert.NotSame(agent, impostor);

            input.Feed(Request("cancel-impostor", "session/prompt", PromptParams(sessionId)));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            input.Feed(Notification("session/cancel", new JsonObject { ["sessionId"] = sessionId }));

            AgentEvents.For(ctx, impostor).EmitStatus(AgentStatus.Idle);
            var response = WaitForResponseAsync(output, "cancel-impostor");
            var early = await Task.WhenAny(response, Task.Delay(400));
            Assert.NotSame(response, early);

            agent.Transition(AgentStatus.Idle);
            AgentEvents.For(ctx, agent).EmitStatus(AgentStatus.Idle);
            var settled = await Task.WhenAny(response, Task.Delay(1500));
            Assert.Same(response, settled);
            Assert.Equal("cancelled", (await response)["result"]!["stopReason"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AStatusAfterBridgeDisposeIsIgnored()
    {
        var ctx = MakeContext();
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output);
        await host.DisposeAsync();

        var id = new SessionId("disposed-status");
        var agent = new StatusControlledAgent(
            id, ctx, AgentStatus.Running,
            new TaskCompletionSource<AgentCancelCause>(TaskCreationOptions.RunContinuationsAsynchronously));
        var detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
        try
        {
            host.Runtime.CancelCompletions.Begin(id.ToString());
            host.Runtime.CancelCompletions.MarkQueued(id.ToString());
            host.Runtime.CancelCompletions.Cancel(id.ToString(), agentWasIdle: false);
            AgentEvents.For(ctx, agent).EmitStatus(AgentStatus.Idle);

            Assert.False(host.Runtime.CancelCompletions.IsCompleted(id.ToString()));
        }
        finally
        {
            host.Runtime.CancelCompletions.End(id.ToString());
            detach();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>§1063：真 claim 载荷；runtime 只按会话与 turn 归属，消息内容不参与归属。</summary>
    private static UserMessage ClaimMessage() =>
        new(new MessageId("m-claim"), [new TextBlock("go")], UserMessageSource.Instance);

    private static void EmitClaim(Context ctx, IAgent agent, long turn) =>
        AgentEvents.For(ctx, agent).EmitNamed(
            AgentInboxEvents.Claimed,
            new AgentInboxClaimedPayload { Agent = agent, Message = ClaimMessage(), Turn = turn });

    private static void EmitTurnEnd(Context ctx, object? session, long turn, TurnEndReason reason) =>
        ctx.Emit(SessionStore.EventEvent, session!, new TurnEndEvent(turn, reason));

    /// <summary>§1064：一条带 image 块的 assistant 事件；无 imageStore 时投影报 internal 失败。</summary>
    private static AssistantMessageEvent AssistantImageEvent(long turn) =>
        new(
            turn, 1,
            new AssistantMessage(
                new MessageId("m-fail"),
                [new ImageBlock(new ImageAttachmentRef(
                    new AttachmentId("sha256:" + new string('a', 64)), ImageMediaType.Png, 1, 1, 1))],
                new ModelMessageSource("mock", "mock")),
            [], null)
        {
            SurfaceOp = SurfaceOp.Append,
        };

    /// <summary>§1064：真 session/event 发一条会投影失败的 assistant 事件，随后排空输出尾。</summary>
    private static async Task EmitFailedAssistantAsync(
        AcpProcessHost host, Context ctx, object? session, long turn)
    {
        ctx.Emit(SessionStore.EventEvent, session!, AssistantImageEvent(turn));
        await host.Runtime.OutputTail.DrainAsync();
    }

    [Fact]
    public async Task AClaimedTurnEndSetsTheWireStopReasonThroughRealEvents()
    {
        var ctx = MakeContext();
        IAgent? agent = null;
        object? session = null;
        AcpPromptExecutor executor = (_, _, _) =>
        {
            EmitClaim(ctx, agent!, 42);
            EmitTurnEnd(ctx, session, 42, new MaxTokensTurnEnd());
            return Task.FromResult(new AcpPromptResult("end_turn"));
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(PromptExecutor: executor));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            agent = new CancelRecordingAgent(id, ctx,
                new TaskCompletionSource<AgentCancelCause>(TaskCreationOptions.RunContinuationsAsynchronously));
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);

            input.Feed(Request("claim-end", "session/prompt", PromptParams(sessionId)));
            var response = await WaitForResponseAsync(output, "claim-end");
            Assert.Equal("max_tokens", response["result"]!["stopReason"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AnEndFromAnotherTurnNeverSettlesThePrompt()
    {
        var ctx = MakeContext();
        IAgent? agent = null;
        object? session = null;
        AcpPromptExecutor executor = (_, _, _) =>
        {
            EmitClaim(ctx, agent!, 42);
            EmitTurnEnd(ctx, session, 43, new MaxTokensTurnEnd());
            return Task.FromResult(new AcpPromptResult("end_turn"));
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(PromptExecutor: executor));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            agent = new CancelRecordingAgent(id, ctx,
                new TaskCompletionSource<AgentCancelCause>(TaskCreationOptions.RunContinuationsAsynchronously));
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);

            input.Feed(Request("claim-other-turn", "session/prompt", PromptParams(sessionId)));
            var response = await WaitForResponseAsync(output, "claim-other-turn");
            Assert.Equal("end_turn", response["result"]!["stopReason"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AClaimFromAnUnownedImpostorNeverBindsThePromptTurn()
    {
        var ctx = MakeContext();
        IAgent? impostor = null;
        object? session = null;
        AcpPromptExecutor executor = (_, _, _) =>
        {
            EmitClaim(ctx, impostor!, 42);
            EmitTurnEnd(ctx, session, 42, new MaxTokensTurnEnd());
            return Task.FromResult(new AcpPromptResult("end_turn"));
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(PromptExecutor: executor));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            var owned = new CancelRecordingAgent(id, ctx,
                new TaskCompletionSource<AgentCancelCause>(TaskCreationOptions.RunContinuationsAsynchronously));
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(owned, owner: null);
            impostor = new CancelRecordingAgent(id, ctx,
                new TaskCompletionSource<AgentCancelCause>(TaskCreationOptions.RunContinuationsAsynchronously));
            Assert.NotSame(owned, impostor);
            session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);

            input.Feed(Request("claim-impostor", "session/prompt", PromptParams(sessionId)));
            var response = await WaitForResponseAsync(output, "claim-impostor");
            Assert.Equal("end_turn", response["result"]!["stopReason"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ALateClaimAndEndAfterSettlementNeverStrikeTheNextPrompt()
    {
        var ctx = MakeContext();
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            PromptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn"))));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            var agent = new CancelRecordingAgent(id, ctx,
                new TaskCompletionSource<AgentCancelCause>(TaskCreationOptions.RunContinuationsAsynchronously));
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            var session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);

            input.Feed(Request("claim-first", "session/prompt", PromptParams(sessionId)));
            var first = await WaitForResponseAsync(output, "claim-first");
            Assert.Equal("end_turn", first["result"]!["stopReason"]!.GetValue<string>());

            // 上一条已结算；迟到的 claim/end 没有在途 prompt 可认领。
            EmitClaim(ctx, agent, 42);
            EmitTurnEnd(ctx, session, 42, new MaxTokensTurnEnd());

            input.Feed(Request("claim-second", "session/prompt", PromptParams(sessionId)));
            var second = await WaitForResponseAsync(output, "claim-second");
            Assert.Equal("end_turn", second["result"]!["stopReason"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AClaimAfterBridgeDisposeIsIgnored()
    {
        var ctx = MakeContext();
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output);
        await host.DisposeAsync();

        var id = new SessionId("disposed-claim");
        var agent = new CancelRecordingAgent(id, ctx,
            new TaskCompletionSource<AgentCancelCause>(TaskCreationOptions.RunContinuationsAsynchronously));
        var detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
        try
        {
            host.Runtime.ClaimedTurns.Begin(id.ToString());
            EmitClaim(ctx, agent, 42);

            Assert.False(host.Runtime.ClaimedTurns.IsClaimed(id.ToString()));
        }
        finally
        {
            host.Runtime.ClaimedTurns.End(id.ToString());
            detach();
            await ctx.Fiber.DisposeAsync();
        }
    }

    // ---- §1065：结算前排空在途输出尾（上游 settleAfterQuiescence 的 await this.outputTail）----

    /// <summary>
    /// 结算前 drainer 被调用时才发失败，逼出"先排空再 Take"的顺序。
    /// 若 handler 不调 drainer 或在 Take 之后才调，失败永远到不了归属表，返回正常 end_turn。
    /// </summary>
    [Fact]
    public async Task AFailureArrivingOnlyAtSettleDrainRejectsThePrompt()
    {
        var ctx = MakeContext();
        IAgent? agent = null;
        object? session = null;
        AcpProcessHost? host = null;
        var drainCalled = 0;
        // executor 只发 claim、不 drain；失败在 settleDrainer 被调用时才到达输出尾。
        AcpPromptExecutor executor = (_, _, _) =>
        {
            EmitClaim(ctx, agent!, 42);
            return Task.FromResult(new AcpPromptResult("end_turn"));
        };
        Func<string, Task> settleDrainer = _ =>
        {
            Interlocked.Increment(ref drainCalled);
            ctx.Emit(SessionStore.EventEvent, session!, AssistantImageEvent(42));
            return host!.Runtime.OutputTail.DrainAsync();
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        host = new AcpProcessHost(ctx, input, output,
            new AcpProcessHostOptions(PromptExecutor: executor, SettleDrainer: settleDrainer));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            agent = new CancelRecordingAgent(id, ctx,
                new TaskCompletionSource<AgentCancelCause>(TaskCreationOptions.RunContinuationsAsynchronously));
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);

            input.Feed(Request("settle-drain", "session/prompt", PromptParams(sessionId)));
            var response = await WaitForResponseAsync(output, "settle-drain");
            Assert.True(Volatile.Read(ref drainCalled) >= 1, "结算前必须调用排空接缝");
            Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
            Assert.Equal(
                "assistant output delivery failed: cannot deliver assistant image: no attachment store is mounted",
                response["error"]!["message"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// 真在途失败：executor 返回时图片投影还卡在读回里，默认结算排空等它完成，
    /// 失败归到这条 prompt；不排空则 Take 拿到 null 误报 end_turn。
    /// </summary>
    [Fact]
    public async Task AnInFlightProjectionFailureIsCaughtBySettleDrain()
    {
        var ctx = MakeContext();
        IAgent? agent = null;
        object? session = null;
        var readGate = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivery = new AcpDeliveryServices(true, _ => new ValueTask<AcpStoredImage>(
            ThrowAfterGate(readGate.Task)));
        AcpPromptExecutor executor = (_, _, _) =>
        {
            EmitClaim(ctx, agent!, 42);
            // 不 await：投影卡在 readGate，executor 先返回。
            ctx.Emit(SessionStore.EventEvent, session!, AssistantImageEvent(42));
            return Task.FromResult(new AcpPromptResult("end_turn"));
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output,
            new AcpProcessHostOptions(PromptExecutor: executor, DeliveryServices: delivery));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            agent = new CancelRecordingAgent(id, ctx,
                new TaskCompletionSource<AgentCancelCause>(TaskCreationOptions.RunContinuationsAsynchronously));
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);

            input.Feed(Request("inflight-drain", "session/prompt", PromptParams(sessionId)));
            // 给投影一点时间排进尾并卡在 readGate，再放行让它失败。
            await Task.Delay(30);
            readGate.TrySetResult(new IOException("attachment read failed in flight"));
            var response = await WaitForResponseAsync(output, "inflight-drain");
            Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
            Assert.Contains("attachment read failed in flight", response["error"]!["message"]!.GetValue<string>());
        }
        finally
        {
            readGate.TrySetResult(new IOException("release"));
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// 结算前 join 子代理（上游 settleAfterQuiescence 的 waitForChildren）：executor 正常返回后，
    /// 子代理在 join 期间才产出一条图片投递失败事件；默认排空先 join 再 drain，失败归到本轮 →
    /// reject。若默认 drainer 去掉 join，子代理失败永不产出，Take 误报 end_turn。
    /// </summary>
    [Fact]
    public async Task ASubagentFailureJoinedBeforeSettleRejectsThePrompt()
    {
        var ctx = MakeContext();
        IAgent? agent = null;
        object? session = null;
        var joined = 0;
        AcpPromptExecutor executor = (_, _, _) =>
        {
            EmitClaim(ctx, agent!, 42);
            return Task.FromResult(new AcpPromptResult("end_turn"));
        };
        // 注入 join：子代理森林在 join 期间才把失败事件 emit 到输出尾。
        Func<IReadOnlyList<IAgent>, Task> drainDescendants = parents =>
        {
            Interlocked.Increment(ref joined);
            Assert.NotEmpty(parents);
            ctx.Emit(SessionStore.EventEvent, session!, AssistantImageEvent(42));
            return Task.CompletedTask;
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        // 不注入 SettleDrainer：走 runtime 默认（先 join 子代理再排空输出尾）。
        var host = new AcpProcessHost(ctx, input, output,
            new AcpProcessHostOptions(PromptExecutor: executor, DrainDescendants: drainDescendants));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            agent = new CancelRecordingAgent(id, ctx,
                new TaskCompletionSource<AgentCancelCause>(TaskCreationOptions.RunContinuationsAsynchronously));
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);

            input.Feed(Request("join-settle", "session/prompt", PromptParams(sessionId)));
            var response = await WaitForResponseAsync(output, "join-settle");
            Assert.True(Volatile.Read(ref joined) >= 1, "结算前必须 join 子代理森林");
            Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
            Assert.Equal(
                "assistant output delivery failed: cannot deliver assistant image: no attachment store is mounted",
                response["error"]!["message"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// 上游 settleAfterQuiescence 的 idle 格：代理还在 Running、idle 门未放行时不能 join/结算；
    /// 放行且转 Idle 后才 join 并收口。旧实现不等待直接 join，会在门放行前就把 joined 置 1。
    /// </summary>
    [Fact]
    public async Task ASettleWaitsForIdleBeforeJoiningChildren()
    {
        var ctx = MakeContext();
        IdleLoopAgent? agent = null;
        object? session = null;
        var joined = 0;
        AcpPromptExecutor executor = (_, _, _) =>
        {
            EmitClaim(ctx, agent!, 42);
            return Task.FromResult(new AcpPromptResult("end_turn"));
        };
        Func<IReadOnlyList<IAgent>, Task> drainDescendants = _ =>
        {
            Interlocked.Increment(ref joined);
            return Task.CompletedTask;
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output,
            new AcpProcessHostOptions(PromptExecutor: executor, DrainDescendants: drainDescendants));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            var cancelled = new TaskCompletionSource<AgentCancelCause>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            agent = new IdleLoopAgent(id, ctx, cancelled, AgentStatus.Running);
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);

            input.Feed(Request("idle-loop", "session/prompt", PromptParams(sessionId)));
            var response = WaitForResponseAsync(output, "idle-loop");
            var early = await Task.WhenAny(response, Task.Delay(400));
            Assert.NotSame(response, early);
            Assert.Equal(0, Volatile.Read(ref joined));

            agent.Transition(AgentStatus.Idle);
            agent.ReleaseIdle();
            var settled = await Task.WhenAny(response, Task.Delay(1500));
            Assert.Same(response, settled);
            Assert.True(Volatile.Read(ref joined) >= 1, "idle 放行后必须 join 子代理森林");
            var wire = await response.WaitAsync(TimeSpan.FromSeconds(1));
            Assert.Equal("end_turn", wire["result"]!["stopReason"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// 上游 idleSeq 快照复检：join 期间代理离开 idle，这轮不能收口；重来一轮时 join 才产出
    /// assistant 失败，归到本 prompt → reject。旧实现 join 一次就直接 Take，误报 end_turn。
    /// </summary>
    [Fact]
    public async Task ASettleRejoinsWhenAgentLeavesIdleDuringJoin()
    {
        var ctx = MakeContext();
        IdleLoopAgent? agent = null;
        object? session = null;
        var joined = 0;
        AcpPromptExecutor executor = (_, _, _) =>
        {
            EmitClaim(ctx, agent!, 42);
            return Task.FromResult(new AcpPromptResult("end_turn"));
        };
        Func<IReadOnlyList<IAgent>, Task> drainDescendants = _ =>
        {
            var n = Interlocked.Increment(ref joined);
            if (n == 1)
            {
                agent!.Transition(AgentStatus.Running);
            }
            else
            {
                ctx.Emit(SessionStore.EventEvent, session!, AssistantImageEvent(42));
                agent!.Transition(AgentStatus.Idle);
            }
            return Task.CompletedTask;
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output,
            new AcpProcessHostOptions(PromptExecutor: executor, DrainDescendants: drainDescendants));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            var cancelled = new TaskCompletionSource<AgentCancelCause>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            agent = new IdleLoopAgent(id, ctx, cancelled, AgentStatus.Idle);
            agent.ReleaseIdle();
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);

            input.Feed(Request("join-reloop", "session/prompt", PromptParams(sessionId)));
            var response = await WaitForResponseAsync(output, "join-reloop").WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(Volatile.Read(ref joined) >= 2, "join 期间离开 idle 必须重来一轮");
            Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
            Assert.Equal(
                "assistant output delivery failed: cannot deliver assistant image: no attachment store is mounted",
                response["error"]!["message"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// 上游 settleAfterQuiescence 的 children 布尔格：waitForChildren 报告 join 过孩子时，
    /// 即使此刻 status/seq 都稳定也不能收口，必须重来一轮；第二轮没有孩子才排输出尾收口。
    /// 不读布尔的实现会在第一轮就把第二轮才到达的 assistant 失败漏掉，误报 end_turn。
    /// </summary>
    [Fact]
    public async Task ASettleRejoinsWhenChildrenWereJoined()
    {
        var ctx = MakeContext();
        IdleLoopAgent? agent = null;
        object? session = null;
        var waitCalls = 0;
        AcpPromptExecutor executor = (_, _, _) =>
        {
            EmitClaim(ctx, agent!, 42);
            return Task.FromResult(new AcpPromptResult("end_turn"));
        };
        Func<IAgent, Task<bool>> waitForChildren = _ =>
        {
            var n = Interlocked.Increment(ref waitCalls);
            if (n == 2)
            {
                ctx.Emit(SessionStore.EventEvent, session!, AssistantImageEvent(42));
            }
            return Task.FromResult(n == 1);
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output,
            new AcpProcessHostOptions(
                PromptExecutor: executor,
                DrainDescendants: _ => Task.CompletedTask,
                WaitForChildren: waitForChildren));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            var cancelled = new TaskCompletionSource<AgentCancelCause>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            agent = new IdleLoopAgent(id, ctx, cancelled, AgentStatus.Idle);
            agent.ReleaseIdle();
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);

            input.Feed(Request("children-rejoin", "session/prompt", PromptParams(sessionId)));
            var response = await WaitForResponseAsync(output, "children-rejoin").WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, Volatile.Read(ref waitCalls));
            Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
            Assert.Equal(
                "assistant output delivery failed: cannot deliver assistant image: no attachment store is mounted",
                response["error"]!["message"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1110 上游 <c>settleAfterQuiescence</c> 第三格：<c>await this.outputTail</c> 之后还要
    /// <c>idleAt(idleSeq)</c> 复检（<c>session.ts:529-530</c>）——drain 期间代理离开 idle，
    /// 这轮不能收口，必须回到循环顶（<c>turns.spec.ts:888-946</c> 的 root work 不早退）。
    /// 本判据让 image 投递挂在第三格 drain 上，drain 期间把代理转成 Running，
    /// 于是第三格复检失败必须重来一轮（join 第二次）；没有这一步复检的实现会在 drain 后直接
    /// break，join 只走一次、把 drain 期间启动的 root work 落在结算之后。
    /// </summary>
    [Fact]
    public async Task ASettleRejoinsWhenAgentLeavesIdleDuringOutputDrain()
    {
        var ctx = MakeContext();
        IdleLoopAgent? agent = null;
        object? session = null;
        var joined = 0;
        var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivery = new AcpDeliveryServices(true, async _ =>
        {
            readStarted.TrySetResult();
            await releaseRead.Task.ConfigureAwait(false);
            return new AcpStoredImage(
                new ImageAttachmentRef(
                    new AttachmentId("sha256:" + new string('b', 64)), ImageMediaType.Png, 1, 1, 1),
                [1, 2, 3]);
        });
        AcpPromptExecutor executor = (_, _, _) =>
        {
            EmitClaim(ctx, agent!, 42);
            return Task.FromResult(new AcpPromptResult("end_turn"));
        };
        Func<IReadOnlyList<IAgent>, Task> drainDescendants = _ =>
        {
            var n = Interlocked.Increment(ref joined);
            if (n == 1)
            {
                // 排一条 image 到输出尾：第三格 drain 会挂在它的 readImage 上。
                ctx.Emit(SessionStore.EventEvent, session!, AssistantImageEvent(42));
            }
            else
            {
                // 回到循环顶后代理已回 idle，第二轮正常收口。
                agent!.Transition(AgentStatus.Idle);
            }

            return Task.CompletedTask;
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output,
            new AcpProcessHostOptions(
                PromptExecutor: executor,
                DeliveryServices: delivery,
                DrainDescendants: drainDescendants));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            var cancelled = new TaskCompletionSource<AgentCancelCause>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            agent = new IdleLoopAgent(id, ctx, cancelled, AgentStatus.Idle);
            agent.ReleaseIdle();
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);

            input.Feed(Request("drain-recheck", "session/prompt", PromptParams(sessionId)));
            await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // drain 正挂在 image read 上：此刻把代理转成 Running，drain 后的 idleAt 复检必须失败。
            agent.Transition(AgentStatus.Running);
            releaseRead.TrySetResult();

            var response = await WaitForResponseAsync(output, "drain-recheck").WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(Volatile.Read(ref joined) >= 2, "第三格 drain 期间离开 idle 必须重来一轮");
            Assert.Null(response["error"]);
            Assert.Equal("end_turn", response["result"]!["stopReason"]!.GetValue<string>());
        }
        finally
        {
            releaseRead.TrySetResult();
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1069 默认装配真 wire：宿主未注入 WaitForChildren 时，runtime 必须从上下文取
    /// subagents 服务（strict:false）并消费它的 children 布尔；没挂该服务的栈退化成 false，
    /// 对齐上游 subagents?.waitForChildren 的可选语义。
    /// </summary>
    [Fact]
    public async Task ASettleUsesContextSubagentWaiterByDefault()
    {
        var ctx = MakeContext();
        IdleLoopAgent? agent = null;
        object? session = null;
        var waitCalls = 0;
        AcpPromptExecutor executor = (_, _, _) =>
        {
            EmitClaim(ctx, agent!, 42);
            return Task.FromResult(new AcpPromptResult("end_turn"));
        };
        ISubagentWaiter waiter = new LambdaSubagentWaiter(_ =>
        {
            var n = Interlocked.Increment(ref waitCalls);
            if (n == 2)
            {
                ctx.Emit(SessionStore.EventEvent, session!, AssistantImageEvent(42));
            }
            return Task.FromResult(n == 1);
        });
        _ = ctx.Provide(SubagentWaiter.ServiceName, waiter);
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output,
            new AcpProcessHostOptions(PromptExecutor: executor, DrainDescendants: _ => Task.CompletedTask));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            var cancelled = new TaskCompletionSource<AgentCancelCause>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            agent = new IdleLoopAgent(id, ctx, cancelled, AgentStatus.Idle);
            agent.ReleaseIdle();
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);

            input.Feed(Request("context-waiter", "session/prompt", PromptParams(sessionId)));
            var response = await WaitForResponseAsync(output, "context-waiter").WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, Volatile.Read(ref waitCalls));
            Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
            Assert.Equal(
                "assistant output delivery failed: cannot deliver assistant image: no attachment store is mounted",
                response["error"]!["message"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    private static async Task<AcpStoredImage> ThrowAfterGate(Task<Exception> gate)
    {
        var failure = await gate.ConfigureAwait(false);
        throw failure;
    }

    // ---- §1064：assistant 输出投递失败 → 同回合 prompt 的 reject 真 wire ----

    [Fact]
    public async Task AFailedAssistantProjectionRejectsTheClaimedTurn()
    {
        var ctx = MakeContext();
        IAgent? agent = null;
        object? session = null;
        AcpProcessHost? host = null;
        AcpPromptExecutor executor = async (_, _, _) =>
        {
            EmitClaim(ctx, agent!, 42);
            await EmitFailedAssistantAsync(host!, ctx, session, 42);
            return new AcpPromptResult("end_turn");
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(PromptExecutor: executor));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            agent = new CancelRecordingAgent(id, ctx,
                new TaskCompletionSource<AgentCancelCause>(TaskCreationOptions.RunContinuationsAsynchronously));
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);

            input.Feed(Request("out-fail", "session/prompt", PromptParams(sessionId)));
            var response = await WaitForResponseAsync(output, "out-fail");
            Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
            Assert.Equal(
                "assistant output delivery failed: cannot deliver assistant image: no attachment store is mounted",
                response["error"]!["message"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AFailedAssistantFromAnotherTurnNeverRejectsThePrompt()
    {
        var ctx = MakeContext();
        IAgent? agent = null;
        object? session = null;
        AcpProcessHost? host = null;
        AcpPromptExecutor executor = async (_, _, _) =>
        {
            EmitClaim(ctx, agent!, 42);
            await EmitFailedAssistantAsync(host!, ctx, session, 43);
            return new AcpPromptResult("end_turn");
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(PromptExecutor: executor));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            agent = new CancelRecordingAgent(id, ctx,
                new TaskCompletionSource<AgentCancelCause>(TaskCreationOptions.RunContinuationsAsynchronously));
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);

            input.Feed(Request("out-other-turn", "session/prompt", PromptParams(sessionId)));
            var response = await WaitForResponseAsync(output, "out-other-turn");
            Assert.Null(response["error"]);
            Assert.Equal("end_turn", response["result"]!["stopReason"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AFailedAssistantWithoutAClaimNeverRejectsThePrompt()
    {
        var ctx = MakeContext();
        object? session = null;
        AcpProcessHost? host = null;
        AcpPromptExecutor executor = async (_, _, _) =>
        {
            // 没有 claim，所以失败事件到达时没有在途回合可认领（上游 inflight 为 undefined）。
            await EmitFailedAssistantAsync(host!, ctx, session, 42);
            return new AcpPromptResult("end_turn");
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(PromptExecutor: executor));
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: new SessionId(sessionId));

            input.Feed(Request("no-claim", "session/prompt", PromptParams(sessionId)));
            var response = await WaitForResponseAsync(output, "no-claim");
            Assert.Null(response["error"]);
            Assert.Equal("end_turn", response["result"]!["stopReason"]!.GetValue<string>());
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ALateFailureAfterSettlementNeverStrikesTheNextPrompt()
    {
        var ctx = MakeContext();
        IAgent? agent = null;
        object? session = null;
        AcpProcessHost? host = null;
        var call = 0;
        AcpPromptExecutor executor = async (_, _, _) =>
        {
            call++;
            EmitClaim(ctx, agent!, 42);
            if (call == 1)
            {
                await EmitFailedAssistantAsync(host!, ctx, session, 42);
            }
            return new AcpPromptResult("end_turn");
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(PromptExecutor: executor));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            agent = new CancelRecordingAgent(id, ctx,
                new TaskCompletionSource<AgentCancelCause>(TaskCreationOptions.RunContinuationsAsynchronously));
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            session = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);

            input.Feed(Request("out-first", "session/prompt", PromptParams(sessionId)));
            var first = await WaitForResponseAsync(output, "out-first");
            Assert.Equal("assistant output delivery failed: cannot deliver assistant image: no attachment store is mounted",
                first["error"]!["message"]!.GetValue<string>());

            // 上一条已结算并摘表；迟到的失败没有在途 claim 认领，落不到下一条。
            await EmitFailedAssistantAsync(host, ctx, session, 42);

            input.Feed(Request("out-second", "session/prompt", PromptParams(sessionId)));
            var second = await WaitForResponseAsync(output, "out-second");
            Assert.Equal("end_turn", second["result"]!["stopReason"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task AnOutputFailureAfterBridgeDisposeIsIgnored()
    {
        var ctx = MakeContext();
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output);
        await host.DisposeAsync();

        var id = new SessionId("disposed-output");
        host.Runtime.OutputFailures.Begin(id.ToString());
        // 卸载后 runtime 的输出尾已不再投影；直接 Observe 用 null active turn 模拟"没有在途 claim"。
        Assert.False(host.Runtime.OutputFailures.Observe(id.ToString(), 42, null, "late"));
        Assert.Null(host.Runtime.OutputFailures.Error(id.ToString()));
        host.Runtime.OutputFailures.End(id.ToString());
        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>
    /// §1075：session/new 把该会话控制器的 <see cref="AcpModelControl.SelectionRef"/> 交给
    /// 工厂调用点——工厂拿到的就是控制器同一份 ref，当前值即初始路由（setup 据此装进
    /// agent 作用域）。
    /// </summary>
    [Fact]
    public async Task SessionNewHandsTheControllerSelectionRefToCreator()
    {
        var ctx = MakeContext();
        var cwd = Path.GetTempPath();
        var control = NewControl(new ModelSelection { Provider = "mock", Model = "mock" });
        ModelSelectionRef? seen = null;
        AcpAgentCreator creator = (_, _, _, _, selection, _) =>
        {
            seen = selection;
            return Task.FromResult<AcpSession?>(null);
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            ModelControlFactory: _ => control,
            ProfileConfig: AcpProfileConfig.Create(provider: "profile-p", model: "profile-m"),
            AgentCreator: creator));
        try
        {
            input.Feed(Request("new-ref", "session/new", new JsonObject { ["cwd"] = cwd }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            Assert.NotNull(ById(Frames(output.ToArray()), "new-ref"));
            Assert.Same(control.SelectionRef, seen);
            Assert.Equal(new ModelSelection { Provider = "mock", Model = "mock" }, seen!.Current);
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1075：session/resume 先把已落盘请求头恢复的选择写进控制器（同一个 ref），再把
    /// 这份 ref 交给恢复工厂——工厂拿到的不是新建副本，且已带恢复后的路由。
    /// </summary>
    [Fact]
    public async Task SessionResumeHandsTheRestoredSelectionRefToResumer()
    {
        var ctx = MakeContext();
        var cwd = Path.GetTempPath();
        var control = NewControl(new ModelSelection { Provider = "mock", Model = "mock" });
        ModelSelectionRef? seen = null;
        AcpAgentResumer resumer = (_, _, _, _, selection, _) =>
        {
            seen = selection;
            return Task.FromResult<AcpSession?>(null);
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            ModelControlFactory: _ => control,
            ProfileConfig: AcpProfileConfig.Create(provider: "profile-p", model: "profile-m"),
            AgentResumer: resumer,
            LoggedRequestHeader: _ => LoggedHeader("logged", "logged-model")));
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(cwd);

            input.Feed(Request("resume-ref-close", "session/close", new JsonObject { ["sessionId"] = sessionId }));
            input.Feed(Request("resume-ref", "session/resume", new JsonObject
            {
                ["sessionId"] = sessionId,
                ["cwd"] = cwd,
            }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            Assert.NotNull(ById(Frames(output.ToArray()), "resume-ref"));
            Assert.Same(control.SelectionRef, seen);
            Assert.Equal("logged", seen!.Current!.Provider);
            Assert.Equal("logged-model", seen.Current.Model);
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    private static LlmModelInfo ImageModel(params ModelModality[] modalities) =>
        new()
        {
            Provider = "mock",
            Id = "vision",
            Name = "vision",
            InputModalities = modalities.Length == 0
                ? [ModelModality.Text, ModelModality.Image]
                : modalities,
        };

    private static AcpImagePromptFacts ImageFacts(
        Func<string?, string?, LlmModelInfo?>? resolve = null) =>
        new(true, ["image/png"], true, resolve ?? ((_, _) => ImageModel()));

    private static async Task<(bool Image, List<(string? Provider, string? Model)> Calls)>
        ReadInitializeImageAsync(
            AcpProfileConfig? profile = null,
            Func<string?, string?, LlmModelInfo?>? resolve = null,
            bool includeFacts = true)
    {
        var calls = new List<(string? Provider, string? Model)>();
        AcpImagePromptFacts? facts = null;
        if (includeFacts)
        {
            facts = ImageFacts((provider, model) =>
            {
                calls.Add((provider, model));
                return resolve?.Invoke(provider, model) ?? ImageModel();
            });
        }

        var ctx = MakeContext();
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(
            Request("init-image", "initialize", new JsonObject { ["protocolVersion"] = 0 })));
        using var output = new MemoryStream();
        var host = new AcpProcessHost(
            ctx, input, output,
            new AcpProcessHostOptions(ProfileConfig: profile, ImagePromptFacts: facts));
        try
        {
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            var response = ById(Frames(output.ToArray()), "init-image");
            Assert.NotNull(response);
            var flag = response!["result"]!["agentCapabilities"]!["promptCapabilities"]!["image"];
            return (flag?.GetValue<bool>() ?? false, calls);
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    private static AcpModelCatalog RuntimeCatalog(LlmRuntime llm) =>
        new(
            () => llm.ListProviders(),
            id => new ValueTask<IReadOnlyList<LlmModelInfo>>(llm.ListModelsAsync(id)),
            (requested, cancellationToken) => new ValueTask<LlmCallConfig>(
                llm.ResolveCallConfigAsync(new LlmCallConfig
                {
                    Provider = requested.Provider,
                    Model = requested.Model,
                    ReasoningEffort = requested.ReasoningEffort,
                }, cancellationToken)),
            (provider, model, cancellationToken) => new ValueTask<LlmResolvedModelInfo>(
                llm.ResolveModelInfoAsync(provider, model, cancellationToken)));

    private static AcpModelCatalog Catalog(string provider, string model) =>
        Catalog([provider], _ => [new LlmModelInfo { Provider = provider, Id = model, Name = model }]);

    private static AcpModelCatalog Catalog(
        IReadOnlyList<string> providers,
        Func<string, IReadOnlyList<LlmModelInfo>> models) =>
        new(
            () => providers.Select(provider => new LlmProviderInfo(provider, provider)).ToArray(),
            id => new ValueTask<IReadOnlyList<LlmModelInfo>>(models(id)),
            (requested, _) => new ValueTask<LlmCallConfig>(new LlmCallConfig
            {
                Provider = requested.Provider,
                Model = requested.Model,
                ReasoningEffort = requested.ReasoningEffort,
            }),
            (listedProvider, listedModel, _) => new ValueTask<LlmResolvedModelInfo>(
                new LlmResolvedModelInfo
                {
                    Provider = listedProvider,
                    Id = listedModel,
                    Name = listedModel,
                }));

    private static AcpModelControl NewControl(ModelSelection selection) =>
        new(
            new AcpModelCatalog(
                () => [new LlmProviderInfo("mock", "Mock")],
                _ => new ValueTask<IReadOnlyList<LlmModelInfo>>(
                    [new LlmModelInfo { Provider = "mock", Id = "mock", Name = "Mock" }]),
                (requested, _) => new ValueTask<LlmCallConfig>(new LlmCallConfig
                {
                    Provider = requested.Provider,
                    Model = requested.Model,
                    ReasoningEffort = requested.ReasoningEffort,
                }),
                (provider, model, _) => new ValueTask<LlmResolvedModelInfo>(new LlmResolvedModelInfo
                {
                    Provider = provider,
                    Id = model,
                    Name = model,
                    Reasoning = new LlmModelReasoningInfo(
                        [new LlmReasoningEffortInfo(new ReasoningEffortId("low"), "Low")], null),
                })),
            selection);

    private static string Request(string id, string method, JsonObject parameters) =>
        new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        }.ToJsonString() + "\n";

    private static string Notification(string method, JsonObject parameters) =>
        new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
            ["params"] = parameters,
        }.ToJsonString() + "\n";

    private static AcpModelControl NewRoutedControl(
        ModelSelection selection,
        params (string Provider, string Model)[] routes)
    {
        var available = routes.Length == 0
            ? new[] { (Provider: "mock", Model: "mock") }
            : routes;
        return new AcpModelControl(
            new AcpModelCatalog(
                () => available.Select(route => new LlmProviderInfo(route.Provider, route.Provider)).ToArray(),
                id => new ValueTask<IReadOnlyList<LlmModelInfo>>(
                    available
                        .Where(route => route.Provider == id)
                        .Select(route => new LlmModelInfo
                        {
                            Provider = route.Provider,
                            Id = route.Model,
                            Name = route.Model,
                        })
                        .ToArray()),
                (requested, _) => new ValueTask<LlmCallConfig>(new LlmCallConfig
                {
                    Provider = requested.Provider,
                    Model = requested.Model,
                    ReasoningEffort = requested.ReasoningEffort,
                }),
                (provider, model, _) => new ValueTask<LlmResolvedModelInfo>(
                    new LlmResolvedModelInfo
                    {
                        Provider = provider,
                        Id = model,
                        Name = model,
                        Reasoning = new LlmModelReasoningInfo(
                            [new LlmReasoningEffortInfo(new ReasoningEffortId("low"), "Low")], null),
                    })),
            selection);
    }

    private static Session StoreSession(
        Context ctx,
        string sessionId,
        string cwd,
        EpochHeader? header = null)
    {
        var options = new CreateSessionOptions { Meta = new SessionCreationMeta { Cwd = cwd } };
        if (header is not null)
        {
            options = options with
            {
                Seed = [new RequestHeaderEvent(header, RequestHeaderReason.Initial)],
            };
        }

        return ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(
            id: new SessionId(sessionId), options: options);
    }

    private static EpochHeader LoggedHeader(
        string provider,
        string model,
        string? effort = null,
        bool materialized = false) => new()
    {
        Config = new LlmCallConfig
        {
            Provider = provider,
            Model = model,
            ReasoningEffort = effort is null ? null : new ReasoningEffortId(effort),
        },
        AdapterDefaults = materialized
            ? new LlmCallConfigAdapterDefaults { ReasoningEffort = true }
            : null,
    };

    [Fact]
    public async Task ProfileConfiguredPageSizeIsUsedBySessionListOnTheWire()
    {
        var ctx = MakeContext();
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(
            ctx, input, output,
            new AcpProcessHostOptions(ProfileConfig: AcpProfileConfig.Create(1)));
        try
        {
            var cwd = Path.GetTempPath();
            var ids = Enumerable.Range(0, 3)
                .Select(_ => host.Runtime.Host.Sessions.Create(cwd))
                .ToArray();
            foreach (var sessionId in ids)
            {
                input.Feed(Request("close-" + sessionId, "session/close",
                    new JsonObject { ["sessionId"] = sessionId }));
            }
            input.Feed(Request("list-1", "session/list", new JsonObject { ["cwd"] = cwd }));
            input.Finish();

            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            var response = ById(Frames(output.ToArray()), "list-1");
            Assert.NotNull(response);
            Assert.Single(response!["result"]!["sessions"]!.AsArray());
            Assert.NotNull(response["result"]!["nextCursor"]);
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ProfilePersonaTemplateIsRenderedBeforeThePromptHitsTheExecutor()
    {
        var ctx = MakeContext();
        var selection = new ModelSelection { Provider = "mock", Model = "deepseek-v4-flash" };
        var seen = new TaskCompletionSource<IReadOnlyList<JsonObject>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        AcpPromptExecutor executor = (_, prompt, _) =>
        {
            seen.TrySetResult(prompt.OfType<JsonObject>().ToArray());
            return Task.FromResult(new AcpPromptResult("end_turn", "pong"));
        };

        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            PromptExecutor: executor,
            ProfileConfig: AcpProfileConfig.Create(personaPrefix: "Model={{model}}"),
            ModelControlFactory: _ => NewControl(selection)));
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            input.Feed(Request("p-persona", "session/prompt", new JsonObject
            {
                ["sessionId"] = sessionId,
                ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
            }));

            var prompt = await seen.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, prompt.Count);
            Assert.Equal("Model=deepseek-v4-flash", prompt[0]["text"]!.GetValue<string>());
            Assert.Equal("hello", prompt[1]["text"]!.GetValue<string>());

            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ConfiguredRouteAndFactsAdvertiseImageInputOnInitialize()
    {
        var (image, calls) = await ReadInitializeImageAsync();

        Assert.True(image);
        var call = Assert.Single(calls);
        Assert.Equal(AcpProfileConfig.UpstreamProvider, call.Provider);
        Assert.Equal(AcpProfileConfig.UpstreamModel, call.Model);
    }

    [Fact]
    public async Task ConfiguredRouteAloneDoesNotAdvertiseImageInput()
    {
        var (image, calls) = await ReadInitializeImageAsync(includeFacts: false);

        Assert.False(image);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task ExplicitProviderAndModelAreUsedByTheCapabilityGate()
    {
        var profile = AcpProfileConfig.Create(provider: "custom-provider", model: "custom-model");
        var (image, calls) = await ReadInitializeImageAsync(
            profile,
            (provider, model) => provider == "custom-provider" && model == "custom-model"
                ? ImageModel()
                : ImageModel(ModelModality.Text));

        Assert.True(image);
        var call = Assert.Single(calls);
        Assert.Equal("custom-provider", call.Provider);
        Assert.Equal("custom-model", call.Model);
    }

    [Fact]
    public async Task MissingRouteNeverConsultsTheCapabilityResolver()
    {
        var noRoute = new AcpProfileConfig(100, AcpProfileConfig.UpstreamPersonaPrefix, null, null);
        var (image, calls) = await ReadInitializeImageAsync(noRoute);

        Assert.False(image);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task ProfileRouteSeedsSessionNewConfigOptions()
    {
        var ctx = MakeContext();
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            ModelCatalog: Catalog(AcpProfileConfig.UpstreamProvider, AcpProfileConfig.UpstreamModel)));
        try
        {
            input.Feed(Request("new-route", "session/new", new JsonObject { ["cwd"] = Path.GetTempPath() }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            var response = ById(Frames(output.ToArray()), "new-route");
            Assert.NotNull(response);
            var model = Assert.Single(response!["result"]!["configOptions"]!.AsArray())!.AsObject();
            Assert.Equal("model", model["id"]!.GetValue<string>());
            Assert.Equal(
                "[\"deepseek-official\",\"deepseek-v4-flash\"]",
                model["currentValue"]!.GetValue<string>());
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ContextLlmCatalogSeedsSessionNewConfigOptionsWithoutExplicitCatalog()
    {
        var ctx = MakeContext();
        var llm = new LlmRuntime(ctx);
        // §1091：多挂一个模型使目录投影与「只补当前值」可区分（变异 M1091-D 的牙齿）。
        _ = llm.RegisterAdapter(["mock"], new CatalogAdapter("mock", "mock-extra"));
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            ProfileConfig: AcpProfileConfig.Create(provider: "mock", model: "mock")));
        try
        {
            input.Feed(Request("new-llm", "session/new", new JsonObject { ["cwd"] = Path.GetTempPath() }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            var response = ById(Frames(output.ToArray()), "new-llm");
            Assert.NotNull(response);
            var model = Assert.Single(response!["result"]!["configOptions"]!.AsArray())!.AsObject();
            Assert.Equal("model", model["id"]!.GetValue<string>());
            Assert.Equal("[\"mock\",\"mock\"]", model["currentValue"]!.GetValue<string>());
            var group = Assert.Single(model["options"]!.AsArray())!.AsObject();
            Assert.Equal("mock", group["group"]!.GetValue<string>());
            var listed = group["options"]!.AsArray();
            Assert.Equal(2, listed.Count);
            var option = Assert.IsType<JsonObject>(listed[0]);
            Assert.Equal("[\"mock\",\"mock\"]", option["value"]!.GetValue<string>());
            Assert.Equal("mock", option["name"]!.GetValue<string>());
            var extra = Assert.IsType<JsonObject>(listed[1]);
            Assert.Equal("[\"mock\",\"mock-extra\"]", extra["value"]!.GetValue<string>());
            Assert.Equal("mock-extra", extra["name"]!.GetValue<string>());
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task EmptyContextLlmCatalogDoesNotBreakSessionNewConfigOptions()
    {
        var ctx = MakeContext();
        _ = new LlmRuntime(ctx);
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            ProfileConfig: AcpProfileConfig.Create(provider: "mock", model: "mock")));
        try
        {
            input.Feed(Request("new-empty-llm", "session/new", new JsonObject { ["cwd"] = Path.GetTempPath() }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            var response = ById(Frames(output.ToArray()), "new-empty-llm");
            Assert.NotNull(response);
            var created = Assert.IsType<JsonObject>(response!["result"]);
            Assert.False(string.IsNullOrEmpty(created["sessionId"]!.GetValue<string>()));
            Assert.Empty(created["configOptions"]!.AsArray());
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ExplicitModelCatalogStillWinsOverContextLlmFallback()
    {
        var ctx = MakeContext();
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], new CatalogAdapter("mock"));
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            ProfileConfig: AcpProfileConfig.Create(provider: "explicit", model: "explicit-model"),
            ModelCatalog: Catalog("explicit", "explicit-model")));
        try
        {
            input.Feed(Request("new-explicit", "session/new", new JsonObject { ["cwd"] = Path.GetTempPath() }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            var response = ById(Frames(output.ToArray()), "new-explicit");
            Assert.NotNull(response);
            var model = Assert.Single(response!["result"]!["configOptions"]!.AsArray())!.AsObject();
            Assert.Equal(
                "[\"explicit\",\"explicit-model\"]", model["currentValue"]!.GetValue<string>());
            var group = Assert.Single(model["options"]!.AsArray())!.AsObject();
            Assert.Equal("explicit", group["group"]!.GetValue<string>());
            var option = Assert.Single(group["options"]!.AsArray())!.AsObject();
            Assert.Equal("[\"explicit\",\"explicit-model\"]", option["value"]!.GetValue<string>());
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ExplicitEmptyRouteStillSeedsSessionNewFromAgentOptions()
    {
        var profile = new AcpProfileConfig(
            100, AcpProfileConfig.UpstreamPersonaPrefix, string.Empty, string.Empty);
        var ctx = MakeContext();
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            ProfileConfig: profile,
            ModelCatalog: Catalog(string.Empty, string.Empty)));
        try
        {
            input.Feed(Request("new-empty-route", "session/new", new JsonObject { ["cwd"] = Path.GetTempPath() }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            var response = ById(Frames(output.ToArray()), "new-empty-route");
            Assert.NotNull(response);
            var model = Assert.Single(response!["result"]!["configOptions"]!.AsArray())!.AsObject();
            Assert.Equal("[\"\",\"\"]", model["currentValue"]!.GetValue<string>());
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ProfileRouteSeedsPromptPersonaWithoutHostFactory()
    {
        var ctx = MakeContext();
        var seen = new TaskCompletionSource<IReadOnlyList<JsonObject>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        AcpPromptExecutor executor = (_, prompt, _) =>
        {
            seen.TrySetResult(prompt.OfType<JsonObject>().ToArray());
            return Task.FromResult(new AcpPromptResult("end_turn", "pong"));
        };

        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            PromptExecutor: executor,
            ModelCatalog: Catalog(AcpProfileConfig.UpstreamProvider, AcpProfileConfig.UpstreamModel)));
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            input.Feed(Request("p-route", "session/prompt", new JsonObject
            {
                ["sessionId"] = sessionId,
                ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
            }));

            var prompt = await seen.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, prompt.Count);
            Assert.Equal(
                "You are a coding agent powered by the deepseek-v4-flash model.",
                prompt[0]["text"]!.GetValue<string>());
            Assert.Equal("hello", prompt[1]["text"]!.GetValue<string>());

            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task MissingRouteNeverSeedsConfigOptionsOrPersona()
    {
        var noRoute = new AcpProfileConfig(100, AcpProfileConfig.UpstreamPersonaPrefix, null, null);
        var ctx = MakeContext();
        var seen = new TaskCompletionSource<IReadOnlyList<JsonObject>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        AcpPromptExecutor executor = (_, prompt, _) =>
        {
            seen.TrySetResult(prompt.OfType<JsonObject>().ToArray());
            return Task.FromResult(new AcpPromptResult("end_turn", "pong"));
        };

        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            PromptExecutor: executor,
            ProfileConfig: noRoute,
            ModelCatalog: Catalog("deepseek-official", "deepseek-v4-flash")));
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            input.Feed(Request("new-empty", "session/new", new JsonObject { ["cwd"] = Path.GetTempPath() }));
            input.Feed(Request("p-empty", "session/prompt", new JsonObject
            {
                ["sessionId"] = sessionId,
                ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
            }));

            var prompt = await seen.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));

            var frames = Frames(output.ToArray());
            var created = ById(frames, "new-empty");
            Assert.NotNull(created);
            Assert.Empty(created!["result"]!["configOptions"]!.AsArray());
            Assert.Single(prompt);
            Assert.Equal("hello", prompt[0]["text"]!.GetValue<string>());
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task HostFactoryStillWinsOverProfileFallback()
    {
        var ctx = MakeContext();
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            ModelCatalog: Catalog("deepseek-official", "deepseek-v4-flash"),
            ModelControlFactory: _ => NewControl(new ModelSelection
            {
                Provider = "custom",
                Model = "custom-model",
            })));
        try
        {
            input.Feed(Request("new-host", "session/new", new JsonObject { ["cwd"] = Path.GetTempPath() }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            var response = ById(Frames(output.ToArray()), "new-host");
            Assert.NotNull(response);
            var options = response!["result"]!["configOptions"]!.AsArray();
            var model = Assert.Single(
                options,
                option => option?["id"]?.GetValue<string>() == "model")!.AsObject();
            Assert.Equal("[\"custom\",\"custom-model\"]", model["currentValue"]!.GetValue<string>());
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ResumeRestoresTheRouteFromThePersistedRequestHeader()
    {
        var ctx = MakeContext();
        var cwd = Path.GetTempPath();
        var deployed = new ModelSelection
        {
            Provider = "deployment",
            Model = "default-model",
            ReasoningEffort = new ReasoningEffortId("high"),
        };
        var controls = new Dictionary<string, AcpModelControl>(StringComparer.Ordinal);
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            ModelControlFactory: id => controls.TryGetValue(id, out var known)
                ? known
                : controls[id] = NewRoutedControl(
                    deployed, ("deployment", "default-model"), ("logged", "logged-model")),
            LoggedRequestHeader: _ => LoggedHeader("logged", "logged-model", "low")));
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(cwd);

            input.Feed(Request("logged-close", "session/close", new JsonObject { ["sessionId"] = sessionId }));
            input.Feed(Request("logged-resume", "session/resume", new JsonObject
            {
                ["sessionId"] = sessionId,
                ["cwd"] = cwd,
            }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            var resumed = ById(Frames(output.ToArray()), "logged-resume");
            Assert.NotNull(resumed);
            var options = resumed!["result"]!["configOptions"]!.AsArray();
            var model = Assert.Single(options, item => item?["id"]?.GetValue<string>() == "model")!.AsObject();
            var reason = Assert.Single(
                options, item => item?["id"]?.GetValue<string>() == "reasoning_effort")!.AsObject();
            Assert.Equal("[\"logged\",\"logged-model\"]", model["currentValue"]!.GetValue<string>());
            Assert.Equal("low", reason["currentValue"]!.GetValue<string>());
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ResumeWithoutAPersistedHeaderIgnoresTheInMemorySelectionSnapshot()
    {
        var ctx = MakeContext();
        var cwd = Path.GetTempPath();
        var deployed = new ModelSelection
        {
            Provider = "deployment",
            Model = "default-model",
            ReasoningEffort = new ReasoningEffortId("high"),
        };
        var controls = new Dictionary<string, AcpModelControl>(StringComparer.Ordinal);
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            ModelControlFactory: id => controls.TryGetValue(id, out var known)
                ? known
                : controls[id] = NewRoutedControl(deployed, ("deployment", "default-model"))));
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(cwd);
            input.Feed(Request("no-header-set", "session/set_config_option", new JsonObject
            {
                ["sessionId"] = sessionId,
                ["configId"] = "reasoning_effort",
                ["value"] = "low",
            }));
            _ = await WaitForResponseAsync(output, "no-header-set");
            input.Feed(Request("no-header-close", "session/close", new JsonObject { ["sessionId"] = sessionId }));
            _ = await WaitForResponseAsync(output, "no-header-close");
            controls[sessionId] = NewRoutedControl(deployed, ("deployment", "default-model"));
            input.Feed(Request("no-header-resume", "session/resume", new JsonObject
            {
                ["sessionId"] = sessionId,
                ["cwd"] = cwd,
            }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            var resumed = ById(Frames(output.ToArray()), "no-header-resume");
            Assert.NotNull(resumed);
            var options = resumed!["result"]!["configOptions"]!.AsArray();
            var reason = Assert.Single(
                options, item => item?["id"]?.GetValue<string>() == "reasoning_effort")!.AsObject();
            Assert.Equal("high", reason["currentValue"]!.GetValue<string>());
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ResumeDropsAnAdapterMaterializedReasoningEffortFromThePersistedHeader()
    {
        var ctx = MakeContext();
        var cwd = Path.GetTempPath();
        var deployed = new ModelSelection
        {
            Provider = "deployment",
            Model = "default-model",
            ReasoningEffort = new ReasoningEffortId("high"),
        };
        var controls = new Dictionary<string, AcpModelControl>(StringComparer.Ordinal);
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            ModelControlFactory: id => controls.TryGetValue(id, out var known)
                ? known
                : controls[id] = NewRoutedControl(
                    deployed, ("deployment", "default-model"), ("logged", "logged-model")),
            LoggedRequestHeader: _ => LoggedHeader("logged", "logged-model", "low", materialized: true)));
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(cwd);

            input.Feed(Request("materialized-close", "session/close", new JsonObject { ["sessionId"] = sessionId }));
            input.Feed(Request("materialized-resume", "session/resume", new JsonObject
            {
                ["sessionId"] = sessionId,
                ["cwd"] = cwd,
            }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            var resumed = ById(Frames(output.ToArray()), "materialized-resume");
            Assert.NotNull(resumed);
            var options = resumed!["result"]!["configOptions"]!.AsArray();
            var model = Assert.Single(options, item => item?["id"]?.GetValue<string>() == "model")!.AsObject();
            var reason = Assert.Single(
                options, item => item?["id"]?.GetValue<string>() == "reasoning_effort")!.AsObject();
            Assert.Equal("[\"logged\",\"logged-model\"]", model["currentValue"]!.GetValue<string>());
            Assert.Equal(string.Empty, reason["currentValue"]!.GetValue<string>());
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1079：上游 listSessions / resumeSession 都判 <c>ctx.sessions.get(id) !== undefined</c>；
    /// 上下文里被别的桥/前端持有的活会话（SessionStore 有条目、本桥不接受它）既不出现在
    /// session/list（即便持久化后端列了它），也不能被 session/resume 占用（already active，
    /// 恢复工厂不被调用）；同批持久化头里的已关闭会话照常列出。
    /// </summary>
    [Fact]
    public async Task LiveSessionOutsideTheBridgeIsExcludedFromListAndResume()
    {
        var ctx = MakeContext();
        var cwd = Path.GetTempPath();
        const string liveId = "other-frontend-live";
        const string closedId = "cold-closed";
        var resumeCalls = 0;
        AcpAgentResumer resumer = (_, _, _, _, _, _) =>
        {
            resumeCalls++;
            return Task.FromResult<AcpSession?>(null);
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            AgentResumer: resumer,
            PersistedHeaderList: _ => Task.FromResult<IReadOnlyList<AcpPersistedHeader>>(
            [
                new AcpPersistedHeader(liveId, cwd, 20),
                new AcpPersistedHeader(closedId, cwd, 10),
            ]),
            PersistedHeaderStat: (id, _) => Task.FromResult<AcpPersistedHeader?>(
                id == closedId ? new AcpPersistedHeader(closedId, cwd, 10) : null)));
        try
        {
            var live = StoreSession(ctx, liveId, cwd);
            Assert.Same(live, ctx.Get<SessionStore>(SessionStore.ServiceName)!.Get(new SessionId(liveId)));

            input.Feed(Request("live-list", "session/list", new JsonObject()));
            input.Feed(Request("live-resume", "session/resume", new JsonObject
            {
                ["sessionId"] = liveId,
                ["cwd"] = cwd,
            }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            var list = ById(Frames(output.ToArray()), "live-list");
            Assert.NotNull(list);
            var only = Assert.Single(list!["result"]!["sessions"]!.AsArray());
            Assert.Equal(closedId, only!["sessionId"]!.GetValue<string>());

            var resume = ById(Frames(output.ToArray()), "live-resume");
            Assert.NotNull(resume);
            Assert.NotNull(resume!["error"]);
            Assert.Equal(-32602, resume["error"]!["code"]!.GetValue<int>());
            Assert.Contains(
                "session is already active",
                resume["error"]!["message"]!.GetValue<string>());
            Assert.Equal(0, resumeCalls);
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1080：真工厂路径的会话登记后把控制器归到会话模块——<c>session/new</c> 的选项发现、
    /// <c>session/set_config_option</c> 的变更走会话模块（同一控制器的选项与快照）；
    /// <c>session/close</c> 起点置 closing 后，会话模块按 <c>session is closing</c> 拒绝
    /// 配置变更且不改控制器（旧的工厂直写路径此时仍会成功）。
    /// </summary>
    [Fact]
    public async Task OwnedSessionConfigSurfaceRejectsSetConfigWhileClosing()
    {
        var ctx = new Context();
        _ = await AgentFactoryBootstrap.InstallAsync(ctx);
        var cwd = Path.GetTempPath();
        var control = NewControl(new ModelSelection { Provider = "mock", Model = "mock" });
        var flushStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFlush = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockFlush = false;
        _ = ctx.On(SessionStore.FlushEvent, _ =>
        {
            if (!blockFlush)
            {
                // §1097：session/new 成功返回前也走持久化 flush；这一档只拦 close 的 flush。
                return Task.CompletedTask;
            }

            flushStarted.TrySetResult();
            return releaseFlush.Task;
        });
        var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
        var options = AcpCliHost.WireFactory(
            new AcpProcessHostOptions(
                ModelControlFactory: _ => control,
                ProfileConfig: AcpProfileConfig.Create(provider: "mock", model: "mock")),
            ctx, agents);
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, options);
        try
        {
            input.Feed(Request("cfg-new", "session/new", new JsonObject
            {
                ["cwd"] = cwd,
                ["mcpServers"] = new JsonArray(),
            }));
            var created = await WaitForResponseAsync(output, "cfg-new");
            var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
            var modelOption = created["result"]!["configOptions"]!.AsArray()
                .Single(option => option!["id"]!.GetValue<string>() == "model")!;
            Assert.Equal("[\"mock\",\"mock\"]", modelOption["currentValue"]!.GetValue<string>());

            input.Feed(Request("cfg-set", "session/set_config_option", new JsonObject
            {
                ["sessionId"] = sessionId,
                ["configId"] = "reasoning_effort",
                ["value"] = "low",
            }));
            var set = await WaitForResponseAsync(output, "cfg-set");
            Assert.Null(set["error"]);
            Assert.Equal("low", control.Snapshot()!.ReasoningEffort!.Value.Value);

            blockFlush = true;
            input.Feed(Request("cfg-close", "session/close", new JsonObject { ["sessionId"] = sessionId }));
            await flushStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            input.Feed(Request("cfg-during-close", "session/set_config_option", new JsonObject
            {
                ["sessionId"] = sessionId,
                ["configId"] = "reasoning_effort",
                ["value"] = "high",
            }));
            var during = await WaitForResponseAsync(output, "cfg-during-close");
            Assert.Equal(-32602, during["error"]!["code"]!.GetValue<int>());
            Assert.Equal($"session is closing: {sessionId}", during["error"]!["message"]!.GetValue<string>());
            Assert.Equal("low", control.Snapshot()!.ReasoningEffort!.Value.Value);

            releaseFlush.TrySetResult();
            var closed = await WaitForResponseAsync(output, "cfg-close");
            Assert.Null(closed["error"]);
        }
        finally
        {
            releaseFlush.TrySetResult();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1080：适配器拓扑变化后，已登记会话模块经自己的控制器重新发现选项，并把
    /// <c>config_option_update</c> 发到该会话的 wire 输出（不是绕过会话模块的旧发布器）。
    /// </summary>
    [Fact]
    public async Task OwnedSessionPublishesTopologyChange()
    {
        var ctx = new Context();
        _ = await AgentFactoryBootstrap.InstallAsync(ctx);
        var cwd = Path.GetTempPath();
        var control = NewControl(new ModelSelection { Provider = "mock", Model = "mock" });
        var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
        var llm = ctx.Get<LlmRuntime>(LlmRuntime.ServiceName)!;
        var options = AcpCliHost.WireFactory(
            new AcpProcessHostOptions(
                ModelControlFactory: _ => control,
                ProfileConfig: AcpProfileConfig.Create(provider: "mock", model: "mock")),
            ctx, agents);
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, options);
        try
        {
            input.Feed(Request("topo-new", "session/new", new JsonObject
            {
                ["cwd"] = cwd,
                ["mcpServers"] = new JsonArray(),
            }));
            var created = await WaitForResponseAsync(output, "topo-new");
            var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

            _ = llm.RegisterAdapter(["topo"], new CatalogAdapter("topo-model"));

            var frame = await WaitForFrameAsync(output, candidate =>
                candidate["method"]?.GetValue<string>() == "session/update"
                && candidate["params"]!["sessionId"]?.GetValue<string>() == sessionId
                && candidate["params"]!["update"]!["sessionUpdate"]?.GetValue<string>() == "config_option_update");
            var modelOption = frame["params"]!["update"]!["configOptions"]!.AsArray()
                .Single(option => option!["id"]!.GetValue<string>() == "model")!;
            Assert.Equal("[\"mock\",\"mock\"]", modelOption["currentValue"]!.GetValue<string>());
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1081：已在桥登记的会话模块自己承载 <c>prompt</c> 编排——prompt 用会话绑定的那份
    /// 控制器（上游 <c>this.modelControl.snapshot()</c>），不再在建会话之后重新向宿主的
    /// 控制器工厂要一份新控制器。
    /// </summary>
    [Fact]
    public async Task OwnedSessionPromptUsesTheBoundSessionControl()
    {
        var ctx = new Context();
        _ = await AgentFactoryBootstrap.InstallAsync(ctx);
        var cwd = Path.GetTempPath();
        var factoryCalls = 0;
        AcpPromptExecutor executor = (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn"));
        var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
        var options = AcpCliHost.WireFactory(
            new AcpProcessHostOptions(
                PromptExecutor: executor,
                ModelControlFactory: _ =>
                {
                    Interlocked.Increment(ref factoryCalls);
                    return NewControl(new ModelSelection { Provider = "mock", Model = "mock" });
                },
                ProfileConfig: AcpProfileConfig.Create(provider: "mock", model: "mock")),
            ctx, agents);
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, options);
        try
        {
            input.Feed(Request("owned-prompt-new", "session/new", new JsonObject
            {
                ["cwd"] = cwd,
                ["mcpServers"] = new JsonArray(),
            }));
            var created = await WaitForResponseAsync(output, "owned-prompt-new");
            Assert.Null(created["error"]);
            var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
            Assert.Equal(1, factoryCalls);

            input.Feed(Request("owned-prompt-go", "session/prompt", PromptParams(sessionId)));
            var prompted = await WaitForResponseAsync(output, "owned-prompt-go");
            Assert.Null(prompted["error"]);
            Assert.Equal("end_turn", prompted["result"]!["stopReason"]!.GetValue<string>());
            Assert.Equal(1, factoryCalls);
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    private sealed class CatalogAdapter(params string[] models) : LlmAdapter
    {
        public override Task<IReadOnlyList<LlmModelInfo>> ListModelsAsync(string provider) =>
            Task.FromResult<IReadOnlyList<LlmModelInfo>>(models
                .Select(model => new LlmModelInfo { Provider = provider, Id = model, Name = model })
                .ToArray());

        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) =>
            throw new NotSupportedException("catalog-only adapter");
    }

    private sealed class HungCatalogAdapter : LlmAdapter
    {
        private readonly TaskCompletionSource _started =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<IReadOnlyList<LlmModelInfo>> _models =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public override Task<IReadOnlyList<LlmModelInfo>> ListModelsAsync(string provider)
        {
            _started.TrySetResult();
            return _models.Task;
        }

        public void Release() => _models.TrySetResult([]);

        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) =>
            throw new NotSupportedException("catalog-only adapter");
    }

    /// <summary>
    /// 上游 quiescence 的 cancellationDone 竞速①：取消在代理回 idle 之前发出时，drainer 不能
    /// 裸等 WhenIdleAsync——要靠 cancelled 竞速醒来、break 出循环，让结算及时发生。
    /// 旧实现无竞速时会永久卡在 idle 门，响应永远不到。
    /// </summary>
    [Fact]
    public async Task ASettlementDrainBreaksWhenCancellationFiresBeforeIdle()
    {
        var ctx = MakeContext();
        IdleLoopAgent? agent = null;
        var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AcpPromptExecutor executor = (_, _, _) =>
            Task.FromResult(new AcpPromptResult("end_turn"));
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output,
            new AcpProcessHostOptions(
                PromptExecutor: executor,
                DrainDescendants: _ => Task.CompletedTask,
                IsCancelled: _ => aborted.Task.IsCompleted,
                CancellationDone: _ => cancelDone.Task));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            var cancelled = new TaskCompletionSource<AgentCancelCause>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            // Running + 永不 ReleaseIdle：WhenIdleAsync 永久 pending，只有取消竞速能放行。
            agent = new IdleLoopAgent(id, ctx, cancelled, AgentStatus.Running);
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            _ = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);

            input.Feed(Request("cancel-race", "session/prompt", PromptParams(sessionId)));
            var response = WaitForResponseAsync(output, "cancel-race");
            var stuck = await Task.WhenAny(response, Task.Delay(400));
            Assert.NotSame(response, stuck);

            aborted.TrySetResult();
            cancelDone.TrySetResult();
            var settled = await Task.WhenAny(response, Task.Delay(1500));
            Assert.Same(response, settled);
            Assert.Equal("end_turn", (await response)["result"]!["stopReason"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// 上游 quiescence 尾部 `if (isCancelled()) await cancelled`：竞速赢在 isCancelled 之后，
    /// 结算必须再等 cancellationDone 真完成——不能因为 break 就提前 Take。
    /// </summary>
    [Fact]
    public async Task ASettlementDrainWaitsForCancellationDoneBeforeResponding()
    {
        var ctx = MakeContext();
        var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AcpPromptExecutor executor = (_, _, _) =>
            Task.FromResult(new AcpPromptResult("end_turn"));
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output,
            new AcpProcessHostOptions(
                PromptExecutor: executor,
                DrainDescendants: _ => Task.CompletedTask,
                IsCancelled: _ => aborted.Task.IsCompleted,
                CancellationDone: _ => cancelDone.Task));
        Action? detach = null;
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(Path.GetTempPath());
            var id = new SessionId(sessionId);
            var cancelled = new TaskCompletionSource<AgentCancelCause>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var agent = new IdleLoopAgent(id, ctx, cancelled, AgentStatus.Idle);
            agent.ReleaseIdle();
            detach = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.Enter(agent, owner: null);
            _ = ctx.Get<SessionStore>(SessionStore.ServiceName)!.Create(id: id);
            aborted.TrySetResult();

            input.Feed(Request("cancel-done-wait", "session/prompt", PromptParams(sessionId)));
            var response = WaitForResponseAsync(output, "cancel-done-wait");

            // isCancelled 已 true、循环已 break，但 cancellationDone 还没完成：响应必须扣住。
            var early = await Task.WhenAny(response, Task.Delay(400));
            Assert.NotSame(response, early);

            cancelDone.TrySetResult();
            var settled = await Task.WhenAny(response, Task.Delay(1500));
            Assert.Same(response, settled);
            Assert.Equal("end_turn", (await response)["result"]!["stopReason"]!.GetValue<string>());
        }
        finally
        {
            detach?.Invoke();
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1071：session/new 把 profile 投影出的 provider/model 真交给宿主 create 工厂调用点，
    /// 连同新建的 sessionId 与 cwd；旧实现根本没有工厂接缝，替身一次都不会被调用。
    /// </summary>
    [Fact]
    public async Task SessionNewHandsProfileAgentOptionsToCreator()
    {
        var ctx = MakeContext();
        var cwd = Path.GetTempPath();
        var profile = AcpProfileConfig.Create(provider: "handoff-provider", model: "handoff-model");
        (string SessionId, string Cwd, Dsh.AgentLoop.AgentOptions? Options)? seen = null;
        AcpAgentCreator creator = (sid, realCwd, options, _, _, _) =>
        {
            seen = (sid, realCwd, options);
            return Task.FromResult<AcpSession?>(null);
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            ProfileConfig: profile, AgentCreator: creator));
        try
        {
            input.Feed(Request("handoff-new", "session/new", new JsonObject { ["cwd"] = cwd }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            var response = ById(Frames(output.ToArray()), "handoff-new");
            Assert.NotNull(response);
            var sessionId = response!["result"]!["sessionId"]!.GetValue<string>();
            Assert.NotNull(seen);
            Assert.Equal(sessionId, seen!.Value.SessionId);
            Assert.Equal(cwd, seen.Value.Cwd);
            Assert.NotNull(seen.Value.Options);
            Assert.Equal("handoff-provider", seen.Value.Options!.Provider);
            Assert.Equal("handoff-model", seen.Value.Options.Model);
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1074：session/new 把 wire 上解析出的 mcpServers 一并交给工厂调用点
    /// （上游 AcpSession.create 的 options.mcpServers）；工厂在时声明只走工厂 setup，
    /// 不再另走 handler 侧的直接挂载接缝。
    /// </summary>
    [Fact]
    public async Task SessionNewHandsParsedMcpServersToCreator()
    {
        var ctx = MakeContext();
        var cwd = Path.GetTempPath();
        IReadOnlyList<AcpMcpServer>? seen = null;
        AcpAgentCreator creator = (_, _, _, mcpServers, _, _) =>
        {
            seen = mcpServers;
            return Task.FromResult<AcpSession?>(null);
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            ProfileConfig: AcpProfileConfig.Create(provider: "mcp-provider", model: "mcp-model"),
            AgentCreator: creator));
        try
        {
            input.Feed(Request("mcp-handoff", "session/new", new JsonObject
            {
                ["cwd"] = cwd,
                ["mcpServers"] = new JsonArray(new JsonObject
                {
                    ["name"] = "fixture",
                    ["command"] = Environment.ProcessPath,
                    ["args"] = new JsonArray(JsonValue.Create("server.js")),
                }),
            }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            var response = ById(Frames(output.ToArray()), "mcp-handoff");
            Assert.NotNull(response);
            var server = Assert.IsType<AcpMcpStdioServer>(Assert.Single(seen!));
            Assert.Equal("fixture", server.Name);
            Assert.Equal(Environment.ProcessPath, server.Command);
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1071：session/resume 把同一份 profile agentOptions 交给宿主 resume 工厂调用点。
    /// 工厂收到的是 profile 投影值，不是持久化头里的路由（那条走 modelControl）。
    /// </summary>
    [Fact]
    public async Task SessionResumeHandsProfileAgentOptionsToResumer()
    {
        var ctx = MakeContext();
        var cwd = Path.GetTempPath();
        var profile = AcpProfileConfig.Create(provider: "resume-provider", model: "resume-model");
        (string SessionId, string Cwd, Dsh.AgentLoop.AgentOptions? Options)? seen = null;
        AcpAgentResumer resumer = (sid, realCwd, options, _, _, _) =>
        {
            seen = (sid, realCwd, options);
            return Task.FromResult<AcpSession?>(null);
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            ProfileConfig: profile,
            ModelCatalog: Catalog("resume-provider", "resume-model"),
            AgentResumer: resumer,
            LoggedRequestHeader: _ => LoggedHeader("logged", "logged-model")));
        try
        {
            var sessionId = host.Runtime.Host.Sessions.Create(cwd);

            input.Feed(Request("handoff-close", "session/close", new JsonObject { ["sessionId"] = sessionId }));
            input.Feed(Request("handoff-resume", "session/resume", new JsonObject
            {
                ["sessionId"] = sessionId,
                ["cwd"] = cwd,
            }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            var response = ById(Frames(output.ToArray()), "handoff-resume");
            Assert.NotNull(response);
            Assert.NotNull(seen);
            Assert.Equal(sessionId, seen!.Value.SessionId);
            Assert.Equal(cwd, seen.Value.Cwd);
            Assert.NotNull(seen.Value.Options);
            Assert.Equal("resume-provider", seen.Value.Options!.Provider);
            Assert.Equal("resume-model", seen.Value.Options.Model);
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1071：上游 agentOptions(config) 缺席键不造值——profile 显式 null 时交给工厂的
    /// AgentOptions 两格都是 null（不是空串、不是默认路由），对齐“null 才缺席”的部署规则。
    /// </summary>
    [Fact]
    public async Task MissingRouteHandsNullAgentOptionsToCreator()
    {
        var ctx = MakeContext();
        var noRoute = new AcpProfileConfig(100, AcpProfileConfig.UpstreamPersonaPrefix, null, null);
        Dsh.AgentLoop.AgentOptions? seen = null;
        AcpAgentCreator creator = (_, _, options, _, _, _) =>
        {
            seen = options;
            return Task.FromResult<AcpSession?>(null);
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            ProfileConfig: noRoute, AgentCreator: creator));
        try
        {
            input.Feed(Request("null-route-new", "session/new", new JsonObject { ["cwd"] = Path.GetTempPath() }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            Assert.NotNull(ById(Frames(output.ToArray()), "null-route-new"));
            Assert.NotNull(seen);
            Assert.Null(seen!.Provider);
            Assert.Null(seen.Model);
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>
    /// §1071：显式空串是合法选择值——交给工厂的 agentOptions 必须逐字保留空串，
    /// 不能被“缺席键不造值”的规则抹成 null（两类值在同一条投影里分叉）。
    /// </summary>
    [Fact]
    public async Task ExplicitEmptyRouteHandsEmptyAgentOptionsToCreator()
    {
        var ctx = MakeContext();
        var emptyRoute = new AcpProfileConfig(
            100, AcpProfileConfig.UpstreamPersonaPrefix, string.Empty, string.Empty);
        Dsh.AgentLoop.AgentOptions? seen = null;
        AcpAgentCreator creator = (_, _, options, _, _, _) =>
        {
            seen = options;
            return Task.FromResult<AcpSession?>(null);
        };
        using var input = new ChunkedInputStream();
        using var output = new MemoryStream();
        var host = new AcpProcessHost(ctx, input, output, new AcpProcessHostOptions(
            ProfileConfig: emptyRoute, AgentCreator: creator));
        try
        {
            input.Feed(Request("empty-route-new", "session/new", new JsonObject { ["cwd"] = Path.GetTempPath() }));
            input.Finish();
            await host.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await host.Runtime.Host.DrainAsync();

            Assert.NotNull(ById(Frames(output.ToArray()), "empty-route-new"));
            Assert.NotNull(seen);
            Assert.Equal(string.Empty, seen!.Provider);
            Assert.Equal(string.Empty, seen.Model);
        }
        finally
        {
            await host.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>默认装配判据用：把上下文里的 subagents 服务替成可控 lambda。</summary>
    private sealed class LambdaSubagentWaiter(Func<IAgent, Task<bool>> onWait) : ISubagentWaiter
    {
        public Task<bool> WaitForChildrenAsync(IAgent parent) => onWait(parent);
    }

    /// <summary>idle+seq 循环判据用：WhenIdleAsync 与 Status 都可受控，Session 用真日志（Seq 为日志长度）。</summary>
    private sealed class IdleLoopAgent(
        SessionId id,
        Context context,
        TaskCompletionSource<AgentCancelCause> cancelled,
        AgentStatus initialStatus = AgentStatus.Idle) : IAgent
    {
        private readonly TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private AgentStatus _status = initialStatus;

        public SessionId Id { get; } = id;
        public AgentOptions Options { get; } = new();
        public Session Session { get; } = Session.Create(id);
        public IInbox Inbox => throw new NotSupportedException("idle-loop double holds no inbox");
        public AgentStatus Status => _status;
        public Context Ctx { get; } = context;

        public void Transition(AgentStatus status) => _status = status;
        public void ReleaseIdle() => _idle.TrySetResult();

        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            cancelled.TrySetResult(cause);

        public Task WhenIdleAsync() => _idle.Task;

        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
            throw new NotSupportedException("idle-loop double runs no maintenance");

        public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
            throw new NotSupportedException("idle-loop double sends no message");

        public void Followup(UserMessage message) =>
            throw new NotSupportedException("idle-loop double schedules no followup");

        public void Steer(UserMessage message) =>
            throw new NotSupportedException("idle-loop double steers no turn");

        public void Inject(UserMessage message) =>
            throw new NotSupportedException("idle-loop double injects no context");
    }

    private sealed class CancelRecordingAgent(
        SessionId id,
        Context context,
        TaskCompletionSource<AgentCancelCause> cancelled) : IAgent
    {
        public SessionId Id { get; } = id;
        public AgentOptions Options { get; } = new();
        public Session Session { get; } = Session.Create(id);
        public IInbox Inbox => throw new NotSupportedException("cancel double holds no inbox");
        public AgentStatus Status => AgentStatus.Idle;
        public Context Ctx { get; } = context;

        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            cancelled.TrySetResult(cause);

        public Task WhenIdleAsync() => Task.CompletedTask;

        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
            throw new NotSupportedException("cancel double runs no maintenance");

        public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
            throw new NotSupportedException("cancel double sends no message");

        public void Followup(UserMessage message) =>
            throw new NotSupportedException("cancel double schedules no followup");

        public void Steer(UserMessage message) =>
            throw new NotSupportedException("cancel double steers no turn");

        public void Inject(UserMessage message) =>
            throw new NotSupportedException("cancel double injects no context");
    }
}
