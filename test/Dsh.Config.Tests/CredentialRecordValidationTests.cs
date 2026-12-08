namespace Dsh.Config.Tests;

public sealed class CredentialRecordValidationTests
{
    [Fact]
    public void T733RejectsAnEmptyStoredKey()
    {
        var error = Assert.Throws<InvalidDataException>(() => CredentialRecordValidation.AssertStorableApiKey(
            "openai/main",
            new ApiKeyCredentialRecord(string.Empty, null)));
        Assert.Equal("credentials-local: record \"openai/main\" has an empty key; omit the field instead", error.Message);
    }

    [Fact]
    public void T734RejectsEnvNamesOutsideReferenceGrammar()
    {
        Assert.Throws<ArgumentException>(() => CredentialRecordValidation.AssertStorableApiKey(
            "openai/main",
            new ApiKeyCredentialRecord(null, Env(("bad-name", "value")))));
    }

    [Fact]
    public void T735RejectsEmptyEnvValues()
    {
        var error = Assert.Throws<InvalidDataException>(() => CredentialRecordValidation.AssertStorableApiKey(
            "openai/main",
            new ApiKeyCredentialRecord(null, Env(("OPENAI_API_KEY", string.Empty)))));
        Assert.Equal("credentials-local: record \"openai/main\" env \"OPENAI_API_KEY\" must be a non-empty string", error.Message);
    }

    [Fact]
    public void T736AcceptsOmittedFieldsAndValidEnv()
    {
        CredentialRecordValidation.AssertStorableApiKey(
            "openai/main",
            new ApiKeyCredentialRecord(null, null));
        CredentialRecordValidation.AssertStorableApiKey(
            "openai/main",
            new ApiKeyCredentialRecord("sk-key", Env(("OPENAI_API_KEY", "from-file"))));
    }

    private static IReadOnlyDictionary<string, string> Env(params (string Key, string Value)[] entries)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in entries) map[key] = value;
        return map;
    }
}
