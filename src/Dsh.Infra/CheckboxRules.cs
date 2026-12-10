namespace Dsh.Infra;

/// <summary>Checkbox 在给定受控 props 下的结构投影。</summary>
public sealed record CheckboxView(
    string WrapperElement,
    string InputType,
    bool Checked,
    bool Disabled,
    bool TitlePresent,
    bool CustomClass,
    string Label);

/// <summary>
/// Checkbox 的纯规则：label 包裹的原生 checkbox、受控 checked/change、
/// disabled 默认、title 属性门与 clsx className 门。不含 DOM 事件与 CSS 模块。
/// </summary>
public static class CheckboxRules
{
    /// <summary>上游用 label 包裹 input，让点击文字也能切换。</summary>
    public const string WrapperElement = "label";

    /// <summary>原生 input 的 type 固定为 checkbox。</summary>
    public const string InputType = "checkbox";

    /// <summary>checked 完全受控，直接跟随 caller。</summary>
    public static bool Checked(bool isChecked) => isChecked;

    /// <summary>change 事件把 event.target.checked 原样交回，不取反。</summary>
    public static bool RequestedChecked(bool targetChecked) => targetChecked;

    /// <summary>disabled 省略时为 false。</summary>
    public static bool Disabled(bool disabled = false) => disabled;

    /// <summary>title 走 React 属性透传：空串也会写出 title 属性，只有 null 不写。</summary>
    public static bool TitlePresent(string? title) => title is not null;

    /// <summary>className 走 clsx：null/空串被忽略，空格串仍写入。</summary>
    public static bool UseCustomClass(string? className) => !string.IsNullOrEmpty(className);

    /// <summary>可见/可访问文案由 caller 提供，原样透传。</summary>
    public static string Label(string label) => label;

    /// <summary>把上游 props 投影成可判据视图。</summary>
    public static CheckboxView Project(
        bool isChecked,
        string label,
        bool disabled = false,
        string? title = null,
        string? className = null) =>
        new CheckboxView(
            WrapperElement,
            InputType,
            Checked(isChecked),
            Disabled(disabled),
            TitlePresent(title),
            UseCustomClass(className),
            Label(label));
}
