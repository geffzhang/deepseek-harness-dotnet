namespace Dsh.Infra.Tests;

public class DiffBlockRulesTests
{
    [Fact]
    public void T1096LineClassificationChecksMinusBeforePlus()
    {
        Assert.Equal(DiffRowKind.Del, DiffBlockRules.ClassifyLine("-old"));
        Assert.Equal(DiffRowKind.Add, DiffBlockRules.ClassifyLine("+new"));
        Assert.Equal(DiffRowKind.Context, DiffBlockRules.ClassifyLine(" context"));
        Assert.Equal(DiffRowKind.Del, DiffBlockRules.ClassifyLine("-+mixed"));
        Assert.Equal(DiffRowKind.Add, DiffBlockRules.ClassifyLine("+-mixed"));
    }

    [Fact]
    public void T1097RowTextDropsOneLeadingMarker()
    {
        Assert.Equal("old", DiffBlockRules.RowText("-old"));
        Assert.Equal("new", DiffBlockRules.RowText("+new"));
        Assert.Equal("context", DiffBlockRules.RowText(" context"));
        Assert.Equal(string.Empty, DiffBlockRules.RowText(string.Empty));
    }

    [Fact]
    public void T1098HeaderIsPathOnlyWhenFileChanges()
    {
        Assert.Equal(DiffRowKind.Path, DiffBlockRules.HeaderKind("a.ts", null));
        Assert.Equal(DiffRowKind.Path, DiffBlockRules.HeaderKind("b.ts", "a.ts"));
        Assert.Equal(DiffRowKind.Gap, DiffBlockRules.HeaderKind("a.ts", "a.ts"));
    }

    [Fact]
    public void T1099CopyPrefixesArePerRowKind()
    {
        Assert.Equal("- ", DiffBlockRules.CopyPrefix(DiffRowKind.Del));
        Assert.Equal("+ ", DiffBlockRules.CopyPrefix(DiffRowKind.Add));
        Assert.Equal("  ", DiffBlockRules.CopyPrefix(DiffRowKind.Context));
        Assert.Equal(string.Empty, DiffBlockRules.CopyPrefix(DiffRowKind.Path));
        Assert.Equal(string.Empty, DiffBlockRules.CopyPrefix(DiffRowKind.Gap));
    }

    [Fact]
    public void T1100CopyTextIncludesFoldedRowsVerbatim()
    {
        var rows = new[]
        {
            new DiffBlockRow(DiffRowKind.Path, "a.ts"),
            new DiffBlockRow(DiffRowKind.Del, "old"),
            new DiffBlockRow(DiffRowKind.Add, "new"),
            new DiffBlockRow(DiffRowKind.Context, "same"),
            new DiffBlockRow(DiffRowKind.Gap, "⋯"),
        };

        Assert.Equal("a.ts\n- old\n+ new\n  same\n⋯", DiffBlockRules.CopyText(rows));
    }

    [Fact]
    public void T1101EmptyRowsDrawNoCard()
    {
        Assert.False(DiffBlockRules.HasRows(0));
        Assert.True(DiffBlockRules.HasRows(1));
    }

    [Fact]
    public void T1102CappingNeedsHiddenRowsAndUnexpandedState()
    {
        Assert.Equal(0, DiffBlockRules.Hidden(16, 16));
        Assert.Equal(4, DiffBlockRules.Hidden(20, 16));
        Assert.True(DiffBlockRules.Capped(1, false));
        Assert.False(DiffBlockRules.Capped(1, true));
        Assert.False(DiffBlockRules.Capped(0, false));
    }

    [Fact]
    public void T1103HeadTailSplitPreservesTheCap()
    {
        Assert.Equal(8, DiffBlockRules.HeadLines(16));
        Assert.Equal(8, DiffBlockRules.TailLines(16));
        Assert.Equal(3, DiffBlockRules.HeadLines(5));
        Assert.Equal(2, DiffBlockRules.TailLines(5));
        Assert.Equal(16, DiffBlockRules.HeadLines(16) + DiffBlockRules.TailLines(16));
    }
}
