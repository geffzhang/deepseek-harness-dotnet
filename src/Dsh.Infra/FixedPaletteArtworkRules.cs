namespace Dsh.Infra;

/// <summary>上游 guide/plugin artwork 的七种固定调色板图形。</summary>
public enum FixedPaletteArtworkKind
{
    GuideBrowser,
    GuideFiles,
    PluginTerminal,
    PluginLoop,
    PluginSubagent,
    PluginSearch,
    PluginDefault,
}

/// <summary>一条描边的可观察投影；空 linecap 表示上游没有写 strokeLinecap。</summary>
public sealed record ArtworkStroke(string Color, string Width, string? Linecap = null);

/// <summary>一段线性渐变的 id 与两个 stop 颜色。</summary>
public sealed record ArtworkGradient(string Id, string From, string To);

/// <summary>SVG 根元素的纯数据投影，不含 SVG 实现或渲染树。</summary>
public sealed record ArtworkCanvasProjection(
    int Width,
    int Height,
    string ViewBox,
    string? ClassName,
    bool AriaHidden,
    string Fill,
    string Xmlns);

/// <summary>
/// 形状与配色投影。PathCount 含 defs 里的 clipPath path；FillOpacity 只记 rect 的显式值。
/// </summary>
public sealed record ArtworkPaintProjection(
    int PathCount,
    int RectCount,
    IReadOnlyList<ArtworkStroke> Strokes,
    IReadOnlyList<string> Fills,
    IReadOnlyList<string> RectFillOpacities,
    IReadOnlyList<ArtworkGradient> Gradients,
    IReadOnlyList<string> DefIds,
    IReadOnlyList<string> References,
    string? ConicGradient)
{
    /// <summary>所有 url(#…) 引用都必须落在本实例的 def id 上。</summary>
    public bool AllReferencesResolve =>
        References.All(reference => DefIds.Contains(reference, StringComparer.Ordinal));
}

/// <summary>一个 artwork 实例的完整投影。</summary>
public sealed record FixedPaletteArtworkProjection(
    FixedPaletteArtworkKind Kind,
    string InstanceId,
    ArtworkCanvasProjection Canvas,
    ArtworkPaintProjection Paint);

/// <summary>
/// 从 guide-artwork.tsx 与 plugin-artwork.tsx 剥出的固定调色板规则：画布、默认尺寸、
/// 每实例 def id、描边/填充 token 与引用闭合。不复制 SVG path 数据，不实现 React useId、
/// DOM 插入、clipPath 几何、conic-gradient 绘制或 CSS。
/// </summary>
public static class FixedPaletteArtworkRules
{
    public const int DefaultSize = 36;
    public const string ViewBox = "0 0 36 36";
    public const string IdPrefix = "dsh_plugin_art_";
    public const string Xmlns = "http://www.w3.org/2000/svg";
    public const string SearchConicGradient =
        "conic-gradient(from 90deg, rgb(65, 225, 172) 0deg, rgb(101, 142, 255) 62.0619deg, rgb(65, 225, 172) 360deg)";

    /// <summary>把 useId 返回值中的冒号全部剔除，再加每实例前缀。</summary>
    public static string InstanceId(string rawId)
    {
        ArgumentNullException.ThrowIfNull(rawId);
        return $"{IdPrefix}{rawId.Replace(":", string.Empty)}";
    }

    /// <summary>只有 sidebar guide 的两支图形对辅助技术隐藏。</summary>
    public static bool IsGuideArtwork(FixedPaletteArtworkKind kind) =>
        kind is FixedPaletteArtworkKind.GuideBrowser or FixedPaletteArtworkKind.GuideFiles;

    /// <summary>按上游 props 与调用的 rawId 投影成可判据的纯结构。</summary>
    public static FixedPaletteArtworkProjection Project(
        FixedPaletteArtworkKind kind,
        string rawId,
        int size = DefaultSize,
        string? className = null)
    {
        ArgumentNullException.ThrowIfNull(rawId);
        var id = InstanceId(rawId);
        var canvas = new ArtworkCanvasProjection(
            size, size, ViewBox, className, IsGuideArtwork(kind), "none", Xmlns);

        var paint = kind switch
        {
            FixedPaletteArtworkKind.GuideBrowser => new ArtworkPaintProjection(
                4, 0,
                [
                    new ArtworkStroke("#539CFA", "2"),
                    new ArtworkStroke("#539CFA", "2", "square"),
                    new ArtworkStroke("#539CFA", "2"),
                    new ArtworkStroke("#539CFA", "2"),
                ],
                [], [], [], [], [], null),
            FixedPaletteArtworkKind.GuideFiles => new ArtworkPaintProjection(
                2, 0,
                [new ArtworkStroke("#FFCD78", "1.97886")],
                ["#FFBC4D"], [], [], [], [], null),
            FixedPaletteArtworkKind.PluginTerminal => new ArtworkPaintProjection(
                2, 0,
                [new ArtworkStroke("#679EFE", "3.5"), new ArtworkStroke("#679EFE", "3.5")],
                [], [], [], [], [], null),
            FixedPaletteArtworkKind.PluginLoop => new ArtworkPaintProjection(
                4, 0, [],
                ["#A797FC", $"url(#{id}a)", "#4561EE", "#658EFF"],
                [],
                [new ArtworkGradient($"{id}a", "#A23AE7", "#E2E2E2")],
                [$"{id}a"], [$"{id}a"], null),
            FixedPaletteArtworkKind.PluginSubagent => new ArtworkPaintProjection(
                0, 2, [],
                [$"url(#{id}a)", $"url(#{id}b)"],
                ["0.8", "0.8"],
                [
                    new ArtworkGradient($"{id}a", "#45E7A4", "#05909D"),
                    new ArtworkGradient($"{id}b", "#69B9FF", "#324DE2"),
                ],
                [$"{id}a", $"{id}b"], [$"{id}a", $"{id}b"], null),
            FixedPaletteArtworkKind.PluginSearch => new ArtworkPaintProjection(
                2, 0,
                [new ArtworkStroke("#658EFF", "3")],
                [], [], [],
                [$"{id}ring"], [$"{id}ring"], SearchConicGradient),
            FixedPaletteArtworkKind.PluginDefault => new ArtworkPaintProjection(
                1, 0, [],
                [$"url(#{id}a)"], [],
                [new ArtworkGradient($"{id}a", "#54ECE7", "#658EFF")],
                [$"{id}a"], [$"{id}a"], null),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        return new FixedPaletteArtworkProjection(kind, id, canvas, paint);
    }
}
