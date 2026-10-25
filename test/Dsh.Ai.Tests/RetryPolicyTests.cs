namespace Dsh.Ai.Tests;

/// <summary>重试策略的解析与三处量子校验。</summary>
public sealed class RetryPolicyTests
{
    private const string Path = "llm: provider \"deepseek\" retryPolicy";

    [Fact]
    public void Resolve_WhenConfigIsOmitted_ShouldUseTheNormalDefaults()
    {
        var policy = Assert.IsType<ResolvedNormalRetryPolicy>(RetryPolicies.Resolve(null, Path));

        Assert.Equal("normal", policy.Mode);
        Assert.Equal(RetryPolicies.DefaultMaxRetries, policy.MaxRetries);
        Assert.Equal(
            new[] { "EMPTY_RESPONSE", "RATE_LIMIT", "SERVER", "TIMEOUT", "TRANSPORT" },
            policy.RetryableCodes.ToArray());
        Assert.Equal(500d, policy.Backoff.InitialDelayMs);
        Assert.Equal(10_000d, policy.Backoff.MaxDelayMs);
        Assert.Equal(0.1d, policy.Backoff.JitterRatio);
    }

    [Fact]
    public void Resolve_ShouldKeepExplicitNormalValues()
    {
        var policy = Assert.IsType<ResolvedNormalRetryPolicy>(RetryPolicies.Resolve(
            new NormalRetryPolicyConfig
            {
                MaxRetries = 2,
                RetryableCodes = ["RATE_LIMIT"],
                Backoff = new BackoffConfig
                {
                    InitialDelayMs = 100,
                    MaxDelayMs = 2_000,
                    JitterRatio = 0,
                },
            },
            Path));

        Assert.Equal(2L, policy.MaxRetries);
        Assert.Equal(new[] { "RATE_LIMIT" }, policy.RetryableCodes.ToArray());
        Assert.Equal(100d, policy.Backoff.InitialDelayMs);
        Assert.Equal(0d, policy.Backoff.JitterRatio);
    }

    [Fact]
    public void Resolve_ShouldCopyTheCallersCodeList()
    {
        var codes = new List<string> { "RATE_LIMIT" };
        var policy = Assert.IsType<ResolvedNormalRetryPolicy>(RetryPolicies.Resolve(
            new NormalRetryPolicyConfig { RetryableCodes = codes },
            Path));

        codes.Add("SERVER");

        // 策略是"注册时捕获"的：调用方之后改了配置里那个列表，捕获的那份不能跟着变。
        Assert.Single(policy.RetryableCodes);
    }

    [Fact]
    public void Resolve_WhenModeIsAlways_ShouldDropTheNormalOnlyFields()
    {
        var policy = Assert.IsType<ResolvedAlwaysRetryPolicy>(RetryPolicies.Resolve(
            new AlwaysRetryPolicyConfig { Backoff = new BackoffConfig { InitialDelayMs = 1 } },
            Path));

        Assert.Equal("always", policy.Mode);
        Assert.Equal(1d, policy.Backoff.InitialDelayMs);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(9_007_199_254_740_992L)]
    public void Resolve_WhenMaxRetriesIsNotANonNegativeSafeInteger_ShouldReject(long maxRetries)
    {
        var error = Assert.Throws<ArgumentException>(() => RetryPolicies.Resolve(
            new NormalRetryPolicyConfig { MaxRetries = maxRetries },
            Path));

        Assert.StartsWith($"{Path}.maxRetries must be a non-negative safe integer", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_WhenRetryableCodesIsEmpty_ShouldReject()
    {
        var error = Assert.Throws<ArgumentException>(() => RetryPolicies.Resolve(
            new NormalRetryPolicyConfig { RetryableCodes = [] },
            Path));

        Assert.StartsWith($"{Path}.retryableCodes must not be empty", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void Resolve_WhenACodeIsEmpty_ShouldReject(string? code)
    {
        var error = Assert.Throws<ArgumentException>(() => RetryPolicies.Resolve(
            new NormalRetryPolicyConfig { RetryableCodes = [code!] },
            Path));

        Assert.StartsWith(
            $"{Path}.retryableCodes must contain only non-empty strings",
            error.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_WhenCodesRepeat_ShouldReject()
    {
        var error = Assert.Throws<ArgumentException>(() => RetryPolicies.Resolve(
            new NormalRetryPolicyConfig { RetryableCodes = ["SERVER", "SERVER"] },
            Path));

        Assert.StartsWith($"{Path}.retryableCodes must not contain duplicates", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(-1d)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(2_147_483_648d)]
    public void Resolve_WhenInitialDelayIsOutOfRange_ShouldReject(double initialDelayMs)
    {
        var error = Assert.Throws<ArgumentException>(() => RetryPolicies.Resolve(
            new NormalRetryPolicyConfig { Backoff = new BackoffConfig { InitialDelayMs = initialDelayMs } },
            Path));

        Assert.StartsWith(
            $"{Path}.backoff.initialDelayMs must be a positive finite number no greater than 2147483647",
            error.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_WhenMaxDelayIsOutOfRange_ShouldReject()
    {
        var error = Assert.Throws<ArgumentException>(() => RetryPolicies.Resolve(
            new NormalRetryPolicyConfig { Backoff = new BackoffConfig { MaxDelayMs = 0 } },
            Path));

        Assert.StartsWith($"{Path}.backoff.maxDelayMs", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_WhenInitialDelayExceedsMaxDelay_ShouldReject()
    {
        var error = Assert.Throws<ArgumentException>(() => RetryPolicies.Resolve(
            new NormalRetryPolicyConfig
            {
                Backoff = new BackoffConfig { InitialDelayMs = 5_000, MaxDelayMs = 1_000 },
            },
            Path));

        Assert.StartsWith(
            $"{Path}.backoff.initialDelayMs must be less than or equal to maxDelayMs",
            error.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    [InlineData(double.NaN)]
    public void Resolve_WhenJitterIsOutOfRange_ShouldReject(double jitterRatio)
    {
        var error = Assert.Throws<ArgumentException>(() => RetryPolicies.Resolve(
            new NormalRetryPolicyConfig { Backoff = new BackoffConfig { JitterRatio = jitterRatio } },
            Path));

        Assert.StartsWith($"{Path}.backoff.jitterRatio must be between 0 and 1", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_WhenTheModeIsUnknown_ShouldReject()
    {
        // 抽象记录在本程序集外可以被继承（B4 若加第三种模式会走到这里）。
        var error = Assert.Throws<ArgumentException>(
            () => RetryPolicies.Resolve(new UnknownPolicy(), Path));

        Assert.StartsWith($"{Path}.mode must be \"normal\" or \"always\"", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_ShouldPrefixEveryDiagnosticWithTheOwningPath()
    {
        var error = Assert.Throws<ArgumentException>(() => RetryPolicies.Resolve(
            new NormalRetryPolicyConfig { MaxRetries = -1 },
            Path));

        Assert.Contains(Path, error.Message, StringComparison.Ordinal);
    }

    private sealed record UnknownPolicy : RetryPolicyConfig
    {
        public override string Mode => "someday";
    }
}
