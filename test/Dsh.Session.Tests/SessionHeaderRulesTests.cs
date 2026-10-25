namespace Dsh.Session.Tests;

/// <summary>会话头的校验与快照，以及那条容易写反的"绝对路径"判据。</summary>
/// <remarks>
/// 上游 <c>session.spec.ts</c> 1116–1257 行那一块（"detaches and freezes an explicitly
/// supplied session header" / "rejects an exotic, non-JSON, or mismatched supplied header" /
/// "rejects invalid scalar fields" / "retains opaque logical header metadata except the
/// physical v0 seed field"）。其中"非普通 JSON 记录""自定义原型""<c>seedLength</c> 字段"
/// 三类在本仓**构造不出来**（<see cref="SessionHeader"/> 是 <c>sealed record</c>），
/// 它们随 JSON 读取器（`C115`）。
/// </remarks>
public sealed class SessionHeaderRulesTests
{
    private static SessionId Sid(string value) => new(value);

    [Fact]
    public void Snapshot_SynthesizesAMinimalCurrentVersionHeader()
    {
        var header = SessionHeaderRules.Snapshot(Sid("bare"));

        Assert.Equal(SessionFormats.Version, header.Version);
        Assert.Equal(Sid("bare"), header.Id);
        Assert.True(header.CreatedAt > 0);
        Assert.False(header.IsSeeded);
        Assert.False(header.IsSubagentOrigin);
        Assert.Null(header.Cwd);
        Assert.Null(header.ParentSession);
        Assert.Null(header.DelegationDepth);
        Assert.Null(header.AgentPreset);
    }

    [Fact]
    public void Snapshot_KeepsEverySuppliedField_ButReturnsADetachedCopy()
    {
        var source = new SessionHeader
        {
            Id = Sid("full"),
            CreatedAt = 1_700_000_000_000,
            Cwd = OperatingSystem.IsWindows() ? @"C:\work" : "/work",
            ParentSession = Sid("parent"),
            IsSeeded = true,
            IsSubagentOrigin = true,
            DelegationDepth = 2,
            AgentPreset = "reviewer",
        };

        var snapshot = SessionHeaderRules.Snapshot(Sid("full"), source);

        Assert.NotSame(source, snapshot);
        Assert.Equal(source, snapshot);
    }

    [Fact]
    public void Snapshot_RejectsAnIdMismatch()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => SessionHeaderRules.Snapshot(Sid("expected"), new SessionHeader
            {
                Id = Sid("actual"),
                CreatedAt = 1,
                IsSeeded = false,
            }));

        Assert.Equal(
            "session header id \"actual\" does not match session id \"expected\"",
            error.Message);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(9_007_199_254_740_992L)]
    public void Snapshot_RejectsCreatedAtOutsideTheSafeIntegerRange(long createdAt)
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => SessionHeaderRules.Snapshot(Sid("t"), new SessionHeader
            {
                Id = Sid("t"),
                CreatedAt = createdAt,
                IsSeeded = false,
            }));

        Assert.Equal("session header createdAt must be a non-negative safe integer", error.Message);
    }

    [Fact]
    public void Snapshot_AcceptsTheSafeIntegerBoundary()
    {
        var header = SessionHeaderRules.Snapshot(Sid("edge"), new SessionHeader
        {
            Id = Sid("edge"),
            CreatedAt = SessionPositions.MaxSafeInteger,
            IsSeeded = false,
        });

        Assert.Equal(SessionPositions.MaxSafeInteger, header.CreatedAt);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(9_007_199_254_740_992L)]
    public void Snapshot_RejectsDelegationDepthOutsideTheSafeIntegerRange(long depth)
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => SessionHeaderRules.Snapshot(Sid("d"), new SessionHeader
            {
                Id = Sid("d"),
                CreatedAt = 1,
                IsSeeded = false,
                DelegationDepth = depth,
            }));

        Assert.Equal(
            "session header delegationDepth must be a non-negative safe integer",
            error.Message);
    }

    [Fact]
    public void Snapshot_RejectsARelativeCwd()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => SessionHeaderRules.Snapshot(Sid("cwd"), new SessionHeader
            {
                Id = Sid("cwd"),
                CreatedAt = 1,
                IsSeeded = false,
                Cwd = "work/here",
            }));

        Assert.Equal(
            "session header cwd must be an absolute path, got \"work/here\"",
            error.Message);
    }

    [Fact]
    public void Snapshot_RejectsADriveRelativeCwdOnEveryPlatform()
    {
        // `C:work` 是**盘符相对**：Node 的 win32 isAbsolute 对它返回 false，
        // 而 .NET 的 IsPathRooted 返回 true。这条用例就是那个差别的看守人。
        Assert.Throws<InvalidOperationException>(
            () => SessionHeaderRules.Snapshot(Sid("cwd2"), new SessionHeader
            {
                Id = Sid("cwd2"),
                CreatedAt = 1,
                IsSeeded = false,
                Cwd = @"C:work",
            }));
    }

    // ---- node:path 的两张表 -------------------------------------------------

    [Fact]
    public void Win32AbsolutePathMatchesNodesTable()
    {
        string[] absolute = [@"C:\work", "C:/work", "/work", @"\work", @"\\server\share", @"//server/share"];
        string[] relative = ["", @"C:", @"C:work", "work", @".\work", "../work"];

        foreach (var path in absolute)
        {
            Assert.True(NodePaths.IsAbsoluteWin32(path), $"expected \"{path}\" to be absolute");
        }

        foreach (var path in relative)
        {
            Assert.False(NodePaths.IsAbsoluteWin32(path), $"expected \"{path}\" to be relative");
        }
    }

    [Fact]
    public void PosixAbsolutePathMatchesNodesTable()
    {
        string[] absolute = ["/work", "/"];
        string[] relative = ["", @"C:\work", "work", "./work", "../work", "~/work"];

        foreach (var path in absolute)
        {
            Assert.True(NodePaths.IsAbsolutePosix(path), $"expected \"{path}\" to be absolute");
        }

        foreach (var path in relative)
        {
            Assert.False(NodePaths.IsAbsolutePosix(path), $"expected \"{path}\" to be relative");
        }
    }

    [Fact]
    public void ThePlatformDispatcherPicksOneTableOnly()
    {
        // 刻意不取并集：`C:\work` 在 Linux 上不是绝对路径，
        // 取并集会让一份在 Linux 上写坏的会话在 Windows 上被接受，然后恢复时找不到目录。
        var windowsPath = @"C:\work";
        Assert.Equal(OperatingSystem.IsWindows(), NodePaths.IsAbsolute(windowsPath));
    }
}
