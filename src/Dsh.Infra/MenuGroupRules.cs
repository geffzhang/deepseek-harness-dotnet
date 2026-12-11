namespace Dsh.Infra;

/// <summary>MenuGroup 组件在给定 label/headingId/children 下的结构投影。</summary>
public sealed record MenuGroupView(
    string SectionRole,
    string AriaLabelledBy,
    string DataGroup,
    string DataStart,
    string DataHeading,
    bool SentinelAriaHidden,
    bool InstanceOwnedId,
    string HeadingText,
    bool HasChildren);

/// <summary>
/// MenuGroup 的纯规则：section/role=group、aria-labelledby 指向实例自有 heading id、
/// start 哨兵与三个 data 属性、label/children。不含 useId、DOM 渲染与 CSS。
/// </summary>
public static class MenuGroupRules
{
    /// <summary>分组容器是 section role=group。</summary>
    public const string SectionRole = "group";

    /// <summary>分组容器标记。</summary>
    public const string DataGroup = "data-menu-group";

    /// <summary>不可见的位置哨兵标记。</summary>
    public const string DataStart = "data-menu-group-start";

    /// <summary>标题节点标记。</summary>
    public const string DataHeading = "data-menu-group-heading";

    /// <summary>start 哨兵对辅助技术隐藏。</summary>
    public const bool SentinelAriaHidden = true;

    /// <summary>heading id 由 useId 为每个实例生成，而不是 caller 提供。</summary>
    public const bool InstanceOwnedId = true;

    /// <summary>section 的 aria-labelledby 必须指向同一个 heading id。</summary>
    public static string AriaLabelledBy(string headingId) => headingId;

    /// <summary>标题文案由 caller 提供，原样透传。</summary>
    public static string HeadingText(string label) => label;

    /// <summary>children 是可选 ReactNode，null 表示没有行。</summary>
    public static bool HasChildren(object? children) => children is not null;

    /// <summary>把上游 props 投影成可判据视图。</summary>
    public static MenuGroupView Project(string label, string headingId, object? children = null) =>
        new MenuGroupView(
            SectionRole,
            AriaLabelledBy(headingId),
            DataGroup,
            DataStart,
            DataHeading,
            SentinelAriaHidden,
            InstanceOwnedId,
            HeadingText(label),
            HasChildren(children));
}
