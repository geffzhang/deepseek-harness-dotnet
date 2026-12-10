namespace Dsh.Infra;

/// <summary>一次点击是否真的改变了受控开关，以及请求的新值。</summary>
public sealed record SwitchToggleResult(bool Changed, bool? NextChecked);

/// <summary>
/// Switch 的纯规则：受控取反、disabled 门、可访问属性序列化与 class/title 真值。
/// 不含 React、DOM 点击、CSS 模块与 thumb 渲染。
/// </summary>
public static class SwitchRules
{
    /// <summary>上游渲染原生 button，而不是 input。</summary>
    public const string ElementType = "button";

    /// <summary>上游显式声明 role=switch，不是 checkbox。</summary>
    public const string Role = "switch";

    /// <summary>两个分支都渲染 thumb span。</summary>
    public const bool ThumbVisible = true;

    /// <summary>aria-checked 用 DOM 布尔串，不是 0/1。</summary>
    public static string AriaChecked(bool isChecked) => isChecked ? "true" : "false";

    /// <summary>可控点击总是请求当前受控值的反面。</summary>
    public static bool NextChecked(bool current) => !current;

    /// <summary>disabled 的 button 不会触发 onClick；非 disabled 才取反。</summary>
    public static SwitchToggleResult RequestToggle(bool current, bool disabled) =>
        disabled
            ? new SwitchToggleResult(false, null)
            : new SwitchToggleResult(true, NextChecked(current));

    /// <summary>label 必填且由 render site 提供，不高亮也不改写。</summary>
    public static string AriaLabel(string label) => label;

    /// <summary>clsx/属性透传只有 null/空串才不求值，空格串是有效 title。</summary>
    public static bool HasTitle(string? title) => !string.IsNullOrEmpty(title);

    /// <summary>clsx 忽略 null/空串，但空格串会进入 class 列表。</summary>
    public static bool UseCustomClass(string? className) => !string.IsNullOrEmpty(className);
}
