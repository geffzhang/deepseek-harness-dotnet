namespace Dsh.AgentLoop.Tests;

using Dsh.Cordis;

/// <summary>
/// 发起者作用域（上游 <c>tests/agent-initiator.spec.ts</c> 的 12 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这 12 条判的是"因果归属"，不是"登记"。</b>它们只要一条
/// <see cref="System.Threading.AsyncLocal{T}"/> 加一个三态机，一条都不需要条目表——
/// 所以它们先立，注册表那 14 条随后补。
/// </para>
/// <para>
/// <b>三条改了方向，理由各自写在用例上（上游的机制在本仓不存在，硬写成判据只会假绿）。</b>
/// 第 3 条（<c>overridable then</c>）、第 4 条（<c>Symbol.species</c>）、第 9 条（跨 realm Promise）
/// 都建立在 JS 的 <see cref="Task"/> 没有的那些面上：可覆写的观察者入口、物种构造、realm 隔离。
/// 本仓的 <see cref="Task"/> 一项都没有 ⇒ 「不调 <c>then</c>」这一句<b>没有对应物</b>。
/// 三条各自改判成它在 C# 里**还剩的那半件事**：结算前后照样等、结算过的放且只放一次、
/// 跨执行上下文（线程池）的边界也算数。
/// </para>
/// <para>
/// <b>另一个方向是上游没有的：读在"关闭中"仍然可用。</b>上游只断言过"销毁之后读会抛"，
/// 从没断言过"排空中读不抛"——而那正是 <c>Closing</c> 与 <c>Disposed</c> 分开的理由。
/// 这一句补在第 8 条里。
/// </para>
/// </remarks>
public sealed class AgentInitiatorTests
{
    /// <summary>没有边界时读是空的，而"必须有"那一形抛。</summary>
    [Fact]
    public async Task ReportsAnAbsentInitiatorAndRequiresAnActiveBoundary()
    {
        var harness = await StartAsync();

        Assert.Null(harness.Service.CurrentInitiator());
        var error = Assert.Throws<InvalidOperationException>(() => harness.Service.RequireInitiator());
        Assert.Equal(AgentRegistry.NoInitiatorMessage, error.Message);

        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>同步值与任务的<b>身份</b>原样穿过边界，await 前后都能读到发起者。</summary>
    /// <remarks>
    /// <b>"原样"要判两次。</b>一次判同步值的引用相等，一次判返回的任务就是内层那个任务
    /// （<c>Assert.Same</c>，不是"另一个也完成了的任务"）：包装一层是这条路最容易犯、
    /// 又最不容易被"值对了"掩盖的错。
    /// </remarks>
    [Fact]
    public async Task PreservesExactSynchronousAndTaskReturnIdentitiesAcrossAwait()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var initiator = new TestAgent("identity");
        var value = new object();

        Assert.Same(value, service.WithInitiator(initiator, () =>
        {
            Assert.Same(initiator, service.RequireInitiator());
            return value;
        }));

        var task = service.WithInitiator(initiator, async () =>
        {
            Assert.Same(initiator, service.RequireInitiator());
            await Task.Yield();
            Assert.Same(initiator, service.RequireInitiator());
            return value;
        });

        Assert.Same(task, service.WithInitiator(initiator, () => task));
        Assert.Same(value, await task);
        Assert.Null(service.CurrentInitiator());

        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>没结算的边界会拖住 dispose，而且不换掉调用方手里那个任务。</summary>
    /// <remarks>
    /// <b>上游第 3 条改方向。</b>它判的是"不调 <c>result.then</c>（那个属性可以被覆写）"，
    /// 而 <see cref="Task"/> 上<b>没有任何可覆写的观察者入口</b>——<c>ContinueWith</c>、
    /// <c>GetAwaiter</c> 都不是虚方法，于是"调了谁的 <c>then</c>"这件事在本仓不可观测。
    /// 剩下可观测的是它真正想保住的那件事：<b>排空等的是任务结算，
    /// 不是"调用返回了"</b>。所以这里判"dispose 在边界结算前不完成"。
    /// </remarks>
    [Fact]
    public async Task HoldsDisposalUntilAPendingBoundarySettlesWithoutReplacingIt()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var initiator = new TestAgent("pending");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var pending = service.WithInitiator(initiator, () => gate.Task);
        Assert.Same(gate.Task, pending);

        var disposal = harness.Fiber.DisposeAsync();
        await SettleAsync();
        Assert.False(disposal.IsCompleted);

        gate.SetResult();
        await pending;
        await Promptly(disposal);
        AssertDisposed(service);
    }

    /// <summary>已经结算的边界当场放掉，而且只放一次。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游第 4 条改方向。</b>它判"物种（<c>Symbol.species</c>）挡住观察者构造时，
    /// 原值照样返回、边界照样放掉"。<see cref="Task"/> 没有物种，挂观察者也不会因为
    /// "构造派生对象"失败而抛 ⇒ 那半条在本仓不可观测（与 <c>C256</c> 同族）。
    /// </para>
    /// <para>
    /// <b>留下的是更需要判的那半条：结算过的边界要放，且<b>只能放一次</b>。</b>
    /// 放两次就是计数变负，而计数变负的症状不是当场报错——是**之后**的排空提前放行，
    /// dispose 不再等还在跑的边界。所以判据后面必须跟一个真的还在跑的边界作正对照；
    /// 只判"放掉了"的话，一个漏放与一个多放都能过。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ReleasesASettledBoundaryExactlyOnce()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var initiator = new TestAgent("settled");

        var settled = Task.CompletedTask;
        Assert.Same(settled, service.WithInitiator(initiator, () => settled));

        // 正对照：紧接着开一个**未完成**的边界，它必须仍然被等。
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = service.WithInitiator(initiator, () => gate.Task);

        var disposal = harness.Fiber.DisposeAsync();
        await SettleAsync();
        Assert.False(disposal.IsCompleted);

        gate.SetResult();
        await pending;
        await Promptly(disposal);
    }

    /// <summary>两个重叠的边界各自看到自己的发起者，边界外看不到。</summary>
    [Fact]
    public async Task IsolatesOverlappingInitiators()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var a = new TestAgent("a");
        var b = new TestAgent("b");
        var bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var starts = 0;

        Task Run(TestAgent initiator) => service.WithInitiator(initiator, async () =>
        {
            Assert.Same(initiator, service.RequireInitiator());
            if (Interlocked.Increment(ref starts) == 2)
            {
                bothStarted.TrySetResult();
            }

            await release.Task;
            Assert.Same(initiator, service.RequireInitiator());
        });

        var pendingA = Run(a);
        var pendingB = Run(b);
        await bothStarted.Task;

        Assert.Null(service.CurrentInitiator());

        release.SetResult();
        await Task.WhenAll(pendingA, pendingB);
        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>嵌套会恢复父，显式清空会连父一起挡住，退出后回到"没有边界"。</summary>
    [Fact]
    public async Task RestoresNestedAndExplicitlyClearedBoundaries()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var parent = new TestAgent("parent");
        var child = new TestAgent("child");

        service.WithInitiator(parent, () =>
        {
            Assert.Same(parent, service.RequireInitiator());
            service.WithInitiator(child, () =>
            {
                Assert.Same(child, service.RequireInitiator());
                return 0;
            });
            Assert.Same(parent, service.RequireInitiator());
            service.WithoutInitiator(() =>
            {
                Assert.Null(service.CurrentInitiator());
                var error = Assert.Throws<InvalidOperationException>(() => service.RequireInitiator());
                Assert.Equal(AgentRegistry.NoInitiatorMessage, error.Message);
                return 0;
            });
            Assert.Same(parent, service.RequireInitiator());
            return 0;
        });

        Assert.Null(service.CurrentInitiator());
        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>同步抛出与拒绝的任务都不把父的归属弄丢，退出后回不到内层。</summary>
    [Fact]
    public async Task RestoresTheParentAfterSynchronousThrowsAndRejectedOperations()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var parent = new TestAgent("parent");
        var child = new TestAgent("child");
        var syncError = new InvalidOperationException("sync failure");
        var asyncError = new InvalidOperationException("async failure");

        service.WithInitiator(parent, () =>
        {
            var thrown = Assert.Throws<InvalidOperationException>(
                () => service.WithInitiator<int>(child, () => throw syncError));
            Assert.Same(syncError, thrown);
            Assert.Same(parent, service.RequireInitiator());
            return 0;
        });

        var task = service.WithInitiator(child, async () =>
        {
            await Task.Yield();
            throw asyncError;
        });

        // **异常类型与实例都要原样**：包装过的任务会换掉这两样。
        var rejection = await Assert.ThrowsAsync<InvalidOperationException>(() => task);
        Assert.Same(asyncError, rejection);
        Assert.Null(service.CurrentInitiator());

        // 两条失败路径都必须把边界放掉，否则这里会等一个永远不结算的光标。
        await Promptly(harness.Fiber.DisposeAsync());
    }

    /// <summary>卸载一开始就拒新边界、等服务撤下、排空完才销毁，之后连读都抛。</summary>
    [Fact]
    public async Task StopsNewBoundariesDrainsActiveTasksAndInvalidatesRetainedReferences()
    {
        var harness = await StartAsync();
        var ctx = harness.Ctx;
        var service = harness.Service;
        var initiator = new TestAgent("draining");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var pending = service.WithInitiator(initiator, async () =>
        {
            await release.Task;
            Assert.Same(initiator, service.RequireInitiator());
        });

        var disposal = harness.Fiber.DisposeAsync();

        // ⚠️ 这里原来 `await SettleAsync()`（固定 8 次让出）——那只是「给了别人机会」，
        // 不保证 dispose 已推进到拒绝新边界，是该判据约 40% 偶发的根因。
        // 改成等**可观察状态**：作用域一旦离开 Active，WithInitiator 就同步抛。
        await WaitUntilBoundariesAreRefusedAsync(service, initiator);

        var opening = Assert.Throws<InvalidOperationException>(
            () => service.WithInitiator<int>(initiator, () => 1));
        Assert.Equal(AgentRegistry.DisposedInitiatorMessage, opening.Message);
        var clearing = Assert.Throws<InvalidOperationException>(
            () => service.WithoutInitiator<int>(() => 1));
        Assert.Equal(AgentRegistry.DisposedInitiatorMessage, clearing.Message);

        // 排空中：**读仍然可用**（`Closing` 与 `Disposed` 分开的理由，上游没判过这一句）。
        Assert.Null(service.CurrentInitiator());

        Assert.False(disposal.IsCompleted);
        Assert.Null(ctx.GetService(AgentRegistry.ServiceName));

        release.SetResult();
        await pending;
        await Promptly(disposal);
        AssertDisposed(service);
    }

    /// <summary>在别的执行上下文（线程池）里结算的边界也算数。</summary>
    /// <remarks>
    /// <b>上游第 9 条改方向。</b>它判"跨 realm 的 Promise 也要被排空"——
    /// <c>expect(pending).not.toBeInstanceOf(Promise)</c> 是那条用例的牙齿，
    /// 而 C# 没有 realm，<c>is Task</c> 天然跨一切 ⇒ 那半条不可观测。
    /// 换成 C# 真会踩的那条：<b>归属跟着执行上下文流过线程池</b>，
    /// 而"排空"不依赖执行它的那个线程。用 <c>ThreadStatic</c>／普通字段实现的版本在这里红。
    /// </remarks>
    [Fact]
    public async Task TracksBoundariesThatSettleOnAnotherThread()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var initiator = new TestAgent("cross-thread");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var pending = service.WithInitiator(initiator, () => Task.Run(async () =>
        {
            Assert.Same(initiator, service.RequireInitiator());
            await gate.Task.ConfigureAwait(false);
            Assert.Same(initiator, service.RequireInitiator());
        }));

        var disposal = harness.Fiber.DisposeAsync();
        await SettleAsync();
        Assert.False(disposal.IsCompleted);

        gate.SetResult();
        await pending;
        await Promptly(disposal);
        AssertDisposed(service);
    }

    /// <summary>边界直接返回"服务的销毁任务"时不自锁。</summary>
    /// <remarks>
    /// <b>这条判的是排空把自己的发起链摘出去。</b>少了那句，
    /// <c>dispose</c> 会等一个只有它自己能放的光标 ⇒ 挂住（不是变红）。
    /// 所以下面每处 dispose 都走 <see cref="Promptly"/>：挂住必须变成一条失败的断言。
    /// </remarks>
    [Fact]
    public async Task DoesNotSelfDeadlockWhenABoundaryReturnsServiceDisposal()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var initiator = new TestAgent("service-disposer");

        var returned = service.WithInitiator(initiator, () => harness.Fiber.DisposeAsync());
        await Promptly(returned);

        AssertDisposed(service);
    }

    /// <summary>嵌套边界返回"祖先的销毁"时也不自锁——整条链都要摘。</summary>
    [Fact]
    public async Task DoesNotSelfDeadlockWhenNestedBoundariesReturnAncestorDisposal()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var parent = new TestAgent("parent-disposer");
        var child = new TestAgent("child-disposer");
        Task? disposal = null;

        var returned = service.WithInitiator(parent, () => service.WithInitiator(child, () =>
        {
            disposal = harness.Fiber.DisposeAsync();
            return disposal;
        }));

        Assert.Same(disposal, returned);
        await Promptly(returned);
        AssertDisposed(service);
    }

    /// <summary>异步拆解的那条边界把自己摘出去，但照样等无关的边界。</summary>
    [Fact]
    public async Task ExcludesAnAsynchronousTeardownInitiatorWhileDrainingUnrelatedBoundaries()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var initiator = new TestAgent("async-disposer");
        var unrelated = new TestAgent("unrelated");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var pending = service.WithInitiator(unrelated, async () =>
        {
            await release.Task;
            Assert.Same(unrelated, service.RequireInitiator());
        });

        var returned = service.WithInitiator(initiator, async () =>
        {
            await Task.Yield();
            await harness.Fiber.DisposeAsync();
        });

        var disposed = false;
        _ = returned.ContinueWith(
            _ => disposed = true,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        await SettleAsync();
        Assert.False(disposed);

        release.SetResult();
        await pending;
        await Promptly(returned);
        AssertDisposed(service);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>装好的一个注册表 fiber。</summary>
    private sealed record Harness(Context Ctx, AgentRegistry Service, Fiber Fiber);

    private static async Task<Harness> StartAsync()
    {
        var ctx = new Context();
        var fiber = ctx.Plugin(AgentRegistry.Plugin);
        await fiber.AwaitAsync();
        var service = Assert.IsType<AgentRegistry>(ctx.Get<AgentRegistry>(AgentRegistry.ServiceName));
        return new Harness(ctx, service, fiber);
    }

    /// <summary>给卸载流程若干个回合把它该做的事做完，<b>不</b>替它等排空。</summary>
    private static async Task SettleAsync()
    {
        for (var i = 0; i < 8; i++)
        {
            await Task.Yield();
        }
    }

    /// <summary>
    /// 等到发起者作用域**真的**开始拒绝新边界，再往下断言。
    /// </summary>
    /// <param name="service">被释放的那个服务。</param>
    /// <param name="initiator">一个用于探测的发起者。</param>
    /// <returns>等待的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 为什么不能用「固定次 <see cref="Task.Yield"/>」当等待。</b>
    /// <see cref="SettleAsync"/> 让出的次数是凭经验写的——它只保证「给了别人机会」，
    /// 不保证 <c>DisposeAsync</c> 已经推进到 <c>CloseInitiators()</c>。
    /// 机器负载或线程池调度稍慢时，8 次让出可能不够，于是紧接着的
    /// <c>Assert.Throws</c> 就红了。这正是那条判据此前约 40% 偶发的根因。
    /// </para>
    /// <para>
    /// <b>等状态而不是等时间。</b> 作用域一旦离开 <c>Active</c>，<c>WithInitiator</c> 就同步抛；
    /// 所以「抛了」本身就是一个**可观察的状态**。这里用有界轮询去等它，
    /// 等不到就当场红（而不是继续往下跑出一串误报）。
    /// </para>
    /// </remarks>
    private static async Task WaitUntilBoundariesAreRefusedAsync(AgentRegistry service, TestAgent initiator)
    {
        for (var attempt = 0; attempt < 2000; attempt++)
        {
            try
            {
                _ = service.WithInitiator<int>(initiator, () => 1);
            }
            catch (InvalidOperationException error)
                when (error.Message == AgentRegistry.DisposedInitiatorMessage)
            {
                return;
            }

            await Task.Yield();
        }

        throw new InvalidOperationException(
            "initiator scope never reached the state that refuses new boundaries");
    }

    /// <summary>让"挂住"变成一条失败的断言，而不是等到 xunit 的整轮超时。</summary>
    /// <remarks>
    /// <b>超时之后不再 await 那个不完成的任务。</b>上游 <c>promptly</c> 也是这个形状：
    /// 谁先到就判谁，到时没完成当场红。这里放宽到 5 秒——1 秒会把慢机器上的
    /// 正常调度也判成失败。
    /// </remarks>
    private static async Task Promptly(Task task)
    {
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(task, winner);
        await task;
    }

    private static void AssertDisposed(AgentRegistry service)
    {
        var error = Assert.Throws<InvalidOperationException>(() => service.CurrentInitiator());
        Assert.Equal(AgentRegistry.DisposedInitiatorMessage, error.Message);
        var required = Assert.Throws<InvalidOperationException>(() => service.RequireInitiator());
        Assert.Equal(AgentRegistry.DisposedInitiatorMessage, required.Message);
    }
}
