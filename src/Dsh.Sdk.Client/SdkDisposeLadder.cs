namespace Dsh.Sdk.Client;

/// <summary>宿主平台，决定拆卸阶梯是否走 SIGTERM（上游 <c>NodeJS.Platform</c> 的相关两值）。</summary>
public enum SdkDisposePlatform
{
    Posix,
    Windows,
}

/// <summary>
/// 一次拆卸阶梯的宽限窗口（上游 <c>graces</c>，毫秒）。
/// </summary>
/// <param name="DisposeEofGraceMs">stdin EOF 后等多久转入信号阶梯。</param>
/// <param name="DisposeGraceMs">每个信号后等多久确认退出 / 强制终止确认窗。</param>
public sealed record SdkDisposeGraces(int DisposeEofGraceMs, int DisposeGraceMs);

/// <summary>
/// 运行时子进程的最小读/写面（上游 <c>ChildProcess</c> 里阶梯真正用到的部分）。
/// </summary>
/// <remarks>
/// <b>⚠️ 它是一依赖倒置接缝，不是真 <see cref="System.Diagnostics.Process"/> 的替身。</b>
/// 上游 client 跑在 harness context 之外，无法复用 dsh-subprocess 服务；本仓同样不把真进程
/// 塞进规则内核。生产真进程由 §1050 的 SystemSdkRuntimeProcessFactory 接上，POSIX 具体信号
/// 由 §1052 的 SdkProcessSignals 真发；本类判据仍用可脚本化 FakeChild（同上游 dispose.spec.ts）。
/// </remarks>
public interface IRuntimeChild
{
    /// <summary>正常退出码；<see langword="null"/> 表示还没正常退出。</summary>
    int? ExitCode { get; }

    /// <summary>终止信号名；<see langword="null"/> 表示没被信号终止。</summary>
    string? SignalCode { get; }

    /// <summary>这条 child 有没有 stdin 管道（无管道时跳过 EOF 一步）。</summary>
    bool HasStdin { get; }

    /// <summary>关闭 stdin，让合作型子进程自行静默（对应 <c>stdin.end()</c>）。</summary>
    void EndStdin();

    /// <summary>发一个信号；返回是否接受（对应 <c>child.kill(sig)</c> 的布尔）。</summary>
    bool Kill(string signal);

    /// <summary>订阅一次 exit；返回的句柄 <see cref="IDisposable.Dispose"/> 即退订。</summary>
    IDisposable ObserveExit(Action onExit);

    /// <summary>订阅一次 error；返回的句柄 <see cref="IDisposable.Dispose"/> 即退订。</summary>
    IDisposable ObserveError(Action<Exception> onError);
}

/// <summary>
/// 运行时子进程的三级拆卸阶梯（上游 <c>packages/sdk/client/src/dispose.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// stdin EOF（合作静默）→ SIGTERM（POSIX 可捕获；Windows 跳过，因为 Node 把两者都映射到
/// TerminateProcess）→ SIGKILL（强制），<b>只在进程确实退出后返回</b>，末级有界且清理全部监听。
/// </para>
/// <para>
/// <b>⚠️ 三级都不使用取消令牌来"等"：</b>上游的宽限计时是 <c>unref</c> 的，不会让父循环挂着不走；
/// 本仓用 <see cref="Task.Delay(int)"/> + <see cref="Task.WhenAny"/>，语义等价（计时本身不阻塞退出）。
/// </para>
/// </remarks>
public static class SdkDisposeLadder
{
    /// <summary>表示已退出的 OS 标记：正常退出码或信号名任一在场即是。</summary>
    private static bool HasExited(IRuntimeChild child) =>
        child.ExitCode is not null || child.SignalCode is not null;

    /// <summary>
    /// 等子进程在 <paramref name="milliseconds"/> 内退出；超时返回 <see langword="false"/>。
    /// 无论哪条路都不在子进程上留监听（exit 订阅超时退订、计时在退出时不再挂）。
    /// </summary>
    private static async Task<bool> ExitsWithinAsync(IRuntimeChild child, int milliseconds)
    {
        if (HasExited(child)) return true;

        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = child.ObserveExit(() => exited.TrySetResult());
        var delay = Task.Delay(milliseconds);
        var completed = await Task.WhenAny(exited.Task, delay).ConfigureAwait(false);
        return completed == exited.Task;
    }

    /// <summary>
    /// 强制 SIGKILL，并在宽限内等一个 exit/error 边；错误原样冒出，超时用 accepted/refused 措辞报界。
    /// 所有监听在 settle 时拆掉（上游 <c>cleanup()</c>）。
    /// </summary>
    private static async Task ForceTerminateWithinAsync(IRuntimeChild child, int milliseconds)
    {
        if (HasExited(child)) return;

        // 一个 TCS 收口全部出口：null 结果＝确实退出；非 null＝要抛的异常。
        // 上游的 settle(complete) 也是这个形状——cleanup 在 settle 里只做一次。
        var completion = new TaskCompletionSource<Exception?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var accepted = false;
        IDisposable? exitSub = null;
        IDisposable? errorSub = null;

        void Cleanup()
        {
            exitSub?.Dispose();
            errorSub?.Dispose();
        }

        exitSub = child.ObserveExit(() =>
        {
            if (completion.Task.IsCompleted) return;
            Cleanup();
            completion.TrySetResult(null);
        });
        errorSub = child.ObserveError(error =>
        {
            if (completion.Task.IsCompleted) return;
            Cleanup();
            completion.TrySetResult(error);
        });

        // 计时到期也走同一收口：按 kill 当时的 accepted/refused 报有界错误。
        // 用 fire-and-forget 的 continuation，不在返回路径上 await 它（上游 timer 是 unref 的）。
        _ = Task.Delay(milliseconds).ContinueWith(
            _ =>
            {
                if (completion.Task.IsCompleted) return;
                Cleanup();
                var disposition = accepted ? "accepted" : "refused";
                completion.TrySetResult(new InvalidOperationException(
                    $"runtime process did not exit within {milliseconds}ms after SIGKILL was {disposition}"));
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        try
        {
            accepted = child.Kill("SIGKILL");
            // 上游 kill 后立刻复检 exitCode/signalCode；同步退出（含 late marker）在这一格被认领。
            if (HasExited(child) && !completion.Task.IsCompleted)
            {
                Cleanup();
                completion.TrySetResult(null);
            }
        }
        catch (Exception error)
        {
            if (!completion.Task.IsCompleted)
            {
                Cleanup();
                completion.TrySetResult(new InvalidOperationException("SIGKILL failed", error));
            }
        }

        var failure = await completion.Task.ConfigureAwait(false);
        if (failure is not null)
        {
            throw failure;
        }
    }

    /// <summary>把运行时拆卸到静默，只在确实退出后返回。</summary>
    public static async Task DisposeRuntimeProcessAsync(
        IRuntimeChild child,
        SdkDisposeGraces graces,
        SdkDisposePlatform platform = SdkDisposePlatform.Posix)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(graces);

        if (HasExited(child)) return;

        if (child.HasStdin)
        {
            child.EndStdin();
            if (await ExitsWithinAsync(child, graces.DisposeEofGraceMs).ConfigureAwait(false)) return;
        }

        if (platform != SdkDisposePlatform.Windows)
        {
            child.Kill("SIGTERM");
            if (await ExitsWithinAsync(child, graces.DisposeGraceMs).ConfigureAwait(false)) return;
        }

        await ForceTerminateWithinAsync(child, graces.DisposeGraceMs).ConfigureAwait(false);
    }
}
