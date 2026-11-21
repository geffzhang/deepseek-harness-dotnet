namespace Dsh.Tools;

/// <summary>一次 hook 的解码输出（上游 <c>HookOutput</c> 的合并相关字段）。</summary>
/// <param name="Decision">权限决定；<see langword="null"/> 表示未表态。</param>
/// <param name="Reason">说明（只有 block/deny/ask 的 reason 会被收集）。</param>
/// <param name="Continue">是否继续；<see langword="false"/> 表示请求停机。</param>
/// <param name="StopReason">首个停机 hook 的原因。</param>
/// <param name="AdditionalContext">要注入的上下文（保序、不合并）。</param>
/// <param name="SystemMessage">要注入的系统消息（保序）。</param>
public sealed record HookOutput(
    string? Decision = null,
    string? Reason = null,
    bool? Continue = null,
    string? StopReason = null,
    string? AdditionalContext = null,
    string? SystemMessage = null);

/// <summary>多个 hook 合并后的唯一决定（上游 <c>MergedDecision</c>）。</summary>
public enum MergedDecision
{
    /// <summary>没有 hook 表态。</summary>
    None,

    /// <summary>放行。</summary>
    Allow,

    /// <summary>需要询问。</summary>
    Ask,

    /// <summary>拒绝。</summary>
    Deny,
}

/// <summary>一次 hook 点折叠后的结果（上游 <c>MergedHookOutcome</c>）。</summary>
/// <param name="Decision">最严格的权限决定。</param>
/// <param name="Reason">仅获胜档位的理由（<c>\n\n</c> 连接）；无则 <see langword="null"/>。</param>
/// <param name="Stop">是否有 hook 请求停机。</param>
/// <param name="StopReason">首个停机 hook 的原因。</param>
/// <param name="AdditionalContext">所有非空上下文，按 hook 顺序。</param>
/// <param name="SystemMessages">所有非空系统消息，按 hook 顺序。</param>
public sealed record MergedHookOutcome(
    MergedDecision Decision,
    string? Reason,
    bool Stop,
    string? StopReason,
    IReadOnlyList<string> AdditionalContext,
    IReadOnlyList<string> SystemMessages);

/// <summary>
/// 把一次 hook 点匹配到的所有输出折叠成一个最严格的结果
/// （上游 <c>experimental/hook-protocol/src/merge.ts</c> 的 <c>mergeHookOutputs</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 优先级是 deny &gt; ask &gt; allow，且与顺序无关。</b>
/// <c>block</c> 与 <c>deny</c> 都折成 deny、<c>approve</c> 与 <c>allow</c> 都折成 allow；
/// 空列表是中性结果（none / 不停机 / 空上下文），调用方据此当作"没有 hook 说话"。
/// <para>
/// <b>⚠️ 只暴露获胜档位的理由。</b> ask 档的理由在 deny 获胜时必须丢弃——否则用户会看到
/// 一个已经被更严格决定覆盖的说明。所以理由按档位分桶收集，最后只取 <c>maxRank</c> 那档，
/// 用空行连接。
/// </para>
/// <para>
/// <b>⚠️ 停机粘在第一个 continue:false 上。</b> 后续再有几个 continue:false 都不覆盖首个的
/// stopReason；空串上下文/系统消息跳过，非空按 hook 顺序累积、不合并（由桥接层决定怎么用）。
/// </para>
/// </remarks>
public static class HookOutcomeMerger
{
    /// <summary>把输出列表折叠成一个结果。</summary>
    public static MergedHookOutcome Merge(IReadOnlyList<HookOutput> outputs)
    {
        var maxRank = 0;
        var reasonsByRank = new Dictionary<int, List<string>>();
        var stop = false;
        string? stopReason = null;
        var additionalContext = new List<string>();
        var systemMessages = new List<string>();

        foreach (var output in outputs)
        {
            var rank = Rank(output.Decision);
            if (rank > maxRank) maxRank = rank;
            if ((rank == 3 || rank == 2) && !string.IsNullOrEmpty(output.Reason))
            {
                if (!reasonsByRank.TryGetValue(rank, out var list))
                {
                    list = [];
                    reasonsByRank[rank] = list;
                }
                list.Add(output.Reason);
            }

            if (output.Continue == false && !stop)
            {
                stop = true;
                if (output.StopReason is not null) stopReason = output.StopReason;
            }

            if (!string.IsNullOrEmpty(output.AdditionalContext)) additionalContext.Add(output.AdditionalContext);
            if (!string.IsNullOrEmpty(output.SystemMessage)) systemMessages.Add(output.SystemMessage);
        }

        var reasons = reasonsByRank.TryGetValue(maxRank, out var winning) ? winning : [];
        return new MergedHookOutcome(
            DecisionForRank(maxRank),
            reasons.Count == 0 ? null : string.Join("\n\n", reasons),
            stop,
            stopReason,
            additionalContext,
            systemMessages);
    }

    /// <summary>给单个决定排序（数字越大越严格）。</summary>
    private static int Rank(string? decision) => decision switch
    {
        "deny" or "block" => 3,
        "ask" => 2,
        "approve" or "allow" => 1,
        _ => 0,
    };

    /// <summary>把最高档位折回合并枚举。</summary>
    private static MergedDecision DecisionForRank(int maxRank) => maxRank switch
    {
        3 => MergedDecision.Deny,
        2 => MergedDecision.Ask,
        1 => MergedDecision.Allow,
        _ => MergedDecision.None,
    };
}
