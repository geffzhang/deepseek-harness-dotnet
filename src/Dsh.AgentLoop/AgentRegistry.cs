namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Scope;
using Dsh.Session;

/// <summary>
/// <c>agents</c> 服务：活代理表 ＋ 一条<b>进程内的因果归属链</b>。
/// </summary>
/// <remarks>
/// <para>
/// <b>判据分两片立（按"能不能先立住"，不按行数）。</b><c>B3.4f</c> 第一片只做发起者作用域那一半
/// （上游 <c>agent-initiator.spec.ts</c> 的 12 条），第二片补上条目表（<c>enter</c> /
/// <c>announce</c> / <c>detach</c> / 工厂接缝，上游 <c>agent.spec.ts</c> 的 14 条）。
/// 两半只共享一个"谁在跑"的查询：发起者那 12 条一条都不需要条目表，条目表这 14 条
/// 一条都不需要发起者状态。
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

    /// <summary>没有登记工厂时的拒绝文案（上游 <c>NO_FACTORY_MESSAGE</c>）。</summary>
    public const string NoFactoryMessage = "no agent factory registered (load an agent-loop plugin)";

    /// <summary>作为 cordis 插件加载：造一个注册表并注册成 <c>agents</c> 服务。</summary>
    public static readonly Plugin Plugin =
        new(static (ctx, _) =>
        {
            _ = new AgentRegistry(ctx);
            return Effect.None.Instance;
        }, ServiceName);

    private readonly Context _ctx;

    private readonly SubagentLifecycle _subagentLifecycle;

    /// <summary>活条目表，<b>键序就是登记顺序</b>（<see cref="List"/> 与 <see cref="Roots"/> 由此取序）。</summary>
    /// <remarks>
    /// <b>用有序字典不是为了好看。</b> 上游是 <c>Map</c>，而 <c>list()</c>／<c>roots()</c> 的返回顺序
    /// 是它们的契约（判据直接按数组比）。换成普通 <see cref="Dictionary{TKey,TValue}"/> 在
    /// 元素少时**恰好**也能按插入序枚举，于是"顺序错了"这件事在小夹具上测不出来——
    /// 那正是 §173 记过的那个坑（`List.Sort` 在 ≤16 条时恰好稳定）。
    /// </remarks>
    private readonly OrderedDictionary<SessionId, AgentEntry> _store = [];

    /// <summary>条目表的锁：**每一个读写 <see cref="_store"/> 的地方都要拿它**。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游没有这把锁，因为它是单线程的（<c>C360</c>）。</b> 上游注释里写着"查表与写入之间
    /// 没有 await，所以这条在这一层是原子的"——那句话在 JS 里成立，在 .NET 里只对
    /// <b>同一个线程</b>成立。而并发是真的会发生的：工厂拆解一次拆掉多个活代理
    /// （<c>FactoryOwnership.DisposeAsync</c> 用 <c>Task.WhenAll</c>，上游的
    /// <c>Promise.allSettled</c> 只在 await 点交错），于是两个线程会同时
    /// <c>_store.Remove</c> —— <see cref="OrderedDictionary{TKey, TValue}"/> 在这种情形下
    /// 抛的是 <see cref="IndexOutOfRangeException"/>，一条与真因毫无关系的诊断。
    /// </para>
    /// <para>
    /// <b>锁里只放字典操作。</b> 分发事件、调用监听器一律在锁外：它们是用户代码，
    /// 可能在锁里再进注册表（重入 <see cref="Enter"/> 是合法的）。
    /// </para>
    /// </remarks>
    private readonly Lock _storeGate = new();

    private AgentFactory? _factory;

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
        _subagentLifecycle = new SubagentLifecycle(this);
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
                () => new ValueTask(_subagentLifecycle.DisposeAsync()),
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

        // **不 await、不包装。**只挂一个观察者：完成（成功或失败都算）就放掉这次边界。
        // ExecuteSynchronously 让"已经完成的任务"当场结算，与上游挂 then 的时机一致
        // （两者都在 RunWithInitiator 返回前后，都不改变返回值本身）。
        //
        // ⚠️ **按「能不能被等」识别，不按「是不是 Task」识别**（C256）。
        // 上游 `isPromise` 认任意 thenable（连跨 realm 也认）；本仓用 `T` 承载，
        // 于是 `WithInitiator<ValueTask>`／`<ValueTask<int>>` 这两个公开泛型入口
        // 的返回值必须被同样跟踪——只认 `Task` 会让它们**当场被当成同步值放掉**，
        // 于是边界在真正的异步工作还没跑完时就被释放：调用方随后读
        // `CurrentInitiator()` 会拿到 `null`（或直接撞上 "scope is disposed"）。
        //
        // `ValueTask.AsTask()` 在这里安全：它把结果转成一个新 `Task` 用于观察，
        // **不改变原 `ValueTask` 的状态**，所以调用方拿到的仍是可 await 的那个值。
        //
        // ⚠️ `ValueTask<T>` 与 `ValueTask` 是**两个不同的类型**，装箱成 `object` 之后
        //    `is ValueTask` 匹配不上它——必须分开两支。（首版只写了非泛型那支，
        //    `ValueTask<int>` 当场被放掉，判据实测抓出来的。）
        //
        // 泛型那一支只能按 `typeof` 判：`ValueTask<T>` 的 `T` 静态未知，而
        // **`typeof` 在 AOT 下完全安全**（不需要反射元数据，也不需要 `MakeGenericMethod`）。
        // 判出来之后转成 `Task` 走同一条观察路径。
        Task? pending = result switch
        {
            Task task => task,
            ValueTask valueTask => valueTask.AsTask(),
            _ when IsGenericValueTask(result) => AsGenericValueTask(result!),
            _ => null,
        };

        if (pending is not null)
        {
            _ = pending.ContinueWith(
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

    /// <summary>这个装箱值是不是一个构造出来的 <c>ValueTask&lt;T&gt;</c>。</summary>
    /// <param name="value">候选值。</param>
    /// <returns>是泛型 <c>ValueTask</c> 就为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 只判 <c>typeof</c>，不做反射调用。</b> <c>typeof(T).IsGenericType</c> 与
    /// <c>GetGenericTypeDefinition()</c> 在 AOT 下都不需要额外元数据；但**不能**用
    /// <c>MakeGenericMethod</c> 去构造一个 <c>AsTask</c> 调用——那在裁剪后可能找不到目标。
    /// 所以真正的转换在下面那个方法里按**已知的几个实例化**做。
    /// </remarks>
    private static bool IsGenericValueTask(object? value) =>
        value is not null
        && value.GetType().IsGenericType
        && value.GetType().GetGenericTypeDefinition() == typeof(ValueTask<>);

    /// <summary>把 <c>ValueTask&lt;T&gt;</c> 转成可观察的 <see cref="Task"/>。</summary>
    /// <param name="value">已经由 <see cref="IsGenericValueTask"/> 判过的值。</param>
    /// <returns>一个代表它完成的 <see cref="Task"/>；认不出的泛型实参返回 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 这里是「按已知实例化分派」，不是通用反射。</b> 本仓的外部契约只用得着
    /// <c>ValueTask</c> 与 <c>ValueTask&lt;T&gt;</c>，而 <c>T</c> 是调用方的类型参数、
    /// 本方法看不到——所以只能枚举已知的几种装箱。**认不出的给
    /// <see langword="null"/>（照旧当场释放），不假装跟踪**；那与 <c>C256</c>
    /// 记的「自定义 awaitable 不跟踪」是同一条边界。
    /// </remarks>
    private static Task? AsGenericValueTask(object value) => value switch
    {
        ValueTask<int> typed => typed.AsTask(),
        ValueTask<long> typed => typed.AsTask(),
        ValueTask<bool> typed => typed.AsTask(),
        ValueTask<string> typed => typed.AsTask(),
        ValueTask<object?> typed => typed.AsTask(),
        _ => null,
    };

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

    // ── 注册表 ──────────────────────────────────────────────────────────────

    /// <summary>登记一个已经在跑的代理（来源 <see cref="SessionStartSource.Startup"/>）。</summary>
    /// <param name="agent">已经构造好的代理。</param>
    /// <param name="caller">调用方上下文：条目跟着它的 fiber 一起撤下；省略时用注册表自己的（<c>C261</c>）。</param>
    /// <returns>这次登记的 effect 句柄：等 <see cref="IEffectHandle.Settled"/> 拿到公告结果，销毁它撤下条目。</returns>
    /// <remarks>
    /// <para>
    /// <b>条目先立住、公告后走完。</b> 上游写的是 <c>ctx.effect(async function*(){ yield enter(…); await announce(…) })</c>：
    /// 生成器第一次 <c>yield</c> 时条目已经可见，而 effect 体要等公告结束才返回。
    /// 本仓的 <see cref="Effect.Deferred"/> 是同一个形状（"异步产出一个清理条目"），
    /// 但**失败时不回滚**——它连清理条目都还没产出来。所以回滚必须自己写在
    /// <see cref="RegisterCoreAsync"/> 里：公告抛了就 <c>detach()</c> 再原样重抛，
    /// 于是"部分交付的创建"被成对的 <c>agent/disposed</c> 配平（下游那条真缺口正是这里）。
    /// </para>
    /// <para>
    /// <b>effect 归<b>访问 <c>agents</c> 的那个上下文</b>的 fiber（<c>C261</c>）。</b>
    /// 上游 <c>this.ctx</c> 按访问上下文重绑，于是 <c>agent.ctx.agents.register(agent)</c> 的条目
    /// 跟着那个作用域卸载；本仓没有这层重绑，只能显式收 <paramref name="caller"/>。
    /// 取错这一格<b>不报错</b>：登记还在，只是从"跟着插件卸载"变成"跟着服务活着"——
    /// 症状是 HMR 之后一个本该消失的代理还留在表里（与 <c>C247</c> 同一族，默认值是它的代价）。
    /// </para>
    /// </remarks>
    public IEffectHandle Register(IAgent agent, Context? caller = null)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return (caller ?? _ctx).Effect(
            () => new Effect.Deferred(RegisterCoreAsync(agent)),
            "agents.register()");
    }

    private async Task<DisposableFn> RegisterCoreAsync(IAgent agent)
    {
        var detach = Enter(agent, owner: null);
        try
        {
            await AnnounceAsync(agent, SessionStartSource.Startup).ConfigureAwait(false);
        }
        catch
        {
            detach();
            throw;
        }

        return () =>
        {
            detach();
            return ValueTask.CompletedTask;
        };
    }

    /// <summary>把一个已经构造好的代理插进表里，<b>不公告</b>。</summary>
    /// <param name="agent">准备好的、还没公开的代理。</param>
    /// <param name="owner">显式给的运行时拥有者；<see langword="null"/> 表示顶层根代理。</param>
    /// <returns>幂等的撤下动作：删掉这一条并（若已公告）发 <c>agent/disposed</c>。</returns>
    /// <exception cref="InvalidOperationException">
    /// 代理 id 与会话 id 不一致，或这个 id 已经有活条目。
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>这是"有序生命周期"的原语，普通调用方用 <see cref="Register"/>。</b> 异步工厂先在不公开的
    /// 状态下把 setup 做完，再把这个撤下动作塞进它预先装好的复合收尾里，最后才
    /// <see cref="AnnounceAsync"/>——这样观察者永远看不到半个世界。
    /// </para>
    /// <para>
    /// <b>"id 已存在"是唯一的碰撞边界。</b> 上游把这句话写在注释里：并发的 create/resume
    /// 可以都准备到一半，但只有一个能发布。查表与写入之间没有 await，所以这条在这一层是原子的。
    /// </para>
    /// </remarks>
    public Action Enter(IAgent agent, IAgent? owner)
    {
        ArgumentNullException.ThrowIfNull(agent);

        var id = agent.Id;
        var sessionId = agent.Session.Id;
        if (!id.Equals(sessionId))
        {
            throw new InvalidOperationException(
                $"agent id \"{id}\" does not match session id \"{sessionId}\"");
        }

        var carrier = AgentEvents.Carrier(agent);
        var entry = new AgentEntry(id, agent, owner, carrier);
        bool observeChanges;

        // 查表与写入必须在同一把锁里：两个线程同时走到这里时，中间那一格就是"同 id 两条生命周期"。
        lock (_storeGate)
        {
            if (_store.ContainsKey(id))
            {
                throw new InvalidOperationException($"agent \"{id}\" is already registered");
            }

            _store[id] = entry;
            observeChanges = _subagentLifecycle.AgentEntered(agent, owner);
        }

        if (observeChanges)
        {
            entry.EventSubscriptions =
            [
                _ctx.Filtered(carrier.Admits).On(
                    AgentEventNames.Status,
                    _ => NotifyAgentChanged(agent)),
                _ctx.Filtered(carrier.Admits).On(
                    AgentInboxEvents.Inserted,
                    _ => NotifyAgentChanged(agent, inboxInserted: true)),
                _ctx.Filtered(carrier.Admits).On(
                    AgentInboxEvents.Discarded,
                    _ => NotifyAgentChanged(agent)),
                _ctx.Filtered(carrier.Admits).On(
                    AgentInboxEvents.Claimed,
                    _ => NotifyAgentChanged(agent)),
            ];
        }

        var entered = true;
        return () =>
        {
            if (!entered)
            {
                return;
            }

            entered = false;

            // **创建分发里的每一次回调都必须看见同一条活条目，而且销毁必须排在创建之后。**
            // 一个监听器可能拿着这个"高级撤下能力"，所以把顺序做成结构性的：
            // 可见性与成对的销毁都推迟到 announce 的串行分发收尾。
            if (entry.Announcing)
            {
                entry.DetachRequested = true;
                return;
            }

            DetachEntered(entry);
        };
    }

    /// <summary>公告一个先经 <see cref="Enter"/> 插进来的代理。</summary>
    /// <param name="agent">要公告的活代理。</param>
    /// <param name="source">会话起点。</param>
    /// <param name="signal">可选的工厂初始化取消信号，原样交给监听器。</param>
    /// <returns>串行创建监听器全部走完；任一监听器失败则抛出。</returns>
    /// <exception cref="InvalidOperationException">
    /// 这个代理不是本表里的**那一个**活条目，或它的创建公告已经开过（含监听器里的重入）。
    /// </exception>
    /// <remarks>
    /// <b>标记写在分发之前。</b> 这样监听器没法递归造出第二条生命周期边；
    /// 而"撤下"仍然能配平一条**只交付了一半**的边——因为 <c>announced</c> 已经为真。
    /// </remarks>
    public async Task AnnounceAsync(IAgent agent, SessionStartSource source, CancellationToken? signal = null)
    {
        ArgumentNullException.ThrowIfNull(agent);

        AgentEntry? entry;
        lock (_storeGate)
        {
            _ = _store.TryGetValue(agent.Id, out entry);
        }

        if (entry is null || !ReferenceEquals(entry.Agent, agent))
        {
            throw new InvalidOperationException($"agent \"{agent.Id}\" is not live in this registry");
        }

        if (entry.Announced || entry.Announcing)
        {
            throw new InvalidOperationException($"agent \"{entry.Id}\" was already announced");
        }

        entry.Announcing = true;
        entry.Announced = true;

        try
        {
            await _ctx
                .Filtered(entry.Carrier.Admits)
                .SerialAsync(
                    AgentEventNames.Created,
                    new AgentCreatedPayload
                    {
                        Agent = entry.Agent,
                        Source = source,
                        Signal = signal,
                    })
                .ConfigureAwait(false);
        }
        finally
        {
            entry.Announcing = false;
            if (entry.DetachRequested)
            {
                DetachEntered(entry);
            }
        }
    }

    /// <summary>查一个活代理。</summary>
    /// <param name="id">共用的代理／会话 id。</param>
    /// <returns>代理；没有活条目时为 <see langword="null"/>。</returns>
    public IAgent? Get(SessionId id)
    {
        lock (_storeGate)
        {
            return _store.TryGetValue(id, out var entry) ? entry.Agent : null;
        }
    }

    internal SubagentLifecycle.ExternalResident PublishExternal(SessionId childId, IAgent parent)
        => PublishExternal(childId, parent, cancel: null);

    internal SubagentLifecycle.ExternalResident PublishExternal(
        SessionId childId,
        IAgent parent,
        Action? cancel,
        SubagentLifecycle.Materialization? materialization = null)
    {
        ArgumentNullException.ThrowIfNull(parent);

        lock (_storeGate)
        {
            if (!_store.TryGetValue(parent.Id, out var parentEntry)
                || !ReferenceEquals(parentEntry.Agent, parent))
            {
                throw new InvalidOperationException("external subagent parent is no longer live");
            }

            if (_store.ContainsKey(childId))
            {
                throw new InvalidOperationException($"external subagent id \"{childId}\" is already in use");
            }

            return _subagentLifecycle.PublishExternal(childId, parent, cancel, materialization);
        }
    }

    /// <summary>
    /// Closes admission beneath the exact live parents, cancels their descendants, and waits for cleanup.
    /// The scope remains closed until each parent is detached from this registry.
    /// </summary>
    public Task DrainDescendantsAsync(IReadOnlyCollection<IAgent> parents)
    {
        ArgumentNullException.ThrowIfNull(parents);
        var roots = parents
            .Select(parent => parent ?? throw new ArgumentNullException(nameof(parents)))
            .ToArray();
        roots = new HashSet<IAgent>(roots, ReferenceEqualityComparer.Instance).ToArray();
        if (roots.Length == 0)
        {
            return Task.CompletedTask;
        }

        Func<Task> startDrain;
        lock (_storeGate)
        {
            foreach (var root in roots)
            {
                if (!_store.TryGetValue(root.Id, out var entry)
                    || !ReferenceEquals(entry.Agent, root))
                {
                    throw new InvalidOperationException("subagent drain parent is no longer live");
                }
            }

            var liveAgents = _store.Values.Select(static entry => entry.Agent).ToArray();
            startDrain = _subagentLifecycle.BeginDrainDescendants(roots, liveAgents);
        }

        return startDrain();
    }

    internal void InterruptExternal(SessionId childId, SubagentInterruptAuthority authority)
    {
        ArgumentNullException.ThrowIfNull(authority);

        Action? cancel;
        lock (_storeGate)
        {
            if (authority is SubagentInterruptAuthority.Ancestor ancestor
                && (!_store.TryGetValue(ancestor.Agent.Id, out var entry)
                    || !ReferenceEquals(entry.Agent, ancestor.Agent)))
            {
                throw new UnauthorizedAccessException("interrupt ancestor is no longer live");
            }

            cancel = _subagentLifecycle.TakeExternalInterruptCancellation(childId, authority);
        }

        cancel?.Invoke();
    }

    /// <summary>这个活代理是不是通过<b>那一个</b>父代理的作用域创建的。</summary>
    /// <param name="id">候选子代理的 id。</param>
    /// <param name="owner">期望的运行时创建者。</param>
    /// <returns>只有"那一条子条目仍然活着、且它的拥有者就是它"时为真。</returns>
    /// <remarks>
    /// <b>运行时所有权与持久化的会话谱系无关。</b> 一个恢复出来的分叉可能仍然是根；
    /// 而"无关的提供方复用了同一个 id"时，这条也仍然不含糊——因为比的是条目上记的那一个对象。
    /// </remarks>
    public bool IsOwnedBy(SessionId id, IAgent owner)
    {
        lock (_storeGate)
        {
            return _store.TryGetValue(id, out var entry) && ReferenceEquals(entry.Owner, owner);
        }
    }

    /// <summary>所有活代理，按登记顺序。</summary>
    /// <returns>新数组；改它不影响注册表。</returns>
    public IReadOnlyList<IAgent> List()
    {
        lock (_storeGate)
        {
            return [.. _store.Values.Select(static entry => entry.Agent)];
        }
    }

    /// <summary>所有顶层活代理，按登记顺序。</summary>
    /// <returns>新数组；改它不影响注册表。</returns>
    /// <remarks>
    /// <b>顶层是"没有运行时拥有者"，不是"没有持久化父会话"。</b> 两者在恢复出来的分叉上会分叉。
    /// </remarks>
    public IReadOnlyList<IAgent> Roots()
    {
        lock (_storeGate)
        {
            return [.. _store.Values.Where(static entry => entry.Owner is null).Select(static entry => entry.Agent)];
        }
    }

    /// <summary>登记一个工厂（驱动那一侧在构造时调，effect 作用域内）。</summary>
    /// <param name="factory">循环实现提供的工厂。</param>
    /// <param name="caller">调用方上下文：工厂槽跟着它的 fiber 一起清空；省略时用注册表自己的（<c>C261</c>）。</param>
    /// <returns>销毁句柄：销毁时清空工厂槽。</returns>
    /// <exception cref="InvalidOperationException">已经登记过工厂。</exception>
    /// <remarks>
    /// <para>
    /// <b>重复登记直接抛，不做"后到的赢"。</b> 两个循环插件同时活着时，后到的那个静默接管会让
    /// 前者的句柄指向别人的工厂——症状是"创建出来的代理归错了 owner"，而那不报错。
    /// </para>
    /// <para>
    /// <b>与上游的三处载体差。</b> ① 上游在这里把"已经是 traced proxy 的服务"折回原对象
    /// （<c>symbols.original</c>），本仓没有 traced proxy（<c>C260</c>）；② 上游返回的是**那个**
    /// effect 清理函数（生成器 effect 可以 <c>yield</c> 它来定序），本仓返回
    /// <see cref="IEffectHandle"/>——要定序就把它包成一个 <see cref="Effect.Disposer"/> 再返回给
    /// 外层 effect（<c>C259</c>，与 <c>C235</c> 同一族）；③ effect 归<b>访问上下文</b>的 fiber
    /// （<c>C261</c>），所以槽的寿命跟着那个插件——这正是上游 <c>HMR</c> 那条用例判的事。
    /// </para>
    /// </remarks>
    public IEffectHandle SetFactory(AgentFactory factory, Context? caller = null)
    {
        ArgumentNullException.ThrowIfNull(factory);

        return (caller ?? _ctx).Effect(
            () =>
            {
                if (_factory is not null)
                {
                    throw new InvalidOperationException("an agent factory is already registered");
                }

                _factory = factory;
                return new Effect.Disposer(() =>
                {
                    _factory = null;
                    return ValueTask.CompletedTask;
                });
            },
            "agents.setFactory()");
    }

    /// <summary>通过登记的工厂创建一个代理。</summary>
    /// <param name="ownerCtx">调用方的上下文；事务与活句柄都归它。</param>
    /// <param name="options">身份与可选的运行时父。</param>
    /// <returns>两次创建公告都完成之后的活句柄。</returns>
    /// <exception cref="InvalidOperationException">还没有登记工厂。</exception>
    /// <remarks>
    /// <b>为什么要显式收 <paramref name="ownerCtx"/>（<c>C247</c>）。</b> 上游在这里读 <c>this.ctx</c>，
    /// 而 cordis 的 <c>this.ctx</c> 会**按访问它的那个上下文重绑**——所以 `ctx.agents.create()` 里的
    /// <c>this.ctx</c> 是发起调用的那一层。本仓没有这层重绑，服务就是它自己的对象，
    /// 于是把调用方上下文改成显式参数：**归错 owner 在两边都是静默的**，只能靠判据钉住。
    /// </remarks>
    public async Task<AgentHandle> CreateAsync(Context ownerCtx, CreateAgentOptions options)
    {
        ArgumentNullException.ThrowIfNull(ownerCtx);
        ArgumentNullException.ThrowIfNull(options);

        // **"没有工厂"走被拒的任务，不是同步抛。** 上游 `async create()` 的形状就是这个：
        // 调用方在 `try { await … }` 里两边写法都能接住，但"不 await 就调用"的差别是实打实的
        // ——同步抛会从调用点冒出来，而被拒的任务只有等它的人才看得见。
        var factory = RequireFactory();
        using var materialization = _subagentLifecycle.BeginMaterialization(options.ParentAgent);
        return await factory.CreateAgentAsync(ownerCtx, options).ConfigureAwait(false);
    }

    /// <summary>通过登记的工厂在一个已持久化的会话上恢复代理。</summary>
    /// <param name="ownerCtx">调用方的上下文。</param>
    /// <param name="options">持久化身份与可选的运行时父。</param>
    /// <returns>两次创建公告都完成之后的活句柄。</returns>
    /// <exception cref="InvalidOperationException">还没有登记工厂。</exception>
    public async Task<AgentHandle> ResumeAsync(Context ownerCtx, ResumeAgentOptions options)
    {
        ArgumentNullException.ThrowIfNull(ownerCtx);
        ArgumentNullException.ThrowIfNull(options);

        var factory = RequireFactory();
        using var materialization = _subagentLifecycle.BeginMaterialization(options.ParentAgent);
        return await factory.ResumeAsync(ownerCtx, options).ConfigureAwait(false);
    }

    internal SubagentLifecycle SubagentLifecycle => _subagentLifecycle;

    // Identity replacement and BeginDrainDescendants both take _storeGate.
    internal SubagentLifecycle.InboxAdmission ReserveMessage(
        IAgent sender, IAgent target, SubagentActivation child, CancellationToken token)
    {
        var senderId = sender.Id;
        var targetId = target.Id;
        lock (_storeGate)
        {
            if (!ReferenceEquals(Get(senderId), sender))
                throw new SubagentError("message delivery requires the exact live sender agent", "UNAUTHORIZED");
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(Get(targetId), target))
            {
                if (ReferenceEquals(child.Parent, target))
                    throw new SubagentError("direct parent is not live; the message was not delivered", "PARENT_UNAVAILABLE");
                throw new SubagentError($"subagent \"{targetId}\" is closing", "ACTIVATION_CLOSING");
            }
            return _subagentLifecycle.BeginInboxAdmission(sender, target, child);
        }
    }

    private AgentFactory RequireFactory() =>
        _factory ?? throw new InvalidOperationException(NoFactoryMessage);

    /// <summary>摘掉一条确切的已登记条目，已公告的成对发销毁。</summary>
    private void DetachEntered(AgentEntry entry)
    {
        entry.DetachRequested = false;

        // **一张过期的撤下能力永远删不掉后来同 id 的那条生命周期。** 条目身份就是最终边界。
        // 判定与删除在同一把锁里：两个线程同时摘两条不同的条目时，中间那一格会让
        // OrderedDictionary 的桶索引就地错位（C360）。
        lock (_storeGate)
        {
            if (!_store.TryGetValue(entry.Id, out var current) || !ReferenceEquals(current, entry))
            {
                return;
            }

            _store.Remove(entry.Id);
        }

        foreach (var subscription in entry.EventSubscriptions)
        {
            subscription.Dispose();
        }

        _subagentLifecycle.AgentDetached(entry.Agent);

        // 在公告之前就回滚掉的插入从来没有被外部创建过，发销毁会造出一条不可能的边。
        // 标记在创建分发之前就写好了：如果后面的某个创建监听器抛错，早先的监听器
        // 可能已经看见过它，那就必须再看见销毁。
        if (!entry.Announced)
        {
            return;
        }

        EmitDisposed(entry);
    }

    private object? NotifyAgentChanged(IAgent agent, bool inboxInserted = false)
    {
        _subagentLifecycle.AgentChanged(agent, inboxInserted);
        return null;
    }

    /// <summary>通过条目那个稳定的载体发成对的销毁边。</summary>
    private void EmitDisposed(AgentEntry entry)
    {
        var payload = new AgentDisposedPayload { Agent = entry.Agent };
        foreach (var callback in _ctx
                     .Filtered(entry.Carrier.Admits)
                     .ResolveListeners(AgentEventNames.Disposed, payload))
        {
            try
            {
                if (callback([payload]) is Task task)
                {
                    _ = ObserveRejectionAsync(task, entry);
                }
            }
            catch (Exception error)
            {
                Warn(entry, "threw", error);
            }
        }
    }

    private async Task ObserveRejectionAsync(Task task, AgentEntry entry)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Warn(entry, "rejected", error);
        }
    }

    /// <summary>记一条"销毁监听器失败了"。</summary>
    /// <remarks>
    /// <b><c>threw</c> 与 <c>rejected</c> 分开写。</b> 上游这两句话就是分开的，
    /// 而它们的全部用处就在这个区分上：同步抛是监听器写错了，返回的任务失败是它自己的异步逻辑错了。
    /// 上游那句 <c>String(error)</c> 对 <c>Error</c> 给出 <c>Error: 消息</c>，
    /// 本仓照这个形状写（`C251` 定的口径）。
    /// </remarks>
    private void Warn(AgentEntry entry, string how, Exception error) =>
        _ctx.Logger.Log(
            LogLevel.Warning,
            $"agent \"{entry.Id}\": agent/disposed listener {how}: Error: {error.Message}");

    /// <summary>一个条目上的全部可变生命周期状态（上游 <c>AgentEntry</c>）。</summary>
    /// <remarks>
    /// <b>不可变的那几格是身份，可变的那几格是相位。</b> <see cref="Carrier"/> 只在
    /// <see cref="Enter"/> 里算一次：它是这个代理的**路由身份**，每次重建虽然等价，
    /// 但"条目换了载体"会让已经在监听器手里那份载体认不出新条目。
    /// </remarks>
    private sealed class AgentEntry(SessionId id, IAgent agent, IAgent? owner, ScopedCarrier carrier)
    {
        public SessionId Id { get; } = id;

        public IAgent Agent { get; } = agent;

        public IAgent? Owner { get; } = owner;

        public ScopedCarrier Carrier { get; } = carrier;

        public IEffectHandle[] EventSubscriptions { get; set; } = [];

        /// <summary>创建公告已经开始过（含"只交付了一半"）。</summary>
        public bool Announced { get; set; }

        /// <summary>创建分发正在跑：撤下要推迟到它收尾。</summary>
        public bool Announcing { get; set; }

        /// <summary>分发期间有人要求撤下。</summary>
        public bool DetachRequested { get; set; }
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
