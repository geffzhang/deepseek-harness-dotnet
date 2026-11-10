namespace Dsh.Boot.Host.Tests;

using System.Runtime.CompilerServices;
using Dsh.Agent.Maf;
using Dsh.Cordis;
using Dsh.SystemPrompt;
using Dsh.Tools;
using Microsoft.Extensions.AI;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// §355 —— 宿主层 `AgentAssembly`（Context → ToolRuntime 服务 → DshAgentHost）三条判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **证伪 §354 的探针结论**：§354 写「`ToolRuntime` 实例不能从 Context 取得」，
/// 实测构造函数里 <c>ctx.Provide(ToolRuntime.ServiceName, this)</c> 已把实例注册成
/// 服务（<c>"tools"</c>）。本片第一次把 cordis 服务与 MAF 外壳接在同一条链上。
/// </para>
/// <para>
/// ⚠️ **判重**：§354 `DshAgentHostTests` 只判委托入口，
/// §353 `CacheBackedRunTests` 只判缓存/回合汇合；
/// **「宿主 Context 里的当前运行时」这一层没人判过**。
/// </para>
/// <para>
/// ⚠️ 三条按观察点拆开：T1 只钉成功路径能真跑、
/// T2 只钉插件缺席时明确失败、
/// T3 只钉「每次现取当前服务、不跨调用缓存」；每条配正对照。
/// </para>
/// </remarks>
public sealed class AgentAssemblyTests
{
    private static SessionCacheKey Key() => SessionCacheKey.Create("p1", "1.28.0", "v4");

    /// <summary>造一个已装载 tools 插件（服务已注册）的宿主上下文。</summary>
    private static Context Loaded()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        _ = new ToolRuntime(ctx, new ToolRuntimeConfig());
        return ctx;
    }

    [Fact]
    public async Task ALoadedToolsPluginYieldsARunnableAgent()
    {
        var client = new HostRecordingClient();

        var agent = AgentAssembly.Create(
            Loaded(), client, Key(), new InMemoryAgentSessionCache());

        // 本条**只钉**成功路径：装配出来的 Agent 真的能跑一趟非流。
        var response = await agent.RunAsync("probe");
        Assert.Equal(1, client.NonStreamCalls);
        Assert.Single(response.Messages);
    }

    [Fact]
    public void AMissingToolsPluginFailsLoudly()
    {
        // 本条**只钉**失败路径：空 Context 不静默造空声明，而是具名拒绝。
        var error = Assert.Throws<InvalidOperationException>(() =>
            AgentAssembly.Create(
                new Context(),
                new HostRecordingClient(),
                Key(),
                new InMemoryAgentSessionCache()));

        Assert.Contains("tools", error.Message);

        // 正对照：同样的调用，装载插件后就成功（不重复 T1 的调用面观察点）。
        var agent = AgentAssembly.Create(
            Loaded(),
            new HostRecordingClient(),
            Key(),
            new InMemoryAgentSessionCache());
        Assert.NotNull(agent);
    }

    [Fact]
    public async Task EachAssemblyReadsTheCurrentContextService()
    {
        // 本条**只钉**服务活性：第一次从已装载的 ctx 成功，
        // 换一个空 ctx 后仍应失败 —— 若实现把第一次的运行时缓存成静态，这里会绿。
        var first = AgentAssembly.Create(
            Loaded(),
            new HostRecordingClient(),
            Key(),
            new InMemoryAgentSessionCache());
        Assert.NotNull(first); // 正对照：第一次确实成功了。

        await first.RunAsync("probe");

        Assert.Throws<InvalidOperationException>(() =>
            AgentAssembly.Create(
                new Context(),
                new HostRecordingClient(),
                Key(),
                new InMemoryAgentSessionCache()));
    }

    private sealed class HostRecordingClient : IChatClient
    {
        public int NonStreamCalls { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            NonStreamCalls++;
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
