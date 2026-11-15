namespace Dsh.Acp.Tests;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// harness 回合终局 → ACP <c>StopReason</c> 的纯翻译
/// （上游 <c>packages/acp/acp/tests/codec.spec.ts</c> 的六档 <c>it.each</c>，
/// 差异账 <c>N008</c>；<c>Dsh.Acp</c> 0 工程第一格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：§429 用户明确授权四项架构片 ＋「§356 输入缺口授权消除」。</b>
/// 按补齐清单，上游 <c>packages/acp/acp/src</c> 七个文件里只有
/// <c>codec.ts</c>（35 行）纯依赖 <c>TurnEndReason</c>，不需要
/// <c>attachment</c>／<c>mcp-client</c>／<c>token-meter</c>／<c>subagent</c>。
/// 本片只收这一格，不一次造齐七文件，也不假装 ACP 桥已经开工。
/// </para>
/// <para>
/// <b>⚠️ 属性组合 ≠ 固定单点：</b> 上游是一条 <c>it.each</c> 六档，
/// 只判第一档（<c>completed → end_turn</c>）会全绿却漏掉整个映射表。
/// T1 六档逐位跑完并逐位对比 wire 字面量；T2／T3 各自挑只有那一族才走的后果。
/// </para>
/// <para>
/// <b>⚠️ 形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>StopReason</c> 是字符串字面量联合，本仓收成封闭三值枚举 +
/// <c>Wire()</c> 逐字映射，判据期望值仍只抄上游字面量；
/// 上游 <c>switch</c> 的 <c>default</c> 兜 merge-extensible 开放变体与
/// seed-only <c>forked</c>，本仓 <c>TurnEndReason</c> 封闭且真有
/// <c>ForkedTurnEnd</c> ⇒ 改钉「seed-only 变体归 <c>end_turn</c>」这一格。
/// </para>
/// <para>
/// <b>⚠️ 否定断言必配成功路径正对照：</b> T2／T3 都补了至少一个
/// 非 <c>end_turn</c> 的映射，否则「<c>Wire</c> 恒等于 <c>end_turn</c>」
/// 或「整张表塌成一个值」也能全绿。
/// </para>
/// </remarks>
public sealed class AcpCodecTests
{
    /// <summary>一比一 <c>codec.spec.ts</c> 的六档 <c>it.each</c>。</summary>
    [Fact]
    public void AllSixLiveTurnEndingsMapToTheirAcpStopReason()
    {
        var cases = new (TurnEndReason Reason, AcpStopReason Expected, string Wire)[]
        {
            (new CompletedTurnEnd(), AcpStopReason.EndTurn, "end_turn"),
            (new MaxTokensTurnEnd(), AcpStopReason.MaxTokens, "max_tokens"),
            (new AbortedTurnEnd(new UserAgentCancel()), AcpStopReason.EndTurn, "end_turn"),
            (new InterruptedTurnEnd(), AcpStopReason.Cancelled, "cancelled"),
            (new BlockedTurnEnd(), AcpStopReason.EndTurn, "end_turn"),
            (new ErrorTurnEnd(new LlmFailure("failed", "UNKNOWN")), AcpStopReason.EndTurn, "end_turn"),
        };

        var wires = new List<string>();
        foreach (var (reason, expected, wire) in cases)
        {
            var mapped = AcpCodec.TurnEndToStopReason(reason);
            Assert.Equal(expected, mapped);
            Assert.Equal(wire, AcpCodec.Wire(mapped));
            wires.Add(AcpCodec.Wire(mapped));
        }

        Assert.Equal(
            ["end_turn", "max_tokens", "end_turn", "cancelled", "end_turn", "end_turn"],
            wires);
    }

    /// <summary>
    /// 上游 <c>codec.ts</c> 注释的核心语义：<c>cancelled</c> 只留给显式客户端取消／拆解，
    /// 被 hook 或别的 owner 中止的回合是普通 quiescence，报 <c>end_turn</c>。
    /// </summary>
    [Fact]
    public void AbortedIsOrdinaryQuiescenceWhileInterruptedIsCancelled()
    {
        AgentCancelCause[] causes =
        [
            new UserAgentCancel(),
            new DisposedAgentCancel(),
            new HookAgentCancel("hook denied"),
            new LegacyAgentCancel(),
        ];

        foreach (var cause in causes)
        {
            var mapped = AcpCodec.TurnEndToStopReason(new AbortedTurnEnd(cause));
            Assert.Equal(AcpStopReason.EndTurn, mapped);
            Assert.Equal("end_turn", AcpCodec.Wire(mapped));
        }

        var interrupted = AcpCodec.TurnEndToStopReason(new InterruptedTurnEnd());
        Assert.Equal(AcpStopReason.Cancelled, interrupted);
        Assert.Equal("cancelled", AcpCodec.Wire(interrupted));

        // 正对照：世界里确实还有另一个非 end_turn 的值。
        var maxTokens = AcpCodec.TurnEndToStopReason(new MaxTokensTurnEnd());
        Assert.Equal(AcpStopReason.MaxTokens, maxTokens);
        Assert.Equal("max_tokens", AcpCodec.Wire(maxTokens));
    }

    /// <summary>
    /// 上游 <c>default</c> 的等价后果：seed-only <c>forked</c> 与 merge-extensible
    /// 开放变体都不结束 ACP prompt turn；且映射只读判别字段，
    /// 不读 <c>ErrorTurnEnd</c> 的结构化载荷。
    /// </summary>
    /// <remarks>
    /// ⚠️ 只判 <c>forked</c> 会让 <c>_ =&gt; EndTurn</c> 那一道门悬空：
    /// 本仓把七个成员逐个列出，<c>forked</c> 走的是自己的显式分支，
    /// 上游 <c>default</c> 真正兜的是联合里没有的开放变体。
    /// 所以这里额外从<b>外部程序集</b>派生一个 <c>TurnEndReason</c>，
    /// 让 <c>_</c> 分支真被走到 —— 改钉等价后果，不新增差异号。
    /// </remarks>
    [Fact]
    public void SeedOnlyVariantsAndErrorPayloadsNeverChangeTheMapping()
    {
        var forked = AcpCodec.TurnEndToStopReason(new ForkedTurnEnd());
        Assert.Equal(AcpStopReason.EndTurn, forked);
        Assert.Equal("end_turn", AcpCodec.Wire(forked));

        // 上游 `default` 的等价落点：联合之外的开放变体同样归普通收口。
        // 这个派生类型在测试程序集里，正是上游 merge-extensible 变体的形状差等价物。
        var openVariant = new OpenTurnEndVariant();
        Assert.Equal("dsh-extension", openVariant.Kind);
        var openMapped = AcpCodec.TurnEndToStopReason(openVariant);
        Assert.Equal(AcpStopReason.EndTurn, openMapped);
        Assert.Equal("end_turn", AcpCodec.Wire(openMapped));

        LlmFailure[] failures =
        [
            new LlmFailure("failed", "UNKNOWN"),
            new LlmFailure("rate limited", "RATE_LIMIT", Status: 429),
        ];
        foreach (var failure in failures)
        {
            Assert.Equal(
                "end_turn",
                AcpCodec.Wire(AcpCodec.TurnEndToStopReason(new ErrorTurnEnd(failure))));
        }

        // 正对照：Wire 不是恒等于 end_turn。
        Assert.Equal("max_tokens", AcpCodec.Wire(AcpCodec.TurnEndToStopReason(new MaxTokensTurnEnd())));
        Assert.Equal("cancelled", AcpCodec.Wire(AcpCodec.TurnEndToStopReason(new InterruptedTurnEnd())));
    }

    /// <summary>
    /// 上游 <c>TurnEndReason</c> 是 merge-extensible 的字符串判别联合；
    /// 本仓是 <c>public abstract record</c>，仍允许外部程序集派生。
    /// 这个派生类让 <c>AcpCodec</c> 的 <c>_ =&gt; EndTurn</c> 真被走到。
    /// </summary>
    private sealed record OpenTurnEndVariant : TurnEndReason
    {
        public override string Kind => "dsh-extension";
    }
}
