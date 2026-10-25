namespace Dsh.Loader.Tests;

using System.Collections;
using Dsh.Cordis;
using Dsh.Cosmokit;
using Dsh.Schema;

/// <summary>节点的三步更新：合并配置、禁用卸载、判断要不要重挂。</summary>
/// <remarks>
/// <b>这一组里最重要的一条是"只改 volatile 字段不重挂"</b>（`UpdateAsync_WhenOnlyAVolatileFieldChanges`）。
/// 它是上游整条 volatile 通路存在的理由：配置能改，插件不重启，于是那些"重启就丢"的状态
/// （连接、缓存、订阅）能扛过配置变更。少了这条，volatile 就只是"一个带冻结的普通字段"。
/// </remarks>
public sealed class EntryUpdateTests
{
    private static SchemaNode LiveSchema() =>
        SchemaNode.Object(new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
        {
            ["live"] = SchemaNode.Number().Volatile(),
            ["fixed"] = SchemaNode.Number(),
        });

    private static Dictionary<string, object?> Map(params (string Key, object? Value)[] pairs)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            map[key] = value;
        }

        return map;
    }

    private static VolatileRef LiveOf(object? config) =>
        (VolatileRef)((IDictionary)config!)["live"]!;

    private static double Number(object? value) => Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);

    private static (TestTree Tree, CountingPlugin Plugin) Build()
    {
        var plugin = new CountingPlugin();
        var plugins = new PluginTable().Register("live", new Plugin(plugin.Callback, "live", null, LiveSchema()));
        return (TestSetup.Tree(TestSetup.Root(), plugins), plugin);
    }

    [Fact]
    public async Task UpdateAsync_WhenOnlyAVolatileFieldChanges_ShouldRefreshTheSnapshotWithoutReloading()
    {
        // 三个断言缺一不可：
        //   ① 插件没被再执行一次 —— "没重挂"；
        //   ② 还是同一个引用对象 —— "插件手里的引用没被换掉"，否则它引用的还是旧对象；
        //   ③ 引用读到的是新值 —— "值真的换了"。
        // 只断言 ③ 会漏掉"其实重载了、只是值也对"这种失败。
        var (tree, plugin) = Build();
        await tree.CreateAsync(new EntryOptions
        {
            Id = "a",
            Name = "live",
            Config = Map(("live", 1), ("fixed", 1)),
        });
        await tree.AwaitAsync();

        Assert.Equal(1, plugin.Loads);
        var reference = LiveOf(plugin.LastConfig);
        Assert.Equal(1, Number(reference.Get()));

        await tree.UpdateAsync("a", new EntryOptionsPatch
        {
            Config = Optional<object?>.Of(Map(("live", 2), ("fixed", 1))),
        });
        await tree.AwaitAsync();

        Assert.Equal(1, plugin.Loads);
        Assert.Same(reference, LiveOf(plugin.LastConfig));
        Assert.Equal(2, Number(reference.Get()));
    }

    [Fact]
    public async Task UpdateAsync_WhenAnOrdinaryFieldChangesAlongsideTheVolatileOne_ShouldReload()
    {
        // 普通值也变了，就不能走"只换快照"的捷径——那会让插件的其余配置停在旧值上。
        // 上游在 CommitVolatile 里比一遍 `deepEqual(fiber.config, candidate, true)`，
        // 不等就返回 false，把决定权交回普通重载。
        var (tree, plugin) = Build();
        await tree.CreateAsync(new EntryOptions
        {
            Id = "a",
            Name = "live",
            Config = Map(("live", 1), ("fixed", 1)),
        });
        await tree.AwaitAsync();

        await tree.UpdateAsync("a", new EntryOptionsPatch
        {
            Config = Optional<object?>.Of(Map(("live", 9), ("fixed", 2))),
        });
        await tree.AwaitAsync();

        Assert.Equal(2, plugin.Loads);
        Assert.Equal(9, Number(LiveOf(plugin.LastConfig).Get()));
    }

    [Fact]
    public async Task UpdateAsync_WhenOnlyAnOrdinaryFieldChanges_ShouldReload()
    {
        var (tree, plugin) = Build();
        await tree.CreateAsync(new EntryOptions
        {
            Id = "a",
            Name = "live",
            Config = Map(("live", 1), ("fixed", 1)),
        });
        await tree.AwaitAsync();

        await tree.UpdateAsync("a", new EntryOptionsPatch
        {
            Config = Optional<object?>.Of(Map(("live", 1), ("fixed", 5))),
        });
        await tree.AwaitAsync();

        Assert.Equal(2, plugin.Loads);
    }

    [Fact]
    public async Task UpdateAsync_WhenDisabled_ShouldNotLoadAnything()
    {
        var (tree, plugin) = Build();

        await tree.CreateAsync(new EntryOptions
        {
            Id = "a",
            Name = "live",
            Disabled = true,
            Config = Map(("live", 1), ("fixed", 1)),
        });

        Assert.Equal(0, plugin.Loads);
        Assert.Null(tree.Find("a")!.Fiber);

        // 配置仍然要留在树里：用户写下的这一行不该因为"暂时禁用"而消失。
        Assert.Single(tree.Root.Data);
    }

    [Fact]
    public async Task Disabled_WhenAnAncestorGroupIsDisabled_ShouldBeInherited()
    {
        // 组链上的禁用是会传染的：禁掉一个组的效果就是它下面全不跑。
        // 这条靠手搭一个"挂在某节点下的组"来测，因为真正的 Group 插件要到下一批才有。
        var (tree, plugin) = Build();
        await tree.CreateAsync(new EntryOptions
        {
            Id = "grp",
            Name = "live",
            Group = true,
            Disabled = true,
            Config = Map(("live", 1), ("fixed", 1)),
        });

        var parentEntry = tree.Find("grp")!;
        var subgroup = new EntryGroup(parentEntry.Ctx, tree);
        var child = new Entry(tree) { Parent = subgroup };

        await child.UpdateAsync(
            EntryOptionsPatch.From(new EntryOptions
            {
                Id = "c",
                Name = "live",
                Config = Map(("live", 1), ("fixed", 1)),
            }),
            create: true,
            force: true);

        // **必须等树静下来。** 插件体在第一个 `Task.Yield()` 之后才跑，而 `InitAsync` 只等"fiber 建好"，
        // 不等"插件体跑完"。少了这一行，`plugin.Loads` 读到 0 只是因为还没轮到它跑——
        // 这类断言会随机器调度时快时慢地飘。
        await tree.AwaitAsync();

        Assert.True(child.Disabled);
        Assert.Null(child.Fiber);

        // 组自己永远不算禁用（它是容器，不是"运行中的东西"）。
        Assert.False(parentEntry.Disabled);

        // 只有父节点那一次加载发生过，子节点一次都没跑。
        Assert.Equal(1, plugin.Loads);
    }

    [Fact]
    public async Task Disabled_WhenTheFlagIsAnExpression_ShouldRefuseInsteadOfGuessing()
    {
        // 配置表达式在本仓不支持（C047）。此时**必须报错**而不是当成 false：
        // 当成 false 会让本该禁用的插件跑起来，而"配置里明明写着禁用"是用户最后会拿去对质的一句话。
        var (tree, _) = Build();

        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await tree.CreateAsync(new EntryOptions
            {
                Id = "a",
                Name = "live",
                DisabledExpression = "process.env.CI",
                Config = Map(("live", 1), ("fixed", 1)),
            }));
    }

    [Fact]
    public async Task UpdateAsync_ShouldWriteTheNewOptionsBackIntoTheGroupDeclaration()
    {
        // **写回读的是组里的声明，不是节点上的 Options。**
        // 少了这层同步，用户改的东西会"运行时生效、磁盘上不变"——下次启动原样回到旧值，
        // 而这类问题在测试里极难发现，因为它只在"改完再重启"时出现。
        var (tree, plugin) = Build();
        await tree.CreateAsync(new EntryOptions
        {
            Id = "a",
            Name = "live",
            Config = Map(("live", 1), ("fixed", 1)),
        });
        await tree.AwaitAsync();

        await tree.UpdateAsync("a", new EntryOptionsPatch
        {
            Config = Optional<object?>.Of(Map(("live", 1), ("fixed", 42))),
        });
        await tree.AwaitAsync();

        var declaration = tree.Root.Data[0];
        var fixedValue = ((IDictionary)declaration.Config!)["fixed"];
        Assert.Equal(42, Convert.ToInt32(fixedValue, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(2, plugin.Loads);
    }

    [Fact]
    public async Task UpdateAsync_WhenThePatchOmitsAField_ShouldKeepIt()
    {
        var (tree, _) = Build();
        await tree.CreateAsync(new EntryOptions
        {
            Id = "a",
            Name = "live",
            Disabled = true,
            Config = Map(("live", 1), ("fixed", 1)),
        });

        await tree.UpdateAsync("a", new EntryOptionsPatch { Name = Optional<string?>.Of("renamed") });

        Assert.Equal("renamed", tree.Root.Data[0].Name);
        Assert.True(tree.Root.Data[0].Disabled);
    }

    [Fact]
    public async Task UpdateAsync_WhenThePatchExplicitlyNullsAField_ShouldClearIt()
    {
        // 三态里最容易被做错的那一态：`Of(null)` 是"删掉它"，`Unset` 是"别动它"。
        var (tree, _) = Build();
        await tree.CreateAsync(new EntryOptions
        {
            Id = "a",
            Name = "live",
            Disabled = true,
            Config = Map(("live", 1), ("fixed", 1)),
        });

        await tree.UpdateAsync("a", new EntryOptionsPatch
        {
            Disabled = Optional<bool?>.Of(null),
        });

        Assert.Null(tree.Root.Data[0].Disabled);
    }
}
