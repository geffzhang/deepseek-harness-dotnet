namespace Dsh.Infra;

/// <summary>PathLabel 在给定 path/尺寸/className 下的结构投影。</summary>
public sealed record PathLabelView(
    string Directory,
    string Name,
    bool DirectoryVisible,
    bool NameVisible,
    bool Clipped,
    string DataPathLabel,
    string RefTarget,
    string Title,
    bool CustomClass);

/// <summary>
/// PathLabel 的纯规则：复用 PathPartsOf 的分段、directory 条件显示、name 恒显示、
/// 严格 &gt; 的裁剪判定、title/data/ref 与 className。不含 React ref、
/// ResizeObserver、toggleAttribute 与 CSS 模块。
/// </summary>
public static class PathLabelRules
{
    /// <summary>外层 span 上的标记属性。</summary>
    public const string DataPathLabel = "data-path-label";

    /// <summary>boxRef 指向外层 span，测量 ref 指向内层文本 span。</summary>
    public const string RefTarget = "outer";

    /// <summary>name span 无条件渲染，连纯分隔符路径也有名字。</summary>
    public const bool NameSpanAlways = true;

    /// <summary>复用已落库的 workspace-path 分段规则，不在组件层重实现。</summary>
    public static (string Directory, string Name) Parts(string path) => WorkspacePath.PathPartsOf(path);

    /// <summary>只有非空目录段才渲染 directory span。</summary>
    public static bool DirectoryVisible(string directory) => directory.Length > 0;

    /// <summary>裁剪条件是严格大于；相等不裁剪。</summary>
    public static bool Clipped(int innerWidth, int outerWidth) => innerWidth > outerWidth;

    /// <summary>toggleAttribute 的有无跟随裁剪判定。</summary>
    public static bool ClippedAttribute(bool clipped) => clipped;

    /// <summary>title 写完整原路径，用于 hover 提示。</summary>
    public static string Title(string path) => path;

    /// <summary>clsx 忽略 null/空串，但空格串会进入 class 列表。</summary>
    public static bool UseCustomClass(string? className) => !string.IsNullOrEmpty(className);

    /// <summary>把上游 props 与一次测量结果投影成可判据视图。</summary>
    public static PathLabelView Project(string path, int innerWidth = 0, int outerWidth = 0, string? className = null)
    {
        var (directory, name) = Parts(path);
        var clipped = Clipped(innerWidth, outerWidth);
        return new PathLabelView(
            directory,
            name,
            DirectoryVisible(directory),
            NameSpanAlways,
            ClippedAttribute(clipped),
            DataPathLabel,
            RefTarget,
            Title(path),
            UseCustomClass(className));
    }
}
