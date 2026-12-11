namespace Dsh.Infra.Tests;

public class PermissionIconRulesTests
{
    [Fact]
    public void T1276SharedIconSeatConstants()
    {
        Assert.Equal(16, PermissionIconRules.DefaultSize);
        Assert.Equal(1d, LinkIconRules.RegularStroke);
        Assert.Equal(1.3d, LinkIconRules.MediumStroke);
        Assert.Equal("0 0 16 16", LinkIconRules.ArtworkViewBox);
        Assert.Equal("none", LinkIconRules.NoFill);
        Assert.Equal("currentColor", LinkIconRules.CurrentColor);
    }

    [Fact]
    public void T1277EachPermissionGlyphHasItsOwnToken()
    {
        var tokens = Enum.GetValues<PermissionIconKind>()
            .Select(kind => PermissionIconRules.ProjectRegular(kind).Artwork)
            .ToArray();
        Assert.Equal(["read-only", "workspace-write", "full-access", "auto-review"], tokens);
    }

    [Fact]
    public void T1278DefaultProjectionUsesTheSharedSixteenUnitSeat()
    {
        foreach (var kind in Enum.GetValues<PermissionIconKind>())
        {
            var projected = PermissionIconRules.ProjectRegular(kind);
            Assert.Equal(16, projected.Size);
            Assert.Equal("0 0 16 16", projected.ViewBox);
            Assert.Equal("none", projected.Fill);
            Assert.Equal("currentColor", projected.Stroke);
            Assert.True(projected.AriaHidden);
        }
    }

    [Fact]
    public void T1279RegularStrokeIsOnePixel()
    {
        foreach (var kind in Enum.GetValues<PermissionIconKind>())
        {
            Assert.Equal(1d, PermissionIconRules.ProjectRegular(kind).StrokeWidth);
        }
    }

    [Fact]
    public void T1280MediumStrokeIsOnePointThreePixels()
    {
        foreach (var kind in Enum.GetValues<PermissionIconKind>())
        {
            Assert.Equal(1.3d, PermissionIconRules.ProjectMedium(kind).StrokeWidth);
        }
    }

    [Fact]
    public void T1281ExplicitSizeAndClassNameLandOnTheSvg()
    {
        var sized = PermissionIconRules.ProjectRegular(PermissionIconKind.FullAccess, 20, "x");
        Assert.Equal(20, sized.Size);
        Assert.Equal("x", sized.ClassName);
        Assert.Null(PermissionIconRules.ProjectRegular(PermissionIconKind.FullAccess, className: string.Empty).ClassName);
    }

    [Fact]
    public void T1282OnlyWorkspaceWriteHasFilledPaths()
    {
        Assert.Equal(3, PermissionIconRules.ProjectRegular(PermissionIconKind.WorkspaceWrite).FilledPathCount);
        foreach (var kind in Enum.GetValues<PermissionIconKind>().Where(kind => kind != PermissionIconKind.WorkspaceWrite))
        {
            Assert.Equal(0, PermissionIconRules.ProjectRegular(kind).FilledPathCount);
        }
    }

    [Fact]
    public void T1283RoundJoinFollowsTheArtworkBranches()
    {
        Assert.True(PermissionIconRules.ProjectRegular(PermissionIconKind.ReadOnly).RoundJoin);
        Assert.False(PermissionIconRules.ProjectRegular(PermissionIconKind.WorkspaceWrite).RoundJoin);
        Assert.True(PermissionIconRules.ProjectRegular(PermissionIconKind.FullAccess).RoundJoin);
        Assert.True(PermissionIconRules.ProjectRegular(PermissionIconKind.AutoReview).RoundJoin);
    }

    [Fact]
    public void T1284OnlyAutoReviewHasRoundCap()
    {
        Assert.True(PermissionIconRules.ProjectRegular(PermissionIconKind.AutoReview).RoundCap);
        foreach (var kind in Enum.GetValues<PermissionIconKind>().Where(kind => kind != PermissionIconKind.AutoReview))
        {
            Assert.False(PermissionIconRules.ProjectRegular(kind).RoundCap);
        }
    }

    [Fact]
    public void T1285NoHardCodedColorLeaksIntoTheProjection()
    {
        foreach (var kind in Enum.GetValues<PermissionIconKind>())
        {
            var projected = PermissionIconRules.ProjectRegular(kind);
            Assert.DoesNotContain("#", projected.Stroke, StringComparison.Ordinal);
            Assert.DoesNotContain("#", projected.Fill, StringComparison.Ordinal);
            Assert.DoesNotContain("#", projected.Artwork, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void T1286KindSurvivesTheProjection()
    {
        foreach (var kind in Enum.GetValues<PermissionIconKind>())
        {
            Assert.Equal(kind, PermissionIconRules.ProjectRegular(kind).Kind);
            Assert.Equal(kind, PermissionIconRules.ProjectMedium(kind).Kind);
        }
    }

    [Fact]
    public void T1287WeightsOnlyDifferInStrokeWidth()
    {
        foreach (var kind in Enum.GetValues<PermissionIconKind>())
        {
            var regular = PermissionIconRules.ProjectRegular(kind);
            var medium = PermissionIconRules.ProjectMedium(kind);
            Assert.Equal(regular with { StrokeWidth = 1.3d }, medium);
        }
    }
}
