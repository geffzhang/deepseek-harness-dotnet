namespace Dsh.AgentLoop.Tests;

using System.Text;
using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 跨进程子代理的共享结算面（上游 <c>out-of-process.ts</c> 的 <c>settleRunResult</c> ＋
/// <c>subprocessRunHandle</c> 词表层）：「永不 reject」折叠与「幂等 dispose」发布契约。
/// </summary>
/// <remarks>
/// <b>§1215 收敛背景：</b> 本仓四家 run driver 曾把 fold 各自内联，取消语义漂移
/// （dispose 在飞回合的结算结局三家三样；T3085/T3106 据此改判为 <see cref="SubagentStopReason.Aborted"/>）。
/// 收敛后契约只有一份，本文件直呼 <see cref="SubagentRunSettlement"/> 钉每条分支；
/// 四家 driver 的真链路回归由各自 DriverTests 承担。
/// </remarks>
public sealed class SubagentRunSettlementTests
{
    /// <summary>未取消时 provider 产出按原样通过，且成功路径与失败路径共用同一诊断字节上限。</summary>
    [Fact]
    public async Task T3333SuccessfulAttemptAppliesTheSameDiagnosticLimitWhenCancellationHasNotSettled()
    {
        var oversized = new string('权', SubagentDiagnostics.MaxBytes);
        var exact = new string('x', SubagentDiagnostics.MaxBytes);

        var truncated = await SubagentRunSettlement.SettleAsync(
            () => Task.FromResult(new SubagentResult(
                [new TextBlock("answer")], SubagentStopReason.Completed, null, oversized)),
            () => [new TextBlock("unused")],
            () => throw new InvalidOperationException("collectDiagnostic must not run on success"),
            () => false,
            (_, _) => throw new InvalidOperationException("sink must not run on success"),
            () => { });
        var unchanged = await SubagentRunSettlement.SettleAsync(
            () => Task.FromResult(new SubagentResult([], SubagentStopReason.Error, null, exact)),
            () => [new TextBlock("unused")],
            () => throw new InvalidOperationException("collectDiagnostic must not run on success"),
            () => false,
            (_, _) => throw new InvalidOperationException("sink must not run on success"),
            () => { });

        Assert.Equal(SubagentStopReason.Completed, truncated.StopReason);
        Assert.Equal("answer", Assert.IsType<TextBlock>(Assert.Single(truncated.Output)).Text);
        Assert.EndsWith(SubagentDiagnostics.TruncationSuffix, truncated.Diagnostic);
        Assert.True(Encoding.UTF8.GetByteCount(truncated.Diagnostic!) <= SubagentDiagnostics.MaxBytes);
        Assert.Equal(exact, unchanged.Diagnostic);
        Assert.Equal(SubagentStopReason.Error, unchanged.StopReason);
    }

    /// <summary>尝试完成但取消已本地结算 ⇒ aborted＋输出快照；provider 的终局被丢弃。</summary>
    [Fact]
    public async Task T3334CancelledAfterAttemptSettlesAbortedWithCollectedOutput()
    {
        var result = await SubagentRunSettlement.SettleAsync(
            () => Task.FromResult(new SubagentResult(
                [new TextBlock("late answer")], SubagentStopReason.Completed)),
            () => [new TextBlock("partial")],
            () => null,
            () => true,
            (_, _) => throw new InvalidOperationException("sink must not run when cancellation owns settlement"),
            () => { });

        Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
        Assert.Equal("partial", Assert.IsType<TextBlock>(Assert.Single(result.Output)).Text);
        Assert.Null(result.Diagnostic);
    }

    /// <summary>失败折叠为 error：异常原样进诊断槽，诊断截到 4096 UTF-8 字节。</summary>
    [Fact]
    public async Task T3335FailureFlattensToErrorThroughContainedSinkWithLimitedDiagnostic()
    {
        var failure = new InvalidOperationException("transport died");
        (Exception? Seen, SubagentStopReason Reason) sink = default;
        var result = await SubagentRunSettlement.SettleAsync(
            () => throw failure,
            () => [],
            () => new string('权', SubagentDiagnostics.MaxBytes),
            () => false,
            (error, reason) => sink = (error, reason),
            () => { });

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Same(failure, sink.Seen);
        Assert.Equal(SubagentStopReason.Error, sink.Reason);
        Assert.NotNull(result.Diagnostic);
        Assert.True(Encoding.UTF8.GetByteCount(result.Diagnostic!) <= SubagentDiagnostics.MaxBytes);
        Assert.EndsWith(SubagentDiagnostics.TruncationSuffix, result.Diagnostic);
    }

    /// <summary>宿主诊断槽抛出被容纳——槽不能把 run 结果变成拒绝。</summary>
    [Fact]
    public async Task T3336SinkThrowCannotRejectTheRunResult()
    {
        var result = await SubagentRunSettlement.SettleAsync(
            () => throw new InvalidOperationException("transport died"),
            () => [],
            () => "safe detail",
            () => false,
            (_, _) => throw new InvalidOperationException("host sink exploded"),
            () => { });

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Equal("safe detail", result.Diagnostic);
    }

    /// <summary>取消到达时排队中的拒绝同样折叠为 aborted：不碰槽、不用诊断。</summary>
    [Fact]
    public async Task T3337FailureAfterCancellationSettlesAbortedWithoutTouchingTheSink()
    {
        var result = await SubagentRunSettlement.SettleAsync(
            () => throw new InvalidOperationException("transport died while cancelling"),
            () => [new TextBlock("partial")],
            () => throw new InvalidOperationException("diagnostic must not run when cancellation owns settlement"),
            () => true,
            (_, _) => throw new InvalidOperationException("sink must not run when cancellation owns settlement"),
            () => { });

        Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
        Assert.Equal("partial", Assert.IsType<TextBlock>(Assert.Single(result.Output)).Text);
        Assert.Null(result.Diagnostic);
    }

    /// <summary>abort 监听在结算的每条路径上都被移除（成功、取消获胜、失败折叠）。</summary>
    [Fact]
    public async Task T3338SettlementRemovesTheAbortListenerOnEveryPath()
    {
        var removed = 0;
        await SubagentRunSettlement.SettleAsync(
            () => Task.FromResult(new SubagentResult([], SubagentStopReason.Completed)),
            () => [], () => null, () => false, null, () => removed += 1);
        await SubagentRunSettlement.SettleAsync(
            () => Task.FromResult(new SubagentResult([], SubagentStopReason.Completed)),
            () => [], () => null, () => true, null, () => removed += 1);
        await SubagentRunSettlement.SettleAsync(
            () => throw new InvalidOperationException("transport died"),
            () => [], () => null, () => false, null, () => removed += 1);

        Assert.Equal(3, removed);
    }

    /// <summary>dispose 的顺序契约：移除监听→结算本地取消→拆卸；拆卸只执行一次。</summary>
    [Fact]
    public async Task T3339RunHandleDisposeRemovesListenerThenCancelsThenTearsDownExactlyOnce()
    {
        var order = new List<string>();
        var handle = SubagentRunSettlement.RunHandle(
            new SessionId("run-3339"),
            Task.FromResult(new SubagentResult([], SubagentStopReason.Completed)),
            () => order.Add("remove-listener"),
            () => order.Add("request-cancel"),
            async () =>
            {
                await Task.Yield();
                order.Add("teardown");
            });

        await handle.DisposeAsync();
        await handle.DisposeAsync();

        Assert.Equal(["remove-listener", "request-cancel", "teardown"], order);
    }
}
