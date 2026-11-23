namespace Dsh.Compaction;

using Dsh.Session;
using Dsh.TokenMeter;

/// <summary>
/// 把会话的当前表面计价成一份 <see cref="TokenMeasurement"/>（上游 <c>token-meter</c> 的
/// 表面计价职责，供压缩决策消费）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是那块一直缺的连接件。</b> §584 落了计价规则（`TokenEstimator`），§577 落了选区
/// （`CompactableRangeSelector`），§580 落了预算（`CompactionPolicyResolver`）——但**三者之间
/// 没有线**：选区要一份 `TokenMeasurement`，而没有人把会话表面算成它。
/// </para>
/// <para>
/// <b>⚠️ 它存在的理由不是"少写一行循环"，而是"两条链必须用同一份价"。</b>
/// 上游模块注释：*"so both surfaces price identical content to identical numbers."*
/// 若"决定压缩"与"判断是否超限"各自现算一遍，两处的取整与边界处理稍有不同就会出现漂移，
/// 而那种漂移的表现为**"压缩在错误的时刻触发"**——极难归因。
/// </para>
/// <para>
/// <b>⚠️ 它只需要 <see cref="Session"/> 的读取能力</b>（`Surface.Nodes` + `DeriveEventMessage`），
/// 不写日志、不订阅事件、不维护跨轮状态。所以判据能自立——这与 §582 把"取内容"与"选内容"
/// 分开是同一条纪律。
/// </para>
/// </remarks>
public static class SurfacePricer
{
    /// <summary>
    /// 给会话的当前表面计价。
    /// </summary>
    /// <param name="session">要计价的会话。</param>
    /// <returns>每个表面节点一项的计量，顺序与 <see cref="ISessionSurface.Nodes"/> 逐位一致。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 产出的项数**必须**等于表面节点数，即使某个节点派生不出消息。</b>
    /// <see cref="CompactableRangeSelector.Select"/> 会逐位校验两边一致，不一致就抛——
    /// 因为"错位的计价"会让它选中完全错误的区间，而**那种错误没有任何症状**：
    /// 压缩照样成功，只是压掉了不该压的历史。
    /// </para>
    /// <para>
    /// <b>⚠️ 派生不出消息的节点计 0，而不是跳过。</b> 上游注释说明这类节点存在：
    /// *"空内容的助手消息不进历史 … 派生结果为 null；把它塞进誊本会让模型看到一条空回合"*。
    /// 它不进历史，但**仍然是表面上的一个位置**——跳过它会让后面每一项都错位一格。
    /// </para>
    /// </remarks>
    public static TokenMeasurement Price(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);

        var nodes = session.Surface.Nodes;
        var priced = new List<TokenSurfaceNode>(nodes.Count);

        foreach (var seq in nodes)
        {
            var evt = session.EventAt(seq);
            if (evt is null)
            {
                // ⚠️ 表面节点指向日志里不存在的事件 ⇒ 表面与日志已经不一致。
                //    这里计 0 而不是抛：计价不是一致性的守卫（`ToolPairing` 在切点上做那件事）。
                //    抛出去会让"读一次用量"变成可能让命令失败的操作。
                priced.Add(new TokenSurfaceNode(seq, 0));
                continue;
            }

            var message = session.DeriveEventMessage(evt);
            var tokens = message is null ? 0 : TokenEstimator.EstimateMessage(message);
            priced.Add(new TokenSurfaceNode(seq, tokens));
        }

        return new TokenMeasurement(priced);
    }

    /// <summary>
    /// 给会话的当前表面计价，并统计总量。
    /// </summary>
    /// <param name="session">要计价的会话。</param>
    /// <returns>计量，以及所有节点 token 数之和。</returns>
    /// <remarks>
    /// <b>⚠️ 总量是各节点之和，不是"整份内容再算一遍"。</b> 这两者会不同：逐节点计价各自向上取整，
    /// 再相加的值**大于等于**"把内容拼起来统一计价"。而压缩预算比的是"实际会发出去多少"——
    /// 那个数按节点算（每个节点是一条消息，各自有角色框架开销）。所以**逐节点求和才对**。
    /// </remarks>
    public static (TokenMeasurement Measurement, long TotalTokens) PriceWithTotal(Session session)
    {
        var measurement = Price(session);
        long total = 0;
        foreach (var node in measurement.Nodes)
        {
            total += node.Tokens;
        }

        return (measurement, total);
    }
}
