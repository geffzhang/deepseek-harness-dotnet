namespace Dsh.Ai.DeepSeek.Tests;

using System.Net;
using System.Text.Json;

/// <summary>错误分类的顺序、重试延迟与请求身份的提取。</summary>
public sealed class TransportTests
{
    private static LlmError Classify(
        int? status,
        string errorJson = "{}",
        HttpResponseMessage? response = null)
    {
        using var document = JsonDocument.Parse(errorJson);
        return DeepSeekTransport.ProviderError(
            document.RootElement.Clone(),
            status,
            response?.Headers);
    }

    private static HttpResponseMessage Headers(params (string Name, string Value)[] values)
    {
        var response = new HttpResponseMessage();
        foreach (var (name, value) in values)
        {
            response.Headers.TryAddWithoutValidation(name, value);
        }

        return response;
    }

    [Theory]
    [InlineData(401, "{}", DeepSeekErrorCodes.Auth)]
    [InlineData(403, "{}", DeepSeekErrorCodes.Auth)]
    [InlineData(402, "{}", LlmErrorCodes.Quota)]
    [InlineData(429, "{}", DeepSeekErrorCodes.RateLimit)]
    [InlineData(400, "{}", DeepSeekErrorCodes.InvalidRequest)]
    [InlineData(413, "{}", DeepSeekErrorCodes.InvalidRequest)]
    [InlineData(404, "{}", "HTTP_404")]
    [InlineData(500, "{}", DeepSeekErrorCodes.Server)]
    [InlineData(503, "{}", DeepSeekErrorCodes.Server)]
    public void Classify_MapsStatus(int status, string error, string expected)
    {
        Assert.Equal(expected, Classify(status, error).Code);
    }

    [Theory]
    [InlineData("{\"error\":{\"type\":\"authentication_error\"}}", DeepSeekErrorCodes.Auth)]
    [InlineData("{\"error\":{\"type\":\"permission_error\"}}", DeepSeekErrorCodes.Auth)]
    [InlineData("{\"error\":{\"type\":\"rate_limit_error\"}}", DeepSeekErrorCodes.RateLimit)]
    [InlineData("{\"error\":{\"type\":\"invalid_request_error\"}}", DeepSeekErrorCodes.InvalidRequest)]
    [InlineData("{\"error\":{\"type\":\"api_error\"}}", DeepSeekErrorCodes.Server)]
    [InlineData("{\"error\":{\"type\":\"overloaded_error\"}}", DeepSeekErrorCodes.Server)]
    public void Classify_MapsErrorType(string error, string expected)
    {
        Assert.Equal(expected, Classify(null, error).Code);
    }

    [Fact]
    public void Classify_TreatsMissingStatusAndKindAsServer()
    {
        Assert.Equal(DeepSeekErrorCodes.Server, Classify(null).Code);
    }

    [Fact]
    public void Classify_PrefersQuotaWordingOverRateLimitStatus()
    {
        // 分类顺序是契约：配额耗尽必须先于 429 判定，否则一次"余额用完"会被当成限流重试。
        var error = Classify(429, "{\"error\":{\"message\":\"insufficient quota\"}}");

        Assert.Equal(LlmErrorCodes.Quota, error.Code);
    }

    [Fact]
    public void Classify_PrefersContextWordingOverInvalidRequestStatus()
    {
        var error = Classify(400, "{\"error\":{\"message\":\"prompt is too long for this context window\"}}");

        Assert.Equal(LlmErrorCodes.ContextWindowExceeded, error.Code);
    }

    [Fact]
    public void Classify_FallsBackToStatusMessage()
    {
        Assert.Equal("DeepSeek Messages request failed (500)", Classify(500).Message);
        Assert.Equal("DeepSeek Messages request failed (stream error)", Classify(null).Message);
    }

    [Fact]
    public void Classify_UsesProviderMessage()
    {
        Assert.Equal("boom", Classify(500, "{\"error\":{\"message\":\"boom\"}}").Message);
    }

    [Fact]
    public void Classify_RecordsStatus()
    {
        Assert.Equal(429, Classify(429, "{\"error\":{\"message\":\"x\"}}").Failure.Status);
        Assert.Null(Classify(null).Failure.Status);
    }

    [Fact]
    public void Classify_ReadsRetryAfterSeconds()
    {
        using var response = Headers(("retry-after", "2"));
        var error = Classify(429, "{}", response);

        Assert.Equal(2000d, error.Failure.ProviderRetryAfterMs);
    }

    [Fact]
    public void Classify_ReadsFractionalRetryAfterSeconds()
    {
        using var response = Headers(("retry-after", "1.5"));
        var error = Classify(429, "{}", response);

        Assert.Equal(1500d, error.Failure.ProviderRetryAfterMs);
    }

    [Fact]
    public void Classify_ReadsRetryAfterAsHttpDate()
    {
        var when = DateTimeOffset.UtcNow.AddSeconds(30);
        using var response = Headers(("retry-after", when.ToString("R")));
        var error = Classify(429, "{}", response);

        var delay = Assert.IsType<double>(error.Failure.ProviderRetryAfterMs);
        Assert.InRange(delay, 20_000d, 40_000d);
    }

    [Fact]
    public void Classify_IgnoresPastRetryAfterDate()
    {
        // 已经过去的日期会算出负数；`LlmError` 的校验会因此抛异常，所以必须在这里丢掉。
        using var response = Headers(("retry-after", DateTimeOffset.UtcNow.AddMinutes(-5).ToString("R")));
        var error = Classify(429, "{}", response);

        Assert.Null(error.Failure.ProviderRetryAfterMs);
    }

    // 注意：`" 1"` 这种带前导空格的形状这里测不到——.NET 的响应头会把首尾空白规范化掉，
    // 于是它到这一层时已经是 `"1"`（一个合法的秒数）。要钉住"宽松解析不许多认"这条，
    // 得直接测 `DeepSeekTransport` 内部的日期解析，而它是私有实现细节；
    // 这里只覆盖经头传得进来的形状。
    [Theory]
    [InlineData("soon")]
    [InlineData("-1")]
    [InlineData("1e3")]
    [InlineData("Jan 5")]
    [InlineData("")]
    public void Classify_IgnoresUnparseableRetryAfter(string value)
    {
        using var response = Headers(("retry-after", value));
        var error = Classify(429, "{}", response);

        Assert.Null(error.Failure.ProviderRetryAfterMs);
    }

    [Fact]
    public void Classify_PrefersRequestIdHeaderInDeclaredOrder()
    {
        using var response = Headers(
            ("x-deepseek-request-id", "third"),
            ("x-request-id", "second"),
            ("request-id", "first"));

        Assert.Equal("first", Classify(500, "{}", response).Failure.RequestId?.Value);
    }

    [Fact]
    public void Classify_FallsBackToDeepSeekRequestId()
    {
        using var response = Headers(("x-deepseek-request-id", "only"));

        Assert.Equal("only", Classify(500, "{}", response).Failure.RequestId?.Value);
    }

    [Fact]
    public void Classify_OmitsRequestIdWhenAbsent()
    {
        Assert.Null(Classify(500).Failure.RequestId);
    }

    [Theory]
    [InlineData("{}", "")]
    [InlineData("{\"error\":{}}", "")]
    [InlineData("{\"error\":{\"type\":\"t\",\"code\":\"c\",\"message\":\"m\"}}", "c t m")]
    [InlineData("{\"error\":{\"message\":\"m\",\"type\":\"t\"}}", "t m")]
    public void ProviderErrorDetail_JoinsOnlyStringFields(string raw, string expected)
    {
        using var document = JsonDocument.Parse(raw);

        Assert.Equal(expected, DeepSeekTransport.ProviderErrorDetail(document.RootElement));
    }

    [Fact]
    public void ProviderErrorDetail_ReturnsEmptyForNonObject()
    {
        using var document = JsonDocument.Parse("[1,2]");

        Assert.Equal(string.Empty, DeepSeekTransport.ProviderErrorDetail(document.RootElement));
    }

    [Fact]
    public void Http_FormatsStatus()
    {
        Assert.Equal("HTTP_418", DeepSeekErrorCodes.Http(418));
    }

    [Fact]
    public void ErrorCodes_MatchRetryPolicyLiterals()
    {
        // 字面量必须与默认可重试清单里的那一批一致，否则"可重试"这条规则会静默失效。
        Assert.Contains(DeepSeekErrorCodes.RateLimit, RetryPolicies.DefaultRetryableCodes);
        Assert.Contains(DeepSeekErrorCodes.Server, RetryPolicies.DefaultRetryableCodes);
        Assert.Contains(DeepSeekErrorCodes.Timeout, RetryPolicies.DefaultRetryableCodes);
        Assert.Contains(DeepSeekErrorCodes.Transport, RetryPolicies.DefaultRetryableCodes);
        Assert.DoesNotContain(DeepSeekErrorCodes.MalformedResponse, RetryPolicies.DefaultRetryableCodes);
        Assert.DoesNotContain(DeepSeekErrorCodes.InvalidRequest, RetryPolicies.DefaultRetryableCodes);
    }

    [Fact]
    public void HttpStatusCode_IsPreservedOnFailure()
    {
        var error = Classify((int)HttpStatusCode.TooManyRequests, "{\"error\":{\"message\":\"x\"}}");

        Assert.Equal(429, error.Failure.Status);
    }
}
