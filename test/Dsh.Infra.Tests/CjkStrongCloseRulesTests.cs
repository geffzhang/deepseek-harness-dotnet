namespace Dsh.Infra.Tests;

public class CjkStrongCloseRulesTests
{
    [Theory]
    [InlineData('：', '内')]
    [InlineData('。', '后')]
    [InlineData('！', '继')]
    [InlineData(':', '内')]
    [InlineData('.', '后')]
    [InlineData('!', '继')]
    [InlineData('）', '实')]
    [InlineData(')', '实')]
    public void T866PunctuationThenCjkClosesDoubleAsterisk(char previous, char next)
    {
        Assert.True(CjkStrongCloseRules.ShouldClose(2, previous, next));
    }

    [Fact]
    public void T867SingleAsteriskNeverTakesTheCjkShortcut()
    {
        Assert.False(CjkStrongCloseRules.ShouldClose(1, '：', '内'));
        Assert.False(CjkStrongCloseRules.ShouldClose(1, '!', '继'));
    }

    [Fact]
    public void T868RequiresPunctuationBeforeAndCjkAfter()
    {
        Assert.False(CjkStrongCloseRules.ShouldClose(2, '中', '内'));
        Assert.False(CjkStrongCloseRules.ShouldClose(2, ' ', '内'));
        Assert.False(CjkStrongCloseRules.ShouldClose(2, '：', 't'));
        Assert.False(CjkStrongCloseRules.ShouldClose(2, ':', 't'));
    }

    [Fact]
    public void T869AcceptsAllFiveCjkScripts()
    {
        Assert.True(CjkStrongCloseRules.IsCjkCharacter('汉'));
        Assert.True(CjkStrongCloseRules.IsCjkCharacter('あ'));
        Assert.True(CjkStrongCloseRules.IsCjkCharacter('カ'));
        Assert.True(CjkStrongCloseRules.IsCjkCharacter('한'));
        Assert.True(CjkStrongCloseRules.IsCjkCharacter('ㄅ'));
        Assert.False(CjkStrongCloseRules.IsCjkCharacter('A'));
        Assert.False(CjkStrongCloseRules.IsCjkCharacter('。'));
    }

    [Fact]
    public void T870PunctuationMatchesUnicodePOrSButNotLetters()
    {
        Assert.True(CjkStrongCloseRules.IsUnicodePunctuation('：'));
        Assert.True(CjkStrongCloseRules.IsUnicodePunctuation('!'));
        Assert.True(CjkStrongCloseRules.IsUnicodePunctuation('+'));
        Assert.False(CjkStrongCloseRules.IsUnicodePunctuation('中'));
        Assert.False(CjkStrongCloseRules.IsUnicodePunctuation(' '));
    }
}
