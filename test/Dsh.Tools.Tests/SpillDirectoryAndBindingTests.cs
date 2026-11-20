using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="PrivateSpillDirectory"/> 与 <see cref="ManagedProcessBindingPreparation"/> 的判据
/// （上游 <c>output.ts</c> 的 <c>privateSpillDir()</c> ＋ exit 监听 ＋ <c>prepareManagedProcessBinding</c>）。
/// </summary>
/// <remarks>
/// <b>目录那一半走真 WSL</b>（<c>rmdir</c> 对非空目录失败是 POSIX 语义）；绑定解析那一半是纯逻辑，
/// 只在「默认目录」这条上用真 WSL 验一次懒建。
/// </remarks>
public sealed class SpillDirectoryAndBindingTests
{
    private static readonly WslPosixFileSystem Fs = new();

    private static bool WslAvailable
    {
        get
        {
            string? probe = null;
            try
            {
                probe = Fs.MakeTempDirectory("/tmp/dsh-dirprobe-");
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
        Assert.SkipWhen(!WslAvailable, "WSL is unavailable; rmdir semantics need a real Linux kernel");

    private static bool Exists(string path) =>
        Fs.RunForTest($"test -e '{path}' && echo yes || echo no").Trim() == "yes";

    // ── 私有目录 ───────────────────────────────────────────────────────

    [Fact]
    public void TheDirectoryIsOnlyCreatedOnFirstUse()
    {
        RequireWsl();

        var directory = new PrivateSpillDirectory(Fs);
        Assert.False(directory.Created);
        Assert.Null(directory.Directory);

        var path = directory.Ensure();

        try
        {
            Assert.True(directory.Created);
            Assert.Equal(path, directory.Directory);
            Assert.True(Exists(path));
        }
        finally
        {
            Fs.RemoveTree(path);
        }
    }

    [Fact]
    public void EnsuringTwiceReturnsTheSameDirectory()
    {
        RequireWsl();

        var directory = new PrivateSpillDirectory(Fs);
        var first = directory.Ensure();

        try
        {
            Assert.Equal(first, directory.Ensure());
        }
        finally
        {
            Fs.RemoveTree(first);
        }
    }

    /// <summary>
    /// 清理只在目录空着时成功（<c>rmdir</c> 语义）：装着落盘文件的目录必须留着。
    /// </summary>
    [Fact]
    public void CleanupRemovesAnEmptyDirectoryButKeepsOneHoldingSpillFiles()
    {
        RequireWsl();

        // ① 空目录 ⇒ 删掉。
        var empty = new PrivateSpillDirectory(Fs);
        var emptyPath = empty.Ensure();
        empty.Cleanup();
        Assert.False(Exists(emptyPath));

        // ② 有文件的目录 ⇒ 留着（rmdir 非空失败，失败被吞）。
        var used = new PrivateSpillDirectory(Fs);
        var usedPath = used.Ensure();
        try
        {
            Fs.WriteFileExclusive(usedPath + "/spill.log", "x");
            used.Cleanup();
            Assert.True(Exists(usedPath));
        }
        finally
        {
            Fs.RemoveTree(usedPath);
        }
    }

    [Fact]
    public void CleanupBeforeAnyDirectoryExistsIsANoOp()
    {
        RequireWsl();

        var directory = new PrivateSpillDirectory(Fs);
        directory.Cleanup(); // 不抛即通过

        Assert.False(directory.Created);
    }

    // ── 绑定解析 ───────────────────────────────────────────────────────

    [Fact]
    public void ACallerSuppliedDirectoryWinsAndThePrivateOneIsNeverCreated()
    {
        RequireWsl();

        var privateDirectory = new PrivateSpillDirectory(Fs);
        var binding = ManagedProcessBindingPreparation.Prepare(
            "/tmp/caller-chosen", null, privateDirectory, _ => { });

        Assert.Equal("/tmp/caller-chosen", binding.SpillDir);
        Assert.False(privateDirectory.Created);
    }

    [Fact]
    public void TheDefaultDirectoryIsThePrivateOne()
    {
        RequireWsl();

        var privateDirectory = new PrivateSpillDirectory(Fs);
        var binding = ManagedProcessBindingPreparation.Prepare(null, null, privateDirectory, _ => { });
        try
        {
            Assert.True(privateDirectory.Created);
            Assert.Equal(privateDirectory.Directory, binding.SpillDir);
        }
        finally
        {
            Fs.RemoveTree(binding.SpillDir);
        }
    }

    [Fact]
    public void ACallerSuppliedReporterWinsOverTheStderrDefault()
    {
        RequireWsl();

        var written = new List<string>();
        var reported = new List<(string Label, string Message)>();
        var binding = ManagedProcessBindingPreparation.Prepare(
            "/tmp/x",
            (error, label) => reported.Add((label, error.Message)),
            new PrivateSpillDirectory(Fs),
            written.Add);

        binding.OnSpillFailure(new IOException("boom"), "stdout");

        Assert.Equal([("stdout", "boom")], reported);
        Assert.Empty(written);
    }

    /// <summary>
    /// 缺省上报者写一行 stderr，且用的是 §498 那条带前缀与尾短语的模板。
    /// </summary>
    [Fact]
    public void TheDefaultReporterWritesOneStderrLine()
    {
        RequireWsl();

        var written = new List<string>();
        var binding = ManagedProcessBindingPreparation.Prepare(
            "/tmp/x", null, new PrivateSpillDirectory(Fs), written.Add);

        binding.OnSpillFailure(new IOException("ENOSPC"), "stderr");

        var line = Assert.Single(written);
        Assert.StartsWith("dsh-subprocess-local: ", line, StringComparison.Ordinal);
        Assert.Contains("stderr spill failed; only the in-memory tail is retained", line, StringComparison.Ordinal);
        Assert.Contains("ENOSPC", line, StringComparison.Ordinal);
    }
}
