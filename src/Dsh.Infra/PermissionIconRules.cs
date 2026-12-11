namespace Dsh.Infra;

/// <summary>桌面权限图标的四种字形。</summary>
public enum PermissionIconKind
{
    ReadOnly,
    WorkspaceWrite,
    FullAccess,
    AutoReview,
}

/// <summary>
/// 权限图标的可观察结构投影；不复制 SVG path 数据，也不实现 React/DOM/CSS。
/// </summary>
/// <param name="Kind">权限字形身份。</param>
/// <param name="Artwork">字形 token。</param>
/// <param name="ViewBox">16 单位画布。</param>
/// <param name="Fill">根 svg 的 fill；逐路径填色由 <paramref name="FilledPathCount"/> 计数。</param>
/// <param name="Stroke">描边色 token。</param>
/// <param name="StrokeWidth">regular 为 1，medium 为 1.3；复用 LinkIcon 的共享常量。</param>
/// <param name="FilledPathCount">fill=currentColor 的 path 条数。</param>
/// <param name="RoundJoin">是否出现 stroke-linejoin=round。</param>
/// <param name="RoundCap">是否出现 stroke-linecap=round。</param>
/// <param name="Size">正方形边长。</param>
/// <param name="ClassName">调用方 class；空串不进入投影。</param>
/// <param name="AriaHidden">装饰性图标恒为 true。</param>
public sealed record PermissionIconProjection(
    PermissionIconKind Kind,
    string Artwork,
    string ViewBox,
    string Fill,
    string Stroke,
    double StrokeWidth,
    int FilledPathCount,
    bool RoundJoin,
    bool RoundCap,
    int Size,
    string? ClassName,
    bool AriaHidden);

/// <summary>
/// 上游 PermissionIcon 的四种字形选择与 regular/medium 投影。
/// 共享 16 单位 viewBox、currentColor/no-fill 与描边常量直接复用 §1015 的
/// <see cref="LinkIconRules"/>，避免同一份 IconProps 语义出现两个字面量来源。
/// </summary>
public static class PermissionIconRules
{
    public const int DefaultSize = 16;

    /// <summary>regular 描边的权限图标。</summary>
    public static PermissionIconProjection ProjectRegular(
        PermissionIconKind kind,
        int size = DefaultSize,
        string? className = null) => Project(kind, size, className, LinkIconRules.RegularStroke);

    /// <summary>medium 描边的权限图标。</summary>
    public static PermissionIconProjection ProjectMedium(
        PermissionIconKind kind,
        int size = DefaultSize,
        string? className = null) => Project(kind, size, className, LinkIconRules.MediumStroke);

    private static PermissionIconProjection Project(
        PermissionIconKind kind,
        int size,
        string? className,
        double strokeWidth)
    {
        var filled = kind == PermissionIconKind.WorkspaceWrite ? 3 : 0;
        var roundCap = kind == PermissionIconKind.AutoReview;
        var roundJoin = kind is PermissionIconKind.ReadOnly
            or PermissionIconKind.FullAccess
            or PermissionIconKind.AutoReview;
        return new PermissionIconProjection(
            kind,
            kind switch
            {
                PermissionIconKind.ReadOnly => "read-only",
                PermissionIconKind.WorkspaceWrite => "workspace-write",
                PermissionIconKind.FullAccess => "full-access",
                PermissionIconKind.AutoReview => "auto-review",
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unsupported permission icon kind"),
            },
            LinkIconRules.ArtworkViewBox,
            LinkIconRules.NoFill,
            LinkIconRules.CurrentColor,
            strokeWidth,
            filled,
            roundJoin,
            roundCap,
            size,
            string.IsNullOrEmpty(className) ? null : className,
            true);
    }
}
