using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="ProcessTreeSignal"/> 的判据（上游 <c>spawn.spec.ts</c> 的
/// <c>killGroup</c> 三族 ＋ <c>taskkillProcessTree</c> 边界 ＋
/// <c>covers the injected POSIX group paths on any host</c> 的平台分派那一半）。
/// </summary>
public sealed class ProcessTreeSignalTests
{
    /// <summary>记录三个动作的调用轨迹，可配「组信号抛」「child 信号抛」。</summary>
    private sealed class Recorder
    {
        public List<(string Kind, int Pid, string? Signal)> Calls { get; } = [];
        public bool GroupThrows { get; set; }
        public bool ChildThrows { get; set; }

        public ProcessTreeSignalSeams Seams() => new()
        {
            SignalGroup = (pid, sig) =>
            {
                Calls.Add(("group", pid, sig));
                if (GroupThrows) throw new InvalidOperationException("ESRCH");
            },
            SignalChild = (pid, sig) =>
            {
                Calls.Add(("child", pid, sig));
                if (ChildThrows) throw new InvalidOperationException("child gone");
            },
            Taskkill = pid => Calls.Add(("taskkill", pid, null)),
        };
    }

    // ── Windows ────────────────────────────────────────────────────────

    [Fact]
    public void WindowsTerminatesTheTreeThroughTaskkill()
    {
        var recorder = new Recorder();

        ProcessTreeSignal.Signal(ProcessTreeSignal.WindowsPlatform, 77, "SIGTERM", recorder.Seams());

        Assert.Equal([("taskkill", 77, (string?)null)], recorder.Calls);
    }

    [Fact]
    public void WindowsNeverSignalsThePosixGroup()
    {
        var recorder = new Recorder();

        ProcessTreeSignal.Signal(ProcessTreeSignal.WindowsPlatform, 77, "SIGKILL", recorder.Seams());

        Assert.DoesNotContain(recorder.Calls, c => c.Kind == "group");
        Assert.DoesNotContain(recorder.Calls, c => c.Kind == "child");
    }

    // ── POSIX ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("linux")]
    [InlineData("darwin")]
    [InlineData("")]
    public void PosixSignalsTheWholeGroupWithANegativePid(string platform)
    {
        var recorder = new Recorder();

        ProcessTreeSignal.Signal(platform, 123, "SIGTERM", recorder.Seams());

        Assert.Equal([("group", -123, "SIGTERM")], recorder.Calls);
    }

    [Fact]
    public void TheNegativePidIsTheContractThatKillsDescendants()
    {
        var recorder = new Recorder();

        ProcessTreeSignal.Signal("linux", 5, "SIGKILL", recorder.Seams());

        var call = Assert.Single(recorder.Calls);
        Assert.Equal("group", call.Kind);
        Assert.True(call.Pid < 0, "组信号必须是负 pid，否则只杀掉组长");
        Assert.Equal(-5, call.Pid);
    }

    [Fact]
    public void AFailedGroupSignalFallsBackToTheDirectChild()
    {
        var recorder = new Recorder { GroupThrows = true };

        ProcessTreeSignal.Signal("linux", 42, "SIGTERM", recorder.Seams());

        Assert.Equal([("group", -42, "SIGTERM"), ("child", 42, "SIGTERM")], recorder.Calls);
    }

    [Fact]
    public void AChildFallbackThatAlsoThrowsIsContained()
    {
        var recorder = new Recorder { GroupThrows = true, ChildThrows = true };

        ProcessTreeSignal.Signal("linux", 42, "SIGKILL", recorder.Seams());

        Assert.Equal(2, recorder.Calls.Count);
    }

    [Fact]
    public void ASuccessfulGroupSignalNeverTouchesTheChildDirectly()
    {
        var recorder = new Recorder();

        ProcessTreeSignal.Signal("linux", 42, "SIGKILL", recorder.Seams());

        Assert.DoesNotContain(recorder.Calls, c => c.Kind == "child");
    }

    // ── 未发布的 pid ───────────────────────────────────────────────────

    [Fact]
    public void AnUnpublishedPidDoesNothingOnEitherPlatform()
    {
        var windows = new Recorder();
        var posix = new Recorder();

        ProcessTreeSignal.Signal(ProcessTreeSignal.WindowsPlatform, null, "SIGTERM", windows.Seams());
        ProcessTreeSignal.Signal("linux", null, "SIGTERM", posix.Seams());

        Assert.Empty(windows.Calls);
        Assert.Empty(posix.Calls);
    }

    // ── taskkill 的调用形状 ────────────────────────────────────────────

    /// <summary>
    /// Windows 分派只调 taskkill 一次、参数是<strong>根 pid</strong>（不是负数），且不碰组信号。
    /// </summary>
    [Fact]
    public void WindowsDispatchesTaskkillOnceWithTheRootPid()
    {
        var recorder = new Recorder();

        ProcessTreeSignal.Signal(ProcessTreeSignal.WindowsPlatform, 9, "SIGKILL", recorder.Seams());

        var call = Assert.Single(recorder.Calls);
        Assert.Equal(("taskkill", 9, (string?)null), call);
        Assert.True(call.Pid > 0, "taskkill 要的是正的根 pid，不是组信号那种负 pid");
    }
}
