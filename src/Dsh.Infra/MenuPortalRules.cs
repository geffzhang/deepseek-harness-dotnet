namespace Dsh.Infra;

/// <summary>Menu 列表相对锚点打开的边；right 是 Menu 独有，通用锚定规则只有上下。</summary>
public enum MenuPortalSide
{
    Bottom,
    Top,
    Right,
}

/// <summary>Menu 列表与锚点的水平对齐。</summary>
public enum MenuPortalAlign
{
    Start,
    End,
}

/// <summary>宿主给 Menu portal 的锚点矩形；只用四条边。</summary>
public sealed record MenuAnchorRect(double Left, double Right, double Top, double Bottom);

/// <summary>Menu portal 的固定定位坐标。</summary>
public sealed record MenuPlacement(double Left, double Top);

/// <summary>Menu portal 在给定宿主能力下的结构投影。</summary>
public sealed record MenuPortalView(
    bool Accessible,
    bool FixedStyle,
    MenuPlacement? Placement,
    bool MeasureStyle,
    string MeasureVisibility,
    double MeasureLeft,
    double MeasureTop,
    bool KeepPreviousPlacement);

/// <summary>
/// Menu portal 的独有定位规则：getAnchorRect 优先、right 侧落点、null 锚点隐藏测量样式，
/// 以及相同坐标不重设状态。通用上下/对齐/视口钳制复用 §961 AnchoredPositionRules 与 §949。
/// 不含 React portal、布局 effect、scroll/resize/rAF 监听与 CSS。
/// </summary>
public static class MenuPortalRules
{
    /// <summary>锚点与列表之间的固定间距。</summary>
    public const double Gap = 4d;

    /// <summary>视口左右与下方 margin，也是顶边距的下界。</summary>
    public const double Margin = 12d;

    /// <summary>未放置前的预渲染是隐藏的。</summary>
    public const string MeasureVisibility = "hidden";

    /// <summary>预渲染固定在原点，只为量出真实尺寸。</summary>
    public const double MeasureOrigin = 0d;

    /// <summary>宿主提供的矩形优先于 Menu 自己量到的 wrapper。</summary>
    public static MenuAnchorRect? ResolveAnchor(MenuAnchorRect? supplied, MenuAnchorRect? measured) =>
        supplied ?? measured;

    /// <summary>有没有可用于放置的矩形。</summary>
    public static bool HasPlacement(MenuAnchorRect? rect) => rect is not null;

    /// <summary>非 portal 列表打开即可见；portal 列表没有矩形前保持隐藏。</summary>
    public static bool Accessible(bool open, bool portal, bool hasPlacement) =>
        open && (!portal || hasPlacement);

    /// <summary>隐藏预渲染只在 portal 且没有矩形时使用。</summary>
    public static bool MeasureStyleNeeded(bool portal, bool hasPlacement) =>
        portal && !hasPlacement;

    /// <summary>有矩形且 portal 时才写固定定位样式。</summary>
    public static bool FixedStyleNeeded(bool portal, bool hasPlacement) =>
        portal && hasPlacement;

    /// <summary>right 侧贴在锚点右边 4px，顶边与锚点齐平。</summary>
    public static (double X, double Y) RightPlacement(MenuAnchorRect anchor) =>
        (anchor.Right + Gap, anchor.Top);

    /// <summary>零宽浮层不做水平钳制，与上游 offsetWidth=0 的行为一致。</summary>
    public static bool ClampX(double panelWidth) => panelWidth > 0;

    /// <summary>零高浮层不做垂直钳制。</summary>
    public static bool ClampY(double panelHeight) => panelHeight > 0;

    /// <summary>把 Menu 的边/对齐参数折成固定坐标；上下两向复用通用锚定规则。</summary>
    public static MenuPlacement Place(
        MenuAnchorRect anchor,
        double panelWidth,
        double panelHeight,
        double viewportWidth,
        double viewportHeight,
        MenuPortalSide side = MenuPortalSide.Bottom,
        MenuPortalAlign align = MenuPortalAlign.Start,
        string? clearanceCss = null,
        bool fullscreen = false)
    {
        if (side != MenuPortalSide.Right)
        {
            var placed = AnchoredPositionRules.Place(
                new AnchorRect(anchor.Left, anchor.Right, anchor.Top, anchor.Bottom),
                panelWidth,
                panelHeight,
                Gap,
                Margin,
                clearanceCss,
                fullscreen,
                viewportWidth,
                viewportHeight,
                side == MenuPortalSide.Top ? AnchorSide.Top : AnchorSide.Bottom,
                align == MenuPortalAlign.End ? AnchorAlign.End : AnchorAlign.Start);
            return new MenuPlacement(placed.Left, placed.Top);
        }

        var (x, y) = RightPlacement(anchor);
        if (ClampX(panelWidth))
        {
            x = Math.Min(Math.Max(x, Margin), viewportWidth - panelWidth - Margin);
        }
        if (ClampY(panelHeight))
        {
            var topMargin = OverlayTopMarginRules.Resolve(Margin, clearanceCss, fullscreen);
            y = Math.Min(Math.Max(y, topMargin), viewportHeight - panelHeight - Margin);
        }
        return new MenuPlacement(x, y);
    }

    /// <summary>坐标完全相同时保留原对象，避免上游 state 的无谓更新。</summary>
    public static bool SamePlacement(MenuPlacement? current, MenuPlacement next) =>
        current is not null && current.Left == next.Left && current.Top == next.Top;

    /// <summary>把宿主矩形与能力折成 portal 投影。</summary>
    public static MenuPortalView Project(
        bool open,
        bool portal,
        MenuAnchorRect? supplied,
        MenuAnchorRect? measured,
        double listWidth,
        double listHeight,
        double viewportWidth,
        double viewportHeight,
        MenuPortalSide side = MenuPortalSide.Bottom,
        MenuPortalAlign align = MenuPortalAlign.Start,
        string? clearanceCss = null,
        bool fullscreen = false,
        MenuPlacement? previous = null)
    {
        var anchor = ResolveAnchor(supplied, measured);
        var hasPlacement = HasPlacement(anchor);
        var placement = hasPlacement
            ? Place(anchor!, listWidth, listHeight, viewportWidth, viewportHeight, side, align, clearanceCss, fullscreen)
            : null;

        return new MenuPortalView(
            Accessible(open, portal, hasPlacement),
            FixedStyleNeeded(portal, hasPlacement),
            placement,
            MeasureStyleNeeded(portal, hasPlacement),
            MeasureVisibility,
            MeasureOrigin,
            MeasureOrigin,
            placement is not null && SamePlacement(previous, placement));
    }
}
