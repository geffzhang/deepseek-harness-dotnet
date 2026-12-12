namespace Dsh.Infra.Tests;

public class ReferenceIconRulesTests
{
    [Fact]
    public void T1334ConstantsUseUpstreamLiterals()
    {
        Assert.Equal(16, ReferenceIconRules.DefaultSize);
        Assert.Equal("ChatLinesOutlineArtwork", ReferenceIconRules.SessionArtwork);
        Assert.Equal("BrowseOutlineArtwork", ReferenceIconRules.FileArtwork);
        Assert.Equal("FolderCloseArtwork", ReferenceIconRules.FolderArtwork);
    }

    [Theory]
    [InlineData(ReferenceIconKind.Session, "ChatLinesOutlineArtwork")]
    [InlineData(ReferenceIconKind.File, "BrowseOutlineArtwork")]
    [InlineData(ReferenceIconKind.Folder, "FolderCloseArtwork")]
    public void T1335ArtworkSelectsTheSharedGlyph(ReferenceIconKind kind, string artwork)
    {
        Assert.Equal(artwork, ReferenceIconRules.Artwork(kind));
    }

    [Fact]
    public void T1336RegularDefaultsToSixteenAndOnePixelStroke()
    {
        var icon = ReferenceIconRules.ProjectRegular(ReferenceIconKind.Session);

        Assert.Equal(ReferenceIconKind.Session, icon.Kind);
        Assert.Equal("ChatLinesOutlineArtwork", icon.Artwork);
        Assert.Equal(16, icon.Size);
        Assert.Equal("0 0 16 16", icon.ViewBox);
        Assert.Equal("none", icon.Fill);
        Assert.Equal("currentColor", icon.Stroke);
        Assert.Equal(1d, icon.StrokeWidth);
        Assert.True(icon.AriaHidden);
        Assert.Null(icon.ClassName);
    }

    [Fact]
    public void T1337MediumDefaultsToSixteenAndOnePointThreeStroke()
    {
        var icon = ReferenceIconRules.ProjectMedium(ReferenceIconKind.File);

        Assert.Equal(ReferenceIconKind.File, icon.Kind);
        Assert.Equal("BrowseOutlineArtwork", icon.Artwork);
        Assert.Equal(16, icon.Size);
        Assert.Equal("0 0 16 16", icon.ViewBox);
        Assert.Equal(1.3d, icon.StrokeWidth);
        Assert.Null(icon.ClassName);
    }

    [Fact]
    public void T1338ExplicitSizesAndClassesAreProjected()
    {
        var regular = ReferenceIconRules.ProjectRegular(ReferenceIconKind.Folder, 12, "x");
        var medium = ReferenceIconRules.ProjectMedium(ReferenceIconKind.Session, 20, "y");

        Assert.Equal(12, regular.Size);
        Assert.Equal("x", regular.ClassName);
        Assert.Equal(20, medium.Size);
        Assert.Equal("y", medium.ClassName);
    }

    [Fact]
    public void T1339EmptyClassNameDoesNotEnterProjection()
    {
        Assert.Null(ReferenceIconRules.ProjectRegular(ReferenceIconKind.File, className: string.Empty).ClassName);
        Assert.Null(ReferenceIconRules.ProjectMedium(ReferenceIconKind.File, className: string.Empty).ClassName);
    }

    [Theory]
    [InlineData(ReferenceIconKind.Session, 3, 0)]
    [InlineData(ReferenceIconKind.File, 2, 1)]
    [InlineData(ReferenceIconKind.Folder, 2, 0)]
    public void T1340PathCountsFollowTheSharedArtwork(
        ReferenceIconKind kind,
        int strokePaths,
        int fillPaths)
    {
        var icon = ReferenceIconRules.ProjectRegular(kind);

        Assert.Equal(strokePaths, icon.StrokePathCount);
        Assert.Equal(fillPaths, icon.FillPathCount);
    }

    [Fact]
    public void T1341EveryKindSharesTheCanvasAndPaintTokens()
    {
        foreach (var kind in Enum.GetValues<ReferenceIconKind>())
        {
            var icon = ReferenceIconRules.ProjectRegular(kind);
            Assert.Equal("0 0 16 16", icon.ViewBox);
            Assert.Equal("none", icon.Fill);
            Assert.Equal("currentColor", icon.Stroke);
            Assert.True(icon.AriaHidden);
        }
    }

    [Fact]
    public void T1342WeightsOnlyChangeTheStrokeWidth()
    {
        foreach (var kind in Enum.GetValues<ReferenceIconKind>())
        {
            var regular = ReferenceIconRules.ProjectRegular(kind, 12, "x");
            var medium = ReferenceIconRules.ProjectMedium(kind, 12, "x");

            Assert.Equal(regular with { StrokeWidth = 1.3d }, medium);
        }
    }

    [Fact]
    public void T1343KindAndArtworkStayPairedInBothWeights()
    {
        var pairs = Enum.GetValues<ReferenceIconKind>()
            .Select(kind => (kind, Regular: ReferenceIconRules.ProjectRegular(kind).Artwork,
                Medium: ReferenceIconRules.ProjectMedium(kind).Artwork))
            .ToArray();

        Assert.Equal(3, pairs.Length);
        Assert.All(pairs, pair => Assert.Equal(pair.Regular, pair.Medium));
        Assert.Equal(
            ["ChatLinesOutlineArtwork", "BrowseOutlineArtwork", "FolderCloseArtwork"],
            pairs.Select(pair => pair.Regular));
    }

    [Fact]
    public void T1344NoGlyphUsesAFixedColorLiteral()
    {
        foreach (var kind in Enum.GetValues<ReferenceIconKind>())
        {
            var icon = ReferenceIconRules.ProjectMedium(kind);
            Assert.Equal("currentColor", icon.Stroke);
            Assert.Equal("none", icon.Fill);
        }
    }

    [Fact]
    public void T1345UnknownKindIsRejectedByArtworkSelection()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ReferenceIconRules.Artwork((ReferenceIconKind)99));
    }

    [Fact]
    public void T1346UnknownKindIsRejectedByBothProjections()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ReferenceIconRules.ProjectRegular((ReferenceIconKind)99));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ReferenceIconRules.ProjectMedium((ReferenceIconKind)99));
    }

    [Fact]
    public void T1347DefaultSizeIsDistinctFromLinkIconsDefault()
    {
        Assert.Equal(16, ReferenceIconRules.ProjectRegular(ReferenceIconKind.Folder).Size);
        Assert.Equal(14, LinkIconRules.DefaultSize);
    }
}
