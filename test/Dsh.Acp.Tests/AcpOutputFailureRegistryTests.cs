namespace Dsh.Acp.Tests;

/// <summary>
/// §1064 输出失败归属表的生命周期判据：回合号门、首错 ??=、Take/End 摘表防串台。
/// </summary>
public sealed class AcpOutputFailureRegistryTests
{
    [Fact]
    public void AFailureWithNoActiveTurnIsNeverClaimed()
    {
        var registry = new AcpOutputFailureRegistry();
        registry.Begin("s");

        Assert.False(registry.Observe("s", 7, null, "boom"));
        Assert.Null(registry.Error("s"));
    }

    [Fact]
    public void TheMatchingTurnFailureIsClaimed()
    {
        var registry = new AcpOutputFailureRegistry();
        registry.Begin("s");

        Assert.True(registry.Observe("s", 7, 7, "boom"));
        Assert.Equal("boom", registry.Error("s"));
    }

    [Fact]
    public void AFailureFromAnotherTurnIsNeverClaimed()
    {
        var registry = new AcpOutputFailureRegistry();
        registry.Begin("s");

        Assert.False(registry.Observe("s", 8, 7, "boom"));
        Assert.Null(registry.Error("s"));
    }

    [Fact]
    public void TheFirstFailureWinsAndLaterOnesDoNotOverwrite()
    {
        var registry = new AcpOutputFailureRegistry();
        registry.Begin("s");

        Assert.True(registry.Observe("s", 7, 7, "first"));
        Assert.True(registry.Observe("s", 7, 7, "second"));
        Assert.Equal("first", registry.Error("s"));
    }

    [Fact]
    public void UnknownSessionsAreNeverClaimedOrSettled()
    {
        var registry = new AcpOutputFailureRegistry();

        Assert.False(registry.Observe("unknown", 7, 7, "boom"));
        Assert.Null(registry.Take("unknown"));
        Assert.False(registry.IsTracking("unknown"));
    }

    [Fact]
    public void TakeRemovesTheEntrySoALateFailureCannotStrikeTheNextPrompt()
    {
        var registry = new AcpOutputFailureRegistry();
        registry.Begin("s");
        Assert.True(registry.Observe("s", 7, 7, "boom"));

        Assert.Equal("boom", registry.Take("s"));
        Assert.Null(registry.Take("s"));

        // 摘表后、下一条 Begin 之前的迟到失败没有归属表可写——先钉这一点，
        // 否则紧跟的 Begin 造出新 entry 会让"迟到不串台"变成假绿（§1062 M7 同形）。
        Assert.False(registry.Observe("s", 7, 7, "late"));
        registry.Begin("s");
        Assert.Null(registry.Error("s"));
    }

    [Fact]
    public void EndDropsTheEntrySoALateFailureCannotBeRecorded()
    {
        var registry = new AcpOutputFailureRegistry();
        registry.Begin("s");
        Assert.True(registry.IsTracking("s"));

        registry.End("s");
        Assert.False(registry.IsTracking("s"));
        Assert.False(registry.Observe("s", 7, 7, "late"));
        Assert.Null(registry.Error("s"));
    }
}
