namespace Dsh.Compaction;

using Dsh.Commands;
using Dsh.Ai;
using Dsh.Session;
using Dsh.TokenMeter;
using Dsh.Tools;

/// <summary>
/// 一次压缩事务的执行（上游 <c>compaction-basic/src/region.ts</c> 的 <c>compactSurfaceRegion</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是整条压缩链的闭环——前面所有片都在为它做准备。</b>
/// 计价（§584）算出用量、选区（§577）挑出区间、预算（§580）给出上限、判定（§587）决定该不该压，
/// **而"调用模型生成摘要、改写会话历史、把结果记进日志"一直没人做**。
/// 没有这一步，那些判定永远是空转。
/// </para>
/// <para>
/// <b>⚠️ 它是一次**事务**，不是一个动作。</b> 顺序固定：
/// </para>
/// <list type="number">
/// <item><b>校验区间</b>——起点终点都在表面上、顺序正确、两端都配平；</item>
/// <item><b>写 <c>compaction/start</c></b>——先落盘，再干活；</item>
/// <item><b>摘要</b>——调模型；失败可恢复就修完重试；</item>
/// <item><b>校验稳定性</b>——摘要期间表面可能被别的东西改过；</item>
/// <item><b>提交</b>——遮蔽旧节点、插入 checkpoint 消息；</item>
/// <item><b>写 <c>compaction/end</c></b>——成功或失败都要写。</item>
/// </list>
/// <para>
/// <b>⚠️ 第 2 步必须在第 3 步之前。</b> 若先摘要再落 start，一次崩溃会留下
/// "历史被改了一半而日志里没有任何记录"的局面——那比压缩失败严重得多。
/// </para>
/// </remarks>
public static class CompactSurfaceRegion
{
    /// <summary>
    /// 压缩表面上的一段闭区间（含两端的节点序号）。
    /// </summary>
    /// <param name="session">要压缩的会话。</param>
    /// <param name="start">首个节点序号（含）。</param>
    /// <param name="end">末个节点序号（含）。</param>
    /// <param name="summarize">摘要器。</param>
    /// <param name="maxTokens">摘要的 token 上限。</param>
    /// <param name="recover">摘要失败时的恢复钩子；<see langword="null"/> 表示不重试。</param>
    /// <param name="turn">所属回合；人工压缩为 <see langword="null"/>。</param>
    /// <param name="sourceCommandId">发起它的命令身份。</param>
    /// <param name="cancellation">取消信号。</param>
    /// <returns>成功时的压缩结果。</returns>
    /// <exception cref="ArgumentNullException">当参数为 <see langword="null"/>。</exception>
    /// <exception cref="CompactionTransactionException">当区间非法、稳定性被破坏、或摘要没有变小。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 本方法**不做**"该不该压"的判断。</b> 那是 <see cref="CompactionGate.ShouldCompact"/>
    /// 的职责（§587）。这里假定调用方已经决定要压——**两层判断放在一起会让诊断打架**，
    /// 而"为什么没压"必须只有一个答案。
    /// </para>
    /// <para>
    /// <b>⚠️ 失败时异常照抛，但 end 事件一定写。</b> 调用方看到异常说明这次压缩没成；
    /// 日志里那条带 error 的 end 是给**恢复逻辑**看的——它靠这个区分
    /// "崩在压缩途中"（只有 start）与"压缩跑完了但失败"（有带 error 的 end）。
    /// </para>
    /// </remarks>
    public static async Task<CompactionResult> CompactAsync(
        Session session,
        SessionSeq start,
        SessionSeq end,
        Summarizer summarize,
        int maxTokens,
        SummaryRecovery? recover = null,
        long? turn = null,
        string? sourceCommandId = null,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(summarize);

        // ① 校验区间——在任何写入之前。非法区间不该留下任何痕迹。
        var selection = ValidateSurfaceRegion(session, start, end);

        // ⚠️ 用随机 GUID 铸一个不透明身份（上游 randomUUID）。构造不校验格式——
        //    id 的不透明性正是它的价值，让"铸 id"变成可能失败的操作没有好处。
        var compactionId = new CompactionId(Guid.NewGuid().ToString());
        var startEvent = session.Append(new CompactionStart(compactionId, turn, sourceCommandId).ToSessionEvent());

        var stage = "summary";
        var closing = false;
        try
        {
            var prepared = Prepare(session, selection, maxTokens);

            // ② 摘要（含恢复重试）。
            var summarized = await SummarizeAsync(
                session, prepared, summarize, recover, cancellation).ConfigureAwait(false);

            cancellation.ThrowIfCancellationRequested();

            // ③ 稳定性校验——摘要期间表面可能被别的东西改过。
            AssertSurfaceUnchanged(session, selection);

            // ④ 提交。
            stage = "commit";
            var checkpoint = BuildCheckpoint(summarized, compactionId, sourceCommandId);
            var pending = Commit(session, selection, checkpoint);

            // ⚠️ `closing` 在**替换真正落盘之后**才置位。
            //    提前置位会让"替换本身失败"看起来像"替换已发生过"——
            //    而那时 catch 里就不会再写 end，日志永远停在"进行中"。
            closing = true;
            var endEvent = session.Append(new CompactionEnd(compactionId, turn, sourceCommandId).ToSessionEvent());

            return new CompactionResult(
                compactionId,
                selection.Start,
                selection.End,
                selection.ShadowedSeqs.Count,
                EstimateShadowed(summarized.Input.Shadowed),
                // ⚠️ 用**回填过 Seq** 的那一份（`pending`），不是提交前的 `checkpoint`。
                pending.Seq!.Value,
                endEvent.Seq!.Value);
        }
        catch (OperationCanceledException)
        {
            // ⚠️ **取消原样透传，不包装。** 调用方靠 `catch (OperationCanceledException)`
            //    区分"用户取消"与"压缩失败"；把它折成事务异常会让取消看起来像一次故障，
            //    而两者的处理完全不同（前者什么都不做，后者要检查历史）。
            //
            // ⚠️ 但 end 仍然要写——日志不能停在"进行中"。
            if (!closing)
            {
                try
                {
                    session.Append(new CompactionEnd(compactionId, turn, sourceCommandId, "cancelled")
                        .ToSessionEvent());
                }
                catch (Exception)
                {
                    // 收尾失败不该盖掉取消——取消是更重要的信号。
                }
            }

            throw;
        }
        catch (Exception error)
        {
            var failureStage = closing ? "commit" : stage;

            // ⚠️ end 一定要写，哪怕 commit 已经失败。否则日志永远停在"进行中"。
            if (!closing)
            {
                try
                {
                    session.Append(new CompactionEnd(
                        compactionId, turn, sourceCommandId, Describe(error)).ToSessionEvent());
                }
                catch (Exception closeError)
                {
                    throw new CompactionTransactionException(
                        "compaction failed and its closing record could not be written",
                        "commit",
                        new AggregateException(error, closeError));
                }
            }

            throw new CompactionTransactionException("compaction failed", failureStage, error);
        }
    }

    /// <summary>
    /// 校验一段区间在表面上合法（上游 <c>validateSurfaceRegion</c>）。
    /// </summary>
    /// <param name="session">会话。</param>
    /// <param name="start">起点序号。</param>
    /// <param name="end">终点序号。</param>
    /// <returns>校验通过的选区。</returns>
    /// <exception cref="CompactionTransactionException">当区间非法。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 三条检查，每条都防一种"会静默改坏历史"的错：</b>
    /// </para>
    /// <list type="number">
    /// <item><b>两端都在表面上</b>——不在的序号无法遮蔽，而跳过它会让遮蔽范围错位；</item>
    /// <item><b>起点不在终点之后</b>——反了会让切片变成空，压缩"成功"但什么也没压；</item>
    /// <item><b>两端都配平工具配对</b>——切在调用与结果之间，模型会看到一次没有结果的调用。</item>
    /// </list>
    /// <para>
    /// <b>⚠️ 第 3 条最隐蔽。</b> 一个被切成两半的配对不会报错：模型只是"看到一个没有答案的提问"，
    /// 于是它可能自己编一个答案继续——**而那段编造的内容会进历史**。
    /// </para>
    /// </remarks>
    public static SurfaceSelection ValidateSurfaceRegion(Session session, SessionSeq start, SessionSeq end)
    {
        ArgumentNullException.ThrowIfNull(session);

        var nodes = session.Surface.Nodes;
        var startIndex = IndexOf(nodes, start);
        var endIndex = IndexOf(nodes, end);

        if (startIndex < 0)
        {
            throw new CompactionTransactionException(
                $"start seq {start} not found in surface", "validate");
        }

        if (endIndex < 0)
        {
            throw new CompactionTransactionException(
                $"end seq {end} not found in surface", "validate");
        }

        if (startIndex > endIndex)
        {
            throw new CompactionTransactionException(
                $"start seq {start} (position {startIndex}) is after end seq {end} (position {endIndex}) on the surface",
                "validate");
        }

        if (!ToolPairing.BalancedBefore(session, nodes[startIndex]))
        {
            throw new CompactionTransactionException(
                $"start seq {start} is not a balanced boundary (would split a step's tool-call/result pair)",
                "validate");
        }

        if (!ToolPairing.BalancedAfter(session, nodes[endIndex]))
        {
            throw new CompactionTransactionException(
                $"end seq {end} is not a balanced boundary (would split a step, or the step is still open)",
                "validate");
        }

        var shadowed = new List<SessionSeq>(endIndex - startIndex + 1);
        for (var index = startIndex; index <= endIndex; index++)
        {
            shadowed.Add(nodes[index]);
        }

        return new SurfaceSelection(start, end, startIndex, endIndex, shadowed);
    }

    /// <summary>准备摘要输入（被遮蔽的块与保留的块）。</summary>
    /// <param name="session">会话。</param>
    /// <param name="selection">选区。</param>
    /// <param name="maxTokens">摘要上限。</param>
    /// <returns>准备好的摘要请求。</returns>
    private static PreparedCompaction Prepare(Session session, SurfaceSelection selection, int maxTokens)
    {
        var shadowedBlocks = new List<ContentBlock>();
        foreach (var seq in selection.ShadowedSeqs)
        {
            var message = session.DeriveEventMessage(session.EventAt(seq)!);
            if (message is not null) shadowedBlocks.AddRange(message.Content);
        }

        // ⚠️ 保留的尾巴要给模型当"当前在做什么"的锚。只给被遮蔽的历史，
        //    模型会写出一段"从别处开始"的摘要，与尾巴接不上。
        var retainedBlocks = new List<ContentBlock>();
        var nodes = session.Surface.Nodes;
        for (var index = selection.EndIndex + 1; index < nodes.Count; index++)
        {
            var message = session.DeriveEventMessage(session.EventAt(nodes[index])!);
            if (message is not null) retainedBlocks.AddRange(message.Content);
        }

        return new PreparedCompaction(
            new SummarizationInput(shadowedBlocks, retainedBlocks, selection.ShadowedSeqs, maxTokens),
            selection);
    }

    /// <summary>调摘要器，失败时可恢复就重试。</summary>
    /// <param name="session">会话。</param>
    /// <param name="prepared">准备好的请求。</param>
    /// <param name="summarize">摘要器。</param>
    /// <param name="recover">恢复钩子。</param>
    /// <param name="cancellation">取消信号。</param>
    /// <returns>带框架计价的摘要。</returns>
    /// <exception cref="CompactionTransactionException">当摘要没有比被遮蔽的内容更小。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 取消时不重试。</b> 上游：<c>if (signal?.aborted === true) throw error</c>——
    /// 用户按了取消，重试等于无视他的意图。
    /// </para>
    /// <para>
    /// <b>⚠️ 摘要必须比被遮蔽的内容更小，否则压缩毫无意义。</b> 上游注释：
    /// *"comparing it against the span's route price asks the real question —
    /// does the replacement lower the next request's pressure."*
    /// 一条"摘要比原文还长"的压缩会让下一次请求更大——那是负优化，
    /// 而它看起来是成功的（历史确实被替换了）。
    /// </para>
    /// </remarks>
    private static async Task<SummarizedCompaction> SummarizeAsync(
        Session session,
        PreparedCompaction prepared,
        Summarizer summarize,
        SummaryRecovery? recover,
        CancellationToken cancellation)
    {
        SummaryResult? result = null;
        var input = prepared.Input;

        for (var attempt = 0; ; attempt++)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                result = await summarize(input, session, cancellation).ConfigureAwait(false);
                break;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                // ⚠️ 取消优先：用户按了取消就别再重试。
                if (cancellation.IsCancellationRequested) throw;

                if (recover is null || !recover(error, session, prepared.Selection.ShadowedSeqs))
                {
                    throw;
                }

                // 恢复钩子改过历史 ⇒ 重新准备输入再试。
                var refreshed = Prepare(session, prepared.Selection, input.MaxTokens);
                input = refreshed.Input;
            }
        }

        var framed = SummaryFraming.FrameSummary(result.Summary);

        // ⚠️ 摘要必须比被遮蔽的内容更小，否则压缩毫无意义。
        //    上游注释：comparing it against the span's route price asks the real question —
        //    does the replacement lower the next request's pressure.
        //    一条"摘要比原文还长"的压缩会让下一次请求更大——**那是负优化**，
        //    而它看起来是成功的（历史确实被替换了）。
        var framedTokens = (long)TokenEstimator.EstimateContent(framed);
        var shadowedTokens = EstimateShadowed(input.Shadowed);
        if (framedTokens >= shadowedTokens)
        {
            throw new CompactionTransactionException(
                $"summary is not smaller than the shadowed content "
                + $"({framedTokens} estimated framed tokens >= {shadowedTokens})",
                "summary");
        }

        return new SummarizedCompaction(prepared.Selection, input, result, framed)
        {
            FramedTokenCount = framedTokens,
        };
    }

    /// <summary>
    /// 构造 checkpoint 消息（一条用户角色的系统语态消息，带压缩来源）。
    /// </summary>
    /// <param name="summarized">摘要结果。</param>
    /// <param name="compactionId">事务身份。</param>
    /// <param name="sourceCommandId">命令身份。</param>
    /// <returns>待追加的 checkpoint 事件。</returns>
    private static UserMessageEvent BuildCheckpoint(
        SummarizedCompaction summarized,
        CompactionId compactionId,
        string? sourceCommandId) =>
        new(
            new UserMessage(
                new MessageId("compaction-checkpoint-" + compactionId.Value),
                summarized.Framed,
                new CompactCheckpointMessageSource(
                    compactionId,
                    sourceCommandId is null ? null : new CommandId(sourceCommandId))))
        {
            SurfaceOp = SurfaceOp.Append,
            // ⚠️ **必须列出全部被遮蔽的节点**（由 Commit 在替换时补上）。
            //    本仓的位置替换要求"被遮掉的每一个序号都在这里声明"——
            //    否则回放时对不上（它会报 `sourceEventSeqs must include every shadowed
            //    surface node`）。上游靠同样的声明维持"折叠是 log-true 的"。
            SourceEventSeqs = [.. summarized.Selection.ShadowedSeqs],
        };

    /// <summary>提交：遮蔽旧节点并插入 checkpoint。</summary>
    /// <param name="session">会话。</param>
    /// <param name="selection">选区。</param>
    /// <param name="checkpoint">checkpoint 事件。</param>
    /// <returns>已落盘的 checkpoint 事件。</returns>
    private static UserMessageEvent Commit(
        Session session,
        SurfaceSelection selection,
        UserMessageEvent checkpoint)
    {
        // ⚠️ 用 Replace 把 [start..end] 这段整体换成一条消息。
        //    分成"先删后加"两步会让中间状态里历史缺失一段，而那时崩溃
        //    会留下一个"少了中间一段、也没补摘要"的会话。
        var replacement = checkpoint with
        {
            SurfaceOp = SurfaceOp.Replace(selection.Start, selection.End),
        };

        return session.Append(replacement);
    }

    /// <summary>断言摘要期间表面没有被改动。</summary>
    /// <param name="session">会话。</param>
    /// <param name="selection">选区。</param>
    /// <exception cref="CompactionTransactionException">当表面已变。</exception>
    /// <remarks>
    /// <b>⚠️ 摘要是一次模型调用，可能几秒到几十秒。</b> 那段时间里会话可能被别的路径改动
    /// （另一轮对话、工具结果落地、图片卸载）。<b>用旧的索引去遮蔽新的表面会切错位置</b>——
    /// 而错位之后没有任何症状：压缩成功，只是扔掉了不该扔的那段。
    /// </remarks>
    private static void AssertSurfaceUnchanged(Session session, SurfaceSelection selection)
    {
        var nodes = session.Surface.Nodes;
        if (nodes.Count <= selection.EndIndex)
        {
            throw new CompactionTransactionException(
                "surface shrank while the summary was being produced", "summary");
        }

        if (!nodes[selection.StartIndex].Equals(selection.Start)
            || !nodes[selection.EndIndex].Equals(selection.End))
        {
            throw new CompactionTransactionException(
                "surface changed while the summary was being produced", "summary");
        }
    }

    /// <summary>估算一组被遮蔽内容块的 token 数。</summary>
    /// <param name="blocks">内容块。</param>
    /// <returns>估算值。</returns>
    /// <remarks>
    /// <b>⚠️ 用与 checkpoint 同一套估算器（§584 的固定启发式）。</b> 两边用不同的尺子量，
    /// 那个"摘要更小"的比较就没有意义——而它看起来还是会通过（只是结论随机）。
    /// </remarks>
    private static long EstimateShadowed(IReadOnlyList<ContentBlock> blocks) =>
        blocks.Count == 0 ? 0 : TokenEstimator.EstimateContent(blocks);

    /// <summary>把异常压成一小段可持久化的文本。</summary>
    /// <param name="error">异常。</param>
    /// <returns>文本。</returns>
    /// <remarks>
    /// <b>⚠️ 只取消息，不取堆栈。</b> 完整堆栈留在进程日志；把它塞进会话日志会让一次失败
    /// 膨胀几十 KB，而那段内容对恢复决策没有帮助。保留内层异常的消息链就够定位问题了。
    /// </remarks>
    private static string Describe(Exception error)
    {
        var parts = new List<string>(3);
        for (var current = error; current is not null; current = current.InnerException)
        {
            if (current.Message.Length > 0) parts.Add(current.Message);
            if (parts.Count >= 3) break;
        }

        return string.Join(" -> ", parts);
    }

    /// <summary>在一个序号列表里找位置。</summary>
    /// <param name="nodes">列表。</param>
    /// <param name="seq">要找到序号。</param>
    /// <returns>位置；找不到时为 -1。</returns>
    private static int IndexOf(IReadOnlyList<SessionSeq> nodes, SessionSeq seq)
    {
        for (var index = 0; index < nodes.Count; index++)
        {
            if (nodes[index].Equals(seq)) return index;
        }

        return -1;
    }
}

/// <summary>一段校验通过的选区。</summary>
/// <param name="Start">起点序号（含）。</param>
/// <param name="End">终点序号（含）。</param>
/// <param name="StartIndex">起点在表面上的位置。</param>
/// <param name="EndIndex">终点在表面上的位置。</param>
/// <param name="ShadowedSeqs">将被遮蔽的全部序号。</param>
public sealed record SurfaceSelection(
    SessionSeq Start,
    SessionSeq End,
    int StartIndex,
    int EndIndex,
    IReadOnlyList<SessionSeq> ShadowedSeqs);

/// <summary>准备好的摘要请求。</summary>
/// <param name="Input">摘要输入。</param>
/// <param name="Selection">选区。</param>
internal sealed record PreparedCompaction(SummarizationInput Input, SurfaceSelection Selection);

/// <summary>带框架计价的摘要结果。</summary>
/// <param name="Selection">选区。</param>
/// <param name="Input">当时的输入。</param>
/// <param name="Result">摘要器返回的结果。</param>
/// <param name="Framed">加了框架之后的块。</param>
internal sealed record SummarizedCompaction(
    SurfaceSelection Selection,
    SummarizationInput Input,
    SummaryResult Result,
    IReadOnlyList<ContentBlock> Framed)
{
    /// <summary>框架后摘要的估算 token 数。</summary>
    /// <remarks>
    /// <b>⚠️ 这里比的是"摘要本身的价"，不是"整条消息的价"。</b>
    /// 因为 checkpoint 是纯文本，它的固定启发式价就是它的路由价——
    /// 用同一个尺子量两段文本，问的是"替换之后下一次请求会不会更轻"。
    /// </remarks>
    public long FramedTokenCount { get; init; }
}

/// <summary>一次压缩事务的结果（上游 <c>CompactionResult</c>）。</summary>
/// <param name="CompactionId">事务身份。</param>
/// <param name="ShadowedRangeStart">被遮蔽区间的起点。</param>
/// <param name="ShadowedRangeEnd">被遮蔽区间的终点。</param>
/// <param name="ShadowedCount">被遮蔽的节点数。</param>
/// <param name="ShadowedTokenCount">被遮蔽内容的估算 token 数。</param>
/// <param name="SummarySeq">checkpoint 消息的序号。</param>
/// <param name="EndSeq">end 事件的序号。</param>
public sealed record CompactionResult(
    CompactionId CompactionId,
    SessionSeq ShadowedRangeStart,
    SessionSeq ShadowedRangeEnd,
    int ShadowedCount,
    long ShadowedTokenCount,
    long SummarySeq,
    long EndSeq);

/// <summary>一次压缩事务失败。</summary>
/// <remarks>
/// <b>⚠️ 它带 <see cref="Stage"/>，因为"失败在哪一步"决定了能不能重试。</b>
/// 摘要阶段失败通常可以直接重试；提交阶段失败意味着历史可能已经部分改动，
/// **重试前必须先看会话状态**。
/// </remarks>
public sealed class CompactionTransactionException : Exception
{
    /// <summary>构造一条事务失败。</summary>
    /// <param name="message">说明。</param>
    /// <param name="stage">失败阶段（<c>validate</c>／<c>summary</c>／<c>commit</c>）。</param>
    /// <param name="inner">原始异常。</param>
    public CompactionTransactionException(string message, string stage, Exception? inner = null)
        : base(message, inner)
    {
        Stage = stage;
    }

    /// <summary>失败阶段。</summary>
    public string Stage { get; }
}
