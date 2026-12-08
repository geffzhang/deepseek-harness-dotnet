namespace Dsh.Infra.Tests;

public sealed class BashLocalConfigRulesTests
{
    [Fact]
    public void T681EnvOverridesDisableColorsPagersAndInteractiveTerminal()
    {
        var env = BashLocalConfigRules.EnvOverrides;

        Assert.Equal(4, env.Count);
        Assert.Equal("1", env["NO_COLOR"]);
        Assert.Equal("dumb", env["TERM"]);
        Assert.Equal("cat", env["PAGER"]);
        Assert.Equal("cat", env["GIT_PAGER"]);
    }

    [Fact]
    public void T682DefaultsMatchUpstreamBudgets()
    {
        var defaults = BashLocalConfigRules.Defaults;

        Assert.Equal(120_000, defaults.TimeoutMs);
        Assert.Equal(600_000, defaults.MaxTimeoutMs);
        Assert.Equal(64_000, defaults.MaxOutputBytes);
        Assert.Equal(64 * 1024 * 1024, defaults.MaxSpillBytes);
        Assert.Equal(3_000, defaults.GraceMs);
    }

    [Fact]
    public void T683RejectsNonFiniteAndNonPositiveBudgetsByName()
    {
        BashLocalConfigRules.AssertServiceable(BashLocalConfigRules.Defaults);

        var zero = Assert.Throws<ArgumentException>(() =>
            BashLocalConfigRules.AssertServiceable(BashLocalConfigRules.Defaults with { TimeoutMs = 0 }));
        Assert.Contains("timeoutMs", zero.Message, StringComparison.Ordinal);
        Assert.Contains("positive finite", zero.Message, StringComparison.Ordinal);

        Assert.Throws<ArgumentException>(() =>
            BashLocalConfigRules.AssertServiceable(BashLocalConfigRules.Defaults with { MaxTimeoutMs = -1 }));
        Assert.Throws<ArgumentException>(() =>
            BashLocalConfigRules.AssertServiceable(BashLocalConfigRules.Defaults with { MaxOutputBytes = double.NaN }));
        Assert.Throws<ArgumentException>(() =>
            BashLocalConfigRules.AssertServiceable(BashLocalConfigRules.Defaults with { MaxSpillBytes = double.PositiveInfinity }));
        Assert.Throws<ArgumentException>(() =>
            BashLocalConfigRules.AssertServiceable(BashLocalConfigRules.Defaults with { GraceMs = double.NaN }));
    }

    [Fact]
    public void T684OnlyGraceMsHasTheTimerCeiling()
    {
        var atCeiling = BashLocalConfigRules.Defaults with { GraceMs = Timeouts.MaxTimerDelayMs };
        BashLocalConfigRules.AssertServiceable(atCeiling);

        var above = Assert.Throws<ArgumentException>(() =>
            BashLocalConfigRules.AssertServiceable(BashLocalConfigRules.Defaults with
            {
                GraceMs = Timeouts.MaxTimerDelayMs + 1,
            }));
        Assert.Contains("graceMs must be no greater than 2147483647", above.Message, StringComparison.Ordinal);

        // maxTimeoutMs 只有「正有限」约束，不是 setTimeout 的延迟参数。
        BashLocalConfigRules.AssertServiceable(BashLocalConfigRules.Defaults with { MaxTimeoutMs = 3_000_000_000 });
    }
}
