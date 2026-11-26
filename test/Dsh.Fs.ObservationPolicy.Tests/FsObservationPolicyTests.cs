namespace Dsh.Fs.ObservationPolicy.Tests;

using Dsh.Cordis;

/// <summary>
/// 观测策略的判据（上游 <c>packages/fs/fs-observation-policy/tests/policy.spec.ts</c> 的 23 条
/// <c>it</c>，外加一条本仓特有的并发判据）。
/// </summary>
/// <remarks>
/// <para>
/// <b>除 <c>T2287</c> 外全部经 <c>ctx.Waterfall</c>／<c>ctx.Emit</c> 执行，不碰
/// <c>ObservedStateGate</c>。</b>
/// 上游也是这么做的（那个类在包里是私有的）：这一片验的是"事件接上之后行为对不对"，
/// 不是"那个类的某个方法返回什么"。夹具里唯一的东西是三个形状：目标、owner actor、观测。
/// 唯一例外是并发那条——理由写在它自己的注释里（Cordis 的分发栈不并发，混着判会把责任指错层）。
/// </para>
/// <para>
/// <b>⚠️ 一处观察面下移：上游的 <c>rejects</c> 在本仓是 <c>Throws</c>。</b>
/// 上游 <c>editIntent</c> 返回被拒的 Promise（监听器里 <c>Promise.resolve().then(...)</c>
/// 把同步 throw 折成 rejection）；本仓的 <see cref="Context.Waterfall"/> 是**同步**的，
/// 于是拒绝在调用点就是一次同步抛出。两者的可观察面一致（调用方同一个 <c>try</c> 接住），
/// 差别只在"什么时候变成异常"。理由写进 `FsObservationPolicy` 的类注释。
/// </para>
/// <para>
/// <b>⚠️ 一处结算面：测试自带 <see cref="SettleWriteIntent"/>。</b> 生产侧的消费者是
/// <c>tool-fs</c>（后续片），它用 <c>AgentEvents.SettleAsync</c> 结算；这里用同款六行，
/// 因为把一个只用得到一格的 <c>Dsh.AgentLoop</c> 拉进这个纯事件插件的测试工程不值得。
/// 差异只在"谁来 await"，被测的那一侧（监听器返回什么）是同一件事。
/// </para>
/// </remarks>
public sealed class FsObservationPolicyTests
{
    // ── 夹具 ─────────────────────────────────────────────────────────────────

    /// <summary>造一个目标（键与展示路径同串，与上游夹具一致）。</summary>
    private static FsTarget Target(string path) => new(FsTargetKey.Of(path), path);

    /// <summary>一个带会话身份的 actor（上游 <c>ownerExec</c>）。</summary>
    private sealed class OwnerActor(object session) : IFsObservationActor
    {
        public object? AgentSession { get; } = session;
    }

    /// <summary>一个实现了接口但报不出会话的 actor（上游 <c>{ agent: {} }</c> 那一格）。</summary>
    private sealed class SessionlessActor : IFsObservationActor
    {
        public object? AgentSession => null;
    }

    /// <summary>一条在场观测。</summary>
    private static FsObservation Present(string version) => new FsObservation.Present(FsVersion.Of(version));

    /// <summary>确认缺席。</summary>
    private static FsObservation Absent => FsObservation.Absent.Instance;

    /// <summary>装载策略插件。</summary>
    private static async Task<Context> LoadAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(FsObservationPolicy.Plugin).AwaitAsync();
        return ctx;
    }

    /// <summary>分发一次写意图瀑布（最内层是"没有决定"）。</summary>
    private static object? DispatchWriteIntent(Context ctx, FsTarget target, object? actor) =>
        ctx.Waterfall(
            FsEvents.WriteIntent,
            [target, actor],
            static () => Task.FromResult<object?>(null));

    /// <summary>分发一次编辑意图瀑布（最内层是"没有守卫"）。</summary>
    private static object? DispatchEditIntent(Context ctx, FsTarget target, object? actor) =>
        ctx.Waterfall(
            FsEvents.EditIntent,
            [target, actor],
            static () => Task.FromResult<object?>(null));

    /// <summary>把瀑布的返回值结算成写意图（生产侧对应 <c>AgentEvents.SettleAsync</c>）。</summary>
    private static async Task<FsWriteIntent?> SettleWriteIntent(object? value) => value switch
    {
        FsWriteIntent intent => intent,
        Task<object?> task => (FsWriteIntent?)(await task.ConfigureAwait(false)),
        null => null,
        _ => throw new InvalidOperationException(
            $"unexpected write-intent payload {value.GetType().Name}"),
    };

    /// <summary>把瀑布的返回值结算成编辑守卫。</summary>
    private static async Task<FsVersionGuard?> SettleEditIntent(object? value) => value switch
    {
        FsVersionGuard guard => guard,
        Task<object?> task => (FsVersionGuard?)(await task.ConfigureAwait(false)),
        null => null,
        _ => throw new InvalidOperationException(
            $"unexpected edit-intent payload {value.GetType().Name}"),
    };

    /// <summary>发一条观测。</summary>
    private static void Observe(Context ctx, FsTarget target, FsObservation observation, object? actor) =>
        ctx.Emit(FsEvents.Observed, target, observation, actor);

    // ── 注册与装载 ───────────────────────────────────────────────────────────

    [Fact]
    public async Task T2264RegistersNoServiceAndNeedsNone()
    {
        var ctx = await LoadAsync();

        // ⚠️ 上游那句是 `(ctx as … ).fsPolicy` 为 undefined —— 一个"在 TS 里可以随手查任意属性"
        //    才写得出来的断言。本仓的可观察等价物是**它没有变成 fs 服务**，
        //    而且**没有 fs 服务也照样工作**（下面这半句才是真正有牙的那半）：
        Assert.Null(ctx.Get<FileSystem>(FileSystem.ServiceName, strict: false));
        Assert.Equal(
            FsWriteIntent.CreateIfAbsent.Instance,
            await SettleWriteIntent(DispatchWriteIntent(ctx, Target("a.txt"), new OwnerActor(new object()))));
    }

    [Fact]
    public async Task T2265MountsWithNoInjectAndTheListenerIsLiveImmediately()
    {
        // 上游：一个空上下文里立刻装载，监听器已经生效。
        var ctx = new Context();
        await ctx.Plugin(FsObservationPolicy.Plugin).AwaitAsync();

        Assert.Equal(
            FsWriteIntent.CreateIfAbsent.Instance,
            await SettleWriteIntent(DispatchWriteIntent(ctx, Target("a.txt"), actor: null)));
    }

    // ── 写意图 ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task T2266AnUnobservedTargetDecidesCreateIfAbsent()
    {
        var ctx = await LoadAsync();

        Assert.Equal(
            FsWriteIntent.CreateIfAbsent.Instance,
            await SettleWriteIntent(DispatchWriteIntent(ctx, Target("a.txt"), new OwnerActor(new object()))));
    }

    [Fact]
    public async Task T2267ANoOwnerActorDecidesCreateIfAbsent()
    {
        var ctx = await LoadAsync();

        // 没有 actor，与"actor 是个不认识接口的普通对象"——两种都派生不出 owner。
        Assert.Equal(
            FsWriteIntent.CreateIfAbsent.Instance,
            await SettleWriteIntent(DispatchWriteIntent(ctx, Target("a.txt"), actor: null)));
        Assert.Equal(
            FsWriteIntent.CreateIfAbsent.Instance,
            await SettleWriteIntent(DispatchWriteIntent(ctx, Target("a.txt"), new object())));
    }

    [Fact]
    public async Task T2268AnActorWithNoSessionHasNoOwner()
    {
        // 上游中间那一档可选链：agent 在场、session 缺席 ⇒ owner 缺席 ⇒ 写只能是盲创建。
        var ctx = await LoadAsync();

        Assert.Equal(
            FsWriteIntent.CreateIfAbsent.Instance,
            await SettleWriteIntent(DispatchWriteIntent(ctx, Target("a.txt"), new SessionlessActor())));
    }

    [Fact]
    public async Task T2269AnObservedTargetDecidesReplaceIfVersion()
    {
        var ctx = await LoadAsync();
        var exec = new OwnerActor(new object());

        Observe(ctx, Target("a.txt"), Present("v7"), exec);

        var intent = await SettleWriteIntent(DispatchWriteIntent(ctx, Target("a.txt"), exec));
        Assert.Equal(new FsWriteIntent.ReplaceIfVersion(FsVersion.Of("v7")), intent);
    }

    [Fact]
    public async Task T2270ATargetObservedAbsentDecidesCreateIfAbsent()
    {
        var ctx = await LoadAsync();
        var exec = new OwnerActor(new object());

        Observe(ctx, Target("a.txt"), Absent, exec);

        Assert.Equal(
            FsWriteIntent.CreateIfAbsent.Instance,
            await SettleWriteIntent(DispatchWriteIntent(ctx, Target("a.txt"), exec)));
    }

    // ── 编辑意图 ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task T2271RejectsAnUnreadEditWithFsNotObserved()
    {
        var ctx = await LoadAsync();

        var error = Assert.Throws<FsError>(
            () => DispatchEditIntent(ctx, Target("a.txt"), new OwnerActor(new object())));

        Assert.Equal("FS_NOT_OBSERVED", error.Code);
        Assert.Equal("edit requires reading \"a.txt\" first", error.Message);
    }

    [Fact]
    public async Task T2272RejectsAnEditWithNoOwner()
    {
        var ctx = await LoadAsync();

        var error = Assert.Throws<FsError>(() => DispatchEditIntent(ctx, Target("a.txt"), actor: null));

        Assert.Equal("FS_NOT_OBSERVED", error.Code);
    }

    [Fact]
    public async Task T2273RejectsAnEditWhoseActorHasNoSession()
    {
        var ctx = await LoadAsync();

        var error = Assert.Throws<FsError>(
            () => DispatchEditIntent(ctx, Target("a.txt"), new SessionlessActor()));

        Assert.Equal("FS_NOT_OBSERVED", error.Code);
    }

    [Fact]
    public async Task T2274ReturnsTheObservedVersionAsTheCasBasis()
    {
        var ctx = await LoadAsync();
        var exec = new OwnerActor(new object());

        Observe(ctx, Target("a.txt"), Present("v3"), exec);

        var guard = await SettleEditIntent(DispatchEditIntent(ctx, Target("a.txt"), exec));
        Assert.Equal(new FsVersionGuard(FsVersion.Of("v3")), guard);
    }

    [Fact]
    public async Task T2275RejectsEditingATargetObservedAbsentWithFsNotFound()
    {
        var ctx = await LoadAsync();
        var exec = new OwnerActor(new object());

        Observe(ctx, Target("a.txt"), Absent, exec);

        var error = Assert.Throws<FsError>(() => DispatchEditIntent(ctx, Target("a.txt"), exec));

        // ⚠️ 与"从没读过"用**不同的码**：一个让人去读、一个让人去建。
        Assert.Equal("FS_NOT_FOUND", error.Code);
        Assert.Equal("cannot edit \"a.txt\": not found", error.Message);
    }

    // ── 先验观测记录 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task T2276AReadObservationAuthorizesAnInPlaceWriteAtThatVersion()
    {
        var ctx = await LoadAsync();
        var exec = new OwnerActor(new object());

        Observe(ctx, Target("a.txt"), Present("v0"), exec); // 一次读

        var intent = await SettleWriteIntent(DispatchWriteIntent(ctx, Target("a.txt"), exec));
        Assert.Equal(new FsWriteIntent.ReplaceIfVersion(FsVersion.Of("v0")), intent);
    }

    [Fact]
    public async Task T2277AWriteObservationRefreshesTheBasisSoTheNextEditNeedsNoReread()
    {
        var ctx = await LoadAsync();
        var exec = new OwnerActor(new object());

        // 一次创建记下 v1；紧跟的编辑按 v1 守卫，**中间没有读**。
        Observe(ctx, Target("a.txt"), Present("v1"), exec);
        Assert.Equal(
            new FsVersionGuard(FsVersion.Of("v1")),
            await SettleEditIntent(DispatchEditIntent(ctx, Target("a.txt"), exec)));

        // 那次编辑记下 v2；下一次编辑按 v2 守卫。
        Observe(ctx, Target("a.txt"), Present("v2"), exec);
        Assert.Equal(
            new FsVersionGuard(FsVersion.Of("v2")),
            await SettleEditIntent(DispatchEditIntent(ctx, Target("a.txt"), exec)));
    }

    [Fact]
    public async Task T2278ANoOwnerObservationRecordsNothing()
    {
        var ctx = await LoadAsync();

        Observe(ctx, Target("a.txt"), Present("v0"), actor: null);

        // 对任何 owner 来说仍然是"没观测过"。
        Assert.Throws<FsError>(
            () => DispatchEditIntent(ctx, Target("a.txt"), new OwnerActor(new object())));
    }

    [Fact]
    public async Task T2279SupportsPresentAbsentPresentTransitionsForOneOwner()
    {
        var ctx = await LoadAsync();
        var exec = new OwnerActor(new object());
        var a = Target("a.txt");

        Observe(ctx, a, Present("v1"), exec);
        Assert.Equal(
            new FsWriteIntent.ReplaceIfVersion(FsVersion.Of("v1")),
            await SettleWriteIntent(DispatchWriteIntent(ctx, a, exec)));

        Observe(ctx, a, Absent, exec);
        Assert.Equal(
            FsWriteIntent.CreateIfAbsent.Instance,
            await SettleWriteIntent(DispatchWriteIntent(ctx, a, exec)));
        Assert.Throws<FsError>(() => DispatchEditIntent(ctx, a, exec));

        Observe(ctx, a, Present("v2"), exec);
        Assert.Equal(
            new FsVersionGuard(FsVersion.Of("v2")),
            await SettleEditIntent(DispatchEditIntent(ctx, a, exec)));
    }

    // ── 多 owner 隔离 ────────────────────────────────────────────────────────

    [Fact]
    public async Task T2280ObservingAsOneOwnerDoesNotGrantAnotherEditAuthority()
    {
        var ctx = await LoadAsync();
        var a = new OwnerActor(new object());
        var b = new OwnerActor(new object());

        Observe(ctx, Target("a.txt"), Present("v0"), a);

        Assert.Throws<FsError>(() => DispatchEditIntent(ctx, Target("a.txt"), b));
        Assert.Equal(
            new FsVersionGuard(FsVersion.Of("v0")),
            await SettleEditIntent(DispatchEditIntent(ctx, Target("a.txt"), a)));
    }

    [Fact]
    public async Task T2281EachOwnerRecordsItsOwnObservedVersionIndependently()
    {
        var ctx = await LoadAsync();
        var a = new OwnerActor(new object());
        var b = new OwnerActor(new object());

        Observe(ctx, Target("a.txt"), Present("v0"), a); // 只有 A 看过

        Assert.Equal(
            FsWriteIntent.CreateIfAbsent.Instance,
            await SettleWriteIntent(DispatchWriteIntent(ctx, Target("a.txt"), b)));
        Assert.Equal(
            new FsWriteIntent.ReplaceIfVersion(FsVersion.Of("v0")),
            await SettleWriteIntent(DispatchWriteIntent(ctx, Target("a.txt"), a)));
    }

    // ── 单槽、先到先赢 ───────────────────────────────────────────────────────

    [Fact]
    public async Task T2282FullyDecidesTheSlotWithoutCallingNext()
    {
        var ctx = await LoadAsync();
        var defaultRan = false;

        var raw = ctx.Waterfall(
            FsEvents.WriteIntent,
            [Target("a.txt"), new OwnerActor(new object())],
            () =>
            {
                defaultRan = true;
                return Task.FromResult<object?>(null);
            });

        Assert.Equal(FsWriteIntent.CreateIfAbsent.Instance, await SettleWriteIntent(raw));
        Assert.False(defaultRan);
    }

    [Fact]
    public async Task T2283ASecondEditDeciderRegisteredAfterIsNotReached()
    {
        var ctx = await LoadAsync();
        var secondRan = false;

        // 注册在本插件**之后** ⇒ 分发时排在它后面 ⇒ 插件不调 next() ⇒ 这个永远不跑。
        // （注册在之前、或用 prepend 的那个反而会赢：先到先赢是约定，不是强制。）
        _ = ctx.On(FsEvents.EditIntent, _ =>
        {
            secondRan = true;
            return null;
        });

        var exec = new OwnerActor(new object());
        Observe(ctx, Target("a.txt"), Present("v0"), exec);
        _ = await SettleEditIntent(DispatchEditIntent(ctx, Target("a.txt"), exec));

        Assert.False(secondRan);
    }

    [Fact]
    public async Task T2284ASecondWriteDeciderRegisteredAfterIsNotReached()
    {
        var ctx = await LoadAsync();
        var secondRan = false;

        _ = ctx.On(FsEvents.WriteIntent, _ =>
        {
            secondRan = true;
            return null;
        });

        _ = await SettleWriteIntent(DispatchWriteIntent(ctx, Target("a.txt"), new OwnerActor(new object())));

        Assert.False(secondRan);
    }

    // ── 卸载（HMR 安全） ─────────────────────────────────────────────────────

    [Fact]
    public async Task T2285AFreshPluginAfterDisposalStartsWithNoInheritedState()
    {
        var ctx = new Context();
        var exec = new OwnerActor(new object());
        var fiber = await ctx.Plugin(FsObservationPolicy.Plugin).AwaitAsync();

        Observe(ctx, Target("a.txt"), Present("v0"), exec);
        Assert.Equal(
            new FsVersionGuard(FsVersion.Of("v0")),
            await SettleEditIntent(DispatchEditIntent(ctx, Target("a.txt"), exec)));

        await fiber.DisposeAsync();
        await ctx.Plugin(FsObservationPolicy.Plugin).AwaitAsync();

        // 同一个 owner 对象，但状态在卸载时被释放了。
        //
        // ⚠️ 如实记：这条**分辨不出**"`gate.Clear()` 真的跑了"与"新 apply 造了新的 gate"——
        //    两者在观察面上同形（§642 同族，`N0xx`）。清表那一句因此没有单独的变异靶；
        //    它守的是"同一实例被复用"这种本仓不会发生的路径。留下它是为了与上游逐句对齐。
        Assert.Throws<FsError>(() => DispatchEditIntent(ctx, Target("a.txt"), exec));
    }

    [Fact]
    public async Task T2286NoListenersRemainAfterDisposal()
    {
        var ctx = new Context();
        var fiber = await ctx.Plugin(FsObservationPolicy.Plugin).AwaitAsync();

        await fiber.DisposeAsync();

        // 没有监听器 ⇒ 瀑布直落到最内层（"没有决定"）。
        Assert.Null(await SettleWriteIntent(DispatchWriteIntent(ctx, Target("a.txt"), new OwnerActor(new object()))));
    }

    // ── 本仓新增：并发（上游单线程没有这个 hazard） ───────────────────────────

    [Fact]
    public async Task T2287ConcurrentAccessToOneOwnersTableKeepsItIntact()
    {
        // ⚠️ **这条不在上游 spec 里，是本仓补的；而且它是唯一一条绕过事件层的判据。**
        //    上游那张表是 JS 的 `WeakMap<object, Map>`，在单线程事件循环里天然串行；
        //    本仓的监听器会被并发的工具调用同时进入，内层 `Dictionary` 并发写会撕内部结构
        //    （§658 在 `MessageSourceCodecs` 上踩过同形的一次，症状是一句"non-concurrent
        //    collections"把方向指向集合实现）。锁就为此存在。
        //
        //    **为什么绕过 `ctx.Emit` 直接驱动 gate**：本仓 Cordis 的分发栈
        //    （`EventService._dispatching`）是普通 `List`，并发 `Waterfall` 自己会抛
        //    `ArgumentOutOfRangeException`（记 `C388`）。混进来之后，判据红了**分不清**
        //    是"锁没上"还是"分发栈不并发"——那正是"判据表达与它想防的错误隔了一层"（§585）。
        //
        //    断言是确定的（每个 worker 只读自己那个键），不依赖时序；锁缺席时的症状是
        //    "Collection was modified"／索引越界这类异常。因为失败模式不稳定，它**不进变异预期集**。
        _ = await LoadAsync(); // 只为确保装载路径可用；本判据不经过它
        var gate = new ObservedStateGate();
        var owner = new object();
        const int workers = 8;
        const int rounds = 400;

        _ = Parallel.For(0, workers, worker =>
        {
            var path = $"f{worker}.txt";
            var version = FsVersion.Of($"v{worker}");
            var target = Target(path);

            for (var round = 0; round < rounds; round++)
            {
                gate.Observe(target, new FsObservation.Present(version), new OwnerActor(owner));
                Assert.Equal(version, gate.EditIntent(target, new OwnerActor(owner)).Version);
            }
        });

        for (var worker = 0; worker < workers; worker++)
        {
            var target = Target($"f{worker}.txt");
            Assert.Equal(
                FsVersion.Of($"v{worker}"),
                gate.EditIntent(target, new OwnerActor(owner)).Version);
        }
    }
}
