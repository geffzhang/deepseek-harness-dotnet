namespace Dsh.Acp.Tests;

/// <summary>
/// close 的失败聚合（上游 <c>session.ts:449-476</c>）。
/// </summary>
public sealed class AcpTeardownFailuresTests
{
    [Fact]
    public void T188NoFailureClosesCleanly()
    {
        var outcome = AcpTeardownFailures.Combine([]);

        Assert.False(outcome.HasFailure);
        Assert.Equal(0, outcome.Count);
        Assert.Null(outcome.Message);
    }

    [Fact]
    public void T189ASingleFailureIsRethrownVerbatim()
    {
        var outcome = AcpTeardownFailures.Combine(["ACP session activity drain failed"]);

        Assert.True(outcome.HasFailure);
        Assert.Equal(1, outcome.Count);
        Assert.Equal("ACP session activity drain failed", outcome.Message);
    }

    [Fact]
    public void T190MultipleFailuresAreAggregatedInOrder()
    {
        var outcome = AcpTeardownFailures.Combine([
            "ACP session activity drain failed",
            "subagent teardown failed",
            "ACP session persistence flush failed",
        ]);

        Assert.Equal(3, outcome.Count);
        Assert.Equal(
            "ACP session teardown failed: ACP session activity drain failed; "
            + "subagent teardown failed; ACP session persistence flush failed",
            outcome.Message);
    }

    [Fact]
    public void T191CombiningDoesNotReorderOrDropFailures()
    {
        string[] failures = ["first", "second"];

        var outcome = AcpTeardownFailures.Combine(failures);

        Assert.Equal(["first", "second"], failures);
        Assert.Equal("ACP session teardown failed: first; second", outcome.Message);
    }
}
