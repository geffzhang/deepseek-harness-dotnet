namespace Dsh.Infra.Tests;

public class CodeFileIconRulesTests
{
    private const string Token = "__DSH_CODE_ICON_INSTANCE__";

    [Fact]
    public void T1241CodeFileIconConstantsUseUpstreamLiterals()
    {
        Assert.Equal("__DSH_CODE_ICON_INSTANCE__", CodeFileIconRules.IdToken);
        Assert.Equal("dsh-code-icon-", CodeFileIconRules.InstanceIdPrefix);
        Assert.Equal(20, CodeFileIconRules.DefaultSize);
        Assert.Equal("0 0 20 20", CodeFileIconRules.ViewBox);
    }

    [Fact]
    public void T1242InstanceIdStripsEveryColonAndKeepsOtherCharacters()
    {
        Assert.Equal("dsh-code-icon-r0", CodeFileIconRules.InstanceId(":r0:"));
        Assert.Equal("dsh-code-icon-abc", CodeFileIconRules.InstanceId("a:b:c"));
        Assert.Equal("dsh-code-icon-R0-x_y", CodeFileIconRules.InstanceId("R:0-x_y"));
        Assert.Equal("dsh-code-icon-", CodeFileIconRules.InstanceId(":"));
    }

    [Fact]
    public void T1243InlineArtworkReplacesEveryTokenOccurrence()
    {
        var artwork =
            $"<linearGradient id=\"{Token}-a\"/><path fill=\"url(#{Token}-a)\"/><rect fill=\"{Token}\"/>";
        var result = CodeFileIconRules.InlineArtwork(artwork, "I");

        Assert.Equal(
            "<linearGradient id=\"I-a\"/><path fill=\"url(#I-a)\"/><rect fill=\"I\"/>",
            result);
        Assert.DoesNotContain(Token, result);
    }

    [Fact]
    public void T1244InlineArtworkLeavesTokenFreeArtworkUnchanged()
    {
        const string artwork = "<rect fill=\"#fff\"/><path fill=\"url(#local)\"/>";
        Assert.Equal(artwork, CodeFileIconRules.InlineArtwork(artwork, "I"));
    }

    [Fact]
    public void T1245HasUnresolvedTokenUsesCaseSensitiveSubstringCheck()
    {
        Assert.True(CodeFileIconRules.HasUnresolvedToken($"prefix{Token}suffix"));
        Assert.True(CodeFileIconRules.HasUnresolvedToken($"{Token}longer"));
        Assert.False(CodeFileIconRules.HasUnresolvedToken("__DSH_CODE_ICON_INSTANC__"));
        Assert.False(CodeFileIconRules.HasUnresolvedToken("__dsh_code_icon_instance__"));
        Assert.Equal(
            "__dsh_code_icon_instance__",
            CodeFileIconRules.InlineArtwork("__dsh_code_icon_instance__", "I"));
    }

    [Fact]
    public void T1246ProjectUsesUpstreamDefaultsAndAriaHidden()
    {
        var projection = CodeFileIconRules.Project("<rect/>", ":r1:");

        Assert.Equal("dsh-code-icon-r1", projection.InstanceId);
        Assert.Equal("<rect/>", projection.InlineArtwork);
        Assert.Equal(20, projection.Width);
        Assert.Equal(20, projection.Height);
        Assert.Equal("0 0 20 20", projection.ViewBox);
        Assert.Null(projection.ClassName);
        Assert.True(projection.AriaHidden);
        Assert.False(projection.HasUnresolvedToken);
    }

    [Fact]
    public void T1247ProjectForwardsExplicitSizeAndClassName()
    {
        var sized = CodeFileIconRules.Project("<rect/>", "r2", size: 16, className: "x");
        Assert.Equal(16, sized.Width);
        Assert.Equal(16, sized.Height);
        Assert.Equal("x", sized.ClassName);

        var emptyClass = CodeFileIconRules.Project("<rect/>", "r2", className: "");
        Assert.Equal(20, emptyClass.Width);
        Assert.Equal(20, emptyClass.Height);
        Assert.Equal("", emptyClass.ClassName);
    }

    [Fact]
    public void T1248ProjectReplacesTokensWithTheInstanceId()
    {
        var artwork =
            $"<linearGradient id=\"{Token}-g\"/><path fill=\"url(#{Token}-g)\"/>";
        var projection = CodeFileIconRules.Project(artwork, ":a:b:");

        Assert.Equal("dsh-code-icon-ab", projection.InstanceId);
        Assert.Equal(
            "<linearGradient id=\"dsh-code-icon-ab-g\"/><path fill=\"url(#dsh-code-icon-ab-g)\"/>",
            projection.InlineArtwork);
        Assert.False(projection.HasUnresolvedToken);
    }

    [Fact]
    public void T1249InstanceIdDoesNotAlterCaseOrNonColonSymbols()
    {
        Assert.Equal(
            "dsh-code-icon-Ab.C_d-0",
            CodeFileIconRules.InstanceId("A:b.C_d-0"));
    }

    [Fact]
    public void T1250ProjectMarksTokenLeftWhenArtworkUsesALookalike()
    {
        var projection = CodeFileIconRules.Project("__DSH_CODE_ICON_INSTANC__", "r3");
        Assert.Equal("dsh-code-icon-r3", projection.InstanceId);
        Assert.Equal("__DSH_CODE_ICON_INSTANC__", projection.InlineArtwork);
        Assert.False(projection.HasUnresolvedToken);
    }
}
