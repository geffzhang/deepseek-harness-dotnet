namespace Dsh.Infra.Tests;

public sealed class PublicIpAddressRulesTests
{
    [Fact]
    public void T645AcceptsGlobalUnicastAddresses()
    {
        Assert.True(PublicIpAddressRules.IsPublicIpAddress("8.8.8.8"));
        Assert.True(PublicIpAddressRules.IsPublicIpAddress("2001:4860:4860::8888"));
        Assert.True(PublicIpAddressRules.IsPublicIpAddress("::ffff:8.8.8.8"));
        Assert.True(PublicIpAddressRules.IsPublicIpAddress("[2001:4860:4860::8888]"));
    }

    [Fact]
    public void T646RejectsNonPublicIpv4Ranges()
    {
        foreach (var address in new[]
        {
            "0.0.0.0", "10.0.0.1", "100.64.0.1", "127.0.0.1", "169.254.169.254",
            "172.16.0.1", "192.0.2.1", "192.168.1.1", "224.0.0.1", "255.255.255.255",
        })
            Assert.False(PublicIpAddressRules.IsPublicIpAddress(address), address);
    }

    [Fact]
    public void T647RejectsNonPublicIpv6RangesAndMappedPrivate()
    {
        foreach (var address in new[]
        {
            "::", "::1", "fe80::1", "fc00::1", "ff02::1", "64:ff9b::808:808",
            "2002::1", "::ffff:127.0.0.1",
        })
            Assert.False(PublicIpAddressRules.IsPublicIpAddress(address), address);
    }

    [Fact]
    public void T648OnlyIpLiteralsAreClassifiedAsNonPublicLiterals()
    {
        Assert.True(PublicIpAddressRules.IsNonPublicIpLiteral("127.0.0.1"));
        Assert.True(PublicIpAddressRules.IsNonPublicIpLiteral("[::1]"));
        Assert.False(PublicIpAddressRules.IsNonPublicIpLiteral("example.test"));
        Assert.False(PublicIpAddressRules.IsNonPublicIpLiteral("8.8.8.8"));
        Assert.False(PublicIpAddressRules.IsPublicIpAddress("not-an-ip"));
    }
}
