namespace Dsh.Session.Tests;

using Dsh.Ai;
using Dsh.Cordis;

/// <summary>
/// 插件自有消息投影按 fiber 注册、卸载后所有借用过它的会话一律失效
/// （上游 <c>packages/core/session/tests/message-projections.spec.ts</c> 的
/// <c>describe('plugin-owned message projections')</c> 尾部 <c>:62</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：第八次「旧判断被证伪后回头重判它压住的其它族」。</b>
/// 余账把这一格记成「只余 <c>:62</c> 的 fiber 卸载一族」，而
/// <c>SurfaceManagerTests.InvalidatesCachedMessagesWhenAUsedProjectionIsRemoved</c>
/// 与 <c>InvalidatesAPendingPlanWhoseProjectionIsRemoved</c> 其实是
/// <b>手写 <c>SurfaceManager</c> ＋ <c>projections.Clear()</c></b> 的单元判据：
/// 它们从没走过 <c>SessionStore.RegisterMessageProjection</c> →
/// <c>IEffectHandle.DisposeAsync()</c> 这条入口，也不判
/// 「live／pending／child／restored 四种会话」与「五个 API」。
/// 本仓设施逐件齐备：<c>SessionStore.MessageProjections</c> 是活列表，
/// <c>Prepare</c>／<c>Fork</c>／<c>Create</c> 都把<b>同一份</b>
/// <c>_projections</c> 交给 <c>SurfaceManager</c>，
/// <c>SurfaceManager.AssertProjections()</c> 在 <c>Nodes</c>／
/// <c>ReplaceGeneration</c>／<c>ContentGeneration</c>／<c>ValidateNext</c>／
/// <c>DeriveEventMessage</c> 五处都先查引用相等 ⇒ 入口判据完全可落。
/// ⇒ <b>「单元判据判过 ≠ 入口判据判过」</b>。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游用 <c>declare module</c> 扩一个 <c>'test/project'</c> 事件，
/// 本仓 <c>UnknownSessionEvent(string EventType, object? Data)</c> 承载任意类型，
/// <c>SurfaceFolding.PlanEvent</c> 按 <c>projection.Type == evt.Type</c> 匹配 ⇒ 保形；
/// 上游投影读 <c>event.data.text</c> 决定替换文本，本仓改钉固定文本
/// <c>changed</c>（同一后果：派生历史真的被插件改写过）。
/// 上游 <c>fiber.dispose()</c> ⇒ 本仓 <c>IEffectHandle.DisposeAsync()</c>
/// （<c>SessionStore</c> 头注已写明它是「fiber 拥有的销毁句柄」）；
/// <c>ctx.sessions.messageProjections</c> ⇒ <c>Store.MessageProjections</c>；
/// <c>ctx.sessions.fork/prepare</c> ⇒ <c>Store.Fork/Prepare</c>；
/// <c>expect(...).toThrow(/was removed or replaced/)</c> ⇒
/// <c>Assert.Throws&lt;InvalidOperationException&gt;</c> ＋逐字文案。
/// 一条 <c>it</c> 按观察点拆成三条同族 <c>[Fact]</c>（注册生命周期／
/// 四会话五 API 全失效／已派生快照与原始载荷逐字保真），
/// <b>不虚增报数</b>，每条都配独立正对照。
/// </para>
/// </remarks>
public sealed class ProjectionOwnerLifetimeTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessageEvent Input(Session session) =>
        session.Append(new UserMessageEvent(
            Messages.CreateUserMessage([new TextBlock("original")]))
        {
            SurfaceOp = SurfaceOp.Append,
        });

    private static UnknownSessionEvent Project() => new("test/project", null);

    /// <summary>把消息逐字段压成文本序列（record 的容器字段按引用比，不能直接 Equal）。</summary>
    private static List<string> Shape(IReadOnlyList<Message> messages) =>
        messages
            .SelectMany(message => new[] { message.Role }
                .Concat(message.Content.Select(block =>
                    block is TextBlock text ? "text:" + text.Text : block.GetType().Name)))
            .ToList();

    private static List<string> SourceContent(UserMessageEvent source) =>
        source.Message.Content
            .Select(block => block is TextBlock text ? "text:" + text.Text : block.GetType().Name)
            .ToList();

    /// <summary>装好的一套：一个注册过的投影、四种会话、拆解前的派生快照。</summary>
    private sealed record Fixture(
        SessionStore Store,
        IEffectHandle Handle,
        Session Live,
        Session Pending,
        Session Child,
        Session Restored,
        UserMessageEvent Source,
        IReadOnlyList<Message> Before);

    private static async Task<Fixture> BuildAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        var store = Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));

        var handle = store.RegisterMessageProjection(new ReplacingProjection());

        var live = store.Create(id: Sid("live"));
        var source = Input(live);
        live.Append(Project());

        var pending = store.Create(id: Sid("pending"));
        _ = Input(pending);
        pending.Append(Project());

        var before = live.DeriveMessages();
        var child = store.Fork(live);
        var restored = store.Prepare(
            null,
            Sid("restore"),
            new RestoredSessionOptions
            {
                Seed = live.SnapshotEvents().ToList(),
                Meta = live.Header with { Id = Sid("restore") },
                InheritedEventCount = live.InheritedEventCount,
                EventState = SessionSeedEventState.SharedFrozen,
            });

        return new Fixture(store, handle, live, pending, child, restored, source, before);
    }

    /// <summary>上游 <c>for (const session of [live, pending, child, restored])</c> 的五个读。</summary>
    private static Func<object>[] Reads(Session session, UserMessageEvent source) =>
    [
        () => session.DeriveMessages(),
        () => session.DeriveEventMessage(source)!,
        () => session.Surface.ReplaceGeneration,
        () => session.Surface.ContentGeneration,
        () => session.Append(new TurnStartEvent(1)),
    ];

    /// <summary>
    /// 上游 <c>:62</c> 前半：同一类型第二次注册被拒；拆解之前
    /// fork／restore／pending 三种会话的派生历史与 live 逐字对齐；
    /// 拆解之后注册的投影列表空了。
    /// </summary>
    [Fact]
    public async Task ADisposedProjectionOwnerDeregistersAndLeavesDerivedHistoryAligned()
    {
        var fixture = await BuildAsync();

        var duplicate = Assert.Throws<InvalidOperationException>(
            () => fixture.Store.RegisterMessageProjection(new ReplacingProjection()));
        Assert.Contains("is already registered", duplicate.Message);
        Assert.Single(fixture.Store.MessageProjections);

        var expected = Shape(fixture.Before);
        Assert.Contains("text:changed", expected);
        Assert.Equal(expected, Shape(fixture.Pending.DeriveMessages()));
        Assert.Equal(expected, Shape(fixture.Child.DeriveMessages()));
        Assert.Equal(expected, Shape(fixture.Restored.DeriveMessages()));

        await fixture.Handle.DisposeAsync();
        Assert.Empty(fixture.Store.MessageProjections);
    }

    /// <summary>
    /// 上游 <c>:62</c> 中段：拆解之后四种会话的五个 API 全部抛
    /// <c>was removed or replaced</c>。
    /// </summary>
    /// <remarks>
    /// <b>正对照：</b>拆解之前 live 的五个读全部成功；
    /// 否则「什么都不做也抛」会让二十条断言一起绿得有理。
    /// </remarks>
    [Fact]
    public async Task EverySessionMadeFromADisposedProjectionRejectsAllFiveReads()
    {
        var fixture = await BuildAsync();

        foreach (var read in Reads(fixture.Live, fixture.Source))
        {
            _ = read();
        }

        await fixture.Handle.DisposeAsync();
        Assert.Empty(fixture.Store.MessageProjections);

        var sessions = new[] { fixture.Live, fixture.Pending, fixture.Child, fixture.Restored };
        var checkedReads = 0;
        foreach (var session in sessions)
        {
            foreach (var read in Reads(session, fixture.Source))
            {
                var error = Assert.Throws<InvalidOperationException>(() => { _ = read(); });
                Assert.Contains("was removed or replaced", error.Message);
                checkedReads++;
            }
        }

        Assert.Equal(20, checkedReads);
    }

    /// <summary>
    /// 上游 <c>:62</c> 末段：已经派生出来的快照与原始事件载荷逐字保真
    /// （<c>changed</c>／<c>original</c>），卸载插件不许回写它们。
    /// </summary>
    [Fact]
    public async Task ADerivedSnapshotAndItsSourcePayloadSurviveProjectionTeardownVerbatim()
    {
        var fixture = await BuildAsync();

        Assert.Single(fixture.Before);
        Assert.Contains("text:changed", Shape(fixture.Before));
        Assert.Equal(["text:original"], SourceContent(fixture.Source));
        Assert.Single(
            fixture.Live.SnapshotEvents(),
            entry => string.Equals(entry.Type, "test/project", StringComparison.Ordinal));

        await fixture.Handle.DisposeAsync();
        Assert.Empty(fixture.Store.MessageProjections);

        Assert.Single(fixture.Before);
        Assert.Contains("text:changed", Shape(fixture.Before));
        Assert.Equal(["text:original"], SourceContent(fixture.Source));
    }

    /// <summary>把最新节点的内容换成 <c>changed</c>（上游 projection 的等价物）。</summary>
    private sealed class ReplacingProjection : ISessionMessageProjection
    {
        public string Type => "test/project";

        public IReadOnlyDictionary<SessionSeq, Message> Project(
            SessionEvent evt,
            SessionMessageProjectionContext context)
        {
            var target = context.Nodes[^1];
            var index = (int)(target.Value - context.BaseSeq.Value);
            var message = SessionSurfaceGuards.DeriveEventMessage(context.Events[index])
                ?? throw new InvalidOperationException("projection has no message to rewrite");

            return new Dictionary<SessionSeq, Message>
            {
                [target] = new UserMessage(message.Id, [new TextBlock("changed")], UserMessageSource.Instance),
            };
        }
    }
}
