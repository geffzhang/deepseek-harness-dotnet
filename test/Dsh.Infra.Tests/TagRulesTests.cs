namespace Dsh.Infra.Tests;

public class TagRulesTests
{
    [Fact]
    public void T1009DefaultToneIsOutline()
    {
        Assert.Equal(TagTone.Outline, TagRules.DefaultTone);
        Assert.Equal(TagTone.Outline, TagRules.Tone(null));
        Assert.Equal(TagTone.Outline, TagRules.Project().Tone);
    }

    [Fact]
    public void T1010ExplicitTonesSurviveProjection()
    {
        foreach (var tone in Enum.GetValues<TagTone>())
        {
            Assert.Equal(tone, TagRules.Tone(tone));
            Assert.Equal(tone, TagRules.Project(tone).Tone);
        }
    }

    [Fact]
    public void T1011DataToneUsesExactUpstreamPaletteNames()
    {
        Assert.Equal("outline", TagRules.DataTone(TagTone.Outline));
        Assert.Equal("solid", TagRules.DataTone(TagTone.Solid));
        Assert.Equal("neutral", TagRules.DataTone(TagTone.Neutral));
        Assert.Equal("quiet", TagRules.DataTone(TagTone.Quiet));
        Assert.Equal("success", TagRules.DataTone(TagTone.Success));
        Assert.Equal("info", TagRules.DataTone(TagTone.Info));
        Assert.Equal("warning", TagRules.DataTone(TagTone.Warning));
        Assert.Equal("danger", TagRules.DataTone(TagTone.Danger));
    }

    [Fact]
    public void T1012DefaultProjectionWritesOutlineDataTone()
    {
        Assert.Equal("outline", TagRules.Project().DataTone);
        Assert.Equal("danger", TagRules.Project(TagTone.Danger).DataTone);
    }

    [Fact]
    public void T1013TagIsReadOnlySpan()
    {
        Assert.Equal("span", TagRules.ElementType);
        Assert.False(TagRules.Interactive);
        Assert.Equal("span", TagRules.Project(TagTone.Success).ElementType);
        Assert.False(TagRules.Project(TagTone.Success).Interactive);
    }

    [Fact]
    public void T1014CustomClassIgnoresNullAndEmptyButKeepsWhitespace()
    {
        Assert.False(TagRules.UseCustomClass(null));
        Assert.False(TagRules.UseCustomClass(string.Empty));
        Assert.True(TagRules.UseCustomClass("extra"));
        Assert.True(TagRules.UseCustomClass(" "));
        Assert.True(TagRules.Project(className: " ").CustomClass);
    }

    [Fact]
    public void T1015ClassNameDoesNotChangeTone()
    {
        var view = TagRules.Project(TagTone.Warning, "extra");

        Assert.Equal(TagTone.Warning, view.Tone);
        Assert.Equal("warning", view.DataTone);
        Assert.True(view.CustomClass);
    }
}
