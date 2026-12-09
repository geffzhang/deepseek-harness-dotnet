namespace Dsh.Infra.Tests;

public class IncrementalBlockFreezeTests
{
    private static IReadOnlyList<SourceBlock> ParseGfm(string text)
    {
        var blocks = new List<SourceBlock>();
        var offset = 0;
        foreach (var chunk in text.Split("\n\n", StringSplitOptions.None))
        {
            if (chunk.Length != 0)
            {
                blocks.Add(new SourceBlock("paragraph", offset, offset + chunk.Length));
            }
            offset += chunk.Length + 2;
        }
        return blocks;
    }

    private static IReadOnlyList<SourceBlock> ParseWithoutPositions(string text) =>
        ParseGfm(text).Select(block => block with { StartOffset = null, EndOffset = null }).ToArray();

    [Fact]
    public void T835FreezesAllButTheTrailingTwoBlocks()
    {
        var parser = new IncrementalBlockFreeze();
        var first = parser.Update("a\n\nb\n\nc\n\nd\n\ne", ParseGfm);
        Assert.Equal(3, first.Frozen.Count);
        Assert.Equal(2, first.Tail.Count);
        Assert.Equal(7, parser.TailStart);

        var second = parser.Update("a\n\nb\n\nc\n\nd\n\ne\n\nf\n\ng", ParseGfm);
        Assert.Equal(5, second.Frozen.Count);
        Assert.Equal(2, second.Tail.Count);
        Assert.Same(first.Frozen[0], second.Frozen[0]);
        Assert.Equal(first.Frozen, second.Frozen.Take(3));
        Assert.Equal(first.Generation, second.Generation);
    }

    [Fact]
    public void T836HoldsEverythingInTheTailUntilMoreThanTwoBlocks()
    {
        var parser = new IncrementalBlockFreeze();
        var result = parser.Update("only\n\ntwo blocks", ParseGfm);
        Assert.Empty(result.Frozen);
        Assert.Equal(2, result.Tail.Count);
    }

    [Fact]
    public void T837IdenticalInputReturnsTheCachedFrame()
    {
        var parser = new IncrementalBlockFreeze();
        var first = parser.Update("a\n\nb\n\nc", ParseGfm);
        Assert.Same(first, parser.Update("a\n\nb\n\nc", ParseGfm));
    }

    [Fact]
    public void T838NonAppendResetsFrozenPrefixAndBumpsGeneration()
    {
        var parser = new IncrementalBlockFreeze();
        var before = parser.Update("a\n\nb\n\nc\n\nd", ParseGfm);
        Assert.NotEmpty(before.Frozen);
        var after = parser.Update("different", ParseGfm);
        Assert.Equal(before.Generation + 1, after.Generation);
        Assert.Empty(after.Frozen);
        Assert.Equal(new[] { "paragraph" }, after.Tail.Select(block => block.Node.Type));
    }

    [Fact]
    public void T839KeysAreAbsoluteAndPositionlessGrammarNeverFreezes()
    {
        const string doc = "aaa\n\nbbb\n\nccc\n\nddd\n\neee";
        var parser = new IncrementalBlockFreeze();
        var grown = parser.Update(doc, ParseGfm);
        var expected = ParseGfm(doc).Select(block => (long)block.StartOffset!.Value);
        Assert.Equal(expected, grown.Frozen.Concat(grown.Tail).Select(block => block.Key));

        var bare = new IncrementalBlockFreeze();
        var result = bare.Update(doc, ParseWithoutPositions);
        Assert.Empty(result.Frozen);
        Assert.Equal(5, result.Tail.Count);
        Assert.All(result.Tail, block => Assert.True(block.Key < 0));
    }
}
