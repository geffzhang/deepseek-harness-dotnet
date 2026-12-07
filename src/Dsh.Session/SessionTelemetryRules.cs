namespace Dsh.Session;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>OTel 会话共享策略。</summary>
public enum SessionTelemetryMode
{
    /// <summary>只在用户显式反馈时上传。</summary>
    FeedbackOnly,

    /// <summary>完全不上传。</summary>
    Disabled,
}

/// <summary>反馈授权与模式解析的纯规则。</summary>
public static class SessionTelemetryRules
{
    /// <summary>默认策略是 feedback-only。</summary>
    public const SessionTelemetryMode DefaultMode = SessionTelemetryMode.FeedbackOnly;

    /// <summary>缺省的 SDK 完整停机等待上限。</summary>
    public const int DefaultShutdownTimeoutMillis = 3000;

    /// <summary>Node 定时器上限，也是本协议允许的最大停机等待。</summary>
    public const int MaxTimerDelayMillis = 2_147_483_647;

    /// <summary>
    /// 只有本会话在继承点之后的显式反馈才授权重放；fork 继承的事件不算。
    /// </summary>
    public static bool IsFeedback(long inheritedEventCount, JsonObject envelope, string sessionId)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(sessionId);

        if (envelope["seq"] is JsonValue seq
            && TryNumber(seq, out var number)
            && number < inheritedEventCount)
        {
            return false;
        }

        if (envelope["type"] is not JsonValue type
            || type.GetValueKind() != JsonValueKind.String)
        {
            return false;
        }

        return type.GetValue<string>() switch
        {
            "feedback/record" => true,
            "feedback/message-put" or "feedback/message-delete" =>
                envelope["data"] is JsonObject data
                && data["sessionId"] is JsonValue owner
                && owner.GetValueKind() == JsonValueKind.String
                && owner.GetValue<string>() == sessionId,
            _ => false,
        };
    }

    /// <summary>缺省给 feedback-only；未知字面量直接拒绝。</summary>
    public static SessionTelemetryMode ResolveMode(string? mode) => mode switch
    {
        null => DefaultMode,
        "FEEDBACK_ONLY" => SessionTelemetryMode.FeedbackOnly,
        "DISABLED" => SessionTelemetryMode.Disabled,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), $"session-telemetry-otel: unsupported mode \"{mode}\""),
    };

    /// <summary>把内部模式映射到与后端无关的共享口径。</summary>
    public static string SharingStatusFor(SessionTelemetryMode mode) => mode switch
    {
        SessionTelemetryMode.FeedbackOnly => "feedback-only",
        SessionTelemetryMode.Disabled => "disabled",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), $"session-telemetry-otel: unsupported mode \"{mode}\""),
    };

    /// <summary>DISABLED 不读任何 transport 配置；上传模式缺省等待 3000ms。</summary>
    public static int ShutdownTimeoutFor(SessionTelemetryMode mode, int? shutdownTimeoutMillis) =>
        (int)ShutdownTimeoutMillisFor(mode, shutdownTimeoutMillis);

    /// <summary>校验用的宽类型版本，能表达超过定时器上限的非法值。</summary>
    public static long ShutdownTimeoutMillisFor(SessionTelemetryMode mode, long? shutdownTimeoutMillis) =>
        mode == SessionTelemetryMode.Disabled || shutdownTimeoutMillis is null
            ? DefaultShutdownTimeoutMillis
            : shutdownTimeoutMillis.Value;

    /// <summary>验证上传配置；DISABLED 直接返回，不读任何 transport 项。</summary>
    public static void ValidateUploadConfig(
        SessionTelemetryMode mode,
        string? url,
        int? maxExportBatchSize,
        long? shutdownTimeoutMillis)
    {
        if (mode == SessionTelemetryMode.Disabled) return;
        if (string.IsNullOrEmpty(url))
        {
            throw new ArgumentException(
                "session-telemetry-otel: exporter.url is required (the full OTLP logs endpoint)");
        }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed))
        {
            throw new ArgumentException($"session-telemetry-otel: exporter.url is not a valid URL: \"{url}\"");
        }
        if (parsed.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException($"session-telemetry-otel: exporter.url must be http(s), got {parsed.Scheme}");
        }
        if (maxExportBatchSize is < 1)
        {
            throw new ArgumentException(
                $"session-telemetry-otel: processor.maxExportBatchSize must be a positive integer, got {maxExportBatchSize}");
        }
        var shutdown = ShutdownTimeoutMillisFor(mode, shutdownTimeoutMillis);
        if (shutdown <= 0 || shutdown > MaxTimerDelayMillis)
        {
            throw new ArgumentException(
                $"session-telemetry-otel: shutdownTimeoutMillis must be a positive finite number no greater than {MaxTimerDelayMillis}, got {shutdown}");
        }
    }

    /// <summary>把 Service Definition 的三级词汇映射到 OTel SeverityNumber。</summary>
    public static int SeverityNumber(string severity) => severity switch
    {
        "info" => 9,
        "warn" => 13,
        "error" => 17,
        _ => throw new ArgumentOutOfRangeException(nameof(severity), $"session-telemetry-otel: unsupported severity \"{severity}\""),
    };

    private static bool TryNumber(JsonValue value, out double number)
    {
        if (value.TryGetValue<double>(out number)) return true;
        if (value.TryGetValue<long>(out var longValue)) { number = longValue; return true; }
        if (value.TryGetValue<int>(out var intValue)) { number = intValue; return true; }
        number = 0;
        return false;
    }
}
