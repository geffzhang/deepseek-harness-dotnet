namespace Dsh.Compaction.Tests;

using Dsh.Ai;
using Dsh.Compaction;
using Dsh.Session;

/// <summary>
/// 压缩事务的闭环判据（上游 <c>compaction-basic/src/region.ts</c> 的 <c>compactSurfaceRegion</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这一组验的是"整条链真的闭合了"</b>——前面各片（计价、选区、预算、判定）都只是准备，
/// 这里才真的<b>调摘要、改写历史、把结果记进日志</b>。
/// </para>
/// <para>
/// <b>⚠️ 摘要器用假实现。</b> 上游把它做成缝正是因为"判据不该需要真的模型服务"。
/// </para>
/// </remarks>
public sealed class CompactSurfaceRegionTests
{
    /// <summary>
    /// 一条用户消息（内容按真实规模给足）。
    /// </summary>
    /// <remarks>
    /// ⚠️ **内容必须够长。** 尺寸守卫要求"摘要比被遮蔽内容更小"，而一个 1 字符的历史块
    /// 配上带框架的摘要必然触发它——那会让每一条判据都红在同一个地方，
    /// 而那个红与判据想验的事情无关。真实会话的历史块是成百上千字符。
    /// </remarks>
    private static UserMessageEvent Turn(string text)
    {
        var body = text + new string('x', 1_200);
        var message = new UserMessage(new MessageId("u-" + text), [new TextBlock(body)], UserMessageSource.Instance);
        return new UserMessageEvent(message) { SurfaceOp = SurfaceOp.Append };
    }

    private static Session SessionWith(params SessionEvent[] events)
    {
        var session = Session.Create(new SessionId("compact"));
        foreach (var @event in events) session.Append(@event);
        return session;
    }

    /// <summary>一个返回固定文本的假摘要器。</summary>
    private static Summarizer Fixed(string text) => (_, _, _) =>
        Task.FromResult(new SummaryResult([new TextBlock(text)], text.Length / 4));

    [Fact]
    public async Task CompactsAValidRangeAndRecordsBothBrackets()
    {
        var session = SessionWith(Turn("a"), Turn("b"), Turn("c"), Turn("d"));
        // ⚠️ 必须**物化**：`Surface.Nodes` 是实时视图，压缩之后它会变成新的长度与内容。
        //    直接用视图会让判据读到压缩后的表面（第一版就是这么错的）。
        var nodes = session.Surface.Nodes.ToArray();

        var result = await CompactSurfaceRegion.CompactAsync(
            session,
            nodes[0],
            nodes[1],
            Fixed("summary of a and b"),
            maxTokens: 100);

        // ⚠️ 两条括号都必须进日志。
        var types = session.OwnEvents().Select(e => e.Type).ToList();
        Assert.Contains(CompactionEventTypes.Start, types);
        Assert.Contains(CompactionEventTypes.End, types);
        Assert.True(result.SummarySeq > 0);
    }

    [Fact]
    public async Task TheStartBracketIsWrittenBeforeTheSummaryRuns()
    {
        // ⚠️ 本组最要紧的一格：**先落 start，再干活**。
        //    若先摘要再落 start，一次崩溃会留下"历史被改了一半而日志里没有任何记录"的局面。
        var session = SessionWith(Turn("a"), Turn("b"), Turn("c"));
        // ⚠️ 必须**物化**：`Surface.Nodes` 是实时视图，压缩之后它会变成新的长度与内容。
        //    直接用视图会让判据读到压缩后的表面（第一版就是这么错的）。
        var nodes = session.Surface.Nodes.ToArray();
        var startBeforeSummary = false;

        var probe = new Summarizer((_, s, _) =>
        {
            startBeforeSummary = s.OwnEvents().Any(e => e.Type == CompactionEventTypes.Start);
            return Task.FromResult(new SummaryResult([new TextBlock("s")], 1));
        });

        await CompactSurfaceRegion.CompactAsync(session, nodes[0], nodes[1], probe, maxTokens: 100);

        Assert.True(startBeforeSummary, "compaction/start must be on the log before the summarizer is called");
    }

    [Fact]
    public async Task TheSummaryReplacesTheShadowedRange()
    {
        var session = SessionWith(Turn("a"), Turn("b"), Turn("c"), Turn("d"));
        // ⚠️ 必须**物化**：`Surface.Nodes` 是实时视图，压缩之后它会变成新的长度与内容。
        //    直接用视图会让判据读到压缩后的表面（第一版就是这么错的）。
        var nodes = session.Surface.Nodes.ToArray();
        var before = session.Surface.Nodes.Count;

        await CompactSurfaceRegion.CompactAsync(
            session, nodes[0], nodes[1], Fixed("collapsed"), maxTokens: 100);

        // 两个节点被一条 checkpoint 取代 ⇒ 表面少一格。
        Assert.Equal(before - 1, session.Surface.Nodes.Count);
    }

    [Fact]
    public async Task AFailingSummarizerStillWritesTheClosingBracket()
    {
        // ⚠️ 只写 start 不写 end 会让日志永远停在"进行中"——
        //    恢复时无法区分"崩在途中"与"跑完了但失败"，而两者处理不同。
        var session = SessionWith(Turn("a"), Turn("b"), Turn("c"));
        // ⚠️ 必须**物化**：`Surface.Nodes` 是实时视图，压缩之后它会变成新的长度与内容。
        //    直接用视图会让判据读到压缩后的表面（第一版就是这么错的）。
        var nodes = session.Surface.Nodes.ToArray();

        var failing = new Summarizer((_, _, _) =>
            Task.FromException<SummaryResult>(new InvalidOperationException("model unavailable")));

        await Assert.ThrowsAsync<CompactionTransactionException>(
            () => CompactSurfaceRegion.CompactAsync(session, nodes[0], nodes[1], failing, maxTokens: 100));

        var end = session.OwnEvents()
            .Select(e => { var ok = CompactionEventReader.TryReadEnd(e, out var parsed); return (ok, parsed); })
            .Single(x => x.ok).parsed;
        Assert.False(end.Succeeded);
        Assert.Contains("model unavailable", end.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheFailureRecordCarriesTheStage()
    {
        // ⚠️ "失败在哪一步"决定能不能重试：摘要阶段失败通常可直接重试，
        //    提交阶段失败意味着历史可能已部分改动。
        var session = SessionWith(Turn("a"), Turn("b"), Turn("c"));
        // ⚠️ 必须**物化**：`Surface.Nodes` 是实时视图，压缩之后它会变成新的长度与内容。
        //    直接用视图会让判据读到压缩后的表面（第一版就是这么错的）。
        var nodes = session.Surface.Nodes.ToArray();

        var failing = new Summarizer((_, _, _) =>
            Task.FromException<SummaryResult>(new InvalidOperationException("boom")));

        var error = await Assert.ThrowsAsync<CompactionTransactionException>(
            () => CompactSurfaceRegion.CompactAsync(session, nodes[0], nodes[1], failing, maxTokens: 100));

        Assert.Equal("summary", error.Stage);
    }

    [Fact]
    public async Task RejectsARangeWhoseStartIsAfterItsEnd()
    {
        var session = SessionWith(Turn("a"), Turn("b"), Turn("c"));
        // ⚠️ 必须**物化**：`Surface.Nodes` 是实时视图，压缩之后它会变成新的长度与内容。
        //    直接用视图会让判据读到压缩后的表面（第一版就是这么错的）。
        var nodes = session.Surface.Nodes.ToArray();

        var error = await Assert.ThrowsAsync<CompactionTransactionException>(
            () => CompactSurfaceRegion.CompactAsync(session, nodes[2], nodes[0], Fixed("s"), maxTokens: 100));

        Assert.Equal("validate", error.Stage);
        // 校验失败不该留下任何日志痕迹。
        Assert.DoesNotContain(session.OwnEvents(), e => e.Type == CompactionEventTypes.Start);
    }

    [Fact]
    public async Task RejectsASeqThatIsNotOnTheSurface()
    {
        var session = SessionWith(Turn("a"), Turn("b"));
        // ⚠️ 必须**物化**：`Surface.Nodes` 是实时视图，压缩之后它会变成新的长度与内容。
        //    直接用视图会让判据读到压缩后的表面（第一版就是这么错的）。
        var nodes = session.Surface.Nodes.ToArray();

        await Assert.ThrowsAsync<CompactionTransactionException>(
            () => CompactSurfaceRegion.CompactAsync(
                session, new SessionSeq(9999), nodes[0], Fixed("s"), maxTokens: 100));
    }

    [Fact]
    public async Task RejectsASummaryThatIsNotSmallerThanTheShadowedContent()
    {
        // ⚠️ 一条"摘要比原文还长"的压缩会让下一次请求更大——**负优化**，
        //    而它看起来是成功的（历史确实被替换了）。
        var session = SessionWith(Turn("tiny"), Turn("b"), Turn("c"));
        // ⚠️ 必须**物化**：`Surface.Nodes` 是实时视图，压缩之后它会变成新的长度与内容。
        //    直接用视图会让判据读到压缩后的表面（第一版就是这么错的）。
        var nodes = session.Surface.Nodes.ToArray();

        // 摘要远比被遮蔽的内容长。
        var verbose = Fixed(new string('x', 4000));

        var error = await Assert.ThrowsAsync<CompactionTransactionException>(
            () => CompactSurfaceRegion.CompactAsync(session, nodes[0], nodes[1], verbose, maxTokens: 100));

        Assert.Equal("summary", error.Stage);
        // ⚠️ 具体原因在内层：外层是"事务失败"的统一措辞，内层才是尺寸守卫的原话。
        //    只断言外层消息会让这条判据永远通过（而它本该钉"为什么失败"）。
        Assert.Contains("not smaller", error.InnerException!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARetryableFailureIsRecoveredAndRetried()
    {
        // ⚠️ 恢复钩子返回 true 表示"已修过，可以再试一次"（典型场景是图片卸载）。
        var session = SessionWith(Turn("a"), Turn("b"), Turn("c"));
        // ⚠️ 必须**物化**：`Surface.Nodes` 是实时视图，压缩之后它会变成新的长度与内容。
        //    直接用视图会让判据读到压缩后的表面（第一版就是这么错的）。
        var nodes = session.Surface.Nodes.ToArray();
        var attempts = 0;

        var flaky = new Summarizer((_, _, _) =>
        {
            attempts++;
            if (attempts == 1)
            {
                return Task.FromException<SummaryResult>(new InvalidOperationException("image offload required"));
            }

            return Task.FromResult(new SummaryResult([new TextBlock("ok")], 1));
        });

        var result = await CompactSurfaceRegion.CompactAsync(
            session, nodes[0], nodes[1], flaky, maxTokens: 100,
            recover: (_, _, _) => true);

        Assert.Equal(2, attempts);
        Assert.True(result.SummarySeq > 0);
        // 最终成功 ⇒ end 不带错误。
        var closing = session.OwnEvents()
            .Select(e => { var ok = CompactionEventReader.TryReadEnd(e, out var parsed); return (ok, parsed); })
            .Single(x => x.ok).parsed;
        Assert.True(closing.Succeeded);
    }

    [Fact]
    public async Task AnUnrecoverableFailureIsNotRetried()
    {
        var session = SessionWith(Turn("a"), Turn("b"), Turn("c"));
        // ⚠️ 必须**物化**：`Surface.Nodes` 是实时视图，压缩之后它会变成新的长度与内容。
        //    直接用视图会让判据读到压缩后的表面（第一版就是这么错的）。
        var nodes = session.Surface.Nodes.ToArray();
        var attempts = 0;

        var failing = new Summarizer((_, _, _) =>
        {
            attempts++;
            return Task.FromException<SummaryResult>(new InvalidOperationException("hard failure"));
        });

        await Assert.ThrowsAsync<CompactionTransactionException>(
            () => CompactSurfaceRegion.CompactAsync(
                session, nodes[0], nodes[1], failing, maxTokens: 100, recover: (_, _, _) => false));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task CancellationIsNotRetried()
    {
        // ⚠️ 用户按了取消就别再重试——重试等于无视他的意图。
        var session = SessionWith(Turn("a"), Turn("b"), Turn("c"));
        // ⚠️ 必须**物化**：`Surface.Nodes` 是实时视图，压缩之后它会变成新的长度与内容。
        //    直接用视图会让判据读到压缩后的表面（第一版就是这么错的）。
        var nodes = session.Surface.Nodes.ToArray();
        using var cancellation = new CancellationTokenSource();
        var attempts = 0;

        var cancelling = new Summarizer((_, _, token) =>
        {
            attempts++;
            cancellation.Cancel();
            return Task.FromException<SummaryResult>(new OperationCanceledException(token));
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CompactSurfaceRegion.CompactAsync(
                session, nodes[0], nodes[1], cancelling, maxTokens: 100,
                recover: (_, _, _) => true,
                cancellation: cancellation.Token));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task TheSummarizerReceivesBothTheShadowedAndTheRetainedContent()
    {
        // ⚠️ 只给被遮蔽的历史，模型会写出一段"从别处开始"的摘要，与保留的尾巴接不上。
        var session = SessionWith(Turn("shadow1"), Turn("shadow2"), Turn("retained"));
        // ⚠️ 必须**物化**：`Surface.Nodes` 是实时视图，压缩之后它会变成新的长度与内容。
        //    直接用视图会让判据读到压缩后的表面（第一版就是这么错的）。
        var nodes = session.Surface.Nodes.ToArray();
        SummarizationInput? seen = null;

        var capture = new Summarizer((input, _, _) =>
        {
            seen = input;
            return Task.FromResult(new SummaryResult([new TextBlock("s")], 1));
        });

        await CompactSurfaceRegion.CompactAsync(session, nodes[0], nodes[1], capture, maxTokens: 64);

        Assert.NotNull(seen);
        Assert.Equal(2, seen!.ShadowedSeqs.Count);
        // 保留的尾巴要被传进去（否则接不上）。
        Assert.Contains(seen.Retained, block => block is TextBlock text && text.Text.StartsWith("retained", StringComparison.Ordinal));
        Assert.Equal(64, seen.MaxTokens);
    }

    [Fact]
    public async Task TheResultReportsWhatItShadowed()
    {
        var session = SessionWith(Turn("a"), Turn("b"), Turn("c"));
        // ⚠️ 必须**物化**：`Surface.Nodes` 是实时视图，压缩之后它会变成新的长度与内容。
        //    直接用视图会让判据读到压缩后的表面（第一版就是这么错的）。
        var nodes = session.Surface.Nodes.ToArray();

        var result = await CompactSurfaceRegion.CompactAsync(
            session, nodes[0], nodes[1], Fixed("s"), maxTokens: 100);

        Assert.Equal(2, result.ShadowedCount);
        Assert.Equal(nodes[0], result.ShadowedRangeStart);
        Assert.Equal(nodes[1], result.ShadowedRangeEnd);
        Assert.True(result.ShadowedTokenCount > 0);
    }

    [Fact]
    public async Task RejectsACompactionWhoseSurfaceChangedDuringSummarization()
    {
        // ⚠️ 摘要是一次模型调用，可能几秒到几十秒。那段时间里会话可能被别的路径改动。
        //    **用旧的索引去遮蔽新的表面会切错位置**——而错位之后没有任何症状：
        //    压缩成功，只是扔掉了不该扔的那段。
        var session = SessionWith(Turn("a"), Turn("b"), Turn("c"));
        var nodes = session.Surface.Nodes.ToArray();

        // ⚠️ **只是"追加"不会破坏这次压缩**：前段的序号与位置都没动，[start..end] 仍然是
        //    同一段。真正危险的是**前段被替换**——那会让索引指向别的内容。
        //
        //    第一版判据用"追加一条消息"，它其实**应该**通过，而我当时把它当成了错误。
        //    这是判据的假设错，不是实现的缺陷。
        var replacing = new Summarizer((_, s, _) =>
        {
            s.Append(new UserMessageEvent(
                new UserMessage(
                    new MessageId("intruder"),
                    [new TextBlock("intruder " + new string('y', 1_200))],
                    UserMessageSource.Instance))
            {
                // 把 [nodes0..nodes0] 换成一条新消息 ⇒ 后面的索引全部错位。
                SurfaceOp = SurfaceOp.Replace(nodes[0], nodes[0]),
                SourceEventSeqs = [nodes[0]],
            });
            return Task.FromResult(new SummaryResult([new TextBlock("s")], 1));
        });

        var error = await Assert.ThrowsAsync<CompactionTransactionException>(
            () => CompactSurfaceRegion.CompactAsync(session, nodes[0], nodes[1], replacing, maxTokens: 100));

        Assert.Equal("summary", error.Stage);
        // ⚠️ 具体原因在内层：外层是统一措辞。
        Assert.Contains("changed", error.InnerException!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsNullArguments()
    {
        var session = SessionWith(Turn("a"));
        // ⚠️ 必须**物化**：`Surface.Nodes` 是实时视图，压缩之后它会变成新的长度与内容。
        //    直接用视图会让判据读到压缩后的表面（第一版就是这么错的）。
        var nodes = session.Surface.Nodes.ToArray();

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => CompactSurfaceRegion.CompactAsync(null!, nodes[0], nodes[0], Fixed("s"), 100));
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => CompactSurfaceRegion.CompactAsync(session, nodes[0], nodes[0], null!, 100));
    }
}
