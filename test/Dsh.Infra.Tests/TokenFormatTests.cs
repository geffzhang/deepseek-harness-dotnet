namespace Dsh.Infra.Tests;

public sealed class TokenFormatTests
{
    [Fact]
    public void T3355FormatTokensCompactsAtThousandAndMillionBoundaries()
    {
        var zh = ChatChromeLocale.Chinese;
        var en = ChatChromeLocale.English;

        Assert.Equal("0", TokenFormat.FormatTokens(0, zh));
        Assert.Equal("517", TokenFormat.FormatTokens(517, zh));
        Assert.Equal("999", TokenFormat.FormatTokens(999, zh));
        Assert.Equal("1K", TokenFormat.FormatTokens(1_000, zh));
        Assert.Equal("12.2K", TokenFormat.FormatTokens(12_240, zh));
        Assert.Equal("1.2K", TokenFormat.FormatTokens(1_249, zh));
        Assert.Equal("1.3K", TokenFormat.FormatTokens(1_250, zh));
        Assert.Equal("517K", TokenFormat.FormatTokens(517_000, zh));
        Assert.Equal("1000K", TokenFormat.FormatTokens(999_999, zh));
        Assert.Equal("1M", TokenFormat.FormatTokens(1_000_000, zh));
        Assert.Equal("1.2M", TokenFormat.FormatTokens(1_230_000, zh));
        Assert.Equal("12.2K", TokenFormat.FormatTokens(12_240, en));
        Assert.Equal("1.2M", TokenFormat.FormatTokens(1_230_000, en));
        Assert.Throws<ArgumentNullException>(() => TokenFormat.FormatTokens(1, null!));
    }

    [Fact]
    public void T3356FormatExactTokensGroupsEveryThreeDigitsWithLocaleSeparator()
    {
        var zh = ChatChromeLocale.Chinese;

        Assert.Equal("0", TokenFormat.FormatExactTokens(0, zh));
        Assert.Equal("5", TokenFormat.FormatExactTokens(5, zh));
        Assert.Equal("999", TokenFormat.FormatExactTokens(999, zh));
        Assert.Equal("1,000", TokenFormat.FormatExactTokens(1_000, zh));
        Assert.Equal("12,345", TokenFormat.FormatExactTokens(12_345, zh));
        Assert.Equal("1,234,567", TokenFormat.FormatExactTokens(1_234_567, zh));
        Assert.Equal("9,007,199,254,740,991", TokenFormat.FormatExactTokens(9_007_199_254_740_991, zh));
        // 负号随最高位一组保留（与上游按字符串从尾部切组一致）。
        Assert.Equal("-1,234", TokenFormat.FormatExactTokens(-1_234, zh));

        var spaced = zh with { GroupSeparator = " " };
        Assert.Equal("1 234 567", TokenFormat.FormatExactTokens(1_234_567, spaced));
        Assert.Throws<ArgumentNullException>(() => TokenFormat.FormatExactTokens(1, null!));
    }

    [Fact]
    public void T3357FormatCacheHitPercentReturnsNullForNoPromptAndHundredForAFullHit()
    {
        Assert.Null(TokenFormat.FormatCacheHitPercent(0, 0));
        Assert.Null(TokenFormat.FormatCacheHitPercent(0, 0, 1));
        Assert.Null(TokenFormat.FormatCacheHitPercent(5, 0));
        Assert.Equal("100", TokenFormat.FormatCacheHitPercent(5, 5));
        Assert.Equal("100", TokenFormat.FormatCacheHitPercent(5, 5, 1));
        Assert.Equal("0", TokenFormat.FormatCacheHitPercent(0, 5));
        Assert.Equal("0", TokenFormat.FormatCacheHitPercent(0, 5, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => TokenFormat.FormatCacheHitPercent(1, 2, 2));
    }

    [Fact]
    public void T3358FormatCacheHitPercentRoundsOrdinaryHitsAtRequestedPrecision()
    {
        Assert.Equal("50", TokenFormat.FormatCacheHitPercent(1, 2, 1));
        Assert.Equal("50", TokenFormat.FormatCacheHitPercent(1, 2, 0));
        Assert.Equal("33", TokenFormat.FormatCacheHitPercent(1, 3, 0));
        Assert.Equal("67", TokenFormat.FormatCacheHitPercent(2, 3, 0));
        Assert.Equal("66.7", TokenFormat.FormatCacheHitPercent(2, 3, 1));
        Assert.Equal("13", TokenFormat.FormatCacheHitPercent(1, 8, 0));
        Assert.Equal("12.5", TokenFormat.FormatCacheHitPercent(1, 8, 1));
        Assert.Equal("14.3", TokenFormat.FormatCacheHitPercent(1, 7, 1));
        Assert.Equal("28.6", TokenFormat.FormatCacheHitPercent(2, 7, 1));
    }

    [Fact]
    public void T3359FormatCacheHitPercentNeverRoundsAPartialHitToOneHundred()
    {
        Assert.Equal("99.9", TokenFormat.FormatCacheHitPercent(999, 1_000, 0));
        Assert.Equal("99.8", TokenFormat.FormatCacheHitPercent(998, 1_000, 0));
        Assert.Equal("99.99", TokenFormat.FormatCacheHitPercent(9_999, 10_000, 0));
        Assert.Equal("99.95", TokenFormat.FormatCacheHitPercent(9_995, 10_000, 0));
        Assert.Equal("99.995", TokenFormat.FormatCacheHitPercent(99_995, 100_000, 0));
        Assert.Equal("99.95", TokenFormat.FormatCacheHitPercent(99_950, 100_000, 0));
        Assert.Equal("99.99", TokenFormat.FormatCacheHitPercent(9_999, 10_000, 1));
        Assert.Equal("99.9", TokenFormat.FormatCacheHitPercent(9_994, 10_000, 1));
    }
}
