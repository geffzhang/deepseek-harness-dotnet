namespace Dsh.TestSupport.Tests.Scenarios;

using Dsh.TestSupport.Scenarios;

/// <summary>
/// 报告与 golden 的比对：差异必须落在"第几行 + 哪条检查"上。
/// </summary>
/// <remarks>
/// 只给行号，人还得去数第 37 行是什么；只给检查名，定位不到同一检查的上一次出现位置。
/// 这一组就是在钉住"两个一起给"。
/// </remarks>
public sealed class ScenarioReportComparerTests
{
    private const string Header = """{"type":"scenario","id":"x","source":"s"}""";
    private const string Alpha = """{"type":"check","name":"alpha","status":"passed"}""";
    private const string Beta = """{"type":"check","name":"beta","status":"passed"}""";
    private const string Gamma = """{"type":"check","name":"gamma","status":"passed"}""";
    private const string Verdict = """{"type":"verdict","status":"passed","total":2,"passed":2,"failed":0,"skipped":0}""";

    private static readonly string Golden = Report(Header, Alpha, Beta, Verdict);

    [Fact]
    public void Compare_WhenIdentical_ShouldMatch()
    {
        var diff = ScenarioReportComparer.Compare(Golden, Golden);

        Assert.True(diff.IsMatch);
        Assert.Equal(0, diff.LineNumber);
        Assert.Null(diff.CheckName);
        Assert.Equal("reports match", diff.Describe());
    }

    [Fact]
    public void Compare_WhenFirstLineDiffers_ShouldPointAtLineOneWithoutACheckName()
    {
        var actual = Report(Header.Replace("\"id\":\"x\"", "\"id\":\"y\"", StringComparison.Ordinal), Alpha, Beta, Verdict);

        var diff = ScenarioReportComparer.Compare(Golden, actual);

        Assert.False(diff.IsMatch);
        Assert.Equal(1, diff.LineNumber);

        // 场景头不是检查行，所以没有检查名可给。
        Assert.Null(diff.CheckName);
        Assert.Equal("line 1: expected " + Header + " but got " + actual.Split('\n')[0], diff.Describe());
    }

    [Fact]
    public void Compare_WhenMiddleCheckDiffers_ShouldNameThatCheck()
    {
        var actual = Golden.Replace(
            "\"name\":\"beta\",\"status\":\"passed\"",
            "\"name\":\"beta\",\"status\":\"failed\"",
            StringComparison.Ordinal);

        var diff = ScenarioReportComparer.Compare(Golden, actual);

        Assert.False(diff.IsMatch);
        Assert.Equal(3, diff.LineNumber);
        Assert.Equal("beta", diff.CheckName);
        Assert.Contains("check 'beta'", diff.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public void Compare_WhenCheckWasDroppedFromTheMiddle_ShouldStillLocateByLine()
    {
        var actual = Report(Header, Alpha, Verdict);

        var diff = ScenarioReportComparer.Compare(Golden, actual);

        Assert.False(diff.IsMatch);
        Assert.Equal(3, diff.LineNumber);

        // 实际行是判定行、期望行是检查行：取得到名字的那一侧。
        Assert.Equal("beta", diff.CheckName);
    }

    [Fact]
    public void Compare_WhenActualIsAStrictPrefix_ShouldSayEndOfReport()
    {
        var actual = Report(Header, Alpha);

        var diff = ScenarioReportComparer.Compare(Golden, actual);

        Assert.False(diff.IsMatch);
        Assert.Equal(3, diff.LineNumber);
        Assert.Equal(Beta, diff.Expected);
        Assert.Equal("<end of report>", diff.Actual);

        // 名字取自能解析的那一侧：实际行是"报告结束"，只有期望行能给出检查名。
        Assert.Equal("beta", diff.CheckName);
    }

    [Fact]
    public void Compare_WhenActualHasAnExtraLine_ShouldSayEndOfReportForTheExpectedSide()
    {
        var actual = Report(Header, Alpha, Beta, Verdict, Gamma);

        var diff = ScenarioReportComparer.Compare(Golden, actual);

        Assert.False(diff.IsMatch);
        Assert.Equal(5, diff.LineNumber);
        Assert.Equal("<end of report>", diff.Expected);
        Assert.Equal(Gamma, diff.Actual);

        // 多出来的那行本身是检查行，所以能给名字。
        Assert.Equal("gamma", diff.CheckName);
    }

    [Fact]
    public void Compare_WhenKeyOrderChanges_ShouldStillReportADifference()
    {
        // 按语义比会把这条放过——而键顺序是 JSON.stringify 契约的一部分，必须算差异。
        var actual = Report(
            """{"type":"scenario","source":"s","id":"x"}""",
            Alpha,
            Beta,
            Verdict);

        Assert.False(ScenarioReportComparer.Compare(Golden, actual).IsMatch);
    }

    [Fact]
    public void Compare_WhenLineIsNotJson_ShouldNotThrow()
    {
        // 比对失败时**不能**因为解析问题再抛一个异常：那会把真正的差异盖掉。
        var actual = Report(Header, "not json at all", Beta, Verdict);

        var diff = ScenarioReportComparer.Compare(Golden, actual);

        Assert.False(diff.IsMatch);
        Assert.Equal(2, diff.LineNumber);
        Assert.Contains("not json at all", diff.Describe(), StringComparison.Ordinal);

        // 实际行解析不了，名字就从期望行取——"这条检查坏了"比"某行坏了"有用得多。
        Assert.Equal("alpha", diff.CheckName);
    }

    [Fact]
    public void Compare_WhenOnlyTrailingNewlineDiffers_ShouldReportADifference()
    {
        // 末尾换行是字节，不是格式噪声：报告要能逐字节比。
        var diff = ScenarioReportComparer.Compare(Golden, Golden.TrimEnd('\n'));

        Assert.False(diff.IsMatch);
        Assert.Equal(4, diff.LineNumber);
        Assert.Equal("<4 lines, ends with LF>", diff.Expected);
        Assert.Equal("<4 lines, no trailing LF>", diff.Actual);
    }

    /// <summary>按 <see cref="ScenarioReport.ToJsonl"/> 的约定拼出 NDJSON 文本。</summary>
    private static string Report(params string[] lines) => string.Concat(lines.Select(line => line + "\n"));
}
