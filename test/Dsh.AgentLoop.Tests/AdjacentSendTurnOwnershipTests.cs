namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 模型请求已经开跑之后发出的相邻 send 归哪个回合
/// （上游 <c>packages/core/agent-loop/tests/loop.spec.ts</c> 的
/// <c>describe('agent loop')</c> <c>:1784</c>／<c>:1806</c>／<c>:1832</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 证伪 §259 的「微任务时序结构性挡住」。</b> §259 起把
/// `loop.spec.ts` 余 4 条 A 组（`:1759`／`:1784`／`:1806`／`:1832`）写成
/// 「靠 `await Promise.resolve()`／`queueMicrotask` 卡微任务时序，.NET 上照抄
/// 只会得到假缝；另有自定义 `MessageSource` 形状差」⇒ 结构性挡住。
/// 按 §198 逐格重判：① §254／§274 已确立 `Promise.resolve()`／同步 tick ⇒
/// `TaskCompletionSource` 可控闸门，且 §274 `SchedulingPropertiesTests` 已在
/// 本仓跑通「N 条消息各占一个严格递增的回合」；② 本片三条上游期望的正是
/// **两个回合**（第二条在第一趟开跑之后发），不需要把两条塞进同一 tick，
/// 反而更贴近 §274 的「顺序 send」样本；③ `source: { kind: 'test' }` ⇒
/// 本仓 `OpaqueMessageSource("test", ...)`（`declare module` 等价物，
/// 差异账已记为夹具写法等价物）。三条同 `describe`、同写一条规则：
/// <b>相邻 send 必须落在下一个回合，且消息来源／文本逐字保真</b>。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① §274 `SchedulingPropertiesTests` 三条判的是
/// `userMessageTexts`／`turnNumbers`／`turnEndNumbers`／
/// `userMessageCountsByTurn`／状态轨迹，**不判 `Message.Source.Kind`**，
/// 也没有从 `session/event` 观察者或模型适配器回调里发第二条；
/// ② §277 `RejectedStepQueuedWorkTests` 是**前步否决**（首回合不发模型请求）
/// 之后相邻工作按归属分栏保留，本片是**正常完成**的回合之后相邻 send；
/// ③ §276 `StagedPreStepInputTests` 判决策被挂住期间 staged 的 `NextStep` 输入；
/// ④ §264 `CommittedEventObservationTests` 判 `agent/inbox/spliced` 的落盘位置，
/// 不判跨回合映射；⑤ §259 `FinishErrorTurnEndTests` 判失败终局。
/// <b>「文本／回合号判过 ≠ 来源保真与两种注入位置判过」</b>。
/// </para>
/// <para>
/// <b>形状差（均为夹具写法等价物／等价后果，不新增差异号）：</b>
/// ① `await Promise.resolve()` 相邻 send ⇒ 本仓两条 `Followup` 之间
/// `await Task.Yield()`；上游期望 2 个回合，本仓同步连发同样得到 2 个回合
/// （§274 已证），无需 TCS 闸门把两条塞进同一 tick。
/// ② `queueMicrotask(() =&gt; send(...))` ⇒ 本仓在 `session/event` 观察者里
/// **只置位**一个 TCS，测试线程 `await` 之后再 `Followup`。
/// ⚠️ 这是必须的：`Session.Commit` 的 `PublicationEntry()` 在
/// `Appending = true` 期间拒绝重入 append（`InvokeEventObservers` 正处在这个窗口），
/// 直接在观察者里 `Followup` 会被重入守卫吞掉 ⇒ 上游用微任务延迟正是为了避开
/// 这个窗口。改钉等价后果：两个回合、第二趟请求同时含 first 与 second message。
/// ③ 模型适配器回调里 `send` ⇒ 本仓 `ScriptedAdapter.OnCall` 在
/// `StreamAsync` 迭代器体首次执行时调 `Followup`。
/// ④ 上游 `source: { kind: 'test' }` ⇒ `OpaqueMessageSource`；
/// `JSON.stringify(adapter.requests[1].messages).toContain` ⇒ `RequestText`（`C295`）；
/// `turn/start` 计数 ⇒ `TurnStartEvent.Turn` 的有序列表；
/// `waitForIdle` ⇒ `WhenIdleAsync()`＋有界等待；
/// 无插件装载层（`C264`）⇒ 直接 `new ReactLoopAgent(...)`。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>三条都补请求恰好两趟、
/// 有界等待 `Task.WhenAny` 判赢家、终局 Idle、`turn/end` 恰好两条且都是
/// `CompletedTurnEnd`；T1 补 `user/message` 的文本逐字；
/// T2／T3 补两条 `user/message` 的有序文本（防「第二条被吞」的假绿）。
/// </para>
/// </remarks>
public sealed class AdjacentSendTurnOwnershipTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text, MessageSource? source = null) =>
        Messages.CreateUserMessage([new TextBlock(text)], source);

    private static readonly MessageSource PluginSource =
        new OpaqueMessageSource("test", "{\"kind\":\"test\"}");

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

    private static async Task<DriverStack> StartDriverAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        _ = projections.Register(InboxProjectionUnit.Instance);
        _ = projections.Register(TurnBoundaryProjectionUnit.Instance);

        var prompt = new SystemPrompt(ctx, new SystemPromptConfig());
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();

        var adapter = new ScriptedAdapter([TextScript("first"), TextScript("second")]);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var session = store.Create(ctx, Sid("adjacent-send-turn-ownership"));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);

        return new DriverStack(ctx, agent, session, adapter);
    }

    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> TextScript(string text) =>
        Chunks(
            new BlockStartChunk(0, "text"),
            new TextDeltaChunk(0, text),
            new BlockEndChunk(0, new TextBlock(text)),
            new FinishChunk(StopFinish.Instance));

    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    private static List<long> TurnNumbers(DriverStack stack) =>
        [.. stack.Session.SnapshotEvents().OfType<TurnStartEvent>().Select(entry => entry.Turn)];

    private static List<string> UserTexts(DriverStack stack) =>
        [.. stack.Session.SnapshotEvents().OfType<UserMessageEvent>()
            .Select(entry => string.Concat(
                entry.Message.Content.OfType<TextBlock>().Select(block => block.Text)))];

    private static List<string> Sources(DriverStack stack) =>
        [.. stack.Session.SnapshotEvents().OfType<UserMessageEvent>()
            .Select(entry => entry.Message.Source.Kind)];

    private static string RequestText(GenerateOptions request) =>
        string.Join(
            "|",
            request.Messages
                .SelectMany(message => message.Content.OfType<TextBlock>())
                .Select(block => block.Text));

    private static async Task WaitBoundedAsync(Task pending, string what)
    {
        var winner = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(10)))
            .ConfigureAwait(false);
        Assert.True(ReferenceEquals(pending, winner), $"[{what}] 有界等待超时");
        await pending.ConfigureAwait(false);
    }

    /// <summary>
    /// <c>:1784</c>：相邻微任务 send 各自占一个回合，且两条消息的来源
    /// （`user` 与插件的 `test`）逐字保真。
    /// </summary>
    [Fact]
    public async Task PreservesIndependentMessageSourcesAcrossAnAdjacentSend()
    {
        var stack = await StartDriverAsync();

        stack.Agent.Followup(Message("user message"));
        await Task.Yield();
        stack.Agent.Followup(Message("plugin message", PluginSource));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "adjacent-send-idle");

        // 上游：turns 恰好 2、sources 逐字 [{kind:'user'},{kind:'test'}]。
        Assert.Equal([1L, 2L], TurnNumbers(stack));
        Assert.Equal(["user", "test"], Sources(stack));

        // 补格：请求恰好两趟、文本逐字、两条 turn/end 都是 completed、终局 Idle。
        Assert.Equal(2, stack.Adapter.Requests.Count);
        Assert.Equal(["user message", "plugin message"], UserTexts(stack));
        var ends = stack.Session.SnapshotEvents().OfType<TurnEndEvent>();
        Assert.Equal(2, ends.Count());
        Assert.All(ends, end => Assert.IsType<CompletedTurnEnd>(end.Reason));
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// <c>:1806</c>：在第一趟的 assistant 结算观察者之后发出的第二条 send
    /// 落在下一个回合，第二趟请求同时含 first 的历史与 second message。
    /// </summary>
    [Fact]
    public async Task KeepsASessionListenerSendInTheFollowingTurn()
    {
        var stack = await StartDriverAsync();
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _ = stack.Ctx.On(SessionStore.EventEvent, args =>
        {
            if (args.Length > 1 && args[1] is AssistantMessageEvent)
            {
                settled.TrySetResult();
            }

            return null;
        });

        stack.Agent.Followup(Message("first message"));
        await WaitBoundedAsync(settled.Task, "assistant-settled");
        // ⚠️ 只能在观察窗口之外发：观察者在 `Appending = true` 期间，
        // 直接 Followup 会被 Session.Commit 的重入守卫吞掉（上游用 queueMicrotask 同理）。
        stack.Agent.Followup(Message("second message"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "listener-send-idle");

        // 上游：turns 恰好 [1,2]、请求恰好两趟、第二趟请求含 first 与 second message。
        Assert.Equal([1L, 2L], TurnNumbers(stack));
        Assert.Equal(2, stack.Adapter.Requests.Count);
        var second = RequestText(stack.Adapter.Requests[1]);
        Assert.Contains("first", second, StringComparison.Ordinal);
        Assert.Contains("second message", second, StringComparison.Ordinal);

        // 补格：两条 user/message 逐字、两条 turn/end 都是 completed、终局 Idle。
        Assert.Equal(["first message", "second message"], UserTexts(stack));
        var ends = stack.Session.SnapshotEvents().OfType<TurnEndEvent>();
        Assert.Equal(2, ends.Count());
        Assert.All(ends, end => Assert.IsType<CompletedTurnEnd>(end.Reason));
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// <c>:1832</c>：模型适配器回调里发出的第二条 send 落在下一个回合，
    /// 两条 `user/message` 的文本逐字保真。
    /// </summary>
    [Fact]
    public async Task KeepsAModelAdapterCallbackSendInTheFollowingTurn()
    {
        var stack = await StartDriverAsync();
        stack.Adapter.OnCall = index =>
        {
            if (index == 0)
            {
                stack.Agent.Followup(Message("model callback message"));
            }
        };

        stack.Agent.Followup(Message("outer message"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync(), "adapter-callback-idle");

        // 上游：turn/start 恰好 2 条、两条 user/message 内容逐字。
        Assert.Equal([1L, 2L], TurnNumbers(stack));
        Assert.Equal(["outer message", "model callback message"], UserTexts(stack));

        // 补格：请求恰好两趟、两条 turn/end 都是 completed、终局 Idle。
        Assert.Equal(2, stack.Adapter.Requests.Count);
        var ends = stack.Session.SnapshotEvents().OfType<TurnEndEvent>();
        Assert.Equal(2, ends.Count());
        Assert.All(ends, end => Assert.IsType<CompletedTurnEnd>(end.Reason));
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>上游 <c>MockAdapter</c> 的等价物；<see cref="OnCall"/> 是模型回调注入点。</summary>
    private sealed class ScriptedAdapter(
        IReadOnlyList<Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>> script) : LlmAdapter
    {
        private int _calls;

        /// <summary>每次请求开始时要跑的回调（参数是零基的调用序号）。</summary>
        public Action<int>? OnCall { get; set; }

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

            OnCall?.Invoke(index);

            var step = script[Math.Min(index, script.Count - 1)];
            await foreach (var chunk in step(options).ConfigureAwait(false))
            {
                yield return chunk;
            }
        }

        /// <summary>把一批 chunk 交出去，不引入任何额外的调度点。</summary>
        /// <param name="chunks">这批 chunk。</param>
        /// <returns>异步流。</returns>
        internal static async IAsyncEnumerable<StreamChunk> Yield(StreamChunk[] chunks)
        {
            foreach (var chunk in chunks)
            {
                yield return chunk;
            }

            await Task.CompletedTask;
        }
    }
}
