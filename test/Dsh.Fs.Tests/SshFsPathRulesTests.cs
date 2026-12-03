namespace Dsh.Fs.Tests;

using System.Text.Json.Nodes;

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

    [Fact]
    public void T413TheThreeDeclaredRemoteCodesSurviveWithTheirCause()
    {
        var cause = new InvalidOperationException("remote mutation rejected");
        foreach (var code in new[]
        {
            FsErrorCodes.StaleVersion,
            FsErrorCodes.SandboxDenied,
            FsErrorCodes.NotObserved,
        })
        {
            var error = SshRemoteRules.MapRemoteFailure("remote failure", code, cause);

            Assert.Equal(code, error.Code);
            Assert.Equal("remote failure", error.Message);
            Assert.Same(cause, error.InnerException);
        }
    }

    [Fact]
    public void T414AnUnrecognizedRemoteCodeBecomesIoFailure()
    {
        foreach (var code in new string?[] { null, "OTHER_ERROR", "FS_UNKNOWN_REMOTE_CODE" })
        {
            var error = SshRemoteRules.MapRemoteFailure("unrecognized failure", code);

            Assert.Equal(FsErrorCodes.IoError, error.Code);
            Assert.Equal("unrecognized failure", error.Message);
        }
    }

    [Fact]
    public void T415APrimitiveAbortReasonBecomesTheFileSystemMessage()
    {
        Assert.Equal("caller cancelled", SshRemoteRules.Aborted("caller cancelled").Message);
        Assert.Equal(FsErrorCodes.Aborted, SshRemoteRules.Aborted("caller cancelled").Code);
        Assert.Equal("cancelled", SshRemoteRules.Aborted(new object()).Message);
    }

    [Fact]
    public void T416MalformedRemoteTargetsAreRejected()
    {
        var valid = SshRemoteRules.ParseWireTarget(new JsonObject
        {
            ["targetKey"] = "/remote/file #?.txt",
            ["displayPath"] = "file #?.txt",
        });
        Assert.Equal("/remote/file #?.txt", valid.TargetKey.Value);
        Assert.Equal("file #?.txt", valid.DisplayPath);

        foreach (var raw in new JsonNode?[]
        {
            null,
            new JsonObject { ["targetKey"] = "relative", ["displayPath"] = "file" },
            new JsonObject { ["targetKey"] = "/remote/file", ["displayPath"] = 1 },
        })
        {
            var error = Assert.Throws<FsError>(() => SshRemoteRules.ParseWireTarget(raw));
            Assert.Equal(FsErrorCodes.IoError, error.Code);
        }
    }
}
