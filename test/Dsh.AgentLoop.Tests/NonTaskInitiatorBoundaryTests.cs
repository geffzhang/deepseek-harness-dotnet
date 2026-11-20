namespace Dsh.AgentLoop.Tests;

using System.Runtime.CompilerServices;
using Dsh.Cordis;

/// <summary>
/// 差异账 <c>C256</c> 的行为判据：边界按「能不能被等」识别，而不是按「是不是 <c>Task</c>」——
/// <c>AgentRegistry.RunWithInitiator</c> 把 <c>Task</c>／<c>ValueTask</c>／<c>ValueTask&lt;T&gt;</c>
/// 都挂进排空；**自定义 awaitable 仍不跟踪**（那是保留的形状差，见下）。
/// </summary>
/// <remarks>
/// <para>
/// <b>本文件在 §505 被整体翻转。</b> §320 落它时这三条判据记录的是<strong>缺陷</strong>
/// （「<c>ValueTask</c> 边界在 <c>operation()</c> 返回那一刻就被放掉」）。§505 在
/// <c>RunWithInitiator</c> 的识别处加了 <c>ValueTask</c> 分支，于是那些断言全部反转：
/// 现在 <c>ValueTask</c> 档与 <c>Task</c> 档<strong>方向一致</strong>（都等 gate）。
/// 判据改名并改写断言，但<strong>观察点一个不少</strong>——每条都还配着一条反向正对照。
/// </para>
/// <para>
/// <b>为什么改判据而不是删掉它们。</b> 这三条原来钉的三件事仍然重要：
/// ① 未结算的边界在 dispose 时真的会拖住排空；② 三个形状各自跑完、返回值身份原样穿过；
/// ③ 嵌套边界各自计数，内层没结算外层就不能放行。<b>变的是期望方向，不是观察面。</b>
/// 删掉就等于把这块的可观测面丢掉。
/// </para>
/// <para>
/// <b>⚠️ 一处<u>保留</u>的形状差：自定义 awaitable 仍不跟踪。</b> 上游 <c>isPromise</c> 认任意
/// thenable（连跨 realm 也认）；C# 的 <c>T</c> 是静态类型，运行时探测「有没有
/// <c>GetAwaiter()</c>」要么走反射（AOT 下拉不动、也判不出返回类型）要么走约束（把
/// <c>RunWithInitiator</c> 拆成几十个重载）。所以本仓只认**框架可等类型**的两个：
/// <c>Task</c> 与 <c>ValueTask</c>（含泛型）。自定义 awaitable 那一档照旧当场释放，
/// 判据如实钉它——**不假装一比一**。这条写进 <c>C256</c> 的 <c>decision</c>。
/// </para>
/// </remarks>
public class NonTaskInitiatorBoundaryTests
{
    private sealed record Harness(Context Context, AgentRegistry Service, Fiber Fiber);

    /// <summary>一个真的带 <c>GetAwaiter()</c>、但不是 <c>Task</c>／<c>ValueTask</c> 的自定义可等待。</summary>
    private sealed class CustomAwaitable(Task pending)
    {
        public TaskAwaiter GetAwaiter() => pending.GetAwaiter();
    }

    private static async Task<Harness> StartAsync()
    {
        var ctx = new Context();
        var fiber = ctx.Plugin(AgentRegistry.Plugin);
        await fiber.AwaitAsync();
        var service = Assert.IsType<AgentRegistry>(ctx.Get<AgentRegistry>(AgentRegistry.ServiceName));
        return new Harness(ctx, service, fiber);
    }

    private static TaskCompletionSource Gate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>有界地判断「已经结算」，不替生产等排空、也不会把挂住变成整轮超时。</summary>
    private static async Task<bool> SettledWithin(Task task)
    {
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(1)));
        return ReferenceEquals(winner, task);
    }

    private static void AssertDisposed(AgentRegistry service)
    {
        var current = Assert.Throws<InvalidOperationException>(() => service.CurrentInitiator());
        Assert.Equal(AgentRegistry.DisposedInitiatorMessage, current.Message);
        var required = Assert.Throws<InvalidOperationException>(() => service.RequireInitiator());
        Assert.Equal(AgentRegistry.DisposedInitiatorMessage, required.Message);
    }

    /// <summary>
    /// 没结算的 <c>ValueTask</c> 边界会拖住 dispose——与 <c>Task</c> 档方向一致。
    /// </summary>
    [Fact]
    public async Task AValueTaskBoundaryHoldsTheDrainUntilItsOwnWorkSettles()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var initiator = new TestAgent("value-task");
        var gate = Gate();

        var pending = service.WithInitiator(initiator, () =>
        {
            Assert.Same(initiator, service.RequireInitiator());
            return new ValueTask(gate.Task);
        });

        Assert.False(pending.IsCompleted);
        // 边界内它是那个主体，出边界后同步段已还原。
        Assert.Null(service.CurrentInitiator());

        var disposal = harness.Fiber.DisposeAsync();
        // 关键：gate 未放行 ⇒ dispose 不许结算。
        Assert.False(await SettledWithin(disposal));
        Assert.False(gate.Task.IsCompleted);

        gate.SetResult();
        await pending;
        Assert.True(await SettledWithin(disposal));
        await disposal;
        AssertDisposed(service);
    }

    /// <summary>
    /// 三个形状各自跑完、返回值身份原样穿过，且<strong>框架可等的三个都会</strong>拖住排空；
    /// 自定义 awaitable 那一档方向相反（不跟踪）。
    /// </summary>
    [Fact]
    public async Task EveryFrameworkAwaitableShapeHoldsTheDrainWhileACustomAwaitableDoesNot()
    {
        var held = new List<bool>();

        // ① ValueTask：应被跟踪。
        {
            var h = await StartAsync();
            var gate = Gate();
            var valueTask = h.Service.WithInitiator(new TestAgent("vt"), () => new ValueTask(gate.Task));
            Assert.False(valueTask.IsCompleted);
            Assert.Null(h.Service.CurrentInitiator());

            var disposal = h.Fiber.DisposeAsync();
            held.Add(!await SettledWithin(disposal));
            Assert.False(gate.Task.IsCompleted);

            gate.SetResult();
            await valueTask;
            await disposal;
            AssertDisposed(h.Service);
        }

        // ② ValueTask<int>：应被跟踪，且值原样带出。
        {
            var h = await StartAsync();
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var valueTask = h.Service.WithInitiator(new TestAgent("vt-int"), () => new ValueTask<int>(gate.Task));
            Assert.False(valueTask.IsCompleted);

            var disposal = h.Fiber.DisposeAsync();
            held.Add(!await SettledWithin(disposal));

            gate.SetResult(42);
            Assert.Equal(42, await valueTask);
            await disposal;
        }

        // ③ 自定义 awaitable：仍然不跟踪——这是保留的形状差。
        {
            var h = await StartAsync();
            var gate = Gate();
            var custom = new CustomAwaitable(gate.Task);
            var returned = h.Service.WithInitiator(new TestAgent("custom"), () => custom);
            Assert.Same(custom, returned);

            var disposal = h.Fiber.DisposeAsync();
            held.Add(!await SettledWithin(disposal));
            AssertDisposed(h.Service);

            gate.SetResult();
            await returned;
            await disposal;
        }

        // ④ Task 正对照：与 ①② 同向。
        {
            var h = await StartAsync();
            var gate = Gate();
            var pending = h.Service.WithInitiator(new TestAgent("task"), () => gate.Task);
            Assert.Same(gate.Task, pending);

            var disposal = h.Fiber.DisposeAsync();
            held.Add(!await SettledWithin(disposal));

            gate.SetResult();
            await pending;
            Assert.True(await SettledWithin(disposal));
            await disposal;
        }

        // 逐位相等：三个框架可等形状都拖住排空，只有自定义 awaitable 不。
        Assert.Equal([true, true, false, true], held.ToArray());
    }

    /// <summary>
    /// 嵌套边界各自计数：内层 <c>ValueTask</c> 没结算时，只放行外层 <c>Task</c> 不足以让排空完成。
    /// </summary>
    [Fact]
    public async Task ANestedValueTaskChildAlsoHoldsTheDrainOpen()
    {
        var harness = await StartAsync();
        var service = harness.Service;
        var outerGate = Gate();
        var innerGate = Gate();
        ValueTask innerValueTask = default;

        var outer = service.WithInitiator(new TestAgent("outer"), () =>
        {
            innerValueTask = service.WithInitiator(new TestAgent("inner"), () => new ValueTask(innerGate.Task));
            return outerGate.Task;
        });

        var disposal = harness.Fiber.DisposeAsync();
        // ⚠️ 这里必须用**有界等待**而不是「8 次 Yield 之后看一眼」：
        //    §505 实测过，`Fiber.DisposeAsync()` 要几百毫秒才推进到「等排空」那一格，
        //    Yield 八次根本到不了那儿——于是「内层没被跟踪」的错法也会在这一行假绿。
        Assert.False(await SettledWithin(disposal));
        Assert.False(innerValueTask.IsCompleted);

        // 只放行外层：内层还在跑 ⇒ 排空不许完成。
        outerGate.SetResult();
        await outer;
        Assert.False(await SettledWithin(disposal));

        // 放行内层：两个都结算了，排空才完成。
        innerGate.SetResult();
        await innerValueTask;
        Assert.True(await SettledWithin(disposal));
        await disposal;

        // 正对照：内外都是 Task 时同样要两个 gate 都放行（形状换了，规则没换）。
        var other = await StartAsync();
        var otherOuterGate = Gate();
        var otherInnerGate = Gate();
        Task? otherInner = null;
        var otherOuter = other.Service.WithInitiator(new TestAgent("outer"), () =>
        {
            otherInner = other.Service.WithInitiator(new TestAgent("inner"), () => otherInnerGate.Task);
            return otherOuterGate.Task;
        });

        var otherDisposal = other.Fiber.DisposeAsync();
        Assert.False(await SettledWithin(otherDisposal));

        otherOuterGate.SetResult();
        await otherOuter;
        Assert.False(await SettledWithin(otherDisposal));

        otherInnerGate.SetResult();
        await otherInner!;
        Assert.True(await SettledWithin(otherDisposal));
        await otherDisposal;
    }
}
