namespace Dsh.Infra.Tests;

using System.Text.Json.Nodes;

public sealed class SshSubprocessRulesTests
{
    [Fact]
    public void T537EnvironmentEncodesUndefinedAsNullAndPreservesOmission()
    {
        Assert.Null(SshSubprocessRules.EncodeEnvironment(null));

        var encoded = SshSubprocessRules.EncodeEnvironment(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["KEEP"] = "value",
            ["DROP"] = null,
        })!;
        Assert.Equal("value", encoded["KEEP"]);
        Assert.True(encoded.ContainsKey("DROP"));
        Assert.Null(encoded["DROP"]);
    }

    [Fact]
    public void T538ShellFactsRequireStrictPosixOrWindowsShape()
    {
        Assert.Equal(new RemoteShellFacts("posix", "/remote/bin/zsh"),
            SshSubprocessRules.ParseShellFacts(new JsonObject
            {
                ["platform"] = "posix",
                ["defaultShell"] = "/remote/bin/zsh",
            }));
        Assert.Equal(new RemoteShellFacts("windows", null),
            SshSubprocessRules.ParseShellFacts(new JsonObject { ["platform"] = "windows" }));

        Assert.Throws<ArgumentException>(() => SshSubprocessRules.ParseShellFacts(
            new JsonObject { ["platform"] = "untrusted" }));
        Assert.Throws<ArgumentException>(() => SshSubprocessRules.ParseShellFacts(
            new JsonObject { ["platform"] = "posix", ["extra"] = 1 }));
        Assert.Throws<ArgumentException>(() => SshSubprocessRules.ParseShellFacts(
            new JsonObject { ["platform"] = "posix", ["defaultShell"] = 42 }));
    }

    [Fact]
    public void T539ExecutableLookupMissIsDistinguishedFromTransportFailure()
    {
        Assert.True(SshSubprocessRules.IsExecutableNotFound("SUBPROCESS_EXECUTABLE_NOT_FOUND"));
        Assert.False(SshSubprocessRules.IsExecutableNotFound("EACCES"));
        Assert.False(SshSubprocessRules.IsExecutableNotFound(null));
    }

    [Fact]
    public void T540CollectedSnapshotsCannotExceedMaxOrRewind()
    {
        Assert.Equal(120, SshSubprocessRules.ValidateSnapshot(40, 120, 100, 80));
        Assert.Throws<ArgumentException>(() => SshSubprocessRules.ValidateSnapshot(101, 120, 100, 80));
        Assert.Throws<ArgumentException>(() => SshSubprocessRules.ValidateSnapshot(40, 39, 100, 80));
        Assert.Throws<ArgumentException>(() => SshSubprocessRules.ValidateSnapshot(40, 70, 100, 80));
    }
}
