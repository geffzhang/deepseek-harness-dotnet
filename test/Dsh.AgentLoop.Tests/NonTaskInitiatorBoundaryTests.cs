namespace Dsh.AgentLoop.Tests;

using System.Runtime.CompilerServices;
using Dsh.Cordis;

/// <summary>
/// 差异账 <c>C256</c> 的行为判据欠账：边界按类型识别而不是按品牌 ——
/// <c>AgentRegistry.RunWithInitiator</c> 只把 <c>Task</c> 挂进排空，
/// <c>ValueTask</c>／<c>ValueTask&lt;T&gt;</c>／自定义 awaitable 一律当场当同步值放掉。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片（§198 第三十七次回头重判，差异账 <c>gap</c> 逐格复核第九片）。</b>
/// §319 后仍是 <b>404 条 = 361 accepted／29 gap／14 resolved</b>。
/// <c>C256</c> 的 <c>test</c> 是<b>空的</b>，<c>decision</c> 写「要收窄这个缺口就在
/// <c>RunWithInitiator</c> 的 <c>result is Task</c> 处加分支，但那要先有真实调用方需要它」。
/// §318 的同批候选复核又把本条挡成「<c>RunWithInitiator</c> 是私有件、
/// <c>AgentInitiatorTests</c> 已有 20 余条边界判据」——<b>两句都挡错</b>：
/// ① 私有件挡的只是「直接调用」，挡不住 <c>WithInitiator&lt;T&gt;</c>／
/// <c>WithoutInitiator&lt;T&gt;</c> 这两个<b>公开泛型入口</b>（<c>T</c> 可以是任何类型，
/// 包括 <c>ValueTask</c>）；② 既有 <c>AgentInitiatorTests.cs</c> 实为 <b>12 条</b>
/// <c>[Fact]</c>，逐格核完：<c>gate.Task</c>／<c>Task.CompletedTask</c>／
/// <c>async</c> lambda／同步值四种形状，全仓 <c>ValueTask</c>／自定义 awaitable
/// <b>零命中</b>（只有一条注释提到 <c>GetAwaiter</c> 不是虚方法）。
/// 「夹具同族 ≠ 观察点判过」「等第二个消费者」的又一处 ⇒ 按 §198 回头重判它压住的这一族。
/// </para>
/// <para>
/// <b>探针先于判据（§305）实测</b>（临时 <c>_Probe320.cs</c>，跑完即删、未进交付 diff）：
/// A <c>ValueTask</c>／B <c>ValueTask&lt;int&gt;</c>／C 自定义 awaitable 三档在
/// gate <b>未放行</b>时 <c>Fiber.DisposeAsync()</c> 都已结算，且
/// <c>CurrentInitiator()</c> 抛 <c>agent initiator scope is disposed</c>；
/// D <c>Task</c> 正对照在同一时刻<b>不</b>结算、放行 gate 后才结算；
/// E 嵌套（外层 <c>Task</c>／内层 <c>ValueTask</c>）只放行外层即结算；
/// F 嵌套正对照（内外都 <c>Task</c>）只放行外层仍不结算、两个都放行才结算。
/// 边界内 <c>RequireInitiator()</c> 逐字是那个主体，<c>operation()</c> 一返回
/// <c>CurrentInitiator()</c> 就是 <c>null</c>（<c>finally</c> 在同步段还原）。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）。</b>
/// 上游 <c>isPromise</c> 认任意 thenable（连跨 realm 也认），本仓只认 <c>Task</c>；
/// 让 <c>ValueTask</c> 真正被排空要改 <c>src</c>（加分支），这句仍对 ⇒
/// <c>C256</c> <b>保持 <c>gap</c></b>，本片只收口「<c>test</c> 空着」的行为判据欠账，
/// 不虚报形状一比一（<c>C363</c>／<c>C324</c>／<c>C357</c>／<c>C361</c>／
/// <c>C333</c>／<c>C083</c> 同口径）。期望值逐字抄生产常量
/// <c>AgentRegistry.DisposedInitiatorMessage</c> 之外的形状，全按探针实测写。
/// </para>
/// <para>
/// <b>否定断言必配成功路径正对照。</b>T1 的「非 Task 档 dispose 不等」配
/// 「Task 档 dispose 必须等」；T2 三档各配「gate 放行后返回值真的能跑完」；
/// T3 的「内层不拖住排空」配「内外都 Task 时两个 gate 都得放行」。
/// 有界等待一律走 <c>SettledWithin</c>（<c>Task.WhenAny</c> + 1 秒），
/// 不让「整条排空被废掉」靠超时假绿。
/// </para>
/// </remarks>
public sealed class NonTaskInitiatorBoundaryTests
{
    private sealed record Harness(Context Ctx, AgentRegistry Service, Fiber Fiber);

    /// <summary>一个真的 awaitable，但<b>不是</b> <c>Task</c>（带 <c>GetAwaiter()</c>）。</summary>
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

    private static async Task SettleAsync()
    {
        for (var i = 0; i < 8; i++)
        {
            await Task.Yield();
        }
    }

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
    /// 没结算的 <c>ValueTask</c> 边界在 <c>operation()</c> 返回那一刻就被放掉：
    /// dispose 不等它、发起者读已经抛，而 <c>Task</c> 正对照必须等 gate。
    /// </summary>
    [Fact]
    public async Task ANonTaskBoundaryIsReleasedBeforeItsOwnWorkSettles()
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
        Assert.Null(service.CurrentInitiator());

        var disposal = harness.Fiber.DisposeAsync();
        Assert.True(await SettledWithin(disposal));
        AssertDisposed(service);
        Assert.False(gate.Task.IsCompleted);

        // 成功路径正对照：这份 ValueTask 本身真的能跑完，不是被丢掉的死对象。
        gate.SetResult();
        await pending;
        Assert.True(gate.Task.IsCompleted);
        await disposal;

        // 正对照：同一条公开入口改返回 Task，dispose 必须等它结算。
        var other = await StartAsync();
        var taskGate = Gate();
        var taskPending = other.Service.WithInitiator(new TestAgent("task"), () => taskGate.Task);
        Assert.Same(taskGate.Task, taskPending);

        var taskDisposal = other.Fiber.DisposeAsync();
        await SettleAsync();
        Assert.False(taskDisposal.IsCompleted);

        taskGate.SetResult();
        await taskPending;
        Assert.True(await SettledWithin(taskDisposal));
        await taskDisposal;
    }

    /// <summary>
    /// 三种非 <c>Task</c> 形状各自跑完：返回值身份／值原样穿过、gate 未放行时 dispose 已结算、
    /// 发起者读抛；<c>Task</c> 那一档方向逐位相反（属性组合 ≠ 固定单点）。
    /// </summary>
    [Fact]
    public async Task EveryNonTaskShapeKeepsItsIdentityWhileTheTaskShapeStillDrains()
    {
        var settled = new List<bool>();

        // ① ValueTask
        {
            var h = await StartAsync();
            var gate = Gate();
            var valueTask = h.Service.WithInitiator(new TestAgent("vt"), () => new ValueTask(gate.Task));
            Assert.False(valueTask.IsCompleted);
            Assert.Null(h.Service.CurrentInitiator());

            var disposal = h.Fiber.DisposeAsync();
            settled.Add(await SettledWithin(disposal));
            AssertDisposed(h.Service);
            Assert.False(gate.Task.IsCompleted);

            gate.SetResult();
            await valueTask;
            await disposal;
        }

        // ② ValueTask<int>
        {
            var h = await StartAsync();
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var valueTask = h.Service.WithInitiator(new TestAgent("vt-int"), () => new ValueTask<int>(gate.Task));
            Assert.False(valueTask.IsCompleted);

            var disposal = h.Fiber.DisposeAsync();
            settled.Add(await SettledWithin(disposal));
            AssertDisposed(h.Service);

            gate.SetResult(42);
            Assert.Equal(42, await valueTask);
            await disposal;
        }

        // ③ 自定义 awaitable：真的带 GetAwaiter()，仍不是 Task。
        {
            var h = await StartAsync();
            var gate = Gate();
            var custom = new CustomAwaitable(gate.Task);
            var returned = h.Service.WithInitiator(new TestAgent("custom"), () => custom);
            Assert.Same(custom, returned);

            var disposal = h.Fiber.DisposeAsync();
            settled.Add(await SettledWithin(disposal));
            AssertDisposed(h.Service);

            gate.SetResult();
            await returned;
            await disposal;
        }

        // ④ Task 正对照：方向相反，且返回值就是同一个任务。
        {
            var h = await StartAsync();
            var gate = Gate();
            var pending = h.Service.WithInitiator(new TestAgent("task"), () => gate.Task);
            Assert.Same(gate.Task, pending);

            var disposal = h.Fiber.DisposeAsync();
            // 与前三档同一口径：有界窗口内是否已经结算，不靠 8 次 Yield 的偶然时序。
            settled.Add(await SettledWithin(disposal));
            Assert.False(disposal.IsCompleted);

            gate.SetResult();
            await pending;
            Assert.True(await SettledWithin(disposal));
            await disposal;
        }

        // 逐位相等（不是只比条数）：前三档都「不等 gate」，只有 Task 档「等 gate」。
        Assert.Equal(new[] { true, true, true, false }, settled.ToArray());
    }

    /// <summary>
    /// 嵌套边界里，内层 <c>ValueTask</c> 不占排空计数：只放行外层 <c>Task</c> 时 dispose 就结算；
    /// 内外都是 <c>Task</c> 的正对照必须两个 gate 都放行。
    /// </summary>
    [Fact]
    public async Task ANestedNonTaskChildDoesNotHoldTheDrainOpen()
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
        await SettleAsync();
        Assert.False(disposal.IsCompleted);
        Assert.False(innerValueTask.IsCompleted);

        outerGate.SetResult();
        await outer;
        Assert.True(await SettledWithin(disposal));
        Assert.False(innerGate.Task.IsCompleted);
        Assert.False(innerValueTask.IsCompleted);

        // 成功路径正对照：内层那份工作真的能跑完，只是它从来没被算进排空。
        innerGate.SetResult();
        await innerValueTask;
        await disposal;

        // 正对照：内外都返回 Task ⇒ 只放行外层仍挂住。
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
        await SettleAsync();
        Assert.False(otherDisposal.IsCompleted);

        otherOuterGate.SetResult();
        await otherOuter;
        await SettleAsync();
        Assert.False(otherDisposal.IsCompleted);
        Assert.False(otherInnerGate.Task.IsCompleted);

        otherInnerGate.SetResult();
        await otherInner!;
        Assert.True(await SettledWithin(otherDisposal));
        await otherDisposal;
    }
}
