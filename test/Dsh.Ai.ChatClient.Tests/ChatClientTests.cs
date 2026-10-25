namespace Dsh.Ai.ChatClient.Tests;

using Microsoft.Extensions.AI;

public sealed class ChatClientTests
{
    [Fact]
    public void Constructor_WhenProviderIsEmpty_ShouldThrow()
    {
        var error = Assert.Throws<ArgumentException>(() => new DshChatClient(
            string.Empty,
            ScriptedStream.Of().Stream,
            new DshChatClientOptions { Model = "m" }));

        Assert.Equal("provider", error.ParamName);
    }

    [Fact]
    public void Constructor_WhenStreamIsNull_ShouldThrow()
    {
        Assert.Throws<ArgumentNullException>(() => new DshChatClient(
            "deepseek",
            streamAsync: null!,
            new DshChatClientOptions { Model = "m" }));
    }

    [Fact]
    public void Provider_ShouldBeTheBoundRoute()
    {
        var client = Client(ScriptedStream.Of(), out _);

        Assert.Equal("deepseek", client.Provider);
    }

    [Fact]
    public async Task GetStreamingResponseAsync_ShouldProduceOneUpdatePerChunk()
    {
        var scripted = ScriptedStream.Of(
            new TextDeltaChunk(0, "a"),
            new TextDeltaChunk(0, "b"),
            new FinishChunk(StopFinish.Instance));

        var client = Client(scripted, out _);

        var updates = await Collect.AllAsync(
            client.GetStreamingResponseAsync([Inputs.User("hi")]));

        Assert.Equal(3, updates.Count);
        Assert.IsType<FinishChunk>(updates[2].RawRepresentation);
        Assert.Equal(ChatFinishReason.Stop, updates[2].FinishReason);
    }

    [Fact]
    public async Task GetStreamingResponseAsync_ShouldHandTheProjectedRequestToTheStream()
    {
        var scripted = ScriptedStream.Of(new TextDeltaChunk(0, "x"));
        var client = Client(scripted, out _);

        await Collect.AllAsync(client.GetStreamingResponseAsync([Inputs.User("hi")]));

        var request = scripted.LastRequest;
        Assert.Equal("deepseek", request.Provider);
        Assert.Equal("deepseek-chat", request.Model);
        Assert.IsType<RequestUserInput>(Assert.Single(request.Messages));
    }

    [Fact]
    public async Task GetStreamingResponseAsync_ShouldCarryTheCancellationTokenOnlyAsTheSignal()
    {
        using var cts = new CancellationTokenSource();
        var scripted = ScriptedStream.Of(new TextDeltaChunk(0, "x"));
        var client = Client(scripted, out _);

        await Collect.AllAsync(client.GetStreamingResponseAsync([Inputs.User("hi")], null, cts.Token));

        // 取消只有一条通道：运行时把它归一化成 aborted chunk。
        // 顺手再传给内层枚举器会多出一条上游没有的取消通道，于是 aborted chunk 永远发不出去。
        Assert.Equal(cts.Token, scripted.LastRequest.Signal);
    }

    [Fact]
    public async Task GetStreamingResponseAsync_WhenConsumerBreaksEarly_ShouldDisposeTheInnerEnumerator()
    {
        var disposed = false;

        async IAsyncEnumerable<StreamChunk> Endless()
        {
            try
            {
                for (var index = 0; index < 10; index++)
                {
                    yield return new TextDeltaChunk(0, "x");
                }
            }
            finally
            {
                disposed = true;
            }
        }

        var client = new DshChatClient(
            "deepseek",
            _ => Endless(),
            new DshChatClientOptions { Model = "m" });

        await Collect.TakeAsync(client.GetStreamingResponseAsync([Inputs.User("hi")]), 1);

        // 提前 break 要能传下去：适配器那边会收到一次 abort，与 dsh 自己的消费方一致。
        Assert.True(disposed);
    }

    [Fact]
    public async Task GetStreamingResponseAsync_WhenTheStreamThrows_ShouldPropagate()
    {
        var failure = new InvalidOperationException("harness bug");
        var scripted = ScriptedStream.Throwing(failure, new TextDeltaChunk(0, "partial"));
        var client = Client(scripted, out _);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await Collect.AllAsync(client.GetStreamingResponseAsync([Inputs.User("hi")])));

        // 运行时已经把"provider 那边出事"归一化成了终态 chunk；还能从这里抛出来的
        // 只剩"我们自己写错了"，那类错误必须原样炸出去，不能被包成看起来正常的错误 finish。
        Assert.Same(failure, thrown);
    }

    [Fact]
    public async Task GetStreamingResponseAsync_WhenTheRequestIsUnrepresentable_ShouldRefuseBeforeCallingTheStream()
    {
        var scripted = ScriptedStream.Of(new TextDeltaChunk(0, "x"));
        var client = Client(scripted, out _);

        await Assert.ThrowsAsync<DshChatClientException>(
            async () => await Collect.AllAsync(client.GetStreamingResponseAsync([Inputs.User("hi")], new ChatOptions
            {
                ModelId = "m",
                TopP = 0.5f,
            })));

        // 请求根本没走到供应商：拒绝发生在投影阶段。
        Assert.Equal(0, scripted.Enumerations);
    }

    [Fact]
    public async Task GetStreamingResponseAsync_ShouldKeepToolNamesScopedToOneStream()
    {
        var call = 0;

        async IAsyncEnumerable<StreamChunk> Script()
        {
            call++;
            // 第一次带名字，第二次不带——状态如果跨流复用，第二次就会"猜中"上一次的名字。
            yield return new ToolCallDeltaChunk(
                0,
                new ToolCallId("call-1"),
                call == 1 ? "first_tool" : null,
                "{}");
        }

        var client = new DshChatClient(
            "deepseek",
            _ => Script(),
            new DshChatClientOptions { Model = "m" });

        await Collect.AllAsync(client.GetStreamingResponseAsync([Inputs.User("hi")]));
        var second = await Collect.AllAsync(client.GetStreamingResponseAsync([Inputs.User("hi")]));

        Assert.Equal(
            string.Empty,
            Assert.IsType<FunctionCallContent>(Assert.Single(second[0].Contents)).Name);
    }

    [Fact]
    public async Task GetResponseAsync_ShouldAggregateTheWholeStream()
    {
        var scripted = ScriptedStream.Of(
            new ReasoningDeltaChunk(0, "think"),
            new TextDeltaChunk(1, "Hel"),
            new TextDeltaChunk(1, "lo"),
            new UsageChunk(new TokenUsage(10, 5, 15)),
            new FinishChunk(StopFinish.Instance));
        var client = Client(scripted, out _);

        var response = await client.GetResponseAsync([Inputs.User("hi")]);

        Assert.Equal("Hello", response.Text);
        Assert.Equal(ChatFinishReason.Stop, response.FinishReason);
        Assert.Equal(10, response.Usage!.InputTokenCount);
        Assert.Equal(5, response.Usage.OutputTokenCount);
    }

    [Fact]
    public async Task GetResponseAsync_WhenFinishIsError_ShouldNotFakeAStop()
    {
        var scripted = ScriptedStream.Of(
            new FinishChunk(new ErrorFinish(new LlmFailure("boom", LlmErrorCodes.Unknown, 500))));
        var client = Client(scripted, out _);

        var response = await client.GetResponseAsync([Inputs.User("hi")]);

        // 把 error 当成 Stop 会让"中途失败"看起来像"正常说完"。
        Assert.Null(response.FinishReason);
    }

    [Fact]
    public void GetService_WhenAskedForIChatClient_ShouldReturnItself()
    {
        var client = Client(ScriptedStream.Of(), out _);

        Assert.Same(client, client.GetService(typeof(IChatClient)));
    }

    [Fact]
    public void GetService_WhenOtherType_ShouldReturnNull()
    {
        var client = Client(ScriptedStream.Of(), out _);

        Assert.Null(client.GetService(typeof(IChatClient), serviceKey: "key"));
        Assert.Null(client.GetService(typeof(string)));
    }

    [Fact]
    public void Dispose_ShouldBeHarmless()
    {
        var client = Client(ScriptedStream.Of(), out _);

        // 本类不持有资源；在这里停掉什么，会让"客户端复用于下一条流"突然失效。
        client.Dispose();
        client.Dispose();
    }

    private static DshChatClient Client(ScriptedStream scripted, out ScriptedStream captured)
    {
        captured = scripted;
        return new DshChatClient(
            "deepseek",
            scripted.Stream,
            new DshChatClientOptions { Model = "deepseek-chat" });
    }
}
