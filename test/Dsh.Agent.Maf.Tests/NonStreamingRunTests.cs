namespace Dsh.Agent.Maf.Tests;

using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

/// <summary>
/// §339 —— 最后一个 <c>*Core</c>：<c>RunCoreAsync</c> 非流真入口的三条判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **判重**：§325 的 <c>StreamingIncrementalityTests</c> 判流式时序、
/// §327 的 <c>RunOptionsProjectionTests</c> 判流式 <c>ChatOptions</c> 投影，
/// 都只走 <c>GetStreamingResponseAsync</c>；非流
/// <c>GetResponseAsync</c> 这条真入口此前一直是具名拒绝，本片第一次接线。
/// </para>
/// <para>
/// ⚠️ **既有正对照的处置**：<c>MafBaselineTests</c> 用**无参骨架**
/// （无 <c>IChatClient</c>）断言 <c>RunAsync</c> 抛拒绝 ⇒ 接线后仍抛，不改。
/// §325 T3 用 <c>new DshAgent(client)</c> 断言「非流入口抛拒绝」⇒ 按
/// 「改钉等价后果」把 C029 的判别换成更本质的独立 oracle：
/// 流式期间 <c>GetResponseAsync</c> 调用次数必须为 0（并用哨兵接种证明计数器
/// 有牙齿）。核心语义「流式不走非流」没变，反而更硬。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**：T1 只钉响应逐字投影、T2 只钉「不碰流式 API」、
/// T3 只钉 <c>ChatOptions</c> 投影三档逐位；每条配成功路径正对照。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：本片只接 MAF 契约的最小非流出口，
/// 验收 307「清空缓存后重跑同一会话，输出逐字节一致」需要真正的
/// dsh 回合语义（双队列／三幕剧／截断纪律），仍未落地；
/// <c>C026</c> 保持 <c>accepted</c>。
/// ⚠️ §358 按实测更正：验收 307 的上游语义是「同一日志重放输出逐字节一致」，
/// 已由 `RequestReconstructionTests` 的会话侧定理全数收口；
/// 按 `C025` 分层，真 dsh 回合语义**本就不该进 MAF 外壳**，
/// 所以这不是「未落地」，而是「按分层由 dsh 侧承载」。
/// 上面旧措辞保留作历史，不再作为余账依据。
/// </para>
/// </remarks>
public sealed class NonStreamingRunTests
{
    [Fact]
    public async Task ANonStreamingRunProjectsTheWholeChatResponseVerbatim()
    {
        var client = new RecordingChatClient();
        var agent = new DshAgent(client);

        var response = await agent.RunAsync("probe");

        // 正对照：确实走了一次非流 API。
        Assert.Equal(1, client.NonStreamCalls);

        // 本条**只钉**响应逐字投影：消息条数／角色／文本都不能被吞掉或降级。
        Assert.Single(response.Messages);
        Assert.Equal(ChatRole.Assistant, response.Messages[0].Role);
        Assert.Equal("nonstream", response.Messages[0].Text);
    }

    [Fact]
    public async Task ANonStreamingRunNeverTouchesTheStreamingApi()
    {
        var client = new RecordingChatClient();
        var agent = new DshAgent(client);

        await agent.RunAsync("probe");

        // 正对照：非流入口确实被调用了一次，不是「两条路都没走」。
        Assert.Equal(1, client.NonStreamCalls);

        // 本条**只钉**不走流式：偷偷先跑一次流再做非流（buffer 的近亲）会红。
        Assert.Equal(0, client.StreamCalls);
    }

    [Fact]
    public async Task RunOptionsReachTheNonStreamingClientByReference()
    {
        var carried = new ChatOptions { MaxOutputTokens = 17 };

        // 属性组合 ≠ 固定单点：三档各自跑完并逐位对比。
        var cases = new (AgentRunOptions? Options, ChatOptions? Expected)[]
        {
            (new ChatClientAgentRunOptions(carried), carried),
            (new AgentRunOptions(), null),
            (null, null),
        };

        foreach (var (options, expected) in cases)
        {
            var client = new RecordingChatClient();
            var agent = new DshAgent(client);

            await agent.RunAsync("probe", options: options);

            // 正对照：这一档确实跑了一次非流请求。
            Assert.Equal(1, client.NonStreamCalls);
            Assert.Same(expected, client.SeenOptions);
        }
    }

    /// <summary>记录型替身：两条 API 都可用且各自计数，非流返回固定响应。</summary>
    private sealed class RecordingChatClient : IChatClient
    {
        public int NonStreamCalls { get; private set; }

        public int StreamCalls { get; private set; }

        public ChatOptions? SeenOptions { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            NonStreamCalls++;
            SeenOptions = options;
            return Task.FromResult(
                new ChatResponse(new ChatMessage(ChatRole.Assistant, "nonstream")));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            StreamCalls++;
            yield return new ChatResponseUpdate(ChatRole.Assistant, "nonstream");
            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
