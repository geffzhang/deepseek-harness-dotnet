namespace Dsh.Desktop.Host.Tests;

using Dsh.Infra;

public sealed class DesktopTimelineVisualProjectionTests
{
    [Fact]
    public void T2592NonStreamRowsKeepTheirTextAndStyleToken()
    {
        var rows = new[]
        {
            new DesktopTimelineRow(1, "你：hi", DesktopTimelineRowKind.User),
            new DesktopTimelineRow(2, "调用 read", DesktopTimelineRowKind.Call),
            new DesktopTimelineRow(3, "审批：read → AllowedOnce", DesktopTimelineRowKind.ApprovalResult),
            new DesktopTimelineRow(4, "失败（Boom）：bad", DesktopTimelineRowKind.Failed),
            new DesktopTimelineRow(5, "完成", DesktopTimelineRowKind.Done),
        };

        var visuals = DesktopTimelineVisualProjection.Project(rows);

        Assert.Equal(5, visuals.Count);
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, visuals.Select(row => row.TimelineIndex).ToArray());
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, visuals.Select(row => row.Sequence).ToArray());
        Assert.Equal("你：hi", visuals[0].Text);
        Assert.Equal("user", visuals[0].StyleToken);
        Assert.Equal("调用 read", visuals[1].Text);
        Assert.Equal("call", visuals[1].StyleToken);
        Assert.Equal("审批：read → AllowedOnce", visuals[2].Text);
        Assert.Equal("approval-result", visuals[2].StyleToken);
        Assert.Equal("失败（Boom）：bad", visuals[3].Text);
        Assert.Equal("failed", visuals[3].StyleToken);
        Assert.Equal("完成", visuals[4].Text);
        Assert.Equal("done", visuals[4].StyleToken);
    }

    [Fact]
    public void T2593StreamParagraphStaysOneStreamRow()
    {
        var visuals = DesktopTimelineVisualProjection.Project(
            new DesktopTimelineRow(7, "模型：hello", DesktopTimelineRowKind.Stream), 4);

        var row = Assert.Single(visuals);
        Assert.Equal(4, row.TimelineIndex);
        Assert.Equal(7, row.Sequence);
        Assert.Equal("模型：hello", row.Text);
        Assert.Equal(DesktopVisualRowKind.Stream, row.Kind);
        Assert.Equal("stream", row.StyleToken);
    }

    [Fact]
    public void T2594MarkdownBlocksBecomeDistinctVisualRows()
    {
        const string source = "# 标题\n\n```\nvar x=1;\n```\n\n> 引\n\n- 一\n- 二\n\n---";

        var visuals = DesktopTimelineVisualProjection.Project(
            new DesktopTimelineRow(2, "模型：" + source, DesktopTimelineRowKind.Stream), 1);

        Assert.Equal(5, visuals.Count);
        Assert.Equal(
            new[]
            {
                DesktopVisualRowKind.Heading, DesktopVisualRowKind.Code, DesktopVisualRowKind.Quote,
                DesktopVisualRowKind.List, DesktopVisualRowKind.Rule,
            },
            visuals.Select(row => row.Kind).ToArray());
        Assert.Equal(
            new[] { "heading", "code", "quote", "list", "rule" },
            visuals.Select(row => row.StyleToken).ToArray());
        Assert.Equal(
            new[] { "模型：标题", "var x=1;", "引", "一\n二", "───" },
            visuals.Select(row => row.Text).ToArray());
        Assert.All(visuals, row => Assert.Equal(1, row.TimelineIndex));
        Assert.All(visuals, row => Assert.Equal(2, row.Sequence));
    }

    [Fact]
    public void T2595StreamSourceStripsThePrefixOnlyOnce()
    {
        Assert.Equal("a模型：b", DesktopTimelineVisualProjection.StreamSource("模型：a模型：b"));
        Assert.Equal(string.Empty, DesktopTimelineVisualProjection.StreamSource("模型："));
        Assert.Null(DesktopTimelineVisualProjection.StreamSource("你：a"));
    }

    [Fact]
    public void T2596EmptyStreamStillShowsTheModelPrefix()
    {
        var visuals = DesktopTimelineVisualProjection.Project(
            new DesktopTimelineRow(0, "模型：", DesktopTimelineRowKind.Stream), 0);

        var row = Assert.Single(visuals);
        Assert.Equal("模型：", row.Text);
        Assert.Equal(DesktopVisualRowKind.Stream, row.Kind);
    }

    [Fact]
    public void T2597StreamingArmKeepsMathLiteralWhileSettledArmProjectsIt()
    {
        var streamRow = new DesktopTimelineRow(
            3, "模型：$$x$$", DesktopTimelineRowKind.Stream);

        var streaming = Assert.Single(DesktopTimelineVisualProjection.Project(streamRow, 0, MarkdownParseArm.Streaming));
        var settled = Assert.Single(DesktopTimelineVisualProjection.Project(streamRow, 0, MarkdownParseArm.Settled));

        Assert.Equal("模型：$$x$$", streaming.Text);
        Assert.Equal(DesktopVisualRowKind.Stream, streaming.Kind);
        Assert.Equal("模型：x", settled.Text);
        Assert.Equal(DesktopVisualRowKind.Math, settled.Kind);
        Assert.Equal("math", settled.StyleToken);
    }
}
