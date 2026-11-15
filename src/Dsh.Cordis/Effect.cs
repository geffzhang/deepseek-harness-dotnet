namespace Dsh.Cordis;

/// <summary>一个清理动作。</summary>
/// <returns>清理完成。</returns>
/// <remarks>
/// 用 <see cref="ValueTask"/> 而不是 <see cref="Task"/>：绝大多数清理是同步的（摘监听器、删字典项），
/// 为它们每次分配一个已完成的 <see cref="Task"/> 是纯浪费。这在 B3 的"每次工具调用都挂一个 effect"量级下会显形。
/// </remarks>
public delegate ValueTask DisposableFn();

/// <summary>
/// 一次 effect 执行产生的清理条目，六种形态。
/// </summary>
/// <remarks>
/// <para>
/// 上游接受六种形态：返回清理函数、什么都不返回、返回清理函数的 Promise、
/// 返回若干清理函数的迭代器、返回若干清理函数的异步迭代器、以及非法值。
/// 这里用六个 case 显式建模——<b>非法值不是 case，而是构造不出来</b>：
/// C# 的类型系统已经挡掉了"返回了一个数字"，所以 <c>TypeError('Invalid effect')</c> 那条路径不存在。
/// 这不是漏了，是语言差异带来的必然简化。
/// </para>
/// <para>
/// <b>为什么保留"多个清理条目"这一形态。</b> 真实插件经常在一个 effect 里注册一串东西
/// （若干监听器 + 一个定时器），逐个 <c>Effect</c> 包一层会让"它们属于同一次执行"这件事消失，
/// 而清理顺序正是按这个分组来的：<b>组内逆序、组与组之间并发</b>。
/// </para>
/// </remarks>
public abstract record Effect
{
    /// <summary>不产生任何清理条目。对应上游返回 <c>undefined</c>/<c>null</c>。</summary>
    public sealed record None : Effect
    {
        /// <summary>共享实例。</summary>
        public static None Instance { get; } = new();
    }

    /// <summary>一个清理条目。</summary>
    /// <param name="Fn">清理动作。</param>
    public sealed record Disposer(DisposableFn Fn) : Effect;

    /// <summary>若干清理条目，按产出顺序。</summary>
    /// <param name="Items">清理动作序列。</param>
    public sealed record Disposers(IEnumerable<DisposableFn> Items) : Effect;

    /// <summary>异步产出单个清理条目。</summary>
    /// <param name="Task">产出清理条目的任务。</param>
    public sealed record Deferred(Task<DisposableFn> Task) : Effect;

    /// <summary>异步产出若干清理条目。</summary>
    /// <param name="Items">清理动作的异步序列。</param>
    public sealed record DeferredMany(IAsyncEnumerable<DisposableFn> Items) : Effect;

    /// <summary>
    /// 把一个已经挂在 fiber 上的子 effect 收为本次 effect 的**子项**。
    /// </summary>
    /// <param name="Handle">子 effect 的句柄（通常是 <c>ctx.plugin()</c>）。</param>
    /// <remarks>
    /// 上游 <c>runner.collect(dispose)</c> 在清理条目带着 <c>symbols.effect</c> 时，
    /// 把它的 meta 推进 <c>meta.children</c> 并 <c>this._disposables.delete(dispose)</c>：
    /// 子 effect 从此归 owner effect 所有，不再出现在 fiber 顶层。
    /// 本仓用显式形态表达同一件事，避免让 <see cref="DisposableFn"/> 偷偷携带元数据。
    /// </remarks>
    public sealed record Child(IEffectHandle Handle) : Effect;
}

/// <summary>
/// 效果树的一个诊断节点（上游 <c>EffectMeta</c>）。
/// </summary>
/// <param name="Label">effect 的标签。</param>
/// <remarks>
/// <b><see cref="Children"/> 是活列表，不是快照。</b>
/// 上游 <c>getEffects()</c> 每次返回新的顶层数组，但每个 <c>meta</c> 是同一个对象，
/// 它的 <c>children</c> 在被 collect 时原地增长。把它改成冻结数组会让
/// 「注册子 effect 之后树有没有长出来」这一格永远绿。
/// </remarks>
public sealed record EffectMeta(string Label)
{
    /// <summary>本 effect 收下的子 effect 元数据，按收下顺序。</summary>
    public List<EffectMeta> Children { get; } = [];
}

/// <summary>effect 的句柄：可以提前单独销毁它，也可以交给 fiber 在卸载时统一销毁。</summary>
public interface IEffectHandle : IAsyncDisposable, IDisposable
{
    /// <summary>effect 的标签，出现在诊断里（如 <c>ctx.on("x")</c>）。</summary>
    string Label { get; }

    /// <summary>本 effect 在效果树里的活节点（含子项）。</summary>
    EffectMeta Meta { get; }

    /// <summary>本 effect 是否已经进入销毁。</summary>
    /// <remarks>
    /// 上游 <c>finalizeDisposal</c> 用 <c>removeWrapper()</c> 把句柄从
    /// <c>_disposables</c> 删掉；本仓的 <c>_disposables</c> 还承担
    /// 「销毁状态诊断」这一层（既有判据读 <c>_disposing</c>），所以保留条目，
    /// 由 <see cref="Fiber.GetEffects"/> 按这个标志过滤。
    /// <b>可观察后果相同：getEffects() 只返回活着的 effect。</b>
    /// </remarks>
    bool IsDisposed { get; }

    /// <summary>
    /// 异步 setup 的完成信号；同步 effect 恒为已完成。
    /// </summary>
    /// <remarks>
    /// 销毁时必须先等它完成，否则可能出现"清理跑在注册之前"——
    /// 清理一个还不存在的东西，然后注册留下的痕迹再也没人清。
    /// </remarks>
    Task Settled { get; }
}
