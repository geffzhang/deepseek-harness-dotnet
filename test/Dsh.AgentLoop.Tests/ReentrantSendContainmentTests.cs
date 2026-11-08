namespace Dsh.AgentLoop.Tests;

using System.Runtime.CompilerServices;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

/// <summary>
/// 在 <c>agent/inbox/spliced</c> 的提交后观察者里重入 <c>send</c> 被收容
/// （上游 <c>packages/core/agent-loop/tests/loop.spec.ts</c> 的
/// <c>describe('agent loop')</c> <c>:1759</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：第十九次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// §280 按 §198 推翻了 §259 的「A 组四条全靠 JS 微任务时序、结构性挡住」，
/// 取 <c>:1784</c>／<c>:1806</c>／<c>:1832</c> 三条，却把同批的
/// <c>:1759</c> 写成「方向相反且格子与 §264／§247 的既有重入判据过近，
/// 本片不取」，此后余账一直照抄「与 §264／§247 的重入判据过近，按 §198
/// 判为既有覆盖」。逐格一撞，这句旧判有两处说反：
/// </para>
/// <para>
/// ① <b>§280 自己知道守卫、却把它当夹具障碍绕开了。</b>
/// <c>AdjacentSendTurnOwnershipTests</c> 的类头注与 T2 注释逐字写着
/// 「观察者在 <c>Appending = true</c> 期间，直接 <c>Followup</c> 会被
/// <c>Session.Commit</c> 的重入守卫吞掉（上游用 <c>queueMicrotask</c> 同理）」
/// ⇒ T2 特意把第二条 send 挪到观察窗口<b>之外</b>，于是判的是
/// 「<b>两个回合</b>」。而 <c>:1759</c> 要判的恰恰是<b>直接在观察者里 send</b>
/// 的相反后果：「<b>一个回合</b>、重入消息零落盘」。同一条守卫，
/// 一边被当成要避开的坑，一边正是要钉的规则。
/// ② <b>「既有重入判据」是 Session 层，不是 agent 层。</b>
/// <c>SessionStoreTests.Append_ContainsAReentrantObserverAppendWithoutReorderingLaterObservers</c>
/// （§247）在观察者里直接 <c>session.Append(new RequestContextEvent(...))</c>，
/// 判 <c>SnapshotEvents()</c>／第二个观察者／<c>WarningSink</c> 的守卫文案；
/// 它<b>不经过</b>
/// <c>ReactLoopAgent.Followup</c> → <c>Send</c> → <c>Inbox.Splice</c> →
/// <c>Session.Append</c> 这条 agent 链，也不判
/// <c>turn/start</c> 计数／<c>user/message</c> 内容／请求趟数／状态收敛。
/// <c>CommittedEventObservationTests</c>（§264）判的是 splice 落盘位置与来源，
/// 从不重入 send。⇒ 「Session 层守卫抛错判过」≠「agent 层重入 send 被收容判过」。
/// </para>
/// <para>
/// <b>⚠️ 形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>ctx.on('session/event', (session, event) =&gt; ...)</c> ⇒
/// <c>Context.On(SessionStore.EventEvent, args)</c> 读
/// <c>args[1] is AgentInboxSplicedEvent</c>（§265 同款）；
/// <c>send(agent, 'queued listener message')</c> ⇒
/// <c>Agent.Followup(Message(...))</c>；
/// <c>waitForIdle</c> ⇒ <c>WhenIdleAsync()</c> ＋ <c>WaitBoundedAsync</c> 有界等待；
/// <c>turns</c> ⇒ <c>TurnStartEvent</c> 计数、<c>messages</c> ⇒
/// <c>UserMessageEvent</c> 的内容块逐字。
/// 上游 <c>nested</c> 布尔只是防递归的夹具，本仓改成 <c>Interlocked</c>
/// 计数器并<b>把「观察者确实被调用过、重入确实发生过」写成正对照</b>
/// （§198「否定断言必配成功路径正对照」）。
/// 均为夹具写法等价物／等价后果，<c>diff_register.py check</c> 不新增号。
/// </para>
/// <para>
/// <b>⚠️ 补格（上游没断过的那半）：</b> 上游只有
/// <c>expect(turns).toHaveLength(1)</c> 与
/// <c>expect(messages).toEqual([[{type:'text',text:'outer message'}]])</c> 两格。
/// 本片补：守卫真的拦下重入（重入次数计数正对照）、
/// <c>agent/inbox/spliced</c> 恰好两条且逐格（插入 <c>outer</c> ＋
/// 认领删除一条；首跑写成一条是错的、按实测改）、
/// <c>turn/end</c> 一条且 <c>CompletedTurnEnd</c>、请求恰好一趟、
/// 助手消息逐字 <c>first</c>、状态 Idle；
/// 并配<b>窗口外 send 的正对照</b>——同一个驱动器在观察窗口之外再发一条，
/// 真的会开第二个回合、发第二趟请求，否则「守卫把整条循环废掉」也全绿
/// （§297 同款）。
/// </para>
/// </remarks>
public sealed class ReentrantSendContainmentTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的驱动器与它那一套服务。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Adapter">脚本化适配器。</param>
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter);

    /// <summary>装一整套驱动服务（与 §280／§301 同形）。</summary>
    /// <returns>装好的一套。</returns>
    private static async Task<DriverStack> StartAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        _ = projections.Register(InboxProjectionUnit.Instance);
        _ = projections.Register(TurnBoundaryProjectionUnit.Instance);

        var adapter = new ScriptedAdapter([TextScript("first"), TextScript("second")]);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var session = store.Create(ctx, Sid("a1"));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            new SystemPrompt(ctx, new SystemPromptConfig()));
        return new DriverStack(ctx, agent, session, adapter);
    }

    /// <summary>上游 <c>textResponse(text)</c> 的等价物。</summary>
    /// <param name="text">这一趟说的话。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> TextScript(string text) =>
        _ => ScriptedAdapter.Yield(
            new BlockStartChunk(0, "text"),
            new TextDeltaChunk(0, text),
            new BlockEndChunk(0, new TextBlock(text)),
            new FinishChunk(StopFinish.Instance));

    /// <summary>从一条消息里读出唯一的文本块内容。</summary>
    /// <param name="message">消息。</param>
    /// <returns>文本。</returns>
    private static string Text(UserMessage message) =>
        Assert.IsType<TextBlock>(Assert.Single(message.Content)).Text;

    /// <summary>会话日志里用户来源的消息文本。</summary>
    /// <param name="session">会话。</param>
    /// <returns>按落盘顺序的文本。</returns>
    private static List<string> UserTexts(Session session) =>
        [.. session.SnapshotEvents().OfType<UserMessageEvent>()
            .Where(entry => entry.Message.Source.Kind == "user")
            .Select(entry => Assert.IsType<TextBlock>(Assert.Single(entry.Message.Content)).Text)];

    /// <summary>有界等待：<c>Task.WhenAny</c> 判赢家，不许无限挂住。</summary>
    /// <param name="pending">要等的任务。</param>
    /// <param name="label">出问题时点名用。</param>
    private static async Task WaitBoundedAsync(Task pending, string label)
    {
        var winner = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.True(ReferenceEquals(winner, pending), $"{label} 没有在有界时间内完成");
        await pending;
    }

    /// <summary>装一条重入观察者，并记下它到底被调用／重入了几次。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="seen">观察到 splice 的次数。</param>
    /// <param name="reentrant">重入 send 的次数。</param>
    private static void InstallReentrantObserver(
        DriverStack stack,
        StrongBox<int> seen,
        StrongBox<int> reentrant)
    {
        _ = stack.Ctx.On(SessionStore.EventEvent, args =>
        {
            if (args.Length > 1
                && args[1] is AgentInboxSplicedEvent splice
                && splice.Inserted.Count > 0
                && Interlocked.Increment(ref seen.Value) == 1)
            {
                Interlocked.Increment(ref reentrant.Value);
                // 上游 `send(agent, 'queued listener message')`：直接在观察窗口里重入。
                stack.Agent.Followup(Message("queued listener message"));
            }

            return null;
        });
    }

    /// <summary>
    /// 上游第一格：重入 send 之后只开一个平衡回合，终局 completed、请求恰好一趟。
    /// </summary>
    [Fact]
    public async Task AReentrantSendDuringInboxPublicationKeepsOneBalancedTurn()
    {
        var stack = await StartAsync();
        var seen = new StrongBox<int>(0);
        var reentrant = new StrongBox<int>(0);
        InstallReentrantObserver(stack, seen, reentrant);

        stack.Agent.Followup(Message("outer message"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "reentrant-idle");

        // 正对照：观察者真的在 splice 上被调用过、重入真的发生过。
        Assert.Equal(1, reentrant.Value);

        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());
        Assert.IsType<CompletedTurnEnd>(
            Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason);
        Assert.Single(stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游第二格：重入的消息既不落盘、也不造第二条 splice。
    /// </summary>
    [Fact]
    public async Task AReentrantSendLeavesNoDurableMessageOrSecondSplice()
    {
        var stack = await StartAsync();
        var seen = new StrongBox<int>(0);
        var reentrant = new StrongBox<int>(0);
        InstallReentrantObserver(stack, seen, reentrant);

        stack.Agent.Followup(Message("outer message"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "reentrant-idle");

        Assert.Equal(1, reentrant.Value);
        Assert.Equal(["outer message"], UserTexts(stack.Session));

        // ⚠️ 首跑实测两条（不是一条）：outer 的插入 splice ＋ 认领时的删除 splice。
        // 逐格钉住才看得出「重入那条既没插入、也没被认领」，写成 Assert.Single 会红。
        var splices = stack.Session.SnapshotEvents().OfType<AgentInboxSplicedEvent>().ToList();
        Assert.Equal(2, splices.Count);
        Assert.Equal(["outer message"], [.. splices[0].Inserted.Select(Text)]);
        Assert.Empty(splices[1].Inserted);
        Assert.Equal(1, splices[1].RemovedCount ?? 0);

        Assert.Equal(
            [new TextBlock("first")],
            Assert.IsType<AssistantMessage>(
                Assert.Single(stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>()).Message)
                .Content);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游没断过的那一半（正对照）：同一个驱动器在观察窗口<b>之外</b>再发一条，
    /// 真的会开第二个回合与第二趟请求 —— 守卫不是把整条循环废掉。
    /// </summary>
    [Fact]
    public async Task ASendOutsideThePublicationWindowStillOpensTheFollowingTurn()
    {
        var stack = await StartAsync();
        var seen = new StrongBox<int>(0);
        var reentrant = new StrongBox<int>(0);
        InstallReentrantObserver(stack, seen, reentrant);

        stack.Agent.Followup(Message("outer message"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "reentrant-idle");

        // 上游 `:1759` 的相反方向（§280 T2）：窗口之外发，落在下一个回合。
        stack.Agent.Followup(Message("later message"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "outer-send-idle");

        Assert.Equal(1, reentrant.Value);
        Assert.Equal(2, stack.Session.SnapshotEvents().OfType<TurnStartEvent>().Count());
        Assert.Equal(2, stack.Session.SnapshotEvents().OfType<TurnEndEvent>().Count());
        Assert.Equal(2, stack.Adapter.Requests.Count);
        Assert.Equal(["outer message", "later message"], UserTexts(stack.Session));
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>上游 <c>MockAdapter</c> 的脚本化等价物。</summary>
    /// <param name="script">逐次消费的模型脚本。</param>
    private sealed class ScriptedAdapter(
        IReadOnlyList<Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>> script) : LlmAdapter
    {
        private int _calls;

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

            var step = script[Math.Min(index, script.Count - 1)];
            await foreach (var chunk in step(options).ConfigureAwait(false))
            {
                yield return chunk;
            }
        }

        /// <summary>把一批 chunk 交出去，不引入任何额外的调度点。</summary>
        /// <param name="chunks">这批 chunk。</param>
        /// <returns>异步流。</returns>
        internal static async IAsyncEnumerable<StreamChunk> Yield(params StreamChunk[] chunks)
        {
            foreach (var chunk in chunks)
            {
                yield return chunk;
            }

            await Task.CompletedTask;
        }
    }
}
