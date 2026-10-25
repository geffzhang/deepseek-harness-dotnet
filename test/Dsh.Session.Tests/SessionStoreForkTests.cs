namespace Dsh.Session.Tests;

using Dsh.Ai;
using Dsh.Cordis;

/// <summary>存储级的 fork：边界解析、血脉元数据、四类拒绝。</summary>
/// <remarks>
/// <para>
/// 判据是上游 <c>fork.spec.ts</c> 472 行的 <c>describe('SessionStore.fork')</c> 与
/// <c>describe('fork boundaries inside an open turn')</c> 里<b>存储那一侧</b>的部分。
/// 种子构造本身（合成收尾、继承标记）在 B3.1d 的 <c>SessionForkSeedTests</c> 里逐条测过，
/// 这里只测"存储把哪些参数交给它"——两批合起来才是完整对照。
/// </para>
/// <para>
/// <b>两条上游用例在本仓不可达，理由写在相关用例的备注里</b>：边界是
/// <c>-1</c> / <c>0.5</c> / <c>2^53</c>（<see cref="SessionSeq"/> 在构造期就拒），
/// 以及"日志里序号与下标不一致"（<see cref="Session"/> 的日志私有且只经由
/// <see cref="Session.Append{T}"/> 增长，造不出这种损坏）。两条合成一条 `C120`。
/// </para>
/// </remarks>
public sealed class SessionStoreForkTests
{
    private static SessionId Sid(string value) => new(value);

    private static SessionSeq S(int value) => new(value);

    private static UserMessageEvent UserMessage(string text) =>
        new(Messages.CreateUserMessage([new TextBlock(text)])) { SurfaceOp = SurfaceOp.Append };

    private static async Task<(Context Ctx, SessionStore Store)> SetupAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();

        return (ctx, Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName)));
    }

    /// <summary>追加一个完整回合。</summary>
    private static void AppendClosedTurn(Session session, int turn, string text, TurnEndReason? reason = null)
    {
        session.Append(new TurnStartEvent(turn));
        session.Append(UserMessage(text));
        session.Append(new TurnEndEvent(turn, reason ?? new CompletedTurnEnd()));
    }

    /// <summary>追加一个还开着的回合。</summary>
    private static void AppendOpenTurn(Session session, int turn)
    {
        session.Append(new TurnStartEvent(turn));
        session.Append(UserMessage($"open {turn}"));
    }

    /// <summary>一个子会话的 fork 继承前缀。</summary>
    private static IReadOnlyList<SessionEvent> Inherited(Session session) =>
        session.SnapshotEvents(SessionLogOffset.Zero, session.InheritedEventCount);

    /// <summary>把空的活会话 fork 成空子会话，并且血脉元数据是齐的。</summary>
    /// <remarks>
    /// "空"这条不平凡：空源的边界是 <see langword="null"/>，于是子会话拿到的种子是
    /// **空列表**而不是 <see langword="null"/>——两者的区别在于"显式给了空种子"会写下一条
    /// <c>session/end-seed</c>（`C116`），而 `null` 不会。继承长度是 0，所以那一条标记
    /// 不进继承前缀。
    /// </remarks>
    [Fact]
    public async Task Fork_ForksAnEmptyLiveSessionAsAnEmptyChildWithLineage()
    {
        var (ctx, store) = await SetupAsync();
        var source = store.Create(ctx, Sid("empty-parent"), new CreateSessionOptions
        {
            Meta = new SessionCreationMeta { Cwd = "/workspace" },
        });

        var child = store.Fork(source, null, Sid("empty-child"), ctx);

        Assert.Empty(Inherited(child));
        Assert.Equal(Sid("empty-child"), child.Header.Id);
        Assert.Equal("/workspace", child.Header.Cwd);
        Assert.Equal(Sid("empty-parent"), child.Header.ParentSession);
        Assert.True(child.Header.IsSeeded);
        Assert.Equal(0, child.InheritedEventCount.Value);
        Assert.NotNull(store.Get(Sid("empty-child")));
    }

    /// <summary>缺省边界是源的最后一条；种子与源**不共享外壳**。</summary>
    [Fact]
    public async Task Fork_DefaultsToTheLatestBoundary_AndDetachesTheSeed()
    {
        var (ctx, store) = await SetupAsync();
        var source = store.Create(ctx, Sid("parent"), new CreateSessionOptions
        {
            Meta = new SessionCreationMeta { Cwd = "/workspace" },
        });
        AppendClosedTurn(source, 1, "hello");

        var child = store.Fork(Sid("parent"), null, Sid("child"), ctx);

        Assert.Equal(source.SnapshotEvents().Count, Inherited(child).Count);
        Assert.Equal(source.SnapshotEvents().Count, child.InheritedEventCount.Value);

        // 种子是复制进来的：同一条事件在两边不是同一个外壳。
        Assert.NotSame(source.SnapshotEvents()[1], child.SnapshotEvents()[1]);
        Assert.Equal(Sid("child"), child.Header.Id);
        Assert.Equal("/workspace", child.Header.Cwd);
        Assert.Equal(Sid("parent"), child.Header.ParentSession);
        Assert.True(child.Header.IsSeeded);
    }

    /// <summary>已闭合回合之后追加的"只进日志"事件也会被继承。</summary>
    /// <remarks>
    /// 判据是"最后一条继承了 <c>request/context</c>"，而不是"条数对"：
    /// 按回合切种子会把这条丢掉，而条数断言在"多继承一条别的"时也过得去。
    /// </remarks>
    [Fact]
    public async Task Fork_IncludesLogOnlyEventsAppendedAfterAClosedTurn()
    {
        var (ctx, store) = await SetupAsync();
        var source = store.Create(ctx, Sid("log-only-parent"));
        AppendClosedTurn(source, 1, "hello");
        source.Append(new RequestContextEvent(new RequestContext("mock", "mock")));

        var child = store.Fork(source, null, Sid("log-only-child"), ctx);

        Assert.Equal(source.SnapshotEvents().Count, Inherited(child).Count);
        Assert.Equal("request/context", Inherited(child)[^1].Type);
    }

    /// <summary>源当前有开着的尾部时，仍能从更早的回合边界 fork。</summary>
    [Fact]
    public async Task Fork_FromAnEarlierTurnBoundary_EvenWhenTheSourceHasAnOpenTail()
    {
        var (ctx, store) = await SetupAsync();
        var source = store.Create(ctx, Sid("parent"), new CreateSessionOptions
        {
            Meta = new SessionCreationMeta { Cwd = "/workspace" },
        });

        AppendClosedTurn(source, 1, "first");
        var firstBoundary = source.SnapshotEvents()[^1].Seq;

        AppendClosedTurn(source, 2, "second");
        AppendOpenTurn(source, 3);

        var child = store.Fork(source, firstBoundary, Sid("child-from-first"), ctx);

        Assert.Equal((int)firstBoundary.Value + 1, Inherited(child).Count);
        Assert.Equal(firstBoundary.Value + 1, child.InheritedEventCount.Value);

        var messages = child.DeriveMessages();
        Assert.Single(messages);
        Assert.Equal("first", Assert.IsType<TextBlock>(Assert.IsType<UserMessage>(messages[0]).Content[0]).Text);
    }

    /// <summary>每一种 <c>turn/end</c> 理由都能当显式 fork 边界。</summary>
    /// <remarks>
    /// 六个理由一个一个试，因为"哪些理由算收尾"是**种子的收尾判据**而不是类型判据：
    /// 漏掉一个（比如 <c>interrupted</c>）会让那种日志 fork 出来带一条多余的合成收尾事件。
    /// </remarks>
    [Fact]
    public async Task Fork_AcceptsEveryTurnEndReasonAsAnExplicitBoundary()
    {
        var (ctx, store) = await SetupAsync();

        TurnEndReason[] reasons =
        [
            new CompletedTurnEnd(),
            new AbortedTurnEnd(new UserAgentCancel()),
            new ErrorTurnEnd(new LlmFailure("model failed", "UNKNOWN")),
            new AbortedTurnEnd(new DisposedAgentCancel()),
            new MaxTokensTurnEnd(),
            new InterruptedTurnEnd(),
        ];

        for (var index = 0; index < reasons.Length; index++)
        {
            var source = store.Create(ctx, Sid($"parent-{index}"));
            AppendClosedTurn(source, 1, reasons[index].Kind, reasons[index]);

            var child = store.Fork(source, source.SnapshotEvents()[^1].Seq, Sid($"child-{index}"), ctx);

            Assert.Equal("turn/end", Inherited(child)[^1].Type);
            Assert.Equal(source.Seq.Value, child.InheritedEventCount.Value);
        }
    }

    /// <summary>
    /// 子会话把"从还在跑的父会话里继承来的括号"标进种子里。
    /// </summary>
    /// <remarks>
    /// <b>这条测的是构造期的位置判断，不是持久化那条路。</b> 父会话最后一条是那个括号、
    /// 后面没有 <c>end-seed</c>，于是它对所有者来说是"还开着"；同一个括号在子会话里
    /// 落在 <c>end-seed</c> 之前，于是它属于种子。
    /// </remarks>
    [Fact]
    public async Task Fork_MarksABracketInheritedFromAStillRunningParent()
    {
        var (ctx, store) = await SetupAsync();
        var parent = store.Create(ctx, Sid("bracket-parent"), new CreateSessionOptions
        {
            Meta = new SessionCreationMeta { Cwd = "/workspace" },
        });

        AppendClosedTurn(parent, 1, "work");
        var openSeq = parent.AppendRecord("plugin:test/bracket-open", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = "op-1",
        });

        var child = store.Fork(parent, null, Sid("bracket-child"), ctx);

        // 父会话：括号之后没有 end-seed，于是它是活的。
        Assert.Equal(openSeq, parent.SnapshotEvents()[^1].Seq);
        Assert.DoesNotContain(parent.SnapshotEvents(), evt => evt.Type == "session/end-seed");

        // 子会话：同一个括号在 end-seed 之前，于是它属于种子。
        var boundary = child.SnapshotEvents()[^1];
        Assert.Equal("session/end-seed", boundary.Type);
        Assert.True(boundary.Seq.Value > openSeq.Value);
        Assert.Equal(openSeq.Value + 2, child.FirstLiveSeq.Value);
        Assert.Equal("plugin:test/bracket-open", Inherited(child)[^1].Type);
    }

    /// <summary>非法边界在造子会话之前就被拒。</summary>
    /// <remarks>
    /// <b>上游还有三条边界输入（<c>-1</c>、<c>0.5</c>、<c>2^53</c>）在这里不可达。</b>
    /// <see cref="SessionSeq"/> 的构造函数已经把"非负安全整数"钉在类型上，
    /// 所以"不是安全整数"那条判据本仓根本没有运行期分支（`C120`）。
    /// 可达的两条——"不存在"与"不连续"——都测了；不连续那条需要一份损坏的日志，
    /// 而 <see cref="Session"/> 的日志只经由 <see cref="Session.Append{T}"/> 增长，
    /// 从外部造不出"下标与序号不一致"，所以它同样不可达（同一条 `C120`）。
    /// </remarks>
    [Fact]
    public async Task Fork_RejectsInvalidBoundariesBeforeCreatingAChild()
    {
        var (ctx, store) = await SetupAsync();

        var empty = store.Create(ctx, Sid("empty"));
        var emptyError = Assert.Throws<SessionForkError>(
            () => store.Fork(empty, S(0), Sid("empty-child"), ctx));
        Assert.Equal(SessionForkErrorCode.InvalidBoundary, emptyError.Code);
        Assert.Equal("fork boundary 0 does not exist in session \"empty\" (last seq: none)", emptyError.Message);
        Assert.Null(store.Get(Sid("empty-child")));

        var source = store.Create(ctx, Sid("parent"));
        AppendClosedTurn(source, 1, "hello");

        var pastEnd = Assert.Throws<SessionForkError>(
            () => store.Fork(source, S((int)source.Seq.Value), Sid("past-end"), ctx));
        Assert.Equal(SessionForkErrorCode.InvalidBoundary, pastEnd.Code);
        Assert.Equal(
            $"fork boundary {source.Seq} does not exist in session \"parent\" (last seq: {source.Seq.Value - 1})",
            pastEnd.Message);
        Assert.Null(store.Get(Sid("past-end")));
    }

    /// <summary>未知的活会话 id 被拒。</summary>
    [Fact]
    public async Task Fork_RejectsAnUnknownLiveSessionId()
    {
        var (_, store) = await SetupAsync();

        var error = Assert.Throws<SessionForkError>(() => store.Fork(Sid("missing")));

        Assert.Equal(SessionForkErrorCode.SessionNotFound, error.Code);
        Assert.Equal("session \"missing\" not found", error.Message);
    }

    /// <summary>一个不在存储里的分离会话对象被拒（按 not found，不是 not live）。</summary>
    [Fact]
    public async Task Fork_RejectsADetachedObjectThatIsNotLive()
    {
        var (_, store) = await SetupAsync();
        var detached = Session.Create(Sid("detached"));

        var error = Assert.Throws<SessionForkError>(() => store.Fork(detached));

        Assert.Equal(SessionForkErrorCode.SessionNotFound, error.Code);
        Assert.Equal("session \"detached\" not found", error.Message);
    }

    /// <summary>同 id 但不是活实例的对象被拒为 not live。</summary>
    /// <remarks>
    /// **两个码不能合并。** not found 说"这个会话没了"，not live 说"你手上这份是旧的"——
    /// 前者的补救是重开，后者的补救是换成活实例。合并之后调用方只能猜。
    /// </remarks>
    [Fact]
    public async Task Fork_RejectsAStaleObjectWhoseIdIsLive()
    {
        var (ctx, store) = await SetupAsync();
        store.Create(ctx, Sid("same-id"));
        var stale = Session.Create(Sid("same-id"));

        var error = Assert.Throws<SessionForkError>(() => store.Fork(stale));

        Assert.Equal(SessionForkErrorCode.SessionNotLive, error.Code);
        Assert.Equal("session \"same-id\" is not the live store instance", error.Message);
    }

    /// <summary>子会话 id 已被占用时给的是带码的 fork 拒绝，而不是普通错误。</summary>
    [Fact]
    public async Task Fork_RejectsADuplicateChildId()
    {
        var (ctx, store) = await SetupAsync();
        var source = store.Create(ctx, Sid("parent"));
        AppendClosedTurn(source, 1, "hello");
        store.Create(ctx, Sid("child"));

        var error = Assert.Throws<SessionForkError>(() => store.Fork(source, null, Sid("child"), ctx));

        Assert.Equal(SessionForkErrorCode.SessionAlreadyExists, error.Code);
        Assert.Equal("session \"child\" already exists", error.Message);
    }

    /// <summary>id 冲突的判据排在边界判据之前——开着的源也不会先报边界错。</summary>
    /// <remarks>
    /// 顺序不是偶然：调用方拿到的第一个错误决定它先改哪一边。
    /// 先报"边界不合法"会让一个 id 撞车的问题看起来像调用参数的问题。
    /// </remarks>
    [Fact]
    public async Task Fork_RejectsADuplicateChildIdBeforeValidatingTheBoundary()
    {
        var (ctx, store) = await SetupAsync();
        var source = store.Create(ctx, Sid("open-parent"));
        source.Append(new TurnStartEvent(1));
        store.Create(ctx, Sid("child"));

        var error = Assert.Throws<SessionForkError>(() => store.Fork(source, null, Sid("child"), ctx));

        Assert.Equal(SessionForkErrorCode.SessionAlreadyExists, error.Code);
    }
}
