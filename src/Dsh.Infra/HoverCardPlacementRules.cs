namespace Dsh.Infra;

/// <summary>HoverCard 锚点/宽度基准矩形；只保留定位需要的四条边与宽度。</summary>
public sealed record HoverCardAnchorRect(
    double Left,
    double Right,
    double Top,
    double Bottom,
    double Width);

/// <summary>固定定位坐标；compact 没有宽度与高度上限，preview/inline 才有。</summary>
public sealed record HoverCardPlacement(
    double Left,
    double Top,
    double? Width,
    double? MaxHeight);

/// <summary>HoverCard 的三种布局分支；preview 优先于 inline。</summary>
public enum HoverCardLayout
{
    Compact,
    Preview,
    Inline,
}

/// <summary>
/// HoverCard 三种浮层的固定定位公式：compact 先贴右边、挂载后再校正底边；
/// preview 用宽度基准内缩并受 420px 上限；inline 用高度与滚动高度的大者决定上下。
/// 复用 §1006 常量与 §949 顶边距，不含 React/portal、布局 effect、ResizeObserver、scroll/resize 监听与 CSS。
/// </summary>
public static class HoverCardPlacementRules
{
    public static HoverCardLayout Layout(HoverCardVariant variant, bool inline) =>
        variant == HoverCardVariant.Preview
            ? HoverCardLayout.Preview
            : inline
                ? HoverCardLayout.Inline
                : HoverCardLayout.Compact;

    /// <summary>卡片挂载前高度按 0 处理：贴锚点右边，必要时按传入高度先钳一次。</summary>
    public static HoverCardPlacement PlaceCompact(
        HoverCardAnchorRect anchor,
        double cardHeight,
        double viewportHeight)
    {
        var top = anchor.Top + cardHeight > viewportHeight - HoverCardRules.ViewportMargin
            ? viewportHeight - cardHeight - HoverCardRules.ViewportMargin
            : anchor.Top;
        return new HoverCardPlacement(anchor.Right + HoverCardRules.AnchorGap, top, null, null);
    }

    /// <summary>挂载后量到真实高度：只有越界才改 top，left 不变。</summary>
    public static HoverCardPlacement CorrectCompact(
        HoverCardPlacement placement,
        double cardHeight,
        double viewportHeight)
    {
        var bottom = placement.Top + cardHeight;
        return bottom > viewportHeight - HoverCardRules.ViewportMargin
            ? placement with { Top = viewportHeight - cardHeight - HoverCardRules.ViewportMargin }
            : placement;
    }

    public static HoverCardPlacement PlacePreview(
        HoverCardAnchorRect anchor,
        HoverCardAnchorRect? widthAnchor,
        double cardHeight,
        double viewportWidth,
        double viewportHeight,
        string? clearanceCss = null,
        bool fullscreen = false)
    {
        var bounds = widthAnchor ?? anchor;
        var width = Math.Max(
            0d,
            Math.Min(
                bounds.Width - HoverCardRules.PreviewInset * 2d,
                viewportWidth - HoverCardRules.ViewportMargin * 2d));

        var topMargin = OverlayTopMarginRules.Resolve(
            HoverCardRules.ViewportMargin, clearanceCss, fullscreen);
        var belowTop = Math.Max(topMargin, anchor.Bottom + HoverCardRules.AnchorGap);
        var above = Math.Max(0d, anchor.Top - HoverCardRules.AnchorGap - topMargin);
        var below = Math.Max(0d, viewportHeight - belowTop - HoverCardRules.ViewportMargin);
        var onTop = above >= Math.Min(HoverCardRules.PreviewMaxHeight, below);
        var maxHeight = Math.Min(HoverCardRules.PreviewMaxHeight, onTop ? above : below);

        var left = Math.Max(
            HoverCardRules.ViewportMargin,
            Math.Min(
                bounds.Left + HoverCardRules.PreviewInset,
                viewportWidth - width - HoverCardRules.ViewportMargin));
        var top = onTop
            ? Math.Max(topMargin, anchor.Top - Math.Min(cardHeight, maxHeight) - HoverCardRules.AnchorGap)
            : belowTop;

        return new HoverCardPlacement(left, top, width, maxHeight);
    }

    public static HoverCardPlacement PlaceInline(
        HoverCardAnchorRect anchor,
        double cardHeight,
        double scrollHeight,
        double viewportWidth,
        double viewportHeight,
        string? clearanceCss = null,
        bool fullscreen = false)
    {
        var height = Math.Max(cardHeight, scrollHeight);
        var width = Math.Max(
            0d,
            Math.Min(
                HoverCardRules.InlinePreviewWidth,
                viewportWidth - HoverCardRules.ViewportMargin * 2d));

        var topMargin = OverlayTopMarginRules.Resolve(
            HoverCardRules.ViewportMargin, clearanceCss, fullscreen);
        var belowTop = Math.Max(topMargin, anchor.Bottom + HoverCardRules.AnchorGap);
        var above = Math.Max(0d, anchor.Top - HoverCardRules.AnchorGap - topMargin);
        var below = Math.Max(0d, viewportHeight - belowTop - HoverCardRules.ViewportMargin);
        var onTop = height > below && above > below;
        var maxHeight = onTop ? above : below;

        var left = Math.Max(
            HoverCardRules.ViewportMargin,
            Math.Min(anchor.Left, viewportWidth - width - HoverCardRules.ViewportMargin));
        var top = onTop
            ? anchor.Top - HoverCardRules.AnchorGap - Math.Min(height, maxHeight)
            : belowTop;

        return new HoverCardPlacement(left, top, width, maxHeight);
    }

    public static HoverCardPlacement Place(
        HoverCardLayout layout,
        HoverCardAnchorRect anchor,
        HoverCardAnchorRect? widthAnchor,
        double cardHeight,
        double scrollHeight,
        double viewportWidth,
        double viewportHeight,
        string? clearanceCss = null,
        bool fullscreen = false) =>
        layout switch
        {
            HoverCardLayout.Preview => PlacePreview(
                anchor, widthAnchor, cardHeight, viewportWidth, viewportHeight, clearanceCss, fullscreen),
            HoverCardLayout.Inline => PlaceInline(
                anchor, cardHeight, scrollHeight, viewportWidth, viewportHeight, clearanceCss, fullscreen),
            _ => PlaceCompact(anchor, cardHeight, viewportHeight),
        };
}
