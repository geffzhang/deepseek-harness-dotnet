namespace Dsh.Tools.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Scope;
using Dsh.Session;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// B3.9f：`run_code` 桥（§208 的 B3.9h）要的三件 registry 侧前置——**staged 调度接口**、
/// **`tools/ptc-dispatch-log` 瀑布**、**cwd 决策**。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片没有上游判据，所以每件都得自己写"能看见它"的判据。</b> 上游那四步是
/// `index.ts` 里的 <c>private</c> 方法（`TOOL_RUNTIME_SCHEDULER` 是一个 <c>unique symbol</c>，
/// 只为同包的 `ptc.ts` 存在），`ptc.spec.ts` 一条都没直接打过它们——111 次执行全压在桥的
/// 两侧。于是本片的判据不是"上游那一条搬过来"，而是**"桥少调用/多调用一步时会红"**：
/// 每一条都钉在"哪一段真的跑了"或"交给桥的落点是什么"上。
/// </para>
/// <para>
/// <b>三者共用一套夹具（两个服务，没有代理）。</b> 与 `ToolRuntimePipelineTests` 同构：
/// 提示词服务 ＋ 工具注册表；策略由判据自己挂监听器提供，其余接缝按需装。
/// </para>
/// <para>
/// <b>分段驱动必须与一次跑完等价，这是本片的总前提。</b> 若分段少了任何一段、或某段多跑了
/// 一次策略，<see cref="WalkingTheStagesProducesTheSameResultAndTheSameEventSequenceAsOneShot"/>
/// 会先把这件事打红，后面那些"某一段没跑/跑了"的断言才有意义。
/// </para>
/// </remarks>
public sealed class ToolRuntimeStagedTests
{
    private static readonly AbortSignal Idle = new AbortController().Signal;

    // ── 一、staged 调度接口（上游 ToolRuntimeScheduler 的四个门面） ──────────────────

    /// <summary>
    /// 分段走完与一次跑完，**结论相同、事件序列逐位相同**。
    /// </summary>
    /// <remarks>
    /// <b>这条是整片的对照物。</b> 去掉 <c>FinalizeStagedAsync</c> 里的 post-execute、
    /// 或让 <c>PrepareStagedAsync</c> 顺手把体也跑了，结论可能一模一样（体是幂等的回显），
    /// 但事件序列会变——所以判的是序列，不是文本。
    /// </remarks>
    [Fact]
    public async Task WalkingTheStagesProducesTheSameResultAndTheSameEventSequenceAsOneShot()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("t"));

        var seen = new List<(string Call, string Event)>();
        _ = ctx.On(ToolEvents.PreExecute, args => Trace(args, seen, "pre-execute"));
        _ = ctx.On(ToolEvents.Execute, args => Trace(args, seen, "execute"));
        _ = ctx.On(ToolEvents.PostExecute, args => Trace(args, seen, "post-execute"));
        _ = ctx.On(ToolEvents.Result, args =>
        {
            seen.Add((((ToolExecution)args[0]!).CallId.Value, "result"));
            return null;
        });

        var oneShot = await runtime.ExecuteAsync(Call("t", callId: "one-shot"));
        var staged = await WalkStagesAsync(runtime, Call("t", callId: "staged"));

        Assert.Equal(Text(oneShot), Text(staged));
        Assert.Equal(
            seen.Where(entry => entry.Call == "one-shot").Select(entry => entry.Event),
            seen.Where(entry => entry.Call == "staged").Select(entry => entry.Event));
        Assert.Equal(["pre-execute", "execute", "post-execute", "result"], seen.Where(e => e.Call == "one-shot").Select(e => e.Event));
    }

    /// <summary>
    /// 第 1 步只跑到闸门：**体一次都没跑**，<c>execute</c> 与 <c>result</c> 都没发。
    /// </summary>
    /// <remarks>
    /// <b>"少做一步"的正面判据。</b> 桥要的是"先把有序阶段跑完、把槽位让出来"；如果
    /// <c>PrepareStagedAsync</c> 顺手启动了体（等于退回 <see cref="ToolRuntime.ExecuteAsync"/>），
    /// 并发几十个子调用的桥就永远没有"只跑前半段"的落点。
    /// </remarks>
    [Fact]
    public async Task PrepareRunsTheGateAndNeverStartsTheBody()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var bodyCalls = 0;
        runtime.At(ctx).Register(Tool("t", onRun: () => bodyCalls += 1));

        var counts = new Counting();
        counts.Subscribe(ctx);

        var step = await runtime.PrepareStagedAsync(Call("t"));

        Assert.Equal(ToolStage.Dispatch, step.Stage);
        Assert.Null(step.Result);
        Assert.Equal(0, bodyCalls);
        Assert.Equal((1, 0, 0, 0), (counts.Pre, counts.Execute, counts.Post, counts.Result));
    }

    /// <summary>
    /// 第 2 步只跑环绕派发与工具体：闸门**不再跑一遍**，策略还看不见这次调用。
    /// </summary>
    [Fact]
    public async Task DispatchRunsOnlyTheAroundAndBodyStage()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var bodyCalls = 0;
        runtime.At(ctx).Register(Tool("t", onRun: () => bodyCalls += 1));

        var counts = new Counting();
        counts.Subscribe(ctx);

        var prepared = await runtime.PrepareStagedAsync(Call("t"));
        var dispatched = await runtime.DispatchStagedAsync(prepared.Run);

        Assert.Equal(ToolStage.PostResult, dispatched.Stage);
        Assert.Equal("ran:t", Text(Settled(dispatched)));
        Assert.Equal(1, bodyCalls);
        // 闸门只跑一次（不是"每次进这个门面都重跑一遍"），策略一次都没看见。
        Assert.Equal((1, 1, 0, 0), (counts.Pre, counts.Execute, counts.Post, counts.Result));
    }

    /// <summary>
    /// 第 3 步的两个入口：<c>finalize</c> 跑 <c>post-execute</c>，<c>finish</c> 不跑。
    /// </summary>
    /// <remarks>
    /// <b>这就是"为什么它们必须是一个独立入口、而不是一个布尔参数"的判据。</b> 合成
    /// <c>Commit(run, result, postExecute: false)</c> 之后，调用点传错一个 <see langword="false"/>
    /// 的症状是"坏监听器的异常被递给了下一圈策略"（§204 的老坑）；本轮把两条路各走一遍，
    /// 断言被策略改写的那份内容只在 <c>finalize</c> 那支出现。
    /// </remarks>
    [Fact]
    public async Task FinalizeRunsPostExecuteWhileFinishLeavesTheSettledResultAlone()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("t"));

        var postCalls = 0;
        _ = ctx.On(ToolEvents.PostExecute, _ =>
        {
            postCalls += 1;
            return PostToolDecisions.ReplaceValue("rewritten");
        });

        var finalized = await WalkStagesAsync(runtime, Call("t", callId: "finalized"));
        Assert.Equal("rewritten", Text(finalized));
        Assert.Equal(1, postCalls);

        // 第二条路：同一个工具、同样的派发段，但走 finish。
        var prepared = await runtime.PrepareStagedAsync(Call("t", callId: "finished"));
        var dispatched = await runtime.DispatchStagedAsync(prepared.Run);
        var finished = runtime.FinishStaged(dispatched.Run, Settled(dispatched));

        Assert.Equal("ran:t", Text(finished));
        Assert.Equal(1, postCalls);
    }

    /// <summary>
    /// 提交序是**调用方给的**，不是完成序：两个子派发交错跑完，收尾按提交序，策略就按提交序看见。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>这一条判的是"门面自己不排序"，而那正是桥要的东西。</b> 桥把慢速落盘的后端挡在槽位外，
    /// 靠的就是"先跑完的先不算数、按提交序收尾"。门面若自己排了队（或把等价结论缓存起来），
    /// 正对照会红。
    /// </para>
    /// <para>
    /// <b>正对照是"倒过来提交就倒过来看见"</b>：同一个夹具，只换收尾顺序，观察到的顺序跟着换
    /// ⇒ 顺序确实来自调用方，而 <c>post-execute</c> 也确实看见了每一次。
    /// </para>
    /// <para>
    /// <b>整段套一个 20 秒的界（这条是踩出来的）。</b> 夹具的门是"第一段的体在等第一条 tcs"，
    /// 于是任何"prepare 顺手把体也跑了"的实现会**卡在 prepare 上**而不是变红——本片的 M1
    /// 就是这样报了 TIMEOUT，而按纪律 TIMEOUT 不计覆盖。加界之后它变成一条明确的失败：
    /// 界内没走完 ⇒ 那一段没在"只跑它自己"。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task TheCallerOwnsTheCommitOrderSoPostExecuteSeesSubmissionOrder()
    {
        var work = SubmissionOrderAsync();
        var finished = await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(20)));

        Assert.Same(work, finished);
        await work;
    }

    private static async Task SubmissionOrderAsync()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runtime.At(ctx).Register(Tool("slow", blockOn: () => first.Task));
        runtime.At(ctx).Register(Tool("fast", blockOn: () => second.Task));

        var seen = new List<string>();
        _ = ctx.On(ToolEvents.PostExecute, args =>
        {
            seen.Add(((ToolExecution)args[0]!).Name);
            return ((Func<object?>)args[^1]!)();
        });

        var slowPrepared = await runtime.PrepareStagedAsync(Call("slow", callId: "sub-1"));
        var fastPrepared = await runtime.PrepareStagedAsync(Call("fast", callId: "sub-2"));

        // 第一条**先派发、后完成**：它的体在等 `first`。第二条派发并立刻完成。
        var slowDispatch = runtime.DispatchStagedAsync(slowPrepared.Run);
        var fastDispatch = runtime.DispatchStagedAsync(fastPrepared.Run);
        second.SetResult();
        var fastDone = await fastDispatch;
        Assert.False(slowDispatch.IsCompleted);

        first.SetResult();
        var slowDone = await slowDispatch;

        // 提交序 = 派发序。第二条虽然先跑完，收尾排在后面。
        var firstFinal = await runtime.FinalizeStagedAsync(slowPrepared.Run, Settled(slowDone));
        var secondFinal = await runtime.FinalizeStagedAsync(fastPrepared.Run, Settled(fastDone));

        Assert.Equal(["slow", "fast"], seen);
        Assert.Equal(("ran:slow", "ran:fast"), (Text(firstFinal), Text(secondFinal)));

        // 正对照：只把提交序倒过来，看见的顺序就倒过来。
        seen.Clear();
        var againSlow = await runtime.PrepareStagedAsync(Call("slow", callId: "sub-3"));
        var againFast = await runtime.PrepareStagedAsync(Call("fast", callId: "sub-4"));
        var a = await runtime.DispatchStagedAsync(againSlow.Run);
        var b = await runtime.DispatchStagedAsync(againFast.Run);
        _ = await runtime.FinalizeStagedAsync(againFast.Run, Settled(b));
        _ = await runtime.FinalizeStagedAsync(againSlow.Run, Settled(a));

        Assert.Equal(["fast", "slow"], seen);
    }

    /// <summary>
    /// 派发前就被放弃的调用是**终局**：桥既不该启动体，也不该把它送进策略。
    /// </summary>
    [Fact]
    public async Task ACallAbortedBeforeDispatchIsTerminalAndNeverStartsTheBody()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var bodyCalls = 0;
        runtime.At(ctx).Register(Tool("t", onRun: () => bodyCalls += 1));

        var counts = new Counting();
        counts.Subscribe(ctx);

        var controller = new AbortController();
        _ = controller.Abort(new OperationCanceledException("stopped"));

        var step = await runtime.PrepareStagedAsync(Call("t", signal: controller.Signal));

        Assert.Equal(ToolStage.FinalResult, step.Stage);
        var failure = Assert.IsType<ToolExecutionResult.Failure>(Settled(step).Value);
        Assert.Equal("ABORTED_BEFORE_DISPATCH", failure.Error.Info?.Code);
        Assert.Equal(0, bodyCalls);
        Assert.Equal((0, 0, 0, 0), (counts.Pre, counts.Execute, counts.Post, counts.Result));
    }

    /// <summary>
    /// 闸门否决**不是终局**：它仍然要过 <c>post-execute</c>（桥必须把结论交给策略）。
    /// </summary>
    /// <remarks>
    /// <b>与上一条是成对的。</b> 上一条钉"放弃＝终局"，这一条钉"否决＝还有一圈"；把两者
    /// 合成"非 Dispatch 就是终局"会让策略失去对否决结论的解释权——而上游的
    /// <c>post-result</c> 与 <c>final-result</c> 正是为这件事分开的两支。
    /// </remarks>
    [Fact]
    public async Task AGateDenialStillReachesPostExecute()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var bodyCalls = 0;
        runtime.At(ctx).Register(Tool("t", onRun: () => bodyCalls += 1));
        _ = ctx.On(ToolEvents.PreExecute, _ => PreToolDecisions.Deny("scoped veto"));

        var postSaw = new List<string?>();
        _ = ctx.On(ToolEvents.PostExecute, args =>
        {
            postSaw.Add(((ToolExecutionResult)args[1]!).Value is ToolExecutionResult.Failure failure
                ? failure.Error.Message
                : null);
            return ((Func<object?>)args[^1]!)();
        });

        var step = await runtime.PrepareStagedAsync(Call("t"));
        Assert.Equal(ToolStage.PostResult, step.Stage);
        Assert.Equal("scoped veto", Text(Settled(step)));

        var finalized = await runtime.FinalizeStagedAsync(step.Run, Settled(step));

        Assert.Equal("scoped veto", Text(finalized));
        Assert.Equal(["scoped veto"], postSaw);
        Assert.Equal(0, bodyCalls);
    }

    /// <summary>
    /// 闸门里抛出的（一个坏监听器）是**管线失败**：策略看不见这次调用。
    /// </summary>
    [Fact]
    public async Task AThrowingPreExecuteListenerIsAPipelineFailureThatPostExecuteNeverSees()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("t"));
        _ = ctx.On(ToolEvents.PreExecute, _ => throw new InvalidOperationException("bad listener"));

        var postCalls = 0;
        _ = ctx.On(ToolEvents.PostExecute, _ =>
        {
            postCalls += 1;
            return PostToolDecisions.ReplaceValue("rewritten");
        });

        var step = await runtime.PrepareStagedAsync(Call("t"));

        Assert.Equal(ToolStage.FinalResult, step.Stage);
        Assert.Equal("bad listener", Text(Settled(step)));
        Assert.Equal(0, postCalls);
    }

    // ── 二、tools/ptc-dispatch-log 瀑布 ────────────────────────────────────────────

    /// <summary>没有监听器时，落盘的就是那份已定的内容——<b>同一份，不是重新投影的一份</b>。</summary>
    [Fact]
    public async Task WithoutAListenerTheSettledContentIsLoggedAsIs()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var dispatch = Dispatch("read", [new TextBlock("full output")]);

        var shaped = await runtime.ShapeDispatchLogAsync(dispatch);

        Assert.Same(dispatch.Content, shaped);
    }

    /// <summary>监听器换掉的只是**日志里那一份**：返回值变了，事件载荷里那份没变。</summary>
    [Fact]
    public async Task AListenerReplacesOnlyTheCopyThatGetsLogged()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        _ = ctx.On(ToolEvents.PtcDispatchLog, _ => new List<ContentBlock> { new TextBlock("preview…") });

        var dispatch = Dispatch("read", [new TextBlock("full output")]);
        var shaped = await runtime.ShapeDispatchLogAsync(dispatch);

        Assert.Equal("preview…", Assert.IsType<TextBlock>(Assert.Single(shaped)).Text);
        Assert.Equal("full output", Assert.IsType<TextBlock>(Assert.Single(dispatch.Content)).Text);
    }

    /// <summary>监听器抛了 ⇒ 用原内容落盘，且这次派发**不失败**。</summary>
    /// <remarks>
    /// <b>收敛不是容错，是这一格的语义。</b> 上游在事件声明里写死了"logging the original
    /// settled content"：一个坏监听器若让整条路径抛，症状是这次子派发**干脆不落盘**——日志里
    /// 少一条记录，几周后才显形。所以这条判据断言两件事：返回原内容、调用没抛。
    /// </remarks>
    [Fact]
    public async Task AThrowingListenerFallsBackToTheSettledContent()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        _ = ctx.On(ToolEvents.PtcDispatchLog, _ => throw new InvalidOperationException("spill backend down"));

        var dispatch = Dispatch("read", [new TextBlock("full output")]);
        var shaped = await runtime.ShapeDispatchLogAsync(dispatch);

        Assert.Same(dispatch.Content, shaped);
    }

    /// <summary>路由键是**外层调用的主体**：打标在别人身上的监听器收不到这次子派发。</summary>
    /// <remarks>
    /// 子调用没有自己的代理——它由外层程序派发，归属者就是外层那次 <c>run_code</c> 的主体。
    /// 三个方向都要钉：同主体收得到、别的主体收不到、没有主体时打标的监听器也收不到
    /// （否则一次没人认领的程序会把内容写进某个代理的日志）。
    /// </remarks>
    [Fact]
    public async Task OnlyTheOuterCallsAgentSeesTheDispatchLog()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var (scope, key) = await Mint(ctx, "a");
        var other = new AgentKey("other");

        var scopedCalls = 0;
        _ = scope.Ctx.On(ToolEvents.PtcDispatchLog, args =>
        {
            scopedCalls += 1;
            return ((Func<object?>)args[^1]!)();
        });
        var globalCalls = 0;
        _ = ctx.On(ToolEvents.PtcDispatchLog, args =>
        {
            globalCalls += 1;
            return ((Func<object?>)args[^1]!)();
        });

        _ = await runtime.ShapeDispatchLogAsync(Dispatch("read", [new TextBlock("mine")], agent: key));
        _ = await runtime.ShapeDispatchLogAsync(Dispatch("read", [new TextBlock("theirs")], agent: other));
        _ = await runtime.ShapeDispatchLogAsync(Dispatch("read", [new TextBlock("nobody")]));

        Assert.Equal(1, scopedCalls);
        // 正对照：全局监听器三次都听见了 ⇒ 后两次不是"整条瀑布没跑"。
        Assert.Equal(3, globalCalls);
    }

    /// <summary>
    /// 这条瀑布**不是** <c>tools/result</c>：两条路互不吃对方的内容。
    /// </summary>
    /// <remarks>
    /// 上游把 <c>spill</c> 一类的东西挂在这条瀑布上，而**没有**让它们改原生工具结果。
    /// 把两件事合到一条事件上看起来更省，代价就写在判据里：一次原生工具调用会开始被改写。
    /// </remarks>
    [Fact]
    public async Task TheDispatchLogWaterfallIsNotTheResultEvent()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        runtime.At(ctx).Register(Tool("t"));

        var dispatchLogCalls = 0;
        _ = ctx.On(ToolEvents.PtcDispatchLog, args =>
        {
            dispatchLogCalls += 1;
            return new List<ContentBlock> { new TextBlock("preview…") };
        });
        var resultCalls = 0;
        _ = ctx.On(ToolEvents.Result, args =>
        {
            resultCalls += 1;
            return new List<ContentBlock> { new TextBlock("native rewrite") };
        });

        // 原生调用走过整条管线：dispatch-log 那条一次都不该被叫。
        var native = await runtime.ExecuteAsync(Call("t"));
        Assert.Equal("ran:t", Text(native));
        Assert.Equal(0, dispatchLogCalls);
        Assert.Equal(1, resultCalls);

        // 反方向：跑一次瀑布，result 那条不该被叫。
        _ = await runtime.ShapeDispatchLogAsync(Dispatch("t", [new TextBlock("full output")]));
        Assert.Equal(1, dispatchLogCalls);
        Assert.Equal(1, resultCalls);
    }

    // ── 三、cwd 决策（上游 requirePtcTransport 交下来的 resolveWorkingDirectory） ──────

    /// <summary>没有主体的程序不需要目录状态——**连服务都不问**。</summary>
    [Fact]
    public async Task AnUnownedProgramRunsWithoutAWorkingDirectory()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var seam = new StubDirectories("C:\\should-not-be-asked");
        _ = ctx.Provide(ToolRuntime.WorkingDirectoryServiceName, seam);

        var run = RunContext("t");
        var directory = await runtime.ResolveWorkingDirectoryAsync(run, Idle);

        Assert.Null(directory);
        Assert.Empty(seam.Calls);
    }

    /// <summary>有主体但部署里没有工作目录服务 ⇒ **响亮失败**，不退回进程 cwd。</summary>
    [Fact]
    public async Task AnAgentOwnedProgramWithoutTheServiceFailsLoud()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);

        var run = RunContext("t", new AgentKey("a"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => runtime.ResolveWorkingDirectoryAsync(run, Idle));
        Assert.Equal("dsh-tools: run_code with an Agent requires workingDirectory", error.Message);
    }

    /// <summary>有主体有服务 ⇒ 问 <c>ensure</c>，交回它的答案，并且**换掉信号**（上游用调用信号）。</summary>
    [Fact]
    public async Task AnAgentOwnedProgramAsksTheServiceToEnsureItsDirectory()
    {
        var ctx = await MountedAsync();
        var runtime = Runtime(ctx);
        var key = new AgentKey("a");
        var seam = new StubDirectories("C:\\work\\a");
        _ = ctx.Provide(ToolRuntime.WorkingDirectoryServiceName, seam);
        var call = new AbortController().Signal;

        var directory = await runtime.ResolveWorkingDirectoryAsync(RunContext("t", key), call);

        Assert.Equal("C:\\work\\a", directory);
        var received = Assert.Single(seam.Calls);
        Assert.Same(key, received.Agent);
        Assert.Same(call, received.Signal);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────────

    /// <summary>按 <see cref="ToolRuntime.ExecuteAsync"/> 的那台状态机把三段走完。</summary>
    private static async Task<ToolExecutionResult> WalkStagesAsync(ToolRuntime runtime, ToolExecutionInput input)
    {
        var prepared = await runtime.PrepareStagedAsync(input);
        return prepared.Stage switch
        {
            ToolStage.Dispatch => await CommitAsync(runtime, await runtime.DispatchStagedAsync(prepared.Run)),
            ToolStage.PostResult => await runtime.FinalizeStagedAsync(prepared.Run, Settled(prepared)),
            _ => runtime.FinishStaged(prepared.Run, Settled(prepared)),
        };
    }

    private static async Task<ToolExecutionResult> CommitAsync(ToolRuntime runtime, StagedStep dispatched) =>
        dispatched.Stage == ToolStage.PostResult
            ? await runtime.FinalizeStagedAsync(dispatched.Run, Settled(dispatched))
            : runtime.FinishStaged(dispatched.Run, Settled(dispatched));

    private static PtcDispatchLog Dispatch(
        string name,
        IReadOnlyList<ContentBlock> content,
        object? agent = null,
        string subCallId = "c1:ptc:0") =>
        new(
            new ToolExecution(new ToolCallId("c1"), new ToolCallId("c1"), name, null, Idle, agent, null),
            new ToolCallId(subCallId),
            name,
            false,
            content,
            agent);

    private static ToolRunContext RunContext(string name, object? agent = null) =>
        new(new ToolExecution(new ToolCallId("c1"), new ToolCallId("c1"), name, null, Idle, agent, null));

    /// <summary>四个事件的计数器（"哪一段真的跑了"的最小观测面）。</summary>
    private sealed class Counting
    {
        public int Pre { get; private set; }

        public int Execute { get; private set; }

        public int Post { get; private set; }

        public int Result { get; private set; }

        public void Subscribe(Context ctx)
        {
            _ = ctx.On(ToolEvents.PreExecute, args => Pass(args, () => Pre += 1));
            _ = ctx.On(ToolEvents.Execute, args => Pass(args, () => Execute += 1));
            _ = ctx.On(ToolEvents.PostExecute, args => Pass(args, () => Post += 1));
            _ = ctx.On(ToolEvents.Result, _ => { Result += 1; return null; });
        }

        private static object? Pass(object?[] args, Action count)
        {
            count();
            return ((Func<object?>)args[^1]!)();
        }
    }

    private static object? Trace(object?[] args, List<(string Call, string Event)> seen, string name)
    {
        seen.Add((((ToolExecution)args[0]!).CallId.Value, name));
        return ((Func<object?>)args[^1]!)();
    }

    private static async Task<Context> MountedAsync()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        return ctx;
    }

    private static ToolRuntime Runtime(Context ctx) =>
        ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)
        ?? throw new InvalidOperationException("the tools service is not mounted");

    private static Task<(Scope Scope, AgentKey Key)> Mint(Context ctx, string name)
    {
        var key = new AgentKey(name);
        return Task.FromResult((Scope.Mint(ctx, key), key));
    }

    private static ToolExecutionInput Call(
        string name,
        object? agent = null,
        string callId = "c1",
        AbortSignal? signal = null) =>
        new(
            new ToolCallId(callId),
            name,
            new Dictionary<string, object?>(StringComparer.Ordinal),
            signal ?? Idle,
            Agent: agent);

    /// <summary>取出这一步携带的结论；<see cref="ToolStage.Dispatch"/> 上没有结论。</summary>
    /// <remarks>
    /// <b>联合是值类型 ⇒ <c>Result</c> 是 <see cref="Nullable{T}"/>，`!` 不拆它。</b> 用
    /// <c>?? throw</c> 而不是 <c>!</c>：真在这一支上缺结论是**夹具写错了**，直接红在那一行
    /// 比让它以"空引用"或"默认值"流到后面好。
    /// </remarks>
    private static ToolExecutionResult Settled(StagedStep step) =>
        step.Result ?? throw new InvalidOperationException($"the {step.Stage} stage carries no settled result");

    private static string Text(ToolExecutionResult result) =>
        (result.Value switch
        {
            ToolExecutionResult.Success success => success.Content,
            ToolExecutionResult.Failure failure => failure.Content,
            _ => throw new InvalidOperationException("unreachable"),
        })[0] is TextBlock block
            ? block.Text.Replace("Error: ", string.Empty, StringComparison.Ordinal)
            : throw new InvalidOperationException("the first content block is not text");

    private static ToolDefinition Tool(string name, Action? onRun = null, Func<Task>? blockOn = null) =>
        DefineTool.Create(new DefineToolOptions
        {
            Name = name,
            Description = $"tool {name}",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal),
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = async (_, _) =>
            {
                onRun?.Invoke();
                if (blockOn is not null)
                {
                    await blockOn().ConfigureAwait(false);
                }

                return $"ran:{name}";
            },
        });

    /// <summary>作用域键：只带一个身份（上游 <c>{ id } as Agent</c>）。</summary>
    private sealed record AgentKey(string Id);

    /// <summary>工作目录接缝的替身：记下每次调用，回一个固定目录。</summary>
    private sealed class StubDirectories(string directory) : IWorkingDirectorySeam
    {
        public List<(object Agent, AbortSignal Signal)> Calls { get; } = [];

        public Task<string> EnsureAsync(object agent, AbortSignal signal)
        {
            Calls.Add((agent, signal));
            return Task.FromResult(directory);
        }
    }
}
