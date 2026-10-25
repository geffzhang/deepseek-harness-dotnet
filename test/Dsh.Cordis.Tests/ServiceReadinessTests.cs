namespace Dsh.Cordis.Tests;

using Dsh.Cordis;

/// <summary>
/// 服务就绪时序（判据④ 的前半）。
/// </summary>
/// <remarks>
/// <para>
/// 要验的不是"能 provide / 能 get"，而是<b>时序</b>：
/// 依赖没到齐时插件体<b>不许跑</b>；到齐了才跑；撤走了要退回未就绪并清理。
/// </para>
/// <para>
/// 为什么"不许跑"这么重要：插件体一旦跑过再回滚，副作用（读过文件、发过请求、注册过全局）就已经发生了。
/// 一个"先跑起来再补救"的依赖系统，在真机上表现为启动顺序敏感——而启动顺序恰恰是最不该被业务感知的东西。
/// </para>
/// </remarks>
public sealed class ServiceReadinessTests
{
    private static IReadOnlyDictionary<string, object?> DependsOn(string name) =>
        new Dictionary<string, object?>(StringComparer.Ordinal) { [name] = null };

    [Fact]
    public async Task Plugin_WhenInjectedServiceIsMissing_ShouldStayPendingAndNeverRun()
    {
        var ctx = new Context();
        var ran = false;
        var callback = new PluginCallback((_, _) =>
        {
            ran = true;
            return Effect.None.Instance;
        });

        var fiber = ctx.Inject(DependsOn("store"), callback, "consumer");
        await fiber.AwaitAsync();

        Assert.False(ran);
        Assert.Equal(FiberState.Pending, fiber.State);
    }

    [Fact]
    public async Task Plugin_WhenInjectedServiceAppears_ShouldLoadWithTheProvidedValue()
    {
        var ctx = new Context();
        var seen = new List<string?>();
        var callback = new PluginCallback((pluginCtx, _) =>
        {
            seen.Add(pluginCtx.GetService("store") as string);
            return Effect.None.Instance;
        });

        var fiber = ctx.Inject(DependsOn("store"), callback, "consumer");
        await fiber.AwaitAsync();
        Assert.Empty(seen);

        ctx.Provide("store", "S1");
        await fiber.AwaitAsync();

        Assert.Equal(FiberState.Active, fiber.State);
        Assert.Equal(new[] { "S1" }, seen);
    }

    [Fact]
    public async Task Plugin_WhenInjectedServiceIsWithdrawn_ShouldUnloadBackToPending()
    {
        var ctx = new Context();
        var log = new List<string>();
        var callback = new PluginCallback((pluginCtx, _) =>
        {
            log.Add("load:" + pluginCtx.GetService("store"));
            return new Effect.Disposer(() =>
            {
                log.Add("unload");
                return ValueTask.CompletedTask;
            });
        });

        var fiber = ctx.Inject(DependsOn("store"), callback, "consumer");
        var provide = ctx.Provide("store", "S1");

        await fiber.AwaitAsync();
        Assert.Equal(FiberState.Active, fiber.State);

        await provide.DisposeAsync();

        // 依赖消失后必须<b>真的</b>卸载并回到 PENDING，而不是"留在 ACTIVE 但读不到服务"。
        Assert.Equal(FiberState.Pending, fiber.State);
        Assert.Equal(new[] { "load:S1", "unload" }, log);
    }

    [Fact]
    public async Task Plugin_WhenProvidedValueIsReplaced_ShouldReloadWithTheNewValue()
    {
        var ctx = new Context();
        var seen = new List<string?>();
        var callback = new PluginCallback((pluginCtx, _) =>
        {
            seen.Add(pluginCtx.GetService("store") as string);
            return Effect.None.Instance;
        });

        var fiber = ctx.Inject(DependsOn("store"), callback, "consumer");
        ctx.Provide("store", "S1");
        await fiber.AwaitAsync();

        ctx.SetService("store", "S2");
        await fiber.RestartAsync();

        Assert.Equal(new[] { "S1", "S2" }, seen);
    }

    [Fact]
    public async Task Plugin_WhenAvailabilityCheckFails_ShouldRemainPendingUntilItPasses()
    {
        var ctx = new Context();
        var available = false;
        var ran = false;
        var callback = new PluginCallback((_, _) =>
        {
            ran = true;
            return Effect.None.Instance;
        });

        var fiber = ctx.Inject(DependsOn("store"), callback, "consumer");
        ctx.Provide("store", "S1", _ => available);
        await fiber.AwaitAsync();

        // 提供了但"不可用"：依赖者不该加载。这与"没提供"是两件事，
        // 但结果必须一样——否则半个服务被用上的 bug 会从这里冒出来。
        Assert.False(ran);
        Assert.Equal(FiberState.Pending, fiber.State);

        available = true;
        ctx.Reflect.Notify(ctx, ["store"]);
        await fiber.AwaitAsync();

        Assert.True(ran);
        Assert.Equal(FiberState.Active, fiber.State);
    }

    [Fact]
    public void Provide_WhenNameIsAlreadyProvidedInSameScope_ShouldThrow()
    {
        var ctx = new Context();
        ctx.Provide("store", "first");

        var error = Assert.Throws<InvalidOperationException>(() => ctx.Provide("store", "second"));

        // 静默覆盖会让两个组件各自以为自己在提供同一个服务，而只有一个生效；
        // 症状是"某功能时好时坏"，取决于加载顺序。
        Assert.Contains("has been registered", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Provide_WhenServiceBecomesAvailable_ShouldEmitInternalServiceEvent()
    {
        var ctx = new Context();
        var observed = new List<(string Name, object? Value)>();

        ctx.On("internal/service", args =>
        {
            lock (observed)
            {
                observed.Add(((string)args[0]!, args[1]));
            }

            return null;
        });

        ctx.Provide("store", "S1");
        await Task.Yield();

        Assert.Contains(observed, pair => pair.Name == "store" && Equals(pair.Value, "S1"));
    }

    [Fact]
    public async Task Inject_WhenDependencyIsDeclaredTwice_ShouldNotLoadTwice()
    {
        var ctx = new Context();
        var loads = 0;
        var callback = new PluginCallback((_, _) =>
        {
            loads++;
            return Effect.None.Instance;
        });

        var fiber = ctx.Inject(DependsOn("store"), callback, "consumer");
        ctx.Provide("store", "S1");
        await fiber.AwaitAsync();

        // 再通知一次不该引发第二次加载：epoch 没变，就没有迁移可驱动。
        ctx.Reflect.Notify(ctx, ["store"]);
        await fiber.AwaitAsync();

        Assert.Equal(1, loads);
    }
}
