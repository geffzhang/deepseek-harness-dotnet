using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="LinuxExecveBinding"/> 的判据（上游 <c>linux-execve.spec.ts</c> 的三条）。
/// </summary>
/// <remarks>
/// <b>零平台依赖。</b> 上游那三条被判据 <c>describe.skipIf(process.platform !== 'linux')</c> 挡在
/// Linux 上；本仓把 <c>fcntl</c>／<c>execve</c>／<c>errno</c> 做成注入缝，落的是它们之间那段纯逻辑
/// ⇒ 在 Windows 上也能逐位判。这不是「用假实现绕过真问题」：真正需要 Linux 的是那两个 libc 符号，
/// 而<b>决策</b>（清哪些 fd、什么时候放弃、errno 折成什么形状）与平台无关。
/// </remarks>
public sealed class LinuxExecveBindingTests
{
    /// <summary>记录两个原生调用，可按上游那种逐位序列核对。</summary>
    private sealed class Recorder
    {
        public List<(int Fd, int Command, int Argument)> FcntlCalls { get; } = [];
        public List<(string File, string?[] Argv, string?[] Env)> ExecveCalls { get; } = [];
        public int ErrnoValue { get; set; } = 2;

        /// <summary>fd → F_GETFD 的返回值（上游那个 `[1, 0, 5][fd]` 形状）。</summary>
        public Dictionary<int, int> GetFlags { get; } = new() { [0] = 1, [1] = 0, [2] = 5, [7] = 1 };

        /// <summary>设了就在第 N 次 fcntl 调用上返回 -1（1 起算）。</summary>
        public int? FailOnCall { get; set; }

        public LinuxExecveSeams Seams()
        {
            var call = 0;
            return new LinuxExecveSeams
            {
                Fcntl = (fd, command, argument) =>
                {
                    FcntlCalls.Add((fd, command, argument));
                    call++;
                    if (FailOnCall == call)
                    {
                        return -1;
                    }

                    return command == LinuxExecveBinding.GetFileDescriptorFlags
                        ? GetFlags.GetValueOrDefault(fd, 0)
                        : 0;
                },
                Execve = (file, argv, env) =>
                {
                    ExecveCalls.Add((file, [.. argv], [.. env]));
                    return 0;
                },
                Errno = () => ErrnoValue,
            };
        }
    }

    private static IReadOnlyDictionary<string, string> Env(params (string Key, string Value)[] entries)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in entries) d[key] = value;
        return d;
    }

    // ── ① 清 cloexec ＋ 拼 argv/env ＋ errno 形状 ───────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClearsCloseOnExecOnInheritedStreamsAndReportsExecveErrno(bool control)
    {
        var recorder = new Recorder();
        var seams = recorder.Seams();

        // execve 永不返回：本仓的 seam 返回后我们补一个错误（与上游最后那句同形）。
        LinuxExecveBinding.Execute("/missing/tool", ["tool", "literal arg"], Env(("A", "1"), ("EMPTY", "")), control, seams);
        var failure = LinuxExecveBinding.NodeError(recorder.ErrnoValue, "execve", "/missing/tool");

        // fcntl 逐位序列：0 读走、0 清走、1 读走、2 读走、2 清走（fd1 的标志已是 0 不必清），
        // control 时再多 fd 7 的两趟。
        var expected = new List<(int, int, int)>
        {
            (0, 1, 0),
            (0, 2, 0),
            (1, 1, 0),
            (2, 1, 0),
            (2, 2, 4),
        };
        if (control)
        {
            expected.Add((7, 1, 0));
            expected.Add((7, 2, 0));
        }

        Assert.Equal(expected, recorder.FcntlCalls);

        var call = Assert.Single(recorder.ExecveCalls);
        Assert.Equal("/missing/tool", call.File);
        Assert.Equal(3, call.Argv.Length);
        Assert.Equal("tool", call.Argv[0]);
        Assert.Equal("literal arg", call.Argv[1]);
        Assert.Null(call.Argv[2]);

        Assert.Equal(3, call.Env.Length);
        Assert.Equal("A=1", call.Env[0]);
        Assert.Equal("EMPTY=", call.Env[1]);
        Assert.Null(call.Env[2]);

        Assert.Equal("ENOENT", failure.Code);
        Assert.Equal(-2, failure.Errno);
        Assert.Equal("execve", failure.Syscall);
        Assert.Equal("/missing/tool", failure.Path);
        Assert.Contains("ENOENT: no such file or directory, execve '/missing/tool'", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>fd 1 的标志是 0（没标 cloexec）⇒ 不该出现 <c>F_SETFD</c>。</summary>
    [Fact]
    public void ADescriptorWithoutCloseOnExecIsNotRewritten()
    {
        var recorder = new Recorder { GetFlags = { [0] = 0, [1] = 0, [2] = 0 } };

        LinuxExecveBinding.Execute("/bin/tool", ["tool"], Env(), control: false, recorder.Seams());

        Assert.DoesNotContain(recorder.FcntlCalls, c => c.Command == LinuxExecveBinding.SetFileDescriptorFlags);
        Assert.Equal(3, recorder.FcntlCalls.Count);
    }

    /// <summary>
    /// 清 cloexec 时只清那一位，其余位原样保留（上游 <c>flags &amp; ~FD_CLOEXEC</c>）。
    /// </summary>
    [Fact]
    public void OnlyTheCloseOnExecBitIsCleared()
    {
        var recorder = new Recorder { GetFlags = { [0] = 0b1011, [1] = 0, [2] = 0 } };

        LinuxExecveBinding.Execute("/bin/tool", ["tool"], Env(), control: false, recorder.Seams());

        var set = Assert.Single(recorder.FcntlCalls, c => c.Command == LinuxExecveBinding.SetFileDescriptorFlags);
        Assert.Equal(0b1010, set.Argument);
    }

    /// <summary>不带控制通道时绝不碰 fd 7。</summary>
    [Fact]
    public void TheControlDescriptorIsUntouchedWithoutAControlPipe()
    {
        var recorder = new Recorder();

        LinuxExecveBinding.Execute("/bin/tool", ["tool"], Env(), control: false, recorder.Seams());

        Assert.DoesNotContain(recorder.FcntlCalls, c => c.Fd == LinuxExecveBinding.ControlFileDescriptor);
    }

    // ── ② 读标志失败 ⇒ EBADF 且不调 execve ─────────────────────────────

    [Fact]
    public void AFailureToReadDescriptorFlagsAbortsBeforeReplacingTheProcess()
    {
        var recorder = new Recorder { FailOnCall = 1, ErrnoValue = 9 };

        var failure = Assert.Throws<LinuxExecveException>(() =>
            LinuxExecveBinding.Execute("/bin/tool", ["tool"], Env(), control: false, recorder.Seams()));

        Assert.Equal("EBADF", failure.Code);
        Assert.Equal(-9, failure.Errno);
        Assert.Equal("fcntl", failure.Syscall);
        Assert.Null(failure.Path);

        // 只试了第一趟就读不出来。
        Assert.Equal([(0, 1, 0)], recorder.FcntlCalls);
        Assert.Empty(recorder.ExecveCalls);
    }

    // ── ③ 清 cloexec 失败 ⇒ EIO 且不调 execve ──────────────────────────

    [Fact]
    public void AFailureToClearCloseOnExecAbortsBeforeReplacingTheProcess()
    {
        var recorder = new Recorder { FailOnCall = 2, ErrnoValue = 5 };

        var failure = Assert.Throws<LinuxExecveException>(() =>
            LinuxExecveBinding.Execute("/bin/tool", ["tool"], Env(), control: false, recorder.Seams()));

        Assert.Equal("EIO", failure.Code);
        Assert.Equal(-5, failure.Errno);
        Assert.Equal("fcntl", failure.Syscall);

        Assert.Equal([(0, 1, 0), (0, 2, 0)], recorder.FcntlCalls);
        Assert.Empty(recorder.ExecveCalls);
    }

    // ── errno 折形的边界 ───────────────────────────────────────────────

    [Theory]
    [InlineData(2, "ENOENT", -2)]
    [InlineData(9, "EBADF", -9)]
    [InlineData(5, "EIO", -5)]
    [InlineData(13, "EACCES", -13)]
    public void TheErrnoBecomesANegativeLibuvCode(int errno, string code, int uvErrno)
    {
        var failure = LinuxExecveBinding.NodeError(errno, "fcntl", null);

        Assert.Equal(code, failure.Code);
        Assert.Equal(uvErrno, failure.Errno);
        Assert.Null(failure.Path);
        Assert.StartsWith(code + ": ", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>认不出的 errno 给 <c>UNKNOWN</c>，绝不猜一个名字。</summary>
    [Fact]
    public void AnUnknownErrnoIsReportedAsUnknownRatherThanGuessed()
    {
        var failure = LinuxExecveBinding.NodeError(999, "execve", "/x");

        Assert.Equal("UNKNOWN", failure.Code);
        Assert.Equal(-999, failure.Errno);
        Assert.Equal("/x", failure.Path);
    }
}
