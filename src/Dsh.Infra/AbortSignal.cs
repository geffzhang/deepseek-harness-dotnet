namespace Dsh.Infra;

/// <summary>
/// 一个可中止的取消源（上游 <c>AbortController</c> 在本仓被用到的那几格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么不能直接用 <see cref="CancellationTokenSource"/>。</b> 上游的失败分支几乎全是
/// "<c>throw signal.reason</c>"，而且判据钉的是**同一个实例**：<c>rejects.toBe(reason)</c>。
/// <see cref="CancellationToken"/> 上没有任何地方放这个原因——<c>Register</c> 只告诉你"取消了"，
/// 不告诉你"为什么"。用 <see cref="OperationCanceledException"/> 硬凑的话，调用方拿到的永远是
/// 包装过的异常，而"取消原因就是那个 <c>Error</c>"这件事在日志里、在 <c>errorChain</c> 里、
/// 在"谁先到谁赢"的那条判据里全都是可观测的。
/// </para>
/// <para>
/// <b>原因的类型是 <see cref="object"/>，不是 <see cref="Exception"/>。</b> 上游 <c>reason</c>
/// 是 <c>any</c>：调用方可以 <c>abort('plain cancellation reason')</c>，而 <c>raceAbort</c>
/// 会把它<b>包</b>成 <c>agent "…" creation aborted</c> 并把原值放进 <c>cause</c>。收窄成
/// <see cref="Exception"/> 会让"传了一个字符串"从"包一层"变成"编译不过"，而那条包一层的路径
/// 有判据（<c>scope-lifecycle.spec.ts</c> 的 <c>pre-aborted-value-s</c>）。
/// </para>
/// <para>
/// <b>第一次中止赢。</b> 上游 <c>AbortController.abort()</c> 之后再调不改变 <c>reason</c>；
/// 本仓用 <see cref="Interlocked.CompareExchange(ref object?, object?, object?)"/> 让"先写原因、
/// 再取消令牌"成为一个不可分割的先后——读到"已取消"的人一定读得到原因，否则
/// <see cref="AbortSignal.Reason"/> 会在一个极窄的窗口里是 <see langword="null"/>，而那个窗口
/// 恰好被 <c>assertLive()</c> 撞上就是一条空引用的诊断。
/// </para>
/// <para>
/// <b>不实现 <see cref="IDisposable"/>。</b> 上游没有"销毁信号"这个概念，而这里的信号会在拆解
/// 之后继续被人挂监听器（<c>prepare</c> 的生命周期就是"先挂监听、后造资源"）。把
/// <see cref="CancellationTokenSource"/> 释放掉会让那次挂载抛
/// <see cref="ObjectDisposedException"/>——把一个合法的调用顺序变成崩溃。它内部没有非托管资源，
/// 交给 GC 与上游"交给运行时"是同一件事。
/// </para>
/// <para>
/// <b>为什么住在 L1 而不是上游的 <c>packages/core/tools</c>。</b> §195 的 <c>PtcCalls</c> 落在
/// <c>Dsh.Tools</c>，而它需要同一份取消语义：一个 <c>SandboxMode</c> 变更要去中止"别人的调用"、
/// 并且要让被中止的那一侧读到<b>那条原因</b>。这份原语原先住在 <c>Dsh.AgentLoop</c>（同为 L5），
/// 于是只有两条路：造一条 L5→L5 的横向边，或者复制一份。两条都不能要——横向边在分层图里没有
/// 位置（"依赖方向永远向下"），复制则是最典型的"同一概念两种表示"。放到 L1 之后，
/// <c>Dsh.AgentLoop</c> 与 <c>Dsh.Tools</c> 各引一个**向下**的边，语义只有一份实现。
/// </para>
/// </remarks>
/// <seealso cref="AbortSignal"/>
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
    /// 而 <c>raceAbort</c> 的那个回调<b>就是</b>拿原因造异常的。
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

/// <summary>一个取消源的只读视图（上游 <c>AbortSignal</c> 在本仓被用到的那几格）。</summary>
/// <remarks>
/// <b>只有"是不是已经中止"与"为什么"，没有任何一处能主动中止。</b> 上游把这两个类型分开正是
/// 为了这件事：拿到 <c>signal</c> 的人可以等待，但只有拿着 controller 的人能按下开关。
/// </remarks>
public sealed class AbortSignal
{
    private readonly AbortController _owner;

    internal AbortSignal(AbortController owner) => _owner = owner;

    /// <summary>底层令牌，挂在它上面的回调在同一个中止点跑。</summary>
    public CancellationToken Token => _owner.Token;

    /// <summary>是否已经中止。</summary>
    /// <remarks>
    /// <b>以令牌为准，不以"有没有原因"为准。</b> 两格写在两个字段里，只有令牌的取消是带内存屏障
    /// 的那一次写；反过来拿原因判会让"原因写好、令牌还没取消"的那一瞬间被读成已中止，而那一刻
    /// 挂在令牌上的回调<b>还没跑</b>。
    /// </remarks>
    public bool IsAborted => _owner.Token.IsCancellationRequested;

    /// <summary>中止原因；未中止时为 <see langword="null"/>。</summary>
    public object? Reason => _owner.Reason;

    /// <summary>已经中止就抛出那条原因；没中止则什么都不做（上游 <c>signal.throwIfAborted()</c>）。</summary>
    /// <exception cref="InvalidOperationException">
    /// 中止原因不是 <see cref="Exception"/>——C# 只能抛 <see cref="Exception"/>，这是与上游的一处
    /// 真实差异（`C284`）。
    /// </exception>
    /// <remarks>
    /// <b>抛出去的是原因<b>本身</b>，不是包装。</b> 上游 <c>throwIfAborted()</c> 抛的就是
    /// <c>reason</c>，于是判据可以 <c>rejects.toThrow('caller canceled')</c>——它读的是那个
    /// <c>Error</c> 的 message。本仓照办：原因是 <see cref="Exception"/> 时原样抛，
    /// 调用方拿到的 <c>Message</c> 与上游逐字相同。非异常原因（上游允许
    /// <c>abort('just a string')</c>）在这里抛不出来，只能包装——那一格有判据钉住包装后的形状，
    /// 不去假装自己与上游一致。
    /// </remarks>
    public void ThrowIfAborted()
    {
        if (!IsAborted)
        {
            return;
        }

        var reason = Reason;
        throw reason as Exception
            ?? new InvalidOperationException(
                $"the abort reason is not an exception, so it cannot be rethrown as-is: {reason ?? "<none>"}");
    }

    /// <summary>把两个信号合成一个：任一中止则中止，原因取<b>先到</b>的那一个。</summary>
    /// <param name="first">第一个信号。</param>
    /// <param name="second">第二个信号。</param>
    /// <returns>合成信号的句柄；<b>用完必须 <see cref="IDisposable.Dispose"/></b>。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>为什么返回一个可释放的句柄，而不是只返回信号。</b> 上游的
    /// <c>AbortSignal.any([a, b])</c> 在规范里对源的引用是**弱**的（依赖者被回收，注册自动撤销），
    /// 所以"造一个合成信号然后丢掉"不涨价。.NET 的
    /// <see cref="CancellationToken.Register(Action)"/> 是**强**引用，源活得比合成信号久时
    /// 每次调用都会在源上留一个永不摘下的回调——一次会话里几千次工具调用就是几千个回调。
    /// 把撤销动作显式交回调用方（<c>using</c> 一句），是让"这次合成结束了"变成一个能被写下来的
    /// 时刻，而不是指望 GC。
    /// </para>
    /// <para>
    /// <b>已经中止的一侧立刻传过去，不再注册。</b> 这一句**不改变结果**——<c>Register</c> 在已经
    /// 取消的令牌上会**同步**回调，所以注册那条路也会立刻把合成信号中止（实测；这也意味着
    /// 这一段是删不红的，别为它编判据）。它省下的只是两个永远用不上的注册。
    /// </para>
    /// </remarks>
    public static AbortSignalLink Any(AbortSignal first, AbortSignal second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);

        var composite = new AbortController();
        if (first.IsAborted)
        {
            composite.Abort(first.Reason ?? new OperationCanceledException());
            return new AbortSignalLink(composite.Signal, default, default);
        }

        if (second.IsAborted)
        {
            composite.Abort(second.Reason ?? new OperationCanceledException());
            return new AbortSignalLink(composite.Signal, default, default);
        }

        return new AbortSignalLink(
            composite.Signal,
            first.Token.Register(() => composite.Abort(first.Reason ?? new OperationCanceledException())),
            second.Token.Register(() => composite.Abort(second.Reason ?? new OperationCanceledException())));
    }
}

/// <summary>合成信号 ＋ 它挂在两个源上的注册（上游没有这一格，见 <see cref="AbortSignal.Any"/>）。</summary>
/// <remarks>
/// <b>这是一个 <c>readonly struct</c> 而不是 class。</b> 它的全部内容就是"一个信号 ＋ 两次撤销"，
/// 没有身份可言；做成 class 会让调用方顺手把它塞进字段里长期持有——而长期持有恰好是它要解决的
/// 那个问题（注册永不摘下）。
/// </remarks>
public readonly struct AbortSignalLink : IDisposable
{
    private readonly CancellationTokenRegistration _first;
    private readonly CancellationTokenRegistration _second;

    internal AbortSignalLink(
        AbortSignal signal,
        CancellationTokenRegistration first,
        CancellationTokenRegistration second)
    {
        Signal = signal;
        _first = first;
        _second = second;
    }

    /// <summary>合成出来的信号。</summary>
    public AbortSignal Signal { get; }

    /// <summary>摘掉挂在两个源上的注册；重复调用没有副作用。</summary>
    public void Dispose()
    {
        _first.Dispose();
        _second.Dispose();
    }
}
