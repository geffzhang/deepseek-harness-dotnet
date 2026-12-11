namespace Dsh.Infra.Tests;

public class MenuEntryRulesTests
{
    [Fact]
    public void T1125KindUsesExactTypeStringsOnly()
    {
        Assert.Equal(MenuEntryKind.Item, MenuEntryRules.KindOf(null));
        Assert.Equal(MenuEntryKind.Separator, MenuEntryRules.KindOf("separator"));
        Assert.Equal(MenuEntryKind.Label, MenuEntryRules.KindOf("label"));
        Assert.Equal(MenuEntryKind.Item, MenuEntryRules.KindOf("item"));
        Assert.Equal(MenuEntryKind.Item, MenuEntryRules.KindOf("Separator"));
    }

    [Fact]
    public void T1126EmptySubmenuDoesNotCount()
    {
        Assert.False(MenuEntryRules.HasSubmenu(0));
        Assert.True(MenuEntryRules.HasSubmenu(1));
        Assert.True(MenuEntryRules.HasSubmenu(3));
    }

    [Fact]
    public void T1127SubmenuOpenNeedsParentAndIdMatch()
    {
        Assert.True(MenuEntryRules.SubmenuOpen(true, "p", "p"));
        Assert.False(MenuEntryRules.SubmenuOpen(true, "other", "p"));
        Assert.False(MenuEntryRules.SubmenuOpen(true, null, "p"));
        Assert.False(MenuEntryRules.SubmenuOpen(false, "p", "p"));
    }

    [Fact]
    public void T1128SelectedComesFromEitherSource()
    {
        Assert.True(MenuEntryRules.Selected("a", "a", null));
        Assert.True(MenuEntryRules.Selected("a", "b", new[] { "a" }));
        Assert.False(MenuEntryRules.Selected("a", "b", Array.Empty<string>()));
        Assert.False(MenuEntryRules.Selected("a", null, null));
    }

    [Fact]
    public void T1129CheckAndFillAreMutuallyExclusive()
    {
        Assert.True(MenuEntryRules.CheckVisible(true, MenuSelectionMode.Check));
        Assert.False(MenuEntryRules.FillSelected(true, MenuSelectionMode.Check));
        Assert.False(MenuEntryRules.CheckVisible(true, MenuSelectionMode.Fill));
        Assert.True(MenuEntryRules.FillSelected(true, MenuSelectionMode.Fill));
        Assert.False(MenuEntryRules.CheckVisible(false, MenuSelectionMode.Check));
        Assert.False(MenuEntryRules.FillSelected(false, MenuSelectionMode.Fill));
    }

    [Fact]
    public void T1130ActivationGatesDisabledAndSubmenuParents()
    {
        Assert.Equal(MenuActivation.Select, MenuEntryRules.Activation(false, false));
        Assert.Equal(MenuActivation.OpenSubmenu, MenuEntryRules.Activation(false, true));
        Assert.Equal(MenuActivation.None, MenuEntryRules.Activation(true, false));
        Assert.Equal(MenuActivation.None, MenuEntryRules.Activation(true, true));
    }

    [Fact]
    public void T1131AriaPropertiesHaveDistinctAbsentForms()
    {
        Assert.Null(MenuEntryRules.AriaKeysShortcuts(null));
        Assert.Equal(string.Empty, MenuEntryRules.AriaKeysShortcuts(string.Empty));
        Assert.Equal("Control+P", MenuEntryRules.AriaKeysShortcuts("Control+P"));

        Assert.Equal("menu", MenuEntryRules.AriaHasPopup(true));
        Assert.Equal(MenuEntryRules.SubmenuHasPopup, "menu");
        Assert.Null(MenuEntryRules.AriaHasPopup(false));
        Assert.Equal("true", MenuEntryRules.AriaExpanded(true, true));
        Assert.Equal("false", MenuEntryRules.AriaExpanded(true, false));
        Assert.Null(MenuEntryRules.AriaExpanded(false, false));
        Assert.Null(MenuEntryRules.AriaExpanded(false, true));
    }

    [Fact]
    public void T1132ScrollableRejectsOnlyNonEmptyItemSubmenus()
    {
        Assert.True(MenuEntryRules.Scrollable(Array.Empty<MenuEntryShape>()));
        Assert.True(MenuEntryRules.Scrollable(new[]
        {
            new MenuEntryShape(MenuEntryKind.Item, 0),
        }));
        Assert.False(MenuEntryRules.Scrollable(new[]
        {
            new MenuEntryShape(MenuEntryKind.Item, 1),
        }));
        Assert.True(MenuEntryRules.Scrollable(new[]
        {
            new MenuEntryShape(MenuEntryKind.Item, 0),
            new MenuEntryShape(MenuEntryKind.Label, 2),
            new MenuEntryShape(MenuEntryKind.Separator, 1),
        }));
    }

    [Fact]
    public void T1133FooterNeedsAtLeastOneRow()
    {
        Assert.False(MenuEntryRules.FooterVisible(0));
        Assert.True(MenuEntryRules.FooterVisible(1));
        Assert.True(MenuEntryRules.FooterVisible(2));
    }

    [Fact]
    public void T1134ProjectionCarriesPlainSelectedRow()
    {
        var view = MenuEntryRules.Project(
            type: null,
            id: "a",
            hasIcon: true,
            hasShortcut: true,
            shortcutAria: "Control+P",
            selectedId: "a");

        Assert.Equal(MenuEntryKind.Item, view.Kind);
        Assert.Equal(MenuActivation.Select, view.Activation);
        Assert.False(view.HasSubmenu);
        Assert.False(view.SubmenuOpen);
        Assert.True(view.Selected);
        Assert.True(view.CheckVisible);
        Assert.False(view.FillSelected);
        Assert.False(view.DangerClass);
        Assert.True(view.LeadingIconVisible);
        Assert.True(view.ShortcutVisible);
        Assert.Equal("Control+P", view.AriaKeysShortcuts);
        Assert.Null(view.AriaHasPopup);
        Assert.Null(view.AriaExpanded);
    }

    [Fact]
    public void T1135ProjectionCarriesSubmenuParentAndNonItemRows()
    {
        var parent = MenuEntryRules.Project(
            type: null,
            id: "p",
            danger: true,
            hasShortcut: true,
            shortcutAria: string.Empty,
            submenuCount: 2,
            openSubmenuId: "p",
            selectedIds: new[] { "p" },
            selection: MenuSelectionMode.Fill);

        Assert.Equal(MenuActivation.OpenSubmenu, parent.Activation);
        Assert.True(parent.HasSubmenu);
        Assert.True(parent.SubmenuOpen);
        Assert.True(parent.Selected);
        Assert.False(parent.CheckVisible);
        Assert.True(parent.FillSelected);
        Assert.True(parent.DangerClass);
        Assert.True(parent.ShortcutVisible);
        Assert.Equal(string.Empty, parent.AriaKeysShortcuts);
        Assert.Equal("menu", parent.AriaHasPopup);
        Assert.Equal("true", parent.AriaExpanded);

        var disabledParent = MenuEntryRules.Project(type: null, id: "p", disabled: true, submenuCount: 1);
        Assert.Equal(MenuActivation.None, disabledParent.Activation);
        Assert.Equal("false", disabledParent.AriaExpanded);

        var separator = MenuEntryRules.Project(type: "separator", id: "s", selectedId: "s", submenuCount: 1);
        Assert.Equal(MenuEntryKind.Separator, separator.Kind);
        Assert.Equal(MenuActivation.None, separator.Activation);
        Assert.False(separator.HasSubmenu);
        Assert.False(separator.Selected);
        Assert.Null(separator.AriaHasPopup);
        Assert.Null(separator.AriaExpanded);
    }
}
