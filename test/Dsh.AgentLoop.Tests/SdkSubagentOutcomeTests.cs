namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Sdk.Client;
using Dsh.Sdk.Protocol;
using Dsh.Session;

/// <summary>
/// SDK 子代理安全诊断与终局映射（上游
/// <c>subagent-dsh-sdk/tests/subagent-dsh-sdk.spec.ts</c> 的 <c>describe('sdkChildOutcome')</c>
/// 与固定安全诊断判据族）。
/// </summary>
/// <remarks>
/// <b>为什么只落纯函数格：</b> 上游同文件的其余判据要真子进程、stdio JSON-RPC、信号与进程树；
/// 安全诊断与终局映射是那些判据共同依赖的纯事实层，先把它钉住，原始异常与 stderr 不进模型可见文案。
/// </remarks>
public sealed class SdkSubagentOutcomeTests
{
    private const string ChildError =
        "Subagent failure (provider: DSH SDK; stage: session-run; category: child-error)";

    private const string ChildDisposed =
        "Subagent failure (provider: DSH SDK; stage: session-run; category: child-disposed)";

    private const string MissingTerminal =
        "Subagent failure (provider: DSH SDK; stage: session-run; category: missing-terminal)";

    private const string ChildUnknown =
        "Subagent failure (provider: DSH SDK; stage: session-run; category: child-unknown)";

    [Fact]
    public void T2605KnownTurnEndReasonsMapOnceWithoutLeakingRawErrors()
    {
        Assert.Equal(
            new SdkChildOutcome(SubagentStopReason.Completed, null),
            SdkSubagentOutcome.ChildOutcome(new CompletedTurnEnd()));
        Assert.Equal(
            new SdkChildOutcome(SubagentStopReason.MaxTokens, null),
            SdkSubagentOutcome.ChildOutcome(new MaxTokensTurnEnd()));
        Assert.Equal(
            new SdkChildOutcome(SubagentStopReason.Aborted, null),
            SdkSubagentOutcome.ChildOutcome(new AbortedTurnEnd(new UserAgentCancel())));
        Assert.Equal(
            new SdkChildOutcome(SubagentStopReason.Aborted, ChildDisposed),
            SdkSubagentOutcome.ChildOutcome(new AbortedTurnEnd(new DisposedAgentCancel())));
        Assert.Equal(
            new SdkChildOutcome(SubagentStopReason.Refusal, null),
            SdkSubagentOutcome.ChildOutcome(new BlockedTurnEnd()));
        Assert.Equal(
            new SdkChildOutcome(SubagentStopReason.Error, ChildError),
            SdkSubagentOutcome.ChildOutcome(
                new ErrorTurnEnd(new LlmFailure("/private/path/SECRET_TOKEN", "UNKNOWN"))));
        Assert.Equal(
            new SdkChildOutcome(SubagentStopReason.Error, null),
            SdkSubagentOutcome.ChildOutcome(new InterruptedTurnEnd()));
    }

    [Fact]
    public void T2606AbsentOrUnknownTerminalReasonMapsToFixedSafeDiagnostic()
    {
        Assert.Equal(
            new SdkChildOutcome(SubagentStopReason.Error, MissingTerminal),
            SdkSubagentOutcome.ChildOutcome(null));
        Assert.Equal(
            new SdkChildOutcome(SubagentStopReason.Error, ChildUnknown),
            SdkSubagentOutcome.ChildOutcome(new ForkedTurnEnd()));
    }

    [Fact]
    public void T2607FailureDiagnosticExposesOnlyProviderStageAndCategoryAndPreservesCause()
    {
        var cause = new InvalidOperationException("/private/path/SECRET_TOKEN");
        var failure = SdkSubagentFailure.ConfigurationFailure(cause);

        Assert.Equal(SdkFailureStage.Initialize, failure.Stage);
        Assert.Equal(SdkFailureCategory.Configuration, failure.Category);
        Assert.Same(cause, failure.InnerException);
        Assert.Equal(
            "subagent-dsh-sdk: Subagent failure (provider: DSH SDK; stage: initialize; category: configuration)",
            failure.Message);
        Assert.DoesNotContain("SECRET_TOKEN", failure.Message);
        Assert.DoesNotContain("/private/path", failure.Message);
        Assert.Equal(
            "Subagent failure (provider: DSH SDK; stage: shutdown; category: protocol)",
            SdkSubagentFailure.FailureDiagnostic(
                SdkFailureStage.Shutdown, SdkFailureCategory.Protocol));
    }

    [Fact]
    public void T2608ClassificationUsesOnlyExceptionTypesNotMessages()
    {
        var secret = "leaked stderr tail /private/path/SECRET_TOKEN";
        var transport = SdkSubagentFailure.Classify(
            new SdkTransportClosedException(secret), SdkFailureStage.SessionRun);
        var protocol = SdkSubagentFailure.Classify(
            new SdkProtocolException(secret), SdkFailureStage.Initialize);
        var rpc = SdkSubagentFailure.Classify(
            new JsonRpcResponseError(-32000, secret), SdkFailureStage.Shutdown);
        var unknown = SdkSubagentFailure.Classify(
            new InvalidOperationException(secret), SdkFailureStage.SessionRun);

        Assert.Equal(SdkFailureCategory.Transport, transport.Category);
        Assert.Equal(SdkFailureCategory.Protocol, protocol.Category);
        Assert.Equal(SdkFailureCategory.Protocol, rpc.Category);
        Assert.Equal(SdkFailureCategory.Unknown, unknown.Category);
        Assert.Equal(SdkFailureStage.SessionRun, transport.Stage);
        Assert.Equal(SdkFailureStage.Initialize, protocol.Stage);
        Assert.Equal(SdkFailureStage.Shutdown, rpc.Stage);
        foreach (var failure in new[] { transport, protocol, rpc, unknown })
        {
            Assert.DoesNotContain("SECRET_TOKEN", failure.Message);
            Assert.DoesNotContain("/private/path", failure.Message);
        }
    }

    [Fact]
    public void T2609EveryFailureDiagnosticIsBuiltFromTheSameFixedVocabulary()
    {
        Assert.Equal(
            "Subagent failure (provider: DSH SDK; stage: session-run; category: child-disposed)",
            SdkSubagentFailure.FailureDiagnostic(
                SdkFailureStage.SessionRun, SdkFailureCategory.ChildDisposed));
        Assert.Equal(
            "Subagent failure (provider: DSH SDK; stage: session-run; category: missing-terminal)",
            SdkSubagentFailure.FailureDiagnostic(
                SdkFailureStage.SessionRun, SdkFailureCategory.MissingTerminal));
        Assert.Equal(
            "Subagent failure (provider: DSH SDK; stage: session-run; category: child-unknown)",
            SdkSubagentFailure.FailureDiagnostic(
                SdkFailureStage.SessionRun, SdkFailureCategory.ChildUnknown));
        Assert.Equal(
            "Subagent failure (provider: DSH SDK; stage: initialize; category: transport)",
            SdkSubagentFailure.Classify(
                new SdkTransportClosedException("secret"), SdkFailureStage.Initialize).Message
                ["subagent-dsh-sdk: ".Length..]);
    }
}
