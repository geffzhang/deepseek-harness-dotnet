namespace Dsh.Infra;

/// <summary>
/// FoldToggle 的纯规则：按钮类型、aria-expanded 字符串与两组展示文案的分支选择。
/// 文案由 caller 提供，hidden 原样交给展开文案工厂；不含 React、DOM 与 CSS。
/// </summary>
public static class FoldToggleRules
{
    /// <summary>上游固定使用 type="button"，不会提交所在表单。</summary>
    public const string ButtonType = "button";

    /// <summary>上游把布尔展开态写成 DOM 字符串，而不是数字或 0/1。</summary>
    public static string AriaExpanded(bool expanded) => expanded ? "true" : "false";

    /// <summary>展开时读折叠用 aria 文案，收起时调用 caller 的展开 aria 文案工厂。</summary>
    public static string AriaLabel(
        bool expanded,
        int hidden,
        string collapseAria,
        Func<int, string> expandAria)
    {
        ArgumentNullException.ThrowIfNull(expandAria);
        return expanded ? collapseAria : expandAria(hidden);
    }

    /// <summary>展开时读折叠可见文案，收起时调用 caller 的展开可见文案工厂。</summary>
    public static string Text(
        bool expanded,
        int hidden,
        string collapse,
        Func<int, string> expand)
    {
        ArgumentNullException.ThrowIfNull(expand);
        return expanded ? collapse : expand(hidden);
    }
}
