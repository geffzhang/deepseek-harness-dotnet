namespace Dsh.Session;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>校验后的 first-prompt 标题 provider 配置。</summary>
public sealed record SessionTitleFirstPromptConfig(
    int TargetWords,
    int TargetCjkCharacters,
    int MaxInputBytes,
    int MaxOutputTokens,
    long TimeoutMs,
    string? Provider,
    string? Model);

/// <summary>first-prompt provider 的直接构造配置门禁。</summary>
public static class SessionTitleFirstPromptConfigRules
{
    private const long MaxTimerDelayMs = 2_147_483_647;
    private static readonly HashSet<string> AllowedKeys =
    [
        "targetWords", "targetCjkCharacters", "maxInputBytes",
        "maxOutputTokens", "timeoutMs", "provider", "model",
    ];

    /// <summary>未知键、非正整数上限、超时越界、provider/model 不成对都拒绝。</summary>
    public static SessionTitleFirstPromptConfig Validate(JsonObject? config)
    {
        if (config is null)
            throw new ArgumentException("session-title-llm: configuration is required", nameof(config));

        foreach (var key in config.Select(entry => entry.Key))
        {
            if (!AllowedKeys.Contains(key))
                throw new ArgumentException($"session-title-llm: unknown config key \"{key}\"", nameof(config));
        }

        var targetWords = PositiveInteger(config, "targetWords");
        var targetCjk = PositiveInteger(config, "targetCjkCharacters");
        var maxInput = PositiveInteger(config, "maxInputBytes");
        var maxOutput = PositiveInteger(config, "maxOutputTokens");
        var timeout = PositiveInteger(config, "timeoutMs");
        if (timeout > MaxTimerDelayMs)
            throw new ArgumentOutOfRangeException(nameof(config),
                $"session-title-llm: timeoutMs must not exceed {MaxTimerDelayMs}");

        var provider = OptionalString(config, "provider");
        var model = OptionalString(config, "model");
        if ((provider is null) != (model is null))
            throw new ArgumentException("session-title-llm: provider and model must be supplied together", nameof(config));

        return new SessionTitleFirstPromptConfig(
            (int)targetWords, (int)targetCjk, (int)maxInput, (int)maxOutput, timeout, provider, model);
    }

    private static long PositiveInteger(JsonObject config, string name)
    {
        if (!config.TryGetPropertyValue(name, out var node)
            || node is not JsonValue value
            || value.GetValueKind() != JsonValueKind.Number
            || !TryNumber(value, out var number)
            || !double.IsFinite(number)
            || number <= 0
            || Math.Floor(number) != number)
        {
            throw new ArgumentOutOfRangeException(name, $"session-title-llm: {name} must be a positive integer");
        }
        return (long)number;
    }

    private static bool TryNumber(JsonValue value, out double number)
    {
        if (value.TryGetValue<double>(out number)) return true;
        if (value.TryGetValue<long>(out var longValue)) { number = longValue; return true; }
        if (value.TryGetValue<int>(out var intValue)) { number = intValue; return true; }
        number = 0;
        return false;
    }

    private static string? OptionalString(JsonObject config, string name)
    {
        if (!config.TryGetPropertyValue(name, out var node) || node is null) return null;
        if (node is not JsonValue value
            || value.GetValueKind() != JsonValueKind.String
            || value.GetValue<string>() is not { Length: > 0 } text)
        {
            throw new ArgumentException(
                "session-title-llm: provider and model overrides must be non-empty strings", nameof(config));
        }
        return text;
    }
}
