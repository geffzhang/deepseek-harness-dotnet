using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="ShellActivityPreparation"/> 与 <see cref="WslPosixFileSystem"/> 的判据
/// （上游 <c>shell-activity-files.spec.ts</c> 后四条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这组判据走真 WSL。</b> 上游要 <c>mkdtempSync</c>／<c>0600</c>＋<c>wx</c>／<c>rmSync(recursive)</c>
/// 的真 POSIX 语义，Windows 上没有对等物。WSL 提供真 Linux 内核与真 <c>chmod</c>，于是判据在
/// Windows 上跑 .NET 测试、验的却是真 POSIX——<b>不是跳过</b>。
/// </para>
/// <para>
/// <b>⚠️ WSL 不可用时必须 <see cref="Assert.SkipWhen"/> 而不是静默通过。</b> 一个「WSL 没装所以
/// 断言没跑」的绿，比红更坏。所以每个用例先探一次 WSL 可用性，不可用就 skip 并在理由里写清。
/// </para>
/// </remarks>
public sealed class ShellActivityPreparationTests
{
    private static readonly WslPosixFileSystem Fs = new();

    /// <summary>
    /// WSL 能不能起子进程（决定是跑还是 skip）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 探针建的目录必须删掉。</b> 这个属性每个用例都会问一次；只在里面 <c>MakeTempDirectory</c>
    /// 不清理，一轮整份测试就会在 WSL 里留下几十个 <c>/tmp/dsh-wslprobe-*</c>——本片实测到过
    /// 586 个孤儿目录（变异跑了 2 轮 × 13 次，每次都要探）。**探测本身也必须守自己的资源纪律。**
    /// </remarks>
    private static bool WslAvailable
    {
        get
        {
            string? probe = null;
            try
            {
                probe = Fs.MakeTempDirectory("/tmp/dsh-wslprobe-");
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
        Assert.SkipWhen(!WslAvailable, "WSL is unavailable; the POSIX file actions need a real Linux kernel");

    private static ShellActivitySpawnSpec Spec(params string[] argv) => new(argv, ShellActivity: true);

    private static Dictionary<string, string> Env(params (string Key, string Value)[] entries)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in entries) d[key] = value;
        return d;
    }

    // ── 真 POSIX 的四个动作 ────────────────────────────────────────────

    [Fact]
    public void ThePrivateDirectoryIsCreatedWithOwnerOnlyPermissions()
    {
        RequireWsl();

        var directory = Fs.MakeTempDirectory("/tmp/dsh-mode-");
        try
        {
            // mktemp -d 给 700：只有属主能进。
            Assert.StartsWith("/tmp/dsh-mode-", directory, StringComparison.Ordinal);
            Assert.Equal("700", Fs.RunForTest($"stat -c '%a' '{directory}'").Trim());
        }
        finally
        {
            Fs.RemoveTree(directory);
        }
    }

    [Fact]
    public void TheExclusiveWriteUsesOwnerOnlyPermissionsAndRefusesAnExistingPath()
    {
        RequireWsl();

        var directory = Fs.MakeTempDirectory("/tmp/dsh-wx-");
        try
        {
            var file = directory + "/f";
            Fs.WriteFileExclusive(file, "first");

            Assert.Equal("600", Fs.RunForTest($"stat -c '%a' '{file}'").Trim());
            Assert.Equal("first", Fs.ReadText(file));

            // wx 语义：已存在就失败，绝不覆盖。
            Assert.Throws<IOException>(() => Fs.WriteFileExclusive(file, "second"));
            Assert.Equal("first", Fs.ReadText(file));
        }
        finally
        {
            Fs.RemoveTree(directory);
        }
    }

    [Fact]
    public void ReadingAGoneFileYieldsAnEmptyStringRatherThanThrowing()
    {
        RequireWsl();

        var directory = Fs.MakeTempDirectory("/tmp/dsh-read-");
        try
        {
            Assert.Equal(string.Empty, Fs.ReadText(directory + "/absent"));
        }
        finally
        {
            Fs.RemoveTree(directory);
        }
    }

    [Fact]
    public void RemovingTheTreeReallyRemovesIt()
    {
        RequireWsl();

        var directory = Fs.MakeTempDirectory("/tmp/dsh-rm-");
        Fs.WriteFileExclusive(directory + "/f", "x");

        Fs.RemoveTree(directory);

        Assert.Equal("no", Fs.RunForTest($"test -e '{directory}' && echo yes || echo no").Trim());
    }

    // ── 准备层 ─────────────────────────────────────────────────────────

    [Fact]
    public void ABashLaunchGetsAnRcFileAndTheSupportedArgv()
    {
        RequireWsl();

        var result = ShellActivityPreparation.Prepare(
            Spec("/bin/bash", "-i"), Env(("HOME", "/root")), "linux", Fs);

        Assert.NotNull(result);
        try
        {
            Assert.Equal(["/bin/bash", "--rcfile", result.Launch.Argv[2], "-i"], result.Launch.Argv);
            Assert.EndsWith("/bashrc", result.Launch.Argv[2], StringComparison.Ordinal);

            var written = Fs.ReadText(result.Launch.Argv[2]);
            Assert.Contains("builtin source ~/.bashrc", written, StringComparison.Ordinal);
            Assert.Contains("__dsh_shell_idle", written, StringComparison.Ordinal);
        }
        finally
        {
            result.Activity.Dispose();
        }
    }

    [Fact]
    public void AZshLaunchKeepsItsArgvAndRedirectsZDotDir()
    {
        RequireWsl();

        var environment = Env(("OTHER", "preserved"));
        var result = ShellActivityPreparation.Prepare(Spec("/bin/zsh", "-i"), environment, "linux", Fs);

        Assert.NotNull(result);
        try
        {
            Assert.Equal(["/bin/zsh", "-i"], result.Launch.Argv);

            var directory = result.Launch.Environment["ZDOTDIR"];
            Assert.Equal(result.Activity.Directory, directory);
            Assert.Equal(directory, result.Activity.Directory);

            // 其它环境项原样保留。
            Assert.Equal("preserved", result.Launch.Environment["OTHER"]);

            var written = Fs.ReadText(directory + "/.zshenv");
            Assert.StartsWith("unset ZDOTDIR", written, StringComparison.Ordinal);
        }
        finally
        {
            result.Activity.Dispose();
        }
    }

    [Fact]
    public void AnUnsetZdotdirIsUnsetBeforeSourcingUserFiles()
    {
        RequireWsl();

        var result = ShellActivityPreparation.Prepare(Spec("/bin/zsh", "-i"), Env(), "linux", Fs);

        Assert.NotNull(result);
        try
        {
            var first = Fs.ReadText(result.Activity.Directory + "/.zshenv").Split('\n')[0];
            Assert.Equal("unset ZDOTDIR", first);
        }
        finally
        {
            result.Activity.Dispose();
        }
    }

    [Fact]
    public void AQuotedOriginalZdotdirIsRestoredBeforeSourcing()
    {
        RequireWsl();

        const string original = "/shell config/user's $settings";
        var result = ShellActivityPreparation.Prepare(
            Spec("/bin/zsh", "-i"), Env(("ZDOTDIR", original)), "linux", Fs);

        Assert.NotNull(result);
        try
        {
            var lines = Fs.ReadText(result.Activity.Directory + "/.zshenv").Split('\n');
            Assert.Equal("ZDOTDIR='/shell config/user'\\''s $settings'", lines[0]);
            Assert.Equal(
                "[[ ! -r ${ZDOTDIR:-$HOME}/.zshenv ]] || builtin source \"${ZDOTDIR:-$HOME}/.zshenv\"",
                lines[1]);

            // 调用方给的原值不被改成私有目录之外的东西。
            Assert.NotEqual(original, result.Launch.Environment["ZDOTDIR"]);
        }
        finally
        {
            result.Activity.Dispose();
        }
    }

    [Fact]
    public void AnUnsupportedLaunchCreatesNoDirectoryAtAll()
    {
        RequireWsl();

        // ⚠️ 不只断言「返回 null」，还要断言**一个目录都没建**。少了后一半，
        //    「先建目录再判不支持」这种实现也能全绿（M9 实测抓到过这一点）。
        var counted = new CountingFileSystem(Fs);

        Assert.Null(ShellActivityPreparation.Prepare(Spec("/bin/fish", "-i"), Env(), "darwin", counted));
        Assert.Null(ShellActivityPreparation.Prepare(Spec("/bin/zsh", "-l"), Env(), "darwin", counted));
        Assert.Null(ShellActivityPreparation.Prepare(Spec("/bin/zsh", "-l", "-i"), Env(), "darwin", counted));
        Assert.Null(ShellActivityPreparation.Prepare(new ShellActivitySpawnSpec(["/bin/zsh", "-i"], ShellActivity: false), Env(), "darwin", counted));
        Assert.Null(ShellActivityPreparation.Prepare(Spec("/bin/zsh", "-i"), Env(), "win32", counted));

        Assert.Equal(0, counted.MakeCalls);
    }

    /// <summary>数 <c>MakeTempDirectory</c> 被调了几次（其余动作透传）。</summary>
    private sealed class CountingFileSystem(IPosixFileSystem inner) : IPosixFileSystem
    {
        public int MakeCalls { get; private set; }

        public string MakeTempDirectory(string prefix)
        {
            MakeCalls++;
            return inner.MakeTempDirectory(prefix);
        }

        public void WriteFileExclusive(string path, string contents) => inner.WriteFileExclusive(path, contents);

        public string ReadText(string path) => inner.ReadText(path);

        public void RemoveTree(string path) => inner.RemoveTree(path);
    }

    [Fact]
    public void DisposalRemovesThePrivateDirectory()
    {
        RequireWsl();

        var result = ShellActivityPreparation.Prepare(Spec("/bin/zsh", "-i"), Env(), "linux", Fs);
        Assert.NotNull(result);
        var directory = result.Activity.Directory;

        Assert.Equal("yes", Fs.RunForTest($"test -d '{directory}' && echo yes || echo no").Trim());
        result.Activity.Dispose();
        Assert.Equal("no", Fs.RunForTest($"test -e '{directory}' && echo yes || echo no").Trim());
    }

    /// <summary>
    /// 写启动文件失败时，已建出来的私有目录必须被删掉——不能留一个清不掉的半成品。
    /// </summary>
    [Fact]
    public void AWriteFailureRemovesTheAllocatedDirectory()
    {
        RequireWsl();

        var fake = new FailingWriteFileSystem(Fs);
        Assert.Throws<InvalidOperationException>(() =>
            ShellActivityPreparation.Prepare(Spec("/bin/zsh", "-i"), Env(), "linux", fake));

        Assert.NotNull(fake.Allocated);
        Assert.Contains(fake.Allocated!, fake.Removed, StringComparer.Ordinal);
        Assert.Equal("no", Fs.RunForTest($"test -e '{fake.Allocated}' && echo yes || echo no").Trim());
    }

    /// <summary>真建目录、写文件时抛异常，用来验准备层的清理路径。</summary>
    private sealed class FailingWriteFileSystem(IPosixFileSystem inner) : IPosixFileSystem
    {
        public string? Allocated { get; private set; }
        public List<string> Removed { get; } = [];

        public string MakeTempDirectory(string prefix)
        {
            Allocated = inner.MakeTempDirectory(prefix);
            return Allocated;
        }

        public void WriteFileExclusive(string path, string contents) =>
            throw new InvalidOperationException("disk unavailable");

        public string ReadText(string path) => inner.ReadText(path);

        public void RemoveTree(string path)
        {
            Removed.Add(path);
            inner.RemoveTree(path);
        }
    }
}
