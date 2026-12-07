namespace Dsh.Infra.Tests;

using System.Text;

public sealed class FileLeafNameRulesTests
{
    [Fact]
    public void T609KeepsOrdinaryNamesAndStripsBothSeparatorStyles()
    {
        Assert.Equal("notes.pdf", FileLeafNameRules.Sanitize("notes.pdf"));
        Assert.Equal("data.csv", FileLeafNameRules.Sanitize("/home/user/data.csv"));
        Assert.Equal("report.docx", FileLeafNameRules.Sanitize("C:\\Users\\me\\report.docx"));
    }

    [Fact]
    public void T610RemovesControlsInvalidCharactersAndBoundsUtf8()
    {
        Assert.Equal("ab.txt", FileLeafNameRules.Sanitize("a\u0000b\u001f.txt"));
        Assert.Equal("a_b_c_d_e_f_g_h.txt", FileLeafNameRules.Sanitize("a<b>c:d\"e|f?g*h.txt"));

        var longName = FileLeafNameRules.Sanitize($"{new string('x', 300)}.bin");
        Assert.Equal(255, longName.Length);

        var multibyte = FileLeafNameRules.Sanitize($"{new string('文', 100)}.txt");
        Assert.True(Encoding.UTF8.GetByteCount(multibyte) <= 255);
        Assert.DoesNotContain('\ufffd', multibyte);

        var emojiTail = FileLeafNameRules.Sanitize($"safe-{new string('x', 248)}😀");
        Assert.False(char.IsHighSurrogate(emojiTail[^1]));
        Assert.False(char.IsLowSurrogate(emojiTail[^1]));
    }

    [Fact]
    public void T611TrimsTrailingCharactersAndProtectsDeviceNames()
    {
        Assert.Equal("report", FileLeafNameRules.Sanitize("report. "));
        Assert.Equal("_CON", FileLeafNameRules.Sanitize("CON"));
        Assert.Equal("_com1.txt", FileLeafNameRules.Sanitize("com1.txt"));
        Assert.Equal("_con .txt", FileLeafNameRules.Sanitize("con .txt"));
        Assert.Equal("com10.txt", FileLeafNameRules.Sanitize("com10.txt"));
    }

    [Fact]
    public void T612FallsBackForAbsentEmptyAndDotOnlyNames()
    {
        Assert.Equal("file", FileLeafNameRules.Sanitize(null));
        Assert.Equal("file", FileLeafNameRules.Sanitize(""));
        Assert.Equal("file", FileLeafNameRules.Sanitize("   "));
        Assert.Equal("file", FileLeafNameRules.Sanitize("."));
        Assert.Equal("file", FileLeafNameRules.Sanitize(".."));
    }
}
