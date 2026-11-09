namespace Dsh.Agent.Maf.Tests;

using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

/// <summary>
/// <c>C029</c> 真增量：首个 <c>AgentResponseUpdate</c> 必须在模型流结束**之前**产出，
/// 且每个 chunk 到达即投影，禁止 buffer-then-convert。
/// </summary>
/// <remarks>
/// <para>
/// <b>判的是时序，不是内容。</b> 脚本化 <see cref="IChatClient"/> 在 yield 之后挂在一个
/// <see cref="TaskCompletionSource"/> 闸门上：源还没结束，判据就必须已经拿到 update。
/// 所有等待走 <c>Task.WhenAny</c> + 1 秒有界窗口（§320 的 <c>SettledWithin</c> 同款），
/// 不靠 <c>Task.Yield()</c> 的偶然时序，也不让「整条流被废掉」靠超时假绿。
/// </para>
/// <para>
/// <b>三条都配正对照。</b> T1 断言 <c>SourceEnded == false</c>（源确实还挂着）；
/// T2 三档逐位都断言源未结束；T3 用 <c>NonStreamCalls</c> 作**独立 oracle**，
/// 直接数「流式期间非流 API 一次都没被调用」，再用哨兵接种证明计数器有牙齿。
/// ⚠️ §339 起 <c>RunCoreAsync</c> 已接线（不再抛拒绝），
/// 所以按「改钉等价后果」把 T3 从「非流入口会抛」换成这个更本质的判别；
/// C029「流式不走非流」的核心语义没变，反而更硬。
/// </para>
/// </remarks>
public sealed class StreamingIncrementalityTests
{
    private const string NonStreamSentinel =
        "GetResponseAsync must not be used by the streaming path";

    [Fact]
    public async Task TheFirstUpdateArrivesBeforeTheModelStreamEnds()
    {
        var gate = Gate();
        var client = new ScriptedChatClient(["first"], [gate]);
        var agent = new DshAgent(client);

        await using var enumerator = agent.RunStreamingAsync("probe").GetAsyncEnumerator();

        var first = enumerator.MoveNextAsync().AsTask();
        var winner = await Task.WhenAny(first, Task.Delay(TimeSpan.FromSeconds(1)));

        Assert.Same(first, winner);
        Assert.True(await first);
        Assert.Equal("first", enumerator.Current.Text);
        Assert.False(client.SourceEnded, "the model stream must still be open");

        gate.SetResult();
        Assert.False(await enumerator.MoveNextAsync());
        Assert.True(client.SourceEnded);
    }

    [Fact]
    public async Task EveryChunkIsProjectedAsItArrives()
    {
        // 属性组合 ≠ 固定单点：三档各自一个闸门，逐位确认「到达一个就产出一个」。
        var gates = new[] { Gate(), Gate(), Gate() };
        var client = new ScriptedChatClient(["one", "two", "three"], gates);
        var agent = new DshAgent(client);

        await using var enumerator = agent.RunStreamingAsync("probe").GetAsyncEnumerator();
        var seen = new List<string>();

        for (var index = 0; index < 3; index++)
        {
            var move = enumerator.MoveNextAsync().AsTask();
            var winner = await Task.WhenAny(move, Task.Delay(TimeSpan.FromSeconds(1)));

            Assert.Same(move, winner);
            Assert.True(await move);
            seen.Add(enumerator.Current.Text ?? string.Empty);
            Assert.False(client.SourceEnded, $"chunk {index} arrived while the source was still open");
            gates[index].SetResult();
        }

        Assert.Equal(new[] { "one", "two", "three" }, seen);
        Assert.False(await enumerator.MoveNextAsync());
        Assert.True(client.SourceEnded);
    }

    [Fact]
    public async Task StreamingNeverAwaitsTheBufferedNonStreamingPath()
    {
        var client = new ScriptedChatClient(["live"]);
        var agent = new DshAgent(client);

        var seen = new List<string>();
        await foreach (var update in agent.RunStreamingAsync("probe"))
        {
            seen.Add(update.Text ?? string.Empty);
        }

        Assert.Equal(new[] { "live" }, seen);
        Assert.True(client.SourceEnded);

        // 正对照②（§339 改钉等价后果）：流式期间非流 API 一次都没被调用。
        // 非流入口接线后不再「抛拒绝」，但 C029 的核心判别更硬了：
        // 不是靠那条路坏掉，而是直接数它没被走过。
        Assert.Equal(0, client.NonStreamCalls);

        // 正对照①：替身的非流入口带哨兵且真的会抛；计数 +1 证明计数器有牙齿，
        // 不是「永远返回 0」的死闸门。
        var sentinel = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => { await client.GetResponseAsync(Array.Empty<ChatMessage>()); });
        Assert.Contains(NonStreamSentinel, sentinel.Message);
        Assert.Equal(1, client.NonStreamCalls);
    }

    private static TaskCompletionSource Gate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// 可控的模型流替身：每个文本 yield 之后挂一道闸门（可选），
    /// <c>SourceEnded</c> 只在源真正跑完时置位——它是所有「早于流结束」断言的参照物。
    /// </summary>
    private sealed class ScriptedChatClient(
        IReadOnlyList<string> texts,
        IReadOnlyList<TaskCompletionSource>? gates = null) : IChatClient
    {
        public bool SourceEnded { get; private set; }

        /// <summary>非流 API 被调用过几次（§339：C029 的独立 oracle）。</summary>
        public int NonStreamCalls { get; private set; }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            for (var index = 0; index < texts.Count; index++)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, texts[index]);

                if (gates is not null && index < gates.Count)
                {
                    await gates[index].Task;
                }
            }

            SourceEnded = true;
        }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            NonStreamCalls++;
            throw new InvalidOperationException(NonStreamSentinel);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
