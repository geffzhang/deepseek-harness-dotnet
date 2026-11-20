using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="WindowsJobObject"/> 的判据（上游 <c>ordinary-process.spec.ts</c> 的
/// <c>probes an unnamed Job and closes its handle</c> ＋ 三条失败路径）。
/// </summary>
/// <remarks>
/// <para>
/// <b>其中一条走真 Win32。</b> <c>probes an unnamed Job and closes its handle</c> 是本仓跑道
/// （Windows）上能真跑的：真建一个 Job、真设 <c>KILL_ON_JOB_CLOSE</c>、真关掉。其余三条注入
/// 假绑定造失败路径（与上游 `api({ createJobObjectW: vi.fn(() => 0n) })` 同形）。
/// </para>
/// <para>
/// <b>⚠️ ABI 布局那条是 BUG 记录。</b> 首版把 <c>BasicLimitInformation</c> 的 <c>uint</c> 写成
/// <c>long</c>，整个记录胀到 160 字节，<c>SetInformationJobObject</c> 返回
/// <c>ERROR_BAD_LENGTH</c>(24)——那个错看起来像「这个 Job 不接受这个限额」。所以布局必须
/// 由一条判据钉住，而不是靠注释。
/// </para>
/// </remarks>
public sealed class WindowsJobObjectTests
{
    /// <summary>记录三条动作的假绑定，可按需让某一步失败。</summary>
    private sealed class FakeBindings : IWin32JobBindings
    {
        public nint JobHandle { get; set; } = 0x1234;
        public bool SetSucceeds { get; set; } = true;
        public bool CloseSucceeds { get; set; } = true;
        public int Error { get; set; } = 5;

        public List<(int Class, uint Flags, int Length)> SetCalls { get; } = [];
        public List<nint> Closed { get; } = [];

        public nint CreateJobObjectW(nint attributes, nint name)
        {
            Assert.Equal(nint.Zero, attributes);
            Assert.Equal(nint.Zero, name);
            return JobHandle;
        }

        public bool SetInformationJobObject(
            nint job,
            int informationClass,
            ref ExtendedLimitInformation information,
            int length)
        {
            SetCalls.Add((informationClass, information.BasicLimitInformation.LimitFlags, length));
            return SetSucceeds;
        }

        public bool CloseHandle(nint handle)
        {
            Closed.Add(handle);
            // ⚠️ 真 CloseHandle 会覆写 GetLastError。假实现必须照做，否则「先读错误码再关句柄」
            //    这种顺序错误在判据里看不出来（M7 实测就是这样绿掉的）。
            Error = CloseSucceeds ? 0 : Error;
            return CloseSucceeds;
        }

        public int LastError() => Error;
    }

    // ── ABI 布局 ───────────────────────────────────────────────────────

    /// <summary>
    /// 144 字节是契约：<c>BASIC_LIMIT_INFORMATION</c>(64) ＋ <c>IO_COUNTERS</c>(48) ＋ 4×<c>nuint</c>(32)。
    /// </summary>
    [Fact]
    public void TheExtendedLimitRecordIsExactlyOneHundredAndFortyFourBytes()
    {
        Assert.Equal(144, WindowsJobObject.ExtendedLimitSize);
        Assert.Equal(144, System.Runtime.InteropServices.Marshal.SizeOf<ExtendedLimitInformation>());
        Assert.Equal(64, System.Runtime.InteropServices.Marshal.SizeOf<BasicLimitInformation>());
        Assert.Equal(48, System.Runtime.InteropServices.Marshal.SizeOf<IoCounters>());
        Assert.Equal(16, WindowsJobObject.ExtendedLimitFlagsOffset);
    }

    [Fact]
    public void TheLayoutGuardAcceptsTheContractSizeAndRejectsAnythingElse()
    {
        WindowsJobObject.EnsureExtendedLimitLayout(144);

        // 160 正是首版那个错（uint 写成 long）；它会被 SetInformationJobObject 拒成 24。
        Assert.Throws<PlatformNotSupportedException>(() => WindowsJobObject.EnsureExtendedLimitLayout(160));
        Assert.Throws<PlatformNotSupportedException>(() => WindowsJobObject.EnsureExtendedLimitLayout(0));
    }

    // ── 正常路径 ───────────────────────────────────────────────────────

    /// <summary>上游：probes an unnamed Job and closes its handle。</summary>
    [Fact]
    public void AProbeCreatesAnUnnamedJobSetsKillOnCloseAndClosesIt()
    {
        var bindings = new FakeBindings();

        WindowsJobObject.ProbeCurrentTokenJobSupport(bindings);

        var set = Assert.Single(bindings.SetCalls);
        Assert.Equal(WindowsJobObject.ExtendedLimitInformationClass, set.Class);
        Assert.Equal(WindowsJobObject.KillOnJobClose, set.Flags);
        Assert.Equal(144, set.Length);
        Assert.Equal([(nint)0x1234], bindings.Closed);
    }

    /// <summary>真跑：本机 Windows 上真建一个 Job、真设限额、真关掉。</summary>
    [Fact]
    public void ARealProbeSucceedsOnWindows()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "the Job bindings are Windows-only");

        WindowsJobObject.ProbeCurrentTokenJobSupport();
    }

    // ── 失败路径 ───────────────────────────────────────────────────────

    [Fact]
    public void ACreateFailureReportsCreateJobObjectWAndDoesNotSetOrClose()
    {
        var bindings = new FakeBindings { JobHandle = nint.Zero, Error = 5 };

        var failure = Assert.Throws<WindowsJobObjectException>(
            () => WindowsJobObject.ProbeCurrentTokenJobSupport(bindings));

        Assert.Equal("CreateJobObjectW", failure.Operation);
        Assert.Equal(5, failure.ErrorCode);
        Assert.Empty(bindings.SetCalls);
        Assert.Empty(bindings.Closed);
    }

    /// <summary>设限额失败要先把 Job 关掉再抛——否则每次探测漏一个句柄。</summary>
    [Fact]
    public void ASetInformationFailureClosesTheJobBeforeThrowing()
    {
        var bindings = new FakeBindings { SetSucceeds = false, Error = 24 };

        var failure = Assert.Throws<WindowsJobObjectException>(
            () => WindowsJobObject.ProbeCurrentTokenJobSupport(bindings));

        Assert.Equal("SetInformationJobObject", failure.Operation);
        Assert.Equal(24, failure.ErrorCode);
        Assert.Equal([(nint)0x1234], bindings.Closed);
    }

    [Fact]
    public void ACloseFailureIsReportedRatherThanSwallowed()
    {
        var bindings = new FakeBindings { CloseSucceeds = false, Error = 6 };

        var failure = Assert.Throws<WindowsJobObjectException>(
            () => WindowsJobObject.ProbeCurrentTokenJobSupport(bindings));

        Assert.Equal("CloseHandle", failure.Operation);
        Assert.Equal(6, failure.ErrorCode);
    }

    /// <summary>
    /// 无效句柄（0 与 -1 都算）必须走失败分支，不能当成「建成了」。
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void AnInvalidHandleIsTreatedAsACreateFailure(long rawHandle)
    {
        var bindings = new FakeBindings { JobHandle = (nint)rawHandle };

        var failure = Assert.Throws<WindowsJobObjectException>(
            () => WindowsJobObject.ProbeCurrentTokenJobSupport(bindings));

        Assert.Equal("CreateJobObjectW", failure.Operation);
        Assert.Empty(bindings.SetCalls);
    }
}
