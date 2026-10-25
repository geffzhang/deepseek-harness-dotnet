namespace Dsh.Ai;

/// <summary>一次辅助模型调用的 provider 中立分类。</summary>
/// <remarks>
/// 适配器可以把它映射成模型看不见的传输元数据。普通对话请求不设它。
/// 写成枚举而不是字符串联合，理由与 <see cref="ModelModality"/> 相同。
/// </remarks>
public enum RequestPurpose
{
    /// <summary>上下文压缩。</summary>
    Compaction,

    /// <summary>会话标题生成。</summary>
    SessionTitle,
}

/// <summary>辅助调用分类的 wire 词汇。</summary>
public static class RequestPurposes
{
    /// <summary>枚举值的 wire 拼写。</summary>
    /// <param name="purpose">分类。</param>
    /// <returns><c>compaction</c> 或 <c>session-title</c>。</returns>
    public static string ToWire(this RequestPurpose purpose) => purpose switch
    {
        RequestPurpose.Compaction => "compaction",
        RequestPurpose.SessionTitle => "session-title",
        _ => throw new ArgumentOutOfRangeException(nameof(purpose), purpose, "unknown request purpose"),
    };
}

/// <summary>一次完整装配好的模型请求。</summary>
/// <remarks>
/// <para>
/// <b>这是 <c>llm/stream</c> waterfall 与适配器的唯一入参形状</b>，
/// 所以"哪些字段属于请求"这件事只在这里定义一次。
/// </para>
/// <para>
/// <b>与上游的一处结构性差异（<c>C075</c>）：上游用 <c>deepFreeze</c> 在运行时冻结
/// 由 agent loop 装配出来的请求，靠"改了会抛 TypeError"来阻止监听器重写它。
/// 本仓是记录 + <see langword="init"/>，重写本身就不可能；但嵌套集合是
/// <see cref="IReadOnlyList{T}"/> 接口——调用方塞一个可变的 <see cref="List{T}"/>
/// 进来再改它，本仓检测不到。这条约束因此从"运行时强制"降级为"契约"，
/// 由 B3 的 loop 用不可变集合来兑现，而不是靠这一层兜。
/// </para>
/// <para>
/// <b><see cref="Signal"/> 为什么是 <see cref="CancellationToken"/> 而不是可空：</b>
/// 上游的 <c>signal?: AbortSignal</c> 里"未提供"与"提供了但永不取消"在行为上
/// 完全一致，而 .NET 的默认令牌就是"永不取消"，所以两种状态合成一种，
/// 判据从 <c>signal?.aborted</c> 变成 <see cref="CancellationToken.IsCancellationRequested"/>。
/// </para>
/// </remarks>
public sealed record GenerateOptions
{
    /// <summary>已注册的 provider 路由，决定用哪个适配器实例。</summary>
    public required string Provider { get; init; }

    /// <summary>模型 id。</summary>
    public required string Model { get; init; }

    /// <summary>为这条精确模型选定的推理强度（适配器自有取值）。</summary>
    public ReasoningEffortId? ReasoningEffort { get; init; }

    /// <summary>
    /// 按顺序排列的会话消息，就是 provider 看到的那一份。
    /// loop 装配出来的请求传入派生历史（最前面那条 <c>system</c> 消息承载系统提示词）；
    /// 手搓的一次性调用可以带上没有身份的 <see cref="RequestUserInput"/>。
    /// </summary>
    public required IReadOnlyList<IRequestMessage> Messages { get; init; }

    /// <summary>
    /// 一次性调用方给的系统提示词文本；适配器把它映射到 provider 的 system 槽位，
    /// 位置在 <see cref="Messages"/> 之前。loop 装配出来的请求不设它。
    /// </summary>
    public string? System { get; init; }

    /// <summary>工具 schema；适配器映射到 provider 的 <c>tools</c> 字段。</summary>
    public IReadOnlyList<ToolSchema>? Tools { get; init; }

    /// <summary>会话级折叠后的工具历史，用于路由投影；缺省表示直接发完整声明、不带工具更新。</summary>
    public ToolHistory? ToolHistory { get; init; }

    /// <summary>采样温度。</summary>
    public double? Temperature { get; init; }

    /// <summary>输出 token 上限。</summary>
    public int? MaxTokens { get; init; }

    /// <summary>
    /// 停止序列：模型一产出其中任意一个字符串就停（适配器映射到 provider 的 stop 字段）。
    /// 停止串本身不进输出。
    /// </summary>
    public IReadOnlyList<string>? Stop { get; init; }

    /// <summary>调用方取消。适配器必须尊重它。</summary>
    public CancellationToken Signal { get; init; }

    /// <summary>
    /// loop 为请求路由盖上的会话身份。重放用它分离游标；适配器可以映射成模型看不见的传输元数据。
    /// </summary>
    /// <remarks>
    /// 上游是 <c>Branded&lt;'SessionId'&gt;</c>。本仓此刻用裸字符串：
    /// 会话包尚未移植，此刻引入一个只有本字段使用的名义类型，
    /// 会在 B2/B3 的会话层落地时立刻需要第二次改名。登记见 <c>C076</c>。
    /// </remarks>
    public string? SessionId { get; init; }

    /// <summary>辅助调用的分类；普通对话请求不设。</summary>
    public RequestPurpose? Purpose { get; init; }

    /// <summary>抽出这条请求里的调用配置四要素。</summary>
    /// <returns>独立配置值。</returns>
    public LlmCallConfig ToCallConfig() => new()
    {
        Provider = Provider,
        Model = Model,
        ReasoningEffort = ReasoningEffort,
        Temperature = Temperature,
        MaxTokens = MaxTokens,
        Stop = Stop,
    };

    /// <summary>用一份已解析的调用配置覆盖本请求的同名字段。</summary>
    /// <param name="config">已解析配置（provider/model 必须与之一致）。</param>
    /// <returns>覆盖后的请求；这是一次记录复制，不是就地改写。</returns>
    /// <remarks>
    /// 对应上游的 <c>{ ...options, ...resolvedConfig }</c>：后者的字段集合恰好就是这几项，
    /// 所以展开等价于逐项覆盖。别的字段（messages/tools/history/signal…）原样带过去。
    /// </remarks>
    public GenerateOptions WithConfig(LlmCallConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return this with
        {
            Provider = config.Provider,
            Model = config.Model,
            ReasoningEffort = config.ReasoningEffort,
            Temperature = config.Temperature,
            MaxTokens = config.MaxTokens,
            Stop = config.Stop,
        };
    }
}
