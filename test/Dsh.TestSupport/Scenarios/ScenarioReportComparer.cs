namespace Dsh.TestSupport.Scenarios;

using Dsh.TestSupport.Json;

/// <summary>报告与 golden 之间的差异。</summary>
/// <param name="IsMatch">是否完全一致。</param>
/// <param name="LineNumber">第一处差异的行号（1 起始）；一致时为 0。</param>
/// <param name="CheckName">该行若是检查行，它的名字；否则为 <see langword="null"/>。</param>
/// <param name="Expected">期望行。</param>
/// <param name="Actual">实际行。</param>
public sealed record ScenarioReportDiff(
    bool IsMatch,
    int LineNumber,
    string? CheckName,
    string? Expected,
    string? Actual)
{
    /// <summary>一致时用的空差异。</summary>
    public static ScenarioReportDiff Match { get; } = new(true, 0, null, null, null);

    /// <summary>把差异渲染成一句能直接贴进失败消息的话。</summary>
    /// <returns>描述文本。</returns>
    public string Describe()
    {
        if (IsMatch)
        {
            return "reports match";
        }

        var where = CheckName is null
            ? $"line {LineNumber}"
            : $"line {LineNumber} (check '{CheckName}')";
        return $"{where}: expected {Expected} but got {Actual}";
    }
}

/// <summary>
/// 报告与 golden 的比对。
/// </summary>
/// <remarks>
/// <para>
/// 按行比而不是解析后比。理由是**报告本身就是产物**：一旦开始"按语义比"，
/// 键顺序、字段增删、换行这些真实变化就都被忽略了——而它们恰恰是要守的东西。
/// </para>
/// <para>
/// 差异定位到行**且**尽量定位到检查名：只给行号，人还得去数；只给检查名，定位不到同一检查的
/// 上一次出现位置。两个一起给，才既好读又好改。
/// </para>
/// </remarks>
public static class ScenarioReportComparer
{
    /// <summary>比较两份报告文本。</summary>
    /// <param name="expected">golden 报告文本。</param>
    /// <param name="actual">本次生成的报告文本。</param>
    /// <returns>差异；一致时 <see cref="ScenarioReportDiff.IsMatch"/> 为 <see langword="true"/>。</returns>
    public static ScenarioReportDiff Compare(string expected, string actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);

        if (string.Equals(expected, actual, StringComparison.Ordinal))
        {
            return ScenarioReportDiff.Match;
        }

        var expectedLines = Lines(expected);
        var actualLines = Lines(actual);
        var limit = Math.Min(expectedLines.Count, actualLines.Count);

        for (var index = 0; index < limit; index++)
        {
            if (string.Equals(expectedLines[index], actualLines[index], StringComparison.Ordinal))
            {
                continue;
            }

            return new ScenarioReportDiff(
                false,
                index + 1,
                CheckNameOf(actualLines[index]) ?? CheckNameOf(expectedLines[index]),
                expectedLines[index],
                actualLines[index]);
        }

        // 前缀全同，只是行数不同：报告变长/变短本身就是差异。
        if (expectedLines.Count != actualLines.Count)
        {
            var expectedIsLonger = expectedLines.Count > actualLines.Count;
            var expectedLine = expectedIsLonger ? expectedLines[limit] : EndOfReport;
            var actualLine = expectedIsLonger ? EndOfReport : actualLines[limit];

            // 缺失/多余的那一行是知道的，所以名字也给得出来——硬塞 null 只会让人回头去数行。
            return new ScenarioReportDiff(
                false,
                limit + 1,
                CheckNameOf(expectedIsLonger ? expectedLine : actualLine),
                expectedLine,
                actualLine);
        }

        // 逐行全同、整串却不同：差别只可能在行终止符层面（本例最常见的是末尾少一个 LF）。
        // 这种情况**必须**报出来——报告的字节是产物，但行号定位不到它，所以两侧都改成描述性文本。
        return new ScenarioReportDiff(
            false,
            expectedLines.Count,
            null,
            DescribeLineTerminator(expectedLines.Count, expected),
            DescribeLineTerminator(actualLines.Count, actual));
    }

    private const string EndOfReport = "<end of report>";

    /// <summary>把报告文本切成行，并去掉换行结尾留下的空尾项。</summary>
    /// <param name="text">报告文本。</param>
    /// <returns>行列表。</returns>
    /// <remarks>
    /// 这一步不是格式化，而是**正确性**：NDJSON 以 LF 结尾时 <c>Split('\n')</c> 会多出一个空串，
    /// 那个空串会被当成"第 N 行是空的"，于是"期望比实际长一行"被误报成"第 N 行不同：某条检查 vs 空"。
    /// 定位错了，报告就白做了。
    /// </remarks>
    private static List<string> Lines(string text)
    {
        var lines = new List<string>(text.Split('\n'));
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }

    private static string DescribeLineTerminator(int lineCount, string text) =>
        text.EndsWith('\n')
            ? $"<{lineCount} lines, ends with LF>"
            : $"<{lineCount} lines, no trailing LF>";

    /// <summary>取出一行里的检查名；不是检查行则返回 <see langword="null"/>。</summary>
    /// <param name="line">报告中的一行。</param>
    /// <returns>检查名或 <see langword="null"/>。</returns>
    /// <remarks>
    /// 解析失败一律当作"没有名字"：报告比对失败时**不能**因为解析问题再抛一个异常，
    /// 那会把真正的差异信息盖掉。
    /// </remarks>
    private static string? CheckNameOf(string line)
    {
        try
        {
            return JsonValue.Parse(line) is JsonObject record
                   && record.GetString("type") == "check"
                ? record.GetString("name")
                : null;
        }
        catch (JsonParseException)
        {
            return null;
        }
    }
}
