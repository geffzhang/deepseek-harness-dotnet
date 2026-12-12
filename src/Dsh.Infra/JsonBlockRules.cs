namespace Dsh.Infra;

/// <summary>
/// 上游 <c>JSON.stringify</c> 返回 undefined 或抛错时，调用方显式给出的 <c>String(payload)</c> 文本。
/// 用来表示循环引用等无法在纯规则层遍历的 JS 值；文本逐字保留。
/// </summary>
/// <param name="Text"><c>String(payload)</c> 的结果。</param>
public sealed record JsonBlockStringFallback(string Text);

/// <summary>
/// JsonBlock 一次渲染的可观察投影；不含 React state、DOM 与 CSS 实现。
/// </summary>
/// <param name="Label">逐字保留的按钮标签。</param>
/// <param name="Open">当前是否展开。</param>
/// <param name="RootClassName">根节点的 CSS module token。</param>
/// <param name="ToggleClassName">切换按钮的 CSS module token。</param>
/// <param name="BodyClassName">展开时正文的 CSS module token；折叠时为 null。</param>
/// <param name="ToggleTag">切换按钮的元素名。</param>
/// <param name="ToggleType">切换按钮的 type 属性。</param>
/// <param name="ToggleText">按钮可见文案：箭头与标签。</param>
/// <param name="HasBody">展开时才有正文预元素。</param>
/// <param name="Body">正文文本；折叠时为空串。</param>
/// <param name="FullLength">序列化后未截断的长度；折叠时为 0。</param>
/// <param name="Truncated">正文是否因字符上限被截断。</param>
public sealed record JsonBlockProjection(
    string Label,
    bool Open,
    string RootClassName,
    string ToggleClassName,
    string? BodyClassName,
    string ToggleTag,
    string ToggleType,
    string ToggleText,
    bool HasBody,
    string Body,
    int FullLength,
    bool Truncated);

/// <summary>
/// JsonBlock 的纯规则：初始展开态、切换文案、两空格序列化、String() 回退与 20000 字符上限。
/// JSON 值语义复用 <see cref="JsonTreeRules"/>，不重实现序列化和 CSS。
/// </summary>
public static class JsonBlockRules
{
    /// <summary>上游 MAX_CHARS。</summary>
    public const int MaxChars = 20_000;

    /// <summary>根节点 CSS module token。</summary>
    public const string RootClass = "root";

    /// <summary>切换按钮 CSS module token。</summary>
    public const string ToggleClass = "toggle";

    /// <summary>正文 CSS module token。</summary>
    public const string BodyClass = "body";

    /// <summary>切换按钮元素名。</summary>
    public const string ButtonTag = "button";

    /// <summary>切换按钮 type 属性。</summary>
    public const string ButtonType = "button";

    /// <summary>展开态箭头。</summary>
    public const string OpenGlyph = "▾";

    /// <summary>折叠态箭头。</summary>
    public const string ClosedGlyph = "▸";

    /// <summary>挂载时取 defaultOpen，默认折叠。</summary>
    public static bool InitialOpen(bool defaultOpen = false) => defaultOpen;

    /// <summary>点击切换只取反，不做其它状态迁移。</summary>
    public static bool NextOpen(bool open) => !open;

    /// <summary>按钮文案是箭头、一个空格与逐字标签。</summary>
    public static string ToggleText(string label, bool open) =>
        (open ? OpenGlyph : ClosedGlyph) + " " + label;

    /// <summary>
    /// 复刻 <c>JSON.stringify(payload, null, 2) ?? String(payload)</c>：
    /// undefined/symbol 走 String()，序列化异常由调用方用 <see cref="JsonBlockStringFallback"/> 给出 String() 结果。
    /// </summary>
    public static string Stringify(object? payload) => payload switch
    {
        JsonBlockStringFallback fallback => fallback.Text,
        JsonSpecialValue { Kind: JsonSpecialKind.Undefined } => "undefined",
        JsonSpecialValue { Kind: JsonSpecialKind.Symbol, Text: { } description } =>
            "Symbol(" + description + ")",
        JsonSpecialValue { Kind: JsonSpecialKind.Symbol } => "Symbol()",
        _ => JsonTreeRules.CopyText([], payload, JsonCopyMode.PrettyJson),
    };

    /// <summary>
    /// 超过上限时保留前 MAX_CHARS 个字符，追加一个换行与 footer；
    /// footer 收到的是序列化后未截断的完整长度。
    /// </summary>
    public static (string Text, int FullLength, bool Truncated) Truncate(
        string serialized,
        Func<int, string> truncatedLabel)
    {
        ArgumentNullException.ThrowIfNull(serialized);
        ArgumentNullException.ThrowIfNull(truncatedLabel);
        if (serialized.Length <= MaxChars) return (serialized, serialized.Length, false);

        return (
            serialized[..MaxChars] + "\n" + truncatedLabel(serialized.Length),
            serialized.Length,
            true);
    }

    /// <summary>把当前展开态与 payload 投成结构化的渲染决策。</summary>
    public static JsonBlockProjection Project(
        string label,
        object? payload,
        Func<int, string> truncatedLabel,
        bool open = false)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(truncatedLabel);
        if (!open)
        {
            return new JsonBlockProjection(
                label,
                false,
                RootClass,
                ToggleClass,
                null,
                ButtonTag,
                ButtonType,
                ToggleText(label, false),
                false,
                string.Empty,
                0,
                false);
        }

        var truncated = Truncate(Stringify(payload), truncatedLabel);
        return new JsonBlockProjection(
            label,
            true,
            RootClass,
            ToggleClass,
            BodyClass,
            ButtonTag,
            ButtonType,
            ToggleText(label, true),
            true,
            truncated.Text,
            truncated.FullLength,
            truncated.Truncated);
    }
}
