namespace Dsh.Sandbox.Policy;

using Dsh.Cordis;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 已提交的会话文件策略变更后，作废在飞的 PTC 进程（上游
/// <c>ptc-runtime-node/src/policy-processes.ts</c> 的 <c>PolicyProcesses</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是第一个真消费 <see cref="SandboxExecutionPolicy"/> 的生产组件。</b> 此前
/// <c>PtcRunRequest.SandboxPolicy</c> 虽有类型化字段（§751），唯一的读者是判据；
/// 本组件按 <see cref="SandboxExecutionPolicy.SessionId"/> 与
/// <see cref="SandboxExecutionPolicy.Mode"/> 管理进程生命周期，让"策略换了，旧进程不能再跑"
/// 有真正的落点。
/// </para>
/// <para>
/// <b>清理由事件发起，准入由 <see cref="WaitAsync"/> 等。</b> 一次 <c>sandbox/mode</c>
/// 提交后立刻开始释放（即使之后再也没有程序要跑），但调用方在下一次运行前必须
/// <see cref="WaitAsync"/>；清理失败留在可重试状态，不能把已提交的策略回滚。
/// </para>
/// </remarks>
public sealed class PolicyProcesses
{
    private sealed class Process
    {
        public required SessionId SessionId { get; init; }

        public required SandboxMode Mode { get; init; }

        public required Func<Task> Release { get; init; }

        public bool Invalidated { get; set; }

        public Task? Cleanup { get; set; }
    }

    private readonly Context _ctx;
    private readonly Lock _gate = new();
    private readonly HashSet<Process> _processes = [];

    /// <summary>构造并挂上会话事件监听与 fiber 卸载收口。</summary>
    public PolicyProcesses(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;

        // global: true —— 与上游 `{ global: true }` 同款：会话事件不是本组件发出来的，
        // 它要在所有会话上看见 sandbox/mode，不能只收自己作用域里的。
        _ = ctx.On(SessionStore.EventEvent, OnSessionEvent, global: true);
        _ = ctx.Effect(
            () => new Effect.Disposer(() => new ValueTask(SettleAsync(Snapshot()))),
            "PTC policy cleanup");
    }

    /// <summary>登记一次已准入的运行，直到调用方确认清理完成。</summary>
    /// <param name="policy">已解析的执行策略（带可选会话身份）。</param>
    /// <param name="release">幂等的取消与等待清理。</param>
    /// <returns>注销句柄；上游登记了会话才返回一个真句柄。</returns>
    /// <remarks>
    /// <b>比较的是"会话当前的常设模式"，不是这次临时升级的模式。</b> 上游原话：
    /// <c>session === undefined ? policy.mode : ctx.sandboxPolicy.resolve({ session }).mode</c>。
    /// 一次临时提到 danger-full-access 的运行不该被"切回 workspace-write"误作废——
    /// 它本来就跑在 workspace-write 的文件权限上。
    /// </remarks>
    public Action Register(SandboxExecutionPolicy policy, Func<Task> release)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(release);

        if (policy.SessionId is not { } sessionId)
        {
            // 没有会话身份的进程不归会话策略管（上游返回空注销函数）。
            return static () => { };
        }

        var sessions = _ctx.Get<SessionStore>(SessionStore.ServiceName);
        var resolver = _ctx.Get<SandboxPolicyService>(SandboxPolicyService.ServiceName);
        var mode = sessions?.Get(sessionId) is { } session && resolver is not null
            ? resolver.Resolve(new SandboxPolicyRequest(session)).Mode
            : policy.Mode;

        var process = new Process
        {
            SessionId = sessionId,
            Mode = mode,
            Release = release,
        };
        lock (_gate)
        {
            _processes.Add(process);
        }

        return () =>
        {
            lock (_gate)
            {
                _processes.Remove(process);
            }
        };
    }

    /// <summary>等同一会话里已作废的进程清完，才能准入下一次运行。</summary>
    /// <param name="sessionId">这次运行携带的会话身份；无会话身份时没有可等的进程。</param>
    /// <exception cref="Exception">清理失败；失败后仍可重试。</exception>
    public async Task WaitAsync(SessionId? sessionId)
    {
        await SettleAsync(Snapshot(process =>
            process.SessionId == sessionId && process.Invalidated)).ConfigureAwait(false);
    }

    private object? OnSessionEvent(object?[] args)
    {
        if (args.Length < 2
            || args[0] is not Session session
            || args[1] is not SandboxModeEvent modeEvent)
        {
            return null;
        }

        List<Process> invalidated = [];
        lock (_gate)
        {
            foreach (var process in _processes)
            {
                if (process.SessionId != session.Id
                    || process.Mode == modeEvent.Mode
                    || process.Invalidated)
                {
                    continue;
                }

                process.Invalidated = true;
                invalidated.Add(process);
            }
        }

        foreach (var process in invalidated)
        {
            // 先发起清理，不等下一次运行；异常只进日志，不改写已提交的策略。
            _ = ReleaseAndLogAsync(process);
        }

        return null;
    }

    private async Task ReleaseAndLogAsync(Process process)
    {
        try
        {
            await ReleaseAsync(process).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _ctx.Logger.Log(LogLevel.Warning, error.Message);
        }
    }

    private IReadOnlyList<Process> Snapshot(Func<Process, bool>? predicate = null)
    {
        lock (_gate)
        {
            return predicate is null
                ? [.. _processes]
                : [.. _processes.Where(predicate)];
        }
    }

    private Task ReleaseAsync(Process process)
    {
        TaskCompletionSource cleanup;
        lock (_gate)
        {
            if (process.Cleanup is { } existing)
            {
                return existing;
            }

            // 先占住 cleanup 槽，再在锁外启动释放：失败时清槽一定发生在占位之后，
            // 否则 process.Release() 同步抛异常会把失败 Task 又写回已被清空的槽。
            cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            process.Cleanup = cleanup.Task;
        }

        _ = CompleteAsync(process, cleanup);
        return cleanup.Task;
    }

    private async Task CompleteAsync(Process process, TaskCompletionSource cleanup)
    {
        try
        {
            await process.Release().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            // 失败的那次不留_cleanup：下一次 WaitAsync 必须能重试同一进程。
            lock (_gate)
            {
                process.Cleanup = null;
            }

            cleanup.TrySetException(error);
            return;
        }

        lock (_gate)
        {
            _processes.Remove(process);
        }

        cleanup.TrySetResult();
    }

    private async Task SettleAsync(IReadOnlyList<Process> processes)
    {
        Exception? first = null;
        foreach (var process in processes)
        {
            try
            {
                await ReleaseAsync(process).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                first ??= error;
            }
        }

        if (first is not null)
        {
            throw first;
        }
    }
}
