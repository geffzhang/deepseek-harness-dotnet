namespace Dsh.Infra;

/// <summary>底部锚定浮层的高度钳制；几何测量交给宿主，这里只算可用高度。</summary>
public static class AnchoredMaxHeightRules
{
    /// <summary>与 Menu portal margin 一致的默认顶部距离。</summary>
    public const double DefaultMargin = 12d;

    /// <summary>把设计上限钳到浮层底边与视口顶边之间的空间。</summary>
    public static double Fit(
        double bottom,
        double cap,
        string? clearanceCss,
        double? margin = null,
        bool fullscreen = false)
    {
        var topMargin = OverlayTopMarginRules.Resolve(margin ?? DefaultMargin, clearanceCss, fullscreen);
        return Math.Min(cap, Math.Max(0d, bottom - topMargin));
    }
}
