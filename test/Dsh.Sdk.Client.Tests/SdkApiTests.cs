namespace Dsh.Sdk.Client.Tests;

using System.Text.Json.Nodes;

/// <summary>
/// §1051 高层 run API 判据：通知订阅 + session-tree 范围 + DeepSeekHarness 的一次完整
/// prompt→入队收据→idle 区间。断言编排与 wire 形状，不重复测帧层。
/// </summary>
public sealed class SdkApiTests
{
    private static readonly string Workspace = Path.GetFullPath(
        Path.Combine(Path.GetTempPath(), "dsh-sdk-api-tests"));

    private static SdkRuntimeLaunch Launch(long? shutdownTimeoutMs = null) => new(
        Command: "runtime",
        Args: ["--profile", "sdk"],
        WorkingDirectory: Workspace,
        Environment: () => new Dictionary<string, string?>(),
        Description: "dsh profile \"sdk\"",
        InitializeTimeoutMs: 5_000,
        RequestTimeoutMs: null,
        ShutdownTimeoutMs: shutdownTimeoutMs ?? 20,
        DisposeEofGraceMs: 30,
        DisposeGraceMs: 30);

    private static JsonNode Result(JsonNode result) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["result"] = result?.DeepClone(),
    };

    private static JsonNode Hang() => new JsonObject { ["$hang"] = true };

    private static JsonObject ServerInfo() => new()
    {
        ["serverInfo"] = new JsonObject { ["name"] = "harness-sdk", ["version"] = "9.9.9" },
    };

    private static SdkHarnessClient Client(SdkApiFactory factory, out SdkApiProcess process)
    {
        var client = new SdkHarnessClient(Launch(), factory);
        client.Start();
        process = factory.Process!;
        return client;
    }

    private static SdkDeepSeekHarness Harness(
        SdkApiFactory factory,
        Func<SdkHarnessClient>? clientFactory = null,
        SdkHarnessOptions? options = null) =>
        new(Launch(), options, clientFactory ?? (() => new SdkHarnessClient(
            Launch(),
            factory,
            SdkDisposePlatform.Windows)));

    private static JsonObject Event(string type, JsonObject data) => new()
    {
        ["type"] = type,
        ["data"] = data,
    };

    private static JsonObject Status(string sessionId, string status) => new()
    {
        ["sessionId"] = sessionId,
        ["status"] = status,
    };

    private static JsonObject SessionEvent(string sessionId, JsonNode wireEvent) => new()
    {
        ["sessionId"] = sessionId,
        ["event"] = wireEvent?.DeepClone(),
    };

    private static JsonObject Receipt(string messageId) => Event(
        "agent/inbox/spliced",
        new JsonObject
        {
            ["inserted"] = new JsonArray { new JsonObject { ["id"] = messageId } },
        });

    private static JsonObject Assistant(string text) => Event(
        "assistant/message",
        new JsonObject
        {
            ["message"] = new JsonObject
            {
                ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
            },
        });

    private static void ScriptTurn(SdkApiFactory factory, string messageId, params JsonObject[] events)
    {
        factory.Script("session/prompt", request =>
        {
            var sessionId = (string?)request?["sessionId"] ?? "root";
            foreach (var wireEvent in events)
            {
                factory.Process!.EmitNotification("session.event", SessionEvent(sessionId, wireEvent));
            }
            factory.Process!.EmitNotification("session.status", Status(sessionId, "idle"));
            return Result(new JsonObject { ["messageId"] = messageId });
        });
    }

    // ---- 客户端通知订阅 ----

    [Fact]
    public async Task SubscriptionsReceiveMatchingNotificationsInWireOrder()
    {
        var factory = new SdkApiFactory();
        var client = Client(factory, out var process);
        var all = client.Subscribe();
        var eventsOnly = client.Subscribe(notification => notification.Method == "session.event");

        process.EmitNotification("session.event", SessionEvent("s1", Assistant("one")));
        process.EmitNotification("session.status", Status("s1", "running"));
        process.EmitNotification("session.event", SessionEvent("s2", Assistant("two")));

        Assert.Equal(new[] { "session.event", "session.status", "session.event" },
            new[] { (await all.NextAsync()).Method, (await all.NextAsync()).Method, (await all.NextAsync()).Method });
        Assert.Equal("s1", (string?)(await eventsOnly.NextAsync()).Parameters["sessionId"]);
        Assert.Equal("s2", (string?)(await eventsOnly.NextAsync()).Parameters["sessionId"]);
        Assert.Null(eventsOnly.TryNext());
    }

    [Fact]
    public async Task AThrowingFilterOnlyFailsItsOwnSubscription()
    {
        var factory = new SdkApiFactory();
        var client = Client(factory, out var process);
        var broken = client.Subscribe(notification =>
        {
            if (notification.Method == "session.status") throw new InvalidOperationException("bad filter");
            return true;
        });
        var healthy = client.Subscribe();

        process.EmitNotification("session.status", Status("s1", "running"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => broken.NextAsync());
        Assert.Equal("bad filter", error.Message);
        Assert.Equal("session.status", (await healthy.NextAsync()).Method);
        Assert.Equal(1, client.ActiveSubscriptionCount);
    }

    [Fact]
    public async Task SubscriptionCloseDropsTheQueueAndRejectsParkedWaiters()
    {
        var factory = new SdkApiFactory();
        var client = Client(factory, out var process);
        var subscription = client.Subscribe();
        var parked = subscription.NextAsync(); // 先挂一个真等待者
        process.EmitNotification("session.status", Status("s1", "running"));
        process.EmitNotification("session.status", Status("s2", "running"));
        Assert.Equal("s1", (string?)(await parked).Parameters["sessionId"]); // 第二条留在队列里

        subscription.Close();

        Assert.Null(subscription.TryNext());
        await Assert.ThrowsAsync<SdkTransportClosedException>(() => subscription.NextAsync());
        Assert.Equal(0, client.ActiveSubscriptionCount);
    }

    [Fact]
    public async Task RuntimeDeathKeepsDeliveredNotificationsDrainableThenRejects()
    {
        var factory = new SdkApiFactory();
        var client = Client(factory, out var process);
        var subscription = client.Subscribe();
        process.EmitNotification("session.status", Status("s1", "running"));
        process.Exit(9);

        Assert.Equal("session.status", (await subscription.NextAsync()).Method);
        var error = await Assert.ThrowsAsync<SdkTransportClosedException>(() => subscription.NextAsync());
        Assert.Contains("exit code: 9", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SubscriptionsCreatedAfterTerminationAreBornFailed()
    {
        var factory = new SdkApiFactory();
        var client = Client(factory, out var process);
        process.Exit(3);
        await Assert.ThrowsAsync<SdkTransportClosedException>(() => client.Subscribe().NextAsync());

        var secondFactory = new SdkApiFactory();
        var second = new SdkHarnessClient(Launch(), secondFactory);
        await second.CloseAsync();
        await Assert.ThrowsAsync<SdkTransportClosedException>(() => second.Subscribe().NextAsync());
    }

    [Fact]
    public void SessionTreeScopesMultiHopLineageAndIgnoresForeignSessions()
    {
        var factory = new SdkApiFactory();
        var client = Client(factory, out var process);
        var tree = client.SubscribeSessionTree("root");

        process.EmitNotification("subagent.started", new JsonObject
        {
            ["parentSessionId"] = "root", ["childSessionId"] = "a",
        });
        process.EmitNotification("subagent.started", new JsonObject
        {
            ["parentSessionId"] = "a", ["childSessionId"] = "b",
        });
        process.EmitNotification("session.event", SessionEvent("b", Assistant("child")));
        process.EmitNotification("session.event", SessionEvent("foreign", Assistant("nope")));
        process.EmitNotification("subagent.finished", new JsonObject
        {
            ["parentSessionId"] = "b", ["childSessionId"] = "b",
        });
        process.EmitNotification("session.status", Status("root", "idle"));

        var methods = new List<string>();
        SdkHarnessNotification? notification;
        while ((notification = tree.TryNext()) is not null)
        {
            methods.Add(notification.Method + ":" + (string?)notification.Parameters["sessionId"]);
        }
        Assert.Equal(new[]
        {
            "subagent.started:",
            "subagent.started:",
            "session.event:b",
            "subagent.finished:",
            "session.status:root",
        }, methods);
    }

    // ---- 高层 run API ----

    [Fact]
    public async Task RunGatesOnTheReceiptAndSettlesAtIdleWithTheFinalResponse()
    {
        var factory = new SdkApiFactory();
        factory.Script("initialize", _ => Result(ServerInfo()));
        ScriptTurn(factory, "msg-1", Receipt("msg-1"), Assistant("hello"));
        var harness = Harness(factory);

        var result = await harness.RunAsync(SdkPromptInput.FromText("hi"), new SdkRunOptions(SessionId: "root"));

        Assert.Equal("root", result.SessionId);
        Assert.Equal("hello", result.FinalResponse);
        Assert.Equal(2, result.Events.Count);
        Assert.Equal(3, result.Notifications.Count);
        Assert.Equal(0, harness.Client.ActiveSubscriptionCount);
        var prompt = Assert.Single(factory.Process!.Requests, r => (string?)r["method"] == "session/prompt");
        Assert.Equal("hi", (string?)prompt["params"]?["contentBlocks"]?[0]?["text"]);
        Assert.Equal("text", (string?)prompt["params"]?["contentBlocks"]?[0]?["type"]);
        var initialize = Assert.Single(factory.Process!.Requests, r => (string?)r["method"] == "initialize");
        Assert.Equal(Workspace, (string?)initialize["params"]?["cwd"]);
        Assert.True(Path.IsPathFullyQualified((string)initialize["params"]!["cwd"]!));
    }

    [Fact]
    public async Task NotificationsBeforeTheReceiptAreObservedButLeftOutOfTheInterval()
    {
        var factory = new SdkApiFactory();
        factory.Script("initialize", _ => Result(ServerInfo()));
        ScriptTurn(factory, "msg-1", Assistant("stale"), Receipt("msg-1"), Assistant("fresh"));
        var harness = Harness(factory);
        var observed = new List<string>();

        var result = await harness.RunAsync(
            SdkPromptInput.FromText("hi"),
            new SdkRunOptions(SessionId: "root", OnNotification: notification => observed.Add((string?)notification.Parameters["event"]?["type"] ?? notification.Method)));

        Assert.Equal(new[] { "agent/inbox/spliced", "assistant/message", "session.status" }, observed);
        Assert.Equal(2, result.Events.Count);
        Assert.Equal("fresh", result.FinalResponse);
    }

    [Fact]
    public async Task EventsAreRootScopedWhileNotificationsCoverTheSessionTree()
    {
        var factory = new SdkApiFactory();
        factory.Script("initialize", _ => Result(ServerInfo()));
        factory.Script("session/prompt", _ =>
        {
            var process = factory.Process!;
            process.EmitNotification("subagent.started", new JsonObject
            {
                ["parentSessionId"] = "root", ["childSessionId"] = "child",
            });
            process.EmitNotification("session.event", SessionEvent("child", Assistant("child-only")));
            process.EmitNotification("session.event", SessionEvent("root", Receipt("msg-1")));
            process.EmitNotification("session.event", SessionEvent("root", Assistant("root-only")));
            process.EmitNotification("session.status", Status("child", "idle"));
            process.EmitNotification("session.status", Status("root", "idle"));
            return Result(new JsonObject { ["messageId"] = "msg-1" });
        });
        var harness = Harness(factory);

        var result = await harness.RunAsync(SdkPromptInput.FromBlocks([]), new SdkRunOptions(SessionId: "root"));

        Assert.Equal("root-only", result.FinalResponse);
        Assert.Equal(2, result.Events.Count);
        Assert.Equal(4, result.Notifications.Count);
        Assert.Contains(result.Notifications, n => (string?)n.Parameters["sessionId"] == "child");
    }

    [Theory]
    [InlineData("no-envelope")]
    [InlineData("bad-assistant")]
    [InlineData("bad-turn")]
    public async Task MalformedEventFailsAsAProtocolErrorBeforeReachingTheObserver(string shape)
    {
        var factory = new SdkApiFactory();
        factory.Script("initialize", _ => Result(ServerInfo()));
        var malformed = shape switch
        {
            "no-envelope" => new JsonObject(),
            "bad-assistant" => Event("assistant/message", new JsonObject
            {
                ["message"] = new JsonObject { ["content"] = 7 },
            }),
            _ => Event("turn/end", new JsonObject { ["reason"] = new JsonObject() }),
        };
        ScriptTurn(factory, "msg-1", Receipt("msg-1"), malformed);
        var harness = Harness(factory);
        var observed = 0;

        await Assert.ThrowsAsync<SdkProtocolException>(() => harness.RunAsync(
            SdkPromptInput.FromText("hi"),
            new SdkRunOptions(SessionId: "root", OnNotification: _ => observed++)));

        Assert.Equal(1, observed);
        Assert.Equal(0, harness.Client.ActiveSubscriptionCount);
    }

    [Fact]
    public async Task StartIsMemoizedAndTheRuntimeIsReusedAcrossSessions()
    {
        var factory = new SdkApiFactory();
        factory.Script("initialize", _ => Result(ServerInfo()));
        ScriptTurn(factory, "msg-1", Receipt("msg-1"), Assistant("one"));
        var harness = Harness(factory);

        await harness.StartAsync();
        await harness.StartAsync();
        await harness.RunAsync(SdkPromptInput.FromText("a"), new SdkRunOptions(SessionId: "s1"));
        await harness.RunAsync(SdkPromptInput.FromText("b"), new SdkRunOptions(SessionId: "s2"));

        Assert.Equal(1, factory.SpawnCount);
        Assert.Single(factory.Process!.Requests, r => (string?)r["method"] == "initialize");
        Assert.Equal(2, factory.Process!.Requests.Count(r => (string?)r["method"] == "session/prompt"));
    }

    [Fact]
    public async Task FailedHandshakeRetriesWithAFreshClientAfterSdkOwnedCleanup()
    {
        var factory = new SdkApiFactory { OnSpawn = (f, index) =>
        {
            var process = f.Process!;
            process.DiesOnEof = true;
            f.Script("initialize", _ => index == 1
                ? Result(new JsonObject())
                : Result(ServerInfo()));
        } };
        var rejected = Harness(factory);

        await Assert.ThrowsAsync<SdkProtocolException>(() => rejected.StartAsync());
        await rejected.StartAsync();

        Assert.Equal(2, factory.SpawnCount);
        Assert.Equal("harness-sdk", (await rejected.Client.InitializeAsync(
            new SdkInitializeParams(Workspace, "deepseek-official", "deepseek-v4-flash"))).Name);
    }

    [Fact]
    public async Task CleanupFailureAfterHandshakeFailurePreservesBothCauses()
    {
        var factory = new SdkApiFactory { OnSpawn = (f, _) => f.Process!.FailOnForceKill = true };
        factory.Script("initialize", _ => Result(new JsonObject()));
        var rejected = Harness(factory);
        var first = rejected.Client;

        var error = await Assert.ThrowsAsync<AggregateException>(() => rejected.StartAsync());

        Assert.Equal(2, error.InnerExceptions.Count);
        Assert.IsType<SdkProtocolException>(error.InnerExceptions[0]);
        Assert.Contains("cleanup exploded", error.InnerExceptions[1].Message, StringComparison.Ordinal);
        Assert.Same(first, rejected.Client);
    }

    [Fact]
    public async Task TerminalCloseWinsOverAFailedHandshakeRetry()
    {
        var factory = new SdkApiFactory();
        var harness = Harness(factory);
        var first = harness.Client;

        await harness.CloseAsync();
        await Assert.ThrowsAsync<SdkTransportClosedException>(() => harness.StartAsync());

        Assert.Equal(0, factory.SpawnCount);
        Assert.Same(first, harness.Client);
    }

    [Fact]
    public async Task ResumeSessionStartsTheRuntimeAndKeepsTheExactIdentity()
    {
        var factory = new SdkApiFactory();
        factory.Script("initialize", _ => Result(ServerInfo()));
        factory.Script("session/resume", _ => Result(new JsonObject()));
        var harness = Harness(factory);

        var session = await harness.ResumeSessionAsync("persisted");

        Assert.Equal("persisted", session.Id);
        Assert.Equal("persisted", (string?)factory.Process!.Requests
            .Single(r => (string?)r["method"] == "session/resume")["params"]?["sessionId"]);
    }

    [Fact]
    public async Task WorkingDirectoryOperationsStartTheRuntimeAndForwardTheSessionId()
    {
        var factory = new SdkApiFactory();
        factory.Script("initialize", _ => Result(ServerInfo()));
        factory.Script("session/working-directory/get", _ => Result(new JsonObject { ["cwd"] = "/work" }));
        factory.Script("session/working-directory/set", _ => Result(new JsonObject { ["cwd"] = "/next" }));
        var session = Harness(factory).Session("s1");

        Assert.Equal("/work", await session.GetWorkingDirectoryAsync());
        Assert.Equal("/next", await session.SetWorkingDirectoryAsync("/next"));
        Assert.All(factory.Process!.Requests.Where(r =>
            (string?)r["method"] is "session/working-directory/get" or "session/working-directory/set"),
            request => Assert.Equal("s1", (string?)request["params"]?["sessionId"]));
    }

    // ---- 纯投影 ----

    [Fact]
    public void PromptInputWrapsStringsAndPassesBlocksThroughVerbatim()
    {
        var blocks = new JsonArray { new JsonObject { ["type"] = "image", ["data"] = "xyz" } };

        var wrapped = SdkPromptInput.FromText("hi").ToContentBlocks();
        var passed = SdkPromptInput.FromBlocks(blocks).ToContentBlocks();

        Assert.Equal("text", (string?)wrapped[0]?["type"]);
        Assert.Equal("hi", (string?)wrapped[0]?["text"]);
        Assert.Same(blocks, passed);
    }

    [Fact]
    public void FinalResponseReadsTheLastAssistantMessageAndToleratesAbsence()
    {
        var events = new JsonNode[]
        {
            Assistant("first"),
            Event("turn/end", new JsonObject
            {
                ["reason"] = new JsonObject { ["kind"] = "completed" },
            }),
            Assistant("last"),
        };

        Assert.Equal("last", SdkRunProjection.FinalResponse(events));
        Assert.Equal(string.Empty, SdkRunProjection.FinalResponse([]));
    }

    [Theory]
    [InlineData("user")]
    [InlineData("parent")]
    [InlineData("disposed")]
    [InlineData("legacy")]
    public void TurnEndAcceptsEveryKnownAbortCause(string kind)
    {
        var wire = Event("turn/end", new JsonObject
        {
            ["reason"] = new JsonObject
            {
                ["kind"] = "aborted",
                ["reason"] = new JsonObject { ["kind"] = kind },
            },
        });

        Assert.Same(wire, SdkRunProjection.ValidatedSessionEvent(wire));
    }

    [Fact]
    public void TurnEndRejectsAnUnknownAbortCause()
    {
        var wire = Event("turn/end", new JsonObject
        {
            ["reason"] = new JsonObject
            {
                ["kind"] = "aborted",
                ["reason"] = new JsonObject { ["kind"] = "alien" },
            },
        });

        var error = Assert.Throws<SdkProtocolException>(() => SdkRunProjection.ValidatedSessionEvent(wire));
        Assert.Contains("unknown abort reason", error.Message, StringComparison.Ordinal);
    }
}
