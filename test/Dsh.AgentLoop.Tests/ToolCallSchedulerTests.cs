namespace Dsh.AgentLoop.Tests;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Cosmokit;
using Dsh.Infra;
using Dsh.Session;
using Dsh.Tools;

/// <summary>`tool-calls.ts` 的判据（§232）：分组、屏障、重分类、模型序提交。</summary>
/// <remarks>
/// <para>
/// <b>上游那 22 条判据全部经整条循环观察</b>（`ctx.agentLoop.create` ＋ `followup` ＋ `until`），
/// 而循环本体（`agent.ts`）还没落。于是本片按 §180／§231 的先例**直接喂调度器**：
/// 一个假接缝扮演工具运行时，判的是"调度器怎么排、怎么落盘"，不是"运行时怎么跑"——
/// 后者已经在 `Dsh.Tools.Tests` 判过（`ToolRuntimeStagedTests` 16 条）。
/// </para>
/// <para>
/// <b>假接缝的四段与真的一样分四步</b>，只是 pre/post-execute 什么都不做：这样"只有派发那一段
/// 可以重叠"这条性质仍然由**调度器**决定——判据要坏的正是那一层。
/// </para>
/// <para>
/// <b>等待一律有界。</b> 上游用 `until(predicate)`（1000 次 `setTimeout(0)`）；本仓用
/// <see cref="Until"/>（5 秒上限）＋ <see cref="Bounded"/>（5 秒上限），因为一条永远等不到的事件
/// 会让整份测试没有汇总行（§213）。
/// </para>
/// </remarks>
public sealed class ToolCallSchedulerTests
{
    /// <summary>上游 `tool-calls.spec.ts:109`：并行安全的兄弟真的一起开始，而且按模型顺序开始。</summary>
    /// <remarks>
    /// <b>"一起"不是"都结束了"。</b> 三个调用各有一道闸门，判据在**一个都没放行**的时候断言三条
    /// 都已经开始——只判"最后都跑完了"的判据对串行实现也是绿的。
    /// </remarks>
    [Fact]
    public async Task RunsParallelSafeSiblingsConcurrently()
    {
        var setup = new Setup(cap: 8);
        var p = setup.Gated("p", parallel: true);
        setup.Register(p);

        var run = setup.Schedule(Call("c1", "p", "1"), Call("c2", "p", "2"), Call("c3", "p", "3"));

        await Until(() => setup.Starts().Length == 3, "三个兄弟都该已经开始");
        Assert.Equal(["1", "2", "3"], setup.Starts());

        p.Release("1");
        p.Release("2");
        p.Release("3");
        Assert.False(await Bounded(run));
    }

    /// <summary>上游 `tool-calls.spec.ts:126`：中间那个互斥调用把顺序切成三组。</summary>
    /// <remarks>
    /// <b>判的是事件的先后，不是最终结果。</b> 上游期望
    /// <c>['r-start-A1', 'r-end-A1', 'w-A2', 'r-start-A3', 'r-end-A3']</c>：两个并行安全的调用
    /// 在互斥调用两侧各成一组，而**第二组的读取必须晚于写入结束**。串行实现也能给出这个顺序，
    /// 所以这一条配 <see cref="RunsParallelSafeSiblingsConcurrently"/> 一起看：前者判"该并行时并行"，
    /// 后者判"该互斥时互斥"。
    /// </remarks>
    [Fact]
    public async Task AnExclusiveCallBetweenTwoParallelSafeCallsFormsABarrier()
    {
        var setup = new Setup(cap: 8);
        var order = new List<string>();
        var reader = setup.Immediate("r", parallel: true, execute: id =>
        {
            order.Add($"r-start-{id}");
            order.Add($"r-end-{id}");
            return $"r-{id}";
        });
        var writer = setup.Immediate("w", parallel: false, execute: id =>
        {
            order.Add($"w-{id}");
            return $"w-{id}";
        });
        setup.Register(reader);
        setup.Register(writer);

        var run = setup.Schedule(
            Call("c1", "r", "A1"),
            Call("c2", "w", "A2"),
            Call("c3", "r", "A3"));

        Assert.False(await Bounded(run));
        Assert.Equal(["r-start-A1", "r-end-A1", "w-A2", "r-start-A3", "r-end-A3"], order);

        // 三组 ⇒ 三条调用 ＋ 三条结果，按模型顺序，序号密集（本仓日志从 0 起）。
        Assert.Equal(["c1", "c2", "c3"], setup.ResultCallIds());
        Assert.Equal([0L, 1L, 2L, 3L, 4L, 5L], setup.EventSeqNumbers());
    }

    /// <summary>上游 `tool-calls.spec.ts:153`：屏障里的调用换掉了工具，后面的兄弟被重新分类。</summary>
    /// <remarks>
    /// <b>"重分类"只判得出在"下一次启动之前重读"这一种写法下。</b> 批次开始时读一次的实现，
    /// 会把 <c>c2</c> 与 <c>c3</c> 都当成并行安全、一起启动——于是<b>第三条也会开始</b>，
    /// 而它在模型顺序里排在屏障后面。判据在放到第一个之后断言"第二条才开始"，
    /// 中途那 5 毫秒的等待就是"第三条**没有**抢跑"的观察窗口（上游同一个写法）。
    /// </remarks>
    [Fact]
    public async Task ReclassifiesPendingCallsAfterAnExclusiveBarrierReplacesTheirTool()
    {
        var setup = new Setup(cap: 8);
        var safe = setup.Immediate("x", parallel: true, execute: id => $"old-{id}");
        var replacement = setup.Gated("x", parallel: false);
        setup.Register(safe);
        setup.Register(setup.Immediate(
            "replace",
            parallel: false,
            execute: _ =>
            {
                setup.Unregister("x");
                setup.Register(replacement);
                return "replaced";
            }));

        var run = setup.Schedule(
            Call("c1", "replace", "0"),
            Call("c2", "x", "1"),
            Call("c3", "x", "2"));

        await Until(() => replacement.Starts().Length == 1, "被换上的工具该开始第一次");
        await Task.Delay(5);
        Assert.Equal(["1"], replacement.Starts());

        replacement.Release("1");
        await Until(() => replacement.Starts().Length == 2, "屏障过了之后第二条才该开始");
        Assert.Equal(["1", "2"], replacement.Starts());

        replacement.Release("2");
        Assert.False(await Bounded(run));

        // 三条都落盘，且都按模型顺序指向各自的调用事件。
        Assert.Equal(["c1", "c2", "c3"], setup.ResultCallIds());
        Assert.All(setup.Results(), result => Assert.Single(result.SourceEventSeqs ?? []));
    }

    /// <summary>上游 `tool-calls.spec.ts:194`：一条结果让下一个调用变得互斥，于是不再补位。</summary>
    /// <remarks>
    /// <para>
    /// <b>这是"池子里正在跑的"与"还没启动的"分家的地方。</b> 上限是 2，前两条已在跑；
    /// 第一个结果提交时把 <c>x</c> 换成互斥版本，于是**第三条不许再进池**——它要等到
    /// 池子排空、作为新的屏障单独跑。
    /// </para>
    /// <para>
    /// <b>"结果观察者"在假接缝里是提交那一刻的回调。</b> 上游挂的是 <c>tools/result</c> 事件，
    /// 它在提交路径上、与"这一条已经落盘"同时发生；这里的 <see cref="FakeSeam.Observer"/>
    /// 在 <c>finalize</c> 里被调，位置相同。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive()
    {
        var setup = new Setup(cap: 2);
        var initial = setup.Gated("x", parallel: true);
        var replacement = setup.Gated("x", parallel: false);
        setup.Register(initial);
        setup.Observer = callId =>
        {
            if (callId != "c1")
            {
                return;
            }

            setup.Unregister("x");
            setup.Register(replacement);
        };

        var run = setup.Schedule(
            Call("c1", "x", "1"),
            Call("c2", "x", "2"),
            Call("c3", "x", "3"));

        await Until(() => initial.Starts().Length == 2, "上限是 2，前两条该都在跑");
        initial.Release("1");
        await Until(() => setup.ResultCallIds().Length == 1, "第一条结果该已经落盘");
        await Task.Delay(5);

        // 第三条**没有**进池：它现在是互斥调用。
        Assert.Empty(replacement.Starts());

        initial.Release("2");
        await Until(() => replacement.Starts().Length == 1, "池子排空之后第三条才作为屏障开始");
        Assert.Equal(["3"], replacement.Starts());

        replacement.Release("3");
        Assert.False(await Bounded(run));
        Assert.Equal(["c1", "c2", "c3"], setup.ResultCallIds());
    }

    /// <summary>上游 `tool-calls.spec.ts:230`：后完成的那条先落定，但结果按模型顺序提交。</summary>
    /// <remarks>
    /// <b>判据分两段，缺一段就有一条错法。</b> ① 第二条先放行、第一条还挂着时，日志里
    /// **一条 <c>tool/result</c> 都没有**（等到就提交等于把模型顺序打乱，模型会看到
    /// 两个结果对不上自己的调用顺序）；② 两条都放行之后，结果的顺序是 <c>c1</c>、<c>c2</c>。
    /// </remarks>
    [Fact]
    public async Task CommitsToolResultInModelOrderEvenWhenALaterCallSettlesFirst()
    {
        var setup = new Setup(cap: 8);
        var p = setup.Gated("p", parallel: true);
        setup.Register(p);

        var run = setup.Schedule(Call("c1", "p", "1"), Call("c2", "p", "2"));
        await Until(() => setup.Starts().Length == 2, "两条该都在跑");

        p.Release("2");
        await Task.Delay(20);
        Assert.Empty(setup.ResultCallIds());

        p.Release("1");
        Assert.False(await Bounded(run));
        Assert.Equal(["c1", "c2"], setup.ResultCallIds());
    }

    /// <summary>上游 `tool-calls.spec.ts:253`：派生历史按模型顺序配对，哪怕日志是交错写的。</summary>
    /// <remarks>
    /// <b>这一条判的是"日志顺序"而不是"提交顺序"已经不够。</b> 上一条的落盘顺序对，但派生历史
    /// 若按日志里的物理顺序配对，模型照样会看到 <c>c2</c> 的结果排在 <c>c1</c> 前——上游那条判据
    /// 读的是 <c>deriveMessages()</c> 里的工具消息顺序。本仓同一个入口叫
    /// <see cref="Session.DeriveMessages"/>。
    /// </remarks>
    [Fact]
    public async Task DerivedHistoryPairsCallsInModelOrderRegardlessOfToolCallLogInterleaving()
    {
        var setup = new Setup(cap: 8);
        var p = setup.Gated("p", parallel: true);
        setup.Register(p);

        var run = setup.Schedule(Call("c1", "p", "1"), Call("c2", "p", "2"));
        await Until(() => setup.Starts().Length == 2, "两条该都在跑");

        p.Release("2");
        p.Release("1");
        Assert.False(await Bounded(run));

        var toolMessages = setup.Session.DeriveMessages().OfType<ToolResultMessage>().ToArray();
        Assert.Equal(
            [new ToolCallId("c1"), new ToolCallId("c2")],
            toolMessages.Select(static message => message.ToolCallId).ToArray());
    }

    /// <summary>上游 `tool-calls.spec.ts:459`：信号在并行组之前就中止了，一条都不许开始。</summary>
    /// <remarks>
    /// <b>判的是"没有 <c>started</c>"，不是"没有结果"。</b> 两种实现都会给出两条
    /// <c>tool/result</c>：真派发了再取消的也会补结果。分岔点在于工具体**有没有跑**。
    /// 顺带钉住合成结果的三格（<c>isError</c>、<c>AbortError</c>、<c>ABORTED_BEFORE_DISPATCH</c>）：
    /// 只判"有两条结果"的话，一条内容为空的合成结果也是绿的。
    /// </remarks>
    [Fact]
    public async Task StartsNoCallsWhenTheSignalIsAlreadyAbortedBeforeAParallelGroup()
    {
        var setup = new Setup(cap: 8);
        var p = setup.Gated("p", parallel: true);
        setup.Register(p);
        setup.Abort();

        var run = setup.Schedule(Call("c1", "p", "1"), Call("c2", "p", "2"));

        Assert.False(await Bounded(run));
        Assert.Empty(setup.Prepares());
        Assert.Empty(p.Starts());
        Assert.Equal(["c1", "c2"], setup.CallIds());

        var details = setup.Details();
        Assert.Equal(["c1", "c2"], [.. details.Select(static detail => detail.CallId)]);
        Assert.All(details, detail =>
        {
            Assert.True(detail.IsError);
            Assert.Equal("AbortError", detail.Name);
            Assert.Equal("ABORTED_BEFORE_DISPATCH", detail.Code);
            Assert.Equal("Error: tool call aborted before dispatch", detail.Text);
        });
    }

    /// <summary>上游 `tool-calls.spec.ts:490`：在有序的 pre-execute 里被取消，兄弟也不许再启动。</summary>
    /// <remarks>
    /// <b>"取消发生在闸门里"是这一条唯一要摆出的现场。</b> 真运行时的第六道闸门是取消本身：
    /// 被取消的调用拿到的是"还没派发就结束"，而不是 <c>Dispatch</c>。假接缝照抄这一格之后，
    /// 判据判的是**调度器的那一半**——它有没有因为信号已经中止而停止启动 <c>c2</c>。
    /// 只判 <c>c1</c> 的话，"c2 照跑"的实现是绿的。
    /// </remarks>
    [Fact]
    public async Task StopsStartingSiblingsWhenAbortFiresDuringOrderedPrepare()
    {
        var setup = new Setup(cap: 8);
        var p = setup.Gated("p", parallel: true);
        setup.Register(p);
        setup.BeforePrepare = callId =>
        {
            if (callId == "c1")
            {
                setup.Abort();
            }

            return Task.CompletedTask;
        };

        var run = setup.Schedule(Call("c1", "p", "1"), Call("c2", "p", "2"));

        Assert.False(await Bounded(run));

        // 判据在这一行：**兄弟的 prepare 一次都没进**（真运行时里它一进就会被闸门短路，
        // 所以"没派发"这件事自己证明不了调度器停过）。
        Assert.Equal(["c1"], setup.Prepares());
        Assert.Empty(p.Starts());
        Assert.Equal(["c1", "c2"], setup.CallIds());
        Assert.All(setup.Details(), detail =>
        {
            Assert.True(detail.IsError);
            Assert.Equal("ABORTED_BEFORE_DISPATCH", detail.Code);
        });
    }

    /// <summary>上游 `tool-calls.spec.ts:522`：取消之后不再补位、已启动的结果照旧提交、上下文按模型序交给调用方。</summary>
    /// <remarks>
    /// <para>
    /// <b>三件事各自钉一条错法。</b> ① <c>starts</c> 是 <c>['1','2']</c>：上限 2 已满，取消之后
    /// <c>c3</c>／<c>c4</c> 不许进池——**连 <c>prepare</c> 都不许进**（"没跑工具"看不见"被端到门口"，
    /// 因为闸门一进 <c>prepare</c> 就短路，日志逐字相同）；② 四条结果都在、顺序是模型顺序，
    /// 后两条是合成取消结果；③ 已经提交的两条带来的附加上下文按**模型顺序**交出去
    /// （<c>ctx-c1</c>、<c>ctx-c2</c>）——交成"谁先完成谁先交"的话，上下文顺序会跟着完成顺序漂。
    /// </para>
    /// <para>
    /// 上游另判"下一次 <c>followup</c> 之后这些上下文才进历史"：那一步要驱动器（下一圈把它
    /// 作为一个新的 <c>user/message</c> 写进日志），本片只判到"交给调用方"这一层。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts()
    {
        var setup = new Setup(cap: 2);
        var p = setup.Gated("p", parallel: true);
        p.ExtraContext = true;
        setup.Register(p);

        var run = setup.Schedule(
            Call("c1", "p", "1"),
            Call("c2", "p", "2"),
            Call("c3", "p", "3"),
            Call("c4", "p", "4"));

        await Until(() => p.Starts().Length == 2, "上限是 2，前两条该都在跑");
        setup.Abort();
        p.Release("1");
        p.Release("2");

        Assert.False(await Bounded(run));
        Assert.Equal(["1", "2"], p.Starts());
        Assert.Equal(["c1", "c2", "c3", "c4"], setup.CallIds());

        // 判据在这一行：**取消之后连 prepare 都不许再进**。「1/2 开始过」看不见这一格——
        // 假接缝（像真运行时一样）在 prepare 里发现信号已中止，会直接返回"还没派发就结束"，
        // 于是 c3／c4 照跑一遍也只留下与"根本没启动"逐字相同的日志。差别在于
        // pre-execute 与审批已经跑过了，而用户刚刚取消了这一步。
        Assert.Equal(["c1", "c2"], setup.Prepares());

        var details = setup.Details();
        Assert.Equal(["c1", "c2", "c3", "c4"], [.. details.Select(static detail => detail.CallId)]);
        Assert.Equal(["done-1", "done-2"], [details[0].Text, details[1].Text]);
        Assert.False(details[0].IsError);
        Assert.False(details[1].IsError);
        Assert.All(details[2..], detail =>
        {
            Assert.True(detail.IsError);
            Assert.Equal("ABORTED_BEFORE_DISPATCH", detail.Code);
        });

        // 上下文按模型顺序交给调用方，而不是按"谁先落定"。
        Assert.Equal(["ctx-c1", "ctx-c2"], setup.Accepted);
    }

    /// <summary>上游 `tool-calls.spec.ts:590`：并行组中止之后，排在它后面的互斥屏障不许再跑。</summary>
    /// <remarks>
    /// <b>这一条判的是"消费了几个位次"。</b> 并行组被取消时，上游返回 <c>consumed: group.length</c>
    /// ——整组都算消费掉，于是排在组里的互斥调用 <c>c3</c> 既不会被调度器再拿出来单独跑，
    /// 也不会漏掉它的合成结果。只把"已启动的那两个"算作消费的话，<c>c3</c> 会作为新的屏障
    /// 再跑一遍：它<b>真会执行</b>，而重放时那条调用已经有一条取消结果了。
    /// </remarks>
    [Fact]
    public async Task DoesNotRunAnExclusiveBarrierAfterAParallelGroupAborts()
    {
        var setup = new Setup(cap: 2);
        var p = setup.Gated("p", parallel: true);
        var x = setup.Immediate("x", parallel: false, execute: id => $"x-{id}");
        setup.Register(p);
        setup.Register(x);

        var run = setup.Schedule(Call("c1", "p", "1"), Call("c2", "p", "2"), Call("c3", "x", "3"));

        await Until(() => p.Starts().Length == 2, "上限是 2，前两条该都在跑");
        setup.Abort();
        p.Release("1");
        p.Release("2");

        Assert.False(await Bounded(run));
        Assert.Empty(x.Starts());
        Assert.Equal(["c1", "c2", "c3"], setup.CallIds());

        var last = setup.Details()[^1];
        Assert.Equal("c3", last.CallId);
        Assert.True(last.IsError);
        Assert.Equal("ABORTED_BEFORE_DISPATCH", last.Code);
        Assert.Equal("Error: tool call aborted before dispatch", last.Text);
    }

    /// <summary>上游 `tool-calls.spec.ts:808`：失败之后不派新的、把已启动的收干，然后抛**第一个**失败。</summary>
    /// <remarks>
    /// <para>
    /// <b>三件事的顺序就是判据。</b> ① <c>c1</c> 失败时 <c>c3</c> 还没启动（上限 2），失败之后
    /// 它也不许启动；② <c>c2</c> 的派发还挂着——调度器要**等它收干**才抛，而不是带着一个在跑的
    /// 派发就把异常递上去（那会让它的结论落进下一圈的日志）；③ 收干时 <c>c2</c> 自己也失败了，
    /// 抛出去的仍然是 <c>c1</c> 那个（**第一个**），不是最后看到的那个。
    /// </para>
    /// <para>
    /// 上游另判"三条 <c>TOOL_OUTCOME_UNKNOWN</c> 的补偿结果 ＋ <c>turn/end</c> 的原因"：
    /// 那是**步主**（`agent.ts`）的活，本片只判调度器这一半。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task StopsNewDispatchesAndDrainsStartedBodiesBeforeSurfacingTheFirstFailure()
    {
        var setup = new Setup(cap: 2);
        var p = setup.Gated("p", parallel: true);
        setup.Register(p);

        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var schedulerError = new InvalidOperationException("scheduler exploded");
        var drainedError = new InvalidOperationException("sibling failed while draining");
        setup.BeforeDispatch = async callId =>
        {
            if (callId == "c1")
            {
                firstEntered.TrySetResult();
                await releaseFirst.Task;
                throw schedulerError;
            }

            secondEntered.TrySetResult();
            await releaseSecond.Task;
            throw drainedError;
        };

        var run = setup.Schedule(Call("c1", "p", "1"), Call("c2", "p", "2"), Call("c3", "p", "3"));
        await Until(
            () => firstEntered.Task.IsCompleted && secondEntered.Task.IsCompleted,
            "前两条都该进到派发段");

        releaseFirst.TrySetResult();
        await Task.Delay(20);
        Assert.False(run.IsCompleted);

        releaseSecond.TrySetResult();
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(run));

        Assert.Same(schedulerError, thrown);
        Assert.Equal(["c1", "c2"], setup.CallIds());
        Assert.Empty(setup.Details());
    }

    /// <summary>上游 `tool-calls.spec.ts:634`（`finalize` 那一格）的调度器半边：失败之前的提交保留。</summary>
    /// <remarks>
    /// <b>判的是"已提交的那一条不许回收"。</b> 收尾段失败时，调度器的动作是"停止新的、
    /// 收干已派发的、把异常原样抛出"——<c>c1</c> 在失败之前就提交完了，它必须留在日志里。
    /// 反过来（把整批一起撤掉）会让模型看到"什么都没发生"，而工具体真的跑过了。
    /// 补偿结果（<c>TOOL_NOT_STARTED</c>／<c>TOOL_OUTCOME_UNKNOWN</c>）是步主的活，不在这一层。
    /// </remarks>
    [Fact]
    public async Task KeepsCommittedResultsWhenFinalizeFails()
    {
        var setup = new Setup(cap: 8);
        var p = setup.Immediate("p", parallel: true, execute: id => $"done-{id}");
        setup.Register(p);

        var failure = new InvalidOperationException("finalize failed");
        setup.FinalizeFailure = callId => callId == "c2" ? failure : null;

        var run = setup.Schedule(Call("c1", "p", "1"), Call("c2", "p", "2"), Call("c3", "p", "3"));
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(run));

        Assert.Same(failure, thrown);
        Assert.Equal(["c1"], setup.ResultCallIds());
        Assert.Equal("done-1", setup.Details()[0].Text);
        Assert.False(setup.Details()[0].IsError);
    }

    /// <summary>
    /// 上游 <c>tool-calls.spec.ts:279</c>：滚动池最多同时在飞 cap 条，结算一条才补下一条。
    /// </summary>
    /// <remarks>
    /// <b>「起两条」与「补第三条」是两格。</b> 只判「最后四条结果都在」对串行实现也绿；
    /// 只判「起两条」对「池子永不补充」也绿。于是判据在<b>一个都没放行</b>时先钉
    /// <c>["1","2"]</c>，再放行一条、等第三条真的开始，并把前四条落盘事件的
    /// 类型＋调用 id 逐字对上（<c>call:c1, call:c2, result:c1, call:c3</c>）。
    /// 与 <c>StopsReplenishingWhenAResultObserverMakesTheNextCallExclusive</c> 的分界是：
    /// 那条把第三条重分类成互斥屏障、判它<b>不</b>进池；本片判它作为并行调用<b>补</b>进池。
    /// </remarks>
    [Fact]
    public async Task RollingPoolStartsAtMostTheCapAndReplenishesAsCallsSettle()
    {
        var setup = new Setup(cap: 2);
        var p = setup.Gated("p", parallel: true);
        setup.Register(p);

        var run = setup.Schedule(
            Call("c1", "p", "1"),
            Call("c2", "p", "2"),
            Call("c3", "p", "3"),
            Call("c4", "p", "4"));

        await Until(() => setup.Starts().Length == 2, "cap=2：前两条该都在跑");
        await Task.Delay(5);
        Assert.Equal(["1", "2"], setup.Starts());
        Assert.Equal(["c1", "c2"], setup.CallIds());

        p.Release("1");
        await Until(() => setup.Starts().Length == 3, "第一条结算后补第三条");
        Assert.Equal(["1", "2", "3"], setup.Starts());
        Assert.Equal(["c1", "c2", "c3"], setup.CallIds());
        Assert.Equal(["c1"], setup.ResultCallIds());

        // 上游 slice(0, 4)：调用/结果的落盘顺序逐字。
        var trail = setup.Session.SnapshotEvents()
            .Where(evt => evt is ToolCallEvent or ToolResultEvent)
            .Select(evt => evt is ToolCallEvent call
                ? "call:" + call.CallId.Value
                : "result:" + ((ToolResultEvent)evt).Message.ToolCallId.Value)
            .Take(4)
            .ToArray();
        Assert.Equal(["call:c1", "call:c2", "result:c1", "call:c3"], trail);

        p.Release("2");
        p.Release("3");
        await Until(() => setup.Starts().Length == 4, "再补第四条");
        Assert.Equal(["1", "2", "3", "4"], setup.Starts());
        p.Release("4");

        Assert.False(await Bounded(run));
        // 正对照：四条结果按模型顺序全部落盘（不是只跑到第三条）。
        Assert.Equal(["c1", "c2", "c3", "c4"], setup.ResultCallIds());
    }

    /// <summary>
    /// 上游 <c>tool-calls.spec.ts:311</c>：cap = 1 时第二条不得早于第一条结算。
    /// </summary>
    /// <remarks>
    /// <b>「没起第二条」要连 <c>tool/call</c> 都没落盘。</b> 只用
    /// <c>Starts()</c> 判的话，「第二条已经派发但被闸门挡住」也会绿 ⇒ 补
    /// <c>CallIds() == ["c1"]</c> 与结果列表为空。放行之后才等第二条开始。
    /// </remarks>
    [Fact]
    public async Task ACapOfOneStartsNoSecondCallBeforeTheFirstSettles()
    {
        var setup = new Setup(cap: 1);
        var p = setup.Gated("p", parallel: true);
        setup.Register(p);

        var run = setup.Schedule(Call("c1", "p", "1"), Call("c2", "p", "2"));

        await Until(() => setup.Starts().Length == 1, "cap=1：只该起第一条");
        await Task.Delay(5);
        Assert.Equal(["1"], setup.Starts());
        Assert.Equal(["c1"], setup.CallIds());
        Assert.Empty(setup.ResultCallIds());

        p.Release("1");
        await Until(() => setup.Starts().Length == 2, "第一条结算后第二条才开始");
        Assert.Equal(["1", "2"], setup.Starts());
        Assert.Equal(["c1"], setup.ResultCallIds());

        // 正对照：两条都跑完、结果按模型序落盘。
        p.Release("2");
        Assert.False(await Bounded(run));
        Assert.Equal(["c1", "c2"], setup.ResultCallIds());
    }

    /// <summary>
    /// 上游 <c>tool-calls.spec.ts:330</c>：工厂创建的每个代理都吃到配置里的 cap。
    /// </summary>
    /// <remarks>
    /// <b>形状差（<c>C264</c>）：</b>上游 <c>ctx.plugin(AgentLoop, {maxParallelToolCalls})</c>
    /// 的插件装载层在本仓没有等价物；<c>ReactLoopAgent.cs:829</c> 传的是
    /// <c>() =&gt; Config.MaxParallelToolCalls</c>，即「每个 agent 自己的
    /// <c>AgentLoopConfig</c> 经活视图喂给自己的调度器」。于是这里造两份不同的
    /// <c>AgentLoopConfig</c>、各自建一个会话与调度器，钉「两份配置的 cap 各自生效、
    /// 互不串台」。与 <c>:311</c> 的分界是：那条把字面量 1 直接传给调度器，
    /// 本条把<b>配置对象</b>作为注入窗口，且是两个独立 agent。
    /// </remarks>
    [Fact]
    public async Task EveryAgentsConfiguredCapReachesItsOwnScheduler()
    {
        var serial = new AgentLoopConfig { MaxParallelToolCalls = 1 };
        var paired = new AgentLoopConfig { MaxParallelToolCalls = 2 };

        var serialSetup = new Setup(cap: 1);
        var pairedSetup = new Setup(cap: 2);
        var serialTool = serialSetup.Gated("p", parallel: true);
        var pairedTool = pairedSetup.Gated("p", parallel: true);
        serialSetup.Register(serialTool);
        pairedSetup.Register(pairedTool);

        var serialRun = new ToolCallScheduler(
                serialSetup.Seam,
                serialSetup.Session,
                agent: null,
                () => serial.MaxParallelToolCalls)
            .ExecuteAsync(
                1,
                1,
                [Call("c1", "p", "1"), Call("c2", "p", "2")],
                serialSetup.Controller.Signal,
                _ => { });
        var pairedRun = new ToolCallScheduler(
                pairedSetup.Seam,
                pairedSetup.Session,
                agent: null,
                () => paired.MaxParallelToolCalls)
            .ExecuteAsync(
                1,
                1,
                [Call("c1", "p", "1"), Call("c2", "p", "2"), Call("c3", "p", "3")],
                pairedSetup.Controller.Signal,
                _ => { });

        await Until(() => serialSetup.Starts().Length == 1, "cap=1 的 agent 只起一条");
        await Until(() => pairedSetup.Starts().Length == 2, "cap=2 的 agent 起两条");
        await Task.Delay(5);
        Assert.Equal(["1"], serialSetup.Starts());
        Assert.Equal(["1", "2"], pairedSetup.Starts());
        // 两个 agent 的日志各自独立，没有把对方的配置读串。
        Assert.Equal(["c1"], serialSetup.CallIds());
        Assert.Equal(["c1", "c2"], pairedSetup.CallIds());

        // 正对照：两个 agent 都跑得完，结果按模型序落盘。
        serialTool.Release("1");
        await Until(() => serialSetup.Starts().Length == 2, "串行 agent 放行后才补第二条");
        serialTool.Release("2");
        pairedTool.Release("1");
        await Until(() => pairedSetup.Starts().Length == 3, "并行 agent 放行后补第三条");
        pairedTool.Release("2");
        pairedTool.Release("3");

        Assert.False(await Bounded(serialRun));
        Assert.False(await Bounded(pairedRun));
        Assert.Equal(["c1", "c2"], serialSetup.ResultCallIds());
        Assert.Equal(["c1", "c2", "c3"], pairedSetup.ResultCallIds());
    }

    /// <summary>
    /// §422：稳定引用被 <c>VolatileRef.Update</c> 换过快照后，<b>下一组</b>工具调用
    /// 采样到的是新预算（上游 <c>tool-calls.ts:132</c> 每组读一次 <c>get()</c>）。
    /// </summary>
    /// <remarks>
    /// <b>这一格判的是「未来」而不是「当前」。</b> 只断言
    /// <c>config.MaxParallelToolCalls</c> 变了，对「调度器在构造时把 cap 抄成常量」
    /// 的实现也全绿；这里让同一份 <c>AgentLoopConfig</c> 连喂三组独立调度器，
    /// 每次都从 <c>() =&gt; Config.MaxParallelToolCalls</c> 读预算，于是
    /// <c>2 → 1 → 2</c> 三档的起飞条数就是有牙齿的后果。
    /// 每组配完整正对照（三条结果按模型序落盘），少了它「把整条调度废掉」也全绿。
    /// </remarks>
    [Fact]
    public async Task AVolatileBudgetChangeIsSampledByTheNextToolGroup()
    {
        var live = VolatileRef.Create(2L);
        var config = new AgentLoopConfig { LiveMaxParallelToolCalls = live };

        async Task<string[]> GroupAsync(string prefix, int expectedStarts)
        {
            var setup = new Setup(cap: 2);
            var tool = setup.Gated("p", parallel: true);
            setup.Register(tool);

            var run = new ToolCallScheduler(
                    setup.Seam,
                    setup.Session,
                    agent: null,
                    () => config.MaxParallelToolCalls)
                .ExecuteAsync(
                    1,
                    1,
                    [
                        Call($"{prefix}1", "p", $"{prefix}1"),
                        Call($"{prefix}2", "p", $"{prefix}2"),
                        Call($"{prefix}3", "p", $"{prefix}3"),
                    ],
                    setup.Controller.Signal,
                    _ => { });

            await Until(() => setup.Starts().Length == expectedStarts, $"{prefix} 组应起 {expectedStarts} 条");
            await Task.Delay(5);
            var starts = setup.Starts();
            Assert.Equal(expectedStarts, starts.Length);

            // 正对照：放行之后整组跑完，三条结果按模型序落盘。
            // ⚠️ Starts() 现在由 FakeTool 在闸门建好后回调，按它逐条放行不会丢；
            // 仍然逐条等「真的开始了」，让正对照和 cap=2/1/2 的起飞条数钉在同一观察点上。
            for (var index = 1; index <= 3; index++)
            {
                var id = $"{prefix}{index}";
                await Until(() => setup.Starts().Contains(id), $"{id} 该已经开始");
                tool.Release(id);
            }

            Assert.False(await Bounded(run));
            Assert.Equal([$"{prefix}1", $"{prefix}2", $"{prefix}3"], setup.ResultCallIds());
            return starts;
        }

        Assert.Equal(["a1", "a2"], await GroupAsync("a", 2));

        VolatileRef.Update(live, VolatileRef.Create(1L));
        Assert.Equal(1, config.MaxParallelToolCalls);
        Assert.Equal(["b1"], await GroupAsync("b", 1));

        // 换回 2 ⇒ 「只把新值缓存了一次」的实现会在这里露馅。
        VolatileRef.Update(live, VolatileRef.Create(2L));
        Assert.Equal(2, config.MaxParallelToolCalls);
        Assert.Equal(["c1", "c2"], await GroupAsync("c", 2));
    }

    /// <summary>上游 <c>tool-calls.spec.ts:634</c> 的 <c>it.each(['execution-mode','prepare','finalize'])</c> 三档。</summary>
    /// <remarks>
    /// <b>属性组合 ≠ 固定单点</b>：三档必须各自跑完再逐位对比。第一档
    /// （<c>execution-mode</c>）字典序最靠前、形状也最「少」——只判它时
    /// 「prepare 与 finalize 都退化成 execution-mode」的实现照样全绿。
    /// 上游同一个 <c>it</c> 里钉的是 <c>executed</c>／<c>sourceEventSeqs</c>／
    /// 三条 <c>tool/result</c>；本仓按 §232 先例直接喂调度器，改钉等价后果：
    /// <c>Starts()</c>（工具体跑过谁）、<c>Prepares()</c>（谁进了 prepare）、
    /// <c>CallIds()</c>（谁落了 <c>tool/call</c>）、<c>ResultCallIds()</c>（谁提交了结果）。
    /// ⚠️ <b>单元判据 ≠ 入口判据</b>：<c>KeepsCommittedResultsWhenFinalizeFails</c>
    /// 只判 <c>finalize</c> 一档的「c1 不许回收」；<c>SchedulerFailureForkRecoveryTests</c>
    /// 从 <c>resume.spec.ts:979</c> 的 fork 视角判 prepare 一档的补偿结果。
    /// 三档「失败发生在哪一段 → 下一段有没有进」的逐位对比全仓没有。
    /// </remarks>
    [Fact]
    public async Task FailurePhaseDeterminesHowFarTheSecondCallGets()
    {
        var shapes = new List<string>();
        foreach (var phase in FailurePhases)
        {
            var setup = FailedSetup(phase, out var failure);
            var run = setup.Schedule(
                Call("c1", "p", "1"), Call("c2", "p", "2"), Call("c3", "p", "3"));
            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(run));

            Assert.Same(failure, thrown);
            Assert.Equal($"{phase} failed", thrown.Message);
            shapes.Add($"{phase}|starts={string.Join(",", setup.Starts())}"
                + $"|prepares={string.Join(",", setup.Prepares())}"
                + $"|calls={string.Join(",", setup.CallIds())}"
                + $"|results={string.Join(",", setup.ResultCallIds())}");
        }

        Assert.Equal(
            [
                "execution-mode|starts=1|prepares=c1|calls=c1|results=c1",
                "prepare|starts=1|prepares=c1,c2|calls=c1,c2|results=c1",
                "finalize|starts=1,2|prepares=c1,c2|calls=c1,c2|results=c1",
            ],
            shapes);
    }

    /// <summary>三档共同的后果：只留第一条已提交结果，第三条连 <c>tool/call</c> 都没落。</summary>
    /// <remarks>
    /// <b>否定断言必配成功路径正对照</b>：每档都另起一个不注入失败的独立世界，
    /// 三条结果按模型序全部落盘 —— 少了它，「把整条调度废掉、一律抛异常」也全绿。
    /// 期望值逐字手算自上游 <c>results.map(...)</c> 与 <c>results[0].message</c>，
    /// 不从本仓实现读常量。
    /// </remarks>
    [Fact]
    public async Task EveryFailurePhaseKeepsExactlyTheFirstCommittedResult()
    {
        foreach (var phase in FailurePhases)
        {
            var setup = FailedSetup(phase, out _);
            var run = setup.Schedule(
                Call("c1", "p", "1"), Call("c2", "p", "2"), Call("c3", "p", "3"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(run));

            Assert.Equal(["c1"], setup.ResultCallIds());
            Assert.Single(setup.Details());
            Assert.Equal("done-1", setup.Details()[0].Text);
            Assert.False(setup.Details()[0].IsError);
            Assert.DoesNotContain("c3", setup.CallIds());

            var clean = CleanSetup();
            var cleanRun = clean.Schedule(
                Call("c1", "p", "1"), Call("c2", "p", "2"), Call("c3", "p", "3"));
            Assert.False(await Bounded(cleanRun));
            Assert.Equal(["c1", "c2", "c3"], clean.ResultCallIds());
        }
    }

    /// <summary>三档各自的下一组仍能跑完（上游「恢复后继续一回合」的等价后果）。</summary>
    /// <remarks>
    /// 撤掉故障注入后在<b>同一套夹具</b>上再调度一组新调用，
    /// 钉住「失败没有把在飞表／提交游标污染成永久坏状态」。
    /// 上游这段是 <c>adapter.requests[1]</c> 的八项历史序列加
    /// <c>turn/end completed</c>；本仓直接喂调度器，改钉结果逐位。
    /// </remarks>
    [Fact]
    public async Task AFailedPhaseDoesNotPoisonTheFollowingGroup()
    {
        foreach (var phase in FailurePhases)
        {
            var setup = FailedSetup(phase, out _);
            var failed = setup.Schedule(
                Call("c1", "p", "1"), Call("c2", "p", "2"), Call("c3", "p", "3"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Bounded(failed));

            setup.ExecutionModeFailure = null;
            setup.BeforePrepare = null;
            setup.FinalizeFailure = null;

            var next = setup.Schedule(
                Call("d1", "p", "4"), Call("d2", "p", "5"), Call("d3", "p", "6"));
            Assert.False(await Bounded(next));
            Assert.Equal(["c1", "d1", "d2", "d3"], setup.ResultCallIds());
        }
    }

    private static readonly string[] FailurePhases = ["execution-mode", "prepare", "finalize"];

    private static Setup CleanSetup()
    {
        var setup = new Setup(cap: 8);
        setup.Register(setup.Immediate("p", parallel: true, execute: id => $"done-{id}"));
        return setup;
    }

    /// <summary>照上游三档各替换一段接缝：对 <c>c2</c> 抛一次性异常。</summary>
    private static Setup FailedSetup(string phase, out InvalidOperationException failure)
    {
        var setup = CleanSetup();
        // ⚠️ CS1628：out 参数不能被 lambda 捕获 ⇒ 先落到局部变量，最后再赋给 out。
        var error = new InvalidOperationException($"{phase} failed");
        switch (phase)
        {
            case "execution-mode":
                setup.ExecutionModeFailure = callId => callId == "c2" ? error : null;
                break;
            case "prepare":
                setup.BeforePrepare = callId => callId == "c2"
                    ? Task.FromException(error)
                    : Task.CompletedTask;
                break;
            default:
                setup.FinalizeFailure = callId => callId == "c2" ? error : null;
                break;
        }

        failure = error;
        return setup;
    }

    /// <summary>造一条模型给的调用。</summary>
    /// <param name="callId">调用 id。</param>
    /// <param name="name">工具名。</param>
    /// <param name="id">参数里那个 <c>id</c>（判据用它数"谁开始了"）。</param>
    /// <returns>调用块。</returns>
    private static ToolCallBlock Call(string callId, string name, string id) =>
        new(new ToolCallId(callId), name, $"{{\"id\":\"{id}\"}}");

    /// <summary>等到 <paramref name="predicate"/> 成立；5 秒还不成立就是判据自己红。</summary>
    /// <param name="predicate">条件。</param>
    /// <param name="because">条件成立时该发生什么（红的时候读这句话）。</param>
    /// <returns>等待任务。</returns>
    /// <exception cref="InvalidOperationException">时限到了条件还不成立。</exception>
    private static async Task Until(Func<bool> predicate, string because)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!predicate())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new InvalidOperationException($"until: {because}");
            }

            await Task.Delay(5);
        }
    }

    /// <summary>有界地等一次调度跑完（不会让整份挂住）。</summary>
    /// <param name="run">调度任务。</param>
    /// <returns>它说的"要不要结束回合"。</returns>
    private static async Task<bool> Bounded(Task<bool> run)
    {
        // ⚠️ **`WhenAny` 在多个任务都已结束时返回哪个没有保证。**
        //    原版直接 `WhenAny(run, Delay(5s))` 再断言 `Same(run, winner)`：
        //    `run` 可能在 `IsCompleted` 检查之后、注册 WhenAny 之前完成，
        //    此时 Delay 也可能先被选中 ⇒ 断言红，而 `run` 本身完全正常。
        //    §1057 第 1057b 次整份里那条 5 秒红就出在这里。
        //
        //    修法：**Delay 赢了也不能立刻判红**，要再看一次 `run` 是否已经完成；
        //    只有它真的还没完成才算超时。这样既保留"有界"性质，又不制造假红。
        if (run.IsCompleted)
        {
            return await run;
        }

        var winner = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(5)));
        if (!ReferenceEquals(winner, run) && !run.IsCompleted)
        {
            Assert.Fail("Bounded: 调度任务 5 秒内没有完成");
        }

        return await run;
    }

    /// <summary>一次装配：一个假接缝 ＋ 一个真会话 ＋ 一个调度器。</summary>
    /// <param name="cap">并行上限。</param>
    private sealed class Setup(int cap)
    {
        /// <summary>写 <c>tool/call</c> 与 <c>tool/result</c> 的会话。</summary>
        public Session Session { get; } = Session.Create(new SessionId("scheduler"));

        /// <summary>假接缝。</summary>
        public FakeSeam Seam { get; } = new();

        /// <summary>提交那一刻的回调（上游 <c>tools/result</c> 观察者的位置）。</summary>
        public Action<string>? Observer
        {
            get => Seam.Observer;
            set => Seam.Observer = value;
        }

        /// <summary>这一步的取消控制器（判据从这里按开关）。</summary>
        public AbortController Controller { get; } = new();

        /// <summary>被接受的附加上下文（按接受顺序的正文）。</summary>
        public List<string> Accepted { get; } = [];

        /// <summary>派发前的那道闸门／故障注入（参数是 callId）。</summary>
        public Func<string, Task>? BeforeDispatch
        {
            get => Seam.BeforeDispatch;
            set => Seam.BeforeDispatch = value;
        }

        /// <summary>prepare 里的那道闸门（参数是 callId）。</summary>
        public Func<string, Task>? BeforePrepare
        {
            get => Seam.BeforePrepare;
            set => Seam.BeforePrepare = value;
        }

        /// <summary>收尾段的故障注入：返回异常就由它抛（参数是 callId）。</summary>
        public Func<string, Exception?>? FinalizeFailure
        {
            get => Seam.FinalizeFailure;
            set => Seam.FinalizeFailure = value;
        }

        /// <summary>§424：执行模式判定的故障注入（参数是 callId）。</summary>
        public Func<string, Exception?>? ExecutionModeFailure
        {
            get => Seam.ExecutionModeFailure;
            set => Seam.ExecutionModeFailure = value;
        }

        /// <summary>中止这一步（上游 <c>agent.cancel({kind:'user'})</c>）。</summary>
        public void Abort() => _ = Controller.Abort(new object());

        /// <summary>注册一个工具（同名覆盖，对应上游 <c>register</c> 的替换）。</summary>
        /// <param name="tool">工具。</param>
        public void Register(FakeTool tool) => Seam.Register(tool);

        /// <summary>撤销一个工具（对应上游 <c>register</c> 返回的 <c>dispose</c>）。</summary>
        /// <param name="name">工具名。</param>
        public void Unregister(string name) => Seam.Unregister(name);

        /// <summary>造一个"放行才完成"的工具。</summary>
        /// <param name="name">工具名。</param>
        /// <param name="parallel">是否并行安全。</param>
        /// <returns>那个工具。</returns>
        public FakeTool Gated(string name, bool parallel) =>
            new(name, parallel, gated: true, execute: null, onStarted: id => Seam.MarkStarted(id));

        /// <summary>造一个"立刻完成"的工具。</summary>
        /// <param name="name">工具名。</param>
        /// <param name="parallel">是否并行安全。</param>
        /// <param name="execute">跑一次（参数里的 <c>id</c> 进去，文本出来）。</param>
        /// <returns>那个工具。</returns>
        public FakeTool Immediate(string name, bool parallel, Func<string, string> execute) =>
            new(name, parallel, gated: false, execute: execute, onStarted: id => Seam.MarkStarted(id));

        /// <summary>调度一批调用（在测试线程上跑，判据从外面放行闸门）。</summary>
        /// <param name="calls">调用，按模型顺序。</param>
        /// <returns>"要不要结束回合"。</returns>
        public Task<bool> Schedule(params ToolCallBlock[] calls) =>
            new ToolCallScheduler(Seam, Session, agent: null, () => cap)
                .ExecuteAsync(1, 1, calls, Controller.Signal, message =>
                {
                    lock (Accepted)
                    {
                        Accepted.Add(string.Join("\n", message.Content.OfType<TextBlock>().Select(block => block.Text)));
                    }
                });

        /// <summary>已经开始的参数 <c>id</c>（快照）。</summary>
        /// <returns>按开始顺序。</returns>
        public string[] Starts() => Seam.Starts();

        /// <summary>进到 prepare 的调用 id（快照）。</summary>
        /// <returns>按进入顺序。</returns>
        public string[] Prepares() => Seam.Prepares();

        /// <summary>日志里每条结果的模型侧调用 id（按落盘顺序）。</summary>
        /// <returns>调用 id。</returns>
        public string[] ResultCallIds() => Results().Select(static result => result.Message.ToolCallId.Value).ToArray();

        /// <summary>日志里的工具结果事件（按落盘顺序）。</summary>
        /// <returns>那些事件。</returns>
        public ToolResultEvent[] Results() =>
            [.. Session.SnapshotEvents().OfType<ToolResultEvent>()];

        /// <summary>日志里每条调用的模型侧 id（按落盘顺序）。</summary>
        /// <returns>调用 id。</returns>
        public string[] CallIds() =>
            [.. Session.SnapshotEvents().OfType<ToolCallEvent>().Select(static e => e.CallId.Value)];

        /// <summary>每条结果的四格（调用 id、是不是失败、错误名与码、面向模型的文本）。</summary>
        /// <returns>按落盘顺序。</returns>
        public (string CallId, bool IsError, string? Name, string? Code, string Text)[] Details() =>
            [.. Results().Select(static result => (
                result.Message.ToolCallId.Value,
                result.Message.IsError,
                result.Error?.Name,
                result.Error?.Code,
                string.Join("\n", result.Message.Content.OfType<TextBlock>().Select(static block => block.Text))))];

        /// <summary>全部事件的序号（用来判"调用/结果成对且密集"）。</summary>
        /// <returns>序号。</returns>
        public long[] EventSeqNumbers() =>
            [.. Session.SnapshotEvents().Select(static e => e.Seq.Value)];
    }

    /// <summary>一个假工具：并发许可 ＋ 一道闸门 ＋ 一句"怎么跑"。</summary>
    /// <param name="name">工具名。</param>
    /// <param name="parallel">是否并行安全。</param>
    /// <param name="gated">是否要等放行。</param>
    /// <param name="execute">立刻完成的工具怎么跑。</param>
    private sealed class FakeTool(
        string name,
        bool parallel,
        bool gated,
        Func<string, string>? execute,
        Action<string>? onStarted = null)
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, TaskCompletionSource> _gates = new(StringComparer.Ordinal);
        private readonly List<string> _started = [];
        private readonly Action<string>? _onStarted = onStarted;

        /// <summary>工具名。</summary>
        public string Name { get; } = name;

        /// <summary>是否并行安全。</summary>
        public bool Parallel { get; } = parallel;

        /// <summary>这次调用的结论要不要带一条"附加上下文"（上游 <c>tools/post-execute</c> 的返回）。</summary>
        public bool ExtraContext { get; set; }

        /// <summary>已经开始的参数 <c>id</c>（快照）。</summary>
        /// <returns>按开始顺序。</returns>
        public string[] Starts()
        {
            lock (_gate)
            {
                return [.. _started];
            }
        }

        /// <summary>放行一个 <paramref name="id"/>（不存在时什么也不做）。</summary>
        /// <param name="id">参数里的 id。</param>
        public void Release(string id)
        {
            lock (_gate)
            {
                if (_gates.Remove(id, out var gate))
                {
                    gate.TrySetResult();
                }
            }
        }

        /// <summary>跑一次。</summary>
        /// <param name="id">参数里的 id。</param>
        /// <returns>面向模型的文本。</returns>
        public async Task<string> RunAsync(string id)
        {
            if (!gated)
            {
                lock (_gate)
                {
                    _started.Add(id);
                }

                // 把"可放行"这件事同步告诉接缝：调用方看到 Starts() 之后，
                // Release(id) 必须已经找得到闸门（§1057 后的竞态修补）。
                _onStarted?.Invoke(id);
                return execute!(id);
            }

            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                _gates[id] = gate;
                _started.Add(id);
            }

            // 先注册闸门，再让接缝记下"开始了"。否则测试按 Starts() 立刻
            // Release(id) 时，_gates[id] 可能还没建好，放行就丢了，工具永远等下去。
            _onStarted?.Invoke(id);

            await gate.Task;
            return $"done-{id}";
        }
    }

    /// <summary>一条"不是用户"的消息来源（上游判据读 <c>source.kind !== 'user'</c>）。</summary>
    private sealed record ProbeSource : MessageSource
    {
        /// <inheritdoc />
        public override string Kind => "p";
    }

    /// <summary>假接缝：四段分开，派发段真的可以重叠。</summary>
    /// <remarks>
    /// <b>它不校验参数、不跑策略、不物化</b>——那些都是 `Dsh.Tools` 的事（那边 16 条 staged 判据）。
    /// 这里只模拟"一次调用被拆成四段"这件事本身，因为**顺序**是调度器的责任。
    /// </remarks>
    private sealed class FakeSeam : IToolSchedulerSeam
    {
        private readonly Lock _gate = new();
        private readonly List<FakeTool> _tools = [];
        private readonly List<string> _started = [];
        private readonly List<string> _prepared = [];

        /// <summary>提交那一刻的回调（上游 <c>tools/result</c>）。</summary>
        public Action<string>? Observer { get; set; }

        /// <summary>派发前的那道闸门／故障（参数是 callId）；抛就是"派发失败"。</summary>
        public Func<string, Task>? BeforeDispatch { get; set; }

        /// <summary>prepare 里的那道闸门（参数是 callId）。</summary>
        public Func<string, Task>? BeforePrepare { get; set; }

        /// <summary>收尾段的故障注入：返回异常就由它抛（参数是 callId）。</summary>
        public Func<string, Exception?>? FinalizeFailure { get; set; }

        /// <summary>
        /// §424：执行模式判定的故障注入（参数是 callId）。上游
        /// <c>tool-calls.spec.ts:634</c> 的 <c>it.each</c> 第一档把
        /// <c>ctx.tools.executionMode</c> 换成对 c2 抛错的替身；
        /// 本仓对应 <c>ToolCallScheduler.cs:291</c> 的 <c>_seam.ExecutionMode</c>。
        /// </summary>
        public Func<string, Exception?>? ExecutionModeFailure { get; set; }

        /// <summary>注册（同名替换）。</summary>
        /// <param name="tool">工具。</param>
        public void Register(FakeTool tool)
        {
            lock (_gate)
            {
                _ = _tools.RemoveAll(existing => existing.Name == tool.Name);
                _tools.Add(tool);
            }
        }

        /// <summary>撤销。</summary>
        /// <param name="name">工具名。</param>
        public void Unregister(string name)
        {
            lock (_gate)
            {
                _ = _tools.RemoveAll(existing => existing.Name == name);
            }
        }

        /// <summary>工具已经把闸门建好、可以放行了；由 <see cref="FakeTool"/> 回调。</summary>
        /// <param name="id">参数里的 id。</param>
        /// <remarks>
        /// ⚠️ 不能在 <see cref="DispatchAsync"/> 里提前记：那时工具还没建立闸门，
        /// 调用方按 <see cref="Starts"/> 立刻 <c>Release(id)</c> 会漏放，整条调度永久挂住。
        /// </remarks>
        public void MarkStarted(string id)
        {
            lock (_gate)
            {
                _started.Add(id);
            }
        }

        /// <summary>已经开始的参数 <c>id</c>（快照）。</summary>
        /// <returns>按开始顺序。</returns>
        public string[] Starts()
        {
            lock (_gate)
            {
                return [.. _started];
            }
        }

        /// <inheritdoc />
        public ToolExecutionMode ExecutionMode(ToolExecutionInput input)
        {
            if (ExecutionModeFailure?.Invoke(input.CallId.Value) is { } error)
            {
                throw error;
            }

            return Find(input.Name).Parallel ? ToolExecutionMode.Parallel : ToolExecutionMode.Exclusive;
        }

        /// <summary>进到 prepare 的调用 id（快照）。</summary>
        /// <remarks>
        /// <b>"没派发"自己证明不了调度器停过</b>：真运行时的闸门一进 prepare 就会因取消而短路，
        /// 于是兄弟即使被启动了也留不下"已经开始"的痕迹。要有"谁被端到 prepare 门口"这一格才判得动。
        /// </remarks>
        /// <returns>按进入顺序。</returns>
        public string[] Prepares()
        {
            lock (_gate)
            {
                return [.. _prepared];
            }
        }

        /// <inheritdoc />
        public async ValueTask<ToolSchedulerStep> PrepareAsync(ToolExecutionInput input)
        {
            lock (_gate)
            {
                _prepared.Add(input.CallId.Value);
            }

            if (BeforePrepare is { } gate)
            {
                await gate(input.CallId.Value).ConfigureAwait(false);
            }

            var run = new ToolRunContext(new ToolExecution(
                input.CallId,
                input.RootCallId ?? input.CallId,
                input.Name,
                input.Arguments,
                input.Signal,
                input.Agent,
                input.Parent,
                input.Schema));

            // 真运行时的闸门顺序是"取消 → pre-execute → 审批 → 守卫 → 取消"：**取消之后再取消一次**，
            // 于是"在 pre-execute 里被取消"的调用拿到的是 FinalResult（还没派发就结束了），
            // 不是 Dispatch。假接缝照抄这一格，因为"停不停兄弟"正是判据要看的那件事。
            return input.Signal.IsAborted
                ? new ToolSchedulerStep.FinalResult(run, ToolOutcomes.AbortedBeforeDispatch())
                : new ToolSchedulerStep.Dispatch(run);
        }

        /// <inheritdoc />
        public async ValueTask<ToolSchedulerStep> DispatchAsync(ToolRunContext run)
        {
            if (BeforeDispatch is { } gate)
            {
                await gate(run.CallId.Value).ConfigureAwait(false);
            }

            var tool = Find(run.Execution.Name);
            var id = IdOf(run.Execution.Arguments);
            // 这里只负责把调用交给工具；"开始了"由 FakeTool 在闸门建好后回调 MarkStarted，
            // 避免调用方按 Starts() 立刻 Release 时闸门还没注册。
            var text = await tool.RunAsync(id).ConfigureAwait(false);
            return new ToolSchedulerStep.PostResult(
                run,
                new ToolExecutionResult.Success(
                    null,
                    [new TextBlock(text)],
                    AdditionalContexts: tool.ExtraContext
                        ? [Messages.CreateUserMessage([new TextBlock($"ctx-{run.CallId.Value}")], new ProbeSource())]
                        : null));
        }

        /// <inheritdoc />
        public ToolExecutionResult Finish(ToolRunContext run, ToolExecutionResult result)
        {
            Observer?.Invoke(run.CallId.Value);
            return result;
        }

        /// <inheritdoc />
        public ValueTask<ToolExecutionResult> FinalizeAsync(ToolRunContext run, ToolExecutionResult result)
        {
            if (FinalizeFailure?.Invoke(run.CallId.Value) is { } failure)
            {
                throw failure;
            }

            return new(Finish(run, result));
        }

        /// <summary>取当前注册的那个工具。</summary>
        /// <param name="name">工具名。</param>
        /// <returns>工具。</returns>
        /// <exception cref="InvalidOperationException">没有这个工具。</exception>
        private FakeTool Find(string name)
        {
            lock (_gate)
            {
                for (var index = _tools.Count - 1; index >= 0; index--)
                {
                    if (_tools[index].Name == name)
                    {
                        return _tools[index];
                    }
                }
            }

            throw new InvalidOperationException($"no such tool: {name}");
        }

        /// <summary>从参数里读那个 <c>id</c>（上游 `args.id`）。</summary>
        /// <param name="arguments">调度器解析出来的参数。</param>
        /// <returns>id。</returns>
        /// <remarks>
        /// <b>读的是注册表那侧的 <see cref="object"/> 形状，不是 <see cref="JsonNode"/>。</b>
        /// 上游 `JSON.parse` 给的就是普通对象，本仓对应的是字典（`C322`）——调度器在交出参数
        /// 之前已经换过一次向。就地读树会在这里静默读空，而这九条判据全部只判"跑到了哪一组"，
        /// 于是它们会红在一个与被测行为无关的地方。
        /// </remarks>
        private static string IdOf(object? arguments) => arguments switch
        {
            IReadOnlyDictionary<string, object?> map => map["id"] as string ?? string.Empty,
            string raw => raw,
            _ => string.Empty,
        };
    }
}
