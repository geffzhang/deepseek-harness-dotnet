namespace Dsh.Infra.Tests;

public class TooltipBubbleRulesTests
{
    [Fact]
    public void T1207TooltipStructureConstantsAndSideAlignText()
    {
        Assert.Equal("tooltip", TooltipBubbleRules.Role);
        Assert.Equal("hidden", TooltipBubbleRules.InitialVisibility);
        Assert.Equal("data-side", TooltipBubbleRules.DataSide);
        Assert.Equal("data-portal", TooltipBubbleRules.DataPortal);
        Assert.Equal("data-pinned", TooltipBubbleRules.DataPinned);
        Assert.Equal("data-align", TooltipBubbleRules.DataAlign);
        Assert.Equal("data-has-shortcut", TooltipBubbleRules.DataHasShortcut);

        Assert.Equal("right", TooltipBubbleRules.SideText(TooltipSide.Right));
        Assert.Equal("bottom", TooltipBubbleRules.SideText(TooltipSide.Bottom));
        Assert.Equal("top", TooltipBubbleRules.SideText(TooltipSide.Top));
        Assert.Equal("center", TooltipBubbleRules.AlignText(TooltipAlign.Center));
        Assert.Equal("end", TooltipBubbleRules.AlignText(TooltipAlign.End));
    }

    [Fact]
    public void T1208BubbleShowsOnlyWhenPositionedEnabledAndUnsuppressed()
    {
        Assert.True(TooltipBubbleRules.Shown(true, false, false));
        Assert.False(TooltipBubbleRules.Shown(false, false, false));
        Assert.False(TooltipBubbleRules.Shown(true, true, false));
        Assert.False(TooltipBubbleRules.Shown(true, false, true));
    }

    [Fact]
    public void T1209LazyLabelResolvesOnlyWhenPositioned()
    {
        Assert.Equal("Timing details", TooltipBubbleRules.ResolvedLabel(true, "Timing details"));
        Assert.Null(TooltipBubbleRules.ResolvedLabel(false, "Timing details"));
        Assert.Null(TooltipBubbleRules.ResolvedLabel(true, null));
    }

    [Fact]
    public void T1210AriaLabelNeedsAShortcutAndDropsEmptyParts()
    {
        Assert.False(TooltipBubbleRules.HasShortcut(null));
        Assert.False(TooltipBubbleRules.HasShortcut([]));
        Assert.True(TooltipBubbleRules.HasShortcut(["⌘"]));

        Assert.Null(TooltipBubbleRules.AriaLabel("Reload", null));
        Assert.Null(TooltipBubbleRules.AriaLabel("Reload", []));
        Assert.Equal("Reload ⌘ R", TooltipBubbleRules.AriaLabel("Reload", ["⌘", "R"]));
        Assert.Equal("⌘ R", TooltipBubbleRules.AriaLabel(null, ["⌘", "R"]));
        Assert.Equal("⌘ R", TooltipBubbleRules.AriaLabel(string.Empty, ["⌘", "R"]));
        Assert.Null(TooltipBubbleRules.AriaLabel(null, [""]));
    }

    [Fact]
    public void T1211AnchorDescriptionMergesOnlyForVisibleClickBubble()
    {
        Assert.Equal("existing b1", TooltipBubbleRules.ComposeDescribedBy("existing", "b1", true, true));
        Assert.Equal("b1", TooltipBubbleRules.ComposeDescribedBy(null, "b1", true, true));
        Assert.Equal("b1", TooltipBubbleRules.ComposeDescribedBy(string.Empty, "b1", true, true));
        Assert.Equal("existing", TooltipBubbleRules.ComposeDescribedBy("existing", "b1", false, true));
        Assert.Equal("existing", TooltipBubbleRules.ComposeDescribedBy("existing", "b1", true, false));
        Assert.Null(TooltipBubbleRules.ComposeDescribedBy(null, null, true, true));
    }

    [Fact]
    public void T1212ClickBubbleConsumesEscapeAndDismissesOnEscapeOrTab()
    {
        Assert.True(TooltipBubbleRules.EscapeConsumed(true, true, "Escape"));
        Assert.False(TooltipBubbleRules.EscapeConsumed(true, true, "Tab"));
        Assert.False(TooltipBubbleRules.EscapeConsumed(false, true, "Escape"));
        Assert.False(TooltipBubbleRules.EscapeConsumed(true, false, "Escape"));

        Assert.True(TooltipBubbleRules.DismissKey(true, true, "Escape"));
        Assert.True(TooltipBubbleRules.DismissKey(true, true, "Tab"));
        Assert.False(TooltipBubbleRules.DismissKey(true, true, "a"));
        Assert.False(TooltipBubbleRules.DismissKey(false, true, "Escape"));
    }

    [Fact]
    public void T1213DefaultBubbleProjectionHasNoShortcutOrExtraAttributes()
    {
        var view = TooltipBubbleRules.Project(true, false, false, "Reload");

        Assert.True(view.Shown);
        Assert.Equal("tooltip", view.Role);
        Assert.Equal("right", view.SideText);
        Assert.False(view.PortalAttr);
        Assert.False(view.PinnedAttr);
        Assert.Equal("center", view.AlignText);
        Assert.False(view.HasShortcutAttr);
        Assert.Equal("hidden", view.Visibility);
        Assert.False(view.HasMaxWidth);
        Assert.Null(view.MaxWidth);
        Assert.Null(view.AriaLabel);
        Assert.Equal("Reload", view.ResolvedLabel);
        Assert.Null(view.Shortcuts);
        Assert.Null(view.AnchorDescribedBy);
    }

    [Fact]
    public void T1214BubbleCarriesPortalPinnedSideAlignAndMaxWidth()
    {
        var view = TooltipBubbleRules.Project(
            true, false, false, "Details", null,
            TooltipSide.Bottom, TooltipAlign.End, true, true, 240d);

        Assert.True(view.PortalAttr);
        Assert.True(view.PinnedAttr);
        Assert.Equal("bottom", view.SideText);
        Assert.Equal("end", view.AlignText);
        Assert.True(view.HasMaxWidth);
        Assert.Equal(240d, view.MaxWidth);
    }

    [Fact]
    public void T1215VisibleShortcutsReuseShortcutKeysPresentation()
    {
        var view = TooltipBubbleRules.Project(
            true, false, false, "Reload", ["Ctrl", "+", "R"]);

        Assert.True(view.HasShortcutAttr);
        Assert.Equal("Reload Ctrl + R", view.AriaLabel);
        Assert.NotNull(view.Shortcuts);
        Assert.True(view.Shortcuts!.TooltipClass);
        Assert.True(view.Shortcuts.JoinedClass);
        Assert.Equal(
            [ShortcutKeyKind.Key, ShortcutKeyKind.Separator, ShortcutKeyKind.Key],
            view.Shortcuts.Kinds);
    }

    [Fact]
    public void T1216HiddenBubbleResolvesNoLabelAndKeepsAnchorDescription()
    {
        var view = TooltipBubbleRules.Project(
            true, false, true, "Reload", ["⌘", "R"],
            openOnClick: true, bubbleId: "b1", existingDescription: "existing");

        Assert.False(view.Shown);
        Assert.Null(view.ResolvedLabel);
        Assert.Null(view.AriaLabel);
        Assert.Null(view.Shortcuts);
        Assert.Equal("existing", view.AnchorDescribedBy);
    }

    [Fact]
    public void T1217ClickBubbleJoinsExistingDescriptionWithBubbleId()
    {
        var view = TooltipBubbleRules.Project(
            true, false, false, "Plugin information", null,
            openOnClick: true, bubbleId: "b1", existingDescription: "existing-description");

        Assert.Equal("existing-description b1", view.AnchorDescribedBy);
    }

    [Fact]
    public void T1218DisabledBubbleIsAbsentEvenWithPositionAndShortcut()
    {
        var view = TooltipBubbleRules.Project(
            true, true, false, "Reload", ["⌘", "R"], openOnClick: true, bubbleId: "b1");

        Assert.False(view.Shown);
        Assert.Null(view.ResolvedLabel);
        Assert.True(view.HasShortcutAttr);
        Assert.Null(view.Shortcuts);
        Assert.Null(view.AnchorDescribedBy);
    }
}
