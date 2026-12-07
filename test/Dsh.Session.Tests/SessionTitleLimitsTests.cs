namespace Dsh.Session.Tests;

public sealed class SessionTitleLimitsTests
{
    private static SessionTitleLimits Config() => new(8, 64, 256);

    [Fact]
    public void T433ANullConfigurationIsRejected()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => SessionTitleConfig.Validate(null));

        Assert.Contains("configuration is required", error.Message);
    }

    [Fact]
    public void T434NonPositiveLimitsAreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionTitleConfig.Validate(Config() with { FallbackMaxWords = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionTitleConfig.Validate(Config() with { FallbackMaxBytes = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionTitleConfig.Validate(Config() with { MaxTitleBytes = 0 }));
    }

    [Fact]
    public void T435FractionalLimitsAreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionTitleConfig.Validate(Config() with { FallbackMaxWords = 1.5 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionTitleConfig.Validate(Config() with { FallbackMaxBytes = 0.5 }));
    }

    [Fact]
    public void T436FallbackByteCapCannotExceedAcceptedTitleCap()
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(
            () => SessionTitleConfig.Validate(Config() with { FallbackMaxBytes = 81, MaxTitleBytes = 80 }));

        Assert.Contains("fallbackMaxBytes must not exceed maxTitleBytes", error.Message);
        Assert.Equal(new SessionTitleBudgets(8, 80, 80), SessionTitleConfig.Validate(Config() with { FallbackMaxBytes = 80, MaxTitleBytes = 80 }));
    }
}
