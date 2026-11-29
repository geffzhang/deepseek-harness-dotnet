namespace Dsh.Cordis;

using System.Collections.Immutable;

/// <summary>事件监听器。</summary>
/// <param name="args">分发时传入的参数。</param>
/// <returns>返回值；在 <see cref="DispatchMode.Serial"/> / <see cref="DispatchMode.Bail"/> 下参与短路判定。</returns>
/// <remarks>
/// <b>为什么是 <c>object?[]</c> 而不是泛型或强类型事件表。</b> 上游的事件系统是"名字 + 任意参数"，
/// 类型安全靠 TypeScript 的模块增强在编译期补上，运行时什么都不检查。C# 若改成强类型事件，
/// 就要在 <c>internal/*</c> 这组框架内部事件上开一堆口子，而它们恰恰是参数最不规整的一批。
/// 折中是：运行时保持松散，调用点用 <see cref="Context"/> 上的命名方法收窄。
/// </remarks>
public delegate object? EventCallback(object?[] args);

/// <summary>事件分发方式。</summary>
/// <remarks>
/// 五种方式不是"风格选择"，而是<b>语义各不相同</b>，选错会安安静静地错：
/// </remarks>
public enum DispatchMode
{
    /// <summary>同步调用，不等待，丢弃返回值。</summary>
    Emit,

    /// <summary>并发调用，等全部结束；有失败则聚合抛出。</summary>
    Parallel,

    /// <summary>顺序调用并逐个等待，遇到 <see cref="EventService.IsBailed"/> 为真的返回值即停。</summary>
    Serial,

    /// <summary>同步顺序调用，遇到 bail 值即停。</summary>
    Bail,

    /// <summary>环绕 <c>next</c> 组合：不调 <c>next()</c> 即否决后续与内建行为。</summary>
    Waterfall,
}

/// <summary>一条已注册的监听器。</summary>
/// <param name="Ctx">注册它的上下文。</param>
/// <param name="Callback">回调。</param>
/// <param name="Global">是否无视上下文过滤。</param>
internal sealed record EventHook(Context Ctx, EventCallback Callback, bool Global);

/// <summary>
/// 事件总线。
/// </summary>
/// <remarks>
/// <para>
/// <b>与上游的两处结构性差异，都是语言造成的，不是设计选择：</b>
/// </para>
/// <list type="number">
/// <item><description>
/// 上游用 <c>typeof args[0] === 'object'</c> 这个<b>启发式</b>来识别"分发上下文"参数。
/// C# 里同样的启发式会把任意对象参数误判成上下文，所以这里改成显式的
/// <see cref="Context"/> 参数（可为 <see langword="null"/>）。行为等价，形状不同，已登记差异。
/// </description></item>
/// <item><description>
/// 上游把监听器的 <c>this</c> 绑到分发上下文（<c>callback.bind(thisArg)</c>）。
/// C# 的委托没有 <c>this</c>，监听器自行闭包捕获需要的东西。等价性由"监听器只看参数"保证。
/// </description></item>
/// </list>
/// <para>
/// <b>非线程安全。</b> 与上游一致（Node 单线程）。C# 里会有真并发，所以调用方必须自己保证
/// 同一时刻只有一个线程在分发/注册；本类不做加锁，因为加锁会改变 <c>emit</c> 的同步语义
/// （监听器里重入 <c>emit</c> 会死锁），那个代价比"注意调用方"更大。
/// </para>
/// </remarks>
public sealed class EventService
{
    /// <summary>那个"某个 fiber 的配置要变了"的事件名。</summary>
    /// <remarks>
    /// 它有两种监听器：全局的（跨 fiber 的持久化 / 日志钩子）与本 fiber 私有的
    /// （只有该 fiber 更新时才跑，见 <see cref="On"/>）。名字写在这里是为了让这两条路径不会拼错。
    /// </remarks>
    internal const string UpdateEvent = "internal/update";

    private readonly Context _root;
    private readonly Dictionary<string, List<EventHook>> _hooks = new(StringComparer.Ordinal);

    /// <summary>
    /// 保护 <see cref="_hooks"/> 与每个钩子列表的锁。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 为什么必须加这把锁。</b> 注册（<c>On</c>／<c>Once</c>）与分发（<c>Emit</c>）
    /// 会从不同线程同时进来：前者往 <c>Dictionary</c> 里写新键、往列表里 <c>Add</c>／<c>Insert</c>，
    /// 后者正在遍历同一个列表。普通 <c>Dictionary</c> 与 <c>List</c> 都不是线程安全的，
    /// 症状是 <c>Collection was modified</c>／<c>IndexOutOfRangeException</c>／数组越界，
    /// 而且**只在压力下偶发**——本仓实测 400 轮 16 并发里有数十次。
    /// </para>
    /// <para>
    /// <b>⚠️ 锁的粒度是「整张表 ＋ 列表」，不是只锁字典。</b> 只把字典换成
    /// <c>ConcurrentDictionary</c> 不够：列表本身仍在被并发 <c>Add</c> 与遍历。
    /// 分发时取一份快照再在锁外调用回调，避免用户回调在持锁状态下重入注册。
    /// </para>
    /// </remarks>
    private readonly Lock _hooksLock = new();

    /// <summary>
    /// 当前正在分发的上下文栈（per-flow，**不是**全应用共享）。
    /// </summary>
    /// <remarks>
    /// `C388`：旧实现是实例字段 `List&lt;Context&gt;`，同一根 EventService 被多个会话共享，
    /// 两支瀑布并发时都会往同一张表里压栈／`RemoveAt(Count-1)`，于是监听器读到的 `Dispatching`
    /// 可能是别人的上下文，摘掉的也可能是别人的那一格。改成 `AsyncLocal`＋不可变栈后：
    /// 每个执行流只看见自己的栈；监听器里再触发一次分发会压内层，返回后由 `finally` 恢复外层。
    /// </remarks>
    private static readonly AsyncLocal<ImmutableStack<Context>?> s_dispatching = new();

    /// <summary>当前正在分发的上下文（上游监听器里的 `this`）。</summary>
    /// <remarks>
    /// <b>只在 <see cref="Waterfall"/> 期间有值。</b> 其它分发形态目前没有消费者，
    /// 所以没有对应实现——不是漏了，是"没有判据的那半边不写"。
    /// 栈而不是单值：监听器里可以再触发一次分发，单值会被内层覆盖、外层回来后就是错的。
    /// </remarks>
    internal Context? Dispatching =>
        s_dispatching.Value is { IsEmpty: false } stack ? stack.Peek() : null;

    internal EventService(Context root) => _root = root;

    /// <summary>
    /// 判断一个返回值是否构成"短路"。
    /// </summary>
    /// <param name="value">监听器返回值。</param>
    /// <returns>非 <see langword="null"/> 且非 <see langword="false"/> 时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// 口径必须逐字对上上游：<c>value !== null &amp;&amp; value !== false &amp;&amp; value !== undefined</c>。
    /// 特别地 <c>0</c> 和 <c>""</c> <b>算短路</b>——这是 JS 里最容易踩的一处，
    /// 用"真值"直觉去写会漏掉它们，而恰好返回 <c>0</c> 的处理器（比如"已处理 0 条"）就会静默地不再短路。
    /// </remarks>
    public static bool IsBailed(object? value) => value is not null && value is not false;

    /// <summary>注册一个随当前 fiber 卸载而移除的监听器。</summary>
    /// <param name="caller">注册方上下文（决定监听器归属哪个 fiber、带哪个作用域）。</param>
    /// <param name="name">事件名。</param>
    /// <param name="callback">回调。</param>
    /// <param name="prepend">是否插到同事件已有监听器之前。</param>
    /// <param name="global">是否无视上下文过滤。</param>
    /// <returns>移除监听器的句柄。</returns>
    /// <exception cref="CordisException">调用方 fiber 已失效。</exception>
    public IEffectHandle On(
        Context caller,
        string name,
        EventCallback callback,
        bool prepend = false,
        bool global = false)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(callback);

        caller.Fiber.AssertActive();

        // 内部事件可以让注册被"替换"（上游用它做 internal/update 的每 fiber 链）。
        if (Bail(caller, "internal/listener", name, callback, prepend) is IEffectHandle replacement)
        {
            return replacement;
        }

        // **非 global 的 internal/update 监听器挂在注册方 fiber 上，不进全局表。**
        // 上游同一件事是由上面那个 `internal/listener` 钩子做的，而它靠 traceable proxy
        // 把 `this.ctx` 重绑成调用方才拿到"注册方"；本仓没有 proxy，`On` 手里本来就有 caller，
        // 于是直接在这里落地。理由见 Fiber.HookList 的注释：更新钩子必须只对"那个 fiber"生效。
        if (!global && string.Equals(name, UpdateEvent, StringComparison.Ordinal))
        {
            var fiberHooks = caller.Fiber.HookList(name);
            return caller.Fiber.Effect(
                () =>
                {
                    if (prepend)
                    {
                        fiberHooks.Insert(0, callback);
                    }
                    else
                    {
                        fiberHooks.Add(callback);
                    }

                    return new Effect.Disposer(() =>
                    {
                        fiberHooks.Remove(callback);
                        return ValueTask.CompletedTask;
                    });
                },
                $"ctx.on({JsonText.Quote(name)})");
        }

        List<EventHook> hooks;
        lock (_hooksLock)
        {
            if (!_hooks.TryGetValue(name, out hooks!))
            {
                _hooks[name] = hooks = [];
            }
        }

        return Register(caller, $"ctx.on({JsonText.Quote(name)})", hooks, callback, prepend, global);
    }

    /// <summary>注册一个只触发一次的监听器。</summary>
    /// <param name="caller">注册方上下文。</param>
    /// <param name="name">事件名。</param>
    /// <param name="callback">回调。</param>
    /// <param name="prepend">是否插到已有监听器之前。</param>
    /// <param name="global">是否无视上下文过滤。</param>
    /// <returns>移除监听器的句柄。</returns>
    /// <remarks>
    /// 先摘再调：如果反过来，回调里抛异常就会留下一个永远不会再触发、也永远摘不掉的监听器——
    /// 那是最难查的一类泄漏，因为它不占内存却改变行为。
    /// </remarks>
    public IEffectHandle Once(
        Context caller,
        string name,
        EventCallback callback,
        bool prepend = false,
        bool global = false)
    {
        ArgumentNullException.ThrowIfNull(callback);

        IEffectHandle? handle = null;
        handle = On(
            caller,
            name,
            args =>
            {
                handle?.Dispose();
                return callback(args);
            },
            prepend,
            global);

        return handle;
    }

    /// <summary>
    /// 同步分发，但把每个监听器的失败<b>分别</b>交给 <paramref name="onError"/>，不让一个坏监听器拖停后面的。
    /// </summary>
    /// <param name="dispatchContext">分发上下文（用于过滤）；可为 <see langword="null"/>。</param>
    /// <param name="name">事件名。</param>
    /// <param name="onError">监听器失败的通知（同步抛出与异步拒绝都走这里）。</param>
    /// <param name="args">参数。</param>
    /// <remarks>
    /// <para>
    /// <b>为什么需要它。</b><see cref="Emit"/> 是"逐个调用"——第一个监听器抛错，后面的根本不会跑。
    /// 上游的 <c>emit</c> 用 <c>Array.map</c> 实现，同样会被一个同步抛出拖停后面的监听器。
    /// 所以像"provider 拓扑变了"这类<b>非否决</b>通知，上游绕开 <c>ctx.emit</c>、
    /// 直接取监听器数组自己逐个 try/catch（见 <c>dsh-llm</c> 的 <c>emitAdaptersUpdated</c>）。
    /// 本仓的 <c>dispatch</c> 是 private，于是把那条能力补成一个公开方法。
    /// </para>
    /// <para>
    /// <b>异步拒绝也要接住。</b>监听器可以返回 <see cref="Task"/>；不挂续延的话，
    /// 它的失败会变成"未观察的异常"——既没进日志，也不会让任何测试变红。
    /// 上游同样为这种情况单独挂了一个 <c>then(undefined, warn)</c>。
    /// </para>
    /// <para>
    /// 与 <see cref="EmitSwallowingErrors"/> 的差别是**故意的**：那个还额外兜住了
    /// "分发本身失败"（因为它服务于正在卸载的 fiber，不该反过来失败），
    /// 这里只隔离监听器。两处口径不同，所以没有合并成一个方法。
    /// </para>
    /// </remarks>
    public void EmitContained(Context? dispatchContext, string name, Action<Exception> onError, params object?[] args)
    {
        ArgumentNullException.ThrowIfNull(onError);

        foreach (var callback in Dispatch(DispatchMode.Emit, name, args, dispatchContext))
        {
            try
            {
                if (callback(args) is Task pending)
                {
                    // 只观察、不等待：这是一条通知，调用方不等它跑完。
                    _ = pending.ContinueWith(
                        task => onError(task.Exception?.InnerException ?? task.Exception!),
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
            }
            catch (Exception error)
            {
                onError(error);
            }
        }
    }

    /// <summary>解析一次分发的监听器快照，<b>不调用它们</b>。</summary>
    /// <param name="mode">分发模式；只用于 <c>internal/dispatch</c> 的诊断载荷。</param>
    /// <param name="name">事件名。</param>
    /// <param name="args">监听器参数。**调用方要另备一份给监听器**，原因见备注。</param>
    /// <param name="dispatchContext">分发上下文（用于过滤）；可为 <see langword="null"/>。</param>
    /// <returns>监听器快照，按注册序。</returns>
    /// <remarks>
    /// <para>
    /// 上游 cordis 的 <c>events.dispatch(type, args)</c> 就是这件东西：解析出回调数组、
    /// 不调用，然后由调用方自己决定什么时候、怎么调（上游 <c>dsh-session</c> 用它实现
    /// "快照先于提交、调用后于提交"）。
    /// </para>
    /// <para>
    /// <b><paramref name="args"/> 会被原样交给 <c>internal/dispatch</c>。</b> 那个事件是
    /// 观察者，能改它拿到的东西（上游 spec 有一条就专门测这个）。所以想"让监听器看见的参数
    /// 不被诊断观察者改掉"，解析与调用必须用**两个数组实例**——上游的做法是
    /// <c>[...carrier, name, ...callbackArgs]</c> 造一份新的给 dispatch，再用
    /// <c>callbackArgs</c> 本体调用。这里保留同一条纪律，但不替调用方代劳。
    /// </para>
    /// </remarks>
    public IReadOnlyList<EventCallback> Resolve(
        DispatchMode mode,
        string name,
        object?[] args,
        Context? dispatchContext) =>
        Dispatch(mode, name, args, dispatchContext);

    /// <summary>同步分发，不等待监听器返回的任务，也丢弃返回值。</summary>
    /// <param name="dispatchContext">分发上下文（用于过滤）；可为 <see langword="null"/>。</param>
    /// <param name="name">事件名。</param>
    /// <param name="args">参数。</param>
    public void Emit(Context? dispatchContext, string name, params object?[] args)
    {
        foreach (var callback in Dispatch(DispatchMode.Emit, name, args, dispatchContext))
        {
            callback(args);
        }
    }

    /// <summary>并发分发，等全部结束。</summary>
    /// <param name="dispatchContext">分发上下文；可为 <see langword="null"/>。</param>
    /// <param name="name">事件名。</param>
    /// <param name="args">参数。</param>
    /// <returns>全部分发完成。</returns>
    /// <exception cref="AggregateException">至少一个监听器失败；内含全部失败。</exception>
    public async Task ParallelAsync(Context? dispatchContext, string name, params object?[] args)
    {
        var callbacks = Dispatch(DispatchMode.Parallel, name, args, dispatchContext);
        var pending = new List<Task>(callbacks.Count);
        var errors = new List<Exception>();

        foreach (var callback in callbacks)
        {
            try
            {
                var returned = callback(args);
                if (returned is Task task)
                {
                    pending.Add(task);
                }
            }
            catch (Exception error)
            {
                // 同步抛出也算一个失败：上游的 Promise.allSettled 同样收得到（它先包成 rejected promise）。
                errors.Add(error);
            }
        }

        if (pending.Count > 0)
        {
            try
            {
                await Task.WhenAll(pending).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 逐个取回原因，避免把 AggregateException 套两层。
            }

            foreach (var task in pending)
            {
                if (task.IsFaulted)
                {
                    errors.AddRange(task.Exception!.InnerExceptions);
                }
            }
        }

        if (errors.Count > 0)
        {
            throw new AggregateException(errors);
        }
    }

    /// <summary>顺序分发并逐个等待，遇到 bail 值即停。</summary>
    /// <param name="dispatchContext">分发上下文；可为 <see langword="null"/>。</param>
    /// <param name="name">事件名。</param>
    /// <param name="args">参数。</param>
    /// <returns>第一个 bail 值；没有则为 <see langword="null"/>。</returns>
    public async Task<object?> SerialAsync(Context? dispatchContext, string name, params object?[] args)
    {
        foreach (var callback in Dispatch(DispatchMode.Serial, name, args, dispatchContext))
        {
            var result = await AwaitResultAsync(callback(args)).ConfigureAwait(false);
            if (IsBailed(result))
            {
                return result;
            }
        }

        return null;
    }

    /// <summary>同步顺序分发，遇到 bail 值即停。</summary>
    /// <param name="dispatchContext">分发上下文；可为 <see langword="null"/>。</param>
    /// <param name="name">事件名。</param>
    /// <param name="args">参数。</param>
    /// <returns>第一个 bail 值；没有则为 <see langword="null"/>。</returns>
    /// <remarks>
    /// 这里<b>不</b>等待返回值里的任务。上游的 <c>bail</c> 是同步的，若监听器返回 Promise，
    /// 那个 Promise 本身<b>就是</b> bail 值（非 null 即短路）。把这条"看起来像 bug"的语义照抄下来：
    /// 改成等待会让 <c>bail</c> 在与异步监听器同用时行为相反。
    /// </remarks>
    public object? Bail(Context? dispatchContext, string name, params object?[] args)
    {
        foreach (var callback in Dispatch(DispatchMode.Bail, name, args, dispatchContext))
        {
            var result = callback(args);
            if (IsBailed(result))
            {
                return result;
            }
        }

        return null;
    }

    /// <summary>以 <paramref name="next"/> 为最内层，环绕组合监听器。</summary>
    /// <param name="dispatchContext">分发上下文；可为 <see langword="null"/>。</param>
    /// <param name="name">事件名。</param>
    /// <param name="args">参数（不含 <c>next</c>，由本方法追加）。</param>
    /// <param name="next">最内层行为。</param>
    /// <returns>最外层监听器的返回值。</returns>
    /// <remarks>
    /// 每个监听器都在参数的<b>最后</b>收到同一个 <c>next</c> 委托；不调用它即否决剩余链与内建行为。
    /// 同一个监听器调用两次 <c>next()</c> 会推进两次——上游也是这样，没有幂等保护。
    /// </remarks>
    public object? Waterfall(Context? dispatchContext, string name, object?[] args, Func<object?> next)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(next);

        var callbacks = Dispatch(DispatchMode.Waterfall, name, args, dispatchContext);
        var cursor = 0;

        // 分发上下文压栈：上游把 `this` 绑成 fiber 交给监听器，本仓没有绑定这一层，
        // 于是把"现在是谁在分发"放成一份带栈的当前值（监听器里再触发一次分发也不会串）。
        // 需要它的监听器目前只有 Loader 的两条 internal/update 钩子——它们要问"是哪个 fiber 在更新"。
        var previousDispatching = s_dispatching.Value;
        if (dispatchContext is not null)
        {
            s_dispatching.Value = (previousDispatching ?? ImmutableStack<Context>.Empty)
                .Push(dispatchContext);
        }

        // **本 fiber 的私有钩子排在全局监听器之前。**
        // 上游是再注册一个 `{global: true, prepend: true}` 的监听器来做这段串联；
        // 本仓把它写进分发里，理由很实际：钩子挂在 fiber 上，串联必须"按本次分发的 fiber"取，
        // 而监听器是全局的、拿到的是分发上下文——多绕一层反而更容易写错。
        // 语义完全一样：钩子若不调用 next，全局监听器就不会跑（`Group` 正是这样做的）。
        var fiberHooks = string.Equals(name, UpdateEvent, StringComparison.Ordinal)
            ? dispatchContext?.Fiber.SnapshotHooks(name)
            : null;
        var hookCursor = 0;

        object? Next()
        {
            object? Invoke(EventCallback callback)
            {
                var forwarded = new object?[args.Length + 1];
                args.CopyTo(forwarded, 0);
                forwarded[^1] = (Func<object?>)Next;
                return callback(forwarded);
            }

            if (fiberHooks is not null && hookCursor < fiberHooks.Count)
            {
                return Invoke(fiberHooks[hookCursor++]);
            }

            return cursor < callbacks.Count ? Invoke(callbacks[cursor++]) : next();
        }

        try
        {
            return Next();
        }
        finally
        {
            if (dispatchContext is not null)
            {
                // 恢复的不是"弹一格"，而是进入本次分发**之前**的那一整栈——
                // 并发下没有别人能改到这一份 per-flow 值，嵌套下也能正确回到外层。
                s_dispatching.Value = previousDispatching;
            }
        }
    }

    /// <summary>
    /// 同步分发，并把每个监听器的失败各自吞掉记日志。
    /// </summary>
    /// <param name="name">事件名。</param>
    /// <param name="args">参数。</param>
    /// <remarks>
    /// 只给框架自己的"我在发生什么事"通知用（<c>internal/plugin</c>）。
    /// 这类通知的观察者是别人，它抛错不该让发布者（比如正在卸载的 fiber）跟着失败——
    /// 但也不能静默：错误必须落到日志里，否则"测试全绿"只是错误被吞掉。
    /// </remarks>
    internal void EmitSwallowingErrors(string name, params object?[] args)
    {
        List<EventCallback> callbacks;
        try
        {
            callbacks = Dispatch(DispatchMode.Emit, name, args, dispatchContext: null);
        }
        catch (Exception error)
        {
            _root.Logger.Error(error);
            return;
        }

        foreach (var callback in callbacks)
        {
            try
            {
                callback(args);
            }
            catch (Exception error)
            {
                _root.Logger.Error(error);
            }
        }
    }

    /// <summary>解析一次分发要调用的回调，并应用上下文过滤。</summary>
    private List<EventCallback> Dispatch(
        DispatchMode mode,
        string name,
        object?[] args,
        Context? dispatchContext)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        // 内部事件不再冒泡出 internal/dispatch，否则诊断事件会自己把自己递归起来。
        if (!name.StartsWith("internal/", StringComparison.Ordinal))
        {
            Emit(null, "internal/dispatch", mode, name, args, dispatchContext);
        }

        List<EventHook> hooks;
        lock (_hooksLock)
        {
            if (!_hooks.TryGetValue(name, out hooks!))
            {
                return [];
            }

            // 取快照：后面要在**锁外**调用用户回调，否则回调里再注册就会自死锁。
            hooks = [.. hooks];
        }

        var filter = dispatchContext?.EventFilter;
        var result = new List<EventCallback>(hooks.Count);
        foreach (var hook in hooks)
        {
            if (hook.Global || filter is null || filter(hook.Ctx))
            {
                result.Add(hook.Callback);
            }
        }

        return result;
    }

    private IEffectHandle Register(
        Context caller,
        string label,
        List<EventHook> hooks,
        EventCallback callback,
        bool prepend,
        bool global) =>
        caller.Fiber.Effect(
            () =>
            {
                var hook = new EventHook(caller, callback, global);
                lock (_hooksLock)
                {
                    if (prepend)
                    {
                        hooks.Insert(0, hook);
                    }
                    else
                    {
                        hooks.Add(hook);
                    }
                }

                return new Effect.Disposer(() =>
                {
                    Unregister(hooks, callback);
                    return ValueTask.CompletedTask;
                });
            },
            label);

    private void Unregister(List<EventHook> hooks, EventCallback callback)
    {
        lock (_hooksLock)
        {
            var index = hooks.FindIndex(hook => ReferenceEquals(hook.Callback, callback));
            if (index >= 0)
            {
                hooks.RemoveAt(index);
            }
        }
    }

    /// <summary>把"可能是任务"的返回值摊平成一个值。</summary>
    private static async ValueTask<object?> AwaitResultAsync(object? value) => value switch
    {
        Task<object?> generic => await generic.ConfigureAwait(false),
        Task task => await AwaitVoidAsync(task).ConfigureAwait(false),
        ValueTask<object?> genericValueTask => await genericValueTask.ConfigureAwait(false),
        _ => value,
    };

    private static async ValueTask<object?> AwaitVoidAsync(Task task)
    {
        await task.ConfigureAwait(false);
        return null;
    }
}
