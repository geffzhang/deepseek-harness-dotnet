namespace Dsh.Infra.Tests;

public sealed class BindAddressRulesTests
{
    [Fact]
    public void T593WildcardIsRecognizedByAddressValue()
    {
        Assert.True(BindAddressRules.IsWildcardHost("0.0.0.0"));
        Assert.True(BindAddressRules.IsWildcardHost("::"));
        Assert.True(BindAddressRules.IsWildcardHost("::ffff:0.0.0.0"));
        Assert.False(BindAddressRules.IsWildcardHost("1.0.0.0"));
        Assert.False(BindAddressRules.IsWildcardHost("::1"));
        Assert.False(BindAddressRules.IsWildcardHost("localhost"));
    }

    [Fact]
    public void T594LoopbackCoversWholeV4RangeAndMappedForms()
    {
        Assert.True(BindAddressRules.IsLoopbackHost("127.0.0.1"));
        Assert.True(BindAddressRules.IsLoopbackHost("127.255.255.254"));
        Assert.True(BindAddressRules.IsLoopbackHost("::1"));
        Assert.True(BindAddressRules.IsLoopbackHost("::ffff:127.0.0.1"));
        Assert.True(BindAddressRules.IsLoopbackHost("::1%lo0"));
        Assert.False(BindAddressRules.IsLoopbackHost("128.0.0.1"));
    }

    [Fact]
    public void T595NormalizeAndUrlHostUseTheAddressActuallyBound()
    {
        Assert.Equal("127.0.0.1", BindAddressRules.NormalizeBindAddress("::ffff:127.0.0.1"));
        Assert.Equal("::1", BindAddressRules.NormalizeBindAddress("::0.0.0.1"));

        Assert.Equal("127.0.0.1", BindAddressRules.BindUrlHost("::ffff:127.0.0.1"));
        Assert.Equal("[::1]", BindAddressRules.BindUrlHost("::1%lo0"));
        Assert.Equal("192.168.1.2", BindAddressRules.BindUrlHost("192.168.1.2"));
        Assert.Equal("[2001:db8::1]", BindAddressRules.BindUrlHost("2001:db8::1"));
    }

    [Fact]
    public void T596NonLoopbackZoneIsInexpressibleAndNonLiteralThrows()
    {
        Assert.Null(BindAddressRules.BindUrlHost("2001:db8::1%eth0"));
        Assert.Equal("webserver: host \"localhost\" is not a concrete IPv4 or IPv6 address literal",
            Assert.Throws<ArgumentException>(() => BindAddressRules.NormalizeBindAddress("localhost")).Message);
    }
}
