namespace Dsh.Infra.Tests;

public class SearchBlockRulesTests
{
    private static SearchFileGroup Group(string path, int count, int from = 1) =>
        new(
            path,
            Enumerable.Range(0, count)
                .Select(index => new SearchLineMatch(from + index, $"hit {from + index}"))
                .ToArray());

    private static string[] Headers(IEnumerable<SearchRow> rows) =>
        rows.OfType<SearchFileRow>().Select(row => $"{row.Path}{row.Count}").ToArray();

    private static string[] Texts(IEnumerable<SearchRow> rows) =>
        rows.OfType<SearchMatchRow>().Select(row => $"{row.LineNumber}: {row.Line}").ToArray();

    private static string[] Paths(IEnumerable<SearchRow> rows) =>
        rows.OfType<SearchPathRow>().Select(row => row.Path).ToArray();

    [Fact]
    public void T917CopyPathsJoinsWithNewline()
    {
        var data = SearchBlockData.ForPaths("src/a.ts", "src/b.ts");
        Assert.Equal("src/a.ts\nsrc/b.ts", SearchBlockRules.CopyText(data));
        Assert.Equal(string.Empty, SearchBlockRules.CopyText(SearchBlockData.ForPaths()));
    }

    [Fact]
    public void T918CopyMatchesKeepsWholeStructuredResult()
    {
        var data = SearchBlockData.ForMatches(
            new SearchFileGroup("a.ts", [new SearchLineMatch(1, "x"), new SearchLineMatch(2, "y")]),
            new SearchFileGroup("b.ts", [new SearchLineMatch(3, "z")]));
        Assert.Equal(
            "a.ts\n1: x\n2: y\n\nb.ts\n3: z",
            SearchBlockRules.CopyText(data));
    }

    [Fact]
    public void T919ShownCountAndSummaryUseRetainedResults()
    {
        var paths = SearchBlockData.ForPaths("a", "b");
        Assert.Equal(2, SearchBlockRules.ShownCount(paths));
        var pathSummary = SearchBlockRules.FormatSummary(
            paths, 50, true,
            (shown, total, truncated) => $"{shown}/{total}/{truncated}",
            (_, _, _, _) => throw new InvalidOperationException());
        Assert.Equal("2/50/True", pathSummary);

        var matches = SearchBlockData.ForMatches(Group("a.ts", 2), Group("b.ts", 1));
        Assert.Equal(3, SearchBlockRules.ShownCount(matches));
        var matchSummary = SearchBlockRules.FormatSummary(
            matches, 99, true,
            (_, _, _) => throw new InvalidOperationException(),
            (shown, total, files, truncated) => $"{shown}/{total}/{files}/{truncated}");
        Assert.Equal("3/99/2/True", matchSummary);
    }

    [Fact]
    public void T920ToRowsFlattensGroupsAndHonorsCollapsed()
    {
        var data = SearchBlockData.ForMatches(
            new SearchFileGroup("a.ts", [new SearchLineMatch(1, "x")]),
            new SearchFileGroup("b.ts", [new SearchLineMatch(2, "y")]));

        var rows = SearchBlockRules.ToRows(data, new HashSet<int>());
        Assert.Equal(["a.ts1", "b.ts1"], Headers(rows));
        Assert.Equal(["1: x", "2: y"], Texts(rows));

        var collapsed = SearchBlockRules.ToRows(data, new HashSet<int> { 0 });
        Assert.Equal(["a.ts1", "b.ts1"], Headers(collapsed));
        Assert.Equal(["2: y"], Texts(collapsed));
        Assert.True(((SearchFileRow)collapsed[0]).Collapsed);
        Assert.False(((SearchFileRow)collapsed[1]).Collapsed);
    }

    [Fact]
    public void T921RowKeysUseTypeScopedPrefixes()
    {
        Assert.Equal("match:0:12", SearchBlockRules.RowKey(new SearchMatchRow(12, "x", "0:12", 0)));
        Assert.Equal("file:1", SearchBlockRules.RowKey(new SearchFileRow("a.ts", 1, 1, false)));
        Assert.Equal("path:src/a.ts", SearchBlockRules.RowKey(new SearchPathRow("src/a.ts")));
    }

    [Fact]
    public void T922VisibleSliceCapsHeadTailAndRestoresOwningHeader()
    {
        var pathRows = SearchBlockRules.ToRows(
            SearchBlockData.ForPaths(Enumerable.Range(1, 10).Select(index => $"p{index}").ToArray()),
            new HashSet<int>());
        var paths = SearchBlockRules.VisibleSlice(pathRows, 4, false);
        Assert.True(paths.Capped);
        Assert.Equal(6, paths.Hidden);
        Assert.Equal(["p1", "p2"], Paths(paths.Head));
        Assert.Equal(["p9", "p10"], Paths(paths.Tail));
        Assert.Null(paths.TailHeader);

        var singleRows = SearchBlockRules.ToRows(
            SearchBlockData.ForMatches(Group("a.ts", 10)), new HashSet<int>());
        var single = SearchBlockRules.VisibleSlice(singleRows, 4, false);
        Assert.Equal(7, single.Hidden);
        Assert.Equal(["a.ts10"], Headers(single.Head));
        Assert.Equal(["1: hit 1"], Texts(single.Head));
        Assert.Equal(["9: hit 9", "10: hit 10"], Texts(single.Tail));

        var twoRows = SearchBlockRules.ToRows(
            SearchBlockData.ForMatches(Group("a.ts", 10), Group("b.ts", 10, 11)), new HashSet<int>());
        var two = SearchBlockRules.VisibleSlice(twoRows, 8, false);
        Assert.Equal(14, two.Hidden);
        Assert.Equal(["a.ts10"], Headers(two.Head));
        Assert.Equal(["1: hit 1", "2: hit 2", "3: hit 3"], Texts(two.Head));
        Assert.NotNull(two.TailHeader);
        Assert.Equal("b.ts", two.TailHeader!.Path);
        Assert.Equal(["18: hit 18", "19: hit 19", "20: hit 20"], Texts(two.Tail));
    }

    [Fact]
    public void T923ExpandedSliceKeepsEveryRowWithoutTailHeader()
    {
        var rows = SearchBlockRules.ToRows(
            SearchBlockData.ForPaths(Enumerable.Range(1, 10).Select(index => $"p{index}").ToArray()),
            new HashSet<int>());

        var slice = SearchBlockRules.VisibleSlice(rows, 4, true);
        Assert.False(slice.Capped);
        Assert.Equal(6, slice.Hidden);
        Assert.Equal(10, slice.Head.Count);
        Assert.Empty(slice.Tail);
        Assert.Null(slice.TailHeader);
    }
}
