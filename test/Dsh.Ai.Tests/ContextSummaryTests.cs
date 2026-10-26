namespace Dsh.Ai.Tests;

/// <summary>`notice` 那句话的截断规则（上游 `boundContextSummary`）。</summary>
/// <remarks>
/// <b>为什么这一条值得单独测。</b> 截断的**位置**是肉眼看不出来的：119 与 120 只差一个字符，
/// 而"省略号占掉最后一个位置"这种写法（<c>slice(0, 119) + '…'</c>）与"截到 120 再加省略号"
/// 得到的东西长度不同，写进日志就是不同的字节。所以这里逐个边界断死。
/// </remarks>
public sealed class ContextSummaryTests
{
    [Fact]
    public void LeavesAShortSummaryUntouched()
    {
        Assert.Equal("two tools failed", ContextSummaries.Bound("two tools failed"));
    }

    [Fact]
    public void LeavesASummaryAtTheBoundUntouched()
    {
        var summary = new string('a', ContextSummaries.SummaryMaxChars);
        Assert.Equal(summary, ContextSummaries.Bound(summary));
    }

    /// <summary>超出时**省略号占掉最后一个位置**，总数仍然是 120。</summary>
    [Fact]
    public void TruncatesToTheBoundAndReplacesTheLastPositionWithAnEllipsis()
    {
        var summary = new string('a', ContextSummaries.SummaryMaxChars + 1);
        var bounded = ContextSummaries.Bound(summary);

        Assert.Equal(ContextSummaries.SummaryMaxChars, bounded.Length);
        Assert.Equal(new string('a', ContextSummaries.SummaryMaxChars - 1) + "…", bounded);
    }

    /// <summary>截断点可以落在代理对中间，**得到的孤立代理也照抄**（那是上游会写出的字节）。</summary>
    /// <remarks>
    /// "修好"它（往回退一格）会让本仓产出的日志与上游不可比，而这条字符串是要落盘的。
    /// 真要改，得两侧一起改——所以这里把它钉成**预期**，而不是悄悄绕过。
    /// </remarks>
    [Fact]
    public void MayCutASurrogatePairInHalf()
    {
        // 前 118 个码元是 'a'，第 119/120 个是一个两码元字符：截到 119 就正好切开它。
        // （第一版写成 119 个 'a'，切点落在字符**前面**，切不出孤立代理——期望值是按直觉写的，不是按码元数数的。）
        var summary = new string('a', ContextSummaries.SummaryMaxChars - 2) + "\U0001F600extra";
        var bounded = ContextSummaries.Bound(summary);

        Assert.Equal(ContextSummaries.SummaryMaxChars, bounded.Length);
        Assert.True(char.IsHighSurrogate(bounded[^2]));
        Assert.Equal('…', bounded[^1]);
    }
}
