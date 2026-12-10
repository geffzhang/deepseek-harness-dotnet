namespace Dsh.Infra;

/// <summary>Pill 是有 onClick 的按钮还是无 onClick 的静态 span。</summary>
public enum PillKind
{
    Static,
    Button,
}

/// <summary>Pill 在给定 active/onClick/className/children 下的结构投影。</summary>
public sealed record PillView(
    PillKind Kind,
    string ElementType,
    string? ButtonType,
    bool ActiveClass,
    bool InteractiveClass,
    bool CustomClass,
    bool HasChildren);

/// <summary>
/// Pill 的纯规则：onClick 有/无分支、active/interactive class、元素类型/type 与
/// className/children 真值。不含 React、native 属性透传与 CSS 模块。
/// </summary>
public static class PillRules
{
    /// <summary>onClick 存在就渲染 button，否则渲染 span。</summary>
    public static PillKind Kind(Action? onClick) =>
        onClick is not null ? PillKind.Button : PillKind.Static;

    /// <summary>静态分支是 span，交互分支是 button。</summary>
    public static string ElementType(bool hasOnClick) => hasOnClick ? "button" : "span";

    /// <summary>只有 button 分支写 type="button"，span 分支没有 type。</summary>
    public static string? ButtonType(bool hasOnClick) => hasOnClick ? "button" : null;

    /// <summary>active class 两个分支都吃。</summary>
    public static bool ActiveClass(bool active) => active;

    /// <summary>interactive class 只属于有 onClick 的 button 分支。</summary>
    public static bool InteractiveClass(bool hasOnClick) => hasOnClick;

    /// <summary>clsx 忽略 null/空串，但空格串会进入 class 列表。</summary>
    public static bool UseCustomClass(string? className) => !string.IsNullOrEmpty(className);

    /// <summary>children 是可选 ReactNode，null 表示没有子节点。</summary>
    public static bool HasChildren(object? children) => children is not null;

    /// <summary>把上游 props 投影成可判据视图。</summary>
    public static PillView Project(
        bool active = false,
        string? className = null,
        object? children = null,
        Action? onClick = null)
    {
        var hasOnClick = onClick is not null;
        return new PillView(
            Kind(onClick),
            ElementType(hasOnClick),
            ButtonType(hasOnClick),
            ActiveClass(active),
            InteractiveClass(hasOnClick),
            UseCustomClass(className),
            HasChildren(children));
    }
}
