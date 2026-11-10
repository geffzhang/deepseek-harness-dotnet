namespace Dsh.Agent.Maf.Tests;

using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

/// <summary>
/// §343 —— 工具声明接入请求投影（B4 装配第一步）的三条判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **探针先行（§305）**：实测 <c>DshToolAdapter</c>（<c>AIFunction</c>）可直接放进
/// <c>ChatOptions.Tools</c>；<c>ChatOptions.Clone()</c> 返回不同实例且复制
/// <c>Tools</c>。探针跑完即删。
/// </para>
/// <para>
/// ⚠️ **判重**：§327 只判 <c>AgentRunOptions → ChatOptions</c> 的按引用投影，
/// §341 只落 <c>DshToolAdapter</c> 的声明形状；
/// 「声明形状怎么进 chat 请求」这一格此前没人判过。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**：T1 只钉注入的形状按引用抵达两条 API、
/// T2 只钉携带档不改写调用方对象、T3 只钉未携带且注入工具档的最小形状；
/// 每条配成功路径正对照。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：本片只接 <c>ChatOptions.Tools</c> 投影；
/// 工具声明从哪来（<c>ToolRuntime.Schemas</c> → <c>AIFunction</c>）由 B4 装配时决定，
/// 本片不引 <c>Dsh.Tools</c>。<c>C024</c> 保持 <c>accepted</c>。
/// </para>
/// </remarks>
public sealed class ToolDeclarationProjectionTests
{
    private const string SchemaA =
        """{"type":"object","properties":{"path":{"type":"string"}}}""";

    private const string SchemaB =
        """{"type":"object","properties":{"count":{"type":"integer"}}}""";

    [Fact]
    public async Task InjectedDeclarationsReachBothClientsByReference()
    {
        var tools = new[]
        {
            new DshToolAdapter("read", "reads", SchemaA),
            new DshToolAdapter("write", "writes", SchemaB),
        };
        var client = new RecordingClient();
        var agent = new DshAgent(client, tools);

        await foreach (var _ in agent.RunStreamingAsync("probe"))
        {
        }

        await agent.RunAsync("probe");

        // 正对照：两条 API 都真的收到了配置。
        Assert.NotNull(client.StreamingOptions);
        Assert.NotNull(client.NonStreamOptions);

        // 本条**只钉**注入的声明按引用、按声明顺序抵达（两条 API 逐位）。
        foreach (var seen in new[] { client.StreamingOptions, client.NonStreamOptions })
        {
            Assert.Equal(2, seen!.Tools!.Count);
            Assert.Same(tools[0], seen.Tools[0]);
            Assert.Same(tools[1], seen.Tools[1]);
            Assert.Equal(["read", "write"], seen.Tools.Select(tool => tool.Name));
        }
    }

    [Fact]
    public async Task ACarriedChatOptionsIsNeverMutatedByToolProjection()
    {
        var carried = new ChatOptions { Temperature = 0.25f, MaxOutputTokens = 123 };
        var tool = new DshToolAdapter("t", "d", SchemaA);
        var client = new RecordingClient();
        var agent = new DshAgent(client, [tool]);

        await foreach (var _ in agent.RunStreamingAsync(
                           "probe", options: new ChatClientAgentRunOptions(carried)))
        {
        }

        // 本条**只钉**携带档不改写调用方对象：原份仍无 Tools，交下去的是副本，
        // 且副本把原有字段逐位保真。
        Assert.Null(carried.Tools);
        Assert.NotSame(carried, client.StreamingOptions);
        Assert.Equal(0.25f, client.StreamingOptions!.Temperature);
        Assert.Equal(123, client.StreamingOptions.MaxOutputTokens);

        // 正对照：未注入工具档仍按引用抵达（§327 的既有语义没被破坏）。
        var plainClient = new RecordingClient();
        await foreach (var _ in new DshAgent(plainClient).RunStreamingAsync(
                           "probe", options: new ChatClientAgentRunOptions(carried)))
        {
        }

        Assert.Same(carried, plainClient.StreamingOptions);
    }

    [Fact]
    public async Task AnUncarriedToolProjectionStaysMinimalAndNeverInventsFields()
    {
        // ⚠️ 不与 §327 的「未携带档一律 null」同格：这里**注入了工具**，
        // 造配置是允许且必要的，判的是「只造工具、不凭空造别的字段」。
        var tool = new DshToolAdapter("t", "d", SchemaA);
        var client = new RecordingClient();
        var agent = new DshAgent(client, [tool]);

        await foreach (var _ in agent.RunStreamingAsync("probe"))
        {
        }

        // 只钉「最小形状」：工具是否真的按引用挂上由 T1 判，本条不碰 Tools，
        // 于是 M1（不挂 Tools）只打得到 T1，三条变异才各只红一条。
        var seen = client.StreamingOptions;
        Assert.NotNull(seen);
        Assert.Null(seen.Temperature);
        Assert.Null(seen.ModelId);
        Assert.Null(seen.Instructions);

        // 正对照：未注入工具档仍为 null（§327 的既有语义没被破坏）。
        var plainClient = new RecordingClient();
        await foreach (var _ in new DshAgent(plainClient).RunStreamingAsync("probe"))
        {
        }

        Assert.Null(plainClient.StreamingOptions);
    }

    /// <summary>记录两条 API 各自收到的 <c>ChatOptions</c>。</summary>
    private sealed class RecordingClient : IChatClient
    {
        public ChatOptions? StreamingOptions { get; private set; }

        public ChatOptions? NonStreamOptions { get; private set; }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            StreamingOptions = options;
            yield return new ChatResponseUpdate(ChatRole.Assistant, "ok");
            await Task.CompletedTask;
        }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            NonStreamOptions = options;
            return Task.FromResult(
                new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
