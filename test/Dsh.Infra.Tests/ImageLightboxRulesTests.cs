namespace Dsh.Infra.Tests;

public class ImageLightboxRulesTests
{
    [Fact]
    public void T940EscapeClosesAndStopsCaptureWithoutEatingDefault()
    {
        var effect = ImageLightboxRules.DecideKey("Escape");
        Assert.True(effect.Close);
        Assert.True(effect.StopPropagation);
        Assert.False(effect.PreventDefault);
        Assert.False(effect.FocusClose);
    }

    [Fact]
    public void T941TabTrapsFocusWithoutClosing()
    {
        var effect = ImageLightboxRules.DecideKey("Tab");
        Assert.False(effect.Close);
        Assert.False(effect.StopPropagation);
        Assert.True(effect.PreventDefault);
        Assert.True(effect.FocusClose);
    }

    [Fact]
    public void T942UnrelatedKeysHaveNoEffect()
    {
        foreach (var key in new[] { "a", "escape", "Enter", string.Empty })
        {
            var effect = ImageLightboxRules.DecideKey(key);
            Assert.False(effect.Close);
            Assert.False(effect.StopPropagation);
            Assert.False(effect.PreventDefault);
            Assert.False(effect.FocusClose);
        }
    }

    [Fact]
    public void T943OnlyMaskAndCloseButtonCloseThePreview()
    {
        Assert.True(ImageLightboxRules.ShouldClose(LightboxPointerTarget.Mask));
        Assert.True(ImageLightboxRules.ShouldClose(LightboxPointerTarget.CloseButton));
        Assert.False(ImageLightboxRules.ShouldClose(LightboxPointerTarget.Image));
        Assert.False(ImageLightboxRules.ShouldClose(LightboxPointerTarget.Stage));
    }

    [Fact]
    public void T944RestoreFocusNeedsAnElementOwner()
    {
        Assert.Null(ImageLightboxRules.RestoreFocusOwner(null));
        Assert.Null(ImageLightboxRules.RestoreFocusOwner(new FocusCandidate("body", IsHtmlElement: false)));
        Assert.Equal(
            "opener",
            ImageLightboxRules.RestoreFocusOwner(new FocusCandidate("opener", IsHtmlElement: true)));
    }
}
