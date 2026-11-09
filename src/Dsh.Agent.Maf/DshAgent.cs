namespace Dsh.Agent.Maf;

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

    /// <inheritdoc />
    protected override IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        CancellationToken cancellationToken = default) =>
        throw NotWired(nameof(RunCoreStreamingAsync));

    private static NotSupportedException NotWired(string member) =>
        new($"DshAgent.{member} is not wired until the B3.5 implementation slice (C025); "
            + "refusing instead of returning an empty result.");
}
