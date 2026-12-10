namespace Dsh.Infra;

/// <summary>Tag 的八种 palette；outline 是只读默认态。</summary>
public enum TagTone
{
    Outline,
    Solid,
    Neutral,
    Quiet,
    Success,
    Info,
    Warning,
    Danger,
}

/// <summary>Tag 在给定 tone/className 下的结构投影。</summary>
public sealed record TagView(
    TagTone Tone,
    string DataTone,
    bool CustomClass,
    bool Interactive,
    string ElementType);

/// <summary>
/// Tag 的纯规则：默认/显式 tone、data-tone 字符串、span 只读元素与 className 真值。
/// 不含 React、clsx、CSS 模块与 children 渲染。
/// </summary>
public static class TagRules
{
    /// <summary>上游 tone 省略时用 outline。</summary>
    public const TagTone DefaultTone = TagTone.Outline;

    /// <summary>Tag 没有 onClick/active，selectable 的胶囊另由 Pill 承担。</summary>
    public const bool Interactive = false;

    /// <summary>上游渲染 span，而不是 button。</summary>
    public const string ElementType = "span";

    /// <summary>tone 省略时回落到 outline，显式值原样保留。</summary>
    public static TagTone Tone(TagTone? tone) => tone ?? DefaultTone;

    /// <summary>data-tone 写上游的小写 palette 名。</summary>
    public static string DataTone(TagTone tone) => tone switch
    {
        TagTone.Outline => "outline",
        TagTone.Solid => "solid",
        TagTone.Neutral => "neutral",
        TagTone.Quiet => "quiet",
        TagTone.Success => "success",
        TagTone.Info => "info",
        TagTone.Warning => "warning",
        TagTone.Danger => "danger",
        _ => throw new ArgumentOutOfRangeException(nameof(tone)),
    };

    /// <summary>clsx 忽略 null/空串，但空格串会进入 class 列表。</summary>
    public static bool UseCustomClass(string? className) => !string.IsNullOrEmpty(className);

    /// <summary>把上游 props 投影成可判据视图；className 不改变 tone。</summary>
    public static TagView Project(TagTone? tone = null, string? className = null)
    {
        var effective = Tone(tone);
        return new TagView(
            effective,
            DataTone(effective),
            UseCustomClass(className),
            Interactive,
            ElementType);
    }
}
