namespace Dsh.Compaction;

using Dsh.Session;

/// <summary>
/// 一个表面节点的 token 计价（上游 <c>TokenSurfaceNode</c> 的**最小投影**）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 只带两个字段，是有意的。</b> 上游的节点还有 <c>heuristicTokens</c>（估算值），
/// 而 <see cref="CompactableRangeSelector.Select"/> 只读 <see cref="Seq"/> 与 <see cref="Tokens"/>。
/// **多带一个字段就多一个"看起来有用、实际没人读"的口子**，那会让后来的读者以为估算值参与了选址。
/// </para>
/// <para>
/// <b>⚠️ 本仓没有 TokenMeter（上游 <c>packages/llm/token-meter</c>）。</b> 所以这里只给"选址要用的形状"，
/// 不给计量器本身——计量器要读模型用量、要跑启发式估算，那是另一片的事。
/// 这与 §574 落 lookup 解析同一条纪律：**落翻译规则，不造空容器。**
/// </para>
/// </remarks>
/// <param name="Seq">这个表面节点在日志里的事件序号。</param>
/// <param name="Tokens">这个节点占的 token 数。</param>
public readonly record struct TokenSurfaceNode(SessionSeq Seq, long Tokens);

/// <summary>
/// 一次 token 计量的结果（上游 <c>TokenMeasurement</c> 的最小投影）。
/// </summary>
/// <remarks>
/// <b>⚠️ <see cref="Nodes"/> 的顺序**必须**与 <c>session.Surface.Nodes</c> 逐位一致。</b>
/// 选址算法靠索引对齐两边的同一份表面；一旦错位，它会选中完全错误的区间——
/// 而那种错误**没有任何症状**：压缩照样成功，只是压掉了不该压的历史。
/// 所以 <see cref="CompactableRangeSelector.Select"/> 在这里显式校验并抛错。
/// </remarks>
/// <param name="Nodes">每个表面节点的计价，顺序与表面一致。</param>
public readonly record struct TokenMeasurement(IReadOnlyList<TokenSurfaceNode> Nodes);

/// <summary>一段可压缩的表面区间（上游 <c>{ start, end }</c>，两端都含）。</summary>
/// <param name="Start">第一个表面节点的事件序号（含）。</param>
/// <param name="End">最后一个表面节点的事件序号（含）。</param>
public readonly record struct CompactableRange(SessionSeq Start, SessionSeq End);

/// <summary>
/// 选出下一次要压缩的表面区间（上游 <c>compaction-basic/region.ts</c> 的 <c>selectCompactableRange</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是压缩的真正内核：压哪一段。</b> 它不写日志、不调模型、不认识 Agent——
/// 输入是"当前表面 + 每节点计价 + 保留预算"，输出是一段区间或 <see langword="null"/>。
/// 所以判据能自立。
/// </para>
/// <para>
/// <b>⚠️ 三条约束，缺一条都会压坏东西：</b>
/// </para>
/// <list type="number">
/// <item><b>保留至少 <c>retainTokens</c> 的近期尾巴</b>——从尾部反向累加，够预算就停。
/// 压掉整个对话会把"刚才在做什么"一起抹掉。</item>
/// <item><b>绝不切开 assistant 的工具调用与它的结果</b>——收尾切点要收缩到配平位置。
/// 切开之后模型会看到"调用了工具但没有结果"，那是**畸形历史**，下一次请求可能直接被拒。</item>
/// <item><b>开头的 <c>system/message</c> 不纳入区间</b>——系统提示词不属于"可压缩的对话历史"。</item>
/// </list>
/// </remarks>
public static class CompactableRangeSelector
{
    /// <summary>
    /// 选出一段可压缩的区间。
    /// </summary>
    /// <param name="session">提供权威表面位置的会话。</param>
    /// <param name="measurement">统一的压力与表面计量。</param>
    /// <param name="retainTokens">近期尾巴至少要保留的 token 预算。</param>
    /// <returns>可压缩的含尾区间；没有安全区间时为 <see langword="null"/>。</returns>
    /// <exception cref="InvalidOperationException">
    /// 计量的节点与当前表面不逐位一致（见 <see cref="TokenMeasurement"/> 的说明）；
    /// 或表面为空但计量非空。
    /// </exception>
    /// <remarks>
    /// <b>⚠️ 返回 <see langword="null"/> 的三种情形各不相同，但它们对调用方的含义一样：这次不压。</b>
    /// ① 没有可计价节点；② 保留预算已经吃掉整个可压部分；③ 收缩到配平位置后区间为空。
    /// 上游同样只返回 <c>null</c>——**区分它们对调用方没有用**，三种都意味着"这次安全地什么都不做"。
    /// </remarks>
    public static CompactableRange? Select(
        Session session,
        TokenMeasurement measurement,
        long retainTokens)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(measurement.Nodes);
        ArgumentOutOfRangeException.ThrowIfNegative(retainTokens);

        var pricedNodes = measurement.Nodes;
        if (pricedNodes.Count == 0) return null;

        var surfaceNodes = session.Surface.Nodes;
        if (surfaceNodes.Count != pricedNodes.Count)
        {
            throw new InvalidOperationException(
                $"compaction: token-meter surface does not match the current session surface "
                + $"(measurement has {pricedNodes.Count} nodes, surface has {surfaceNodes.Count})");
        }

        for (var index = 0; index < surfaceNodes.Count; index++)
        {
            if (!surfaceNodes[index].Equals(pricedNodes[index].Seq))
            {
                throw new InvalidOperationException(
                    $"compaction: token-meter surface does not match the current session surface "
                    + $"(node {index} is {pricedNodes[index].Seq}, surface has {surfaceNodes[index]})");
            }
        }

        // ⚠️ 开头的 system/message 不纳入区间：系统提示词不属于"可压缩的对话历史"。
        //    上游用 `systemHead(...) === undefined ? 0 : 1`——只看**第一个**节点。
        var firstIndex = IsSystemHead(session, surfaceNodes[0]) ? 1 : 0;

        // ⚠️ 从尾部反向累加，够预算就停：这一步决定"保留多少近期历史"。
        long accumulated = 0;
        var keepFromIndex = pricedNodes.Count;
        for (var index = pricedNodes.Count - 1; index >= 0; index--)
        {
            accumulated += pricedNodes[index].Tokens;
            keepFromIndex = index;
            if (accumulated >= retainTokens) break;
        }

        if (keepFromIndex <= firstIndex) return null;

        // ⚠️ 收缩到工具配平位置：绝不切开 assistant 的工具调用与它的结果。
        while (keepFromIndex > firstIndex)
        {
            if (Dsh.Tools.ToolPairing.BalancedBefore(session, surfaceNodes[keepFromIndex])) break;
            keepFromIndex--;
        }

        if (keepFromIndex <= firstIndex) return null;

        return new CompactableRange(surfaceNodes[firstIndex], surfaceNodes[keepFromIndex - 1]);
    }

    /// <summary>表面首个节点是不是一条 <c>system/message</c>。</summary>
    /// <param name="session">会话。</param>
    /// <param name="headSeq">首个表面节点的事件序号。</param>
    /// <returns>是不是系统消息。</returns>
    /// <remarks>
    /// <b>⚠️ 找不到那条事件时按"不是"处理。</b> 上游用非空断言（注释写"表面节点都是当前日志序号，
    /// 所以事件一定存在"），本仓不赌这件事：一个找不到的事件意味着表面与日志已经不一致，
    /// 而那种情况下**保守的处理是把它当成可压缩的内容**（多压一个节点好过静默跳过）。
    /// 真正的表面一致性问题由 <c>ToolPairing</c> 在其他切点上暴露。
    /// </remarks>
    private static bool IsSystemHead(Session session, SessionSeq headSeq) =>
        session.EventAt(headSeq) is { Type: SessionEventTypes.SystemMessage };
}
