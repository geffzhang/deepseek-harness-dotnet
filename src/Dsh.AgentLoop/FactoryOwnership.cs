namespace Dsh.AgentLoop;

using Dsh.Cordis;
using Dsh.Infra;

/// <summary>不能拥有、也不能服务一个新生命周期的 fiber 状态（上游 <c>INACTIVE_STATES</c>）。</summary>
/// <remarks>
/// <para>
/// <b>三个状态，不是一个 <c>!== ACTIVE</c>。</b> <see cref="FiberState.Pending"/> 与
/// <see cref="FiberState.Loading"/> 都<b>能</b>——启动期的创建请求正是在这两个状态下进来的。
/// 把它们一起排掉会让"配置里的代理在插件体里被创建"这条路整条消失，而那正是
/// <c>AgentLoop</c> 构造函数在做的事。
/// </para>
/// <para>
/// <b>这是一个集合，不是一串 <c>||</c>。</b> 上位法：加状态时漏一处就是"某一支继续往已拆的
/// fiber 上挂东西"。<c>AgentRegistry</c> 的同一份判据也读它，两处必须同源。
/// </para>
/// </remarks>
internal static class InactiveFiberStates
{
    private static readonly HashSet<FiberState> States =
    [
        FiberState.Unloading,
        FiberState.Disposed,
        FiberState.Failed,
    ];

    /// <summary>这个状态是否已经不能承载新生命周期。</summary>
    /// <param name="state">fiber 状态。</param>
    /// <returns>是则 <see langword="true"/>。</returns>
    public static bool Contains(FiberState state) => States.Contains(state);
}

/// <summary>
/// 工厂级的"所有权账"：活代理的拆除动作 ＋ 配置启动的异步工作（上游 <c>FactoryOwnership</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它存在的唯一理由是"拆解要有个尽头"。</b> 一个活代理的拆除动作可能在造它的那一刻就有了
/// （构造期间卸载要能回滚），而它<b>还没</b>出现在注册表里——所以"遍历注册表"拆不干净。
/// 账本收的是**动作**，不是代理；这也解释了为什么 <see cref="Track"/> 登记的是
/// <c>() =&gt; Promise&lt;void&gt;</c> 而不是一个句柄。
/// </para>
/// <para>
/// <b>三类工作分开收。</b> <see cref="Track"/>：活代理的拆除动作，拆解时<b>调用</b>它们；
/// <see cref="TrackStartup"/>：还没造出代理之前就开始了的配置启动工作，拆解时<b>等</b>它们；
/// <see cref="TrackWrapper"/>：公开的 create/resume 续体，同样只是"等"，但它的失败
/// <b>不算拆解失败</b>（上游 <c>job.then(() =&gt; undefined, () =&gt; undefined)</c> 把两条都吞了）——
/// 调用方早就拿到那个拒绝了，拆解再抛一次只会让同一个错误被处理两遍。
/// </para>
/// <para>
/// <b>拆除动作按登记顺序调用，失败按调用顺序收集。</b> 上游用 <c>Promise.allSettled</c>：
/// 并发的，收集顺序 = 数组顺序 = 登记顺序。本仓照抄这个顺序——它决定了
/// <see cref="AgentLoopAggregateException.InnerExceptions"/> 谁在前，而那是被断言的东西。
/// </para>
/// <para>
/// <b>取消的任务不算失败（与上游不同，见 <c>C262</c>）。</b> JS 里"被取消"也是一种拒绝，
/// 于是上游会把取消原因算进 <c>allSettled</c> 的失败里；C# 把
/// <see cref="Task.IsCanceled"/> 与 <see cref="Task.IsFaulted"/> 分开。本仓<b>只有后者算失败</b>：
/// 一次正常的卸载不该把"我把活儿停了"报成"我坏了"。
/// </para>
/// </remarks>
public sealed class FactoryOwnership
{
    private readonly Fiber _fiber;
    private readonly AbortController _teardown = new();
    private readonly TaskCompletionSource _inactive = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<Entry> _liveAgents = [];
    private readonly List<Task> _startupTasks = [];
    private readonly Lock _gate = new();
    private volatile bool _accepting = true;

    /// <summary>为一个 fiber 建账。</summary>
    /// <param name="fiber">工厂所在的 fiber；<see cref="IsActive"/> 读它的状态。</param>
    public FactoryOwnership(Fiber fiber)
    {
        ArgumentNullException.ThrowIfNull(fiber);
        _fiber = fiber;
    }

    /// <summary>拆解开始时会带着 <c>agent loop is not active</c> 中止的信号。</summary>
    /// <remarks>
    /// <b>这个信号的一个读者是"正在造的代理"。</b> 它们在等 setup、等持久化打开，
    /// 而拆解不会等它们——所以它们必须能在自己的等待里看见"工厂没了"，
    /// 而不是等到拆解结束才发现自己被落下了。
    /// </remarks>
    public AbortSignal Signal => _teardown.Signal;

    /// <summary>这个工厂现在还接受新工作吗。</summary>
    /// <returns>已开始拆解、或 fiber 已进入非活跃状态时为 <see langword="false"/>。</returns>
    public bool IsActive() => _accepting && !InactiveFiberStates.Contains(_fiber.State);

    /// <summary>把一个活代理的拆除动作记进账里。</summary>
    /// <param name="dispose">拆除动作；拆解时被调用。</param>
    /// <returns>撤销这次登记的动作（已经拆过的再撤销是空操作）。</returns>
    /// <remarks>
    /// <b>按条目身份删除，不按委托相等删除。</b> C# 里两个 <see cref="Func{TResult}"/>
    /// 只要目标与方法相同就<b>相等</b>，而 JS 的 <c>Set</c> 比的是函数对象本身——
    /// 用 <see cref="List{T}.Remove"/> 直接删委托会让"同一个方法登记了两次"变成一次，
    /// 于是第二次撤销把第一次也摘掉了，那一份就再没人拆。这里给每次登记造一个
    /// 只属于它的条目，删除按引用。
    /// </remarks>
    public Action Track(Func<Task> dispose)
    {
        ArgumentNullException.ThrowIfNull(dispose);

        var entry = new Entry(dispose);
        lock (_gate)
        {
            _liveAgents.Add(entry);
        }

        return () =>
        {
            lock (_gate)
            {
                _liveAgents.Remove(entry);
            }
        };
    }

    /// <summary>记一份在代理存在之前就开始了的启动工作。</summary>
    /// <param name="job">工作；拆解时等它结算。</param>
    /// <remarks>
    /// <b>它一结算就出账。</b> 上游 <c>void job.then(forget, forget)</c>：成功与失败都忘掉，
    /// 因为"已经结束了的工作"不该在拆解时被再等一次——那个等待会立刻完成，
    /// 但它的失败会被算成拆解失败，而那件事早就有人处理过了。
    /// <para>
    /// ⚠️ <b>出账的时机比上游早一拍。</b> 上游的 <c>.then</c> 总是微任务，所以"登记一个
    /// 已经失败的任务、同步调 <see cref="DisposeAsync"/> 时它还不在账上"这条在本仓是反的
    /// （<see cref="TaskContinuationOptions.ExecuteSynchronously"/> 会就地跑掉）。
    /// 真实调用点上登记的都是**刚开始**的启动工作，分叉不可达——但别据此写判据。
    /// </para>
    /// </remarks>
    public void TrackStartup(Task job)
    {
        ArgumentNullException.ThrowIfNull(job);

        lock (_gate)
        {
            _startupTasks.Add(job);
        }

        _ = job.ContinueWith(
            static (_, state) =>
            {
                var (owner, target) = ((FactoryOwnership, Task))state!;
                owner.Forget(target);
            },
            (this, job),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>记一份公开 create/resume 的续体：拆解等它结算，但它的失败不算拆解失败。</summary>
    /// <param name="job">续体。</param>
    public void TrackWrapper(Task job)
    {
        ArgumentNullException.ThrowIfNull(job);

        // 上游 `job.then(() => undefined, () => undefined)`：造出来的是一份**永不失败**的等待。
        TrackStartup(job.ContinueWith(
            static settled => _ = settled,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default));
    }

    /// <summary>等一份工作结算，或者拆解一开始就停止等待。</summary>
    /// <param name="job">要等的工作。</param>
    /// <returns>工作结算、或拆解开始时完成。</returns>
    /// <remarks>
    /// <b>落败的那一半不 await，但它的失败照样要抛。</b> <see cref="Task.WhenAny(Task[])"/>
    /// 自己不会抛，所以"赢了"之后必须 await 赢家；否则一个失败的工作会被读成"等完了"，
    /// 而调用方接着往一个已经坏掉的后端上写。
    /// </remarks>
    public async Task WaitWhileActive(Task job)
    {
        ArgumentNullException.ThrowIfNull(job);

        await (await Task.WhenAny(job, _inactive.Task).ConfigureAwait(false)).ConfigureAwait(false);
    }

    /// <summary>开始拆解：中止信号、放走等待者、调用所有拆除动作并等所有启动工作。</summary>
    /// <returns>拆完。</returns>
    /// <exception cref="AgentLoopAggregateException">两条以上失败。</exception>
    /// <remarks>
    /// <para>
    /// <b>三件事全部发生在第一个 await 之前。</b> 翻 <see cref="_accepting"/>（此后
    /// <see cref="IsActive"/> 立刻为假）、中止信号（让正在等的人醒过来）、放走
    /// <see cref="WaitWhileActive"/> 的等待者。<b>它们必须都在“开始等”之前发生</b>，
    /// 否则一个还在 <c>await</c> 里的调用方会看到“工厂已经不活跃、但信号还没中止”这种半截状态——
    /// 而那正是拆解过程中唯一能让某个等待永远不醒的组合。
    /// （三者的**相对**顺序在本仓不可观测：它们全是同步的，任何读者看到的都是三者都做完之后的样子。）
    /// </para>
    /// </remarks>
    public async Task DisposeAsync()
    {
        Entry[] live;
        Task[] startup;
        lock (_gate)
        {
            _accepting = false;
            live = [.. _liveAgents];
            startup = [.. _startupTasks];
        }

        _teardown.Abort(new InvalidOperationException("agent loop is not active"));
        _inactive.TrySetResult();

        var pending = new List<Task>(live.Length + startup.Length);
        foreach (var entry in live)
        {
            // 同步抛出去的拆除动作会**直接从这里冒出去**，后面的条目不再被调用——
            // 上游 `[...liveAgents].map(dispose => dispose())` 是同一件事：
            // map 在构造 allSettled 的数组时就会炸。不要在这里加 try/catch 兜它。
            pending.Add(entry.Dispose());
        }

        pending.AddRange(startup);

        // 自己把 WhenAll 的异常吃掉：失败的**逐条**在下面收，聚合成一句还是抛单条由
        // CollectedFailures 决定。`await` 一个 WhenAll 只会给出第一条，用它就丢了顺序与条数。
        try
        {
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 有意为之：见上。
        }

        var failures = new List<Exception>();
        foreach (var task in pending)
        {
            if (task.IsFaulted && task.Exception is { } aggregate)
            {
                failures.Add(aggregate.InnerExceptions.Count == 1 ? aggregate.InnerExceptions[0] : aggregate);
            }
        }

        CollectedFailures.Throw(failures, "agent loop disposal failed");
    }

    private void Forget(Task job)
    {
        lock (_gate)
        {
            _startupTasks.Remove(job);
        }
    }

    /// <summary>一次登记；条目本身就是身份，<see cref="Track"/> 的撤销按它删。</summary>
    private sealed class Entry(Func<Task> dispose)
    {
        public Task Dispose() => dispose();
    }
}
