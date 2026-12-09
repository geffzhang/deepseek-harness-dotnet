namespace Dsh.Infra;

/// <summary>mdast 位置点在追加文本后的推进结果。</summary>
public sealed record SourcePoint(int Line, int Column, int Offset);

/// <summary>未闭合围栏的增量前沿助手：完成行切点与位置推进。</summary>
public static class FenceFrontierRules
{
    /// <summary>非空可提交前缀末尾的精确行终止符；没有时回退成 LF。</summary>
    public static string TrailingLineTerminator(string text)
    {
        if (text.EndsWith("\r\n", StringComparison.Ordinal)) return "\r\n";
        return text.EndsWith('\r') ? "\r" : "\n";
    }

    /// <summary>最后一条已完成行之前的源码长度；未完成的尾行留在当前片段里。</summary>
    public static int CommittableLinePrefixLength(string text)
    {
        var previousEnd = 0;
        var end = 0;
        for (var index = 0; index < text.Length; index += 1)
        {
            var value = text[index];
            if (value == '\n')
            {
                previousEnd = end;
                end = index + 1;
                continue;
            }
            if (value != '\r' || index + 1 >= text.Length) continue;
            if (text[index + 1] == '\n') index += 1;
            previousEnd = end;
            end = index + 1;
        }
        return previousEnd;
    }

    /// <summary>任一逻辑行上是 CommonMark 闭合围栏时为真；缩进最多三格，余下只能是空格或制表符。</summary>
    public static bool ContainsClosingFence(string text, char marker, int markerLength)
    {
        var start = 0;
        while (start <= text.Length)
        {
            var end = start;
            while (end < text.Length && text[end] != '\n' && text[end] != '\r') end += 1;
            var line = text[start..end];

            var indent = 0;
            while (indent < 3 && indent < line.Length && line[indent] == ' ') indent += 1;
            var run = indent;
            while (run < line.Length && line[run] == marker) run += 1;
            if (run - indent >= markerLength && IsBlank(line[run..])) return true;
            if (end == text.Length) return false;
            start = text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n'
                ? end + 2
                : end + 1;
        }
        return false;
    }

    /// <summary>跨一次追加推进位置；被拆成两次写入的 CRLF 只算一条换行。</summary>
    public static SourcePoint AdvancePoint(SourcePoint point, string appended, bool precededByCarriageReturn)
    {
        var line = point.Line;
        var column = point.Column;
        var afterCarriageReturn = precededByCarriageReturn;
        foreach (var value in appended)
        {
            if (value == '\n')
            {
                if (!afterCarriageReturn) line += 1;
                column = 1;
                afterCarriageReturn = false;
                continue;
            }
            if (value == '\r')
            {
                line += 1;
                column = 1;
                afterCarriageReturn = true;
                continue;
            }
            column += 1;
            afterCarriageReturn = false;
        }
        return new SourcePoint(line, column, point.Offset + appended.Length);
    }

    private static bool IsBlank(string value)
    {
        foreach (var character in value)
        {
            if (character is not (' ' or '\t')) return false;
        }
        return true;
    }
}
