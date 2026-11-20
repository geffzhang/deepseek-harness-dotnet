using System.Text;
using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="WslOutputSpillStore"/> 的判据（上游 <c>output.ts</c> 的 <c>spillAll</c> 那四个文件动作）。
/// </summary>
/// <remarks>
/// <b>走真 WSL。</b> <c>openSync(file,'wx',0o600)</c> 的独占语义与权限位在 Windows 上没有对等物；
/// WSL 给真 Linux 内核与真 <c>chmod</c>，于是判据在 Windows 上跑 .NET 测试、验的是真 POSIX。
/// WSL 不可用时 <see cref="Assert.SkipWhen"/> 跳过并写明理由——不静默通过。
/// </remarks>
public sealed class WslOutputSpillStoreTests
{
    private static readonly WslPosixFileSystem Fs = new();

    private static bool WslAvailable
    {
        get
        {
            string? probe = null;
            try
            {
                probe = Fs.MakeTempDirectory("/tmp/dsh-spillprobe-");
                return true;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                if (probe is not null)
                {
                    Fs.RemoveTree(probe);
                }
            }
        }
    }

    private static void RequireWsl() =>
        Assert.SkipWhen(!WslAvailable, "WSL is unavailable; the spill file actions need a real Linux kernel");

    private static string Mode(string path) => Fs.RunForTest($"stat -c '%a' -- '{path}'").Trim();

    private static string Base64(string path) => Fs.RunForTest($"base64 -w0 -- '{path}' 2>/dev/null").Trim();

    private static bool Exists(string path) =>
        Fs.RunForTest($"test -e '{path}' && echo yes || echo no").Trim() == "yes";

    private const string FileName = "dsh-subprocess-1-1-abcdef012345-stdout.log";

    [Fact]
    public void TheSpillFileIsCreatedExclusivelyWithOwnerOnlyPermissions()
    {
        RequireWsl();

        var directory = Fs.MakeTempDirectory("/tmp/dsh-spill-");
        try
        {
            var store = new WslOutputSpillStore(directory, Fs);

            var handle = store.Open(FileName, out var path, out var failure);

            Assert.NotNull(handle);
            Assert.Null(failure);
            Assert.Equal(directory + "/" + FileName, path);
            Assert.Equal("600", Mode(path!));
        }
        finally
        {
            Fs.RemoveTree(directory);
        }
    }

    /// <summary>
    /// <c>wx</c> 的拒绝语义：第二次开同名路径必须失败，且**不得覆盖**原内容。
    /// </summary>
    [Fact]
    public void AnExclusiveOpenRefusesAPathThatAlreadyExists()
    {
        RequireWsl();

        var directory = Fs.MakeTempDirectory("/tmp/dsh-spill-");
        try
        {
            var store = new WslOutputSpillStore(directory, Fs);
            var first = store.Open(FileName, out var path, out _);
            Assert.NotNull(first);
            Assert.True(store.Write(first!, Encoding.UTF8.GetBytes("original"), out _));

            var second = store.Open(FileName, out var secondPath, out var failure);

            Assert.Null(second);
            Assert.Null(secondPath);
            Assert.IsType<IOException>(failure);
            // 原内容一个字节都没变。
            Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("original")), Base64(path!));
        }
        finally
        {
            Fs.RemoveTree(directory);
        }
    }

    [Fact]
    public void WritesAppendInOrderIncludingNulAndNewlines()
    {
        RequireWsl();

        var directory = Fs.MakeTempDirectory("/tmp/dsh-spill-");
        try
        {
            var store = new WslOutputSpillStore(directory, Fs);
            var handle = store.Open(FileName, out var path, out _);

            var payload = Encoding.UTF8.GetBytes("first\nsecond\u0000third");
            Assert.True(store.Write(handle!, payload[..6], out _));
            Assert.True(store.Write(handle!, payload[6..], out _));

            Assert.Equal(Convert.ToBase64String(payload), Base64(path!));
        }
        finally
        {
            Fs.RemoveTree(directory);
        }
    }

    [Fact]
    public void ClosingIsAlwaysSuccessfulBecauseNoLongLivedDescriptorIsHeld()
    {
        RequireWsl();

        var directory = Fs.MakeTempDirectory("/tmp/dsh-spill-");
        try
        {
            var store = new WslOutputSpillStore(directory, Fs);
            var handle = store.Open(FileName, out _, out _);

            Assert.True(store.Close(handle!));
        }
        finally
        {
            Fs.RemoveTree(directory);
        }
    }

    [Fact]
    public void RemovingTheSpillFileReallyRemovesIt()
    {
        RequireWsl();

        var directory = Fs.MakeTempDirectory("/tmp/dsh-spill-");
        try
        {
            var store = new WslOutputSpillStore(directory, Fs);
            _ = store.Open(FileName, out var path, out _);
            Assert.True(Exists(path!));

            store.Remove(path!);

            Assert.False(Exists(path!));
        }
        finally
        {
            Fs.RemoveTree(directory);
        }
    }

    /// <summary>删一个本来就不存在的路径也必须安静（上游 <c>force: true</c>）。</summary>
    [Fact]
    public void RemovingAnAbsentPathIsSilentlyTolerated()
    {
        RequireWsl();

        var store = new WslOutputSpillStore("/tmp", Fs);

        store.Remove("/tmp/dsh-spill-never-existed-" + Guid.NewGuid().ToString("N"));
    }

    /// <summary>目录不存在时开文件失败，且失败原因带出来（上游的 ENOENT 路径）。</summary>
    [Fact]
    public void OpeningInsideAGoneDirectoryReportsAFailureInsteadOfThrowing()
    {
        RequireWsl();

        var directory = Fs.MakeTempDirectory("/tmp/dsh-spill-");
        Fs.RemoveTree(directory);
        var store = new WslOutputSpillStore(directory, Fs);

        var handle = store.Open(FileName, out var path, out var failure);

        Assert.Null(handle);
        Assert.Null(path);
        Assert.IsType<IOException>(failure);
    }
}
