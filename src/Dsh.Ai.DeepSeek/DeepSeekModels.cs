namespace Dsh.Ai.DeepSeek;

/// <summary>官方模型的建议性目录（上游 <c>models.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>两个条目，形状是契约的一部分：</b> 只有 <c>deepseek-flash</c> 声明
/// <c>in-history</c> 系统提示词更新与 <c>addition-only</c> 工具更新——
/// 也就是说它读会话中途的 system 消息、只读 <c>tool_addition</c> 不读移除。
/// 这两条声明决定的不是"能不能跑"，而是**历史怎么被重写**：
/// 缺了 <see cref="SystemPromptUpdate.InHistory"/>，每次改系统提示词都要重写第 0 条消息，
/// 整段缓存的 prompt 前缀作废，账单和延迟都变。
/// </para>
/// <para>
/// <b><c>deepseek-v4-pro</c> 刻意没有声明 <see cref="DeepSeekCatalogModel.InputModalities"/></b>：
/// 上游那一项是缺省的，等价于纯文本。本仓写成"也省略"而不是写一个显式的
/// <c>[Text]</c>，因为两者在 <see cref="LlmModelInfo.InputModalities"/> 的三态里不是一回事
/// （缺省是"未知"，空列表是"明确什么都不接受"），而这个区别下游真的会读。
/// </para>
/// </remarks>
public static class DeepSeekModels
{
    /// <summary>部署可以整份替换的缺省目录。</summary>
    public static IReadOnlyList<DeepSeekCatalogModel> Default { get; } =
    [
        new()
        {
            Id = "deepseek-flash",
            Name = "DeepSeek-V4.1-Flash",
            ContextWindow = DeepSeekDefaults.ContextWindow,
            InputModalities = [ModelModality.Text, ModelModality.Image],
            SystemPromptUpdate = Dsh.Ai.SystemPromptUpdate.InHistory,
            ToolUpdate = Dsh.Ai.ToolUpdate.AdditionOnly,
        },
        new()
        {
            Id = "deepseek-v4-pro",
            Name = "DeepSeek-V4-Pro",
            Description = "Stronger agentic coding, knowledge, and difficult reasoning; "
                + "suited to complex or quality-critical tasks at higher cost.",
            ContextWindow = DeepSeekDefaults.ContextWindow,
        },
    ];
}
