namespace Dsh.Tools;

/// <summary>
/// 反馈条目的规范化与命令校验（上游 <c>feedback/command-feedback</c> 里
/// <c>recordFeedback</c> 与 <c>executeFeedbackCommand</c> 的纯逻辑部分）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 「省略字段」与「存空值」不是同一件事。</b> 上游用条件展开
/// <c>...(text.length === 0 ? {} : { text })</c>——空文本**不放这个键**，
/// 而不是放一个 <c>""</c>。差别在下游可观测：读的人能区分"用户没写文字"
/// 与"用户写了一段被 trim 掉的东西"，而后者其实不该发生（trim 就是为了让它不占位）。
/// </para>
/// <para>
/// <b>⚠️ 文字与分类都没有，也仍然记录。</b> 上游注释写明 "an entry with neither text
/// nor category is still recorded"。这不是疏漏——产品界面可能只让用户点一个"不满意"，
/// 那条空条目本身就是反馈信号。所以**不要**在这里加"至少要有一样"的校验。
/// </para>
/// <para>
/// <b>⚠️ 命令路径的空白拒绝与记录路径的空白容忍是两个不同的判断。</b>
/// 命令里 <c>rawInput.trim().length === 0</c> ⇒ 报 usage 错误、**一条事件都不留**；
/// 而直接调 <see cref="Normalize"/> 时空文本是可以记录的（只是不放 text 键）。
/// 前者是"用户打错了命令"，后者是"产品面只点了分类"。把两者合并会让空命令变成一条空反馈。
/// </para>
/// </remarks>
public static class FeedbackRecordShape
{
    /// <summary>反馈分类的固定顺序（上游 <c>FEEDBACK_CATEGORIES</c>，逐条照抄）。</summary>
    /// <remarks>
    /// <b>顺序是这份清单的一部分</b>：产品界面按这个顺序呈现，改顺序会改变用户看到的选项排列。
    /// 所以它是数组而不是集合。
    /// </remarks>
    public static IReadOnlyList<string> Categories { get; } =
    [
        "task-result",
        "instruction-following",
        "product-interaction",
        "service-stability",
        "resource-cost",
        "security-privacy-permission",
        "other",
    ];

    /// <summary>命令用法提示（上游 <c>USAGE</c>）。</summary>
    public const string Usage = "Usage: /feedback <text>";

    /// <summary>
    /// 规范化一条反馈条目。
    /// </summary>
    /// <param name="text">用户写的文字；可缺席。</param>
    /// <param name="category">分类；可缺席。</param>
    /// <returns>要写进事件的字段（缺席的键**不在**这里出现）。</returns>
    /// <remarks>
    /// <b>⚠️ 返回的字典里"键不在"与"值是空串"是两件事。</b> 调用方必须按
    /// "有没有这个键"决定要不要写字段——这正是本类存在的理由。
    /// </remarks>
    public static IReadOnlyDictionary<string, string> Normalize(string? text, string? category)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        var payload = new Dictionary<string, string>(StringComparer.Ordinal);

        // 空文本不放这个键（而不是放 ""）。
        if (trimmed.Length > 0) payload["text"] = trimmed;

        // 分类缺席不放这个键。注意：**空的分类字符串**也按缺席处理——
        // 它既不在固定清单里、也不该占位。
        if (!string.IsNullOrEmpty(category)) payload["category"] = category;

        return payload;
    }

    /// <summary>
    /// 校验一条命令输入是否可以记录。
    /// </summary>
    /// <param name="rawInput">命令收到的原始输入。</param>
    /// <returns>可记录时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 只判"trim 之后是否为空"。</b> 不做更严的形状检查（长度上限、字符集）——
    /// 上游也没有。反馈的价值在于"用户愿意说"，用规则把他挡回去是本末倒置。
    /// </remarks>
    public static bool IsRecordableCommandInput(string? rawInput) =>
        rawInput is not null && rawInput.Trim().Length > 0;

    /// <summary>
    /// 命令路径的完整判定：不能记录时给出 usage 错误文本。
    /// </summary>
    /// <param name="rawInput">命令收到的原始输入。</param>
    /// <returns>可记录时为 <see langword="null"/>；否则是 usage 错误文本。</returns>
    /// <remarks>
    /// <b>⚠️ 不可记录时必须**一条事件都不留**。</b> 上游把校验放在 append 之前，
    /// 所以返回错误时日志里没有 <c>feedback/record</c>——判据专门钉这一点
    /// （"records nothing when dispatch..."）。
    /// </remarks>
    public static string? RefusalFor(string? rawInput) =>
        IsRecordableCommandInput(rawInput) ? null : $"Feedback text is required. {Usage}";
}
