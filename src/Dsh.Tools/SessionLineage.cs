namespace Dsh.Tools;

/// <summary>宿主列表里的会话摘要（上游 <c>SessionSummary</c> 的显示相关投影）。</summary>
/// <param name="SessionId">稳定会话 id。</param>
/// <param name="UpdatedAt">最近更新时间（毫秒）。</param>
/// <param name="Running">是否在跑。</param>
/// <param name="Blank">是否为空白会话（列表隐藏由消费方决定）。</param>
/// <param name="ParentSessionId">父会话 id；根为 <see langword="null"/>。</param>
/// <param name="Title">控制器标题投影。</param>
public sealed record TitledSessionSummary(
    string SessionId,
    long UpdatedAt,
    bool Running = false,
    bool Blank = false,
    string? ParentSessionId = null,
    string? Title = null);

/// <summary>一条摊平后的会话列表行（上游 <c>SessionListEntry</c>）。</summary>
/// <param name="SessionId">稳定会话 id。</param>
/// <param name="UpdatedAt">最近更新时间（毫秒）。</param>
/// <param name="Running">是否在跑。</param>
/// <param name="Blank">是否为空白会话。</param>
/// <param name="ParentSessionId">父会话 id。</param>
/// <param name="Title">标题投影。</param>
/// <param name="Depth">血缘缩进深度：根为 0；UI 只把它乘上缩进宽度。</param>
public sealed record SessionListEntry(
    string SessionId,
    long UpdatedAt,
    bool Running,
    bool Blank,
    string? ParentSessionId,
    string? Title,
    int Depth);

/// <summary>
/// 把会话摘要摊平成带血缘缩进的列表（上游 <c>api/session-controller/src/client/sessions/lineage.ts</c>
/// 的 <c>flattenLineage</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 输入顺序是权威的。</b> 本投影**从不**按可变时间戳重排一个已水合的列表——血缘只负责让
/// 每个孩子紧挨它的父。
/// <para>
/// <b>⚠️ 孤儿降级为根，绝不丢弃。</b> 父不在摘要里的孩子按根输出（深度 0）——丢一条会话比
/// 缩进错一层严重得多。
/// </para>
/// <para>
/// <b>⚠️ 环 fail-soft。</b> 遇到环就发一条警告并跳过，再把"从任何根都到不了"的成员按根补出来，
/// 保证**每一条都输出过且不死循环**（判据钉双节点环与自环两种）。
/// </para>
/// </remarks>
public static class SessionLineage
{
    /// <summary>摘要 → 渲染顺序的显示行。</summary>
    /// <param name="summaries">宿主 <c>session.list</c> 的条目。</param>
    /// <param name="onCycle">遇到环成员时的回调（上游是 <c>console.warn</c>）；可为 null。</param>
    public static IReadOnlyList<SessionListEntry> Flatten(
        IReadOnlyList<TitledSessionSummary> summaries,
        Action<string>? onCycle = null)
    {
        var byId = new HashSet<string>(StringComparer.Ordinal);
        foreach (var summary in summaries) byId.Add(summary.SessionId);

        var children = new Dictionary<string, List<TitledSessionSummary>>(StringComparer.Ordinal);
        var roots = new List<TitledSessionSummary>();
        foreach (var summary in summaries)
        {
            if (summary.ParentSessionId is not null && byId.Contains(summary.ParentSessionId))
            {
                if (!children.TryGetValue(summary.ParentSessionId, out var list))
                {
                    list = [];
                    children[summary.ParentSessionId] = list;
                }

                list.Add(summary);
            }
            else
            {
                // 根，或父不在摘要里的孤儿（降级为根、绝不丢弃）。
                roots.Add(summary);
            }
        }

        var output = new List<SessionListEntry>();
        var visited = new HashSet<string>(StringComparer.Ordinal);

        void Walk(TitledSessionSummary summary, int depth)
        {
            if (!visited.Add(summary.SessionId))
            {
                onCycle?.Invoke($"[session-controller] lineage cycle at {summary.SessionId}; emitting as root");
                return;
            }

            output.Add(new SessionListEntry(
                summary.SessionId,
                summary.UpdatedAt,
                summary.Running,
                summary.Blank,
                summary.ParentSessionId,
                summary.Title,
                depth));

            if (!children.TryGetValue(summary.SessionId, out var kids)) return;
            foreach (var kid in kids) Walk(kid, depth + 1);
        }

        foreach (var root in roots) Walk(root, 0);

        // 环成员（从任何根都到不了）：按根输出，保证一条都不丢。
        foreach (var summary in summaries)
        {
            if (!visited.Contains(summary.SessionId)) Walk(summary, 0);
        }

        return output;
    }
}
