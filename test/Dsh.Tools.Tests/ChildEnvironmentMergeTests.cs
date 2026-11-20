using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="ChildEnvironmentMerge"/> 的判据（上游 <c>spawn.spec.ts</c> 的
/// <c>childEnv keeps the POSIX spread</c> ＋ <c>local.spec.ts</c> 的
/// <c>builds Windows executable candidates with case-insensitive overrides</c> 里
/// 属于「环境合并」那一族，以及 <c>lets an explicit tombstone remove an ambient entry</c>）。
/// </summary>
public sealed class ChildEnvironmentMergeTests
{
    private static Dictionary<string, string?> Scrubbed(params (string Key, string? Value)[] entries)
    {
        var d = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries) d[key] = value;
        return d;
    }

    private static Dictionary<string, string?> Extra(params (string Key, string? Value)[] entries)
    {
        var d = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries) d[key] = value;
        return d;
    }

    private static string[] Keys(IReadOnlyDictionary<string, string?> env) => [.. env.Keys];

    // ── POSIX spread ───────────────────────────────────────────────────

    [Theory]
    [InlineData("linux")]
    [InlineData("darwin")]
    [InlineData("")]
    public void NonWindowsPlatformsUseTheCaseSensitiveSpread(string platform)
    {
        var env = ChildEnvironmentMerge.Merge(
            Scrubbed(("PATH", "/ambient"), ("HOME", "/home")),
            Extra(("DSH_X", "1")),
            platform);

        Assert.Equal("1", env["DSH_X"]);
        Assert.Equal("/ambient", env["PATH"]);
        Assert.Equal("/home", env["HOME"]);
    }

    [Fact]
    public void PosixSpreadOverridesTheSameCaseSensitiveName()
    {
        var env = ChildEnvironmentMerge.Merge(
            Scrubbed(("PATH", "/ambient")),
            Extra(("PATH", "/explicit")),
            "linux");

        Assert.Equal("/explicit", env["PATH"]);
        Assert.Single(env);
    }

    [Fact]
    public void PosixSpreadKeepsCaseVariantsAsDistinctEntries()
    {
        var env = ChildEnvironmentMerge.Merge(
            Scrubbed(("PATH", "/ambient")),
            Extra(("Path", "/bin")),
            "linux");

        Assert.Equal("/ambient", env["PATH"]);
        Assert.Equal("/bin", env["Path"]);
        Assert.Equal(2, env.Count);
    }

    // ── Windows 大小写不敏感 ───────────────────────────────────────────

    [Fact]
    public void WindowsExplicitEntryOverridesTheInheritedCaseVariant()
    {
        var env = ChildEnvironmentMerge.Merge(
            Scrubbed(("PATH", "/ambient"), ("PATHEXT", ".COM")),
            Extra(("Path", "/bin"), ("PathExt", ".EXE;.CMD")),
            ChildEnvironmentMerge.WindowsPlatform);

        Assert.Equal(["Path", "PathExt"], Keys(env).OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.Equal("/bin", env["Path"]);
        Assert.Equal(".EXE;.CMD", env["PathExt"]);
    }

    [Fact]
    public void WindowsExplicitKeySpellingIsPreservedNotTheInheritedOne()
    {
        var env = ChildEnvironmentMerge.Merge(
            Scrubbed(("PATH", "/ambient")),
            Extra(("Path", "/bin")),
            ChildEnvironmentMerge.WindowsPlatform);

        var key = Assert.Single(env.Keys);
        Assert.Equal("Path", key);
        Assert.False(env.ContainsKey("PATH"));
    }

    [Fact]
    public void WindowsExplicitPathWinsOverAmbientPathAndPathext()
    {
        var env = ChildEnvironmentMerge.Merge(
            Scrubbed(("PATH", "/ambient"), ("PATHEXT", ".COM")),
            Extra(("PATH", "/explicit"), ("PATHEXT", ".EXE")),
            ChildEnvironmentMerge.WindowsPlatform);

        Assert.Equal("/explicit", env["PATH"]);
        Assert.Equal(".EXE", env["PATHEXT"]);
        Assert.Equal(2, env.Count);
    }

    [Fact]
    public void WindowsLowercaseVariantAlsoOverrides()
    {
        var env = ChildEnvironmentMerge.Merge(
            Scrubbed(("PATH", "/ambient")),
            Extra(("path", "/lower")),
            ChildEnvironmentMerge.WindowsPlatform);

        var key = Assert.Single(env.Keys);
        Assert.Equal("path", key);
        Assert.Equal("/lower", env["path"]);
    }

    [Fact]
    public void WindowsTwoInheritedCaseVariantsCollapseToOne()
    {
        // 基准里若已有两个大小写变体，Windows 语义下只能活一个（后一个胜）。
        var env = ChildEnvironmentMerge.Merge(
            Scrubbed(("PATH", "/first"), ("Path", "/second")),
            null,
            ChildEnvironmentMerge.WindowsPlatform);

        Assert.Single(env);
        Assert.Equal("/second", env["Path"]);
    }

    // ── 墓碑 ───────────────────────────────────────────────────────────

    [Fact]
    public void ATombstoneReplacesTheInheritedEntryWithNull()
    {
        var env = ChildEnvironmentMerge.Merge(
            Scrubbed(("SUBPROCESS_TOMBSTONE_PROBE", "ambient-value")),
            Extra(("SUBPROCESS_TOMBSTONE_PROBE", null)),
            "linux");

        Assert.True(env.ContainsKey("SUBPROCESS_TOMBSTONE_PROBE"));
        Assert.Null(env["SUBPROCESS_TOMBSTONE_PROBE"]);
    }

    [Fact]
    public void AWindowsTombstoneRemovesEveryCaseVariant()
    {
        var env = ChildEnvironmentMerge.Merge(
            Scrubbed(("Path", "/ambient")),
            Extra(("PATH", null)),
            ChildEnvironmentMerge.WindowsPlatform);

        var key = Assert.Single(env.Keys);
        Assert.Equal("PATH", key); // 墓碑键的拼写来自显式项，值才是 null
        Assert.Null(env[key]);
    }

    [Fact]
    public void AnOrphanTombstoneIsKeptAsANullValue()
    {
        var env = ChildEnvironmentMerge.Merge(
            Scrubbed(("HOME", "/home")),
            Extra(("ORPHAN", null)),
            "linux");

        Assert.True(env.ContainsKey("ORPHAN"));
        Assert.Null(env["ORPHAN"]);
    }

    [Fact]
    public void AnEmptyStringIsNotATombstone()
    {
        var env = ChildEnvironmentMerge.Merge(
            Scrubbed(("K", "v")),
            Extra(("K", "")),
            "linux");

        Assert.Equal("", env["K"]);
    }

    // ── 不修改入参 ─────────────────────────────────────────────────────

    [Fact]
    public void TheInputsAreNeverMutated()
    {
        var scrubbed = Scrubbed(("PATH", "/ambient"));
        var extra = Extra(("PATH", "/explicit"));

        ChildEnvironmentMerge.Merge(scrubbed, extra, ChildEnvironmentMerge.WindowsPlatform);

        Assert.Equal("/ambient", scrubbed["PATH"]);
        Assert.Equal("/explicit", extra["PATH"]);
    }
}
