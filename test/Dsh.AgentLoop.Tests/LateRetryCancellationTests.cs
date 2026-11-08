namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

/// <summary>
/// 恢复瀑布跑完之后才到的取消，不许被随后返回的 retry 翻盘（上游
/// <c>packages/core/agent-loop/tests/coverage-edges.spec.ts</c> 的
/// <c>describe('request-error action edges')</c> <c>:254</c>／<c>:276</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：第十四次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// 账本 33868／34039／34221／34626 反复把 <c>:254</c>／<c>:276</c> 写成
/// 「与 <c>StepStreamingTests.LetsCancellationWinOverARetryAction</c> 既有同族」。
/// 逐格一撞才发现既有那条**只判了否定面**：监听器里
/// <c>Cancel(new UserAgentCancel()); return RequestErrorAction.Retry;</c>，
/// 断言 <c>Assert.Single(Requests)</c> 与 <c>AbortedTurnEnd</c>。
/// 于是「恢复链整体废掉、永远不重试」也全绿——它同样只发一趟、同样以 aborted 收口。
/// 按 §198「成功／默认路径要走过」「否定断言配正对照」，这一族缺的正是
/// <b>不取消时 retry 真的会再发一次请求</b>那半边；而 <c>:276</c> 比 <c>:254</c>
/// 还多一格「先 <c>await next()</c> 让恢复瀑布跑完、再取消」的路径。
/// 三条按观察点拆，<b>不虚增报数</b>（§289／§291–§296 先例）。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>StepStreamingTests.LetsCancellationWinOverARetryAction</c> 只判取消赢过 retry，
/// 没有不取消的正对照；② <c>StepStreamingTests.DoesNotRetryWhenTheRecoveryListenerFails</c>
/// 判监听器自己抛错不重试，是另一支；③
/// <c>StepStreamingTests.LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses</c>
/// 判多次 retry 的坐标与策略，**从不取消**；④
/// <c>FailedTurnSettlementTests.ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal</c>
/// 判「恢复完成但没给动作」的终局，不是「恢复完成才取消、随后又给了 retry」。
/// ⇒ 「取消不多发请求判过」≠「恢复链还能工作、且取消之后迟到的 retry 被忽略」判过。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>MockAdapter([() =&gt; { throw new LlmError('busy','RATE_LIMIT') }])</c>
/// ⇒ 本仓逐次脚本 <c>[Fail, Text("after retry")]</c>（上游只有一趟，
/// 正对照要第二趟回复才看得出重发）；<c>ctx.on('agent/request-error', ...)</c> ⇒
/// <c>Context.On(AgentEventNames.RequestError, ...)</c> 读
/// <c>AgentRequestErrorPayload</c>；<c>await next()</c> ⇒ 瀑布最内层的
/// <c>Func&lt;object?&gt;</c> 先放过一次；<c>expect(signal.aborted).toBe(true)</c>
/// 是监听器内的死断言，改钉 <c>payload.Signal.IsCancellationRequested</c> 与
/// 「监听器恰好跑过一次」的正对照；<c>findLast(turn/end).reason.kind === 'aborted'</c>
/// ⇒ <c>Assert.IsType&lt;AbortedTurnEnd&gt;(...Reason)</c>。
/// 均为夹具写法等价物／等价后果，<c>diff_register.py check</c> 不新增号。
/// </para>
/// </remarks>
public sealed class LateRetryCancellationTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的驱动器与它那一套服务。</summary>
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        ScriptedAdapter Adapter);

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

        var prompt = new SystemPrompt(ctx, new SystemPromptConfig());
        var adapter = new ScriptedAdapter(
        [
            Fail(),
            Text("after retry"),
        ]);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var session = store.Create(ctx, Sid("retry-raced"));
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

    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Fail() =>
        _ => throw new LlmError("busy", "RATE_LIMIT");

    private static Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> Text(string text) =>
        _ => ScriptedAdapter.Yield(
            new BlockStartChunk(0, "text"),
            new TextDeltaChunk(0, text),
            new BlockEndChunk(0, new TextBlock(text)),
            new FinishChunk(StopFinish.Instance));

    /// <summary>上游 <c>await next()</c> ＋ 取消 ＋ <c>{kind:'retry'}</c> 的等价物。</summary>
    private static void InstallRecoveryListener(
        DriverStack stack,
        bool cancel,
        List<string> trace)
    {
        _ = stack.Ctx.On(AgentEventNames.RequestError, args =>
        {
            var payload = Assert.IsType<AgentRequestErrorPayload>(args![0]);
            var next = (Func<object?>)args[^1]!;
            _ = next();
            trace.Add("next");

            if (cancel)
            {
                payload.Agent.Cancel(new UserAgentCancel());
                Assert.True(payload.Signal.IsCancellationRequested);
                trace.Add("cancel");
            }

            return RequestErrorAction.Retry;
        });
    }

    private static List<string> UserTexts(Session session) =>
        [.. session.SnapshotEvents().OfType<UserMessageEvent>()
            .Select(entry => entry.Message.Content is [TextBlock { Text: var text }] ? text : "<非文本>")];

    /// <summary>
    /// 上游 <c>:276</c> 主格：恢复瀑布跑完之后取消，随后返回的 retry 不许重发，
    /// 回合以 aborted 收口；补格：监听器恰好跑过一次、零助手消息、Idle。
    /// </summary>
    [Fact]
    public async Task ACancellationAfterTheRecoveryWaterfallBeatsALateRetry()
    {
        var stack = await StartAsync();
        var trace = new List<string>();
        InstallRecoveryListener(stack, cancel: true, trace);

        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();

        Assert.Equal(["next", "cancel"], trace);
        Assert.Single(stack.Adapter.Requests);
        var end = Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        var aborted = Assert.IsType<AbortedTurnEnd>(end.Reason);
        Assert.IsType<UserAgentCancel>(aborted.Reason);
        Assert.Empty(stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:254</c> 同族：取消之后的 retry 不许凭空造第二个回合；
    /// 逐格钉 turn/start／turn/end 各一条、用户消息逐字、请求一趟。
    /// </summary>
    [Fact]
    public async Task ARecoveryWaterfallThatRunsToCompletionStillClosesOneBalancedTurn()
    {
        var stack = await StartAsync();
        var errors = new List<string>();
        _ = stack.Ctx.On(AgentEventNames.Error, args =>
        {
            errors.Add(Assert.IsType<AgentErrorPayload>(args![0]).Error.Message);
            return null;
        });
        var trace = new List<string>();
        InstallRecoveryListener(stack, cancel: true, trace);

        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();

        // 正对照：恢复链真的被调用过，不是「整条瀑布都没接线」。
        Assert.Equal(["next", "cancel"], trace);
        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());
        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        Assert.Equal(["go"], UserTexts(stack.Session));
        Assert.Single(stack.Adapter.Requests);
        Assert.Empty(errors);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游没断过的那一半（§198「否定断言配正对照」）：同一个恢复监听器
    /// **不取消**时，retry 必须真的再发一趟请求并跑到 completed；
    /// 少了这一格，「恢复链整体废掉」在前两条里也全绿。
    /// </summary>
    [Fact]
    public async Task TheSameWaterfallRetriesWhenItIsNotCancelled()
    {
        var stack = await StartAsync();
        var trace = new List<string>();
        InstallRecoveryListener(stack, cancel: false, trace);

        stack.Agent.Followup(Message("go"));
        await stack.Agent.WhenIdleAsync();

        Assert.Equal(["next"], trace);
        Assert.Equal(2, stack.Adapter.Requests.Count);
        var end = Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        Assert.IsType<CompletedTurnEnd>(end.Reason);
        Assert.Equal(
            [new TextBlock("after retry")],
            Assert.IsType<AssistantMessage>(
                Assert.Single(stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>()).Message)
                .Content);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>逐次消费脚本（上游 <c>MockAdapter</c> 的等价物）。</summary>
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

        /// <summary>把一批 chunk 交出去，不引入额外调度点。</summary>
        internal static async IAsyncEnumerable<StreamChunk> Yield(params StreamChunk[] chunks)
        {
            foreach (var chunk in chunks)
            {
                yield return chunk;
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }
    }
}
