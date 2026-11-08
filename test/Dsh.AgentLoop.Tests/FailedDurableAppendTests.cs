namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// inbox 的耐久 append 失败时，驱动器状态原封不动（上游
/// <c>packages/core/agent-loop/tests/interception.spec.ts</c> 的
/// <c>describe('agent/pre-step')</c> 尾部 <c>:475</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：第十二次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// 账本一直把 <c>interception :475</c> 判成「<c>vi.spyOn(agent.session, 'append')</c>
/// 在本仓 <c>Session.Append&lt;T&gt;</c> 非虚方法上仍无等价替换」⇒ 只余一格、维持封口。
/// 按 §198「JS 特有形状先搜后来已落地的等价物」逐格一撞才发现：§265 的
/// <c>PreCommitBoundaryVetoTests.InstallVeto</c> 用的
/// <c>Context.On("internal/dispatch", ...)</c> 提交前否决钩子，正是
/// 「让一次 append 在提交之前抛」的等价物；本仓
/// <c>Followup → Send → Inbox.Splice → Mutate → Session.Append(splice)</c>
/// 是一条**同步**链，所以上游 <c>expect(() =&gt; send(...)).toThrow()</c>
/// 的同步抛在本仓也真能观察到，不必改成异步形状差。
/// 而按 §291「判据单位是观察点、不是 <c>it</c> 行数」，这一条 <c>it</c>
/// 有五格（异常逐字／零事件／nextTurn 空／nextStep 空／Idle），
/// 加上「<c>mockImplementationOnce</c> 只抛一次」的补格，凑得出三条同族判据。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>PreCommitBoundaryVetoTests</c> 三条（<c>:914</c>／<c>:942</c>／<c>:971</c>）
/// 否决的是 <c>turn/start</c>／<c>step/start</c>／<c>step/end</c>，
/// 且 <b>Followup 先落一条 splice 成功</b>（头注明写「别写整份日志为空」），
/// 判的是「回合边界不许凭空出现」；本片否决的正是<b>第一条 splice</b>，
/// 判的是「同一条消息不许进 inbox、不许在日志里留痕」。
/// ② <c>PreCommitSettlementVetoTests</c> 三条判结算类事件被拒后的恢复/重试，
/// 不碰 inbox 的入站路径。③ <c>ThrownValueSettlementTests</c>（§288）用
/// 持久闸门否决 <c>turn/start</c>，两条输入仍留在 inbox。
/// ④ <c>ReactLoopInboxTests</c> 全是<b>离线</b> <c>Session.Create</c> ＋
/// 手写 <c>AgentInboxSplicedEvent</c> 的读侧投影，一次整条循环都没跑。
/// ⇒ 「提交前否决回合边界判过」≠「入站 durable append 失败判过」。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>vi.spyOn(agent.session,'append').mockImplementationOnce(...)</c> ⇒
/// 本仓 <c>Context.On("internal/dispatch", ...)</c> 在 <c>session/event</c>
/// 解析阶段对 <c>agent/inbox/spliced</c> 抛一次（§265 同款，且 <c>onlyFirst</c>
/// 就是 <c>mockImplementationOnce</c> 的等价物）；上游抛裸
/// <c>new Error('append unavailable')</c> ⇒ 本仓抛
/// <c>InvalidOperationException</c> 并逐字钉住文案（§288 同款）；
/// 上游 <c>harness(adapter)</c> ⇒ <c>new ReactLoopAgent(...)</c>（<c>C264</c>）；
/// <c>events(agent) = session.snapshotEvents()</c> ⇒ <c>SnapshotEvents()</c>。
/// 一条 <c>it</c> 按观察点拆成三条同族 <c>[Fact]</c>，<b>不虚增报数</b>
/// （§289／§291／§292／§293／§294 先例），每条都配独立正对照。
/// </para>
/// </remarks>
public sealed class FailedDurableAppendTests
{
    private const string DispatchEvent = "internal/dispatch";

    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的驱动器与它那一套服务。</summary>
    private sealed record DriverStack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        TextAdapter Adapter,
        List<string> Observed);

    private static async Task<DriverStack> StartAsync(string reply = "ok")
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

        var adapter = new TextAdapter(reply);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        var session = store.Create(ctx, Sid("failed-append"));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);

        var observed = new List<string>();
        InstallVeto(ctx, SessionEventTypes.AgentInboxSpliced, "append unavailable", observed);
        return new DriverStack(ctx, agent, session, adapter, observed);
    }

    /// <summary>
    /// 上游 <c>vi.spyOn</c> 的等价物：只在 <c>session/event</c> 解析阶段、
    /// 候选事件类型匹配、且是第一次命中时抛（§265 同款，<c>onlyFirst</c>）。
    /// </summary>
    private static void InstallVeto(
        Context ctx,
        string eventType,
        string message,
        List<string> observed)
    {
        var fired = 0;
        _ = ctx.On(DispatchEvent, args =>
        {
            if ((string)args![1]! != SessionStore.EventEvent)
            {
                return null;
            }

            var candidate = (SessionEvent)((object?[])args[2]!)[1]!;
            if (candidate.Type != eventType)
            {
                return null;
            }

            var call = Interlocked.Increment(ref fired);
            lock (observed)
            {
                observed.Add(candidate.Type);
            }

            if (call > 1)
            {
                return null;
            }

            throw new InvalidOperationException(message);
        });
    }

    private static List<string> Observed(DriverStack stack)
    {
        lock (stack.Observed)
        {
            return [.. stack.Observed];
        }
    }

    private static string Text(UserMessage message) =>
        Assert.IsType<TextBlock>(Assert.Single(message.Content)).Text;

    private static List<string> UserTexts(Session session) =>
        [.. session.SnapshotEvents().OfType<UserMessageEvent>().Select(entry => Text(entry.Message))];

    /// <summary>有界等待：超时就红，别把「挂住」当成「慢」（§276／§286／§294 同款）。</summary>
    private static async Task WaitBoundedAsync(Task pending)
    {
        var winner = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(5)))
            .ConfigureAwait(false);
        Assert.Same(pending, winner);
        await pending.ConfigureAwait(false);
    }

    /// <summary>第一次入站 append 失败，异常逐字冒到调用方。</summary>
    private static InvalidOperationException FailFirstAppend(DriverStack stack)
    {
        var thrown = Assert.Throws<InvalidOperationException>(
            () => stack.Agent.Followup(Message("blocked prompt")));
        Assert.Equal("append unavailable", thrown.Message);
        return thrown;
    }

    /// <summary>
    /// 上游前两格：异常逐字、<c>events(agent) == []</c>；
    /// 补格：提交前闸门真的在 <c>agent/inbox/spliced</c> 上命中过（正对照）、零请求。
    /// </summary>
    [Fact]
    public async Task AFailedDurableAppendThrowsBeforeCommittingAnyEvent()
    {
        var stack = await StartAsync();
        _ = FailFirstAppend(stack);

        Assert.Empty(stack.Session.SnapshotEvents());
        Assert.Equal([SessionEventTypes.AgentInboxSpliced], Observed(stack));
        Assert.Empty(stack.Adapter.Requests);
        Assert.Empty(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());
    }

    /// <summary>
    /// 上游后三格：<c>inbox.nextTurn</c>／<c>inbox.nextStep</c> 都空、状态 Idle；
    /// 补格：两个队列分别逐格判、零用户消息、零回合边界。
    /// </summary>
    [Fact]
    public async Task AFailedDurableAppendLeavesBothInboxListsEmptyAndIdle()
    {
        var stack = await StartAsync();
        _ = FailFirstAppend(stack);

        // 正对照：闸门命中过，不是「Followup 什么都没做」。
        Assert.Equal([SessionEventTypes.AgentInboxSpliced], Observed(stack));
        Assert.Empty(stack.Agent.Inbox.NextTurn);
        Assert.Empty(stack.Agent.Inbox.NextStep);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
        Assert.Empty(stack.Session.SnapshotEvents().OfType<UserMessageEvent>());
        Assert.Empty(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        Assert.Empty(stack.Adapter.Requests);
    }

    /// <summary>
    /// 上游 <c>mockImplementationOnce</c> 没断过的那一半：闸门只抛一次，
    /// 第二次入站必须真的进 inbox、真的跑完一趟回合、末条回复逐字。
    /// </summary>
    [Fact]
    public async Task AOneShotAppendFailureDoesNotBlockTheNextFollowup()
    {
        var stack = await StartAsync("survives");
        _ = FailFirstAppend(stack);
        Assert.Empty(stack.Session.SnapshotEvents());

        // 第二次不许再抛：永久否决会让这一行直接红。
        stack.Agent.Followup(Message("survives"));
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync());

        // 正对照：闸门命中过两次以上，但只有第一次抛了。
        Assert.Contains(SessionEventTypes.AgentInboxSpliced, Observed(stack));
        Assert.True(Observed(stack).Count >= 2, "第二次入站没有再经过提交前闸门");
        Assert.Single(stack.Adapter.Requests);
        Assert.Equal(["survives"], UserTexts(stack.Session));

        // 实测两条 splice：入站插入一条、回合认领把它取走一条；逐格钉位置与载荷。
        var splices = stack.Session.SnapshotEvents().OfType<AgentInboxSplicedEvent>().ToList();
        Assert.Equal(2, splices.Count);
        Assert.Equal("survives", Text(Assert.Single(splices[0].Inserted)));
        Assert.Null(splices[0].RemovedCount);
        Assert.Empty(splices[1].Inserted);
        Assert.Equal(1, splices[1].RemovedCount!.Value);
        Assert.Equal("assistant", stack.Session.DeriveMessages()[^1].Role);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>上游 <c>textResponse(reply)</c> 的等价物，并记录请求趟数。</summary>
    private sealed class TextAdapter(string text) : LlmAdapter
    {
        /// <summary>它收到的每一次请求。</summary>
        public List<GenerateOptions> Requests { get; } = [];

        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            lock (Requests)
            {
                Requests.Add(options);
            }

            yield return new BlockStartChunk(0, "text");
            yield return new TextDeltaChunk(0, text);
            yield return new BlockEndChunk(0, new TextBlock(text));
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask.ConfigureAwait(false);
        }
    }
}
