namespace Dsh.AgentLoop.Tests;

using Dsh.AgentLoop;
using Dsh.Cordis;

/// <summary>
/// 工厂所有权账（上游 <c>agent-loop/index.ts</c> 的 <c>FactoryOwnership</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游没有直接判它的用例。</b> 它的每一条效果都是经由注册表、作用域、会话句柄
/// 这些真实物件间接观察的（<c>resource-lifecycle.spec.ts</c>、<c>shutdown-drain.spec.ts</c>），
/// 而那些用例要一个能造的代理。所以这里**本仓自己立判据**——按 §179 M1 的同一条理由：
/// 上游没有能红的用例时，本仓补一条。
/// </para>
/// <para>
/// <b>四条判据各钉一件写错也不报错的事。</b>
/// </para>
/// <list type="bullet">
/// <item><see cref="DisposalStopsAcceptingBeforeItWaitsForAnything"/>：
/// "还在收" 与 "已经拆了" 的翻面时机。</item>
/// <item><see cref="TrackingTheSameMethodTwiceKeepsTwoEntries"/>：C# 里委托是**按目标加方法**
/// 相等的，<c>Set</c>/<c>List.Remove</c> 直接删委托会把两份并成一份。</item>
/// <item><see cref="WaitingStopsWhenDisposalBegins"/>：拆解必须能让等一个永不结算的
/// 后端的人醒过来，否则整个停机关在那儿。</item>
/// <item><see cref="SeveralFailuresAreAggregatedInOrderWithThePinnedMessage"/>：
/// 失败顺序 = 登记顺序，且那句消息不被 BCL 改写。</item>
/// </list>
/// </remarks>
public sealed class FactoryOwnershipTests
{
    [Fact]
    public void PendingAndLoadingFibersCanStillOwnNewLifecycles()
    {
        // 三个非活跃状态是"集合"，不是 `state != Active`。写成后者会让
        // `AgentLoop` 构造函数里的配置启动（跑在 Loading 上）整条消失。
        Assert.False(InactiveFiberStates.Contains(FiberState.Pending));
        Assert.False(InactiveFiberStates.Contains(FiberState.Active));
        Assert.False(InactiveFiberStates.Contains(FiberState.Loading));
        Assert.True(InactiveFiberStates.Contains(FiberState.Failed));
        Assert.True(InactiveFiberStates.Contains(FiberState.Disposed));
        Assert.True(InactiveFiberStates.Contains(FiberState.Unloading));
    }

    [Fact]
    public void AFreshFiberIsActive()
    {
        var ctx = new Context();
        var ownership = new FactoryOwnership(ctx.Fiber);

        Assert.True(ownership.IsActive());
    }

    [Fact]
    public async Task ADisposedFibreMakesTheOwnershipInactiveEvenWhileItStillAccepts()
    {
        var ctx = new Context();
        var fiber = ctx.Plugin(new Plugin((_, _) => Effect.None.Instance, name: "owner"));
        var ownership = new FactoryOwnership(fiber);

        Assert.True(ownership.IsActive());

        await fiber.DisposeAsync();

        // 一次都没调 DisposeAsync，"还在收"仍是 true——于是这一条红的唯一原因
        // 只能是 fiber 状态参与了这个判断。
        Assert.False(ownership.IsActive());
    }

    [Fact]
    public async Task DisposalStopsAcceptingBeforeItWaitsForAnything()
    {
        var ctx = new Context();
        var ownership = new FactoryOwnership(ctx.Fiber);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ownership.TrackStartup(gate.Task);

        var disposal = ownership.DisposeAsync();

        // 还在等启动工作，但"还收不收新工作"这件事必须已经定了。
        Assert.False(ownership.IsActive());
        Assert.True(ownership.Signal.IsAborted);
        var reason = Assert.IsType<InvalidOperationException>(ownership.Signal.Reason);
        Assert.Equal("agent loop is not active", reason.Message);

        gate.TrySetResult();
        await disposal;
    }

    [Fact]
    public async Task EveryTrackedTeardownRunsInRegistrationOrder()
    {
        var ctx = new Context();
        var ownership = new FactoryOwnership(ctx.Fiber);
        var order = new List<string>();

        ownership.Track(() =>
        {
            order.Add("first");
            return Task.CompletedTask;
        });
        ownership.Track(() =>
        {
            order.Add("second");
            return Task.CompletedTask;
        });

        await ownership.DisposeAsync();

        Assert.Equal<IEnumerable<string>>(["first", "second"], order);
    }

    [Fact]
    public async Task UntrackingBeforeDisposalSkipsThatTeardown()
    {
        var ctx = new Context();
        var ownership = new FactoryOwnership(ctx.Fiber);
        var calls = 0;

        var untrack = ownership.Track(() =>
        {
            calls++;
            return Task.CompletedTask;
        });
        untrack();
        untrack();

        await ownership.DisposeAsync();

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task TrackingTheSameMethodTwiceKeepsTwoEntries()
    {
        var ctx = new Context();
        var ownership = new FactoryOwnership(ctx.Fiber);
        var calls = 0;
        Task Dispose()
        {
            calls++;
            return Task.CompletedTask;
        }

        var first = ownership.Track(Dispose);
        ownership.Track(Dispose);

        // 撤销一次只该摘掉它自己那一份：按委托相等删的话，两个委托**相等**，
        // 于是这一次会把两份都摘掉，第二份收尾就再没人跑。
        first();
        await ownership.DisposeAsync();

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task DisposalWaitsForTrackedStartupWork()
    {
        var ctx = new Context();
        var ownership = new FactoryOwnership(ctx.Fiber);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ownership.TrackStartup(gate.Task);

        var disposal = ownership.DisposeAsync();
        Assert.False(disposal.IsCompleted);

        gate.TrySetResult();
        Assert.Same(disposal, await Task.WhenAny(disposal, Task.Delay(TimeSpan.FromSeconds(10))));
        await disposal;
    }

    [Fact]
    public async Task ASingleFailureIsRethrownAsItself()
    {
        var ctx = new Context();
        var ownership = new FactoryOwnership(ctx.Fiber);
        var failure = new IOException("teardown failed");
        ownership.Track(() => Task.FromException(failure));

        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(ownership.DisposeAsync));
    }

    [Fact]
    public async Task SeveralFailuresAreAggregatedInOrderWithThePinnedMessage()
    {
        var ctx = new Context();
        var ownership = new FactoryOwnership(ctx.Fiber);
        var first = new IOException("first");
        var second = new InvalidOperationException("second");
        ownership.Track(() => Task.FromException(first));
        ownership.Track(() => Task.FromException(second));

        var error = await Assert.ThrowsAsync<AgentLoopAggregateException>(ownership.DisposeAsync);

        // `AggregateException` 的带消息构造会把每个内层消息**追加**进自己的 Message
        // （"agent loop disposal failed (first) (second)"），所以那句消息是被钉住的。
        Assert.Equal("agent loop disposal failed", error.Message);
        Assert.Equal<IEnumerable<Exception>>([first, second], error.InnerExceptions);
    }

    [Fact]
    public async Task WrapperFailuresDoNotFailTheDisposal()
    {
        var ctx = new Context();
        var ownership = new FactoryOwnership(ctx.Fiber);
        var failure = new IOException("the caller already saw this one");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ownership.TrackWrapper(gate.Task);

        var disposal = ownership.DisposeAsync();
        gate.SetException(failure);

        // 造代理的调用方早就拿到那个拒绝了；拆解再抛一次等于同一个错误被处理两遍。
        await disposal;
    }

    [Fact]
    public async Task WaitingStopsWhenDisposalBegins()
    {
        var ctx = new Context();
        var ownership = new FactoryOwnership(ctx.Fiber);
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = ownership.WaitWhileActive(never.Task);

        var disposal = ownership.DisposeAsync();
        await disposal;

        Assert.Same(waiting, await Task.WhenAny(waiting, Task.Delay(TimeSpan.FromSeconds(10))));
        await waiting;
    }

    [Fact]
    public async Task WaitingSurfacesTheJobFailure()
    {
        var ctx = new Context();
        var ownership = new FactoryOwnership(ctx.Fiber);
        var failure = new IOException("backend died");
        var job = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = ownership.WaitWhileActive(job.Task);
        job.SetException(failure);

        // `WhenAny` 自己不会抛：只 `await WhenAny(...)` 的人会把这个失败读成"等完了"。
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => waiting));
    }
}
