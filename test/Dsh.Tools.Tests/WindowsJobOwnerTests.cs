using Dsh.Tools;

namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="WindowsJobOwner"/> 的判据（上游 <c>windows-job.spec.ts</c> 的
/// <c>Windows parent runner contract</c> 里<strong>只碰 owner 窄面</strong>那一族）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么这一族能在本机零进程跑。</b> 上游这批判据靠 <c>FakeChild extends EventEmitter</c>
/// 仿真整个 <c>ChildProcess</c> 事件面；但 <see cref="WindowsJobOwner"/> 自己只碰
/// <see cref="IWindowsJobRunner"/> 的三个成员（连没连／发消息／杀进程）。事件编排
/// （<c>message</c>／<c>spawn</c>／<c>exit</c>／<c>disconnect</c>）属于 <c>launchWindowsJob</c>，
/// 那半边留后。于是这里用 <see cref="FakeRunner"/> 就能把七条语义逐条驱动，
/// 不必抽象整个事件面——这正是差异 <c>C374</c> 的 decision 要求的「抽象在真实调用点自然」。
/// </para>
/// </remarks>
public sealed class WindowsJobOwnerTests
{
    /// <summary>有界错误的统一构造，避免判据里散落字段拼装。</summary>
    private static SerializedRunnerError StartCancelled() =>
        new("Error", "subprocess target start was cancelled");

    private static SerializedRunnerError NotCancelled() =>
        new("Error", "missing", Code: "ENOENT");

    /// <summary>造一个已完成的 exited 任务（大多数语义判据用不到等待）。</summary>
    private static Task CompletedExited() => Task.CompletedTask;

    /// <summary>
    /// 只记终止消息、可配回调失败/同步抛的假 runner（上游 FakeChild 的 <c>send</c>／<c>kill</c> 面）。
    /// </summary>
    private sealed class FakeRunner : IWindowsJobRunner
    {
        private readonly List<object> _sent = [];

        public bool Connected { get; set; } = true;
        public IReadOnlyList<object> Sent => _sent;
        public List<string> Killed { get; } = [];

        /// <summary>回调直接交给的失败（非 null ⇒ 投递失败）。</summary>
        public Exception? SendError { get; set; }

        /// <summary>设了就在第 N 次 <see cref="Send"/> 同步抛（1 起算）。</summary>
        public int? ThrowOnSendCall { get; set; }

        /// <summary>同步抛的那个对象（上游可以是任意 unknown，不一定是 Error）。</summary>
        public Exception? SendThrown { get; set; }

        /// <summary>延迟回调：把 callback 存起来，由判据手动投递。</summary>
        public bool DeferCallbacks { get; set; }

        public List<Action<Exception?>> PendingCallbacks { get; } = [];

        private int _sendCalls;

        public void Send(object message, Action<Exception?> callback)
        {
            _sendCalls++;
            if (ThrowOnSendCall == _sendCalls)
            {
                throw SendThrown ?? new InvalidOperationException("send threw");
            }

            _sent.Add(message);
            if (DeferCallbacks)
            {
                PendingCallbacks.Add(callback);
                return;
            }

            callback(SendError);
        }

        public void Kill(string signal) => Killed.Add(signal);
    }

    // ── ① 取消原因只记第一次 ───────────────────────────────────────────

    /// <summary>
    /// 上游：uses synchronous runner termination for host exit and isolates repeated control。
    /// </summary>
    [Fact]
    public void TheCancellationReasonIsLatchedOnTheFirstSignalOnly()
    {
        var runner = new FakeRunner();
        var owner = new WindowsJobOwner(runner, CompletedExited(), () => null, _ => { });

        var first = new InvalidOperationException("first");
        var second = new InvalidOperationException("second");
        owner.Signal("SIGTERM", first);
        owner.Signal("SIGKILL", second);

        Assert.True(owner.CancellationReasonSet);
        Assert.Same(first, owner.CancellationReason);
        Assert.NotSame(second, owner.CancellationReason);
    }

    /// <summary>
    /// 补上游判据缺口：第二次 signal 即使 reason 是 null 也不覆盖第一次记的对象。
    /// </summary>
    [Fact]
    public void ALaterNullReasonDoesNotOverwriteTheLatchedOne()
    {
        var runner = new FakeRunner();
        var owner = new WindowsJobOwner(runner, CompletedExited(), () => null, _ => { });

        var first = new InvalidOperationException("first");
        owner.Signal("SIGTERM", first);
        owner.Signal("SIGTERM", null);

        Assert.Same(first, owner.CancellationReason);
    }

    // ── ② 终止只投递一次 ───────────────────────────────────────────────

    [Fact]
    public void TerminationIsDeliveredExactlyOnceAcrossRepeatedSignals()
    {
        var runner = new FakeRunner();
        var owner = new WindowsJobOwner(runner, CompletedExited(), () => null, _ => { });

        owner.Signal("SIGTERM");
        owner.Signal("SIGKILL");
        owner.Signal("SIGTERM");

        Assert.Single(runner.Sent);
        Assert.True(owner.TerminationSent);
        Assert.Single(runner.Sent, m => m is not null && m.GetType().Name.Contains("TerminateMessage", StringComparison.Ordinal));
    }

    // ── ③ 断连后早返回 ─────────────────────────────────────────────────

    [Fact]
    public void ASignalOnADisconnectedRunnerDeliversNothingButStillLatchesTheReason()
    {
        var runner = new FakeRunner { Connected = false };
        var owner = new WindowsJobOwner(runner, CompletedExited(), () => null, _ => { });

        var reason = new InvalidOperationException("caller aborted");
        owner.Signal("SIGTERM", reason);

        Assert.Empty(runner.Sent);
        Assert.False(owner.TerminationSent);
        Assert.Same(reason, owner.CancellationReason);
    }

    // ── ④ 投递失败 ⇒ failInfrastructure 再强杀 ─────────────────────────

    [Fact]
    public void ACallbackDeliveryFailureFailsInfrastructureAndKillsTheRunner()
    {
        var runner = new FakeRunner { SendError = new InvalidOperationException("terminate callback failed") };
        var failures = new List<Exception>();
        var owner = new WindowsJobOwner(runner, CompletedExited(), () => null, failures.Add);

        owner.Signal("SIGTERM");

        var failure = Assert.Single(failures);
        Assert.Equal("terminate callback failed", failure.Message);
        Assert.Equal(["SIGKILL"], runner.Killed);
    }

    [Fact]
    public void ASynchronousSendThrowFailsInfrastructureAndKillsTheRunner()
    {
        var thrown = new InvalidOperationException("terminate send threw");
        var runner = new FakeRunner { ThrowOnSendCall = 1, SendThrown = thrown };
        var failures = new List<Exception>();
        var owner = new WindowsJobOwner(runner, CompletedExited(), () => null, failures.Add);

        owner.Signal("SIGTERM");

        Assert.Same(thrown, Assert.Single(failures));
        Assert.Equal(["SIGKILL"], runner.Killed);
    }

    // ── ⑤ 宿主退出强杀吞失败 ───────────────────────────────────────────

    [Fact]
    public void TerminateForHostExitUsesSynchronousSigkill()
    {
        var runner = new FakeRunner();
        var failures = new List<Exception>();
        var owner = new WindowsJobOwner(runner, CompletedExited(), () => null, failures.Add);

        owner.TerminateForHostExit();

        Assert.Equal(["SIGKILL"], runner.Killed);
        Assert.Empty(failures);
    }

    /// <summary>
    /// 上游：宿主退出要继续处理别的 runner ⇒ kill 抛异常也必须吞掉。
    /// </summary>
    [Fact]
    public void TerminateForHostExitSwallowsAKillFailure()
    {
        var runner = new ThrowingKillRunner();
        var failures = new List<Exception>();
        var owner = new WindowsJobOwner(runner, CompletedExited(), () => null, failures.Add);

        owner.TerminateForHostExit();

        Assert.Empty(failures);
    }

    private sealed class ThrowingKillRunner : IWindowsJobRunner
    {
        public bool Connected => true;
        public void Send(object message, Action<Exception?> callback) => callback(null);
        public void Kill(string signal) => throw new InvalidOperationException("host is exiting");
    }

    // ── ⑥ 结果已到就不再把投递失败当故障 ───────────────────────────────

    /// <summary>
    /// 上游：accepts clean range settlement when a target result races redundant termination delivery。
    /// </summary>
    [Fact]
    public void ADelayedDeliveryFailureIsIgnoredOnceADirectResultHasArrived()
    {
        var runner = new FakeRunner { DeferCallbacks = true };
        var failures = new List<Exception>();
        WindowsDirectResultKind? directResult = null;
        var owner = new WindowsJobOwner(runner, CompletedExited(), () => directResult, failures.Add);

        owner.Signal("SIGTERM");
        directResult = WindowsDirectResultKind.TargetExit; // 结果已到
        var callback = Assert.Single(runner.PendingCallbacks);
        callback(new InvalidOperationException("late EPIPE"));

        Assert.Empty(failures);
        Assert.Empty(runner.Killed);
    }

    /// <summary>正对照：同样迟到回执，结果没到时照旧报故障（与上一条互为对照）。</summary>
    [Fact]
    public void ADelayedDeliveryFailureIsReportedWhenNoDirectResultHasArrived()
    {
        var runner = new FakeRunner { DeferCallbacks = true };
        var failures = new List<Exception>();
        var owner = new WindowsJobOwner(runner, CompletedExited(), () => null, failures.Add);

        owner.Signal("SIGTERM");
        var callback = Assert.Single(runner.PendingCallbacks);
        callback(new InvalidOperationException("late EPIPE"));

        Assert.Single(failures);
        Assert.Equal(["SIGKILL"], runner.Killed);
    }

    /// <summary>成功回执（error 为 null）既不报故障也不强杀。</summary>
    [Fact]
    public void ASuccessfulDeliveryDoesNotFailOrKill()
    {
        var runner = new FakeRunner { SendError = null };
        var failures = new List<Exception>();
        var owner = new WindowsJobOwner(runner, CompletedExited(), () => null, failures.Add);

        owner.Signal("SIGTERM");

        Assert.Empty(failures);
        Assert.Empty(runner.Killed);
    }

    // ── ⑦ mapStartFailure 的四种情形 ───────────────────────────────────

    [Fact]
    public void AStartCancellationIsMappedBackToTheLatchedReason()
    {
        var runner = new FakeRunner();
        var owner = new WindowsJobOwner(runner, CompletedExited(), () => null, _ => { });
        var reason = new InvalidOperationException("caller aborted");
        owner.Signal("SIGTERM", reason);

        var mapped = owner.MapStartFailure(new InvalidOperationException("runner failure"), StartCancelled());

        Assert.Same(reason, mapped);
    }

    [Fact]
    public void AnExplicitNullReasonIsPreservedRatherThanTreatedAsUnset()
    {
        var runner = new FakeRunner();
        var owner = new WindowsJobOwner(runner, CompletedExited(), () => null, _ => { });
        owner.Signal("SIGTERM", null);
        owner.Signal("SIGKILL", new InvalidOperationException("later"));

        Assert.True(owner.CancellationReasonSet);
        Assert.Null(owner.MapStartFailure(new InvalidOperationException("runner failure"), StartCancelled()));
    }

    [Fact]
    public void AnImplicitReasonMapsBackToNull()
    {
        var runner = new FakeRunner();
        var owner = new WindowsJobOwner(runner, CompletedExited(), () => null, _ => { });
        owner.Signal("SIGTERM");

        Assert.Null(owner.MapStartFailure(new InvalidOperationException("runner failure"), StartCancelled()));
    }

    /// <summary>上游：preserves a strict provider error after a termination request。</summary>
    [Fact]
    public void AStrictProviderErrorIsNotMappedEvenAfterATerminationRequest()
    {
        var runner = new FakeRunner();
        var owner = new WindowsJobOwner(runner, CompletedExited(), () => null, _ => { });
        owner.Signal("SIGTERM", new InvalidOperationException("reason"));
        var failure = new InvalidOperationException("ENOENT");

        Assert.Same(failure, owner.MapStartFailure(failure, NotCancelled()));
    }

    [Fact]
    public void WithoutASignalEvenACancellationErrorIsNotMapped()
    {
        var runner = new FakeRunner();
        var owner = new WindowsJobOwner(runner, CompletedExited(), () => null, _ => { });
        var failure = new InvalidOperationException("runner failure");

        Assert.False(owner.CancellationReasonSet);
        Assert.Same(failure, owner.MapStartFailure(failure, StartCancelled()));
    }

    /// <summary>
    /// 严格形状：三个可选字段任何一个出现就不算「启动被取消」（上游逐位比 undefined）。
    /// </summary>
    [Theory]
    [InlineData("ENOENT", null, null)]
    [InlineData(null, "open", null)]
    [InlineData(null, null, "@dsh/runner")]
    public void TheCancellationShapeRequiresEveryOptionalFieldToBeAbsent(
        string? code, string? syscall, string? path)
    {
        var loose = new SerializedRunnerError(
            "Error", "subprocess target start was cancelled", code, syscall, path);

        Assert.False(WindowsJobOwner.IsWindowsStartCancellationError(loose));

        var strict = StartCancelled();
        Assert.True(WindowsJobOwner.IsWindowsStartCancellationError(strict));
    }

    /// <summary>
    /// 严格形状的另外两格：name 与 message 也是契约，不能只钉三个可选字段。
    /// </summary>
    [Fact]
    public void TheCancellationShapeRequiresTheExactNameAndMessage()
    {
        Assert.True(WindowsJobOwner.IsWindowsStartCancellationError(StartCancelled()));
        Assert.False(WindowsJobOwner.IsWindowsStartCancellationError(
            new SerializedRunnerError("CustomError", "subprocess target start was cancelled")));
        Assert.False(WindowsJobOwner.IsWindowsStartCancellationError(
            new SerializedRunnerError("Error", "some other message")));
    }

    // ── waitForExit ─────────────────────────────────────────────────────

    [Fact]
    public async Task WaitForExitCompletesWithTheRunnerExit()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeRunner();
        var owner = new WindowsJobOwner(runner, gate.Task, () => null, _ => { });

        var waiting = owner.WaitForExitAsync();
        Assert.False(waiting.IsCompleted);
        gate.SetResult();
        await waiting;
    }

    /// <summary>waitForExit 的异常照原样冒出去（构造里的 catch 只压未观察拒绝）。</summary>
    [Fact]
    public async Task WaitForExitPropagatesTheRunnerExitFailure()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeRunner();
        var owner = new WindowsJobOwner(runner, gate.Task, () => null, _ => { });
        var failure = new InvalidOperationException("runner crashed");
        gate.SetException(failure);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => owner.WaitForExitAsync());
        Assert.Same(failure, thrown);
    }
}
