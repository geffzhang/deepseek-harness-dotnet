namespace Dsh.Ai;

/// <summary>一次模型调用的 token 记账（缓存字段可选）。</summary>
/// <param name="InputTokens">**未命中缓存**的输入 token 数。</param>
/// <param name="OutputTokens">输出 token 数。</param>
/// <param name="TotalTokens">包含聚合 prompt 与输出的精确整次调用总数。</param>
/// <param name="CacheReadTokens">命中缓存的输入 token 数。</param>
/// <param name="CacheWriteTokens">写入缓存的输入 token 数。</param>
/// <param name="ReasoningTokens">推理 token 数。</param>
/// <remarks>
/// <para>
/// <b>各计数是互斥的。</b> <paramref name="InputTokens"/> 只是未缓存输入；
/// 计费输入 = 三者之和。DeepSeek 的 <c>prompt_tokens</c> 是"含缓存命中"的总数，
/// 所以适配器必须把缓存部分**减出去**——不减的话每一轮都会把同一批 token 计两次，
/// 而症状只是"账目偏大一点"，没有任何断言会红。
/// </para>
/// <para>
/// <paramref name="TotalTokens"/> 在"不可得或与聚合计数不自洽"时省略而不是猜。
/// 这个字段被 token 计量投影直接读取，猜一个值等于把错误埋到报表里。
/// </para>
/// </remarks>
public sealed record TokenUsage(
    long InputTokens,
    long OutputTokens,
    long? TotalTokens = null,
    long? CacheReadTokens = null,
    long? CacheWriteTokens = null,
    long? ReasoningTokens = null);

/// <summary>结束原因的 <c>kind</c> 标签字面量。</summary>
public static class FinishKinds
{
    /// <summary>正常停止。</summary>
    public const string Stop = "stop";

    /// <summary>模型要求调用工具。</summary>
    public const string ToolCalls = "tool-calls";

    /// <summary>达到输出上限被截断。</summary>
    public const string MaxTokens = "max-tokens";

    /// <summary>被取消。</summary>
    public const string Aborted = "aborted";

    /// <summary>失败结束。</summary>
    public const string Error = "error";
}

/// <summary>模型响应为什么停下。merge-extensible：适配器可以带出 provider 特有的原因。</summary>
/// <remarks>
/// 上游是 <c>{kind: 'stop'}</c> 这样的判别联合。本仓用抽象记录 + 子类：
/// 认不出的原因就是本层不认识的子类。<c>Kind</c> 保留成字符串而不是枚举，
/// 是为了让"插件加一个 provider 特有原因"不需要改本层的枚举（改了就是破坏性变更）。
/// </remarks>
public abstract record FinishReason
{
    /// <summary>原因的 <c>kind</c> 标签。</summary>
    public abstract string Kind { get; }
}

/// <summary>正常停止。</summary>
public sealed record StopFinish : FinishReason
{
    /// <summary>唯一实例。</summary>
    public static readonly StopFinish Instance = new();

    /// <inheritdoc />
    public override string Kind => FinishKinds.Stop;
}

/// <summary>模型要求调用工具。</summary>
public sealed record ToolCallsFinish : FinishReason
{
    /// <summary>唯一实例。</summary>
    public static readonly ToolCallsFinish Instance = new();

    /// <inheritdoc />
    public override string Kind => FinishKinds.ToolCalls;
}

/// <summary>达到输出上限被截断。</summary>
/// <remarks>
/// <b>这是整个装配器里唯一影响内容块的终态。</b> 截断意味着最后那个工具调用的参数
/// 可能只写了一半，执行它等于拿一段不合法 JSON 去猜用户意图——
/// 所以装配器在 <see cref="Kind"/> 为 <c>max-tokens</c> 时**丢弃所有工具调用块**，
/// 而循环据此让这一轮零执行。
/// </remarks>
public sealed record MaxTokensFinish : FinishReason
{
    /// <summary>唯一实例。</summary>
    public static readonly MaxTokensFinish Instance = new();

    /// <inheritdoc />
    public override string Kind => FinishKinds.MaxTokens;
}

/// <summary>被取消。</summary>
/// <param name="Failure">取消的可序列化事实。</param>
public sealed record AbortedFinish(LlmFailure Failure) : FinishReason
{
    /// <inheritdoc />
    public override string Kind => FinishKinds.Aborted;
}

/// <summary>失败结束。</summary>
/// <param name="Failure">失败的可序列化事实。</param>
public sealed record ErrorFinish(LlmFailure Failure) : FinishReason
{
    /// <inheritdoc />
    public override string Kind => FinishKinds.Error;
}

/// <summary>
/// 适配器私有的无损 JSON 状态，用来重放一次成功响应；由终态 <c>finish</c> chunk 携带，
/// 并存进装配后助手消息的模型来源里。
/// </summary>
/// <param name="Response">响应级适配器私有元数据（id、原生 stop 原因等）。</param>
/// <param name="Blocks">
/// 逐块的适配器私有元数据，**每个已发出的块一条**，按流里首次出现的顺序。
/// 装配丢弃一个块时同步丢弃同一位置的条目；长度与已发出块数不一致时整个信封作废。
/// 块结构与元数据无关的适配器省略这个字段，信封原样穿过装配。
/// </param>
/// <remarks>
/// <b>两半对本层完全不透明，只有"怎么切"是共享词汇。</b> 共享的理由很具体：
/// 装配需要在丢弃块时同步丢弃元数据，而它读不懂元数据的内容——所以只需要长度对齐。
/// </remarks>
public sealed record ReplayEnvelope(object? Response, IReadOnlyList<object?>? Blocks = null);

/// <summary>适配器发出的原始流式协议。</summary>
/// <remarks>
/// <para>
/// 块下标用来关联交错的 delta，<c>block-end</c> 携带装配好的块。
/// 适配器在终态 <c>finish</c> 之前发 <c>usage</c>，之后什么都不发；
/// 工具参数保持原始 JSON 字符串。
/// </para>
/// <para>
/// <b>适配器可以抛，但抛出去之前必须是"适配器自己的"抛。</b>
/// 上游约定由运行时把适配器抛出的异常归一化成终态 <c>error</c>/<c>aborted</c> finish
/// 再交给消费者——本仓对应 <see cref="AdapterFailures"/>，
/// 由 B1.2 的运行时在流边界调用。
/// </para>
/// </remarks>
public abstract record StreamChunk
{
    /// <summary>chunk 的 <c>type</c> 标签。</summary>
    public abstract string Type { get; }
}

/// <summary>一个块开始。</summary>
/// <param name="Index">块下标。</param>
/// <param name="BlockType">块类型标签（<see cref="ContentBlockTypes"/> 之一，或插件自定义）。</param>
public sealed record BlockStartChunk(int Index, string BlockType) : StreamChunk
{
    /// <inheritdoc />
    public override string Type => "block-start";
}

/// <summary>文本增量。</summary>
/// <param name="Index">所属块下标。</param>
/// <param name="Text">增量文本。</param>
public sealed record TextDeltaChunk(int Index, string Text) : StreamChunk
{
    /// <inheritdoc />
    public override string Type => "text-delta";
}

/// <summary>推理增量。</summary>
/// <param name="Index">所属块下标。</param>
/// <param name="Text">增量文本。</param>
public sealed record ReasoningDeltaChunk(int Index, string Text) : StreamChunk
{
    /// <inheritdoc />
    public override string Type => "reasoning-delta";
}

/// <summary>工具调用增量。</summary>
/// <param name="Index">所属块下标。</param>
/// <param name="Id">provider 签发的调用 id。</param>
/// <param name="Name">工具名；只在第一次出现时给。</param>
/// <param name="ArgumentsDelta">参数 JSON 的增量文本。</param>
public sealed record ToolCallDeltaChunk(int Index, ToolCallId Id, string? Name, string ArgumentsDelta)
    : StreamChunk
{
    /// <inheritdoc />
    public override string Type => "tool-call-delta";
}

/// <summary>一个块结束，携带装配好的块。</summary>
/// <param name="Index">块下标。</param>
/// <param name="Block">装配结果。</param>
public sealed record BlockEndChunk(int Index, ContentBlock Block) : StreamChunk
{
    /// <inheritdoc />
    public override string Type => "block-end";
}

/// <summary>本次调用的 token 记账。</summary>
/// <param name="Usage">记账。</param>
public sealed record UsageChunk(TokenUsage Usage) : StreamChunk
{
    /// <inheritdoc />
    public override string Type => "usage";
}

/// <summary>终态：本次流为什么结束。</summary>
/// <param name="Reason">结束原因。</param>
/// <param name="ReplayState">成功响应的重放元数据。</param>
public sealed record FinishChunk(FinishReason Reason, ReplayEnvelope? ReplayState = null) : StreamChunk
{
    /// <inheritdoc />
    public override string Type => "finish";
}

/// <summary>发给模型的工具 JSON-schema 描述。</summary>
/// <param name="Name">工具名。</param>
/// <param name="Description">工具描述。</param>
/// <param name="Parameters">参数的 JSON Schema 对象。</param>
/// <param name="DeferLoading">
/// 请求把这个工具定义**延迟**装进模型上下文，与是否有 tool-addition 块记录它无关。
/// 沿用 Anthropic 的 <c>defer_loading</c> 术语。
/// </param>
/// <remarks>
/// 这个类型定义在模型词汇层（而不是工具层），因为它是请求的一部分；
/// 工具层与提示词层都从这里引用它，反向依赖会让模型层依赖工具层。
/// <paramref name="Parameters"/> 用 <see cref="IReadOnlyDictionary{TKey,TValue}"/> 而不是
/// <c>JsonNode</c>：它与本仓的配置容器约定一致（<c>C042</c>），
/// 且不需要为了持有 schema 而引入 JSON 依赖。
/// </remarks>
public sealed record ToolSchema(
    string Name,
    string Description,
    IReadOnlyDictionary<string, object?> Parameters,
    bool DeferLoading = false);

/// <summary>模型在会话中途接受"工具声明变化"的方式。</summary>
/// <remarks>
/// <para>
/// <c>InHistory</c>：模型把后续 developer 消息里的 <c>tool-removal</c> 块也读进去，
/// 于是被移除的工具保留声明、移除动作跟着历史走。
/// </para>
/// <para>
/// <c>AdditionOnly</c>：模型只读 <c>tool-addition</c>（激活一个用
/// <c>deferLoading</c> 声明的工具），于是新增工具跟着缓存历史走，而**移除必须靠
/// 重写声明列表**——因为没有移除通道。
/// </para>
/// <para>
/// 缺省（<see langword="null"/>）表示每条请求都声明当前完整工具列表。
/// </para>
/// </remarks>
public enum ToolUpdate
{
    /// <summary>历史里同时读 <c>tool-addition</c> 与 <c>tool-removal</c>。</summary>
    InHistory,

    /// <summary>历史里只读 <c>tool-addition</c>；移除要重写声明列表。</summary>
    AdditionOnly,
}

/// <summary>自上次声明重置以来记录下来的工具声明与更新身份。</summary>
/// <param name="Tools">这段历史开始时的完整活动声明。</param>
/// <param name="Updates">按顺序排列的 developer 消息更新。</param>
public sealed record ToolHistory(
    IReadOnlyList<ToolSchema> Tools,
    IReadOnlyList<ToolHistoryUpdate> Updates);

/// <summary>一条工具更新记录。</summary>
/// <param name="MessageId">用来在派生请求历史里定位这条更新的身份。</param>
/// <param name="Additions">从该事件引用的请求头里解析出来的新增定义。</param>
public sealed record ToolHistoryUpdate(MessageId MessageId, IReadOnlyList<ToolSchema> Additions);

/// <summary>一条路由对请求图片施加的预算。</summary>
/// <param name="Representation">这条路由按原始字节还是内联 base64 长度记账。</param>
/// <param name="MaxBytes">可接受的已表示图片字节总量；缺省表示不限制字节。</param>
/// <param name="MaxImages">可接受的图片出现次数；缺省表示不限制张数。</param>
/// <param name="ByteQuantum">一次确定性推进要移除的已表示字节数；缺省移除最小值。</param>
/// <param name="CountQuantum">一次确定性推进要移除的出现次数；缺省移除最小值。</param>
/// <remarks>
/// 保留出现次数超出预算时，路由用 <see cref="LlmErrorCodes.ImageOffloadRequired"/>
/// 失败并**点名还要卸载几张**，而不是自己悄悄卸载——卸载是一个持久化决策，
/// 必须由 <c>Dsh.Compaction</c> 那边的卸载插件记录。
/// </remarks>
public sealed record LlmImageRequestBudget(
    ImageRepresentation Representation,
    long? MaxBytes = null,
    long? MaxImages = null,
    long? ByteQuantum = null,
    long? CountQuantum = null);

/// <summary>路由按什么表示法记账图片字节。</summary>
public enum ImageRepresentation
{
    /// <summary>原始文件字节。</summary>
    Raw,

    /// <summary>内联 base64 后的长度。</summary>
    Base64,
}
