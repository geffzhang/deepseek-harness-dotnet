namespace Dsh.Infra;

/// <summary>MenuSurface 在给定 props 下的结构投影；不含 portal/useId/CSS。</summary>
public sealed record MenuSurfaceView(
    bool SurfaceCompactClass,
    bool BackingCompactClass,
    string SurfaceData,
    string SurfaceValue,
    string BackingData,
    string BackingValue,
    string AnchorVarName,
    string AnchorValue,
    string RefTarget,
    bool MaterialAriaHidden,
    bool BackingAriaHidden,
    string? Visibility,
    bool CustomClass,
    bool HasChildren);

/// <summary>
/// MenuSurface 的纯规则：compact 同时给 visible surface 与 backing 加 class、
/// material/backing data 属性、anchor 变量清洗、visibility 透传与 ref/aria 目标。
/// 不含 React portal、useId、useLayoutEffect 与 CSS 模块。
/// </summary>
public static class MenuSurfaceRules
{
    /// <summary>可见面上固定写 material 标记。</summary>
    public const string DataMaterial = "data-menu-material";

    /// <summary>material 标记值固定为 translucent。</summary>
    public const string MaterialValue = "translucent";

    /// <summary>portal backing 固定写 data-menu-backing=""。</summary>
    public const string DataBacking = "data-menu-backing";

    /// <summary>backing 属性值为空串。</summary>
    public const string BackingValue = "";

    /// <summary>CSS 锚点变量名固定。</summary>
    public const string AnchorVarName = "--dsh-menu-anchor";

    /// <summary>ref 指向可见 surface，不指向 backing。</summary>
    public const string RefTarget = "surface";

    /// <summary>内部 material 层对辅助技术隐藏。</summary>
    public const bool MaterialAriaHidden = true;

    /// <summary>portal backing 对辅助技术隐藏。</summary>
    public const bool BackingAriaHidden = true;

    /// <summary>compact 给可见 surface 加 class；默认 false。</summary>
    public static bool SurfaceCompactClass(bool compact) => compact;

    /// <summary>同一个 compact 也给 portal backing 加 class。</summary>
    public static bool BackingCompactClass(bool compact) => compact;

    /// <summary>useId 里的冒号被剔除后才写进 anchor 变量值。</summary>
    public static string AnchorValue(string id) => $"--dsh-menu-{id.Replace(":", "")}";

    /// <summary>caller style.visibility 原样复制到 backing，省略就是 null。</summary>
    public static string? Visibility(string? visibility) => visibility;

    /// <summary>clsx 忽略 null/空串，但空格串会进入 class 列表。</summary>
    public static bool UseCustomClass(string? className) => !string.IsNullOrEmpty(className);

    /// <summary>children 是可选 ReactNode，null 表示没有内容。</summary>
    public static bool HasChildren(object? children) => children is not null;

    /// <summary>把上游 props 投影成可判据视图。</summary>
    public static MenuSurfaceView Project(
        bool compact = false,
        string? className = null,
        string? visibility = null,
        object? children = null,
        string id = "generated-id") =>
        new MenuSurfaceView(
            SurfaceCompactClass(compact),
            BackingCompactClass(compact),
            DataMaterial,
            MaterialValue,
            DataBacking,
            BackingValue,
            AnchorVarName,
            AnchorValue(id),
            RefTarget,
            MaterialAriaHidden,
            BackingAriaHidden,
            Visibility(visibility),
            UseCustomClass(className),
            HasChildren(children));
}
