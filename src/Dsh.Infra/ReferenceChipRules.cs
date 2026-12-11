namespace Dsh.Infra;

/// <summary>已解析的引用外观；与匹配语法无关。</summary>
public enum ReferenceAppearance
{
    Session,
    File,
    Folder,
    Skill,
    Command,
}

/// <summary>内联引用图标的三个域。</summary>
public enum ReferenceIconKind
{
    Session,
    File,
    Folder,
}

/// <summary>用户正文里不做任何标记识别的纯文本段。</summary>
/// <param name="ClassName">plain-run 的 CSS module token。</param>
/// <param name="Text">调用方给的原文，逐字保留。</param>
public sealed record PlainRunProjection(string ClassName, string Text);

/// <summary>引用标签的可观察投影；不含 SVG path、React、DOM 与 CSS 规则。</summary>
/// <param name="Appearance">解析后的外观。</param>
/// <param name="DataRefChip">落进 data-ref-chip 的字面量。</param>
/// <param name="Icon">非 slash 外观才有的图标域。</param>
/// <param name="IconClassName">图标 class token；slash 外观为 null。</param>
/// <param name="IconSize">图标边长；上游固定 16px。</param>
/// <param name="Label">逐字保留的可见文案。</param>
/// <param name="Title">逐字保留的 title。</param>
/// <param name="ClassTokens">chip 的 class token 序列；空串不进入。</param>
/// <param name="IsButton">给了激活动作才是 button，否则是 span。</param>
public sealed record ReferenceChipProjection(
    ReferenceAppearance Appearance,
    string DataRefChip,
    ReferenceIconKind? Icon,
    string? IconClassName,
    int IconSize,
    string Label,
    string Title,
    IReadOnlyList<string> ClassTokens,
    bool IsButton);

/// <summary>
/// 上游 user-text.tsx 的可观察选择规则：纯文本段、引用 chip 的图标/外观/class，
/// 以及「文本选择与重复点击不激活」的点击门。不实现 React 事件或 CSS。
/// </summary>
public static class ReferenceChipRules
{
    public const string PlainRunClass = "plainRun";
    public const string ChipClass = "refChip";
    public const string SlashChipClass = "slashChip";
    public const string IconClass = "refIcon";
    public const string FileMentionClass = "fileMention";
    public const int IconSize = 16;

    /// <summary>纯文本段：原文逐字保留，不识别 Markdown 或引用。</summary>
    public static PlainRunProjection PlainRun(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new PlainRunProjection(PlainRunClass, text);
    }

    /// <summary>引用 chip 的渲染决策。</summary>
    /// <param name="appearance">解析后的外观。</param>
    /// <param name="label">可见文案。</param>
    /// <param name="title">title 文案。</param>
    /// <param name="activatable">是否提供了激活动作。</param>
    public static ReferenceChipProjection Project(
        ReferenceAppearance appearance,
        string label,
        string title,
        bool activatable)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(title);

        var slash = appearance is ReferenceAppearance.Skill or ReferenceAppearance.Command;
        var tokens = new List<string>(3) { ChipClass };
        if (slash) tokens.Add(SlashChipClass);
        if (activatable) tokens.Add(FileMentionClass);

        return new ReferenceChipProjection(
            appearance,
            appearance switch
            {
                ReferenceAppearance.Session => "session",
                ReferenceAppearance.File => "file",
                ReferenceAppearance.Folder => "folder",
                ReferenceAppearance.Skill => "skill",
                ReferenceAppearance.Command => "command",
                _ => throw new ArgumentOutOfRangeException(nameof(appearance), appearance, "unsupported reference appearance"),
            },
            slash ? null : appearance switch
            {
                ReferenceAppearance.Session => ReferenceIconKind.Session,
                ReferenceAppearance.File => ReferenceIconKind.File,
                ReferenceAppearance.Folder => ReferenceIconKind.Folder,
                _ => throw new ArgumentOutOfRangeException(nameof(appearance), appearance, "slash appearance has no reference icon"),
            },
            slash ? null : IconClass,
            IconSize,
            label,
            title,
            tokens,
            activatable);
    }

    /// <summary>
    /// 单击或键盘激活；detail &gt; 1 是重复点击，detail ≠ 0 且选区未收起是文本选择。
    /// </summary>
    /// <param name="detail">上游 PointerEvent.detail。</param>
    /// <param name="selectionCollapsed">选区是否收起；null 表示没有选区。</param>
    public static bool CanActivate(int detail, bool? selectionCollapsed) =>
        detail <= 1 && (detail == 0 || selectionCollapsed != false);
}
