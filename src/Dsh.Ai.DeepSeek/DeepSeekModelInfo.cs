namespace Dsh.Ai.DeepSeek;

/// <summary>把一条 catalog 项转成展示元数据（上游 <c>catalogModelInfo</c>）。</summary>
public static class DeepSeekModelInfo
{
    /// <summary>目录里一档推理强度的完整描述。</summary>
    /// <remarks>
    /// <b>描述文本照抄上游，包括措辞。</b> 它们会出现在用户可见的选择器里，
    /// 而"要不要说 Use for simple tasks"这种句子没法从 <c>off</c> 这个取值推出来。
    /// </remarks>
    private static readonly LlmReasoningEffortInfo[] AllEfforts =
    [
        new(new ReasoningEffortId(DeepSeekReasoningEfforts.Off), "Off", "Use for simple tasks that do not need reasoning."),
        new(new ReasoningEffortId(DeepSeekReasoningEfforts.Low), "Low", "Prefer for routine or latency-sensitive tasks."),
        new(new ReasoningEffortId(DeepSeekReasoningEfforts.High), "High", "The default balance for most tasks."),
        new(new ReasoningEffortId(DeepSeekReasoningEfforts.Max), "Max", "Reserve for the hardest quality-first tasks."),
    ];

    private static readonly LlmReasoningEffortInfo[] OffOnlyEfforts =
    [
        AllEfforts[0],
    ];

    /// <summary>公布一条目录项。</summary>
    /// <param name="provider">注册的 provider 路由。</param>
    /// <param name="model">建议性目录项。</param>
    /// <returns>选择器元数据。</returns>
    public static LlmModelInfo CatalogModelInfo(string provider, DeepSeekCatalogModel model)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(model);
        return new LlmModelInfo
        {
            Provider = provider,
            Id = model.Id,
            Name = model.Name ?? model.Id,
            Description = model.Description,
            InputModalities = model.InputModalities ?? [ModelModality.Text],
        };
    }

    /// <summary>按一代配置解析模型能力。</summary>
    /// <param name="connection">已验证的连接事实。</param>
    /// <param name="provider">注册的 provider 路由。</param>
    /// <param name="model">请求的 wire 模型 id。</param>
    /// <returns>本次操作的有效模型元数据。</returns>
    /// <remarks>
    /// <para>
    /// <b>没在目录里的端点被安全地当成纯文本。</b> 声明一个未经验证的图片能力，
    /// 会让宿主把图片输入**持久化**下来，而端点可能在之后每一轮都拒它。
    /// 这条判断的代价是"用自定义模型名 + 图片"这一种组合会退化成文本，
    /// 收益是"不会把一份永远发不出去的历史写进日志"。
    /// </para>
    /// <para>
    /// <b>缺省思考档的推导顺序与 <see cref="DeepSeekSerializer"/> 里的一致：</b>
    /// <c>off</c> → <c>off</c>，<c>low</c> → <c>low</c>，<c>max</c> → <c>max</c>，
    /// 其余（含没写）→ <c>high</c>。两处必须一致，否则选择器显示的默认档
    /// 与实际发出去的档会不同，而没有任何一层会报错。
    /// </para>
    /// </remarks>
    public static LlmResolvedModelInfo ModelInfo(
        DeepSeekConnectionOptions connection,
        string provider,
        string model)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(model);

        DeepSeekCatalogModel? configured = null;
        for (var index = 0; index < connection.Models.Count; index++)
        {
            if (string.Equals(connection.Models[index].Id, model, StringComparison.Ordinal))
            {
                configured = connection.Models[index];
                break;
            }
        }

        var contextWindow = configured?.ContextWindow ?? connection.DefaultContextWindow;
        var baseInfo = configured is null
            ? new LlmModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                InputModalities = [ModelModality.Text],
            }
            : CatalogModelInfo(provider, configured);

        return new LlmResolvedModelInfo
        {
            Provider = baseInfo.Provider,
            Id = baseInfo.Id,
            Name = baseInfo.Name,
            Description = baseInfo.Description,
            InputModalities = baseInfo.InputModalities,
            Context = new LlmModelContext(contextWindow),
            DefaultMaxTokens = configured?.MaxTokens ?? connection.MaxTokens,
            SystemPromptUpdate = configured?.SystemPromptUpdate,
            ToolUpdate = configured?.ToolUpdate,
            Reasoning = connection.Defaults.Thinking == DeepSeekThinkingMode.Disabled
                ? new LlmModelReasoningInfo(OffOnlyEfforts, new ReasoningEffortId(DeepSeekReasoningEfforts.Off))
                : new LlmModelReasoningInfo(AllEfforts, DefaultEffort(connection.Defaults.ReasoningEffort)),
        };
    }

    private static ReasoningEffortId DefaultEffort(ReasoningEffortId? configured)
    {
        var value = configured?.Value;
        return value is DeepSeekReasoningEfforts.Off or DeepSeekReasoningEfforts.Low or DeepSeekReasoningEfforts.Max
            ? new ReasoningEffortId(value)
            : new ReasoningEffortId(DeepSeekReasoningEfforts.High);
    }
}
