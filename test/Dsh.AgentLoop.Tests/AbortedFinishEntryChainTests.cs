namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 差异账 <c>C357</c> 的行为判据欠账：适配器**真的抛出**一个中止，经
/// <c>LlmRuntime.AdapterStream</c> 收敛成 <c>FinishChunk(AbortedFinish)</c>，
/// 再经 <c>ReactLoopAgent.StepAsync</c> 的 <c>FinishFailureOf</c> 落到
/// <c>ErrorTurnEnd(ABORTED)</c> 的那条**完整入口链**（上游
/// <c>contract-regressions.spec.ts :807</c> 的 <c>finish { kind: 'aborted' }</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片（§198 第三十三次回头重判，差异账 <c>gap</c> 逐格复核第五片）。</b>
/// <c>C357</c> 的 <c>decision</c> 同时留着两句已被证伪的旧话：
/// 「删掉它没有任何判据变红（<c>mut_step_streaming.py</c> 的 M10）」与
/// 「『一个没被取消的流报 aborted』这种情形在本仓的适配器集合里构造不出来」。
/// 前者早在 roadmap §36480 就被改记（<c>FinishErrorTurnEndTests</c> 已把
/// 「finish 叫 aborted 不等于回合终局叫 aborted」逐格判过），后者被
/// <c>Dsh.Llm.Tests/AdapterStreamTests.cs</c> 的
/// <c>Stream_WhenTheAdapterReportsAborted_ShouldYieldAnAbortedFinishEvenWithoutACancelledToken</c>
/// 直接推翻 —— 那正是「没被取消的流报 aborted」。<c>differences.jsonl</c> 却仍停在旧句，
/// 与 roadmap 自相矛盾 ⇒ 按「账本自相矛盾 ＝ 选片信号」回头重判它压住的这一族。
/// </para>
/// <para>
/// <b>⚠️ 判重逐一点名（判据单位＝观察点，不是字段名）。</b>
/// ① <c>AdapterStreamTests</c> 那两条是**边界单元**判据：直接跑
/// <c>LlmRuntime.StreamAsync</c> 收 chunks，从不进 <c>ReactLoopAgent.StepAsync</c>；
/// ② <c>FinishErrorTurnEndTests.AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted</c>
/// 的夹具是 <c>ScriptedAdapter.Yield(new FinishChunk(new AbortedFinish(...)))</c>
/// —— **直接喂终态 chunk**，绕过 <c>AdapterFailureChunk</c>；
/// ③ 同文件另两条（<c>:768</c>／<c>:825</c>）判的是五格／两键
/// <c>LlmFailure</c>，同样是直接喂 chunk；
/// ④ <c>LateRetryCancellationTests</c> 判「取消赢过重发」，脚本抛的是
/// <c>LlmError("busy", "RATE_LIMIT")</c> ⇒ 走 <c>ErrorFinish</c> 那一臂，
/// 既不判 <c>AbortedFinish</c> 也不判边界收敛出的终态形状；
/// ⑤ <c>AdapterStreamTests.Stream_WhenAWaterfallListenerWraps…</c> 用
/// <c>llm/stream</c> 瀑布判「前缀透传」，不是在真入口链上观察终态 chunk。
/// <b>探针实测</b>：适配器真抛 <c>LlmError(ABORTED)</c> 与直接喂
/// <c>AbortedFinish</c> chunk 在所有既有观察面上**逐字同形** —— 这恰恰说明
/// ② 那一族证明不了边界那一格（「单元判据 ≠ 入口判据」又中一次）。
/// </para>
/// <para>
/// <b>本片把三个新的观察点钉死：</b>
/// ① 边界收敛出的 <c>FinishChunk</c> 具体 reason 类型（用
/// <c>llm/stream</c> 瀑布的 <c>next()</c> 包一层透传观察，
/// <b>不短路适配器</b>）；② 「没被取消的流」逐字钉
/// <c>GenerateOptions.Signal.IsCancellationRequested == false</c> 与
/// <c>AgentRequestErrorPayload.Signal</c> 这枚活令牌在取消档翻成 <c>true</c> 的动作后果；
/// ③ 同一个 <c>AbortedFinish</c> 在瀑布里取消时改落
/// <c>AbortedTurnEnd(UserAgentCancel)</c>，并配「不取消」与「健康完成」两条正对照。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）。</b>
/// 上游 <c>llm.stream()</c> 的实现可以把中止**抛**出去，那条路走 <c>step()</c> 的
/// <c>catch</c>；本仓 <c>LlmRuntime.AdapterStream</c> 把三段失败统一收敛成一个终态
/// <c>FinishChunk</c>，于是同一个「适配器报中止」在本仓走
/// <c>FinishFailureOf</c> ⇒ <c>ErrorTurnEnd(ABORTED)</c>。
/// 到达路径与终局语义仍不同 ⇒ <c>C357</c> **保持 <c>gap</c>**，
/// 本片只收口「没有人判过这条入口链」的欠账，不虚报形状一比一。
/// 期望值一律抄上游字面量（<c>'model stream aborted'</c>／<c>'ABORTED'</c>／
/// <c>'UNKNOWN'</c>），构造适配器时才用本仓常量。
/// </para>
/// </remarks>
public sealed class AbortedFinishEntryChainTests
{
    /// <summary>上游 <c>:807</c> 的 <c>error.message</c> 字面量。</summary>
    private const string AbortText = "model stream aborted";

    /// <summary>本片造的传输失败档，用于两臂对比。</summary>
    private const string TransportText = "wire is down";

    /// <summary>上游 <c>:807</c> 的 <c>error.code</c> 字面量。</summary>
    private const string AbortCode = "ABORTED";

    /// <summary>上游 <c>:825</c> 的兜底码字面量。</summary>
    private const string UnknownCode = "UNKNOWN";

    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的驱动器与它那一套服务。</summary>
    private sealed record Stack(Context Ctx, ReactLoopAgent Agent, Session Session, EntryAdapter Adapter);

    /// <summary>一趟跑完之后所有观察面收下的事实。</summary>
    private sealed record Observed(
        Stack Stack,
        List<StreamChunk> Chunks,
        List<AgentErrorPayload> Errors,
        List<AgentRequestErrorPayload> RequestErrors,
        List<TurnEndReason> Reasons);

    /// <summary>装一整套驱动服务（与 <c>FinishErrorTurnEndTests</c> 同形，但适配器能真抛）。</summary>
    private static async Task<Stack> StartAsync(
        params Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>[] script)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));
        var projections = Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));
        _ = projections.Register(InboxProjectionUnit.Instance);
        _ = projections.Register(TurnBoundaryProjectionUnit.Instance);

        var prompt = new SystemPrompt(ctx, new SystemPromptConfig());
        var adapter = new EntryAdapter(script);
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
            prompt);

        return new Stack(ctx, agent, session, adapter);
    }

    /// <summary>适配器在 dispatch 那一段抛出（不是交出终态 chunk）。</summary>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Throw(Exception error) =>
        _ => throw error;

    /// <summary>一趟健康的 <c>stop</c>：成功路径正对照。</summary>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Healthy() =>
        _ => Yield(
            new BlockStartChunk(0, ContentBlockTypes.Text),
            new TextDeltaChunk(0, "hello"),
            new BlockEndChunk(0, new TextBlock("hello")),
            new FinishChunk(StopFinish.Instance));

    private static async IAsyncEnumerable<StreamChunk> Yield(params StreamChunk[] chunks)
    {
        foreach (var chunk in chunks)
        {
            yield return chunk;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <summary>把 <c>llm/stream</c> 瀑布最内层那条流逐条透传，同时记下每一块。</summary>
    private static async IAsyncEnumerable<StreamChunk> Spy(
        IAsyncEnumerable<StreamChunk> inner,
        List<StreamChunk> seen)
    {
        await foreach (var chunk in inner.ConfigureAwait(false))
        {
            lock (seen)
            {
                seen.Add(chunk);
            }

            yield return chunk;
        }
    }

    /// <summary>跑一趟，把所有观察面收回来。</summary>
    /// <param name="script">这趟适配器脚本。</param>
    /// <param name="cancel">是否在 <c>agent/request-error</c> 瀑布里取消。</param>
    private static async Task<Observed> RunAsync(
        Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> script,
        bool cancel)
    {
        var stack = await StartAsync(script);
        var chunks = new List<StreamChunk>();
        _ = stack.Ctx.On(LlmRuntime.StreamEvent, args =>
        {
            var next = (Func<object?>)args[^1]!;
            var inner = (IAsyncEnumerable<StreamChunk>)next()!;
            return Spy(inner, chunks);
        });

        var errors = new List<AgentErrorPayload>();
        _ = stack.Ctx.On(AgentEventNames.Error, args =>
        {
            lock (errors)
            {
                errors.Add((AgentErrorPayload)args[0]!);
            }

            return null;
        });

        var requestErrors = new List<AgentRequestErrorPayload>();
        _ = stack.Ctx.On(AgentEventNames.RequestError, args =>
        {
            var payload = Assert.IsType<AgentRequestErrorPayload>(args[0]);
            var next = (Func<object?>)args[^1]!;
            _ = next();
            lock (requestErrors)
            {
                requestErrors.Add(payload);
            }

            if (cancel)
            {
                payload.Agent.Cancel(new UserAgentCancel());
            }

            return RequestErrorAction.NoRetry;
        });

        var reasons = new List<TurnEndReason>();
        _ = stack.Ctx.On(SessionStore.EventEvent, args =>
        {
            if (args[1] is TurnEndEvent end)
            {
                lock (reasons)
                {
                    reasons.Add(end.Reason);
                }
            }

            return null;
        });

        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();
        return new Observed(stack, chunks, errors, requestErrors, reasons);
    }

    /// <summary>日志里所有事件的类型（按落盘顺序）。</summary>
    private static List<string> Types(Session session) =>
        [.. session.SnapshotEvents().Select(entry => entry.Type)];

    /// <summary>一条终态 chunk 的 reason。</summary>
    private static FinishReason OnlyFinish(Observed observed) =>
        Assert.IsType<FinishChunk>(Assert.Single(observed.Chunks)).Reason;

    /// <summary>耐久 <c>turn/end</c> 的那条终局。</summary>
    private static TurnEndReason OnlyDurableEnd(Observed observed) =>
        Assert.Single(observed.Stack.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason;

    /// <summary>
    /// 上游 <c>:807</c> 的真入口版：适配器抛 <c>ABORTED</c> 且信号未取消，
    /// 边界收敛成 <c>AbortedFinish</c>，逐格穿过 <c>FinishFailureOf</c> 到耐久终局。
    /// </summary>
    [Fact]
    public async Task AnAdapterReportedAbortWithoutACancelledSignalEndsTheTurnAsACodedError()
    {
        var observed = await RunAsync(
            Throw(new LlmError(AbortText, LlmErrorCodes.Aborted)),
            cancel: false);

        // 「没被取消的流」：请求上的令牌与瀑布载荷里的快照都逐字钉住。
        Assert.False(Assert.Single(observed.Stack.Adapter.Requests).Signal.IsCancellationRequested);

        // 边界那一格：AdapterFailureChunk 认码不认令牌，造出的是 AbortedFinish 而不是 ErrorFinish。
        var aborted = Assert.IsType<AbortedFinish>(OnlyFinish(observed));
        Assert.Equal(AbortText, aborted.Failure.Message);
        Assert.Equal(AbortCode, aborted.Failure.Code);

        // FinishFailureOf 真的跑过：agent/request-error 恰好一条，载荷就是那条 failure。
        var requestError = Assert.Single(observed.RequestErrors);
        Assert.Equal(AbortText, requestError.Failure.Message);
        Assert.Equal(AbortCode, requestError.Failure.Code);
        Assert.False(requestError.Signal.IsCancellationRequested);

        // 最内层 NoRetry 把失败原样抛出去：上游 `error: unknown`，本仓是 LlmError。
        var error = Assert.IsType<LlmError>(Assert.Single(observed.Errors).Error);
        Assert.Equal(AbortText, error.Message);
        Assert.Equal(AbortCode, error.Code);

        // live 与耐久两处终局，且「finish 叫 aborted」不等于「回合终局叫 aborted」。
        var live = Assert.IsType<ErrorTurnEnd>(Assert.Single(observed.Reasons));
        Assert.Equal(AbortText, live.Error.Message);
        Assert.Equal(AbortCode, live.Error.Code);
        var durable = Assert.IsType<ErrorTurnEnd>(OnlyDurableEnd(observed));
        Assert.Equal(live.Error, durable.Error);
        Assert.Equal(requestError.Failure, durable.Error);

        // 补格：一次尝试、零助手消息、请求恰好一次、状态 Idle（否定断言的正对照见 T3）。
        var types = Types(observed.Stack.Session);
        Assert.Contains("assistant/attempt", types);
        Assert.DoesNotContain("assistant/message", types);
        Assert.Single(observed.Stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, observed.Stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>agent.ts:506</c> 把 <c>error</c> 与 <c>aborted</c> 合在同一分支：
    /// 两档都收敛成一条终态 chunk、都以 <c>ErrorTurnEnd</c> 收口，
    /// 但边界形状与两键 <c>LlmFailure</c> 逐字不同、不许被抹平。
    /// </summary>
    [Fact]
    public async Task BothFinishArmsReachTheSameErrorTurnEndButKeepTheirBoundaryShapes()
    {
        var aborted = await RunAsync(
            Throw(new LlmError(AbortText, LlmErrorCodes.Aborted)),
            cancel: false);
        var transport = await RunAsync(
            Throw(new InvalidOperationException(TransportText)),
            cancel: false);

        // 两档的边界形状（属性组合 ≠ 固定单点：必须各自跑完再对比）。
        Assert.IsType<AbortedFinish>(OnlyFinish(aborted));
        Assert.IsType<ErrorFinish>(OnlyFinish(transport));

        // 上游 `:807`／`:825` 都判 reasons；本仓补 live、耐久、瀑布载荷、请求数。
        var a = Assert.IsType<ErrorTurnEnd>(Assert.Single(aborted.Reasons));
        var b = Assert.IsType<ErrorTurnEnd>(Assert.Single(transport.Reasons));
        Assert.Equal(AbortText, a.Error.Message);
        Assert.Equal(AbortCode, a.Error.Code);
        Assert.Equal(TransportText, b.Error.Message);
        Assert.Equal(UnknownCode, b.Error.Code);
        Assert.NotEqual(a.Error.Code, b.Error.Code);
        Assert.NotEqual(a.Error.Message, b.Error.Message);

        Assert.Equal(a.Error, Assert.Single(aborted.RequestErrors).Failure);
        Assert.Equal(b.Error, Assert.Single(transport.RequestErrors).Failure);
        Assert.Equal(a.Error, Assert.IsType<ErrorTurnEnd>(OnlyDurableEnd(aborted)).Error);
        Assert.Equal(b.Error, Assert.IsType<ErrorTurnEnd>(OnlyDurableEnd(transport)).Error);

        // 最内层 NoRetry 没有被当成「普通异常要重试」：两档都恰好一条请求。
        Assert.Single(aborted.Stack.Adapter.Requests);
        Assert.Single(transport.Stack.Adapter.Requests);
        Assert.Empty(aborted.Stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());
        Assert.Empty(transport.Stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());
        Assert.Equal(AgentStatus.Idle, aborted.Stack.Agent.Status);
        Assert.Equal(AgentStatus.Idle, transport.Stack.Agent.Status);
    }

    /// <summary>
    /// 同一条 <c>AbortedFinish</c>：瀑布里取消 ⇒ <c>AbortedTurnEnd(UserAgentCancel)</c>；
    /// 不取消 ⇒ <c>ErrorTurnEnd(ABORTED)</c>；健康 <c>stop</c> ⇒ <c>CompletedTurnEnd</c>。
    /// 三档逐位对比，既给否定断言配成功路径正对照，也排除「整条循环被废掉」的假绿。
    /// </summary>
    [Fact]
    public async Task CancellingInTheWaterfallRoutesTheSameAbortedFinishIntoAnAbortedTurnEnd()
    {
        var cancelled = await RunAsync(
            Throw(new LlmError(AbortText, LlmErrorCodes.Aborted)),
            cancel: true);
        var plain = await RunAsync(
            Throw(new LlmError(AbortText, LlmErrorCodes.Aborted)),
            cancel: false);
        var healthy = await RunAsync(Healthy(), cancel: false);

        // 两档真入口都收敛出同一条 AbortedFinish；健康档是 stop。
        Assert.IsType<AbortedFinish>(OnlyFinish(cancelled));
        Assert.IsType<AbortedFinish>(OnlyFinish(plain));
        Assert.IsType<StopFinish>(
            Assert.IsType<FinishChunk>(Assert.Single(
                healthy.Chunks,
                chunk => chunk is FinishChunk)).Reason);

        // 终局三档逐位：取消的那一档不再走 error 收口。
        var c = Assert.Single(cancelled.Reasons);
        var p = Assert.Single(plain.Reasons);
        var h = Assert.Single(healthy.Reasons);
        Assert.IsType<UserAgentCancel>(Assert.IsType<AbortedTurnEnd>(c).Reason);
        Assert.Equal(AbortCode, Assert.IsType<ErrorTurnEnd>(p).Error.Code);
        Assert.IsType<CompletedTurnEnd>(h);
        Assert.IsType<AbortedTurnEnd>(OnlyDurableEnd(cancelled));
        Assert.IsType<ErrorTurnEnd>(OnlyDurableEnd(plain));
        Assert.IsType<CompletedTurnEnd>(OnlyDurableEnd(healthy));

        // 「取消档零 agent/error」的正对照：不取消档恰好一条，健康档零条。
        Assert.Empty(cancelled.Errors);
        Assert.Single(plain.Errors);
        Assert.Empty(healthy.Errors);

        // FinishFailureOf 那一臂在取消档也跑过；健康档根本不进恢复瀑布。
        Assert.Single(cancelled.RequestErrors);
        Assert.Single(plain.RequestErrors);
        Assert.Empty(healthy.RequestErrors);

        // ⚠️ 载荷里的 Signal 是**活的** CancellationToken，不是取消那一刻的布尔快照：
        // 监听器内（Cancel 之前）读到 False，回合收敛之后再读已经是 True。
        // 按实测钉这个动作后果，不照抄探针里那一行中间态。
        Assert.True(Assert.Single(cancelled.RequestErrors).Signal.IsCancellationRequested);

        // 取消发生在瀑布内部：请求的活令牌翻了，不取消档与健康档都没翻。
        Assert.True(Assert.Single(cancelled.Stack.Adapter.Requests).Signal.IsCancellationRequested);
        Assert.False(Assert.Single(plain.Stack.Adapter.Requests).Signal.IsCancellationRequested);
        Assert.False(Assert.Single(healthy.Stack.Adapter.Requests).Signal.IsCancellationRequested);

        // 成功路径正对照：健康档真的合成了一条助手消息，循环没被废掉。
        Assert.Single(healthy.Stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());
        Assert.Empty(cancelled.Stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());
        Assert.Equal(AgentStatus.Idle, cancelled.Stack.Agent.Status);
        Assert.Equal(AgentStatus.Idle, healthy.Stack.Agent.Status);
    }

    /// <summary>真入口链上的脚本化适配器：脚本在 dispatch 段同步抛出时由边界收敛。</summary>
    private sealed class EntryAdapter(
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
    }
}
