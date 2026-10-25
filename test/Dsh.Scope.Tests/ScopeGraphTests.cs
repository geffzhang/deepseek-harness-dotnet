namespace Dsh.Scope.Tests;

using Dsh.Cordis;

/// <summary>作用域原语：上下文标签、父子链、路由载体。</summary>
/// <remarks>
/// <para>
/// 判据是上游 <c>scope.spec.ts</c>（222 行）。**分发那一侧的写法不同，语义逐条对上**：
/// 上游是 <c>ctx.emit(carrier, 'e', …)</c>，本仓是 <c>ctx.Filtered(carrier.Admits).Emit('e', …)</c>。
/// 差别只在"过滤器挂在哪"（见 <see cref="Context.Filtered"/> 的说明），
/// 而"哪些监听器收得到"这个可观察行为完全一致。
/// </para>
/// <para>
/// 两条上游用例在本仓不可表达，都用代偿断言而不是删掉：见
/// <c>Dsh.Scope.Tests.csproj</c> 的注释。
/// </para>
/// </remarks>
public sealed class ScopeGraphTests
{
    private static readonly object OuterKey = new Marker("outer");
    private static readonly object InnerKey = new Marker("inner");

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

    /// <summary>按上游 <c>ctx.emit(carrier, …)</c> 的语义分发：先造带过滤器的上下文，再发。</summary>
    private static void Emit(Context ctx, ScopedCarrier carrier, string name, params object?[] args) =>
        ctx.Filtered(carrier.Admits).Emit(name, args);

    // ---- createScope --------------------------------------------------------

    [Fact]
    public async Task Mint_TagsContextsAndDerivedContexts_WithTheNearestTagWinning()
    {
        var ctx = new Context();
        var outer = await MintScopeAsync(ctx, OuterKey);
        var inner = Scope.Mint(outer.Ctx, InnerKey);

        Assert.Null(ScopeGraph.Of(ctx));
        Assert.Same(OuterKey, ScopeGraph.Of(outer.Ctx));
        // 派生上下文继承最近的标签——本仓靠父链走，不是原型链。
        Assert.Same(OuterKey, ScopeGraph.Of(outer.Ctx.Extend()));
        Assert.Same(InnerKey, ScopeGraph.Of(inner.Ctx));

        await inner.DisposeAsync();
        await outer.DisposeAsync();
    }

    [Fact]
    public async Task Mint_IsUsableSynchronouslyBeforeTheBackingFiberActivates()
    {
        var ctx = new Context();
        var events = new List<string>();
        Scope? scope = null;

        await ctx.Plugin(new Plugin((inner, _) =>
        {
            scope = Scope.Mint(inner, new Marker("sync"));
            scope.Ctx.Effect(
                () => new Effect.Disposer(() =>
                {
                    events.Add("disposed");
                    return ValueTask.CompletedTask;
                }),
                "probe");
            events.Add("registered");
            return Effect.None.Instance;
        }, "host")).AwaitAsync();

        Assert.Equal(["registered"], events);

        await Assert.IsType<Scope>(scope).DisposeAsync();
        Assert.Equal(["registered", "disposed"], events);
    }

    [Fact]
    public async Task Dispose_QuiescesAcrossRepeatAndRawDisposerFirstCalls()
    {
        var ctx = new Context();
        var scope = await MintScopeAsync(ctx, new Marker("quiescence"));
        var gate = new TaskCompletionSource();
        var finished = false;

        scope.Ctx.Effect(
            () => new Effect.Disposer(async () =>
            {
                await gate.Task;
                finished = true;
            }),
            "gate");

        // 先认领原始清理器，再调公开的 DisposeAsync：两条路必须等同一份静默。
        var raw = scope.RawDispose().AsTask();
        var publicDispose = scope.DisposeAsync();
        await Task.Yield();
        Assert.False(finished);

        gate.SetResult();
        await Task.WhenAll(raw, publicDispose, scope.DisposeAsync());
        Assert.True(finished);
    }

    [Fact]
    public async Task RawDispose_IsYieldableInAnOrderedCompositeTeardown()
    {
        var ctx = new Context();
        var order = new List<string>();
        IEffectHandle? composite = null;

        await ctx.Plugin(new Plugin((inner, _) =>
        {
            composite = inner.Effect(
                () =>
                {
                    var scope = Scope.Mint(inner, new Marker("nested"));
                    scope.Ctx.Effect(
                        () => new Effect.Disposer(() =>
                        {
                            order.Add("scope");
                            return ValueTask.CompletedTask;
                        }),
                        "scope-owned");

                    return new Effect.Disposers(
                    [
                        () =>
                        {
                            order.Add("outer");
                            return ValueTask.CompletedTask;
                        },
                        scope.RawDispose,
                        () =>
                        {
                            order.Add("inner");
                            return ValueTask.CompletedTask;
                        },
                    ]);
                },
                "composite");

            return Effect.None.Instance;
        }, "host")).AwaitAsync();

        Assert.NotNull(composite);
        await composite.DisposeAsync();

        // 复合 effect 的清理按产出顺序**逆序**跑：inner → scope → outer。
        Assert.Equal(["inner", "scope", "outer"], order);
    }

    // ---- scopeTarget -------------------------------------------------------

    [Fact]
    public async Task Target_RoutesScopedListenersByKey_WhileUntaggedListenersStayGlobal()
    {
        var ctx = new Context();
        var keyA = new Marker("A");
        var keyB = new Marker("B");
        var scopeA = await MintScopeAsync(ctx, keyA);
        var scopeB = await MintScopeAsync(ctx, keyB);
        var heard = new List<string>();

        ctx.On("scope-test/ping", args =>
        {
            heard.Add($"global:{args[0]}");
            return null;
        });
        scopeA.Ctx.On("scope-test/ping", args =>
        {
            heard.Add($"A:{args[0]}");
            return null;
        });
        scopeB.Ctx.On("scope-test/ping", args =>
        {
            heard.Add($"B:{args[0]}");
            return null;
        });

        Emit(ctx, ScopedCarrier.Target(ctx, keyA), "scope-test/ping", "a");
        Emit(ctx, ScopedCarrier.Target(ctx, keyB), "scope-test/ping", "b");
        Emit(ctx, ScopedCarrier.Target(ctx, null), "scope-test/ping", "none");

        Assert.Equal(["global:a", "A:a", "global:b", "B:b", "global:none"], heard);

        await scopeA.DisposeAsync();
        await scopeB.DisposeAsync();
    }

    [Fact]
    public async Task Target_PreservesTheReceiverOwnFilter()
    {
        var ctx = new Context();
        var scope = await MintScopeAsync(ctx, new Marker("A"));
        var heard = new List<string>();

        ctx.On("scope-test/ping", args =>
        {
            heard.Add($"global:{args[0]}");
            return null;
        });
        scope.Ctx.On("scope-test/ping", args =>
        {
            heard.Add($"A:{args[0]}");
            return null;
        });

        // 接收者自己也能拒收——本仓用一个一成员接口表达上游的 `base[Context.filter]`。
        var vetoing = new VetoingReceiver();
        Emit(ctx, ScopedCarrier.Target(vetoing, new Marker("A")), "scope-test/ping", "vetoed");

        Assert.Empty(heard);
        Assert.True(vetoing.WasAsked);

        await scope.DisposeAsync();
    }

    [Fact]
    public async Task GlobalListeners_RetainCordisGlobalSemantics()
    {
        var ctx = new Context();
        var scope = await MintScopeAsync(ctx, new Marker("A"));
        var heard = new List<string>();

        scope.Ctx.On(
            "scope-test/ping",
            args =>
            {
                heard.Add((string)args[0]!);
                return null;
            },
            global: true);

        Emit(ctx, ScopedCarrier.Target(ctx, new Marker("other")), "scope-test/ping", "foreign");
        Emit(ctx, ScopedCarrier.Target(ctx, null), "scope-test/ping", "none");

        Assert.Equal(["foreign", "none"], heard);
        await scope.DisposeAsync();
    }

    [Fact]
    public void Carrier_IsOpaqueAndSeparatelyTracked()
    {
        var key = new Marker("key");
        var subject = new Subject();

        var carrier = ScopedCarrier.Target(subject, key);

        Assert.True(ScopedCarrier.IsCarrier(carrier));
        Assert.Same(key, ScopedCarrier.CarrierKeyOf(carrier));
        Assert.False(ScopedCarrier.IsCarrier(subject));
        Assert.Null(ScopedCarrier.CarrierKeyOf(subject));
        // 载体不暴露被路由对象的属性——它不是代理。
        Assert.Null(typeof(ScopedCarrier).GetProperty(nameof(Subject.Value)));
        Assert.True(carrier.HasKey);
        Assert.False(ScopedCarrier.Target(subject, null).HasKey);
    }

    // ---- 父链 --------------------------------------------------------------

    [Fact]
    public async Task ParentChain_LinksAtMintWalksToTheRootAndRejectsCycles()
    {
        var ctx = new Context();
        var preset = new Marker("preset");
        var agent = new Marker("agent");

        await Scope.Mint(ctx, preset).DisposeAsync();
        await Scope.Mint(ctx, agent, preset).DisposeAsync();

        Assert.Same(preset, ScopeGraph.ParentOf(agent));
        Assert.Null(ScopeGraph.ParentOf(preset));
        Assert.Equal([agent, preset], ScopeGraph.ChainOf(agent));
        Assert.Empty(ScopeGraph.ChainOf(null));
        Assert.Contains(
            "cycle",
            Assert.Throws<InvalidOperationException>(() => ScopeGraph.Bind(preset, agent)).Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "cycle",
            Assert.Throws<InvalidOperationException>(() => ScopeGraph.Bind(preset, preset)).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rebinding_HappensOnlyThroughTheBindingHeldByTheOriginalBinder()
    {
        var ctx = new Context();
        var presetA = new Marker("a");
        var presetB = new Marker("b");
        var agent = new Marker("agent");

        await Scope.Mint(ctx, presetA).DisposeAsync();
        await Scope.Mint(ctx, presetB).DisposeAsync();
        var binding = ScopeGraph.Bind(agent, presetA);
        await Scope.Mint(ctx, agent).DisposeAsync();

        Assert.Contains(
            "already bound",
            Assert.Throws<InvalidOperationException>(() => ScopeGraph.Bind(agent, presetB)).Message,
            StringComparison.Ordinal);

        binding.Rebind(presetB);
        Assert.Equal([agent, presetB], ScopeGraph.ChainOf(agent));

        // 重挂保留环路检查：父不能领养自己的祖先。
        var child = new Marker("child");
        ScopeGraph.Bind(child, agent);
        Assert.Contains(
            "cycle",
            Assert.Throws<InvalidOperationException>(() => binding.Rebind(child)).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void AnAncestorTaggedListenerHearsADescendantDispatch_NeverTheReverse()
    {
        var ctx = new Context();
        var preset = new Marker("preset");
        var agent = new Marker("agent");
        var other = new Marker("other-preset");

        var presetScope = Scope.Mint(ctx, preset);
        var agentScope = Scope.Mint(ctx, agent, preset);
        var otherScope = Scope.Mint(ctx, other);
        var seen = new List<string>();

        ctx.On("probe/event", _ =>
        {
            seen.Add("untagged");
            return null;
        });
        presetScope.Ctx.On("probe/event", _ =>
        {
            seen.Add("preset");
            return null;
        });
        agentScope.Ctx.On("probe/event", _ =>
        {
            seen.Add("agent");
            return null;
        });
        otherScope.Ctx.On("probe/event", _ =>
        {
            seen.Add("other");
            return null;
        });

        // 派发到 AGENT 键：它自己与它的祖先都收得到；同级根收不到。
        Emit(ctx, ScopedCarrier.Target(new object(), agent), "probe/event");
        seen.Sort(StringComparer.Ordinal);
        Assert.Equal(["agent", "preset", "untagged"], seen);

        // 派发到 PRESET 键：标在 agent 上的监听器在派发键**之下**，继续被排除。
        seen.Clear();
        Emit(ctx, ScopedCarrier.Target(new object(), preset), "probe/event");
        seen.Sort(StringComparer.Ordinal);
        Assert.Equal(["preset", "untagged"], seen);
    }

    /// <summary>一个按身份比较的标记对象（匿名类型有值相等，会掩盖"引用比"的错误）。</summary>
    private sealed class Marker(string name)
    {
        public override string ToString() => name;
    }

    /// <summary>一个自己会拒收的接收者。</summary>
    private sealed class VetoingReceiver : IEventReceiverFilter
    {
        public bool WasAsked { get; private set; }

        public bool Admits(Context listenerContext)
        {
            WasAsked = true;
            return false;
        }
    }

    /// <summary>一个普通对象，用来钉住"载体不暴露它的属性"。</summary>
    private sealed class Subject
    {
        public int Value => 1;
    }
}
