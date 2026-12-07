namespace Dsh.Agent.Maf.Tests;

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

/// <summary>
/// §911 / D4：非流式 <c>RunCoreAsync</c> 也必须有 run 边界旁带事件，
/// 且不改变响应、调用面与 inner 的具名拒绝。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **判重**：`TelemetrySidebandTests` 三格只判流式边界、开关同序列与
/// 装饰链不吞拒绝；`NonStreamingRunTests` 只判非流响应/调用面/options；
/// **非流入口的 run:start / run:end** 此前没有任何观察点。
/// </para>
/// <para>
/// ⚠️ 三条按观察点拆开：T1 只钉事件序列，T2 只钉旁带性（等价 response 与调用面），
/// T3 只钉失败路径的事件截断与拒绝原文；每条配正对照。
/// </para>
/// </remarks>
public sealed class NonStreamingTelemetrySidebandTests
{
    [Fact]
    public async Task T661NonStreamingRunRecordsRunBoundariesWithoutUpdates()
    {
        var sink = new InMemoryMafTelemetrySink();
        var agent = MafTelemetrySideband.Compose(
            new DshAgent(new NonStreamClient("one")), sink, true);

        var response = await agent.RunAsync("probe");

        // 正对照：inner 真的跑完了，不是装饰链短路出一个空响应。
        Assert.Equal("one", Assert.Single(response.Messages).Text);
        // 本条**只钉事件序列**：非流没有 update，只有 run:start / run:end。
        Assert.Equal(["run:start", "run:end"], sink.Events);
    }

    [Fact]
    public async Task T662NonStreamingTelemetryIsASideband()
    {
        var onClient = new NonStreamClient("same");
        var offClient = new NonStreamClient("same");
        var on = MafTelemetrySideband.Compose(new DshAgent(onClient), new InMemoryMafTelemetrySink(), true);
        var off = MafTelemetrySideband.Compose(new DshAgent(offClient), new InMemoryMafTelemetrySink(), false);

        var onResponse = await on.RunAsync("probe");
        var offResponse = await off.RunAsync("probe");

        // 正对照：两条路径都真跑了一次，且响应有正文。
        Assert.Equal(1, onClient.Calls);
        Assert.Equal(1, offClient.Calls);
        Assert.Equal("same", Assert.Single(offResponse.Messages).Text);
        // 本条**只钉旁带性**：开/关遥测的响应逐字一致。
        Assert.Equal(
            offResponse.Messages.Select(message => message.Text),
            onResponse.Messages.Select(message => message.Text));
    }

    [Fact]
    public async Task T663NonStreamingRefusalStillPropagatesWithStartOnly()
    {
        var bare = new DshAgent();
        var sink = new InMemoryMafTelemetrySink();
        var decorated = MafTelemetrySideband.Compose(bare, sink, true);

        // 正对照：未装饰的骨架本来就会抛这条具名拒绝。
        var expected = await Assert.ThrowsAsync<NotSupportedException>(
            async () => { await bare.RunAsync("probe"); });

        var actual = await Assert.ThrowsAsync<NotSupportedException>(
            async () => { await decorated.RunAsync("probe"); });

        Assert.Equal(expected.Message, actual.Message);
        // 本条**只钉失败路径**：start 已记，inner 抛错时不再记 end，也不吞异常。
        Assert.Equal(["run:start"], sink.Events);
    }

    private sealed class NonStreamClient(string text) : IChatClient
    {
        public int Calls { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("stream sentinel");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
