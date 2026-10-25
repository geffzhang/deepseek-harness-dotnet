namespace Dsh.Ai.Tests;

using Dsh.Ai;

/// <summary>错误词汇、分类器、渲染与归一化的行为测试。</summary>
public sealed class ErrorTests
{
    [Fact]
    public void LlmError_WhenMessageIsEmpty_ShouldThrow()
    {
        var error = Assert.Throws<ArgumentException>(() => new LlmError(string.Empty, "X"));
        Assert.Contains("message must be a non-empty string", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LlmError_WhenCodeIsEmpty_ShouldThrow()
    {
        var error = Assert.Throws<ArgumentException>(() => new LlmError("boom", string.Empty));
        Assert.Contains("code must be a non-empty string", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(99)]
    [InlineData(600)]
    [InlineData(0)]
    public void LlmError_WhenStatusIsOutsideTheHttpRange_ShouldThrow(int status)
    {
        Assert.Throws<ArgumentException>(
            () => new LlmError("boom", "X", new LlmFailure("boom", "X", Status: status)));
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(-1d)]
    public void LlmError_WhenRetryAfterIsNotPositive_ShouldThrow(double retryAfter)
    {
        Assert.Throws<ArgumentException>(
            () => new LlmError("boom", "X", new LlmFailure("boom", "X", ProviderRetryAfterMs: retryAfter)));
    }

    [Fact]
    public void LlmError_WhenRetryAfterIsNaN_ShouldThrow()
    {
        Assert.Throws<ArgumentException>(
            () => new LlmError("boom", "X", new LlmFailure("boom", "X", ProviderRetryAfterMs: double.NaN)));
    }

    [Fact]
    public void LlmError_WhenRequestIdIsEmpty_ShouldThrow()
    {
        Assert.Throws<ArgumentException>(
            () => new LlmError("boom", "X", new LlmFailure("boom", "X", RequestId: new ProviderRequestId(string.Empty))));
    }

    [Fact]
    public void LlmError_ShouldForceTheFailureToAgreeWithItsOwnMessageAndCode()
    {
        // 上游在构造函数里按 message/code 重建 failure，于是"两者不一致"这种状态不可能存在。
        var error = new LlmError("boom", "RATE_LIMIT", new LlmFailure("stale", "OTHER", Status: 429));

        Assert.Equal("boom", error.Failure.Message);
        Assert.Equal("RATE_LIMIT", error.Failure.Code);
        Assert.Equal(429, error.Failure.Status);
    }

    [Fact]
    public void LlmError_ShouldExposeTheHarnessCodeAndTheRuntimeTypeName()
    {
        var error = new LlmError("boom", LlmErrorCodes.InvalidCredential);

        Assert.Equal(LlmErrorCodes.InvalidCredential, error.Code);
        Assert.Equal(nameof(LlmError), error.Name);
        Assert.True(HarnessErrors.IsHarnessError(error));
    }

    [Fact]
    public void Normalize_WhenValueIsLlmError_ShouldCarryItsFacts()
    {
        var error = new LlmError("boom", "RATE_LIMIT", new LlmFailure("ignored", "ignored", Status: 429, ProviderRetryAfterMs: 1500));

        var failure = AdapterFailures.Normalize(error);

        Assert.Equal("boom", failure.Message);
        Assert.Equal("RATE_LIMIT", failure.Code);
        Assert.Equal(429, failure.Status);
        Assert.Equal(1500, failure.ProviderRetryAfterMs);
    }

    [Fact]
    public void Normalize_WhenValueIsAHarnessError_ShouldKeepItsCode()
    {
        var failure = AdapterFailures.Normalize(new HarnessError("boom", "NO_ADAPTER"));

        Assert.Equal("NO_ADAPTER", failure.Code);
        Assert.Equal("boom", failure.Message);
    }

    [Fact]
    public void Normalize_WhenValueIsAForeignException_ShouldFallBackToUnknown()
    {
        var failure = AdapterFailures.Normalize(new InvalidOperationException("boom"));

        // 第三方 SDK 的 code 不是我们的分类法；降级成 UNKNOWN 是**正确**的而不是损失。
        Assert.Equal(LlmErrorCodes.Unknown, failure.Code);
        Assert.Equal("boom", failure.Message);
    }

    [Fact]
    public void Normalize_WhenValueIsNotAnException_ShouldRenderItAsTheMessage()
    {
        Assert.Equal("plain string", AdapterFailures.Normalize("plain string").Message);
        Assert.Null(AdapterFailures.Normalize("plain string").RequestId);
    }

    [Fact]
    public void Normalize_WhenValueIsNull_ShouldRenderNull()
    {
        Assert.Equal("null", AdapterFailures.Normalize(null).Message);
    }

    [Fact]
    public void Normalize_WhenExceptionMessageIsEmpty_ShouldUseTheFallback()
    {
        var failure = AdapterFailures.Normalize(new SilentException());

        Assert.Equal("LLM adapter failed", failure.Message);
    }

    [Fact]
    public void RenderChain_WhenErrorIsFlat_ShouldRenderJustTheMessage()
    {
        Assert.Equal("outer", HarnessErrors.RenderChain(new InvalidOperationException("outer")));
    }

    [Fact]
    public void RenderChain_WhenCauseIsWrapped_ShouldAppendItWithAColon()
    {
        var error = new InvalidOperationException("outer", new InvalidOperationException("inner"));

        Assert.Equal("outer: inner", HarnessErrors.RenderChain(error));
    }

    [Fact]
    public void RenderChain_WhenCauseRepeatsTheWrapperMessage_ShouldNotAppendIt()
    {
        // 形如 `new HarnessError(String(value), code, { cause: value })` 的包装会把 cause
        // 原样重复一遍；再渲染一次只会增加噪声。
        var error = new InvalidOperationException("same", new InvalidOperationException("same"));

        Assert.Equal("same", HarnessErrors.RenderChain(error));
    }

    [Fact]
    public void RenderChain_WhenExceptionIsAggregate_ShouldBracketItsMembers()
    {
        var aggregate = new AggregateException(
            new InvalidOperationException("a"), new InvalidOperationException("b"));

        Assert.Equal("One or more errors occurred. (a) (b) [a; b]", HarnessErrors.RenderChain(aggregate));
    }

    [Fact]
    public void RenderChain_WhenMessageIsEmpty_ShouldFallBackToTheTypeName()
    {
        Assert.Equal(nameof(SilentException), HarnessErrors.RenderChain(new SilentException()));
    }

    [Fact]
    public void RenderChain_WhenGetterThrows_ShouldCollapseOnlyTheHostileFrame()
    {
        var error = new InvalidOperationException("outer", new HostileException());

        // 本函数喂给 UI 通知与日志，任何异常都不许逃出去。
        Assert.Equal("outer: <unrenderable value>", HarnessErrors.RenderChain(error));
    }

    [Fact]
    public void RenderChain_WhenValueIsNotAnException_ShouldRenderItDirectly()
    {
        Assert.Equal("plain", HarnessErrors.RenderChain("plain"));
        Assert.Equal("null", HarnessErrors.RenderChain(null));
    }

    [Theory]
    [InlineData("context length exceeded")]
    [InlineData("This model's maximum context length is 128000 tokens")]
    [InlineData("context_window_overflow")]
    [InlineData("The request is too large for this model's context window")]
    [InlineData("prompt is too long for the model")]
    [InlineData("input exceeds the model context length")]
    public void IsContextWindowExceededError_WhenWordingNamesTheContext_ShouldBeTrue(string detail)
    {
        Assert.True(LlmErrorClassifier.IsContextWindowExceededError(detail));
    }

    [Theory]
    [InlineData("rate limit exceeded")]
    [InlineData("invalid api key")]
    [InlineData("quota exceeded")]
    [InlineData("context")]
    public void IsContextWindowExceededError_WhenWordingDoesNotNameTheContext_ShouldBeFalse(string detail)
    {
        // "rate limit exceeded" 里也有 exceeded，所以宽松匹配会把限流误判成上下文超限，
        // 进而触发一次无用的压缩 + 重试。
        Assert.False(LlmErrorClassifier.IsContextWindowExceededError(detail));
    }

    [Theory]
    [InlineData("insufficient quota")]
    [InlineData("Insufficient balance")]
    [InlineData("quota exceeded")]
    [InlineData("usage limit reached")]
    [InlineData("you exceeded your current quota")]
    [InlineData("balance exhausted")]
    [InlineData("out of credits")]
    public void IsQuotaExceededError_WhenWordingNamesQuotaOrBalance_ShouldBeTrue(string detail)
    {
        Assert.True(LlmErrorClassifier.IsQuotaExceededError(detail));
    }

    [Theory]
    [InlineData("rate limit exceeded")]
    [InlineData("context length exceeded")]
    [InlineData("no quota field here")]
    public void IsQuotaExceededError_WhenWordingIsTransient_ShouldBeFalse(string detail)
    {
        Assert.False(LlmErrorClassifier.IsQuotaExceededError(detail));
    }

    /// <summary>消息永远是空串的异常（用来验证兜底文案）。</summary>
    private sealed class SilentException : Exception
    {
        public override string Message => string.Empty;
    }

    /// <summary>读 <see cref="Exception.Message"/> 会抛的异常。</summary>
    private sealed class HostileException : Exception
    {
        public override string Message => throw new InvalidOperationException("hostile getter");
    }
}
