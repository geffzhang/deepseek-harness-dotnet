namespace Dsh.Agent.Maf;

using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

/// <summary>
/// B3.5 的 MAF 外壳骨架：把 dsh 挂进 <c>AIAgent</c> 契约的**最小可用身份**。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片只证明「接得上」，不假装「已经实现了」。</b> 1.28.0 的 <see cref="AIAgent"/>
/// 要求 <see cref="Name"/>／<see cref="Description"/> 两个抽象属性与五个 <c>*Core</c> 成员；
/// 同版本的可编译证据是 <c>openclaw.net/OpenClawA2AAgent : AIAgent</c>。
/// 五个未接线的 <c>*Core</c> 一律抛 <see cref="NotSupportedException"/> 并点名成员，
/// <b>不返回空值、不静默成功</b>（03-acceptance.md 的硬要求）。
/// </para>
/// <para>
/// ⚠️ 1.28.0 比 1.23 线多了 Name/Description 两个抽象属性，
/// 07-agent-runtime-maf.md 里记的「六个重写点」是旧基线形状，开工前须逐条复核（§323）。
/// </para>
/// </remarks>
public sealed class DshAgent : AIAgent
{
    /// <summary>MAF 装饰链与遥测用的稳定标识。</summary>
    public const string AgentName = "dsh";

    /// <summary>Agent Card / 能力矩阵用的描述。</summary>
    public const string AgentDescription = "dsh agent loop (B3.5 shell; turn semantics owned by dsh)";

    private readonly IChatClient? _chatClient;

    /// <summary>无客户端的骨架：五个 <c>*Core</c> 仍显式拒绝（§324 的判据靠它作正对照）。</summary>
    public DshAgent()
    {
    }

    /// <summary>接上 dsh 的流式边界（<c>IChatClient</c>），由宿主注入。</summary>
    /// <param name="chatClient">流式出口；回放适配器与 <c>DshChatClient</c> 都实现它。</param>
    public DshAgent(IChatClient chatClient)
    {
        ArgumentNullException.ThrowIfNull(chatClient);
        _chatClient = chatClient;
    }

    /// <inheritdoc />
    public override string Name => AgentName;

    /// <inheritdoc />
    public override string Description => AgentDescription;

    /// <inheritdoc />
    protected override ValueTask<AgentSession> CreateSessionCoreAsync(
        CancellationToken cancellationToken = default) =>
        throw NotWired(nameof(CreateSessionCoreAsync));

    /// <inheritdoc />
    protected override ValueTask<JsonElement> SerializeSessionCoreAsync(
        AgentSession session,
        JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default) =>
        throw NotWired(nameof(SerializeSessionCoreAsync));

    /// <inheritdoc />
    protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(
        JsonElement serializedState,
        JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default) =>
        throw NotWired(nameof(DeserializeSessionCoreAsync));

    /// <inheritdoc />
    protected override Task<AgentResponse> RunCoreAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        CancellationToken cancellationToken = default) =>
        throw NotWired(nameof(RunCoreAsync));

    /// <summary>
    /// 真增量：模型流每到一个 <c>ChatResponseUpdate</c> 就 <c>yield</c> 一个
    /// <c>AgentResponseUpdate</c>，**不缓冲、不等流结束、不走非流式聚合**（<c>C029</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 上游 SharpClaw 的做法是先 <c>await RunCoreAsync</c> 拿完整响应、再用
    /// <c>ToAgentResponseUpdates()</c> 拆成假增量；那会让首字节时延变成整段流的时长。
    /// 本仓直接复用 <c>DshChatClient.GetStreamingResponseAsync</c> —— 它的注释明写
    /// 「想断言首个增量早于流结束，必须走这一条」，而且内部就是一次流一个状态。
    /// </para>
    /// <para>
    /// ⚠️ 本片**不投影** <paramref name="options"/>（<c>AgentRunOptions → ChatOptions</c>
    /// 是后续片的接缝），这里显式传 <see langword="null"/>，不是「已经对上了」。
    /// <paramref name="session"/> 同理：会话派生缓存属 <c>C026</c>，尚未落地。
    /// </para>
    /// </remarks>
    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (_chatClient is null)
        {
            throw NotWired(nameof(RunCoreStreamingAsync));
        }

        await foreach (var update in _chatClient
                           .GetStreamingResponseAsync(messages, null, cancellationToken)
                           .WithCancellation(cancellationToken)
                           .ConfigureAwait(false))
        {
            yield return new AgentResponseUpdate(update);
        }
    }

    private static NotSupportedException NotWired(string member) =>
        new($"DshAgent.{member} is not wired until the B3.5 implementation slice (C025); "
            + "refusing instead of returning an empty result.");
}
