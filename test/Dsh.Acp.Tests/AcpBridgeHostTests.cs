namespace Dsh.Acp.Tests;

using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using Dsh.Sdk.Protocol;

/// <summary>
/// 整桥装配后的线上行为（上游 <c>index.ts:383-394</c> 的注册顺序）。
/// </summary>
public sealed class AcpBridgeHostTests
{
    private sealed class FakeInput : IJsonRpcInput
    {
        public event Action<ReadOnlyMemory<byte>>? Data;
        public event Action<Exception>? Error;
        public event Action? End;

        public void Feed(string line) => Data?.Invoke(Encoding.UTF8.GetBytes(line + "\n"));

        public void Fail(Exception error) => Error?.Invoke(error);

        public void Finish() => End?.Invoke();
    }

    private sealed class RecordingOutput : IJsonRpcOutput
    {
        private readonly List<string> _frames = [];
        private readonly object _gate = new();

        public IReadOnlyList<string> Frames
        {
            get
            {
                lock (_gate) return _frames.ToArray();
            }
        }

        public void Write(string chunk, Action<Exception?>? callback = null)
        {
            lock (_gate) _frames.Add(chunk);
        }
    }

    private static (AcpBridgeHost Host, RecordingOutput Output, FakeInput Input) Make() =>
        Make(imagePromptEnabled: false);

    private static (AcpBridgeHost Host, RecordingOutput Output, FakeInput Input) Make(bool imagePromptEnabled) =>
        Make(imagePromptEnabled, null);

    private static (AcpBridgeHost Host, RecordingOutput Output, FakeInput Input) Make(
        Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory)
    {
        var input = new FakeInput();
        var output = new RecordingOutput();
        var host = new AcpBridgeHost(input, output, configOptionsFactory: configOptionsFactory);
        return (host, output, input);
    }

    private static (AcpBridgeHost Host, RecordingOutput Output, FakeInput Input) Make(
        bool imagePromptEnabled,
        Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory)
    {
        var input = new FakeInput();
        var output = new RecordingOutput();
        var host = new AcpBridgeHost(input, output, imagePromptEnabled, configOptionsFactory);
        return (host, output, input);
    }

    private static (AcpBridgeHost Host, RecordingOutput Output, FakeInput Input) Make(
        Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory,
        AcpPromptExecutor promptExecutor)
    {
        var input = new FakeInput();
        var output = new RecordingOutput();
        var host = new AcpBridgeHost(
            input, output, configOptionsFactory: configOptionsFactory, promptExecutor: promptExecutor);
        return (host, output, input);
    }

    private static async Task AwaitWithin(Task task)
    {
        var completed = await Task.WhenAny(task, Task.Delay(500));
        Assert.Same(task, completed);
        await task;
    }

    [Fact]
    public async Task T233AnAssembledBridgeHandlesInitializeAndAuthenticate()
    {
        var (host, output, input) = Make();

        input.Feed("""
            {"jsonrpc":"2.0","id":"i1","method":"initialize","params":{"protocolVersion":0}}
            """);
        input.Feed("""
            {"jsonrpc":"2.0","id":"a1","method":"authenticate","params":{"methodId":"unused"}}
            """);
        await host.DrainAsync();

        Assert.Equal(2, output.Frames.Count);
        Assert.Equal(1, JsonNode.Parse(output.Frames[0])!["result"]!["protocolVersion"]!.GetValue<int>());
        Assert.Empty(JsonNode.Parse(output.Frames[1])!["result"]!.AsObject());
    }

    [Fact]
    public async Task T234AnAssembledBridgeRunsNewListCloseFlow()
    {
        var (host, output, input) = Make();

        input.Feed("""
            {"jsonrpc":"2.0","id":"n1","method":"session/new","params":{"cwd":"/tmp","mcpServers":[]}}
            """);
        await host.DrainAsync();
        var created = JsonNode.Parse(output.Frames[^1])!.AsObject();
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        Assert.True(host.Sessions.Contains(sessionId));

        input.Feed("""
            {"jsonrpc":"2.0","id":"c1","method":"session/close","params":{"sessionId":"PLACEHOLDER"}}
            """.Replace("PLACEHOLDER", sessionId));
        await host.DrainAsync();
        Assert.False(host.Sessions.Contains(sessionId));
    }

    [Fact]
    public async Task T235AnAssembledBridgeRejectsUnknownSessionPromptAndIgnoresUnknownCancel()
    {
        var (host, output, input) = Make();

        input.Feed("""
            {"jsonrpc":"2.0","id":"p1","method":"session/prompt","params":{"sessionId":"gone","prompt":[{"type":"text","text":"hi"}]}}
            """);
        await host.DrainAsync();
        var response = JsonNode.Parse(Assert.Single(output.Frames))!.AsObject();
        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());

        input.Feed("""
            {"jsonrpc":"2.0","method":"session/cancel","params":{"sessionId":"gone"}}
            """);
        await host.DrainAsync();
        Assert.Single(output.Frames);
    }

    [Fact]
    public async Task T2593AnAssembledBridgeDelegatesIdleCancellation()
    {
        var input = new FakeInput();
        var output = new RecordingOutput();
        var cancelledSessions = new List<string>();
        using var host = new AcpBridgeHost(input, output, cancelledSessions.Add);

        input.Feed(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = "new",
            ["method"] = "session/new",
            ["params"] = new JsonObject
            {
                ["cwd"] = Path.GetTempPath(),
                ["mcpServers"] = new JsonArray(),
            },
        }.ToJsonString());
        await host.DrainAsync();
        var sessionId = JsonNode.Parse(output.Frames[0])!["result"]!["sessionId"]!.GetValue<string>();
        var frameCount = output.Frames.Count;

        input.Feed(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = "session/cancel",
            ["params"] = new JsonObject { ["sessionId"] = sessionId },
        }.ToJsonString());
        await host.DrainAsync();

        Assert.Equal(sessionId, Assert.Single(cancelledSessions));
        Assert.Equal(frameCount, output.Frames.Count);
    }

    [Fact]
    public void T2595HostRejectsANullAutonomousCancellationCallback()
    {
        var input = new FakeInput();
        var output = new RecordingOutput();

        Assert.Throws<ArgumentNullException>(() =>
            new AcpBridgeHost(input, output, (Action<string>)null!));
    }

    [Fact]
    public async Task T303TopologyChangePublishesCompleteConfigOptions()
    {
        var (host, output, _) = Make(_ => Task.FromResult<IReadOnlyList<AcpConfigOption>>(
        [
            new AcpReasoningConfigOption("low", [new AcpConfigOptionValue("low", "Low")]),
        ]));

        await host.ConfigCatalog!.PublishAsync("sess_000001");

        var frame = JsonNode.Parse(Assert.Single(output.Frames))!;
        Assert.Equal("session/update", frame["method"]!.GetValue<string>());
        Assert.Equal("sess_000001", frame["params"]!["sessionId"]!.GetValue<string>());
        var update = frame["params"]!["update"]!;
        Assert.Equal("config_option_update", update["sessionUpdate"]!.GetValue<string>());
        var option = Assert.Single(update["configOptions"]!.AsArray())!.AsObject();
        Assert.Equal("reasoning_effort", option["id"]!.GetValue<string>());
        Assert.Equal("low", option["currentValue"]!.GetValue<string>());
    }

    [Fact]
    public async Task T304TopologyDiscoveryDoesNotBlockTheCaller()
    {
        var discovery = new TaskCompletionSource<IReadOnlyList<AcpConfigOption>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var (host, output, _) = Make(_ => discovery.Task);
        var started = DateTimeOffset.UtcNow;

        host.NotifyTopologyChanged("sess_000001");

        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromMilliseconds(100));
        Assert.Empty(output.Frames);
        discovery.TrySetResult([]);
    }

    [Fact]
    public async Task T305ASecondTopologyChangePublishesTheNewCatalog()
    {
        var current = "low";
        var (host, output, _) = Make(_ => Task.FromResult<IReadOnlyList<AcpConfigOption>>(
        [
            new AcpReasoningConfigOption(current, [new AcpConfigOptionValue(current, current)]),
        ]));

        await host.ConfigCatalog!.PublishAsync("sess_000001");
        current = "high";
        await host.ConfigCatalog!.PublishAsync("sess_000001");

        Assert.Equal(2, output.Frames.Count);
        var last = JsonNode.Parse(output.Frames[^1])!["params"]!["update"]!;
        var option = Assert.Single(last["configOptions"]!.AsArray())!.AsObject();
        Assert.Equal("high", option["currentValue"]!.GetValue<string>());
    }

    [Fact]
    public async Task T306AnAssembledBridgeTargetsTheChangedSession()
    {
        var (host, output, input) = Make(_ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]));
        input.Feed("""
            {"jsonrpc":"2.0","id":"n1","method":"session/new","params":{"cwd":"/tmp","mcpServers":[]}}
            """);
        await host.DrainAsync();
        var sessionId = JsonNode.Parse(output.Frames[^1])!["result"]!["sessionId"]!.GetValue<string>();

        await host.ConfigCatalog!.PublishAsync(sessionId);

        var frame = JsonNode.Parse(output.Frames[^1])!;
        Assert.Equal("session/update", frame["method"]!.GetValue<string>());
        Assert.Equal(sessionId, frame["params"]!["sessionId"]!.GetValue<string>());
    }

    [Fact]
    public async Task T236AnAssembledBridgeAnswersUnknownMethods()
    {
        var (host, output, input) = Make();

        input.Feed("""
            {"jsonrpc":"2.0","id":"u1","method":"session/fork","params":{}}
            """);
        await host.DrainAsync();

        var response = JsonNode.Parse(Assert.Single(output.Frames))!.AsObject();
        Assert.Equal(-32601, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("u1", response["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task T310HungDiscoveryTimesOutInsteadOfHangingThePublisher()
    {
        var hung = new TaskCompletionSource<IReadOnlyList<AcpConfigOption>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var publisher = new AcpConfigCatalogPublisher(
            _ => hung.Task,
            (_, _) => { },
            TimeSpan.FromMilliseconds(20));

        await AwaitWithin(publisher.PublishAsync("sess_000001"));
    }

    [Fact]
    public async Task T311ATimedOutDiscoveryDoesNotPublishAFrame()
    {
        var hung = new TaskCompletionSource<IReadOnlyList<AcpConfigOption>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var updates = new List<JsonObject>();
        var publisher = new AcpConfigCatalogPublisher(
            _ => hung.Task,
            (_, update) => updates.Add(update),
            TimeSpan.FromMilliseconds(20));

        await AwaitWithin(publisher.PublishAsync("sess_000001"));

        Assert.Empty(updates);
    }

    [Fact]
    public async Task T312HungTopologyDiscoveryDoesNotBlockPromptOrClose()
    {
        var calls = 0;
        var hung = new TaskCompletionSource<IReadOnlyList<AcpConfigOption>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var executor = new AcpPromptExecutor(
            (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")));
        var (host, output, input) = Make(
            _ => ++calls == 1
                ? Task.FromResult<IReadOnlyList<AcpConfigOption>>([])
                : hung.Task,
            executor);
        input.Feed("""
            {"jsonrpc":"2.0","id":"n1","method":"session/new","params":{"cwd":"/tmp","mcpServers":[]}}
            """);
        await host.DrainAsync();

        await AwaitWithin(Task.Run(() => host.NotifyTopologyChanged("sess_000001")));
        input.Feed("""
            {"jsonrpc":"2.0","id":"p1","method":"session/prompt","params":{"sessionId":"sess_000001","prompt":[{"type":"text","text":"go"}]}}
            """);
        input.Feed("""
            {"jsonrpc":"2.0","id":"c1","method":"session/close","params":{"sessionId":"sess_000001"}}
            """);
        var drain = host.DrainAsync();
        var completed = await Task.WhenAny(drain, Task.Delay(500));

        Assert.Same(drain, completed);
        await drain;
        Assert.Equal(3, output.Frames.Count);
        Assert.Contains("end_turn", output.Frames[1]);
        Assert.NotNull(JsonNode.Parse(output.Frames[2])!["result"]);
    }

    [Fact]
    public async Task T313ThePublisherRecoversAfterATimedOutDiscovery()
    {
        var calls = 0;
        var hung = new TaskCompletionSource<IReadOnlyList<AcpConfigOption>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var updates = new List<JsonObject>();
        var publisher = new AcpConfigCatalogPublisher(
            _ => ++calls == 1
                ? hung.Task
                : Task.FromResult<IReadOnlyList<AcpConfigOption>>([
                    new AcpReasoningConfigOption("high", [new AcpConfigOptionValue("high", "High")]),
                ]),
            (_, update) => updates.Add(update),
            TimeSpan.FromMilliseconds(20));

        await AwaitWithin(publisher.PublishAsync("sess_000001"));
        await AwaitWithin(publisher.PublishAsync("sess_000001"));

        var update = Assert.Single(updates);
        Assert.Equal("config_option_update", update["sessionUpdate"]!.GetValue<string>());
    }

    private static async Task<string> NewSessionAsync(
        AcpBridgeHost host, RecordingOutput output, FakeInput input)
    {
        var index = output.Frames.Count;
        input.Feed(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = $"new{index}",
            ["method"] = "session/new",
            ["params"] = new JsonObject
            {
                ["cwd"] = "/tmp",
                ["mcpServers"] = new JsonArray(),
            },
        }.ToJsonString());
        await host.DrainAsync();
        return JsonNode.Parse(output.Frames[index])!["result"]!["sessionId"]!.GetValue<string>();
    }

    private static string PromptFrame(string sessionId, string text) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = $"prompt-{text}",
        ["method"] = "session/prompt",
        ["params"] = new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray
            {
                new JsonObject { ["type"] = "text", ["text"] = text },
            },
        },
    }.ToJsonString();

    [Fact]
    public async Task T409DisposalCancelsEveryLivePromptAndClearsActiveSessions()
    {
        var started = new ConcurrentDictionary<string, TaskCompletionSource>(StringComparer.Ordinal);
        var executor = new AcpPromptExecutor(async (sessionId, prompt, token) =>
        {
            var signal = started.GetOrAdd(
                sessionId,
                _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            signal.TrySetResult();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                return new AcpPromptResult("end_turn");
            }
            catch (OperationCanceledException)
            {
                return new AcpPromptResult("cancelled");
            }
        });
        var input = new FakeInput();
        var output = new RecordingOutput();
        var host = new AcpBridgeHost(input, output, promptExecutor: executor);

        var a = await NewSessionAsync(host, output, input);
        var b = await NewSessionAsync(host, output, input);
        input.Feed(PromptFrame(a, "A"));
        input.Feed(PromptFrame(b, "B"));
        await AwaitWithin(Task.WhenAll(started[a].Task, started[b].Task));
        Assert.True(host.Sessions.Contains(a));
        Assert.True(host.Sessions.Contains(b));

        await AwaitWithin(host.DisposeAsync().AsTask());

        var stops = output.Frames.Skip(2)
            .Select(frame => JsonNode.Parse(frame)!["result"]!["stopReason"]!.GetValue<string>())
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["cancelled", "cancelled"], stops);
        Assert.Empty(host.Sessions.ActiveSessionIds());
        Assert.True(host.IsDisposed);
    }

    [Fact]
    public async Task T410DisposalAwaitsSessionTeardownAndReportsNestedFailures()
    {
        var input = new FakeInput();
        var output = new RecordingOutput();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new List<string>();
        var firstSession = string.Empty;
        var host = new AcpBridgeHost(input, output, sessionDisposer: async sessionId =>
        {
            seen.Add(sessionId);
            if (seen.Count == 2) started.TrySetResult();
            await released.Task.ConfigureAwait(false);
            if (string.Equals(sessionId, firstSession, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "first session cleanup failed [scope cleanup failed: sqlite busy; hook cleanup failed]");
            }
        });

        firstSession = await NewSessionAsync(host, output, input);
        _ = await NewSessionAsync(host, output, input);
        var disposal = host.DisposeAsync().AsTask();
        await AwaitWithin(started.Task);
        Assert.False(disposal.IsCompleted);

        released.TrySetResult();
        await AwaitWithin(disposal);

        Assert.Equal(2, seen.Count);
        Assert.Empty(host.Sessions.ActiveSessionIds());
        Assert.Equal(1, host.TeardownOutcome.Count);
        Assert.Contains(
            "first session cleanup failed [scope cleanup failed: sqlite busy; hook cleanup failed]",
            host.TeardownOutcome.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task T411ADisposedBridgeRejectsNewSessionsBeforeCreatingAnOrphan()
    {
        var (host, output, _) = Make();
        await host.DisposeAsync();

        await AwaitWithin(host.Dispatcher.HandleLineAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = "after-dispose",
            ["method"] = "session/new",
            ["params"] = new JsonObject
            {
                ["cwd"] = "/tmp",
                ["mcpServers"] = new JsonArray(),
            },
        }.ToJsonString()));

        var response = JsonNode.Parse(Assert.Single(output.Frames))!;
        Assert.Equal(
            "ACP bridge is disposed",
            response["error"]!["message"]!.GetValue<string>());
        Assert.Empty(host.Sessions.ActiveSessionIds());
    }

    [Fact]
    public async Task T412DisposalIsIdempotentAndSharesOneQuiescenceBoundary()
    {
        var input = new FakeInput();
        var output = new RecordingOutput();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var host = new AcpBridgeHost(input, output, sessionDisposer: async _ =>
        {
            Interlocked.Increment(ref calls);
            started.TrySetResult();
            await released.Task.ConfigureAwait(false);
        });
        _ = await NewSessionAsync(host, output, input);

        var first = host.DisposeAsync().AsTask();
        var second = host.DisposeAsync().AsTask();
        await AwaitWithin(started.Task);
        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted);

        released.TrySetResult();
        await AwaitWithin(Task.WhenAll(first, second));

        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Empty(host.Sessions.ActiveSessionIds());
        Assert.Same(first, second);
    }

    [Fact]
    public async Task T413DisposalDrainsDescendantsBeforeOwnSessionTeardown()
    {
        var input = new FakeInput();
        var output = new RecordingOutput();
        var order = new List<string>();
        IReadOnlyList<string> drainedParents = [];
        var session = string.Empty;
        var host = new AcpBridgeHost(
            input,
            output,
            descendantDrainer: parents =>
            {
                drainedParents = parents;
                order.Add("drained");
                return Task.CompletedTask;
            },
            sessionDisposer: _ =>
            {
                order.Add("agent disposed");
                return Task.CompletedTask;
            });
        session = await NewSessionAsync(host, output, input);

        await AwaitWithin(host.DisposeAsync().AsTask());

        Assert.Equal(["drained", "agent disposed"], order);
        Assert.Equal([session], drainedParents);
        Assert.Empty(host.Sessions.ActiveSessionIds());
    }

    [Fact]
    public async Task T414DisposalCancelsOwnPromptBeforeAwaitingDescendantDrain()
    {
        var input = new FakeInput();
        var output = new RecordingOutput();
        var order = new List<string>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drainStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executor = new AcpPromptExecutor(async (_, _, token) =>
        {
            using var registration = token.Register(() => order.Add("parent cancelled"));
            started.TrySetResult();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                return new AcpPromptResult("end_turn");
            }
            catch (OperationCanceledException)
            {
                return new AcpPromptResult("cancelled");
            }
        });
        var host = new AcpBridgeHost(
            input,
            output,
            promptExecutor: executor,
            descendantDrainer: async _ =>
            {
                order.Add("drain started");
                drainStarted.TrySetResult();
                await released.Task.ConfigureAwait(false);
            });
        var session = await NewSessionAsync(host, output, input);
        input.Feed(PromptFrame(session, "go"));
        await AwaitWithin(started.Task);

        var disposal = host.DisposeAsync().AsTask();
        await AwaitWithin(drainStarted.Task);
        Assert.Equal(["parent cancelled", "drain started"], order);
        Assert.False(disposal.IsCompleted);

        released.TrySetResult();
        await AwaitWithin(disposal);
        Assert.Empty(host.Sessions.ActiveSessionIds());
    }

    [Fact]
    public async Task T415FailedDescendantDrainIsReportedAndOwnSessionsStillDispose()
    {
        var input = new FakeInput();
        var output = new RecordingOutput();
        var seen = new List<string>();
        var host = new AcpBridgeHost(
            input,
            output,
            descendantDrainer: _ => Task.FromException(
                new InvalidOperationException("activation teardown failed")),
            sessionDisposer: session =>
            {
                seen.Add(session);
                return Task.CompletedTask;
            });
        var session = await NewSessionAsync(host, output, input);

        await AwaitWithin(host.DisposeAsync().AsTask());

        Assert.NotNull(host.SubagentDrainWarning);
        Assert.Contains(
            "subagent teardown failed",
            host.SubagentDrainWarning,
            StringComparison.Ordinal);
        Assert.Contains(
            "activation teardown failed",
            host.SubagentDrainWarning,
            StringComparison.Ordinal);
        Assert.Equal([session], seen);
        Assert.Empty(host.Sessions.ActiveSessionIds());
        Assert.False(host.TeardownOutcome.HasFailure);
    }

    [Fact]
    public async Task T416TransportEndDisposesOwnedSessionsWithoutPluginDisposal()
    {
        var input = new FakeInput();
        var output = new RecordingOutput();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new List<string>();
        var executor = new AcpPromptExecutor(async (_, _, token) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                return new AcpPromptResult("end_turn");
            }
            catch (OperationCanceledException)
            {
                return new AcpPromptResult("cancelled");
            }
        });
        var host = new AcpBridgeHost(
            input, output,
            promptExecutor: executor,
            sessionDisposer: sessionId =>
            {
                seen.Add(sessionId);
                disposed.TrySetResult();
                return Task.CompletedTask;
            });

        var session = await NewSessionAsync(host, output, input);
        input.Feed(PromptFrame(session, "A"));
        await AwaitWithin(started.Task);

        input.Finish();
        await AwaitWithin(disposed.Task);

        var stop = output.Frames.Skip(1)
            .Select(frame => JsonNode.Parse(frame)!["result"]!["stopReason"]!.GetValue<string>())
            .Single();
        Assert.Equal("cancelled", stop);
        Assert.Equal([session], seen);
        Assert.Empty(host.Sessions.ActiveSessionIds());
        // plugin/fiber 没有被卸载，仍可继续接待新会话。
        Assert.False(host.IsDisposed);
        var again = await NewSessionAsync(host, output, input);
        Assert.True(host.Sessions.Contains(again));
    }

    [Fact]
    public async Task T417TransportErrorDisposesSessionsAndCancelsPrompt()
    {
        var input = new FakeInput();
        var output = new RecordingOutput();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new List<string>();
        var executor = new AcpPromptExecutor(async (_, _, token) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                return new AcpPromptResult("end_turn");
            }
            catch (OperationCanceledException)
            {
                return new AcpPromptResult("cancelled");
            }
        });
        var host = new AcpBridgeHost(
            input, output,
            promptExecutor: executor,
            sessionDisposer: sessionId =>
            {
                seen.Add(sessionId);
                disposed.TrySetResult();
                return Task.CompletedTask;
            });

        var session = await NewSessionAsync(host, output, input);
        input.Feed(PromptFrame(session, "B"));
        await AwaitWithin(started.Task);

        input.Fail(new InvalidOperationException("client transport failed"));
        await AwaitWithin(disposed.Task);

        var stop = output.Frames.Skip(1)
            .Select(frame => JsonNode.Parse(frame)!["result"]!["stopReason"]!.GetValue<string>())
            .Single();
        Assert.Equal("cancelled", stop);
        Assert.Equal([session], seen);
        Assert.Empty(host.Sessions.ActiveSessionIds());
        Assert.False(host.IsDisposed);
    }

    [Fact]
    public async Task T418TransportDisconnectAndPluginDisposalShareOneQuiescenceBoundary()
    {
        var input = new FakeInput();
        var output = new RecordingOutput();
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var host = new AcpBridgeHost(
            input, output,
            sessionDisposer: async _ =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    firstEntered.TrySetResult();
                    await released.Task.ConfigureAwait(false);
                }
            });
        var session = await NewSessionAsync(host, output, input);

        input.Finish();
        await AwaitWithin(firstEntered.Task);
        var disposal = host.DisposeAsync().AsTask();
        Assert.False(disposal.IsCompleted);

        released.TrySetResult();
        await AwaitWithin(disposal);

        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Empty(host.Sessions.ActiveSessionIds());
        Assert.True(host.IsDisposed);
    }

    [Fact]
    public async Task T419DisposalDrainsInFlightDeliveryBeforeReleasingSessions()
    {
        var input = new FakeInput();
        var output = new RecordingOutput();
        var deliveryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executorStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // 投递独立于 prompt 取消：executor 收到 cancel 立即返回 cancelled，
        // 但 delivery 受自己的 gate 阻塞，dispose 必须等它。
        var executor = new AcpPromptExecutor(async (_, _, token) =>
        {
            executorStarted.TrySetResult();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                return new AcpPromptResult("end_turn");
            }
            catch (OperationCanceledException)
            {
                return new AcpPromptResult("cancelled");
            }
        });
        var host = new AcpBridgeHost(
            input, output,
            promptExecutor: executor,
            deliveryDrainer: async () =>
            {
                deliveryStarted.TrySetResult();
                await releaseDelivery.Task.ConfigureAwait(false);
            },
            sessionDisposer: _ => Task.CompletedTask);

        var session = await NewSessionAsync(host, output, input);
        input.Feed(PromptFrame(session, "A"));
        await AwaitWithin(executorStarted.Task);

        var disposal = host.DisposeAsync().AsTask();
        await AwaitWithin(deliveryStarted.Task);
        Assert.False(disposal.IsCompleted);
        Assert.True(host.Sessions.Contains(session));

        releaseDelivery.TrySetResult();
        await AwaitWithin(disposal);

        var stop = output.Frames.Skip(1)
            .Select(frame => JsonNode.Parse(frame)!["result"]!["stopReason"]!.GetValue<string>())
            .Single();
        Assert.Equal("cancelled", stop);
        Assert.Empty(host.Sessions.ActiveSessionIds());
        Assert.True(host.IsDisposed);
    }

    [Fact]
    public async Task T420DeliveryDrainPrecedesTeardownAndFailureStaysSeparate()
    {
        var input = new FakeInput();
        var output = new RecordingOutput();
        var order = new List<string>();
        var host = new AcpBridgeHost(
            input, output,
            deliveryDrainer: () =>
            {
                order.Add("delivery drained");
                return Task.FromException(new InvalidOperationException("attachment unavailable"));
            },
            sessionDisposer: _ =>
            {
                order.Add("session disposed");
                return Task.CompletedTask;
            });
        var session = await NewSessionAsync(host, output, input);

        await AwaitWithin(host.DisposeAsync().AsTask());

        Assert.Equal(["delivery drained", "session disposed"], order);
        Assert.Empty(host.Sessions.ActiveSessionIds());
        Assert.NotNull(host.DeliveryDrainWarning);
        Assert.Contains("assistant delivery drain failed", host.DeliveryDrainWarning, StringComparison.Ordinal);
        Assert.Contains("attachment unavailable", host.DeliveryDrainWarning, StringComparison.Ordinal);
        Assert.False(host.TeardownOutcome.HasFailure);
    }

    [Fact]
    public async Task T421TransportDisconnectAlsoDrainsInFlightDelivery()
    {
        var input = new FakeInput();
        var output = new RecordingOutput();
        var deliveryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new AcpBridgeHost(
            input, output,
            deliveryDrainer: async () =>
            {
                deliveryStarted.TrySetResult();
                await releaseDelivery.Task.ConfigureAwait(false);
            },
            sessionDisposer: _ => Task.CompletedTask);
        var session = await NewSessionAsync(host, output, input);

        input.Finish();
        await AwaitWithin(deliveryStarted.Task);
        Assert.True(host.Sessions.Contains(session));
        Assert.False(host.IsDisposed);

        releaseDelivery.TrySetResult();
        // 断连触发的 quiescence 是 fire-and-forget，等会话被移除即视为收口完成。
        await AwaitWithin(Task.Run(async () =>
        {
            while (host.Sessions.Contains(session)) await Task.Delay(10).ConfigureAwait(false);
        }));
        Assert.Empty(host.Sessions.ActiveSessionIds());
        Assert.False(host.IsDisposed);
    }
}
