namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;

/// <summary>
/// 拆解一个挂住的回合时，两态状态契约仍然平衡（上游
/// <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c> 的
/// <c>describe('disposal leaves the two-state status contract balanced')</c>
/// <c>:375</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：第十一次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// 账本给 <c>:375</c> 的判词是「族 D <c>:206</c>／<c>:259</c> ＋ <c>:375</c>
/// 三条要 <c>exec.signal</c> 挂工具、<c>Promise.withResolvers</c>、两套 fiber
/// 拆解夹具，且跨 describe，不如取一族同 describe 的」（<c>05-roadmap.md</c> 29280），
/// 于是它一直留在余账里。按 §289「『夹具重』会被自己那片证伪」逐格一撞：
/// 本仓 §287 的 <c>HangingAdapter</c> ＋ <c>WaitBoundedAsync</c>、
/// §290 的 <c>TaskCompletionSource</c> 异步闸门、§258 已确认的
/// <c>fiber.dispose() ⇒ Cancel(new DisposedAgentCancel())</c>，以及
/// <c>ReactLoopAgentTests.ACancelMidStepDropsEveryQueuedTailItem</c> 的排队 tail
/// 夹具，四件全已铺好；而按 §291「判据单位是观察点、不是 <c>it</c> 行数」，
/// 这一条 <c>it</c> 自己就有六格（状态轨迹／终局 reason／turn-start 恰好一条／
/// 用户消息逐字／请求恰好一趟／排队 tail 不启动）⇒ 单条就够三条同族判据，
/// 根本不需要跨 describe 凑。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>ReactLoopAgentTests.TheDriverReportsTheStatusTransitionOnlyWhenItChanges</c>
/// 判的是**正常跑完**一趟回合的 <c>[Running, Idle]</c>，从不让拆解落在挂住的流里；
/// ② <c>ReactLoopAgentTests.ACancelMidStepDropsEveryQueuedTailItem</c> 用
/// <c>UserAgentCancel</c> 取消步中回合，判 <c>Endings</c>／<c>UserTexts</c>／
/// turn-start 一条／队列空，但**不判** <c>agent/status</c> 轨迹、不判
/// <c>DisposedAgentCancel</c> 终局、不判请求恰好一趟、不判拆解前的中间态；
/// ③ <c>PreStepAssemblyAbortTests</c>（§290）的拆解落在 **pre-step 决策**上，
/// 请求还没发出；本片拆解落在**请求已发出并挂住**的流里；
/// ④ <c>FailedPathBoundaryRecoveryTests</c>／<c>TurnBoundaryDecisionsTests</c>
/// 判 disposed 取消不闩 wake，不判两态契约与排队 tail。
/// ⇒ 「正常完成的两态判过」「用户取消的尾丢弃判过」≠
/// 「拆解打断挂住回合时两态仍平衡且 tail 不启动」判过。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>MockAdapter(['hang'])</c> ⇒
/// <c>HangingAdapter</c> 在 <c>Task.Delay(Infinite, options.Signal)</c> 上等取消
/// （§287 同款）；<c>ctx.plugin(...)</c> 起子 fiber ⇒ 本仓直接
/// <c>new ReactLoopAgent(...)</c>（<c>C264</c> 装载层未移植，§237 起的惯例）；
/// <c>fiber.dispose()</c> ⇒ <c>Cancel(new DisposedAgentCancel())</c>（§258 已确认）；
/// <c>setTimeout(30)</c> 等请求发出 ⇒ <c>entered</c> TCS 闸门 ＋
/// <c>WaitBoundedAsync</c> 有界等待；<c>driverDone(agent)</c>／<c>waitForIdle</c> ⇒
/// <c>WhenIdleAsync()</c>；<c>ctx.on('agent/status')</c> 收状态 ⇒
/// <c>Context.On(AgentEventNames.Status, ...)</c> 读 <c>AgentStatusPayload</c>；
/// <c>expect(statuses).toEqual(['running','idle'])</c> ⇒
/// <c>Assert.Equal([AgentStatus.Running, AgentStatus.Idle], ...)</c>。
/// 一条 <c>it</c> 按观察点拆成三条同族 <c>[Fact]</c>，<b>不虚增报数</b>
/// （§289／§291／§292／§293 先例），每条都配独立正对照。
/// </para>
/// </remarks>
public sealed class DisposalTwoStateContractTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>装好的一套：挂住的适配器、状态轨迹、以及请求已发出的闸门。</summary>
    private sealed record Stack(
        ReactLoopAgent Agent,
        Session Session,
        HangingAdapter Adapter,
        TaskCompletionSource<GenerateOptions> Entered,
        List<AgentStatus> Statuses);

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

        var entered = new TaskCompletionSource<GenerateOptions>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var adapter = new HangingAdapter(entered);
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["mock"], adapter);

        // 显式传 caller：SessionStore.Enter 只给"已发布"的会话挂 publication（§255）。
        var session = store.Create(ctx, Sid("two-state"));
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            new SystemPrompt(ctx, new SystemPromptConfig()));

        var statuses = new List<AgentStatus>();
        _ = ctx.On(AgentEventNames.Status, args =>
        {
            var payload = Assert.IsType<AgentStatusPayload>(args![0]);
            if (payload.Agent == agent)
            {
                lock (statuses)
                {
                    statuses.Add(payload.Status);
                }
            }

            return null;
        });

        return new Stack(agent, session, adapter, entered, statuses);
    }

    private static List<AgentStatus> Statuses(Stack stack)
    {
        lock (stack.Statuses)
        {
            return [.. stack.Statuses];
        }
    }

    private static List<TurnEndReason> Endings(Session session) =>
        [.. session.SnapshotEvents().OfType<TurnEndEvent>().Select(entry => entry.Reason)];

    private static List<string> UserTexts(Session session) =>
        [.. session.SnapshotEvents().OfType<UserMessageEvent>()
            .Select(entry => entry.Message.Content is [TextBlock { Text: var text }] ? text : "<非文本>")];

    /// <summary>有界等待：超时就红，别把「挂住」当成「慢」（§276／§286／§287 同款）。</summary>
    private static async Task WaitBoundedAsync(Task pending)
    {
        var winner = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(5)))
            .ConfigureAwait(false);
        Assert.Same(pending, winner);
        await pending.ConfigureAwait(false);
    }

    private static async Task WaitBoundedAsync<T>(Task<T> pending)
    {
        var winner = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(5)))
            .ConfigureAwait(false);
        Assert.Same(pending, winner);
        _ = await pending.ConfigureAwait(false);
    }

    /// <summary>把代理送进「请求已发出、还没回来」的那个窗口。</summary>
    private static async Task EnterHeldRequestAsync(Stack stack)
    {
        stack.Agent.Followup(Message("go"));
        await WaitBoundedAsync(stack.Entered.Task);
        Assert.Single(stack.Adapter.Requests);
    }

    /// <summary>
    /// 上游第 1／2 格：拆解一个挂住的回合，<c>agent/status</c> 轨迹仍是
    /// 恰好 <c>[running, idle]</c>，终局 reason 逐字是 disposed aborted。
    /// </summary>
    [Fact]
    public async Task ADisposalDuringAHeldRequestKeepsTheTwoStateStatusContractBalanced()
    {
        var stack = await StartAsync();
        await EnterHeldRequestAsync(stack);

        // 正对照：拆解之前真的只有 running，idle 还没到。
        Assert.Equal([AgentStatus.Running], Statuses(stack));
        Assert.Equal(AgentStatus.Running, stack.Agent.Status);

        stack.Agent.Followup(Message("queued tail"));
        stack.Agent.Cancel(new DisposedAgentCancel());
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync());

        Assert.Equal([AgentStatus.Running, AgentStatus.Idle], Statuses(stack));
        Assert.Equal([new AbortedTurnEnd(new DisposedAgentCancel())], Endings(stack.Session));
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游第 3／4／5 格：排队的 tail 不许启第二个回合、不许落盘，
    /// 请求恰好一趟，队列真的被清空（上游没断过的那一半）。
    /// </summary>
    [Fact]
    public async Task ADisposalDropsTheQueuedTailWithoutAnyDurableTrace()
    {
        var stack = await StartAsync();
        await EnterHeldRequestAsync(stack);
        stack.Agent.Followup(Message("queued tail"));

        // 正对照：拆解之前 tail 真的排进去了，队列不是本来就空。
        var queued = Assert.Single(stack.Agent.Inbox.NextTurn);
        Assert.Equal("queued tail", Assert.IsType<TextBlock>(Assert.Single(queued.Content)).Text);

        stack.Agent.Cancel(new DisposedAgentCancel());
        await WaitBoundedAsync(stack.Agent.WhenIdleAsync());

        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());
        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnEndEvent>());
        Assert.Equal(["go"], UserTexts(stack.Session));
        Assert.Empty(stack.Agent.Inbox.NextTurn);
        Assert.Single(stack.Adapter.Requests);
        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
    }

    /// <summary>
    /// 上游没断过的中间态：挂住那一刻 <c>idle</c> 未完成、<c>turn/start</c>
    /// 已落盘、状态 Running；拆解放行之后才收敛，且不许再发第二趟请求。
    /// </summary>
    [Fact]
    public async Task AHeldRequestIsNotIdleBeforeDisposalAndConvergesAfterIt()
    {
        var stack = await StartAsync();
        await EnterHeldRequestAsync(stack);

        var idle = stack.Agent.WhenIdleAsync();
        Assert.False(idle.IsCompleted);
        Assert.Single(stack.Session.SnapshotEvents().OfType<TurnStartEvent>());
        Assert.Equal(AgentStatus.Running, stack.Agent.Status);
        Assert.Equal([AgentStatus.Running], Statuses(stack));

        stack.Agent.Followup(Message("queued tail"));
        stack.Agent.Cancel(new DisposedAgentCancel());
        await WaitBoundedAsync(idle);

        Assert.Equal(AgentStatus.Idle, stack.Agent.Status);
        Assert.Equal([AgentStatus.Running, AgentStatus.Idle], Statuses(stack));
        Assert.Single(stack.Adapter.Requests);
        Assert.Equal(["go"], UserTexts(stack.Session));
    }

    /// <summary>上游 <c>MockAdapter(['hang'])</c>：请求已发出，然后挂在取消信号上。</summary>
    private sealed class HangingAdapter(TaskCompletionSource<GenerateOptions> entered) : LlmAdapter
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

            entered.TrySetResult(options);
            await Task.Delay(Timeout.InfiniteTimeSpan, options.Signal).ConfigureAwait(false);
            yield return new TextDeltaChunk(0, "never");
        }
    }
}
