namespace Dsh.Infra;

/// <summary>DiffBlock 扁平化后的行角色。</summary>
public enum DiffRowKind
{
    Path,
    Del,
    Add,
    Context,
    Gap,
}

/// <summary>一行 diff 显示文本及其角色。</summary>
public sealed record DiffBlockRow(DiffRowKind Kind, string Text);

/// <summary>
/// DiffBlock 的行结构纯规则：行分类与去标记、path/gap 头、复制文本前缀、
/// 空卡片门与折叠头尾算术。§941 的 diffTotals/有界 Myers 不在此重实现；
/// 不含 React、FoldToggle、CodeToolbar、剪贴板与 CSS。
/// </summary>
public static class DiffBlockRules
{
    /// <summary>上游先判 '-' 再判 '+'，因此 "-+x" 仍算删除行。</summary>
    public static DiffRowKind ClassifyLine(string line) =>
        line.StartsWith('-') ? DiffRowKind.Del
        : line.StartsWith('+') ? DiffRowKind.Add
        : DiffRowKind.Context;

    /// <summary>hunk 行去掉首字符标记；空行保持空串。</summary>
    public static string RowText(string line) => line.Length == 0 ? string.Empty : line[1..];

    /// <summary>换文件写 path 头，同文件下一段写 gap。</summary>
    public static DiffRowKind HeaderKind(string path, string? previousPath) =>
        path != previousPath ? DiffRowKind.Path : DiffRowKind.Gap;

    /// <summary>复制文本里删除/新增/上下文各有固定前缀，path/gap 原样。</summary>
    public static string CopyPrefix(DiffRowKind kind) => kind switch
    {
        DiffRowKind.Del => "- ",
        DiffRowKind.Add => "+ ",
        DiffRowKind.Context => "  ",
        DiffRowKind.Path => string.Empty,
        DiffRowKind.Gap => string.Empty,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>复制包含折叠行的完整 diff，用单个换行连接。</summary>
    public static string CopyText(IEnumerable<DiffBlockRow> rows) =>
        string.Join("\n", rows.Select(row => CopyPrefix(row.Kind) + row.Text));

    /// <summary>没有任何行就不渲染卡片。</summary>
    public static bool HasRows(int rowCount) => rowCount > 0;

    /// <summary>超出上限的行数；非正数表示无需折叠。</summary>
    public static int Hidden(int rowCount, int maxLines) => rowCount - maxLines;

    /// <summary>有隐藏行且用户未展开时才折叠。</summary>
    public static bool Capped(int hidden, bool expanded) => hidden > 0 && !expanded;

    /// <summary>折叠后头部取偶数上限的一半向上取整。</summary>
    public static int HeadLines(int maxLines) => (maxLines + 1) / 2;

    /// <summary>尾部是上限减去头部，保证头尾之和等于上限。</summary>
    public static int TailLines(int maxLines) => maxLines - HeadLines(maxLines);
}
