namespace Dsh.Cordis.Tests;

using Dsh.Cordis;

/// <summary>
/// 隔离作用域（判据④ 的后半）。
/// </summary>
/// <remarks>
/// <para>
/// 隔离的全部意义可以压成一句话：<b>同名服务在不同作用域里是两份实现，而且两边的人互相不知道</b>。
/// 所以每条用例都要同时验两件事——各自读到自己的那份，以及一边的变化不惊动另一边。
/// </para>
/// <para>
/// 第二条比第一条更容易写错，也更容易"看起来对了"：实现里若忘了按作用域过滤通知，
/// 两边仍然各自读到正确的值（因为读是按标签查的），但子作用域 provide 会去唤醒父作用域的依赖者，
/// 让它们对着一个自己根本看不见的服务反复加载卸载。症状是"启动变慢 + 日志刷屏"，没人会往隔离上想。
/// </para>
/// </remarks>
public sealed class IsolateScopeTests
{
    private static IReadOnlyDictionary<string, object?> DependsOn(string name) =>
        new Dictionary<string, object?>(StringComparer.Ordinal) { [name] = null };

    [Fact]
    public void Isolate_WhenChildProvidesSameName_ShouldShadowWithoutTouchingParent()
    {
        var ctx = new Context();
        ctx.Provide("store", "root-value");

        var child = ctx.Isolate("store");
        child.Provide("store", "child-value");

        Assert.Equal("root-value", ctx.GetService("store"));
        Assert.Equal("child-value", child.GetService("store"));
    }

    [Fact]
    public void Isolate_WhenChildReadsUnprovidedName_ShouldFallBackToParent()
    {
        var ctx = new Context();
        ctx.Provide("store", "root-value");

        var child = ctx.Extend();

        // 隔离只对"被 isolate 的那个名字"生效，其余一切照旧继承。
        Assert.Equal("root-value", child.GetService("store"));
    }

    [Fact]
    public async Task Isolate_WhenChildProvides_ShouldNotWakeParentScopedDependents()
    {
        var ctx = new Context();
        var parentLoads = 0;
        var callback = new PluginCallback((_, _) =>
        {
            parentLoads++;
            return Effect.None.Instance;
        });

        var parentFiber = ctx.Inject(DependsOn("store"), callback, "parent-consumer");
        await parentFiber.AwaitAsync();
        Assert.Equal(FiberState.Pending, parentFiber.State);

        var child = ctx.Isolate("store");
        child.Provide("store", "child-value");
        await parentFiber.AwaitAsync();

        // 父作用域的依赖者看不见子作用域的实现，所以它必须还是 PENDING。
        Assert.Equal(FiberState.Pending, parentFiber.State);
        Assert.Equal(0, parentLoads);
        Assert.Null(ctx.GetService("store"));
    }

    [Fact]
    public async Task Isolate_WhenDependentLoadsInChildScope_ShouldSeeTheChildImplementation()
    {
        var ctx = new Context();
        ctx.Provide("store", "root-value");

        var child = ctx.Isolate("store");
        child.Provide("store", "child-value");

        string? seen = null;
        var callback = new PluginCallback((pluginCtx, _) =>
        {
            seen = pluginCtx.GetService("store") as string;
            return Effect.None.Instance;
        });

        var fiber = child.Inject(DependsOn("store"), callback, "child-consumer");
        await fiber.AwaitAsync();

        Assert.Equal(FiberState.Active, fiber.State);
        Assert.Equal("child-value", seen);
    }

    [Fact]
    public void Isolate_WhenSameLabelIsShared_ShouldJoinTheSameScope()
    {
        var ctx = new Context();
        var label = new object();

        var left = ctx.Isolate("store", label);
        var right = ctx.Isolate("store", label);

        left.Provide("store", "shared");

        // join 的用途：两个组件约定共用一份隔离实现，而不必让其中一个去引用另一个。
        Assert.Equal("shared", right.GetService("store"));
    }

    [Fact]
    public void Isolate_WhenDistinctLabels_ShouldNotSeeEachOther()
    {
        var ctx = new Context();

        var left = ctx.Isolate("store");
        var right = ctx.Isolate("store");

        left.Provide("store", "left-value");

        Assert.Null(right.GetService("store"));
    }

    [Fact]
    public void Intercept_WhenConfigIsAddedOnChild_ShouldOnlyAffectThatSubtree()
    {
        var ctx = new Context();

        var child = ctx.WithIntercept("store", "child-config");

        Assert.Equal("child-config", child.InterceptMap["store"]);
        Assert.True(child.InterceptMap.Declares("store"));

        // 父作用域没被污染："声明了"与"没声明"是两件事，前者参与合并，后者不参与。
        Assert.False(ctx.InterceptMap.Declares("store"));
    }
}
