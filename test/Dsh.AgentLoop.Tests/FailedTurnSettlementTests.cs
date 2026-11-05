namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// 失败回合仍要收口的三条（上游 <c>packages/core/agent-loop/tests/coverage-edges.spec.ts</c>
/// 的 <c>:173</c>／<c>:431</c>／<c>:329</c>，三条一比一）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片。</b> §256 之后 <c>coverage-edges.spec.ts</c> 余 15 条，逐条量行号归属与夹具后
/// 排除四类：① <b>JS 特有形状</b>——<c>:116</c> 抛裸字符串且 <c>toBe</c> 引用相等、
/// <c>:148</c> 抛普通对象且期望 <c>'[object Object]'</c>，CLR 只能 <c>throw</c>
/// <see cref="Exception"/>，结构上不可表达；② <b>本仓结构上恒真</b>——<c>:515</c> 的
/// 「<c>step/end</c> 恰好一条」与 <c>:350</c> 的「两次 step-close 尝试都被拒」，本仓
/// <c>ReactLoopAgent</c> 只有 <b>一个</b> <c>StepEndEvent</c> append 点（<c>finally</c> 里），
/// 既没有第二道守卫也没有第二次尝试，判了也是死断言；③ <b>既有同族判据</b>——
/// <c>:254</c>／<c>:275</c>／<c>:300</c> 与 <c>StepStreamingTests</c> 的
/// <c>LetsCancellationWinOverARetryAction</c>／<c>DoesNotOfferMiddlewareFailuresToRequestRecovery</c>
/// 同族；④ <b>本仓没有那条 live 通道</b>——<c>:404</c> 要 <c>turn/end</c> append 被拒时
/// 仍发 <c>agent/error</c>，而本仓 <c>agent/error</c> 只在 <c>StepAsync</c> 的 <c>catch</c>
/// 里由 <c>ThrowError</c> 发，<c>finally</c> 里的 append 被 veto 后异常会被
/// <c>KickAsync</c> 的 <c>catch</c> 直接吞掉 ⇒ 那一格结构上不成立。
/// 取剩下的这三条：它们同属「<b>失败之后回合仍要收口</b>」一族 —— coded 错误的耐久形状、
/// 恢复不给动作时的终态、前置 veto 之后 <c>whenIdle</c> 的收敛保证。
/// <c>:482</c>（直射私有 <c>turn()</c>）与 <c>:202</c>（disposed 分支）另成两族，留待后续。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① §255 的 <c>TurnBoundaryFailsafeTests.RecordsNormalizedModelErrorsOnTheTurnBoundary</c>
/// 是 <b>适配器脚本耗尽</b>（普通 <c>InvalidOperationException</c> → <c>AdapterFailures.Normalize</c>
/// → <c>UNKNOWN</c>），走的是 <c>error is LlmError llm ? llm.Failure : new LlmFailure(ErrorChain(...), Unknown)</c>
/// 的<b>右半</b>；本片 <c>:173</c> 是插件在 <c>agent/request</c> 瀑布里抛
/// <c>LlmError('server overloaded', 'RATE_LIMIT')</c>，走<b>左半</b>（本来就是
/// <c>LlmError</c> 时保留它的事实）。上游没断过的那一半正是这里。
/// ② <c>StepStreamingTests.LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses</c>
/// 判「每个失败请求都给一次 retry action」、<c>DoesNotRetryWhenTheRecoveryListenerFails</c>
/// 判「监听器自己抛错」；<c>:431</c> 是<b>第三种形状</b>：监听器正常完成但不给动作
/// （上游 <c>async () =&gt; { recoveries += 1 }</c> 返回 <c>undefined</c>）。
/// ③ <c>StepStreamingTests.PreservesTheStreamFailureWhenItsDurableSettlementIsRejected</c>
/// 判「流失败＋<c>assistant/attempt</c> 结算被拒 ⇒ 两个失败都在」；<c>:329</c> 判的是
/// <c>turn/start</c> 被 veto 之后 <c>whenIdle</c> 与 <c>status</c>，是另一个事件、另一个观察面。
/// </para>
/// <para>
/// <b>上游盲区／形状差异，逐格写明：</b> ① 无插件装载层（<c>C264</c>）⇒ 与 §237 起惯例
/// 一样直接 <c>new ReactLoopAgent(...)</c>；② <c>waitForIdle</c> 订阅 idle 边，本仓
/// <c>WhenIdleAsync()</c> 等静默（§254）；③ 上游 <c>internal/dispatch</c> 的 pre-commit veto
/// ⇒ 本仓 <c>ISessionMessageProjection</c>（<c>Session.Commit</c> 的 <c>ValidateNext</c>
/// 在 <c>_log.Add</c> <b>之前</b>，projection 按 <c>evt.Type</c> 匹配），与 §255 用的
/// post-commit <c>session/event</c> 观察者<b>不是同一道闸门</b>；
/// ④ 上游 <c>agent/request-error</c> 监听器返回 <c>undefined</c> ⇒ 本仓 waterfall 的
/// 监听器必须显式 <c>return next()</c> 落到 <c>RequestErrorAction.NoRetry</c>
/// （<c>SettleAsync</c> 对 <c>null</c> 会抛「returned null, not a RequestErrorAction」）；
/// ⑤ 上游 <c>toEqual({ message, code })</c> 只有两键 ⇒ 本仓 <c>LlmFailure</c> 的四个可选格
/// 钉成 <c>null</c>；⑥ 上游脚本委托 <c>() =&gt; { throw ... }</c> ⇒ 本仓用迭代器在
/// 第一次 <c>MoveNextAsync</c> 时抛，与 <c>StepStreamingTests.MockAdapter</c> 的口径一致。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没判的那一半）：</b> <c>:173</c> 上游把 <c>toEqual</c> 包在
/// <c>if (reason.kind === 'error')</c> 里 —— <b>reason 不是 error 时整条断言不执行，全绿</b>
/// ⇒ 本片无条件 <c>Assert.IsType&lt;ErrorTurnEnd&gt;</c>，并补 <c>agent/error</c> 载荷是同一个
/// <c>LlmError</c>、模型一次都没被调用（veto 在请求瀑布里）、状态回到 Idle。<c>:431</c> 补 <c>turn/end</c> 恰好一条、
/// 三处 <c>LlmFailure</c> 逐字段相等、状态 Idle。<c>:329</c> 补 <c>turn/start</c> 真的没进日志、
/// 模型请求一次都没发（veto 的直接后果），并用 <c>Promptly</c> 把 <c>WhenIdleAsync()</c>
/// 变成<b>真的有界</b>的等待（挂住要当失败，不能当慢）。
/// </para>
/// </remarks>
public sealed class FailedTurnSettlementTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的驱动器与它那一套服务。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Store">会话存储（T3 要挂 pre-commit projection）。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Adapter">脚本化适配器。</param>
    private sealed record DriverStack(
        Context Ctx,
        SessionStore Store,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter);

    /// <summary>装一整套驱动服务（与 §256 同形）。</summary>
    /// <param name="script">逐次消费的模型脚本。</param>
    /// <returns>装好的一套。</returns>
    private static async Task<DriverStack> StartDriverAsync(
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
        var adapter = new ScriptedAdapter(script);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        // 显式传 caller：SessionStore.Enter 只给"已发布"的会话挂 publication（§255）。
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

        return new DriverStack(ctx, store, agent, session, adapter);
    }

    /// <summary>唤醒一次，并等它收敛。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="text">这一趟说的话。</param>
    private static async Task SendAsync(DriverStack stack, string text)
    {
        stack.Agent.Followup(Message(text));
        await stack.Agent.WhenIdleAsync();
    }

    /// <summary>日志里所有事件的类型（按落盘顺序）。</summary>
    /// <param name="session">会话。</param>
    /// <returns>类型序列。</returns>
    private static List<string> Types(Session session) =>
        session.SnapshotEvents().Select(entry => entry.Type).ToList();

    /// <summary>让"挂住"变成一条失败的断言，而不是等到整轮超时。</summary>
    /// <param name="task">要等的事。</param>
    private static async Task Promptly(Task task)
    {
        var winner = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(task, winner);
        await task;
    }

    /// <summary>订阅 <c>agent/error</c>，只收这个代理的那一条。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="errors">收集到的异常。</param>
    private static void ObserveErrors(DriverStack stack, List<Exception> errors) =>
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

    /// <summary>上游 <c>textResponse(text)</c> 的等价物。</summary>
    /// <param name="text">文本。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> TextScript(string text) =>
        Chunks(
            new BlockStartChunk(0, "text"),
            new TextDeltaChunk(0, text),
            new BlockEndChunk(0, new TextBlock(text)),
            new FinishChunk(StopFinish.Instance));

    /// <summary>上游脚本委托 <c>() =&gt; { throw new LlmError(...) }</c> 的等价物。</summary>
    /// <remarks>
    /// 同步抛在 <c>ScriptedAdapter.StreamAsync</c> 的迭代器体里，与 §255 的
    /// <c>script exhausted</c> 同形；运行时在第一次 <c>MoveNextAsync</c> 收到它，
    /// 再收敛成终态失败 chunk。写成「async iterator 里只 throw 不 yield」会
    /// <c>CS8419</c>。
    /// </remarks>
    /// <param name="error">要抛的结构化失败。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Throws(LlmError error) =>
        _ => throw error;

    /// <summary>给定一批 chunk，逐字照上游 <c>MockAdapter</c> 的流式脚本。</summary>
    /// <param name="chunks">这一趟要交付的 chunk。</param>
    /// <returns>适配器脚本的一趟。</returns>
    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    /// <summary>逐字判上游 <c>toEqual({ message, code })</c>：本仓多出来的四格必须是空的。</summary>
    /// <param name="failure">耐久失败。</param>
    /// <param name="message">上游字面量的消息。</param>
    /// <param name="code">上游字面量的码。</param>
    private static void AssertTwoKeyFailure(LlmFailure failure, string message, string code)
    {
        Assert.Equal(message, failure.Message);
        Assert.Equal(code, failure.Code);
        Assert.Null(failure.Status);
        Assert.Null(failure.ProviderRetryAfterMs);
        Assert.Null(failure.RequestId);
        Assert.Null(failure.OffloadImages);
    }

    /// <summary>上游 <c>:173</c>：插件抛的 coded <c>LlmError</c> 原样落到耐久 <c>turn/end</c>。</summary>
    /// <remarks>
    /// 上游只判 <c>turnEnd</c> 存在，并把 <c>toEqual({ message, code })</c> 包在
    /// <c>if (reason.kind === 'error')</c> 里 ⇒ <b>reason 不是 error 时整条断言不执行</b>。
    /// 本片无条件判 <c>ErrorTurnEnd</c>，再补 live 载荷、「模型一次都没被调用」与状态三格。
    /// </remarks>
    [Fact]
    public async Task RendersACodedErrorThrownFromAPlugin()
    {
        var stack = await StartDriverAsync(TextScript("turn 1"));

        var threw = 0;
        _ = stack.Ctx.On(AgentEventNames.Request, args =>
        {
            if (Interlocked.Exchange(ref threw, 1) == 0)
            {
                throw new LlmError("server overloaded", "RATE_LIMIT");
            }

            var next = (Func<object?>)args[^1]!;
            return next();
        });

        var errors = new List<Exception>();
        ObserveErrors(stack, errors);

        await SendAsync(stack, "go");

        // 上游 `expect(turnEnd).toBeDefined()` + 条件里的 `toEqual({ message, code })`。
        var end = Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        var reason = Assert.IsType<ErrorTurnEnd>(end.Reason);
        AssertTwoKeyFailure(reason.Error, "server overloaded", "RATE_LIMIT");

        // 判据补格：插件真的抛过一次、live 与耐久是同一个失败、状态收敛。
        // ⚠️ 上游脚本 `textResponse('turn 1')` 从来没被消费：监听器是在
        // `agent/request` 瀑布里抛的，模型请求一次都没发出。
        Assert.Equal(1, Volatile.Read(ref threw));
        Assert.Empty(stack.Adapter.Requests);
        var live = Assert.IsType<LlmError>(Assert.Single(errors));
        Assert.Equal(reason.Error, live.Failure);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>上游 <c>:431</c>：恢复监听器正常完成但不给动作 ⇒ 失败回合保持终态、不重试。</summary>
    /// <remarks>
    /// 上游三格：<c>recoveries === 1</c>、<c>requests.length === 1</c>、
    /// <c>turn/end.reason.kind === 'error'</c>。本片补耐久 <c>LlmFailure</c> 的两键、
    /// <c>agent/error</c> 与耐久是同一个失败、<c>turn/end</c> 恰好一条、状态 Idle。
    /// </remarks>
    [Fact]
    public async Task ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal()
    {
        var stack = await StartDriverAsync(Throws(new LlmError("down", "SERVICE_UNAVAILABLE")));

        var recoveries = 0;
        _ = stack.Ctx.On(AgentEventNames.RequestError, args =>
        {
            Interlocked.Increment(ref recoveries);

            // 上游监听器返回 `undefined`（没有动作）；本仓 waterfall 必须显式把 `next()`
            // 交出去，才会落到最内层的 RequestErrorAction.NoRetry。
            var next = (Func<object?>)args[^1]!;
            return next();
        });

        var errors = new List<Exception>();
        ObserveErrors(stack, errors);

        await SendAsync(stack, "go");

        // 上游 `expect(recoveries).toBe(1)` / `expect(adapter.requests).toHaveLength(1)`。
        Assert.Equal(1, Volatile.Read(ref recoveries));
        Assert.Single(stack.Adapter.Requests);

        // 上游 `end?.type === 'turn/end' && end.data.reason.kind` → 'error'。
        var end = Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        var reason = Assert.IsType<ErrorTurnEnd>(end.Reason);
        AssertTwoKeyFailure(reason.Error, "down", "SERVICE_UNAVAILABLE");

        // 判据补格。
        var live = Assert.IsType<LlmError>(Assert.Single(errors));
        Assert.Equal(reason.Error, live.Failure);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>上游 <c>:329</c>：<c>turn/start</c> 被拒时，等着的 <c>whenIdle</c> 仍会收敛。</summary>
    /// <remarks>
    /// 上游判 <c>whenIdle()</c> resolves 与 <c>status === 'idle'</c>。本片补
    /// <c>turn/start</c> 真的没进日志、模型一次都没被调用（pre-commit veto 的直接后果），
    /// 并把等待收成有界的 <c>Promptly</c> —— 挂住必须当失败，不能当慢。
    /// </remarks>
    [Fact]
    public async Task WhenIdleResolvesForAWaiterWhoseAwaitedRunFails()
    {
        var stack = await StartDriverAsync(TextScript("unused"));

        var vetoed = 0;
        _ = stack.Store.RegisterMessageProjection(
            new RejectingProjection(
                SessionEventTypes.TurnStart,
                () =>
                {
                    Interlocked.Increment(ref vetoed);
                    return new InvalidOperationException("veto turn start while a waiter is pending");
                }),
            stack.Ctx);

        stack.Agent.Followup(Message("go"));

        // 上游 `await expect(agent.whenIdle()).resolves.toBeUndefined()`。
        await Promptly(stack.Agent.WhenIdleAsync());

        // 上游 `expect(agent.status).toBe('idle')`。
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);

        // 判据补格：veto 真的发生在 turn/start 上，而且发生在任何模型请求之前。
        Assert.Equal(1, Volatile.Read(ref vetoed));
        Assert.DoesNotContain(SessionEventTypes.TurnStart, Types(stack.Session));
        Assert.Empty(stack.Adapter.Requests);
    }

    /// <summary>逐次消费脚本的适配器（与 §256 同形）。</summary>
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
        internal static async IAsyncEnumerable<StreamChunk> Yield(StreamChunk[] chunks)
        {
            foreach (var chunk in chunks)
            {
                yield return chunk;
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }
    }

    /// <summary>上游 <c>internal/dispatch</c> 里那道 pre-commit veto 的等价物。</summary>
    /// <remarks>
    /// <c>Session.Commit</c> 先 <c>ValidateNext(evt)</c> 再 <c>_log.Add(evt)</c>；
    /// <c>SurfaceFold</c> 按 <c>projection.Type == evt.Type</c> 匹配并在这里调用
    /// <c>Project</c>，于是抛它等于「这一次 append 被拒」。
    /// </remarks>
    private sealed class RejectingProjection(string type, Func<Exception> failure) : ISessionMessageProjection
    {
        /// <inheritdoc />
        public string Type => type;

        /// <inheritdoc />
        public IReadOnlyDictionary<SessionSeq, Message> Project(
            SessionEvent evt,
            SessionMessageProjectionContext context) => throw failure();
    }
}
