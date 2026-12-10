namespace Dsh.Infra;

/// <summary>锚点视口矩形；只保留定位需要的四条边。</summary>
public sealed record AnchorRect(double Left, double Right, double Top, double Bottom);

/// <summary>浮层挂在锚点的哪条边。</summary>
public enum AnchorSide
{
    /// <summary>锚点上方。</summary>
    Top,
    /// <summary>锚点下方（上游默认）。</summary>
    Bottom,
}

/// <summary>浮层与锚点哪条边对齐。</summary>
public enum AnchorAlign
{
    /// <summary>左边缘对齐（上游默认）。</summary>
    Start,
    /// <summary>右边缘对齐。</summary>
    End,
}

/// <summary>固定定位浮层的几何；监听与测量时机由宿主负责。</summary>
public static class AnchoredPositionRules
{
    /// <summary>与 menu portal margin 一致；本规则本身不内置默认值，由调用方透传。</summary>
    public const double DefaultMargin = AnchoredMaxHeightRules.DefaultMargin;

    /// <summary>
    /// 由锚点矩形与浮层尺寸求 left/top。零尺寸的浮层不做视口钳制，
    /// 与上游 jsdom 里 offsetWidth/offsetHeight 为 0 时直接采用未钳制坐标一致。
    /// </summary>
    /// <param name="anchor">锚点的视口矩形；上游 rect 缺席时调用方不调本规则。</param>
    /// <param name="panelWidth">浮层宽度，缺席时为 0。</param>
    /// <param name="panelHeight">浮层高度，缺席时为 0。</param>
    /// <param name="gap">锚点与浮层的间距。</param>
    /// <param name="margin">左右与下边距，也是顶边距的下界输入。</param>
    /// <param name="clearanceCss">窗框预留顶距的 CSS 文本。</param>
    /// <param name="fullscreen">全屏时忽略窗框预留。</param>
    /// <param name="viewportWidth">视口宽度。</param>
    /// <param name="viewportHeight">视口高度。</param>
    /// <param name="side">上方或下方。</param>
    /// <param name="align">左对齐或右对齐。</param>
    public static (double Left, double Top) Place(
        AnchorRect anchor,
        double panelWidth,
        double panelHeight,
        double gap,
        double margin,
        string? clearanceCss,
        bool fullscreen,
        double viewportWidth,
        double viewportHeight,
        AnchorSide side = AnchorSide.Bottom,
        AnchorAlign align = AnchorAlign.Start)
    {
        var left = align == AnchorAlign.End ? anchor.Right - panelWidth : anchor.Left;
        var top = side == AnchorSide.Top ? anchor.Top - gap - panelHeight : anchor.Bottom + gap;

        if (panelWidth > 0)
        {
            left = Math.Min(Math.Max(left, margin), viewportWidth - panelWidth - margin);
        }

        if (panelHeight > 0)
        {
            var topMargin = OverlayTopMarginRules.Resolve(margin, clearanceCss, fullscreen);
            top = Math.Min(Math.Max(top, topMargin), viewportHeight - panelHeight - margin);
        }

        return (left, top);
    }
}
