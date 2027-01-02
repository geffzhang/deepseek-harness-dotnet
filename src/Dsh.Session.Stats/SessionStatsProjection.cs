namespace Dsh.Session.Stats;

using System.Text.Json.Nodes;

/// <summary>
/// 全日志会话统计的八格客户端视图（上游 <c>types.ts</c> 的 <c>SessionStatsProjection</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>八格全部来自完整耐久日志的折叠，与客户端分页了多少历史无关。</b> 每格在第一条
/// 贡献事件落地之前都是 <c>0</c>；字段名与客户端窗口折叠（`ChatStats`）逐格相同，
/// 于是没有这个单元的装配可以整体退回窗口兜底。
/// </para>
/// <para>
/// <b><see cref="TtftSteps"/> 与 <see cref="DecodeTokens"/> 是各自时长的分母。</b>
/// <see cref="TtftMs"/> 只对记到首 token 的步累加，<see cref="DecodeMs"/> 只对
/// <b>同时</b>报了输出 token 的步累加；把两者除以 <see cref="Steps"/> 会得到一个
/// 分子分母不对齐的均值。
/// </para>
/// </remarks>
/// <param name="Turns">至少闭过一个 <c>step/end</c> 的不同回合数；被拒或空回合不计。</param>
/// <param name="Steps">已闭步数（<c>step/end</c> 事件数）——完成、失败、取消的步都算。</param>
/// <param name="LlmMs">装配了 <c>assistant/message</c> 的步上 <c>step/start</c> → <c>assistant/message</c> 的模型墙钟合计（毫秒）。</param>
/// <param name="ToolMs">按 callId 配对的 <c>tool/call</c> → <c>tool/result</c> 工具墙钟合计（毫秒）。</param>
/// <param name="TtftMs">记到首 token 的 <see cref="TtftSteps"/> 步上 <c>step/start</c> → 首个非空 delta 的首 token 时延合计（毫秒）。</param>
/// <param name="TtftSteps">带首个 token 记录的步数。</param>
/// <param name="DecodeMs">同时报了输出 token 的步上首 token → <c>assistant/message</c> 的解码墙钟合计（毫秒）。</param>
/// <param name="DecodeTokens">同一批步上的提供方输出 token 合计。</param>
public sealed record SessionStatsProjection(
    long Turns,
    long Steps,
    long LlmMs,
    long ToolMs,
    long TtftMs,
    long TtftSteps,
    long DecodeMs,
    long DecodeTokens)
{
    /// <summary>空日志的八格全零值（上游 <c>totals()</c> 的无覆盖档）。</summary>
    public static SessionStatsProjection Zero { get; } = new(0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>按上游 <c>wire.view</c> 的字段声明序写出八格 JSON。</summary>
    /// <returns>新建的 JSON 对象，键恰好八个。</returns>
    /// <remarks>
    /// <b>每次调用都造一棵新树。</b> 上游 <c>view</c> 返回新对象字面量；活驱动按视图引用判
    /// "这次变化要不要通知"，复用一棵树会把"内部字段变了、对外八格没变"的通知也压掉
    /// （上游只压状态引用不变的那条路）。
    /// </remarks>
    public JsonObject ToJson() => new()
    {
        ["turns"] = JsonValue.Create(Turns),
        ["steps"] = JsonValue.Create(Steps),
        ["llmMs"] = JsonValue.Create(LlmMs),
        ["toolMs"] = JsonValue.Create(ToolMs),
        ["ttftMs"] = JsonValue.Create(TtftMs),
        ["ttftSteps"] = JsonValue.Create(TtftSteps),
        ["decodeMs"] = JsonValue.Create(DecodeMs),
        ["decodeTokens"] = JsonValue.Create(DecodeTokens),
    };
}
