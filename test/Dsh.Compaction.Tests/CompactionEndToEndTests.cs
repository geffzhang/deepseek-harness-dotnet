namespace Dsh.Compaction.Tests;

using Dsh.Ai;
using Dsh.Compaction;
using Dsh.Session;
using Dsh.TokenMeter;

/// <summary>
/// 压缩闭环的**端到端**判据（§604）：真实规模会话上跑完整条链。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 为什么还需要这一组。</b> §603 的判据都是 3 个节点的夹具——它们验的是"事务的每个步骤对不对"，
/// 但**验不了"压完之后用量真的降下来了"**。而那是压缩存在的唯一目的。
/// </para>
/// <para>
/// <b>⚠️ 这里用真实形状的会话：</b>system prompt ＋ 10 轮「用户 → 工具调用 → 结果」＝ **31 个节点**，
/// 约 1.2 万 token。每一次切点都落在密集的工具配对之间。
/// </para>
/// </remarks>
public sealed class CompactionEndToEndTests
{
    private const string Provider = "test";
    private const string Model = "model-a";

    private static UserMessageEvent User(string tag, int chars = 1_600) =>
        new(new UserMessage(
            new MessageId("u-" + tag),
            [new TextBlock(tag + new string('u', chars))],
            UserMessageSource.Instance))
        {
            SurfaceOp = SurfaceOp.Append,
        };

    private static AssistantMessageEvent Call(string tag, int chars = 1_600) =>
        new(
            Turn: 1,
            Step: 1,
            new AssistantMessage(
                new MessageId("m-" + tag),
                [new ToolCallBlock(new ToolCallId("c-" + tag), "bash", "{\"cmd\":\"" + new string('a', chars) + "\"}")],
                new ModelMessageSource(Provider, Model)),
            Stream: [])
        {
            SurfaceOp = SurfaceOp.Append,
        };

    private static ToolResultEvent Result(string tag, int chars = 1_600) =>
        new(
            Turn: 1,
            Step: 1,
            new ToolResultMessage(
                new MessageId("r-" + tag),
                [new TextBlock(new string('r', chars))],
                new ToolCallId("c-" + tag),
                isError: false))
        {
            SurfaceOp = SurfaceOp.Append,
        };

    /// <summary>31 个节点、约 1.2 万 token 的真实会话。</summary>
    private static Session RealisticSession()
    {
        var session = Session.Create(new SessionId("e2e"));
        session.Append(new SystemMessageEvent(
            Turn: 0,
            Step: 0,
            new SystemMessage(
                new MessageId("sys"),
                [new TextBlock("You are a coding assistant. " + new string('s', 600))]))
        {
            SurfaceOp = SurfaceOp.Append,
        });

        for (var round = 0; round < 10; round++)
        {
            session.Append(User($"u{round}"));
            session.Append(Call($"c{round}"));
            session.Append(Result($"c{round}"));
        }

        return session;
    }

    /// <summary>一个按"条目数"给摘要的假摘要器（块数可预测，便于断言）。</summary>
    private static Summarizer Concise(int items) => (_, _, _) =>
        Task.FromResult(new SummaryResult([new TextBlock(new string('s', items))], items));

    [Fact]
    public async Task TheFixtureIsLargeEnoughForCompactionToMatter()
    {
        // ⚠️ 先证明夹具成立——否则后面每一条都会"通过"而证明的东西是零。
        var session = RealisticSession();
        var (_, total) = SurfacePricer.PriceWithTotal(session);

        Assert.Equal(31, session.Surface.Nodes.Count);
        Assert.True(total > 12_000, $"the fixture ({total} tokens) must dwarf the 8192 threshold");
    }

    [Fact]
    public async Task CompactingTheWholeHistoryActuallyLowersTheMeasuredTotal()
    {
        // ⚠️ **本组的目的**：压缩必须真的把量降下来。
        var session = RealisticSession();
        var (measurement, before) = SurfacePricer.PriceWithTotal(session);

        // 保留很小的尾巴（2 个节点），其余全压。
        var nodes = session.Surface.Nodes.ToArray();
        await CompactSurfaceRegion.CompactAsync(
            session, nodes[1], nodes[28], Concise(200), maxTokens: 512);

        var (_, after) = SurfacePricer.PriceWithTotal(session);

        Assert.True(after < before, $"compaction must lower the total ({after} must be < {before})");
        // 降到原来的一半以下才算真的压掉了（不是只省了一点点）。
        // 实测：12451 → 1133（降到 9%）。这个具体比值记在注释里，
        // 让后来的人知道这条判据不是刚好卡在边界上。
        Assert.True(after < before / 2, $"the drop must be substantial ({after} vs {before})");
    }

    [Fact]
    public async Task TheCheckpointCarriesTheSummaryTextNotJustTheFrame()
    {
        // ⚠️ **本片变异 M4 暴露的缺口**：原来只断言"总量降下来了"，
        //    而"摘要正文为空、只剩框架文字"同样能让总量降下来——**那是把历史删了，不是压缩**。
        //
        //    压缩的意义是"用一段更短的话概括原来的内容"；若概括的内容本身没了，
        //    那模型接下来看到的就是一句"前面发生过一些事"。**它会失去全部上下文。**
        var session = RealisticSession();
        var nodes = session.Surface.Nodes.ToArray();
        const string SummaryText = "SUMMARY-MARKER: the user asked for three refactors";

        await CompactSurfaceRegion.CompactAsync(
            session, nodes[1], nodes[28],
            (_, _, _) => Task.FromResult(new SummaryResult([new TextBlock(SummaryText)], 20)),
            maxTokens: 512);

        // 找到表面上的 checkpoint 消息，它的正文里必须有摘要原文。
        var found = false;
        foreach (var seq in session.Surface.Nodes)
        {
            var message = session.DeriveEventMessage(session.EventAt(seq)!);
            if (message is null) continue;
            foreach (var block in message.Content)
            {
                if (block is TextBlock text && text.Text.Contains(SummaryText, StringComparison.Ordinal))
                {
                    found = true;
                }
            }
        }

        Assert.True(found, "the checkpoint must carry the summary text, not only its framing");
    }

    [Fact]
    public async Task TheAfterStateSitsUnderTheDefaultThreshold()
    {
        // ⚠️ 与上一格互补：不只是"变小了"，而是**降到阈值以下**——那才是压缩要达到的效果。
        var session = RealisticSession();
        var nodes = session.Surface.Nodes.ToArray();

        await CompactSurfaceRegion.CompactAsync(
            session, nodes[1], nodes[28], Concise(200), maxTokens: 512);

        var (_, after) = SurfacePricer.PriceWithTotal(session);

        Assert.True(after < 8_192, $"the compacted session ({after}) must sit under the 8192 threshold");
    }

    [Fact]
    public async Task TheCutNeverSplitsAToolPairEvenAtScale()
    {
        // ⚠️ 31 个节点里每轮都是「用户 → 调用 → 结果」，配对密集。
        //    小规模（只有一对）时测不到"连跳好几格才配平"。
        var session = RealisticSession();
        var nodes = session.Surface.Nodes.ToArray();

        // 起点取 nodes[1]（system 之后的第一个用户消息），终点取 nodes[28]。
        var selection = CompactSurfaceRegion.ValidateSurfaceRegion(session, nodes[1], nodes[28]);

        Assert.Equal(nodes[1], selection.Start);
        Assert.Equal(nodes[28], selection.End);
        Assert.True(Dsh.Tools.ToolPairing.BalancedBefore(session, selection.Start));
        Assert.True(Dsh.Tools.ToolPairing.BalancedAfter(session, selection.End));
    }

    [Fact]
    public async Task AnUnbalancedCutIsRejectedAtScale()
    {
        // ⚠️ 与上一格互补：**切在调用与结果之间**必须被拒。
        //    nodes[2] 是第 0 轮的 assistant 工具调用（它的结果在 nodes[3]）。
        var session = RealisticSession();
        var nodes = session.Surface.Nodes.ToArray();

        Assert.Throws<CompactionTransactionException>(
            () => CompactSurfaceRegion.ValidateSurfaceRegion(session, nodes[1], nodes[2]));
    }

    [Fact]
    public async Task TheRetainedTailStillPricesAndTheChainIsStable()
    {
        // 压完之后，剩下的表面仍然可计价、可再次选出一个合法的区间（链条没被弄坏）。
        var session = RealisticSession();
        var nodes = session.Surface.Nodes.ToArray();

        await CompactSurfaceRegion.CompactAsync(
            session, nodes[1], nodes[28], Concise(200), maxTokens: 512);

        var (measurement, _) = SurfacePricer.PriceWithTotal(session);

        // 产出仍是逐位一致的（选区的硬前提）。
        Assert.Equal(session.Surface.Nodes.Count, measurement.Nodes.Count);
        for (var index = 0; index < measurement.Nodes.Count; index++)
        {
            Assert.Equal(session.Surface.Nodes[index], measurement.Nodes[index].Seq);
        }
    }

    [Fact]
    public async Task TwoIndependentCompactionsConvergeOnTheSameResult()
    {
        // ⚠️ 纯函数 + 事务 ⇒ 同一份输入两次跑，形状应完全一致。
        //    中间引入任何隐藏状态（缓存、计数）都会让这一格红。
        static async Task<int> CompactedNodeCount()
        {
            var session = RealisticSession();
            var nodes = session.Surface.Nodes.ToArray();
            await CompactSurfaceRegion.CompactAsync(
                session, nodes[1], nodes[28], Concise(200), maxTokens: 512);
            return session.Surface.Nodes.Count;
        }

        Assert.Equal(await CompactedNodeCount(), await CompactedNodeCount());
    }

    [Fact]
    public async Task TheCheckpointIsTheOnlyNewSurfaceNode()
    {
        // ⚠️ 28 个节点被合并成 1 条 checkpoint ⇒ 表面节点数 = 31 - 28 + 1 = 4。
        //    这个精确值钉住"遮蔽范围不多不少"。
        var session = RealisticSession();
        var nodes = session.Surface.Nodes.ToArray();

        await CompactSurfaceRegion.CompactAsync(
            session, nodes[1], nodes[28], Concise(200), maxTokens: 512);

        // 表面：[system] [checkpoint] [第 9 轮调用] [第 9 轮结果]
        Assert.Equal(4, session.Surface.Nodes.Count);
    }

    [Fact]
    public async Task TheSystemPromptSurvivesCompaction()
    {
        // ⚠️ 起点从 nodes[1] 开始（跳过 system），所以系统提示必须还在。
        var session = RealisticSession();
        var nodes = session.Surface.Nodes.ToArray();

        await CompactSurfaceRegion.CompactAsync(
            session, nodes[1], nodes[28], Concise(200), maxTokens: 512);

        var first = session.DeriveEventMessage(session.EventAt(session.Surface.Nodes[0])!);
        Assert.IsType<SystemMessage>(first);
    }

    [Fact]
    public async Task ARealisticSummarizationFailureLeavesTheHistoryIntact()
    {
        // ⚠️ 失败之后**历史必须原样**：没有 checkpoint、遮蔽范围没变。
        //    这是"事务"这个词的实际含义。
        var session = RealisticSession();
        var before = session.Surface.Nodes.ToArray();

        var failing = new Summarizer((_, _, _) =>
            Task.FromException<SummaryResult>(new InvalidOperationException("provider exploded")));

        await Assert.ThrowsAsync<CompactionTransactionException>(
            () => CompactSurfaceRegion.CompactAsync(session, before[1], before[28], failing, maxTokens: 512));

        var after = session.Surface.Nodes.ToArray();
        Assert.Equal(before.Length, after.Length);
        for (var index = 0; index < before.Length; index++)
        {
            Assert.Equal(before[index], after[index]);
        }
    }
}
