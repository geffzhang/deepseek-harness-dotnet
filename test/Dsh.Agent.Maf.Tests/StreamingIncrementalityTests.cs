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
/// T2 三档逐位都断言源未结束；T3 断言替身的非流入口带哨兵且会抛——
/// 于是「流式没走非流」不是因为那条路被绕过。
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

        // 正对照①：替身的非流入口带哨兵且真的会抛；若流式实现改成「先跑非流」，
        // 这个哨兵或 RunCoreAsync 的显式拒绝就会冒出来（C029 的核心判别）。
        var sentinel = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => { await client.GetResponseAsync(Array.Empty<ChatMessage>()); });
        Assert.Contains(NonStreamSentinel, sentinel.Message);

        // 正对照②：骨架的非流式核心仍是显式拒绝，没有被偷偷绕过。
        var refusal = await Assert.ThrowsAsync<NotSupportedException>(
            async () => { await agent.RunAsync("probe"); });
        Assert.Contains("DshAgent.RunCoreAsync", refusal.Message);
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
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(NonStreamSentinel);

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
