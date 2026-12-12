namespace Dsh.Infra.Tests;

public sealed class FixedPaletteArtworkRulesTests
{
    [Fact]
    public void T1401UpstreamLiteralsArePinned()
    {
        Assert.Equal(36, FixedPaletteArtworkRules.DefaultSize);
        Assert.Equal("0 0 36 36", FixedPaletteArtworkRules.ViewBox);
        Assert.Equal("dsh_plugin_art_", FixedPaletteArtworkRules.IdPrefix);
        Assert.Equal("http://www.w3.org/2000/svg", FixedPaletteArtworkRules.Xmlns);
        Assert.Equal(
            "conic-gradient(from 90deg, rgb(65, 225, 172) 0deg, rgb(101, 142, 255) 62.0619deg, rgb(65, 225, 172) 360deg)",
            FixedPaletteArtworkRules.SearchConicGradient);
    }

    [Fact]
    public void T1402InstanceIdStripsEveryColonAndKeepsOtherCharacters()
    {
        Assert.Equal("dsh_plugin_art_r0", FixedPaletteArtworkRules.InstanceId(":r0:"));
        Assert.Equal("dsh_plugin_art_abc", FixedPaletteArtworkRules.InstanceId("a:b:c"));
        Assert.Equal("dsh_plugin_art_Ab.C_d-0", FixedPaletteArtworkRules.InstanceId("A:b.C_d-0"));
        Assert.Equal("dsh_plugin_art_", FixedPaletteArtworkRules.InstanceId(":"));
    }

    [Fact]
    public void T1403CanvasUsesUpstreamDefaultsAndForwardsSizeAndClass()
    {
        var terminal = FixedPaletteArtworkRules.Project(
            FixedPaletteArtworkKind.PluginTerminal, ":r1:");
        Assert.Equal("dsh_plugin_art_r1", terminal.InstanceId);
        Assert.Equal(36, terminal.Canvas.Width);
        Assert.Equal(36, terminal.Canvas.Height);
        Assert.Equal("0 0 36 36", terminal.Canvas.ViewBox);
        Assert.Null(terminal.Canvas.ClassName);
        Assert.False(terminal.Canvas.AriaHidden);
        Assert.Equal("none", terminal.Canvas.Fill);
        Assert.Equal("http://www.w3.org/2000/svg", terminal.Canvas.Xmlns);

        var sized = FixedPaletteArtworkRules.Project(
            FixedPaletteArtworkKind.PluginTerminal, "r2", size: 30, className: "deco");
        Assert.Equal(30, sized.Canvas.Width);
        Assert.Equal(30, sized.Canvas.Height);
        Assert.Equal("deco", sized.Canvas.ClassName);

        var emptyClass = FixedPaletteArtworkRules.Project(
            FixedPaletteArtworkKind.PluginTerminal, "r2", className: "");
        Assert.Equal("", emptyClass.Canvas.ClassName);
    }

    [Fact]
    public void T1404GuideArtworksAreHiddenFromAssistiveTechnology()
    {
        var browser = FixedPaletteArtworkRules.Project(
            FixedPaletteArtworkKind.GuideBrowser, ":r1:");
        var files = FixedPaletteArtworkRules.Project(
            FixedPaletteArtworkKind.GuideFiles, ":r1:");

        Assert.True(browser.Canvas.AriaHidden);
        Assert.True(files.Canvas.AriaHidden);
        Assert.True(FixedPaletteArtworkRules.IsGuideArtwork(FixedPaletteArtworkKind.GuideBrowser));
        Assert.True(FixedPaletteArtworkRules.IsGuideArtwork(FixedPaletteArtworkKind.GuideFiles));
        Assert.False(FixedPaletteArtworkRules.IsGuideArtwork(FixedPaletteArtworkKind.PluginTerminal));
    }

    [Fact]
    public void T1405GuideBrowserHasFourBlueStrokesAndOnlyOneSquareCap()
    {
        var projection = FixedPaletteArtworkRules.Project(
            FixedPaletteArtworkKind.GuideBrowser, ":r1:");
        Assert.Equal(4, projection.Paint.PathCount);
        Assert.Equal(0, projection.Paint.RectCount);
        Assert.Equal(4, projection.Paint.Strokes.Count);
        Assert.All(projection.Paint.Strokes, stroke =>
        {
            Assert.Equal("#539CFA", stroke.Color);
            Assert.Equal("2", stroke.Width);
        });
        var capped = Assert.Single(
            projection.Paint.Strokes, stroke => stroke.Linecap is not null);
        Assert.Equal("square", capped.Linecap);
        Assert.Empty(projection.Paint.Fills);
        Assert.Empty(projection.Paint.DefIds);
        Assert.Null(projection.Paint.ConicGradient);
    }

    [Fact]
    public void T1406GuideFilesMixesOneStrokeAndOneFilledFolder()
    {
        var projection = FixedPaletteArtworkRules.Project(
            FixedPaletteArtworkKind.GuideFiles, ":r1:");
        Assert.Equal(2, projection.Paint.PathCount);
        var stroke = Assert.Single(projection.Paint.Strokes);
        Assert.Equal("#FFCD78", stroke.Color);
        Assert.Equal("1.97886", stroke.Width);
        Assert.Null(stroke.Linecap);
        Assert.Equal("#FFBC4D", Assert.Single(projection.Paint.Fills));
        Assert.Empty(projection.Paint.DefIds);
    }

    [Fact]
    public void T1407TerminalHasTwoLightBlueStrokesAndNoGradient()
    {
        var projection = FixedPaletteArtworkRules.Project(
            FixedPaletteArtworkKind.PluginTerminal, ":r1:");
        Assert.Equal(2, projection.Paint.PathCount);
        Assert.Equal(2, projection.Paint.Strokes.Count);
        Assert.All(projection.Paint.Strokes, stroke =>
        {
            Assert.Equal("#679EFE", stroke.Color);
            Assert.Equal("3.5", stroke.Width);
        });
        Assert.Empty(projection.Paint.Fills);
        Assert.Empty(projection.Paint.Gradients);
        Assert.Empty(projection.Paint.DefIds);
        Assert.True(projection.Paint.AllReferencesResolve);
    }

    [Fact]
    public void T1408LoopUsesFourFillsAndOnePerInstanceGradient()
    {
        var projection = FixedPaletteArtworkRules.Project(
            FixedPaletteArtworkKind.PluginLoop, ":a:b:");
        Assert.Equal(4, projection.Paint.PathCount);
        Assert.Empty(projection.Paint.Strokes);
        Assert.Equal(
            ["#A797FC", "url(#dsh_plugin_art_aba)", "#4561EE", "#658EFF"],
            projection.Paint.Fills);
        var gradient = Assert.Single(projection.Paint.Gradients);
        Assert.Equal("dsh_plugin_art_aba", gradient.Id);
        Assert.Equal("#A23AE7", gradient.From);
        Assert.Equal("#E2E2E2", gradient.To);
        Assert.Equal("dsh_plugin_art_aba", Assert.Single(projection.Paint.DefIds));
        Assert.Equal("dsh_plugin_art_aba", Assert.Single(projection.Paint.References));
        Assert.True(projection.Paint.AllReferencesResolve);
    }

    [Fact]
    public void T1409SubagentUsesTwoOpaqueRectsAndTwoDistinctGradients()
    {
        var projection = FixedPaletteArtworkRules.Project(
            FixedPaletteArtworkKind.PluginSubagent, ":r7:");
        Assert.Equal(0, projection.Paint.PathCount);
        Assert.Equal(2, projection.Paint.RectCount);
        Assert.Equal(["0.8", "0.8"], projection.Paint.RectFillOpacities);
        Assert.Equal(
            ["url(#dsh_plugin_art_r7a)", "url(#dsh_plugin_art_r7b)"],
            projection.Paint.Fills);
        Assert.Equal(2, projection.Paint.Gradients.Count);
        Assert.Equal("dsh_plugin_art_r7a", projection.Paint.Gradients[0].Id);
        Assert.Equal("#45E7A4", projection.Paint.Gradients[0].From);
        Assert.Equal("#05909D", projection.Paint.Gradients[0].To);
        Assert.Equal("dsh_plugin_art_r7b", projection.Paint.Gradients[1].Id);
        Assert.Equal("#69B9FF", projection.Paint.Gradients[1].From);
        Assert.Equal("#324DE2", projection.Paint.Gradients[1].To);
        Assert.Equal(["dsh_plugin_art_r7a", "dsh_plugin_art_r7b"], projection.Paint.DefIds);
        Assert.True(projection.Paint.AllReferencesResolve);
    }

    [Fact]
    public void T1410SearchClipsTheConicGradientRingWithAPerInstanceId()
    {
        var projection = FixedPaletteArtworkRules.Project(
            FixedPaletteArtworkKind.PluginSearch, ":r8:");
        Assert.Equal(2, projection.Paint.PathCount);
        var stroke = Assert.Single(projection.Paint.Strokes);
        Assert.Equal("#658EFF", stroke.Color);
        Assert.Equal("3", stroke.Width);
        Assert.Equal(
            "conic-gradient(from 90deg, rgb(65, 225, 172) 0deg, rgb(101, 142, 255) 62.0619deg, rgb(65, 225, 172) 360deg)",
            projection.Paint.ConicGradient);
        Assert.Equal("dsh_plugin_art_r8ring", Assert.Single(projection.Paint.DefIds));
        Assert.Equal("dsh_plugin_art_r8ring", Assert.Single(projection.Paint.References));
        Assert.Empty(projection.Paint.Gradients);
        Assert.True(projection.Paint.AllReferencesResolve);
    }

    [Fact]
    public void T1411DefaultArtworkUsesOneTealToBlueGradient()
    {
        var projection = FixedPaletteArtworkRules.Project(
            FixedPaletteArtworkKind.PluginDefault, ":r9:");
        Assert.Equal(1, projection.Paint.PathCount);
        Assert.Equal("url(#dsh_plugin_art_r9a)", Assert.Single(projection.Paint.Fills));
        var gradient = Assert.Single(projection.Paint.Gradients);
        Assert.Equal("dsh_plugin_art_r9a", gradient.Id);
        Assert.Equal("#54ECE7", gradient.From);
        Assert.Equal("#658EFF", gradient.To);
        Assert.Equal("dsh_plugin_art_r9a", Assert.Single(projection.Paint.References));
        Assert.True(projection.Paint.AllReferencesResolve);
    }

    [Fact]
    public void T1412ReferencesMustResolveToThisInstancesDefs()
    {
        var loop = FixedPaletteArtworkRules.Project(
            FixedPaletteArtworkKind.PluginLoop, ":r1:");
        var foreign = loop.Paint with { References = ["dsh_plugin_art_r2a"] };
        Assert.False(foreign.AllReferencesResolve);

        var missing = loop.Paint with { DefIds = [], References = ["dsh_plugin_art_r1a"] };
        Assert.False(missing.AllReferencesResolve);

        var noReferences = loop.Paint with { References = [] };
        Assert.True(noReferences.AllReferencesResolve);
    }

    [Fact]
    public void T1413DistinctRawIdsProduceDistinctReferences()
    {
        var first = FixedPaletteArtworkRules.Project(
            FixedPaletteArtworkKind.PluginDefault, ":r1:");
        var second = FixedPaletteArtworkRules.Project(
            FixedPaletteArtworkKind.PluginDefault, ":r2:");
        Assert.NotEqual(first.InstanceId, second.InstanceId);
        Assert.Equal("url(#dsh_plugin_art_r1a)", Assert.Single(first.Paint.Fills));
        Assert.Equal("url(#dsh_plugin_art_r2a)", Assert.Single(second.Paint.Fills));
        Assert.Equal("dsh_plugin_art_r1a", Assert.Single(first.Paint.References));
        Assert.Equal("dsh_plugin_art_r2a", Assert.Single(second.Paint.References));
    }
}
