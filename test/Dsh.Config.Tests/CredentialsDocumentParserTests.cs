namespace Dsh.Config.Tests;

public sealed class CredentialsDocumentParserTests
{
    [Fact]
    public void T725EmptyAndCommentOnlyDocumentsAreEmptyStores()
    {
        foreach (var text in new[] { "", "# only a comment\n" })
        {
            var parsed = CredentialsDocumentParser.Parse(text, "/home/.credentials.yaml");
            Assert.Empty(parsed.Refs);
            Assert.Empty(parsed.Records);
            Assert.Empty(parsed.IgnoredKeys);
        }
    }

    [Fact]
    public void T726RejectsFlatLayoutAndVersionMismatchWithExactMessages()
    {
        var singular = Assert.Throws<InvalidDataException>(() =>
            CredentialsDocumentParser.Parse("DSH_CRED_TEST: stored\n", "/creds.yaml"));
        Assert.Equal("credentials-local: /creds.yaml uses the pre-release flat layout. Add `version: 1`"
            + " and nest the existing 1 entry under `refs:`. No values need to change.", singular.Message);

        var plural = Assert.Throws<InvalidDataException>(() =>
            CredentialsDocumentParser.Parse("DSH_CRED_TEST: a\nDSH_CRED_OTHER: b\n", "/creds.yaml"));
        Assert.Contains("existing 2 entries under `refs:`.", plural.Message, StringComparison.Ordinal);

        var number = Assert.Throws<InvalidDataException>(() =>
            CredentialsDocumentParser.Parse("version: 2\n", "/creds.yaml"));
        Assert.Equal("credentials-local: /creds.yaml declares version 2; this build reads version 1", number.Message);

        var text = Assert.Throws<InvalidDataException>(() =>
            CredentialsDocumentParser.Parse("version: \"two\"\n", "/creds.yaml"));
        Assert.Equal("credentials-local: /creds.yaml declares version \"two\"; this build reads version 1", text.Message);
    }

    [Fact]
    public void T727ParsesRefsAndReportsForeignTopLevelKeys()
    {
        var parsed = CredentialsDocumentParser.Parse(
            "version: 1\nfuture: 42\nrefs:\n  DSH_CRED_TEST: plain\n  DSH_CRED_OTHER: \"with space\"\n",
            "/creds.yaml");

        Assert.Equal("plain", parsed.Refs["DSH_CRED_TEST"]);
        Assert.Equal("with space", parsed.Refs["DSH_CRED_OTHER"]);
        Assert.Equal(["future"], parsed.IgnoredKeys);
        Assert.Empty(parsed.Records);

        var invalid = Assert.Throws<InvalidDataException>(() => CredentialsDocumentParser.Parse(
            "version: 1\nrefs:\n  bad-name: value\n", "/creds.yaml"));
        Assert.Equal("credentials-local: invalid ref \"bad-name\" in /creds.yaml", invalid.Message);
    }

    [Fact]
    public void T728ParsesRecordsAndRejectsUnknownFields()
    {
        var parsed = CredentialsDocumentParser.Parse(
            """
            version: 1
            records:
              openai/main:
                kind: api-key
                key: sk-secret
                env:
                  OPENAI_API_KEY: from-file
              vendor/grant:
                kind: grant
                payload:
                  scope: read
            """,
            "/creds.yaml");

        var apiKey = Assert.IsType<ApiKeyCredentialRecord>(parsed.Records["openai/main"]);
        Assert.Equal("sk-secret", apiKey.Key);
        Assert.Equal("from-file", apiKey.Env!["OPENAI_API_KEY"]);
        Assert.IsType<GrantCredentialRecord>(parsed.Records["vendor/grant"]);

        var unknown = Assert.Throws<InvalidDataException>(() => CredentialsDocumentParser.Parse(
            "version: 1\nrecords:\n  openai/main:\n    kind: api-key\n    mystery: x\n",
            "/creds.yaml"));
        Assert.Equal("credentials-local: record \"openai/main\" in /creds.yaml has unknown field \"mystery\"", unknown.Message);
    }
}
