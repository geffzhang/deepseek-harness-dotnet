namespace Dsh.Tools.Tests;

/// <summary>
/// numstat 解析判据（上游 <c>deliverables/workspace-changes/tests/numstat.spec.ts</c> 4 条全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 文件名可能含 tab。</b> 只有前两个 tab 是字段分隔符——判据专门钉
/// <c>a\tb.txt</c> 与重命名里的 <c>old\tx</c>/<c>new\ty</c>。
/// </remarks>
public sealed class NumstatParserTests
{
    [Fact]
    public void ReadsPlainBinaryAndRenameRecords()
    {
        var output = string.Join('\0',
            "3\t1\tsrc/a.ts", "-\t-\timg.png", "2\t0\t", "old.txt", "new.txt", "");

        var entries = NumstatParser.Parse(output);

        Assert.Equal(
            [
                new NumstatEntry("src/a.ts", null, 3, 1, false),
                new NumstatEntry("img.png", null, 0, 0, true),
                new NumstatEntry("new.txt", "old.txt", 2, 0, false),
            ],
            entries);
    }

    [Fact]
    public void ReturnsNothingForEmptyOutput()
    {
        Assert.Empty(NumstatParser.Parse(string.Empty));
    }

    [Fact]
    public void RejectsOutputWithoutAFinalTerminatorOrWithMalformedRecords()
    {
        Assert.Contains("NUL-terminated", Assert.Throws<FormatException>(
            () => NumstatParser.Parse("1\t1\ta.txt")).Message, StringComparison.Ordinal);
        Assert.Contains("malformed numstat record", Assert.Throws<FormatException>(
            () => NumstatParser.Parse("garbage\0")).Message, StringComparison.Ordinal);
        Assert.Contains("rename", Assert.Throws<FormatException>(
            () => NumstatParser.Parse("1\t0\t\0old.txt\0")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsTabsInsideAFileName()
    {
        var output = string.Join('\0', "1\t0\ta\tb.txt", "2\t0\t", "old\tx", "new\ty", "");

        Assert.Equal(
            [
                new NumstatEntry("a\tb.txt", null, 1, 0, false),
                new NumstatEntry("new\ty", "old\tx", 2, 0, false),
            ],
            NumstatParser.Parse(output));

        Assert.Contains("malformed numstat record", Assert.Throws<FormatException>(
            () => NumstatParser.Parse("1\ta.txt\0")).Message, StringComparison.Ordinal);
        Assert.Contains("malformed numstat record", Assert.Throws<FormatException>(
            () => NumstatParser.Parse("garbage\0")).Message, StringComparison.Ordinal);
    }
}
