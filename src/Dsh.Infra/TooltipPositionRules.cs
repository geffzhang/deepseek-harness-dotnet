namespace Dsh.Infra;

/// <summary>Tooltip 锚点的视口矩形；right/bottom/top 拾取与宽度中心都从这里取。</summary>
public sealed record TooltipAnchorRect(
    double Left,
    double Right,
    double Top,
    double Bottom,
    double Width);

/// <summary>show() 写入的锚点信息：只保留 x 与上下边。</summary>
public sealed record TooltipAnchorPoint(double X, double Top, double Bottom);

/// <summary>ResizeObserver 量到气泡尺寸后求出的固定定位结果。</summary>
public sealed record TooltipPlacement(double Left, double Top, TooltipSide Side);

/// <summary>
/// Tooltip 的纯定位/翻转规则：right 侧固定 10px、bottom/top 取中心或 end 边，
/// 气泡宽度偏移后再做 12px 视口钳制；上下空间不足才翻转，两边都不够保持请求边。
/// 复用 §1010 的 side/align 枚举，不含 React/portal、ResizeObserver、scroll/resize 监听与 CSS。
/// </summary>
public static class TooltipPositionRules
{
    public const double RightGap = 10d;
    public const double DefaultGap = 8d;
    public const double EdgeMargin = 12d;

    public static TooltipAnchorPoint AnchorPoint(
        TooltipAnchorRect rect,
        TooltipSide side,
        TooltipAlign align) =>
        new(
            side == TooltipSide.Right
                ? rect.Right + RightGap
                : align == TooltipAlign.End
                    ? rect.Right
                    : rect.Left + rect.Width / 2d,
            rect.Top,
            rect.Bottom);

    /// <summary>right 不偏移；bottom/top 的 center 取半个气泡宽，end 取整个宽。</summary>
    public static double Offset(TooltipSide side, TooltipAlign align, double width) =>
        side == TooltipSide.Right
            ? 0d
            : align == TooltipAlign.End
                ? width
                : width / 2d;

    /// <summary>先按未偏移坐标钳到 [12, vw-12-width]，再加回气泡宽度偏移。</summary>
    public static double ClampLeft(
        double x,
        double offset,
        double width,
        double viewportWidth)
    {
        var baseLeft = Math.Max(EdgeMargin, Math.Min(x - offset, viewportWidth - EdgeMargin - width));
        return baseLeft + offset;
    }

    public static bool FitsBelow(double bottom, double height, double gap, double viewportHeight) =>
        bottom + gap + height <= viewportHeight - EdgeMargin;

    public static bool FitsAbove(double top, double height, double gap) =>
        top - gap - height >= EdgeMargin;

    public static TooltipSide ResolveSide(
        TooltipSide requested,
        bool fitsBelow,
        bool fitsAbove) =>
        requested == TooltipSide.Bottom && !fitsBelow && fitsAbove
            ? TooltipSide.Top
            : requested == TooltipSide.Top && !fitsAbove && fitsBelow
                ? TooltipSide.Bottom
                : requested;

    public static double TopFor(TooltipSide side, TooltipAnchorPoint point, double gap) =>
        side == TooltipSide.Right
            ? (point.Top + point.Bottom) / 2d
            : side == TooltipSide.Top
                ? point.Top - gap
                : point.Bottom + gap;

    public static TooltipPlacement Place(
        TooltipAnchorRect rect,
        double width,
        double height,
        double viewportWidth,
        double viewportHeight,
        TooltipSide side = TooltipSide.Right,
        TooltipAlign align = TooltipAlign.Center,
        double gap = DefaultGap)
    {
        var point = AnchorPoint(rect, side, align);
        var offset = Offset(side, align, width);
        var fitsBelow = FitsBelow(point.Bottom, height, gap, viewportHeight);
        var fitsAbove = FitsAbove(point.Top, height, gap);
        var placement = ResolveSide(side, fitsBelow, fitsAbove);

        return new TooltipPlacement(
            ClampLeft(point.X, offset, width, viewportWidth),
            TopFor(placement, point, gap),
            placement);
    }
}
