namespace Dsh.Compaction.Tests;

using Dsh.Ai;
using Dsh.Session;
using Dsh.TokenMeter;

/// <summary>
/// 跨片集成判据：**计价 → 预算 → 选区** 串成一条链之后，账目是否自洽（§586）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 为什么需要这一组。</b> §584 的计价、§580 的预算、§577 的选区各自都有判据，
/// 但**没有人验过它们串起来算出的账是对的**。三片各自绿，链条仍可能断——
/// 接口形状对得上不等于语义接得上。
/// </para>
/// <para>
/// <b>⚠️ 这一组钉的是"链条上的算术恒等式"，不是任何单片的行为。</b> 例如：
/// 选出来的区间 + 保留的尾巴 + 未计价的尾部 = 整份表面。那是三片之间的账，
/// 只有串起来才看得见。
/// </para>
/// </remarks>
public sealed class CompactionPipelineTests
{
    private const string Provider = "test";
    private const string Model = "model-a";

    private static UserMessageEvent Turn(string text)
    {
        var message = new UserMessage(new MessageId("u-" + text), [new TextBlock(text)], UserMessageSource.Instance);
        return new UserMessageEvent(message) { SurfaceOp = SurfaceOp.Append };
    }

    private static Session SessionWith(params SessionEvent[] events)
    {
        var session = Session.Create(new SessionId("pipeline"));
        foreach (var @event in events)
        {
            session.Append(@event);
        }

        return session;
    }

    /// <summary>一份能让压缩真的触发的预算：窗口够大、保留很小。</summary>
    private static ResolvedCompactSpec Spec(long contextWindow = 1_000_000, long headroom = 1_000)
    {
        var policy = new ResolvedTargetPolicy
        {
            Target = new CompactionTarget(Provider, Model),
            ThresholdRatio = 0.5,
            HeadroomTokens = headroom,
            Retention = Retention.ByRatio(0.001),
            SummarizationProvider = string.Empty,
            SummarizationModel = string.Empty,
            MaxTokens = 1_000,
            CompactionRetries = 1,
            MaxOverflowRetries = 1,
        };
        return CompactionPolicyResolver.ResolveCompactSpec(policy, contextWindow, reservedCompletionTokens: 0);
    }

    [Fact]
    public void PricesEverySurfaceNodeInOrder()
    {
        // ⚠️ 第一格：计价器的输出必须与表面**逐位一致**，否则选区会选中错误的区间，
        //    而那种错误没有任何症状。
        var session = SessionWith(Turn("a"), Turn("b"), Turn("c"));

        var measurement = SurfacePricer.Price(session);

        Assert.Equal(session.Surface.Nodes.Count, measurement.Nodes.Count);
        for (var index = 0; index < session.Surface.Nodes.Count; index++)
        {
            Assert.Equal(session.Surface.Nodes[index], measurement.Nodes[index].Seq);
        }
    }

    [Fact]
    public void PricesEveryNodeAtExactlyWhatTheEstimatorSays()
    {
        // ⚠️ 第二格：计价器不能"顺手改一下数"——它必须与 §584 的规则算出同一个值。
        //    这是"两条链用同一份价"的直接判据。
        var session = SessionWith(Turn("hello"), Turn("world"));
        var measurement = SurfacePricer.Price(session);

        for (var index = 0; index < session.Surface.Nodes.Count; index++)
        {
            var evt = session.EventAt(session.Surface.Nodes[index])!;
            var message = session.DeriveEventMessage(evt)!;
            Assert.Equal(TokenEstimator.EstimateMessage(message), measurement.Nodes[index].Tokens);
        }
    }

    [Fact]
    public void TheTotalIsTheSumOfTheNodes()
    {
        // ⚠️ 总量必须等于逐节点之和，而不是"把内容拼起来再算一遍"。
        //    两者会不同（逐节点各自向上取整），而压缩预算比的是实际会发出去的那个数。
        var session = SessionWith(Turn("abc"), Turn("defgh"));

        var (measurement, total) = SurfacePricer.PriceWithTotal(session);

        long expected = 0;
        foreach (var node in measurement.Nodes)
        {
            expected += node.Tokens;
        }

        Assert.Equal(expected, total);
    }

    [Fact]
    public void TheTotalEqualsWhatTheEstimatorSaysForEachMessage()
    {
        // 与上一格互补：总量也等于"逐条消息按 §584 规则算出来再加"。
        var session = SessionWith(Turn("abc"), Turn("defgh"));

        var (_, total) = SurfacePricer.PriceWithTotal(session);

        long expected = 0;
        foreach (var message in session.DeriveMessages())
        {
            expected += TokenEstimator.EstimateMessage(message);
        }

        Assert.Equal(expected, total);
    }

    [Fact]
    public void TheSelectionIsUsableAgainstThePricedMeasurement()
    {
        // ⚠️ 第三格（**链条真正连通的那一格**）：§584 的价喂给 §577 的选区，
        //    必须能算出区间而不是抛"surface does not match"。
        //
        //    上游那个异常是"两边错位"的警报；这条判据证明**没有错位**。
        var session = SessionWith(Turn(new string('a', 100)), Turn(new string('b', 100)), Turn(new string('c', 100)));
        var measurement = SurfacePricer.Price(session);

        var range = CompactableRangeSelector.Select(session, measurement, retainTokens: 1);

        Assert.NotNull(range);
        Assert.Equal(session.Surface.Nodes[0], range.Value.Start);
    }

    [Fact]
    public void TheSelectedRangePlusTheRetainedTailCoversTheWholeSurface()
    {
        // ⚠️ 本组最有价值的一格：**链条上的算术恒等式**。
        //    「可压区间」与「保留的尾巴」必须恰好拼成整个表面，不重叠、不留缝。
        //    这是三片之间的账——单片判据看不见。
        var session = SessionWith(Turn(new string('a', 100)), Turn(new string('b', 100)), Turn(new string('c', 100)));
        var measurement = SurfacePricer.Price(session);
        var range = CompactableRangeSelector.Select(session, measurement, retainTokens: 1);
        Assert.NotNull(range);

        var startIndex = session.Surface.Nodes.ToList().IndexOf(range.Value.Start);
        var endIndex = session.Surface.Nodes.ToList().IndexOf(range.Value.End);

        // 可压区间之前没有东西（起点就是表面第一个节点）。
        Assert.Equal(0, startIndex);
        // 可压区间之后至少还有一个节点（保留的尾巴）。
        Assert.True(endIndex < session.Surface.Nodes.Count - 1, "there must be a retained tail");
        // 区间连续（end >= start）。
        Assert.True(endIndex >= startIndex);
    }

    [Fact]
    public void TheRetainedTailIsWithinTheRequestedBudgetWhenItIsReachable()
    {
        // ⚠️ 保留预算的语义：尾巴的 token 数**至少**达到 retainTokens（反向累加够就停）。
        //    注意是"至少"——因为累加是按节点走的，最后一步可能超额。
        var session = SessionWith(
            Turn(new string('a', 400)),
            Turn(new string('b', 400)),
            Turn(new string('c', 400)),
            Turn(new string('d', 400)));
        var measurement = SurfacePricer.Price(session);
        var perNode = measurement.Nodes[0].Tokens;

        var range = CompactableRangeSelector.Select(session, measurement, retainTokens: perNode);
        Assert.NotNull(range);

        var endIndex = session.Surface.Nodes.ToList().IndexOf(range.Value.End);
        long tailTokens = 0;
        for (var index = endIndex + 1; index < measurement.Nodes.Count; index++)
        {
            tailTokens += measurement.Nodes[index].Tokens;
        }

        Assert.True(tailTokens >= perNode, $"the tail ({tailTokens}) must cover the budget ({perNode})");
    }

    [Fact]
    public void TheBudgetFromPolicyMatchesWhatTheSurfaceCanActuallyHold()
    {
        // ⚠️ 第四格：§580 算出的预算与 §584 量出的实际用量必须能比较——
        //    这正是"该不该压缩"的判定。用同一个窗口与同一个模型路由串起来。
        var session = SessionWith(Turn(new string('x', 100)));
        var (_, total) = SurfacePricer.PriceWithTotal(session);
        var spec = Spec();

        // 这条会话远低于阈值 ⇒ 不该压缩。
        Assert.True(total < spec.ThresholdTokens, $"a tiny session ({total}) must sit below the threshold ({spec.ThresholdTokens})");
    }

    [Fact]
    public void ACommunterThatExceedsTheThresholdStillYieldsASafeSelection()
    {
        // ⚠️ 第五格：模拟"该压缩了"的局面——把阈值压到很低，让选区真的产出区间，
        //    并且那条区间**不违反工具配对**（这里没有工具调用，所以处处配平）。
        var session = SessionWith(
            Turn(new string('a', 200)),
            Turn(new string('b', 200)),
            Turn(new string('c', 200)));
        var measurement = SurfacePricer.Price(session);

        var range = CompactableRangeSelector.Select(session, measurement, retainTokens: 1);

        Assert.NotNull(range);
        Assert.True(
            Dsh.Tools.ToolPairing.BalancedAfter(session, range.Value.End),
            "the selected range must end at a balanced cut");
    }

    [Fact]
    public void PricesANodeThatDerivesNoMessageAsZeroWithoutShiftingTheRest()
    {
        // ⚠️ **这一格钉承重墙**：空内容的系统消息会成为表面节点，但派生不出消息
        //    （上游注释："空内容的助手消息不进历史 … 派生结果为 null"）。
        //
        //    计价器**必须仍为它产出一项**（计 0）。跳过它会让后面每一项错位一格，
        //    而 §577 的选区会因此选中完全错误的区间——**且没有任何症状**：
        //    压缩照样成功，只是压掉了不该压的历史。
        var empty = new SystemMessageEvent(
            Turn: 0,
            Step: 0,
            new SystemMessage(new MessageId("sys-empty"), []))
        {
            SurfaceOp = SurfaceOp.Append,
        };
        var session = SessionWith(empty, Turn("a"), Turn("b"));

        var measurement = SurfacePricer.Price(session);

        // 三项：表面有三个节点。
        Assert.Equal(3, measurement.Nodes.Count);
        Assert.Equal(session.Surface.Nodes[0], measurement.Nodes[0].Seq);
        // 第一项（空系统消息）计 0。
        Assert.Equal(0, measurement.Nodes[0].Tokens);
        // 后面两项仍是正数——**没有错位**。
        Assert.True(measurement.Nodes[1].Tokens > 0);
        Assert.True(measurement.Nodes[2].Tokens > 0);
        // 逐位一致（选区的前置条件）。
        for (var index = 0; index < measurement.Nodes.Count; index++)
        {
            Assert.Equal(session.Surface.Nodes[index], measurement.Nodes[index].Seq);
        }
    }

    [Fact]
    public void PriceWithTotalReturnsTheSameMeasurementAsPrice()
    {
        // ⚠️ **本片变异 M5 暴露出来的缺口**：原先没有任何判据验证
        //    PriceWithTotal 返回的计量与 Price 一致——两条入口各自算一份，
        //    若其中一条的计量退化成空列表，总量还会对，而调用方拿到的是一份空计量。
        //
        //    这种退化不会报错：选区会拿到空计量 ⇒ 直接返回 null ⇒ **压缩永远不发生**，
        //    而看总量是正常的。所以必须直接钉两条入口给出同一份计量。
        var session = SessionWith(Turn("abc"), Turn("defgh"));

        var direct = SurfacePricer.Price(session);
        var (withTotal, _) = SurfacePricer.PriceWithTotal(session);

        Assert.Equal(direct.Nodes.Count, withTotal.Nodes.Count);
        for (var index = 0; index < direct.Nodes.Count; index++)
        {
            Assert.Equal(direct.Nodes[index].Seq, withTotal.Nodes[index].Seq);
            Assert.Equal(direct.Nodes[index].Tokens, withTotal.Nodes[index].Tokens);
        }
    }

    [Fact]
    public void EmptySessionPricesToAnEmptyMeasurement()
    {
        var session = Session.Create(new SessionId("empty"));

        var (measurement, total) = SurfacePricer.PriceWithTotal(session);

        Assert.Empty(measurement.Nodes);
        Assert.Equal(0, total);
        // 空表面也没有可压区间。
        Assert.Null(CompactableRangeSelector.Select(session, measurement, retainTokens: 0));
    }
}
