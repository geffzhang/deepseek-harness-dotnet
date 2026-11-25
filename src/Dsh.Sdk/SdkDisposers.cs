using Dsh.Cordis;

namespace Dsh.Sdk;

/// <summary>
/// 上游 <c>packages/sdk/server/src/server.ts:32</c> 的 <c>this.disposers</c> 那个数组：
/// **本层自己挂上去、因而该由本层摘掉的东西**。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 它为什么是一个独立的集合，而不是"交给 fiber 就行"。</b> 本层挂的订阅确实归
/// <paramref name="ctx"/> 的 fiber 所有（上下文卸载时会一起摘掉），但上游
/// <c>performShutdown</c> 的注释写得很明确：*"Dispose server-owned agents, adapter, and
/// subscriptions to quiescence. <b>The surrounding context remains running.</b>"* ——
/// <c>shutdown()</c> 排空的是**服务器自己的**订阅，周围上下文照常活着。
/// 于是本仓不能拿 <c>ctx.Fiber.Dispose()</c> 顶替：那会把宿主一起拆了。
/// </para>
/// <para>
/// <b>⚠️ 它必须挂在上下文上，而不是做成某个对象的字段。</b> 上游那个数组是
/// <c>HarnessSdkJsonRpcServer</c> 的字段，因为上游有一个服务器对象；本仓没有那个对象
/// （<see cref="SdkServer.CreateHandlers"/> 是静态工厂，只交出 handler）。
/// 本仓表达"这一层的服务对象"的既有范式是 <c>Xxx.Attach(ctx)</c> ＋ <c>ctx.Get&lt;T&gt;()</c>
/// （<see cref="SdkWaitFailureTable"/> 已照此落地），这里沿用同一范式，
/// 于是"同一个上下文只有一份待排空集合"是**结构上**成立的，不靠调用方自觉。
/// </para>
/// <para>
/// <b>⚠️ 排空是倒序（后进先出）的。</b> 上游是
/// <c>while (this.disposers.length &gt; 0) { try { this.disposers.pop()?.() } catch ... }</c>
/// —— <c>pop</c> 从尾部取。后挂的订阅先摘，这个顺序对"后来的订阅可能依赖先前的登记"
/// 这类形状是必要的。
/// </para>
/// <para>
/// <b>⚠️ 逐条收集失败，一条失败不中断其余。</b> 上游在一个 <c>while</c> 里
/// 逐条 <c>try/catch</c>，把失败攒进 <c>failures</c>，最后按个数决定抛什么。
/// 若第一条失败就跳出，剩下的订阅会**永远留在总线上**——而 <c>shutdown</c> 已经返回了，
/// 没有任何后续路径能再摘掉它们。
/// </para>
/// <para>
/// <b>⚠️ 为什么用 <see cref="IEffectHandle.DisposeAsync"/> 而不是 <see cref="IEffectHandle.Dispose"/>。</b>
/// 本仓的同步 <c>Dispose()</c> 是"不阻塞、并把异步失败转进日志"的形态
/// （见 <c>EffectHandle.Dispose</c> 的注释：阻塞等待异步清理在真并发下会死锁）。
/// 用一个吞掉失败的入口去实现"收集失败"，会让上游的失败聚合那一支**永远不可达**——
/// 判据也就无从验证，那等于假造。上游那边 <c>disposer</c> 本身是同步函数，
/// 所以它的 <c>try/catch</c> 抓得到；本仓的句柄有异步半边，<c>await</c> 它才是等价物。
/// </para>
/// </remarks>
public sealed class SdkDisposers
{
    /// <summary>本集合在宿主上下文上的服务名。</summary>
    public const string ServiceName = "sdk.disposers";

    /// <summary>
    /// 读写都上锁：登记发生在<b>任意</b>挂载线程（判据与宿主都可能挂），
    /// 排空发生在 <c>shutdown</c> 的异步续体里。上游是单线程事件循环，没有这一层。
    /// </summary>
    private readonly Lock _gate = new();

    private readonly List<IEffectHandle> _handles = [];

    private SdkDisposers()
    {
    }

    /// <summary>
    /// 取（或建）这个上下文上的待排空集合。
    /// </summary>
    /// <param name="ctx">宿主上下文。</param>
    /// <returns>挂好的集合；同一个上下文重复调用返回**同一个**实例。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>⚠️ 幂等。</b> 与 <see cref="SdkWaitFailureTable.Attach"/> 同一条理由：上游那个数组
    /// 是对象字段，天然只有一份；本仓的挂载点（三个通知桥 ＋ 会话目录）可能被造不止一次。
    /// 每次 <c>Attach</c> 都新建一个集合，会让"我登记在 A、shutdown 从 B 排空"成为一种
    /// 能编译的状态——症状正是 <c>shutdown</c> 什么都没摘，而看起来一切正常。
    /// </remarks>
    public static SdkDisposers Attach(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        if (ctx.Get<SdkDisposers>(ServiceName, strict: false) is { } attached)
        {
            return attached;
        }

        var bag = new SdkDisposers();

        // ⚠️ 与失败表同一顺序：先登记服务、再让别人往里塞。
        //    反过来会出现"塞进了一个还查不到的集合"，而那个集合随后被第二次 Attach 覆盖。
        _ = ctx.Provide(ServiceName, bag);

        return bag;
    }

    /// <summary>把一份挂上去的句柄登记为"本层拥有、shutdown 时排空"。</summary>
    /// <param name="handle">刚挂上去的 effect 句柄。</param>
    /// <returns>原句柄，方便调用方仍按 <c>using</c> 或直接返回。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="handle"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>⚠️ 登记不等于"从此只能由这里拆"。</b> 返回原句柄就是为了让调用方保留提前卸载的能力
    /// （判据里的 <c>using var handle</c> 正是这么用的）。
    /// 重复销毁是安全的——<c>EffectHandle.DisposeAsync</c> 有重入保护，第二次返回同一个已完成任务。
    /// </remarks>
    public IEffectHandle Track(IEffectHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        lock (_gate)
        {
            _handles.Add(handle);
        }

        return handle;
    }

    /// <summary>当前登记着、还没被排空的句柄数量（诊断用）。</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _handles.Count;
            }
        }
    }

    /// <summary>
    /// 倒序排空全部登记项，逐条收集失败（上游那个 <c>while + pop + try/catch</c>）。
    /// </summary>
    /// <returns>按发生顺序收集到的失败；全部成功时为空列表。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 取走即清。</b> 上游是 <c>pop</c>，排空之后数组为空。这里先快照再清空，
    /// 于是「<c>shutdown</c> 之后再 <c>shutdown</c>」不会把同一批句柄拆第二遍
    /// （虽然重复拆是安全的，但不重复才是上游的形状）。
    /// </para>
    /// <para>
    /// <b>⚠️ 失败是按发生顺序累积的，不是按登记顺序。</b> 因为遍历是倒序的，
    /// 第一个出现在列表里的是**最后挂上**的那条。上游同样是按 <c>pop</c> 的顺序 push 进
    /// <c>failures</c>，所以这一点两者一致。
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<Exception>> DrainAsync()
    {
        IEffectHandle[] snapshot;
        lock (_gate)
        {
            snapshot = [.. _handles];
            _handles.Clear();
        }

        var failures = new List<Exception>();

        // 倒序：上游 `pop()` 取尾部。
        for (var index = snapshot.Length - 1; index >= 0; index--)
        {
            try
            {
                await snapshot[index].DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                // ⚠️ 不 rethrow、不 break：剩下的订阅若不被摘掉，shutdown 之后
                //    再没有任何路径能碰到它们。
                failures.Add(error);
            }
        }

        return failures;
    }
}
