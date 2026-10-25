namespace Dsh.Scope.Tests;

using Dsh.Cordis;

/// <summary>作用域注册表：插入序条目表与"全局 + 作用域链"聚合。</summary>
/// <remarks>
/// <para>
/// 判据是上游 <c>store.spec.ts</c>（289 行，十条用例）。逐条对应关系：
/// <c>NamedEntries</c> 两条、<c>AnonymousEntries</c> 两条、<c>ScopedLayers</c> 六条。
/// </para>
/// <para>
/// <b>两条上游用例要换写法，语义不变。</b>
/// </para>
/// <list type="number">
/// <item>"返回的正是 <c>ctx.effect</c> 的那个清理器"——上游用 <c>vi.fn</c> 替身观察
/// <c>toBe(rawDispose)</c>。本仓 <see cref="Context"/> 是封闭类型、不可 stub，
/// 于是改成观察**那个身份带来的后果**：同一个句柄 dispose 两次只跑一次清理、
/// 句柄销毁之后再销毁 fiber 也不会重跑（见
/// <see cref="Effect_ReturnsTheContextEffectHandle_SoDoubleTeardownRunsOneUndo"/>）。</item>
/// <item>"<c>action</c> 在 <c>ctx.effect</c> 之前不被调用"——上游靠替身没被调用断言。
/// 本仓改成让注册**当场被拒**（已销毁的 fiber），再看 <c>action</c> 有没有跑过：
/// 若 <c>action</c> 在注册之前就执行，它会先跑掉（见
/// <see cref="Effect_RunsTheActionInsideTheRegistration_SoARejectedContextLeavesNothingBehind"/>）。</item>
/// </list>
/// </remarks>
public sealed class ScopeLayersTests
{
    // ---- NamedEntries -------------------------------------------------------

    /// <summary>
    /// 同名诊断、查找、插入序、活迭代、精确幂等撤销，五件事必须在同一张表上同时成立。
    /// </summary>
    /// <remarks>
    /// 最容易被写错的是最后两行：<c>undoA(); insert('a', 3); undoA()</c> 之后
    /// <c>a</c> 必须是 <b>3</b>——撤销认的是"那一次插入的条目"，不是"名字为 a 的当前条目"。
    /// 用名字去认会让第二次 <c>undoA()</c> 把新插入的 3 也删掉。
    /// </remarks>
    [Fact]
    public void NamedEntries_OwnsDuplicateDiagnosticsLookupOrderLiveIterationAndExactIdempotentUndo()
    {
        var duplicate = new InvalidOperationException("caller duplicate");
        var asked = new List<string>();
        var entries = new NamedEntries<int>(name =>
        {
            asked.Add(name);
            return duplicate;
        });

        var undoA = entries.Insert("a", 1);

        using var values = entries.Values().GetEnumerator();
        Assert.True(values.MoveNext());
        Assert.Equal(1, values.Current);

        var undoB = entries.Insert("b", 2);

        // 活迭代：枚举器已经握在这一"代"上，之后插入的 b 照样看得见。
        Assert.True(values.MoveNext());
        Assert.Equal(2, values.Current);
        Assert.False(values.MoveNext());

        Assert.Equal(["a", "b"], entries.Keys());
        Assert.Equal(
            [new KeyValuePair<string, int>("a", 1), new KeyValuePair<string, int>("b", 2)],
            entries.Entries());

        Assert.True(entries.TryGet("a", out var a));
        Assert.Equal(1, a);
        Assert.False(entries.TryGet("missing", out _));
        Assert.True(entries.Has("b"));
        Assert.False(entries.Has("missing"));
        Assert.False(entries.IsEmpty);

        Assert.Same(duplicate, Assert.Throws<InvalidOperationException>(() => entries.Insert("a", 3)));
        Assert.Equal(["a"], asked);

        undoA();
        entries.Insert("a", 3);
        undoA();
        Assert.True(entries.TryGet("a", out var replacement));
        Assert.Equal(3, replacement);

        undoB();
        Assert.Equal([new KeyValuePair<string, int>("a", 3)], entries.Entries());
    }

    /// <summary>表被清空之后，旧枚举器必须自然结束——它属于上一"代"。</summary>
    /// <remarks>
    /// 判据不是"看不见新条目"这么弱：清空之后**又插进来**的条目也不该出现在旧枚举器里。
    /// 上游为此在清空时换了一个 <c>Map</c>；本仓换的是整个 <c>Generation</c>。
    /// 若只按"墓碑 + 活计数"实现、不换代，旧枚举器会顺着同一张列表继续读到 <c>replacement</c>。
    /// </remarks>
    [Fact]
    public void NamedEntries_StartsAFreshIteratorGenerationAfterTheTableDrains()
    {
        var entries = new NamedEntries<int>(name => new InvalidOperationException($"duplicate: {name}"));
        var undo = entries.Insert("first", 1);

        using var values = entries.Values().GetEnumerator();
        Assert.True(values.MoveNext());
        Assert.Equal(1, values.Current);

        undo();
        entries.Insert("replacement", 2);

        Assert.False(values.MoveNext());
        Assert.Equal([2], entries.Values());
    }

    // ---- AnonymousEntries --------------------------------------------------

    /// <summary>相等的值仍是两次注册；撤销只撤自己那一次。</summary>
    /// <remarks>
    /// 这条是"匿名"的全部意义。用值做字典键会把两个同值注册静默合并成一条，
    /// 于是撤销一次就两条都没了——而调用方只申请了一次撤销。
    /// </remarks>
    [Fact]
    public void AnonymousEntries_OwnsEqualValuesIndependently()
    {
        var entries = new AnonymousEntries<object>();
        var value = new object();

        var undoFirst = entries.Append(value);

        using var values = entries.Values().GetEnumerator();
        Assert.True(values.MoveNext());
        Assert.Same(value, values.Current);

        var undoSecond = entries.Append(value);

        Assert.True(values.MoveNext());
        Assert.Same(value, values.Current);
        Assert.False(values.MoveNext());

        Assert.Equal([value, value], entries.Values());

        undoFirst();
        undoFirst();
        Assert.Equal([value], entries.Values());

        undoSecond();
        Assert.True(entries.IsEmpty);
    }

    /// <summary>匿名表同样按"代"约束枚举器。</summary>
    [Fact]
    public void AnonymousEntries_StartsAFreshIteratorGenerationAfterTheTableDrains()
    {
        var entries = new AnonymousEntries<int>();
        var undo = entries.Append(1);

        using var values = entries.Values().GetEnumerator();
        Assert.True(values.MoveNext());
        Assert.Equal(1, values.Current);

        undo();
        entries.Append(2);

        Assert.False(values.MoveNext());
        Assert.Equal([2], entries.Values());
    }

    // ---- ScopedLayers ------------------------------------------------------

    /// <summary>全局层急建；读一律不建层；合并顺序是"全局在前、链上覆盖"。</summary>
    /// <remarks>
    /// 三个断言各挡住一个偷懒实现：<c>created == [null]</c> 挡住"全局层懒建"；
    /// <c>peek</c> 两次皆空挡住"读顺手建层"；合并序挡住"先看链再看全局"。
    /// </remarks>
    [Fact]
    public void ScopedLayers_ConstructsGlobalStateEagerly_WhileReadsStayNonCreating_AndMergeShadowsInOrder()
    {
        var created = new List<object?>();
        var layers = new ScopeLayers<TestLayer>(
            scope =>
            {
                created.Add(scope);
                return new TestLayer(scope);
            },
            () => { });

        var key = new object();

        layers.Global.Named.Insert("a", 1);
        layers.Global.Named.Insert("shared", 2);

        Assert.Equal(new object?[] { null }, created);
        Assert.Null(layers.Peek(null));
        Assert.Null(layers.Peek(key));
        Assert.Equal([("a", 1), ("shared", 2)], Pairs(layers.Merge(key, layer => layer.Named)));

        // 合并没有在聚合里留下任何作用域层。
        Assert.Equal(new object?[] { null }, created);
    }

    /// <summary>
    /// 可见性与所有权同源：同一个作用域上下文既决定"落在哪一层"，也决定"清理挂在谁身上"；
    /// 回收只在整层为空时发生。
    /// </summary>
    /// <remarks>
    /// 三次撤销的顺序是这条用例的关键：撤掉 <c>named</c> 之后层还在（<c>anonymous</c> 还活着），
    /// 撤掉 <c>tail</c> 之后层<b>仍然</b>在（同上），只有撤掉 <c>anonymous</c> 层才被摘掉。
    /// 若回收判据写成"我刚删的那张表空了"，第二次撤销就会把 'kept' 一起丢掉。
    /// </remarks>
    [Fact]
    public async Task ScopedLayers_UsesTheSameScopedContextForVisibilityAndOwnership_ReclaimingOnlyAnEmptyAggregate()
    {
        var ctx = new Context();
        var key = new object();
        var scope = await MintScopeAsync(ctx, key);

        var changes = 0;
        var created = new List<object?>();
        var layers = new ScopeLayers<TestLayer>(
            selected =>
            {
                created.Add(selected);
                return new TestLayer(selected);
            },
            () => changes++);

        layers.Global.Named.Insert("a", 1);
        layers.Global.Named.Insert("shared", 1);

        var removeNamed = layers.Effect(scope.Ctx, layer => layer.Named.Insert("shared", 2), "test.named", notify: false);
        var removeTail = layers.Effect(scope.Ctx, layer => layer.Named.Insert("c", 3), "test.tail", notify: false);
        var removeAnonymous = layers.Effect(scope.Ctx, layer => layer.Anonymous.Append("kept"), "test.anonymous", notify: false);

        Assert.Equal(new object?[] { null, key }, created);
        Assert.Equal([("a", 1), ("shared", 2), ("c", 3)], Pairs(layers.Merge(key, layer => layer.Named)));
        Assert.Equal(0, changes);

        removeNamed.Dispose();
        Assert.NotNull(layers.Peek(key));
        Assert.Equal([("a", 1), ("shared", 1), ("c", 3)], Pairs(layers.Merge(key, layer => layer.Named)));

        removeTail.Dispose();
        Assert.NotNull(layers.Peek(key));

        removeAnonymous.Dispose();
        Assert.Null(layers.Peek(key));

        await scope.DisposeAsync();
    }

    /// <summary>顺序是"变更 → 通知"；撤销时"撤销 → 通知"，且句柄幂等、标签穿到 cordis。</summary>
    /// <remarks>
    /// 上游的"通知"写在生成器最后一次 <c>yield</c> 之后——那个位置在建立期就跑完了，
    /// 不是销毁期。所以第一行断言就是 <c>['action', 'notify']</c>，调用一返回就已经是它。
    /// 本仓没有生成器，靠"<c>ctx.Effect</c> 同步执行 effect 体"拿到同样的时序。
    /// </remarks>
    [Fact]
    public void ScopedLayers_RunsActionThenNotification_ThenUndoThenNotification()
    {
        var ctx = new Context();
        var events = new List<string>();
        var layers = new ScopeLayers<TestLayer>(
            scope => new TestLayer(scope),
            () => events.Add("notify"));

        var handle = layers.Effect(
            ctx,
            layer =>
            {
                events.Add("action");
                var undo = layer.Named.Insert("x", 1);
                return () =>
                {
                    events.Add("undo");
                    undo();
                };
            },
            "store.order");

        Assert.Equal(["action", "notify"], events);
        Assert.Equal("store.order", handle.Label);

        handle.Dispose();
        handle.Dispose();

        Assert.Equal(["action", "notify", "undo", "notify"], events);
        Assert.True(layers.Global.IsEmpty());
    }

    /// <summary>
    /// 返回的就是 cordis 那个 effect 句柄本身——于是"重复销毁"与"句柄之后再销毁 fiber"
    /// 都只跑一次清理。
    /// </summary>
    /// <remarks>
    /// 这条替掉上游的 <c>expect(returned).toBe(rawDispose)</c>。身份本身在本仓观察不到
    /// （<see cref="Context"/> 不可 stub），但身份的两个后果可以：包一层自己的
    /// 布尔守卫也能让"两次 Dispose 只跑一次"，可它挡不住 fiber 卸载时的第二次清理。
    /// </remarks>
    [Fact]
    public async Task Effect_ReturnsTheContextEffectHandle_SoDoubleTeardownRunsOneUndo()
    {
        var ctx = new Context();
        var undos = 0;
        ScopeLayers<TestLayer>? layers = null;
        IEffectHandle? returned = null;

        var fiber = ctx.Plugin(new Plugin((inner, _) =>
        {
            layers = new ScopeLayers<TestLayer>(scope => new TestLayer(scope), () => { });
            returned = layers.Effect(
                inner,
                layer =>
                {
                    var undo = layer.Named.Insert("once", 1);
                    return () => undos++;
                },
                "store.identity");
            return Effect.None.Instance;
        }, "host"));

        await fiber.AwaitAsync();

        var handle = Assert.IsAssignableFrom<IEffectHandle>(returned);
        Assert.Equal("store.identity", handle.Label);
        Assert.Equal(0, undos);

        handle.Dispose();
        Assert.Equal(1, undos);

        await fiber.DisposeAsync();

        // fiber 卸载不会再跑一遍：句柄是它自己的，已经销毁过了。
        Assert.Equal(1, undos);
    }

    /// <summary>
    /// <c>action</c> 在**注册内部**执行：注册被拒时它一点都不该留下。
    /// </summary>
    /// <remarks>
    /// 上游用 <c>vi.fn</c> 替身断言 <c>action</c> 没被调用。本仓让 <c>ctx.effect</c>
    /// 当场拒（已销毁的 fiber 抛 <c>InactiveEffect</c>），于是"先跑 action 再注册"的实现
    /// 会在这里留下 <c>ran == true</c>。
    /// </remarks>
    [Fact]
    public async Task Effect_RunsTheActionInsideTheRegistration_SoARejectedContextLeavesNothingBehind()
    {
        var ctx = new Context();
        var fiber = ctx.Plugin(new Plugin(static (_, _) => Effect.None.Instance, "dead"));
        await fiber.AwaitAsync();
        await fiber.DisposeAsync();

        var layers = new ScopeLayers<TestLayer>(scope => new TestLayer(scope), () => { });
        var ran = false;

        var error = Assert.Throws<CordisException>(() => layers.Effect(
            fiber.Ctx,
            layer =>
            {
                ran = true;
                var undo = layer.Named.Insert("never", 1);
                return undo;
            },
            "store.rejected"));

        Assert.Equal(CordisErrorCode.InactiveEffect, error.Code);
        Assert.False(ran);
        Assert.True(layers.Global.IsEmpty());
    }

    /// <summary>
    /// 造层失败与变更失败都只清理"自己的空壳"；**已经存在的层一个条目都不能动**。
    /// </summary>
    /// <remarks>
    /// 最后一段是整条用例的目的：层里已经有 <c>kept</c> 时再失败一次，
    /// 若回收判据不区分"刚建出来的"与"本来就有的"，<c>kept</c> 会跟着被摘掉。
    /// </remarks>
    [Fact]
    public async Task ScopedLayers_CleansUpFailedFactoriesAndEmptyFailedActions_WithoutDiscardingAnExistingLayer()
    {
        var ctx = new Context();
        var key = new object();
        var scope = await MintScopeAsync(ctx, key);

        var failFactory = true;
        var layers = new ScopeLayers<TestLayer>(
            selected =>
            {
                if (selected is not null && failFactory)
                {
                    throw new InvalidOperationException("factory failed");
                }

                return new TestLayer(selected);
            },
            () => { });

        var factoryError = Assert.Throws<InvalidOperationException>(() => layers.Effect(
            scope.Ctx,
            layer => layer.Named.Insert("never", 1),
            "store.factory",
            notify: false));
        Assert.Equal("factory failed", factoryError.Message);
        Assert.Null(layers.Peek(key));

        failFactory = false;

        var actionError = Assert.Throws<InvalidOperationException>(() => layers.Effect(
            scope.Ctx,
            _ => throw new InvalidOperationException("action failed"),
            "store.action",
            notify: false));
        Assert.Equal("action failed", actionError.Message);
        Assert.Null(layers.Peek(key));

        var dispose = layers.Effect(
            scope.Ctx,
            layer => layer.Named.Insert("kept", 1),
            "store.kept",
            notify: false);

        var secondError = Assert.Throws<InvalidOperationException>(() => layers.Effect(
            scope.Ctx,
            _ => throw new InvalidOperationException("second action failed"),
            "store.existing-action",
            notify: false));
        Assert.Equal("second action failed", secondError.Message);

        Assert.True(layers.Peek(key)!.Named.TryGet("kept", out var kept));
        Assert.Equal(1, kept);

        dispose.Dispose();
        await scope.DisposeAsync();
    }

    /// <summary>
    /// 通知抛错必须把刚做的变更回滚掉，并且按"通知 → 撤销 → 通知"的顺序走完。
    /// </summary>
    /// <remarks>
    /// 上游靠生成器拿到这条：抛出发生在 <c>yield</c> 之后，cordis 会跑已 yield 的清理。
    /// 本仓 <see cref="Context.Effect"/> 一次性返回清理条目，所以
    /// <see cref="ScopeLayers{L}.Effect"/> 里那条 <c>catch</c> 必须显式
    /// <c>handle.Dispose()</c> 再重抛——否则表里留着一条没人认领的注册。
    /// 第二次 'notify' 来自清理条目自己（它也要通知），且此时不该再抛。
    /// </remarks>
    [Fact]
    public async Task ScopedLayers_RollsBackAScopedInsertion_WhenNotificationThrows()
    {
        var ctx = new Context();
        var key = new object();
        var scope = await MintScopeAsync(ctx, key);

        var events = new List<string>();
        var notifications = 0;
        var layers = new ScopeLayers<TestLayer>(
            selected => new TestLayer(selected),
            () =>
            {
                events.Add("notify");
                if (++notifications == 1)
                {
                    throw new InvalidOperationException("change failed");
                }
            });

        var error = Assert.Throws<InvalidOperationException>(() => layers.Effect(
            scope.Ctx,
            layer =>
            {
                var undo = layer.Named.Insert("rollback", 1);
                return () =>
                {
                    events.Add("undo");
                    undo();
                };
            },
            "store.rollback"));

        Assert.Equal("change failed", error.Message);
        Assert.Equal(["notify", "undo", "notify"], events);
        Assert.Null(layers.Peek(key));

        await scope.DisposeAsync();
    }

    // ---- 辅助 --------------------------------------------------------------

    /// <summary>在 <paramref name="ctx"/> 里挂一个宿主插件，并在它内部铸一个作用域。</summary>
    private static async Task<Scope> MintScopeAsync(Context ctx, object key)
    {
        Scope? scope = null;
        var fiber = ctx.Plugin(new Plugin((inner, _) =>
        {
            scope = Scope.Mint(inner, key);
            return Effect.None.Instance;
        }, "host"));

        await fiber.AwaitAsync();
        return Assert.IsType<Scope>(scope);
    }

    /// <summary>把合并结果摊成可比较的名值对序列。</summary>
    private static List<(string Name, int Value)> Pairs(System.Collections.Generic.OrderedDictionary<string, int> merged) =>
        [.. merged.Select(entry => (entry.Key, entry.Value))];

    /// <summary>上游 <c>store.spec.ts</c> 里的 <c>TestLayer</c>。</summary>
    private sealed class TestLayer(object? scope) : IScopeLayer
    {
        public NamedEntries<int> Named { get; } = new(name =>
            new InvalidOperationException($"{(scope is null ? "global" : "scoped")} duplicate: {name}"));

        public AnonymousEntries<string> Anonymous { get; } = new();

        public bool IsEmpty() => Named.IsEmpty && Anonymous.IsEmpty;
    }
}
