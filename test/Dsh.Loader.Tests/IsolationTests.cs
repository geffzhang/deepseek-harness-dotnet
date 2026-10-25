namespace Dsh.Loader.Tests;

using Dsh.Cordis;

/// <summary>隔离域：标签身份、真实隔离效果、改声明时的实现搬迁、命名域的回收。</summary>
/// <remarks>
/// <para>
/// <b>这一组里"两个组都 <c>provide("svc")</c> 会不会撞"是唯一真正重要的问题。</b>
/// 不隔离的话第二个 <c>Provide</c> 会直接抛 "has been registered"——
/// 所以"两个组都能跑完"本身就是一个强断言。
/// </para>
/// <para>
/// <b>其余几条守的是三处静默故障</b>，它们都不会当场抛异常，只会让行为在某个边角上不同：
/// 改了 <c>isolate</c> 声明后子节点还读旧标签（作用域换成了新对象）、
/// 子节点改自己的映射顺手改掉父组的（共用同一个作用域对象）、
/// 实现被搬走后订阅者手里那根引用失效（少搬了）。
/// </para>
/// </remarks>
public sealed class IsolationTests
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

    private static Cosmokit.Optional<IReadOnlyDictionary<string, object?>?> IsolateTo(
        IReadOnlyDictionary<string, object?>? value) =>
        Cosmokit.Optional<IReadOnlyDictionary<string, object?>?>.Of(value);

    private static TestTree TreeWith(PluginTable plugins) => TestSetup.Tree(TestSetup.Root(), plugins);

    /// <summary>在某个节点下挂一个组，再在组里挂一个子节点。</summary>
    /// <remarks>
    /// 子节点直接塞进一个"手工造的组"而不是走 <c>tree.CreateAsync(..., parent:)</c>：
    /// 走后者会把子树也登记进树里，于是"改组的 isolate"会连带改子节点，观察不到单点行为。
    /// </remarks>
    private static async Task<(Entry Group, Entry Child)> AddGroupWithChildAsync(
        TestTree tree,
        string groupId,
        string childId,
        IReadOnlyDictionary<string, object?>? isolate,
        string childPlugin,
        object? childConfig)
    {
        await tree.CreateAsync(new EntryOptions
        {
            Id = groupId,
            Name = "container",
            Group = true,
            Isolate = isolate,
        });

        var groupEntry = tree.Find(groupId)!;
        var subgroup = new EntryGroup(groupEntry.Ctx, tree);
        var child = new Entry(tree) { Parent = subgroup };

        await child.UpdateAsync(
            EntryOptionsPatch.From(new EntryOptions
            {
                Id = childId,
                Name = childPlugin,
                Config = childConfig,
            }),
            create: true,
            force: true);

        // 这个子节点不在这棵树里（挂在手工组的），`tree.AwaitAsync()` 等不到它，
        // 而插件体是在第一个 `Task.Yield()` 之后才跑的——不等就可能看到"还没提供"的中间态。
        if (child.PendingTask is { } pending)
        {
            await pending.ConfigureAwait(false);
        }

        return (groupEntry, child);
    }

    [Fact]
    public async Task Access_WhenOneEntryDeclaresLocalIsolation_ShouldReturnAStableTag()
    {
        var plugins = new PluginTable().Register("container", static (_, _) => Effect.None.Instance);
        var tree = TreeWith(plugins);

        await tree.CreateAsync(new EntryOptions
        {
            Id = "g",
            Name = "container",
            Group = true,
            Isolate = Dict(("svc", true)),
        });

        var entry = tree.Find("g")!;
        var first = tree.Isolation.Access(entry, "svc", create: true);
        var second = tree.Isolation.Access(entry, "svc", create: true);

        Assert.NotNull(first);
        Assert.Same(first, second);
    }

    [Fact]
    public async Task Access_WhenTwoEntriesDeclareLocalIsolation_ShouldReturnDifferentTags()
    {
        var plugins = new PluginTable().Register("container", static (_, _) => Effect.None.Instance);
        var tree = TreeWith(plugins);

        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "container", Group = true, Isolate = Dict(("svc", true)) });
        await tree.CreateAsync(new EntryOptions { Id = "b", Name = "container", Group = true, Isolate = Dict(("svc", true)) });

        var left = tree.Isolation.Access(tree.Find("a")!, "svc", create: true);
        var right = tree.Isolation.Access(tree.Find("b")!, "svc", create: true);

        Assert.NotSame(left, right);
    }

    [Fact]
    public async Task Access_WhenTheLabelIsAName_ShouldShareTheSameTagAcrossEntries()
    {
        // `isolate: { llm: 'shared' }` 的意思就是"所有写了 shared 的节点看到同一份实现"。
        var plugins = new PluginTable().Register("container", static (_, _) => Effect.None.Instance);
        var tree = TreeWith(plugins);

        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "container", Group = true, Isolate = Dict(("svc", "shared")) });
        await tree.CreateAsync(new EntryOptions { Id = "b", Name = "container", Group = true, Isolate = Dict(("svc", "shared")) });

        var left = tree.Isolation.Access(tree.Find("a")!, "svc", create: true);
        var right = tree.Isolation.Access(tree.Find("b")!, "svc", create: true);

        Assert.NotNull(left);
        Assert.Same(left, right);
    }

    [Fact]
    public async Task Access_WhenTheEntryDeclaresNothing_ShouldReturnNull()
    {
        var plugins = new PluginTable().Register("container", static (_, _) => Effect.None.Instance);
        var tree = TreeWith(plugins);
        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "container", Group = true });

        Assert.Null(tree.Isolation.Access(tree.Find("a")!, "svc", create: true));
    }

    [Fact]
    public void Access_WhenCreateIsFalse_ShouldNotRememberTheTag()
    {
        // **在 realm 这一层测，不在节点上测。** 节点一经加载就由 patch 步骤以 `create: true` 建好了标签，
        // 于是从节点上永远看不到"新建但没记住"那条路——它只在 realm 的 API 上存在（上游同此）。
        var plugins = new PluginTable();
        var tree = TreeWith(plugins);
        var realm = new LocalRealm(new Entry(tree) { Parent = tree.Root });

        var first = realm.Access("svc", create: false);
        var second = realm.Access("svc", create: false);

        // 不记住 → 每次给一个新的。用它去 store 里查永远查不到实现，
        // 于是"这个作用域没这个名字"与"这个名字的实现是空"不会混为一谈。
        Assert.NotSame(first, second);
        Assert.Equal(0, realm.Size);

        // 一旦记住，两种查询就一致了。
        Assert.Same(realm.Access("svc", create: true), realm.Access("svc", create: false));
        Assert.Equal(1, realm.Size);
    }

    [Fact]
    public async Task Isolate_WhenTwoGroupsProvideTheSameService_ShouldNotCollide()
    {
        // **不隔离的话第二次 Provide 会抛 "has been registered"。**
        // 所以"两个组都跑完且各自读到自己"本身就是隔离生效的完整证据。
        var seen = new List<object?>();
        PluginCallback provider = (ctx, config) =>
        {
            ctx.Provide("svc", config);
            seen.Add(ctx.GetService("svc", strict: false));
            return Effect.None.Instance;
        };

        var plugins = new PluginTable()
            .Register("container", static (_, _) => Effect.None.Instance)
            .Register("provider", provider);

        var tree = TreeWith(plugins);

        await AddGroupWithChildAsync(tree, "g1", "c1", Dict(("svc", true)), "provider", "from-one");
        await AddGroupWithChildAsync(tree, "g2", "c2", Dict(("svc", true)), "provider", "from-two");

        Assert.Equal(new object?[] { "from-one", "from-two" }, seen);

        // 根上看不到任何一个被隔离的实现。
        Assert.Null(tree.Context.GetService("svc"));
    }

    [Fact]
    public async Task Isolate_WhenTheGroupIsNotIsolating_ShouldStillAllowOnlyOneProvider()
    {
        // 反面对照：不声明 isolate 时两个组提供同名服务会撞。
        // 有这一条，上一条的"没炸"才说明是隔离在起作用，而不是 Provide 本来就不查重。
        var plugins = new PluginTable()
            .Register("container", static (_, _) => Effect.None.Instance)
            .Register("provider", static (ctx, config) =>
            {
                ctx.Provide("svc", config);
                return Effect.None.Instance;
            });

        var tree = TreeWith(plugins);

        await AddGroupWithChildAsync(tree, "g1", "c1", isolate: null, "provider", "from-one");
        await AddGroupWithChildAsync(tree, "g2", "c2", isolate: null, "provider", "from-two");

        Assert.Contains(
            tree.Context.Logger.Errors,
            entry => entry.Error is InvalidOperationException
                && entry.Error.Message.Contains("has been registered", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PatchContext_WhenTheLabelChangesButTheImplementationStaysInside_ShouldMoveIt()
    {
        // **这一条是"搬迁"唯一可观测的地方。**
        // 提供者是子节点：它不随父组重载，于是在服务表里的键还是旧标签；
        // 父组的标签一改，子节点按新标签去查就查不到——除非把实现搬过去。
        // 换句话说，少了第 5 步，这里读到的是 null（订阅者手里的引用全部失效）。
        var plugins = new PluginTable()
            .Register("container", static (_, _) => Effect.None.Instance)
            .Register("provider", static (ctx, config) =>
            {
                ctx.Provide("svc", config);
                return Effect.None.Instance;
            });

        var tree = TreeWith(plugins);
        var (group, child) = await AddGroupWithChildAsync(
            tree, "g", "c", Dict(("svc", "first")), "provider", "payload");

        var before = child.Ctx.GetService("svc", strict: false);
        var tagBefore = tree.Isolation.Access(group, "svc", create: true);
        Assert.Equal("payload", before);
        Assert.NotNull(tagBefore);

        await tree.UpdateAsync("g", new EntryOptionsPatch
        {
            Isolate = IsolateTo(Dict(("svc", "second"))),
        });
        await tree.AwaitAsync();

        // 标签确实换了——否则下面的断言可能是因为"读的还是旧标签"而假绿。
        Assert.NotSame(tagBefore, tree.Isolation.Access(group, "svc", create: true));

        // 实现被搬到了新标签下：同一份值，不是重新造的一份。
        Assert.Same(before, child.Ctx.GetService("svc", strict: false));
    }

    [Fact]
    public async Task PatchContext_WhenTheImplementationComesFromOutside_ShouldNotStealIt()
    {
        // 父提供的服务不属于我。把它搬到我的新标签下等于从父那里偷走它，
        // 父的其它订阅者会突然读不到——这是"搬迁"这一步唯一危险的错法。
        var plugins = new PluginTable().Register("container", static (_, _) => Effect.None.Instance);
        var tree = TreeWith(plugins);

        // 根上先提供一个。
        tree.Context.Provide("svc", "root-level");
        Assert.Equal("root-level", tree.Context.GetService("svc"));

        await tree.CreateAsync(new EntryOptions { Id = "g", Name = "container", Group = true });

        // 现在给这个节点加 isolate：父的那份 root-level 不该被搬进我的标签。
        await tree.UpdateAsync("g", new EntryOptionsPatch
        {
            Isolate = IsolateTo(Dict(("svc", "shared"))),
        });
        await tree.AwaitAsync();

        Assert.Equal("root-level", tree.Context.GetService("svc"));

        // 而我这棵子树确实换到了另一个标签上，所以读不到父的那份。
        Assert.Null(tree.Find("g")!.Ctx.GetService("svc"));
    }

    [Fact]
    public async Task PatchContext_WhenTheGroupIsolatesAfterChildrenExist_ShouldReachThoseChildren()
    {
        // **这条守的是"作用域就地换内容"**：子节点的作用域链里存的是父组那个作用域**对象的引用**。
        // 如果把父组的作用域换成新对象，子节点就永远停在旧映射上——
        // 表现是"父组自己生效了，子节点还读旧标签"，而且不抛任何异常。
        var plugins = new PluginTable()
            .Register("container", static (_, _) => Effect.None.Instance)
            .Register("provider", static (ctx, config) =>
            {
                ctx.Provide("svc", config);
                return Effect.None.Instance;
            });

        var tree = TreeWith(plugins);

        // 先建组（不隔离），再建子节点——子节点是在父组还没有任何 isolate 声明时诞生的。
        var (group, child) = await AddGroupWithChildAsync(tree, "g", "c", isolate: null, "provider", "payload");
        Assert.Equal("payload", child.Ctx.GetService("svc", strict: false));

        // 现在才给父组加 isolate：名字必须从这一刻起落到一个**新**标签上。
        await tree.UpdateAsync("g", new EntryOptionsPatch
        {
            Isolate = IsolateTo(Dict(("svc", true))),
        });
        await tree.AwaitAsync();

        var tag = tree.Isolation.Access(group, "svc", create: true);
        Assert.NotNull(tag);
        Assert.Same(tag, child.Ctx.IsolateMap["svc"]);
    }

    [Fact]
    public async Task PatchContext_WhenTheChildHasItsOwnIsolate_ShouldNotLeakIntoTheParent()
    {
        // 子节点若与父组**共用**同一个作用域对象，它改自己的映射就会把父组的一起改掉。
        // 所以每个节点在创建时都必须拿到"自己的一层"（上游的 loader/entry-init 钩子）。
        var plugins = new PluginTable()
            .Register("container", static (_, _) => Effect.None.Instance)
            .Register("quiet", static (_, _) => Effect.None.Instance);

        var tree = TreeWith(plugins);
        await tree.CreateAsync(new EntryOptions { Id = "g", Name = "container", Group = true });

        var group = tree.Find("g")!;
        var subgroup = new EntryGroup(group.Ctx, tree);
        var child = new Entry(tree) { Parent = subgroup };
        await child.UpdateAsync(
            EntryOptionsPatch.From(new EntryOptions
            {
                Id = "c",
                Name = "quiet",
                Isolate = Dict(("svc", true)),
            }),
            create: true,
            force: true);

        // 子节点有自己的标签。
        Assert.NotNull(child.Ctx.IsolateMap["svc"]);

        // 父组上看不到它。
        Assert.Null(group.Ctx.IsolateMap["svc"]);
    }

    [Fact]
    public async Task PatchContext_WhenTheIsolateDeclarationIsRemoved_ShouldFallBackToTheParentLabel()
    {
        var plugins = new PluginTable().Register("container", static (_, _) => Effect.None.Instance);
        var tree = TreeWith(plugins);

        await tree.CreateAsync(new EntryOptions
        {
            Id = "g",
            Name = "container",
            Group = true,
            Isolate = Dict(("svc", "shared")),
        });

        var entry = tree.Find("g")!;
        Assert.NotNull(entry.Ctx.IsolateMap["svc"]);

        await tree.UpdateAsync("g", new EntryOptionsPatch { Isolate = IsolateTo(null) });
        await tree.AwaitAsync();

        // 声明没了，于是这个名字重新走父链：根上从来没有过标签，所以是 null。
        Assert.Null(entry.Ctx.IsolateMap["svc"]);
    }

    [Fact]
    public async Task PatchContext_WhenInterceptIsDeclared_ShouldPutItOnTheScope()
    {
        var plugins = new PluginTable().Register("container", static (_, _) => Effect.None.Instance);
        var tree = TreeWith(plugins);

        await tree.CreateAsync(new EntryOptions
        {
            Id = "g",
            Name = "container",
            Group = true,
            Intercept = Dict(("svc", "config-for-svc")),
        });

        Assert.Equal("config-for-svc", tree.Find("g")!.Ctx.InterceptMap["svc"]);
    }

    [Fact]
    public async Task PatchContext_WhenTheParentDeclaresIntercept_ShouldReachTheChild()
    {
        // 拦截配置与隔离映射同理：父组声明的一份必须在子节点上读得到，
        // 而且父组后加也要能到达已经存在的子节点。
        var plugins = new PluginTable()
            .Register("container", static (_, _) => Effect.None.Instance)
            .Register("quiet", static (_, _) => Effect.None.Instance);

        var tree = TreeWith(plugins);
        var (group, child) = await AddGroupWithChildAsync(tree, "g", "c", isolate: null, "quiet", null);

        await tree.UpdateAsync("g", new EntryOptionsPatch { Intercept = IsolateTo(Dict(("svc", "late"))) });
        await tree.AwaitAsync();

        Assert.Equal("late", group.Ctx.InterceptMap["svc"]);
        Assert.Equal("late", child.Ctx.InterceptMap["svc"]);
    }

    [Fact]
    public async Task PatchContext_WhenTheIsolateValueIsNotTrueOrAName_ShouldFallThroughToTheParent()
    {
        // `isolate` 的值只有两种意思：`true`（本节点独享）与字符串（同名共享）。
        // 别的值（这里写 false）当作"没声明"，于是这个名字继续走父链。
        //
        // **上游在这里的行为不可照抄**：它会把自有键写成 undefined，
        // 于是父级的标签被遮蔽（子节点谁也读不到），而 `provide` 会落到一个 undefined 键上，
        // 与其它同样写了 false 的节点互相撞。这是"值域外输入"的产物，不是语义。
        var plugins = new PluginTable().Register("container", static (_, _) => Effect.None.Instance);
        var tree = TreeWith(plugins);

        tree.Context.Provide("svc", "root-level");

        await tree.CreateAsync(new EntryOptions
        {
            Id = "g",
            Name = "container",
            Group = true,
            Isolate = Dict(("svc", false)),
        });

        Assert.Equal("root-level", tree.Find("g")!.Ctx.GetService("svc", strict: false));
    }

    [Fact]
    public async Task PartialDispose_WhenTheLastUserOfANamedLabelGoesAway_ShouldDropTheRealm()
    {
        var plugins = new PluginTable()
            .Register("container", static (_, _) => Effect.None.Instance)
            .Register("provider", static (_, _) => Effect.None.Instance);

        var tree = TreeWith(plugins);
        await AddGroupWithChildAsync(tree, "g", "c", Dict(("svc", "shared")), "provider", null);

        Assert.Equal(1, tree.Isolation.GlobalRealmCount);

        tree.Remove("g");

        // 命名域比节点活得久，所以必须显式回收；不回收的话反复增删配置会让这张表无限长。
        Assert.Equal(0, tree.Isolation.GlobalRealmCount);
    }

    [Fact]
    public async Task PartialDispose_WhenAnotherEntryStillUsesTheLabel_ShouldKeepTheRealm()
    {
        var plugins = new PluginTable()
            .Register("container", static (_, _) => Effect.None.Instance)
            .Register("provider", static (_, _) => Effect.None.Instance);

        var tree = TreeWith(plugins);
        await AddGroupWithChildAsync(tree, "g1", "c1", Dict(("svc", "shared")), "provider", null);
        await AddGroupWithChildAsync(tree, "g2", "c2", Dict(("svc", "shared")), "provider", null);

        Assert.Equal(1, tree.Isolation.GlobalRealmCount);

        tree.Remove("g1");

        Assert.Equal(1, tree.Isolation.GlobalRealmCount);
    }
}
