namespace Dsh.Tools;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;

/// <summary>
/// 完整 PTC 调用的取消与结算，含嵌套工具（上游 <c>PtcCalls</c>，<c>ptc-calls.ts</c> 64 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它守的那条不变量：换策略之后的调用不与它取消掉的前驱重叠。</b> 一句"把 mode 改成只读"
/// 必须让**正在跑的**那些调用停下来，而且新调用要等到它们**连清理都做完**才被放行——否则两个
/// 不同策略的调用会在文件系统上重叠，而"重叠"在日志里看不出来，只在下一次写盘时才知道谁赢了。
/// </para>
/// <para>
/// <b>为什么"等前驱"是死循环而不是一次等待。</b> 等待期间可能又来一个被取消的调用（它的中止
/// 来自另一次模式切换）。上游写的就是 <c>for (;;)</c>：每次醒来重扫一遍，直到这一会话下**没有
/// 已取消但未结算**的调用为止。
/// </para>
/// <para>
/// <b>本仓的第二轮复查不可达，这是结论而不是"大概"。</b> 任何调用只有在"没有已取消未结算的前驱"
/// 时才被放进来，而一次 <c>sandbox/mode</c> 会把这一会话下**所有模式不同的**在飞调用一起取消；
/// 能被"同模式"留下的一批必然与改模式那次无关，于是"已取消集合"一旦非空就等于**整个**集合。
/// 换句话说等待期间不可能出现"新变成已取消、而快照里没有"的条目。那句循环留着是因为它写的是
/// 这条不变量本身（"扫到没有为止"），而不是某个可观测的中间状态；**别为它编一条判据**——
/// 上游的 M18 教训正是"判据名对、够不着"（§194）。真正有牙齿的是
/// <c>WaitsForEveryCanceledPredecessorNotJustTheFirst</c>：一次事件取消**两个**，继任者要等两个。
/// </para>
/// <para>
/// <b>模式是"准入那一刻"读的，不是"调用参数里带的"。</b> 先等前驱、再 <c>mode()</c>、再登记。
/// 把顺序反过来（先读模式再等）会让新调用带着**切换之前**的模式起跑，而那正是这条不变量要挡的。
/// </para>
/// </remarks>
public sealed class PtcCalls
{
    /// <summary>拆解时给在飞调用用的中止原因，也是迟到的调用者看到的那句话。</summary>
    internal const string DisposedMessage = "PTC tool registry disposed";

    /// <summary>模式切换时给在飞调用用的中止原因。</summary>
    internal const string ModeChangedMessage = "sandbox mode changed";

    private readonly Dictionary<SessionId, HashSet<Call>> _calls = [];
    private volatile bool _disposed;

    /// <summary>把两个监听器挂到 <paramref name="ctx"/> 的 fiber 上。</summary>
    /// <param name="ctx">注册上下文；监听器与拆解钩子活得和它的 fiber 一样久。</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>订阅是 <c>global: true</c> 的</b>（照上游）：这个注册表面向**所有**会话的
    /// <c>sandbox/mode</c>，而不只是"本注册表被创建时所在的那个作用域"。去掉它会让
    /// 别的会话改模式时这边的调用继续跑。
    /// </para>
    /// <para>
    /// <b>拆解钩子的顺序照抄上游：先置位、再中止、再等结算。</b> 置位在最前面是为了让"拆解开始
    /// 之后新来的调用"立刻被拒；中止在等待之前是为了让还在跑的调用**有机会**停；等结算才是
    /// "拆解完成"的定义——不等就会出现"注册表已经没了，可它放出去的调用还在写盘"。
    /// </para>
    /// </remarks>
    public PtcCalls(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        ctx.On(SessionStore.EventEvent, OnSessionEvent, global: true);
        ctx.Effect(() => new Effect.Disposer(UnloadAsync), "PTC calls");
    }

    /// <summary>在 <paramref name="sessionId"/> 下跑一次调用，必要时先等被取消的前驱结算。</summary>
    /// <typeparam name="T">调用结果。</typeparam>
    /// <param name="sessionId">发起调用的会话。</param>
    /// <param name="signal">调用方的取消信号。</param>
    /// <param name="mode">**准入那一刻**读当前模式的委托。</param>
    /// <param name="run">完整调用，含嵌套工具的清理。</param>
    /// <returns>调用的结果。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">注册表已经拆解。</exception>
    /// <remarks>
    /// <para>
    /// 交给 <paramref name="run"/> 的信号是**两路的合成**：调用方取消，或者策略变更/拆解。
    /// 上游写 <c>AbortSignal.any([signal, controller.signal])</c>；本仓的合成句柄要显式撤销
    /// （<see cref="AbortSignal.Any"/> 的注释里说明了为什么不能只返回信号）。
    /// </para>
    /// <para>
    /// <b>结算写在校验 <c>finally</c> 里，而不是"成功之后"。</b> 失败的调用也必须被释放——
    /// 否则它会永远留在 <see cref="_calls"/> 里，而"等前驱"那一步会等一个早就结束的调用：
    /// 症状是下一次调用**永远不返回**（上游那条 <c>releases failed calls</c> 判据判的就是这个）。
    /// </para>
    /// </remarks>
    public async Task<T> RunAsync<T>(
        SessionId sessionId,
        AbortSignal signal,
        Func<SandboxMode> mode,
        Func<AbortSignal, Task<T>> run)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(mode);
        ArgumentNullException.ThrowIfNull(run);

        while (true)
        {
            var pending = CanceledPredecessors(sessionId);
            if (pending.Count == 0)
            {
                break;
            }

            await Task.WhenAll(pending).ConfigureAwait(false);
        }

        signal.ThrowIfAborted();
        if (_disposed)
        {
            throw new InvalidOperationException(DisposedMessage);
        }

        var controller = new AbortController();
        var done = new TaskCompletionSource();
        var call = new Call(mode(), controller, done.Task);
        if (!_calls.TryGetValue(sessionId, out var calls))
        {
            _calls[sessionId] = calls = [];
        }

        calls.Add(call);
        using var linked = AbortSignal.Any(signal, controller.Signal);
        try
        {
            return await run(linked.Signal).ConfigureAwait(false);
        }
        finally
        {
            // 先摘条目、再放行等待者：反过来会让被放行的等待者读到"它还在"。
            calls.Remove(call);
            if (calls.Count == 0)
            {
                _calls.Remove(sessionId);
            }

            done.SetResult();
        }
    }

    /// <summary>这一会话下"已取消但尚未结算"的那些调用的结算任务。</summary>
    /// <param name="sessionId">会话。</param>
    /// <returns>结算任务的快照；没有则为空。</returns>
    private List<Task> CanceledPredecessors(SessionId sessionId)
    {
        var pending = new List<Task>();
        if (!_calls.TryGetValue(sessionId, out var calls))
        {
            return pending;
        }

        foreach (var call in calls)
        {
            if (call.Controller.Signal.IsAborted)
            {
                pending.Add(call.Done);
            }
        }

        return pending;
    }

    /// <summary>策略变更：把这一会话下**模式不同**的在飞调用全部中止。</summary>
    /// <param name="args">监听器参数：会话在前，事件在后。</param>
    /// <returns>永远 <see langword="null"/>（不是 waterfall）。</returns>
    /// <remarks>
    /// <b>先拍快照再中止。</b> 上游直接遍历那个 <c>Set</c>，因为 Node 是单线程、回调排在微任务里；
    /// 本仓的 <see cref="AbortController.Abort"/> **同步**跑挂在令牌上的回调，而被中止的那一侧
    /// 可能就在这些回调里把条目摘掉——边遍历边改会抛
    /// <c>InvalidOperationException: Collection was modified</c>。拍一份数组是这里唯一能保命
    /// 的写法，而且它不改变可观测行为（决策用的仍是"当时在册的那些"）。
    /// </remarks>
    private object? OnSessionEvent(object?[] args)
    {
        if (args.Length < 2 || args[0] is not Session session || args[1] is not SandboxModeEvent change)
        {
            return null;
        }

        if (!_calls.TryGetValue(session.Id, out var calls))
        {
            return null;
        }

        foreach (var call in calls.ToArray())
        {
            if (call.Mode != change.Mode)
            {
                call.Controller.Abort(new InvalidOperationException(ModeChangedMessage));
            }
        }

        return null;
    }

    /// <summary>拆解：拒绝新调用，中止所有在飞调用，等它们统统结算。</summary>
    /// <returns>所有在飞调用结算之后的完成。</returns>
    private async ValueTask UnloadAsync()
    {
        _disposed = true;

        var inFlight = _calls.Values.SelectMany(static set => set).ToArray();
        foreach (var call in inFlight)
        {
            call.Controller.Abort(new InvalidOperationException(DisposedMessage));
        }

        await Task.WhenAll(inFlight.Select(static call => call.Done)).ConfigureAwait(false);
    }

    /// <summary>一次在飞调用。</summary>
    /// <param name="Mode">准入那一刻的模式。</param>
    /// <param name="Controller">这一路的中止源。</param>
    /// <param name="Done">结算任务。</param>
    /// <remarks>
    /// <b>是 class，不是 record。</b> 它按**身份**进 <see cref="_calls"/> 的集合、也按身份被摘掉；
    /// 写成 record 会拿到值相等，两次同模式的调用就变成"相等"，<c>Remove</c> 会摘错那一个
    /// （§179 记过同族的坑：两个同方法的委托在 <c>Remove</c> 里被并成一份）。
    /// </remarks>
    private sealed class Call(SandboxMode mode, AbortController controller, Task done)
    {
        /// <summary>准入那一刻的模式。</summary>
        internal SandboxMode Mode { get; } = mode;

        /// <summary>这一路的中止源。</summary>
        internal AbortController Controller { get; } = controller;

        /// <summary>这次调用**连清理都做完**之后才完成的结算任务。</summary>
        internal Task Done { get; } = done;
    }
}
