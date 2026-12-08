namespace Dsh.Infra.Tests;

public sealed class LspToolFormattingTests
{
    [Fact]
    public void T673ParsesOneBasedCoordinatesAndRejectsBadInputs()
    {
        foreach (var operation in LspToolFormatting.Operations)
        {
            var input = LspToolFormatting.ParseArgs(operation, "a.ts", 3, 5);
            Assert.Equal(operation, input.Operation);
            Assert.Equal((2, 4), (input.Line, input.Character));
        }

        Assert.Throws<ArgumentException>(() => LspToolFormatting.ParseArgs("rename", "a.ts", 1, 1));
        Assert.Throws<ArgumentException>(() => LspToolFormatting.ParseArgs("hover", "   ", 1, 1));
        Assert.Throws<ArgumentException>(() => LspToolFormatting.ParseArgs("hover", "a.ts", 0, 1));
        Assert.Throws<ArgumentException>(() => LspToolFormatting.ParseArgs("hover", "a.ts", 1.5, 1));
    }

    [Fact]
    public void T674FormatsHoverAndKeepsTheMarkerInsideTheCap()
    {
        Assert.Equal("No hover information.", LspToolFormatting.FormatHover(null, 16000));
        Assert.Equal("```ts\nx: number\n```", LspToolFormatting.FormatHover("```ts\nx: number\n```", 16000));

        var capped = LspToolFormatting.FormatHover(new string('a', 100), 60);
        Assert.Equal(60, capped.Length);
        Assert.Contains("hover truncated (limit 60 characters).", capped, StringComparison.Ordinal);
        Assert.Equal(10, LspToolFormatting.FormatHover(new string('a', 100), 10).Length);
    }

    [Fact]
    public void T675GroupsLocationsAndCapsByCountThenCharacters()
    {
        Assert.Equal("No results.", LspToolFormatting.FormatLocations([], 100, 16000));

        var a = new LspLocationInput("custom:a", 0, 0);
        var b = new LspLocationInput("custom:a", 4, 2);
        Assert.Equal("custom:a:1:1\ncustom:a:5:3",
            LspToolFormatting.FormatLocations([a, b], 100, 16000));

        var many = Enumerable.Range(0, 5)
            .Select(i => new LspLocationInput("custom:a", i, 0))
            .ToArray();
        var capped = LspToolFormatting.FormatLocations(many, 2, 16000);
        Assert.Contains("custom:a:1:1", capped, StringComparison.Ordinal);
        Assert.Contains("3 more locations omitted (limit 2).", capped, StringComparison.Ordinal);
        Assert.DoesNotContain("custom:a:3:1", capped, StringComparison.Ordinal);

        var huge = new LspLocationInput("custom:" + new string('x', 1000), 0, 0);
        var bounded = LspToolFormatting.FormatLocations([huge], 1, 80);
        Assert.Equal(80, bounded.Length);
        Assert.Contains("locations truncated", bounded, StringComparison.Ordinal);
    }

    [Fact]
    public void T676PresentsASearchCardWithTheOneBasedCursor()
    {
        var view = LspToolFormatting.PresentCall("findReferences", "a.ts", 3, 7);

        Assert.Equal("generic", view.Card);
        Assert.Equal("search", view.Kind);
        Assert.Equal("LSP findReferences a.ts:3:7", view.Title);
        var location = Assert.Single(view.Locations);
        Assert.Equal("a.ts", location.Path);
        Assert.Equal(3, location.Line);
    }
}
