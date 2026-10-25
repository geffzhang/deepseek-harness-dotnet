namespace Dsh.Ai.ChatClient;

using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

/// <summary>把一条 dsh 模型路由投影成 <see cref="IChatClient"/>，供 M.E.AI / MAF 生态消费。</summary>
/// <remarks>
/// <para>
/// <b>方向是出站的，这一点必须先说清。</b> dsh 自己的回合**不走** <see cref="IChatClient"/>
/// （<c>04-layers-and-seams.md</c> §S11：`DshAgent` 的构造参数里没有 ChatClient，
/// 模型调用走 `LlmAdapter` 与 `LlmRuntime`）。本类的存在意义只有一个：
/// 让一个**不是 dsh** 的 M.E.AI 消费方把 dsh 的一条路由当作"一个模型"用
/// （参考 E 的 `AgentChatClient` 是这条思路的对偶，见 `10-reference-aihappey.md` §3.2）。
/// </para>
/// <para>
/// 所以"请求被拍平成 <c>ChatMessage[]</c>"不是损失：能走到这里来的调用方本来就只持有
/// M.E.AI 的词汇，dsh 独有的字段（块下标、工具历史、重放信封）在它那里根本不存在。
/// 反过来，一旦让 dsh 自己的回合也绕这一圈，那些字段就会在一次往返里被丢掉，而
/// 没有任何断言会发现——这正是本仓把两个方向分成两个类的原因。
/// </para>
/// <para>
/// <b>绑定一条路由，不是一台调度器。</b> <paramref name="provider"/> 是构造参数而不是每次请求的选项：
/// M.E.AI 的 <see cref="ChatOptions"/> 只有 <c>ModelId</c>，没有"哪家供应商"这个概念，
/// 而在本仓它决定用哪个适配器实例、哪把密钥、哪份重试策略——不是一次采样参数。
/// </para>
/// <para>
/// <b>取消只有一条通道：<see cref="GenerateOptions.Signal"/>。</b> 见
/// <see cref="GetStreamingResponseAsync"/> 的注释；两条通道会让"被取消"与"流自己结束"
/// 这两个完全不同的结局在下游分不开。
/// </para>
/// </remarks>
public sealed class DshChatClient : IChatClient
{
    private readonly string _provider;
    private readonly Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> _streamAsync;
    private readonly DshChatClientOptions _options;

    /// <summary>构造一个绑定了 provider 路由的客户端。</summary>
    /// <param name="provider">已注册的 provider 路由名。</param>
    /// <param name="streamAsync">
    /// 真正发流的那一步。通常是 `LlmRuntime.StreamAsync` 的方法组
    /// （签名恰好是 <c>IAsyncEnumerable&lt;StreamChunk&gt; StreamAsync(GenerateOptions)</c>）。
    /// <b>它必须尊重 <see cref="GenerateOptions.Signal"/></b>：本类不向它传第二个取消通道。
    /// </param>
    /// <param name="options">默认值（模型、会话身份、请求分类、系统提示词）；可为空。</param>
    /// <exception cref="ArgumentNullException">参数为空。</exception>
    /// <exception cref="ArgumentException"><paramref name="provider"/> 为空串。</exception>
    /// <remarks>
    /// 这里刻意收一个委托而不是 `LlmRuntime`：收了运行时，本项目就要引用 `Dsh.Llm`，
    /// 而那条引用会把 `Dsh.Cordis` 拖进"唯一该对 provider 说话的那一层"——
    /// 也正是 B1.2 拆项目时想避免的那件事。
    /// </remarks>
    public DshChatClient(
        string provider,
        Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> streamAsync,
        DshChatClientOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(provider);
        ArgumentNullException.ThrowIfNull(streamAsync);

        _provider = provider;
        _streamAsync = streamAsync;
        _options = options ?? new DshChatClientOptions();
    }

    /// <summary>这条客户端绑定的 provider 路由。</summary>
    public string Provider => _provider;

    /// <summary>流式取回。</summary>
    /// <param name="messages">M.E.AI 消息序列。</param>
    /// <param name="options">M.E.AI 选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>逐 chunk 的 update 序列；一条 chunk 恰好一个 update。</returns>
    /// <exception cref="DshChatClientException">请求里有 dsh 表达不了的东西。</exception>
    /// <remarks>
    /// <para>
    /// <b>内层枚举器拿 <see cref="CancellationToken.None"/>，不拿
    /// <paramref name="cancellationToken"/>。</b> 取消通过
    /// <see cref="GenerateOptions.Signal"/> 交给运行时，运行时把它归一化成终态
    /// <c>aborted</c> finish chunk 再交给消费方。如果这里顺手把令牌也传给枚举器，
    /// 就会多出一条上游没有的取消通道：取消时 <c>MoveNextAsync</c> 直接抛
    /// <see cref="OperationCanceledException"/>，那个 <c>aborted</c> chunk
    /// **永远发不出去**——下游看到的是"流炸了"，而不是"流按协议结束了"。
    /// </para>
    /// <para>
    /// <b>这里没有 try/catch，是刻意的。</b> 运行时已经把"provider 那边出事"归一化成了
    /// 终态 chunk（B1.2 的三段失败边界）；还能从这里抛出来的，只剩"我们自己写错了"，
    /// 那类错误必须原样炸给调用方，不能被包成一个看起来正常的错误 finish。
    /// </para>
    /// <para>
    /// 消费方提前 <c>break</c> 时，<c>await foreach</c> 会自动释放内层枚举器，
    /// 于是适配器那边收到一次 abort——与 dsh 自己的消费方一致。
    /// </para>
    /// </remarks>
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var request = ChatRequestProjection.Project(
            messages,
            options,
            _options,
            _provider,
            cancellationToken);

        // 一次流一个状态：工具名记忆跨流复用会把上一次的名字泄漏到下一次。
        var state = new StreamProjectionState();

        await foreach (var chunk in _streamAsync(request)
                           .WithCancellation(CancellationToken.None)
                           .ConfigureAwait(false))
        {
            yield return ChatResponseProjection.Project(chunk, state);
        }
    }

    /// <summary>非流式取回：跑完整条流再按 M.E.AI 惯例聚合成一次响应。</summary>
    /// <param name="messages">M.E.AI 消息序列。</param>
    /// <param name="options">M.E.AI 选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>聚合后的响应。</returns>
    /// <remarks>
    /// <b>聚合是有损的</b>：delta 边界会消失。想断言"首个增量早于流结束"这类性质，
    /// 必须走 <see cref="GetStreamingResponseAsync"/>。dsh 侧本来就只有流，
    /// 这个方法是为了满足接口而存在，不是第二套实现。
    /// </remarks>
    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in GetStreamingResponseAsync(messages, options, cancellationToken)
                           .ConfigureAwait(false))
        {
            updates.Add(update);
        }

        return updates.ToChatResponse();
    }

    /// <summary>取回自身（供 <see cref="IChatClient"/> 生态按服务类型探测）。</summary>
    /// <param name="serviceType">服务类型。</param>
    /// <param name="serviceKey">服务键。</param>
    /// <returns>请求 <see cref="IChatClient"/> 时返回自身，否则 <see langword="null"/>。</returns>
    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);

        return serviceKey is null && serviceType == typeof(IChatClient) ? this : null;
    }

    /// <summary>释放。</summary>
    /// <remarks>
    /// 本类不持有资源：流由每次调用自己的枚举器持有，运行时归 cordis 的 fiber 管。
    /// 实现它是为了满足接口，不是留一个"顺手在这里清理"的钩子——
    /// 在这里停掉什么，会让"客户端被复用于下一条流"这件事突然失效。
    /// </remarks>
    public void Dispose()
    {
    }
}
