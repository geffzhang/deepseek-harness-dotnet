namespace Dsh.Infra;

/// <summary>鱼形标识的可观察投影；不含 SVG path 数据。</summary>
/// <param name="Width">传入的正方形宽度 seat。</param>
/// <param name="Height">按原生 23.16:17.04 比例换算出的高度。</param>
/// <param name="ViewBox">原生 viewBox。</param>
/// <param name="Fill">根 svg 的 fill。</param>
/// <param name="PathFill">路径 fill token。</param>
/// <param name="AriaHidden">装饰性品牌图形恒为 true。</param>
/// <param name="ClassName">调用方 class；空串不进入投影。</param>
public sealed record FishLogoProjection(
    double Width,
    double Height,
    string ViewBox,
    string Fill,
    string PathFill,
    bool AriaHidden,
    string? ClassName);

/// <summary>官方字标的可观察投影；不含 SVG path 数据。</summary>
/// <param name="IncludeMark">是否包含前置鲸鱼标记。</param>
/// <param name="ArtworkWidthUnits">当前 viewBox 的横向单位数。</param>
/// <param name="Width">按 24 单位高度换算出的宽度。</param>
/// <param name="Height">传入的高度 seat。</param>
/// <param name="ViewBox">含/不含鲸鱼标记各自原生 viewBox。</param>
/// <param name="Fill">根 svg 的 fill。</param>
/// <param name="AriaHidden">装饰性品牌图形恒为 true。</param>
/// <param name="ClassName">调用方 class；空串不进入投影。</param>
/// <param name="HasWhaleClip">鲸鱼裁切定义是否存在。</param>
/// <param name="HasBadgeClip">徽标裁切定义是否存在。</param>
/// <param name="BadgeFillToken">徽标的反色填充 token。</param>
public sealed record WordmarkProjection(
    bool IncludeMark,
    int ArtworkWidthUnits,
    double Width,
    double Height,
    string ViewBox,
    string Fill,
    bool AriaHidden,
    string? ClassName,
    bool HasWhaleClip,
    bool HasBadgeClip,
    string BadgeFillToken);

/// <summary>
/// 上游 FishLogo/BrandWordmark 的尺寸与结构选择纯规则。
/// 共享 no-fill/currentColor 复用 §1015 的 <see cref="LinkIconRules"/>；
/// 本片不复制任何 SVG path、clip 几何或 CSS 实现。
/// </summary>
public static class BrandMarkRules
{
    public const int DefaultSize = 24;
    public const double FishWidthUnits = 23.16d;
    public const double FishHeightUnits = 17.04d;
    public const string FishViewBox = "0 0 23.16 17.04";
    public const double WordmarkHeightUnits = 24d;
    public const int WordmarkWithMarkWidth = 182;
    public const int WordmarkWithoutMarkWidth = 156;
    public const string WordmarkWithMarkViewBox = "0 0 182 24";
    public const string WordmarkWithoutMarkViewBox = "26 0 156 24";
    public const string BadgeFillToken = "var(--dsw-alias-label-primary-inverted)";

    /// <summary>鱼形标识：size 是宽度，高度按原生比例换算。</summary>
    public static FishLogoProjection FishLogo(int size = DefaultSize, string? className = null) =>
        new(
            size,
            size * FishHeightUnits / FishWidthUnits,
            FishViewBox,
            LinkIconRules.NoFill,
            LinkIconRules.CurrentColor,
            true,
            string.IsNullOrEmpty(className) ? null : className);

    /// <summary>官方字标：size 是高度，宽度按 includeMark 所选 artwork 换算。</summary>
    public static WordmarkProjection Wordmark(
        int size = DefaultSize,
        string? className = null,
        bool includeMark = true)
    {
        var units = includeMark ? WordmarkWithMarkWidth : WordmarkWithoutMarkWidth;
        return new WordmarkProjection(
            includeMark,
            units,
            size * (double)units / WordmarkHeightUnits,
            size,
            includeMark ? WordmarkWithMarkViewBox : WordmarkWithoutMarkViewBox,
            LinkIconRules.NoFill,
            true,
            string.IsNullOrEmpty(className) ? null : className,
            true,
            true,
            BadgeFillToken);
    }
}
