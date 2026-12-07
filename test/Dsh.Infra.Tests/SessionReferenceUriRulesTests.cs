namespace Dsh.Infra.Tests;

public sealed class SessionReferenceUriRulesTests
{
    [Fact]
    public void T597UriRoundTripsOpaqueIds()
    {
        Assert.Equal("dsh-session:ImFiYyI", SessionReferenceUriRules.Encode("abc"));
        foreach (var id in new[] { "", "中文", "a\"b\\c\nd", "😀", "¾", "ÿ" })
        {
            Assert.Equal(id, SessionReferenceUriRules.Decode(SessionReferenceUriRules.Encode(id)));
        }
    }

    [Fact]
    public void T598DecodeRefusesWrongSchemeShapeAndNonStringOrNonCanonicalPayloads()
    {
        Assert.Throws<SessionReferenceUriException>(() => SessionReferenceUriRules.Decode("other:ImFiYyI"));
        Assert.Throws<SessionReferenceUriException>(() => SessionReferenceUriRules.Decode("dsh-session:ImFiYyI="));
        Assert.Throws<SessionReferenceUriException>(() => SessionReferenceUriRules.Decode("dsh-session:MTIz"));
        Assert.Throws<SessionReferenceUriException>(() => SessionReferenceUriRules.Decode("dsh-session:Ing"));
        Assert.Throws<SessionReferenceUriException>(() => SessionReferenceUriRules.Decode("dsh-session:ImFiYyJ"));
        Assert.Throws<SessionReferenceUriException>(() => SessionReferenceUriRules.Decode("dsh-session:IsK+Ig"));
    }

    [Fact]
    public void T599MentionEscapesLabelsAndKeepsFirstAppearanceOrder()
    {
        const string id = "中文 session";
        var mention = SessionReferenceUriRules.FormatMention("first", "a]b\\c");
        var second = SessionReferenceUriRules.FormatMention(id);
        var parsed = SessionReferenceUriRules.ParseText($"see {mention} and {second}");

        Assert.Equal("see @a]b\\c and @中文 session", parsed.Text);
        Assert.Equal(["first", id], parsed.References.Select(reference => reference.SessionId).ToArray());
        Assert.Equal(["a]b\\c", id], parsed.References.Select(reference => reference.Label).ToArray());
    }

    [Fact]
    public void T600BareUrisAreRecognizedAndTagSafeJsonEscapesOpeningAngles()
    {
        var uri = SessionReferenceUriRules.Encode("bare");
        var parsed = SessionReferenceUriRules.ParseText($"see {uri} now");
        Assert.Equal("see @bare now", parsed.Text);
        Assert.Equal("bare", Assert.Single(parsed.References).SessionId);

        Assert.Equal("{\"text\":\"\\u003cb>&\"}",
            SessionReferenceUriRules.StringifyTagSafeJson(
                System.Text.Json.Nodes.JsonNode.Parse("{\"text\":\"<b>&\"}")!));
    }
}
