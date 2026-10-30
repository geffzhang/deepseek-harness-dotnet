namespace Dsh.AgentLoop;

using Dsh.Cordis;

/// <summary>
/// <c>agents</c> 服务：活代理表 ＋ 一条<b>进程内的因果归属链</b>。
/// </summary>
/// <remarks>
/// <para>
/// <b>本文件只有发起者作用域那一半（<c>B3.4f</c> 第一片）。</b>注册表本体（<c>enter</c> /
/// <c>announce</c> / <c>detach</c> / 工厂接缝）在上游同一个类里，但那 14 条判据一条都不需要
/// 发起者状态，而发起者这 12 条一条都不需要条目表——两半只共享一个"谁在跑"的查询。
/// 按 §179/§180 的切法先立判据，条目表随后补进同一个类。
/// </para>
/// <para>
/// <b>因果归属只是"同一个进程里谁发起的"，不是活性证明，也不是授权。</b>
/// 上游那段 remarks 把这句话写在类注释上，因为最容易犯的错是拿
/// <see cref="RequireInitiator"/> 的返回值当"这个代理还在"或"这个代理有权做这件事"用：
/// 边界的存活与代理的存活互不相干，授权必须走显式主体。
/// </para>
/// <para>
/// <b>与上游的结构性差异（<c>C255</c>）：没有 <c>AsyncLocalStorage.disable()</c>。</b>
/// 上游在排空完成后调 <c>disable()</c>，让<b>残留的 store 引用</c>在读取时抛错——注意它禁的是
/// "读"，不是"值"：已经流进旧续体的那份上下文还在，所以只能靠读路径不认它。
/// 本仓的 <see cref="AsyncLocal{T}"/> 没有"禁用"这个动作，于是把同一个可观测效果落在
/// <see cref="AssertInitiatorsReadable"/> 上：<b>状态一旦 <see cref="InitiatorScopeState.Disposed"/>，
/// 任何读都抛</b>，而残留值在不在无所谓。判据是同一条（上游
/// <c>invalidates retained references</c>），只是机制从"关掉存储"换成"读时看状态"。
/// </para>
/// <para>
/// <b>与上游的结构性差异（<c>C256</c>）：按类型而不是按品牌识别边界。</b>
/// 上游 <c>isPromise</c> 认任意 thenable（跨 realm 也认），本仓只认 <see cref="Task"/>；
/// 返回 <see cref="ValueTask"/> 或自定义 awaitable 的边界<b>不会被排空</b>。
/// 这是本仓自己的 API 一律返回 <see cref="Task"/> 带来的取舍，登记在差异账上而不是假装没这回事。
/// </para>
/// <para>
/// <b>非线程安全的部分只有"边界计数"以外的东西。</b>上游是单线程的 Node，本仓会有真并发：
/// 计数与排空闩用 <see cref="Interlocked"/>／<see cref="TaskCompletionSource"/>，
/// 状态迁移用 <see cref="Volatile"/> 读写。但<b>边界内的操作本身不被串行化</b>——
/// 上游也没有，两个边界本来就是要并行的（<c>isolates overlapping initiators</c>）。
/// </para>
/// </remarks>
public sealed class AgentRegistry
{
    /// <summary>服务名（<c>ctx.get('agents')</c>）。</summary>
    public const string ServiceName = "agents";

    /// <summary>没有边界时的拒绝文案（上游 <c>NO_INITIATOR_MESSAGE</c>）。</summary>
    public const string NoInitiatorMessage = "no initiating agent is active";

    /// <summary>作用域关闭／销毁后的拒绝文案（上游 <c>DISPOSED_INITIATOR_MESSAGE</c>）。</summary>
    /// <remarks>
    /// <b>关闭中与已销毁共用一句话，这是上游的原样。</b>从调用方看，"正在排空"与"已经销毁"
    /// 的处置是同一件（不许再开边界），而区分它们只会让调用方写出"排空中我再等一下"这种
    /// 必然超时的分支。
    /// </remarks>
    public const string DisposedInitiatorMessage = "agent initiator scope is disposed";

    /// <summary>作为 cordis 插件加载：造一个注册表并注册成 <c>agents</c> 服务。</summary>
    public static readonly Plugin Plugin =
        new(static (ctx, _) =>
        {
            _ = new AgentRegistry(ctx);
            return Effect.None.Instance;
        }, ServiceName);

    private readonly Context _ctx;

    /// <summary>当前的发起者。没有边界或边界显式清空时都是 <see langword="null"/>。</summary>
    /// <remarks>
    /// <b>"没值"与"显式清空"共用 <see langword="null"/>，这是刻意的。</b>上游用
    /// <c>store = undefined</c> 做清空，读出来也是 <c>undefined</c>——两条路对读的人
    /// 只能有一个结论（<c>currentInitiator() → undefined</c>），所以本仓不为它们造三态。
    /// 需要区分"有没有边界"的地方读的是 <see cref="_runs"/>。
    /// </remarks>
    private readonly AsyncLocal<IAgent?> _initiators = new();

    /// <summary>当前边界的链（自己 ＋ 祖先）。只给"把自己从排空里摘出去"用。</summary>
    private readonly AsyncLocal<InitiatorRun?> _runs = new();

    private readonly object _gate = new();

    private volatile InitiatorScopeState _state = InitiatorScopeState.Active;

    private int _activeRuns;

    private TaskCompletionSource? _drain;

    private Task? _disposal;

    /// <summary>构造并把服务注册到 <paramref name="ctx"/> 上。</summary>
    /// <param name="ctx">挂载上下文；作用域的生命周期跟着它的 fiber。</param>
    /// <remarks>
    /// <para>
    /// <b>两个清理条目各自负责一件不同的事，且必须都在。</b>上游写的是
    /// <c>ctx.effect(function*(){ yield () =&gt; disposeInitiators(); yield () =&gt; closeInitiators() })</c>：
    /// 一个负责"等排空完再销毁"，一个负责"卸载一开始就拒新边界"。
    /// 本仓的 <see cref="Effect.Disposers"/> 在卸载时<b>并发</b>跑组内条目
    /// （<c>Fiber.UnloadAsync</c> 的 <c>Task.WhenAll</c>），所以"先关后等"不靠顺序，
    /// 靠 <see cref="DisposeInitiatorsAsync"/> 自己第一句就 <see cref="CloseInitiators"/>。
    /// 上游那条 <c>yield</c> 顺序（组内逆序 ⇒ 先关后等）在本仓是<b>不保证</b>的，
    /// 于是这里把这条保证挪进了函数体——<b>顺序契约不能依赖一个不承诺顺序的调度器</b>。
    /// </para>
    /// <para>
    /// <b><c>internal/status</c> 那条监听不移植（<c>C257</c>）。</b>上游监听祖先 fiber 开始卸载
    /// 就提前关闭作用域。本仓的 <c>internal/status</c> 由状态变化的那个 fiber 自己的上下文分发、
    /// 向上冒泡，于是子上下文<b>听不到祖先</b>的迁移；而子 fiber 本来就随父一起卸载，
    /// 关闭仍会发生（只是由本 fiber 自己的清理条目发起）。没有可观测差异，登记在账上。
    /// </para>
    /// </remarks>
    public AgentRegistry(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
        ctx.Provide(ServiceName, this);
        ctx.Effect(
            () => new Effect.Disposers(
            [
                () => new ValueTask(DisposeInitiatorsAsync()),
                () =>
                {
                    CloseInitiators();
                    return ValueTask.CompletedTask;
                },
            ]),
            "agents.initiatorLifecycle()");
    }

    /// <summary>读发起这条异步链的代理；不在边界内或边界被显式清空时为 <see langword="null"/>。</summary>
    /// <returns>继承下来的代理，或 <see langword="null"/>。</returns>
    /// <exception cref="InvalidOperationException">本服务实例已销毁。</exception>
    /// <remarks>
    /// <b>可选形态用于日志、追踪、指标这类"没有代理也要能跑"的地方。</b>父代理创建子代理时，
    /// 子代理的 setup 里读到的仍是**父**（因果），而 setup 回调的参数才是子——两件事不一样，
    /// 别拿这一个顶那一个。
    /// </remarks>
    public IAgent? CurrentInitiator()
    {
        AssertInitiatorsReadable();
        return _initiators.Value;
    }

    /// <summary>读发起者，没有边界时抛。</summary>
    /// <returns>继承下来的代理。</returns>
    /// <exception cref="InvalidOperationException">没有活跃边界，或本服务实例已销毁。</exception>
    /// <remarks>
    /// <b>只给"契约上一定在驱动器之下"的私有助手用。</b>通用路径与直接调用路径用
    /// <see cref="CurrentInitiator"/> 或显式请求字段——一个部署自己的出站请求可以在契约里
    /// 禁止无代理调用，但它不该把这条禁令渗进共享代码。
    /// </remarks>
    public IAgent RequireInitiator() =>
        CurrentInitiator() ?? throw new InvalidOperationException(NoInitiatorMessage);

    /// <summary>以 <paramref name="agent"/> 为发起者跑一次操作；<b>原样</b>返回它给出的值。</summary>
    /// <param name="agent">要继承的发起者；在场既不是活性证明也不是授权。</param>
    /// <param name="operation">同步或异步操作。</param>
    /// <typeparam name="T">操作的返回类型。</typeparam>
    /// <returns><paramref name="operation"/> 返回的同一个值。</returns>
    /// <exception cref="InvalidOperationException">作用域已关闭或已销毁。</exception>
    /// <remarks>
    /// <para>
    /// <b>"原样返回"是契约，不是实现细节。</b>返回一个包装过的 <see cref="Task"/> 会让
    /// 调用方的取消、异常类型、以及"这是不是同一个任务"全部改变；上游那条
    /// <c>preserves exact synchronous and Promise return identities across await</c> 判的就是这个。
    /// </para>
    /// <para>
    /// <b>只做归属，不做校验。</b>队列或线缆的接收方必须在**校验过显式身份、解析到活的代理之后**
    /// 才建立这个边界；本方法两件都不做。
    /// </para>
    /// </remarks>
    public T WithInitiator<T>(IAgent agent, Func<T> operation)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return RunWithInitiator(agent, operation);
    }

    /// <summary>在一个<b>隐藏</b>继承发起者的边界里跑一次操作；同样原样返回值。</summary>
    /// <param name="operation">同步或异步操作。</param>
    /// <typeparam name="T">操作的返回类型。</typeparam>
    /// <returns><paramref name="operation"/> 返回的同一个值。</returns>
    /// <exception cref="InvalidOperationException">作用域已关闭或已销毁。</exception>
    /// <remarks>
    /// <b>用来造"共享的"东西：</b>懒初始化的定时器、队列泵、池维护、watcher、导出器——
    /// 它们不该继承"碰巧第一个初始化我的那个代理"。它只清归属，<b>不清显式字段</b>，
    /// 也不接管或排空被甩出去的资源。
    /// </remarks>
    public T WithoutInitiator<T>(Func<T> operation) => RunWithInitiator(null, operation);

    /// <summary>关闭作用域：之后不再接受新边界，但<b>读</b>仍然可用。</summary>
    private void CloseInitiators()
    {
        if (_state == InitiatorScopeState.Active)
        {
            _state = InitiatorScopeState.Closing;
        }
    }

    /// <summary>等返回出去的边界跑完，然后让残留引用失效。只跑一次。</summary>
    /// <returns>排空完成。</returns>
    private Task DisposeInitiatorsAsync()
    {
        lock (_gate)
        {
            return _disposal ??= DisposeInitiatorsCoreAsync();
        }
    }

    private async Task DisposeInitiatorsCoreAsync()
    {
        CloseInitiators();

        // 先把"正在把自己拆掉"那条链摘出去。少了这一句，一个返回 dispose() 的边界
        // 会等一个只有它自己能让开的光标 —— 自死锁。
        ReleaseReentrantInitiatorRuns();

        if (Volatile.Read(ref _activeRuns) != 0)
        {
            Task drain;
            lock (_gate)
            {
                _drain ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                drain = _drain.Task;
            }

            await drain.ConfigureAwait(false);
        }

        _state = InitiatorScopeState.Disposed;
    }

    /// <summary>建立一条被跟踪的边界。</summary>
    private T RunWithInitiator<T>(IAgent? agent, Func<T> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        if (_state != InitiatorScopeState.Active)
        {
            throw new InvalidOperationException(DisposedInitiatorMessage);
        }

        var run = new InitiatorRun { Parent = _runs.Value };
        Interlocked.Increment(ref _activeRuns);

        var previousRun = _runs.Value;
        var previousAgent = _initiators.Value;
        T result;
        try
        {
            _runs.Value = run;
            _initiators.Value = agent;
            result = operation();
        }
        catch
        {
            ReleaseInitiatorRun(run);
            throw;
        }
        finally
        {
            // **还原必须在同步段里做完。**留到任务完成再还原就晚了：那时调用方早已
            // 继续往下跑，而它读到的会是内层的发起者。上游 AsyncLocalStorage.run()
            // 的退出语义就是这个 finally，而续体靠"await 那一刻捕获的上下文"自己带着走。
            _runs.Value = previousRun;
            _initiators.Value = previousAgent;
        }

        if (result is Task task)
        {
            // **不 await、不包装。**只挂一个观察者：完成（成功或失败都算）就放掉这次边界。
            // ExecuteSynchronously 让"已经完成的任务"当场结算，与上游挂 then 的时机一致
            // （两者都在 RunWithInitiator 返回前后，都不改变返回值本身）。
            _ = task.ContinueWith(
                _ => ReleaseInitiatorRun(run),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        else
        {
            ReleaseInitiatorRun(run);
        }

        return result;
    }

    private void AssertInitiatorsReadable()
    {
        if (_state == InitiatorScopeState.Disposed)
        {
            throw new InvalidOperationException(DisposedInitiatorMessage);
        }
    }

    /// <summary>把"发起这次拆解"的那条边界链从它自己的排空里摘出去。</summary>
    private void ReleaseReentrantInitiatorRuns()
    {
        var run = _runs.Value;
        while (run is not null)
        {
            ReleaseInitiatorRun(run);
            run = run.Parent;
        }
    }

    private void ReleaseInitiatorRun(InitiatorRun run)
    {
        // 幂等：同一个 run 可能同时被"任务完成"与"重入摘除"两条路碰到。
        if (!run.Active)
        {
            return;
        }

        run.Active = false;
        if (Interlocked.Decrement(ref _activeRuns) != 0)
        {
            return;
        }

        TaskCompletionSource? drain;
        lock (_gate)
        {
            drain = _drain;
            _drain = null;
        }

        drain?.TrySetResult();
    }

    /// <summary>一次被跟踪的边界，加上它继承的嵌套链。</summary>
    /// <remarks>
    /// <b>链只用于重入摘除，不能拿去"恢复"。</b>恢复靠 <c>finally</c> 里的局部变量——
    /// 记录在 <see cref="InitiatorRun"/> 上的话，"排空时把链摘掉"会连调用方的
    /// 恢复目标一起摘掉。
    /// </remarks>
    private sealed class InitiatorRun
    {
        public bool Active { get; set; } = true;

        public InitiatorRun? Parent { get; init; }
    }

    /// <summary>发起者作用域的三个相位。</summary>
    private enum InitiatorScopeState
    {
        /// <summary>正常：接受新边界，读可。</summary>
        Active,

        /// <summary>正在排空：拒绝新边界，读仍可。</summary>
        Closing,

        /// <summary>已销毁：拒绝新边界，读也抛。</summary>
        Disposed,
    }
}
