namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// fork／seed 日志上的续跑：回合号接着 seed 走、mid-turn 切口的合成 forked
/// closer、以及以 resume 头继续（上游
/// <c>packages/core/agent-loop/tests/contract-regressions.spec.ts</c> 的
/// <c>describe('turn numbering continues across seeded sessions')</c>
/// <c>:566</c>／<c>:603</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：第九次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// 这两条在 <c>05-roadmap.md</c> 里**零引用**，按「零引用 ≠ 没落」逐格核：
/// <c>ResumeLineageAndReloadTests.ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering</c>
/// 走的是**同 root 重挂的持久化 resume**（判 <c>[1, 2]</c>），
/// <c>SessionForkSeedTests</c> 全是 <c>Build_*</c> **单元层**判据，
/// <c>RequestReconstructionTests.AFreshInstanceOverASeedLogStaysByteAlignedWithItsPredecessor</c>
/// 用 seed 起第二代但只判消息前缀与头的理由，从不判<b>新回合的编号</b>。
/// ⇒ 「fork seed 上的 live 回合号」与「mid-turn 合成 closer 之后以 resume 续跑」
/// 是入口层真缺口。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>ctx2.on('session/event')</c> 只听 fork 之后的新事件 ⇒ 本仓
/// <c>SnapshotEvents().Skip(seed.Count)</c> 取 live 前缀；
/// <c>ctx.agents.create({seed, inheritedEventCount, meta:{isSeeded:true}})</c> ⇒
/// <c>SessionStore.Create(caller, id, new CreateSessionOptions { Seed = ... })</c>
/// ＋ <c>SessionForkSeed.Build</c> 造出的 seed（自带 marker 与合成 closer）；
/// <c>waitForIdle</c> ⇒ <c>WhenIdleAsync()</c>；
/// <c>textResponse('branched reply')</c> ⇒ 自带 <c>TextAdapter</c> 吐同一句。
/// 两条 <c>it</c> 按观察点拆成三条同族 <c>[Fact]</c>（回合号／合成 closer／
/// resume 头与回复），<b>不虚增报数</b>（§289 先例），每条都配独立正对照。
/// </para>
/// </remarks>
public sealed class SeededTurnNumberingTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    private static UserMessageEvent User(string text) =>
        new(Message(text)) { SurfaceOp = SurfaceOp.Append };

    private static List<string> Shape(Message message) =>
        [message.Role, .. message.Content.Select(block =>
            block is TextBlock text ? "text:" + text.Text : block.GetType().Name)];

    private sealed record Stack(
        Context Ctx,
        ReactLoopAgent Agent,
        Session Session,
        List<GenerateOptions> Requests);

    /// <summary>按 §285 同形状的假接缝起一个（可带 seed 的）驱动器。</summary>
    private static async Task<Stack> StartAsync(
        IReadOnlyList<SessionEvent>? seed = null,
        string id = "seeded",
        string reply = "branched reply")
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
        _ = llm.RegisterAdapter(["mock"], new RecordingAdapter(new TextAdapter(reply), requests));

        var session = store.Create(
            ctx,
            Sid(id),
            seed is null ? null : new CreateSessionOptions { Seed = seed });
        var agent = new ReactLoopAgent(
            ctx,
            session.Id,
            new AgentOptions { Provider = "mock", Model = "mock" },
            session,
            projections,
            new AgentLoopConfig(),
            llm,
            prompt);
        return new Stack(ctx, agent, session, requests);
    }

    private static async Task WakeAsync(Stack stack, string text = "go")
    {
        stack.Agent.Followup(Message(text));
        await stack.Agent.WhenIdleAsync();
    }

    /// <summary>上游 <c>:603</c> 的 mid-turn 源：turn 1 闭合、turn 2 只认领了输入。</summary>
    private static (IReadOnlyList<SessionEvent> Seed, SessionSeq Boundary) MidTurnSeed()
    {
        var source = Session.Create(Sid("mid-turn-source"));
        source.Append(new TurnStartEvent(1));
        source.Append(User("first"));
        // 上游 :613：turn 1 在闭合之前记过一条 initial 头，于是 fork 之后的
        // 第一个 live 头必须是 resume，而不是另起一条 initial。
        source.Append(new RequestHeaderEvent(
            new EpochHeader
            {
                Config = new LlmCallConfig { Provider = "mock", Model = "mock" },
            },
            RequestHeaderReason.Initial));
        source.Append(new TurnEndEvent(1, new CompletedTurnEnd()));
        source.Append(new TurnStartEvent(2));
        var last = source.Append(User("second"));
        var seed = SessionForkSeed.Build(source.SnapshotEvents(), last.Seq);
        return (seed, last.Seq);
    }

    /// <summary>
    /// 上游 <c>:566</c>：用第一代完整日志作 seed 起 fork，第一个 live 回合号是 <c>2</c>。
    /// </summary>
    [Fact]
    public async Task AForkedAgentContinuesTurnNumbersAfterTheSeedLog()
    {
        var first = await StartAsync(id: "parent");
        await WakeAsync(first, "first");
        var seed = first.Session.SnapshotEvents().ToList();
        Assert.Contains(seed, entry => entry is TurnStartEvent start && start.Turn == 1);

        var forked = await StartAsync(seed: seed, id: "forked");
        await WakeAsync(forked, "continue");

        var live = forked.Session.SnapshotEvents().Skip(seed.Count).ToList();
        Assert.Equal(new long[] { 2 }, live.OfType<TurnStartEvent>().Select(entry => entry.Turn));
        Assert.Single(forked.Requests);
        Assert.Equal(AgentStatus.Idle, forked.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:603</c> 前半：mid-turn 切口的 seed 自带一条 reason 为
    /// <c>forked</c> 的合成 <c>turn/end</c>，之后第一个 live 回合号是 <c>3</c>。
    /// </summary>
    [Fact]
    public async Task AMidTurnForkSeedClosesTheOpenTurnThenStartsAtTurnThree()
    {
        var (seed, boundary) = MidTurnSeed();

        var closer = Assert.Single(
            seed.Where(entry => entry.Seq.Value > boundary.Value)
                .OfType<TurnEndEvent>());
        Assert.IsType<ForkedTurnEnd>(closer.Reason);
        Assert.Same(closer, seed[^1]);

        var forked = await StartAsync(seed: seed, id: "mid-turn-agent");
        await WakeAsync(forked, "continue");

        var live = forked.Session.SnapshotEvents().Skip(seed.Count).ToList();
        Assert.Equal(new long[] { 3 }, live.OfType<TurnStartEvent>().Select(entry => entry.Turn));
        Assert.Single(forked.Requests);
        Assert.Equal(AgentStatus.Idle, forked.Agent.Status);
    }

    /// <summary>
    /// 上游 <c>:603</c> 后半：mid-turn fork 续跑的第一个头理由是 <c>resume</c>，
    /// 助手回复逐字是 <c>branched reply</c>。
    /// </summary>
    [Fact]
    public async Task AMidTurnForkSeedContinuesAsAResumeWithTheBranchedReply()
    {
        var (seed, _) = MidTurnSeed();
        var forked = await StartAsync(seed: seed, id: "mid-turn-resume");
        await WakeAsync(forked, "continue");

        var live = forked.Session.SnapshotEvents().Skip(seed.Count).ToList();
        Assert.Equal(
            new[] { RequestHeaderReason.Resume },
            live.OfType<RequestHeaderEvent>().Select(entry => entry.Reason));
        Assert.Single(forked.Requests);

        var reply = forked.Session.DeriveMessages()[^1];
        Assert.Equal(["assistant", "text:branched reply"], Shape(reply));
        Assert.Equal(AgentStatus.Idle, forked.Agent.Status);
    }

    private sealed class TextAdapter(string text) : LlmAdapter
    {
        /// <inheritdoc />
        public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            yield return new TextDeltaChunk(0, text);
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask.ConfigureAwait(false);
        }
    }

    private sealed class RecordingAdapter(LlmAdapter inner, List<GenerateOptions> requests) : LlmAdapter
    {
        /// <inheritdoc />
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
        {
            requests.Add(options);
            return inner.StreamAsync(options);
        }
    }
}
