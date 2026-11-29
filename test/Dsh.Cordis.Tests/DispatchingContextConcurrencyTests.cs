namespace Dsh.Cordis.Tests;

using System.Collections.Concurrent;
using Dsh.Cordis;

/// <summary>
/// `C388`：瀑布分发栈是**全应用共享**的 `List&lt;Context&gt;`，并发会话会互相看到对方的
/// `Dispatching`，而且 `RemoveAt(Count-1)` 摘掉的可能不是自己压的那一格。
/// </summary>
/// <remarks>
/// 这里不靠"跑很多次看会不会偶发崩"——那正是假绿温床。两支瀑布在监听器里用
/// `Barrier` 同时停住，此时两个上下文都已压栈：当前实现里**必有一支读错**，判据必然红。
/// </remarks>
public sealed class DispatchingContextConcurrencyTests
{
    [Fact]
    public async Task ConcurrentWaterfallsKeepTheirOwnDispatchingContext()
    {
        var root = new Context();
        var first = root.Extend();
        var second = root.Extend();
        // 两支监听器都在"自己已经压栈之后"置位再等对方；两边都置位才开始读，
        // 这样共享 List 里此刻必然同时有 first 与 second，当前实现必有一支读错。
        using var firstPushed = new ManualResetEventSlim();
        using var secondPushed = new ManualResetEventSlim();
        var observed = new ConcurrentDictionary<string, Context>();

        root.On("probe-first", _ =>
        {
            firstPushed.Set();
            Assert.True(secondPushed.Wait(TimeSpan.FromSeconds(10)));
            observed["first"] = root.Events.Dispatching!;
            return null;
        }, global: true);
        root.On("probe-second", _ =>
        {
            secondPushed.Set();
            Assert.True(firstPushed.Wait(TimeSpan.FromSeconds(10)));
            observed["second"] = root.Events.Dispatching!;
            return null;
        }, global: true);

        await Task.WhenAll(
            Task.Run(() => root.Events.Waterfall(first, "probe-first", [], () => null)),
            Task.Run(() => root.Events.Waterfall(second, "probe-second", [], () => null)));

        Assert.Same(first, observed["first"]);
        Assert.Same(second, observed["second"]);
    }

    [Fact]
    public void NestedWaterfallRestoresTheOuterContext()
    {
        var root = new Context();
        var outer = root.Extend();
        var inner = root.Extend();
        Context? afterInner = null;

        root.On("outer", _ =>
        {
            Assert.Same(outer, root.Events.Dispatching);
            root.Events.Waterfall(inner, "inner", [], () => null);
            afterInner = root.Events.Dispatching;
            return null;
        }, global: true);

        root.Events.Waterfall(outer, "outer", [], () => null);

        Assert.Same(outer, afterInner);
    }
}
