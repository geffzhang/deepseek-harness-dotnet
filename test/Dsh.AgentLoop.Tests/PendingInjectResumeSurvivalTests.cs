namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

/// <summary>
/// 一条 idle 的 <c>inject()</c> 跨「日志 → 重放」仍然 pending，且被下一回合原样认领
/// （上游 <c>packages/core/agent-loop/tests/resume.spec.ts</c> 的
/// <c>it.skipIf(process.platform === 'win32')</c> <c>:947</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 第二十二次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// 账本 26222／26565／27409／28276／32930／33351／35652／35888 连写多次
/// 「<c>:947</c> 是 <c>it.skipIf(win32)</c> ⇒ 本仓正在 win32 ⇒
/// <b>跳过的判据不算判据</b>，不落一条恒绿的 <c>[Skip]</c>」。这句把
/// <b>制造情形的手段</b>当成了<b>要判的规则</b>：上游注释逐字写
/// "The crash simulation removes the wedged lifecycle's lock file, which only
/// POSIX's orphan-inode forfeit honors" —— 平台相关的只有
/// <c>removeSessionLocks(root)</c> 那一步（模拟卡住的第一个生命周期），
/// 而判据实质是「一个 pending 的 idle inject 落在持久日志里、重放之后仍在
/// <c>inbox.nextStep</c>、下一回合才被模型看见、且不产生合成回合」。
/// </para>
/// <para>
/// <b>⚠️ 实测纠正过的一个推断：</b> 本片第一版以为
/// <c>AgentLoop.DisposeAsync</c> 的
/// <c>Cancel(new DisposedAgentCancel(), new CancelOptions { KeepInbox = true })</c>
/// 会让 pending inject 跨拆卸存活。探针实测盘上四条 splice 是
/// <c>next-turn ins=[q]</c> → <c>next-turn removed=1</c> →
/// <c>next-step ins=[background job 42 finished]</c> →
/// <c>next-step removed=1 canceled=True</c>：主拆解<b>仍会耐久丢弃</b> pending，
/// 与上游注释 "a graceful dispose would durably discard the pending inject" 一致。
/// ⇒ 上游用「删锁文件」造出的是<b>「拆卸之前的那份日志」</b>。本仓按 §295／§304
/// 「等价物不是替换方法本身，而是改钉它唯一的后果」：在拆卸之前取
/// <c>Session.SnapshotEvents()</c> 作 seed，用 <c>SessionStore.Create(seed)</c>
/// ＋ <c>ReactLoopAgent</c> 重放（§292 <c>ForkedToolHistoryRequestTests</c> 同款），
/// 得到同一个「没有活写者、pending 仍在日志里」的观察面。
/// <b>这不是产品差异，是夹具写法等价物</b>，不新增差异号。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>InjectionDeferralAcrossTurnsTests</c>（§299）三条判的是<b>同一个活会话</b>里
/// 工具取消后的 context 延迟跨回合，从不把日志当 seed 重放、从不读 <c>NextStep</c> 的恢复面；
/// ② <c>ForkedToolHistoryRequestTests</c>（§292／§293）判 fork 切口上的<b>工具结果补给</b>，
/// 五档全是 call/result 配对，不注入 context、不判 <c>NextStep</c>；
/// ③ <c>ConfigInjectionAndReplayTests.ReplaysASessionLogIntoAnIdenticalDerivedHistory</c>
/// 判配置驱动会话的派生历史逐位一致，不判 pending inbox；
/// ④ <c>PhysicalResumeTests</c>／<c>ResumeRoundTripTests</c> 判撕裂尾部／头／公告／修复后缀，
/// 不注入 context；⑤ <c>AbortedToolBatchContextsTests</c>／<c>StagedPreStepInputTests</c>
/// 判前步闸门里的 staged 输入，不经 seed 重放。
/// ⇒ 全仓没有一条判据把「inject 的耐久 splice → 重放后仍在 <c>NextStep</c>
/// → 下一趟请求认领」三处串起来，<b>单元判据 ≠ 入口判据</b>。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>a1.inject(createUserMessage({content:[...],source:{kind:'tool-bash'}}))</c>
/// ⇒ 本仓 <c>ReactLoopAgent.Inject</c> ＋
/// <c>OpaqueMessageSource("tool-bash","{\"kind\":\"tool-bash\"}")</c>
/// （§260／§261／§299 同款；<c>RawJson</c> 必须自带 <c>kind</c>，
/// 否则 <c>MessageReader.ReadSource</c> 会拒收——首跑实测）；
/// <c>readStoredEvents</c> ⇒ <c>Session.SnapshotEvents()</c>；
/// <c>ctx2.agents.resume(...)</c> ⇒ <c>SessionStore.Create(seed)</c> ＋
/// 同一个 <c>LlmRuntime</c>／<c>ScriptedAdapter</c> 上的第二个 <c>ReactLoopAgent</c>；
/// <c>a2.inbox.nextStep</c> ⇒ <c>ReactLoopAgent.Inbox.NextStep</c>；
/// <c>deriveMessages()</c> ⇒ <c>Session.DeriveMessages()</c>；
/// <c>JSON.stringify(...).toContain</c> ⇒ 逐消息文本比对。
/// </para>
/// <para>
/// <b>⚠️ 补格（上游没断过的那半）：</b> 每条都补
/// 「注入确实发生过」（<c>NextStep</c> 正对照）、「注入不唤醒、不开合成回合」
/// （<c>turn/start</c>／<c>turn/end</c> 条数与 <c>CompletedTurnEnd</c>）、
/// 「重放出来的 child 只有一条头、理由按实测是 <c>Initial</c>
/// （seed 不继承头，<c>baseline is null ? Initial : Resume</c>，§301 同款）」、Idle。
/// <b>否定断言必配成功路径正对照</b>（§297／§302／§304）：只判
/// 「重放后 pending 还在」时「整条 inbox 被废掉」也可能凑出形状 ⇒
/// 下一趟必须真的把那条 context 送进请求与派生历史。
/// </para>
/// </remarks>
public sealed class PendingInjectResumeSurvivalTests
{
    private const string InjectText = "background job 42 finished";

    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>上游 <c>source: { kind: 'tool-bash' }</c> 的等价物。</summary>
    /// <returns>一条 context-only 的用户消息。</returns>
    private static UserMessage InjectMessage() =>
        Messages.CreateUserMessage(
            [new TextBlock(InjectText)],
            new OpaqueMessageSource("tool-bash", "{\"kind\":\"tool-bash\"}"));

    /// <summary>装好的一套：parent 与重放出来的 child 共用同一个上下文与适配器。</summary>
    /// <param name="Ctx">上下文。</param>
    /// <param name="Store">会话存储。</param>
    /// <param name="Projections">投影注册表。</param>
    /// <param name="Prompt">提示词服务。</param>
    /// <param name="Llm">模型运行时。</param>
    /// <param name="Requests">派发那一刻记下的请求。</param>
    /// <param name="Parent">第一个生命周期的代理。</param>
    private sealed record Stack(
        Context Ctx,
        SessionStore Store,
        SessionProjectionRegistry Projections,
        SystemPrompt Prompt,
        LlmRuntime Llm,
        List<GenerateOptions> Requests,
        ReactLoopAgent Parent);

    /// <summary>
    /// idle 注入被耐久地 splice 进日志，且<b>不</b>顺手开一个合成回合
    /// （上游 <c>:947</c> 的 <c>stored.some(... === 'agent/inbox/spliced')</c>
    /// 与 <c>toContain</c> 两格）。
    /// </summary>
    [Fact]
    public async Task APendingIdleInjectIsDurablySplicedWithoutASyntheticTurn()
    {
        var stack = await StartAsync();
        await RunFirstTurnAsync(stack);
        stack.Parent.Inject(InjectMessage());

        // 正对照：注入确实进了 NextStep，且 wakeup: false 没有再开回合。
        Assert.Equal([InjectText], InboxTexts(stack.Parent));
        Assert.Single(stack.Requests);

        var splices = stack.Parent.Session.SnapshotEvents()
            .OfType<AgentInboxSplicedEvent>()
            .Where(entry => entry.Target.Value == InboxTarget.NextStepValue)
            .ToList();
        var inject = Assert.Single(splices);
        Assert.Equal([InjectText], inject.Inserted.Select(TextOf).ToList());
        Assert.Null(inject.RemovedCount);
        Assert.False(inject.Canceled);
        Assert.Equal("tool-bash", inject.Inserted[0].Source.Kind);

        Assert.Single(stack.Parent.Session.SnapshotEvents().OfType<TurnStartEvent>());
        Assert.Single(stack.Parent.Session.SnapshotEvents().OfType<TurnEndEvent>());
        Assert.All(
            stack.Parent.Session.SnapshotEvents().OfType<TurnEndEvent>(),
            entry => Assert.IsType<CompletedTurnEnd>(entry.Reason));
        Assert.Equal(AgentStatus.Idle, stack.Parent.Status);
    }

    /// <summary>
    /// 把日志当 seed 重放之后，那条 inject 仍然 pending 在 <c>NextStep</c>，
    /// 既不进派生历史，也不凭空多出一个回合。
    /// </summary>
    [Fact]
    public async Task AReplayedSessionStillSeesThePendingInjectInItsNextStep()
    {
        var stack = await StartAsync();
        await RunFirstTurnAsync(stack);
        stack.Parent.Inject(InjectMessage());
        var child = Replay(stack);

        Assert.Equal([InjectText], InboxTexts(child));
        Assert.Equal("tool-bash", child.Inbox.NextStep[0].Source.Kind);
        Assert.DoesNotContain(InjectText, DerivedTexts(child));

        var headers = child.Session.SnapshotEvents().OfType<RequestHeaderEvent>().ToList();
        Assert.Single(headers);
        // ⚠️ 按实测：seed 重放出来的 child 没有继承头（baseline is null），
        // 所以第一个头是 Initial 而不是 Resume（§301 记过的同一道降级）。
        Assert.Equal(RequestHeaderReason.Initial, headers[0].Reason);
        Assert.Single(child.Session.SnapshotEvents().OfType<TurnStartEvent>());
        Assert.Single(child.Session.SnapshotEvents().OfType<TurnEndEvent>());
        Assert.Equal(AgentStatus.Idle, child.Status);
    }

    /// <summary>
    /// 重放后的下一回合才把那条 context 送进模型请求与派生历史，
    /// 逐字不变、回合号连续，且全程没有合成回合（成功路径正对照）。
    /// </summary>
    [Fact]
    public async Task TheAdmittedInjectReachesTheFollowingRequestAndDerivedHistoryVerbatim()
    {
        var stack = await StartAsync();
        await RunFirstTurnAsync(stack);
        stack.Parent.Inject(InjectMessage());
        var child = Replay(stack);

        child.Followup(Message("continue"));
        await WaitBoundedAsync(child.WhenIdleAsync());

        Assert.Equal(2, stack.Requests.Count);
        Assert.Contains("text:" + InjectText, RequestShape(stack.Requests[1]));
        Assert.Contains(InjectText, DerivedTexts(child));
        Assert.Equal<IEnumerable<long>>(
            [1, 2],
            child.Session.SnapshotEvents().OfType<TurnStartEvent>().Select(entry => entry.Turn));
        Assert.Equal(2, child.Session.SnapshotEvents().OfType<TurnEndEvent>().Count());
        Assert.All(
            child.Session.SnapshotEvents().OfType<TurnEndEvent>(),
            entry => Assert.IsType<CompletedTurnEnd>(entry.Reason));
        Assert.Equal(AgentStatus.Idle, child.Status);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>装一整套驱动服务（与 §292／§301 同形）。</summary>
    /// <returns>装好的一套。</returns>
    private static async Task<Stack> StartAsync()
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
        var requests = new List<GenerateOptions>();
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], new TextAdapter());
        _ = ctx.On(LlmRuntime.StreamEvent, args =>
        {
            requests.Add((GenerateOptions)args[0]!);
            return ((Func<object?>)args[^1]!)();
        });

        var session = store.Create(ctx, Sid("inject-parent"));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);
        return new Stack(ctx, store, projections, prompt, llm, requests, agent);
    }

    /// <summary>跑完第一趟正常回合（上游 <c>send(a1,'q')</c> ＋ <c>waitForIdle</c>）。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>可等待的任务。</returns>
    private static async Task RunFirstTurnAsync(Stack stack)
    {
        stack.Parent.Followup(Message("q"));
        await WaitBoundedAsync(stack.Parent.WhenIdleAsync()).ConfigureAwait(false);
    }

    /// <summary>把整份日志当 seed 重放出一个新的活代理。</summary>
    /// <param name="stack">那一套。</param>
    /// <returns>重放出来的代理。</returns>
    private static ReactLoopAgent Replay(Stack stack)
    {
        var seed = SessionForkSeed.Build(
            stack.Parent.Session.SnapshotEvents().ToList(),
            new SessionSeq(stack.Parent.Session.SnapshotEvents().Count - 1));
        var child = stack.Store.Create(
            stack.Ctx,
            Sid("inject-child"),
            new CreateSessionOptions { Seed = seed });
        return new ReactLoopAgent(
            stack.Ctx,
            child.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            child,
            stack.Projections,
            new AgentLoopConfig(),
            stack.Llm,
            stack.Prompt);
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

    /// <summary>活 <c>NextStep</c> 里的文本（逐字）。</summary>
    /// <param name="agent">代理。</param>
    /// <returns>文本列表。</returns>
    private static List<string> InboxTexts(ReactLoopAgent agent) =>
        agent.Inbox.NextStep.Select(TextOf).ToList();

    /// <summary>一条用户消息的文本块。</summary>
    /// <param name="message">消息。</param>
    /// <returns>文本。</returns>
    private static string TextOf(UserMessage message) =>
        message.Content is [TextBlock { Text: var text }] ? text : "<非文本>";

    /// <summary>派生历史里所有文本块。</summary>
    /// <param name="agent">代理。</param>
    /// <returns>文本列表。</returns>
    private static List<string> DerivedTexts(ReactLoopAgent agent) =>
        agent.Session.DeriveMessages()
            .SelectMany(message => message.Content.OfType<TextBlock>().Select(block => block.Text))
            .ToList();

    /// <summary>把一整趟请求的消息压成扁平文本序列。</summary>
    /// <param name="request">请求。</param>
    /// <returns>扁平序列。</returns>
    private static List<string> RequestShape(GenerateOptions request) =>
        request.Messages
            .SelectMany(message => message.Content.Select(static block =>
                block is TextBlock text ? "text:" + text.Text : block.GetType().Name))
            .ToList();

    /// <summary>上游 <c>MockAdapter([textResponse('answer'), textResponse('next')])</c> 的等价物。</summary>
    private sealed class TextAdapter : LlmAdapter
    {
        private int _calls;

        /// <inheritdoc />
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) =>
            Yield(Interlocked.Increment(ref _calls) == 1 ? "answer" : "next");

        /// <summary>把一批 chunk 交出去，不引入额外的调度点。</summary>
        /// <param name="text">这一趟的文本。</param>
        /// <returns>异步流。</returns>
        private static async IAsyncEnumerable<StreamChunk> Yield(string text)
        {
            yield return new BlockStartChunk(0, "text");
            yield return new TextDeltaChunk(0, text);
            yield return new BlockEndChunk(0, new TextBlock(text));
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask;
        }
    }
}
