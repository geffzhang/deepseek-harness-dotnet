namespace Dsh.Llm;

using Dsh.Ai;

/// <summary>一次模型调用：配置与适配器注册是**一起**解析出来的，之后不能再换。</summary>
/// <remarks>
/// <para>
/// <b>为什么要这个中间物。</b>日志要记下"这次请求用的到底是哪套配置"，
/// dispatch 要保证"真的用了那套配置"。分开解析就会出现
/// "日志记了 A、实际发的是 B"——而它在单测里永远不会出现，
/// 只在热重载（HMR）与设置变更的竞态里出现。
/// </para>
/// <para>
/// <see cref="Stream"/> **同步抛错**（只可能 dispatch 一次、配置必须与准备时一致）。
/// 这与"流内部的失败"是两件事：后者会变成一个终态 finish chunk。
/// 两种失败必须走不同的通道，否则"这条流失败了"和"你根本不该发这条请求"
/// 会被消费方当成同一件事处理。
/// </para>
/// </remarks>
public sealed class PreparedLlmCall
{
    private readonly Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> _stream;

    internal PreparedLlmCall(
        LlmCallConfig config,
        ResolvedRetryPolicy retryPolicy,
        LlmModelContext? context,
        LlmResolvedModelInfo modelInfo,
        LlmCallConfigAdapterDefaults adapterDefaults,
        Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> stream)
    {
        Config = config;
        RetryPolicy = retryPolicy;
        Context = context;
        AdapterDefaults = adapterDefaults;
        InputModalities = modelInfo.InputModalities is null ? null : [.. modelInfo.InputModalities];
        SystemPromptUpdate = modelInfo.SystemPromptUpdate;
        ToolUpdate = modelInfo.ToolUpdate;
        _stream = stream;
    }

    /// <summary>已脱离、已套上适配器默认值的配置。</summary>
    public LlmCallConfig Config { get; }

    /// <summary>与适配器注册一起捕获的不可变重试策略。</summary>
    public ResolvedRetryPolicy RetryPolicy { get; }

    /// <summary>与这次注册绑定解析出来的上下文元数据。</summary>
    public LlmModelContext? Context { get; }

    /// <summary>与适配器 dispatch 同一代捕获的精确输入模态；缺省表示未知。</summary>
    public IReadOnlyList<ModelModality>? InputModalities { get; }

    /// <summary>与适配器 dispatch 同一代捕获的系统提示词更新模式。</summary>
    public SystemPromptUpdate? SystemPromptUpdate { get; }

    /// <summary>与适配器 dispatch 同一代捕获的工具更新模式。</summary>
    public ToolUpdate? ToolUpdate { get; }

    /// <summary>由捕获那代适配器物化、而不是调用方提议的字段。</summary>
    public LlmCallConfigAdapterDefaults AdapterDefaults { get; }

    /// <summary>通过准备阶段捕获的那次注册 dispatch 一次。</summary>
    /// <param name="options">已完整装配、携带了本配置的请求。</param>
    /// <returns>chunk 流，包含 <c>llm/stream</c> waterfall。</returns>
    /// <exception cref="LlmError">
    /// 已经 dispatch 过（<see cref="LlmServiceErrorCodes.InvalidPreparedCall"/>），
    /// 或请求的调用配置与 <see cref="Config"/> 不一致。
    /// </exception>
    public IAsyncEnumerable<StreamChunk> Stream(GenerateOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return _stream(options);
    }
}
