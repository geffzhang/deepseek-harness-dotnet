namespace Dsh.Infra;

/// <summary>CommandText 在给定文本/尺寸/className 下的结构投影。</summary>
public sealed record CommandTextView(
    bool Overflow,
    int? TabIndex,
    string? Role,
    string? AriaLabel,
    string DataCommandText,
    string Text,
    bool CustomClass);

/// <summary>
/// CommandText 的纯规则：scrollWidth &gt; clientWidth 才算溢出，只有溢出时
/// 才写 tabIndex=0 / role=group / aria-label=label；含 data-command-text 标记与 clsx 门。
/// 不含 React ref/useState、ResizeObserver、字体加载监听与 CSS 模块。
/// </summary>
public static class CommandTextRules
{
    /// <summary>scrollport 上的固定标记属性。</summary>
    public const string DataCommandText = "data-command-text";

    /// <summary>溢出时的 tabIndex；不溢出属性缺席（null）。</summary>
    public const int OverflowTabIndex = 0;

    /// <summary>溢出时的 role；不溢出属性缺席。</summary>
    public const string OverflowRole = "group";

    /// <summary>溢出测量是严格大于；相等不算溢出。</summary>
    public static bool Overflow(int scrollWidth, int clientWidth) => scrollWidth > clientWidth;

    /// <summary>只有溢出才进 Tab 顺序，内容放得下时不加 tab stop。</summary>
    public static int? TabIndex(bool overflow) => overflow ? OverflowTabIndex : null;

    /// <summary>只有溢出才是可聚焦的 group。</summary>
    public static string? Role(bool overflow) => overflow ? OverflowRole : null;

    /// <summary>只有溢出才用 owner 提供的标签命名 scrollport。</summary>
    public static string? AriaLabel(bool overflow, string label) => overflow ? label : null;

    /// <summary>显示文本原样透传，不在内核层截断。</summary>
    public static string Text(string text) => text;

    /// <summary>clsx 忽略 null/空串，但空格串会进入 class 列表。</summary>
    public static bool UseCustomClass(string? className) => !string.IsNullOrEmpty(className);

    /// <summary>把上游 props 与一次测量结果投影成可判据视图。</summary>
    public static CommandTextView Project(
        string text,
        string label,
        int scrollWidth = 0,
        int clientWidth = 0,
        string? className = null)
    {
        var overflow = Overflow(scrollWidth, clientWidth);
        return new CommandTextView(
            overflow,
            TabIndex(overflow),
            Role(overflow),
            AriaLabel(overflow, label),
            DataCommandText,
            Text(text),
            UseCustomClass(className));
    }
}
