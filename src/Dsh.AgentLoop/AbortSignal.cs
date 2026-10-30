namespace Dsh.AgentLoop;

/// <summary>
/// 一个可中止的取消源（上游 <c>AbortController</c> 在这一层被用到的那两格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么不能直接用 <see cref="CancellationTokenSource"/>。</b> 上游这一片的每一个失败分支
/// 都是"<c>throw signal.reason</c>"，而且判据钉的是**同一个实例**：
/// <c>rejects.toBe(reason)</c>。`CancellationToken` 上没有任何地方放这个原因——
/// <c>Register</c> 只告诉你"取消了"，不告诉你"为什么"。
/// 用 <see cref="OperationCanceledException"/> 硬凑的话，调用方拿到的永远是包装过的异常，
/// 而"取消原因就是那个 <c>Error</c>"这件事在日志里、在 `errorChain` 里、在
/// "谁先到谁赢"的那条判据里全都是可观测的。
/// </para>
/// <para>
/// <b>原因的类型是 <see cref="object"/>，不是 <see cref="Exception"/>。</b> 上游 `reason` 是
/// <c>any</c>：调用方可以 <c>abort('plain cancellation reason')</c>，
/// 而 `raceAbort` 会把它<b>包</b>成 <c>agent "…" creation aborted</c> 并把原值放进 `cause`。
/// 收窄成 <see cref="Exception"/> 会让"传了一个字符串"从"包一层"变成"编译不过"，
/// 而那条包一层的路径有判据（<c>scope-lifecycle.spec.ts</c> 的 `pre-aborted-value-s`）。
/// </para>
/// <para>
/// <b>第一次中止赢。</b> 上游 <c>AbortController.abort()</c> 之后再调不改变 <c>reason</c>；
/// 本仓用 <see cref="Interlocked.CompareExchange(ref object?, object?, object?)"/>
/// 让"先写原因、再取消令牌"成为一个不可分割的先后——读到"已取消"的人一定读得到原因，
/// 否则 <see cref="AbortSignal.Reason"/> 会在一个极窄的窗口里是 <see langword="null"/>，
/// 而那个窗口恰好被 `assertLive()` 撞上就是一条空引用的诊断。
/// </para>
/// <para>
/// <b>不实现 <see cref="IDisposable"/>。</b> 上游没有"销毁信号"这个概念，而这里的信号会在
/// 拆解之后继续被人挂监听器（<c>prepare</c> 的生命周期就是"先挂监听、后造资源"）。
/// 把 <see cref="CancellationTokenSource"/> 释放掉会让那次挂载抛
/// <see cref="ObjectDisposedException"/>——把一个合法的调用顺序变成崩溃。
/// 它内部没有非托管资源，交给 GC 与上游"交给运行时"是同一件事。
/// </para>
/// </remarks>
public sealed class AbortController
{
    private readonly CancellationTokenSource _source = new();
    private object? _reason;

    /// <summary>创建一个未中止的控制器。</summary>
    public AbortController() => Signal = new AbortSignal(this);

    /// <summary>这个控制器的只读视图。</summary>
    public AbortSignal Signal { get; }

    /// <summary>底层令牌；取消之后它一直是取消态。</summary>
    internal CancellationToken Token => _source.Token;

    /// <summary>中止原因；未中止时为 <see langword="null"/>。</summary>
    /// <remarks>
    /// 用 <see cref="Volatile.Read(ref object?)"/> 而不是普通读：写入方在
    /// <see cref="Abort"/> 里先写这一格再取消令牌，读的一侧可能来自另一个线程
    /// （测试与 <c>Task.WhenAny</c> 的续体都不保证同线程）。
    /// </remarks>
    internal object? Reason => Volatile.Read(ref _reason);

    /// <summary>中止这个信号；已经有原因时<b>什么都不做</b>。</summary>
    /// <param name="reason">中止原因；可以是任意值（上游 <c>abort(reason)</c>）。</param>
    /// <returns>这一次调用是否真的中止了它。</returns>
    /// <remarks>
    /// <b>先写原因、再取消。</b> 反过来的话，挂在令牌上的回调会在
    /// <see cref="AbortSignal.Reason"/> 还是 <see langword="null"/> 的时候跑起来，
    /// 而 `raceAbort` 的那个回调<b>就是</b>拿原因造异常的。
    /// </remarks>
    public bool Abort(object reason)
    {
        ArgumentNullException.ThrowIfNull(reason);

        if (Interlocked.CompareExchange(ref _reason, reason, null) is not null)
        {
            return false;
        }

        _source.Cancel();
        return true;
    }
}

/// <summary>一个取消源的只读视图（上游 <c>AbortSignal</c> 在本片被用到的那两格）。</summary>
/// <remarks>
/// <b>只有"是不是已经中止"与"为什么"，没有任何一处能主动中止。</b>
/// 上游把这两个类型分开正是为了这件事：拿到 <c>signal</c> 的人可以等待，
/// 但只有拿着 controller 的人能按下开关。
/// </remarks>
public sealed class AbortSignal
{
    private readonly AbortController _owner;

    internal AbortSignal(AbortController owner) => _owner = owner;

    /// <summary>底层令牌，挂在它上面的回调在同一个中止点跑。</summary>
    public CancellationToken Token => _owner.Token;

    /// <summary>是否已经中止。</summary>
    /// <remarks>
    /// <b>以令牌为准，不以"有没有原因"为准。</b> 两格写在两个字段里，
    /// 只有令牌的取消是带内存屏障的那一次写；反过来拿原因判会让
    /// "原因写好、令牌还没取消"的那一瞬间被读成已中止，而那一刻挂在令牌上的回调<b>还没跑</b>。
    /// </remarks>
    public bool IsAborted => _owner.Token.IsCancellationRequested;

    /// <summary>中止原因；未中止时为 <see langword="null"/>。</summary>
    public object? Reason => _owner.Reason;
}
