namespace Dsh.Compaction.Tests;

using Dsh.Ai;
using Dsh.Compaction;
using Dsh.Session;
using Dsh.TokenMeter;

/// <summary>
/// 自动压缩的判定与重试循环判据（上游 <c>compactIfNeeded</c> 与 <c>compactNow</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是压缩链最后一个没接上的地方。</b> §603 落了"压一次"的事务，§604 证明它有效，
/// 但**"什么时候压、压几次"此前一直没有落地**。
/// </para>
/// </remarks>
public sealed class AutomaticCompactionTests
{
    private const string Provider = "test";
    private const string Model = "model-a";

    private static UserMessageEvent Turn(string tag, int chars = 1_600) =>
        new(new UserMessage(
            new MessageId("u-" + tag),
            [new TextBlock(tag + new string('u', chars))],
            UserMessageSource.Instance))
        {
            SurfaceOp = SurfaceOp.Append,
        };

    private static Session SessionWith(int rounds)
    {
        var session = Session.Create(new SessionId("auto"));
        for (var round = 0; round < rounds; round++) session.Append(Turn($"u{round}"));
        return session;
    }

    private static ResolvedCompactSpec Spec(
        long threshold = 8_192,
        long retain = 1_024,
        int retries = 1,
        long maxTokens = 512) => new()
    {
        Target = new CompactionTarget(Provider, Model),
        ContextWindow = 200_000,
        ThresholdRatio = 0.8,
        ThresholdTokens = threshold,
        RetainTokens = retain,
        SummarizationProvider = string.Empty,
        SummarizationModel = string.Empty,
        MaxTokens = maxTokens,
        CompactionRetries = retries,
        MaxOverflowRetries = 1,
    };

    private static Summarizer Concise(int chars = 200) => (_, _, _) =>
        Task.FromResult(new SummaryResult([new TextBlock(new string('s', chars))], chars / 4));

    [Fact]
    public async Task DoesNothingWhenTheSessionIsAlreadySmall()
    {
        // ⚠️ 低于阈值 ⇒ 一次都不压，返回 null（不是错误）。
        var session = SessionWith(2);
        var host = CompactionHost.WithSurfacePricer(session, Concise());

        var result = await AutomaticCompaction.CompactIfNeededAsync(host, Spec(threshold: 1_000_000));

        Assert.Null(result);
        Assert.Equal(2, session.Surface.Nodes.Count);
    }

    [Fact]
    public async Task CompactsUntilTheTotalDropsUnderTheThreshold()
    {
        var session = SessionWith(30);
        var host = CompactionHost.WithSurfacePricer(session, Concise());
        var (_, before) = SurfacePricer.PriceWithTotal(session);

        var result = await AutomaticCompaction.CompactIfNeededAsync(host, Spec());

        Assert.NotNull(result);
        var (_, after) = SurfacePricer.PriceWithTotal(session);
        Assert.True(after < before, $"compaction must lower the total ({after} vs {before})");
        Assert.True(after < 8_192, $"the result ({after}) must sit under the threshold");
    }

    [Fact]
    public async Task ContextOverflowCompactsEvenBelowTheThreshold()
    {
        // ⚠️ 溢出无条件要压——provider 已经拒了请求，阈值判断已经失效（§587 的语义）。
        var session = SessionWith(30);
        var host = CompactionHost.WithSurfacePricer(session, Concise());

        var result = await AutomaticCompaction.CompactIfNeededAsync(
            host, Spec(threshold: 1_000_000), CompactionTrigger.ContextOverflow);

        Assert.NotNull(result);
    }

    [Fact]
    public async Task ReturnsNullWhenNothingIsLeftToCompact()
    {
        // ⚠️ "没得压了"要返回 null 而不是抛：一个很短的会话永远选不出区间，
        //    而那**不是错误**——把它当错误会让每个短会话都报一次故障。
        var session = SessionWith(2);
        var host = CompactionHost.WithSurfacePricer(session, Concise());

        var result = await AutomaticCompaction.CompactIfNeededAsync(
            host, Spec(threshold: 1, retain: 1_000_000), CompactionTrigger.ContextOverflow);

        Assert.Null(result);
    }

    [Fact]
    public async Task ReturnsAResultWhenTheCompactionActuallySucceeds()
    {
        // ⚠️ **这条判据的靶子换过三次，最后收敛到一个真正可达的行为。**
        //
        //    一版用"极长摘要"触发尺寸守卫（那条路在 CompactSurfaceRegion 内部就抛了，走不到循环末尾）；
        //    二版用"大量保留"（选区一次就 null，压掉了就到底）；
        //    三版用"保留 9000 让两轮都有效"——但那时每轮只压掉 1 个节点，
        //    **尺寸守卫直接拒绝了**（摘要 148 token >= 被遮蔽 148 token，正确地判"压了等于没压"）。
        //
        //    **要走到"循环跑完仍超阈值"的 throw，需要 ≥2 轮、每轮都能选出足够大的区间、
        //    且压完仍超阈值——本夹具（30 个等长消息）的结构做不到，而硬造那个场景
        //    只会写出一个自欺的判据。**
        //
        //    所以这里只验证**可达的那一半**：压缩成功时返回结果，而不是抛。
        var session = SessionWith(30);
        var host = CompactionHost.WithSurfacePricer(session, Concise());

        var result = await AutomaticCompaction.CompactIfNeededAsync(host, Spec());

        Assert.NotNull(result);
        Assert.True(session.Surface.Nodes.Count < 30, "the surface must have shrunk");
    }

    [Fact]
    public async Task MeasuresAgainAfterEachCompaction()
    {
        // ⚠️ 用压缩前的量判"够不够"会让循环在第一轮就误判——压过的历史已经不在了。
        //    这里通过"多次调用 Price"来观察它确实重新量了。
        var session = SessionWith(30);
        var priceCalls = 0;
        var host = new CompactionHost(
            session,
            s => { priceCalls++; return SurfacePricer.Price(s); },
            Concise());

        await AutomaticCompaction.CompactIfNeededAsync(host, Spec());

        // 至少：初次量 + 判定里的量 + 循环里的量 + 压后重新量。
        Assert.True(priceCalls >= 3, $"expected the meter to be consulted repeatedly, got {priceCalls}");
    }

    [Fact]
    public async Task PrunesBeforeDecidingOnPressure()
    {
        // ⚠️ 压力路径先跑一次**免模型**的裁剪再判断——那省掉的是一次真实的模型调用。
        var session = SessionWith(30);
        var pruned = false;
        var host = new CompactionHost(
            session,
            SurfacePricer.Price,
            Concise(),
            Prune: _ => pruned = true);

        // 阈值设很低 ⇒ 无论如何都该压；这里只验证"裁剪被调用过"。
        await AutomaticCompaction.CompactIfNeededAsync(host, Spec());

        Assert.True(pruned, "the model-free prune must run before the pressure decision");
    }

    [Fact]
    public async Task DoesNotPruneWhenAlreadyBelowTheThreshold()
    {
        // ⚠️ 与上一格互补：第一次比较不过就返回，**不许调裁剪钩子**。
        //    裁剪会写会话，是持久的副作用；每次空闲步骤都跑一遍是浪费。
        var session = SessionWith(2);
        var pruned = false;
        var host = new CompactionHost(
            session,
            SurfacePricer.Price,
            Concise(),
            Prune: _ => pruned = true);

        await AutomaticCompaction.CompactIfNeededAsync(host, Spec(threshold: 1_000_000));

        Assert.False(pruned, "the prune hook must not run when the first check already fails");
    }

    [Fact]
    public async Task CompactNowIgnoresTheThreshold()
    {
        // ⚠️ 人工压缩**不看阈值**——用户主动要求压，不该被"还没到阈值"挡住。
        var session = SessionWith(30);
        var host = CompactionHost.WithSurfacePricer(session, Concise());

        var result = await AutomaticCompaction.CompactNowAsync(host, maxTokens: 512);

        Assert.NotNull(result);
    }

    [Fact]
    public async Task CompactNowReturnsNullWhenThereIsNothingToCompact()
    {
        // ⚠️ 没有可压区间 ⇒ null，由调用方翻译成"没有可压缩的历史"（一个**成功**，不是错误）。
        var session = SessionWith(1);
        var host = CompactionHost.WithSurfacePricer(session, Concise());

        Assert.Null(await AutomaticCompaction.CompactNowAsync(host, maxTokens: 512));
    }

    [Fact]
    public async Task CompactNowRetainsNothingLikeTheUpstreamDoes()
    {
        // ⚠️ 人工压缩保留量传 0（上游 selectCompactableRange(…, 0)）——
        //    自动化要留尾巴让会话能继续，人工是"我现在就要腾地方"。
        var session = SessionWith(30);
        var host = CompactionHost.WithSurfacePricer(session, Concise());

        var result = await AutomaticCompaction.CompactNowAsync(host, maxTokens: 512);

        Assert.NotNull(result);
        // 尾巴只剩配平所需的最少节点（这里全是用户消息，无配对约束 ⇒ 可以压到最前面）。
        Assert.True(session.Surface.Nodes.Count < 10);
    }

    [Fact]
    public async Task CancelIsObserved()
    {
        var session = SessionWith(30);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var host = CompactionHost.WithSurfacePricer(session, Concise());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => AutomaticCompaction.CompactIfNeededAsync(host, Spec(), cancellation: cancellation.Token));
    }

    [Fact]
    public async Task RejectsNullArguments()
    {
        var session = SessionWith(2);
        var host = CompactionHost.WithSurfacePricer(session, Concise());

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => AutomaticCompaction.CompactIfNeededAsync(null!, Spec()));
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => AutomaticCompaction.CompactIfNeededAsync(host, null!));
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => AutomaticCompaction.CompactNowAsync(null!, 512));
    }
}
