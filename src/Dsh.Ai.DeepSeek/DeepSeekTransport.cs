namespace Dsh.Ai.DeepSeek;

using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

/// <summary>把 HTTP 与带内 Messages 错误归一化成 provider 中立的失败（上游 <c>transport.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>分类顺序就是契约。</b> 一个 429 的响应若同时带 <c>quota exceeded</c> 措辞，
/// 它是限流还是配额耗尽，取决于先看哪一条；顺序一换，"能不能重试"这个结论就翻了。
/// 上游把那串 <c>if / else if</c> 写成一个不回头的瀑布，本仓照抄同一个顺序，
/// 并在测试里逐条钉住。
/// </para>
/// <para>
/// <b>只读三个字段。</b> <c>error.type</c> / <c>error.code</c> / <c>error.message</c>，
/// 加上两个响应头。<b>不去嗅探任意响应字段</b>：网关会往错误体里塞各种东西，
/// 而"从一段随便什么文本里找关键字"这种分类会在某个网关换文案的那天静默失效。
/// </para>
/// </remarks>
public static class DeepSeekTransport
{
    /// <summary>请求 id 的候选响应头，按上游的顺序。</summary>
    /// <remarks>
    /// 三个名字只取第一个有值的。顺序是契约：同一个响应同时带 <c>request-id</c> 与
    /// <c>x-request-id</c> 时，选错的那一个会让排障的人拿着一个查不到的 id 去找 provider。
    /// </remarks>
    private static readonly string[] RequestIdHeaders =
        ["request-id", "x-request-id", "x-deepseek-request-id"];
    /// <summary>读出有界的 Files 恢复所需的 provider 错误字段。</summary>
    /// <param name="raw">解码后的 HTTP 错误响应。</param>
    /// <returns><c>code</c>、<c>type</c>、<c>message</c> 三段文本，用空格连接；不含其它响应字段。</returns>
    public static string ProviderErrorDetail(JsonElement raw)
    {
        if (raw.ValueKind != JsonValueKind.Object
            || !raw.TryGetProperty("error", out var error)
            || error.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        var parts = new List<string>(3);
        Append(parts, error, "code");
        Append(parts, error, "type");
        Append(parts, error, "message");
        return string.Join(' ', parts);

        static void Append(List<string> parts, JsonElement error, string name)
        {
            if (error.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
            {
                parts.Add(value.GetString()!);
            }
        }
    }

    /// <summary>在不信任任意响应字段的前提下分类一次 provider 错误。</summary>
    /// <param name="raw">解码后的响应，或带内错误事件。</param>
    /// <param name="status">流开始之前发生时的 HTTP 状态。</param>
    /// <param name="headers">用于重试延迟与请求身份的响应头。</param>
    /// <returns>被运行时与重试插件消费的稳定错误。</returns>
    public static LlmError ProviderError(
        JsonElement raw,
        int? status,
        HttpResponseHeaders? headers)
    {
        var error = raw.ValueKind == JsonValueKind.Object
            && raw.TryGetProperty("error", out var errorElement)
            && errorElement.ValueKind == JsonValueKind.Object
                ? errorElement
                : default;

        var message = error.ValueKind == JsonValueKind.Object
            && error.TryGetProperty("message", out var messageElement)
            && messageElement.ValueKind == JsonValueKind.String
                ? messageElement.GetString()!
                : string.Concat(
                    "DeepSeek Messages request failed (",
                    status is null ? "stream error" : status.Value.ToString(CultureInfo.InvariantCulture),
                    ")");

        var type = String(error, "type");
        var code = String(error, "code");
        var detail = string.Concat(type, " ", code, " ", message);

        string classification;
        if (status is 401 or 403 || type is "authentication_error" or "permission_error")
        {
            classification = DeepSeekErrorCodes.Auth;
        }
        else if (LlmErrorClassifier.IsQuotaExceededError(detail) || status == 402)
        {
            classification = LlmErrorCodes.Quota;
        }
        else if (status == 429 || type is "rate_limit_error")
        {
            classification = DeepSeekErrorCodes.RateLimit;
        }
        else if (LlmErrorClassifier.IsContextWindowExceededError(detail))
        {
            classification = LlmErrorCodes.ContextWindowExceeded;
        }
        else if (status is 400 or 413 || type is "invalid_request_error")
        {
            classification = DeepSeekErrorCodes.InvalidRequest;
        }
        else if ((status is not null && status >= 500) || type is "api_error" or "overloaded_error")
        {
            classification = DeepSeekErrorCodes.Server;
        }
        else
        {
            classification = status is null
                ? DeepSeekErrorCodes.Server
                : DeepSeekErrorCodes.Http(status.Value);
        }

        var retryAfter = RetryAfter(headers);
        var requestId = RequestId(headers);
        return new LlmError(message, classification, new LlmFailure(
            message,
            classification,
            status,
            retryAfter,
            requestId));
    }

    private static string String(JsonElement error, string name) =>
        error.ValueKind == JsonValueKind.Object
        && error.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : string.Empty;

    /// <summary>把 <c>retry-after</c> 换算成毫秒延迟。</summary>
    /// <param name="headers">响应头。</param>
    /// <returns>合法的正延迟；不可得时 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// 两种写法：纯数字表示**秒**（可以是小数），其余按 HTTP 日期解析。
    /// 上游用 <c>/^\d+(?:\.\d+)?$/</c> 判第一种——注意它不接受符号、不接受
    /// <c>1e3</c>、不接受空白；本仓用同一形状的显式扫描。
    /// </para>
    /// <para>
    /// <b>只保留"正且有限"的值。</b> 一个已经过去的日期会算出负数，
    /// 而 <see cref="LlmError"/> 的构造期校验会因此抛异常——把一次"网关给了一个
    /// 已经过期的 retry-after"变成一次构造失败，显然不是想要的结局。
    /// </para>
    /// </remarks>
    private static double? RetryAfter(HttpResponseHeaders? headers)
    {
        if (headers is null || !headers.TryGetValues("retry-after", out var values))
        {
            return null;
        }

        var raw = values.FirstOrDefault();
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        double delay;
        if (IsUnsignedDecimal(raw))
        {
            delay = double.Parse(raw, CultureInfo.InvariantCulture) * 1000d;
        }
        else if (TryParseRetryDate(raw, out var when))
        {
            delay = (when - DateTimeOffset.UtcNow).TotalMilliseconds;
        }
        else
        {
            return null;
        }

        return double.IsFinite(delay) && delay > 0 ? delay : null;
    }

    /// <summary>可接受的 <c>retry-after</c> 日期格式。</summary>
    /// <remarks>
    /// <para>
    /// 只有两种：HTTP-date（RFC 1123）与 ISO 8601 往返格式。
    /// </para>
    /// <para>
    /// <b>不能用 <see cref="DateTimeOffset.TryParse(string, out DateTimeOffset)"/> 那种宽松解析。</b>
    /// 它会把 <c>" 1"</c> 读成"本月 1 号"、把 <c>"3"</c> 读成"某月 3 号"，
    /// 于是"一个不认识的 retry-after"变成"一个真实的（可能已过去的）日期"。
    /// 上游是 JS，<c>Date.parse(" 1")</c> 给 NaN，也就是**没有延迟**；
    /// 宽松解析在这一格上与它分歧，而分歧的表现是"重试延迟莫名其妙变成了几百毫秒"。
    /// </para>
    /// </remarks>
    private static bool TryParseRetryDate(string raw, out DateTimeOffset when) =>
        DateTimeOffset.TryParseExact(
            raw,
            ["R", "o"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out when);

    private static bool IsUnsignedDecimal(string value)
    {
        var seenDot = false;
        var seenDigit = false;
        for (var index = 0; index < value.Length; index++)
        {
            var c = value[index];
            if (c is >= '0' and <= '9')
            {
                seenDigit = true;
                continue;
            }

            if (c == '.' && !seenDot)
            {
                seenDot = true;
                continue;
            }

            return false;
        }

        return seenDigit;
    }

    private static ProviderRequestId? RequestId(HttpResponseHeaders? headers)
    {
        if (headers is null)
        {
            return null;
        }

        foreach (var name in RequestIdHeaders)
        {
            if (headers.TryGetValues(name, out var values))
            {
                var raw = values.FirstOrDefault();
                if (!string.IsNullOrEmpty(raw))
                {
                    return new ProviderRequestId(raw);
                }
            }
        }

        return null;
    }
}
