namespace Dsh.Tools;

/// <summary>
/// 一个桥的脱离式 hook 运行的静默追踪器（上游
/// <c>experimental/hook-protocol/src/detached.ts</c> 的 <c>createDetachedRuns</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 为什么要追踪而不是只 await。</b> emit 形状的 hook 运行没有扩展点等它；桥必须记住
/// "运行 + 它的后续（inject/warn）"整条链，在 disposal 时 drain——否则进程或迟到回调会活过
/// fiber 生命周期。
/// <para>
/// <b>⚠️ drain 先 abort 再等。</b> abort 让仍在跑的 hook 进程被**杀掉**，而不是等它自然超时
/// （默认 10 分钟）。然后循环等待所有已追踪链 settle，**包括在 drain 进行中被新追踪的链**——
/// 每波之后重查注册表，直到观测到空。
/// </para>
/// <para>
/// <b>⚠️ "drain 期间的迟到链"必须被确定性地看见，不能靠调度运气。</b> 若只用「快照→await→
/// 重查是否空」，一条链可能在"上一波刚 settle、它的后续还没来得及 track 新链"的窗口里被漏掉，
/// 导致 drain 提前返回。所以 drain 开始时打开一个**收集窗口**：期间任何 <see cref="Track"/>
/// 都把链同时记进 drain 自己的待等集合，drain 只在这个集合上收敛，不依赖并发的剪除时序。
/// </para>
/// <para>
/// <b>⚠️ 被拒的链在这里被吸收。</b> 追踪只做结算记账、不吞掉调用方的错误处理职责；但 drain
/// 自己绝不能因某个链失败而抛——它只用 all-settled 语义等齐。
/// </para>
/// <para>
/// <b>形状差：abort 的 reason。</b> 上游 <c>AbortController.abort(new Error('hook bridge disposed'))</c>
/// 让 <c>signal.reason</c> 带上原因串；C# 的 <see cref="CancellationTokenSource.Cancel()"/> 不能在
/// 取消时刻携带 reason。所以这里把 <see cref="Reason"/> 单独记在追踪器上、取消传播仍走 CTS——
/// 判据钉「已取消 + Reason 含该串」这组等价后果，而非伪造 JS 的 signal 对象。
/// </para>
/// </remarks>
public sealed class DetachedRuns
{
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private readonly HashSet<Task> _inflight = [];

    /// <summary>drain 期间的收集窗口；非 <see langword="null"/> 时新追踪的链也进这里。</summary>
    private HashSet<Task>? _draining;

    /// <summary>每个被追踪运行都要拿到的取消令牌（对应上游 <c>signal</c>）。</summary>
    public CancellationToken Token => _cts.Token;

    /// <summary>是否已取消（对应上游 <c>signal.aborted</c>）。</summary>
    public bool IsAborted => _cts.IsCancellationRequested;

    /// <summary>取消原因串（对应上游 <c>signal.reason</c> 的消息）；未取消时为 <see langword="null"/>。</summary>
    public string? Reason { get; private set; }

    /// <summary>
    /// 追踪一条脱离式运行链直到它 settle。传**整条链**（运行＋后续/错误处理），
    /// 让 <see cref="DrainAsync"/> 等的是副作用而不是进程退出。
    /// </summary>
    /// <param name="run">要一直持有的运行链。</param>
    public void Track(Task run)
    {
        lock (_gate)
        {
            _inflight.Add(run);
            _draining?.Add(run); // drain 期间的迟到链：必须被这一轮看见
        }

        // 无论成功还是失败都在结束时剪掉（all-settled 记账，不抛）。
        _ = run.ContinueWith(
            _ =>
            {
                lock (_gate)
                {
                    _inflight.Remove(run);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);
    }

    /// <summary>
    /// 先取消，然后等到每条已追踪链 settle——包括 drain 进行中被追踪的链。
    /// </summary>
    public async Task DrainAsync()
    {
        Reason = "hook bridge disposed";
        _cts.Cancel();

        // 打开收集窗口：这之后任何 track 都会同时进入本次 drain 的待等集合。
        HashSet<Task> pending;
        lock (_gate)
        {
            _draining = [];
            foreach (var run in _inflight) _draining.Add(run);
            pending = _draining;
        }

        // 只在这个集合上收敛；集合可能在 await 期间被 Track 追加（同一对象引用）。
        // 连续两次观测到空才退出：settle 触发的后续（可能又 track 一条）是异步排队的，
        // 单次"空"可能只是那条后续还没跑——再等一拍重查，避免在窗口里误判收敛。
        var sawEmpty = false;
        while (true)
        {
            Task[] wave;
            lock (_gate)
            {
                wave = [.. pending];
            }

            if (wave.Length == 0)
            {
                if (sawEmpty) break;
                sawEmpty = true;
                // 不是 Yield：要真正给线程池一个时间窗，让 settle 触发的后续（可能又 track
                // 一条）落地；Yield 只重排当前续体，不保证别的续体已跑。
                await Task.Delay(1).ConfigureAwait(false);
                continue;
            }

            sawEmpty = false;
            await Task.WhenAll(wave.Select(SwallowAsync)).ConfigureAwait(false);

            lock (_gate)
            {
                foreach (var done in wave) pending.Remove(done);
            }
        }

        lock (_gate)
        {
            _draining = null; // 窗口关闭：此后 track 的链不再被本次 drain 等
        }
    }

    /// <summary>把一条链的失败吸收成"已结算"，让 drain 只用 all-settled 语义。</summary>
    private static async Task SwallowAsync(Task run)
    {
        try
        {
            await run.ConfigureAwait(false);
        }
        catch
        {
            // 结算记账；调用方的错误处理责任不在这里。
        }
    }
}
