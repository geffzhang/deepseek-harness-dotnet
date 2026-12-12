namespace Dsh.Infra.Tests;

public class CodeToolbarRulesTests
{
    [Fact]
    public void T1088LanguageFallsBackForUnknownOrMissingHint()
    {
        Assert.Equal("ts", CodeToolbarRules.Language("ts", "code"));
        Assert.Equal("code", CodeToolbarRules.Language("unknown-lang", "code"));
        Assert.Equal("code", CodeToolbarRules.Language(null, "code"));
    }

    [Fact]
    public void T1089WrapTooltipFlipsButAriaLabelStaysWrapLabel()
    {
        Assert.Equal("wrap", CodeToolbarRules.WrapTooltip(false, "wrap", "unwrap"));
        Assert.Equal("unwrap", CodeToolbarRules.WrapTooltip(true, "wrap", "unwrap"));
        Assert.Equal("wrap", CodeToolbarRules.WrapAriaLabel("wrap"));

        var view = CodeToolbarRules.Project(null, "code", null, null, "wrap", "unwrap", "copy", "copied", wrapped: true);
        Assert.Equal("unwrap", view.WrapTooltip);
        Assert.Equal("wrap", view.WrapAriaLabel);
        Assert.True(view.WrapPressed);
    }

    [Fact]
    public void T1090CopyLabelDrivesBothTooltipAndAria()
    {
        Assert.Equal("copy", CodeToolbarRules.ClipboardLabel(false, "copy", "copied"));
        Assert.Equal("copied", CodeToolbarRules.ClipboardLabel(true, "copy", "copied"));
        Assert.Equal("copied", CodeToolbarRules.CopyAriaLabel(true, "copy", "copied"));

        var view = CodeToolbarRules.Project(null, "code", null, null, "wrap", "unwrap", "copy", "copied", copied: true);
        Assert.Equal("copied", view.ClipboardTooltip);
        Assert.Equal("copied", view.CopyAriaLabel);
    }

    [Fact]
    public void T1091TitleAndStatusUseNonNullPresence()
    {
        Assert.False(CodeToolbarRules.TitleVisible(null));
        Assert.True(CodeToolbarRules.TitleVisible(string.Empty));
        Assert.True(CodeToolbarRules.TitleVisible("file.ts"));
        Assert.False(CodeToolbarRules.StatusVisible(null));
        Assert.True(CodeToolbarRules.StatusVisible(string.Empty));
    }

    [Fact]
    public void T1092ButtonsFollowCallbackPresence()
    {
        Assert.False(CodeToolbarRules.WrapButtonVisible(false));
        Assert.True(CodeToolbarRules.WrapButtonVisible(true));
        Assert.False(CodeToolbarRules.CopyButtonVisible(false));
        Assert.True(CodeToolbarRules.CopyButtonVisible(true));

        var view = CodeToolbarRules.Project(null, "code", null, null, "wrap", "unwrap", "copy", "copied");
        Assert.False(view.WrapButtonVisible);
        Assert.False(view.CopyButtonVisible);
    }

    [Fact]
    public void T1093BannerMarkerIsFixed()
    {
        Assert.Equal(CodeToolbarRules.DataBanner, "data-code-block-banner");
        Assert.Equal(CodeToolbarRules.DataBanner, CodeToolbarRules.Project(null, "code", null, null, "wrap", "unwrap", "copy", "copied").DataBanner);
    }

    [Fact]
    public void T1094WrappedStateIsIndependentOfCallbacks()
    {
        var view = CodeToolbarRules.Project(
            lang: "ts",
            codeLabel: "code",
            title: null,
            status: null,
            wrapLabel: "wrap",
            unwrapLabel: "unwrap",
            copyLabel: "copy",
            copiedLabel: "copied",
            wrapped: true);

        Assert.Equal("ts", view.Language);
        Assert.True(view.WrapPressed);
        Assert.False(view.WrapButtonVisible);
    }

    [Fact]
    public void T1095ProjectionCarriesAllFlagsTogether()
    {
        var view = CodeToolbarRules.Project(
            lang: null,
            codeLabel: "code",
            title: "file.ts",
            status: "showing 3 of 10",
            wrapLabel: "wrap",
            unwrapLabel: "unwrap",
            copyLabel: "copy",
            copiedLabel: "copied",
            wrapped: true,
            copied: true,
            onWrap: () => { },
            onCopy: () => { });

        Assert.Equal("code", view.Language);
        Assert.True(view.TitleVisible);
        Assert.True(view.StatusVisible);
        Assert.True(view.WrapButtonVisible);
        Assert.True(view.CopyButtonVisible);
        Assert.Equal("unwrap", view.WrapTooltip);
        Assert.Equal("wrap", view.WrapAriaLabel);
        Assert.True(view.WrapPressed);
        Assert.Equal("copied", view.ClipboardTooltip);
        Assert.Equal("copied", view.CopyAriaLabel);
    }

    [Fact]
    public void T1430ProjectionCarriesRawLabelsForStateFlips()
    {
        var view = CodeToolbarRules.Project(
            lang: "ts",
            codeLabel: "代码块",
            title: null,
            status: null,
            wrapLabel: "自动换行",
            unwrapLabel: "取消自动换行",
            copyLabel: "复制",
            copiedLabel: "复制成功",
            wrapped: true,
            copied: false,
            onWrap: () => { },
            onCopy: () => { });

        Assert.Equal("ts", view.Language);
        Assert.Equal("自动换行", view.WrapLabel);
        Assert.Equal("取消自动换行", view.UnwrapLabel);
        Assert.Equal("复制", view.CopyLabel);
        Assert.Equal("复制成功", view.CopiedLabel);
        Assert.Equal("取消自动换行", view.WrapTooltip);
        Assert.Equal("复制", view.ClipboardTooltip);
        Assert.True(view.WrapButtonVisible);
        Assert.True(view.CopyButtonVisible);
    }
}
