namespace Dsh.Acp.Tests;

/// <summary>
/// §1061 在途 prompt 错误归属表的生命周期判据（上游 <c>inflight.agentError</c> 的宿主面）。
/// </summary>
/// <remarks>
/// 进程级判据（<see cref="AcpProcessHostTests"/>）钉真事件接线；本类专钉门的**边界状态**：
/// 未入队不认领、Take 摘表不串台、End 后迟到丢弃、错误链文本可被结算引用。
/// </remarks>
public sealed class AcpPromptErrorRegistryTests
{
    [Fact]
    public void AnErrorBeforeMarkQueuedIsNeverClaimed()
    {
        var registry = new AcpPromptErrorRegistry();
        registry.Begin("s1");

        Assert.False(registry.Observe("s1", "during admission"));
        Assert.Null(registry.Take("s1"));
    }

    [Fact]
    public void AnErrorForAnUnknownSessionIsNeverClaimed()
    {
        var registry = new AcpPromptErrorRegistry();

        Assert.False(registry.Observe("never-begun", "unrelated"));
        Assert.Null(registry.Take("never-begun"));
    }

    [Fact]
    public void AQueuedErrorIsClaimedAndTakenExactlyOnce()
    {
        var registry = new AcpPromptErrorRegistry();
        registry.Begin("s1");
        registry.MarkQueued("s1");

        Assert.True(registry.Observe("s1", "plugin pre-step failed"));
        Assert.Equal("plugin pre-step failed", registry.Take("s1"));
        // Take 已摘表：再取为 null，下一次 prompt 不会继承上一条的错误。
        Assert.Null(registry.Take("s1"));
    }

    [Fact]
    public void EndDropsTheEntrySoLateErrorsCannotStrikeTheNextPrompt()
    {
        var registry = new AcpPromptErrorRegistry();
        registry.Begin("s1");
        registry.MarkQueued("s1");
        Assert.True(registry.Observe("s1", "turn one failed"));
        registry.End("s1");

        // 下一条 prompt 从干净状态开始；上一条的错误已被 End 摘掉。
        registry.Begin("s1");
        registry.MarkQueued("s1");
        Assert.Null(registry.Take("s1"));

        // 迟到错误只认领新的一途，不带旧文本（Observe 在前、Take 在后，Take 会摘表）。
        registry.Begin("s1");
        registry.MarkQueued("s1");
        Assert.True(registry.Observe("s1", "late failure"));
        Assert.Equal("late failure", registry.Take("s1"));
    }

    [Fact]
    public void DescribeFlattensAnErrorChainToComparableText()
    {
        Assert.Equal("plugin pre-step failed", AcpPromptErrorRegistry.Describe(
            new InvalidOperationException("plugin pre-step failed")));
        Assert.Equal("first; second", AcpPromptErrorRegistry.Describe(
            new AggregateException(
                new InvalidOperationException("first"),
                new InvalidOperationException("second"))));
    }
}
