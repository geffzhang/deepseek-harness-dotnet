namespace Dsh.Ai;

/// <summary>一条路由能接受的输入模态（上游 <c>ModelModalityMap</c>）。</summary>
/// <remarks>
/// <para>
/// 上游是字符串联合 <c>'text' | 'image'</c>，本仓写成枚举 + 显式 wire 映射（<c>C072</c> 的同一口径）。
/// 理由不是洁癖：这个值决定 <b>图片是否被降级成文本</b>，而"拼错一个字符串导致
/// 图片悄悄变成占位文本"在运行时不报错、只在账单和回复质量上显形。
/// </para>
/// <para>
/// <b>它记录的是"能接受"，不是"能产出"。</b> 当前生产适配器全部声明纯文本输出，
/// 所以只有用户消息会带图片；助手侧带图片是前向兼容。
/// </para>
/// </remarks>
public enum ModelModality
{
    /// <summary>纯文本输入。</summary>
    Text,

    /// <summary>图片输入（可带文本）。</summary>
    Image,
}

/// <summary>模态的 wire 词汇与判定工具。</summary>
public static class ModelModalities
{
    /// <summary>枚举值的 wire 拼写。</summary>
    /// <param name="modality">模态。</param>
    /// <returns><c>text</c> 或 <c>image</c>。</returns>
    public static string ToWire(this ModelModality modality) => modality switch
    {
        ModelModality.Text => "text",
        ModelModality.Image => "image",
        _ => throw new ArgumentOutOfRangeException(nameof(modality), modality, "unknown model modality"),
    };

    /// <summary>解析 wire 拼写。</summary>
    /// <param name="wire">待解析字符串。</param>
    /// <param name="modality">解析结果。</param>
    /// <returns>是否认得这个拼写。</returns>
    public static bool TryParse(string? wire, out ModelModality modality)
    {
        switch (wire)
        {
            case "text":
                modality = ModelModality.Text;
                return true;
            case "image":
                modality = ModelModality.Image;
                return true;
            default:
                modality = default;
                return false;
        }
    }

    /// <summary>判断一份模态声明里是否含某一项。</summary>
    /// <param name="modalities">声明；<see langword="null"/> 表示未知。</param>
    /// <param name="modality">要找的模态。</param>
    /// <returns>是否明确声明了它。</returns>
    /// <remarks>
    /// <b>"未知"与"明确不含"是两件事</b>，这个函数只回答后者。
    /// <see langword="null"/> 恒返回 <see langword="false"/>——调用方必须自己区分
    /// "声明里没有 image"与"根本没有声明"，因为后者不该触发降级。
    /// </remarks>
    public static bool Contains(IReadOnlyList<ModelModality>? modalities, ModelModality modality)
    {
        if (modalities is null)
        {
            return false;
        }

        for (var i = 0; i < modalities.Count; i++)
        {
            if (modalities[i] == modality)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>一条已注册 provider 路由的展示元数据。</summary>
/// <param name="Id">路由键，即 <see cref="GenerateOptions.Provider"/> 的取值。</param>
/// <param name="Name">人类可读的 provider 名。</param>
public sealed record LlmProviderInfo(string Id, string Name);

/// <summary>适配器目录里的一个模型（成员资格是建议性的，不参与请求校验）。</summary>
/// <remarks>
/// <para>
/// <b>为什么 <see cref="InputModalities"/> 的三态必须保留：</b>
/// <see langword="null"/> 是"未知"，空列表是"明确什么都不接受"。
/// 上游在 <c>normalizeModelInfo</c> 的注释里点名了这件事——"explicit modality omission is
/// negative capability downstream preflights act on (image admission)"，
/// 也就是下游会拿"明确不含 image"去拒绝带图请求。
/// 用非空列表 + 缺省值抹平这两态，会让"未知"被当"不含"，于是所有没声明模态的模型
/// 都开始悄悄丢弃图片。
/// </para>
/// </remarks>
public record LlmModelInfo
{
    /// <summary>拥有这条目录项的路由键。</summary>
    public required string Provider { get; init; }

    /// <summary>模型 id，即 <see cref="GenerateOptions.Model"/> 的取值。</summary>
    public required string Id { get; init; }

    /// <summary>人类可读的模型名。</summary>
    public required string Name { get; init; }

    /// <summary>可选的、面向用户的区分说明。</summary>
    public string? Description { get; init; }

    /// <summary>能接受的输入模态；<see langword="null"/> 表示未知。</summary>
    public IReadOnlyList<ModelModality>? InputModalities { get; init; }
}

/// <summary>一条精确 provider/model 路由的上下文容量。</summary>
/// <param name="ContextWindow">请求与回复合计的最大 token 数。</param>
public sealed record LlmModelContext(int ContextWindow);

/// <summary>适配器声明的一档推理强度。</summary>
/// <param name="Id">取值本身（不透明、稳定）。</param>
/// <param name="Name">人类可读的名字。</param>
/// <param name="Description">可选的区分说明。</param>
public sealed record LlmReasoningEffortInfo(
    ReasoningEffortId Id,
    string Name,
    string? Description = null);

/// <summary>一条精确路由可选的全部推理强度。</summary>
/// <param name="Efforts">从最低到最高，按"可选强度"排序，不代表 token 消耗或延迟。</param>
/// <param name="DefaultEffort">调用方不指定时物化进请求的默认档；缺省表示沿用 provider 自己的默认。</param>
public sealed record LlmModelReasoningInfo(
    IReadOnlyList<LlmReasoningEffortInfo> Efforts,
    ReasoningEffortId? DefaultEffort = null);

/// <summary>模型如何对待会话中途变化的系统提示词。</summary>
/// <remarks>
/// 上游是只有一个成员 <c>'in-history'</c> 的字符串联合。本仓写成单成员枚举：
/// 取值集合在类型上就闭合，于是"适配器返回了非法取值"这条校验路径消失（见 <c>C074</c>）。
/// </remarks>
public enum SystemPromptUpdate
{
    /// <summary>
    /// 模型把 <see cref="GenerateOptions.Messages"/> 里**任意位置**的最新 <c>system</c> 消息
    /// 当成完整的有效系统提示词，于是变更后的提示词可以跟在缓存历史之后，而不必重写第 0 条消息。
    /// </summary>
    InHistory,
}

/// <summary>系统提示词更新模式的 wire 词汇。</summary>
public static class SystemPromptUpdates
{
    /// <summary>枚举值的 wire 拼写。</summary>
    /// <param name="update">模式。</param>
    /// <returns><c>in-history</c>。</returns>
    public static string ToWire(this SystemPromptUpdate update) => update switch
    {
        SystemPromptUpdate.InHistory => "in-history",
        _ => throw new ArgumentOutOfRangeException(nameof(update), update, "unknown system prompt update mode"),
    };
}

/// <summary>一条精确路由由它自己的适配器解析出来的完整元数据。</summary>
/// <remarks>
/// 上游 <c>LlmResolvedModelInfo extends LlmModelInfo</c>；本仓用记录继承表达同一层关系，
/// 于是"目录项"与"精确解析结果"之间可以用 <c>is LlmModelInfo</c> 相互替代，
/// 而 <c>with</c> 在两个方向上都能用。
/// </remarks>
public sealed record LlmResolvedModelInfo : LlmModelInfo
{
    /// <summary>provider 自有的上下文容量（已知时）。</summary>
    public LlmModelContext? Context { get; init; }

    /// <summary>调用方不给 <see cref="GenerateOptions.MaxTokens"/> 时物化进请求的输出上限。</summary>
    public int? DefaultMaxTokens { get; init; }

    /// <summary>适配器声明的可选推理强度（暴露时）。</summary>
    public LlmModelReasoningInfo? Reasoning { get; init; }

    /// <summary>声明过的中途系统提示词处理方式；缺省表示只读最前面那条 system 消息。</summary>
    public SystemPromptUpdate? SystemPromptUpdate { get; init; }

    /// <summary>声明过的中途工具声明处理方式；缺省表示每条请求都声明完整工具列表。</summary>
    public ToolUpdate? ToolUpdate { get; init; }
}
