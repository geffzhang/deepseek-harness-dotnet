namespace Dsh.Infra.Tests;

public sealed class ShellEnvRulesTests
{
    private static ShellEnvContributor Contributor(
        string name,
        string key,
        string description,
        Func<IReadOnlyDictionary<string, string?>, IReadOnlyDictionary<string, object?>>? resolve = null) =>
        new(name, new Dictionary<string, ShellEnvVariable>(StringComparer.Ordinal)
        {
            [key] = new ShellEnvVariable(description),
        }, resolve ?? (_ => new Dictionary<string, object?>(StringComparer.Ordinal)));

    [Fact]
    public void T505DeclaredKeysNeedThePrefixAndUppercaseSuffix()
    {
        Assert.True(ShellEnvRules.IsValidDeclaredKey("DSH_EXAMPLE"));
        Assert.True(ShellEnvRules.IsValidDeclaredKey("DSH_A1_B"));
        Assert.False(ShellEnvRules.IsValidDeclaredKey("EXAMPLE"));
        Assert.False(ShellEnvRules.IsValidDeclaredKey("DSH_"));
        Assert.False(ShellEnvRules.IsValidDeclaredKey("DSH_lower"));
        Assert.False(ShellEnvRules.IsValidDeclaredKey("DSH_A-B"));
    }

    [Fact]
    public void T506ContributorValidationRejectsBadNamesKeysAndOwnership()
    {
        var good = Contributor("alpha", "DSH_ALPHA", "alpha fact");

        Assert.Equal("bash env contributor name must be non-empty",
            ShellEnvRules.ValidateContributor(Contributor("  ", "DSH_X", "x"), [], new Dictionary<string, string>()));
        Assert.Null(ShellEnvRules.ValidateContributor(good, [], new Dictionary<string, string>()));
        Assert.Equal("bash env contributor \"alpha\" is already registered",
            ShellEnvRules.ValidateContributor(good, ["alpha"], new Dictionary<string, string>()));
        Assert.Equal("bash env contributor \"alpha\" declared invalid key \"DSH_lower\"",
            ShellEnvRules.ValidateContributor(Contributor("alpha", "DSH_lower", "x"), [], new Dictionary<string, string>()));
        Assert.Equal("bash env contributor \"alpha\" cannot own reserved key \"DSH_HOME\"",
            ShellEnvRules.ValidateContributor(Contributor("alpha", "DSH_HOME", "x"), [], new Dictionary<string, string>()));
        Assert.Equal("bash env key \"DSH_X\" is already owned by contributor \"owner\"; contributor \"alpha\" cannot also own it",
            ShellEnvRules.ValidateContributor(Contributor("alpha", "DSH_X", "x"), [],
                new Dictionary<string, string>(StringComparer.Ordinal) { ["DSH_X"] = "owner" }));
    }

    [Fact]
    public void T507CollectBuildsSortedBuiltinsAndProfileFacts()
    {
        var env = ShellEnvRules.Collect("/home/dsh", "session-1", "default", "/profiles/default",
            [], new Dictionary<string, string?>(StringComparer.Ordinal));

        Assert.Equal(
            [("DSH_HOME", "/home/dsh"), ("DSH_PROFILE", "default"),
             ("DSH_PROFILE_DIR", "/profiles/default"), ("DSH_SESSION_ID", "session-1"), ("DSH_SHELL", "1")],
            env.Select(pair => (pair.Key, pair.Value)));
    }

    [Fact]
    public void T508ContributorsResolveInNameOrderAndValuesMustBeStrings()
    {
        var first = Contributor("a-first", "DSH_SHARED", "from a",
            _ => new Dictionary<string, object?> { ["DSH_SHARED"] = "a" });
        var second = Contributor("b-second", "DSH_SHARED", "from b",
            _ => new Dictionary<string, object?> { ["DSH_SHARED"] = "b" });

        var env = ShellEnvRules.Collect("/home/dsh", null, null, null, [second, first],
            new Dictionary<string, string?>(StringComparer.Ordinal));
        Assert.Equal("b", env["DSH_SHARED"]);

        var undeclared = Contributor("bad", "DSH_OK", "ok",
            _ => new Dictionary<string, object?> { ["DSH_EXTRA"] = "x" });
        var undeclaredError = Assert.Throws<InvalidOperationException>(() =>
            ShellEnvRules.Collect("/home/dsh", null, null, null, [undeclared],
                new Dictionary<string, string?>(StringComparer.Ordinal)));
        Assert.Equal("bash env contributor \"bad\" returned undeclared key \"DSH_EXTRA\"", undeclaredError.Message);

        var nonString = Contributor("bad", "DSH_OK", "ok",
            _ => new Dictionary<string, object?> { ["DSH_OK"] = 42 });
        var nonStringError = Assert.Throws<InvalidOperationException>(() =>
            ShellEnvRules.Collect("/home/dsh", null, null, null, [nonString],
                new Dictionary<string, string?>(StringComparer.Ordinal)));
        Assert.Equal("bash env contributor \"bad\" returned a non-string value for \"DSH_OK\"", nonStringError.Message);
    }
}
