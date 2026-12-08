namespace Dsh.Infra.Tests;

public sealed class TimeZoneRulesTests
{
    [Fact]
    public void T741SyntaxGateRejectsBeforeConsultingResolver()
    {
        var calls = 0;
        string? Resolve(string value) { calls++; return value; }

        foreach (var value in new[] { string.Empty, " UTC", "UTC ", "Asia", "Asia/Tokyo!", "1Asia/Tokyo" })
            Assert.Null(TimeZoneRules.CanonicalClientTimeZone(value, Resolve));

        Assert.Equal(0, calls);
    }

    [Fact]
    public void T742UtcIsAcceptedAndCanonical()
    {
        var calls = 0;
        Assert.Equal("UTC", TimeZoneRules.CanonicalClientTimeZone("UTC", value =>
        {
            calls++;
            Assert.Equal("UTC", value);
            return "UTC";
        }));
        Assert.Equal(1, calls);
        Assert.Equal("UTC", TimeZoneRules.CanonicalClientTimeZone("UTC"));
    }

    [Fact]
    public void T743ValidIanaZoneIsResolvedOnce()
    {
        var calls = 0;
        var result = TimeZoneRules.CanonicalClientTimeZone("Asia/Shanghai", value =>
        {
            calls++;
            Assert.Equal("Asia/Shanghai", value);
            return "Asia/Shanghai";
        });
        Assert.Equal("Asia/Shanghai", result);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void T744AliasesAreCanonicalizedAndBadCanonicalsRejected()
    {
        Assert.Equal("America/New_York", TimeZoneRules.CanonicalClientTimeZone(
            "US/Eastern", _ => "America/New_York"));
        Assert.Null(TimeZoneRules.CanonicalClientTimeZone("US/Eastern", _ => null));
        Assert.Null(TimeZoneRules.CanonicalClientTimeZone("US/Eastern", _ => "America/New_York!"));
    }
}
