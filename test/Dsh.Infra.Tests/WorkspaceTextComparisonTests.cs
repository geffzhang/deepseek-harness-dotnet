namespace Dsh.Infra.Tests;

public sealed class WorkspaceTextComparisonTests
{
    [Fact]
    public void T613UnifiedHunksCountOnlyChangedLines()
    {
        var before = string.Join('\n', ["a", "b", "c", "d", "e", "f", "g", "h", "i", "j"]);
        var after = string.Join('\n', ["a", "b", "c", "D", "e", "f", "g", "h", "i", "j", "k"]);
        var result = WorkspaceTextComparisonRules.Compare(before, after, 100);

        Assert.False(result.Coarse);
        Assert.Equal(2, result.Added);
        Assert.Equal(1, result.Deleted);
        var hunk = Assert.Single(result.Hunks);
        Assert.Equal((1, 10, 1, 11), (hunk.OldStart, hunk.OldLines, hunk.NewStart, hunk.NewLines));
        Assert.Equal(
            new[] { " a", " b", " c", "-d", "+D", " e", " f", " g", " h", " i", " j", "+k" },
            hunk.Lines);
    }

    [Fact]
    public void T614MissingSidesAndUnterminatedLastLineCompareByContent()
    {
        Assert.Equal(2, WorkspaceTextComparisonRules.Compare(null, "x\ny\n", 100).Added);
        Assert.Equal(1, WorkspaceTextComparisonRules.Compare("x\n", null, 100).Deleted);
        Assert.Equal(1, WorkspaceTextComparisonRules.Compare("last", "last\nadded", 100).Added);
        Assert.Empty(WorkspaceTextComparisonRules.Compare("same\n", "same\n", 100).Hunks);
        Assert.Empty(WorkspaceTextComparisonRules.Compare(null, null, 100).Hunks);
        Assert.Empty(WorkspaceTextComparisonRules.Compare("x", "x\n", 100).Hunks);
    }

    [Fact]
    public void T615DistantChangesSeparateAtThreeContextLines()
    {
        var before = string.Join('\n',
            new[] { "a", "b", "c", "d", "e", "f", "g", "h", "i", "j" }
            .Concat(Enumerable.Repeat("z", 10)).Append("end"));
        var after = string.Join('\n',
            new[] { "a", "b", "c", "D", "e", "f", "g", "h", "i", "j", "k" }
            .Concat(Enumerable.Repeat("z", 10)).Append("END"));
        var result = WorkspaceTextComparisonRules.Compare(before, after, 100);

        Assert.Equal(
            new[] { (1, 13, 1, 14), (18, 4, 19, 4) },
            result.Hunks.Select(hunk => (hunk.OldStart, hunk.OldLines, hunk.NewStart, hunk.NewLines)).ToArray());
    }

    [Fact]
    public void T616TimeoutDegradesToWholeFileReplacement()
    {
        var before = string.Join('\n', Enumerable.Range(0, 4000).Select(i => $"old {i}"));
        var after = string.Join('\n', Enumerable.Range(0, 4000).Select(i => $"new {i}"));
        var result = WorkspaceTextComparisonRules.Compare(before, after, 1);

        Assert.True(result.Coarse);
        Assert.Equal(4000, result.Added);
        Assert.Equal(4000, result.Deleted);
        var hunk = Assert.Single(result.Hunks);
        Assert.Equal(1, hunk.OldStart);
        Assert.Equal(4000, hunk.OldLines);
        Assert.Equal("-old 0", hunk.Lines[0]);
        Assert.Equal("+new 3999", hunk.Lines[^1]);
    }
}
