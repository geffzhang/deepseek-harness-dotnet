namespace Dsh.Ai;

/// <summary>把适配器边界上抛出的值归一化成可序列化的失败事实。</summary>
/// <remarks>
/// <para>
/// <b>为什么必须在边界归一化：</b> 适配器抛出的是"provider 的异常"（带 HTTP 状态、
/// 带 SDK 自定义类型、带不可序列化的内部状态）。这些都不能进会话日志——
/// 日志要能跨进程、跨版本读回来。归一化之后只剩六个字段，每一个都可 JSON 化。
/// </para>
/// <para>
/// <b>上游为什么要做"跨包副本"判定：</b> 它注释写"Cross-package copies preserve own data
/// but not class identity"——同一个包被装了两份时，异常是 A 副本的类、<c>instanceof</c>
/// 判 B 副本的类会失败。C# 里对应的是"跨 <c>AssemblyLoadContext</c> 的同名类型"，
/// 但本仓不存在这条路径（单 ALC、无插件加载程序集），所以那个
/// "既要 <c>failure</c> 数据自洽、又要 <c>code</c> 相同才信任"的双重判定
/// **在本仓退化成一次类型判断**。
/// </para>
/// <para>
/// <b>也不做反射读 <c>failure</c> 字段。</b> 上游按自有属性描述符读，本仓若照抄就要
/// 反射找属性——trim 之后那条路会静默读不到，只在发布版复现（<c>C022</c> 的同族问题）。
/// 用 <see cref="LlmError"/> 的显式属性表达同一件事：只有我们自己的错误类型才携带事实，
/// 第三方 SDK 的异常一律降到 <c>UNKNOWN</c>。这个降级是**正确的**：
/// 它们的 <c>code</c> 不是我们的分类法。
/// </para>
/// </remarks>
public static class AdapterFailures
{
    /// <summary>把一个适配器抛出的值归一化成 provider 中立事实。</summary>
    /// <param name="value">适配器派发或迭代期间抛出的任意值。</param>
    /// <returns>适合放进终态 <c>finish</c> chunk 的不可变事实。</returns>
    public static LlmFailure Normalize(object? value)
    {
        var error = value as Exception ?? new HarnessError(ThrownMessage(value), LlmErrorCodes.Unknown);

        if (error is LlmError llmError)
        {
            return llmError.Failure;
        }

        return new LlmFailure(ErrorMessage(error), HarnessErrorCode(error));
    }

    /// <summary>渲染一个非异常抛出值，且不让恶意的 <c>ToString</c> 逃出归一化。</summary>
    private static string ThrownMessage(object? value)
    {
        try
        {
            var message = value switch
            {
                null => "null",
                string text => text,
                _ => value.ToString() ?? string.Empty,
            };

            return message.Length > 0 ? message : "LLM adapter failed";
        }
        catch (Exception)
        {
            return "LLM adapter failed";
        }
    }

    /// <summary>读一个异常的 <c>Message</c>，且不让 getter 替换掉主失败。</summary>
    private static string ErrorMessage(Exception error)
    {
        try
        {
            return error.Message.Length > 0 ? error.Message : "LLM adapter failed";
        }
        catch (Exception)
        {
            // 下面的兜底保证"序列化的失败"与原始异常同时存在。
            return "LLM adapter failed";
        }
    }

    /// <summary>只信任 harness 自己的码；第三方 SDK 的码不是我们的分类法。</summary>
    private static string HarnessErrorCode(Exception error) =>
        error is HarnessError harnessError ? harnessError.Code : LlmErrorCodes.Unknown;
}
