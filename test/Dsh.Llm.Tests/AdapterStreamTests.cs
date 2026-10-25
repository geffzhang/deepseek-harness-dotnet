namespace Dsh.Llm.Tests;

using Dsh.Ai;
using Dsh.Cordis;

/// <summary>适配器边界：失败归一化、投影、waterfall 与迭代器释放。</summary>
public sealed class AdapterStreamTests
{
    private static readonly FileAttachmentRef Notes =
        new(new AttachmentId("sha256:0123456789abcdef"), "notes.md", 12);

    private static readonly ImageAttachmentRef Picture =
        new(new AttachmentId("sha256:fedcba9876543210"), ImageMediaType.Png, 4_096, 8, 8, "shot.png", null);

    private static FinishChunk Single(StreamChunk chunk) => Assert.IsType<FinishChunk>(chunk);

    [Fact]
    public async Task Stream_ShouldPassChunksThroughInOrder()
    {
        using var fixture = new LlmFixture();
        var chunks = new StreamChunk[]
        {
            new BlockStartChunk(0, ContentBlockTypes.Text),
            new TextDeltaChunk(0, "hello"),
            new BlockEndChunk(0, new TextBlock("hello")),
            new FinishChunk(new StopFinish()),
        };
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter { StreamHook = _ => StreamSources.Yield(chunks) });

        var received = await Streams.CollectAsync(fixture.Runtime.StreamAsync(LlmFixture.Request()));

        Assert.Equal(chunks.Length, received.Count);
        Assert.Equal("hello", Assert.IsType<TextDeltaChunk>(received[1]).Text);
    }

    [Fact]
    public async Task Stream_WhenNoAdapterIsRegistered_ShouldYieldOneErrorFinish()
    {
        using var fixture = new LlmFixture();

        var chunks = await Streams.CollectAsync(fixture.Runtime.StreamAsync(LlmFixture.Request("missing")));

        var finish = Single(Assert.Single(chunks));
        var reason = Assert.IsType<ErrorFinish>(finish.Reason);
        Assert.Equal(LlmServiceErrorCodes.NoAdapter, reason.Failure.Code);
    }

    [Fact]
    public async Task Stream_WhenTheAdapterThrowsAtDispatch_ShouldYieldOneErrorFinish()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter
        {
            StreamHook = _ => throw new InvalidOperationException("wire is down"),
        });

        var chunks = await Streams.CollectAsync(fixture.Runtime.StreamAsync(LlmFixture.Request()));

        var reason = Assert.IsType<ErrorFinish>(Single(Assert.Single(chunks)).Reason);
        Assert.Contains("wire is down", reason.Failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stream_WhenTheAdapterThrowsMidIteration_ShouldKeepEarlierChunks()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter
        {
            StreamHook = _ => StreamSources.ThrowAfter(
                new TextDeltaChunk(0, "partial"),
                new InvalidOperationException("socket closed")),
        });

        var chunks = await Streams.CollectAsync(fixture.Runtime.StreamAsync(LlmFixture.Request()));

        Assert.Equal(2, chunks.Count);
        Assert.IsType<TextDeltaChunk>(chunks[0]);
        var reason = Assert.IsType<ErrorFinish>(Single(chunks[1]).Reason);
        Assert.Contains("socket closed", reason.Failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stream_WhenTheCallerCancelled_ShouldYieldAnAbortedFinish()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter
        {
            StreamHook = _ => throw new InvalidOperationException("whatever"),
        });

        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var request = LlmFixture.Request() with { Signal = cancellation.Token };
        var chunks = await Streams.CollectAsync(fixture.Runtime.StreamAsync(request));

        Assert.IsType<AbortedFinish>(Single(Assert.Single(chunks)).Reason);
    }

    [Fact]
    public async Task Stream_WhenTheAdapterReportsAborted_ShouldYieldAnAbortedFinishEvenWithoutACancelledToken()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter
        {
            StreamHook = _ => throw new LlmError("cancelled by the adapter", LlmErrorCodes.Aborted),
        });

        var chunks = await Streams.CollectAsync(fixture.Runtime.StreamAsync(LlmFixture.Request()));

        // 两条判据任一成立即"取消"：适配器自己发现的取消不能让终态变成 error。
        Assert.IsType<AbortedFinish>(Single(Assert.Single(chunks)).Reason);
    }

    [Fact]
    public async Task Stream_WhenTheConsumerStopsEarly_ShouldDisposeTheAdapterIterator()
    {
        using var fixture = new LlmFixture();
        var disposed = false;
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter
        {
            StreamHook = _ => StreamSources.ObservingDispose(
                () => disposed = true,
                new TextDeltaChunk(0, "tick")),
        });

        await Streams.TakeAsync(fixture.Runtime.StreamAsync(LlmFixture.Request()), 1);

        Assert.True(disposed);
    }

    [Fact]
    public async Task Stream_WhenAWaterfallListenerShortCircuits_ShouldNeverCallTheAdapter()
    {
        using var fixture = new LlmFixture();
        var adapter = new ScriptedAdapter { StreamHook = _ => StreamSources.Empty() };
        fixture.Runtime.RegisterAdapter(["p"], adapter);

        fixture.Context.On(LlmRuntime.StreamEvent, _ => StreamSources.Yield(
            new TextDeltaChunk(0, "from middleware"),
            new FinishChunk(new StopFinish())));

        var chunks = await Streams.CollectAsync(fixture.Runtime.StreamAsync(LlmFixture.Request()));

        Assert.Equal("from middleware", Assert.IsType<TextDeltaChunk>(chunks[0]).Text);
        Assert.Empty(adapter.Calls);
    }

    [Fact]
    public async Task Stream_WhenAWaterfallListenerWraps_ShouldSeeTheAdapterChunksAfterItsOwn()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter
        {
            StreamHook = _ => StreamSources.Yield(new TextDeltaChunk(0, "from adapter")),
        });

        fixture.Context.On(LlmRuntime.StreamEvent, args =>
        {
            var next = (Func<object?>)args[^1]!;
            return Prefix((IAsyncEnumerable<StreamChunk>)next()!, new TextDeltaChunk(0, "from middleware"));
        });

        var chunks = await Streams.CollectAsync(fixture.Runtime.StreamAsync(LlmFixture.Request()));

        Assert.Equal(2, chunks.Count);
        Assert.Equal("from middleware", Assert.IsType<TextDeltaChunk>(chunks[0]).Text);
        Assert.Equal("from adapter", Assert.IsType<TextDeltaChunk>(chunks[1]).Text);
    }

    [Fact]
    public async Task Stream_ShouldHandTheExactRequestObjectToTheWaterfall()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter { StreamHook = _ => StreamSources.Empty() });

        object? seen = null;
        fixture.Context.On(LlmRuntime.StreamEvent, args =>
        {
            seen = args[0];

            // 监听器必须把 next() 的结果交回去，否则整条链在这里就断了。
            return ((Func<object?>)args[^1]!)();
        });

        var request = LlmFixture.Request();
        await Streams.CollectAsync(fixture.Runtime.StreamAsync(request));

        // 同一个对象引用：waterfall 不做任何复制，监听器看到的就是调用方手里那条。
        Assert.Same(request, seen);
    }

    [Fact]
    public void Stream_WhenTheWaterfallReturnsSomethingElse_ShouldThrow()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["p"], new ScriptedAdapter { StreamHook = _ => StreamSources.Empty() });
        fixture.Context.On(LlmRuntime.StreamEvent, _ => "not a stream");

        // 上游这里返回 undefined，消费方的 `for await` 抛 TypeError；本仓在交出去之前就抛。
        var error = Assert.Throws<InvalidOperationException>(() => fixture.Runtime.StreamAsync(LlmFixture.Request()));
        Assert.Contains("no chunk stream", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stream_ShouldProjectFilesToHandleText()
    {
        using var fixture = new LlmFixture();
        var adapter = new ScriptedAdapter { StreamHook = _ => StreamSources.Empty() };
        fixture.Runtime.RegisterAdapter(["p"], adapter);

        await Streams.CollectAsync(fixture.Runtime.StreamAsync(LlmFixture.Request(messages:
        [
            new RequestUserInput([new FileBlock(Notes), new TextBlock("what is this?")]),
        ])));

        var dispatched = adapter.Calls[0].Messages[0].Content;
        var text = Assert.IsType<TextBlock>(dispatched[0]);

        // 文件永远不原样 dispatch：每条路由收到的都是句柄文本。
        Assert.Contains("notes.md", text.Text, StringComparison.Ordinal);
        Assert.Contains("12 bytes", text.Text, StringComparison.Ordinal);
        Assert.IsType<TextBlock>(dispatched[1]);
    }

    [Fact]
    public async Task Stream_WhenTheRouteDeclaresTextOnly_ShouldProjectImagesToText()
    {
        using var fixture = new LlmFixture();
        var adapter = new ScriptedAdapter
        {
            StreamHook = _ => StreamSources.Empty(),
            ModelHook = (provider, model) => new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                InputModalities = [ModelModality.Text],
            },
        };
        fixture.Runtime.RegisterAdapter(["p"], adapter);

        await Streams.CollectAsync(fixture.Runtime.StreamAsync(LlmFixture.Request(messages:
        [
            new RequestUserInput([new ImageBlock(Picture)]),
        ])));

        Assert.IsType<TextBlock>(adapter.Calls[0].Messages[0].Content[0]);
    }

    [Fact]
    public async Task Stream_WhenTheRouteDeclaresImageInput_ShouldLeaveTheImageAlone()
    {
        using var fixture = new LlmFixture();
        var adapter = new ScriptedAdapter
        {
            StreamHook = _ => StreamSources.Empty(),
            ModelHook = (provider, model) => new LlmResolvedModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                InputModalities = [ModelModality.Text, ModelModality.Image],
            },
        };
        fixture.Runtime.RegisterAdapter(["p"], adapter);

        await Streams.CollectAsync(fixture.Runtime.StreamAsync(LlmFixture.Request(messages:
        [
            new RequestUserInput([new ImageBlock(Picture)]),
        ])));

        Assert.IsType<ImageBlock>(adapter.Calls[0].Messages[0].Content[0]);
    }

    [Fact]
    public async Task Stream_WhenTheModalitiesAreUnknown_ShouldNotProjectImages()
    {
        using var fixture = new LlmFixture();
        var adapter = new ScriptedAdapter { StreamHook = _ => StreamSources.Empty() };
        fixture.Runtime.RegisterAdapter(["p"], adapter);

        await Streams.CollectAsync(fixture.Runtime.StreamAsync(LlmFixture.Request(messages:
        [
            new RequestUserInput([new ImageBlock(Picture)]),
        ])));

        // "未知"不是"明确不含"：没声明模态的路由不该被当成纯文本路由。
        Assert.IsType<ImageBlock>(adapter.Calls[0].Messages[0].Content[0]);
    }

    [Fact]
    public async Task Stream_ShouldStripReplayStateOwnedByAnotherAdapter()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["pa"], new ScriptedAdapter());
        var target = new ScriptedAdapter { StreamHook = _ => StreamSources.Empty() };
        fixture.Runtime.RegisterAdapter(["pb"], target);

        await Streams.CollectAsync(fixture.Runtime.StreamAsync(LlmFixture.Request("pb", messages:
        [
            Messages.CreateUserMessage([new TextBlock("hi")]),
            Messages.CreateAssistantMessage([new TextBlock("hello")], "pa", "m", replayState: "opaque"),
        ])));

        var assistant = Assert.IsType<AssistantMessage>(target.Calls[0].Messages[1]);
        Assert.Null(assistant.Source.ReplayState);
    }

    [Fact]
    public async Task Stream_ShouldKeepReplayStateOwnedByTheSameAdapterInstance()
    {
        using var fixture = new LlmFixture();
        var adapter = new ScriptedAdapter { StreamHook = _ => StreamSources.Empty() };
        fixture.Runtime.RegisterAdapter(["pa", "pb"], adapter);

        await Streams.CollectAsync(fixture.Runtime.StreamAsync(LlmFixture.Request("pb", messages:
        [
            Messages.CreateUserMessage([new TextBlock("hi")]),
            Messages.CreateAssistantMessage([new TextBlock("hello")], "pa", "m", replayState: "opaque"),
        ])));

        var assistant = Assert.IsType<AssistantMessage>(adapter.Calls[0].Messages[1]);
        Assert.Equal("opaque", assistant.Source.ReplayState);
    }

    [Fact]
    public async Task Stream_ShouldStripReplayStateWhenTheHistoricalRouteIsGone()
    {
        using var fixture = new LlmFixture();
        var target = new ScriptedAdapter { StreamHook = _ => StreamSources.Empty() };
        fixture.Runtime.RegisterAdapter(["pb"], target);

        await Streams.CollectAsync(fixture.Runtime.StreamAsync(LlmFixture.Request("pb", messages:
        [
            Messages.CreateUserMessage([new TextBlock("hi")]),
            Messages.CreateAssistantMessage([new TextBlock("hello")], "unmounted", "m", replayState: "opaque"),
        ])));

        var assistant = Assert.IsType<AssistantMessage>(target.Calls[0].Messages[1]);
        Assert.Null(assistant.Source.ReplayState);
    }

    [Fact]
    public async Task Stream_WhenTheRouteDoesNotSupportToolUpdates_ShouldSendImmediatelyUsableTools()
    {
        using var fixture = new LlmFixture();
        var adapter = new ScriptedAdapter { StreamHook = _ => StreamSources.Empty() };
        fixture.Runtime.RegisterAdapter(["p"], adapter);

        await Streams.CollectAsync(fixture.Runtime.StreamAsync(LlmFixture.Request() with
        {
            Tools =
            [
                new ToolSchema("deferred", "d", new Dictionary<string, object?>(), DeferLoading: true),
                new ToolSchema("plain", "p", new Dictionary<string, object?>()),
            ],
        }));

        var tools = adapter.Calls[0].Tools!;
        Assert.All(tools, tool => Assert.False(tool.DeferLoading));
    }

    [Fact]
    public async Task Stream_WhenTheRouteDoesNotSupportToolUpdates_ShouldDropDeveloperMessages()
    {
        using var fixture = new LlmFixture();
        var adapter = new ScriptedAdapter { StreamHook = _ => StreamSources.Empty() };
        fixture.Runtime.RegisterAdapter(["p"], adapter);

        IEnumerable<ContentBlock> Developer() => new ContentBlock[] { new ToolAdditionBlock("a") };

        await Streams.CollectAsync(fixture.Runtime.StreamAsync(LlmFixture.Request(messages:
        [
            Messages.CreateUserMessage([new TextBlock("hi")]),
            Messages.CreateDeveloperMessage([.. Developer()]),
        ])));
        Assert.Single(adapter.Calls[0].Messages);
        Assert.Equal(MessageRoles.User, adapter.Calls[0].Messages[0].Role);
    }

    private static async IAsyncEnumerable<StreamChunk> Prefix(
        IAsyncEnumerable<StreamChunk> inner,
        StreamChunk first)
    {
        yield return first;
        await foreach (var chunk in inner)
        {
            yield return chunk;
        }
    }
}
