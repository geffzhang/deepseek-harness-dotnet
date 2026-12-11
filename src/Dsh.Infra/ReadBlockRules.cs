using System.Globalization;

namespace Dsh.Infra;

/// <summary>ReadBlock 的一行：文件行号保持原样，文本不含尾换行。</summary>
public sealed record ReadBlockLine(int Number, string Text);

/// <summary>ReadBlock 在给定 props 与局部状态下的结构投影。</summary>
public sealed record ReadBlockView(
    string CopyText,
    bool CopyEnabled,
    bool StatusVisible,
    string? StatusText,
    int GutterDigits,
    string GutterVarName,
    string GutterVarValue,
    string DataReadValue,
    string DataCodeWrapValue,
    bool CustomClassVisible,
    int Hidden,
    bool Capped,
    int HeadLines,
    int TailLines,
    bool FoldVisible);

/// <summary>
/// ReadBlock 的纯规则：默认高度上限、原始复制文本、空文件复制门、窗口状态文案、
/// 行号栏位数与标记投影，以及折叠头尾指标的复用。
/// 不含 React、CodeToolbar/FoldToggle 渲染、语法高亮、clipboard API 与 CSS。
/// </summary>
public static class ReadBlockRules
{
    /// <summary>未显式给 maxLines 时的内容行上限。</summary>
    public const int DefaultMaxLines = 16;

    /// <summary>行号栏至少按三位数留宽。</summary>
    public const int MinimumGutterDigits = 3;

    /// <summary>行号栏宽度写进这个 CSS 自定义属性名；只投影名字，不实现 CSS。</summary>
    public const string GutterVarName = "--dsl-read-gutter";

    /// <summary>根节点上的固定标记值。</summary>
    public const string DataReadValue = "";

    /// <summary>只有 undefined 才取默认值；显式 0 仍然是 0。</summary>
    public static int EffectiveMaxLines(int? maxLines) => maxLines ?? DefaultMaxLines;

    /// <summary>复制文本只取每条 line 的 text，用单个换行连接，不带行号或 banner。</summary>
    public static string CopyText(IEnumerable<ReadBlockLine> lines) =>
        string.Join("\n", lines.Select(line => line.Text));

    /// <summary>空文件不能把剪贴板替换成空串，所以复制入口只在有行时启用。</summary>
    public static bool CopyEnabled(int lineCount) => lineCount > 0;

    /// <summary>返回窗口行数少于文件总行数才算窗口；相等不算。</summary>
    public static bool Windowed(int lineCount, int totalLines) => lineCount < totalLines;

    /// <summary>非窗口不写 status；窗口状态文案由 caller 提供，shown/total 原样传入。</summary>
    public static string? WindowStatus(bool windowed, Func<int, int, string> windowLabel, int shown, int total) =>
        windowed ? windowLabel(shown, total) : null;

    /// <summary>status 走非 null 存在性门，空串仍然写出。</summary>
    public static bool StatusVisible(string? status) => status is not null;

    /// <summary>行号栏取最大位数，但不小于三位数。</summary>
    public static int GutterDigits(IEnumerable<ReadBlockLine> lines) =>
        lines.Aggregate(MinimumGutterDigits, (digits, line) =>
            Math.Max(digits, line.Number.ToString(CultureInfo.InvariantCulture).Length));

    /// <summary>把位数投影成 caller 能写入样式的 ch 值。</summary>
    public static string GutterVarValue(int digits) => $"{digits}ch";

    /// <summary>data-code-wrap 总写出 true/false 字符串，不因 false 而缺席。</summary>
    public static string DataCodeWrapValue(bool wrapped) => wrapped ? "true" : "false";

    /// <summary>className 走 clsx 真值门：null/空串忽略，空格保留。</summary>
    public static bool UseCustomClass(string? className) => !string.IsNullOrEmpty(className);

    /// <summary>only hidden 行存在才显示折叠按钮；等于零不显示。</summary>
    public static bool FoldVisible(int hidden) => hidden > 0;

    /// <summary>头尾切片复用 §948 的 HeadTailCapRules，不在本片重算。</summary>
    public static HeadTailCapMetrics Cap(int lineCount, int maxLines, bool expanded) =>
        HeadTailCapRules.Of(lineCount, maxLines, expanded);

    /// <summary>把上游 props 与局部状态折成可判据视图。</summary>
    public static ReadBlockView Project(
        IReadOnlyList<ReadBlockLine> lines,
        int totalLines,
        Func<int, int, string> windowLabel,
        int? maxLines = null,
        bool expanded = false,
        bool wrapped = false,
        string? className = null)
    {
        var effectiveMax = EffectiveMaxLines(maxLines);
        var cap = Cap(lines.Count, effectiveMax, expanded);
        var windowed = Windowed(lines.Count, totalLines);
        var status = WindowStatus(windowed, windowLabel, lines.Count, totalLines);
        var gutterDigits = GutterDigits(lines);

        return new ReadBlockView(
            CopyText(lines),
            CopyEnabled(lines.Count),
            StatusVisible(status),
            status,
            gutterDigits,
            GutterVarName,
            GutterVarValue(gutterDigits),
            DataReadValue,
            DataCodeWrapValue(wrapped),
            UseCustomClass(className),
            cap.Hidden,
            cap.Capped,
            cap.HeadLines,
            cap.TailLines,
            FoldVisible(cap.Hidden));
    }
}
