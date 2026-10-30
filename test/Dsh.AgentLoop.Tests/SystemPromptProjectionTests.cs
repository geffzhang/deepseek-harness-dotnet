namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// <c>SystemPromptProjection</c>（上游 <c>packages/core/agent-loop/tests/system-prompt-projection.spec.ts</c>
/// 的 8 个 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>8 个 <c>it</c> 逐条落地，一条不少。</b> 名字保留上游那句英文的原意。
/// </para>
/// <para>
/// <b>⚠️ 这个类与 <c>inbox</c> 无关，而它判的是 <c>runtime-context.ts</c> 的另一半。</b>
/// `05-roadmap.md` 早先那句"`runtime-context` 164 行 / 51 行 spec"只数到了
/// <c>runtime-context.spec.ts</c>（1 个 <c>it</c>）；这个文件里另有 8 个 <c>it</c>
/// 直接 <c>new SystemPromptProjection(...)</c>，**它才是这半个文件的判据**。
/// 按 <c>it</c> 数依赖，不按文件名数——那条教训在这里第二次生效。
/// </para>
/// <para>
/// <b>另外 4 条是本仓自己补的</b>（<see cref="DoesNotTreatTheFirstBlockOfAMultiblockNodeAsItsText"/>、
/// <see cref="ProjectsWithoutOwningTheCommit"/>、
/// <see cref="KeepsTheHeadWhenNormalizingAnAlreadyMatchingPrompt"/>、
/// <see cref="EmptiesEveryActiveTailNotJustTheLatest"/>），理由在各自的 remarks 里：
/// "多块并不等于第一块"、"不拥有提交"这条契约、以及"归一化那一支只清**还活着**的尾"这三件事，
/// 上游 8 个 <c>it</c> 各留了一个写错也不报错的空档。
/// </para>
/// <para>
/// <b>判据落在派生的消息内容上，不比消息对象的相等性。</b> <see cref="Message"/> 对
/// <see cref="Message.Content"/> 是引用比较（刻意的），而这里关心的从来不是"同一个实例"，
/// 而是"模型看到的那几段字是什么"。见 <see cref="Describe"/>。
/// </para>
/// </remarks>
public sealed class SystemPromptProjectionTests
{
    /// <summary>路由读不到后面那条 <c>system</c> 消息（只能替换头节点）。</summary>
    private static readonly SystemPromptDecisionInput Replacing = new(InHistory: false, StartsSeries: false);

    /// <summary>能读历史、序列继续（可以在缓存历史之后追加）。</summary>
    private static readonly SystemPromptDecisionInput Continuing = new(InHistory: true, StartsSeries: false);

    /// <summary>能读历史，但这是新序列的开头（必须重整）。</summary>
    private static readonly SystemPromptDecisionInput NewSeries = new(InHistory: true, StartsSeries: true);

    // ---- 上游 8 个 it ---------------------------------------------------------

    /// <summary>多块与非文本的系统节点要被**清空**，而不是被当成休眠。</summary>
    /// <remarks>
    /// <b>判的是"活着但读不出"，不是"空的"。</b> 两个节点都不是空内容：第一个有两块文本，
    /// 第二个只有一块推理内容。若把它们算休眠，归一化时就不会给它们任何更新，
    /// 于是它们**留在表面上**——而它们派生成消息，模型请求里就多出一个（内容奇怪或没有内容的）
    /// 系统节点。第一格断言 <c>DeriveMessages()</c> 只剩 <c>user</c>，正是钉这件事。
    /// </remarks>
    [Fact]
    public async Task ClearsMultiblockAndNontextSystemNodesRatherThanTreatingThemAsDormant()
    {
        var session = (await Harness.StartAsync()).NewSession("system-prompt-multiblock");
        session.Append(new SystemMessageEvent(1, 1, SystemWith(
            new TextBlock("old "),
            new TextBlock("instructions"))) { SurfaceOp = SurfaceOp.Append });
        AppendUser(session, "hello");
        session.Append(new SystemMessageEvent(1, 1, SystemWith(
            new ReasoningBlock("retained content"))) { SurfaceOp = SurfaceOp.Append });

        var projection = new SystemPromptProjection(session);
        foreach (var update in projection.Project("", Continuing))
        {
            Commit(session, 2, update);
        }

        Assert.Equal(new[] { MessageRoles.User }, Roles(session));
        Assert.Empty(projection.Project("", Continuing));
    }

    /// <summary>第一条提示词追加、没变就跳过、变了就替换留存的那个节点。</summary>
    /// <remarks>
    /// <b>四次 <c>project</c> 各自的"不做事"是四种不同的理由，这里一条条分开钉：</b>
    /// ② 头就是 <c>v1</c>、路由读不到历史 ⇒ 归一化后头已经对了 ⇒ 空列表；
    /// ④ 头换成 <c>v2</c> 之后同理；⑥ 清空之后头是空内容、渲染也是空 ⇒ 空列表。
    /// 少判一格就会让"每次请求都写一条事件"这种错法漏过去。
    /// </remarks>
    [Fact]
    public async Task AppendsTheFirstRenderedPromptSkipsAnUnchangedOneAndReplacesTheRetainedNodeOnChange()
    {
        var session = (await Harness.StartAsync()).NewSession("system-prompt-fresh");
        var projection = new SystemPromptProjection(session);

        var first = Single(projection.Project("v1", Replacing));
        IsAppend(first);
        Assert.Equal(MessageRoles.System, first.Message.Role);
        Assert.Equal(SystemPromptMessageSource.Instance.Kind, first.Message.Source.Kind);
        var head = Commit(session, 1, first);
        AppendUser(session, "hello");

        Assert.Empty(projection.Project("v1", Replacing));
        var second = Single(projection.Project("v2", Replacing));
        IsReplace(second, head.Seq);
        var replaced = Commit(session, 2, second);
        Assert.Equal(replaced.Seq, session.Surface.Nodes[0]);
        Assert.Empty(projection.Project("v2", Replacing));

        // 清空的提示词仍然占着头节点，只是内容为空 ⇒ 派生不出线上消息。
        var emptied = Single(projection.Project("", Replacing));
        Assert.Empty(emptied.Message.Content);
        var emptiedEvent = Commit(session, 3, emptied);
        Assert.Equal(new[] { MessageRoles.User }, Roles(session));
        Assert.Empty(projection.Project("", Replacing));
        IsReplace(Single(projection.Project("v3", Replacing)), emptiedEvent.Seq);
    }

    /// <summary>在用户历史之前先占一个空头，提示词出现时把它替换掉。</summary>
    [Fact]
    public async Task ReservesAnEmptyHeadBeforeUserHistoryAndReplacesItWhenAPromptAppears()
    {
        var session = (await Harness.StartAsync()).NewSession("system-prompt-empty-head");
        var projection = new SystemPromptProjection(session);

        var first = Single(projection.Project("", Replacing));
        IsAppend(first);
        Assert.Empty(first.Message.Content);
        var head = Commit(session, 1, first);
        var user = AppendUser(session, "hello");

        Assert.Equal(new[] { head.Seq, user.Seq }, session.Surface.Nodes);
        Assert.Equal(new[] { MessageRoles.User }, Roles(session));
        Assert.Empty(projection.Project("", Replacing));

        var next = Single(projection.Project("Follow this guidance.", Replacing));
        IsReplace(next, head.Seq);
        var replacement = Commit(session, 2, next);
        Assert.Equal(new[] { replacement.Seq, user.Seq }, session.Surface.Nodes);
        Assert.Equal(
            new[] { "system:text(Follow this guidance.)", "user:text(hello)" },
            session.DeriveMessages().Select(Describe));
    }

    /// <summary>从日志里读那个存活下来的系统节点，包括"恢复成没有提示词"的那一条。</summary>
    /// <remarks>
    /// <b>空内容的系统节点也是"有节点"。</b> 第二半段（<c>emptySession</c>）判的是：
    /// 一座空头在日志里读回来之后仍然是头（于是 <c>project('', ...)</c> 什么都不做），
    /// 而不是"没有头"（那就该追加一条新的空头，越积越多）。
    /// </remarks>
    [Fact]
    public async Task ReadsTheSurvivingSystemNodeFromTheLogIncludingOneRestoredAsNoPrompt()
    {
        var stack = await Harness.StartAsync();
        var session = stack.NewSession("system-prompt-replay");
        var stale = AppendSystem(session, 1, Messages.CreateSystemMessage("stale"));
        AppendUser(session, "hello");
        var current = session.Append(new SystemMessageEvent(2, 1, Messages.CreateSystemMessage("current"))
        {
            SurfaceOp = ReplaceOf(stale.Seq),
            SourceEventSeqs = [stale.Seq],
        });

        var projection = new SystemPromptProjection(session);
        Assert.Empty(projection.Project("current", Replacing));
        IsReplace(Single(projection.Project("next", Replacing)), current.Seq);

        var emptySession = stack.NewSession("system-prompt-empty-replay");
        var empty = AppendSystem(emptySession, 1, Messages.CreateSystemMessage(""));
        AppendUser(emptySession, "hello");
        var emptyProjection = new SystemPromptProjection(emptySession);
        Assert.Empty(emptyProjection.Project("", Replacing));
        IsReplace(Single(emptyProjection.Project("now present", Replacing)), empty.Seq);
    }

    /// <summary>被遮蔽的系统节点不是头时，下一次仍然**追加**。</summary>
    /// <remarks>
    /// <b>遮掉一个系统节点会让"表面上的第一个系统节点"换人。</b> 这里的提示词落在表面
    /// 下标 1（前面有一条用户消息），压缩摘要把它替换掉之后表面上就**一个系统节点都没有**了——
    /// 于是下一次要走"没有头 ⇒ 追加"那一支，而不是"头文本没变 ⇒ 什么都不做"。
    /// 把 <c>systemNodes()</c> 写成"取表面下标 0 的那条事件"，这一格就会静默地不再追加。
    /// </remarks>
    [Fact]
    public async Task AppendsAgainAfterAReplacementShadowedASystemNodeThatWasNotTheHead()
    {
        var session = (await Harness.StartAsync()).NewSession("system-prompt-shadowed");
        var projection = new SystemPromptProjection(session);

        AppendUser(session, "before any prompt");
        var late = Single(projection.Project("late prompt", Replacing));
        IsAppend(late);
        var node = Commit(session, 1, late);
        Assert.Equal(node.Seq, session.Surface.Nodes[1]);
        Assert.Empty(projection.Project("late prompt", Replacing));

        session.Append(new UserMessageEvent(Plain("summary"))
        {
            SurfaceOp = ReplaceOf(node.Seq),
            SourceEventSeqs = [node.Seq],
        });
        IsAppend(Single(projection.Project("late prompt", Replacing)));
    }

    /// <summary>能读历史、序列继续时，变了的提示词追加在缓存历史**之后**。</summary>
    /// <remarks>
    /// <b>第二次比较必须拿"最后一个还活着的节点"去比，不是拿头去比。</b> 到"<c>v2</c> 已经追加过"
    /// 那一刻，头还是 <c>v1</c>、尾是 <c>v2</c>；拿头去比会得出"变了"，
    /// 于是**每请求一次就多一个系统节点**。这条用例的第四格断言（<c>Project("v2") == []</c>）
    /// 判的就是这件事。
    /// </remarks>
    [Fact]
    public async Task AppendsAChangedPromptAfterCachedHistoryOnAnInHistoryRouteWhileTheSeriesContinues()
    {
        var session = (await Harness.StartAsync()).NewSession("system-prompt-in-history");
        var projection = new SystemPromptProjection(session);

        var head = Commit(session, 1, Single(projection.Project("v1", Continuing)));
        AppendUser(session, "hello");

        Assert.Empty(projection.Project("v1", Continuing));
        var update = Single(projection.Project("v2", Continuing));
        IsAppend(update);
        var appended = Commit(session, 2, update);
        Assert.Equal(3, session.Surface.Nodes.Count);
        Assert.Equal(head.Seq, session.Surface.Nodes[0]);
        Assert.Equal(appended.Seq, session.Surface.Nodes[2]);
        Assert.Equal(
            new[] { MessageRoles.System, MessageRoles.User, MessageRoles.System },
            Roles(session));
        Assert.Empty(projection.Project("v2", Continuing));

        AppendUser(session, "more");
        var third = Single(projection.Project("v3", Continuing));
        IsAppend(third);
        Commit(session, 3, third);
        Assert.Equal(new[] { "text(v1)", "text(v2)", "text(v3)" }, SystemBlocks(session));
    }

    /// <summary>新序列开头把节点 0 重新定基，并清空后面还活着的节点。</summary>
    /// <remarks>
    /// <b>返回的**顺序**在这里才看得见。</b> 先是替换尾部那条（清空），再是替换头（写新文本）。
    /// 顺序反过来在功能上没差别（两条替换互不重叠），但日志里的先后与上游就不一样了——
    /// 于是把它钉在列表顺序上，而不是"最后结果对了就行"。
    /// </remarks>
    [Fact]
    public async Task ReBaselinesNodeZeroAndEmptiesLaterActiveNodesAtASeriesStart()
    {
        var session = (await Harness.StartAsync()).NewSession("system-prompt-series-start");
        var projection = new SystemPromptProjection(session);

        var head = Commit(session, 1, Single(projection.Project("v1", Continuing)));
        AppendUser(session, "hello");

        // 新序列本来就要付掉缓存的代价，所以这次变动折进节点 0。
        var rebased = Single(projection.Project("v2", NewSeries));
        IsReplace(rebased, head.Seq);
        var newHead = Commit(session, 2, rebased);
        Assert.Equal(newHead.Seq, session.Surface.Nodes[0]);

        AppendUser(session, "again");
        var later = Commit(session, 3, Single(projection.Project("v3", Continuing)));
        var updates = projection.Project("v4", NewSeries);
        Assert.Equal(2, updates.Count);
        IsReplace(updates[0], later.Seq);
        IsReplace(updates[1], newHead.Seq);
        foreach (var update in updates)
        {
            Commit(session, 4, update);
        }

        Assert.Equal(new[] { "text(v4)" }, SystemBlocks(session));
        Assert.Empty(projection.Project("v4", Continuing));
    }

    /// <summary>清空一个"能读历史"的提示词时，把所有活着的节点都清掉。</summary>
    [Fact]
    public async Task EmptiesAllActiveNodesWhenClearingAnInHistoryPrompt()
    {
        var session = (await Harness.StartAsync()).NewSession("system-prompt-in-history-clear");
        var projection = new SystemPromptProjection(session);

        Commit(session, 1, Single(projection.Project("v1", Continuing)));
        AppendUser(session, "hello");
        var update = Commit(session, 2, Single(projection.Project("v2", Continuing)));

        var cleared = projection.Project("", Continuing);
        Assert.Equal(2, cleared.Count);
        IsReplace(cleared[0], update.Seq);
        foreach (var empty in cleared)
        {
            Assert.Empty(empty.Message.Content);
            Commit(session, 3, empty);
        }

        Assert.Equal(new[] { MessageRoles.User }, Roles(session));
        Assert.Empty(projection.Project("", Continuing));
        Assert.Equal(
            new[] { "text(v3)" },
            projection.Project("v3", Replacing).Select(commit => Block(commit.Message.Content[0])));
    }

    // ---- 本仓自补 4 条 -------------------------------------------------------

    /// <summary>多块节点的"文本"不是它的第一块——它读不出，于是永远不等于任何渲染结果。</summary>
    /// <remarks>
    /// <b>上游的 <c>textOf</c> 要求"恰好一个块，且是文本块"。</b> 一个把公式简化成
    /// "找第一个文本块"的实现会让"渲染结果恰好等于第一块"的那一次判成**没变**，
    /// 于是这个多块节点永远留在表面上、永远不被归一化——而模型每次请求都会看到它。
    /// 上游 8 个 <c>it</c> 只判了"多块要被清空"，没判"它绝不等于渲染结果"。
    /// </remarks>
    [Fact]
    public async Task DoesNotTreatTheFirstBlockOfAMultiblockNodeAsItsText()
    {
        var session = (await Harness.StartAsync()).NewSession("system-prompt-multiblock-text");
        var head = AppendSystem(session, 1, SystemWith(
            new TextBlock("old "),
            new TextBlock("instructions")));
        var projection = new SystemPromptProjection(session);

        var update = Single(projection.Project("old ", Replacing));
        IsReplace(update, head.Seq);
        Assert.Equal("text(old )", Block(update.Message.Content[0]));
    }

    /// <summary>它只**算**出该提交什么，自己不提交——连跑三次也不该动日志。</summary>
    /// <remarks>
    /// <b>"不拥有那次提交"是这个类的全部契约，而上游 8 个 <c>it</c> 没有一条直接判它。</b>
    /// 它们都是"算一次、立刻提交"的节奏，于是一个**顺手把事件也追加了**的实现照样能全绿
    /// （多出来的那条事件在多数格子里被后来的断言掩盖掉了）。
    /// 判据落在"日志条数与派生历史在一次都不提交的情况下不变"上，
    /// 再补一句"真提交之后表面才变"当正对照——只有前者的话，一个什么都算不出来的实现也绿。
    /// </remarks>
    [Fact]
    public async Task ProjectsWithoutOwningTheCommit()
    {
        var session = (await Harness.StartAsync()).NewSession("system-prompt-pure");
        var projection = new SystemPromptProjection(session);
        Commit(session, 1, Single(projection.Project("v1", Continuing)));
        AppendUser(session, "hello");

        var events = session.SnapshotEvents().Count;
        var nodes = session.Surface.Nodes.Count;
        var history = string.Join(" | ", session.DeriveMessages().Select(Describe));

        for (var attempt = 0; attempt < 3; attempt++)
        {
            _ = projection.Project("v2", Continuing);
        }

        Assert.Equal(events, session.SnapshotEvents().Count);
        Assert.Equal(nodes, session.Surface.Nodes.Count);
        Assert.Equal(history, string.Join(" | ", session.DeriveMessages().Select(Describe)));

        // 正对照：真的提交一次，表面才变。
        Commit(session, 2, Single(projection.Project("v2", Continuing)));
        Assert.Equal(nodes + 1, session.Surface.Nodes.Count);
    }

    /// <summary>归一化时头文本已经对了 ⇒ 只清尾，不把头再写一遍。</summary>
    /// <remarks>
    /// <b>多写一条"把 v1 换成 v1"的事件不报错，只是每个新序列都往日志里塞一行。</b>
    /// 而它换掉的是节点 0 的序号——表面上的头从此是另一个事件，
    /// 于是"哪个节点是头"这个问题在被审计时不再能按序号对上。
    /// 上游 8 条里没有一格是"头已对、尾还活着"，所以这一支只能自己补。
    /// </remarks>
    [Fact]
    public async Task KeepsTheHeadWhenNormalizingAnAlreadyMatchingPrompt()
    {
        var session = (await Harness.StartAsync()).NewSession("system-prompt-head-matches");
        var projection = new SystemPromptProjection(session);

        var head = Commit(session, 1, Single(projection.Project("v1", Continuing)));
        AppendUser(session, "hello");
        var tail = Commit(session, 2, Single(projection.Project("v2", Continuing)));
        AppendUser(session, "more");

        var updates = projection.Project("v1", NewSeries);
        var only = Single(updates);
        IsReplace(only, tail.Seq);
        Assert.Equal(head.Seq, session.Surface.Nodes[0]);
    }

    /// <summary>归一化时清的是**每一条**还活着的尾，不只是最新那条。</summary>
    /// <remarks>
    /// <b>差的不是条数，是"哪些节点还留着文本"。</b> 只清最新那条的话，中间那条会留在表面上，
    /// 于是在"能读历史"的路由恢复时它又变成"最后一个活着的节点"，模型看到的提示词是**中间那一版**。
    /// 顺序也要钉：自头往后逐条清（上游是 <c>filter().map()</c>），最后由替换头收尾。
    /// </remarks>
    [Fact]
    public async Task EmptiesEveryActiveTailNotJustTheLatest()
    {
        var session = (await Harness.StartAsync()).NewSession("system-prompt-every-tail");
        var projection = new SystemPromptProjection(session);

        var head = Commit(session, 1, Single(projection.Project("v1", Continuing)));
        AppendUser(session, "hello");
        var firstTail = Commit(session, 2, Single(projection.Project("v2", Continuing)));
        AppendUser(session, "more");
        var secondTail = Commit(session, 3, Single(projection.Project("v3", Continuing)));
        AppendUser(session, "still more");

        var updates = projection.Project("", Continuing);
        Assert.Equal(3, updates.Count);
        IsReplace(updates[0], firstTail.Seq);
        IsReplace(updates[1], secondTail.Seq);
        IsReplace(updates[2], head.Seq);
        foreach (var update in updates)
        {
            Commit(session, 4, update);
        }

        Assert.Equal(
            new[] { MessageRoles.User, MessageRoles.User, MessageRoles.User },
            Roles(session));
    }

    // ---- 夹具 ----------------------------------------------------------------

    /// <summary>一条只有一句话的系统消息。</summary>
    /// <param name="text">那句话。</param>
    /// <returns>消息。</returns>
    private static SystemMessage System(string text) => Messages.CreateSystemMessage(text);

    /// <summary>一条内容块由调用方指定的系统消息（用来造"多块"与"非文本"两种形状）。</summary>
    /// <param name="blocks">内容块。</param>
    /// <returns>消息。</returns>
    private static SystemMessage SystemWith(params ContentBlock[] blocks) =>
        new(Messages.NewMessageId(), blocks);

    /// <summary>一条普通用户消息（不是本投影产出的）。</summary>
    /// <param name="text">那句话。</param>
    /// <returns>消息。</returns>
    private static UserMessage Plain(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)]);

    /// <summary>往日志里追加一条系统消息事件。</summary>
    /// <param name="session">会话。</param>
    /// <param name="turn">回合号。</param>
    /// <param name="message">消息。</param>
    /// <returns>进了日志的那条事件（序号已定）。</returns>
    private static SystemMessageEvent AppendSystem(Session session, long turn, SystemMessage message) =>
        session.Append(new SystemMessageEvent(turn, 1, message) { SurfaceOp = SurfaceOp.Append });

    /// <summary>往日志里追加一条用户消息事件。</summary>
    /// <param name="session">会话。</param>
    /// <param name="text">那句话。</param>
    /// <returns>进了日志的那条事件。</returns>
    private static UserMessageEvent AppendUser(Session session, string text) =>
        session.Append(new UserMessageEvent(Plain(text)) { SurfaceOp = SurfaceOp.Append });

    /// <summary>按一次投影结果提交（上游夹具那个 <c>commit</c>）。</summary>
    /// <param name="session">会话。</param>
    /// <param name="turn">回合号。</param>
    /// <param name="decision">投影结果；<see langword="null"/> 是夹具自己的错，不是被测行为。</param>
    /// <returns>进了日志的那条事件。</returns>
    private static SystemMessageEvent Commit(Session session, long turn, SystemPromptCommit? decision)
    {
        var commit = Assert.IsType<SystemPromptCommit>(decision);

        return session.Append(new SystemMessageEvent(turn, 1, commit.Message)
        {
            SurfaceOp = commit.SurfaceOp,
            SourceEventSeqs = commit.SourceEventSeqs,
        });
    }

    /// <summary>取列表里唯一那条投影结果（上游的 <c>[0]</c> ＋ "必须存在"）。</summary>
    /// <param name="commits">投影结果。</param>
    /// <returns>唯一那条。</returns>
    private static SystemPromptCommit Single(IReadOnlyList<SystemPromptCommit> commits) =>
        Assert.Single(commits);

    /// <summary>断言这是一次"追加"。</summary>
    /// <param name="commit">投影结果。</param>
    private static void IsAppend(SystemPromptCommit commit)
    {
        Assert.False(commit.SurfaceOp.IsReplace);
        Assert.Null(commit.SourceEventSeqs);
    }

    /// <summary>断言这是一次"把 <paramref name="seq"/> 这个节点换成新文本"。</summary>
    /// <param name="commit">投影结果。</param>
    /// <param name="seq">被替换的节点。</param>
    private static void IsReplace(SystemPromptCommit commit, SessionSeq seq)
    {
        Assert.True(commit.SurfaceOp.IsReplace);
        Assert.Equal(seq, commit.SurfaceOp.StartSeq);
        Assert.Equal(seq, commit.SurfaceOp.EndSeq);
        Assert.Equal(new[] { seq }, commit.SourceEventSeqs);
    }

    /// <summary>派生历史里的角色序列。</summary>
    /// <param name="session">会话。</param>
    /// <returns>角色。</returns>
    private static IEnumerable<string> Roles(Session session) =>
        session.DeriveMessages().Select(message => message.Role);

    /// <summary>派生历史里每条系统消息的那个内容块。</summary>
    /// <param name="session">会话。</param>
    /// <returns>块的可读描述，按历史顺序。</returns>
    private static IEnumerable<string> SystemBlocks(Session session) =>
        session.DeriveMessages()
            .Where(message => message.Role == MessageRoles.System)
            .Select(message => Block(message.Content[0]));

    /// <summary>一条消息的可读描述：角色 ＋ 每个内容块。</summary>
    /// <param name="message">消息。</param>
    /// <returns>描述。</returns>
    private static string Describe(Message message) =>
        message.Role + ":" + string.Join("+", message.Content.Select(Block));

    /// <summary>一个内容块的可读描述。</summary>
    /// <param name="block">内容块。</param>
    /// <returns>描述。</returns>
    private static string Block(ContentBlock block) => block switch
    {
        TextBlock text => "text(" + text.Text + ")",
        ReasoningBlock reasoning => "reasoning(" + reasoning.Text + ")",
        _ => block.Type,
    };

    /// <summary>替换单个节点的表面操作。</summary>
    /// <param name="seq">那个节点。</param>
    /// <returns>操作。</returns>
    private static SurfaceOp ReplaceOf(SessionSeq seq) => SurfaceOp.Replace(seq, seq);
}
