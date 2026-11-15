namespace Dsh.Acp;

using Dsh.Session;

/// <summary>
/// ACP wire 的终止原因（上游 <c>@agentclientprotocol/sdk</c> 的 <c>StopReason</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 上游是字符串字面量联合；本仓只用到三个值（<c>codec.ts</c> 与
/// <c>index.ts:174</c>／<c>session.ts:538,551</c> 全仓扫过，没有第四个）。
/// 按本仓「封闭事例组 → 联合」的纪律收成枚举，再由 <see cref="AcpCodec.Wire"/>
/// 逐字映射回 wire 字面量 —— 判据里的期望值仍然只抄上游字符串。
/// </para>
/// <para>
/// ⚠️ <b>不要把它扩成完整 ACP 方法表。</b> `N008` 已接受「部分实现 vs 全量契约」：
/// 目前没有生产消费者需要第四种 stop reason，多造一个枚举值就是类型面孤岛。
/// </para>
/// </remarks>
public enum AcpStopReason
{
    /// <summary>普通收口（<c>end_turn</c>）。</summary>
    EndTurn,

    /// <summary>输出触到 token 上限（<c>max_tokens</c>）。</summary>
    MaxTokens,

    /// <summary>显式客户端取消或拆解（<c>cancelled</c>）。</summary>
    Cancelled,
}

/// <summary>
/// harness 回合终局 → ACP 终止原因的纯翻译
/// （上游 <c>packages/acp/acp/src/codec.ts</c> 的 <c>turnEndToStopReason</c>）。
/// </summary>
public static class AcpCodec
{
    /// <summary>上游字面量。</summary>
    public const string EndTurnWire = "end_turn";

    /// <summary>上游字面量。</summary>
    public const string MaxTokensWire = "max_tokens";

    /// <summary>上游字面量。</summary>
    public const string CancelledWire = "cancelled";

    /// <summary>把一个 harness 回合终局映射成最接近的合法 ACP stop reason。</summary>
    /// <param name="reason">回合终局。</param>
    /// <returns>ACP 终止原因。</returns>
    /// <remarks>
    /// <para>
    /// <b><c>aborted</c> 与 <c>interrupted</c> 不是同一件事。</b> 上游注释写得很直白：
    /// <c>cancelled</c> 保留给显式客户端取消（<c>session/cancel</c>）与拆解，
    /// 两者都在带外结算；被 hook 或别的 owner 中止的回合属于普通 quiescence，
    /// 报 <c>end_turn</c>。崩溃遗留回合被事后关闭（<c>interrupted</c>）才报
    /// <c>cancelled</c>。
    /// </para>
    /// <para>
    /// <b>七个分支逐个列出，不写成「只有两个特例 + 默认」。</b>
    /// 上游 <c>switch (reason.kind)</c> 把每个 live-turn 成员都写了一遍，
    /// <c>default</c> 只兜 merge-extensible 的开放变体与 seed-only 的
    /// <c>forked</c>。本仓 <c>TurnEndReason</c> 是封闭联合，但
    /// <c>public abstract record</c> 仍可被外部程序集派生，所以保留最后那道
    /// <c>_ =&gt; EndTurn</c> 作为上游 <c>default</c> 的等价物 ——
    /// 不是「懒得列全」，而是「seed-only 变体不该结束 ACP prompt turn」。
    /// </para>
    /// </remarks>
    public static AcpStopReason TurnEndToStopReason(TurnEndReason reason)
    {
        ArgumentNullException.ThrowIfNull(reason);

        return reason switch
        {
            CompletedTurnEnd => AcpStopReason.EndTurn,
            MaxTokensTurnEnd => AcpStopReason.MaxTokens,
            AbortedTurnEnd => AcpStopReason.EndTurn,
            InterruptedTurnEnd => AcpStopReason.Cancelled,
            BlockedTurnEnd => AcpStopReason.EndTurn,
            ErrorTurnEnd => AcpStopReason.EndTurn,
            ForkedTurnEnd => AcpStopReason.EndTurn,
            _ => AcpStopReason.EndTurn,
        };
    }

    /// <summary>把封闭枚举逐字映射回 ACP wire 字面量。</summary>
    /// <param name="reason">封闭枚举值。</param>
    /// <returns>上游字符串字面量。</returns>
    /// <exception cref="ArgumentOutOfRangeException">枚举值不在三者之内。</exception>
    public static string Wire(AcpStopReason reason) => reason switch
    {
        AcpStopReason.EndTurn => EndTurnWire,
        AcpStopReason.MaxTokens => MaxTokensWire,
        AcpStopReason.Cancelled => CancelledWire,
        _ => throw new ArgumentOutOfRangeException(nameof(reason)),
    };
}
