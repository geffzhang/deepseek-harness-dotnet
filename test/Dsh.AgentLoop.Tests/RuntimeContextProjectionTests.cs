namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// <c>RuntimeContextProjection</c>（上游 <c>packages/core/agent-loop/tests/runtime-context.spec.ts</c>
/// 的 1 个 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游这个文件只有 1 个 <c>it</c>，而它判不了自己名字里的两件事。</b>
/// 名字写着"恢复最新的可见快照**并忽略别的会话**"，可是：
/// ① 那个会话里只有一个可见快照（第二条被压缩遮蔽了），所以"取最新的还是最旧的"**分不出来**；
/// ② "忽略别的会话"那一格是**没有正对照的否定断言**——一个根本不订阅的实现（监听器没挂上）
/// 同样让 <c>project('retained')</c> 返回 <c>null</c>，于是它绿得毫无信息。
/// </para>
/// <para>
/// <b>本仓因此补 7 条</b>：正对照（同会话来了新快照要跟上）、遮蔽后要重新写、
/// 遮蔽了别人要照旧、<c>undefined</c> 与 <c>null</c> 的三态、清空那句话不带 <c>form</c>、
/// "最新还是最旧"、以及卸载之后不再跟着走。
/// 每一条都在 remarks 里写"哪种写错会让它红"。
/// </para>
/// <para>
/// <b>⚠️ 有一条上游分支在这里**不可观测**，所以没有配判据：</b> <c>TextOf</c> 对"多块快照"
/// 返回 <c>null</c> 而不是 <c>""</c>。清空时渲染结果换成 <see cref="RuntimeContextProjection.Cleared"/>
/// 那句非空文本，于是 <c>null</c> 与 <c>""</c> 都不等于它——两条路写出同一件事。
/// （<c>SystemPromptProjection</c> 那边同样的 <c>null</c>／<c>""</c> 就**必须**分得开：
/// <c>""</c> 是休眠、<c>null</c> 是活着，见 <c>SystemPromptProjectionTests</c> 第一条。）
/// </para>
/// </remarks>
public sealed class RuntimeContextProjectionTests
{
    // ---- 上游 1 个 it --------------------------------------------------------

    /// <summary>恢复最新那条可见的归本投影管的快照，并忽略别的会话。</summary>
    /// <remarks>
    /// <b>三段各判一件事。</b> ① 表面上的那条 <c>retained</c> 被认成"已经写过了"（渲染同一段文本 ⇒ 不做事）；
    /// ② 换一段文本 ⇒ 造一条带 <c>form: snapshot</c> 与那份贡献的消息；
    /// ③ 另一个会话里写了一条内容相同的快照，本会话的状态**不动**。
    /// 第 ③ 段要配上 <see cref="FollowsANewSnapshotOnTheSameSession"/> 才可信。
    /// </remarks>
    [Fact]
    public async Task RestoresTheLatestVisibleOwnedSnapshotAndIgnoresOtherSessions()
    {
        var stack = await Harness.StartAsync();
        var session = stack.NewSession("runtime-context-replay");
        var retained = AppendContext(session, "retained");
        var shadowed = AppendContext(session, "shadowed");
        session.Append(new UserMessageEvent(Plain("summary"))
        {
            SurfaceOp = SurfaceOp.Replace(shadowed.Seq, shadowed.Seq),
            SourceEventSeqs = [shadowed.Seq],
        });

        using var projection = new RuntimeContextProjection(stack.Ctx, session);
        Assert.Contains(retained.Seq, session.Surface.Nodes);
        Assert.Null(projection.Project("retained", []));

        var next = Assert.IsType<UserMessage>(projection.Project(
            "next",
            [new ContextSnapshotSection("sandbox:policy", "policy")]));
        Assert.Equal(RuntimeContextMessageSource.KindValue, next.Source.Kind);
        var form = Assert.IsType<SnapshotMessageSourceForm>(MessageSources.FormOf(next.Source));
        var section = Assert.Single(form.Sections);
        Assert.Equal("sandbox:policy", section.Name);
        Assert.Equal("policy", section.Text);

        var other = stack.NewSession("runtime-context-other");
        AppendContext(other, "other");
        Assert.Null(projection.Project("retained", []));
    }

    // ---- 本仓自补 5 条 -------------------------------------------------------

    /// <summary>同会话来了新快照 ⇒ 立刻认下它（**订阅真的在跑的**正对照）。</summary>
    /// <remarks>
    /// <b>这是上面那条"忽略别的会话"唯一的正对照。</b> 没有它，一个压根没挂监听器的实现
    /// 也能让上面第 ③ 段通过——"没反应"与"反应错了"长得一样。
    /// 判据挑的是"新快照的文本恰好等于接下来要渲染的文本"：认下了 ⇒ 不做事；
    /// 没认下（还是 <c>undefined</c>）⇒ 会造一条新消息。
    /// </remarks>
    [Fact]
    public async Task FollowsANewSnapshotOnTheSameSession()
    {
        var stack = await Harness.StartAsync();
        var session = stack.NewSession("runtime-context-follow");
        using var projection = new RuntimeContextProjection(stack.Ctx, session);

        // 从来没有过快照 ⇒ 渲染为空也不写。
        Assert.Null(projection.Project("", []));

        AppendContext(session, "fresh");
        Assert.Null(projection.Project("fresh", []));
        Assert.NotNull(projection.Project("changed", []));
    }

    /// <summary>一次替换遮蔽了留存节点 ⇒ 同一段文本要重新写一遍。</summary>
    /// <remarks>
    /// <b>"已经写过"跟着那条事件的存活状态走，不跟着文本内容走。</b>
    /// 压缩把快照遮蔽之后，表面上不再有它；下一次渲染出同样的文本时必须再写一条，
    /// 否则模型的历史里那段运行时上下文就永久消失了——而日志里"确实写过"的记录还在，
    /// 事后审计会以为它生效过。
    /// </remarks>
    [Fact]
    public async Task ClearsTheRetainedNodeWhenAReplacementCitesIt()
    {
        var stack = await Harness.StartAsync();
        var session = stack.NewSession("runtime-context-cited");
        var snapshot = AppendContext(session, "snapshot");
        using var projection = new RuntimeContextProjection(stack.Ctx, session);
        Assert.Null(projection.Project("snapshot", []));

        session.Append(new UserMessageEvent(Plain("summary"))
        {
            SurfaceOp = SurfaceOp.Replace(snapshot.Seq, snapshot.Seq),
            SourceEventSeqs = [snapshot.Seq],
        });

        Assert.NotNull(projection.Project("snapshot", []));
    }

    /// <summary>一次替换遮蔽了**别人** ⇒ 留存节点照旧。</summary>
    /// <remarks>
    /// <b>把"引用了留存节点"这层判断去掉，症状是快照每次压缩都丢。</b>
    /// 这条与上一条成对：只有上一条的话，一个"任何替换都清空"的实现也能绿。
    /// ⚠️ 被遮蔽的那条**不能**也是本投影的快照：恢复取的是最新那条可见的，
    /// 那样一来留存值就变成了它，用例会以"恢复挑错了"的方式假红。
    /// </remarks>
    [Fact]
    public async Task KeepsTheRetainedNodeWhenAReplacementCitesSomethingElse()
    {
        var stack = await Harness.StartAsync();
        var session = stack.NewSession("runtime-context-uncited");
        AppendContext(session, "snapshot");
        var unrelated = session.Append(
            new UserMessageEvent(Plain("unrelated")) { SurfaceOp = SurfaceOp.Append });
        using var projection = new RuntimeContextProjection(stack.Ctx, session);
        Assert.Null(projection.Project("snapshot", []));

        session.Append(new UserMessageEvent(Plain("summary"))
        {
            SurfaceOp = SurfaceOp.Replace(unrelated.Seq, unrelated.Seq),
            SourceEventSeqs = [unrelated.Seq],
        });

        Assert.Null(projection.Project("snapshot", []));
    }

    /// <summary>"从没有过快照"与"有过但现在不留存"是两件事。</summary>
    /// <remarks>
    /// <para>
    /// <b>差别落在"渲染为空时写不写那句话"这一格上。</b> 一个刚建好的会话被渲染成空，
    /// 不该收到"更早的快照不再生效"——那是它从来没被告知过的事件的结论。
    /// 而一份**有过**快照的日志就该收到。把三态压成两态（一个可空值）会让第一格变成
    /// "写那条消息"，或者让第二格变成"不写"。
    /// </para>
    /// <para>
    /// ⚠️ <b>第二格与第三格分的是恢复阶段里"标记有过"这一步的位置。</b>
    /// 让快照仍然可见（第二格）时，"有过"即使写在那条可见性判断**里面**也照样成立；
    /// 只有让快照被遮蔽（第三格）才逼得出"标记必须写在可见性判断**之前**"。
    /// 三步走完，重复恢复、遮蔽后再恢复、从未有过三种日志各有一条。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task DistinguishesNeverExistedFromNoneRetained()
    {
        var stack = await Harness.StartAsync();
        var session = stack.NewSession("runtime-context-three-states");

        using (var fresh = new RuntimeContextProjection(stack.Ctx, session))
        {
            Assert.Null(fresh.Project("", []));
        }

        AppendContext(session, "snapshot");

        using (var revived = new RuntimeContextProjection(stack.Ctx, session))
        {
            Assert.NotNull(revived.Project("", []));
        }

        // 第三格：有过，但被压缩遮蔽了 ⇒ 仍然是"有过"。
        var shadowedSession = stack.NewSession("runtime-context-shadowed-all");
        var only = AppendContext(shadowedSession, "snapshot");
        shadowedSession.Append(new UserMessageEvent(Plain("summary"))
        {
            SurfaceOp = SurfaceOp.Replace(only.Seq, only.Seq),
            SourceEventSeqs = [only.Seq],
        });

        using var shadowed = new RuntimeContextProjection(stack.Ctx, shadowedSession);
        Assert.NotNull(shadowed.Project("", []));
    }

    /// <summary>清空时写的是那句固定的"没有"文本，而且**不带** <c>form</c>。</summary>
    /// <remarks>
    /// <b>那句"清空"没有贡献方可归属。</b> 带着 <c>form: snapshot</c> 加一份空的
    /// <c>sections</c> 会让读侧以为"这次快照由零个贡献方装配出来"，而真相是
    /// "曾经有贡献方，现在没有了"。上游的期望形状是只有 <c>kind</c> 一个键——
    /// 判据钉在这个"没有 <c>form</c>"上（上游 1 个 <c>it</c> 里
    /// <c>project('retained', [])</c> 返回 <c>undefined</c>，那一格从没被判过）。
    /// </remarks>
    [Fact]
    public async Task WritesTheClearedMarkerWithoutContributions()
    {
        var stack = await Harness.StartAsync();
        var session = stack.NewSession("runtime-context-cleared");
        AppendContext(session, "snapshot");
        using var projection = new RuntimeContextProjection(stack.Ctx, session);

        var cleared = Assert.IsType<UserMessage>(projection.Project("", []));
        Assert.Equal(RuntimeContextMessageSource.KindValue, cleared.Source.Kind);
        Assert.Null(MessageSources.FormOf(cleared.Source));
        Assert.Equal(RuntimeContextProjection.Cleared, Assert.IsType<TextBlock>(cleared.Content[0]).Text);
    }

    /// <summary>恢复时认的是**最新**那条可见快照，不是最旧那条。</summary>
    /// <remarks>
    /// <b>上游那 1 个 <c>it</c> 分不出扫描方向：</b> 它只有一条可见快照，另一条已经被压缩遮蔽了，
    /// 所以"新到旧找第一条"与"旧到新找第一条"给出同一个答案。
    /// 这里让两条都可见（顺序追加两条快照），于是方向写反会挑中老那条——
    /// 表现是"渲染新文本时不做事、渲染老文本时反而重写一遍"。
    /// </remarks>
    [Fact]
    public async Task RestoresTheNewestVisibleSnapshotNotTheOldest()
    {
        var stack = await Harness.StartAsync();
        var session = stack.NewSession("runtime-context-newest");
        AppendContext(session, "older");
        AppendContext(session, "newer");
        using var projection = new RuntimeContextProjection(stack.Ctx, session);

        Assert.Null(projection.Project("newer", []));
        Assert.NotNull(projection.Project("older", []));
    }

    /// <summary>卸载之后不再跟着走（本仓把上游的"随 fiber 卸载"落成 <c>Dispose</c>）。</summary>
    /// <remarks>
    /// <b>上游那条 <c>ctx.on</c> 的 effect 归 fiber，谁也不用显式摘；C# 里没有这层所有权，
    /// 于是本对象自己持有句柄（<c>C240</c>）。</b> 既然多了一个 API，就必须有一条判据，
    /// 否则一个空实现的 <c>Dispose</c> 会让"监听器永远不会被摘"这件事永远无人发现——
    /// 那在长驻进程里是**泄漏**：投影对象已经没人引用，事件总线还攥着它的回调。
    /// 判据挑"卸载之后写进来的快照不算数"这一格：跟着走 ⇒ 返回 <see langword="null"/>；
    /// 没跟着走 ⇒ 造一条消息。
    /// </remarks>
    [Fact]
    public async Task StopsFollowingAfterDispose()
    {
        var stack = await Harness.StartAsync();
        var session = stack.NewSession("runtime-context-disposed");
        var projection = new RuntimeContextProjection(stack.Ctx, session);
        projection.Dispose();

        AppendContext(session, "fresh");
        Assert.NotNull(projection.Project("fresh", []));
    }

    // ---- 夹具 ----------------------------------------------------------------
    /// <summary>一条本投影产出的用户消息。</summary>
    /// <param name="text">那句话。</param>
    /// <returns>消息。</returns>
    private static UserMessage ContextMessage(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)], new RuntimeContextMessageSource());

    /// <summary>一条普通用户消息（不是本投影产出的）。</summary>
    /// <param name="text">那句话。</param>
    /// <returns>消息。</returns>
    private static UserMessage Plain(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>往日志里追加一条运行时上下文快照。</summary>
    /// <param name="session">会话。</param>
    /// <param name="text">那句话。</param>
    /// <returns>进了日志的那条事件。</returns>
    private static UserMessageEvent AppendContext(Session session, string text) =>
        session.Append(new UserMessageEvent(ContextMessage(text)) { SurfaceOp = SurfaceOp.Append });
}
