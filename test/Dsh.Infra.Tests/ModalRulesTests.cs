namespace Dsh.Infra.Tests;

public class ModalRulesTests
{
    [Fact]
    public void T1044ClosedModalRendersNothing()
    {
        var view = ModalRules.Project(open: false, title: "Title");

        Assert.False(view.Visible);
        Assert.False(view.Headless);
        Assert.False(view.CloseButtonVisible);
        Assert.False(view.HeaderVisible);
        Assert.False(view.DescriptionVisible);
        Assert.False(view.BodyVisible);
        Assert.False(view.FooterVisible);
    }

    [Fact]
    public void T1045OpenDefaultModalHasDialogAriaAndCloseChrome()
    {
        var view = ModalRules.Project(open: true, title: "Confirm");

        Assert.True(view.Visible);
        Assert.False(view.Headless);
        Assert.True(view.CloseButtonVisible);
        Assert.True(view.HeaderVisible);
        Assert.Equal("presentation", view.RootRole);
        Assert.Equal("dialog", view.DialogRole);
        Assert.Equal("true", view.AriaModal);
        Assert.Equal("Confirm", view.AriaLabel);
        Assert.Equal("button", view.CloseButtonType);
    }

    [Fact]
    public void T1046HeadlessModalKeepsDialogButDropsChrome()
    {
        var view = ModalRules.Project(
            open: true,
            title: "Headless",
            headless: true,
            description: "desc",
            children: "body",
            footer: "actions");

        Assert.True(view.Visible);
        Assert.True(view.Headless);
        Assert.False(view.CloseButtonVisible);
        Assert.False(view.HeaderVisible);
        Assert.False(view.DescriptionVisible);
        Assert.False(view.BodyVisible);
        Assert.False(view.FooterVisible);
        Assert.Equal("dialog", view.DialogRole);
        Assert.Equal("Headless", view.AriaLabel);
    }

    [Fact]
    public void T1047DescriptionNeedsOpenDefaultChromeAndNonEmptyText()
    {
        Assert.False(ModalRules.DescriptionVisible(true, false, null));
        Assert.False(ModalRules.DescriptionVisible(true, false, string.Empty));
        Assert.True(ModalRules.DescriptionVisible(true, false, " "));
        Assert.False(ModalRules.DescriptionVisible(false, false, "desc"));
        Assert.False(ModalRules.DescriptionVisible(true, true, "desc"));
    }

    [Fact]
    public void T1048ChildrenAndFooterUseNonNullPresence()
    {
        Assert.False(ModalRules.BodyVisible(true, false, null));
        Assert.True(ModalRules.BodyVisible(true, false, string.Empty));
        Assert.False(ModalRules.FooterVisible(true, false, null));
        Assert.True(ModalRules.FooterVisible(true, false, string.Empty));
        Assert.False(ModalRules.BodyVisible(true, true, "body"));
        Assert.False(ModalRules.FooterVisible(true, true, "footer"));
    }

    [Fact]
    public void T1049BackdropBlurFalseDisablesFilter()
    {
        Assert.False(ModalRules.BackdropFilterDisabled(true));
        Assert.True(ModalRules.BackdropFilterDisabled(false));

        Assert.False(ModalRules.Project(open: true, title: "A").BackdropFilterDisabled);
        Assert.True(ModalRules.Project(open: true, title: "A", backdropBlur: false).BackdropFilterDisabled);
    }

    [Fact]
    public void T1050ShortcutModalPassesThroughWithoutSynthesis()
    {
        Assert.Null(ModalRules.ShortcutModal(null));
        Assert.Equal("create", ModalRules.ShortcutModal("create"));
        Assert.Null(ModalRules.Project(open: true, title: "A").ShortcutModal);
        Assert.Equal("settings", ModalRules.Project(open: true, title: "A", shortcutModal: "settings").ShortcutModal);
    }

    [Fact]
    public void T1051ProjectionCarriesAllDefaultChromeFlagsTogether()
    {
        var view = ModalRules.Project(
            open: true,
            title: "Save",
            description: "desc",
            children: "body",
            footer: "actions",
            shortcutModal: "save");

        Assert.True(view.CloseButtonVisible);
        Assert.True(view.HeaderVisible);
        Assert.True(view.DescriptionVisible);
        Assert.True(view.BodyVisible);
        Assert.True(view.FooterVisible);
        Assert.False(view.BackdropFilterDisabled);
        Assert.Equal("save", view.ShortcutModal);
    }
}
