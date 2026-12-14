namespace Dsh.Acp.Tests;

/// <summary>
/// 取消完成归属表：把纯规则门 <see cref="AcpCancelCompletionGate"/> 接成生产里的真信号
/// （上游 <c>inflight.cancellationDone</c> 的宿主面）。
/// </summary>
public sealed class AcpCancelCompletionRegistryTests
{
    [Fact]
    public void AnUnqueuedCancelCompletesImmediately()
    {
        var registry = new AcpCancelCompletionRegistry();
        registry.Begin("s");
        // 没有真工作要收时，上游 cancelPrompt 当场 resolve cancellationDone。
        Assert.True(registry.Cancel("s", agentWasIdle: false));
        Assert.True(registry.IsCompleted("s"));
    }

    [Fact]
    public void AnIdleStartedCancelCompletesImmediately()
    {
        var registry = new AcpCancelCompletionRegistry();
        registry.Begin("s");
        registry.MarkQueued("s");
        Assert.True(registry.Cancel("s", agentWasIdle: true));
        Assert.True(registry.IsCompleted("s"));
    }

    [Fact]
    public void ARunningCancelWaitsForTheRealIdleStatus()
    {
        var registry = new AcpCancelCompletionRegistry();
        registry.Begin("s");
        registry.MarkQueued("s");
        Assert.False(registry.Cancel("s", agentWasIdle: false));
        Assert.False(registry.IsCompleted("s"));
        Assert.False(registry.ObserveAgentStatus("s", statusIdle: false));
        Assert.False(registry.IsCompleted("s"));
        Assert.True(registry.ObserveAgentStatus("s", statusIdle: true));
        Assert.True(registry.IsCompleted("s"));
    }

    [Fact]
    public void AnIdleStatusWithoutACancelIsIgnored()
    {
        var registry = new AcpCancelCompletionRegistry();
        registry.Begin("s");
        registry.MarkQueued("s");
        Assert.False(registry.ObserveAgentStatus("s", statusIdle: true));
        Assert.False(registry.IsCompleted("s"));
    }

    [Fact]
    public void EndDropsTheEntrySoALateIdleCannotStrikeTheNextPrompt()
    {
        var registry = new AcpCancelCompletionRegistry();
        registry.Begin("s");
        registry.MarkQueued("s");
        registry.Cancel("s", agentWasIdle: false);
        registry.End("s");

        // End 若只 peek 不摘表，这条迟到的 idle 就会把上一条的取消结算掉。
        Assert.False(registry.ObserveAgentStatus("s", statusIdle: true));

        registry.Begin("s");
        registry.MarkQueued("s");
        Assert.False(registry.ObserveAgentStatus("s", statusIdle: true));
        Assert.False(registry.IsCompleted("s"));
    }

    [Fact]
    public void CancelForAnUnknownSessionIsNeverCompleted()
    {
        var registry = new AcpCancelCompletionRegistry();
        Assert.False(registry.Cancel("unknown", agentWasIdle: true));
        Assert.False(registry.ObserveAgentStatus("unknown", statusIdle: true));
        Assert.False(registry.IsCompleted("unknown"));
    }

    [Fact]
    public async Task WaitAsyncStaysPendingUntilTheIdleStatusArrives()
    {
        var registry = new AcpCancelCompletionRegistry();
        registry.Begin("s");
        registry.MarkQueued("s");
        registry.Cancel("s", agentWasIdle: false);

        var wait = registry.WaitAsync("s");
        await Task.Delay(80);
        Assert.False(wait.IsCompleted);

        registry.ObserveAgentStatus("s", statusIdle: true);
        await wait.WaitAsync(TimeSpan.FromSeconds(1));
    }
}
