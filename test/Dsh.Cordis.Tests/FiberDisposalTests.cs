namespace Dsh.Cordis.Tests;

using Dsh.Cordis;

/// <summary>
/// 销毁一个 fiber 必须在有界时间内收敛（§227）。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>fiber.dispose</c> 在根 fiber 上就是 <c>restart()</c>（<c>vendor/cordis/src/fiber.ts:331</c>），
/// 所以"销毁"在这条链上是<b>卸载 + 重新加载</b>两跳。这里不判重启干了什么，
/// 只判一件更硬的事：<b>它得停下来</b>。
/// </para>
/// <para>
/// 为什么判"停下来"而不是判某个状态：<see cref="Fiber.Inertia"/> 的赋值与迁移体的收尾之间有一个窗口——
/// <c>Inertia = ReloadAsync()</c> 里那次 <c>await Task.Yield()</c> 只把<b>方法体</b>推到线程池，
/// 并不保证它晚于<b>赋值</b>落地。池子里有闲置线程时，迁移体会先跑完（收尾把指针清空），
/// 赋值随后又把那个<b>已完成</b>的任务写回指针；于是 <c>AwaitAsync</c> 的
/// <c>while (Inertia is { } waiting) await waiting</c> 每轮都立即返回 ⇒ 原地空转，
/// 进程零进度、CPU 打满、没有汇总行。
/// </para>
/// <para>
/// 这是窗口问题，单次几乎撞不上，所以这里把同一个动作重复很多遍把它放大；
/// 每遍都包一个有界等待，撞上就是一条 <c>[FAIL]</c>，而不是整份跑不完。
/// </para>
/// <para>
/// <b>调用必须扔到线程池上。</b> 空转发生在 <c>AwaitAsync</c> 的循环里，而它是被
/// <c>DisposeAsync</c> <b>同步</b>调用进去的——在测试自己的线程上调，<c>DisposeAsync</c>
/// 连任务都返回不出来，外面的有界等待根本没有可以包住的东西（第一次试验就是这样把
/// 整个测试进程卡在 <c>Starting:</c> 的）。扔到池上之后，空转只会烧掉一个后台线程，
/// 判据照常超时变红。
/// </para>
/// </remarks>
public sealed class FiberDisposalTests
{
    /// <summary>单次销毁允许花的时间。远大于正常耗时（亚毫秒），只用来把"空转"变成红灯。</summary>
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task DisposingARootFiberSettlesWithinABoundedTime()
    {
        var ctx = new Context();

        for (var round = 0; round < 400; round++)
        {
            await Task.Run(() => ctx.Fiber.DisposeAsync()).WaitAsync(Bound);

            // **每轮都判**：`DisposeAsync` 的契约是"等迁移跑完才返回"，所以它一返回指针就必须是空的。
            // 只在最后判一次是不够的——"提前返回、下一轮又把那截没跑完的卸载盖过去"照样能混到结尾。
            Assert.Null(ctx.Fiber.Inertia);
        }

        // ⚠️ 这里**不判** `State`：陈旧指针那一格里，迁移体早已跑完，是外层那句
        // `State = …` 随后把它盖回中途态（`C337`，另一件事）。判 State 会让这条判据
        // 在"空转被修好、状态还落后"的时候变红，那会把两个缺陷搅成一条。
    }

    [Fact]
    public async Task DisposingAChildFiberSettlesWithinABoundedTime()
    {
        var ctx = new Context();
        var plugin = new Plugin(
            (pluginCtx, _) =>
            {
                pluginCtx.Effect(() => new Effect.Disposer(() => ValueTask.CompletedTask), "noop");
                return Effect.None.Instance;
            },
            name: "round-trip");

        for (var round = 0; round < 400; round++)
        {
            var fiber = ctx.Plugin(plugin);
            await Task.Run(fiber.AwaitAsync).WaitAsync(Bound);
            await Task.Run(() => fiber.DisposeAsync()).WaitAsync(Bound);
            Assert.Null(fiber.Inertia);
        }
    }

    [Fact]
    public async Task DisposingAPendingFiberThatAlreadyOwnsEffectsSettlesWithinABoundedTime()
    {
        var ctx = new Context();
        var cleaned = false;

        // 上游 `fiber.ts:277-286` 的注释点明了这一格：**PENDING 的 fiber 可能已经持有 effect**
        //（由 `internal/plugin` 的观察者注册）。它的 epoch 还是 INACTIVE，`_setEpoch` 没有迁移
        // 可驱动，所以 `TeardownAsync` 里那段显式卸载是它唯一的出口——少了它，那条 effect
        // 永远不会被卸，而"销毁完成"这句话就变成了假话。
        ctx.On("internal/plugin", args =>
        {
            var fiber = (Fiber)args[0]!;
            if (fiber.Runtime is null
                || !string.Equals(fiber.Runtime.Name, "pending", StringComparison.Ordinal))
            {
                return null;
            }

            fiber.Ctx.Effect(
                () => new Effect.Disposer(() =>
                {
                    cleaned = true;
                    return ValueTask.CompletedTask;
                }),
                "observer");
            return null;
        });

        // 依赖一个谁都不提供的服务 ⇒ 这个 fiber 停在 PENDING，插件体一次都不会跑。
        var plugin = new Plugin(
            (_, _) => Effect.None.Instance,
            name: "pending",
            inject: new Dictionary<string, object?>(StringComparer.Ordinal) { ["neverProvided"] = null });

        for (var round = 0; round < 400; round++)
        {
            cleaned = false;
            var fiber = ctx.Plugin(plugin);

            // 前置必须成立，否则这一条测的就不是 PENDING 那条路径了。
            Assert.Equal(FiberState.Pending, fiber.State);

            await Task.Run(() => fiber.DisposeAsync()).WaitAsync(Bound);

            Assert.True(cleaned);
            Assert.Null(fiber.Inertia);
        }
    }

    /// <summary>
    /// 指针陈旧时<b>重启必须照样真的重启</b>（§227）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这是"空转被修好"之后露出来的第二层：<c>SetEpoch</c> 与 <c>TeardownAsync</c> 都用
    /// "已有迁移在跑就让它接管"来避免并发迁移，而<b>陈旧指针会骗过这道早退</b> ⇒ 该发生的
    /// 卸载/加载一次都不发生，且不抛异常。表现是"重启成功返回、插件体没重跑"。
    /// </para>
    /// <para>
    /// <b>为什么这里伪造指针而不是靠运气撞。</b> 真实窗口（迁移体抢在赋值之前跑完）单次概率约
    /// 百分之一二，靠连跑撞它就不是判据而是抽签。指针本身是可写的内部成员，把"竞争之后的状态"
    /// 直接摆出来，判据就变成确定性的——<b>它判的是"陈旧指针下契约仍然成立"，不是"竞争会发生"</b>。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RestartingAFiberWhosePointerIsStaleStillReloadsThePlugin()
    {
        var ctx = new Context();
        var seen = new List<string?>();
        var plugin = new Plugin(
            (pluginCtx, _) =>
            {
                seen.Add(pluginCtx.GetService("store") as string);
                return Effect.None.Instance;
            },
            name: "consumer",
            inject: new Dictionary<string, object?>(StringComparer.Ordinal) { ["store"] = null });

        ctx.Provide("store", "S1");
        var fiber = ctx.Plugin(plugin);
        await fiber.AwaitAsync();
        Assert.Equal(new[] { "S1" }, seen);

        // 伪造 `C320` 竞争之后的那个状态：指针指着一个已经跑完的迁移。
        fiber.Inertia = Task.CompletedTask;

        // **必须扔到线程池**：回归（早退被骗过）之后 `RestartAsync` 会在 `AwaitAsync` 的循环里
        // 同步空转，连 Task 都返回不出来，`.WaitAsync` 就没有可以包住的东西。
        await Task.Run(fiber.RestartAsync).WaitAsync(Bound);

        // 重启的契约是"卸载 + 用当前配置重新加载"——插件体必须再跑一次。
        Assert.Equal(new[] { "S1", "S1" }, seen);
        Assert.Null(fiber.Inertia);
    }

    /// <summary>
    /// 指针陈旧时，<b>PENDING 但已持有 effect</b> 的 fiber 销毁后那两个 effect 必须真的卸掉（§227）。
    /// </summary>
    /// <remarks>
    /// <c>TeardownAsync</c> 里那段显式卸载有一个 <c>if</c> 前置："没有迁移在跑才需要显式卸"。
    /// 陈旧指针会让这个前置判错方向 ⇒ 跳过卸载，而 epoch 仍是 INACTIVE，没有任何别的路径会补上
    /// ⇒ "销毁完成"变成假话。与上一条同一个因，观察面不同（那边是"少了加载"，这边是"少了卸载"）。
    /// </remarks>
    [Fact]
    public async Task DisposingAPendingFiberWhosePointerIsStaleStillUnloadsItsEffects()
    {
        var ctx = new Context();
        var cleaned = false;

        ctx.On("internal/plugin", args =>
        {
            var fiber = (Fiber)args[0]!;
            if (fiber.Runtime is null
                || !string.Equals(fiber.Runtime.Name, "pending", StringComparison.Ordinal))
            {
                return null;
            }

            fiber.Ctx.Effect(
                () => new Effect.Disposer(() =>
                {
                    cleaned = true;
                    return ValueTask.CompletedTask;
                }),
                "observer");
            return null;
        });

        var plugin = new Plugin(
            (_, _) => Effect.None.Instance,
            name: "pending",
            inject: new Dictionary<string, object?>(StringComparer.Ordinal) { ["neverProvided"] = null });

        var pending = ctx.Plugin(plugin);
        Assert.Equal(FiberState.Pending, pending.State);

        // 同上一格：伪造"上一次迁移跑完了、赋值才落地"留下的那个指针。
        pending.Inertia = Task.CompletedTask;

        await Task.Run(() => pending.DisposeAsync()).WaitAsync(Bound);

        Assert.True(cleaned);
        Assert.Null(pending.Inertia);
    }
}
