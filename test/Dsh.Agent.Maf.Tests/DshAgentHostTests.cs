namespace Dsh.Agent.Maf.Tests;

using System.Runtime.CompilerServices;
using Dsh.Ai;
using Microsoft.Extensions.AI;

/// <summary>
/// §354 —— 宿主委托入口 `DshAgentHost.Create` 的三条判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **探针先行（按实测，不越层）**：`ToolRuntime` 是 cordis 插件
/// （`ToolRuntime.Plugin` 经 `Context` 加载），`Schemas(scope)` 的 `scope`
/// 是 `ScopeLayers&lt;ToolLayer&gt;` 作用域键；全仓没有任何 `src` 工程引用
/// `Dsh.Agent.Maf`。所以本片不把 `ToolRuntime` 实例拖进外壳，
/// 只判「宿主委托 → §350 装配 → §353 四参汇合构造」这一段。
/// </para>
/// <para>
/// ⚠️ **判重**：§343 `ToolDeclarationProjectionTests` 判两参构造的声明投影、
/// §353 `CacheBackedRunTests` 判三参构造的缓存/回合不干扰、
/// §350 `DshToolDeclarationsTests` 判 `ToolSchema → DshToolAdapter` 形状；
/// **「宿主委托入口把三者串成一个实例」没人判过**。
/// </para>
/// <para>
/// ⚠️ 三条按观察点拆开：T1 只钉 provider 调用面与 scope 原样传递、
/// T2 只钉声明逐位抵达 `ChatOptions.Tools`、
/// T3 只钉四参构造仍接住缓存与真回合（新增 tools 没把 cache 挤掉）；
/// 每条配正对照。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：这是宿主入口的形状，不是「本仓已自动装配 `ToolRuntime`」；
/// `Context`、插件装载、`scope` 生命周期仍归外部宿主。
/// </para>
/// </remarks>
public sealed class DshAgentHostTests
{
    private static SessionCacheKey Key() => SessionCacheKey.Create("p1", "1.28.0", "v4");

    private static ToolSchema Schema(string name) =>
        new(name, name + " tool", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>(StringComparer.Ordinal),
        });

    [Fact]
    public async Task TheHostCallsTheSchemaProviderOnceWithTheGivenScope()
    {
        var client = new HostRecordingClient();
        var scope = new object();
        var calls = 0;
        object? seenScope = null;

        var agent = DshAgentHost.Create(
            client,
            Key(),
            new InMemoryAgentSessionCache(),
            given =>
            {
                calls++;
                seenScope = given;
                return [Schema("read")];
            },
            scope);

        // 本条**只钉**调用面：恰好一次、scope 原样（按引用）抵达宿主委托。
        Assert.Equal(1, calls);
        Assert.Same(scope, seenScope);

        // 正对照：返回的 agent 确实能跑，不是整条路径被废掉。
        await agent.RunAsync("probe");
        Assert.Equal(1, client.NonStreamCalls);
    }

    [Fact]
    public async Task ProviderDeclarationsReachTheChatOptionsVerbatim()
    {
        var client = new HostRecordingClient();
        var agent = DshAgentHost.Create(
            client,
            Key(),
            new InMemoryAgentSessionCache(),
            _ => [Schema("read"), Schema("write")]);

        await agent.RunAsync("probe");

        // 正对照：非流真入口确实跑了一次，且配置在场。
        Assert.Equal(1, client.NonStreamCalls);
        Assert.NotNull(client.NonStreamOptions);

        // 本条**只钉**声明逐位：名字与源顺序都不能被吞、被换、被重排。
        Assert.Equal(
            ["read", "write"],
            client.NonStreamOptions.Tools!.Select(tool => tool.Name));
    }

    [Fact]
    public async Task TheFourArgumentConstructorStillKeepsCacheAndLiveRun()
    {
        var client = new HostRecordingClient();
        var key = Key();
        var cache = new InMemoryAgentSessionCache();
        var agent = DshAgentHost.Create(client, key, cache, _ => [Schema("read")]);

        var session = await agent.CreateSessionAsync();
        Assert.NotNull(cache.Get(key)); // 正对照：新增 tools 没把 cache 挤掉。

        var response = await agent.RunAsync("probe");
        Assert.Equal(1, client.NonStreamCalls); // 正对照：真跑了一趟非流。
        Assert.Single(response.Messages);

        // 本条**只钉**四参构造的缓存接线：仍是同一个派生句柄。
        Assert.Same(session, cache.Get(key));
    }

    private sealed class HostRecordingClient : IChatClient
    {
        public int NonStreamCalls { get; private set; }

        public ChatOptions? NonStreamOptions { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            NonStreamCalls++;
            NonStreamOptions = options;
            return Task.FromResult(
                new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, "ok");
            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
