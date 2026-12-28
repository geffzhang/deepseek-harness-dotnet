namespace Dsh.Tools;

/// <summary>受管子进程的一条原始输出流（上游 Node <c>Readable</c> 的可观察面）。</summary>
public interface IManagedRawOutputStream : IDisposable
{
    bool ReadableEnded { get; }

    bool Destroyed { get; }

    void Resume();

    void Destroy();

    event Action? End;

    event Action? Close;

    event Action<Exception>? Error;
}

/// <summary>受管子进程句柄（上游 <c>SubprocessHandle</c> 的拆卸面）。</summary>
public interface IManagedProcessHandle
{
    IManagedRawOutputStream? Stdout { get; }

    IManagedRawOutputStream? Stderr { get; }

    /// <summary>发终止信号；对应 Node 的 <c>handle.terminate()</c>。</summary>
    void Terminate();

    /// <summary>子进程退出通知；其失败由上游 <c>done.catch(() =&gt; {})</c> 吞掉。</summary>
    Task Done { get; }

    /// <summary>等待受管进程退出并观察退出状态；其失败向外传播。</summary>
    Task WaitForExitAsync();
}

/// <summary>
/// 受管进程终止后的有界原始输出排空（上游
/// <c>ptc-runtime-node/src/output-stream.ts</c> 的 <c>drainOutput</c>／<c>terminateProcess</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>先终止、再恢复读取、等退出、按 grace 排空、最后销毁。</b> 上游先
/// <c>handle.terminate()</c> 与 <c>stdout/stderr.resume()</c>，再并行等
/// <c>done.catch(() =&gt; {})</c> 与 <c>waitForExit()</c>，然后给两条输出流各一个
/// <c>graceMs</c> 的排空窗口；<c>finally</c> 无论成功失败都销毁两条流，避免继承的描述符悬挂。
/// </para>
/// <para>
/// <b>首到者胜，重复事件/迟到事件无副作用。</b> <c>end</c> 才算完整；<c>close</c>、
/// <c>error</c> 与 grace 到期都算不完整，先结算后立刻摘监听，不把排空失败传播成异常。
/// </para>
/// <para>
/// <b>定时器接缝与结算取消。</b> 上游用 <c>setTimeout</c>／<c>clearTimeout</c>；本仓默认
/// 带可取消令牌的 <see cref="Task.Delay(TimeSpan, CancellationToken)"/>，在流事件或宽限到点
/// 结算时 <see cref="CancellationTokenSource.Cancel()"/> 并摘除监听；判据可经
/// <c>delay</c>／<c>cancelableDelay</c> 接缝注入可控计时任务，确定性验证到期与取消。
/// </para>
/// </remarks>
public static class PtcProcessTermination
{
    /// <summary>等一条输出流排空；缺席或已结束返回 <see langword="true"/>，已销毁返回 <see langword="false"/>。</summary>
    /// <param name="cancelableDelay">可观察结算取消的 grace 计时接缝；缺省退回带令牌的 <see cref="Task.Delay(TimeSpan, CancellationToken)"/>。</param>
    public static Task<bool> DrainOutputAsync(
        IManagedRawOutputStream? stream,
        TimeSpan grace,
        Func<TimeSpan, Task>? delay = null,
        Func<TimeSpan, CancellationToken, Task>? cancelableDelay = null)
    {
        if (stream is null || stream.ReadableEnded) return Task.FromResult(true);
        if (stream.Destroyed) return Task.FromResult(false);

        var cts = new CancellationTokenSource();
        var clock = cancelableDelay is not null
            ? (span => cancelableDelay(span, cts.Token))
            : delay ?? (span => Task.Delay(span, cts.Token));
        var settled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action? onEnd = null;
        Action? onClose = null;
        Action<Exception>? onError = null;

        void Finish(bool complete)
        {
            if (settled.Task.IsCompleted) return;
            // 上游 output-stream.ts:24 的 clearTimeout(timer)：结算即取消 grace 计时器，不遗留计时任务。
            cts.Cancel();
            stream.End -= onEnd;
            stream.Close -= onClose;
            stream.Error -= onError;
            settled.TrySetResult(complete);
        }

        onEnd = () => Finish(true);
        onClose = () => Finish(false);
        onError = _ => Finish(false);
        stream.End += onEnd;
        stream.Close += onClose;
        stream.Error += onError;

        // 与 Node setTimeout 一致：计时器在监听注册时同步建立。
        var timer = clock(grace);
        _ = Task.Run(async () =>
        {
            try
            {
                await timer.ConfigureAwait(false);
                if (!settled.Task.IsCompleted) Finish(false);
            }
            catch
            {
                // 计时器取消不改写流事件已经结算的结果。
            }
            finally
            {
                // 计时任务退出后才释放 CTS，避免与 Finish 中的 Cancel 竞争。
                cts.Dispose();
            }
        });

        return settled.Task;
    }

    /// <summary>终止受管进程、等其退出并在 grace 内排空两条原始输出流；返回是否两条都干净结束。</summary>
    public static async Task<bool> TerminateProcessAsync(
        IManagedProcessHandle handle,
        TimeSpan grace,
        Func<TimeSpan, Task>? delay = null,
        Func<TimeSpan, CancellationToken, Task>? cancelableDelay = null)
    {
        ArgumentNullException.ThrowIfNull(handle);
        try
        {
            handle.Terminate();
            handle.Stdout?.Resume();
            handle.Stderr?.Resume();
            await Task.WhenAll(
                SwallowAsync(handle.Done),
                handle.WaitForExitAsync()).ConfigureAwait(false);
            var drained = await Task.WhenAll(
                DrainOutputAsync(handle.Stdout, grace, delay, cancelableDelay),
                DrainOutputAsync(handle.Stderr, grace, delay, cancelableDelay)).ConfigureAwait(false);
            return !drained.Contains(false);
        }
        finally
        {
            handle.Stdout?.Destroy();
            handle.Stderr?.Destroy();
        }
    }

    private static async Task SwallowAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
            // 上游 done.catch(() => {})：终止通知的失败不改变 waitForExit 的结论。
        }
    }
}
