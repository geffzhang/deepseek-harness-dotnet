namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Scope;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

/// <summary>
/// 驱动器本体：相位机、五个入站入口、维护任务、唤醒闩、回合边界，以及这一步的流消费与工具派发
/// （上游 <c>packages/core/agent-loop/src/agent.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>假适配器扮演"模型调用"那半边（上游 <c>MockAdapter</c>）。</b> 上游那个类 705 行里有两半：
/// 边界（相位机／驱动道／回合边界）与模型（<c>step</c> 那一整个循环）。§235 只判边界时，
/// "跑一步"经一道**只被假对象实现过**的缝进来；§237 把 <c>step()</c> 接回代理之后，这一片改成
/// 注册一个假 <see cref="LlmAdapter"/>：脚本队列逐次消费，`hang` 挂在请求信号上。
/// 这与上游判据的靶子逐字对应，而且顺手把"请求真的发到了适配器"变成观察面。
/// </para>
/// <para>
/// <b>⚠️ 断言落回日志，不落在假对象的调用记录上。</b> 上游那些 `expect(seen).toEqual([...])`
/// 读的是**适配器收到的消息**；本仓改成读 <c>user/message</c>——那是同一个事实的耐久版本
/// （每条被认领的消息都在发请求之前落盘）。用假对象的记录会让"消息没进日志"照样绿，
/// 而那一格正是 <c>step()</c> 存在的理由。
/// </para>
/// <para>
/// <b>上游 <c>cancel.spec.ts</c> 35 条里能由边界回答的那几条在这里一比一。</b>
/// 需要判"流里的 chunk 怎么结算"的那几条在 <c>StepStreamingTests</c>。
/// </para>
/// </remarks>
public sealed class ReactLoopAgentTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>一条假适配器：记录每一次请求，并按脚本吐 chunk（上游 <c>MockAdapter</c>）。</summary>
    /// <remarks>
    /// <para>
    /// <b>两种脚本形状。</b> 一个委托对**每一趟**都用同一套行为；一串脚本则按趟**逐次消费**
    /// （上游 <c>MockAdapter</c> 的脚本队列）。后者才是上游判据用的形状：
    /// <c>MockAdapter(['hang', textResponse('C reply')])</c> 意思是"第一趟挂住，往后都正常"。
    /// </para>
    /// <para>
    /// <b>⚠️ 挂住必须挂在 <see cref="GenerateOptions.Signal"/> 上。</b> 上游那个 mock 的 <c>hang</c>
    /// 挂到被中止为止；用 <c>await Task.Yield()</c> 造"请求在飞"的窗口是不行的：
    /// 它的续体被排到线程池，另一个线程可能抢在测试线程之前把它跑完 ⇒ 那个窗口根本不存在，
    /// 取消于是落在驱动器收工之后。
    /// </para>
    /// <para>
    /// <b>⚠️ 适配器抛的异常不会直着冒到循环里。</b> 运行时会把它收敛成一个终态失败 chunk
    /// （信号已中止时是 <c>aborted</c>，否则是 <c>error</c>）——那正是上游
    /// <c>llm.stream()</c> 的行为，判据因此走的是 <c>step()</c> 的 <c>finish</c> 那一支，
    /// 不是它的 <c>catch</c>。
    /// </para>
    /// </remarks>
    private sealed class FakeModel : LlmAdapter
    {
        private readonly IReadOnlyList<Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>> _script;
        private int _calls;

        /// <summary>构造一个"每一趟同一套行为"的假适配器。</summary>
        /// <param name="script">每一趟要吐什么。</param>
        public FakeModel(Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> script)
        {
            ArgumentNullException.ThrowIfNull(script);
            _script = [script];
        }

        private FakeModel(IReadOnlyList<Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>> script) =>
            _script = script;

        /// <summary>造一个逐次消费脚本的假适配器（上游 <c>MockAdapter</c> 的脚本队列）。</summary>
        /// <param name="script">每一趟的行为，按趟消费；用完了就沿用最后一条。</param>
        /// <returns>假适配器。</returns>
        public static FakeModel Scripted(
            params Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>[] script)
        {
            ArgumentNullException.ThrowIfNull(script);
            if (script.Length == 0)
            {
                throw new ArgumentException("a scripted adapter needs at least one step", nameof(script));
            }

            return new FakeModel(script);
        }

        /// <summary>挂住直到请求的信号被取消（上游 <c>MockAdapter(['hang'])</c> 的语义）。</summary>
        /// <param name="entered">进入这一趟时调用（用来钉住"请求已发出"）。</param>
        /// <param name="asPlainError">
        /// 中止时抛**普通**异常（上游那个 mock 的形状），而不是取消异常。
        /// </param>
        /// <returns>那一趟的行为。</returns>
        /// <remarks>
        /// <para>
        /// ⚠️ <paramref name="entered"/> 会被调用**多次**（每一趟挂住的那一趟都调），
        /// 所以它得能扛住重复通知——上游那个 <c>expect.poll</c> 也是这个形状。
        /// </para>
        /// <para>
        /// <b>⚠️ <paramref name="asPlainError"/> 是判别力的所在。</b> 上游那个 mock
        /// 适配器在中止时抛的是**普通** <c>Error('aborted')</c>——**不是**取消异常——
        /// 而上游 <c>turn()</c> 的 catch 问的是"**信号有没有被中止**"。
        /// 于是"按异常类型分类"（只把取消异常当中止）在本仓会把上游那一格记成
        /// "错误回合"，还多发一条上游没有的 <c>agent/error</c>。
        /// </para>
        /// </remarks>
        public static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Hang(
            Action? entered = null,
            bool asPlainError = false) =>
            options => HangAsync(options, entered, asPlainError);

        /// <summary>立刻说一句话然后正常收尾（上游 <c>textResponse</c>）。</summary>
        /// <param name="text">模型说的话。</param>
        /// <returns>那一趟的行为。</returns>
        public static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Done(string text = "ok") =>
            _ => TextResponse(text);

        /// <summary>跑过的趟数（＝真的发出过几次模型请求）。</summary>
        public int Calls => Volatile.Read(ref _calls);

        /// <summary>它收到的每一次请求。</summary>
        public List<GenerateOptions> Requests { get; } = [];

        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            var index = Interlocked.Increment(ref _calls) - 1;
            lock (Requests)
            {
                Requests.Add(options);
            }

            var script = _script[Math.Min(index, _script.Count - 1)];
            await foreach (var chunk in script(options).ConfigureAwait(false))
            {
                yield return chunk;
            }
        }

        private static async IAsyncEnumerable<StreamChunk> TextResponse(string text)
        {
            yield return new TextDeltaChunk(0, text);
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask.ConfigureAwait(false);
        }

        private static async IAsyncEnumerable<StreamChunk> HangAsync(
            GenerateOptions options,
            Action? entered,
            bool asPlainError)
        {
            entered?.Invoke();
            try
            {
                await Task.Delay(Timeout.Infinite, options.Signal).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (asPlainError)
            {
                // 上游那个形状：中止时抛的是**普通**异常。
                throw new InvalidOperationException("aborted");
            }

            yield break;
        }
    }

    /// <summary>装好的驱动器与它那一套服务。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Model">假适配器（挂在 <c>mock</c> 这条路由上）。</param>
    private sealed record Stack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        FakeModel Model);

    private static async Task<Stack> StartAsync(FakeModel model)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        _ = projections.Register(InboxProjectionUnit.Instance);
        _ = projections.Register(TurnBoundaryProjectionUnit.Instance);

        // ⚠️ 假适配器**注册在真运行时上**，而不是拿一个假的 `ILlmCallSource` 顶掉它。
        // 于是判据走的是整条派发：`prepareCall` 会真的解析配置、`stream` 会真的过
        // `llm/stream` 瀑布——上游那些判据也是这么铺的（`MockAdapter` 注册进 `ctx.llm`）。
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], model);

        var session = store.Create(id: Sid("driver"));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            new SystemPrompt(ctx, new SystemPromptConfig()));

        return new Stack(ctx, agent, session, model);
    }

    /// <summary>日志里所有用户角色消息的文本（＝被认领进模型的那些话）。</summary>
    private static List<string> UserTexts(Session session) =>
        session.SnapshotEvents()
            .OfType<UserMessageEvent>()
            .Select(entry => entry.Message.Content is [TextBlock { Text: var text }] ? text : "<非文本>")
            .ToList();

    /// <summary>日志里所有回合结束的原因。</summary>
    private static List<TurnEndReason> Endings(Session session) =>
        session.SnapshotEvents()
            .OfType<TurnEndEvent>()
            .Select(e => e.Reason)
            .ToList();

    [Fact]
    public async Task AFollowupOpensOneTurnAndOneStep()
    {
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);

        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();

        Assert.Equal(1, model.Calls);
        Assert.Equal(["go"], UserTexts(stack.Session));
        Assert.Equal([new CompletedTurnEnd()], Endings(stack.Session));
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    [Fact]
    public async Task CancelOnAnIdleAgentIsANoOpAndTheNextPromptStillRuns()
    {
        // 上游 cancel.spec.ts:147 的 "F2 泄漏守卫"：空转的取消**不许**武装标记，
        // 否则下一次合法的提示会被吞掉。
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);

        stack.Agent.Cancel(new UserAgentCancel());
        stack.Agent.Followup(Message("real prompt"));
        await stack.Agent.WhenIdleAsync();

        // ⚠️ 判据落在"驱动器把它送进了模型"这一格，**不是**"日志里有 user/message"——
        // 上游那条 `user/message` 是 `step` 那半边落的（`agent.ts:430/434/439`），
        // 本片只落边界那半边，于是"消息进了模型"才是这一格能判的东西。
        Assert.Equal(["real prompt"], UserTexts(stack.Session));
        Assert.Contains(stack.Session.SnapshotEvents(), e => e is TurnEndEvent);
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task ACancelledTurnRecordsTheAbortedReasonAndCloses()
    {
        // 上游 cancel.spec.ts:135 的那一格：被取消的回合要以 aborted 收口，
        // 而且**关上了**（下一个回合能开 ⇒ 回合括号完整）。
        //
        // ⚠️ 靶子是 `MockAdapter(['hang', textResponse('next turn')])`：**第一趟挂住**，
        // 判据显式等到"请求在飞"才取消。
        //
        // ⚠️ `asPlainError: true`：上游那个 mock 在中止时抛的是**普通** `Error('aborted')`，
        // 不是取消异常——这一位就是这条判据的判别力所在。
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = FakeModel.Scripted(
            FakeModel.Hang(() => entered.TrySetResult(), asPlainError: true),
            FakeModel.Done());
        var stack = await StartAsync(model);

        // ⚠️ 上游那条同时断言 `expect(errors).toEqual([])`：**被中止不是失败**。
        // 上游那个 mock 适配器在中止时抛的是**普通** `Error('aborted')`（不是 AbortError），
        // 而上游 `turn()` 的 catch 问的是"**信号有没有被中止**"——所以它记成 aborted，
        // **不发** `agent/error`。按异常类型分类（只把 `OperationCanceledException` 当中止）
        // 会把这一格记成"错误回合"，还多发一条上游没有的 `agent/error`。
        //
        // 监听器必须在**取消之前**注册，否则它看不见那一次失败。
        var errors = new List<Exception>();
        stack.Ctx.On(AgentEventNames.Error, args =>
        {
            var payload = (AgentErrorPayload)args![0]!;
            if (payload.Agent == stack.Agent)
            {
                errors.Add(payload.Error);
            }

            return null;
        });

        stack.Agent.Followup(Message("cancel this turn"));
        await entered.Task;
        stack.Agent.Cancel(new UserAgentCancel());
        await stack.Agent.WhenIdleAsync();

        Assert.Empty(errors);

        Assert.Equal([new AbortedTurnEnd(new UserAgentCancel())], Endings(stack.Session));

        // 第二个回合证明前一个关上了：回合没关的话，下一个 turn/start 会撞上回合括号不变式。
        stack.Agent.Followup(Message("continue"));
        await stack.Agent.WhenIdleAsync();

        Assert.Equal(
            [new AbortedTurnEnd(new UserAgentCancel()), new CompletedTurnEnd()],
            Endings(stack.Session));
    }

    [Fact]
    public async Task TheFirstTypedCauseWinsForAnActiveTurn()
    {
        // 上游 cancel.spec.ts:1040 "keeps the first typed cause for an active turn"：
        // 同一段活跃期间第二次取消**不**改变日志里那个原因。
        //
        // ⚠️ 上游先给的是 `parent`，再给 `user`，断言日志里是 **parent**——判据抄上游字面量，
        // 不抄"我以为的那一支"。上游那次还断言了运行时原因**是同一个对象**（`toBe`），
        // 那在 .NET 里没有对应物（原因不住在信号上，见 `AgentPhase.AbortCause`）。
        //
        // ⚠️ 靶子是 `MockAdapter(['hang'])`：**请求已发出**，然后挂到被中止。
        // 判据必须显式等到"请求在飞"才取消，否则取消可能落在步还没开始的地方。
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = new FakeModel(FakeModel.Hang(() => entered.TrySetResult()));
        var stack = await StartAsync(model);

        stack.Agent.Followup(Message("active"));
        await entered.Task;

        stack.Agent.Cancel(new ParentAgentCancel());
        stack.Agent.Cancel(new UserAgentCancel());
        await stack.Agent.WhenIdleAsync();

        Assert.Equal([new AbortedTurnEnd(new ParentAgentCancel())], Endings(stack.Session));
    }

    [Fact]
    public async Task CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch()
    {
        // 上游 cancel.spec.ts:243 "cancel() without keepInbox clears a latched wake alongside the inbox"：
        // 不带 keepInbox 的取消把闩住的那次唤醒连同收件箱一起清掉。
        //
        // ⚠️ 靶子是 `MockAdapter(['hang', textResponse('C reply')])`：**第一趟挂住**，
        // 判据显式等到"请求在飞"才取消。挂住的那一趟是"已经认领、已经进模型"的那一趟，
        // 于是取消落在**回合边界之内**——闩住的那次唤醒（'B'）才真的存在过。
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = FakeModel.Scripted(
            FakeModel.Hang(() => entered.TrySetResult()),
            FakeModel.Done());
        var stack = await StartAsync(model);

        stack.Agent.Followup(Message("active"));
        await entered.Task;

        // 带 keepInbox 的取消：收件箱留着。
        stack.Agent.Cancel(new UserAgentCancel(), new CancelOptions { KeepInbox = true });

        // 这一条唤醒落在被中止的活动上 ⇒ 闩住（不立刻跑）。
        stack.Agent.Followup(Message("B"));

        // 不带 keepInbox 的取消：收件箱清掉，闩也清掉。
        stack.Agent.Cancel(new UserAgentCancel());
        await stack.Agent.WhenIdleAsync();

        Assert.Empty(stack.Agent.Inbox.NextTurn);

        // 之后再发一条要正常跑：闩被清掉了，不是"永久停摆"。
        stack.Agent.Followup(Message("C"));
        await stack.Agent.WhenIdleAsync();

        Assert.Equal(["active", "C"], UserTexts(stack.Session));
    }

    [Fact]
    public async Task KeepInboxParksQueuedWorkAfterAnActiveTurnAborts()
    {
        // 上游 cancel.spec.ts:192："keepInbox 的取消把排队的活**停在**那里，
        // 等下一次唤醒"——不是丢掉，也不是现在就跑。
        //
        // ⚠️ 靶子是 `MockAdapter(['hang', textResponse('preserved reply'), textResponse('wake reply')])`：
        // 第一趟挂住，判据显式等到"请求在飞"才取消。
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = FakeModel.Scripted(
            FakeModel.Hang(() => entered.TrySetResult()),
            FakeModel.Done(),
            FakeModel.Done());
        var stack = await StartAsync(model);

        stack.Agent.Followup(Message("active"));
        await entered.Task;
        stack.Agent.Followup(Message("preserved"));
        stack.Agent.Cancel(new UserAgentCancel(), new CancelOptions { KeepInbox = true });
        await stack.Agent.WhenIdleAsync();

        Assert.Equal(["active"], UserTexts(stack.Session));
        Assert.Single(stack.Agent.Inbox.NextTurn);

        stack.Agent.Followup(Message("wake it"));
        await stack.Agent.WhenIdleAsync();

        Assert.Equal(["active", "preserved", "wake it"], UserTexts(stack.Session));
    }

    [Fact]
    public async Task ASynchronousCancelAfterAWakingSendClosesTheTurnWithoutAStep()
    {
        // 上游 cancel.spec.ts:333："唤醒式发送**同步**开了一个回合，所以紧跟着的取消
        // 把它关掉，而它一步都没跑"。
        //
        // ⚠️ 上游那个窗口是从"await systemPrompt.assemble"那里来的：上游 `assemble` 是 `async`，
        // 于是 `preStep` 里 claim 之后**必然**让出一次微任务 ⇒ 同步的 `cancel` 正好落在
        // 「`turn/start` 已落、`step/start` 未落」之间。本仓 `SystemPrompt.Assemble` 是**同步**的
        // （`C246`），前步瀑布于是同步走完，整个回合在 `Followup` 的同步栈里就跑完了 ⇒
        // 紧跟着的 `Cancel` 只看到 idle。
        //
        // 所以这里**自己造出那个窗口**：一个挂住的前步监听器把驱动器停在"回合已开、步未开"，
        // 取消从它让出的那个缺口插进来。判据钉的是"取消落在回合已开、步未开时"这件事，
        // 不是"同步栈恰好跑多快"。
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);
        var reachedPreStep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<PreStepDecision>(TaskCreationOptions.RunContinuationsAsynchronously);

        // 挂住的办法是"返回一个未完成的任务"，**不是**在监听器里同步阻塞：
        // 同步阻塞会把驱动器的线程占住，而驱动器要靠同一批线程推进 ⇒ 死锁（整份挂住、无汇总行）。
        stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            var preStep = (AgentPreStepPayload)args![0]!;
            if (preStep.Agent != stack.Agent)
            {
                return null;
            }

            reachedPreStep.SetResult();
            return gate.Task;
        });

        stack.Agent.Followup(Message("wake"));
        await reachedPreStep.Task;

        stack.Agent.Cancel(new UserAgentCancel());
        // ⚠️ 门开时给**真消息**：给空批次的话，"空消息占住回合边界"那条分支也会收口，
        // 判据就绿得可疑（它分不清"被取消中止"与"被空批次收口"）。
        gate.SetResult(new EnterPreStep([Message("wake")]));
        await stack.Agent.WhenIdleAsync();

        Assert.Equal(0, model.Calls);
        Assert.Equal([new AbortedTurnEnd(new UserAgentCancel())], Endings(stack.Session));
    }

    [Fact]
    public async Task MaintenanceRunsFromTheIdlePhaseAndLeavesTheStatusIdle()
    {
        // 上游 `runMaintenance`：认领相位之后**同步**开始；对外状态仍然是 idle。
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);
        var statuses = new List<AgentStatus>();
        stack.Ctx.On(AgentEventNames.Status, args =>
        {
            var status = (AgentStatusPayload)args![0]!;
            if (status.Agent == stack.Agent)
            {
                statuses.Add(status.Status);
            }

            return null;
        });

        var result = await stack.Agent.RunMaintenanceAsync(_ => Task.FromResult(42));

        Assert.Equal(42, result);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
        // 进维护**不发** agent/status：对外可见的状态（idle／running）没变。
        Assert.Empty(statuses);
    }

    [Fact]
    public async Task MaintenanceRefusesToStartWhileAnotherMaintenanceOwnsTheAgent()
    {
        // 上游 loop.spec.ts:385 "rejects a second maintenance task while one is active"：
        // 维护任务占着代理时再来一个维护 ⇒ 抛 "already has active work"。
        //
        // ⚠️ **上游是同步抛。** 上游那个守卫写在 `async` IIFE **外面**（`agent.ts:184`），
        // 于是调用方在同一个栈上就拿到那个异常；本仓 `RunMaintenanceAsync` 是 `async` 方法，
        // 异常只能从返回的任务里出来 ⇒ 调用方看到的是"任务失败"而不是"调用失败"。
        // 这条差异在 `C341` 里登记。
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var active = stack.Agent.RunMaintenanceAsync(async _ =>
        {
            started.SetResult();
            await release.Task;
            return 1;
        });
        await started.Task;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => stack.Agent.RunMaintenanceAsync(_ => Task.FromResult(2)));

        Assert.Contains("already has active work", error.Message, StringComparison.Ordinal);

        release.SetResult();
        Assert.Equal(1, await active);
    }

    [Fact]
    public async Task MaintenanceRefusesToStartWhileADriverTurnIsActive()
    {
        // ⚠️ **上游盲区自己补**：上游 `agent.ts:184` 那个守卫写的是 `phase.kind !== 'idle'`，
        // 所以它同样挡住"驱动回合正活跃时开维护"——但上游 `cancel.spec.ts`／`loop.spec.ts`
        // **没有**为这一支写过判据（那两条判据的靶子都是"维护中再开维护"）。
        //
        // 本仓补这一格的理由：守卫是同一个守卫，而两支的差别只在"当前相位是维护还是运行"。
        // 只判维护那一支的话，把守卫改成 `phase.kind === 'maintenance'` 依然全绿。
        //
        // 假适配器必须**挂住**（上游那条用的是 `MockAdapter(['hang'])`）：一个立刻收尾的
        // 适配器会让回合在 `Followup` 的同步栈里就跑完，
        // 于是开维护时看到的已经是 idle ⇒ 守卫没被触发，判据红得毫无关系。
        var model = new FakeModel(FakeModel.Hang());
        var stack = await StartAsync(model);

        stack.Agent.Followup(Message("active"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => stack.Agent.RunMaintenanceAsync(_ => Task.FromResult(1)));

        Assert.Contains("already has active work", error.Message, StringComparison.Ordinal);

        stack.Agent.Cancel(new UserAgentCancel());
        await stack.Agent.WhenIdleAsync();
    }

    [Fact]
    public async Task AMaintenanceWakeIsLatchedAndReplayedAtConvergence()
    {
        // 上游 wakeDriver 的闩：维护期间进来的唤醒**闩住**，等维护收敛时重放。
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);
        var maintenanceEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var maintenance = stack.Agent.RunMaintenanceAsync(async _ =>
        {
            maintenanceEntered.SetResult();
            await release.Task;
            return 0;
        });
        await maintenanceEntered.Task;

        stack.Agent.Followup(Message("latched"));
        Assert.Empty(UserTexts(stack.Session));

        release.SetResult();
        await maintenance;
        await stack.Agent.WhenIdleAsync();

        Assert.Equal(["latched"], UserTexts(stack.Session));
    }

    [Fact]
    public async Task AnInjectedMessageDoesNotWakeTheDriver()
    {
        // 上游 `inject`：**不**唤醒驱动器——它只排进下一步的队列。
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);

        stack.Agent.Inject(Message("injected"));
        await Task.Delay(50);

        Assert.Equal(0, model.Calls);

        // 真正的唤醒把它带出来。
        stack.Agent.Followup(Message("wake"));
        await stack.Agent.WhenIdleAsync();

        Assert.Contains("injected", UserTexts(stack.Session));
    }

    [Fact]
    public async Task APreStepListenerCanRejectTheStepAndTheTurnEndsBlocked()
    {
        // 上游 `turn`：前步被拒 ⇒ 回合以 blocked 收口，**不**跑模型。
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);
        stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            var preStep = (AgentPreStepPayload)args![0]!;
            return preStep.Agent == stack.Agent ? PreStepDecision.Reject : null;
        });

        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();

        Assert.Equal(0, model.Calls);
        Assert.Equal([new BlockedTurnEnd()], Endings(stack.Session));
    }

    [Fact]
    public async Task APreStepListenerCanRewriteTheMessages()
    {
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);
        stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            var preStep = (AgentPreStepPayload)args![0]!;
            return preStep.Agent == stack.Agent
                ? new EnterPreStep([Message("rewritten")])
                : null;
        });

        stack.Agent.Followup(Message("original"));
        await stack.Agent.WhenIdleAsync();

        Assert.Equal(["rewritten"], UserTexts(stack.Session));
    }

    [Fact]
    public async Task TheDriverReportsTheStatusTransitionOnlyWhenItChanges()
    {
        // 上游 `setPhase`：只有对外可见的状态真的变了才发 agent/status。
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);
        var statuses = new List<AgentStatus>();
        stack.Ctx.On(AgentEventNames.Status, args =>
        {
            var status = (AgentStatusPayload)args![0]!;
            if (status.Agent == stack.Agent)
            {
                statuses.Add(status.Status);
            }

            return null;
        });

        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();

        // 一趟完整的回合：进 running、退回 idle——**两次**。
        Assert.Equal([AgentStatus.Running, AgentStatus.Idle], statuses);
    }

    [Fact]
    public async Task AWakeAfterAnAbortStartsTheNextTurnInsteadOfJoiningTheAbortedOne()
    {
        // 上游 `send` 的分类："唤醒输入不能加入一个已经被中止的活动，所以它开下一回合"。
        //
        // ⚠️ 分类必须在**插入之前**算出来（上游源码的注释就写着这句）：一个重入的取消
        // （投影观察者里发生的）会让信号中止，那时再分类就把这条消息说成"进这一回合"了。
        //
        // ⚠️ 用 **steer**（`next-step`）而不是 followup（`next-turn`）：followup 的目标
        // 本来就是"下一回合"，重新分类对它**没有差别** ⇒ 判据必须用一条目标会被改写的入口。
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = FakeModel.Scripted(
            FakeModel.Hang(() => entered.TrySetResult()),
            FakeModel.Done());
        var stack = await StartAsync(model);

        // 先让回合活跃起来（它正挂在模型那一步上）。
        stack.Agent.Followup(Message("active"));
        await entered.Task;

        // 这一条唤醒落在**被中止**的活动上 ⇒ 它必须被归到"下一回合"，
        // 而不是塞进那个正在收尾的回合（塞进去的话它会被一起中止掉）。
        stack.Agent.Cancel(new UserAgentCancel());
        stack.Agent.Steer(Message("after abort"));
        await stack.Agent.WhenIdleAsync();

        Assert.Equal(["active", "after abort"], UserTexts(stack.Session));
    }

    [Fact]
    public async Task ACancelDropsTheLatchedWakeSoItIsNotReplayed()
    {
        // 上游 `cancel`："不带 keepInbox 的取消把闩住的那次唤醒连同收件箱一起清掉"。
        // 这一格判的是**闩**被清掉了（不是收件箱空了）。
        //
        // ⚠️ 闩清没清**在收件箱空的时候是看不见的**：取消自己会把队列清空，于是
        // 收敛时那句 `inbox.hasPending` 为假 ⇒ 闩在不在都一样。所以这里在取消**之后**
        // 补一条**不唤醒**的输入（`inject`），让队列非空——闩清没清这才可观测。
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);
        var maintenanceEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // 维护中进来的唤醒会**闩住**（等维护收敛时重放）。
        var maintenance = stack.Agent.RunMaintenanceAsync(async _ =>
        {
            maintenanceEntered.SetResult();
            await release.Task;
            return 0;
        });
        await maintenanceEntered.Task;
        stack.Agent.Followup(Message("latched"));

        // 不带 keepInbox 的取消：收件箱清掉，闩也清掉。
        stack.Agent.Cancel(new UserAgentCancel());

        // 补一条**不唤醒**的输入：队列非空，但它不会自己驱动驱动器。
        stack.Agent.Inject(Message("parked"));
        Assert.Single(stack.Agent.Inbox.NextStep);

        release.SetResult();
        await maintenance;
        await stack.Agent.WhenIdleAsync();

        // 闩被清掉了 ⇒ 那次唤醒没有被重放（只有那条停着的输入还在队列里）。
        Assert.Empty(UserTexts(stack.Session));
        Assert.Single(stack.Agent.Inbox.NextStep);
    }

    [Fact]
    public async Task ADisposalNeverLatchesAWake()
    {
        // 上游 cancel.spec.ts:311 "does not latch a wake landing after disposal begins"：
        // 拆卸不该等一个模型回合——所以**拆卸从不闩**。
        //
        // 这一格与"维护中闩住"是同一处规则的两支：闩的规则写的是
        // 「原因不是 disposed」**且**「在维护中或中止之后」。
        //
        // ⚠️ 上游那条用的是 `hang-slow`：**中止要过 50ms 才被察觉** ⇒ 驱动器在
        // "中止到空闲"那个窗口里**还活着** ⇒ 那条晚到的唤醒真的撞上了那个窗口。
        // 本仓用维护任务把那个窗口撑开（维护里进来的唤醒会闩住，见上面那条）。
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);
        var maintenanceEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var maintenance = stack.Agent.RunMaintenanceAsync(async _ =>
        {
            maintenanceEntered.SetResult();
            await release.Task;
            return 0;
        });
        await maintenanceEntered.Task;

        // 拆卸式的取消：**不**闩。
        stack.Agent.Cancel(new DisposedAgentCancel());
        stack.Agent.Followup(Message("late wake"));

        release.SetResult();
        await maintenance;
        await stack.Agent.WhenIdleAsync();

        // 没有重放：拆卸不等任何模型回合。
        Assert.Empty(UserTexts(stack.Session));
    }

    [Fact]
    public async Task ALatchedWakeAfterAnAbortIsReplayedAtConvergence()
    {
        // 上游 `wakeDriver` 的闩：被中止的驱动器送不出这次唤醒 ⇒ **闩住**它，
        // 等驱动器收敛时重放。
        //
        // ⚠️ 这是"维护中闩住"的兄弟那一支：两支共用同一处规则，但一个的收敛发生在
        // 维护任务里，另一个发生在驱动回合的收尾里。只判维护那一支的话，
        // 把驱动收尾那处重放删掉依然全绿。
        var reachedModel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<TurnEndReason?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hangingRunner = new FakeModel(_ => GatedResponseAsync());
        var stack = await StartAsync(hangingRunner);

        // 闸门开在**适配器里**：先喊"请求到了"，再等测试放行——放行时抛一条取消异常，
        // 适配器边界把它折成 <c>aborted</c> 终态（那时信号已经被取消了）。
        async IAsyncEnumerable<StreamChunk> GatedResponseAsync()
        {
            reachedModel.SetResult();
            await gate.Task;
            yield break;
        }

        stack.Agent.Followup(Message("active"));
        await reachedModel.Task;

        // 中止这个活跃回合 ⇒ 驱动器进入"被中止"的状态。
        stack.Agent.Cancel(new UserAgentCancel());

        // 这一条唤醒落在被中止的活动上 ⇒ 闩住（不立刻跑）。
        // ⚠️ 这里**不需要**任何让出：闩在 `Followup` 的同步段里就设好了
        // （`Send` 的分类 → `WakeDriver` 的闩住处），驱动器此时还挂在闸门上。
        stack.Agent.Followup(Message("latched"));

        // 闸门开：被中止的那一步以取消收口 ⇒ 驱动器收敛 ⇒ 闩住的那次唤醒被重放。
        gate.SetException(new OperationCanceledException());
        await stack.Agent.WhenIdleAsync();

        // "active" 是那个被中止的步（它已经进了模型）；"latched" 是**重放**出来的那一次。
        Assert.Equal(["active", "latched"], UserTexts(stack.Session));
    }

    [Fact]
    public async Task WhenIdleWaitsForTheActivityThatReplacedTheOneItStartedWaitingOn()
    {
        // 上游 `whenIdle` 的双读：`do { await (activity = activityDone) } while (activity != activityDone)`。
        // 它等的是"**新**活动"——一个驱动器在等待期间可能又起了另一个（闩住的重放）。
        //
        // ⚠️ 写成"await activityDone 一次"会漏掉"等待期间被替换掉的那一个"。
        //
        // ⚠️ **两次普通的唤醒不构成"替换"。** 一个活着的驱动器自己认领队列里的活，
        // 它不会换掉 `activityDone`；真正会换掉它的是**维护收敛时的那个重放**
        // （上游 `runMaintenance` 的 finally 里那句 `wakeDriver()`）。
        // 所以这一格用维护闩住的那次唤醒当"替换者"。
        var model = new FakeModel(_ => SlowResponseAsync());
        var stack = await StartAsync(model);
        var maintenanceEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        static async IAsyncEnumerable<StreamChunk> SlowResponseAsync()
        {
            await Task.Delay(40);
            yield return new TextDeltaChunk(0, "ok");
            yield return new FinishChunk(StopFinish.Instance);
        }

        var maintenance = stack.Agent.RunMaintenanceAsync(async _ =>
        {
            maintenanceEntered.SetResult();
            await release.Task;
            return 0;
        });
        await maintenanceEntered.Task;

        // 维护中进来的唤醒会闩住；维护收敛时它被重放 ⇒ **换掉**了 `activityDone`。
        stack.Agent.Followup(Message("latched"));

        // `whenIdle` 等的是维护这一段活动。
        var idle = stack.Agent.WhenIdleAsync();
        await Task.Delay(10);

        // 维护收敛 ⇒ 重放起了一个**新**活动。
        release.SetResult();

        // ⚠️ **不能先 `await maintenance`**：那样两个版本都会等到重放跑完，单读也"看起来对"。
        await idle;

        // ⚠️ 断言落在"**那一回合收尾了**"，不是"模型被调用了"。
        // 模型调用发生在 `RunStepAsync` 的**第一个 await 之前**（它先记下收到什么），
        // 于是"被调用了"在重放刚起、还没跑完时就已经成立 ⇒ 单读版本也看得见。
        // "回合收尾"（`turn/end`）才落在那一步**之后**。
        Assert.Equal([new CompletedTurnEnd()], Endings(stack.Session));
        _ = maintenance;
    }

    [Fact]
    public async Task AnEmptyFirstBatchOwnsTheTurnBoundaryWithoutSpendingAModelCall()
    {
        // 上游 `turn`：一条被移除的唤醒消息、或一个被改写成空的"进入"决定，
        // **仍然占住**最初的回合边界——只是它不花一次模型调用。
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);

        stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            var preStep = (AgentPreStepPayload)args![0]!;
            return preStep.Agent == stack.Agent ? new EnterPreStep([]) : null;
        });

        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();

        // 占住了边界（回合开过并收口），但**没有**花模型调用。
        Assert.Equal(0, model.Calls);
        Assert.Equal([new CompletedTurnEnd()], Endings(stack.Session));
    }

    /// <summary>§381 真入口：整条循环发出来的 claimed 通知，主体就是驱动这个 inbox 的那个代理。</summary>
    /// <remarks>
    /// <b>单元判据 ≠ 入口判据。</b> <c>AgentInboxPayloadTests</c> 用夹具手搭分发器，
    /// 它只能证明"主体来自分发器"；这里走 <c>Followup → Claim → 派发</c> 真入口，
    /// 钉的是 <c>ReactLoopAgent</c> 装配时把 <c>this</c> 递给了 <c>AgentEventDispatch</c>。
    /// <c>Assert.NotEmpty</c> 是成功路径正对照 —— "整条循环没跑"不许也绿。
    /// </remarks>
    [Fact]
    public async Task TheClaimAnnouncementNamesTheAgentThatOwnsTheInbox()
    {
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);
        var seen = new List<AgentInboxClaimedPayload>();
        _ = stack.Ctx.On(AgentInboxEvents.Claimed, args =>
        {
            seen.Add(Assert.IsType<AgentInboxClaimedPayload>(args![0]!));
            return null;
        });

        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();

        Assert.NotEmpty(seen);
        Assert.All(seen, payload => Assert.Same(stack.Agent, payload.Agent));
    }

    /// <summary>§382 真入口：整条循环发出的 claimed 通知只到这个代理自己的作用域。</summary>
    /// <remarks>
    /// <b>单元判据 ≠ 入口判据。</b> `AgentInboxScopeTests` 手搭分发器，只能证明 carrier
    /// 过滤器本身生效；这里走 `Followup → Claim → 派发` 真入口，钉的是
    /// `ReactLoopAgent` 装配时递进去的 `this` 同时成了载荷主体与路由键。
    /// 两个打标作用域各发一个不同名字的 probe，证明「另一个作用域没收到」不是
    /// 「那个作用域压根没注册上」。
    /// </remarks>
    [Fact]
    public async Task TheClaimAnnouncementIsFilteredToTheAgentsOwnScope()
    {
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);
        var ownScope = Scope.Mint(stack.Ctx, stack.Agent);
        var other = new TestAgent("scope-outsider", stack.Ctx);
        var otherScope = Scope.Mint(stack.Ctx, other);

        var own = new List<AgentInboxClaimedPayload>();
        var outsiders = new List<AgentInboxClaimedPayload>();
        var ownProbes = 0;
        var otherProbes = 0;
        _ = ownScope.Ctx.On(AgentInboxEvents.Claimed, args =>
        {
            own.Add(Assert.IsType<AgentInboxClaimedPayload>(args![0]!));
            return null;
        });
        _ = otherScope.Ctx.On(AgentInboxEvents.Claimed, args =>
        {
            outsiders.Add(Assert.IsType<AgentInboxClaimedPayload>(args![0]!));
            return null;
        });
        _ = ownScope.Ctx.On(
            "dsh-inbox-scope.probe.real-own", _ => { ownProbes++; return null; });
        _ = otherScope.Ctx.On(
            "dsh-inbox-scope.probe.real-other", _ => { otherProbes++; return null; });

        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();

        ownScope.Ctx.Emit("dsh-inbox-scope.probe.real-own");
        otherScope.Ctx.Emit("dsh-inbox-scope.probe.real-other");
        Assert.Equal(1, ownProbes);
        Assert.Equal(1, otherProbes);
        Assert.NotEmpty(own);
        Assert.Empty(outsiders);
        Assert.All(own, payload => Assert.Same(stack.Agent, payload.Agent));
    }

    [Fact]
    public async Task AReentrantCancelAtClaimTimeStopsTheStepBeforeItStarts()
    {
        // 上游 `preStep`：claim 之后、前步瀑布之前还有一次 `signal.throwIfAborted()`。
        // claim 会发 `agent/inbox/claimed` 通知，而那个通知的监听器可以**重入**地取消。
        //
        // ⚠️ 这一格判的是"**前步瀑布根本没被分发**"，不是"没有 step/start"：
        // 后者被 `step/start` 前那第三次检查兜着（上游 `turn()` 里也有一次），
        // 所以"没有 step/start"分不清是哪一次检查兜住的。而"瀑布没被分发"只有
        // claim 之后那一次能保证——瀑布一旦分发，它就已经跑起来了。
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);
        var waterfalls = 0;

        stack.Ctx.On(AgentInboxEvents.Claimed, args =>
        {
            var message = Assert.IsType<AgentInboxClaimedPayload>(args![0]!).Message;
            if (message.Content is [TextBlock { Text: "go" }])
            {
                stack.Agent.Cancel(new UserAgentCancel());
            }

            return null;
        });

        stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            var preStep = (AgentPreStepPayload)args![0]!;
            if (preStep.Agent == stack.Agent)
            {
                waterfalls++;
            }

            return null;
        });

        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();

        // 取消赢了 ⇒ 瀑布**没有被分发**（它连提议这一步的机会都没有）。
        Assert.Equal(0, waterfalls);
        Assert.Equal(0, model.Calls);
        Assert.DoesNotContain(
            stack.Session.SnapshotEvents(),
            e => e is StepStartEvent);
    }

    [Fact]
    public async Task ACancelDuringThePreStepWaterfallBeatsTheRejection()
    {
        // 上游 `preStep` **末尾**还有一次 `signal.throwIfAborted()`，而它落在
        // `decision.kind === 'reject'` **之前**：于是"中止"赢过"被策略拦住"。
        //
        // ⚠️ 这与"claim 之后那一次"是两处不同的检查（上游 `preStep` 一共查三次：
        // assemble 之后、瀑布之前、瀑布之后）。少了末尾那一次，回合会以 blocked
        // 收口，而**中止**的那一格被吞掉——监听器看日志只会看到"被拦住了"，
        // 看不到"它同时被取消了"。
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);

        stack.Ctx.On(AgentEventNames.PreStep, args =>
        {
            var preStep = (AgentPreStepPayload)args![0]!;
            if (preStep.Agent != stack.Agent)
            {
                return null;
            }

            // 一边否决，一边取消：哪一个赢？
            stack.Agent.Cancel(new UserAgentCancel());
            return PreStepDecision.Reject;
        });

        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();

        // 中止赢 ⇒ 回合以 aborted 收口（不是 blocked）。
        Assert.Equal([new AbortedTurnEnd(new UserAgentCancel())], Endings(stack.Session));
    }

    [Fact]
    public async Task ARunningStatusListenerCanCancelBeforeTheTurnOpens()
    {
        // 上游 cancel.spec.ts:888 "cancel from a synchronous agent/status(running)
        // listener drops the turn (window 2)"：
        // `agent/status` 是**同步**通知，于是取消能落在"回合预留已发出、回合还没开"那个窗口里，
        // 而它必须把那次预留的工作**丢掉**——回合压根不开。
        //
        // ⚠️ 这一格判的是"**没有 turn/start**"，不是"没有模型调用"：
        // 上游那条断言的是 `turn/start` 不存在。
        var model = new FakeModel(FakeModel.Done());
        var stack = await StartAsync(model);

        stack.Ctx.On(AgentEventNames.Status, args =>
        {
            var status = (AgentStatusPayload)args![0]!;
            if (status.Agent == stack.Agent && status.Status == AgentStatus.Running)
            {
                stack.Agent.Cancel(new UserAgentCancel());
            }

            return null;
        });

        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();

        // 回合压根没开（上游那条 `expect(... 'turn/start').toBe(false)`）。
        Assert.DoesNotContain(
            stack.Session.SnapshotEvents(),
            e => e is TurnStartEvent);
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public async Task ACancelMidStepDropsEveryQueuedTailItem()
    {
        // 上游 cancel.spec.ts:473 "cancel() mid-step aborts the active turn and drops
        // every queued tail item"：
        // 取消落在**步中** ⇒ 活跃的回合以 aborted 收口，排在后面的输入**全被丢掉**，
        // 而且**只**开过一个回合。
        //
        // ⚠️ 靶子是 `MockAdapter(['hang'])`：**请求已发出**，然后挂到被中止。
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = FakeModel.Scripted(FakeModel.Hang(() => entered.TrySetResult()));
        var stack = await StartAsync(model);

        stack.Agent.Followup(Message("go"));
        await entered.Task;

        // 排在后面的输入（等下一回合消费的）。
        stack.Agent.Followup(Message("queued tail"));
        stack.Agent.Cancel(new UserAgentCancel());
        await stack.Agent.WhenIdleAsync();

        Assert.Equal([new AbortedTurnEnd(new UserAgentCancel())], Endings(stack.Session));
        Assert.Equal(["go"], UserTexts(stack.Session));
        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());

        // ⚠️ **上游盲区自己补**：上游那条判据只判"尾巴**没跑**"，而"没跑"这个观察面
        // **看不出**队列清没清（尾巴在队列里、但驱动器已经停了 ⇒ 一样没跑）。
        // 上游 `cancel()` 确实清队列（`this.inbox.clear()`），但上游那条判据没断言它，
        // 于是"不清队列"那个变异打不红上游那条。
        // 本仓补这一格：队列**真的空了**。
        Assert.Empty(stack.Agent.Inbox.NextTurn);
    }
}
