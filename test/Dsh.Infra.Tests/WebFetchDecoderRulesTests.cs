namespace Dsh.Infra.Tests;

public sealed class WebFetchDecoderRulesTests
{
    [Fact]
    public void T653DefaultAndLabelledUtf8AreAccepted()
    {
        Assert.Equal("utf-8", WebFetchPolicyRules.DecoderForCharset(null).WebName);
        Assert.Equal("utf-8", WebFetchPolicyRules.DecoderForCharset("UTF-8").WebName);
        Assert.Equal("utf-8", WebFetchPolicyRules.DecoderForCharset("utf8").WebName);
    }

    [Fact]
    public void T654IsoLatin1FollowsWhatwgWindows1252()
    {
        Assert.Equal("windows-1252", WebFetchPolicyRules.DecoderForCharset("iso-8859-1").WebName);
        Assert.Equal("€", WebFetchPolicyRules.DecoderForCharset("iso-8859-1").GetString([0x80]));
        Assert.Equal("€", WebFetchPolicyRules.DecoderForCharset("ISO-8859-1").GetString([0x80]));
    }

    [Fact]
    public void T655UnknownCharsetFailsLoudly()
    {
        var error = Assert.Throws<WebPolicyException>(
            () => WebFetchPolicyRules.DecoderForCharset("not-a-charset"));
        Assert.Equal("WEB_UNSUPPORTED_CONTENT_TYPE", error.Code);
    }

    [Fact]
    public void T656Utf16LabelsKeepTheirEndianness()
    {
        Assert.Equal("utf-16", WebFetchPolicyRules.DecoderForCharset("utf-16le").WebName);
        Assert.Equal("utf-16BE", WebFetchPolicyRules.DecoderForCharset("utf-16be").WebName);
    }
}
