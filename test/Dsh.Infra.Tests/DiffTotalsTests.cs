namespace Dsh.Infra.Tests;

public sealed class DiffTotalsTests
{
    [Fact]
    public void T773CountsOrderedChangesFromUpstreamTable()
    {
        (string Old, string New, int Added, int Removed)[] cases =
        [
            ("a\nx\na\ny\na", "a\nx\na\nz\na", 1, 1),
            ("a\nb", "a\nx\nb", 1, 0),
            ("a\nx\nb", "a\nb", 0, 1),
            ("same\n", "same", 0, 0),
            ("same", "same", 0, 0),
            ("", "", 0, 0),
            ("a\n\nb", "a\nb", 0, 1),
        ];
        foreach (var (oldText, newText, added, removed) in cases)
        {
            var totals = Count(oldText, newText);
            Assert.Equal(added, totals.Added);
            Assert.Equal(removed, totals.Removed);
        }
    }

    [Fact]
    public void T774FindsSparseEditInsideTenThousandLines()
    {
        var before = Enumerable.Range(0, 10_000).Select(index => $"line {index}").ToArray();
        var after = (string[])before.Clone();
        after[5000] = "changed";
        var totals = DiffTotals.Of([new DiffHunk("sparse.txt", string.Join('\n', before), string.Join('\n', after))]);
        Assert.Equal(new DiffChangeTotals(1, 1), totals);
    }

    [Fact]
    public void T775FallsBackToWholeFragmentPastEditLimit()
    {
        var oldLines = new[] { "shared context" }
            .Concat(Enumerable.Range(0, 128).Select(index => $"old {index}")).ToArray();
        var newLines = new[] { "shared context" }
            .Concat(Enumerable.Range(0, 128).Select(index => $"new {index}")).ToArray();
        Assert.Equal(new DiffChangeTotals(128, 128), Count(string.Join('\n', oldLines), string.Join('\n', newLines)));

        var longerOld = new[] { "shared context" }
            .Concat(Enumerable.Range(0, 129).Select(index => $"old {index}")).ToArray();
        var longerNew = new[] { "shared context" }
            .Concat(Enumerable.Range(0, 129).Select(index => $"new {index}")).ToArray();
        Assert.Equal(new DiffChangeTotals(130, 130), Count(string.Join('\n', longerOld), string.Join('\n', longerNew)));
    }

    [Fact]
    public void T776UsesUpstreamTerminatorRule()
    {
        Assert.Equal(new DiffChangeTotals(0, 0), Count("same\n", "same"));
        Assert.Equal(new DiffChangeTotals(0, 1), Count("a\n\nb", "a\nb"));
        Assert.Equal(new DiffChangeTotals(1, 0), Count("a\n", "a\nb\n"));
        Assert.Equal(new DiffChangeTotals(1, 0), Count("", "a\n"));
    }

    private static DiffChangeTotals Count(string oldText, string newText) =>
        DiffTotals.Of([new DiffHunk("a.txt", oldText, newText)]);
}
