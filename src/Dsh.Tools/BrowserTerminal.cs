using System.Runtime.CompilerServices;
using System.Text;

namespace Dsh.Tools;

/// <summary>
/// 一个 PTY、一个屏幕与若干可分离的浏览器跟随者（上游
/// <c>api/terminal-controller/src/terminal.ts</c> 的 <c>BrowserTerminal</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 进程生命周期独立于跟随者与组件的生命周期。</b> 所有附着都断开时不终止进程——
/// 它由 <see cref="TerminalRetention"/> 的无人回收策略管；重新附着从屏幕快照恢复。
/// </para>
/// <para>
/// <b>⚠️ 一切屏幕写入与帧广播都走同一条有序队列</b>（<see cref="EnqueueAsync{T}"/>）。
/// 原因是判据钉了「基线与它的输出队列共享同一个有序写入队列」：若快照与 output 各走各路，
/// 断开期间的输出可能出现在快照之前或之后，而"回放不重复、不丢"就无从判定。
/// </para>
/// <para>
/// <b>本片范围（§546）：</b>输出解码、屏幕累积、快照/状态帧、退出与失败状态、关闭与重试。
/// **输入泵（write/resize/ack 序列）留 §547**——它需要 <c>ITerminalInput</c> 的迭代器中断语义，
/// 与本片的生命周期链是不同的两组判据。
/// </para>
/// </remarks>
public sealed class BrowserTerminal : IAsyncDisposable
{
    private readonly ISubprocessTerminalHandle _handle;
    private readonly ITerminalScreen _screen;
    private readonly int _maxBufferedBytes;
    private readonly HashSet<TerminalFollower> _followers = [];
    private readonly object _gate = new();
    private Task _operations = Task.CompletedTask;
    private readonly Task _drained;
    private long _sequence;
    private bool _exited;
    private bool _processCompleted;
    private Task? _closing;
    private TerminalRetention? _retention;
    private TerminalFollower? _controller;
    private bool _disposed;

    /// <summary>创建终端并立刻开始消费输出。</summary>
    /// <param name="handle">已分配的终端进程范围。</param>
    /// <param name="info">初始元数据。</param>
    /// <param name="scrollback">保留的历史行上限。</param>
    /// <param name="maxBufferedBytes">每个跟随者的队列上限。</param>
    /// <param name="screen">屏幕实现；省略用 <see cref="TextLineScreen"/>。</param>
    public BrowserTerminal(
        ISubprocessTerminalHandle handle,
        WebTerminalInfo info,
        int scrollback,
        int maxBufferedBytes,
        ITerminalScreen? screen = null)
    {
        _handle = handle;
        Info = info;
        _maxBufferedBytes = maxBufferedBytes;
        _screen = screen ?? new TextLineScreen(info.Cols, info.Rows, scrollback);
        _drained = ConsumeAsync();
    }

    /// <summary>当前元数据；进程退出或失败后仍保留（判据：退出事实与屏幕留到显式清理）。</summary>
    public WebTerminalInfo Info { get; private set; }

    /// <summary>已提交的所有者记录（未提交时为空）。</summary>
    public bool Committed => _retention is not null;

    /// <summary>
    /// 在本分配被提交给会话所有者之后开始监控。
    /// </summary>
    /// <param name="policy">已验证的宿主时序策略。</param>
    /// <param name="closing">在任何异步终止之前关闭身份。</param>
    /// <param name="closed">移除那个已成功终止的所有者记录。</param>
    /// <param name="failed">后台清理失败的诊断去处。</param>
    /// <param name="time">时间源；省略用系统时钟。</param>
    public void Monitor(
        TerminalRetentionPolicy policy,
        Action closing,
        Action closed,
        Action<Exception> failed,
        TimeProvider? time = null)
    {
        _retention = new TerminalRetention(
            policy,
            () => _handle.InspectActivityAsync(),
            async () =>
            {
                closing();
                await CloseProcessAsync().ConfigureAwait(false);
                closed();
            },
            failed,
            time);
    }

    /// <summary>在提交之后保留该进程，与输出附着无关。</summary>
    /// <param name="signal">物理窗口流的生命周期。</param>
    /// <returns>持有确认与生命周期。</returns>
    public IAsyncEnumerable<TerminalRetentionFrame> Retain(CancellationToken signal = default)
    {
        var retention = _retention;
        if (retention is null)
        {
            throw new InvalidOperationException("Terminal has not been committed");
        }

        return retention.Retain(signal);
    }

    /// <summary>
    /// 附着并取得独占输入控制；旧的附着仍继续收输出。
    /// </summary>
    /// <param name="limits">输入字节与 PTY 尺寸上限。</param>
    /// <param name="signal">附着取消；**永不终止进程**。</param>
    /// <returns>屏幕基线，随后是输出与每附着的状态帧。</returns>
    public async IAsyncEnumerable<TerminalFrame> AttachAsync(
        IAsyncEnumerator<TerminalInput>? input,
        TerminalLimits limits,
        [EnumeratorCancellation] CancellationToken signal = default)
    {
        if (signal.IsCancellationRequested) throw new OperationCanceledException(signal);

        var follower = new TerminalFollower(_maxBufferedBytes);
        var baseline = await EnqueueAsync(() =>
        {
            if (signal.IsCancellationRequested) throw new OperationCanceledException(signal);

            // ⚠️ 先加入跟随者集合、再设 controller，最后**只**返回快照：
            // 快照自己带了 `writable`，不需要额外广播一帧 state（上游同语义）。
            // 若在这里 BroadcastState，客户端会先收到 state 再收到 snapshot，顺序反了。
            TerminalFollower[] others;
            TerminalFrame snapshot;
            lock (_gate)
            {
                _followers.Add(follower);
                _controller = follower;
                snapshot = TerminalFrame.ForSnapshot(
                    _sequence, _screen.Serialize(), Info, Writable(follower));

                // ⚠️ 把"输入控制已易主"广播给**除新附着之外**的旧附着：
                // 它们要立刻看到 `writable: false`（判据要求旧附着紧接着收到这一帧）。
                // 新附着不广播——它的快照已经带了 `writable: true`，再推一帧 state 会让
                // 客户端先收到 state 再收到 snapshot（§546 那条红过的坑）。
                others = [.. _followers.Where(candidate => !ReferenceEquals(candidate, follower))];
            }

            foreach (var other in others)
            {
                other.Push(TerminalFrame.ForState(Info, Writable(other)));
            }

            return snapshot;
        }).ConfigureAwait(false);

        Task commands = Task.CompletedTask;
        if (input is not null)
        {
            commands = ConsumeInputAsync(input, follower, limits, signal).ContinueWith(
                static task =>
                {
                    // 输入侧的失败报给**这个附着**（不影响终端本身）。
                    if (task.IsFaulted)
                    {
                        _ = task.Exception;
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }

        try
        {
            yield return baseline;
            await foreach (var frame in follower.Read(signal).ConfigureAwait(false))
            {
                yield return frame;
            }
        }
        finally
        {
            bool wasController;
            lock (_gate)
            {
                _followers.Remove(follower);
                wasController = ReferenceEquals(_controller, follower);
                if (wasController) _controller = null;
            }

            follower.Close();
            if (wasController) BroadcastState();

            // ⚠️ 顺序要紧：先 `return` 掉输入迭代器（它会唤醒挂起的 `MoveNextAsync`），
            // 再等输入泵收尾。反过来的话，泵可能永远挂在一次读上，detach 就卡住。
            if (input is not null) await input.DisposeAsync().ConfigureAwait(false);
            await commands.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 输入泵：逐条校验并执行，成功则回 ack，被拒绝则回带原因的 ack。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 拒绝不是失败。</b> 三种拒绝（read-only / not-running / 半关闭）都要**回 ack 而不是抛**——
    /// 客户端据此知道"这条命令没被执行"，而连接本身仍然健康。只有序号断档、超限、
    /// provider 报错才让整个附着失败（判据逐档钉住）。
    /// </remarks>
    private async Task ConsumeInputAsync(
        IAsyncEnumerator<TerminalInput> input,
        TerminalFollower follower,
        TerminalLimits limits,
        CancellationToken signal)
    {
        long sequence = 0;
        while (true)
        {
            bool hasNext;
            try
            {
                hasNext = await input.MoveNextAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                follower.Fail(error);
                return;
            }

            if (!hasNext || signal.IsCancellationRequested || !follower.Active) return;

            var command = input.Current;
            if (command.Sequence != ++sequence)
            {
                follower.Fail(new InvalidOperationException("Terminal input sequence has a gap"));
                return;
            }

            try
            {
                await EnqueueAsync(async () =>
                {
                    if (signal.IsCancellationRequested) throw new OperationCanceledException(signal);

                    RequireController(follower);
                    switch (command.Kind)
                    {
                        case TerminalInputKind.Write:
                            if (System.Text.Encoding.UTF8.GetByteCount(command.Data ?? string.Empty) > limits.MaxInputBytes)
                            {
                                throw new InvalidOperationException("Terminal input exceeds the configured limit");
                            }

                            _retention?.Invalidate();
                            await _handle.WriteAsync(command.Data ?? string.Empty, signal).ConfigureAwait(false);
                            break;
                        case TerminalInputKind.Resize:
                            if (command.Cols < 2 || command.Cols > limits.MaxCols
                                || command.Rows < 1 || command.Rows > limits.MaxRows)
                            {
                                throw new InvalidOperationException("Terminal dimensions exceed the configured limits");
                            }

                            await _handle.ResizeAsync(command.Cols, command.Rows, signal).ConfigureAwait(false);
                            _screen.Resize(command.Cols, command.Rows);
                            Info = Info with { Cols = command.Cols, Rows = command.Rows };
                            BroadcastState();
                            break;
                        default:
                            throw new InvalidOperationException("unknown terminal input kind");
                    }
                }).ConfigureAwait(false);

                follower.Push(TerminalFrame.ForAck(command.Sequence));
            }
            catch (TerminalControlUnavailableException refusal)
            {
                follower.Push(TerminalFrame.ForAck(command.Sequence, refusal.Reason));
            }
            catch (Exception error) when (IsExited() && error is not InvalidOperationException)
            {
                // 进程已退出：这条命令没执行，但连接不因此失败。
                _ = error;
                follower.Push(TerminalFrame.ForAck(command.Sequence, TerminalRefusals.NotRunning));
            }
            catch (Exception error)
            {
                // ⚠️ 校验失败（序号断档已在上面单独处理；尺寸/字节超限在这里）与 provider 报错
                // 都要**让这个附着失败**，而不是回一条 ack 了事——判据要求这种情况 `next()` 抛。
                follower.Fail(error);
                return;
            }
        }
    }

    private bool IsExited()
    {
        lock (_gate)
        {
            return _exited || _processCompleted || Info.State != "running";
        }
    }

    private void RequireController(TerminalFollower follower)
    {
        bool exited;
        Task? closing;
        string state;
        TerminalFollower? controller;
        bool active;
        lock (_gate)
        {
            exited = _exited || _processCompleted;
            closing = _closing;
            state = Info.State;
            controller = _controller;
            active = follower.Active;
        }

        if (exited || closing is not null || state != "running")
        {
            throw new TerminalControlUnavailableException("Terminal is not running", TerminalRefusals.NotRunning);
        }

        if (!ReferenceEquals(controller, follower) || !active)
        {
            throw new TerminalControlUnavailableException(
                "Terminal input is controlled by another attachment", TerminalRefusals.ReadOnly);
        }
    }

    private bool Writable(TerminalFollower follower)
    {
        lock (_gate)
        {
            return !_exited && _closing is null && Info.State == "running" && ReferenceEquals(_controller, follower);
        }
    }

    private void BroadcastState()
    {
        WebTerminalInfo info;
        lock (_gate)
        {
            info = Info;
        }

        TerminalFollower[] snapshot;
        lock (_gate)
        {
            snapshot = [.. _followers];
        }

        foreach (var follower in snapshot)
        {
            follower.Push(TerminalFrame.ForState(info, Writable(follower)));
        }
    }

    /// <summary>把展示名广播给所有已附着视图。</summary>
    /// <param name="title">已验证的用户标题。</param>
    public void Rename(string title)
    {
        Info = Info with { Title = title };
        BroadcastState();
    }

    /// <summary>
    /// 在释放屏幕之前终止整个 provider 拥有的进程范围。
    /// </summary>
    /// <returns>进程清理与最终输出排空之后；失败可重试。</returns>
    public Task CloseAsync() => _retention?.Close() ?? CloseProcessAsync();

    /// <summary>停止无人回收调度并等待最终进程清理。</summary>
    /// <returns>终端与监控静止之后。</returns>
    public Task DisposeAsyncTerminal() => _retention?.DisposeAsync() ?? CloseProcessAsync();

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        await DisposeAsyncTerminal().ConfigureAwait(false);
    }

    private Task CloseProcessAsync()
    {
        TaskCompletionSource gate;
        lock (_gate)
        {
            if (_closing is not null) return _closing;

            // ⚠️ 先把闸门挂上去，再启动真正的清理（§544「异步守卫」）：
            // `CloseProcessCoreAsync` 若在第一次 `await` 之前就失败，它会同步清空 `_closing`，
            // 而随后这行赋值会把"已失败的任务"塞回去 ⇒ 重试永远进不来。
            gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _closing = gate.Task;
        }

        _ = RunCloseAsync(gate);
        return gate.Task;
    }

    private async Task RunCloseAsync(TaskCompletionSource gate)
    {
        try
        {
            await CloseProcessCoreAsync().ConfigureAwait(false);
            gate.TrySetResult();
        }
        catch (Exception error)
        {
            gate.TrySetException(error);
        }
    }

    private async Task CloseProcessCoreAsync()
    {
        try
        {
            await _handle.TerminateAsync().ConfigureAwait(false);
            await _drained.ConfigureAwait(false);

            TerminalFollower[] followers;
            lock (_gate)
            {
                followers = [.. _followers];
                _followers.Clear();
            }

            foreach (var follower in followers) follower.Finish();
        }
        catch (Exception)
        {
            // 失败保持可重试：清掉 `_closing` 让下一次 Close 重新走一遍（上游同语义）。
            lock (_gate)
            {
                _closing = null;
            }

            throw;
        }
    }

    private Task EnqueueAsync(Func<Task> operation)
    {
        Task pending;
        lock (_gate)
        {
            pending = _operations.ContinueWith(
                async _ => await operation().ConfigureAwait(false),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default).Unwrap();

            _operations = pending.ContinueWith(
                static _ => { },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }

        return pending;
    }

    private Task<T> EnqueueAsync<T>(Func<T> operation)
    {
        Task<T> pending;
        lock (_gate)
        {
            pending = _operations.ContinueWith(
                _ => operation(),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);

            // 后续清理必须仍然能跑：这里吞掉本次失败（调用方持有它自己的失败）。
            _operations = pending.ContinueWith(
                static _ => { },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }

        return pending;
    }

    private async Task ConsumeAsync()
    {
        var decoder = new StrictUtf8StreamDecoder();
        // `Done` 失败（启动失败/传输中断）要在下面转成 failed 状态，故保留异常。
        var outcome = _handle.Done;

        // ⚠️ `Done` 一完成就标记"进程已完成"，**不等输出排空**：
        // 上游语义是"进程完成之后、输出还在排空"这段时间里输入要被拒绝（`not-running`），
        // 而 `info.state` 此刻仍然是 `running`（要等排空结束才变 `exited`）。
        // 两个事实分开记，否则这段时间的输入会被错误地接受。
        _ = outcome.ContinueWith(
            _ =>
            {
                lock (_gate)
                {
                    _processCompleted = true;
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);

        Exception? failure = null;
        try
        {
            await foreach (var chunk in _handle.Output.ConfigureAwait(false))
            {
                var data = decoder.Decode(chunk, flush: false);
                await OutputAsync(data).ConfigureAwait(false);
            }

            // EOF：冲掉不完整的多字节序列（判据：未完成序列在 EOF 时变成替换字符）。
            await OutputAsync(decoder.Decode([], flush: true)).ConfigureAwait(false);

            var exited = await outcome.ConfigureAwait(false);
            lock (_gate)
            {
                _exited = true;
                Info = Info with { State = "exited", ExitCode = (int)exited.ExitCode };
            }
        }
        catch (Exception error)
        {
            failure = error;
            lock (_gate)
            {
                Info = Info with { State = "failed", Error = error.Message };
            }
        }

        if (failure is not null)
        {
            BroadcastState();
            return;
        }

        BroadcastState();
    }

    private Task OutputAsync(string data)
    {
        if (data.Length == 0) return Task.CompletedTask;

        return EnqueueAsync(() =>
        {
            _screen.Write(data);
            TerminalFrame frame;
            lock (_gate)
            {
                frame = TerminalFrame.Output(++_sequence, data);
                var followers = new List<TerminalFollower>(_followers);
                foreach (var follower in followers) follower.Push(frame);
            }

            return frame;
        });
    }
}

/// <summary>附着的输入字节与 PTY 尺寸上限（上游 <c>TerminalEnvironment</c> 的三个相关字段）。</summary>
/// <param name="MaxInputBytes">单条写入的字节上限。</param>
/// <param name="MaxCols">列数上限。</param>
/// <param name="MaxRows">行数上限。</param>
public sealed record TerminalLimits(int MaxInputBytes, int MaxCols, int MaxRows);

/// <summary>
/// 严格的流式 UTF-8 解码器：跨 chunk 拼接不完整的多字节序列，EOF 时把剩余字节变成替换字符。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 不能用 <see cref="Decoder"/> 直接了事，也不能用"每块独立解码"。</b> 判据有两档：
/// </para>
/// <list type="number">
/// <item><b>split UTF-8</b>：一个多字节字符被切在两个 chunk 里，拼起来必须是原来那个字符；</item>
/// <item><b>EOF 冲掉</b>：流在半个字符处结束，剩下那截必须变成<see cref="ReplacementCharacter"/>。</item>
/// </list>
/// <para>
/// <b>⚠️ BOM 必须当普通字符保留。</b> 上游用 <c>TextDecoder('utf-8', { ignoreBOM: true })</c>，
/// 那个选项的意思是**不剥离** BOM。注意这与 <c>E001</c>（stdio 的 stdin 流首 BOM **必须**剥离）
/// 方向相反——**同一个 BOM，两条通道行为相反**，别把一边的结论搬到另一边。
/// </para>
/// </remarks>
public sealed class StrictUtf8StreamDecoder
{
    /// <summary>替换字符（U+FFFD）。</summary>
    public const char ReplacementCharacter = '\uFFFD';

    private readonly Decoder _decoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetDecoder();

    /// <summary>解码一段字节。</summary>
    /// <param name="chunk">新到的字节。</param>
    /// <param name="flush"><see langword="true"/> 表示流已结束，剩余字节按替换字符输出。</param>
    /// <returns>已解出的文本（可能为空）。</returns>
    public string Decode(ReadOnlySpan<byte> chunk, bool flush)
    {
        // `Decoder` 自己会保留跨调用的半个序列——这正是"split UTF-8"要的。
        // `flush: true` 时它把残留字节换成 U+FFFD 输出，正好是"EOF 冲掉"那一档。
        //
        // ⚠️ 不能先 `GetCharCount` 再 `GetChars`：两者都会推进解码器的内部状态，
        // 第二次调用拿到的已经不是同一份残留（实测 `GetCharCount([], flush:true)` 会吃掉
        // 那个不完整序列，导致 `GetChars` 返回 0 个字符、U+FFFD 丢失）。
        // 一次 `Convert` 同时算和取，才是"一份输入只消费一次"。
        Span<char> buffer = stackalloc char[256];
        _decoder.Convert(chunk, buffer, flush, out _, out var charsUsed, out _);
        return charsUsed == 0 ? string.Empty : new string(buffer[..charsUsed]);
    }
}
