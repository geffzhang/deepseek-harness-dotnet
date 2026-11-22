namespace Dsh.Tools;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 会话表面上的工具调用配平（上游 <c>compaction/src/tool-pairing.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 为什么按"内容"而不是按"步骤标记"判安全切点。</b> 压缩会**改变表面位置**
/// （替换、删除、重排），但不会改变"哪条 tool-call 还没拿到 result"这个事实。
/// 所以安全切点必须从当前表面顺序里折叠出来，不能靠原始序号或步号——
/// 一次表面重写之后，旧的步号与新位置之间没有稳定对应关系。
/// </para>
/// <para>
/// <b>⚠️ 平衡的定义只有一句：未完成的工具调用数为 0。</b>
/// <c>assistant/message</c> 里每个 <c>tool-call</c> 块记 +1，每条 <c>tool/result</c> 记 −1。
/// 切点两侧都不能有"调用发出了但结果还没回来"的悬挂对——
/// 否则压缩会把一次调用和它的结果分到两侧，模型看到半个回合。
/// </para>
/// <para>
/// <b>⚠️ 折叠必须先在副本上算完、再一次性提交。</b> 上游注释写明"Validate the unseen
/// tail before mutating the live cache, so a corrupt append cannot leave a partially
/// advanced state behind"。若边算边写缓存，一次失败的追加会留下**部分推进**的状态，
/// 之后每条判据都基于一个既不是旧值也不是新值的中间态。
/// </para>
/// <para>
/// <b>缓存按 <c>Session</c> 实例弱引用持有，并按 <c>ReplaceGeneration</c> 作废。</b>
/// 位置替换会改变表面顺序，代际一变整份重建；<b>但内容改写（<c>ContentGeneration</c>）
/// 不作废</b>——那不改顺序，配平结果与顺序一一对应，无需重算。
/// </para>
/// </remarks>
public static class ToolPairing
{
    /// <summary>每个会话实例的折叠缓存（弱引用：会话回收后自动消失）。</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Session, Balance> Caches = [];

    /// <summary>一个<strong>表面位置</strong>之前的切点是否工具配平。</summary>
    /// <param name="session">要检查其表面的会话。</param>
    /// <param name="seq">要检查其前导切点的事件序号。</param>
    /// <returns>没有任何未应答的工具调用跨越该切点时返回 <see langword="true"/>。</returns>
    /// <exception cref="InvalidOperationException">
    /// 序号不在当前表面里、表面序号在日志里找不到对应事件、或某条 <c>tool/result</c>
    /// 之前没有打开的调用（表面已损坏）。
    /// </exception>
    public static bool BalancedBefore(Session session, SessionSeq seq)
    {
        ArgumentNullException.ThrowIfNull(session);
        return CutBalance(BalanceOf(session), seq, offset: 0);
    }

    /// <summary>一个<strong>表面位置</strong>之后的切点是否工具配平。</summary>
    /// <param name="session">要检查其表面的会话。</param>
    /// <param name="seq">要检查其后继切点的事件序号。</param>
    /// <returns>没有任何未应答的工具调用跨越该切点时返回 <see langword="true"/>。</returns>
    /// <exception cref="InvalidOperationException">同 <see cref="BalancedBefore"/>。</exception>
    public static bool BalancedAfter(Session session, SessionSeq seq)
    {
        ArgumentNullException.ThrowIfNull(session);
        return CutBalance(BalanceOf(session), seq, offset: 1);
    }

    private static Balance BalanceOf(Session session)
    {
        var surface = session.Surface;
        var seqs = surface.Nodes;
        var generation = surface.ReplaceGeneration;

        if (!Caches.TryGetValue(session, out var cached)
            || cached.Generation != generation
            || cached.CutBalanced.Count - 1 > seqs.Count)
        {
            // 重建 = 从"空表面"那个状态重新折叠一遍：空表面只有一个前导切点，平凡配平。
            var rebuilt = Extend(
                session,
                new Balance(generation, [true], new Dictionary<SessionSeq, int>(), 0),
                seqs);
            Caches.AddOrUpdate(session, rebuilt);
            return rebuilt;
        }

        if (cached.CutBalanced.Count - 1 < seqs.Count)
        {
            var extended = Extend(session, cached, seqs);
            Caches.AddOrUpdate(session, extended);
            return extended;
        }

        return cached;
    }

    /// <summary>把尚未入缓存的表面序号折进状态。</summary>
    private static Balance Extend(Session session, Balance cache, IReadOnlyList<SessionSeq> seqs)
    {
        var processed = cache.CutBalanced.Count - 1;
        var pendingCuts = new List<bool>(seqs.Count - processed);
        var inProgress = cache.InProgressToolCalls;

        // ⚠️ 先在**局部变量**上算完；任何一处校验失败都直接抛，缓存保持原样。
        for (var index = processed; index < seqs.Count; index += 1)
        {
            var seq = seqs[index];
            var sessionEvent = session.EventAt(seq);
            if (sessionEvent is null || sessionEvent.Seq != seq)
            {
                throw new InvalidOperationException(
                    $"tool-pairing balance: surface seq {seq} has no matching session event (corrupt surface)");
            }

            inProgress += ToolPairingDelta.Of(sessionEvent);
            if (inProgress < 0)
            {
                throw new InvalidOperationException(
                    $"tool-pairing balance: tool/result at surface seq {seq} has no matching tool-call (corrupt surface)");
            }

            pendingCuts.Add(inProgress == 0);
        }

        var indexBySeq = new Dictionary<SessionSeq, int>(cache.IndexBySeq);
        for (var offset = 0; offset < pendingCuts.Count; offset += 1)
        {
            indexBySeq[seqs[processed + offset]] = processed + offset;
        }

        var cutBalanced = new List<bool>(cache.CutBalanced);
        cutBalanced.AddRange(pendingCuts);

        return new Balance(cache.Generation, cutBalanced, indexBySeq, inProgress);
    }

    private static bool CutBalance(Balance cache, SessionSeq seq, int offset)
    {
        if (!cache.IndexBySeq.TryGetValue(seq, out var index)
            || index + offset >= cache.CutBalanced.Count)
        {
            throw new InvalidOperationException(
                $"tool-pairing balance: surface seq {seq} not found");
        }

        return cache.CutBalanced[index + offset];
    }

    /// <summary>一个会话表面的增量配平状态。</summary>
    /// <param name="Generation">这份状态描述的表面重写代际。</param>
    /// <param name="CutBalanced">按当前顺序的每个切点是否配平（N 条序号 ⇒ N+1 个切点）。</param>
    /// <param name="IndexBySeq">每条事件序号在当前表面的位置。</param>
    /// <param name="InProgressToolCalls">处理到表面末尾时的未完成调用数。</param>
    private sealed record Balance(
        long Generation,
        IReadOnlyList<bool> CutBalanced,
        IReadOnlyDictionary<SessionSeq, int> IndexBySeq,
        int InProgressToolCalls);
}

/// <summary>计算单条会话事件对未完成工具调用数的贡献。</summary>
/// <remarks>
/// <b>⚠️ 只有两种事件有贡献，其余一律 0。</b>
/// <c>assistant/message</c> 里**每个** tool-call 块各记 +1（一条消息可以带多个并行调用）；
/// 每条 <c>tool/result</c> 记 −1。这个非对称正是"配平"的含义——
/// 把一条带 N 个调用的消息记成 +1 会让 N 个结果的后面 N−1 个变成负数，判据会误报损坏。
/// </remarks>
public static class ToolPairingDelta
{
    /// <summary>计算增量。</summary>
    /// <param name="sessionEvent">会话事件；<see langword="null"/> 记 0。</param>
    /// <returns>增量。</returns>
    /// <remarks>
    /// <b>本仓用强类型分派而不是上游的 <c>event.type</c> 字符串。</b> 上游是
    /// <c>switch (event.type)</c> 加 <c>event.data</c> 取值；本仓的事件是封闭的 record 族，
    /// 直接按类型匹配既省一次字符串比较，也让"新增事件类型"在编译期就落到 <c>_</c> 分支上，
    /// 而不是到运行时才发现某个 <c>type</c> 拼错了。
    /// </remarks>
    public static int Of(SessionEvent? sessionEvent) => sessionEvent switch
    {
        AssistantMessageEvent assistant => assistant.Message.Content.Count(static block => block is ToolCallBlock),
        ToolResultEvent => -1,
        _ => 0,
    };
}
