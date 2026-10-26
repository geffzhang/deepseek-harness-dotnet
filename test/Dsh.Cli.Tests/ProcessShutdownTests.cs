namespace Dsh.Cli.Tests;

/// <summary>上游 <c>process-shutdown.spec.ts</c> 的 <c>describe('process shutdown')</c> 那一组。</summary>
/// <remarks>
/// <b>9 条对 15 条</b>：上游第 1 条把"拆除成功后自然结束"与"拆除失败后强退"写成同一个 <c>it</c>，
/// 本仓拆成两条（一个用例一个判据）→ 10 条；另补 5 条本仓才需要的：
/// 宽限到点时用的是起头那一次的码（上游用 0，而 0 是不判也对的答案）、
/// 宽限句柄真的被撤掉、<c>pending</c> 先赋值再进 <c>dispose</c>、
/// 拆除器**同步抛**（C# 有这条通道，JS 的 <c>.then</c> 把它折进拒绝）、以及"到点前不进拆除"。
/// </remarks>
[Collection(ProcessStateCollection.Name)]
public sealed class ProcessShutdownTests : IDisposable
{
    private readonly ManualSchedule _schedule = new();
    private readonly ManualShutdownTimer _timer = new();

    /// <summary>装两个接缝；<see cref="Dispose"/> 时还原。</summary>
    public ProcessShutdownTests()
    {
        CliInternals.Schedule = _schedule.Enqueue;
        CliInternals.Timer = _timer;
    }

    /// <inheritdoc />
    public void Dispose() => CliInternals.Reset();

    // ── 上游第 1 条（上半）：拆除成功 → 自然结束，不强退 ──────────────────────────

    [Fact]
    public async Task CompletesNaturallyAfterDisposalResolves()
    {
        var exits = new List<int>();
        var completes = new List<int>();
        var shutdown = ProcessShutdown.Create(() => Task.CompletedTask, exits.Add, completes.Add);

        var pending = shutdown.ShutdownAsync(0);
        _schedule.RunPending();
        await pending;

        AssertCalls(completes, 0);
        Assert.Empty(exits);
    }

    // ── 上游第 1 条（下半）：拆除失败 → 强退，不自然结束 ──────────────────────────

    [Fact]
    public async Task ForcesExitWhenDisposalRejects()
    {
        var exits = new List<int>();
        var completes = new List<int>();
        var shutdown = ProcessShutdown.Create(
            () => Task.FromException(new InvalidOperationException("dispose failed")),
            exits.Add,
            completes.Add);

        var pending = shutdown.ShutdownAsync(1);
        _schedule.RunPending();
        await pending;

        AssertCalls(exits, 1);
        Assert.Empty(completes);
    }

    // ── 上游第 2 条：默认的"自然结束"写的是进程退出码，不是 exit ──────────────────

    [Fact]
    public async Task UsesTheProcessExitCodeForDefaultNormalCompletion()
    {
        var original = Environment.ExitCode;
        Environment.ExitCode = 0;
        try
        {
            // 两个默认实现都留着：完整的接线必须能跑通，不能只测"注入过的"那半。
            // ⚠️ 默认 forceExit 是 Environment.Exit——这条用例若走进强退分支，
            // 测试进程会被直接杀掉。所以它同时是"没走强退"的最强判据。
            var shutdown = ProcessShutdown.Create(() => Task.CompletedTask);

            var pending = shutdown.ShutdownAsync(7);
            _schedule.RunPending();
            await pending;

            Assert.Equal(7, Environment.ExitCode);
        }
        finally
        {
            Environment.ExitCode = original;
        }
    }

    // ── 上游第 3 条：宽限期到点即强退，之后拆除完成也不再自然结束 ────────────────

    [Fact]
    public async Task ForcesExitWhenGracefulDisposalReachesItsBound()
    {
        var disposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exits = new List<int>();
        var completes = new List<int>();
        var shutdown = ProcessShutdown.Create(() => disposal.Task, exits.Add, completes.Add);

        var pending = shutdown.ShutdownAsync(0);
        _schedule.RunPending();

        // 宽限期的长度本身就是判据，所以这里写**字面量** 5 秒：
        // 用 `ProcessShutdown.TimeoutMs` 断言它自己等于它自己，改常量照样绿（§134 的老坑）。
        Assert.Equal(TimeSpan.FromMilliseconds(5_000), Assert.Single(_timer.Requested));

        _timer.Advance(TimeSpan.FromMilliseconds(ProcessShutdown.TimeoutMs - 1));
        Assert.Empty(exits);

        _timer.Advance(TimeSpan.FromMilliseconds(1));
        AssertCalls(exits, 0);

        // 强退之后拆除才完成：任务仍然要完成（否则调用方永远等下去），但收尾被压掉。
        disposal.SetResult();
        await pending;
        AssertCalls(exits, 0);
        Assert.Empty(completes);
    }

    // ── 上游第 4 条：调用方能自己定宽限期 ────────────────────────────────────

    [Fact]
    public async Task HonorsACallerSuppliedGracePeriod()
    {
        var disposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exits = new List<int>();
        var shutdown = ProcessShutdown.Create(() => disposal.Task, exits.Add, _ => { }, 25);

        var pending = shutdown.ShutdownAsync(0);
        _schedule.RunPending();

        _timer.Advance(TimeSpan.FromMilliseconds(24));
        Assert.Empty(exits);

        _timer.Advance(TimeSpan.FromMilliseconds(1));
        AssertCalls(exits, 0);

        disposal.SetResult();
        await pending;
    }

    // ── 上游第 5 条：已经在拆的时候按 Ctrl+C → 立刻强退 ────────────────────────

    [Fact]
    public async Task LetsACtrlCForceANormalShutdownAlreadyStuckInDisposal()
    {
        var disposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exits = new List<int>();
        var completes = new List<int>();
        var shutdown = ProcessShutdown.Create(() => disposal.Task, exits.Add, completes.Add);

        var pending = shutdown.ShutdownAsync(0);
        _schedule.RunPending();

        shutdown.Interrupt(130);
        AssertCalls(exits, 130);

        disposal.SetResult();
        await pending;
        AssertCalls(exits, 130);
        Assert.Empty(completes);
    }

    // ── 上游第 6 条：信号先起头的那一次，拆除完成后用的仍是信号给的码 ──────────

    [Fact]
    public async Task ForcesExitAfterDisposalStartedByASignal()
    {
        var disposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exits = new List<int>();
        var completes = new List<int>();
        var shutdown = ProcessShutdown.Create(() => disposal.Task, exits.Add, completes.Add);

        shutdown.Interrupt(143);
        _schedule.RunPending();

        // 后到的 0 **不覆盖**先到的 143：退出码只由第一次调用决定。
        var pending = shutdown.ShutdownAsync(0);

        disposal.SetResult();
        await pending;

        AssertCalls(exits, 143);
        Assert.Empty(completes);
    }

    // ── 上游第 7 条：第一次信号先拆，第二次信号直接强退 ──────────────────────────

    [Fact]
    public async Task DrainsOnTheFirstSignalAndForcesOnTheSecondSignal()
    {
        var disposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispose = 0;
        var exits = new List<int>();
        var shutdown = ProcessShutdown.Create(
            () => { dispose++; return disposal.Task; },
            exits.Add,
            _ => { });

        shutdown.Interrupt(143);

        // 信号起头的拆除也**不在调用栈上跑**：这一刻还没进 dispose。
        Assert.Equal(0, dispose);

        _schedule.RunPending();
        Assert.Equal(1, dispose);
        Assert.Empty(exits);

        shutdown.Interrupt(130);
        AssertCalls(exits, 130);

        disposal.SetResult();
        await shutdown.ShutdownAsync(0);
        AssertCalls(exits, 130);
    }

    // ── 上游第 8 条：并发调用汇合，且不被当成"升级" ────────────────────────────

    [Fact]
    public async Task CoalescesNormalShutdownCallsWithoutTreatingThemAsEscalation()
    {
        var disposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exits = new List<int>();
        var completes = new List<int>();
        var shutdown = ProcessShutdown.Create(() => disposal.Task, exits.Add, completes.Add);

        var first = shutdown.ShutdownAsync(0);
        var second = shutdown.ShutdownAsync(1);

        // 上游断言的是"同一个 Promise 对象"：不是"两个等价的 Promise"。
        // 这条要用引用相等来判，用"结果相等"判会漏掉"拆了两遍"的实现。
        Assert.Same(first, second);
        Assert.Empty(exits);

        _schedule.RunPending();
        disposal.SetResult();
        await first;

        AssertCalls(completes, 0);
        Assert.Empty(exits);
    }

    // ── 上游第 9 条：自然结束之后来的信号仍然强退 ──────────────────────────────

    [Fact]
    public async Task LetsASignalForceExitWhileNaturalCompletionDrainsRemainingHandles()
    {
        var exits = new List<int>();
        var completes = new List<int>();
        var shutdown = ProcessShutdown.Create(() => Task.CompletedTask, exits.Add, completes.Add);

        var pending = shutdown.ShutdownAsync(0);
        _schedule.RunPending();
        await pending;

        shutdown.Interrupt(130);

        // 已经"自然结束"过，信号仍然能强退——上游如此，本仓照抄。
        // 理由：complete 只是记退出码，进程还在跑（还有别的句柄），强退是最后手段。
        AssertCalls(completes, 0);
        AssertCalls(exits, 130);
    }

    // ── 本仓补 1：宽限到点时用的退出码是"起头那一次的码" ────────────────────────

    [Fact]
    public async Task TheGraceTimeoutForcesWithTheCodeTheRunStartedWith()
    {
        var disposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exits = new List<int>();
        var shutdown = ProcessShutdown.Create(() => disposal.Task, exits.Add, _ => { });

        var pending = shutdown.ShutdownAsync(9);
        _schedule.RunPending();

        // 上游那条边界用例用的是 0，而 0 同时是"没赋值"和"赋值成 0"的答案——
        // 换成 9 才有牙齿：定时器回调若捕获错码，这里能看出来。
        _timer.Advance(TimeSpan.FromMilliseconds(ProcessShutdown.TimeoutMs));
        AssertCalls(exits, 9);

        disposal.SetResult();
        await pending;
    }

    // ── 本仓补 2：宽限句柄真的被撤掉 ────────────────────────────────────────────

    [Fact]
    public async Task CancellingTheGraceTimeoutPreventsALateForce()
    {
        var exits = new List<int>();
        var shutdown = ProcessShutdown.Create(() => Task.CompletedTask, exits.Add, _ => { });

        var pending = shutdown.ShutdownAsync(0);
        _schedule.RunPending();
        await pending;

        // 拆除在宽限期内完成 → 句柄必须**被撤掉**，不是"到点后触发但被忽略"。
        Assert.Equal(0, _timer.LiveCount);

        _timer.Advance(TimeSpan.FromMilliseconds(ProcessShutdown.TimeoutMs + 1));
        Assert.Equal(0, _timer.FireCount);
        Assert.Empty(exits);
    }

    // ── 本仓补 3：pending 先赋值，拆拆除器才能重入 ─────────────────────────────

    /// <summary>
    /// 拆除器内部再要一次关闭，必须是**同一个任务**（汇入），而不是开第二遍拆除。
    /// </summary>
    /// <remarks>
    /// <b>两个判据缺一不可，第一版就栽在这里。</b> 只断言"内层拿到的任务和外面是同一个"是不够的：
    /// 夹具 <see cref="ManualSchedule.RunPending"/> 会把**排队期间新排进来的动作也跑掉**，
    /// 于是"M9 变异（赋值晚了一轮）"下重入会真的开第二遍拆除、把 <c>inner</c> 覆写成第二次的返回值，
    /// 而第二次恰好读到已经赋值好的字段——断言反而绿。
    /// 所以 `inner` 只记**第一次**（`??=`），并把"拆除被进入了几次"单独钉住：
    /// 二次进入就是这一层要防的那个故障本身。
    /// </remarks>
    [Fact]
    public async Task AssignsTheSharedTaskBeforeDisposalCanReenter()
    {
        Task? inner = null;
        var disposeCalls = 0;
        var disposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IProcessShutdown? shutdown = null;
        var completes = new List<int>();
        shutdown = ProcessShutdown.Create(
            () =>
            {
                disposeCalls++;
                inner ??= shutdown!.ShutdownAsync(0);
                return disposal.Task;
            },
            _ => { },
            completes.Add);

        var outer = shutdown.ShutdownAsync(0);
        _schedule.RunPending();

        Assert.Same(outer, inner);
        Assert.Equal(1, disposeCalls);

        disposal.SetResult();
        await outer;
        AssertCalls(completes, 0);
    }

    // ── 本仓补 4：拆除不在调用栈上跑 ────────────────────────────────────────────

    [Fact]
    public async Task DoesNotEnterDisposalUntilTheScheduledTurn()
    {
        var entered = false;
        var shutdown = ProcessShutdown.Create(
            () => { entered = true; return Task.CompletedTask; },
            _ => { },
            _ => { });

        var pending = shutdown.ShutdownAsync(0);
        Assert.False(entered);

        _schedule.RunPending();
        Assert.True(entered);

        await pending;
    }

    // ── 本仓补 5：拆除器同步抛（C# 独有通道）────────────────────────────────

    [Fact]
    public async Task ForcesExitWhenDisposalThrowsSynchronously()
    {
        var exits = new List<int>();
        var completes = new List<int>();
        var shutdown = ProcessShutdown.Create(
            () => throw new InvalidOperationException("throw before the first await"),
            exits.Add,
            completes.Add);

        var pending = shutdown.ShutdownAsync(2);
        _schedule.RunPending();
        await pending;

        // 同步抛与"返回失败任务"必须同一条处置：都强退。JS 的 `.then` 把它们折在一起，
        // C# 不会——所以这条通道得单独判，否则"同步抛"会漏到调用方去。
        AssertCalls(exits, 2);
        Assert.Empty(completes);
    }

    private static void AssertCalls(List<int> calls, params int[] expected) => Assert.Equal(expected, calls);
}
