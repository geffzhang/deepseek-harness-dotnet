namespace Dsh.Config.Tests;

public sealed class CredentialsDocumentEditorTests
{
    [Fact]
    public void T729WritesFirstReferenceWithVersionStamp()
    {
        Assert.Equal("version: 1\nrefs:\n  DSH_CRED_TEST: stored\n",
            CredentialsDocumentEditor.RenderRef(null, "DSH_CRED_TEST", "stored"));
    }

    [Fact]
    public void T730UpdatesOneReferenceAndKeepsForeignKeys()
    {
        var rendered = CredentialsDocumentEditor.RenderRef(
            "version: 1\nfuture: 42\nrefs:\n  DSH_CRED_ONE: one\n",
            "DSH_CRED_TWO",
            "two");
        Assert.Equal("version: 1\nfuture: 42\nrefs:\n  DSH_CRED_ONE: one\n  DSH_CRED_TWO: two\n", rendered);
    }

    [Fact]
    public void T731DeletesOnlyTheNamedReference()
    {
        Assert.Equal("version: 1\nrefs:\n  DSH_CRED_TWO: two\n",
            CredentialsDocumentEditor.RenderRef(
                "version: 1\nrefs:\n  DSH_CRED_ONE: one\n  DSH_CRED_TWO: two\n",
                "DSH_CRED_ONE",
                null));
    }

    [Fact]
    public void T732ReplacesAndDeletesWholeRecords()
    {
        var apiKey = new ApiKeyCredentialRecord(
            "sk-secret",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["OPENAI_API_KEY"] = "from-file" });
        var written = CredentialsDocumentEditor.RenderRecord(null, "openai/main", apiKey);
        Assert.Contains("kind: api-key", written, StringComparison.Ordinal);
        Assert.Contains("key: sk-secret", written, StringComparison.Ordinal);
        Assert.Contains("OPENAI_API_KEY: from-file", written, StringComparison.Ordinal);

        var replaced = CredentialsDocumentEditor.RenderRecord(
            written,
            "openai/main",
            new GrantCredentialRecord(new Dictionary<string, object?> { ["scope"] = "read" }));
        Assert.DoesNotContain("sk-secret", replaced, StringComparison.Ordinal);
        Assert.Contains("kind: grant", replaced, StringComparison.Ordinal);
        Assert.Contains("scope: read", replaced, StringComparison.Ordinal);

        var deleted = CredentialsDocumentEditor.RenderRecord(replaced, "openai/main", null);
        Assert.DoesNotContain("openai/main", deleted, StringComparison.Ordinal);
        Assert.DoesNotContain("kind: grant", deleted, StringComparison.Ordinal);
    }
}
