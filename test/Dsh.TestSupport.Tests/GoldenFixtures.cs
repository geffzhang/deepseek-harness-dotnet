namespace Dsh.TestSupport.Tests;

using System.Text;

/// <summary>读取 `golden/session-snapshot/` 下的上游样本。</summary>
internal static class GoldenFixtures
{
    /// <summary>golden 根目录（测试产出目录下的副本）。</summary>
    internal static string Root { get; } =
        Path.Combine(AppContext.BaseDirectory, "golden", "session-snapshot");

    /// <summary>按相对路径读取一个样本，保留原始文本（含行尾）。</summary>
    /// <param name="relativePath">以 <c>/</c> 分隔的相对路径。</param>
    /// <returns>文件全文。</returns>
    /// <exception cref="FileNotFoundException">样本不在产出目录里。</exception>
    internal static string Read(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);

        var full = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(full))
        {
            throw new FileNotFoundException($"golden fixture not found: {relativePath}", full);
        }

        // ReadAllText 会剥 BOM；上游样本无 BOM（node 写的），所以结果就是原始字节的文本视图。
        return File.ReadAllText(full);
    }

    /// <summary>枚举全部样本的相对路径（以 <c>/</c> 分隔，已排序）。</summary>
    /// <returns>相对路径列表。</returns>
    internal static IReadOnlyList<string> All()
    {
        var paths = new List<string>();
        foreach (var full in Directory.GetFiles(Root, "*.jsonl", SearchOption.AllDirectories))
        {
            paths.Add(Path.GetRelativePath(Root, full).Replace(Path.DirectorySeparatorChar, '/'));
        }

        paths.Sort(StringComparer.Ordinal);
        return paths;
    }
}

/// <summary>按行比对文本的断言辅助。</summary>
/// <remarks>
/// 不用 <c>Assert.Equal</c> 直接比整篇：归一化的差异几乎总是"某一行某一列开始分叉"，
/// 整篇 diff 会把真正的原因埋在几百行之后。这里定位到<b>第一条</b>不同的行，
/// 并给出首个不同字符的位置与上下文窗口——后面通常是级联，不看也罢。
/// </remarks>
internal static class TextAssert
{
    private const int WindowRadius = 60;

    /// <summary>断言两段文本逐字节相同，失败时报告第一处差异的行号与列号。</summary>
    /// <param name="expected">期望文本。</param>
    /// <param name="actual">实际文本。</param>
    /// <param name="context">用于定位的描述（通常是样本相对路径）。</param>
    public static void EqualByLines(string expected, string actual, string context)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);

        if (string.Equals(expected, actual, StringComparison.Ordinal))
        {
            return;
        }

        var expectedLines = expected.Split('\n');
        var actualLines = actual.Split('\n');
        var report = new StringBuilder();
        report.Append(context).Append(": expected ").Append(expectedLines.Length)
            .Append(" lines, got ").Append(actualLines.Length).AppendLine();

        var limit = Math.Min(expectedLines.Length, actualLines.Length);
        for (var index = 0; index < limit; index++)
        {
            if (string.Equals(expectedLines[index], actualLines[index], StringComparison.Ordinal))
            {
                continue;
            }

            var column = FirstDifference(expectedLines[index], actualLines[index]);
            report.Append("first difference at line ").Append(index + 1)
                .Append(", column ").Append(column + 1).AppendLine();
            report.Append("  expected: ").AppendLine(Window(expectedLines[index], column));
            report.Append("  actual  : ").AppendLine(Window(actualLines[index], column));
            Assert.Fail(report.ToString());
        }

        if (expectedLines.Length != actualLines.Length)
        {
            var extra = expectedLines.Length > actualLines.Length
                ? $"missing line {limit + 1}: {Window(expectedLines[limit], 0)}"
                : $"unexpected line {limit + 1}: {Window(actualLines[limit], 0)}";
            report.AppendLine(extra);
        }

        Assert.Fail(report.ToString());
    }

    private static int FirstDifference(string expected, string actual)
    {
        var limit = Math.Min(expected.Length, actual.Length);
        for (var index = 0; index < limit; index++)
        {
            if (expected[index] != actual[index])
            {
                return index;
            }
        }

        return limit;
    }

    private static string Window(string line, int column)
    {
        var start = Math.Max(0, column - WindowRadius);
        var length = Math.Min(line.Length - start, WindowRadius * 2);
        var slice = line.Substring(start, length);
        var marker = start > 0 ? "…" : string.Empty;
        var tail = start + length < line.Length ? "…" : string.Empty;
        return $"[{line.Length} chars] {marker}{slice}{tail}";
    }
}
