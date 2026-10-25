namespace Dsh.Ai.Retry.Tests;

/// <summary>执行器配置校验：两条错误消息是用户在配置文件里看到的全部信息。</summary>
/// <remarks>
/// <b>措辞是契约。</b> 这条校验唯一的存在理由是"把本该写在 provider 下的
/// <c>retryPolicy</c> 写到执行器这一层时，用户能被告知它属于谁"。
/// 换成"配置不合法"就什么也没告诉他。
/// </remarks>
public sealed class RetryExecutorConfigTests
{
    [Fact]
    public void Validate_AcceptsAnEmptyConfiguration() =>
        RetryExecutorConfig.Validate([]);

    [Fact]
    public void Validate_PointsRetryPolicyAtTheProvider()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            RetryExecutorConfig.Validate(["retryPolicy"]));

        Assert.Equal(
            "llm-retry: retryPolicy belongs under each provider configuration",
            error.Message);
    }

    [Fact]
    public void Validate_NamesTheUnknownKey()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            RetryExecutorConfig.Validate(["maxRetry"]));

        Assert.Equal("llm-retry: unknown key \"maxRetry\"", error.Message);
    }

    /// <summary>
    /// 只看**第一个**键：写错 <c>retryPolicy</c> 的位置是最常见的错，
    /// 它应该优先于"未知键"被报出来，即使配置里还有别的错。
    /// </summary>
    [Fact]
    public void Validate_ReportsOnlyTheFirstKey()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            RetryExecutorConfig.Validate(["retryPolicy", "maxRetry"]));

        Assert.Contains("belongs under each provider", error.Message, StringComparison.Ordinal);
    }
}
