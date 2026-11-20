using System.Runtime.CompilerServices;
using Dsh.Ai;
using AssistantMessageEvent = Dsh.Session.AssistantMessageEvent;
using ToolResultEvent = Dsh.Session.ToolResultEvent;

namespace Dsh.Tools;

/// <summary>
/// 会话表面上的工具调用/结果配对平衡（上游 <c>compaction/src/tool-pairing.ts</c>）。
/// Compaction 会改变表面位置，所以安全切点必须由当前表面顺序里的工具调用/结果决定，
/// 而不是靠步骤标记。
/// </summary>
/// <remarks>
/// <b>⚠️ seam 在真实调用点自然存在，不是为测试开的。</b> 上游这个函数只问会话两件事：
/// <c>session.surface.nodes</c> 与 <c>session.eventAt(seq)</c>。本仓的
/// <see cref="global::Dsh.Session.ISessionSurface"/>（<see cref="global::Dsh.Session.ISessionSurface.Nodes"/>／
/// <see cref="ISessionSurface.ReplaceGeneration"/>）与 <see cref="Session.EventAt"/>
/// 早已存在且被表面折叠使用——与 §507 <c>IWindowsJobProcess</c> 同型：先列出上游的
/// 每一处用法，看抽象有没有多也没少，再开缝。
/// <para>
/// <b>⚠️ 先验证 unseen tail，再改 live cache。</b> 增量折叠时若尾巴里有一个损坏的
/// result（没有前置 call），必须在动缓存之前抛——否则缓存已推进到一半，下一次调用
/// 会带着半途状态继续，错误被掩盖。上面 8 条判据里「重试孤立 result 不留部分状态」
/// 就是钉这个的。
/// </para>
/// <para>
/// <b>⚠️ 一次替换 = 重建。</b> <see cref="global::Dsh.Session.ISessionSurface.ReplaceGeneration"/> 变了，
/// 或表面长度比缓存短（防御性回退），都从空表面重新折叠；只增长才增量折叠。
/// </para>
/// </remarks>
public static class ToolPairingBalance
{
    private sealed class BalanceCache
    {
        public required long Generation { get; set; }

        /// <summary>N 个表面节点有 N+1 个切点；第 i 项是序列 i 之前的切，末项是尾部之后的切。</summary>
        public required bool[] CutBalanced { get; set; }

        public required Dictionary<global::Dsh.Session.SessionSeq, int> IndexBySeq { get; set; }

        public required int InProgressToolCalls { get; set; }
    }

    private static readonly ConditionalWeakTable<global::Dsh.Session.Session, BalanceCache> CacheBySession = new();

    /// <summary>一个表面事件对「进行中的工具调用数」的增量。</summary>
    private static int EventDelta(global::Dsh.Session.SessionEvent evt) => evt switch
    {
        AssistantMessageEvent message => message.Message.Content.OfType<ToolCallBlock>().Count(),
        ToolResultEvent => -1,
        _ => 0,
    };

    /// <summary>当前表面序列 <paramref name="seq"/> **之前**的切是否配对平衡。</summary>
    /// <param name="session">会话。</param>
    /// <param name="seq">当前表面上的事件序号。</param>
    /// <returns>切点之前没有未答复的工具调用时为 <see langword="true"/>。</returns>
    /// <exception cref="InvalidOperationException">
    /// seq 不在当前表面、表面序号无对应事件、或 result 没有前置 call。
    /// </exception>
    public static bool Before(global::Dsh.Session.Session session, global::Dsh.Session.SessionSeq seq) => CutBalance(Cache(session), seq, offset: 0);

    /// <summary>当前表面序列 <paramref name="seq"/> **之后**的切是否配对平衡。</summary>
    /// <param name="session">会话。</param>
    /// <param name="seq">当前表面上的事件序号。</param>
    /// <returns>切点之前没有未答复的工具调用时为 <see langword="true"/>。</returns>
    /// <exception cref="InvalidOperationException">同 <see cref="Before"/>。</exception>
    public static bool After(global::Dsh.Session.Session session, global::Dsh.Session.SessionSeq seq) => CutBalance(Cache(session), seq, offset: 1);

    private static BalanceCache Cache(global::Dsh.Session.Session session)
    {
        ArgumentNullException.ThrowIfNull(session);

        var surface = session.Surface;
        var seqs = surface.Nodes;
        var generation = surface.ReplaceGeneration;
        if (CacheBySession.TryGetValue(session, out var cached)
            && cached.Generation == generation
            && cached.CutBalanced.Length - 1 <= seqs.Count)
        {
            return cached.CutBalanced.Length - 1 == seqs.Count
                ? cached
                : Extend(session, cached, seqs);
        }

        // 重建与首次建都从「空表面唯一的前切（平凡平衡）」开始。
        var rebuilt = Extend(
            session,
            new BalanceCache
            {
                Generation = generation,
                CutBalanced = [true],
                IndexBySeq = new Dictionary<global::Dsh.Session.SessionSeq, int>(),
                InProgressToolCalls = 0,
            },
            seqs);
        CacheBySession.Remove(session);
        CacheBySession.Add(session, rebuilt);
        return rebuilt;
    }

    private static BalanceCache Extend(global::Dsh.Session.Session session, BalanceCache cache, IReadOnlyList<global::Dsh.Session.SessionSeq> seqs)
    {
        var processed = cache.CutBalanced.Length - 1;
        var tail = seqs.Skip(processed);
        // ⚠️ 先在新数组/局部状态里验证整段尾巴，全部通过才写回 live cache。
        var pendingCuts = new List<bool>();
        var inProgress = cache.InProgressToolCalls;
        foreach (var seq in tail)
        {
            var evt = session.EventAt(seq);
            if (evt is null || evt.Seq != seq)
            {
                throw new InvalidOperationException(
                    $"tool-pairing balance: surface seq {seq} has no matching session event (corrupt surface)");
            }

            inProgress += EventDelta(evt);
            if (inProgress < 0)
            {
                throw new InvalidOperationException(
                    $"tool-pairing balance: tool/result at surface seq {seq} has no matching tool-call (corrupt surface)");
            }

            pendingCuts.Add(inProgress == 0);
        }

        var offset = 0;
        foreach (var seq in tail)
        {
            cache.IndexBySeq[seq] = processed + offset;
            offset += 1;
        }

        cache.CutBalanced = cache.CutBalanced.Concat(pendingCuts).ToArray();
        cache.InProgressToolCalls = inProgress;
        return cache;
    }

    private static bool CutBalance(BalanceCache cache, global::Dsh.Session.SessionSeq seq, int offset)
    {
        var balanced = cache.IndexBySeq.TryGetValue(seq, out var index)
            && index + offset < cache.CutBalanced.Length
                ? cache.CutBalanced[index + offset]
                : (bool?)null;
        if (balanced is null)
        {
            throw new InvalidOperationException($"tool-pairing balance: surface seq {seq} not found");
        }

        return balanced.Value;
    }
}
