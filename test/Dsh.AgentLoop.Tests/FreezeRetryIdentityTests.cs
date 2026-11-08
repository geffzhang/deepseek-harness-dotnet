namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

/// <summary>
/// 冻结遍历失败之后的那一趟重试：错误逐字且零请求、重试只发一趟、
/// 失败不把历史消息的身份换掉
/// （上游 <c>packages/core/agent-loop/tests/request-freeze.spec.ts</c> 的
/// <c>retries freezing an identity whose previous traversal failed</c> <c>:136</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 第二十一次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// 账本 34982／35172／35404／35652／35889／36087／36257 连写七次的
/// 「<c>:136</c> 要 <c>vi.spyOn(values,'deepFreeze')</c> 让第一次遍历抛，
/// 本仓 <c>_frozenMessages.Add</c> 不抛；§295 证明 <c>vi.spyOn</c> 的等价物是
/// 提交前否决钩子，但这一格改钉后与既有「请求恢复」族过近」<b>说反了</b>。
/// ① 前半句自己就矛盾：§295 已经把「<c>vi.spyOn</c> 无等价物」证伪
/// （等价物不是替换方法本身，而是改钉等价后果），这里却又用「改钉后过近」
/// 把一条能落的判据挡在余账里 —— 正是 §302 证伪 <c>:1759</c> 时
/// 「方向相反／格子过近」的同一形状。
/// ② 逐格核到既有判据，<b>方向并不相同</b>：
/// §295 <c>FailedDurableAppendTests</c> 判的是 <c>agent/inbox/spliced</c>
/// <b>落盘</b>一次性失败 ⇒ 异常<b>同步冒到 <c>send</c> 调用方</b>、
/// 零事件落盘、两个 inbox 队列；本片是<b>请求构建</b>一次性失败 ⇒
/// 异常经 <c>agent/error</c> 异步上报、耐久落一条 <c>ErrorTurnEnd</c>、
/// 零请求。§297 <c>LateRetryCancellationTests</c> 判恢复瀑布的取消竞态，
/// 不判请求构建失败、也不判消息身份；§287
/// <c>ADispatchedRequestStaysAFrozenSnapshotWhileTheSessionGrows</c>
/// 判的是<b>正常两趟</b>的快照与身份，从没经过失败趟。
/// ⇒ <b>同一条接缝 ≠ 同一格观察点</b>（§299），且「方向相反往往正是独立观察点」（§302）。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>PreCommitBoundaryVetoTests</c> 的提交前否决落在
/// <c>session/event</c> 的 <c>turn/start</c>／<c>step/start</c>，判提交前不留耐久状态；
/// ② <c>FailedPathBoundaryRecoveryTests</c> 判 <c>internal/dispatch</c> 否决
/// <c>assistant/message</c> 不进恢复瀑布；③ <c>RequestReconstructionTests</c>
/// 的 <c>AMutationOfTheFrozenRequestContentFailsLoudlyIntoTheStep</c> 判就地追加抛，
/// 不经过失败趟；④ <c>StepStreamingTests</c> 判流结算失败。
/// 全仓没有一条判据把「同一条历史消息在<b>失败趟</b>与<b>重试趟</b>都被请求构建看见、
/// 且身份不变」钉在一起 ⇒ <b>夹具同族 ≠ 观察点判过</b>（§289／§303）。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>vi.spyOn(values,'deepFreeze')</c> 让第一次遍历抛 ⇒ 本仓
/// <c>BuildRequest</c> 的 <c>_frozenMessages.Add(message)</c> 是
/// <c>HashSet&lt;Message&gt;</c> 上的空分支，<b>不抛</b>（<c>C075</c> 的
/// 「CLR 里冻结是结构」）。按 §295 的先例，等价物不是替换方法本身，
/// 而是 <c>Context.On(AgentEventNames.Request, ...)</c> 上的<b>一次性抛错</b>
/// —— 与 <c>deepFreeze</c> 相同地发生在「请求还没派发之前」，
/// 于是可观察后果逐字对齐：错误原样冒到 <c>agent/error</c>、
/// 零请求、回合以 <c>UNKNOWN</c> 的 <c>ErrorTurnEnd</c> 收口，
/// 下一趟重试才发一趟请求。
/// 上游 <c>traversals === 2</c> ⇒ 钉「<c>agent/request</c> 瀑布恰好被调用两次」；
/// <c>expectFrozen(requests[0])</c> 在本仓是结构恒真（§285–§288）⇒
/// 改钉「请求消息容器是定长快照，就地追加抛 <c>NotSupportedException</c>」
/// 与「会话继续增长后旧请求逐字不变」。
/// 上游 <c>toBe(message)</c> ⇒ <c>Assert.Same</c> （<c>C369</c> 同款引用相等）。
/// ⚠️ 落点比上游早半步：本仓 <c>PrepareRequestAsync</c> 的
/// <c>agent/request</c> 瀑布在「提交用户消息」之前，而上游 <c>deepFreeze</c>
/// 在 <c>BuildRequest</c> 里（用户消息已落盘）⇒ 失败趟的 <c>failed turn</c>
/// 不落盘，用户消息逐字按<b>实测</b>写，不照抄上游形状。
/// </para>
/// <para>
/// <b>⚠️ 补格（上游没断过的那半）：</b> 注入次数恰好一次的正对照、
/// 错误实例 <c>Assert.Same</c>、<c>ErrorTurnEnd</c> 的 <c>UNKNOWN</c> 码、
/// 零助手消息、两个回合的终局顺序、Idle、请求里用户文本逐字、
/// 以及第三趟唤醒之后旧请求仍是同一份定长快照。
/// <b>否定断言必配成功路径正对照</b>（§297／§302）：只判「失败趟零请求」时
/// 「整条循环被废掉」也全绿 ⇒ 重试趟必须真的发出一趟请求并收敛。
/// </para>
/// </remarks>
public sealed class FreezeRetryIdentityTests
{
    private const string FreezeFailure = "freeze traversal failed";

    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>给 <c>Interlocked</c> 用的整数字段容器。</summary>
    private sealed class Counter
    {
        /// <summary>当前计数。</summary>
        public int Value;
    }

    /// <summary>装好的一套驱动器与观测面。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Agent">驱动器。</param>
    /// <param name="Session">它驱动的会话。</param>
    /// <param name="Requests">在 <c>llm/stream</c> 派发那一刻记下的请求。</param>
    /// <param name="Errors">驱动器浮出来的错误实例。</param>
    /// <param name="Observed">每趟 <c>agent/request</c> 里看见的第一条派生消息。</param>
    /// <param name="Calls">请求瀑布的调用次数。</param>
    /// <param name="Failure">注入的那一个异常实例。</param>
    private sealed record Stack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        List<GenerateOptions> Requests,
        List<Exception> Errors,
        List<Message> Observed,
        Counter Calls,
        InvalidOperationException Failure);

    /// <summary>
    /// 一次性冻结遍历失败把错误逐字浮到 <c>agent/error</c>，
    /// 那一趟零请求、零助手消息，并以 <c>UNKNOWN</c> 的 <c>ErrorTurnEnd</c> 收口
    /// （上游 <c>:136</c> 的 <c>errors</c>／<c>toHaveLength(0)</c> 两格）。
    /// </summary>
    [Fact]
    public async Task AFailedFreezeTraversalEndsTheTurnWithTheVerbatimErrorAndNoRequest()
    {
        var stack = await StartAsync("freeze-failure-first");
        await WakeAsync(stack, "failed turn");

        // 正对照：一次性注入真的发生过，不是「整条循环恰好没跑」。
        Assert.Equal(1, Volatile.Read(ref stack.Calls.Value));
        Assert.Single(stack.Errors);
        Assert.Same(stack.Failure, stack.Errors[0]);
        Assert.Equal(FreezeFailure, stack.Errors[0].Message);
        Assert.Empty(stack.Requests);

        var ending = Assert.Single(Endings(stack));
        var failure = Assert.IsType<ErrorTurnEnd>(ending.Reason).Error;
        Assert.Equal(FreezeFailure, failure.Message);
        Assert.Equal(LlmErrorCodes.Unknown, failure.Code);
        Assert.Empty(stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>());
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 失败之后的下一趟真的发出<b>恰好一趟</b>请求，且请求瀑布恰好走了两次
    /// （上游 <c>traversals === 2</c> 与 <c>toHaveLength(1)</c> 的等价后果）。
    /// </summary>
    [Fact]
    public async Task ARetryAfterTheFailedTraversalDispatchesExactlyOneRequest()
    {
        var stack = await StartAsync("freeze-failure-retry");
        await WakeAsync(stack, "failed turn");
        await WakeAsync(stack, "retry turn");

        Assert.Equal(2, Volatile.Read(ref stack.Calls.Value));
        var request = Assert.Single(stack.Requests);
        Assert.Equal<IEnumerable<string>>(["done"], AssistantTexts(stack));
        Assert.Equal(2, Endings(stack).Count);
        Assert.IsType<ErrorTurnEnd>(Endings(stack)[0].Reason);
        Assert.IsType<CompletedTurnEnd>(Endings(stack)[1].Reason);
        Assert.Contains("text:retry turn", RequestShape(request));
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 失败趟不把历史消息换成副本：失败与重试两趟的请求构建看见的是
    /// <b>同一个</b>消息实例，重试趟请求的首条仍是它，
    /// 会话继续增长之后旧请求逐字不变（上游 <c>toBe(message)</c> ＋
    /// <c>expectFrozen</c> 的等价后果）。
    /// </summary>
    [Fact]
    public async Task TheFailedTraversalLeavesTheHistoryIdentityIntactForTheRetryRequest()
    {
        var stack = await StartAsync("freeze-failure-identity");
        await WakeAsync(stack, "failed turn");
        await WakeAsync(stack, "retry turn");

        Assert.Equal(2, stack.Observed.Count);
        Assert.Same(stack.Observed[0], stack.Observed[1]);
        var history = Assert.Single(
            stack.Session.DeriveMessages(),
            entry => MessageShape(entry).Contains("text:history"));
        Assert.Same(stack.Observed[0], history);
        Assert.Same(history, stack.Requests[0].Messages[0]);

        var held = RequestShape(stack.Requests[0]);
        Assert.Throws<NotSupportedException>(
            () => ((IList<Message>)(object)stack.Requests[0].Messages).Add(Message("sneaky")));

        await WakeAsync(stack, "third");
        Assert.Equal(2, stack.Requests.Count);
        Assert.Same(history, stack.Requests[1].Messages[0]);
        Assert.Equal(held, RequestShape(stack.Requests[0]));
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>装一整套驱动服务，并挂上一次性请求构建失败的注入钩子。</summary>
    /// <param name="sessionId">会话 id。</param>
    /// <returns>装好的一套。</returns>
    private static async Task<Stack> StartAsync(string sessionId)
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
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], new ScriptedAdapter());

        var session = store.Create(ctx, Sid(sessionId));
        session.Append(new UserMessageEvent(Message("history"))
        {
            SurfaceOp = SurfaceOp.Append,
        });

        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);

        var requests = new List<GenerateOptions>();
        var errors = new List<Exception>();
        var observed = new List<Message>();
        var calls = new Counter();
        var failure = new InvalidOperationException(FreezeFailure);

        // 上游 vi.spyOn(values,'deepFreeze') 的等价后果：请求还没派发之前
        // 第一次遍历抛，第二次照常放行。每趟都记下它看见的那一条历史消息。
        _ = ctx.On(AgentEventNames.Request, args => RequestGate(args, session, observed, calls, failure));

        _ = ctx.On(LlmRuntime.StreamEvent, args =>
        {
            requests.Add((GenerateOptions)args[0]!);
            return ((Func<object?>)args[^1]!)();
        });

        _ = ctx.On(AgentEventNames.Error, args =>
        {
            errors.Add(((AgentErrorPayload)args[0]!).Error);
            return null;
        });

        return new Stack(ctx, agent, session, requests, errors, observed, calls, failure);
    }

    /// <summary>一次性抛错的请求瀑布闸门。</summary>
    /// <param name="args">事件参数。</param>
    /// <param name="session">读派生历史的会话。</param>
    /// <param name="observed">按趟收集的第一条派生消息。</param>
    /// <param name="calls">调用次数。</param>
    /// <param name="failure">要抛的那一个异常实例。</param>
    /// <returns>放行时交给内层的提议。</returns>
    private static object? RequestGate(
        object?[] args,
        Session session,
        List<Message> observed,
        Counter calls,
        InvalidOperationException failure)
    {
        var call = Interlocked.Increment(ref calls.Value);
        var derived = session.DeriveMessages();
        if (derived.Count > 0)
        {
            lock (observed)
            {
                observed.Add(derived[0]);
            }
        }

        if (call == 1)
        {
            throw failure;
        }

        return ((Func<object?>)args[^1]!)();
    }

    /// <summary>让驱动器跑完一次唤醒，并有界地等待。</summary>
    /// <param name="stack">那一套。</param>
    /// <param name="text">这一趟说的话。</param>
    /// <returns>可等待的任务。</returns>
    private static async Task WakeAsync(Stack stack, string text)
    {
        stack.Agent.Followup(Message(text));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync()).ConfigureAwait(false);
    }

    /// <summary>有界等待：超时就红，别把「挂住」当成「慢」。</summary>
    /// <param name="pending">要等的任务。</param>
    /// <returns>可等待的任务。</returns>
    private static async Task WaitBoundedAsync(Task pending)
    {
        var won = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(20)))
            .ConfigureAwait(false);
        if (won != pending)
        {
            throw new TimeoutException("the agent never returned to idle");
        }

        await pending.ConfigureAwait(false);
    }

    /// <summary>日志里所有回合结束事件。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>回合结束事件列表。</returns>
    private static List<TurnEndEvent> Endings(Stack stack) =>
        stack.Session.SnapshotEvents().OfType<TurnEndEvent>().ToList();

    /// <summary>落盘助手消息的文本块（逐字）。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>文本列表。</returns>
    private static List<string> AssistantTexts(Stack stack) =>
        [.. stack.Session.SnapshotEvents().OfType<AssistantMessageEvent>()
            .Select(entry => entry.Message.Content is [TextBlock { Text: var text }] ? text : "<非文本>")];

    /// <summary>把一条请求消息压成角色＋内容块的扁平序列。</summary>
    /// <param name="message">请求消息。</param>
    /// <returns>扁平序列。</returns>
    private static List<string> MessageShape(IRequestMessage message)
    {
        var record = Assert.IsAssignableFrom<Message>(message);
        return
        [
            record.Role,
            .. record.Content.Select(static block =>
                block is TextBlock text ? "text:" + text.Text : block.GetType().Name),
        ];
    }

    /// <summary>把一整趟请求的消息逐字段压成扁平文本序列。</summary>
    /// <param name="request">请求。</param>
    /// <returns>扁平序列。</returns>
    private static List<string> RequestShape(GenerateOptions request) =>
        request.Messages.SelectMany(MessageShape).ToList();

    /// <summary>把一批 chunk 交出去，不引入额外的调度点。</summary>
    /// <param name="chunks">这批 chunk。</param>
    /// <returns>异步流。</returns>
    private static async IAsyncEnumerable<StreamChunk> Yield(params StreamChunk[] chunks)
    {
        foreach (var chunk in chunks)
        {
            yield return chunk;
        }

        await Task.CompletedTask;
    }

    /// <summary>上游 <c>MockAdapter([textResponse('done')])</c> 的等价物（每趟都说 done）。</summary>
    private sealed class ScriptedAdapter : LlmAdapter
    {
        /// <inheritdoc />
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) =>
            Yield(
                new BlockStartChunk(0, "text"),
                new TextDeltaChunk(0, "done"),
                new BlockEndChunk(0, new TextBlock("done")),
                new FinishChunk(StopFinish.Instance));
    }
}
