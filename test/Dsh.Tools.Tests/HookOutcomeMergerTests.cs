namespace Dsh.Tools.Tests;

/// <summary>
/// hook 输出合并判据（上游 <c>experimental/hook-protocol/tests/merge.spec.ts</c> 12 条
/// 按族合成 9 条，期望逐字抄）。
/// </summary>
/// <remarks>
/// <b>⚠️ 只暴露获胜档位的理由。</b> 这是本片最容易被"看起来对"的实现漏掉的一条——
/// ask 的理由在 deny 获胜时必须消失，否则用户会看到已被覆盖的说明。
/// </remarks>
public sealed class HookOutcomeMergerTests
{
    private static HookOutput Out(
        string? decision = null,
        string? reason = null,
        bool? @continue = null,
        string? stopReason = null,
        string? additionalContext = null,
        string? systemMessage = null) =>
        new(decision, reason, @continue, stopReason, additionalContext, systemMessage);

    [Fact]
    public void EmptyListYieldsANeutralOutcome()
    {
        var m = HookOutcomeMerger.Merge([]);
        Assert.Equal(MergedDecision.None, m.Decision);
        Assert.False(m.Stop);
        Assert.Empty(m.AdditionalContext);
        Assert.Empty(m.SystemMessages);
        Assert.Null(m.Reason);
        Assert.Null(m.StopReason);
    }

    [Fact]
    public void ASingleAllowYieldsAllow()
    {
        Assert.Equal(MergedDecision.Allow, HookOutcomeMerger.Merge([Out(decision: "allow")]).Decision);
        Assert.Equal(MergedDecision.Allow, HookOutcomeMerger.Merge([Out(decision: "approve")]).Decision);
    }

    [Fact]
    public void DenyBeatsAskBeatsAllowRegardlessOfOrder()
    {
        Assert.Equal(MergedDecision.Ask, HookOutcomeMerger.Merge([Out(decision: "allow"), Out(decision: "ask")]).Decision);
        Assert.Equal(MergedDecision.Deny, HookOutcomeMerger.Merge([Out(decision: "ask"), Out(decision: "deny")]).Decision);
        Assert.Equal(MergedDecision.Deny, HookOutcomeMerger.Merge([Out(decision: "deny"), Out(decision: "allow")]).Decision);
        Assert.Equal(MergedDecision.Deny, HookOutcomeMerger.Merge([Out(decision: "allow"), Out(decision: "block")]).Decision);
    }

    [Fact]
    public void NoDecisionAnywhereYieldsNone()
    {
        Assert.Equal(MergedDecision.None, HookOutcomeMerger.Merge([Out(), Out()]).Decision);
    }

    [Fact]
    public void JoinsBlockingReasonsWithABlankLineAndSkipsAllowReasons()
    {
        var m = HookOutcomeMerger.Merge([
            Out(decision: "deny", reason: "first objection"),
            Out(decision: "allow", reason: "this allow reason is NOT collected"),
            Out(decision: "block", reason: "second objection"),
        ]);
        Assert.Equal("first objection\n\nsecond objection", m.Reason);
    }

    [Fact]
    public void NoReasonWhenNothingBlocked()
    {
        Assert.Null(HookOutcomeMerger.Merge([Out(decision: "allow")]).Reason);
    }

    [Fact]
    public void SurfacesOnlyTheWinningRanksReason()
    {
        // ask 获胜时显 ask 理由；deny 压过 ask 时丢掉 ask 理由。
        var askWins = HookOutcomeMerger.Merge([
            Out(decision: "allow", reason: "allow reason — not surfaced"),
            Out(decision: "ask", reason: "needs approval"),
        ]);
        Assert.Equal(MergedDecision.Ask, askWins.Decision);
        Assert.Equal("needs approval", askWins.Reason);

        var denyWins = HookOutcomeMerger.Merge([
            Out(decision: "ask", reason: "ask reason — not surfaced once deny wins"),
            Out(decision: "deny", reason: "the real objection"),
        ]);
        Assert.Equal(MergedDecision.Deny, denyWins.Decision);
        Assert.Equal("the real objection", denyWins.Reason);
    }

    [Fact]
    public void StopIsStickyOnTheFirstContinueFalse()
    {
        var m = HookOutcomeMerger.Merge([
            Out(@continue: true),
            Out(@continue: false, stopReason: "halt now"),
            Out(@continue: false, stopReason: "second halt — ignored"),
        ]);
        Assert.True(m.Stop);
        Assert.Equal("halt now", m.StopReason);
    }

    [Fact]
    public void NoStopWhenEveryHookContinuesAndAFalseWithoutStopReasonStops()
    {
        var continuing = HookOutcomeMerger.Merge([Out(@continue: true), Out()]);
        Assert.False(continuing.Stop);
        Assert.Null(continuing.StopReason);

        var halted = HookOutcomeMerger.Merge([Out(@continue: false)]);
        Assert.True(halted.Stop);
        Assert.Null(halted.StopReason);
    }

    [Fact]
    public void CollectsContextAndSystemMessagesInHookOrderSkippingEmpties()
    {
        var m = HookOutcomeMerger.Merge([
            Out(additionalContext: "ctx-A", systemMessage: "warn-A"),
            Out(additionalContext: "", systemMessage: ""),
            Out(additionalContext: "ctx-B"),
            Out(systemMessage: "warn-B"),
        ]);
        Assert.Equal(["ctx-A", "ctx-B"], m.AdditionalContext);
        Assert.Equal(["warn-A", "warn-B"], m.SystemMessages);
    }
}
