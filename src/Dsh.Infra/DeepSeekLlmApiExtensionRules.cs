namespace Dsh.Infra;

/// <summary>DeepSeek LLM API 顶层扩展字段注册表的纯规则。</summary>
public static class DeepSeekLlmApiExtensionRules
{
    /// <summary>多Accept失败时的固定消息前缀。</summary>
    public const string AcceptanceFailureMessage = "DeepSeek LLM API extension acceptance failed";

    /// <summary>字段名必须是非空且已 trim 的字符串。</summary>
    public static bool IsValidFieldName(string? field) =>
        !string.IsNullOrEmpty(field) && field.Trim() == field;

    /// <summary>重复注册的固定消息。</summary>
    public static string DuplicateFieldMessage(string field) =>
        $"deepseek-llm-api-extensions: field \"{field}\" is already registered";

    /// <summary>首次准备失败要告警；请求已取消或该字段已告警过则保持沉默。</summary>
    public static bool ShouldWarn(bool aborted, bool alreadyWarned) => !aborted && !alreadyWarned;

    /// <summary>等所有 Accept 回调结束后再报告失败；单个失败原样抛出。</summary>
    public static async Task AcceptAllAsync(IReadOnlyList<Func<Task>> callbacks)
    {
        ArgumentNullException.ThrowIfNull(callbacks);
        var outcomes = await Task.WhenAll(callbacks.Select(async callback =>
        {
            try
            {
                await callback();
                return (Exception?)null;
            }
            catch (Exception error)
            {
                return error;
            }
        })).ConfigureAwait(false);

        var failures = outcomes.Where(static error => error is not null).Select(static error => error!).ToArray();
        if (failures.Length == 1) throw failures[0];
        if (failures.Length > 1) throw new AggregateException(AcceptanceFailureMessage, failures);
    }
}
