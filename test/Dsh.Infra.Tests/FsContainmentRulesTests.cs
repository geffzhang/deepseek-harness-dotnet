namespace Dsh.Infra.Tests;

public sealed class FsContainmentRulesTests
{
    private static bool Check(string path, string root, bool caseSensitive, char separator,
        params (string Path, FsIdentity? Identity)[] stats)
    {
        var map = stats.ToDictionary(item => item.Path, item => item.Identity, StringComparer.Ordinal);
        return FsContainmentRules.IsPathUnder(
            path,
            root,
            caseSensitive,
            separator,
            key => map.TryGetValue(key, out var identity) ? identity : null);
    }

    [Fact]
    public void T693AcceptsEqualDescendantsAndFilesystemRootButNotSiblingPrefixes()
    {
        Assert.True(Check("/ws", "/ws", true, '/'));
        Assert.True(Check("/ws/a/b.txt", "/ws", true, '/'));
        Assert.True(Check("/ws/a", "/", true, '/'));
        Assert.False(Check("/worker/a", "/work", true, '/'));
        Assert.False(Check("/else", "/ws", true, '/'));
    }

    [Fact]
    public void T694HonorsCaseSensitivityParameterOnTheLexicalPath()
    {
        Assert.True(Check("C:\\ROOT\\Child", "c:\\root", false, '\\'));
        Assert.False(Check("C:\\ROOT\\Child", "c:\\root", true, '\\'));
        Assert.False(Check("/Ws/Case-Sensitive", "/ws", true, '/'));
        Assert.True(Check("/ws/Case-Sensitive", "/ws", true, '/'));
    }

    [Fact]
    public void T695RecognizesAliasEquivalentRootByDevAndInoForMissingTarget()
    {
        var identity = new FsIdentity(7, 42);
        Assert.True(Check(
            "/real/missing/file.txt",
            "/alias",
            true,
            '/',
            ("/alias", identity),
            ("/real", identity)));
        Assert.False(Check(
            "/real/missing/file.txt",
            "/alias",
            true,
            '/',
            ("/alias", identity),
            ("/real", new FsIdentity(8, 42))));
    }

    [Fact]
    public void T696MissesAndNonMissingErrorsStayFailLoud()
    {
        Assert.False(Check("/outside/file.txt", "/allowed", true, '/'));
        Assert.False(Check("/outside/file.txt", "/missing-root", true, '/'));

        var identity = new FsIdentity(7, 42);
        var thrown = Assert.Throws<IOException>(() => FsContainmentRules.IsPathUnder(
            "/real/missing/file.txt",
            "/alias",
            true,
            '/',
            key => key == "/alias"
                ? identity
                : key == "/real/missing"
                    ? throw new IOException("permission denied")
                    : null));
        Assert.Equal("permission denied", thrown.Message);
    }
}
