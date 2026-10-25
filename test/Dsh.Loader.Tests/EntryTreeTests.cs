namespace Dsh.Loader.Tests;

using Dsh.Cordis;

/// <summary>配置树的结构语义：id、解析、双向对齐、写回时机。</summary>
/// <remarks>
/// 这一组测的都是"树"本身，不涉及插件重载。
/// 它们对应 `vendor/loader/src/config/tree.ts` 与 `group.ts` 的逐行行为。
/// </remarks>
public sealed class EntryTreeTests
{
    [Fact]
    public void EnsureId_WhenMissing_ShouldGenerateEightLowercaseHexChars()
    {
        // 上游是 Math.random().toString(16).slice(2, 10)：8 位十六进制。
        // 长度与字符集都是可见的（配置文件里手写 id 的人会照着这个形状写）。
        var tree = TestSetup.Tree(TestSetup.Root(), new PluginTable());

        var options = tree.EnsureId(new EntryOptions { Name = "alpha" });

        Assert.NotNull(options.Id);
        Assert.Equal(8, options.Id!.Length);
        Assert.All(options.Id, ch => Assert.True(char.IsAsciiDigit(ch) || (ch >= 'a' && ch <= 'f')));
    }

    [Fact]
    public void EnsureId_WhenPresent_ShouldReturnItUntouched()
    {
        var tree = TestSetup.Tree(TestSetup.Root(), new PluginTable());
        var original = new EntryOptions { Id = "fixed", Name = "alpha" };

        var options = tree.EnsureId(original);

        Assert.Same(original, options);
    }

    [Fact]
    public void EnsureId_WhenTheGeneratorCollides_ShouldRetryUntilUnique()
    {
        // 撞了就重试是上游的 do/while。少了它，两次随机到同一个 id 就是"第二个节点把第一个覆盖掉"——
        // 而随机碰撞恰恰在节点多的时候才出现，测试里几乎永远看不到。
        var tree = TestSetup.Tree(TestSetup.Root(), new PluginTable());
        tree.Store["dup"] = new Entry(tree);
        var sequence = new Queue<string>(["dup", "dup", "free"]);
        tree.IdGenerator = () => sequence.Dequeue();

        var options = tree.EnsureId(new EntryOptions { Name = "alpha" });

        Assert.Equal("free", options.Id);
    }

    [Fact]
    public async Task Resolve_WhenIdIsNested_ShouldWalkIntoSubtrees()
    {
        // 嵌套 id 用 ':' 连接，配置文件里就是这么手写的。
        var root = TestSetup.Root();
        var outer = TestSetup.Tree(root, new PluginTable());
        var inner = TestSetup.Tree(root, new PluginTable());

        await outer.CreateAsync(new EntryOptions { Id = "grp", Name = "grp" });
        outer.Resolve("grp").Subtree = inner;

        var leaf = new Entry(inner) { Parent = inner.Root };
        inner.Store["leaf"] = leaf;

        Assert.Same(leaf, outer.Resolve("grp:leaf"));
    }

    [Fact]
    public void Resolve_WhenMissing_ShouldThrow()
    {
        var tree = TestSetup.Tree(TestSetup.Root(), new PluginTable());

        var error = Assert.Throws<InvalidOperationException>(() => tree.Resolve("nope"));

        Assert.Contains("cannot resolve entry nope", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolve_WhenThePrefixIsNotATree_ShouldThrow()
    {
        // 中间那段存在但不是一棵树（没有 subtree）时也要报"找不到"，
        // 而不是 NullReferenceException——后者会把配置错误伪装成框架 bug。
        var tree = TestSetup.Tree(TestSetup.Root(), new PluginTable());
        await tree.CreateAsync(new EntryOptions { Id = "plain", Name = "plain" });

        Assert.Throws<InvalidOperationException>(() => tree.Resolve("plain:leaf"));
    }

    [Fact]
    public void ResolveGroup_WhenIdIsEmpty_ShouldReturnTheRootGroup()
    {
        var tree = TestSetup.Tree(TestSetup.Root(), new PluginTable());

        Assert.Same(tree.Root, tree.ResolveGroup(null));
        Assert.Same(tree.Root, tree.ResolveGroup(string.Empty));
    }

    [Fact]
    public async Task ResolveGroup_WhenTheEntryIsNotAGroup_ShouldThrow()
    {
        var tree = TestSetup.Tree(TestSetup.Root(), new PluginTable());
        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "a" });

        var error = Assert.Throws<InvalidOperationException>(() => tree.ResolveGroup("a"));

        Assert.Contains("is not a group", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UpdateAsync_WhenAnEntryIsNew_ShouldCreateAndLoadIt()
    {
        var plugin = new CountingPlugin();
        var plugins = new PluginTable().Register("alpha", plugin.Callback);
        var tree = TestSetup.Tree(TestSetup.Root(), plugins);

        await tree.Root.UpdateAsync([new EntryOptions { Id = "a", Name = "alpha" }]);
        await tree.AwaitAsync();

        Assert.Single(tree.Root.Data);
        Assert.Equal(1, plugin.Loads);
        Assert.NotNull(tree.Find("a"));
    }

    [Fact]
    public async Task UpdateAsync_WhenAnEntryDisappears_ShouldUnloadAndForgetIt()
    {
        var plugins = new PluginTable().Register("alpha", static (_, _) => Effect.None.Instance);
        var tree = TestSetup.Tree(TestSetup.Root(), plugins);

        await tree.Root.UpdateAsync([new EntryOptions { Id = "a", Name = "alpha" }]);
        await tree.AwaitAsync();
        Assert.NotNull(tree.Find("a"));

        await tree.Root.UpdateAsync([]);

        Assert.Null(tree.Find("a"));
        Assert.Empty(tree.Root.Data);
    }

    [Fact]
    public async Task UpdateAsync_WhenAnEntryRemains_ShouldReuseTheSameNode()
    {
        // 节点身份必须稳定：换一个新的 Entry 等于把它下面一整棵子树重建，
        // 而"配置没变"的那一行本来不该有任何动作。
        var plugins = new PluginTable().Register("alpha", static (_, _) => Effect.None.Instance);
        var tree = TestSetup.Tree(TestSetup.Root(), plugins);

        await tree.Root.UpdateAsync([new EntryOptions { Id = "a", Name = "alpha" }]);
        await tree.AwaitAsync();
        var first = tree.Find("a");

        await tree.Root.UpdateAsync([new EntryOptions { Id = "a", Name = "alpha" }]);
        await tree.AwaitAsync();

        Assert.Same(first, tree.Find("a"));
    }

    [Fact]
    public async Task UpdateAsync_WhenAnEntryHasNoId_ShouldAssignOneAndKeepItOnTheDeclaration()
    {
        // **不可变 record 与上游可变对象之间那道缝。**
        // 上游的 ensureId 就地改 options.id，于是 data 里那个对象此后就有 id 了；
        // 若这里不把带 id 的版本写回 Data，同一行每次对齐都会被当成新节点重建，
        // 表现是"每次保存配置，所有匿名插件全部重启一次"。
        var plugins = new PluginTable().Register("alpha", static (_, _) => Effect.None.Instance);
        var tree = TestSetup.Tree(TestSetup.Root(), plugins);

        await tree.Root.UpdateAsync([new EntryOptions { Name = "alpha" }]);
        await tree.AwaitAsync();

        var assigned = tree.Root.Data[0].Id;
        Assert.False(string.IsNullOrEmpty(assigned));

        var node = tree.Find(assigned!);
        await tree.Root.UpdateAsync(tree.Root.Data.ToArray());
        await tree.AwaitAsync();

        Assert.Same(node, tree.Find(assigned!));
        Assert.Single(tree.Store);
    }

    [Fact]
    public async Task UpdateAsync_WhenOneEntryFailsToResolve_ShouldStillAlignTheOthers()
    {
        // 一行配置坏掉不该让同组其余行不更新。上游是 Promise.all + 逐个 catch。
        var good = new CountingPlugin();
        var plugins = new PluginTable().Register("good", good.Callback);
        var tree = TestSetup.Tree(TestSetup.Root(), plugins);

        await tree.Root.UpdateAsync(
        [
            new EntryOptions { Id = "broken", Name = "missing" },
            new EntryOptions { Id = "ok", Name = "good" },
        ]);
        await tree.AwaitAsync();

        Assert.Equal(1, good.Loads);
        Assert.NotNull(tree.Find("ok"));
        Assert.Null(tree.Find("broken")?.Fiber);

        // 解析失败要留痕，而不是静默当成"这个插件就是没有"。
        Assert.Contains(
            tree.Context.Logger.Errors,
            entry => entry.Error is PluginNotFoundException);
    }

    [Fact]
    public async Task CreateAsync_WhenPositionIsBeyondTheEnd_ShouldAppend()
    {
        // 上游是 Array.splice(Infinity, 0, x)，而 C# 的 List.Insert 越界会抛。
        var plugins = new PluginTable()
            .Register("alpha", static (_, _) => Effect.None.Instance);
        var tree = TestSetup.Tree(TestSetup.Root(), plugins);

        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "alpha" });
        await tree.CreateAsync(new EntryOptions { Id = "b", Name = "alpha" }, position: 999);

        Assert.Equal(
            new[] { "a", "b" },
            tree.Root.Data.Select(options => options.Id ?? string.Empty).ToArray());
    }

    [Fact]
    public async Task CreateAsync_ShouldPersistTheDeclarationBeforeLoading()
    {
        // **顺序是契约。** 上游先 splice 进 data、再 write、最后才 create。
        // 若反过来，一个加载即失败的插件会连声明都不留下——用户看到的是"我写的那行消失了"。
        var plugins = new PluginTable().Register("alpha", static (_, _) => Effect.None.Instance);
        var tree = TestSetup.Tree(TestSetup.Root(), plugins);

        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "alpha" });

        Assert.Equal(1, tree.WriteCount);
        Assert.Equal("a:alpha", tree.Snapshots[0]);
    }

    [Fact]
    public async Task Remove_ShouldPersistTheReducedDeclaration()
    {
        var plugins = new PluginTable().Register("alpha", static (_, _) => Effect.None.Instance);
        var tree = TestSetup.Tree(TestSetup.Root(), plugins);

        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "alpha" });
        var before = tree.WriteCount;

        tree.Remove("a");

        Assert.Equal(before + 1, tree.WriteCount);
        Assert.Equal(string.Empty, tree.Snapshots[^1]);
    }
}
