namespace Dsh.Infra.Tests;

public class HeadTailCapRulesTests
{
    [Fact]
    public void T801UnderCapHasNoHiddenRows()
    {
        Assert.Equal(new HeadTailCapMetrics(0, false, 2, 2), HeadTailCapRules.Of(4, 4, false));
        Assert.Equal(new HeadTailCapMetrics(-4, false, 2, 2), HeadTailCapRules.Of(0, 4, false));
    }

    [Fact]
    public void T802ExpandedStillReportsHiddenAndSplit()
    {
        Assert.Equal(new HeadTailCapMetrics(6, true, 2, 2), HeadTailCapRules.Of(10, 4, false));
        Assert.Equal(new HeadTailCapMetrics(6, false, 2, 2), HeadTailCapRules.Of(10, 4, true));
    }

    [Fact]
    public void T803OddCapsRoundHeadUpAndTailDown()
    {
        Assert.Equal(new HeadTailCapMetrics(4, true, 1, 0), HeadTailCapRules.Of(5, 1, false));
        Assert.Equal(new HeadTailCapMetrics(2, true, 2, 1), HeadTailCapRules.Of(5, 3, false));
        Assert.Equal(new HeadTailCapMetrics(14, true, 4, 4), HeadTailCapRules.Of(22, 8, false));
    }

    [Fact]
    public void T804CallersSliceHeadAndTailFromTheirOwnRows()
    {
        var rows = Enumerable.Range(1, 10).Select(index => $"p{index}").ToArray();
        var cap = HeadTailCapRules.Of(rows.Length, 4, false);
        Assert.Equal(new[] { "p1", "p2" }, rows.Take(cap.HeadLines));
        Assert.Equal(new[] { "p9", "p10" }, rows.TakeLast(cap.TailLines));
        Assert.Equal(6, cap.Hidden);

        var expanded = HeadTailCapRules.Of(rows.Length, 4, true);
        Assert.False(expanded.Capped);
        var visible = expanded.Capped
            ? rows.Take(expanded.HeadLines).Concat(rows.TakeLast(expanded.TailLines)).ToArray()
            : rows;
        Assert.Equal(rows, visible);
    }
}
