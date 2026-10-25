namespace Dsh.Session.Format.V1ToV2;

using Dsh.Session.Format.V0ToV1;

/// <summary>冻结的已发布 v2 事件与载荷成员清单（上游 <c>dispositions.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>v2 的清单不是 v0 的清单加几条，而是"换掉四条"。</b> 三条被移出：
/// <c>assistant/chunk</c>（它不再是顶层事件，被收进 <c>assistant/attempt</c> 的
/// <c>stream</c>）、<c>assistant/message</c> 与 <c>session/end-seed</c> 与
/// <c>session-log-deepseek/delivery-accepted</c>（形状都变了：前两条多了 <c>stream</c>
/// 或 <c>inherited</c>，第三条多了 <c>sessionFormatVersion</c>）。
/// 移出再用新定义加回去，是为了让"这一版到底改了什么"在代码里看得见——
/// 直接改旧表会让 v0 的校验跟着变。
/// </para>
/// <para>
/// <b>这里复用了 <see cref="ReleasedV0PayloadDisposition"/> 这个类型。</b> 上游也一样：
/// 一张"顶层允许哪些成员"的表，两代之间没有结构差别，差别在内容和按代解释它们的校验器。
/// </para>
/// </remarks>
public static class ReleasedV2EventDispositions
{
    /// <summary>全部已发布 v2 事件类型及其载荷成员清单。</summary>
    public static IReadOnlyDictionary<string, ReleasedV0PayloadDisposition> All { get; } = Build();

    /// <summary>稳定的已发布 v2 事件类型清单。</summary>
    /// <remarks>
    /// 上游用 <c>localeCompare(..., 'en')</c>；本仓用序数排序（`C128` 同源）。
    /// 清单只作稳定枚举，查表走 <see cref="All"/>。
    /// </remarks>
    public static IReadOnlyList<string> Types { get; } = [.. All.Keys.Order(StringComparer.Ordinal)];

    private static Dictionary<string, ReleasedV0PayloadDisposition> Build()
    {
        var dispositions = new Dictionary<string, ReleasedV0PayloadDisposition>(StringComparer.Ordinal);

        // 保留 v0 里没被这一版改过的那些类型。
        foreach (var (type, disposition) in ReleasedV0EventDispositions.All)
        {
            if (type is not ("assistant/chunk"
                or "assistant/message"
                or "session-log-deepseek/delivery-accepted"
                or "session/end-seed"))
            {
                dispositions[type] = disposition;
            }
        }

        // 这一版真正改掉的四条。
        dispositions["assistant/attempt"] = new(["turn", "step", "stream"], [], []);
        dispositions["assistant/message"] = new(
            ["turn", "step", "message", "stream"],
            ["usage", "interrupted"],
            []);
        dispositions["session-log-deepseek/delivery-accepted"] = new(
            ["sessionId", "throughSeq"],
            ["sessionFormatVersion"],
            []);
        dispositions["session/end-seed"] = new([], ["inherited"], []);
        return dispositions;
    }
}
