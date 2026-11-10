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
/// 未接线的 <c>*Core</c> 一律抛 <see cref="NotSupportedException"/> 并点名成员，
/// <b>不返回空值、不静默成功</b>（03-acceptance.md 的硬要求）。
/// ⚠️ §335 起 <c>CreateSessionCoreAsync</c> 在注入 <c>SessionCacheKey</c> 后接线
/// （返回 <c>DshDerivedSession</c>）；骨架无注入时仍按原样具名拒绝，
/// 于是 §324 的正对照不用改。
/// ⚠️ §336 起 <c>SerializeSessionCoreAsync</c>／<c>DeserializeSessionCoreAsync</c>
/// 也接线（只往返 <c>SessionCacheKey</c>，不写 StateBag）。
/// ⚠️ §339 起 <c>RunCoreAsync</c> 在注入 <c>IChatClient</c> 后走非流式
/// <c>GetResponseAsync</c>；骨架无客户端时仍具名拒绝（§324 正对照不改）。
/// 当前仅余无客户端时的 <c>RunCoreStreamingAsync</c> 仍拒绝。
/// ⚠️ §343 起可在构造时注入 <c>AIFunction</c> 工具声明，
/// 由 <c>ProjectChatOptions</c> 挂进 <c>ChatOptions.Tools</c>；
/// 未注入档仍走 §327 的按引用投影，携带档用 <c>Clone()</c> 不改写调用方对象。
/// ⚠️ §338 起 <c>CreateSessionCoreAsync</c> 在**同时注入 key 与
/// <c>IAgentSessionCache</c>** 时命中复用／未命中写回；仅注入 key 时仍每次新建，
/// 所以 §335/§336 的既有正对照一条都不用改。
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
    private SessionCacheKey? _sessionCacheKey;
    private readonly IAgentSessionCache? _sessionCache;
    private readonly IReadOnlyList<AITool>? _tools;

    /// <summary>骨架：未注入客户端／缓存 key，未接线的 <c>*Core</c> 仍显式拒绝（§324 的正对照靠它）。</summary>
    public DshAgent()
    {
    }

    /// <summary>仅接上派生缓存 key（§335）：<c>CreateSessionAsync</c> 可工作，流式边界仍拒绝。</summary>
    /// <param name="sessionCacheKey">由 <c>Dsh.Session</c> 侧按日志前缀算好的缓存 key。</param>
    public DshAgent(SessionCacheKey sessionCacheKey)
    {
        ArgumentNullException.ThrowIfNull(sessionCacheKey);
        _sessionCacheKey = sessionCacheKey;
    }

    /// <summary>接上工具声明（§343）：把 <c>AIFunction</c> 形状挂进 chat 请求的 <c>Tools</c>。</summary>
    /// <param name="chatClient">流式／非流共用出口。</param>
    /// <param name="tools">dsh 工具声明形状（<c>DshToolAdapter</c>），按引用抵达。</param>
    public DshAgent(IChatClient chatClient, IReadOnlyList<AIFunction> tools)
    {
        ArgumentNullException.ThrowIfNull(chatClient);
        ArgumentNullException.ThrowIfNull(tools);
        _chatClient = chatClient;
        _tools = tools.Cast<AITool>().ToArray();
    }

    /// <summary>接上派生缓存（§338）：命中复用、未命中新建并写回；仅注入 key 时仍每次新建。</summary>
    /// <param name="sessionCacheKey">当前日志前缀对应的缓存 key。</param>
    /// <param name="sessionCache">旁挂缓存；日志仍是唯一权威。</param>
    public DshAgent(SessionCacheKey sessionCacheKey, IAgentSessionCache sessionCache)
    {
        ArgumentNullException.ThrowIfNull(sessionCacheKey);
        ArgumentNullException.ThrowIfNull(sessionCache);
        _sessionCacheKey = sessionCacheKey;
        _sessionCache = sessionCache;
    }

    /// <summary>
    /// 日志前缀被改写（fork／修复／迁移）或 MAF/schema 版本升级后换一份 key（§338）。
    /// </summary>
    /// <remarks>
    /// 换 key 不主动清缓存：旧条目按 <c>SessionCacheKey.IsStaleFor</c> 自然失效，
    /// 下一次创建会未命中并重建；缓存里其余 key 不受影响。
    /// </remarks>
    public void UpdateCacheKey(SessionCacheKey sessionCacheKey)
    {
        ArgumentNullException.ThrowIfNull(sessionCacheKey);
        _sessionCacheKey = sessionCacheKey;
    }

    /// <summary>接上 dsh 的流式边界（<c>IChatClient</c>），由宿主注入。</summary>
    /// <param name="chatClient">流式出口；回放适配器与 <c>DshChatClient</c> 都实现它。</param>
    public DshAgent(IChatClient chatClient)
    {
        ArgumentNullException.ThrowIfNull(chatClient);
        _chatClient = chatClient;
    }

    /// <summary>
    /// §353：把 §339 的非流真入口与 §338 的派生缓存接缝**汇合**在同一个实例上。
    /// 此前两者各有自己的构造，验收 307 的「清空缓存后重跑同一会话」因此
    /// 连一个能同时跑这两条路的实例都造不出来。
    /// </summary>
    /// <remarks>
    /// ⚠️ **只做汇合，不改任何已有档的行为**：无参骨架仍具名拒绝、
    /// 仅注入 key 仍每次新建、仅注入 client 仍不查缓存、注入工具仍按 §343 投影。
    /// ⚠️ 缓存是派生、可丢弃的（C026）：<c>RunCoreAsync</c> 不读缓存，
    /// 输出只由 chat client 决定；「清空缓存输出逐字节一致」由此成立，
    /// 但判据要配「client 响应变化」的正对照才算有牙齿（见 CacheBackedRunTests）。
    /// </remarks>
    /// <param name="chatClient">流式／非流共用出口。</param>
    /// <param name="sessionCacheKey">当前日志前缀对应的缓存 key。</param>
    /// <param name="sessionCache">旁挂缓存；日志仍是唯一权威。</param>
    public DshAgent(
        IChatClient chatClient,
        SessionCacheKey sessionCacheKey,
        IAgentSessionCache sessionCache)
    {
        ArgumentNullException.ThrowIfNull(chatClient);
        ArgumentNullException.ThrowIfNull(sessionCacheKey);
        ArgumentNullException.ThrowIfNull(sessionCache);
        _chatClient = chatClient;
        _sessionCacheKey = sessionCacheKey;
        _sessionCache = sessionCache;
    }

    /// <summary>
    /// §354：在 §353 的汇合构造上再挂工具声明，供 <see cref="DshAgentHost"/> 使用。
    /// 工具投影沿用 §343（<c>ProjectChatOptions</c> 只在 <c>_tools</c> 非空时挂
    /// <c>ChatOptions.Tools</c>），缓存与回合语义沿用 §338／§339。
    /// </summary>
    /// <remarks>⚠️ 同样只做汇合：五份旧构造与 §353 三参构造的行为一条没改。</remarks>
    /// <param name="chatClient">流式／非流共用出口。</param>
    /// <param name="sessionCacheKey">当前日志前缀对应的缓存 key。</param>
    /// <param name="sessionCache">旁挂缓存；日志仍是唯一权威。</param>
    /// <param name="tools">dsh 工具声明形状（<c>DshToolAdapter</c>）。</param>
    public DshAgent(
        IChatClient chatClient,
        SessionCacheKey sessionCacheKey,
        IAgentSessionCache sessionCache,
        IReadOnlyList<AIFunction> tools)
    {
        ArgumentNullException.ThrowIfNull(chatClient);
        ArgumentNullException.ThrowIfNull(sessionCacheKey);
        ArgumentNullException.ThrowIfNull(sessionCache);
        ArgumentNullException.ThrowIfNull(tools);
        _chatClient = chatClient;
        _sessionCacheKey = sessionCacheKey;
        _sessionCache = sessionCache;
        _tools = tools.Cast<AITool>().ToArray();
    }

    /// <inheritdoc />
    public override string Name => AgentName;

    /// <inheritdoc />
    public override string Description => AgentDescription;

    /// <inheritdoc />
    protected override ValueTask<AgentSession> CreateSessionCoreAsync(
        CancellationToken cancellationToken = default)
    {
        if (_sessionCacheKey is null)
        {
            throw NotWired(nameof(CreateSessionCoreAsync));
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 只有**同时**注入 key 与缓存才查缓存；仅注入 key 时仍每次新建，
        // 于是 §335 的「每次新建」正对照不用改。
        if (_sessionCache is { } cache)
        {
            if (cache.Get(_sessionCacheKey) is { } cached)
            {
                return new ValueTask<AgentSession>(cached);
            }

            var created = new DshDerivedSession(_sessionCacheKey);
            cache.Store(_sessionCacheKey, created);
            return new ValueTask<AgentSession>(created);
        }

        return new ValueTask<AgentSession>(new DshDerivedSession(_sessionCacheKey));
    }

    /// <inheritdoc />
    protected override ValueTask<JsonElement> SerializeSessionCoreAsync(
        AgentSession session,
        JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default)
    {
        if (session is not DshDerivedSession derived)
        {
            throw new ArgumentException(
                "DshAgent can only serialize a DshDerivedSession", nameof(session));
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 只写缓存 key，**不写 StateBag**：后者一旦落盘，日志与缓存就会各说一套。
        // 手写 Utf8JsonWriter 而不是 JsonSerializer.SerializeToElement，
        // 是为了不依赖反射序列化（本仓 IsAotCompatible=true、警告即错误）。
        using var buffer = new System.IO.MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("prefixHash", derived.Key.PrefixHash);
            writer.WriteString("mafVersion", derived.Key.MafVersion);
            writer.WriteString("schemaVersion", derived.Key.SchemaVersion);
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(buffer.ToArray());
        return new ValueTask<JsonElement>(document.RootElement.Clone());
    }

    /// <inheritdoc />
    protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(
        JsonElement serializedState,
        JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default)
    {
        if (serializedState.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException(
                "serialized session state must be a JSON object", nameof(serializedState));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var key = SessionCacheKey.Create(
            RequiredString(serializedState, "prefixHash"),
            RequiredString(serializedState, "mafVersion"),
            RequiredString(serializedState, "schemaVersion"));

        return new ValueTask<AgentSession>(new DshDerivedSession(key));
    }

    private static string RequiredString(JsonElement state, string name)
    {
        if (!state.TryGetProperty(name, out var property)
            || property.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException(
                $"serialized session state is missing string '{name}'", nameof(state));
        }

        return property.GetString() ?? throw new ArgumentException(
            $"serialized session state has a null '{name}'", nameof(state));
    }

    /// <inheritdoc />
    protected override async Task<AgentResponse> RunCoreAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (_chatClient is null)
        {
            throw NotWired(nameof(RunCoreAsync));
        }

        // 非流入口走 IChatClient.GetResponseAsync，与流式入口
        // （GetStreamingResponseAsync）正交；不 buffer-then-convert（C029）。
        // ChatOptions 投影沿用 §327 的 ProjectChatOptions，不凭空造配置。
        var response = await _chatClient
            .GetResponseAsync(messages, ProjectChatOptions(options), cancellationToken)
            .ConfigureAwait(false);
        return new AgentResponse(response);
    }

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
    /// ⚠️ <paramref name="options"/> 的投影见 <see cref="ProjectChatOptions"/>（§327）：
    /// 只把 MAF 自己带来的 chat 配置交下去，**不凭空造** <c>ChatOptions</c>、
    /// 不接管 <paramref name="session"/>／<c>ContinuationToken</c>／后台响应。
    /// 会话派生缓存属 <c>C026</c>，已按 §338 在注入缓存时接线。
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
                           .GetStreamingResponseAsync(messages, ProjectChatOptions(options), cancellationToken)
                           .WithCancellation(cancellationToken)
                           .ConfigureAwait(false))
        {
            yield return new AgentResponseUpdate(update);
        }
    }

    /// <summary>
    /// 把 MAF 的 run options 投影到 chat 层（<c>C025</c>：回合语义仍归 dsh，外壳只做透传）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 1.28.0 的 <see cref="ChatClientAgentRunOptions"/> 原样携带 <see cref="ChatOptions"/>；
    /// 同版本文档明写这个实例是「by reference rather than copied」，所以这里按引用交出去，
    /// <b>不 clone、不覆盖</b> —— 复制一份再逐字段抄会让调用方在 options 上挂的
    /// <c>RawRepresentationFactory</c> 之类回调静默丢失。
    /// </para>
    /// <para>
    /// 普通 <see cref="AgentRunOptions"/> 只有 <c>ResponseFormat</c> 在 chat 层有等价物；
    /// <c>ContinuationToken</c>／<c>AllowBackgroundResponses</c>／<c>AdditionalProperties</c>
    /// 属于 MAF 生命周期，本片**不接管**。携带者显式给了 <see langword="null"/> 时
    /// 也不回落到基类的 <c>ResponseFormat</c> 投影。
    /// </para>
    /// <para>
    /// **未注入工具声明时**最后一档一律传 <see langword="null"/>：
    /// <b>不凭空造一个空 <c>ChatOptions</c> 冒充「已经对上了」</b>。
    /// §325 那行 <c>null</c> 是「本片不接管」的占位，不是投影结果。
    /// </para>
    /// <para>
    /// ⚠️ §343 起**注入工具声明**时（构造 <c>DshAgent(IChatClient, IReadOnlyList&lt;AIFunction&gt;)</c>）
    /// 才把形状挂进 <c>ChatOptions.Tools</c>：携带档先用
    /// <see cref="ChatOptions.Clone"/> 复制一份再挂，绝不改写调用方那一份
    /// （§327 的「按引用抵达」只在**未注入工具**档成立）；未携带档才新建一份
    /// 仅含工具的 <c>ChatOptions</c>。探针实测 <c>Clone()</c> 返回不同实例且复制
    /// <c>Tools</c>，<c>AIFunction</c> 可直接放进 <c>Tools</c>。
    /// </para>
    /// </remarks>
    private ChatOptions? ProjectChatOptions(AgentRunOptions? options)
    {
        var projected = options switch
        {
            ChatClientAgentRunOptions { ChatOptions: { } carried } => carried,
            ChatClientAgentRunOptions => null,
            AgentRunOptions { ResponseFormat: { } format } => new ChatOptions { ResponseFormat = format },
            _ => null,
        };

        // 未注入工具 ⇒ 完全保持 §327 的投影（含按引用原样抵达）。
        if (_tools is not { Count: > 0 })
        {
            return projected;
        }

        var result = projected?.Clone() ?? new ChatOptions();
        result.Tools = [.. _tools];
        return result;
    }

    private static NotSupportedException NotWired(string member) =>
        new($"DshAgent.{member} is not wired in this B3.5 slice (C025/C026); "
            + "refusing instead of returning an empty result.");
}
