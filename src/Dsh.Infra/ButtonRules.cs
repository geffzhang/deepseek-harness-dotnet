namespace Dsh.Infra;

/// <summary>Button 的四种 token 填充家族；ghost 是默认。</summary>
public enum ButtonVariant
{
    Primary,
    Ghost,
    Outline,
    Toolbar,
}

/// <summary>Button 的两种控制尺寸；md 是默认。</summary>
public enum ButtonSize
{
    Md,
    Sm,
}

/// <summary>Button 在给定 props 下的结构投影。</summary>
public sealed record ButtonView(
    ButtonVariant Variant,
    ButtonSize Size,
    string ElementType,
    bool IconVisible,
    bool CustomClass,
    bool HasChildren);

/// <summary>
/// Button 的纯规则：variant/size 默认与显式值、icon/children 的 != null 门、
/// className 真值与 button 元素类型。不含 forwardRef、native 属性透传与 CSS 模块。
/// </summary>
public static class ButtonRules
{
    /// <summary>上游 variant 省略时用 ghost。</summary>
    public const ButtonVariant DefaultVariant = ButtonVariant.Ghost;

    /// <summary>上游 size 省略时用 md。</summary>
    public const ButtonSize DefaultSize = ButtonSize.Md;

    /// <summary>上游强制渲染原生 button，避免表单默认提交。</summary>
    public const string ElementType = "button";

    /// <summary>variant 省略时回落 ghost；显式值原样保留。</summary>
    public static ButtonVariant Variant(ButtonVariant? variant) => variant ?? DefaultVariant;

    /// <summary>size 省略时回落 md；显式值原样保留。</summary>
    public static ButtonSize Size(ButtonSize? size) => size ?? DefaultSize;

    /// <summary>上游用 icon != null；空字符串 ReactNode 也算存在。</summary>
    public static bool IconVisible(object? icon) => icon is not null;

    /// <summary>children 是可选 ReactNode，null 表示没有子节点。</summary>
    public static bool HasChildren(object? children) => children is not null;

    /// <summary>clsx 忽略 null/空串，但空格串会进入 class 列表。</summary>
    public static bool UseCustomClass(string? className) => !string.IsNullOrEmpty(className);

    /// <summary>把上游 props 投影成可判据视图；variant/size 默认在这里生效。</summary>
    public static ButtonView Project(
        ButtonVariant? variant = null,
        ButtonSize? size = null,
        object? icon = null,
        string? className = null,
        object? children = null)
    {
        var effectiveVariant = Variant(variant);
        var effectiveSize = Size(size);
        return new ButtonView(
            effectiveVariant,
            effectiveSize,
            ElementType,
            IconVisible(icon),
            UseCustomClass(className),
            HasChildren(children));
    }
}
