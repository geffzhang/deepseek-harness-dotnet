namespace Dsh.Compaction.Tests;

using Dsh.Ai;
using Dsh.Session;
using Dsh.TokenMeter;
using Dsh.Tools;

/// <summary>
/// 贴近真实规模的场景判据（§588）：30 条消息、多处工具调用对、总价远超默认阈值。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 为什么需要这个规模。</b> §586／§587 的判据都是三五个节点、几百字符——
/// 那种规模测不出<b>累加与索引在几十个节点上的行为</b>，也测不出
/// <b>连续多个工具配对</b>时收缩会停在哪里。
/// </para>
/// <para>
/// <b>⚠️ 这一组专钉四件事</b>（每一件在小规模里都可能"恰好对"）：
/// </para>
/// <list type="number">
/// <item>选区确实覆盖了<b>大部分</b>历史（不是只压掉第一条）；</item>
/// <item>保留的尾巴确实在预算内；</item>
/// <item>工具配对没有被切开（<b>连续多对</b>时最容易切错）；</item>
/// <item>压完之后的估算总量<b>确实降到了阈值以下</b>（否则压缩等于白做）。</item>
/// </list>
/// </remarks>
public sealed class CompactionScenarioTests
{
    private const string Provider = "test";
    private const string Model = "model-a";

    /// <summary>构造一条用户消息（内容长度可控）。</summary>
    private static UserMessageEvent User(string tag, int chars = 1_600)
    {
        var text = tag + new string('u', chars);
        return new UserMessageEvent(
            new UserMessage(new MessageId("u-" + tag), [new TextBlock(text)], UserMessageSource.Instance))
        {
            SurfaceOp = SurfaceOp.Append,
        };
    }

    /// <summary>构造一条带工具调用的助手消息。</summary>
    private static AssistantMessageEvent Call(string tag, int chars = 1_600)
    {
        var arguments = "{\"cmd\":\"" + new string('a', chars) + "\"}";
        return new AssistantMessageEvent(
            Turn: 1,
            Step: 1,
            new AssistantMessage(
                new MessageId("m-" + tag),
                [new ToolCallBlock(new ToolCallId("c-" + tag), "bash", arguments)],
                new ModelMessageSource(Provider, Model)),
            Stream: [])
        {
            SurfaceOp = SurfaceOp.Append,
        };
    }

    /// <summary>构造一条工具结果。</summary>
    private static ToolResultEvent Result(string tag, int chars = 1_600)
    {
        return new ToolResultEvent(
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
    }

    /// <summary>
    /// 一段真实形状的历史：**system prompt ＋ 10 轮「用户 → 工具调用 → 结果」**。
    /// </summary>
    /// <remarks>
    /// ⚠️ **开头必须有那条 system/message。** 真实会话几乎总有系统提示，而缺了它
    /// 会让"开头不纳入可压区间"这条规则**完全走不到**——那时任何关于它的变异都不会被抓住
    /// （§588 的变异 M3 就是这么发现的）。
    /// </remarks>
    private static Session RealisticSession()
    {
        var session = Session.Create(new SessionId("scenario"));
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

    private static ResolvedCompactSpec Spec() => new()
    {
        Target = new CompactionTarget(Provider, Model),
        ContextWindow = 200_000,
        ThresholdRatio = 0.8,
        ThresholdTokens = 8_192,
        RetainTokens = 1_024,
        SummarizationProvider = string.Empty,
        SummarizationModel = string.Empty,
        MaxTokens = 1_024,
        CompactionRetries = 1,
        MaxOverflowRetries = 1,
    };

    [Fact]
    public void TheScenarioIsActuallyLargeEnoughToExceedTheThreshold()
    {
        // ⚠️ 首先证明**这个夹具真的够大**——否则后面每一条判据都会因为"根本没超阈值"
        //    而平凡通过。这是"先问裸夹具会不会绿"的直接应用。
        var session = RealisticSession();
        var (_, total) = SurfacePricer.PriceWithTotal(session);

        Assert.Equal(31, session.Surface.Nodes.Count);
        // 30 个节点、每节点约 400 token ⇒ 总量一万二上下，**远超** 8192。
        // ⚠️ 这里判"远超"而不是"刚好超过"：刚好超过的夹具会让后面几条判据落在边界上，
        //    边界上的红绿取决于取整方向，那种不稳定会掩盖真正的错。
        Assert.True(total > 12_000, $"the fixture ({total} tokens) must dwarf the 8192 threshold");
    }

    [Fact]
    public void TheGateActuallyFiresOnThisScenario()
    {
        // 与上一格互补：判定层也认为该压。
        var session = RealisticSession();
        var (_, total) = SurfacePricer.PriceWithTotal(session);

        Assert.True(CompactionGate.ShouldCompact(CompactionTrigger.Pressure, total, Spec()));
    }

    [Fact]
    public void TheSelectionCoversMostOfTheHistory()
    {
        // ⚠️ 不变量一：选区要覆盖**大部分**历史，不是只压掉第一条。
        //    30 个节点里，保留预算 1024 大约对应最后几个节点；
        //    所以可压区间应该覆盖前面一大半。
        var session = RealisticSession();
        var (measurement, _) = SurfacePricer.PriceWithTotal(session);

        var range = CompactableRangeSelector.Select(session, measurement, retainTokens: 1_024);
        Assert.NotNull(range);

        var nodes = session.Surface.Nodes.ToList();
        var endIndex = nodes.IndexOf(range.Value.End);
        var covered = endIndex + 1;

        // ⚠️ 起点必须是**索引 1**（跳过开头那条系统提示），不是 0。
        Assert.Equal(1, nodes.IndexOf(range.Value.Start));
        // ⚠️ 钉**精确值**：30 个节点、每节点约 400 token、保留 1024 ⇒ 保留 3 个、可压 27 个。
        //    这是确定性算法的固定结果；若实现变化让这个数变了，那应该是一次有意的变更，
        //    判据就该红——写 `>= 26` 会让"多留一个节点"这种退化悄悄通过。
        // 31 个节点：跳过 1 个 system prompt、保留 2 个 ⇒ 可压 28 个。
        Assert.Equal(28, covered);
    }

    [Fact]
    public void TheRetainedTailIsWithinTheBudget()
    {
        // ⚠️ 不变量二：保留的尾巴在预算内（这里可以判"在"，因为预算是按节点累加的，
        //    而每个节点的价都远小于总预算）。
        var session = RealisticSession();
        var (measurement, _) = SurfacePricer.PriceWithTotal(session);

        var range = CompactableRangeSelector.Select(session, measurement, retainTokens: 1_024);
        Assert.NotNull(range);

        var nodes = session.Surface.Nodes.ToList();
        var endIndex = nodes.IndexOf(range.Value.End);

        long tail = 0;
        for (var index = endIndex + 1; index < measurement.Nodes.Count; index++)
        {
            tail += measurement.Nodes[index].Tokens;
        }

        Assert.True(tail >= 1_024, $"the retained tail ({tail}) must cover the 1024 budget");
        // 尾巴不该大到把整段历史都留下（那等于没压）。
        // 尾巴不该大到把整段历史都留下：1024 的预算对应约 3 个节点（≈1200 token）。
        Assert.True(tail < 3_000, $"the retained tail ({tail}) must stay small");
    }

    [Fact]
    public void NoToolPairIsSplitAcrossTheCut()
    {
        // ⚠️ 不变量三（本组最要紧的一条）：**绝不切开任何工具调用与它的结果**。
        //    这个夹具里每轮都是「用户 → 调用 → 结果」，所以配对密集，
        //    收缩逻辑要连跳好几格才找到配平位置——小规模（只有一对）时测不到这个。
        var session = RealisticSession();
        var (measurement, _) = SurfacePricer.PriceWithTotal(session);

        var range = CompactableRangeSelector.Select(session, measurement, retainTokens: 1_024);
        Assert.NotNull(range);

        // 切点必须配平。
        Assert.True(
            ToolPairing.BalancedAfter(session, range.Value.End),
            "the selected range must end at a balanced cut");
        // 起点也必须配平（否则前面也有悬挂的调用）。
        Assert.True(
            ToolPairing.BalancedBefore(session, range.Value.Start),
            "the selected range must start at a balanced cut");
    }

    [Fact]
    public void EveryCallInTheRetainedTailHasItsResult()
    {
        // 与上一格互补、且更贴近"模型会看到什么"：**保留下来那段里，
        // 每一个调用都必须有结果**。这是不变量三的可观察形式。
        var session = RealisticSession();
        var (measurement, _) = SurfacePricer.PriceWithTotal(session);

        var range = CompactableRangeSelector.Select(session, measurement, retainTokens: 1_024);
        Assert.NotNull(range);

        var nodes = session.Surface.Nodes.ToList();
        var endIndex = nodes.IndexOf(range.Value.End);

        var openCalls = new HashSet<string>(StringComparer.Ordinal);
        for (var index = endIndex + 1; index < nodes.Count; index++)
        {
            var message = session.DeriveEventMessage(session.EventAt(nodes[index])!)!;
            foreach (var block in message.Content)
            {
                if (block is ToolCallBlock call) openCalls.Add(call.Id.Value);
                if (message is ToolResultMessage result) openCalls.Remove(result.ToolCallId.Value);
            }
        }

        Assert.Empty(openCalls);
    }

    [Fact]
    public void CompactingTheRangeBringsTheEstimatedTotalUnderTheThreshold()
    {
        // ⚠️ 不变量四：压完之后**确实降到阈值以下**——否则压缩等于白做。
        //
        //    这里模拟"压完之后剩下的内容"：保留下来的尾巴 + 一条替换用的摘要消息。
        //    摘要按上游的框架形状估（框架文字 + 摘要本体）。
        var session = RealisticSession();
        var (measurement, _) = SurfacePricer.PriceWithTotal(session);

        var range = CompactableRangeSelector.Select(session, measurement, retainTokens: 1_024);
        Assert.NotNull(range);

        var nodes = session.Surface.Nodes.ToList();
        var endIndex = nodes.IndexOf(range.Value.End);

        // 替换后的估算：一条摘要消息 + 保留的尾巴。
        var summaryTokens = (long)TokenEstimator.EstimateMessage(
            new UserMessage(new MessageId("summary"), [new TextBlock(new string('s', 800))], UserMessageSource.Instance));
        long tailTokens = 0;
        for (var index = endIndex + 1; index < measurement.Nodes.Count; index++)
        {
            tailTokens += measurement.Nodes[index].Tokens;
        }

        var afterCompaction = summaryTokens + tailTokens;

        Assert.True(
            afterCompaction < 8_192,
            $"after compaction the session ({afterCompaction}) must sit under the 8192 threshold");
    }

    [Fact]
    public void TheChainIsStableAcrossTwoRuns()
    {
        // ⚠️ 纯函数链：同一份会话跑两次必须给出同一个区间。
        //    若中间引入了任何隐藏状态（缓存、计数），这一格会红。
        var first = RealisticSession();
        var second = RealisticSession();

        var (m1, _) = SurfacePricer.PriceWithTotal(first);
        var (m2, _) = SurfacePricer.PriceWithTotal(second);
        var r1 = CompactableRangeSelector.Select(first, m1, retainTokens: 1_024);
        var r2 = CompactableRangeSelector.Select(second, m2, retainTokens: 1_024);

        Assert.NotNull(r1);
        Assert.NotNull(r2);
        // 两个会话的序号与结构一致 ⇒ 区间必须逐位相同。
        Assert.Equal(r1.Value.Start, r2.Value.Start);
        Assert.Equal(r1.Value.End, r2.Value.End);
    }

    [Fact]
    public void ALargerRetainBudgetShrinksTheCompactableRange()
    {
        // ⚠️ 单调性：保留预算越大，可压区间越小（或不变）。
        //    这是"预算真的在起作用"的判据——若预算被忽略，两个区间会相同。
        var session = RealisticSession();
        var (measurement, _) = SurfacePricer.PriceWithTotal(session);

        var small = CompactableRangeSelector.Select(session, measurement, retainTokens: 1_024);
        var large = CompactableRangeSelector.Select(session, measurement, retainTokens: 4_096);

        Assert.NotNull(small);
        Assert.NotNull(large);
        var nodes = session.Surface.Nodes.ToList();
        Assert.True(
            nodes.IndexOf(large.Value.End) <= nodes.IndexOf(small.Value.End),
            "a larger retain budget must not grow the compactable range");
    }
}
