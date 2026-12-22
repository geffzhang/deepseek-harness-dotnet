namespace Dsh.Sandbox.Policy.Tests;

using Dsh.Cordis;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// PTC 进程在会话文件策略变更后的失效门（上游
/// <c>ptc-runtime-node/tests/policy-processes.spec.ts</c> 的 5 条 <c>it</c>）。
/// </summary>
/// <remarks>
/// <b>这是 C313 的第一条真消费链。</b> 判据不是读一遍 <c>PtcRunRequest.SandboxPolicy</c> 的字段，
/// 而是用 <see cref="SandboxExecutionPolicy.SessionId"/> 与 <see cref="SandboxExecutionPolicy.Mode"/>
/// 驱动在飞进程的作废、等待、失败重试与卸载收口。
/// </remarks>
public sealed class PolicyProcessesTests
{
    [Fact]
    public async Task T2600CleanupStartsOnPolicyChangeAndIsRetainedForSubsequentAdmission()
    {
        await using var fixture = await PolicyFixture.CreateAsync();
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        fixture.Processes.Register(fixture.Policy, () =>
        {
            Interlocked.Increment(ref calls);
            return cleanup.Task;
        });

        try
        {
            // 别的会话切换、以及本会话切回同一个模式，都不作废本进程。
            var unrelated = fixture.Store.Create(id: new SessionId("unrelated"));
            SandboxPolicyService.SetSandboxMode(unrelated, SandboxMode.ReadOnly);
            SandboxPolicyService.SetSandboxMode(fixture.Session, SandboxMode.WorkspaceWrite);
            Assert.Equal(0, calls);

            SandboxPolicyService.SetSandboxMode(fixture.Session, SandboxMode.ReadOnly);
            Assert.Equal(1, calls);

            // 清理还没完成：后续准入必须等；这期间的再次切换不重复 release。
            var waiting = fixture.Processes.WaitAsync(fixture.Session.Id);
            Assert.False(waiting.IsCompleted);
            SandboxPolicyService.SetSandboxMode(fixture.Session, SandboxMode.DangerFullAccess);
            Assert.Equal(1, calls);

            cleanup.SetResult();
            await waiting;
            await fixture.Processes.WaitAsync(fixture.Session.Id);
            Assert.Equal(1, calls);
        }
        finally
        {
            // 失败路径也放行挂住的清理，避免卸载收口等待未完成的 release。
            cleanup.TrySetResult();
        }
    }

    [Fact]
    public async Task T2601TemporaryEscalationUsesTheStandingPolicyAndDetachedResourcesAreIgnored()
    {
        await using var fixture = await PolicyFixture.CreateAsync();
        var calls = 0;
        Task Release()
        {
            Interlocked.Increment(ref calls);
            return Task.CompletedTask;
        }

        // 一次临时提权：作废比较的是会话常设模式，不是这次请求里的模式。
        var detach = fixture.Processes.Register(
            fixture.Policy with { Mode = SandboxMode.DangerFullAccess }, Release);
        SandboxPolicyService.SetSandboxMode(fixture.Session, SandboxMode.WorkspaceWrite);
        Assert.Equal(0, calls);
        detach();

        // 没有会话身份的进程不归会话策略管。
        fixture.Processes.Register(
            new SandboxExecutionPolicy(SandboxMode.ReadOnly, fixture.Policy.WorkspaceRoot), Release)();

        SandboxPolicyService.SetSandboxMode(fixture.Session, SandboxMode.ReadOnly);
        await fixture.Processes.WaitAsync(null);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task T2602FailedCleanupIsRetriedBeforeAdmissionWithoutRevertingTheCommittedPolicy()
    {
        await using var fixture = await PolicyFixture.CreateAsync();
        var failure = new InvalidOperationException("process observation failed");
        var failing = true;
        var calls = 0;
        fixture.Processes.Register(fixture.Policy, () =>
        {
            Interlocked.Increment(ref calls);
            return failing ? Task.FromException(failure) : Task.CompletedTask;
        });

        SandboxPolicyService.SetSandboxMode(fixture.Session, SandboxMode.ReadOnly);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Processes.WaitAsync(fixture.Session.Id));
        Assert.Same(failure, rejected);
        Assert.Contains(fixture.Ctx.Logger.Errors, entry =>
            entry.Level == LogLevel.Warning && entry.Message == failure.Message);

        // 已提交的策略不因清理失败回滚。
        Assert.Equal(
            SandboxMode.ReadOnly,
            fixture.PolicyResolver.Resolve(new SandboxPolicyRequest(fixture.Session)).Mode);

        failing = false;
        var beforeRetry = Volatile.Read(ref calls);
        await fixture.Processes.WaitAsync(fixture.Session.Id);
        Assert.Equal(beforeRetry + 1, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task T2603OwnerUnloadWaitsForAllProcessesAndRemovesThePolicyObserver()
    {
        var fixture = await PolicyFixture.CreateAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Processes.Register(
            fixture.Policy with { SessionId = new SessionId("unpublished") },
            () =>
            {
                entered.SetResult();
                return cleanup.Task;
            });

        var disposed = fixture.Ctx.Fiber.DisposeAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cleanup.SetResult();
        await disposed;

        // 卸载之后监听器已经摘掉：再次切换不该碰到已拆掉的进程表。
        SandboxPolicyService.SetSandboxMode(fixture.Session, SandboxMode.ReadOnly);
    }

    [Fact]
    public async Task T2604ExplicitPolicyResourceIsCleanedWithoutAMountedSessionStore()
    {
        var ctx = await Harness.MountedAsync(SandboxMode.WorkspaceWrite, Harness.Fallback);
        var processes = new PolicyProcesses(ctx);
        var calls = 0;
        processes.Register(
            new SandboxExecutionPolicy(SandboxMode.ReadOnly, Harness.Fallback, new SessionId("external")),
            () =>
            {
                Interlocked.Increment(ref calls);
                return Task.CompletedTask;
            });

        await ctx.Fiber.DisposeAsync();
        Assert.Equal(1, calls);
    }

    private sealed class PolicyFixture : IAsyncDisposable
    {
        private PolicyFixture(Context ctx, SessionStore store, Session session, PolicyProcesses processes)
        {
            Ctx = ctx;
            Store = store;
            Session = session;
            Processes = processes;
            PolicyResolver = Harness.Policy(ctx);
            Policy = PolicyResolver.Resolve(new SandboxPolicyRequest(session));
        }

        public Context Ctx { get; }

        public SessionStore Store { get; }

        public Session Session { get; }

        public PolicyProcesses Processes { get; }

        public SandboxPolicyService PolicyResolver { get; }

        public SandboxExecutionPolicy Policy { get; }

        public static async Task<PolicyFixture> CreateAsync()
        {
            var ctx = await Harness.MountedAsync(SandboxMode.WorkspaceWrite, Harness.Fallback);
            await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
            var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
            var session = store.Create(id: new SessionId("policy-processes"));
            var processes = new PolicyProcesses(ctx);
            return new PolicyFixture(ctx, store, session, processes);
        }

        public ValueTask DisposeAsync() => new(Ctx.Fiber.DisposeAsync());
    }
}
