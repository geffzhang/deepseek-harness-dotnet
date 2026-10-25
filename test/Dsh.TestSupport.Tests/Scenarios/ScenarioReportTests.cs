namespace Dsh.TestSupport.Tests.Scenarios;

using Dsh.TestSupport.Json;
using Dsh.TestSupport.Scenarios;

/// <summary>
/// 场景报告的机读形状：守判据④的"可机读"那一半。
/// </summary>
/// <remarks>
/// 这一组断言的是**文本形状**，不是对象字段。理由是报告本身就是交付物：
/// 一份"对象里对、落盘后不对"的报告在回归里等于没写。所以多数用例最后都落回 <see cref="ScenarioReport.ToJsonl"/>。
/// </remarks>
public sealed class ScenarioReportTests
{
    [Fact]
    public void ToJsonl_WhenNoChecks_ShouldEmitOnlyHeaderAndVerdict()
    {
        var report = new ScenarioReport("empty", "headless/none.jsonl");

        var lines = SplitLines(report.ToJsonl());

        // 头 + 判定 + 末尾换行留下的空串。
        Assert.Equal(3, lines.Length);
        Assert.Equal("""{"type":"scenario","id":"empty","source":"headless/none.jsonl"}""", lines[0]);
        Assert.Equal(
            """{"type":"verdict","status":"skipped","total":0,"passed":0,"failed":0,"skipped":0}""",
            lines[1]);
        Assert.Equal(string.Empty, lines[2]);
    }

    [Fact]
    public void Status_WhenNothingRan_ShouldNotClaimPassed()
    {
        // 空报告与"全跳过"都是"什么都没验"。判成 passed 就是最标准的假绿：
        // 它在 CI 里和"验过且通过"长得一模一样。
        Assert.Equal(ScenarioCheckStatus.Skipped, new ScenarioReport("empty", "s").Status);

        var skippedOnly = new ScenarioReport("skipped", "s")
            .Add(ScenarioCheck.Skipped("chunks", "no expected stream"));
        Assert.Equal(ScenarioCheckStatus.Skipped, skippedOnly.Status);

        var oneReal = new ScenarioReport("real", "s")
            .Add(ScenarioCheck.Skipped("chunks", "no expected stream"))
            .Add(ScenarioCheck.Passed("consumed"));
        Assert.Equal(ScenarioCheckStatus.Passed, oneReal.Status);
    }

    [Fact]
    public void Status_WhenOneCheckFails_ShouldBeFailedEvenIfOthersPass()
    {
        var report = new ScenarioReport("mixed", "s")
            .Add(ScenarioCheck.Passed("a"))
            .Add(ScenarioCheck.Failed("b", ScenarioLocation.Call(1), "x", "y"))
            .Add(ScenarioCheck.Passed("c"));

        Assert.Equal(ScenarioCheckStatus.Failed, report.Status);
        Assert.Equal(1, report.FailedCount);
    }

    [Fact]
    public void ToJsonl_WhenFieldIsAbsent_ShouldNotPadNull()
    {
        var report = new ScenarioReport("shape", "s")
            .Add(ScenarioCheck.Failed("count", ScenarioLocation.Call(2), "3", "4"))
            .Add(ScenarioCheck.Skipped("contents", "length already differs"));

        var lines = SplitLines(report.ToJsonl());

        // 失败行：有 location / expected / actual，没有 message。
        Assert.Equal(
            """{"type":"check","name":"count","status":"failed","location":{"kind":"call","index":2},"expected":"3","actual":"4"}""",
            lines[1]);

        // 跳过行：只有 message。**不能**出现 "expected":null —— 多出来的 null 是噪声，
        // 而且"字段缺失"与"字段为 null"在读报告的人眼里是两种意思。
        Assert.Equal(
            """{"type":"check","name":"contents","status":"skipped","message":"length already differs"}""",
            lines[2]);
        Assert.DoesNotContain("null", report.ToJsonl(), StringComparison.Ordinal);
    }

    [Fact]
    public void ToJsonl_ShouldKeepChecksInInsertionOrder()
    {
        // 排序看着"更规范"，但会把"检查顺序变了"这个真实信号抹掉。
        var report = new ScenarioReport("order", "s")
            .Add(ScenarioCheck.Passed("zeta"))
            .Add(ScenarioCheck.Passed("alpha"))
            .Add(ScenarioCheck.Passed("mike"));

        var names = SplitLines(report.ToJsonl())
            .Where(line => line.Contains("\"type\":\"check\"", StringComparison.Ordinal))
            .Select(line => ((JsonObject)JsonValue.Parse(line)).GetString("name"))
            .ToArray();

        Assert.Equal(new[] { "zeta", "alpha", "mike" }, names);
    }

    [Fact]
    public void ToJsonl_WhenRepeated_ShouldBeByteIdentical()
    {
        // 报告里只要有一个会变的东西（时钟、耗时、GUID、字典枚举顺序），
        // "回归"就退化成"每次都是新的"。这条是判据④"可回归"的最小守门。
        var report = new ScenarioReport("stable", "headless/a.jsonl")
            .Add(ScenarioCheck.Passed("a"))
            .Add(ScenarioCheck.Failed("b", ScenarioLocation.Chunk(7), "x", "y", "boom"));

        Assert.Equal(report.ToJsonl(), report.ToJsonl(), StringComparer.Ordinal);
    }

    [Fact]
    public void ToJsonl_ShouldEndWithExactlyOneLineFeed()
    {
        var text = new ScenarioReport("lf", "s").Add(ScenarioCheck.Passed("a")).ToJsonl();

        Assert.EndsWith("\n", text, StringComparison.Ordinal);
        Assert.False(text.EndsWith("\n\n", StringComparison.Ordinal));
        Assert.DoesNotContain('\r', text);
    }

    [Fact]
    public void Constructor_WhenSourceIsAbsolutePath_ShouldStillAcceptItVerbatim()
    {
        // 不在这里拦绝对路径：拦在构造里会让"本地排查时临时跑一下"变得很别扭。
        // 报告的可重定位性由 golden 比对负责——绝对路径一旦进 golden，比对必然失败。
        var report = new ScenarioReport("abs", @"E:\GitHub\deepseek-harness\tests\a.jsonl");

        Assert.Contains(@"E:\\GitHub", report.ToJsonl(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("call")]
    [InlineData("chunk")]
    [InlineData("event")]
    [InlineData("line")]
    public void ToJsonl_ShouldRenderEveryLocationKind(string kind)
    {
        var location = kind switch
        {
            "call" => ScenarioLocation.Call(1),
            "chunk" => ScenarioLocation.Chunk(1),
            "event" => ScenarioLocation.Event(1),
            _ => ScenarioLocation.Line(1),
        };

        var text = new ScenarioReport("loc", "s")
            .Add(ScenarioCheck.Failed("x", location, "a", "b"))
            .ToJsonl();

        Assert.Contains($$"""{"kind":"{{kind}}","index":1}""", text, StringComparison.Ordinal);
    }

    internal static string[] SplitLines(string text) => text.Split('\n');
}
