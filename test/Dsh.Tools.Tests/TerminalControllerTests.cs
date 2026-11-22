namespace Dsh.Tools.Tests;

using System.Text;
using System.Threading.Channels;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.TestSupport.Time;

/// <summary>
/// 终端控制器判据（上游 <c>controller.spec.ts</c> 里**会话记账与生命周期**那一半）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片没有真 PTY。</b> 上游在 <c>spawn</c> 里调 <c>subprocess.spawnTerminal</c>；
/// 本仓那一层（<c>subprocess-local</c>）未落地，控制器接的是
/// <see cref="ITerminalProcessAllocator"/>。判据用桩替换它，就能驱动整条生命周期——
/// 这既是本片的可测基础，也是它与上游的**已知边界**（真 PTY 分配本身不在这里验）。
/// </para>
/// <para>
/// <b>⚠️ 与上游的结构性差异（<c>C082</c>）：没有 RPC 表面。</b> 上游每个方法挂 <c>@Remote</c>，
/// 本仓是纯进程内对象。方法一个不少，少的是"暴露给远端"那层包装。
/// </para>
/// </remarks>
public sealed class TerminalControllerTests
{
    private static readonly TerminalConfig Config = new(
        Shell: null,
        ShellCandidates: TerminalConfig.DefaultShellCandidates,
        MaxTerminals: 2,
        MaxCols: 200,
        MaxRows: 100,
        Scrollback: 100,
        MaxBufferedBytes: 100_000,
        MaxInputBytes: 1000,
        DisposeGraceMs: 100,
        UnattendedTimeoutMs: 0,          // 禁用自动回收：判据不需要那套时序
        ActivityPollIntervalMs: 30_000,
        CleanupRetryMs: 63_000);

    private static readonly TerminalShell Bash = new("/bin/bash", ["-i"], "bash");

    /// <summary>可编程的终端句柄桩。</summary>
    private sealed class FakeHandle : ISubprocessTerminalHandle
    {
        private readonly Channel<byte[]> _output = Channel.CreateUnbounded<byte[]>();
        private readonly TaskCompletionSource<SubprocessOutcome> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Pid => 4321;

        public IAsyncEnumerable<byte[]> Output => _output.Reader.ReadAllAsync();

        public Task<SubprocessOutcome> Done => _done.Task;

        public int TerminateCalls { get; private set; }

        public void Emit(string text) => _output.Writer.TryWrite(Encoding.UTF8.GetBytes(text));

        public Task WriteAsync(string data, CancellationToken signal = default) => Task.CompletedTask;

        public Task ResizeAsync(int cols, int rows, CancellationToken signal = default) => Task.CompletedTask;

        public Task<SubprocessTerminalActivity> InspectActivityAsync() =>
            Task.FromResult(new SubprocessTerminalActivity(TerminalActivityState.Unknown, 0));

        public Task TerminateAsync()
        {
            TerminateCalls += 1;
            _output.Writer.TryComplete();
            _done.TrySetResult(new SubprocessOutcome(0, null));
            return Task.CompletedTask;
        }
    }

    /// <summary>可编程的分配器桩：记录每次分配，可让它挂起或失败。</summary>
    private sealed class FakeAllocator : ITerminalProcessAllocator
    {
        public List<TerminalAllocationRequest> Requests { get; } = [];

        public List<FakeHandle> Handles { get; } = [];

        /// <summary>非空时分配等它完成（模拟"进行中的创建"）。</summary>
        public TaskCompletionSource? Gate { get; set; }

        /// <summary>非空时分配抛出它。</summary>
        public Exception? Failure { get; set; }

        /// <summary>指定 shell 是否可用（模拟"选中的 shell 不可用"）。</summary>
        public bool NamedShellAvailable { get; set; } = true;

        public Task<TerminalShell?> ResolveShellAsync(TerminalConfig config, CancellationToken signal = default) =>
            Task.FromResult<TerminalShell?>(Bash);

        public Task<TerminalShell?> ResolveNamedShellAsync(string shellPath, TerminalConfig config, CancellationToken signal = default) =>
            Task.FromResult<TerminalShell?>(NamedShellAvailable ? new TerminalShell(shellPath, ["-i"], "named") : null);

        /// <summary>最后一次分配被调用时，信号是否已经取消。</summary>
        public bool LastSignalCancelled { get; private set; }

        public async Task<ISubprocessTerminalHandle> AllocateAsync(TerminalAllocationRequest request, CancellationToken signal = default)
        {
            Requests.Add(request);
            LastSignalCancelled = signal.IsCancellationRequested;
            if (Gate is { } gate) await gate.Task.ConfigureAwait(false);
            if (Failure is { } failure)
            {
                Failure = null;
                throw failure;
            }

            var handle = new FakeHandle();
            Handles.Add(handle);
            return handle;
        }
    }

    /// <summary>工作目录接缝桩。</summary>
    private sealed class FakeDirectories(string cwd) : IWorkingDirectorySeam
    {
        public int EnsureCalls { get; private set; }

        public Task<string> EnsureAsync(object agent, AbortSignal signal)
        {
            EnsureCalls += 1;
            return Task.FromResult(cwd);
        }
    }

    private static (TerminalController Controller, FakeAllocator Allocator, FakeDirectories Directories, Context Ctx) Fixture()
    {
        var ctx = new Context();
        var allocator = new FakeAllocator();
        var directories = new FakeDirectories("/workspace");
        ctx.Provide(ToolRuntime.WorkingDirectoryServiceName, directories);
        var controller = new TerminalController(ctx, Config, allocator);
        return (controller, allocator, directories, ctx);
    }

    [Fact]
    public async Task CreatesTheDefaultShellAndKeepsAnExistingIdentityOnRepeatedCreation()
    {
        var (controller, allocator, _, _) = Fixture();
        await using var _1 = controller;

        var first = await controller.CreateAsync("session", new TerminalCreateRequest("t1", 80, 24));
        Assert.Equal("t1", first.Id);
        Assert.Equal("running", first.State);
        Assert.Equal("/bin/bash", first.Shell.Path);
        Assert.Equal("/workspace", first.Cwd);
        Assert.Single(allocator.Requests);

        // 同一身份再创建：返回同一个，不再分配一次（幂等）。
        var second = await controller.CreateAsync("session", new TerminalCreateRequest("t1", 80, 24));
        Assert.Equal(first.Id, second.Id);
        Assert.Single(allocator.Requests);
    }

    [Fact]
    public async Task CountsPendingReservationsTowardTheSessionLimit()
    {
        var (controller, allocator, _, _) = Fixture();
        await using var _2 = controller;

        // 让第一次分配挂起，模拟"进行中的创建"。
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        allocator.Gate = gate;
        var creating = controller.CreateAsync("session", new TerminalCreateRequest("t1", 80, 24));
        await WaitUntilAsync(() => allocator.Requests.Count == 1);

        // 上限是 2：第二个还能过。
        var second = controller.CreateAsync("session", new TerminalCreateRequest("t2", 80, 24));
        await WaitUntilAsync(() => allocator.Requests.Count == 2);

        // 第三个必须被拒——此刻两个都还"待分配"，只看已提交的话这里会错误放行。
        var limit = await Assert.ThrowsAsync<TerminalAdmission.LimitReachedException>(
            () => controller.CreateAsync("session", new TerminalCreateRequest("t3", 80, 24)));
        Assert.Equal(2, limit.Limit);
        Assert.Equal("terminal/limit-reached", limit.Code);

        gate.SetResult();
        await creating;
        await second;
    }

    [Fact]
    public async Task ScopesTerminalsBySession()
    {
        var (controller, _, _, _) = Fixture();
        await using var _3 = controller;

        await controller.CreateAsync("session-a", new TerminalCreateRequest("t1", 80, 24));

        // 另一个会话看不见它。
        Assert.Empty(controller.List("session-b"));
        Assert.Single(controller.List("session-a"));

        // 但同一个身份在另一个会话里可以独立存在——作用域是会话，不是全局身份。
        var other = await controller.CreateAsync("session-b", new TerminalCreateRequest("t1", 80, 24));
        Assert.Equal("t1", other.Id);
        Assert.Single(controller.List("session-b"));
        Assert.Single(controller.List("session-a"));
    }

    [Fact]
    public async Task RejectsInvalidIdentitiesAndDimensionsBeforeAllocating()
    {
        var (controller, allocator, _, _) = Fixture();
        await using var _4 = controller;

        var identity = await Assert.ThrowsAsync<ArgumentException>(
            () => controller.CreateAsync("session", new TerminalCreateRequest("../terminal", 80, 24)));
        Assert.Equal("Invalid terminal identity", identity.Message);

        var dimensions = await Assert.ThrowsAsync<ArgumentException>(
            () => controller.CreateAsync("session", new TerminalCreateRequest("t1", 1, 24)));
        Assert.Equal("Terminal dimensions exceed the configured limits", dimensions.Message);

        // 两者都没走到分配。
        Assert.Empty(allocator.Requests);
    }

    [Fact]
    public async Task RejectsAnUnavailableNamedShellWithoutAllocating()
    {
        var (controller, allocator, _, _) = Fixture();
        await using var _5 = controller;
        allocator.NamedShellAvailable = false;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.CreateAsync("session", new TerminalCreateRequest("t1", 80, 24, "/nope")));
        Assert.Contains("not available", error.Message, StringComparison.Ordinal);
        Assert.Empty(allocator.Requests);
    }

    [Fact]
    public async Task KeepsTheCommittedIdentityOnRepeatedCreationAndListsIt()
    {
        var (controller, _, _, _) = Fixture();
        await using var _6 = controller;

        await controller.CreateAsync("session", new TerminalCreateRequest("t1", 80, 24));
        var listed = controller.List("session");
        Assert.Single(listed);
        Assert.Equal("t1", listed[0].Id);

        controller.Rename("session", "t1", "  finished  ");
        var renamed = controller.List("session");
        Assert.Equal("finished", renamed[0].Title);
    }

    [Fact]
    public async Task RejectsInvalidTitlesWithoutChangingRetainedTerminals()
    {
        var (controller, _, _, _) = Fixture();
        await using var _7 = controller;
        await controller.CreateAsync("session", new TerminalCreateRequest("t1", 80, 24));

        var blank = Assert.Throws<ArgumentException>(() => controller.Rename("session", "t1", "  "));
        Assert.Contains("1–120", blank.Message, StringComparison.Ordinal);

        var tooLong = Assert.Throws<ArgumentException>(() => controller.Rename("session", "t1", new string('x', 121)));
        Assert.Contains("1–120", tooLong.Message, StringComparison.Ordinal);

        // 标题没被改动。
        Assert.Equal("bash", controller.List("session")[0].Title);
    }

    [Fact]
    public async Task ClosesAnIdentityToFutureCreationAndKillsItsProcessRange()
    {
        var (controller, allocator, _, _) = Fixture();
        await using var _8 = controller;
        await controller.CreateAsync("session", new TerminalCreateRequest("t1", 80, 24));

        await controller.CloseAsync("session", "t1");
        Assert.Empty(controller.List("session"));
        Assert.Equal(1, allocator.Handles[0].TerminateCalls);

        // 关闭之后不能重建：错误文本必须指出"是在这个会话里被关闭的"，
        // 而不是"终端不见了"——后者在"关闭时不记 closedIds"的实现下也会成立，
        // 判据若只查异常类型就分辨不出（M4 实测不咬）。
        var again = await Assert.ThrowsAsync<TerminalAdmission.UnavailableException>(
            () => controller.CreateAsync("session", new TerminalCreateRequest("t1", 80, 24)));
        Assert.Equal("Terminal was closed in this Session", again.Message);

        var retain = Assert.Throws<TerminalAdmission.UnavailableException>(
            () => controller.Retain("session", "t1"));
        Assert.Equal("Terminal is closing or unavailable", retain.Message);
    }

    [Fact]
    public async Task RepeatedClosesSucceed()
    {
        var (controller, allocator, _, _) = Fixture();
        await using var _9 = controller;
        await controller.CreateAsync("session", new TerminalCreateRequest("t1", 80, 24));

        await controller.CloseAsync("session", "t1");
        // 第一次已经把它移出表；第二次必须走"没有终端"那条路，**不再**触达进程。
        // 若实现把两次关闭都送进 BrowserTerminal.CloseAsync，这里的计数会变成 2。
        await controller.CloseAsync("session", "t1");
        Assert.Equal(1, allocator.Handles[0].TerminateCalls);
    }

    [Fact]
    public async Task TerminatesCommittedProcessesWhenTheControllerIsDisposed()
    {
        var (controller, allocator, _, _) = Fixture();
        await controller.CreateAsync("session", new TerminalCreateRequest("t1", 80, 24));
        await controller.CreateAsync("session", new TerminalCreateRequest("t2", 80, 24));

        await controller.DisposeAsync();

        Assert.Equal(1, allocator.Handles[0].TerminateCalls);
        Assert.Equal(1, allocator.Handles[1].TerminateCalls);
        Assert.Empty(controller.List("session"));
    }

    [Fact]
    public async Task HandsAnAlreadyCancelledSignalToTheAllocator()
    {
        var (controller, allocator, _, _) = Fixture();
        await using var _10 = controller;
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        // ⚠️ 上游**不**在控制器里替分配器挡取消：它把 `AbortSignal.any([signal, ...])`
        // 交给 `spawnTerminal`，由分配这一层自己拒绝（那是唯一能安全回滚的地方）。
        // 所以这里钉的是"分配器收到的是已取消的信号"，而不是"零调用"。
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => controller.CreateAsync("session", new TerminalCreateRequest("t1", 80, 24), cancelled.Token));
        Assert.Single(allocator.Requests);
        Assert.True(allocator.LastSignalCancelled, "分配器应当收到已取消的信号");
    }

    [Fact]
    public async Task ResolvesTheWorkingDirectoryAndFailsClearlyWithoutIt()
    {
        var ctx = new Context();
        var allocator = new FakeAllocator();
        // 故意不注册 workingDirectory。
        var controller = new TerminalController(ctx, Config, allocator);
        await using var _11 = controller;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.CreateAsync("session", new TerminalCreateRequest("t1", 80, 24)));
        Assert.Contains("working-directory provider", error.Message, StringComparison.Ordinal);
        Assert.Empty(allocator.Requests);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 200 && !condition(); attempt += 1)
        {
            await Task.Delay(5);
        }

        Assert.True(condition(), "条件在 1 秒内没有成立");
    }
}
