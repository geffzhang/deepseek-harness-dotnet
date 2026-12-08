namespace Dsh.Infra.Tests;

public sealed class CredentialLocalSpecRulesTests
{
    [Fact]
    public void T709DefaultsToCredentialsFileUnderHarnessHome()
    {
        string? seenHome = null;
        var spec = CredentialLocalSpecRules.Resolve(
            new CredentialLocalConfig(DshHome: "/custom/home"),
            home => { seenHome = home; return home!; },
            path => path);

        Assert.Equal("/custom/home", seenHome);
        Assert.Equal(Path.Combine("/custom/home", CredentialLocalSpecRules.CredentialsFilename), spec.Filename);
        Assert.True(spec.Watch);
        Assert.Equal(100, spec.DebounceMs);
    }

    [Fact]
    public void T710ExplicitPathWinsWithoutConsultingHome()
    {
        var spec = CredentialLocalSpecRules.Resolve(
            new CredentialLocalConfig("/etc/dsh/creds.yaml", "/ignored", false, 5),
            _ => throw new InvalidOperationException("home must not be consulted"),
            path => "resolved:" + path);

        Assert.Equal("resolved:/etc/dsh/creds.yaml", spec.Filename);
        Assert.False(spec.Watch);
        Assert.Equal(5, spec.DebounceMs);
    }

    [Fact]
    public void T711ZeroAndNegativeLiveValuesAreNotDefaults()
    {
        var zero = CredentialLocalSpecRules.Resolve(
            new CredentialLocalConfig(DebounceMs: 0), _ => "/home", path => path);
        Assert.Equal(0, zero.DebounceMs);

        var negative = CredentialLocalSpecRules.Resolve(
            new CredentialLocalConfig(Watch: false, DebounceMs: -1), _ => "/home", path => path);
        Assert.False(negative.Watch);
        Assert.Equal(-1, negative.DebounceMs);
    }

    [Fact]
    public void T712AnExplicitEmptyPathStillWinsOverHome()
    {
        var calls = 0;
        var spec = CredentialLocalSpecRules.Resolve(
            new CredentialLocalConfig(Path: string.Empty, DshHome: "/ignored"),
            _ => throw new InvalidOperationException("home must not be consulted"),
            path => { calls++; Assert.Equal(string.Empty, path); return "cwd"; });

        Assert.Equal("cwd", spec.Filename);
        Assert.Equal(1, calls);
    }
}
