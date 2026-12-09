namespace Dsh.Infra.Tests;

public class FenceFrontierRulesTests
{
    [Fact]
    public void T840ClosingFenceAllowsThreeSpacesAndBlankTailOnly()
    {
        Assert.True(FenceFrontierRules.ContainsClosingFence("```", '`', 3));
        Assert.True(FenceFrontierRules.ContainsClosingFence("   ```  \t", '`', 3));
        Assert.True(FenceFrontierRules.ContainsClosingFence("````", '`', 3));
        Assert.False(FenceFrontierRules.ContainsClosingFence("    ```", '`', 3));
        Assert.False(FenceFrontierRules.ContainsClosingFence("``", '`', 3));
        Assert.False(FenceFrontierRules.ContainsClosingFence("``` extra", '`', 3));
        Assert.False(FenceFrontierRules.ContainsClosingFence("text ```", '`', 3));
        Assert.False(FenceFrontierRules.ContainsClosingFence("~~~", '`', 3));
        Assert.True(FenceFrontierRules.ContainsClosingFence("a\r\n  ```\r\n", '`', 3));
        Assert.True(FenceFrontierRules.ContainsClosingFence("a\r```\r", '`', 3));
    }

    [Fact]
    public void T841CommittablePrefixKeepsTheLastCompletedLineOut()
    {
        Assert.Equal(0, FenceFrontierRules.CommittableLinePrefixLength("a\nb"));
        Assert.Equal(2, FenceFrontierRules.CommittableLinePrefixLength("a\nb\n"));
        Assert.Equal(3, FenceFrontierRules.CommittableLinePrefixLength("a\r\nb\r\n"));
        Assert.Equal(0, FenceFrontierRules.CommittableLinePrefixLength("a\rb\r"));
        Assert.Equal(3, FenceFrontierRules.CommittableLinePrefixLength("aa\rb\nc\r"));
    }

    [Fact]
    public void T842TrailingTerminatorIsExactWithLfFallback()
    {
        Assert.Equal("\n", FenceFrontierRules.TrailingLineTerminator("a\n"));
        Assert.Equal("\r", FenceFrontierRules.TrailingLineTerminator("a\r"));
        Assert.Equal("\r\n", FenceFrontierRules.TrailingLineTerminator("a\r\n"));
        Assert.Equal("\n", FenceFrontierRules.TrailingLineTerminator("a"));
    }

    [Fact]
    public void T843SplitCarriageReturnCountsAsOneLineEnding()
    {
        var start = new SourcePoint(1, 1, 0);
        var afterCr = FenceFrontierRules.AdvancePoint(start, "a\r", false);
        Assert.Equal(new SourcePoint(2, 1, 2), afterCr);
        var afterLf = FenceFrontierRules.AdvancePoint(afterCr, "\nb", true);
        Assert.Equal(new SourcePoint(2, 2, 4), afterLf);

        var plain = FenceFrontierRules.AdvancePoint(start, "ab\n", false);
        Assert.Equal(new SourcePoint(2, 1, 3), plain);
        var loneCr = FenceFrontierRules.AdvancePoint(start, "a\rb", false);
        Assert.Equal(new SourcePoint(2, 2, 3), loneCr);
    }
}
