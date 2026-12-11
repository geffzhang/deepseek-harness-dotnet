namespace Dsh.Infra;

/// <summary>Tooltip 气泡相对锚点的边；right 是上游默认。</summary>
public enum TooltipSide
{
    Right,
    Bottom,
    Top,
}

/// <summary>bottom/top 气泡的对齐；center 是上游默认，right 忽略该值。</summary>
public enum TooltipAlign
{
    Center,
    End,
}

/// <summary>Tooltip 气泡的结构投影；定位与翻转由后续切片负责。</summary>
public sealed record TooltipBubbleView(
    bool Shown,
    string Role,
    string SideText,
    bool PortalAttr,
    bool PinnedAttr,
    string AlignText,
    bool HasShortcutAttr,
    string Visibility,
    bool HasMaxWidth,
    double? MaxWidth,
    string? AriaLabel,
    string? ResolvedLabel,
    ShortcutKeysPresentation? Shortcuts,
    string? AnchorDescribedBy);

/// <summary>
/// Tooltip 气泡的纯规则：显示门、lazy label、side/align 文案、aria-label 组合、
/// 快捷键投影复用、锚点 aria-describedby 合并与 data 属性。
/// 不含定位/翻转、React portal、ResizeObserver、DOM 事件与 CSS。
/// </summary>
public static class TooltipBubbleRules
{
    public const string Role = "tooltip";
    public const string InitialVisibility = "hidden";
    public const string DataSide = "data-side";
    public const string DataPortal = "data-portal";
    public const string DataPinned = "data-pinned";
    public const string DataAlign = "data-align";
    public const string DataHasShortcut = "data-has-shortcut";

    public static string SideText(TooltipSide side) => side switch
    {
        TooltipSide.Bottom => "bottom",
        TooltipSide.Top => "top",
        _ => "right",
    };

    public static string AlignText(TooltipAlign align) =>
        align == TooltipAlign.End ? "end" : "center";

    public static bool Shown(bool positioned, bool disabled, bool suppressed) =>
        positioned && !disabled && !suppressed;

    public static string? ResolvedLabel(bool positioned, string? label) => positioned ? label : null;

    public static bool HasShortcut(IReadOnlyList<string>? keys) => keys is { Count: > 0 };

    public static string? AriaLabel(string? label, IReadOnlyList<string>? keys)
    {
        if (!HasShortcut(keys)) return null;
        var joined = string.Join(" ", keys!);
        var parts = new[] { label, joined }.Where(part => !string.IsNullOrEmpty(part));
        var text = string.Join(" ", parts);
        return text.Length == 0 ? null : text;
    }

    public static string? ComposeDescribedBy(
        string? existing,
        string? bubbleId,
        bool openOnClick,
        bool shown)
    {
        if (!openOnClick || !shown) return existing;
        var parts = new[] { existing, bubbleId }.Where(part => !string.IsNullOrEmpty(part));
        var text = string.Join(" ", parts);
        return text.Length == 0 ? null : text;
    }

    public static bool EscapeConsumed(bool openOnClick, bool shown, string key) =>
        openOnClick && shown && key == "Escape";

    public static bool DismissKey(bool openOnClick, bool shown, string key) =>
        openOnClick && shown && (key == "Escape" || key == "Tab");

    public static TooltipBubbleView Project(
        bool positioned,
        bool disabled,
        bool suppressed,
        string? label,
        IReadOnlyList<string>? shortcutKeys = null,
        TooltipSide side = TooltipSide.Right,
        TooltipAlign align = TooltipAlign.Center,
        bool portal = false,
        bool pinned = false,
        double? maxWidth = null,
        bool openOnClick = false,
        string? bubbleId = null,
        string? existingDescription = null)
    {
        var shown = Shown(positioned, disabled, suppressed);
        var resolved = ResolvedLabel(shown, label);
        var hasShortcut = HasShortcut(shortcutKeys);

        return new TooltipBubbleView(
            shown,
            Role,
            SideText(side),
            portal,
            pinned,
            AlignText(align),
            hasShortcut,
            InitialVisibility,
            maxWidth is not null,
            maxWidth,
            shown ? AriaLabel(resolved, shortcutKeys) : null,
            resolved,
            shown && hasShortcut
                ? ShortcutKeysRules.Present(shortcutKeys!, ShortcutKeysVariant.Tooltip)
                : null,
            ComposeDescribedBy(existingDescription, bubbleId, openOnClick, shown));
    }
}
