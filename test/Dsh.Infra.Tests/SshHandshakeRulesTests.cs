namespace Dsh.Infra.Tests;

public sealed class SshHandshakeRulesTests
{
    [Fact]
    public void T629RemotePathRequiresAbsolutePosixWithoutNul()
    {
        Assert.True(SshHandshakeRules.IsRemotePath("/remote/workspace"));
        Assert.False(SshHandshakeRules.IsRemotePath("relative"));
        Assert.False(SshHandshakeRules.IsRemotePath(""));
        Assert.False(SshHandshakeRules.IsRemotePath("/remote/\0bad"));
    }

    [Fact]
    public void T630DigestRequiresLowercaseSha256()
    {
        Assert.True(SshHandshakeRules.IsSha256Hex(new string('a', 64)));
        Assert.False(SshHandshakeRules.IsSha256Hex(new string('A', 64)));
        Assert.False(SshHandshakeRules.IsSha256Hex(new string('a', 63)));
        Assert.False(SshHandshakeRules.IsSha256Hex(null));
    }

    [Fact]
    public void T631LaunchKindDecidesBootstrapShape()
    {
        var digest = new string('a', 64);
        SshHandshakeRules.ValidateLaunch(new SshLaunchSpec("node-script", "/srv/dsh", "/srv/bootstrap.js", digest));
        SshHandshakeRules.ValidateLaunch(new SshLaunchSpec("node-script", "/srv/dsh"));
        Assert.Throws<ArgumentException>(() => SshHandshakeRules.ValidateLaunch(
            new SshLaunchSpec("node-script", "/srv/dsh", BootstrapPath: "/srv/bootstrap.js")));
        Assert.Throws<ArgumentException>(() => SshHandshakeRules.ValidateLaunch(
            new SshLaunchSpec("executable", "/srv/dsh", "/srv/bootstrap.js", digest)));
    }

    [Fact]
    public void T632HelperHelloAndFrameLimitAreBounded()
    {
        SshHandshakeRules.ValidateHelperHello(new SshHelperHello(2, "/remote/workspace", 3000));
        Assert.Throws<ArgumentException>(() => SshHandshakeRules.ValidateHelperHello(
            new SshHelperHello(1, "/remote/workspace", 3000)));
        Assert.Throws<ArgumentException>(() => SshHandshakeRules.ValidateHelperHello(
            new SshHelperHello(2, "relative", 3000)));
        Assert.Throws<ArgumentException>(() => SshHandshakeRules.ValidateHelperHello(
            new SshHelperHello(2, "/remote/workspace", 2999)));

        Assert.Equal(1024, SshHandshakeRules.OutputSnapshotFrameLimit(0));
        Assert.Equal(2024, SshHandshakeRules.OutputSnapshotFrameLimit(500));
        Assert.Equal(64L * 1024 * 1024, SshHandshakeRules.OutputSnapshotFrameLimit(long.MaxValue));
    }
}
