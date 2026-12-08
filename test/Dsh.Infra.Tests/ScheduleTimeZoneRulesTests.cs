namespace Dsh.Infra.Tests;

public sealed class ScheduleTimeZoneRulesTests
{
    [Fact]
    public void T749AcceptsUtcAndCanonicalIanaNames()
    {
        Assert.Equal("UTC", ScheduleTimeZoneRules.Canonicalize("UTC", _ => "UTC"));
        Assert.Equal("Asia/Shanghai", ScheduleTimeZoneRules.Canonicalize("Asia/Shanghai", value => value));
    }

    [Fact]
    public void T750CanonicalizesAliases()
    {
        var calls = 0;
        var result = ScheduleTimeZoneRules.Canonicalize("US/Eastern", value =>
        {
            calls++;
            Assert.Equal("US/Eastern", value);
            return "America/New_York";
        });
        Assert.Equal("America/New_York", result);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void T751RejectsBadSyntaxWithStableCodeAndMessage()
    {
        var calls = 0;
        foreach (var value in new[] { string.Empty, " UTC", "Asia", "Asia/Tokyo!" })
        {
            var error = Assert.Throws<ScheduleInputException>(() =>
                ScheduleTimeZoneRules.Canonicalize(value, _ => { calls++; return "UTC"; }));
            Assert.Equal("invalid_time_zone", error.Code);
            Assert.Equal("time_zone must be UTC or a valid IANA Area/Location name.", error.Message);
        }
        Assert.Equal(0, calls);
    }

    [Fact]
    public void T752RejectsResolverFailureAndBadCanonicalOutput()
    {
        var failed = Assert.Throws<ScheduleInputException>(() =>
            ScheduleTimeZoneRules.Canonicalize("US/Eastern", _ => null));
        Assert.Equal("invalid_time_zone", failed.Code);
        Assert.Equal("time_zone must be UTC or a valid IANA Area/Location name.", failed.Message);

        var badCanonical = Assert.Throws<ScheduleInputException>(() =>
            ScheduleTimeZoneRules.Canonicalize("US/Eastern", _ => "America/New_York!"));
        Assert.Equal("invalid_time_zone", badCanonical.Code);
        Assert.Equal("time_zone must resolve to UTC or an IANA Area/Location name.", badCanonical.Message);
    }
}
