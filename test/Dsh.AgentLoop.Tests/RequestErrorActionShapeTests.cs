namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// `agent/request-error` 瀑布的封闭两态：具体 record 子类经 <c>object?</c>
/// 边界可读回、缺席被搬进类型、判定处按<b>具体类型</b>窄化。差异账 <c>C348</c>。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§198 第三十二次回头重判，差异账 <c>gap</c> 逐格复核的第四片。</b>
/// §314 之后按同一口径继续盘 30 条 <c>gap</c>。<b><c>C348</c> 的
/// <c>decision</c> 写「已接受」而 <c>status</c> 留 <c>gap</c></b>（账本自相矛盾，
/// 与 <c>C359</c>／<c>C324</c> 同款），<c>test</c> 只有
/// <c>05-roadmap.md §237</c> 并明写「判据要等『消费流 + 重试』那一片」。
/// <b>那一片早已落码</b>：B1.4 重试（§38）与 <c>StepStreamingTests</c>／
/// <c>FailedTurnSettlementTests</c>／<c>LateRetryCancellationTests</c> 的
/// 一大批 <c>AgentEventNames.RequestError</c> 行为判据都在。
/// ⇒ <b>「判据要等的那一片」过时了</b>，但按 §198「旧理由过时 ≠ 旧结论错」
/// 仍要逐格核到 <c>ReactLoopAgent</c> 的判定处。
/// </para>
/// <para>
/// <b>⚠️ 欠的那一格是类型形状，不是行为。</b>全仓 <c>test/</c> 里
/// <c>RequestErrorAction</c> 的引用全是「返回 Retry ⇒ 重发／返回 NoRetry ⇒
/// 不重发」的<b>行为判据</b>；没有一条判过
/// 「两态是 <c>NoRetryRequestErrorAction</c>／<c>RetryRequestErrorAction</c>
/// 两个 sealed record、经 <c>object?[]</c> 边界后 <c>Assert.IsType</c> 能读回、
/// <c>SettleAsync</c> 把缺席归一化成具名错误、判定处按具体类型窄化」。
/// 这正是 <c>C348</c> 的 <c>cause</c> 在论证的那件事（「联合事例过不了
/// <c>case T</c>／<c>Assert.IsType</c> 读不到」⇒ 所以本仓不用 C# 15 联合）。
/// </para>
/// <para>
/// <b>⚠️ 探针先于判据（§305），真入口四档实测</b>（临时探针插在
/// <c>FailedTurnSettlementTests</c> 复用其私有夹具，跑完按字节删除、
/// 宿主文件未进 diff）：
/// ① 监听器把 <c>RequestErrorAction.Retry</c> 装进 <c>object?</c> ⇒
/// <c>boxed=RetryRequestErrorAction</c>、<c>payload=AgentRequestErrorPayload</c>、
/// <c>requests=2 reasons=CompletedTurnEnd</c>；
/// ② 返回 <c>null</c> ⇒ <c>agent/error</c> 里是
/// <c>a waterfall listener for this agent event returned null, not a RequestErrorAction</c>，
/// 真入口照常收口不抛；
/// ③ 返回 <c>"bogus"</c> ⇒ 同一句换成 <c>returned String, not a RequestErrorAction</c>；
/// ④ 返回一个自定义 <c>sealed record CustomAction : RequestErrorAction</c> ⇒
/// <c>requests=1 reasons=ErrorTurnEnd</c>（是基类但不是 <c>RetryRequestErrorAction</c>，
/// 判定处 <c>action is not RetryRequestErrorAction</c> 把门关上）。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>StepStreamingTests</c> 的四条 <c>agent/request-error</c> 判据判的是
/// 重发次数、载荷身份与取消时序；
/// ② <c>FailedTurnSettlementTests.ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal</c>
/// 判「<c>return next()</c> 落到 NoRetry」的行为（本片把它当<b>正对照</b>，
/// 不重复报数）；
/// ③ <c>FailedTurnSettlementTests</c> 的类注释只是<b>提到</b>
/// 「<c>SettleAsync</c> 对 null 会抛」，从未断言那句文案
/// —— <b>夹具注释出现过 ≠ 观察点判过</b>；
/// ④ <c>LateRetryCancellationTests</c> 判「一边说重试一边取消」的收口；
/// ⑤ <c>PreCommitSettlementVetoTests</c>／<c>ThrownValueSettlementTests</c>
/// 判的是别的接缝上的 NoRetry。
/// ⇒ 全仓没有「具体类型 + object? 边界 + 缺席归一化 + 按类型窄化」这条链。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>{ kind: 'retry' } | undefined</c> 里「不重试」是<b>没有值</b>；
/// 本仓把它搬进类型里的 <c>NoRetryRequestErrorAction</c>（<c>what</c> 明写
/// 「本仓按要不要过 object? 边界分界」）。这不是行为差，是<b>已接受的形状选择</b>。
/// 「联合事例读不到」改钉「record 子类经 <c>object?</c> 边界后
/// <c>Assert.IsType</c> 能逐字读回」；「判定处用模式匹配的具体类型」改钉
/// 「一个长得像但具体类型不对的自定义子类不重发」。
/// 测试侧只复用既有驱动夹具，生产零改动、不新增差异号。
/// </para>
/// <para>
/// <b>⚠️ 补格（否定断言必配成功路径正对照）：</b>
/// T1 用 Retry／NoRetry 两档对比（属性组合 ≠ 固定单点），
/// 断言都写在 <c>SendAsync</c> 之后的动作后果上，不放在会被瀑布收住的监听器里；
/// T2 用 null／错类型／<c>next()</c> 三档，第三档按实测判「没有形状归一化错误、
/// 原 <c>LlmError</c> 原样收口」（失败回合本来就会发一条 <c>agent/error</c>）；
/// T3 用自定义子类／Retry 两档对比。
/// </para>
/// </remarks>
public sealed class RequestErrorActionShapeTests
{
    private const string FailureText = "down";

    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>T1：两态是具体 sealed record，经 <c>object?</c> 边界可读回，且两档行为相反。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task RetryAndNoRetryAreConcreteRecordsThatSurviveTheObjectBoundary()
    {
        // 先把类型形状钉住：两个具名值不是同一个对象，也不是同一个具体类型。
        Assert.IsType<RetryRequestErrorAction>(RequestErrorAction.Retry);
        Assert.IsType<NoRetryRequestErrorAction>(RequestErrorAction.NoRetry);
        Assert.NotSame(RequestErrorAction.Retry, RequestErrorAction.NoRetry);

        var retry = await StartDriverAsync(Throws(), TextScript("ok"));
        object? boxed = null;
        object? payload = null;
        _ = retry.Ctx.On(AgentEventNames.RequestError, args =>
        {
            payload = args[0];
            boxed = RequestErrorAction.Retry; // 显式过 object? 边界
            return boxed;
        });

        await SendAsync(retry, "go");

        // 断言写在动作后果上：监听器真的跑过、值真的读得回、真的重发并跑完。
        Assert.IsType<AgentRequestErrorPayload>(payload);
        Assert.IsType<RetryRequestErrorAction>(boxed);
        Assert.Equal(2, retry.Adapter.Requests.Count);
        Assert.IsType<CompletedTurnEnd>(
            Assert.Single(retry.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason);

        // 属性组合 ≠ 固定单点：不重试那一档只发一趟、以 error 收口。
        var noRetry = await StartDriverAsync(Throws(), TextScript("ok"));
        _ = noRetry.Ctx.On(AgentEventNames.RequestError, _ => RequestErrorAction.NoRetry);

        await SendAsync(noRetry, "go");

        Assert.Single(noRetry.Adapter.Requests);
        Assert.IsType<ErrorTurnEnd>(
            Assert.Single(noRetry.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason);
    }

    /// <summary>T2：缺席与错形状被归一化成具名错误，交出 <c>next()</c> 才是合法的不重试。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task TheWaterfallTurnsAbsenceAndWrongShapesIntoNamedErrors()
    {
        var absent = await StartDriverAsync(Throws());
        var absentErrors = new List<Exception>();
        ObserveErrors(absent, absentErrors);
        _ = absent.Ctx.On(AgentEventNames.RequestError, _ => null);

        await SendAsync(absent, "go");

        Assert.Contains(
            "returned null, not a RequestErrorAction",
            Assert.IsType<InvalidOperationException>(Assert.Single(absentErrors)).Message,
            StringComparison.Ordinal);

        var wrong = await StartDriverAsync(Throws());
        var wrongErrors = new List<Exception>();
        ObserveErrors(wrong, wrongErrors);
        _ = wrong.Ctx.On(AgentEventNames.RequestError, _ => "bogus");

        await SendAsync(wrong, "go");

        Assert.Contains(
            "returned String, not a RequestErrorAction",
            Assert.IsType<InvalidOperationException>(Assert.Single(wrongErrors)).Message,
            StringComparison.Ordinal);

        // 成功路径正对照：显式把 next() 交出去 ⇒ 落到最内层 NoRetry。
        // 按实测写形状：失败回合**本来就会**发一条 LlmError（正常收口），
        // 所以正对照不是「零 agent/error」，而是「没有形状归一化那条错误」。
        var handedOff = await StartDriverAsync(Throws());
        var handedOffErrors = new List<Exception>();
        ObserveErrors(handedOff, handedOffErrors);
        _ = handedOff.Ctx.On(AgentEventNames.RequestError, args =>
        {
            var next = (Func<object?>)args[^1]!;
            return next();
        });

        await SendAsync(handedOff, "go");

        Assert.DoesNotContain(
            handedOffErrors,
            error => error is InvalidOperationException
                && error.Message.Contains("not a RequestErrorAction", StringComparison.Ordinal));
        Assert.Equal(FailureText, Assert.IsType<LlmError>(Assert.Single(handedOffErrors)).Message);
        Assert.Single(handedOff.Adapter.Requests);
        Assert.IsType<ErrorTurnEnd>(
            Assert.Single(handedOff.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason);
    }

    /// <summary>T3：判定处按具体类型窄化 —— 是基类但不是 Retry 的动作不重发。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public async Task TheDecisionNarrowsOnTheConcreteRetryTypeNotTheBaseBrand()
    {
        var custom = new CustomAction();
        Assert.IsAssignableFrom<RequestErrorAction>(custom);
        Assert.IsNotType<RetryRequestErrorAction>(custom);

        var branded = await StartDriverAsync(Throws(), TextScript("ok"));
        _ = branded.Ctx.On(AgentEventNames.RequestError, _ => custom);

        await SendAsync(branded, "go");

        Assert.Single(branded.Adapter.Requests);
        Assert.IsType<ErrorTurnEnd>(
            Assert.Single(branded.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason);

        // 正对照：同一套夹具下，真正那个具体类型会重发并跑完。
        var retry = await StartDriverAsync(Throws(), TextScript("ok"));
        _ = retry.Ctx.On(AgentEventNames.RequestError, _ => RequestErrorAction.Retry);

        await SendAsync(retry, "go");

        Assert.Equal(2, retry.Adapter.Requests.Count);
        Assert.IsType<CompletedTurnEnd>(
            Assert.Single(retry.Session.SnapshotEvents().OfType<TurnEndEvent>()).Reason);
    }

    /// <summary>一个「长得像」的动作：是 <c>RequestErrorAction</c>，但不是 Retry。</summary>
    private sealed record CustomAction : RequestErrorAction;

    /// <summary>装好的驱动器与它那一套服务。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Store">会话存储。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Adapter">脚本化适配器。</param>
    private sealed record DriverStack(
        Context Ctx,
        SessionStore Store,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter);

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

    private static async Task SendAsync(DriverStack stack, string text)
    {
        stack.Agent.Followup(Message(text));
        await stack.Agent.WhenIdleAsync();
    }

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

    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> TextScript(string text) =>
        Chunks(
            new BlockStartChunk(0, "text"),
            new TextDeltaChunk(0, text),
            new BlockEndChunk(0, new TextBlock(text)),
            new FinishChunk(StopFinish.Instance));

    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Throws() =>
        _ => throw new LlmError(FailureText, "SERVICE_UNAVAILABLE");

    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Chunks(
        params StreamChunk[] chunks) =>
        _ => ScriptedAdapter.Yield(chunks);

    /// <summary>逐次消费脚本的适配器（与 <c>FailedTurnSettlementTests</c> 同形）。</summary>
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
}
