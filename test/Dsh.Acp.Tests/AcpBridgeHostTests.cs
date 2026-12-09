namespace Dsh.Acp.Tests;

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
        public List<string> Frames { get; } = [];

        public void Write(string chunk, Action<Exception?>? callback = null) => Frames.Add(chunk);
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
}
