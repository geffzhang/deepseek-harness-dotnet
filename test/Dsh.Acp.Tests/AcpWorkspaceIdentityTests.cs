namespace Dsh.Acp.Tests;

/// <summary>
/// <c>sameDirectory</c> 的物理身份优先 / 词法回退语义
/// （上游 <c>index.ts:531-540</c>，间接判据在 <c>bridge.spec.ts:207-232</c>）。
/// </summary>
public sealed class AcpWorkspaceIdentityTests
{
    [Fact]
    public void T151AMissingStoredCwdNeverMatches()
    {
        var matched = AcpWorkspaceIdentity.SameDirectory(
            null, "/repo", static path => path);

        Assert.False(matched);
    }

    [Fact]
    public void T152PhysicalIdentityWinsOverDifferentSpellings()
    {
        Dictionary<string, string> links = new(StringComparer.Ordinal)
        {
            ["/repo/packages/.."] = "/real/repo",
            ["/repo"] = "/real/repo",
        };

        var matched = AcpWorkspaceIdentity.SameDirectory(
            "/repo/packages/..", "/repo", path => links[path]);

        Assert.True(matched);
    }

    [Fact]
    public void T153AnUnresolvablePathFallsBackToTheLexicalForm()
    {
        Dictionary<string, string> lexical = new(StringComparer.Ordinal)
        {
            ["/repo/packages/.."] = "/repo",
            ["/repo"] = "/repo",
        };

        var matched = AcpWorkspaceIdentity.SameDirectory(
            "/repo/packages/..",
            "/repo",
            static _ => throw new InvalidOperationException("no realpath entry"),
            path => lexical[path]);

        Assert.True(matched);
    }

    [Fact]
    public void T154TheLexicalFallbackStillRejectsDifferentDirectories()
    {
        var matched = AcpWorkspaceIdentity.SameDirectory(
            "/repo/a",
            "/repo/b",
            static _ => throw new InvalidOperationException("no realpath entry"),
            static path => path);

        Assert.False(matched);
    }

    [Fact]
    public void T155PhysicalMismatchBeatsAnIdenticalSpelling()
    {
        var calls = 0;
        var matched = AcpWorkspaceIdentity.SameDirectory(
            "/same/spelling",
            "/same/spelling",
            _ => ++calls == 1 ? "/left" : "/right");

        Assert.False(matched);
    }
}
