namespace Dsh.Agent.Maf.Tests;

using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

/// <summary>
/// §353 —— 验收 307 的可独立切片：`IChatClient` 与派生缓存**汇合**后三条判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **为什么这一格此前一直空着**：§337/§338/§339 的注释都写
/// 「验收 307 需要真正的 <c>RunCoreAsync</c>」，但 §339 早已把非流入口接线；
/// 真正缺的是**一个能同时持有 <c>IChatClient</c> + <c>SessionCacheKey</c> +
/// <c>IAgentSessionCache</c> 的实例** —— 五份构造各管一半，谁都跑不了
/// 「缓存 + 真回合」这一趟。§353 新增汇合构造，本片第一次把两条接缝放一起判。
/// </para>
/// <para>
/// ⚠️ **判重**：`CachedSessionCreationTests` 只判创建会话的命中复用／未命中写回，
/// `NonStreamingRunTests` 只判非流投影，`AgentSessionCacheTests` 只判 key 失效；
/// **「跑真回合时缓存在场／被清空」这一格没人判过**。
/// </para>
/// <para>
/// ⚠️ **结构恒真 ≠ 没得判**：<c>RunCoreAsync</c> 按 C026 不读缓存，
/// 所以「清空后输出一致」直接写会绿得没牙齿。三条都配
/// 「client 响应变化／缓存引用／调用次数」的正对照，
/// 让「缓存误参与输出」的变异真的能红。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：本片只判「缓存在场／被清空时输出只由 chat client 决定」，
/// 不是完整验收 307（真 dsh 回合语义：双队列／三幕剧／截断纪律仍未进 MAF 外壳）；
/// <c>C026</c> 保持 <c>accepted</c>。
/// ⚠️ §358 按实测更正：验收 307 的输出逐字节一致已由
/// `RequestReconstructionTests`（上游 `request-reconstruction.spec.ts:821/856`）
/// 在会话侧全数收口；按 `C025` 分层，MAF 外壳**本就不该重复实现**它，
/// 本片判的正是外壳侧「缓存可丢弃」这一格。上面旧措辞保留作历史。
/// </para>
/// </remarks>
public sealed class CacheBackedRunTests
{
    private static SessionCacheKey Key() => SessionCacheKey.Create("p1", "1.28.0", "v4");

    [Fact]
    public async Task ACombinedAgentRunsTheNonStreamingPathOnce()
    {
        var client = new MutableChatClient();
        var agent = new DshAgent(client, Key(), new InMemoryAgentSessionCache());

        var response = await agent.RunAsync("probe");

        // 本条**只钉调用面**：非流恰好一次、流式零次（不判响应文本，留给 T3）。
        Assert.Equal(1, client.NonStreamCalls);
        Assert.Equal(0, client.StreamCalls);

        // 正对照：响应确实在场，不是整条路径被废掉。
        Assert.Single(response.Messages);
    }

    [Fact]
    public async Task ACombinedRunLeavesTheCachedSessionUntouched()
    {
        var client = new MutableChatClient();
        var key = Key();
        var cache = new InMemoryAgentSessionCache();
        var agent = new DshAgent(client, key, cache);

        var session = await agent.CreateSessionAsync();
        Assert.NotNull(cache.Get(key)); // 正对照：创建路径真的写回了。

        await agent.RunAsync("probe");
        Assert.Equal(1, client.NonStreamCalls); // 正对照：真跑了一趟非流。

        // 本条**只钉缓存不被回合改写**：仍是同一个派生句柄，按引用相等。
        Assert.Same(session, cache.Get(key));
    }

    [Fact]
    public async Task ClearingTheCacheNeverReplaysAnEarlierResponse()
    {
        var client = new MutableChatClient { Text = "first" };
        var key = Key();
        var cache = new InMemoryAgentSessionCache();
        var agent = new DshAgent(client, key, cache);

        var first = await agent.RunAsync("probe");
        Assert.Equal("first", first.Messages[0].Text); // 正对照：第一趟成功路径。

        await agent.CreateSessionAsync();
        Assert.NotNull(cache.Get(key)); // 正对照：清空前缓存里确有条目。

        cache.Clear();
        Assert.Null(cache.Get(key)); // 正对照：清空确实生效。

        client.Text = "second";
        var second = await agent.RunAsync("probe");

        // 本条**只钉输出不回放**：缓存是可丢弃的派生状态，
        // 输出只由当前 chat client 决定；若有人让缓存复用旧响应这里会红。
        Assert.Equal("second", second.Messages[0].Text);
        Assert.NotEqual(first.Messages[0].Text, second.Messages[0].Text);
    }

    /// <summary>响应文本可切换的非流／流式替身，顺带记下调用面。</summary>
    private sealed class MutableChatClient : IChatClient
    {
        public string Text { get; set; } = "nonstream";

        public int NonStreamCalls { get; private set; }

        public int StreamCalls { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            NonStreamCalls++;
            return Task.FromResult(
                new ChatResponse(new ChatMessage(ChatRole.Assistant, Text)));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            StreamCalls++;
            yield return new ChatResponseUpdate(ChatRole.Assistant, Text);
            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
