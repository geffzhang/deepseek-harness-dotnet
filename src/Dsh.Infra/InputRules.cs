namespace Dsh.Infra;

/// <summary>Input 在给定 icon/className 下的结构投影。</summary>
public sealed record InputView(
    string WrapperElement,
    string InputElement,
    bool IconVisible,
    bool CustomClass,
    bool InputClassAlways,
    string RefTarget,
    bool NativeAttributesOnInput);

/// <summary>
/// Input 的纯规则：span 包裹原生 input、可选 icon != null、clsx className、
/// input 固定 class 与 ref/属性透传目标。不含 React、forwardRef 与 CSS 模块。
/// </summary>
public static class InputRules
{
    /// <summary>外层布局元素是 span。</summary>
    public const string WrapperElement = "span";

    /// <summary>真正的输入元素是 input。</summary>
    public const string InputElement = "input";

    /// <summary>输入元素永远带 css.input，caller className 只落外层。</summary>
    public const bool InputClassAlways = true;

    /// <summary>forwardRef 指向 input，而不是外层 span。</summary>
    public const string RefTarget = "input";

    /// <summary>native input 属性 {...rest} 只透传到 input。</summary>
    public const bool NativeAttributesOnInput = true;

    /// <summary>上游用 icon != null；空字符串 ReactNode 也算存在。</summary>
    public static bool IconVisible(object? icon) => icon is not null;

    /// <summary>clsx 忽略 null/空串，但空格串会进入 class 列表。</summary>
    public static bool UseCustomClass(string? className) => !string.IsNullOrEmpty(className);

    /// <summary>把上游 props 投影成可判据视图。</summary>
    public static InputView Project(object? icon = null, string? className = null) =>
        new InputView(
            WrapperElement,
            InputElement,
            IconVisible(icon),
            UseCustomClass(className),
            InputClassAlways,
            RefTarget,
            NativeAttributesOnInput);
}
