namespace Dsh.Llm;

using Dsh.Ai;

/// <summary>
/// 模型服务那扇门：解析请求配置并绑定适配器，以及流式发出一次调用
/// （上游 <c>ctx.llm</c> 的 <c>prepareCall</c> ＋ <c>stream</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它开在服务那半边，因为它描述的是"模型服务能做什么"。</b>
/// 它不含任何"驱动器""回合""步"这些概念——那是上层的事。
/// 上层（<c>Dsh.AgentLoop</c>）依赖这扇门，而门后那套运行时就在同一个程序集里。
/// </para>
/// <para>
/// <b>为什么它是接口而不是直接用 <see cref="LlmRuntime"/>。</b>
/// 上游那个驱动器住在 <c>agent-loop</c> 包里，而 <c>llm</c> 是**另一个包的服务**
/// （<c>ctx.llm</c>）；那个包的运行时注册表、目录、模型发现都在它自己那半边。
/// 本仓照抄这个分工：上层知道"我能要一次已绑定的调用"，
/// 但不知道适配器怎么注册、目录怎么查。
/// </para>
/// <para>
/// <b>为什么驱动器不该直接引 <c>Dsh.Llm</c> 的具体类。</b>
/// 那条引用本身不成环（<c>Dsh.Llm</c> 只依赖 <c>Dsh.Ai</c> 与 <c>Dsh.Cordis</c>），
/// 但它会让 L5 的驱动器**认识 L3 的服务运行时**：于是"驱动器要一次模型调用"这件事
/// 变成了"驱动器知道那个运行时类"，而后者会随那个包的实现一起变。
/// 门给的是**能力**（要一次调用、拿一个流），不是**形状**。
/// </para>
/// </remarks>
public interface ILlmCallSource
{
    /// <summary>这条 provider 路由没有适配器时抛出的那个错误码。</summary>
    /// <remarks>
    /// <b>它是一个字面量常量，不是引用别处的类型。</b>
    /// 上游那个驱动器判的是 <c>error.code !== 'NO_ADAPTER'</c>，而那个码住在
    /// <c>dsh-llm</c>（服务那半边）。本仓的门住在 <c>Dsh.AgentLoop</c>，
    /// 门后那套运行时住在 <c>Dsh.Llm</c>——驱动器不该为了判一个字面量就认识那个包。
    /// </remarks>
    const string NoAdapterCode = "NO_ADAPTER";

    /// <summary>解析请求配置，并把它绑到某个精确适配器上。</summary>
    /// <param name="config">提议的调用配置（provider、模型、推理强度、输出上限）。</param>
    /// <param name="signal">这次解析的取消。</param>
    /// <returns>已绑定的调用；这条路由没有注册适配器时抛 <see cref="LlmError"/>（<c>NO_ADAPTER</c>）。</returns>
    /// <remarks>
    /// <b>它可能失败，而调用方要能区分"没注册"与"别的原因"。</b>
    /// 上游那个 catch 只放过 <c>NO_ADAPTER</c>：中间件替一条没注册的路由服务了
    /// （<c>llm/stream</c> 监听器可以短路消费一条没注册的路由），于是调用方不能因为
    /// "这条路由没注册"就把整步判死——它改用提议本身当配置，让那次 dispatch 去短路。
    /// </remarks>
    Task<PreparedLlmCall> PrepareCallAsync(
        LlmCallConfig config,
        CancellationToken signal = default,
        ConfigureCall? configure = null);

    /// <summary>把一次模型调用流式输出成原始 chunk。</summary>
    /// <param name="options">完整请求。</param>
    /// <returns>chunk 流。</returns>
    /// <remarks>
    /// <b>它是"没有绑定"的那条路。</b> 上游那句是
    /// <c>preparedCall?.stream(request) ?? this.loopCtx.llm.stream(request)</c>——
    /// 两条路都在：绑定了就用绑定那代，没绑定（或者那次准备失败被容忍了）就用服务本身。
    /// </remarks>
    IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options);
}
