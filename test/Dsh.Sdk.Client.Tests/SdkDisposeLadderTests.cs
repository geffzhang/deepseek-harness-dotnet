namespace Dsh.Sdk.Client.Tests;

/// <summary>
/// 上游 `packages/sdk/client/tests/dispose.spec.ts` 的三级拆卸阶梯判据。
/// </summary>
/// <remarks>
/// <para>
/// 用可脚本化 FakeChild 精确驱动每一级的时机（与上游 FakeChild 同形）：只暴露阶梯读写的
/// exitCode/signalCode/stdin.end()/kill()/exit+error 事件。判据断言 kills 序列、OS 标记、
/// 监听器清理与末级有界错误，不碰真进程、不发真信号。
/// </para>
/// </remarks>
public sealed class SdkDisposeLadderTests
{
    private static readonly SdkDisposeGraces Graces = new(1000, 1000);

    /// <summary>什么触发脚本化的 child 退出；SIGKILL 永远致命（不可捕获）。</summary>
    private enum LethalTrigger { None, Eof, Sigterm }

    private sealed class FakeChild : IRuntimeChild
    {
        private readonly LethalTrigger _diesOn;
        private readonly int _delayMs;
        private readonly bool _synchronousExit;
        private readonly List<Action> _exitObservers = [];
        private readonly List<Action<Exception>> _errorObservers = [];

        public FakeChild(
            LethalTrigger diesOn = LethalTrigger.None,
            int delayMs = 0,
            bool synchronousExit = false,
            bool stdin = true)
        {
            _diesOn = diesOn;
            _delayMs = delayMs;
            _synchronousExit = synchronousExit;
            HasStdin = stdin;
        }

        public int? ExitCode { get; set; }
        public string? SignalCode { get; set; }
        public bool HasStdin { get; }
        public bool StdinEnded { get; private set; }
        public List<string> Kills { get; } = [];
        public int ExitObserverCount => _exitObservers.Count;
        public int ErrorObserverCount => _errorObservers.Count;

        /// <summary>测试钩子：替换 kill 行为（late marker / error / 抛异常 / refused）。</summary>
        public Func<string, bool>? KillOverride { get; set; }

        /// <summary>测试钩子：只写 OS 标记、不触发 exit 边（模拟上游 kill 后 queueMicrotask 的 late marker）。</summary>
        public void SetExitCode(int code) => ExitCode = code;

        /// <summary>测试钩子：只写 OS 标记、不触发 exit 边。</summary>
        public void SetSignalCode(string signal) => SignalCode = signal;

        /// <summary>测试钩子：拿到当前 error 观察者快照（用于注入 error 边）。</summary>
        public Action<Exception>[] ErrorObserversSnapshot() => [.. _errorObservers];

        public void EndStdin()
        {
            StdinEnded = true;
            MaybeDie(LethalTrigger.Eof);
        }

        public bool Kill(string signal)
        {
            Kills.Add(signal);
            if (KillOverride is not null)
            {
                return KillOverride(signal);
            }
            var trigger = signal == "SIGTERM" ? LethalTrigger.Sigterm : LethalTrigger.None;
            MaybeDie(trigger);
            return true;
        }

        private void MaybeDie(LethalTrigger trigger)
        {
            // SIGKILL 不可捕获，总致命；其余只在脚本指定该 lethal trigger 时致命。
            if (trigger != LethalTrigger.None && trigger != _diesOn) return;
            void Exit()
            {
                if (trigger == LethalTrigger.Eof) ExitCode = 0;
                else SignalCode = trigger == LethalTrigger.Sigterm ? "SIGTERM" : "SIGKILL";
                foreach (var observer in _exitObservers.ToArray()) observer();
            }
            if (_synchronousExit) Exit();
            else _ = Task.Run(async () => { await Task.Delay(_delayMs); Exit(); });
        }

        public IDisposable ObserveExit(Action onExit)
        {
            _exitObservers.Add(onExit);
            return new Unsubscribe(() => _exitObservers.Remove(onExit));
        }

        public IDisposable ObserveError(Action<Exception> onError)
        {
            _errorObservers.Add(onError);
            return new Unsubscribe(() => _errorObservers.Remove(onError));
        }

        private sealed class Unsubscribe(Action unsubscribe) : IDisposable
        {
            private int _disposed;
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0) unsubscribe();
            }
        }
    }

    [Fact]
    public async Task AlreadyExitedChildReturnsImmediately()
    {
        var fake = new FakeChild { ExitCode = 0 };
        await SdkDisposeLadder.DisposeRuntimeProcessAsync(fake, Graces);

        Assert.False(fake.StdinEnded);
        Assert.Empty(fake.Kills);
    }

    [Fact]
    public async Task AlreadySignaledChildReturnsImmediately()
    {
        var fake = new FakeChild { SignalCode = "SIGKILL" };
        await SdkDisposeLadder.DisposeRuntimeProcessAsync(fake, Graces);

        Assert.False(fake.StdinEnded);
        Assert.Empty(fake.Kills);
    }

    [Fact]
    public async Task TierOneCooperativeChildQuiescesOnEofWithoutSignals()
    {
        var fake = new FakeChild(diesOn: LethalTrigger.Eof, delayMs: 5);
        await SdkDisposeLadder.DisposeRuntimeProcessAsync(fake, Graces);

        Assert.True(fake.StdinEnded);
        Assert.Empty(fake.Kills);
        Assert.Equal(0, fake.ExitCode);
    }

    [Fact]
    public async Task SynchronousEofExitLeavesNoObservers()
    {
        var fake = new FakeChild(diesOn: LethalTrigger.Eof, synchronousExit: true);
        await SdkDisposeLadder.DisposeRuntimeProcessAsync(fake, Graces);

        Assert.Equal(0, fake.ExitCode);
        Assert.Equal(0, fake.ExitObserverCount);
        Assert.Equal(0, fake.ErrorObserverCount);
    }

    [Fact]
    public async Task TierTwoSigtermChildDiesOnMiddleRung()
    {
        var fake = new FakeChild(diesOn: LethalTrigger.Sigterm, delayMs: 5);
        await SdkDisposeLadder.DisposeRuntimeProcessAsync(
            fake, new SdkDisposeGraces(20, 1000), SdkDisposePlatform.Posix);

        Assert.True(fake.StdinEnded);
        Assert.Equal(["SIGTERM"], fake.Kills);
        Assert.Equal("SIGTERM", fake.SignalCode);
        Assert.Equal(0, fake.ExitObserverCount);
    }

    [Fact]
    public async Task SynchronousSigtermExitIsRecognized()
    {
        var fake = new FakeChild(diesOn: LethalTrigger.Sigterm, synchronousExit: true);
        await SdkDisposeLadder.DisposeRuntimeProcessAsync(
            fake, new SdkDisposeGraces(20, 1000), SdkDisposePlatform.Posix);

        Assert.Equal(["SIGTERM"], fake.Kills);
        Assert.Equal("SIGTERM", fake.SignalCode);
        Assert.Equal(0, fake.ExitObserverCount);
    }

    [Fact]
    public async Task TierThreeSigtermTrappingChildIsSigkilledAndQuiesced()
    {
        // 没有 diesOn：SIGTERM 不致命，只有 SIGKILL 致命。
        var fake = new FakeChild(delayMs: 5);
        await SdkDisposeLadder.DisposeRuntimeProcessAsync(
            fake, new SdkDisposeGraces(20, 20), SdkDisposePlatform.Posix);

        Assert.Equal(["SIGTERM", "SIGKILL"], fake.Kills);
        // 返回时子进程确实已经退出（exit 边已到，尽管 SIGKILL 后还有脚本延迟）。
        Assert.Equal("SIGKILL", fake.SignalCode);
    }

    [Fact]
    public async Task SynchronousSigkillExitIsRecognized()
    {
        var fake = new FakeChild(synchronousExit: true);
        await SdkDisposeLadder.DisposeRuntimeProcessAsync(
            fake, new SdkDisposeGraces(20, 20), SdkDisposePlatform.Posix);

        Assert.Equal(["SIGTERM", "SIGKILL"], fake.Kills);
        Assert.Equal("SIGKILL", fake.SignalCode);
    }

    [Theory]
    [InlineData(true)]   // late exitCode marker
    [InlineData(false)]  // late signalCode marker
    public async Task LateOsMarkerBeforeForcedWaitIsAccepted(bool exitCodeMarker)
    {
        var fake = new FakeChild();
        fake.KillOverride = signal =>
        {
            // 上游 queueMicrotask 设置 marker；本仓同步设置（判据钉 kills 与成功返回，形状差记挡）。
            if (exitCodeMarker) fake.SetExitCode(0);
            else fake.SetSignalCode("SIGTERM");
            return true;
        };

        await SdkDisposeLadder.DisposeRuntimeProcessAsync(
            fake, new SdkDisposeGraces(1, 200), SdkDisposePlatform.Posix);

        Assert.Equal(["SIGTERM"], fake.Kills);
    }

    [Fact]
    public async Task LadderWalksForChildWithoutStdinPipe()
    {
        var fake = new FakeChild(stdin: false, diesOn: LethalTrigger.Sigterm, delayMs: 5);
        await SdkDisposeLadder.DisposeRuntimeProcessAsync(
            fake, new SdkDisposeGraces(20, 1000), SdkDisposePlatform.Posix);

        Assert.False(fake.StdinEnded);
        Assert.Equal(["SIGTERM"], fake.Kills);
    }

    [Fact]
    public async Task WindowsSkipsSigtermAndAwaitsForcedExit()
    {
        var fake = new FakeChild(diesOn: LethalTrigger.Sigterm, delayMs: 5);
        await SdkDisposeLadder.DisposeRuntimeProcessAsync(
            fake, new SdkDisposeGraces(20, 1000), SdkDisposePlatform.Windows);

        Assert.Equal(["SIGKILL"], fake.Kills);
        Assert.Equal("SIGKILL", fake.SignalCode);
    }

    [Fact]
    public async Task ForcedTerminationErrorPropagatesWithoutWaitingGrace()
    {
        var fake = new FakeChild();
        var failure = new InvalidOperationException("kill EPERM");
        fake.KillOverride = signal =>
        {
            foreach (var observer in fake.ErrorObserversSnapshot()) observer(failure);
            return false;
        };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SdkDisposeLadder.DisposeRuntimeProcessAsync(
                fake, new SdkDisposeGraces(1, 1000), SdkDisposePlatform.Windows));

        Assert.Same(failure, error);
        Assert.Equal(["SIGKILL"], fake.Kills);
        Assert.Equal(0, fake.ExitObserverCount);
        Assert.Equal(0, fake.ErrorObserverCount);
    }

    [Fact]
    public async Task SynchronousForcedTerminationExceptionIsWrapped()
    {
        var fake = new FakeChild();
        var failure = new InvalidOperationException("invalid signal state");
        fake.KillOverride = _ => throw failure;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SdkDisposeLadder.DisposeRuntimeProcessAsync(
                fake, new SdkDisposeGraces(1, 1000), SdkDisposePlatform.Windows));

        Assert.Equal("SIGKILL failed", error.Message);
        Assert.Same(failure, error.InnerException);
        Assert.Equal(0, fake.ExitObserverCount);
        Assert.Equal(0, fake.ErrorObserverCount);
    }

    [Theory]
    [InlineData(true)]   // accepted
    [InlineData(false)]  // refused
    public async Task ForcedTerminationWithoutExitEdgeIsBounded(bool accepted)
    {
        var fake = new FakeChild { KillOverride = _ => accepted };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SdkDisposeLadder.DisposeRuntimeProcessAsync(
                fake, new SdkDisposeGraces(1, 10), SdkDisposePlatform.Windows));

        var disposition = accepted ? "accepted" : "refused";
        Assert.Equal(
            $"runtime process did not exit within 10ms after SIGKILL was {disposition}",
            error.Message);
        Assert.Equal(0, fake.ExitObserverCount);
        Assert.Equal(0, fake.ErrorObserverCount);
    }
}
