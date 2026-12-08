namespace Dsh.Infra.Tests;

public sealed class StrReplaceEditorRulesTests
{
    [Fact]
    public void T665MatchOffsetsAreNonOverlappingAndFirstOccurrenceWins()
    {
        Assert.Equal([0, 3, 6], StrReplaceEditorRules.MatchOffsets("ab-ab-ab", "ab"));
        Assert.Equal([0, 2], StrReplaceEditorRules.MatchOffsets("aaaaa", "aa"));
        Assert.Empty(StrReplaceEditorRules.MatchOffsets("abc", "z"));
    }

    [Fact]
    public void T666LineNumbersCountOnlyLfAndReuseCurrentLine()
    {
        Assert.Equal([1, 2, 2, 3], StrReplaceEditorRules.LineNumbersAt("a\nbc\nd", [0, 2, 3, 5]));
        Assert.Equal([1, 1, 1], StrReplaceEditorRules.LineNumbersAt("a\r\nb", [0, 1, 2]));
    }

    [Fact]
    public void T667CodepointCompareUsesOrdinalUtf16Order()
    {
        Assert.Equal(-1, StrReplaceEditorRules.CompareCodepoints("a", "b"));
        Assert.Equal(1, StrReplaceEditorRules.CompareCodepoints("b", "a"));
        Assert.Equal(0, StrReplaceEditorRules.CompareCodepoints("a", "a"));
        Assert.Equal(-1, StrReplaceEditorRules.CompareCodepoints("😀", "\uE000"));
    }

    [Fact]
    public void T668RequiredParametersDistinguishMissingFromEmpty()
    {
        Assert.Equal("", StrReplaceEditorRules.RequiredForCommand("", "new_str", "str_replace"));
        Assert.Throws<ArgumentException>(() =>
            StrReplaceEditorRules.RequiredForCommand(null, "old_str", "str_replace"));
        var empty = Assert.Throws<ArgumentException>(() =>
            StrReplaceEditorRules.RequiredForCommand("", "old_str", "str_replace", allowEmpty: false));
        Assert.Contains("is empty for command: str_replace", empty.Message, StringComparison.Ordinal);
    }
}
