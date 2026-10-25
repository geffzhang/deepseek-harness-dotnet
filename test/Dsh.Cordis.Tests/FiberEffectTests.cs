namespace Dsh.Cordis.Tests;

using Dsh.Cordis;

/// <summary>
/// effect 的清理语义与 fiber 生命周期（判据③）。
/// </summary>
/// <remarks>
/// <para>
/// 判据③的原话是"effect 逆序回滚 + 失败不中断"。这两个词分属两个层级，
/// 混在一起谈就会实现成一条规则，而那样必定错掉一层：
/// </para>
/// <list type="bullet">
/// <item><description>
/// <b>同一个 effect 内部</b>：清理条目<b>逆序、串行</b>，且<b>首个失败即停</b>。
/// 停的理由是后续清理可能正依赖失败的那一步，继续跑只会制造一串误导性的二次错误。
/// </description></item>
/// <item><description>
/// <b>fiber 卸载时的多个 effect 之间</b>：<b>并发、失败互不影响</b>。
/// 一个组件有 bug 不该让整个应用卸不干净。
/// </description></item>
/// </list>
/// <para>
/// 两层语义相反是刻意的，不是不一致。下面的用例分别钉住它们，避免将来"统一一下"。
/// </para>
/// </remarks>
public sealed class FiberEffectTests
{
    [Fact]
    public async Task Effect_WhenDisposed_ShouldRunDisposersInReverseOrder()
    {
        var ctx = new Context();
        var order = new List<string>();

        var handle = ctx.Effect(
            () => new Effect.Disposers(
            [
                () =>
                {
                    order.Add("first");
                    return ValueTask.CompletedTask;
                },
                () =>
                {
                    order.Add("second");
                    return ValueTask.CompletedTask;
                },
                () =>
                {
                    order.Add("third");
                    return ValueTask.CompletedTask;
                },
            ]),
            "ordered");

        await handle.DisposeAsync();

        // 后注册的先清理：监听器依赖服务、定时器依赖监听器，都是这个方向。
        Assert.Equal(new[] { "third", "second", "first" }, order);
    }

    [Fact]
    public async Task Effect_WhenADisposerThrows_ShouldStopTheRemainingOnes()
    {
        var ctx = new Context();
        var order = new List<string>();

        var handle = ctx.Effect(
            () => new Effect.Disposers(
            [
                () =>
                {
                    order.Add("oldest");
                    return ValueTask.CompletedTask;
                },
                () =>
                {
                    order.Add("middle");
                    return ValueTask.CompletedTask;
                },
                () =>
                {
                    order.Add("newest");
                    throw new InvalidOperationException("cleanup failed");
                },
            ]),
            "failing");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await handle.DisposeAsync());

        Assert.Equal("cleanup failed", error.Message);

        // 逆序执行：newest 先炸 → middle 与 oldest 都不再执行。
        // 继续跑只会制造二次错误，把真正的原因埋掉。
        Assert.Equal(new[] { "newest" }, order);
    }

    [Fact]
    public async Task Effect_WhenDisposedTwice_ShouldRunDisposersOnlyOnce()
    {
        var ctx = new Context();
        var count = 0;

        var handle = ctx.Effect(
            () => new Effect.Disposer(() =>
            {
                count++;
                return ValueTask.CompletedTask;
            }),
            "single");

        await handle.DisposeAsync();
        await handle.DisposeAsync();

        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Effect_WhenAsyncDisposer_ShouldBeAwaited()
    {
        var ctx = new Context();
        var finished = false;

        var handle = ctx.Effect(
            () => new Effect.Disposer(async () =>
            {
                await Task.Yield();
                finished = true;
            }),
            "async");

        await handle.DisposeAsync();

        // 不等异步清理就跑下一步，会出现"上一步还在写、下一步已经删"的经典竞态。
        Assert.True(finished);
    }

    [Fact]
    public async Task Unload_WhenOneEffectCleanupThrows_ShouldStillCleanTheOthers()
    {
        var ctx = new Context();
        var goodCleaned = false;

        var plugin = new Plugin(
            (pluginCtx, _) =>
            {
                pluginCtx.Effect(
                    () => new Effect.Disposer(() => throw new InvalidOperationException("bad cleanup")),
                    "bad");
                pluginCtx.Effect(
                    () => new Effect.Disposer(() =>
                    {
                        goodCleaned = true;
                        return ValueTask.CompletedTask;
                    }),
                    "good");
                return Effect.None.Instance;
            },
            name: "mixed-cleanup");

        var fiber = ctx.Plugin(plugin);
        await fiber.AwaitAsync();

        await fiber.DisposeAsync();

        // 跨 effect：一个失败不中断其它——否则"一个组件有 bug"会升级成"整个应用卸不干净"。
        Assert.True(goodCleaned);

        // 但失败不能静默消失，否则"测试全绿"只是错误被吞掉。
        Assert.Contains(ctx.Logger.Errors, entry => entry.Error is InvalidOperationException { Message: "bad cleanup" });
    }

    [Fact]
    public async Task Effect_WhenFiberIsDisposed_ShouldThrowInactiveEffect()
    {
        var ctx = new Context();
        var plugin = new Plugin((_, _) => Effect.None.Instance, name: "throwaway");
        var fiber = ctx.Plugin(plugin);

        await fiber.DisposeAsync();

        var error = Assert.Throws<CordisException>(() => fiber.Effect(() => Effect.None.Instance));

        Assert.Equal(CordisErrorCode.InactiveEffect, error.Code);
        Assert.Equal("cannot create effect on inactive context", error.Message);
    }

    [Fact]
    public async Task Fiber_WhenPluginBodyThrows_ShouldEndInFailedStateAndSurfaceTheError()
    {
        var ctx = new Context();
        var plugin = new Plugin(
            (_, _) => throw new InvalidOperationException("startup failed"),
            name: "exploding");

        var fiber = ctx.Plugin(plugin);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => fiber.AwaitAsync());

        Assert.Equal("startup failed", error.Message);
        Assert.Equal(FiberState.Failed, fiber.State);

        // 失败必须留下痕迹：状态之外还要有一条日志，否则只看状态分不清"没跑"与"跑炸了"。
        Assert.Contains(ctx.Logger.Errors, entry => entry.Error is InvalidOperationException);
    }

    [Fact]
    public async Task Fiber_WhenDisposed_ShouldBecomeDisposedAndClearUid()
    {
        var ctx = new Context();
        var plugin = new Plugin((_, _) => Effect.None.Instance, name: "disposable");
        var fiber = ctx.Plugin(plugin);

        Assert.NotNull(fiber.Uid);

        await fiber.DisposeAsync();

        Assert.Null(fiber.Uid);
        Assert.Equal(FiberState.Disposed, fiber.State);
    }

    [Fact]
    public async Task Fiber_WhenStateChanges_ShouldEmitInternalStatusWithThePreviousState()
    {
        var ctx = new Context();
        var transitions = new List<(FiberState Current, FiberState Previous)>();

        // 事件签名是 (fiber, 旧状态)——当前状态要从 fiber 上读，参数里只有旧值。
        ctx.On("internal/status", args =>
        {
            var fiberState = ((Fiber)args[0]!).State;
            var previous = (FiberState)args[1]!;
            lock (transitions)
            {
                transitions.Add((fiberState, previous));
            }

            return null;
        });

        var plugin = new Plugin((_, _) => Effect.None.Instance, name: "status");
        var fiber = ctx.Plugin(plugin);
        await fiber.AwaitAsync();

        Assert.Contains(transitions, pair => pair.Current == FiberState.Active && pair.Previous == FiberState.Loading);
    }

    [Fact]
    public async Task Fiber_WhenSamePluginLoadedTwice_ShouldKeepRuntimeUntilTheLastOneGoes()
    {
        var ctx = new Context();
        var started = 0;
        var callback = new PluginCallback((_, _) =>
        {
            started++;
            return Effect.None.Instance;
        });

        var plugin = new Plugin(callback, name: "shared");
        var first = ctx.Plugin(plugin);
        var second = ctx.Plugin(plugin);
        await first.AwaitAsync();
        await second.AwaitAsync();

        Assert.Equal(2, started);
        Assert.Single(ctx.Registry.Values());

        await first.DisposeAsync();

        // 还有第二个活着，插件不能从 registry 里消失——否则剩下那个成了孤儿。
        Assert.Single(ctx.Registry.Values());

        await second.DisposeAsync();
        Assert.Empty(ctx.Registry.Values());
    }

    [Fact]
    public void DisposableList_WhenCleared_ShouldReturnReversedSnapshot()
    {
        var list = new DisposableList<object>();
        var a = new object();
        var b = new object();
        var c = new object();
        list.Push(a);
        list.Push(b);
        list.Push(c);

        var snapshot = list.Clear();

        // 逆序快照是契约：fiber 卸载时"后注册的先清理"全靠它。
        Assert.Equal(new[] { c, b, a }, snapshot);
        Assert.Equal(0, list.Count);
    }
}
