namespace Dsh.Tools.Tests;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Ptc.Runtime;

/// <summary>上游 <c>ptc.spec.ts:1141</c>：待写日志有界，且**不因此扣住已经定下的值**。</summary>
/// <remarks>
/// <para>
/// <b>它是背压的正面。</b> 桥把"给程序值"和"记账"拆成两步：先 <c>Settle</c>（结论交给程序），
/// 再起一条**不挡它**的耐久记录。于是同一件事有两个方向的判据——坏的方向是"日志写不动就把
/// 程序也卡住"（那样 PTC 相对多轮工具调用就没有好处了），好的方向是"日志写不动时，已经定下的
/// 值照样到手，但**后面的子调用起不来**"（否则待写 I/O 无界增长，而每条滞留记录都攥着
/// 一整条结论）。
/// </para>
/// <para>
/// <b>上游靠一个堵住的监听器把两个时刻分开。</b> 日志瀑布的第 1、2 次调用各等一个
/// <c>Promise</c>，于是"程序拿到值"与"日志写下去"被拆成两个可观察的时刻：前者必须已经发生，
/// 后者必须还没发生。三次派发、上限压到 1，第三个的开工与否就是背压本身。
/// </para>
/// </remarks>
public sealed class RunCodeBackpressureTests
{
    /// <summary>上游 1141 一比一：待写日志有界，且不扣住已经定下的值。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task BoundsPendingLogWritesWithoutWithholdingSettledValuesFromTheProgram()
    {
        var setup = await RunCodeHarness.MountedAsync("bounded-log-writes", maxParallelSubCalls: 1);

        var firstLog = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondLog = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logs = 0;

        _ = setup.Context.On(ToolEvents.PtcDispatchLog, args =>
        {
            var ordinal = ++logs;
            var release = ordinal switch
            {
                1 => firstLog.Task,
                2 => secondLog.Task,
                _ => Task.CompletedTask,
            };

            return BlockAsync(args, release);
        });

        setup.Runtime.Behavior = async request =>
        {
            var echo = request.Bindings[0].Functions["echo"];

            // ① 值照常到手——虽然两条日志都还堵着。
            Assert.Equal("echo:one", Text(await echo(Args("one")).ConfigureAwait(false)));
            Assert.Equal("echo:two", Text(await echo(Args("two")).ConfigureAwait(false)));

            // ② 两次日志**已经开工**（监听器进了两次），但一条都没落盘。
            //    `logs` 是在 `Settle` 之后才自增的（先给值、再记账），所以"值到手 ⇒ 监听器跑过"
            //    在 C# 里不成立，要有界地等它到 2（`C335`）。
            await RunCodeHarness.WaitForFlag(() => Volatile.Read(ref logs) == 2, "both log listeners to start")
                .ConfigureAwait(false);
            Assert.Empty(RunCodeHarness.Events(setup, "tool/ptc-dispatch"));

            // ③ 第三次调用不能被派发：待写日志已经到上限，驱动道卡在收尾那一段里。
            //    这里是**反向**断言，只能靠一段安静窗口说完（上游那句 `await Promise.resolve()`
            //    在 C# 里推不动这条链，`C335`）。窗口够不够长不由时钟论证，由两件事钉住：
            //    ④ 里"一开闸它就到了"（因果），以及变异 M2——删掉背压循环时这条判据
            //    在同一个窗口里变红（`porting/scripts/mut_run_code_backpressure.py`）。
            var third = echo(Args("three"));
            await RunCodeHarness.Quietly().ConfigureAwait(false);
            Assert.Equal(["one", "two"], setup.EchoCalls);

            // ④ 放开第一条日志 ⇒ 第三个才开工，程序拿到它的值。
            firstLog.SetResult();
            Assert.Equal("echo:three", Text(await third.ConfigureAwait(false)));

            secondLog.SetResult();
            return new PtcRunResult([], JsonValue.Create("complete"));
        };

        try
        {
            var result = await RunCodeHarness.Within(
                RunCodeHarness.RunAsync(setup, "program", agent: setup.Agent),
                "run_code to settle behind a blocked log write");

            Assert.IsType<ToolExecutionResult.Success>(result.Value);
            Assert.Equal(3, RunCodeHarness.Events(setup, "tool/ptc-dispatch").Count);
        }
        finally
        {
            // 上游同一个理由：断言一失败，两条记录就永远等不到门开——整份判据会**挂住**
            // 而不是变红（§213 的教训）。门必须无条件放开。
            firstLog.TrySetResult();
            secondLog.TrySetResult();
        }
    }

    /// <summary>正对照：上限放回 10 时，同一个堵住的监听器拦不住第三次派发。</summary>
    /// <remarks>
    /// <para>
    /// <b>它防的是"③ 绿错了原因"。</b> 上一条判"第三个没开工"，而"没开工"也可能来自一个把派发
    /// 序列化的实现（每次只跑一个子调用）——那种实现同样能让 ③ 绿，却让 PTC 的并发白给。
    /// 这一条把上限放开，要求第三条**在两条日志都还堵着的时候就开工**：背压的边界是
    /// **待写日志的条数**，不是"同时只能有一个子调用"。
    /// </para>
    /// <para>
    /// 上游没有这一条（它的 `<c>maxParallelSubCalls: 1</c>` 是写死的），所以这是自有正对照——
    /// 而它必须存在：没有它，把桥改成串行执行仍然全绿。
    /// </para>
    /// </remarks>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task DispatchesTheThirdCallWhenThePendingLogBoundAllowsIt()
    {
        var setup = await RunCodeHarness.MountedAsync("bounded-log-writes-open", maxParallelSubCalls: 10);

        var firstLog = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondLog = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logs = 0;

        _ = setup.Context.On(ToolEvents.PtcDispatchLog, args =>
        {
            var ordinal = ++logs;
            var release = ordinal switch
            {
                1 => firstLog.Task,
                2 => secondLog.Task,
                _ => Task.CompletedTask,
            };

            return BlockAsync(args, release);
        });

        setup.Runtime.Behavior = async request =>
        {
            var echo = request.Bindings[0].Functions["echo"];
            Assert.Equal("echo:one", Text(await echo(Args("one")).ConfigureAwait(false)));
            Assert.Equal("echo:two", Text(await echo(Args("two")).ConfigureAwait(false)));
            await RunCodeHarness.WaitForFlag(() => Volatile.Read(ref logs) == 2, "both log listeners to start")
                .ConfigureAwait(false);
            Assert.Empty(RunCodeHarness.Events(setup, "tool/ptc-dispatch"));

            var third = echo(Args("three"));

            // 正向断言："第三条**该**开工"不能靠一次 `Task.Yield` 猜，也不能靠一段安静窗口
            // 赌（`C335`）：它有界地等到第三条真的进了工具体，而两条日志此刻都还堵着。
            await RunCodeHarness.WaitForEchoCalls(setup, 3, "the third dispatch to reach echo")
                .ConfigureAwait(false);

            // 三条都开过工，而日志一条都还没落盘：上限在 10，滞留在上限之下。
            Assert.Equal(["one", "two", "three"], setup.EchoCalls);

            firstLog.SetResult();
            secondLog.SetResult();
            Assert.Equal("echo:three", Text(await third.ConfigureAwait(false)));
            return new PtcRunResult([], JsonValue.Create("complete"));
        };

        try
        {
            var result = await RunCodeHarness.Within(
                RunCodeHarness.RunAsync(setup, "program", agent: setup.Agent),
                "run_code to settle three dispatches behind two blocked log writes");

            Assert.IsType<ToolExecutionResult.Success>(result.Value);
            Assert.Equal(3, RunCodeHarness.Events(setup, "tool/ptc-dispatch").Count);
        }
        finally
        {
            firstLog.TrySetResult();
            secondLog.TrySetResult();
        }
    }

    /// <summary>模拟上游那个 <c>async (_dispatch, next) =&gt; { await gate; return next() }</c>。</summary>
    /// <param name="args">瀑布参数：<c>[dispatch, next]</c>。</param>
    /// <param name="release">这次调用要等的那个门。</param>
    /// <returns>下一个监听器（或默认内容提供者）给出的结论。</returns>
    /// <remarks>
    /// <b>必须把 <c>next()</c> 的返回值 await 掉。</b> <c>next</c> 返回的是一个装箱的
    /// <c>Task&lt;object?&gt;</c>，直接 <c>return</c> 它会让落盘那一层拿到一个 Task 而不是内容
    /// （<c>SettleAsync</c> 只解一层）。
    /// </remarks>
    private static async Task<IReadOnlyList<ContentBlock>> BlockAsync(object?[] args, Task release)
    {
        await release.ConfigureAwait(false);
        var next = ((Func<object?>)args[^1]!)();
        var content = next is Task<object?> task ? await task.ConfigureAwait(false) : next;
        return (IReadOnlyList<ContentBlock>)content!;
    }

    private static JsonNode Args(string value) =>
        new JsonObject { ["value"] = value };

    private static string Text(JsonNode? value) => value!.GetValue<string>();
}
