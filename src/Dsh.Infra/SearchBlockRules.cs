namespace Dsh.Infra;

/// <summary>搜索结果的两种卡片形态。</summary>
public enum SearchBlockKind
{
    /// <summary>扁平路径列表。</summary>
    Paths,

    /// <summary>按文件分组的匹配行。</summary>
    Matches,
}

/// <summary>一条 1-based 行号的匹配行。</summary>
/// <param name="LineNumber">文件内从 1 开始的行号。</param>
/// <param name="Line">工具原样给出的行文本。</param>
public sealed record SearchLineMatch(int LineNumber, string Line);

/// <summary>一个文件的匹配组，按首次出现顺序保留。</summary>
public sealed record SearchFileGroup(string Path, IReadOnlyList<SearchLineMatch> Matches);

/// <summary>SearchBlock 的两种输入形状；未使用的那一侧为空集合。</summary>
public sealed record SearchBlockData(
    SearchBlockKind Kind,
    IReadOnlyList<string> Paths,
    IReadOnlyList<SearchFileGroup> Files)
{
    /// <summary>构造扁平路径结果。</summary>
    public static SearchBlockData ForPaths(params string[] paths) => new(SearchBlockKind.Paths, paths, []);

    /// <summary>构造分组匹配结果。</summary>
    public static SearchBlockData ForMatches(params SearchFileGroup[] files) =>
        new(SearchBlockKind.Matches, [], files);
}

/// <summary>展平后的渲染行。</summary>
public abstract record SearchRow;

/// <summary>路径卡片的一行。</summary>
public sealed record SearchPathRow(string Path) : SearchRow;

/// <summary>匹配卡片的文件头行，折叠时仍保留。</summary>
public sealed record SearchFileRow(string Path, int Count, int Index, bool Collapsed) : SearchRow;

/// <summary>展开文件下的匹配行；Key 只在本文件内唯一。</summary>
public sealed record SearchMatchRow(
    int LineNumber,
    string Line,
    string Key,
    int FileIndex) : SearchRow;

/// <summary>高度上限切片后的可见行与隐藏计数。</summary>
public sealed record SearchVisibleRows(
    IReadOnlyList<SearchRow> Head,
    SearchFileRow? TailHeader,
    IReadOnlyList<SearchRow> Tail,
    int Hidden,
    bool Capped);

/// <summary>
/// SearchBlock 的纯规则：复制文本、保留计数、摘要参数、行投影与高度上限切片。
/// 不含 React 渲染、剪贴板与本地化文案。
/// </summary>
public static class SearchBlockRules
{
    /// <summary>复制完整结构化结果，不受折叠与高度上限影响。</summary>
    public static string CopyText(SearchBlockData data)
    {
        if (data.Kind == SearchBlockKind.Paths)
        {
            return string.Join('\n', data.Paths);
        }

        var groups = data.Files.Select(file => string.Join(
            '\n',
            [file.Path, .. file.Matches.Select(match => $"{match.LineNumber}: {match.Line}")]));
        return string.Join("\n\n", groups);
    }

    /// <summary>保留的结果数：路径数或匹配行数；文件头不计数。</summary>
    public static int ShownCount(SearchBlockData data) => data.Kind == SearchBlockKind.Paths
        ? data.Paths.Count
        : data.Files.Sum(file => file.Matches.Count);

    /// <summary>把两种卡片形状交给调用方的本地化摘要函数。</summary>
    public static string FormatSummary(
        SearchBlockData data,
        int total,
        bool truncated,
        Func<int, int, bool, string> pathsSummary,
        Func<int, int, int, bool, string> matchesSummary)
    {
        var shown = ShownCount(data);
        return data.Kind == SearchBlockKind.Paths
            ? pathsSummary(shown, total, truncated)
            : matchesSummary(shown, total, data.Files.Count, truncated);
    }

    /// <summary>展平成渲染行；折叠的文件只留表头，行键按文件下标与行号生成。</summary>
    public static IReadOnlyList<SearchRow> ToRows(SearchBlockData data, IReadOnlySet<int> collapsed)
    {
        if (data.Kind == SearchBlockKind.Paths)
        {
            return data.Paths.Select((path, index) => (SearchRow)new SearchPathRow(path)).ToArray();
        }

        var rows = new List<SearchRow>();
        for (var index = 0; index < data.Files.Count; index += 1)
        {
            var file = data.Files[index];
            var isCollapsed = collapsed.Contains(index);
            rows.Add(new SearchFileRow(file.Path, file.Matches.Count, index, isCollapsed));
            if (isCollapsed) continue;
            foreach (var match in file.Matches)
            {
                rows.Add(new SearchMatchRow(match.LineNumber, match.Line, $"{index}:{match.LineNumber}", index));
            }
        }

        return rows;
    }

    /// <summary>不同行类型的键带各自前缀，不互相碰撞。</summary>
    public static string RowKey(SearchRow row) => row switch
    {
        SearchMatchRow match => "match:" + match.Key,
        SearchFileRow file => "file:" + file.Index,
        SearchPathRow path => "path:" + path.Path,
        _ => throw new ArgumentOutOfRangeException(nameof(row)),
    };

    /// <summary>
    /// 按 head/tail 上限切片；tail 从文件中途开始时补回所属表头，
    /// 补回的表头占一个 tail 槽，hidden 仍是总行数减 maxLines。
    /// </summary>
    public static SearchVisibleRows VisibleSlice(IReadOnlyList<SearchRow> rows, int maxLines, bool expanded)
    {
        var metrics = HeadTailCapRules.Of(rows.Count, maxLines, expanded);
        if (!metrics.Capped)
        {
            return new SearchVisibleRows([.. rows], null, [], metrics.Hidden, false);
        }

        var head = rows.Take(metrics.HeadLines).ToArray();
        var naturalTail = metrics.TailLines == 0
            ? []
            : rows.Skip(rows.Count - metrics.TailLines).ToArray();

        SearchFileRow? tailHeader = null;
        if (naturalTail.Length > 0 && naturalTail[0] is SearchMatchRow lead
            && !head.OfType<SearchFileRow>().Any(file => file.Index == lead.FileIndex))
        {
            tailHeader = rows.OfType<SearchFileRow>().FirstOrDefault(file => file.Index == lead.FileIndex);
        }

        var tail = tailHeader is null ? naturalTail : naturalTail.Skip(1).ToArray();
        return new SearchVisibleRows(head, tailHeader, tail, metrics.Hidden, true);
    }
}
