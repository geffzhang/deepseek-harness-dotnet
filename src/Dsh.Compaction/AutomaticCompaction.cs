namespace Dsh.Compaction;

using Dsh.Commands;
using Dsh.Ai;
using Dsh.Session;
using Dsh.TokenMeter;

/// <summary>
/// 压缩装配所需的宿主能力（上游 <c>ctx.tokenMeter</c>／<c>ctx.get('toolResultPruner')</c>／
/// <c>ctx.llm.resolveModelInfo</c>／<c>agent.session</c> 的最小投影）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 上游这些能力都从 <c>ctx</c>（插件上下文）与 <c>agent</c> 拿。</b>
/// 本仓没有那套容器，所以把它们收成一个记录——**每一项都是一个只有一两个方法的委托**。
/// </para>
/// <para>
/// <b>⚠️ 这不是"为了好测而抽象"。</b> 上游把它们做成可注入的缝，理由是它们各自代表一类
/// 会变的东西：计量器随计价规则变、裁剪器是可组合的可选组件、模型信息要问路由。
/// **把它们写死成具体类型会让压缩与它们强耦合**。
/// </para>
/// </remarks>
/// <param name="Session">要压缩的会话。</param>
/// <param name="Price">给会话表面计价（上游 <c>tokenMeter.measure</c>）。</param>
/// <param name="Summarize">摘要器。</param>
/// <param name="Prune">工具结果裁剪（可选；<see langword="null"/> 表示这一层不装配裁剪）。</param>
/// <param name="Recover">摘要失败的恢复钩子（可选）。</param>
public sealed record CompactionHost(
    Session Session,
    Func<Session, TokenMeasurement> Price,
    Summarizer Summarize,
    Action<Session>? Prune = null,
    SummaryRecovery? Recover = null)
{
    /// <summary>用 <see cref="SurfacePricer"/> 给会话计价（最常用的一种装配）。</summary>
    /// <param name="session">会话。</param>
    /// <param name="summarize">摘要器。</param>
    /// <param name="prune">裁剪器（可选）。</param>
    /// <param name="recover">恢复钩子（可选）。</param>
    /// <returns>宿主记录。</returns>
    /// <remarks>
    /// <b>⚠️ 计价用 <see cref="SurfacePricer.Price"/> 而不是 <c>PriceWithTotal</c>。</b>
    /// 上层要的是逐节点的计量（选区需要它），总量自己加——**两条入口各拿一半会让"量哪一份"
    /// 变成一个问题**。
    /// </remarks>
    public static CompactionHost WithSurfacePricer(
        Session session,
        Summarizer summarize,
        Action<Session>? prune = null,
        SummaryRecovery? recover = null) =>
        new(session, SurfacePricer.Price, summarize, prune, recover);
}

/// <summary>
/// 自动压缩的判定与执行（上游 <c>compaction-basic/index.ts</c> 的 <c>compactIfNeeded</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是压缩链最后一个没接上的地方。</b> §603 落了"压一次"的事务，§604 证明它真的有效，
/// 但**"什么时候压、压几次"一直没落地**——而那正是自动压缩的入口。
/// </para>
/// <para>
/// <b>⚠️ 它与 <see cref="CompactionGate.ShouldCompact"/> 的分工：</b>
/// 那个函数回答"这一次该不该压"，这个方法负责**实现"该压就压、压不够就再来一次"的循环**。
/// 两层判断放在一起会让"为什么没压"出现两个答案。
/// </para>
/// </remarks>
public static class AutomaticCompaction
{
    /// <summary>
    /// 按压力自动压缩，直到降到阈值以下或用尽重试。
    /// </summary>
    /// <param name="host">宿主能力。</param>
    /// <param name="spec">该路由的预算。</param>
    /// <param name="trigger">触发原因。</param>
    /// <param name="turn">所属回合。</param>
    /// <param name="cancellation">取消信号。</param>
    /// <returns>最后一次成功的压缩结果；一次都没压时为 <see langword="null"/>。</returns>
    /// <exception cref="CompactionTransactionException">当压完仍然超阈值。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 循环的形状（上游逐字）：</b>
    /// </para>
    /// <code>
    /// for (attempt = 0; attempt &lt;= retries; attempt++) {
    ///     range = select(...)
    ///     if (range === null) return result;          // 没得压了
    ///     result = compact(range)
    ///     measure()                                   // ⚠️ 每次压完重新量
    ///     if (total &lt; threshold) return result;      // 够了
    /// }
    /// throw "still above threshold after N attempts"
    /// </code>
    /// <para>
    /// <b>⚠️ "没得压了"要返回 <see langword="null"/> 而不是抛。</b> 一个已经很短的会话永远选不出
    /// 可压区间，而那不是错误——**把它当错误会让每个短会话都报一次故障**。
    /// </para>
    /// <para>
    /// <b>⚠️ 每次压完必须重新量。</b> 用压缩前的量去判"够不够"会让循环在第一轮就误判：
    /// 压过的历史已经不在了，而旧的量还在描述它。
    /// </para>
    /// <para>
    /// <b>⚠️ 用尽重试仍超阈值要抛，不能静默返回。</b> 那意味着"这个会话无论如何压不下来"，
    /// 而**下一次请求会失败**。悄悄返回会让故障以"请求被 provider 拒"的形式出现在别处。
    /// </para>
    /// </remarks>
    public static async Task<CompactionResult?> CompactIfNeededAsync(
        CompactionHost host,
        ResolvedCompactSpec spec,
        CompactionTrigger trigger = CompactionTrigger.Pressure,
        long? turn = null,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(spec);

        var measurement = host.Price(host.Session);
        var total = TotalOf(measurement);

        // ⚠️ 先用判定层问一次"该不该压"——它封装了两种触发器的语义差异（§587）。
        //    溢出无条件要压；压力路径要看阈值，并且先跑一次免模型的裁剪再判断。
        var shouldCompact = CompactionGate.ShouldCompact(
            trigger,
            total,
            spec,
            remeasureAfterPrune: host.Prune is null
                ? null
                : () =>
                {
                    host.Prune(host.Session);
                    return TotalOf(host.Price(host.Session));
                });

        if (!shouldCompact) return null;

        CompactionResult? result = null;
        var attempts = 0;

        for (var attempt = 0; attempt <= spec.CompactionRetries; attempt++)
        {
            cancellation.ThrowIfCancellationRequested();

            measurement = host.Price(host.Session);
            total = TotalOf(measurement);

            var range = CompactableRangeSelector.Select(host.Session, measurement, spec.RetainTokens);
            if (range is null)
            {
                // ⚠️ 没得压了：返回已有的结果（可能为 null）。**不是错误**。
                return result;
            }

            attempts++;
            result = await CompactSurfaceRegion.CompactAsync(
                host.Session,
                range.Value.Start,
                range.Value.End,
                host.Summarize,
                (int)spec.MaxTokens,
                host.Recover,
                turn,
                sourceCommandId: null,
                cancellation).ConfigureAwait(false);

            // ⚠️ 每压一次重新量——用旧的量判"够不够"会让循环在第一轮就误判。
            measurement = host.Price(host.Session);
            total = TotalOf(measurement);
            if (total < spec.ThresholdTokens) return result;
        }

        throw new CompactionTransactionException(
            $"compaction still above threshold after {attempts} attempt(s) "
            + $"({total} estimated tokens >= threshold {spec.ThresholdTokens})",
            "summary");
    }

    /// <summary>
    /// 强制压一次（<c>/compact</c> 的入口），只在有可用区间时真的压。
    /// </summary>
    /// <param name="host">宿主能力。</param>
    /// <param name="maxTokens">摘要的 token 上限。</param>
    /// <param name="sourceCommandId">发起它的命令身份。</param>
    /// <param name="cancellation">取消信号。</param>
    /// <returns>压缩结果；没有可压区间时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 它**不看阈值**。</b> 上游注释：*"Force one useful idle-session compaction below the
    /// pressure threshold"*——用户主动要求压，就不该被"还没到阈值"挡住。
    /// </para>
    /// <para>
    /// <b>⚠️ 没有可压区间时返回 <see langword="null"/>，由调用方翻译成"没有可压缩的历史"。</b>
    /// 那是 §583 的 <c>NothingToCompact</c>，一个**成功**而不是错误。
    /// </para>
    /// <para>
    /// <b>⚠️ 保留量传 0。</b> 上游 <c>compactNow</c> 用 <c>selectCompactableRange(…, 0)</c>——
    /// 人工压缩时"保留多少"由选区自己按配平决定，不额外保留。
    /// **那与自动压缩的 <c>spec.retainTokens</c> 不同**：自动压缩要留尾巴让会话能继续，
    /// 人工压缩是"我现在就要腾地方"。
    /// </para>
    /// </remarks>
    public static async Task<CompactionResult?> CompactNowAsync(
        CompactionHost host,
        int maxTokens,
        string? sourceCommandId = null,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(host);

        var measurement = host.Price(host.Session);
        var range = CompactableRangeSelector.Select(host.Session, measurement, retainTokens: 0);
        if (range is null) return null;

        return await CompactSurfaceRegion.CompactAsync(
            host.Session,
            range.Value.Start,
            range.Value.End,
            host.Summarize,
            maxTokens,
            host.Recover,
            turn: null,
            sourceCommandId,
            cancellation).ConfigureAwait(false);
    }

    /// <summary>把逐节点计量加起来。</summary>
    /// <param name="measurement">计量。</param>
    /// <returns>总量。</returns>
    /// <remarks>
    /// <b>⚠️ 逐节点求和，不是"整份重算"。</b> 与 §586 的结论一致：逐节点各自向上取整再相加，
    /// 与拼起来算一次不同，而预算比的是"实际会发出去多少"。
    /// </remarks>
    private static long TotalOf(TokenMeasurement measurement)
    {
        long total = 0;
        foreach (var node in measurement.Nodes) total += node.Tokens;
        return total;
    }
}
