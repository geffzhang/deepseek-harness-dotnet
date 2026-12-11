namespace Dsh.Infra.Tests;

public class ReadBlockRulesTests
{
    private static Func<int, int, string> WindowLabel => (shown, total) => $"showing {shown} of {total}";

    [Fact]
    public void T1104OnlyUndefinedMaxLinesUsesTheDefault()
    {
        Assert.Equal(16, ReadBlockRules.EffectiveMaxLines(null));
        Assert.Equal(8, ReadBlockRules.EffectiveMaxLines(8));
        Assert.Equal(0, ReadBlockRules.EffectiveMaxLines(0));
    }

    [Fact]
    public void T1105CopyTextKeepsOnlyRawLineText()
    {
        var lines = new[]
        {
            new ReadBlockLine(9, "first"),
            new ReadBlockLine(10, "second"),
        };

        Assert.Equal("first\nsecond", ReadBlockRules.CopyText(lines));
        Assert.Equal("only", ReadBlockRules.CopyText(new[] { new ReadBlockLine(1, "only") }));
        Assert.Equal(string.Empty, ReadBlockRules.CopyText(Array.Empty<ReadBlockLine>()));
    }

    [Fact]
    public void T1106CopyEnablesOnlyWithAtLeastOneLine()
    {
        Assert.False(ReadBlockRules.CopyEnabled(0));
        Assert.True(ReadBlockRules.CopyEnabled(1));
        Assert.True(ReadBlockRules.CopyEnabled(2));
    }

    [Fact]
    public void T1107WindowStatusIsStrictAndGetsShownThenTotal()
    {
        Assert.True(ReadBlockRules.Windowed(3, 10));
        Assert.False(ReadBlockRules.Windowed(10, 10));
        Assert.False(ReadBlockRules.Windowed(11, 10));

        Assert.Equal("showing 3 of 10", ReadBlockRules.WindowStatus(true, WindowLabel, 3, 10));
        Assert.Null(ReadBlockRules.WindowStatus(false, WindowLabel, 3, 10));
    }

    [Fact]
    public void T1108StatusPresenceUsesNonNullAndEmptyStringStillWrites()
    {
        Assert.False(ReadBlockRules.StatusVisible(null));
        Assert.True(ReadBlockRules.StatusVisible(string.Empty));
        Assert.True(ReadBlockRules.StatusVisible("note"));

        var windowedEmpty = ReadBlockRules.Project(
            new[] { new ReadBlockLine(1, "a") },
            totalLines: 10,
            windowLabel: (_, _) => string.Empty);
        Assert.True(windowedEmpty.StatusVisible);
        Assert.Equal(string.Empty, windowedEmpty.StatusText);

        var fullFile = ReadBlockRules.Project(
            new[] { new ReadBlockLine(1, "a") },
            totalLines: 1,
            windowLabel: WindowLabel);
        Assert.False(fullFile.StatusVisible);
        Assert.Null(fullFile.StatusText);
    }

    [Fact]
    public void T1109GutterDigitsHasThreePlaceFloorAndWidestNumber()
    {
        Assert.Equal(3, ReadBlockRules.GutterDigits(new[]
        {
            new ReadBlockLine(1, "a"),
            new ReadBlockLine(99, "b"),
        }));
        Assert.Equal(3, ReadBlockRules.GutterDigits(new[] { new ReadBlockLine(100, "c") }));
        Assert.Equal(4, ReadBlockRules.GutterDigits(new[] { new ReadBlockLine(1000, "d") }));
        Assert.Equal(6, ReadBlockRules.GutterDigits(new[] { new ReadBlockLine(100000, "e") }));
    }

    [Fact]
    public void T1110GutterVariableIsDslAndUsesChUnit()
    {
        Assert.Equal("--dsl-read-gutter", ReadBlockRules.GutterVarName);
        Assert.Equal("3ch", ReadBlockRules.GutterVarValue(3));
        Assert.Equal("6ch", ReadBlockRules.GutterVarValue(6));

        var view = ReadBlockRules.Project(
            new[] { new ReadBlockLine(1000, "x") },
            totalLines: 1,
            windowLabel: WindowLabel);
        Assert.Equal("--dsl-read-gutter", view.GutterVarName);
        Assert.Equal("4ch", view.GutterVarValue);
    }

    [Fact]
    public void T1111DataMarkersAndCustomClassUseTheirOwnGates()
    {
        Assert.Equal(ReadBlockRules.DataReadValue, string.Empty);
        Assert.Equal("false", ReadBlockRules.DataCodeWrapValue(false));
        Assert.Equal("true", ReadBlockRules.DataCodeWrapValue(true));
        Assert.False(ReadBlockRules.UseCustomClass(null));
        Assert.False(ReadBlockRules.UseCustomClass(string.Empty));
        Assert.True(ReadBlockRules.UseCustomClass(" "));
        Assert.True(ReadBlockRules.UseCustomClass("custom"));

        var plain = ReadBlockRules.Project(
            new[] { new ReadBlockLine(1, "a") },
            totalLines: 1,
            windowLabel: WindowLabel,
            className: string.Empty);
        Assert.Equal(string.Empty, plain.DataReadValue);
        Assert.Equal("false", plain.DataCodeWrapValue);
        Assert.False(plain.CustomClassVisible);

        var wrapped = ReadBlockRules.Project(
            new[] { new ReadBlockLine(1, "a") },
            totalLines: 1,
            windowLabel: WindowLabel,
            wrapped: true,
            className: "custom");
        Assert.Equal("true", wrapped.DataCodeWrapValue);
        Assert.True(wrapped.CustomClassVisible);
    }

    [Fact]
    public void T1112CapAndFoldReuseHeadTailRules()
    {
        var longFile = Enumerable.Range(1, 20)
            .Select(number => new ReadBlockLine(number, $"line {number}"))
            .ToArray();

        var collapsed = ReadBlockRules.Project(longFile, 20, WindowLabel);
        Assert.Equal(4, collapsed.Hidden);
        Assert.True(collapsed.Capped);
        Assert.Equal(8, collapsed.HeadLines);
        Assert.Equal(8, collapsed.TailLines);
        Assert.True(collapsed.FoldVisible);

        var expanded = ReadBlockRules.Project(longFile, 20, WindowLabel, expanded: true);
        Assert.Equal(4, expanded.Hidden);
        Assert.False(expanded.Capped);
        Assert.True(expanded.FoldVisible);

        var exact = ReadBlockRules.Project(longFile.Take(16).ToArray(), 16, WindowLabel);
        Assert.Equal(0, exact.Hidden);
        Assert.False(exact.Capped);
        Assert.False(exact.FoldVisible);

        var explicitMax = ReadBlockRules.Project(longFile, 20, WindowLabel, maxLines: 8);
        Assert.Equal(12, explicitMax.Hidden);
        Assert.Equal(4, explicitMax.HeadLines);
        Assert.Equal(4, explicitMax.TailLines);
    }

    [Fact]
    public void T1113ProjectionCarriesReadSpecificFlagsTogether()
    {
        var lines = new[]
        {
            new ReadBlockLine(8, "alpha"),
            new ReadBlockLine(9, "beta"),
            new ReadBlockLine(10, "gamma"),
        };

        var view = ReadBlockRules.Project(
            lines,
            totalLines: 10,
            windowLabel: WindowLabel,
            maxLines: null,
            expanded: false,
            wrapped: true,
            className: "custom");

        Assert.Equal("alpha\nbeta\ngamma", view.CopyText);
        Assert.True(view.CopyEnabled);
        Assert.True(view.StatusVisible);
        Assert.Equal("showing 3 of 10", view.StatusText);
        Assert.Equal(3, view.GutterDigits);
        Assert.Equal(ReadBlockRules.GutterVarName, view.GutterVarName);
        Assert.Equal("3ch", view.GutterVarValue);
        Assert.Equal(ReadBlockRules.DataReadValue, view.DataReadValue);
        Assert.Equal("true", view.DataCodeWrapValue);
        Assert.True(view.CustomClassVisible);
        Assert.Equal(-13, view.Hidden);
        Assert.False(view.Capped);
        Assert.Equal(8, view.HeadLines);
        Assert.Equal(8, view.TailLines);
        Assert.False(view.FoldVisible);
    }
}
