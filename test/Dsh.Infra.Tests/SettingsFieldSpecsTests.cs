namespace Dsh.Infra.Tests;

public sealed class SettingsFieldSpecsTests
{
    [Fact]
    public void T789FormatsAndParsesNumberDrafts()
    {
        var spec = SettingsFieldSpecs.NumberField("timeoutMs");
        Assert.Equal("60000", spec.Format(60_000d));
        Assert.Equal("", spec.Format("60000"));
        Assert.Equal(new SettingsFieldWrite(SettingsFieldWriteKind.Set, 9000d), spec.Parse(" 9000 "));
        Assert.Equal(new SettingsFieldWrite(SettingsFieldWriteKind.Set, 16d), spec.Parse("0x10"));
        Assert.Equal(new SettingsFieldWrite(SettingsFieldWriteKind.Set, 16d), spec.Parse(" 0x10 "));
        Assert.Equal(new SettingsFieldWrite(SettingsFieldWriteKind.Set, 1000d), spec.Parse("1e3"));
        Assert.Equal(new SettingsFieldWrite(SettingsFieldWriteKind.Clear), spec.Parse("  "));
    }

    [Fact]
    public void T790FormatsAndParsesTextDrafts()
    {
        var spec = SettingsFieldSpecs.TextField("baseURL");
        Assert.Equal("https://x", spec.Format("https://x"));
        Assert.Equal("", spec.Format(42));
        Assert.Equal(new SettingsFieldWrite(SettingsFieldWriteKind.Set, "https://x"), spec.Parse("  https://x  "));
        Assert.Equal(new SettingsFieldWrite(SettingsFieldWriteKind.Clear), spec.Parse(""));
        Assert.Equal(new SettingsFieldWrite(SettingsFieldWriteKind.Clear), spec.Parse("   "));
    }

    [Fact]
    public void T791BlocksInvalidNumberDraftsInsteadOfRewritingThem()
    {
        var spec = SettingsFieldSpecs.NumberField("timeoutMs");
        Assert.Null(spec.Parse("soon"));
        Assert.Null(spec.Parse("NaN"));
        Assert.Null(spec.Parse("Infinity"));
    }

    [Fact]
    public void T792KeepsTheFieldNameForPathWrites()
    {
        Assert.Equal("timeoutMs", SettingsFieldSpecs.NumberField("timeoutMs").Field);
        Assert.Equal("baseURL", SettingsFieldSpecs.TextField("baseURL").Field);
    }
}
