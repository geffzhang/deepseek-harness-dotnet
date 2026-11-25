namespace Dsh.Loader.Tests;

using Dsh.Cordis;
using Dsh.Cosmokit;

/// <summary><see cref="Loader"/>：服务可用性、三条内部钩子、定位不到行时的边界。</summary>
/// <remarks>
/// <para>
/// <b>这个类的价值全在"接在框架上"那部分。</b> 树本身的行为在上两组里测过了；
/// 这里测的是"运行中的插件动一下，配置树会不会跟着动"——三件具体的事：
/// 插件改了配置要写回、插件把自己卸了要把行标成禁用、组里的行变了要把子节点对齐。
/// </para>
/// <para>
/// 三条都是"不做也不报错"的类型：不做的话插件照跑，只有重启后才发现配置没变。
/// </para>
/// </remarks>
public sealed class LoaderTests
{
    private static Dictionary<string, object?> Dict(params (string Key, object? Value)[] pairs)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            map[key] = value;
        }

        return map;
    }

    private static TestLoader Build(PluginTable plugins) => new(new Context(), plugins);

    /// <summary>把写回次数记下来的加载器。</summary>
    /// <remarks>
    /// "有没有落盘"是这些钩子唯一可靠的观测点：配置对象本身在内存里总是对的，
    /// 而用户关心的是重启之后还在不在。
    /// </remarks>
    private sealed class TestLoader : Loader
    {
        public TestLoader(Context ctx, IPluginSource plugins)
            : base(ctx, plugins)
        {
        }

        public int WriteCount { get; private set; }

        public override void Write() => WriteCount++;
    }

    [Fact]
    public async Task Loader_WhenCreated_ShouldProvideTheLoaderService()
    {
        var tree = Build(new PluginTable());

        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "noop" }).ContinueWith(_ => { });

        // 服务挂在宿主上下文上，树的上下文是它的子级，所以两边都读得到。
        Assert.Same(tree, tree.Context.GetService(Loader.ServiceName));
    }

    [Fact]
    public async Task Loader_WhenItsContextIsDisposed_ShouldNoLongerBeInTheServiceTable()
    {
        var tree = Build(new PluginTable());
        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "noop" });

        Assert.Same(tree, tree.Context.GetService(Loader.ServiceName));

        await tree.Context.Fiber.DisposeAsync();

        // 服务是挂在**提供方 fiber** 上的 effect：fiber 拆了槽就空了。
        // `boot` 判"还要不要往下审计"读的就是这一格，所以这一条是那边那条判据的前提
        // （拆树 ⇒ 服务消失归这里判；服务不在 ⇒ 返回归 `Dsh.Boot.Host.Tests` 判）。
        Assert.Null(tree.Context.GetService(Loader.ServiceName, strict: false));
    }

    [Fact]
    public async Task IsAvailable_WhenNobodyAsksToAwait_ShouldBeTrueEvenWithPendingTasks()
    {
        // 反面对照：默认可用。否则任何一个读 loader 的插件在整棵树加载完之前都是"未就绪"，
        // 而那通常不是使用者想要的——他们要的是"配置读得到"，不是"整棵树都跑起来了"。
        var source = new GatedSource();
        var tree = new TestLoader(new Context(), source);

        var pending = tree.CreateAsync(new EntryOptions { Id = "a", Name = "slow" });
        Assert.False(pending.IsCompleted);

        Assert.True(tree.IsAvailable(tree.Context));

        source.Release();
        await pending;
    }

    [Fact]
    public async Task IsAvailable_WhenADependentAsksToAwaitAndATaskIsPending_ShouldBeFalse()
    {
        var source = new GatedSource();
        var tree = new TestLoader(new Context(), source);

        var pending = tree.CreateAsync(new EntryOptions { Id = "a", Name = "slow" });
        var demanding = tree.Context.WithIntercept(Loader.ServiceName, Dict((Loader.AwaitKey, true)));

        // **关键在"按问话的人算"**：这条拦截配置落在依赖者自己的作用域链上，
        // 从树的上下文去读永远读不到它，判据就会恒为真。
        Assert.False(tree.IsAvailable(demanding));

        source.Release();
        await pending;

        // **等树静，不是等那一个任务。** `PendingTask` 是 `InitTask ?? Fiber.Inertia`：
        // 加载任务完成的那一刻，fiber 的 apply 可能还在跑，于是 `GetTasks()` 仍非空。
        // 上游的 `getTasks()` 也是这么写的（`entry._initTask || entry.fiber?.inertia`），
        // 只有树真的静下来，"依赖者就等到了"这句话才成立——少这一步，这条断言就成了一条
        // 靠调度顺序决定成败的竞态（B3.1c 复查全仓时抓到过一次）。
        // 加超时不是因为预期会超时，而是因为 `AwaitAsync` 是个忙循环：
        // 真出问题时要变成一条干净的失败，而不是一个卡住的测试进程。
        await tree.AwaitAsync().WaitAsync(TimeSpan.FromSeconds(10));

        // 树静了，同一个依赖者就等到了。
        Assert.True(tree.IsAvailable(demanding));
    }

    [Fact]
    public async Task Locate_WhenAskedForARowFiber_ShouldReturnThatRowsId()
    {
        var plugins = new PluginTable().Register("noop", static (_, _) => Effect.None.Instance);
        var tree = Build(plugins);

        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "noop" });
        await tree.AwaitAsync();

        var entry = tree.Find("a")!;
        Assert.Equal("a", tree.Locate(entry.Fiber));
    }

    [Fact]
    public async Task InternalPlugin_WhenTheRowDeclaresInject_ShouldMergeItIntoTheFiber()
    {
        // 配置行上的 `inject` 是使用者对这一行的要求，插件自己声明的那份是默认值。
        // 上游在 `internal/plugin` 里把行上的合并进去——**这条以前在本仓是直接丢掉的**，
        // 症状是"配置里明明写了要先有某服务，插件却照跑不误"。
        var ran = false;
        var plugins = new PluginTable().Register("noop", (_, _) =>
        {
            ran = true;
            return Effect.None.Instance;
        });

        var tree = Build(plugins);
        await tree.CreateAsync(new EntryOptions
        {
            Id = "a",
            Name = "noop",
            Inject = InjectDecl.OfMap(Dict(("svc", null))),
        });
        await tree.AwaitAsync();

        var entry = tree.Find("a")!;
        Assert.Contains("svc", entry.Fiber!.Inject.Keys);

        // 依赖没满足就不该跑——这是 inject 唯一的作用，光"表里多了一个键"说明不了什么。
        Assert.False(ran);

        tree.Context.Provide("svc", "S1");
        await entry.Fiber.AwaitAsync();

        Assert.True(ran);
    }

    [Fact]
    public async Task InternalUpdate_WhenASubPluginRewritesItsConfig_ShouldWriteItBack()
    {
        // 节点根 fiber 的配置由配置树负责，这里管的是"挂在节点下面的插件改了配置"——
        // 不回写的话改动只活在内存里，重启就没了。
        var plugins = new PluginTable().Register("noop", static (_, _) => Effect.None.Instance);
        var tree = Build(plugins);

        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "noop", Config = "old" });
        await tree.AwaitAsync();

        var entry = tree.Find("a")!;
        var writes = tree.WriteCount;

        var sub = entry.Ctx.Registry.Plugin(
            entry.Ctx,
            new Plugin(static (_, _) => Effect.None.Instance, "sub"),
            config: null);
        await sub.AwaitAsync();

        sub.Update("brand-new");
        await tree.AwaitAsync();

        Assert.Equal("brand-new", entry.Options.Config);
        Assert.True(tree.WriteCount > writes, "配置行变了就必须落盘，否则重启后回到旧值");
    }

    [Fact]
    public async Task InternalUpdate_WhenTheRowRootFiberRewritesItsConfig_ShouldWriteItBack()
    {
        // **最常见的那条路径**：插件本体在运行时调 `ctx.Update(config)`——用户点了开关、改了阈值。
        // 上游的跳过判据是"我的父 fiber 与我说同一行"，插件本体不满足，所以要写回。
        var plugins = new PluginTable().Register("noop", static (_, _) => Effect.None.Instance);
        var tree = Build(plugins);

        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "noop", Config = "old" });
        await tree.AwaitAsync();

        var entry = tree.Find("a")!;
        var writes = tree.WriteCount;

        entry.Fiber!.Update("brand-new");
        await tree.AwaitAsync();

        Assert.Equal("brand-new", entry.Options.Config);
        Assert.True(tree.WriteCount > writes);

        // 重载自己的配置不该把自己标成禁用：那条判据的成立前提是"重载不销毁 fiber"。
        // 注意断的是"不是 true"而不是"是 false"——没被禁用时这个字段是 null，
        // 只有"用户或加载器明确关掉它"才会被写成 true。
        Assert.NotEqual(true, entry.Options.Disabled);
    }

    [Fact]
    public async Task InternalPlugin_WhenAPluginUnderTheRowDisposesItself_ShouldMarkTheRowDisabled()
    {
        // 插件里调 `Dispose()` 的意图是"别再跑我"。不落回配置的话下次加载它又回来了。
        //
        // 这里挂的是"直接挂在节点 ctx 上的另一个插件"。上游对它同样标禁用：
        // 判据 `fiber.parent.fiber?.entry === fiber.entry` 只挡"插件内部再挂的孙级"，
        // 而这一层的父 fiber 是宿主，`entry` 根本对不上。
        var plugins = new PluginTable().Register("noop", static (_, _) => Effect.None.Instance);
        var tree = Build(plugins);

        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "noop" });
        await tree.AwaitAsync();

        var entry = tree.Find("a")!;
        var sub = entry.Ctx.Registry.Plugin(
            entry.Ctx,
            new Plugin(static (_, _) => Effect.None.Instance, "sub"),
            config: null);
        await sub.AwaitAsync();

        await sub.DisposeAsync();

        Assert.True(entry.Options.Disabled);
    }

    [Fact]
    public async Task InternalPlugin_WhenTheRowRootFiberDisposesItself_ShouldMarkTheRowDisabled()
    {
        // **这是自卸载的主场景**：插件体里写 `ctx.Fiber.Dispose()`，想关掉的就是自己这一行。
        //
        // 配置树驱动的重载**不销毁 fiber**（只 reload），所以卸载通知只可能来自自卸载，
        // 不存在"重载被误判成禁用"的风险——判据不用再挡一层。
        var plugins = new PluginTable().Register("noop", static (_, _) => Effect.None.Instance);
        var tree = Build(plugins);

        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "noop" });
        await tree.AwaitAsync();

        var entry = tree.Find("a")!;
        var writes = tree.WriteCount;

        await entry.Fiber!.DisposeAsync();

        Assert.True(entry.Options.Disabled);
        Assert.True(tree.WriteCount > writes, "禁用是要落盘的，否则重启后这行又跑起来了");
    }

    [Fact]
    public async Task InternalPlugin_WhenASubPluginOfThePluginDisposesItself_ShouldNotMarkTheRowDisabled()
    {
        // 反面对照，也是上游那条判据存在的唯一理由：插件内部再挂的子插件自卸载，
        // 只说明"这个内部零件不干了"，不能把整行标成禁用——那等于用户的一行配置被零件的内部实现关掉。
        Fiber? inner = null;
        var plugins = new PluginTable().Register("host", (ctx, _) =>
        {
            inner = ctx.Registry.Plugin(
                ctx,
                new Plugin(static (_, _) => Effect.None.Instance, "inner"),
                config: null);
            return Effect.None.Instance;
        });

        var tree = Build(plugins);

        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "host" });
        await tree.AwaitAsync();

        Assert.NotNull(inner);
        await inner!.DisposeAsync();

        Assert.NotEqual(true, tree.Find("a")!.Options.Disabled);
    }

    [Fact]
    public async Task Group_WhenAConfiguredGroupLoadsItsChildren_ShouldMountThem()
    {
        var counter = new CountingPlugin();
        var plugins = new PluginTable()
            .Register(Group.PluginName, Group.Define())
            .Register("leaf", counter.Callback);

        var tree = Build(plugins);
        await tree.CreateAsync(new EntryOptions
        {
            Id = "g",
            Name = Group.PluginName,
            Group = true,
            Config = new EntryOptions[] { new() { Id = "c1", Name = "leaf" } },
        });

        await tree.AwaitAsync();
        if (tree.Find("c1")?.PendingTask is { } pending)
        {
            await pending;
        }

        Assert.NotNull(tree.Find("c1"));
        Assert.NotNull(tree.Find("g")!.Subgroup);
        Assert.Equal(1, counter.Loads);

        // 组的加载要覆盖整段子节点对齐（`Effect.DeferredMany` 的意义）：
        // 否则 `AwaitAsync` 会在子节点还没建好时就说"树静了"。
        Assert.Equal("c1", tree.Find("g")!.Subgroup!.Data[0].Id);
    }

    [Fact]
    public async Task Group_WhenTheRowsChange_ShouldReAlignWithoutRemountingTheGroup()
    {
        var counter = new CountingPlugin();
        var plugins = new PluginTable()
            .Register(Group.PluginName, Group.Define())
            .Register("leaf", counter.Callback);

        var tree = Build(plugins);
        await tree.CreateAsync(new EntryOptions
        {
            Id = "g",
            Name = Group.PluginName,
            Group = true,
            Config = new EntryOptions[] { new() { Id = "c1", Name = "leaf" } },
        });
        await tree.AwaitAsync();

        var groupEntry = tree.Find("g")!;
        var oldFiber = groupEntry.Fiber;

        await tree.UpdateAsync("g", new EntryOptionsPatch
        {
            Config = Optional<object?>.Of(new EntryOptions[] { new() { Id = "c2", Name = "leaf" } }),
        });
        await tree.AwaitAsync();

        Assert.Null(tree.Find("c1"));
        Assert.NotNull(tree.Find("c2"));

        // 组自己不重建：它只是把新的行对齐上去。重建会让组里的每一行都白白重启一次。
        Assert.Same(oldFiber, groupEntry.Fiber);
    }

    [Fact]
    public async Task Group_WhenTheGroupIsRemoved_ShouldStopItsChildren()
    {
        var plugins = new PluginTable()
            .Register(Group.PluginName, Group.Define())
            .Register("leaf", static (_, _) => Effect.None.Instance);

        var tree = Build(plugins);
        await tree.CreateAsync(new EntryOptions
        {
            Id = "g",
            Name = Group.PluginName,
            Group = true,
            Config = new EntryOptions[] { new() { Id = "c1", Name = "leaf" } },
        });
        await tree.AwaitAsync();

        var fiber = tree.Find("g")!.Fiber!;
        tree.Remove("g");
        await fiber.DisposeAsync();

        // 子节点不跟着走就是泄漏：它的 fiber 还在跑，但配置里已经没有这一行了。
        Assert.Null(tree.Find("c1"));
    }

    /// <summary>一个"要等外部放行才给出插件"的插件源。</summary>
    /// <remarks>
    /// <b>这是唯一能稳定造出"树里有未完成任务"的手段。</b> 插件体是同步委托，
    /// 想让它慢下来只能慢在解析这一步——而 <c>Entry.InitTask</c> 正好覆盖它，
    /// <see cref="EntryTree.GetTasks"/> 也就是靠它报出"还没完"。
    /// </remarks>
    private sealed class GatedSource : IPluginSource
    {
        private readonly TaskCompletionSource<Plugin> _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask<Plugin> ResolveAsync(string name, CancellationToken cancellationToken = default) =>
            new(_gate.Task);

        public void Release() =>
            _gate.TrySetResult(new Plugin(static (_, _) => Effect.None.Instance, "slow"));
    }
}
