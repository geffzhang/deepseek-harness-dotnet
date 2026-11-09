namespace Dsh.Agent.Maf.Tests;

using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

/// <summary>
/// §327 —— <c>AgentRunOptions → ChatOptions</c> 投影的三条真入口判据。
/// </summary>
/// <remarks>
/// <para>
/// §325 的 <c>RunCoreStreamingAsync</c> 显式传 <c>null</c> 并写明「本片不接管」；
/// 本片把这条接缝接上。⚠️ **探针先行**（§305）：1.28.0 的公开
/// <c>RunStreamingAsync(message, session, options)</c> 把 <c>ChatClientAgentRunOptions</c>
/// **同一引用**交给 <c>RunCoreStreamingAsync</c>，其 <c>ChatOptions</c> 也是同一引用，
/// 未传 session 时 session 为 <c>null</c> ⇒ 判据可以钉 <c>Assert.Same</c>，
/// 不必退到「只比内容」的弱形状。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**（§326 的教训）：T1 只钉携带者原样抵达、
/// T2 只钉普通 options 的 <c>ResponseFormat</c> 投影、T3 只钉空档不凭空造
/// <c>ChatOptions</c>。首版若三条都检查整组后果，变异会同时红三条、毫无区分度。
/// 每条都配「流真的跑完且文本逐字」的正对照（否定断言必配成功路径）。
/// </para>
/// <para>
/// ⚠️ **单元判据 ≠ 入口判据**：<c>Dsh.Ai.ChatClient.Tests</c> 里的 <c>ChatOptions</c>
/// 是 <c>DshChatClient</c> 自己构造的请求投影，不是 MAF 外壳这一层的入口；
/// <c>Dsh.Agent.Maf.Tests</c> 的既有替身全部忽略 options。
/// </para>
/// </remarks>
public sealed class RunOptionsProjectionTests
{
    [Fact]
    public async Task CarriedChatOptionsReachTheClientByReference()
    {
        var carried = new ChatOptions
        {
            Temperature = 0.25f,
            MaxOutputTokens = 123,
            TopP = 0.75f,
            ModelId = "probe-model",
            Instructions = "be terse",
        };
        var options = new ChatClientAgentRunOptions(carried);
        var client = new OptionsRecordingClient();

        var updates = await Collect(new DshAgent(client), options);

        // 本条**只钉携带者原样抵达**：同一引用 + 五格逐位相等。
        // 逐位相等不是「只比条数」；没有引用断言就挡不住「复制一份再逐字段抄」。
        Assert.Same(carried, client.SeenOptions);
        Assert.Equal(0.25f, client.SeenOptions!.Temperature);
        Assert.Equal(123, client.SeenOptions.MaxOutputTokens);
        Assert.Equal(0.75f, client.SeenOptions.TopP);
        Assert.Equal("probe-model", client.SeenOptions.ModelId);
        Assert.Equal("be terse", client.SeenOptions.Instructions);

        // 正对照：流真的跑过了，不是 options 被判掉之后整条循环被废掉。
        Assert.Equal(new[] { "ok" }, updates.Select(update => update.Text).ToArray());
    }

    [Fact]
    public async Task ABareAgentRunOptionsProjectsOnlyItsResponseFormat()
    {
        // 普通 AgentRunOptions 没有 ChatOptions；只有 ResponseFormat 在 chat 层有等价物。
        var options = new AgentRunOptions { ResponseFormat = ChatResponseFormat.Json };
        var client = new OptionsRecordingClient();

        var updates = await Collect(new DshAgent(client), options);

        // 本条**只钉 ResponseFormat 那一支**：格式按引用抵达、其余不凭空造。
        Assert.NotNull(client.SeenOptions);
        Assert.Same(ChatResponseFormat.Json, client.SeenOptions.ResponseFormat);
        Assert.Null(client.SeenOptions.Temperature);
        Assert.Null(client.SeenOptions.Instructions);
        Assert.Null(client.SeenOptions.ModelId);

        Assert.Equal(new[] { "ok" }, updates.Select(update => update.Text).ToArray());
    }

    [Fact]
    public async Task NoCarriedOptionsNeverManufacturesAChatOptions()
    {
        // 三档属性组合：null / 无 ResponseFormat / 携带者显式 null。
        // 第三档尤其要钉：不许回落到基类 ResponseFormat 投影、也不许凭空造空对象。
        AgentRunOptions?[] cases =
        [
            null,
            new AgentRunOptions(),
            new ChatClientAgentRunOptions(new ChatOptions()) { ChatOptions = null },
        ];

        var seen = new List<ChatOptions?>();
        foreach (var options in cases)
        {
            var client = new OptionsRecordingClient();
            var updates = await Collect(new DshAgent(client), options);

            // 每档各自的正对照：这一档的流也真的跑完了。
            Assert.Equal(new[] { "ok" }, updates.Select(update => update.Text).ToArray());
            seen.Add(client.SeenOptions);
        }

        Assert.Equal(new ChatOptions?[] { null, null, null }, seen.ToArray());
    }

    private static async Task<List<AgentResponseUpdate>> Collect(
        DshAgent agent,
        AgentRunOptions? options)
    {
        var updates = new List<AgentResponseUpdate>();
        await foreach (var update in agent.RunStreamingAsync("probe", null, options))
        {
            updates.Add(update);
        }

        return updates;
    }

    /// <summary>
    /// 记录外壳交下来的 <c>ChatOptions</c>；非流式入口直接抛哨兵，
    /// 保证这三条判的确实是 <c>RunCoreStreamingAsync</c> 那条路。
    /// </summary>
    private sealed class OptionsRecordingClient : IChatClient
    {
        public ChatOptions? SeenOptions { get; private set; }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            SeenOptions = options;
            yield return new ChatResponseUpdate(ChatRole.Assistant, "ok");
            await Task.CompletedTask;
        }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(
                "the non-streaming path must not be used by the streaming shell");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
