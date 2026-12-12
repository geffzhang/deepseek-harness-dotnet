namespace Dsh.Infra.Tests;

public class BrandMarkRulesTests
{
    [Fact]
    public void T1288BrandMarkConstantsUseUpstreamLiterals()
    {
        Assert.Equal(24, BrandMarkRules.DefaultSize);
        Assert.Equal(23.16d, BrandMarkRules.FishWidthUnits);
        Assert.Equal(17.04d, BrandMarkRules.FishHeightUnits);
        Assert.Equal("0 0 23.16 17.04", BrandMarkRules.FishViewBox);
        Assert.Equal(24d, BrandMarkRules.WordmarkHeightUnits);
        Assert.Equal(182, BrandMarkRules.WordmarkWithMarkWidth);
        Assert.Equal(156, BrandMarkRules.WordmarkWithoutMarkWidth);
        Assert.Equal("0 0 182 24", BrandMarkRules.WordmarkWithMarkViewBox);
        Assert.Equal("26 0 156 24", BrandMarkRules.WordmarkWithoutMarkViewBox);
        Assert.Equal("var(--dsw-alias-label-primary-inverted)", BrandMarkRules.BadgeFillToken);
    }

    [Fact]
    public void T1289FishLogoDefaultsToTwentyFourWidth()
    {
        var fish = BrandMarkRules.FishLogo();
        Assert.Equal(24d, fish.Width);
        Assert.Equal(24d * 17.04d / 23.16d, fish.Height, 10);
        Assert.Equal("0 0 23.16 17.04", fish.ViewBox);
        Assert.Equal("none", fish.Fill);
        Assert.Equal("currentColor", fish.PathFill);
        Assert.True(fish.AriaHidden);
        Assert.Null(fish.ClassName);
    }

    [Fact]
    public void T1290FishLogoKeepsItsAspectRatioAtExplicitSize()
    {
        var fish = BrandMarkRules.FishLogo(12, "x");
        Assert.Equal(12d, fish.Width);
        Assert.Equal(12d * 17.04d / 23.16d, fish.Height, 10);
        Assert.Equal("x", fish.ClassName);
    }

    [Fact]
    public void T1291FishLogoDoesNotBecomeSquare()
    {
        var fish = BrandMarkRules.FishLogo();
        Assert.NotEqual(fish.Width, fish.Height);
        Assert.Equal(24d * 17.04d / 23.16d, fish.Height, 10);
    }

    [Fact]
    public void T1292FishLogoEmptyClassDoesNotEnterProjection()
    {
        Assert.Null(BrandMarkRules.FishLogo(className: string.Empty).ClassName);
    }

    [Fact]
    public void T1293WordmarkDefaultsToTheMarkedArtwork()
    {
        var wordmark = BrandMarkRules.Wordmark();
        Assert.True(wordmark.IncludeMark);
        Assert.Equal(182, wordmark.ArtworkWidthUnits);
        Assert.Equal(182d, wordmark.Width);
        Assert.Equal(24d, wordmark.Height);
        Assert.Equal("0 0 182 24", wordmark.ViewBox);
    }

    [Fact]
    public void T1294WordmarkWithoutMarkNarrowsTheViewBox()
    {
        var wordmark = BrandMarkRules.Wordmark(includeMark: false);
        Assert.False(wordmark.IncludeMark);
        Assert.Equal(156, wordmark.ArtworkWidthUnits);
        Assert.Equal(156d, wordmark.Width);
        Assert.Equal(24d, wordmark.Height);
        Assert.Equal("26 0 156 24", wordmark.ViewBox);
    }

    [Fact]
    public void T1295WordmarkWidthScalesWithExplicitHeight()
    {
        Assert.Equal(91d, BrandMarkRules.Wordmark(12).Width, 10);
        Assert.Equal(12d, BrandMarkRules.Wordmark(12).Height);
        Assert.Equal(78d, BrandMarkRules.Wordmark(12, includeMark: false).Width, 10);
    }

    [Fact]
    public void T1296WordmarkClassFollowsTheSharedSeat()
    {
        Assert.Equal("x", BrandMarkRules.Wordmark(className: "x").ClassName);
        Assert.Null(BrandMarkRules.Wordmark(className: string.Empty).ClassName);
    }

    [Fact]
    public void T1297WordmarkArtworkStructureIsStable()
    {
        foreach (var includeMark in new[] { true, false })
        {
            var wordmark = BrandMarkRules.Wordmark(includeMark: includeMark);
            Assert.True(wordmark.HasWhaleClip);
            Assert.True(wordmark.HasBadgeClip);
            Assert.Equal("var(--dsw-alias-label-primary-inverted)", wordmark.BadgeFillToken);
            Assert.Equal("none", wordmark.Fill);
            Assert.True(wordmark.AriaHidden);
        }
    }

    [Fact]
    public void T1298WordmarkWidthUsesRealDivision()
    {
        Assert.Equal(20d * 182d / 24d, BrandMarkRules.Wordmark(20).Width, 10);
        Assert.Equal(130d, BrandMarkRules.Wordmark(20, includeMark: false).Width, 10);
    }

    [Fact]
    public void T1299FishHeightUsesTheNativeRatioNotTheSeat()
    {
        Assert.Equal(20d * 17.04d / 23.16d, BrandMarkRules.FishLogo(20).Height, 10);
    }

    [Fact]
    public void T1300IncludeMarkOnlyChangesWidthAndViewBox()
    {
        var marked = BrandMarkRules.Wordmark(20);
        var plain = BrandMarkRules.Wordmark(20, includeMark: false);
        Assert.Equal(marked.Height, plain.Height);
        Assert.Equal(marked.Fill, plain.Fill);
        Assert.Equal(marked.AriaHidden, plain.AriaHidden);
        Assert.Equal(marked.BadgeFillToken, plain.BadgeFillToken);
        Assert.NotEqual(marked.Width, plain.Width);
        Assert.NotEqual(marked.ViewBox, plain.ViewBox);
    }
}
