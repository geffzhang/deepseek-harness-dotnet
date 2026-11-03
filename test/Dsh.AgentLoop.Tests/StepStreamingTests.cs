namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 一步的流消费与结算：实时帧、四种结局、失败重试、工具派发
/// （上游 <c>packages/core/agent-loop/src/agent.ts</c> 的 <c>step()</c> 后半边 ＋ <c>tool-calls.ts</c> 的调用点）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片判的是"chunk 进来之后发生了什么"，而且是经整条循环观察的。</b> 上游那些判据全都写着
/// <c>send(agent, ...)</c> ＋ <c>await waitForIdle</c>，然后读会话日志与实时帧；这里照抄那个观察面。
/// §231 已经把 <see cref="AssistantStreamAttempt"/> 单独喂过一遍（它是 140 行的类），所以这一片
/// **不重复**判那个类自己的性质（帧序号密集、结算先提交后发帧）——重复判会让同一个因长出两条判据，
/// 而删掉其中任一条都不红。
/// </para>
/// <para>
/// <b>⚠️ 最容易写成"最终结论对就好"的三格。</b> ① 重试：判"最后成功了"在"没有结算失败尝试"时也绿，
/// 所以这里钉的是**结束帧的结局序列** <c>['assistant/attempt', 'assistant/message']</c>；
/// ② 撞上限：判"回合原因是 max-tokens"在"最后一步正常收尾"时也绿，所以这里让**最后一步**正常收尾，
/// 只让中间那一步撞上限；③ 中断：判"有一条助手消息"在正常收尾时也绿，所以这里同时钉
/// <c>interrupted == true</c> 与"被丢弃的工具调用没有出现在日志里"。
/// </para>
/// </remarks>
public sealed class StepStreamingTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的驱动器与它那一套服务。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Adapter">脚本化适配器（挂在 <c>mock</c> 路由上）。</param>
    /// <param name="Tools">工具运行时（只有装了它才非 <see langword="null"/>）。</param>
    private sealed record Stack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        MockAdapter Adapter,
        ToolRuntime? Tools);

    private static async Task<Stack> StartAsync(
        MockAdapter adapter,
        bool withTools = false,
        string sessionId = "step",
        Exception? rejectAttemptSettlement = null)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        _ = projections.Register(InboxProjectionUnit.Instance);
        _ = projections.Register(TurnBoundaryProjectionUnit.Instance);

        // 解释器必须在**建会话之前**注册：一次会话在创建时就把那一份清单借走了。
        if (rejectAttemptSettlement is not null)
        {
            _ = store.RegisterMessageProjection(new RejectingSettlementProjection(rejectAttemptSettlement));
        }

        var prompt = new SystemPrompt(ctx, new SystemPromptConfig());
        ToolRuntime? tools = null;
        if (withTools)
        {
            await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
            tools = Assert.IsType<ToolRuntime>(ctx.Get<ToolRuntime>(ToolRuntime.ServiceName));
        }

        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var session = store.Create(id: Sid(sessionId));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);

        return new Stack(ctx, agent, session, adapter, tools);
    }

    /// <summary>唤醒一次，并等它收敛。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="text">这一趟说的话。</param>
    private static async Task SendAsync(Stack stack, string text = "go")
    {
        stack.Agent.Followup(Message(text));
        await stack.Agent.WhenIdleAsync();
    }

    /// <summary>日志里所有事件的类型（按落盘顺序）。</summary>
    private static List<string> Types(Session session) =>
        session.SnapshotEvents().Select(entry => entry.Type).ToList();

    /// <summary>日志里所有回合结束的原因。</summary>
    private static List<TurnEndReason> Endings(Session session) =>
        session.SnapshotEvents().OfType<TurnEndEvent>().Select(entry => entry.Reason).ToList();

    /// <summary>日志里所有助手消息事件。</summary>
    private static List<AssistantMessageEvent> Assistants(Session session) =>
        session.SnapshotEvents().OfType<AssistantMessageEvent>().ToList();

    /// <summary>日志里所有"这次尝试没留下可见消息"的事件。</summary>
    private static List<AssistantAttemptEvent> Attempts(Session session) =>
        session.SnapshotEvents().OfType<AssistantAttemptEvent>().ToList();

    /// <summary>订阅实时帧。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>按到达顺序收集的帧。</returns>
    private static List<AssistantStreamFrame> RecordFrames(Stack stack)
    {
        var frames = new List<AssistantStreamFrame>();
        _ = stack.Ctx.On(AgentEventNames.AssistantStream, args =>
        {
            var payload = (AgentAssistantStreamPayload)args![0]!;
            if (payload.Agent == stack.Agent)
            {
                lock (frames)
                {
                    frames.Add(payload.Frame);
                }
            }

            return null;
        });

        return frames;
    }

    /// <summary>一次尝试的结束帧报的是哪种结局（提交的那一类用它的线上拼法）。</summary>
    /// <param name="frame">结束帧。</param>
    /// <returns><c>assistant/message</c>／<c>assistant/attempt</c>／<c>abandoned</c>。</returns>
    private static string Outcome(AssistantStreamFrame frame)
    {
        var ended = Assert.IsType<AssistantStreamFrame.Ended>(frame.Value);
        return ended.Outcome.Value switch
        {
            AssistantStreamOutcome.Committed committed => committed.EventType,
            _ => "abandoned",
        };
    }

    /// <summary>上游 <c>loop.spec.ts:76</c>：一次尝试发一组密集的帧，并把同一批 chunk 折成一条消息。</summary>
    /// <remarks>
    /// <b>五件事一起判。</b> ① 首帧 start、末帧 end；② revision 是 1..N 密集；③ chunk 帧的 index 是
    /// 0..N-1 密集，而 end.index 等于 N；④ 结束帧的结局带着**已提交**的序号与事件类型；
    /// ⑤ 日志里那条消息的紧凑流展开回来**逐字等于**这些 chunk（实时面与耐久面是同一份）。
    /// 另外照抄上游那两格：落盘的只有消息、没有逐 chunk 事件；结算帧是在消息已经落盘之后才发的。
    /// </remarks>
    [Fact]
    public async Task PublishesOneDenseAttemptAndCommitsOneMessageWithTheExactStream()
    {
        var stack = await StartAsync(MockAdapter.Scripted(MockAdapter.Text("live")));
        var frames = RecordFrames(stack);
        var committedAfterMessage = false;
        _ = stack.Ctx.On(AgentEventNames.AssistantStream, args =>
        {
            var payload = (AgentAssistantStreamPayload)args![0]!;
            if (payload.Agent == stack.Agent
                && payload.Frame.Value is AssistantStreamFrame.Ended ended
                && ended.Outcome.Value is AssistantStreamOutcome.Committed)
            {
                // ⚠️ 判据在**帧的回调里**回读日志：结算帧是在提交之后才发的，
                // 反过来的话这里读到的会是上一条事件。
                committedAfterMessage = stack.Session.SnapshotEvents()[^1].Type
                    == SessionEventTypes.AssistantMessage;
            }

            return null;
        });

        await SendAsync(stack, "stream this");

        Assert.IsType<AssistantStreamFrame.Started>(frames[0].Value);
        Assert.IsType<AssistantStreamFrame.Ended>(frames[^1].Value);

        // revision 必须是 1..N 密集：漏一次号，订阅方那一行就永远收不掉。
        Assert.Equal(
            Enumerable.Range(1, frames.Count).ToList(),
            frames.Select(frame => frame.Value switch
            {
                AssistantStreamFrame.Started started => started.Revision,
                AssistantStreamFrame.Delta delta => delta.Revision,
                AssistantStreamFrame.Ended ended => ended.Revision,
                _ => throw new InvalidOperationException("unknown frame"),
            }).ToList());

        var chunks = frames
            .Where(frame => frame.Value is AssistantStreamFrame.Delta)
            .Select(frame => (AssistantStreamFrame.Delta)frame.Value)
            .ToArray();

        // 上游写的是 `chunks.map(f => f.index)).toEqual(chunks.map((_f, i) => i))`：
        // 钉的是"与自身下标相等"（密集 0..N-1），而不是某个特定的 N——N 由适配器交付
        // 几个 chunk 决定，写死一个数就变成在测夹具。
        Assert.Equal(
            Enumerable.Range(0, chunks.Length).ToList(),
            chunks.Select(chunk => chunk.Index).ToArray());

        var message = Assert.Single(Assistants(stack.Session));
        var end = Assert.IsType<AssistantStreamFrame.Ended>(frames[^1].Value);
        Assert.Equal(chunks.Length, end.Index);
        var committed = Assert.IsType<AssistantStreamOutcome.Committed>(end.Outcome.Value);
        Assert.Equal(SessionEventTypes.AssistantMessage, committed.EventType);
        Assert.Equal(message.Seq, committed.Seq);
        Assert.True(committedAfterMessage);

        // 实时面与耐久面是同一份 chunk。
        Assert.Equal(
            chunks.Select(chunk => chunk.Chunk).ToArray(),
            AssistantStreams.Expand(message.Stream).Select(timed => timed.Chunk).ToArray());

        // 逐 chunk 事件**不**落盘：流只有一条紧凑记录。
        Assert.DoesNotContain("assistant/chunk", Types(stack.Session));
    }

    /// <summary>上游 <c>loop.spec.ts:452</c>：一次简单回合的边界嵌套、用量与派生历史。</summary>
    /// <remarks>
    /// <b>四条边界按"开—开—关—关"嵌套。</b> 写成三条独立的断言会让"step/end 落在 turn/end 之后"
    /// 这种错法照样绿——顺序才是契约。
    /// </remarks>
    [Fact]
    public async Task KeepsTheBoundaryNestingForASimpleTurn()
    {
        var stack = await StartAsync(MockAdapter.Scripted(MockAdapter.Text("hello there")));

        var order = new List<string>();
        _ = stack.Ctx.On(SessionStore.EventEvent, args =>
        {
            var entry = (SessionEvent)args![1]!;
            if (entry is TurnStartEvent or StepStartEvent or StepEndEvent or TurnEndEvent)
            {
                order.Add(entry.Type);
            }

            return null;
        });

        await SendAsync(stack, "hi");

        Assert.Equal(
            [SessionEventTypes.TurnStart, SessionEventTypes.StepStart, SessionEventTypes.StepEnd, SessionEventTypes.TurnEnd],
            order);

        var types = Types(stack.Session);
        Assert.Contains(SessionEventTypes.UserMessage, types);
        Assert.Contains(SessionEventTypes.AssistantMessage, types);
        Assert.Equal(SessionEventTypes.TurnEnd, types[^1]);

        // 用量跟着消息一起走（适配器报了多少就是多少）。
        var message = Assert.Single(Assistants(stack.Session));
        Assert.Equal(new TokenUsage(10, "hello there".Length), message.Usage);

        // 派生历史：系统提示词（表面节点 0）＋ 用户 ＋ 助手。
        Assert.Equal(
            [MessageRoles.System, MessageRoles.User, MessageRoles.Assistant],
            stack.Session.DeriveMessages().Select(entry => entry.Role).ToList());
        Assert.Equal(
            [new TextBlock("hello there")],
            stack.Session.DeriveMessages()[2].Content);
    }

    /// <summary>上游 <c>loop.spec.ts:185</c>：失败的那次尝试先结算，再用一次**新的**密集尝试重试。</summary>
    /// <remarks>
    /// <b>判的是结束帧的结局序列，不是"最后成功了"。</b> 只有 <c>[attempt, message]</c> 才能证明
    /// 失败那次真的结算过；漏掉它的话，重试就会让一次失败的尝试在日志里凭空消失
    /// （而最终结果一样对）。两次尝试的 revision 仍然是一条 1..N 的连续序列——它在代理生命周期内
    /// 单调，不是"每次尝试从 1 重来"。
    /// </remarks>
    [Fact]
    public async Task SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt()
    {
        var stack = await StartAsync(MockAdapter.Scripted(
            MockAdapter.Chunks(
                new UsageChunk(new TokenUsage(1, 0)),
                new FinishChunk(new ErrorFinish(new LlmFailure("retry", "SERVER")))),
            MockAdapter.Text("recovered")));
        _ = stack.Ctx.On(AgentEventNames.RequestError, _ => RequestErrorAction.Retry);

        var frames = RecordFrames(stack);
        await SendAsync(stack, "retry once");

        Assert.Equal(
            Enumerable.Range(1, frames.Count).ToList(),
            frames.Select(frame => frame.Value switch
            {
                AssistantStreamFrame.Started started => started.Revision,
                AssistantStreamFrame.Delta delta => delta.Revision,
                AssistantStreamFrame.Ended ended => ended.Revision,
                _ => throw new InvalidOperationException("unknown frame"),
            }).ToList());

        Assert.Equal(2, frames.Count(frame => frame.Value is AssistantStreamFrame.Started));
        Assert.Equal(
            [SessionEventTypes.AssistantAttempt, SessionEventTypes.AssistantMessage],
            frames
                .Where(frame => frame.Value is AssistantStreamFrame.Ended)
                .Select(Outcome)
                .ToList());

        // 重试**不**重提用户消息：历史里那句话只有一条。少了这一格，"把它再提交一遍"
        // 这种错法在"最后成功了"这一层完全看不出来——而它会让历史里出现两句一模一样的话。
        Assert.Single(stack.Session.SnapshotEvents().OfType<UserMessageEvent>());
    }

    /// <summary>上游 <c>loop.spec.ts:211</c>：派发在开始帧之前就抛，则一条帧都不发。</summary>
    /// <remarks>
    /// <b>"没有结束帧"是对的，不是漏了。</b> 开始帧表达的是"这一行已经开了"；既然一个 chunk 都没
    /// 交付过，就不该先开一行再收掉——订阅方那时还不知道有这一行。这条判据与"结算被拒要发放弃帧"
    /// 是**两个方向**：那一格已经开过了，所以必须有收口。
    /// </remarks>
    [Fact]
    public async Task DoesNotEmitAnEndFrameWhenDispatchThrowsBeforeStart()
    {
        var stack = await StartAsync(MockAdapter.Scripted(MockAdapter.Text("unused")));
        var frames = RecordFrames(stack);

        // 派发在**迭代开始之前**抛：`llm/stream` 监听器不调 next、直接抛。
        _ = stack.Ctx.On(LlmRuntime.StreamEvent, _ => throw new InvalidOperationException("dispatch failed before start"));

        await SendAsync(stack, "fail before streaming");

        Assert.Empty(frames);
        Assert.Empty(stack.Adapter.Requests);
        var ending = Assert.IsType<ErrorTurnEnd>(Assert.Single(Endings(stack.Session)));
        Assert.Contains("dispatch failed before start", ending.Error.Message, StringComparison.Ordinal);
    }

    /// <summary>上游 <c>loop.spec.ts:239</c>：流失败、且它的耐久结算也被拒 ⇒ 两个失败都在。</summary>
    /// <remarks>
    /// <para>
    /// <b>只抛后者会把"模型那边出的事"从诊断里抹掉；只抛前者会让调用方以为这条尝试落了盘。</b>
    /// 所以判据钉的是**两条都在、而且顺序是"先流失败、后结算失败"**——顺序不是形式：
    /// 读日志的人在第一个 <c>InnerExceptions</c> 上就能看到真正的原因。
    /// </para>
    /// <para>
    /// <b>这一格在本仓要靠一个"真接缝"才构造得出来。</b> 上游用 <c>Object.defineProperty</c>
    /// 把 <c>session.append</c> 换成一个"见到 <c>assistant/attempt</c> 就抛"的替身；本仓的
    /// <see cref="Session"/> 是 sealed、<see cref="Session.Append{T}"/> 非虚，没有那一条路。
    /// 取而代之的是**它自己那条拒绝路径**：一条为 <c>assistant/attempt</c> 注册的消息解释器
    /// （<see cref="SessionStore.RegisterMessageProjection"/>）在折叠时抛，也是"这一次 append 被拒"。
    /// 于是判据判的仍然是"结算被拒之后发生了什么"，而不是一个替身的行为。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task PreservesTheStreamFailureWhenItsDurableSettlementIsRejected()
    {
        var streamFailure = new InvalidOperationException("provider transport failed");
        var settlementFailure = new InvalidOperationException("attempt settlement rejected");
        var stack = await StartAsync(
            MockAdapter.Scripted(MockAdapter.Text("partial")),
            rejectAttemptSettlement: settlementFailure);

        // 中间件在交付一个 text-delta **之后**抛：那时开始帧已经发出、前缀里已经有东西。
        // ⚠️ 必须走中间件而不是让适配器抛：适配器的失败会被运行时收敛成一个终态失败 chunk
        // （`LlmRuntime.AdapterStream`），于是这一格会变成 `finish === error` 那条路，
        // 根本走不到 step 的 catch。
        _ = stack.Ctx.On(
            LlmRuntime.StreamEvent,
            args => FailAfterOneDelta((Func<object?>)(args[1] ?? throw new InvalidOperationException("no next")), streamFailure));

        var errors = new List<Exception>();
        _ = stack.Ctx.On(AgentEventNames.Error, args =>
        {
            var payload = (AgentErrorPayload)args![0]!;
            if (payload.Agent == stack.Agent)
            {
                lock (errors)
                {
                    errors.Add(payload.Error);
                }
            }

            return null;
        });

        await SendAsync(stack, "stream this");

        var combined = Assert.Single(errors.OfType<AggregateException>());
        Assert.Equal([streamFailure, settlementFailure], combined.InnerExceptions);

        // 回合照样以 error 收口（不是"什么都没发生"）。
        Assert.IsType<ErrorTurnEnd>(Assert.Single(Endings(stack.Session)));
        Assert.Empty(Attempts(stack.Session));

        static async IAsyncEnumerable<StreamChunk> FailAfterOneDelta(
            Func<object?> next,
            Exception failure)
        {
            var inner = (IAsyncEnumerable<StreamChunk>)(next()
                ?? throw new InvalidOperationException("no stream"));
            await foreach (var chunk in inner.ConfigureAwait(false))
            {
                yield return chunk;
                if (chunk is TextDeltaChunk)
                {
                    throw failure;
                }
            }
        }
    }

    /// <summary>上游 <c>loop.spec.ts:152</c>：装配不出块时放弃这次尝试，一条消息也不留。</summary>
    /// <remarks>
    /// <b>帧的条数也是判据。</b> 两个 chunk（block-start ＋ finish）正好产生 start ＋ 2 个 delta
    /// ＋ end 共 4 帧，而结束帧的 index 是 2——放弃不改这个计数，它只是把结局换成 abandoned。
    /// </remarks>
    [Fact]
    public async Task AbandonsTheStartedAttemptWhenFinalBlockAssemblyFails()
    {
        // 未知块类型：装配器必然抛（上游用的是 `external-block`）。
        var stack = await StartAsync(MockAdapter.Scripted(MockAdapter.Chunks(
            new BlockStartChunk(0, "external-block"),
            new FinishChunk(StopFinish.Instance))));
        var frames = RecordFrames(stack);

        await SendAsync(stack, "produce an incomplete external block");

        Assert.Equal(
            [1, 2, 3, 4],
            frames.Select(frame => frame.Value switch
            {
                AssistantStreamFrame.Started started => started.Revision,
                AssistantStreamFrame.Delta delta => delta.Revision,
                AssistantStreamFrame.Ended ended => ended.Revision,
                _ => throw new InvalidOperationException("unknown frame"),
            }).ToList());
        var end = Assert.IsType<AssistantStreamFrame.Ended>(frames[^1].Value);
        Assert.Equal(2, end.Index);
        Assert.IsType<AssistantStreamOutcome.Abandoned>(end.Outcome.Value);

        // 一条持久记录都没有：既没有消息，也没有"这次尝试"。
        Assert.Empty(Assistants(stack.Session));
        Assert.Empty(Attempts(stack.Session));
        Assert.IsType<ErrorTurnEnd>(Assert.Single(Endings(stack.Session)));
    }

    /// <summary>上游 <c>loop.spec.ts:488</c>：模型要工具 → 执行 → 结果进下一次请求。</summary>
    /// <remarks>
    /// <b>两件事都要判：日志里有调用与结果，而且下一次请求的派生历史里带着结果。</b>
    /// 只判日志那一半时，"结果没有回到模型"这一格照样绿——而那正是工具调用存在的意义。
    /// </remarks>
    [Fact]
    public async Task RoundTripsToolCallsThroughTheScheduler()
    {
        var stack = await StartAsync(
            MockAdapter.Scripted(
                MockAdapter.ToolCall("c1", "echo", """{"text":"ping"}""", "calling echo"),
                MockAdapter.Text("done")),
            withTools: true);

        RegisterEcho(stack);

        await SendAsync(stack, "use the tool");

        // 两次模型调用：要工具的那一步，和拿到结果的下一步。
        Assert.Equal(2, stack.Adapter.Requests.Count);

        var secondMessages = stack.Adapter.Requests[1].Messages;
        var result = Assert.Single(secondMessages, entry => entry.Role == MessageRoles.Tool);
        Assert.Equal(new TextBlock("echo: ping"), Assert.Single(result.Content));
        Assert.False(Assert.IsType<ToolResultMessage>(result).IsError);

        var types = Types(stack.Session);
        Assert.Contains(SessionEventTypes.ToolCall, types);
        Assert.Contains(SessionEventTypes.ToolResult, types);

        // 一条回合、两步：工具结果之后**没有**再开一个回合。
        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());
        Assert.Equal(2, stack.Session.SnapshotEvents().OfType<StepStartEvent>().Count());
        Assert.Equal([new CompletedTurnEnd()], Endings(stack.Session));
    }

    /// <summary>上游 <c>loop.spec.ts:1441</c>：最后一步撞上限 ⇒ 回合以 max-tokens 收口。</summary>
    /// <remarks>
    /// <b>判的是"不是 completed"，不只是"是 max-tokens"。</b> 一个把两种结局都说成 max-tokens 的
    /// 实现（比如每步都返回它）能过前半句，但会在"没有工具调用就该停"的那条路上多开一步。
    /// </remarks>
    [Fact]
    public async Task SurfacesMaxTokensAsTheTurnEndReason()
    {
        var stack = await StartAsync(MockAdapter.Scripted(MockAdapter.MaxTokens("truncat")));

        await SendAsync(stack, "go");

        Assert.Single(stack.Adapter.Requests);
        Assert.Equal([new MaxTokensTurnEnd()], Endings(stack.Session));

        // 撞上限**照样**结算成一条消息（模型说的话是真实的交付）。
        Assert.Single(Assistants(stack.Session));
        Assert.Empty(Attempts(stack.Session));
    }

    /// <summary>上游 <c>loop.spec.ts:1462</c>：中间一步撞上限之后又走完一步，回合仍是 max-tokens。</summary>
    /// <remarks>
    /// <b>"黏"是回合边界的性质，不是步的性质。</b> 上游靠 <c>agent/turn-stopping</c> 里的一条
    /// steer 强行让回合多走一步；本仓照抄这个造法——写成"每步都返回它自己的结局"会让
    /// 后一步的 completed 覆盖前一步的 max-tokens，而这条判据正是那个覆盖的对照。
    /// </remarks>
    [Fact]
    public async Task KeepsMaxTokensStickyAcrossALaterCompletedStep()
    {
        var stack = await StartAsync(MockAdapter.Scripted(
            MockAdapter.MaxTokens("first half"),
            MockAdapter.Text("second half")));

        var steps = 0;
        _ = stack.Ctx.On(AgentEventNames.TurnStopping, args =>
        {
            var payload = Assert.IsType<AgentTurnStoppingPayload>(args![0]);
            if (payload.Agent != stack.Agent)
            {
                return null;
            }

            steps++;
            if (steps == 1)
            {
                payload.Agent.Steer(Message("continue after truncation"));
            }

            return null;
        });

        await SendAsync(stack, "go");

        // 走到第二步，但仍然以 max-tokens 收口。
        Assert.Equal(2, stack.Adapter.Requests.Count);
        Assert.Equal(2, stack.Session.SnapshotEvents().OfType<StepStartEvent>().Count());
        Assert.Equal([new MaxTokensTurnEnd()], Endings(stack.Session));
    }

    /// <summary>上游 <c>loop.spec.ts:1515</c>：max-tokens 不跨回合泄漏。</summary>
    /// <remarks>
    /// 上一回合撞上限、下一回合干净收尾 ⇒ 两个原因各自独立。写成代理级的字段（而不是回合内的局部量）
    /// 会让第二回合也记 max-tokens，而"同一回合内是黏的"那条判据看不出来。
    /// </remarks>
    [Fact]
    public async Task KeepsMaxTokensOutOfTheNextTurn()
    {
        var stack = await StartAsync(MockAdapter.Scripted(
            MockAdapter.MaxTokens("cut"),
            MockAdapter.Text("clean")));

        await SendAsync(stack, "first");
        await SendAsync(stack, "second");

        Assert.Equal([new MaxTokensTurnEnd(), new CompletedTurnEnd()], Endings(stack.Session));
    }

    /// <summary>上游 <c>request-error.spec.ts:52</c>：每一次失败都先给一次重试的机会，回合才收口。</summary>
    /// <remarks>
    /// <b>五件事一起判，因为四件都能单独错。</b> ① 两次失败各自带着自己的码、都落在 (1,1)；
    /// ② 整个回合只开过一次；③ 两次的重试策略都来自那条**已绑定**的调用（缺失会让中间件拿不到
    /// 预算）；④ 状态迁移只有 running→idle 一次（重试不换相位）；⑤ 头只有**一个**、
    /// 理由是 initial（重试重建请求但不重记头，也不换序列）。
    /// </remarks>
    [Fact]
    public async Task LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses()
    {
        var stack = await StartAsync(MockAdapter.Scripted(
            MockAdapter.Fail("busy", "RATE_LIMIT"),
            MockAdapter.Fail("unavailable", "SERVICE_UNAVAILABLE"),
            MockAdapter.Text("ok")));

        var seen = new List<(long Turn, long Step, string Code, ResolvedRetryPolicy? Policy)>();
        _ = stack.Ctx.On(AgentEventNames.RequestError, args =>
        {
            var payload = Assert.IsType<AgentRequestErrorPayload>(args![0]);
            Assert.Same(stack.Agent, payload.Agent);
            seen.Add((payload.Turn, payload.Step, payload.Failure.Code, payload.RetryPolicy));
            return RequestErrorAction.Retry;
        });

        var statuses = new List<AgentStatus>();
        _ = stack.Ctx.On(AgentEventNames.Status, args =>
        {
            var payload = (AgentStatusPayload)args![0]!;
            if (payload.Agent == stack.Agent)
            {
                statuses.Add(payload.Status);
            }

            return null;
        });

        await SendAsync(stack, "go");

        Assert.Equal(
            [(1L, 1L, "RATE_LIMIT"), (1L, 1L, "SERVICE_UNAVAILABLE")],
            seen.Select(item => (item.Turn, item.Step, item.Code)).ToList());
        Assert.All(seen, item => Assert.NotNull(item.Policy));
        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());
        Assert.Equal([AgentStatus.Running, AgentStatus.Idle], statuses);

        // 头只有一个、理由是 initial：重试**重建**请求，但不重记头、也不另起序列。
        var headers = stack.Session.SnapshotEvents().OfType<RequestHeaderEvent>().ToList();
        Assert.Equal([RequestHeaderReason.Initial], headers.Select(header => header.Reason).ToList());
        Assert.All(headers, header => Assert.False(header.StartsSeries));
    }

    /// <summary>上游 <c>request-error.spec.ts:33</c>：中间件自己的失败不进恢复瀑布。</summary>
    /// <remarks>
    /// <b>它是"哪一步失败"的判据，不是"失败了没有"。</b> 准备阶段的失败发生在请求建出来之前——
    /// 那时没有任何"这条路由的重试策略"可言，把它递给恢复瀑布会让中间件得到一个它无法解释的
    /// 失败（也就没法判断该不该重试）。
    /// </remarks>
    [Fact]
    public async Task DoesNotOfferMiddlewareFailuresToRequestRecovery()
    {
        var stack = await StartAsync(MockAdapter.Scripted(MockAdapter.Text("unused")));
        var recoveries = 0;
        _ = stack.Ctx.On(AgentEventNames.Request, _ => throw new LlmError("middleware failed", "MIDDLEWARE"));
        _ = stack.Ctx.On(AgentEventNames.RequestError, _ =>
        {
            recoveries++;
            return RequestErrorAction.NoRetry;
        });

        await SendAsync(stack, "go");

        Assert.Equal(0, recoveries);
        Assert.Empty(stack.Adapter.Requests);
    }

    /// <summary>上游 <c>request-error.spec.ts:105</c>：取消赢过"重试"这个动作。</summary>
    /// <remarks>
    /// <b>判据在<b>请求条数</b>上，不在回合原因上。</b> 一个"先重试再发现被取消"的实现
    /// 同样以 aborted 收口，但它多发了一次请求——而那一次请求会把用户取消之后才到的
    /// 失败写进日志。
    /// </remarks>
    [Fact]
    public async Task LetsCancellationWinOverARetryAction()
    {
        var stack = await StartAsync(MockAdapter.Scripted(
            MockAdapter.Fail("busy", "RATE_LIMIT"),
            MockAdapter.Text("unused")));
        _ = stack.Ctx.On(AgentEventNames.RequestError, args =>
        {
            var payload = Assert.IsType<AgentRequestErrorPayload>(args![0]);
            payload.Agent.Cancel(new UserAgentCancel());
            return RequestErrorAction.Retry;
        });

        await SendAsync(stack, "go");

        Assert.Single(stack.Adapter.Requests);
        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());
        Assert.Equal([new AbortedTurnEnd(new UserAgentCancel())], Endings(stack.Session));
    }

    /// <summary>上游 <c>request-error.spec.ts:125</c>：恢复监听器自己抛了就不重试。</summary>
    /// <remarks>
    /// <b>监听器的失败要冒出来，不能被当成"它说了不重试"。</b> 两者都"不重试"，差别是回合原因：
    /// 吞掉的话回合记成"模型失败"，而真正坏掉的是恢复链——那正是要被看见的那一半。
    /// </remarks>
    [Fact]
    public async Task DoesNotRetryWhenTheRecoveryListenerFails()
    {
        var stack = await StartAsync(MockAdapter.Scripted(
            MockAdapter.Fail("busy", "RATE_LIMIT"),
            MockAdapter.Text("unused")));
        _ = stack.Ctx.On(AgentEventNames.RequestError, _ => throw new InvalidOperationException("recovery failed"));

        await SendAsync(stack, "go");

        Assert.Single(stack.Adapter.Requests);
        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());
        var ending = Assert.IsType<ErrorTurnEnd>(Assert.Single(Endings(stack.Session)));
        Assert.Contains("recovery failed", ending.Error.Message, StringComparison.Ordinal);
    }

    /// <summary>上游 <c>cancel.spec.ts:571</c>：流中途取消把已交付的前缀定型到表面上。</summary>
    /// <remarks>
    /// <b>判据是"模型看到的就是用户看到的"。</b> 只判那条消息的话，"前缀被提交了但没进派生历史"
    /// 照样绿——所以这里再唤醒一次，读**第二次请求**里的助手消息。
    /// </remarks>
    [Fact]
    public async Task FinalizesTheStreamedPrefixOntoTheSurfaceWhenCancelled()
    {
        var stack = await StartAsync(MockAdapter.Scripted(
            MockAdapter.HangAfter([new TextDeltaChunk(0, "partial")]),
            MockAdapter.Text("after")));

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = stack.Ctx.On(AgentEventNames.AssistantStream, args =>
        {
            var payload = (AgentAssistantStreamPayload)args![0]!;
            if (payload.Agent == stack.Agent
                && payload.Frame.Value is AssistantStreamFrame.Delta delta
                && delta.Chunk is TextDeltaChunk)
            {
                entered.TrySetResult();
            }

            return null;
        });

        stack.Agent.Followup(Message("go"));
        await entered.Task;
        stack.Agent.Cancel(new UserAgentCancel());
        await stack.Agent.WhenIdleAsync();

        var message = Assert.Single(Assistants(stack.Session));
        Assert.True(message.Interrupted);
        Assert.Equal([new TextBlock("partial")], message.Message.Content);
        Assert.Contains(
            AssistantStreams.Expand(message.Stream),
            timed => timed.Chunk is TextDeltaChunk { Text: "partial" });
        // ⚠️ 上游那一句是 `expect(message.sourceEventSeqs).toBeUndefined()`；本仓对应的判据是
        // **类型上没有这一格**：`AssistantMessageEvent` 只继承 `SurfaceSessionEvent`，
        // 于是"这条消息引用了某个更早的事件"根本写不出来。用反射判类型而不是 `is`——
        // 后者会被编译器判成恒假（CS0184），而那正是要钉住的事实。
        Assert.False(typeof(CitingSurfaceSessionEvent).IsAssignableFrom(typeof(AssistantMessageEvent)));

        // 顺序：消息在 step/end 之前、step/end 在 turn/end 之前。
        var types = Types(stack.Session);
        Assert.True(types.IndexOf(SessionEventTypes.AssistantMessage) < types.IndexOf(SessionEventTypes.StepEnd));
        Assert.True(types.IndexOf(SessionEventTypes.StepEnd) < types.IndexOf(SessionEventTypes.TurnEnd));

        // 下一次请求派生的是**这段前缀**：模型看到的就是用户看到的。
        await SendAsync(stack, "continue");
        var replayed = stack.Adapter.Requests[1].Messages
            .Where(entry => entry.Role == MessageRoles.Assistant)
            .SelectMany(entry => entry.Content.OfType<TextBlock>())
            .Select(block => block.Text)
            .ToList();
        Assert.Contains("partial", replayed);
    }

    /// <summary>上游 <c>cancel.spec.ts:664</c>：半截的工具调用被整条丢掉，它前面的文本留着。</summary>
    /// <remarks>
    /// <b>"整条丢掉"是必要的，不是保守。</b> 半截调用的参数解析不出来，留一条只有 id 与名字的
    /// 调用会让派生历史里出现一条永远配不上结果的 <c>tool-call</c>——下一次请求就带着它。
    /// </remarks>
    [Fact]
    public async Task DropsAHalfStreamedToolCallAndKeepsTheCompletedTextBeforeIt()
    {
        var stack = await StartAsync(MockAdapter.Scripted(MockAdapter.HangAfter(
        [
            new BlockStartChunk(0, "text"),
            new TextDeltaChunk(0, "reading the file"),
            new BlockEndChunk(0, new TextBlock("reading the file")),
            new BlockStartChunk(1, "tool-call"),
            new ToolCallDeltaChunk(1, new ToolCallId("c1"), "read", """{"pa"""),
        ])));

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = stack.Ctx.On(AgentEventNames.AssistantStream, args =>
        {
            var payload = (AgentAssistantStreamPayload)args![0]!;
            if (payload.Agent == stack.Agent
                && payload.Frame.Value is AssistantStreamFrame.Delta delta
                && delta.Chunk is ToolCallDeltaChunk)
            {
                entered.TrySetResult();
            }

            return null;
        });

        stack.Agent.Followup(Message("go"));
        await entered.Task;
        stack.Agent.Cancel(new UserAgentCancel());
        await stack.Agent.WhenIdleAsync();

        var message = Assert.Single(Assistants(stack.Session));
        Assert.Equal([new TextBlock("reading the file")], message.Message.Content);
        Assert.DoesNotContain(SessionEventTypes.ToolCall, Types(stack.Session));
    }

    /// <summary>上游 <c>cancel.spec.ts:689</c>：恢复期间取消，失败那次的前缀不上表面。</summary>
    /// <remarks>
    /// <b>失败流的"前缀"与"被打断的前缀"不是一回事。</b> 中途取消的那一次是用户看见的交付，
    /// 要留在表面上；而 provider 失败的那一次客户端会自己重置，它的前缀一旦落盘，
    /// 下一次请求就会带着一段模型从来没有承认过的助手文本。
    /// </remarks>
    [Fact]
    public async Task DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery()
    {
        var stack = await StartAsync(MockAdapter.Scripted(MockAdapter.Chunks(
            new BlockStartChunk(0, "text"),
            new TextDeltaChunk(0, "doomed partial"),
            new FinishChunk(new ErrorFinish(new LlmFailure("boom", "SERVER_ERROR"))))));
        _ = stack.Ctx.On(AgentEventNames.RequestError, args =>
        {
            var payload = Assert.IsType<AgentRequestErrorPayload>(args![0]);
            payload.Agent.Cancel(new UserAgentCancel());
            return RequestErrorAction.NoRetry;
        });

        await SendAsync(stack, "go");

        Assert.Empty(Assistants(stack.Session));
        Assert.Single(Attempts(stack.Session));
        Assert.Equal([new AbortedTurnEnd(new UserAgentCancel())], Endings(stack.Session));
    }

    /// <summary>上游 <c>cancel.spec.ts:775</c>：可见内容一个都没有就取消 ⇒ 什么都不定型。</summary>
    /// <remarks>
    /// <para>
    /// <b>这正是"前缀为空退成 <c>assistant/attempt</c>"那道退化的牙齿。</b> 前缀里只有一个**半截**
    /// 的工具调用时，装配器会把它整条丢掉（见上一条），于是"被打断的可见前缀"是空的；此时若仍然
    /// 写一条消息，日志里就多出一条**空的**助手消息，而它会进派生历史、下一次请求就带着它。
    /// </para>
    /// <para>
    /// <b>比上游多判一格：那条 <c>assistant/attempt</c> 必须在。</b> 上游只判"没有消息"，
    /// 而"没有消息"在"什么都不记"时也绿——那会让这次尝试从证据里消失。多这一格不是加语义，
    /// 是把上游那段 <c>else</c> 分支的后果写出来。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task FinalizesNothingWhenCancelledBeforeAnyVisibleContent()
    {
        var stack = await StartAsync(MockAdapter.Scripted(MockAdapter.HangAfter(
        [
            new BlockStartChunk(0, "tool-call"),
            new ToolCallDeltaChunk(0, new ToolCallId("c1"), "read", """{"pa"""),
        ])));

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = stack.Ctx.On(AgentEventNames.AssistantStream, args =>
        {
            var payload = (AgentAssistantStreamPayload)args![0]!;
            if (payload.Agent == stack.Agent
                && payload.Frame.Value is AssistantStreamFrame.Delta delta
                && delta.Chunk is ToolCallDeltaChunk)
            {
                entered.TrySetResult();
            }

            return null;
        });

        stack.Agent.Followup(Message("go"));
        await entered.Task;
        stack.Agent.Cancel(new UserAgentCancel());
        await stack.Agent.WhenIdleAsync();

        Assert.Empty(Assistants(stack.Session));
        Assert.Single(Attempts(stack.Session));
        Assert.Equal([new AbortedTurnEnd(new UserAgentCancel())], Endings(stack.Session));
    }

    /// <summary>本仓补：模型要跑工具但这个进程没装工具运行时 ⇒ 一句清楚的错。</summary>
    /// <remarks>
    /// <b>上游判不到这一格（它的 <c>ctx.tools</c> 是硬依赖），本仓必须补。</b> 换成"当作没有调用"
    /// 的降级更糟：这一步会既没有终局也没有新内容，驱动器于是多开一步，而模型的每一次调用都静默
    /// 丢掉——日志里只有一个空转的回合，没有任何地方说得出"工具没装"。
    /// </remarks>
    [Fact]
    public async Task ThrowsWhenToolCallsArriveWithoutTheToolsService()
    {
        var stack = await StartAsync(MockAdapter.Scripted(
            MockAdapter.ToolCall("c1", "echo", """{"text":"ping"}""")));

        await SendAsync(stack, "use the tool");

        var ending = Assert.IsType<ErrorTurnEnd>(Assert.Single(Endings(stack.Session)));
        Assert.Contains("tool calls require the tools service", ending.Error.Message, StringComparison.Ordinal);
    }

    /// <summary>注册一个回显工具（上游 <c>defineContentToolFixture</c> 的等价物）。</summary>
    /// <param name="stack">那一套（必须装了工具运行时）。</param>
    private static void RegisterEcho(Stack stack)
    {
        var tools = Assert.IsType<ToolRuntime>(stack.Tools);
        _ = tools.Register(
            DefineTool.Create(new DefineToolOptions
            {
                Name = "echo",
                Description = "echo back",
                Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["text"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                },
                Output = new ToolOutputSpec(
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                    // ⚠️ 上游那个 `defineContentToolFixture` 是"执行即内容"（`execute` 直接返回
                    // ContentBlock[]），本仓把它拆成"规范值 + 投影"两格（`C286`）。投影**必须**
                    // 用那个值：钉死成一段常量的话，"结果没有回到模型"这条错法会照样绿。
                    (_, value) => [new TextBlock(value as string ?? string.Empty)]),
                Execute = (input, _) =>
                {
                    // 实参是注册表那侧的 `object` 形状（字典／列表／标量），不是 `JsonObject`：
                    // 模型给的 JSON 文本在调度器里已经过了一次换向（`C322`）。
                    var text = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(input)["text"];
                    return Task.FromResult<object?>($"echo: {text}");
                },
            }),
            stack.Ctx);
    }

    /// <summary>让一次 <c>assistant/attempt</c> 的 append 被拒的消息解释器。</summary>
    /// <remarks>
    /// <b>它替的是上游那句 <c>Object.defineProperty(session, 'append', …)</c>。</b> 本仓的
    /// <see cref="Session"/> 没有可替换的 append，但"生成一条事件"这件事本身是可以被拒的：
    /// 折叠器在事件进日志之前会问一遍为这个类型注册的解释器，它抛就是"这次 append 被拒"。
    /// 于是这一格判的仍然是**结算被拒之后驱动器做了什么**，不是替身做了什么。
    /// </remarks>
    private sealed class RejectingSettlementProjection(Exception failure) : ISessionMessageProjection
    {
        /// <summary>只有 <c>assistant/attempt</c> 走这条路：它是"这次尝试没留下可见消息"的那条结算。</summary>
        public string Type => SessionEventTypes.AssistantAttempt;

        /// <summary>拒绝这次结算。</summary>
        /// <param name="_">候选事件（不用）。</param>
        /// <param name="__">折叠前的历史（不用）。</param>
        /// <returns>永不返回。</returns>
        public IReadOnlyDictionary<SessionSeq, Message> Project(
            SessionEvent _,
            SessionMessageProjectionContext __) => throw failure;
    }

    /// <summary>一条脚本化的适配器（上游 <c>tests/mock-adapter.ts</c>）。</summary>
    /// <remarks>
    /// <para>
    /// <b>脚本按趟逐次消费，用完了沿用最后一条。</b> 上游那个 <c>MockAdapter</c> 就是这个语义，
    /// 判据依赖它（<c>['hang', textResponse(...)]</c> 意思是"第一趟挂住、往后正常"）。
    /// </para>
    /// <para>
    /// <b>失败用"脚本委托自己抛"表达。</b> 上游写的是 <c>() =&gt; { throw new LlmError(...) }</c>；
    /// 本仓的委托在第一次 <c>MoveNextAsync</c> 时抛，运行时把它收敛成终态失败 chunk
    /// ——与上游 <c>llm.stream()</c> 的行为一致。
    /// </para>
    /// </remarks>
    private sealed class MockAdapter : LlmAdapter
    {
        private readonly IReadOnlyList<Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>> _script;
        private int _calls;

        private MockAdapter(IReadOnlyList<Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>> script) =>
            _script = script;

        /// <summary>它收到的每一次请求。</summary>
        public List<GenerateOptions> Requests { get; } = [];

        /// <summary>造一个逐次消费脚本的适配器。</summary>
        /// <param name="script">每一趟的行为。</param>
        /// <returns>适配器。</returns>
        public static MockAdapter Scripted(
            params Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>[] script)
        {
            ArgumentNullException.ThrowIfNull(script);
            if (script.Length == 0)
            {
                throw new ArgumentException("a scripted adapter needs at least one step", nameof(script));
            }

            return new MockAdapter(script);
        }

        /// <summary>正常说一句话（上游 <c>textResponse</c>）。</summary>
        /// <param name="text">说的话。</param>
        /// <returns>脚本。</returns>
        public static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Text(string text) =>
            _ => Yield(
            [
                new BlockStartChunk(0, "text"),
                new TextDeltaChunk(0, text),
                new BlockEndChunk(0, new TextBlock(text)),
                new UsageChunk(new TokenUsage(10, text.Length)),
                new FinishChunk(StopFinish.Instance),
            ]);

        /// <summary>被输出上限截断（上游 <c>maxTokensResponse</c>）。</summary>
        /// <param name="text">截断前说的话。</param>
        /// <returns>脚本。</returns>
        public static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> MaxTokens(string text) =>
            _ => Yield(
            [
                new BlockStartChunk(0, "text"),
                new TextDeltaChunk(0, text),
                new BlockEndChunk(0, new TextBlock(text)),
                new UsageChunk(new TokenUsage(10, text.Length)),
                new FinishChunk(MaxTokensFinish.Instance),
            ]);

        /// <summary>要一次工具调用（上游 <c>toolCallResponse</c>）。</summary>
        /// <param name="rawCallId">调用 id。</param>
        /// <param name="name">工具名。</param>
        /// <param name="argumentsJson">参数 JSON。</param>
        /// <param name="text">调用之前说的话。</param>
        /// <returns>脚本。</returns>
        public static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> ToolCall(
            string rawCallId,
            string name,
            string argumentsJson,
            string? text = null) =>
            _ =>
            {
                var callId = new ToolCallId(rawCallId);
                var chunks = new List<StreamChunk>();
                var index = 0;
                if (text is not null)
                {
                    chunks.Add(new BlockStartChunk(0, "text"));
                    chunks.Add(new TextDeltaChunk(0, text));
                    chunks.Add(new BlockEndChunk(0, new TextBlock(text)));
                    index = 1;
                }

                // 参数分两段交付：上游那个 mock 也这么做，它保证装配器真的在拼增量。
                chunks.Add(new BlockStartChunk(index, "tool-call"));
                chunks.Add(new ToolCallDeltaChunk(index, callId, name, argumentsJson[..5]));
                chunks.Add(new ToolCallDeltaChunk(index, callId, null, argumentsJson[5..]));
                chunks.Add(new BlockEndChunk(index, new ToolCallBlock(callId, name, argumentsJson)));
                chunks.Add(new UsageChunk(new TokenUsage(10, 5)));
                chunks.Add(new FinishChunk(ToolCallsFinish.Instance));
                return Yield([.. chunks]);
            };

        /// <summary>直接失败（上游那个 <c>() =&gt; { throw new LlmError(...) }</c>）。</summary>
        /// <param name="message">失败摘要。</param>
        /// <param name="code">稳定机器码。</param>
        /// <returns>脚本。</returns>
        public static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Fail(string message, string code) =>
            _ => throw new LlmError(message, code);

        /// <summary>给定一批 chunk。</summary>
        /// <param name="chunks">这一趟要交付的 chunk。</param>
        /// <returns>脚本。</returns>
        public static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(params StreamChunk[] chunks) =>
            _ => Yield(chunks);

        /// <summary>交付一段前缀，然后挂到被中止（上游 <c>hangAfter</c>）。</summary>
        /// <param name="prefix">挂住之前交付的 chunk。</param>
        /// <returns>脚本。</returns>
        public static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> HangAfter(StreamChunk[] prefix) =>
            options => HangAfterAsync(prefix, options);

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

        private static async IAsyncEnumerable<StreamChunk> Yield(StreamChunk[] chunks)
        {
            foreach (var chunk in chunks)
            {
                yield return chunk;
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }

        private static async IAsyncEnumerable<StreamChunk> HangAfterAsync(
            StreamChunk[] prefix,
            GenerateOptions options)
        {
            foreach (var chunk in prefix)
            {
                yield return chunk;
            }

            await Task.Delay(Timeout.Infinite, options.Signal).ConfigureAwait(false);
        }
    }
}
