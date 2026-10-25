namespace Dsh.Session.Tests;

using Dsh.Ai;

/// <summary>工具历史折叠：新增从被引用的头里解析、四种"重启声明系列"的触发条件、以及退回形态。</summary>
/// <remarks>
/// <para>
/// 上游 <c>tool-history.spec.ts</c> 162 行，9 个用例。它们全部经过 <c>Session</c> 的
/// <c>append</c>（于是顺带覆盖了落盘形状）；本仓还没有 <c>Session</c>，所以这里直接
/// 构造事件喂 <see cref="ToolHistoryProjection"/>。**投影本身的判据一条没少**，
/// 少的是"事件怎么进日志"那一段。
/// </para>
/// <para>
/// <b>每种比较都用同一批 <see cref="ToolSchema"/> 实例。</b> <c>ToolSchema</c> 是 record，
/// 但它的 <c>Parameters</c> 是字典，record 的自动相等对字典按**引用**比——
/// 每次新建一个内容相同的 schema，<c>Assert.Equal</c> 反而会失败。上游那边
/// <c>toEqual</c> 做的是深比较，所以它怎么写都行；这是本仓测试必须多一层小心的地方。
/// </para>
/// </remarks>
public sealed class ToolHistoryProjectionTests
{
    private static readonly ToolSchema Search = NewTool("search", "Search");
    private static readonly ToolSchema Fetch = NewTool("fetch", "Fetch");
    private static readonly ToolSchema DeferredFetch = NewTool("fetch", "Fetch", deferLoading: true);
    private static readonly ToolSchema FetchV2 = NewTool("fetch", "Fetch v2");

    private static LlmCallConfig Config() => new() { Provider = "test", Model = "test" };

    private static ToolSchema NewTool(string name, string description, bool deferLoading = false) =>
        new(name, description, new Dictionary<string, object?>(StringComparer.Ordinal), deferLoading);

    private static RequestHeaderEvent Header(int seq, RequestHeaderReason reason, params ToolSchema[] tools) =>
        new(
            new EpochHeader
            {
                Config = Config(),
                Tools = tools.Length == 0 ? null : tools,
            },
            reason)
        {
            Seq = new SessionSeq(seq),
            Time = 0,
        };

    private static RequestHeaderEvent HeaderAt(
        int seq,
        RequestHeaderReason reason,
        bool startsSeries,
        params ToolSchema[] tools) =>
        new(
            new EpochHeader
            {
                Config = Config(),
                Tools = tools.Length == 0 ? null : tools,
            },
            reason,
            startsSeries)
        {
            Seq = new SessionSeq(seq),
            Time = 0,
        };

    private static DeveloperMessageEvent Developer(
        int seq,
        MessageId id,
        SessionSeq? headerSeq,
        params ContentBlock[] blocks) =>
        new(1, 1, new DeveloperMessage(id, blocks, UserMessageSource.Instance), headerSeq)
        {
            Seq = new SessionSeq(seq),
            Time = 0,
            SurfaceOp = SurfaceOp.Append,
        };

    private static ContentBlock Add(string name) => new ToolAdditionBlock(name);

    private static ContentBlock Remove(string name) => new ToolRemovalBlock(name);

    private static ToolHistoryProjection Opened(params ToolSchema[] tools)
    {
        var projection = new ToolHistoryProjection();
        projection.Apply(Header(2, RequestHeaderReason.Initial, tools));
        return projection;
    }

    private static string[] Names(ToolHistory history) => [.. history.Tools.Select(tool => tool.Name)];

    [Fact]
    public void ReturnsActiveDeclarationsWithNoUpdatesForAnInitialHeader()
    {
        var history = Opened(Search).Snapshot();

        Assert.Equal(["search"], Names(history));
        Assert.Empty(history.Updates);
    }

    [Fact]
    public void ResolvesAdditionsFromTheirReferencedHeaderAndKeepsEarlierSnapshotsUnchanged()
    {
        var projection = Opened(Search);
        var initial = projection.Snapshot();

        projection.Apply(Header(3, RequestHeaderReason.Change, Search, Fetch));
        var addedId = new MessageId("added");
        projection.Apply(Developer(4, addedId, new SessionSeq(3), Add("fetch")));

        var afterAddition = projection.Snapshot();
        Assert.Equal(["search"], Names(afterAddition));
        var update = Assert.Single(afterAddition.Updates);
        Assert.Equal(addedId, update.MessageId);
        Assert.Equal([Fetch], update.Additions);

        projection.Apply(Header(5, RequestHeaderReason.Change, Search));
        var removedId = new MessageId("removed");
        projection.Apply(Developer(6, removedId, null, Remove("fetch"), new TextBlock("fetch is disabled")));

        var final = projection.Snapshot();
        Assert.Equal(["search"], Names(final));
        Assert.Equal([addedId, removedId], final.Updates.Select(entry => entry.MessageId));
        Assert.Empty(final.Updates[1].Additions);

        // 早先读到的快照不被后续事件改动。
        Assert.Empty(initial.Updates);
        Assert.Single(afterAddition.Updates);
    }

    /// <summary><c>series</c> 原因与 <c>startsSeries</c> 标记各自都能重启声明系列。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestartsDeclarationsAtAnExplicitSeriesStart(bool useStartsSeries)
    {
        var projection = Opened(Search);
        projection.Apply(Header(3, RequestHeaderReason.Change, Search, Fetch));
        projection.Apply(Developer(4, new MessageId("first"), new SessionSeq(3), Add("fetch")));

        projection.Apply(useStartsSeries
            ? HeaderAt(5, RequestHeaderReason.Change, true, Search, Fetch)
            : Header(5, RequestHeaderReason.Series, Search, Fetch));

        var restarted = projection.Snapshot();
        Assert.Equal(["search", "fetch"], Names(restarted));
        Assert.Empty(restarted.Updates);

        var addedId = new MessageId("second");
        projection.Apply(Developer(6, addedId, new SessionSeq(5), Add("fetch")));

        var afterRestart = projection.Snapshot();
        var update = Assert.Single(afterRestart.Updates);
        Assert.Equal(addedId, update.MessageId);
        Assert.Equal([Fetch], update.Additions);
    }

    [Fact]
    public void RestartsDeclarationsWhenARetainedNameReturnsWithAChangedDefinition()
    {
        var projection = Opened(Search, Fetch);
        projection.Apply(Header(3, RequestHeaderReason.Change, Search));
        projection.Apply(Developer(4, new MessageId("removed"), null, Remove("fetch")));

        projection.Apply(Header(5, RequestHeaderReason.Change, Search, FetchV2));
        var addedId = new MessageId("re-added");
        projection.Apply(Developer(6, addedId, new SessionSeq(5), Add("fetch")));

        var history = projection.Snapshot();
        Assert.Equal(["search", "fetch"], Names(history));
        Assert.Equal("Fetch v2", history.Tools[1].Description);

        // 换定义触发了重启，所以只剩重启之后那一条更新。
        var update = Assert.Single(history.Updates);
        Assert.Equal(addedId, update.MessageId);
        Assert.Equal([FetchV2], update.Additions);
    }

    [Fact]
    public void ActivatesDeferredBaselineToolsThroughFoldedHistory()
    {
        var tools = new[] { Search, DeferredFetch };
        var projection = Opened(tools);

        var addedId = new MessageId("added");
        projection.Apply(Developer(3, addedId, new SessionSeq(2), Add("search"), Add("fetch")));
        var duplicateId = new MessageId("duplicate");
        projection.Apply(Developer(4, duplicateId, new SessionSeq(2), Add("fetch")));

        var history = projection.Snapshot();

        Assert.Equal(["search", "fetch"], Names(history));
        Assert.Equal([addedId, duplicateId], history.Updates.Select(entry => entry.MessageId));
        Assert.Equal([Search, DeferredFetch], history.Updates[0].Additions);
        Assert.Equal([DeferredFetch], history.Updates[1].Additions);
    }

    [Fact]
    public void ContinuesTheSeriesWhenARetainedNameIsRestoredUnchanged()
    {
        var projection = Opened(Search, Fetch);
        projection.Apply(Header(3, RequestHeaderReason.Change, Search));
        var removedId = new MessageId("removed");
        projection.Apply(Developer(4, removedId, null, Remove("fetch")));

        projection.Apply(Header(5, RequestHeaderReason.Change, Search, Fetch));
        var restoredId = new MessageId("restored");
        projection.Apply(Developer(6, restoredId, new SessionSeq(5), Add("fetch")));

        var history = projection.Snapshot();

        Assert.Equal(["search", "fetch"], Names(history));
        Assert.Equal([removedId, restoredId], history.Updates.Select(entry => entry.MessageId));
        Assert.Empty(history.Updates[0].Additions);
        Assert.Equal([Fetch], history.Updates[1].Additions);
    }

    /// <summary>
    /// 头里有工具、却没有解释它们怎么来的 developer 消息（旧版本写的日志）：退回
    /// "只有活动声明"的形态，不要报一份对不上的更新列表。
    /// </summary>
    [Fact]
    public void FallsBackToCompleteActiveDeclarationsWhileAHeaderLacksItsUpdateRecord()
    {
        var projection = Opened(Search);
        projection.Apply(Header(3, RequestHeaderReason.Change, Search, Fetch));

        var lacking = projection.Snapshot();
        Assert.Equal(["search", "fetch"], Names(lacking));
        Assert.Empty(lacking.Updates);

        var addedId = new MessageId("added");
        projection.Apply(Developer(4, addedId, new SessionSeq(3), Add("fetch")));

        var resolved = projection.Snapshot();
        Assert.Equal(["search"], Names(resolved));
        var update = Assert.Single(resolved.Updates);
        Assert.Equal(addedId, update.MessageId);
        Assert.Equal([Fetch], update.Additions);

        projection.Apply(Header(5, RequestHeaderReason.Change, Search));

        var removed = projection.Snapshot();
        Assert.Equal(["search"], Names(removed));
        Assert.Empty(removed.Updates);
    }

    /// <summary>继承来的前缀与恢复之后的活事件，折叠结果必须与"一口气喂完"一致。</summary>
    [Fact]
    public void ReconstructsInheritedHistoryAndContinuesFromLiveEvents()
    {
        SessionEvent[] inherited =
        [
            Header(2, RequestHeaderReason.Initial, Search),
            Header(3, RequestHeaderReason.Change, Search, Fetch),
            Developer(4, new MessageId("added"), new SessionSeq(3), Add("fetch")),
        ];

        var all = new ToolHistoryProjection();
        foreach (var entry in inherited)
        {
            all.Apply(entry);
        }

        var restored = new ToolHistoryProjection();
        foreach (var entry in inherited)
        {
            restored.Apply(entry);
        }

        restored.Apply(Header(5, RequestHeaderReason.Change, Search));
        var removedId = new MessageId("removed");
        restored.Apply(Developer(6, removedId, null, Remove("fetch")));

        // 恢复侧多了一条移除，继承侧保持原样。
        Assert.Single(all.Snapshot().Updates);
        Assert.Equal(2, restored.Snapshot().Updates.Count);
        Assert.Equal(removedId, restored.Snapshot().Updates[^1].MessageId);
    }

    [Fact]
    public void RefusesAnAdditionWhoseReferencedHeaderLacksTheDefinition()
    {
        var projection = new ToolHistoryProjection();
        projection.Apply(Header(0, RequestHeaderReason.Initial, Search));
        projection.Apply(Header(1, RequestHeaderReason.Change, Search));

        var error = Assert.Throws<InvalidOperationException>(
            () => projection.Apply(Developer(2, new MessageId("bad"), new SessionSeq(1), Add("fetch"))));

        Assert.Equal("tool history: missing definition for fetch", error.Message);
    }

    /// <summary>引用一个不存在的头序号等同于"没有定义"，同样拒绝——不静默当成空定义。</summary>
    [Fact]
    public void RefusesAnAdditionThatCitesAnUnknownHeader()
    {
        var projection = Opened(Search);

        var error = Assert.Throws<InvalidOperationException>(
            () => projection.Apply(Developer(3, new MessageId("bad"), new SessionSeq(99), Add("search"))));

        Assert.Equal("tool history: missing definition for search", error.Message);
    }

    /// <summary>同一条消息里先加后删同一个名字：最终不可用（按块的出现顺序处理）。</summary>
    [Fact]
    public void AppliesAdditionsAndRemovalsInBlockOrder()
    {
        var projection = Opened(Search, Fetch);
        projection.Apply(Header(3, RequestHeaderReason.Change, Search, Fetch));
        projection.Apply(Developer(4, new MessageId("flip"), new SessionSeq(3), Add("fetch"), Remove("fetch")));

        // available 变成 {search}，与 active 的两项不一致 → 退回活动声明形态。
        var history = projection.Snapshot();
        Assert.Equal(["search", "fetch"], Names(history));
        Assert.Empty(history.Updates);

        var reversed = Opened(Search, Fetch);
        reversed.Apply(Header(3, RequestHeaderReason.Change, Search, Fetch));
        reversed.Apply(Developer(4, new MessageId("flip"), new SessionSeq(3), Remove("fetch"), Add("fetch")));

        // 反过来（先删后加）最终可用，于是形状一致、走正常历史。
        Assert.Single(reversed.Snapshot().Updates);
    }

    /// <summary>无关事件不改状态：<c>Apply</c> 只认两种类型。</summary>
    [Fact]
    public void IgnoresUnrelatedEvents()
    {
        var projection = Opened(Search);
        var before = projection.Snapshot();

        projection.Apply(new TurnStartEvent(1) { Seq = new SessionSeq(10), Time = 0 });
        projection.Apply(new StepStartEvent(1, 1) { Seq = new SessionSeq(11), Time = 0 });
        projection.Apply(new SessionEndSeedEvent { Seq = new SessionSeq(12), Time = 0 });

        var after = projection.Snapshot();
        Assert.Equal(Names(before), Names(after));
        Assert.Empty(after.Updates);
    }
}
