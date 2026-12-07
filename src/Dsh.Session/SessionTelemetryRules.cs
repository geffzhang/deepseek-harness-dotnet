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

    private static bool TryNumber(JsonValue value, out double number)
    {
        if (value.TryGetValue<double>(out number)) return true;
        if (value.TryGetValue<long>(out var longValue)) { number = longValue; return true; }
        if (value.TryGetValue<int>(out var intValue)) { number = intValue; return true; }
        number = 0;
        return false;
    }
}
