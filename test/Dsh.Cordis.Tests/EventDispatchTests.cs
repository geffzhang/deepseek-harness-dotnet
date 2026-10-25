namespace Dsh.Cordis.Tests;

using Dsh.Cordis;

/// <summary>
/// 五种事件分发语义（判据②）。
/// </summary>
/// <remarks>
/// <para>
/// 这一组测试的共同前提：五种方式<b>看起来都能"把事件发出去"</b>，
/// 所以错误只在特定组合下显形——异步监听器遇上 <c>bail</c>、抛错的监听器遇上 <c>parallel</c>、
/// 不调 <c>next</c> 的监听器遇上 <c>waterfall</c>。
/// 因此每条用例都专门构造那种组合，而不是"注册一个监听器看它被调了几次"。
/// </para>
/// <para>
/// 判定的口径来自上游 <c>isBailed</c>：非 null 且非 false。这不是 JS 的"真值"语义，
/// 用真值直觉去实现会漏掉 <c>0</c> 与 <c>""</c>——而恰好返回 <c>0</c> 的处理器
/// （比如"匹配到 0 条"）就会静默地不再短路。下面有两条用例专门钉这件事。
/// </para>
/// </remarks>
public sealed class EventDispatchTests
{
    [Fact]
    public void IsBailed_WhenValueIsZeroOrEmptyString_ShouldStillCountAsBailed()
    {
        // JS 的 isBailed 不是"真值"判断：0 与 "" 都会短路。
        Assert.True(EventService.IsBailed(0));
        Assert.True(EventService.IsBailed(string.Empty));
        Assert.False(EventService.IsBailed(null));
        Assert.False(EventService.IsBailed(false));
    }

    [Fact]
    public void Emit_WhenListenerReturnsValue_ShouldStillCallEveryListener()
    {
        var ctx = new Context();
        var called = new List<string>();

        ctx.On("ping", _ =>
        {
            called.Add("first");
            return "ignored";
        });
        ctx.On("ping", _ =>
        {
            called.Add("second");
            return null;
        });

        ctx.Emit("ping");

        // emit 不看返回值：它既不是 bail 也不是 serial。
        Assert.Equal(new[] { "first", "second" }, called);
    }

    [Fact]
    public void Emit_WhenListenerThrows_ShouldPropagateAndStopTheRest()
    {
        var ctx = new Context();
        var reached = false;

        ctx.On("boom", _ => throw new InvalidOperationException("listener failed"));
        ctx.On("boom", _ =>
        {
            reached = true;
            return null;
        });

        Assert.Throws<InvalidOperationException>(() => ctx.Emit("boom"));

        // 同步分发的中断语义：与上游一致（异常直接冒出 for 循环）。
        Assert.False(reached);
    }

    [Fact]
    public void Bail_WhenListenerReturnsZero_ShouldStopDispatching()
    {
        var ctx = new Context();
        var tailCalled = false;

        ctx.On("lookup", _ => 0);
        ctx.On("lookup", _ =>
        {
            tailCalled = true;
            return null;
        });

        var result = ctx.Bail("lookup");

        Assert.Equal(0, Assert.IsType<int>(result));
        Assert.False(tailCalled);
    }

    [Fact]
    public void Bail_WhenNoListenerBails_ShouldReturnNullAndCallAll()
    {
        var ctx = new Context();
        var count = 0;

        ctx.On("quiet", _ =>
        {
            count++;
            return null;
        });
        ctx.On("quiet", _ =>
        {
            count++;
            return false;
        });

        Assert.Null(ctx.Bail("quiet"));

        // false 不是 bail 值：两个监听器都要被调用。
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task SerialAsync_WhenThirdListenerBails_ShouldAwaitInOrderAndStop()
    {
        var ctx = new Context();
        var order = new List<string>();

        async Task<object?> FirstAsync()
        {
            await Task.Yield();
            order.Add("1");
            return null;
        }

        ctx.On("step", _ => FirstAsync());
        ctx.On("step", _ =>
        {
            order.Add("2");
            return Task.FromResult<object?>("stop");
        });
        ctx.On("step", _ =>
        {
            order.Add("3");
            return Task.FromResult<object?>(null);
        });

        var result = await ctx.SerialAsync("step");

        Assert.Equal("stop", result);
        Assert.Equal(new[] { "1", "2" }, order);
    }

    [Fact]
    public async Task ParallelAsync_WhenTwoListenersFail_ShouldAggregateBoth()
    {
        var ctx = new Context();

        async Task FaultAsync()
        {
            await Task.Yield();
            throw new ArgumentException("async failure");
        }

        ctx.On("work", _ => throw new InvalidOperationException("sync failure"));
        ctx.On("work", _ => FaultAsync());
        ctx.On("work", _ => Task.CompletedTask);

        var error = await Assert.ThrowsAsync<AggregateException>(() => ctx.ParallelAsync("work"));

        Assert.Equal(2, error.InnerExceptions.Count);
    }

    [Fact]
    public void Waterfall_WhenEveryListenerCallsNext_ShouldComposeOutermostFirst()
    {
        var ctx = new Context();
        var order = new List<string>();

        ctx.On("render", args =>
        {
            order.Add("outer");
            return ((Func<object?>)args[^1]!)();
        });
        ctx.On("render", args =>
        {
            order.Add("inner");
            return ((Func<object?>)args[^1]!)();
        });

        var result = ctx.Waterfall("render", [], () => "builtin");

        Assert.Equal("builtin", result);
        Assert.Equal(new[] { "outer", "inner" }, order);
    }

    [Fact]
    public void Waterfall_WhenListenerSkipsNext_ShouldVetoBuiltInBehavior()
    {
        var ctx = new Context();
        var builtinRan = false;

        ctx.On("render", _ => "vetoed");

        var result = ctx.Waterfall(
            "render",
            [],
            () =>
            {
                builtinRan = true;
                return "builtin";
            });

        Assert.Equal("vetoed", result);
        Assert.False(builtinRan);
    }

    [Fact]
    public void On_WhenPrependIsTrue_ShouldRunBeforeExistingListeners()
    {
        var ctx = new Context();
        var order = new List<string>();

        ctx.On("seq", _ =>
        {
            order.Add("normal");
            return null;
        });
        ctx.On(
            "seq",
            _ =>
            {
                order.Add("prepended");
                return null;
            },
            prepend: true);

        ctx.Emit("seq");

        Assert.Equal(new[] { "prepended", "normal" }, order);
    }

    [Fact]
    public void Once_WhenDispatchedTwice_ShouldFireOnlyOnce()
    {
        var ctx = new Context();
        var count = 0;

        ctx.Once("ready", _ =>
        {
            count++;
            return null;
        });

        ctx.Emit("ready");
        ctx.Emit("ready");

        Assert.Equal(1, count);
    }

    [Fact]
    public async Task On_WhenOwningFiberUnloads_ShouldRemoveTheListener()
    {
        var ctx = new Context();
        var fired = 0;

        var plugin = new Plugin(
            (pluginCtx, _) =>
            {
                pluginCtx.On("tick", _ =>
                {
                    fired++;
                    return null;
                });
                return Effect.None.Instance;
            },
            name: "listener-plugin");

        var fiber = ctx.Plugin(plugin);
        await fiber.AwaitAsync();

        ctx.Emit("tick");
        Assert.Equal(1, fired);

        await fiber.DisposeAsync();
        ctx.Emit("tick");

        // 监听器必须随 fiber 一起消失：留下一个"永不再触发也永摘不掉"的监听器是最难查的泄漏。
        Assert.Equal(1, fired);
    }

    [Fact]
    public void Dispatch_WhenEventIsInternal_ShouldNotEmitInternalDispatchDiagnostics()
    {
        var ctx = new Context();
        var diagnostics = new List<string>();

        ctx.On("internal/dispatch", args =>
        {
            lock (diagnostics)
            {
                diagnostics.Add((string)args[1]!);
            }

            return null;
        });

        ctx.Emit("public-event");
        ctx.Emit("internal/status");

        // internal/* 不再冒泡出 internal/dispatch，否则诊断事件会自己递归自己。
        Assert.Equal(new[] { "public-event" }, diagnostics);
    }
}
