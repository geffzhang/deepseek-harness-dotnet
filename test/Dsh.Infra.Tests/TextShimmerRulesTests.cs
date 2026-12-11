namespace Dsh.Infra.Tests;

public class TextShimmerRulesTests
{
    [Fact]
    public void T1186ShimmerDomAttributesUseUpstreamLiterals()
    {
        Assert.Equal("data-shimmer", TextShimmerRules.DataShimmerAttribute);
        Assert.Equal("true", TextShimmerRules.DataShimmerValue);
        Assert.Equal("data-shimmer-text", TextShimmerRules.DataTextAttribute);
        Assert.Equal("true", TextShimmerRules.AriaHiddenValue);
        Assert.Equal("inert", TextShimmerRules.InertAttribute);
    }

    [Fact]
    public void T1187ContextGatesSeparateRootContentAndDecoration()
    {
        Assert.False(TextShimmerRules.IsNested(ShimmerContext.Root));
        Assert.True(TextShimmerRules.IsNested(ShimmerContext.Content));
        Assert.True(TextShimmerRules.IsNested(ShimmerContext.Decoration));

        Assert.True(TextShimmerRules.GenerateText(ShimmerContext.Decoration, true));
        Assert.False(TextShimmerRules.GenerateText(ShimmerContext.Decoration, false));
        Assert.False(TextShimmerRules.GenerateText(ShimmerContext.Content, true));
        Assert.False(TextShimmerRules.GenerateText(ShimmerContext.Root, true));

        Assert.Equal(1, TextShimmerRules.DecorationCount(ShimmerContext.Root, true));
        Assert.Equal(0, TextShimmerRules.DecorationCount(ShimmerContext.Root, false));
        Assert.Equal(0, TextShimmerRules.DecorationCount(ShimmerContext.Content, true));
        Assert.Equal(0, TextShimmerRules.DecorationCount(ShimmerContext.Decoration, true));

        Assert.True(TextShimmerRules.UsesTextContentForChild(true));
        Assert.False(TextShimmerRules.UsesTextContentForChild(false));
        Assert.True(TextShimmerRules.AppliesContentClassName(ShimmerContext.Root));
        Assert.False(TextShimmerRules.AppliesContentClassName(ShimmerContext.Content));
        Assert.False(TextShimmerRules.AppliesContentClassName(ShimmerContext.Decoration));
    }

    [Fact]
    public void T1188ActiveRootStringKeepsTextAndGeneratesInertCopy()
    {
        var view = TextShimmerRules.Project(
            ShimmerContext.Root, true, true, "Reading", "row", "body");

        Assert.Equal(ShimmerRenderMode.Root, view.Mode);
        Assert.True(view.ActiveMarker);
        Assert.True(view.HasDecoration);
        Assert.True(view.DecorationAriaHidden);
        Assert.True(view.DecorationInert);
        Assert.True(view.HasSweep);
        Assert.True(view.HasHighlight);
        Assert.True(view.GeneratedDecorationText);
        Assert.Equal("Reading", view.DataShimmerText);
        Assert.True(view.BaseShowsText);
        Assert.Equal("Reading", view.BaseText);
        Assert.False(view.HighlightShowsText);
        Assert.Null(view.HighlightText);
        Assert.Equal("row", view.OuterClassName);
        Assert.Equal("body", view.ContentClassName);
    }

    [Fact]
    public void T1189InactiveRootHasNoDecorationOrMarker()
    {
        var view = TextShimmerRules.Project(
            ShimmerContext.Root, false, true, "Read", "row", "body");

        Assert.Equal(ShimmerRenderMode.Root, view.Mode);
        Assert.False(view.ActiveMarker);
        Assert.False(view.HasDecoration);
        Assert.False(view.DecorationAriaHidden);
        Assert.False(view.DecorationInert);
        Assert.False(view.HasSweep);
        Assert.False(view.HasHighlight);
        Assert.False(view.GeneratedDecorationText);
        Assert.Null(view.DataShimmerText);
        Assert.True(view.BaseShowsText);
        Assert.Equal("Read", view.BaseText);
        Assert.False(view.HighlightShowsText);
        Assert.Null(view.HighlightText);
        Assert.Equal("body", view.ContentClassName);
    }

    [Fact]
    public void T1190ActiveRootNonStringRendersHighlightChildren()
    {
        var view = TextShimmerRules.Project(
            ShimmerContext.Root, true, false, null, "row", "body");

        Assert.True(view.HasDecoration);
        Assert.False(view.GeneratedDecorationText);
        Assert.Null(view.DataShimmerText);
        Assert.True(view.BaseShowsText);
        Assert.Null(view.BaseText);
        Assert.True(view.HighlightShowsText);
        Assert.Null(view.HighlightText);
    }

    [Fact]
    public void T1191ContentNestedStringIgnoresActivityAndContentClass()
    {
        var view = TextShimmerRules.Project(
            ShimmerContext.Content, true, true, "Read", "frag", "ignored");

        Assert.Equal(ShimmerRenderMode.TextContentOnly, view.Mode);
        Assert.False(view.ActiveMarker);
        Assert.False(view.HasDecoration);
        Assert.False(view.DecorationAriaHidden);
        Assert.False(view.DecorationInert);
        Assert.False(view.HasSweep);
        Assert.False(view.HasHighlight);
        Assert.False(view.GeneratedDecorationText);
        Assert.Null(view.DataShimmerText);
        Assert.True(view.BaseShowsText);
        Assert.Equal("Read", view.BaseText);
        Assert.False(view.HighlightShowsText);
        Assert.Null(view.HighlightText);
        Assert.Equal("frag", view.OuterClassName);
        Assert.Null(view.ContentClassName);
    }

    [Fact]
    public void T1192DecorationNestedStringBecomesDataAttributeOnly()
    {
        var view = TextShimmerRules.Project(
            ShimmerContext.Decoration, true, true, "Read", "frag", "ignored");

        Assert.Equal(ShimmerRenderMode.TextContentOnly, view.Mode);
        Assert.True(view.GeneratedDecorationText);
        Assert.Equal("Read", view.DataShimmerText);
        Assert.False(view.BaseShowsText);
        Assert.Null(view.BaseText);
        Assert.False(view.HighlightShowsText);
        Assert.Null(view.HighlightText);
        Assert.Equal("frag", view.OuterClassName);
        Assert.Null(view.ContentClassName);
    }

    [Fact]
    public void T1193DecorationNestedNonStringKeepsItsChildren()
    {
        var view = TextShimmerRules.Project(
            ShimmerContext.Decoration, true, false, null, "frag", null);

        Assert.False(view.GeneratedDecorationText);
        Assert.Null(view.DataShimmerText);
        Assert.True(view.BaseShowsText);
        Assert.Null(view.BaseText);
        Assert.False(view.HasDecoration);
        Assert.Null(view.ContentClassName);
    }

    [Fact]
    public void T1194NestedStringChildrenDoNotCreateAnotherDecoration()
    {
        var content = TextShimmerRules.Project(
            ShimmerContext.Content, true, true, "A", null, null);
        var decoration = TextShimmerRules.Project(
            ShimmerContext.Decoration, true, true, "B", null, null);
        var root = TextShimmerRules.Project(
            ShimmerContext.Root, true, true, "C", null, null);

        Assert.Equal(0, TextShimmerRules.DecorationCount(ShimmerContext.Content, true));
        Assert.Equal(0, TextShimmerRules.DecorationCount(ShimmerContext.Decoration, true));
        Assert.Equal(1, TextShimmerRules.DecorationCount(ShimmerContext.Root, true));
        Assert.False(content.HasDecoration);
        Assert.False(decoration.HasDecoration);
        Assert.True(root.HasDecoration);
    }

    [Fact]
    public void T1195RootAndNestedModesStayDistinctForTheSameText()
    {
        var root = TextShimmerRules.Project(
            ShimmerContext.Root, false, true, "Read", "row", "body");
        var nested = TextShimmerRules.Project(
            ShimmerContext.Content, false, true, "Read", "frag", "body");

        Assert.Equal(ShimmerRenderMode.Root, root.Mode);
        Assert.Equal(ShimmerRenderMode.TextContentOnly, nested.Mode);
        Assert.Equal("body", root.ContentClassName);
        Assert.Null(nested.ContentClassName);
        Assert.Equal("Read", root.BaseText);
        Assert.Equal("Read", nested.BaseText);
    }
}
