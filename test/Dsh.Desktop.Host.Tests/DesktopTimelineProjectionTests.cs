namespace Dsh.Desktop.Host.Tests;

using Dsh.Session;
using Dsh.Tools;

public sealed class DesktopTimelineProjectionTests
{
    private static DesktopStreamEvent Envelope(long sequence, DesktopTurnEvent evt) => new(sequence, evt);

    [Fact]
    public void T2580BasicDescriptionsKeepUpstreamPunctuation()
    {
        Assert.Equal("你：你好", DesktopTimelineProjector.Describe(new DesktopTurnEvent.UserText("你好")));
        Assert.Equal(
            "开始（回合 3／步 7）",
            DesktopTimelineProjector.Describe(new DesktopTurnEvent.StreamStarted(3, 7)));
        Assert.Equal("模型：半句", DesktopTimelineProjector.Describe(new DesktopTurnEvent.TextDelta("半句")));
        Assert.Equal(
            "调用 read",
            DesktopTimelineProjector.Describe(new DesktopTurnEvent.ToolCall("read", "{}")));
    }

    [Fact]
    public void T2581ToolResultCardAndGenericBranchDiffer()
    {
        var card = new ToolResultView.ReadCard(
            "/tmp/ws/a.txt", 1,
            [new ReadFileLine(1, "hello"), new ReadFileLine(2, "world")],
            2);

        Assert.Equal(
            "读取 /tmp/ws/a.txt（2 行）",
            DesktopTimelineProjector.Describe(new DesktopTurnEvent.ToolResult("read", card)));
        Assert.Equal(
            "write 的结果",
            DesktopTimelineProjector.Describe(new DesktopTurnEvent.ToolResult("write", null)));
    }

    [Fact]
    public void T2582ApprovalAndTerminalDescriptionsAreVerbatim()
    {
        Assert.Equal(
            "待决：shell — need write（允许 / 拒绝）",
            DesktopTimelineProjector.Describe(new DesktopTurnEvent.ApprovalPending("", "shell", "need write", null)));
        Assert.Equal(
            "审批：shell → AllowedOnce",
            DesktopTimelineProjector.Describe(
                new DesktopTurnEvent.ApprovalResolved("", "shell", ApprovalOutcome.AllowedOnce)));
        Assert.Equal("完成", DesktopTimelineProjector.Describe(new DesktopTurnEvent.Completed()));
        Assert.Equal("已取消", DesktopTimelineProjector.Describe(new DesktopTurnEvent.Canceled()));
        Assert.Equal(
            "失败（Boom）：bad",
            DesktopTimelineProjector.Describe(new DesktopTurnEvent.Failed("Boom", "bad")));
    }

    [Fact]
    public void T2583EveryEventKindHasItsOwnRowKind()
    {
        Assert.Equal(DesktopTimelineRowKind.User, DesktopTimelineProjector.KindOf(new DesktopTurnEvent.UserText("x")));
        Assert.Equal(DesktopTimelineRowKind.Step, DesktopTimelineProjector.KindOf(new DesktopTurnEvent.StreamStarted(1, 1)));
        Assert.Equal(DesktopTimelineRowKind.Stream, DesktopTimelineProjector.KindOf(new DesktopTurnEvent.TextDelta("x")));
        Assert.Equal(DesktopTimelineRowKind.Call, DesktopTimelineProjector.KindOf(new DesktopTurnEvent.ToolCall("x", "")));
        Assert.Equal(DesktopTimelineRowKind.Result, DesktopTimelineProjector.KindOf(new DesktopTurnEvent.ToolResult("x", null)));
        Assert.Equal(DesktopTimelineRowKind.Approval, DesktopTimelineProjector.KindOf(new DesktopTurnEvent.ApprovalPending("", "x", "y", null)));
        Assert.Equal(DesktopTimelineRowKind.ApprovalResult, DesktopTimelineProjector.KindOf(new DesktopTurnEvent.ApprovalResolved("", "x", ApprovalOutcome.AllowedOnce)));
        Assert.Equal(DesktopTimelineRowKind.Done, DesktopTimelineProjector.KindOf(new DesktopTurnEvent.Completed()));
        Assert.Equal(DesktopTimelineRowKind.Canceled, DesktopTimelineProjector.KindOf(new DesktopTurnEvent.Canceled()));
        Assert.Equal(DesktopTimelineRowKind.Failed, DesktopTimelineProjector.KindOf(new DesktopTurnEvent.Failed("x", "y")));
    }

    [Fact]
    public void T2584FirstDeltaAppendsAStreamingRow()
    {
        var projector = new DesktopTimelineProjector();

        var mutations = projector.Apply(Envelope(9, new DesktopTurnEvent.TextDelta("hel")));

        var mutation = Assert.Single(mutations);
        Assert.Equal(DesktopTimelineMutationKind.Append, mutation.Kind);
        Assert.Equal(0, mutation.RowIndex);
        Assert.Equal(new DesktopTimelineRow(9, "模型：hel", DesktopTimelineRowKind.Stream), mutation.Row);
        Assert.Equal(0, projector.StreamIndex);
    }

    [Fact]
    public void T2585ConsecutiveDeltasUpdateTheSameRowAndKeepFirstSequence()
    {
        var projector = new DesktopTimelineProjector();
        projector.Apply(Envelope(5, new DesktopTurnEvent.TextDelta("hel")));

        var mutation = Assert.Single(projector.Apply(Envelope(6, new DesktopTurnEvent.TextDelta("lo"))));

        Assert.Equal(DesktopTimelineMutationKind.UpdateText, mutation.Kind);
        Assert.Equal(0, mutation.RowIndex);
        Assert.Equal(new DesktopTimelineRow(5, "模型：hello", DesktopTimelineRowKind.Stream), mutation.Row);
        var row = Assert.Single(projector.Rows);
        Assert.Equal("模型：hello", row.Text);
        Assert.Equal(5, row.Sequence);
    }

    [Fact]
    public void T2586OtherEventsCloseTheStreamingRow()
    {
        var projector = new DesktopTimelineProjector();
        projector.Apply(Envelope(1, new DesktopTurnEvent.TextDelta("a")));
        projector.Apply(Envelope(2, new DesktopTurnEvent.ToolCall("read", "{}")));

        Assert.Equal(-1, projector.StreamIndex);
        var mutation = Assert.Single(projector.Apply(Envelope(3, new DesktopTurnEvent.TextDelta("b"))));
        Assert.Equal(DesktopTimelineMutationKind.Append, mutation.Kind);
        Assert.Equal(2, mutation.RowIndex);
        Assert.Equal("模型：b", mutation.Row.Text);
        Assert.Equal(3, mutation.Row.Sequence);
    }

    [Fact]
    public void T2587ProjectKeepsEveryEnvelopeSequence()
    {
        var rows = DesktopTimelineProjector.Project([
            Envelope(11, new DesktopTurnEvent.UserText("hi")),
            Envelope(12, new DesktopTurnEvent.StreamStarted(1, 1)),
            Envelope(13, new DesktopTurnEvent.TextDelta("a")),
            Envelope(14, new DesktopTurnEvent.Completed()),
        ]);

        Assert.Equal(4, rows.Count);
        Assert.Equal(new long[] { 11, 12, 13, 14 }, rows.Select(row => row.Sequence).ToArray());
        Assert.Equal(
            new[]
            {
                DesktopTimelineRowKind.User,
                DesktopTimelineRowKind.Step,
                DesktopTimelineRowKind.Stream,
                DesktopTimelineRowKind.Done,
            },
            rows.Select(row => row.Kind).ToArray());
    }

    [Fact]
    public void T2588ResetClearsRowsAndAllowsReplay()
    {
        var projector = new DesktopTimelineProjector();
        projector.Apply(Envelope(1, new DesktopTurnEvent.TextDelta("old")));
        projector.Reset();

        Assert.Empty(projector.Rows);
        Assert.Equal(-1, projector.StreamIndex);
        var replay = Assert.Single(projector.Apply(Envelope(7, new DesktopTurnEvent.TextDelta("new"))));
        Assert.Equal(0, replay.RowIndex);
        Assert.Equal("模型：new", replay.Row.Text);
    }

    [Fact]
    public void T2589RowForDoesNotMergeStandaloneDeltas()
    {
        var first = DesktopTimelineProjector.RowFor(Envelope(1, new DesktopTurnEvent.TextDelta("a")));
        var second = DesktopTimelineProjector.RowFor(Envelope(2, new DesktopTurnEvent.TextDelta("b")));

        Assert.Equal("模型：a", first.Text);
        Assert.Equal("模型：b", second.Text);
        Assert.Equal(1, first.Sequence);
        Assert.Equal(2, second.Sequence);
    }

    [Fact]
    public void T2590ApplyWithoutEnvelopeUsesZeroSequence()
    {
        var projector = new DesktopTimelineProjector();

        var mutation = Assert.Single(projector.Apply(new DesktopTurnEvent.UserText("x")));

        Assert.Equal(0, mutation.Row.Sequence);
        Assert.Equal("你：x", mutation.Row.Text);
    }

    [Fact]
    public void T2591TerminalEventsCloseTheStreamingRow()
    {
        var projector = new DesktopTimelineProjector();
        projector.Apply(Envelope(1, new DesktopTurnEvent.TextDelta("a")));

        projector.Apply(Envelope(2, new DesktopTurnEvent.Canceled()));

        Assert.Equal(-1, projector.StreamIndex);
        Assert.Equal(2, projector.Rows.Count);
        Assert.Equal("已取消", projector.Rows[1].Text);
        Assert.Equal(DesktopTimelineRowKind.Canceled, projector.Rows[1].Kind);
    }
}
