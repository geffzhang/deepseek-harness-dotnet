namespace Dsh.Infra;

/// <summary>tool-str-replace-editor 的参数与匹配纯规则。</summary>
public static class StrReplaceEditorRules
{
    /// <summary>按首次出现逐个收集非重叠匹配偏移；调用方保证 search 非空。</summary>
    public static IReadOnlyList<int> MatchOffsets(string content, string search)
    {
        ArgumentException.ThrowIfNullOrEmpty(search);
        var offsets = new List<int>();
        var offset = 0;
        while (true)
        {
            var match = content.IndexOf(search, offset, StringComparison.Ordinal);
            if (match < 0) return offsets;
            offsets.Add(match);
            offset = match + search.Length;
        }
    }

    /// <summary>把每个偏移映射到 1 起始行号；只数 LF，不把 CR 当换行。</summary>
    public static IReadOnlyList<int> LineNumbersAt(string content, IReadOnlyList<int> offsets)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(offsets);
        var lines = new List<int>(offsets.Count);
        var line = 1;
        var cursor = 0;
        foreach (var offset in offsets)
        {
            while (cursor < offset)
            {
                if (content[cursor] == '\n') line += 1;
                cursor += 1;
            }
            lines.Add(line);
        }
        return lines;
    }

    /// <summary>按 JS 的 UTF-16 码元顺序比较，不用文化相关比较。</summary>
    public static int CompareCodepoints(string left, string right) =>
        string.CompareOrdinal(left, right) switch
        {
            < 0 => -1,
            > 0 => 1,
            _ => 0,
        };

    /// <summary>必填参数：缺席与显式空串是两条不同错误。</summary>
    public static string RequiredForCommand(string? value, string parameter, string command, bool allowEmpty = true)
    {
        if (value is null)
            throw new ArgumentException($"Parameter `{parameter}` is required for command: {command}");
        if (!allowEmpty && value.Length == 0)
            throw new ArgumentException($"Parameter `{parameter}` is empty for command: {command}");
        return value;
    }
}
