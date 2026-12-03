namespace Dsh.Fs.Tests;

/// <summary>
/// <c>ssh/fs-ssh/tests/provider.spec.ts</c> 里不依赖远端连接的 URL/包含规则。
/// </summary>
public sealed class SshFsPathRulesTests
{
    private static FsTarget Target(string path) => new(FsTargetKey.Of(path), path);

    [Fact]
    public void T409ALiteralPercentIsEncodedTwice()
    {
        var path = "/remote/work/literal%20name.ts";

        Assert.Equal(
            "file:///remote/work/literal%2520name.ts",
            SshFsPathRules.FileUrl(Target(path)));
    }

    [Fact]
    public void T410BackslashNewlineSpaceHashAndQuestionAreEncoded()
    {
        Assert.Equal(
            "file:///remote/work/back%5Cslash.ts",
            SshFsPathRules.FileUrl(Target("/remote/work/back\\slash.ts")));
        Assert.Equal(
            "file:///remote/work/line%0Afeed.ts",
            SshFsPathRules.FileUrl(Target("/remote/work/line\nfeed.ts")));
        Assert.Equal(
            "file:///remote/physical/file%20%23%3F.txt",
            SshFsPathRules.FileUrl(Target("/remote/physical/file #?.txt")));
    }

    [Fact]
    public void T411ContainsUsesCanonicalIdentityWithNoSiblingPrefix()
    {
        var root = Target("/remote/work");

        Assert.True(SshFsPathRules.Contains(root, root));
        Assert.True(SshFsPathRules.Contains(root, Target("/remote/work/file.txt")));
        Assert.False(SshFsPathRules.Contains(root, Target("/remote/work-other/file")));
        Assert.False(SshFsPathRules.Contains(root, Target("/remote")));
        Assert.False(SshFsPathRules.Contains(root, Target("/outside/file")));
    }

    [Fact]
    public void T412RootContainsAbsoluteChildrenButRelativeKeysAreRejected()
    {
        var root = Target("/");

        Assert.True(SshFsPathRules.Contains(root, Target("/remote/work/file.txt")));
        Assert.True(SshFsPathRules.Contains(root, root));
        Assert.Throws<ArgumentException>(() => SshFsPathRules.FileUrl(Target("relative/file.txt")));
    }
}
