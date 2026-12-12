namespace Dsh.Infra;

/// <summary>
/// 内联引用图标的可观察投影；复用 §1016 的 <see cref="ReferenceIconKind"/>。
/// 只落字形选择、共享画布、描边权重与结构路径计数，不含 SVG path、React、DOM 或 CSS。
/// </summary>
/// <param name="Kind">引用域。</param>
/// <param name="Artwork">选中的共享 artwork token。</param>
/// <param name="Size">正方形边长。</param>
/// <param name="ViewBox">共享 16 单位画布。</param>
/// <param name="Fill">根 svg 的 fill。</param>
/// <param name="Stroke">路径描边颜色 token。</param>
/// <param name="StrokeWidth">regular 为 1，medium 为 1.3。</param>
/// <param name="AriaHidden">装饰性图标恒为 true。</param>
/// <param name="ClassName">调用方 class；空串不进入投影。</param>
/// <param name="StrokePathCount">带 stroke 的 path 条数。</param>
/// <param name="FillPathCount">带 fill 的 path 条数。</param>
public sealed record ReferenceIconProjection(
    ReferenceIconKind Kind,
    string Artwork,
    int Size,
    string ViewBox,
    string Fill,
    string Stroke,
    double StrokeWidth,
    bool AriaHidden,
    string? ClassName,
    int StrokePathCount,
    int FillPathCount);

/// <summary>
/// 上游 ReferenceIconRegular/Medium 的选择规则：三种引用域映射到共享 artwork，
/// 共享 §1015 的 viewBox、currentColor/no-fill 与 1/1.3 描边常量。
/// </summary>
public static class ReferenceIconRules
{
    /// <summary>上游引用图标默认边长。</summary>
    public const int DefaultSize = 16;

    /// <summary>会话字形 token。</summary>
    public const string SessionArtwork = "ChatLinesOutlineArtwork";

    /// <summary>文件字形 token。</summary>
    public const string FileArtwork = "BrowseOutlineArtwork";

    /// <summary>文件夹字形 token。</summary>
    public const string FolderArtwork = "FolderCloseArtwork";

    /// <summary>引用域到共享 artwork 的选择。</summary>
    public static string Artwork(ReferenceIconKind kind) => kind switch
    {
        ReferenceIconKind.Session => SessionArtwork,
        ReferenceIconKind.File => FileArtwork,
        ReferenceIconKind.Folder => FolderArtwork,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>regular 权重：1px 描边。</summary>
    public static ReferenceIconProjection ProjectRegular(
        ReferenceIconKind kind,
        int size = DefaultSize,
        string? className = null) => Project(kind, size, className, LinkIconRules.RegularStroke);

    /// <summary>medium 权重：1.3px 描边。</summary>
    public static ReferenceIconProjection ProjectMedium(
        ReferenceIconKind kind,
        int size = DefaultSize,
        string? className = null) => Project(kind, size, className, LinkIconRules.MediumStroke);

    private static ReferenceIconProjection Project(
        ReferenceIconKind kind,
        int size,
        string? className,
        double strokeWidth)
    {
        var (strokePaths, fillPaths) = kind switch
        {
            ReferenceIconKind.Session => (3, 0),
            ReferenceIconKind.File => (2, 1),
            ReferenceIconKind.Folder => (2, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        return new ReferenceIconProjection(
            kind,
            Artwork(kind),
            size,
            LinkIconRules.ArtworkViewBox,
            LinkIconRules.NoFill,
            LinkIconRules.CurrentColor,
            strokeWidth,
            true,
            string.IsNullOrEmpty(className) ? null : className,
            strokePaths,
            fillPaths);
    }
}
