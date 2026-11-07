namespace Dsh.Session.Tests;

using Dsh.Ai;

/// <summary>
/// 工具增删对历史请求头的绑定，在 append 前拒绝、导入／整份折叠共用同一判据、
/// 以及穿过 change／replace／restore／fork 后仍保真
/// （上游 <c>packages/core/session/tests/developer-header.spec.ts</c> 的
/// <c>describe('developer request-header references')</c> <c>:23</c>／<c>:49</c>／<c>:99</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 从「零引用族」里逐格判重。</b> §281 后主线余账每个
/// <c>describe</c> 最多 2 条、凑不成一族 ⇒ 重扫 core spec 找「整 describe
/// 三条以上、按文件名在 <c>test/</c> 与账本零引用」的族：
/// <c>message-projections.spec.ts</c>（5）、<c>gen-tool-catalog.spec.ts</c>（5）、
/// <c>developer-header.spec.ts</c>（7）、<c>agent-tool-presentation.spec.ts</c>（7）。
/// <c>message-projections</c> 的 <c>:36</c>／<c>:46</c>／<c>:97</c>／<c>:108</c>
/// 已由 <c>SurfaceFoldTests</c>／<c>SurfaceManagerTests</c> 逐格覆盖（只余
/// <c>:62</c> 的 fiber 卸载一族）；<c>derived-cache.spec.ts</c> 两个
/// <c>describe</c> 已由 <c>SessionDerivedCacheTests</c> 与 <c>SurfaceFoldTests</c>
/// 收口 ⇒ 按「支线凑不成一族就换族」取 <c>developer-header.spec.ts</c>。
/// 本族 7 条、按 <c>it.each</c> 执行次数是 13 次；逐格对撞后取三条真缺口，
/// 同写一条规则：<b>工具增删必须绑定到更早的 request/header，这条绑定在
/// append 前被拒、在导入与整份折叠上共用同一判据、在整条 Session 生命周期上
/// 原样保真</b>。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>SessionEventValidationTests.ResolvesToolAdditionsAgainstTheCitedRequestHeader</c>
/// 与 <c>RejectsHeaderSeqThatDoesNotPointBackToAnEarlierRequestHeader</c> 是
/// <b>直接调用 <c>AssertDeveloperHeader</c></b> 的单元判据：不经过
/// <c>Session.Append</c>／<c>Session.Create(id, seed)</c>／<c>SurfaceFolding.Fold</c>
/// 任何一个入口，也不判「拒了以后日志一条没多」；
/// ② <c>RequiresHeaderSeqExactlyWhenToolAdditionsArePresent</c>／
/// <c>RequiresANonEmptyToolNameOnEveryToolChangeBlock</c> 已落 <c>:71</c> 的两半，
/// 「omit inline definitions」在本仓 <c>ToolAdditionBlock</c> 只有工具名、
/// 内联定义构造不出来（<c>C113</c> 已登记）⇒ 判为既有覆盖／形状差；
/// ③ <c>:58</c> 的「头里没有这个工具／同名两份」与 <c>:83</c> 的「描述缺席」
/// 已由 ① 那条逐字点名，<c>:64</c> 的 tool-less header 是同一格的边界样本
/// ⇒ 判为既有同族；<c>:83</c> 其余三例（<c>description: ''</c>／
/// <c>parameters: []</c>／<c>deferLoading: false</c>）在本仓都非 null，
/// 属 <c>C113</c> 已登记的不可表达形状；
/// ④ <c>ToolHistoryProjectionTests</c> 头注自陈「直接构造事件喂投影，
/// 少的是事件怎么进日志那一段」，它判的是投影层的工具声明解析，
/// 不判 header 绑定在 restore／fork 副本上逐字保真；
/// ⑤ <c>SessionForkSeedTests</c>／<c>SessionPropertiesTests</c> 重放的是
/// 普通消息日志，从不放带 <c>HeaderSeq</c> 的 developer 消息。
/// <b>「校验门／策略层判过 ≠ 接缝／整循环判过」</b>。
/// </para>
/// <para>
/// <b>形状差（均为夹具写法等价物／等价后果，不新增差异号）：</b>
/// ① 上游 <c>it.each([0, 3, 100])</c> 三个引用样本 ⇒ 一个 <c>[Fact]</c> 里
/// 逐条跑并显式数「三个都被拒」，工程条数仍按 3 条判据报；
/// ② 上游 <c>expect(session.snapshotEvents()).toBe(before)</c> 是
/// <b>活引用</b>比较（<c>SnapshotEvents()</c> 返回内部列表本身）⇒ 改钉
/// 「日志恰好 3 条 ＋ <c>Session.Seq == 3</c> ＋ 零条 developer 消息 ＋
/// 表面节点为空」；
/// ③ <c>toEqual</c> 深比较 ⇒ 逐字段压到内容块一级
/// （⚠️ <b>record 上 ≠ <c>Assert.Equal</c></b>：容器字段按引用比），
/// <c>foldSurface(events).nodes</c> ⇒ <c>SurfaceFolding.Fold(events).Nodes</c>，
/// <c>buildForkSeed</c> ⇒ <c>SessionForkSeed.Build</c>，
/// <c>Session.fromRestore(..., 'shared-frozen')</c> ⇒
/// <c>Session.FromRestore(..., SessionSeedEventState.SharedFrozen)</c>；
/// ④ 上游 <c>parameters: { properties: ... }</c> 的嵌套 schema 在本仓是
/// <c>ToolSchema.Parameters</c> 字典；判据只关心「完整定义在被引用的头里」，
/// 故夹具用空字典、断言压到 <c>Name</c>／<c>Description</c> 逐字。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>三条都补正对照（合法引用能写入／
/// 两个入口都真的跑过）、日志条数与 <c>Session.Seq</c> 的逐字值；
/// T1 补「第二条 header 确实换了工具集」「两条 developer 消息的
/// <c>HeaderSeq</c> 都仍指向第一条 header」；T2 补三个引用逐一计数、
/// 每次拒绝后零条 developer 消息与表面节点为空；T3 补「导入抛错的
/// <c>InnerException</c> 文案与整份折叠逐字相同」（seed 循环会给错误加前缀）。
/// </para>
/// </remarks>
public sealed class DeveloperHeaderBindingTests
{
    private static readonly ToolSchema First = Tool("search", "First");
    private static readonly ToolSchema Other = Tool("other", "Other");
    private static readonly ToolSchema Second = Tool("search", "Second");

    private static SessionId Sid(string value) => new(value);

    private static LlmCallConfig Config() => new() { Provider = "test", Model = "test" };

    private static ToolSchema Tool(string name, string description) =>
        new(name, description, new Dictionary<string, object?>(StringComparer.Ordinal));

    private static RequestHeaderEvent Header(
        SessionSeq seq,
        RequestHeaderReason reason,
        params ToolSchema[] tools) =>
        new(
            new EpochHeader { Config = Config(), Tools = tools },
            reason)
        {
            Seq = seq,
            Time = seq.Value,
        };

    private static DeveloperMessageEvent Developer(
        SessionSeq seq,
        SessionSeq? headerSeq,
        params ContentBlock[] blocks) =>
        new(1, 1, Messages.CreateDeveloperMessage(blocks), headerSeq)
        {
            Seq = seq,
            Time = seq.Value,
            SurfaceOp = SurfaceOp.Append,
        };

    /// <summary>上游 <c>opened(tools)</c>：turn/start、step/start、第一条 request/header。</summary>
    private static (Session Session, SessionSeq HeaderSeq) Opened(params ToolSchema[] tools)
    {
        var session = Session.Create(Sid("developer-header"));
        session.Append(new TurnStartEvent(1));
        session.Append(new StepStartEvent(1, 1));
        var headerSeq = session.Append(Header(new SessionSeq(2), RequestHeaderReason.Initial, tools)).Seq;
        return (session, headerSeq);
    }

    /// <summary>把消息压成内容块文本，避开 record 容器字段按引用比的假绿。</summary>
    private static List<string> Project(IReadOnlyList<Message> messages) =>
        [.. messages.Select(message => string.Join("|", message.Content.Select(block => block switch
        {
            ToolAdditionBlock addition => "add:" + addition.ToolName,
            ToolRemovalBlock removal => "remove:" + removal.ToolName,
            TextBlock text => "text:" + text.Text,
            _ => block.GetType().Name,
        })))];

    /// <summary>把头里的工具定义压成 <c>名字:描述</c> 逐字列表。</summary>
    private static List<string> Tools(RequestHeaderEvent header) =>
        [.. (header.Header.Tools ?? []).Select(tool => tool.Name + ":" + tool.Description)];

    /// <summary>
    /// <c>:23</c>：换掉请求头、用 replace 遮蔽初始 developer 消息之后，
    /// 绑定仍指向第一条头，restore 与 fork 副本也逐字保真。
    /// </summary>
    [Fact]
    public void ADeveloperHeaderBindingSurvivesChangeReplaceRestoreAndFork()
    {
        var (session, headerSeq) = Opened(First, Other);
        session.Append(Header(new SessionSeq(3), RequestHeaderReason.Change, Second));

        var initial = session.Append(Developer(
            new SessionSeq(4),
            headerSeq,
            new ToolRemovalBlock("search"),
            new ToolAdditionBlock("search"),
            new ToolAdditionBlock("other")));
        var replacement = session.Append(
            Developer(new SessionSeq(5), headerSeq, new ToolAdditionBlock("search")) with
            {
                SurfaceOp = SurfaceOp.Replace(initial.Seq, initial.Seq),
                SourceEventSeqs = [initial.Seq],
            });

        var events = session.SnapshotEvents();

        // 上游：events[headerSeq] 仍是旧头、替换消息的载荷逐字、
        // foldSurface(events).nodes 只有替换消息。
        Assert.Equal(new SessionSeq(2), headerSeq);
        Assert.Equal(6, events.Count);
        Assert.Equal(6, session.Seq.Value);
        Assert.Equal(
            ["search:First", "other:Other"],
            Tools(Assert.IsType<RequestHeaderEvent>(events[(int)headerSeq.Value])));
        Assert.Equal(["add:search"], Project([replacement.Message]));
        Assert.Equal(replacement.Seq, Assert.Single(SurfaceFolding.Fold(events).Nodes));

        // 补格：第二条头确实换了工具集、两条 developer 消息的绑定都没漂到新头。
        Assert.Equal(
            ["search:Second"],
            Tools(Assert.IsType<RequestHeaderEvent>(events[3])));
        Assert.Equal(headerSeq, initial.HeaderSeq);
        Assert.Equal(headerSeq, replacement.HeaderSeq);

        var expected = Project([replacement.Message]);
        Assert.Equal(expected, Project(session.DeriveMessages()));

        // 上游：fromRestore 的派生历史逐字等于替换消息。
        var restored = Session.FromRestore(
            Sid("developer-header"),
            events,
            session.Header,
            SessionLogOffset.Zero,
            SessionSeedEventState.SharedFrozen);
        Assert.Equal(expected, Project(restored.DeriveMessages()));

        // 上游：fork 副本里的替换消息与那条旧头逐字等于源。
        var child = Session.Create(
            Sid("developer-header-child"),
            SessionForkSeed.Build(events, replacement.Seq));
        var childReplacement = Assert.IsType<DeveloperMessageEvent>(
            child.SnapshotEvents()[(int)replacement.Seq.Value]);
        Assert.Equal(headerSeq, childReplacement.HeaderSeq);
        Assert.Equal(expected, Project([childReplacement.Message]));
        Assert.Equal(
            ["search:First", "other:Other"],
            Tools(Assert.IsType<RequestHeaderEvent>(
                child.SnapshotEvents()[(int)headerSeq.Value])));
    }

    /// <summary>
    /// <c>:49</c>：<c>headerSeq</c> 指向非请求头或未来时 append 前就被拒，
    /// 日志与 seq 一条都不变；指向真正的头就能写入（正对照）。
    /// </summary>
    [Fact]
    public void AppendRefusesAHeaderReferenceThatIsNotAnEarlierRequestHeader()
    {
        var (session, headerSeq) = Opened(First);
        Assert.Equal(3, session.SnapshotEvents().Count);

        var rejected = 0;
        foreach (var reference in new long[] { 0, 3, 100 })
        {
            var error = Assert.Throws<InvalidOperationException>(() => session.Append(
                Developer(new SessionSeq(3), new SessionSeq(reference), new ToolAdditionBlock("search"))));
            Assert.Contains("earlier request/header", error.Message);
            rejected++;

            // 上游 toBe(before) 是活引用比较；改钉「一条都没多」。
            Assert.Equal(3, session.SnapshotEvents().Count);
            Assert.Equal(3, session.Seq.Value);
            Assert.Empty(session.SnapshotEvents().OfType<DeveloperMessageEvent>());
            Assert.Empty(session.Surface.Nodes);
        }

        Assert.Equal(3, rejected);

        // 正对照：合法引用能写入并逐字读回。
        var accepted = session.Append(
            Developer(new SessionSeq(3), headerSeq, new ToolAdditionBlock("search")));
        Assert.Equal(new SessionSeq(3), accepted.Seq);
        Assert.Equal(4, session.SnapshotEvents().Count);
        Assert.Equal(4, session.Seq.Value);
        Assert.Equal(
            ["add:search"],
            Project([Assert.IsType<DeveloperMessageEvent>(session.SnapshotEvents()[3]).Message]));
    }

    /// <summary>
    /// <c>:99</c>：同一条绑定检查同时作用于导入的 seed 与整份日志折叠，
    /// 两个入口给出同一句错误；把绑定改回真正的头后两者都通过（正对照）。
    /// </summary>
    [Fact]
    public void TheSameBindingCheckAppliesToImportedEventsAndFullLogFolds()
    {
        var (session, headerSeq) = Opened(First);
        var invalid = Developer(new SessionSeq(3), new SessionSeq(0), new ToolAdditionBlock("search"));
        var events = new List<SessionEvent>(session.SnapshotEvents()) { invalid };
        Assert.Equal(4, events.Count);
        Assert.IsType<TurnStartEvent>(events[0]);

        var fromSeed = Assert.Throws<InvalidOperationException>(
            () => Session.Create(Sid("bad-import"), events));
        Assert.Contains("earlier request/header", fromSeed.Message);
        var fromFold = Assert.Throws<InvalidOperationException>(
            () => SurfaceFolding.Fold(events));
        Assert.Contains("earlier request/header", fromFold.Message);

        // 补格：seed 循环给错误加了 "invalid seed event at index" 前缀，
        // 内层才是同一句判据。
        Assert.Equal(
            fromFold.Message,
            Assert.IsType<InvalidOperationException>(fromSeed.InnerException).Message);

        // 正对照：绑定改回真正的 request/header 之后，两个入口都跑得通。
        var valid = new List<SessionEvent>(session.SnapshotEvents())
        {
            invalid with { HeaderSeq = headerSeq },
        };
        var restored = Session.Create(Sid("good-import"), valid);
        Assert.Equal(["add:search"], Project(restored.DeriveMessages()));
        Assert.Equal(
            new SessionSeq(3),
            Assert.Single(SurfaceFolding.Fold(valid).Nodes));
    }
}
