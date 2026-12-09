namespace Dsh.Infra.Tests;

public class AnsiSanitizeRulesTests
{
    private const string Esc = "\u001b";

    [Fact]
    public void T848OscAndNonCsiEscapesAndInertControlsAreRemoved()
    {
        Assert.Equal("ab", AnsiSanitizeRules.StripOsc($"a{Esc}]0;window title\u0007b"));
        Assert.Equal("ab", AnsiSanitizeRules.StripOsc($"a{Esc}]8;;https://example.com{Esc}\\b"));
        Assert.Equal("xyz", AnsiSanitizeRules.StripNonCsiEscapes($"x{Esc}(By{Esc}cz"));
        Assert.Equal("abc", AnsiSanitizeRules.StripInertControls("\u0000ab\u001fc\u007f"));
        Assert.Equal("\t\n\b", AnsiSanitizeRules.StripInertControls("\t\n\b"));
    }

    [Fact]
    public void T849ReplayGuardCoversCarriageReturnBackspaceAndEveryEraseShape()
    {
        Assert.True(AnsiSanitizeRules.NeedsReplay("\r"));
        Assert.True(AnsiSanitizeRules.NeedsReplay("\b"));
        Assert.True(AnsiSanitizeRules.NeedsReplay($"{Esc}[K"));
        Assert.True(AnsiSanitizeRules.NeedsReplay($"{Esc}[0K"));
        Assert.True(AnsiSanitizeRules.NeedsReplay($"{Esc}[1;2K"));
        Assert.True(AnsiSanitizeRules.NeedsReplay($"{Esc}[1;2 K"));
        Assert.False(AnsiSanitizeRules.NeedsReplay($"{Esc}[1A"));
        Assert.False(AnsiSanitizeRules.NeedsReplay($"{Esc}[31m"));
        Assert.False(AnsiSanitizeRules.NeedsReplay("plain"));
    }

    [Fact]
    public void T850OnlySgrSequencesYieldParameters()
    {
        Assert.Equal(
            new[] { "31", "1;4" },
            AnsiSanitizeRules.SgrParameterSequences($"{Esc}[31ma{Esc}[1;4mb{Esc}[?25lc"));
        Assert.Empty(AnsiSanitizeRules.SgrParameterSequences($"{Esc}[2K{Esc}[1Adone"));
    }

    [Fact]
    public void T851CleanupKeepsTextAndLayoutControlsInOrder()
    {
        var raw = $"a{Esc}]0;t\u0007b{Esc}(Bc\u0000d\t\n";
        var cleaned = AnsiSanitizeRules.StripInertControls(
            AnsiSanitizeRules.StripNonCsiEscapes(AnsiSanitizeRules.StripOsc(raw)));
        Assert.Equal("abcd\t\n", cleaned);
    }
}
