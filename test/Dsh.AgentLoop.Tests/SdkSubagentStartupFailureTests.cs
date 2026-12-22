namespace Dsh.AgentLoop.Tests;

using Dsh.Sdk.Client;
using Dsh.Sdk.Protocol;

/// <summary>
/// SDK 子代理启动回滚安全事实聚合（上游
/// <c>subagent-dsh-sdk/tests/subagent-dsh-sdk.spec.ts</c> 的
/// 「aggregates safe initialize and shutdown facts when startup rollback fails」、
/// 「reports only safe shutdown facts when cancelled startup rollback fails」
/// 与「keeps an initialize failure authoritative when a later abort flag is already set」）。
/// </summary>
public sealed class SdkSubagentStartupFailureTests
{
    private const string InitSafe =
        "subagent-dsh-sdk: Subagent failure (provider: DSH SDK; stage: initialize; category: protocol)";

    private const string ShutdownSafe =
        "subagent-dsh-sdk: Subagent failure (provider: DSH SDK; stage: shutdown; category: unknown)";

    [Fact]
    public void T2610SingleStartupRejectionKeepsItsClassifiedSafeFact()
    {
        var raw = new SdkProtocolException("initialize leaked /private/path/SECRET_TOKEN");
        var reported = new List<Exception>();
        var failure = SdkSubagentOutcome.StartupFailure(raw, reported.Add);

        var typed = Assert.IsType<SdkSubagentFailure>(failure);
        Assert.Equal(SdkFailureStage.Initialize, typed.Stage);
        Assert.Equal(SdkFailureCategory.Protocol, typed.Category);
        Assert.Same(raw, typed.InnerException);
        Assert.Equal(InitSafe, typed.Message);
        Assert.Equal([raw], reported);
    }

    [Fact]
    public void T2611StartupRollbackFailureAggregatesInitializeAndShutdownWithoutLeakingRawText()
    {
        var initRaw = new SdkProtocolException("initialize leaked /private/path/SECRET_TOKEN");
        var cleanupRaw = new InvalidOperationException("shutdown leaked /private/path/SECRET_TOKEN");
        var reported = new List<Exception>();

        var failure = SdkSubagentOutcome.StartupFailure(
            new AggregateException(initRaw, cleanupRaw), reported.Add);

        var aggregate = Assert.IsType<SdkSubagentAggregateFailure>(failure);
        Assert.Equal($"{InitSafe}; {ShutdownSafe}", aggregate.Message);
        Assert.DoesNotContain("SECRET_TOKEN", aggregate.Message);
        Assert.DoesNotContain("/private/path", aggregate.Message);
        Assert.Equal([initRaw, cleanupRaw], reported);
        Assert.Equal(2, aggregate.InnerExceptions.Count);
        var init = Assert.IsType<SdkSubagentFailure>(aggregate.InnerExceptions[0]);
        var shutdown = Assert.IsType<SdkSubagentFailure>(aggregate.InnerExceptions[1]);
        Assert.Equal(SdkFailureStage.Initialize, init.Stage);
        Assert.Equal(SdkFailureCategory.Protocol, init.Category);
        Assert.Same(initRaw, init.InnerException);
        Assert.Equal(SdkFailureStage.Shutdown, shutdown.Stage);
        Assert.Equal(SdkFailureCategory.Unknown, shutdown.Category);
        Assert.Same(cleanupRaw, shutdown.InnerException);
    }

    [Fact]
    public void T2612CancelledStartupRollbackFailureReportsOnlyTheShutdownFact()
    {
        var cleanupRaw = new InvalidOperationException("cancelled shutdown leaked SECRET_TOKEN");
        var reported = new List<Exception>();

        var failure = SdkSubagentOutcome.CancelledStartupRollbackFailure(cleanupRaw, reported.Add);

        var aggregate = Assert.IsType<SdkSubagentAggregateFailure>(failure);
        Assert.Single(aggregate.InnerExceptions);
        Assert.Equal(ShutdownSafe, aggregate.Message);
        Assert.DoesNotContain("SECRET_TOKEN", aggregate.Message);
        Assert.Equal([cleanupRaw], reported);
        var shutdown = Assert.IsType<SdkSubagentFailure>(aggregate.InnerExceptions[0]);
        Assert.Equal(SdkFailureStage.Shutdown, shutdown.Stage);
        Assert.Equal(SdkFailureCategory.Unknown, shutdown.Category);
        Assert.Same(cleanupRaw, shutdown.InnerException);
    }

    [Fact]
    public void T2613AThrowingHostErrorSinkCannotReplaceTheSafeFailure()
    {
        var raw = new SdkProtocolException("scripted initialize rejection /private/path/SECRET_TOKEN");
        var sinkCalls = 0;
        void Sink(Exception _)
        {
            sinkCalls += 1;
            throw new InvalidOperationException("host diagnostic logging exploded");
        }

        var single = SdkSubagentOutcome.StartupFailure(raw, Sink);
        Assert.Equal(InitSafe, Assert.IsType<SdkSubagentFailure>(single).Message);

        var aggregate = SdkSubagentOutcome.StartupFailure(
            new AggregateException(raw, new JsonRpcResponseError(-32000, "cleanup SECRET_TOKEN")), Sink);
        Assert.Equal($"{InitSafe}; {ShutdownSafe}", Assert.IsType<SdkSubagentAggregateFailure>(aggregate).Message);
        Assert.Equal(3, sinkCalls);

        var cancelled = SdkSubagentOutcome.CancelledStartupRollbackFailure(raw, Sink);
        Assert.Equal(ShutdownSafe, Assert.IsType<SdkSubagentAggregateFailure>(cancelled).Message);
        Assert.Equal(4, sinkCalls);
    }
}
