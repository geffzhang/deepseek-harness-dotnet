namespace Dsh.AgentLoop.Tests;

using System.Globalization;
using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// `ReactLoopInbox` 与 `inbox` 投影单元（上游 <c>packages/core/agent-loop/tests/inbox.spec.ts</c> 的 7 个 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>7 个 <c>it</c> 逐条落地，一条不少。</b> 每一条的名字都保留上游那句英文原意，
/// 便于与 spec 对照；remarks 里写"它判的是哪一件后果"以及"哪种错法能让它红"。
/// </para>
/// <para>
/// <b>另外 8 条是本仓自己补的，理由都在各自的 remarks 里。</b> 上游那份 spec
/// 一次都没碰 <c>claim</c>（唯一真的<b>消费</b>队列的方法）、没有判过两条列表的
/// <b>扫描顺序</b>、没有判过"空操作不落事件"、没判过坐标守卫的其余分支、
/// 没判过"同一次改动里丢弃先于插入"、没判过插入列表的<b>脱钩</b>、
/// 没判过"一个监听器抛错不拖累别人"，也没有直接判过 wire schema 的规范化。
/// 这几件事各有一条**静默**错的路径。
/// </para>
/// <para>
/// <b>⚠️ 判据一律落在落盘文本上。</b> 消息的相等性是引用级的（<c>Messages.cs</c> 刻意如此），
/// 投影里读回来的是另一份解出来的实例，所以 <c>Assert.Equal</c> 比对象永远假红、
/// 而"只比 id"会把内容与来源上的错放过去。见 <see cref="Harness.Text(Message)"/>。
/// </para>
/// </remarks>
public sealed class ReactLoopInboxTests
{
    // ---- 上游 7 个 it ---------------------------------------------------------

    /// <summary>读的是共享的投影，自己并不拥有那份注册。</summary>
    /// <remarks>
    /// <b>判三件事，缺一条就少一种错法。</b> ① 两个门面读到同一份状态（"状态长在门面上"会红）；
    /// ② 快照里的值与读到的值一致（"门面自己折日志、注册表另记一份"会红）；
    /// ③ 撤销注册之后读取<b>当场抛</b>（"注册没了就读到空队列"会让调用方以为输入被消费掉了）。
    /// 第 ③ 条另有一半：撤销之后 <c>TryGetState</c> 必须是 <see langword="false"/> 而不是一个旧值。
    /// </remarks>
    [Fact]
    public async Task ReadsTheSharedProjectionWithoutOwningItsRegistration()
    {
        var stack = await Harness.StartAsync();
        var unregister = stack.RegisterInbox();
        var session = stack.NewSession("inbox-projection");
        var pending = Harness.Message("pending");
        session.Append(new AgentInboxSplicedEvent(InboxTarget.NextTurn, 0, [pending]));

        var first = stack.InboxFor(session);
        var second = stack.InboxFor(session);

        Harness.MessagesAre([pending], first.NextTurn);
        Harness.MessagesAre([pending], second.NextTurn);
        Assert.Equal(
            Harness.State([pending], []),
            Harness.Text(stack.Projections.Snapshot(session).Values[InboxProjectionUnit.ProjectionKey]));

        unregister();

        Assert.False(stack.Projections.TryGetState(session, InboxProjectionUnit.ProjectionKey, out _));
        var error = Assert.Throws<InvalidOperationException>(() => { _ = first.NextTurn; });
        Assert.Contains("its projection registration is not active", error.Message, StringComparison.Ordinal);
        Assert.Contains(session.Id.Value, error.Message, StringComparison.Ordinal);
    }

    /// <summary>重建时拒掉说不通的坐标与跨列表重复的身份。</summary>
    /// <remarks>
    /// <b>两格的差别只在"哪一句带原因"。</b> 外层一律
    /// <c>invalid persisted inbox splice at session seq N</c>（N 是那条事件的序号），
    /// 具体原因做内层：坐标越界是 <c>invalid inbox splice</c>，身份重复是
    /// <c>message "&lt;id&gt;" is already pending</c>。
    /// 把原因写进外层会让"日志第几条坏了"消失；把外层写成原因则会让调用方无法定位。
    /// </remarks>
    [Fact]
    public async Task RejectsInvalidDurableCoordinatesAndDuplicateIdentitiesDuringReconstruction()
    {
        var outOfRange = await Harness.ReconstructAsync(
            "invalid-inbox-range",
            session => session.Append(new AgentInboxSplicedEvent(InboxTarget.NextTurn, 0, [])
            {
                RemovedCount = 1,
            }));

        Assert.Equal("invalid persisted inbox splice at session seq 0", outOfRange.Message);
        Assert.Equal("invalid inbox splice", outOfRange.InnerException?.Message);

        var pending = Harness.Message("duplicate");
        var duplicate = await Harness.ReconstructAsync(
            "invalid-inbox-duplicate",
            session =>
            {
                session.Append(new AgentInboxSplicedEvent(InboxTarget.NextTurn, 0, [pending]));
                session.Append(new AgentInboxSplicedEvent(InboxTarget.NextStep, 0, [pending]));
            });

        Assert.Equal("invalid persisted inbox splice at session seq 1", duplicate.Message);
        Assert.Equal(Harness.AlreadyPending(pending), duplicate.InnerException?.Message);
    }

    /// <summary>折叠里坐标守卫的四个分支各自都能拒。</summary>
    /// <remarks>
    /// <para>
    /// <b>判据是一条合取，所以每一支都要有自己的输入。</b> 上游那句是
    /// <c>!Number.isSafeInteger(start) || start &lt; 0 || start &gt; len
    /// || !Number.isSafeInteger(removedCount) || removedCount &lt; 0
    /// || start + removedCount &gt; len</c>；本仓表达不出前两个 <c>isSafeInteger</c>
    /// （参数是 <see cref="long"/>），其余四支在这里各来一行。
    /// </para>
    /// <para>
    /// <b>少了 <c>removedCount &lt; 0</c> 那一支不会立即抛同样的错。</b> 它会走到
    /// <c>inbox[-1]</c>，于是内层换成越界异常——外层那句仍然是同一句，所以
    /// <b>只断言外层就抓不住</b>。这也是这条用例断言内层文案的原因。
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData(0L, 1L)]
    [InlineData(-1L, 0L)]
    [InlineData(2L, 0L)]
    [InlineData(0L, -1L)]
    public async Task RejectsEveryUnnormalizedCoordinateBranch(long start, long? removedCount)
    {
        var error = await Harness.ReconstructAsync(
            "invalid-inbox-coordinates",
            session => session.Append(new AgentInboxSplicedEvent(InboxTarget.NextTurn, start, [])
            {
                RemovedCount = removedCount,
            }));

        Assert.Equal("invalid persisted inbox splice at session seq 0", error.Message);
        Assert.Equal("invalid inbox splice", error.InnerException?.Message);
    }

    /// <summary>fork 出来的子会话把继承前缀里的 inbox 事件也折进来。</summary>
    /// <remarks>
    /// <b>判两件事。</b> ① 子会话的继承切口等于父会话当时的事件数（"切口算错"会让子会话
    /// 把父会话的事件当自己的重放一遍）；② 子会话之后自己追加的排在那条继承的<b>后面</b>
    /// （"继承前缀被当成外来事件丢掉"会让第二条读到 <c>[own]</c>）。
    /// </remarks>
    [Fact]
    public async Task ProjectsInheritedInboxEventsInAForkedSession()
    {
        var stack = await Harness.StartAsync();
        _ = stack.RegisterInbox();
        var parent = stack.NewSession("inbox-fork-parent");
        var parentInbox = stack.InboxFor(parent);
        var inherited = Harness.Message("parent pending");
        parentInbox.Append(InboxTarget.NextTurn, inherited);

        var child = stack.Store.Fork(parent, childSessionId: new SessionId("inbox-fork-child"));
        var childInbox = stack.InboxFor(child);

        Assert.Equal(parent.SnapshotEvents().Count, child.InheritedEventCount.Value);
        Harness.MessagesAre([inherited], childInbox.NextTurn);

        var own = Harness.Message("child pending");
        childInbox.Append(InboxTarget.NextTurn, own);
        Harness.MessagesAre([inherited, own], childInbox.NextTurn);
    }

    /// <summary>投影 cell 在 <c>session/event</c> 的观察者之前就已经更新。</summary>
    /// <remarks>
    /// <para>
    /// <b>这是 <c>IInbox</c> 的顺序契约：先落日志（含推进投影）、再发通知。</b> 判据是
    /// "在 <c>session/event</c> 的监听器里读投影，读到的是<b>新</b>值"——把两件事的顺序写反
    /// 不会报任何错，症状是"监听器看到的队列永远慢一步"。
    /// </para>
    /// <para>
    /// <b>⚠️ 断言不许写在回调里。</b> 通知路径对监听器的异常有自己的处理（它必须容错），
    /// 于是回调里抛出的断言可能被吞掉、用例照样绿。这里只记值，出门再判。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task UpdatesTheProjectionCellBeforeSessionObserversRun()
    {
        var stack = await Harness.StartAsync();
        _ = stack.RegisterInbox();
        var session = stack.NewSession("inbox-live-projection");
        var inbox = stack.InboxFor(session);
        var pending = Harness.Message("direct");

        string? observed = null;
        stack.Ctx.On(SessionStore.EventEvent, args =>
        {
            if (ReferenceEquals(args[0], session) && args[1] is AgentInboxSplicedEvent)
            {
                observed = stack.Projections.TryGetState(session, InboxProjectionUnit.ProjectionKey, out var state)
                    ? Harness.Text(state!.AsObject()[InboxTarget.NextTurnValue])
                    : "<registration not active>";
            }

            return null;
        });

        inbox.Append(InboxTarget.NextTurn, pending);

        Assert.Equal("[" + Harness.Text(pending) + "]", observed);
        Assert.Equal(
            Harness.State([pending], []),
            Harness.Text(stack.Projections.Snapshot(session).Values[InboxProjectionUnit.ProjectionKey]));
    }

    /// <summary>按身份跨两条列表替换一条待处理消息。</summary>
    /// <remarks>
    /// <b>判四条。</b> ① 找不到身份时返回 <see langword="false"/> 且不落事件；
    /// ② 两条列表各能被替换到；③ 丢弃通知只发被替换掉的那两条（<c>[original, nextStep]</c>），
    /// 插入通知按发生顺序累积（<c>[original, nextStep, replacement, editedStep]</c>）——
    /// 这一格钉住"替换 = 一次 splice，删的发丢弃、插的发插入"；
    /// ④ 替换成一条<b>已经在另一条列表里</b>的消息会被拒，文案带的是撞上的那个 id。
    /// ④ 的顺序问题是本仓补的那条用例（<see cref="RejectsDuplicateIdentitiesInTheNaturalStateOrder"/>）。
    /// </remarks>
    [Fact]
    public async Task ReplacesAPendingMessageByIdentityAcrossBothLists()
    {
        var stack = await Harness.StartAsync();
        _ = stack.RegisterInbox();
        var session = stack.NewSession("replace-inbox");
        var inbox = stack.InboxFor(session);

        var inserted = new List<UserMessage>();
        var discarded = new List<UserMessage>();
        var order = new List<(string Kind, UserMessage Message)>();
        stack.Ctx.On(AgentInboxEvents.Inserted, args =>
        {
            inserted.Add(Assert.IsType<AgentInboxInsertedPayload>(args[0]!).Message);
            order.Add(("inserted", Assert.IsType<AgentInboxInsertedPayload>(args[0]!).Message));
            return null;
        });
        stack.Ctx.On(AgentInboxEvents.Discarded, args =>
        {
            discarded.Add(Assert.IsType<AgentInboxDiscardedPayload>(args[0]!).Message);
            order.Add(("discarded", Assert.IsType<AgentInboxDiscardedPayload>(args[0]!).Message));
            return null;
        });

        var original = Harness.Message("original");
        var nextStep = Harness.Message("step");
        var replacement = Harness.Message("replacement");
        var editedStep = nextStep with { Content = [new TextBlock("edited step")] };

        inbox.Append(InboxTarget.NextTurn, original);
        inbox.Append(InboxTarget.NextStep, nextStep);

        var before = session.SnapshotEvents().Count;
        Assert.False(inbox.Replace(Harness.Message("missing").Id, replacement));
        Assert.Equal(before, session.SnapshotEvents().Count);

        Assert.True(inbox.Replace(original.Id, replacement));
        Assert.True(inbox.Replace(nextStep.Id, editedStep));

        Harness.MessagesAre([replacement], inbox.NextTurn);
        Harness.MessagesAre([editedStep], inbox.NextStep);
        Harness.MessagesAre([original, nextStep], discarded);
        Harness.MessagesAre([original, nextStep, replacement, editedStep], inserted);

        // 同一次替换里"丢弃"先于"插入"：反过来不会报错，症状是监听器先看见新消息、
        // 后看见它替换掉的那条（于是它没法把两者对上）。上游把两条列表分开断言，
        // 这一格是本仓补的——顺序只有在同一条有序日志里才看得见。
        Assert.Equal(
            ["inserted", "inserted", "discarded", "inserted", "discarded", "inserted"],
            order.Select(entry => entry.Kind).ToArray());
        Harness.MessagesAre(
            [original, nextStep, original, replacement, nextStep, editedStep],
            order.Select(entry => entry.Message));

        var duplicate = Assert.Throws<InvalidOperationException>(
            () => inbox.Replace(editedStep.Id, replacement));
        Assert.Equal(Harness.AlreadyPending(replacement), duplicate.Message);
    }

    /// <summary>归一化 splice 坐标、拒掉重复身份、并如实报告"一条也没删掉"。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游这一格有一支本仓表达不出来：<c>Number.NaN</c> 的位置。</b> 上游传
    /// <c>splice('next-turn', NaN, NaN, [first, second])</c>，靠 <c>Math.trunc</c> 与
    /// <c>Number.isNaN</c> 把它折成 0；本仓的参数是 <see cref="int"/>，"不是数字的起点"
    /// 在签名上就不存在（`C238`）。于是这里传 <c>0</c> —— <b>同一件事的结果，少了那条守卫</b>。
    /// 负坐标（<c>-1</c>）与越界在这条用例里是真的走到的。
    /// </para>
    /// <para>
    /// <b>另一格判"一条也没删掉时 <c>removedCount</c> 与 <c>outcome</c> 都不写"。</b>
    /// 上游用展开条件造这个形状（<c>...(actualDeleteCount === 0 ? {} : { removedCount })</c>）。
    /// 写成恒在不会报错，只是与上游日志逐字节对不上——所以判据必须落在 <c>data</c> 的文本上。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task NormalizesSpliceCoordinatesRejectsDuplicateIdentitiesAndReportsMissingRemovals()
    {
        var stack = await Harness.StartAsync();
        _ = stack.RegisterInbox();
        var session = stack.NewSession("splice-inbox");
        var inbox = stack.InboxFor(session);

        var first = Harness.Message("first");
        var second = Harness.Message("second");
        var prefixed = Harness.Message("prefixed");

        _ = inbox.Splice(InboxTarget.NextTurn, 0, 0, [first, second]);
        Harness.MessagesAre([first, second], inbox.NextTurn);
        Assert.Equal(
            Harness.SpliceData(InboxTarget.NextTurn, 0, null, [first, second], canceled: false),
            Harness.Data(session.SnapshotEvents()[^1]));

        Harness.MessagesAre([second], inbox.Splice(InboxTarget.NextTurn, -1, 1, []));
        Assert.Equal(
            Harness.SpliceData(InboxTarget.NextTurn, 1, 1, [], canceled: true),
            Harness.Data(session.SnapshotEvents()[^1]));

        inbox.Prepend(InboxTarget.NextTurn, prefixed);
        Harness.MessagesAre([prefixed, first], inbox.NextTurn);
        Assert.False(inbox.Remove(second.Id));

        var duplicate = Assert.Throws<InvalidOperationException>(
            () => inbox.Append(InboxTarget.NextStep, first));
        Assert.Equal(Harness.AlreadyPending(first), duplicate.Message);
    }

    /// <summary>清空两条列表，并把每一次清空都落成一条可重建的取消。</summary>
    /// <remarks>
    /// <para>
    /// <b>判三件事。</b> ① 顺序是<b>先 next-step 后 next-turn</b>：丢弃通知的到达顺序
    /// （<c>[nextStep, nextTurn]</c>）与两条事件在日志里的顺序都必须一致——写反不报错，
    /// 症状是"用户看到的取消顺序与队列层次不符"；
    /// ② 每条事件的 <c>data</c> 逐字节是
    /// <c>{"target":...,"start":0,"removedCount":1,"inserted":[],"outcome":"canceled"}</c>
    /// （键序、空数组、<c>outcome</c> 字面量一起钉住）；
    /// ③ 已经空了再清一次**不落事件**——"清空一条空队列"不该在日志里留下噪音，
    /// 而空操作落一条 <c>removedCount</c> 缺席的事件是很难在事后分辨出来的。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ClearsBothPendingListsAsDurableCancellations()
    {
        var stack = await Harness.StartAsync();
        _ = stack.RegisterInbox();
        var session = stack.NewSession("clear-inbox");
        var inbox = stack.InboxFor(session);

        var discarded = new List<UserMessage>();
        stack.Ctx.On(AgentInboxEvents.Discarded, args =>
        {
            discarded.Add(Assert.IsType<AgentInboxDiscardedPayload>(args[0]!).Message);
            return null;
        });

        var nextTurn = Harness.Message("turn");
        var nextStep = Harness.Message("step");
        inbox.Append(InboxTarget.NextTurn, nextTurn);
        inbox.Append(InboxTarget.NextStep, nextStep);
        var beforeClear = session.SnapshotEvents().Count;

        inbox.Clear();

        Assert.Empty(inbox.NextTurn);
        Assert.Empty(inbox.NextStep);
        Assert.False(inbox.HasPending);
        Harness.MessagesAre([nextStep, nextTurn], discarded);

        string[] expected =
        [
            Harness.SpliceData(InboxTarget.NextStep, 0, 1, [], canceled: true),
            Harness.SpliceData(InboxTarget.NextTurn, 0, 1, [], canceled: true),
        ];
        Assert.Equal(
            expected,
            session.SnapshotEvents(new SessionLogOffset(beforeClear)).Select(Harness.Data).ToArray());

        inbox.Clear();
        Assert.Equal(beforeClear + 2, session.SnapshotEvents().Count);
    }

    // ---- 本仓自己补的 4 条 ----------------------------------------------------

    /// <summary>领走队列：先 next-step 的全部、再那条排队的回合，且一条都不算"被丢弃"。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游那份 spec 一次都没碰 <c>claim</c>。</b> 它是这一片里唯一真的<b>消费</b>队列的方法，
    /// 而它的三位（顺序、丢弃与否、通知载荷）各有一条静默错的路径：
    /// </para>
    /// <para>
    /// ① <b>顺序</b>是"先 next-step 全部、再那条 turn"——反了不会报错，症状是模型先看到
    /// 下回合的提示再看到本步的插话；② <b><c>discardRemoved: false</c></b>：被领走的东西
    /// 是"消费"不是"取消"，多发一条丢弃通知的症状是"用户以为自己发的话被吞了"；
    /// ③ <b>通知载荷带回合号</b>，而 <c>inserted</c>/<c>discarded</c> 不带——
    /// 少了那个参数，监听器无法把一批消息归到某个回合。空队列再领一次<b>不落事件、不发通知</b>。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ConsumesNextStepInputBeforeTheQueuedTurnAndNeverDiscards()
    {
        var stack = await Harness.StartAsync();
        _ = stack.RegisterInbox();
        var session = stack.NewSession("claim-inbox");
        var inbox = stack.InboxFor(session);

        var stepOne = Harness.Message("step-one");
        var stepTwo = Harness.Message("step-two");
        var queued = Harness.Message("queued");
        inbox.Append(InboxTarget.NextStep, stepOne);
        inbox.Append(InboxTarget.NextStep, stepTwo);
        inbox.Append(InboxTarget.NextTurn, queued);

        var claimed = new List<(UserMessage Message, long Turn)>();
        var discarded = new List<UserMessage>();
        stack.Ctx.On(AgentInboxEvents.Claimed, args =>
        {
            var claimedPayload = Assert.IsType<AgentInboxClaimedPayload>(args[0]!);
            claimed.Add((claimedPayload.Message, claimedPayload.Turn));
            return null;
        });
        stack.Ctx.On(AgentInboxEvents.Discarded, args =>
        {
            discarded.Add(Assert.IsType<AgentInboxDiscardedPayload>(args[0]!).Message);
            return null;
        });

        var before = session.SnapshotEvents().Count;
        Harness.MessagesAre([stepOne, stepTwo, queued], inbox.Claim(InboxTarget.NextTurn, 7));

        Assert.Equal(3, claimed.Count);
        Harness.MessagesAre([stepOne, stepTwo, queued], claimed.Select(call => call.Message));
        Assert.All(claimed, call => Assert.Equal(7, call.Turn));
        Assert.Empty(discarded);

        Assert.Empty(inbox.NextStep);
        Assert.Empty(inbox.NextTurn);
        Assert.False(inbox.HasPending);

        // 两条 splice 都不带 outcome：被领走的不是被取消的。
        string[] expected =
        [
            Harness.SpliceData(InboxTarget.NextStep, 0, 2, [], canceled: false),
            Harness.SpliceData(InboxTarget.NextTurn, 0, 1, [], canceled: false),
        ];
        Assert.Equal(
            expected,
            session.SnapshotEvents(new SessionLogOffset(before)).Select(Harness.Data).ToArray());

        var after = session.SnapshotEvents().Count;
        Assert.Empty(inbox.Claim(InboxTarget.NextTurn, 8));
        Assert.Equal(after, session.SnapshotEvents().Count);
        Assert.Equal(3, claimed.Count);
    }

    /// <summary>重复身份按<b>整份状态的自然顺序</b>报，不是"被改的那条在前"。</summary>
    /// <remarks>
    /// <para>
    /// <b>这一格是上游没有判据、而实现很容易写反的一处。</b> 上游 <c>mutate</c> 的两支分别是
    /// <c>[...candidate, ...state['next-step']]</c> 与
    /// <c>[..., ...candidate]</c> —— 看上去是"被改的那条在前"，其实两支都是
    /// <c>next-turn</c> 在前（<c>apply</c> 里那两支同理）。我第一版就按"被改的那条在前"
    /// 写了实现，注释也跟着写错了。
    /// </para>
    /// <para>
    /// <b>夹具必须让两条列表各撞一次，否则这个顺序观测不到。</b> 这里往 <c>next-step</c>
    /// 插 <c>[queued, step]</c>：<c>queued</c> 与 <c>next-turn</c> 里那条撞、<c>step</c> 与
    /// <c>next-step</c> 里那条撞。自然顺序先扫到 <c>queued</c> ⇒ 报它；若按"被改的那条在前"
    /// 扫，先撞上的是 <c>step</c>。写侧（<c>mutate</c>）与折叠侧（<c>apply</c>）各判一次：
    /// 两处是两份实现，只判一处的话另一处写反仍然全绿。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RejectsDuplicateIdentitiesInTheNaturalStateOrder()
    {
        var stack = await Harness.StartAsync();
        _ = stack.RegisterInbox();
        var session = stack.NewSession("order-inbox");
        var inbox = stack.InboxFor(session);

        var queued = Harness.Message("queued");
        var step = Harness.Message("step");
        inbox.Append(InboxTarget.NextTurn, queued);
        inbox.Append(InboxTarget.NextStep, step);

        var written = Assert.Throws<InvalidOperationException>(
            () => inbox.Splice(InboxTarget.NextStep, 0, 0, [queued, step]));
        Assert.Equal(Harness.AlreadyPending(queued), written.Message);

        var folded = await Harness.ReconstructAsync(
            "invalid-inbox-order",
            seeded =>
            {
                seeded.Append(new AgentInboxSplicedEvent(InboxTarget.NextTurn, 0, [queued]));
                seeded.Append(new AgentInboxSplicedEvent(InboxTarget.NextStep, 0, [step]));
                seeded.Append(new AgentInboxSplicedEvent(InboxTarget.NextStep, 0, [queued, step]));
            });

        Assert.Equal("invalid persisted inbox splice at session seq 2", folded.Message);
        Assert.Equal(Harness.AlreadyPending(queued), folded.InnerException?.Message);
    }

    /// <summary>坐标两端都夹紧，而一次什么也不改的 splice 不落事件。</summary>
    /// <remarks>
    /// <b>判两件事，第二件上游没有判据。</b> ① 起点越界夹到末尾、负数从尾部数再夹到 0
    /// （<c>Math.min</c>/<c>Math.max</c> 少写一支的症状是"抛下标越界"或"删错了位置"）；
    /// ② <b>删 0 条且不插入 ⇒ 直接返回、不落事件</b>（上游那句
    /// <c>if (actualDeleteCount === 0 &amp;&amp; inserted.length === 0) return []</c>）。
    /// 少了这一支，症状是队列里每读一次就多一条 <c>removedCount</c> 缺席的空事件——
    /// 日志变长、投影不变，没有任何一处会红。
    /// </remarks>
    [Fact]
    public async Task ClampsCoordinatesAndTreatsAnEmptyChangeAsNoEvent()
    {
        var stack = await Harness.StartAsync();
        _ = stack.RegisterInbox();
        var session = stack.NewSession("clamp-inbox");
        var inbox = stack.InboxFor(session);

        var first = Harness.Message("first");
        var second = Harness.Message("second");
        inbox.Append(InboxTarget.NextTurn, first);
        inbox.Append(InboxTarget.NextTurn, second);

        var before = session.SnapshotEvents().Count;
        Assert.Empty(inbox.Splice(InboxTarget.NextTurn, 99, 99, []));
        Assert.Equal(before, session.SnapshotEvents().Count);
        Harness.MessagesAre([first, second], inbox.NextTurn);

        Harness.MessagesAre([first], inbox.Splice(InboxTarget.NextTurn, -99, 1, []));
        Harness.MessagesAre([second], inbox.NextTurn);

        // 起点夹到末尾、删 0 条、不插入 ⇒ 与"什么也不做"同义，也不该在日志里留下痕迹。
        var afterRemoval = session.SnapshotEvents().Count;
        Assert.Empty(inbox.Splice(InboxTarget.NextTurn, 99, 0, []));
        Assert.Equal(afterRemoval, session.SnapshotEvents().Count);

        // 负数删除数夹到 0：同样什么也不做。
        Assert.Empty(inbox.Splice(InboxTarget.NextTurn, 0, -5, []));
        Assert.Equal(afterRemoval, session.SnapshotEvents().Count);
        Harness.MessagesAre([second], inbox.NextTurn);
    }

    /// <summary>调用方给的插入列表在进日志那一刻就脱钩了。</summary>
    /// <remarks>
    /// <para>
    /// <b>判的是"调用方事后改自己的列表，日志不动"。</b> 上游 <c>Session.append</c> 对整份
    /// <c>data</c> 做一次无损 JSON 往返，于是这件事永远成立；本仓的载荷是具名 record，
    /// 值语义是<b>浅</b>的——<c>Inserted</c> 的静态类型是 <see cref="IReadOnlyList{T}"/>，
    /// 运行时却可能就是调用方那个 <see cref="List{T}"/>。少一条脱钩规则，症状是
    /// "日志在 append 之后自己变长"，而那份日志是要落盘、要被别人读回来的。
    /// </para>
    /// <para>
    /// <b>⚠️ 这条判据差点没落地。</b> 门面自己的 <c>Append</c> 每次都造新列表，所以
    /// "调用方共享"这件事只能从 <c>splice</c> 这一路看见——第一版判据全绿，是因为
    /// <see cref="SessionEventSnapshot"/> 对 inbox 事件<b>根本没有规则</b>，
    /// <c>append</c> 当场抛了（"no snapshot rule"）。也就是说：绿过的那一版里，
    /// 这个片段的<b>每一次 append 都是失败的</b>。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task DetachesTheInsertedListFromTheCaller()
    {
        var stack = await Harness.StartAsync();
        _ = stack.RegisterInbox();
        var session = stack.NewSession("detach-inbox");
        var inbox = stack.InboxFor(session);

        var first = Harness.Message("first");
        var late = Harness.Message("late");
        var caller = new List<UserMessage> { first };

        _ = inbox.Splice(InboxTarget.NextTurn, 0, 0, caller);
        caller.Add(late);

        Harness.MessagesAre([first], inbox.NextTurn);
        var recorded = Assert.IsType<AgentInboxSplicedEvent>(session.SnapshotEvents()[^1]);
        Harness.MessagesAre([first], recorded.Inserted);
    }

    /// <summary>一个监听器抛错不拖累后面的监听器，也不影响调用方。</summary>
    /// <remarks>
    /// <b>上游那条注释是他自己写下的判据：</b>"agent notifications are non-vetoing"——
    /// 它之所以自己解析回收集合、逐条包 <c>try/catch</c>，是因为 cordis 的 <c>emit</c> 用
    /// <c>Array.map</c> 调回调，一个同步抛错会把后面的监听器全饿死，而返回的 promise 又被丢掉。
    /// 判据落在"第二个监听器照样收到"与"<c>Append</c> 没有把异常抛给调用方"两处——
    /// 只判一处的话，"整条通知被吞掉"（两个监听器都没跑到）与"异常被吞掉但通知断了"
    /// 长得分不开。
    /// </remarks>
    [Fact]
    public async Task KeepsOtherListenersRunningWhenOneThrows()
    {
        var stack = await Harness.StartAsync();
        _ = stack.RegisterInbox();
        var session = stack.NewSession("contained-inbox");
        var inbox = stack.InboxFor(session);

        var heard = new List<UserMessage>();
        _ = stack.Ctx.On(
            AgentInboxEvents.Inserted,
            _ => throw new InvalidOperationException("listener boom"));
        _ = stack.Ctx.On(AgentInboxEvents.Inserted, args =>
        {
            heard.Add(Assert.IsType<AgentInboxInsertedPayload>(args[0]!).Message);
            return null;
        });

        var pending = Harness.Message("pending");
        inbox.Append(InboxTarget.NextTurn, pending);

        Harness.MessagesAre([pending], heard);
        Harness.MessagesAre([pending], inbox.NextTurn);
    }

    /// <summary>wire schema 只留两条列表，元素形状不校验。</summary>
    /// <remarks>
    /// <para>
    /// <b>"元素不校验"是刻意的，不是漏写。</b> 上游 schema 是
    /// <c>z.array(z.custom&lt;UserMessage&gt;())</c>，<c>z.custom</c> 没有校验器——它接受任何值。
    /// 多判一格会让本仓拒掉上游读得下去的日志（那条错法要到"读消息"时才炸，
    /// 而不是在 schema 这一层）。
    /// </para>
    /// <para>
    /// <b>未知键被丢掉</b>（zod 的 <c>.object()</c> 默认剥掉未声明的键）。判据落在规范化结果的
    /// 文本上：把多余键放过去，检查点里就会存进上游不会存的东西。
    /// </para>
    /// </remarks>
    [Fact]
    public void StateSchemaKeepsOnlyTheTwoListsAndDoesNotInspectElements()
    {
        var schema = InboxProjectionUnit.Instance.StateSchema;

        var normalized = schema.Validate(
            JsonNode.Parse("""{"next-turn":[],"next-step":[],"extra":1}"""));
        Assert.Null(normalized.Issues);
        Assert.Equal(
            """{"next-turn":[],"next-step":[]}""",
            Harness.Text((JsonNode?)normalized.Value));

        Assert.Null(schema.Validate(JsonNode.Parse("""{"next-turn":[1],"next-step":[]}""")).Issues);

        Assert.NotNull(schema.Validate(JsonNode.Parse("""{"next-turn":[],"next-step":5}""")).Issues);
        Assert.NotNull(schema.Validate(JsonNode.Parse("""{"next-turn":[]}""")).Issues);
        Assert.NotNull(schema.Validate(JsonNode.Parse("[]")).Issues);
        Assert.NotNull(schema.Validate(null).Issues);
    }

    /// <summary>事件里那对可选键只在该出现时出现（<c>removedCount</c> 在 <c>inserted</c> 之前）。</summary>
    /// <remarks>
    /// <b>这一条判的是落盘字节，不是取值。</b> 上游的载荷形状是
    /// <c>{ target, start, removedCount?, inserted, outcome? }</c>；把两个可选键写成恒在、
    /// 或把 <c>removedCount</c> 排到 <c>inserted</c> 之后，都不影响读回来之后的值，
    /// 只影响"同一段历史能否逐字节对账"。所以断言只有一条：编码后的文本。
    /// 第三格是另一件事：编码器<b>不替生产者归一化</b>，显式给的 <c>removedCount: 0</c>
    /// 原样保留——否则"读进来再写出去"会改掉别人写的字节。
    /// </remarks>
    [Fact]
    public void EncodesTheSplicePayloadWithOnlyTheKeysTheProducerWrote()
    {
        var pending = Harness.Message("pending");
        var plain = new AgentInboxSplicedEvent(InboxTarget.NextStep, 3, [pending]);
        var canceled = new AgentInboxSplicedEvent(InboxTarget.NextTurn, 0, [])
        {
            RemovedCount = 2,
            Canceled = true,
        };

        Assert.Equal(Harness.SpliceData(InboxTarget.NextStep, 3, null, [pending], false), Harness.Data(plain));
        Assert.Equal(Harness.SpliceData(InboxTarget.NextTurn, 0, 2, [], true), Harness.Data(canceled));
        Assert.Equal(
            "{\"target\":\"next-step\",\"start\":3,\"removedCount\":0,\"inserted\":[]}",
            Harness.Data(new AgentInboxSplicedEvent(InboxTarget.NextStep, 3, []) { RemovedCount = 0 }));
    }
}
