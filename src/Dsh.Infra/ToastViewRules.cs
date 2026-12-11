namespace Dsh.Infra;

/// <summary>Toast 前导字形来源；success 音调自带字形并忽略调用方 icon。</summary>
public enum ToastGlyph
{
    None,
    Custom,
    Success,
}

/// <summary>一个内联动作：可选连接词后接可点击的本地化标签。</summary>
public sealed record ToastActionSpec(string? Prefix, string Label);

/// <summary>动作投影；前缀缺席时为空串，最终文本按输入顺序拼接。</summary>
public sealed record ToastActionView(string Prefix, string Label);

/// <summary>Toast banner 的结构投影；生命周期由 §ToastLifetime 负责。</summary>
public sealed record ToastView(
    string Role,
    string Text,
    long HoldMs,
    string HoldStyleName,
    string HoldStyleValue,
    double? Left,
    ToastGlyph Glyph,
    bool GlyphAriaHidden,
    bool SuccessStyle,
    IReadOnlyList<ToastActionView> Actions,
    bool SurfaceClickThrough);

/// <summary>
/// Toast 的结构纯规则：alert 角色、hold 文案、tone/icon 字形选择、动作前缀顺序、
/// 锚点水平中心与 surface 穿透。不含 React portal、DOM 监听、计时器与 CSS。
/// </summary>
public static class ToastViewRules
{
    public const string AlertRole = "alert";
    public const string HoldStyleName = "--dsh-toast-hold";
    public const string SuccessTone = "success";
    public const bool SurfaceClickThrough = true;

    public static long ResolveHold(long? holdMs) => holdMs ?? ToastLifetime.DefaultHoldMs;

    public static string HoldStyleValue(long holdMs) => $"{holdMs}ms";

    public static double? AnchorCenter(double? anchorLeft, double? anchorWidth) =>
        anchorLeft is not null && anchorWidth is not null
            ? anchorLeft.Value + anchorWidth.Value / 2d
            : null;

    /// <summary>上游用 tone === 'success' 判断；大小写不同不命中。</summary>
    public static ToastGlyph GlyphKind(string? tone, bool iconProvided) =>
        tone == SuccessTone
            ? ToastGlyph.Success
            : iconProvided
                ? ToastGlyph.Custom
                : ToastGlyph.None;

    public static IReadOnlyList<ToastActionView> Actions(IEnumerable<ToastActionSpec>? actions) =>
        actions is null
            ? Array.Empty<ToastActionView>()
            : actions.Select(action => new ToastActionView(action.Prefix ?? string.Empty, action.Label)).ToArray();

    public static ToastView Project(
        string text,
        string? tone = null,
        bool iconProvided = false,
        long? holdMs = null,
        double? anchorLeft = null,
        double? anchorWidth = null,
        IEnumerable<ToastActionSpec>? actions = null)
    {
        var hold = ResolveHold(holdMs);
        var glyph = GlyphKind(tone, iconProvided);
        return new ToastView(
            AlertRole,
            text,
            hold,
            HoldStyleName,
            HoldStyleValue(hold),
            AnchorCenter(anchorLeft, anchorWidth),
            glyph,
            glyph != ToastGlyph.None,
            glyph == ToastGlyph.Success,
            Actions(actions),
            SurfaceClickThrough);
    }
}
