namespace Dsh.AgentLoop.Tests;

using System.Text.Json.Nodes;
using Dsh.Ai;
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
        var winner = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(run, winner);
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
        public FakeTool Gated(string name, bool parallel) => new(name, parallel, gated: true, execute: null);

        /// <summary>造一个"立刻完成"的工具。</summary>
        /// <param name="name">工具名。</param>
        /// <param name="parallel">是否并行安全。</param>
        /// <param name="execute">跑一次（参数里的 <c>id</c> 进去，文本出来）。</param>
        /// <returns>那个工具。</returns>
        public FakeTool Immediate(string name, bool parallel, Func<string, string> execute) =>
            new(name, parallel, gated: false, execute: execute);

        /// <summary>调度一批调用（在测试线程上跑，判据从外面放行闸门）。</summary>
        /// <param name="calls">调用，按模型顺序。</param>
        /// <returns>"要不要结束回合"。</returns>
        public Task<bool> Schedule(params ToolCallBlock[] calls) =>
            new ToolCallScheduler(Seam, Session, agent: null, () => cap)
                .ExecuteAsync(1, 1, calls, new AbortController().Signal, _ => { });

        /// <summary>已经开始的参数 <c>id</c>（快照）。</summary>
        /// <returns>按开始顺序。</returns>
        public string[] Starts() => Seam.Starts();

        /// <summary>日志里每条结果的模型侧调用 id（按落盘顺序）。</summary>
        /// <returns>调用 id。</returns>
        public string[] ResultCallIds() => Results().Select(static result => result.Message.ToolCallId.Value).ToArray();

        /// <summary>日志里的工具结果事件（按落盘顺序）。</summary>
        /// <returns>那些事件。</returns>
        public ToolResultEvent[] Results() =>
            [.. Session.SnapshotEvents().OfType<ToolResultEvent>()];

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
    private sealed class FakeTool(string name, bool parallel, bool gated, Func<string, string>? execute)
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, TaskCompletionSource> _gates = new(StringComparer.Ordinal);
        private readonly List<string> _started = [];

        /// <summary>工具名。</summary>
        public string Name { get; } = name;

        /// <summary>是否并行安全。</summary>
        public bool Parallel { get; } = parallel;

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

                return execute!(id);
            }

            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                _gates[id] = gate;
                _started.Add(id);
            }

            await gate.Task;
            return $"done-{id}";
        }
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

        /// <summary>提交那一刻的回调（上游 <c>tools/result</c>）。</summary>
        public Action<string>? Observer { get; set; }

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
        public ToolExecutionMode ExecutionMode(ToolExecutionInput input) =>
            Find(input.Name).Parallel ? ToolExecutionMode.Parallel : ToolExecutionMode.Exclusive;

        /// <inheritdoc />
        public ValueTask<ToolSchedulerStep> PrepareAsync(ToolExecutionInput input)
        {
            var run = new ToolRunContext(new ToolExecution(
                input.CallId,
                input.RootCallId ?? input.CallId,
                input.Name,
                input.Arguments,
                input.Signal,
                input.Agent,
                input.Parent,
                input.Schema));
            return new ValueTask<ToolSchedulerStep>(new ToolSchedulerStep.Dispatch(run));
        }

        /// <inheritdoc />
        public async ValueTask<ToolSchedulerStep> DispatchAsync(ToolRunContext run)
        {
            var tool = Find(run.Execution.Name);
            var id = IdOf(run.Execution.Arguments);
            lock (_gate)
            {
                _started.Add(id);
            }

            var text = await tool.RunAsync(id).ConfigureAwait(false);
            return new ToolSchedulerStep.PostResult(
                run,
                new ToolExecutionResult.Success(null, [new TextBlock($"done-{text}")]));
        }

        /// <inheritdoc />
        public ToolExecutionResult Finish(ToolRunContext run, ToolExecutionResult result)
        {
            Observer?.Invoke(run.CallId.Value);
            return result;
        }

        /// <inheritdoc />
        public ValueTask<ToolExecutionResult> FinalizeAsync(ToolRunContext run, ToolExecutionResult result) =>
            new(Finish(run, result));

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
        private static string IdOf(object? arguments) => arguments switch
        {
            JsonObject json => json["id"]?.GetValue<string>() ?? string.Empty,
            JsonNode node => node["id"]?.GetValue<string>() ?? string.Empty,
            string raw => raw,
            _ => string.Empty,
        };
    }
}
