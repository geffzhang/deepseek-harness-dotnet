namespace Dsh.TestSupport.Json;

/// <summary>JSON 解析失败。</summary>
/// <remarks>
/// 上游的归一化用 <c>JSON.parse</c>，非法 JSON 会抛——这是刻意的"协议 stdout 纯净性检查"
/// （<c>normalizeStdout</c> 的 XML 注释原话）。本类型保留这个行为，并且**带上行号**：
/// 上游抛的是 V8 的消息，我们给不出同样的文本，那就给更有用的东西。
/// </remarks>
public sealed class JsonParseException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="message">消息。</param>
    /// <param name="lineNumber">1 起始的行号；未知为 <see langword="null"/>。</param>
    /// <param name="inner">内部异常。</param>
    public JsonParseException(string message, int? lineNumber = null, Exception? inner = null)
        : base(lineNumber is null ? message : $"{message} (line {lineNumber})", inner)
        => LineNumber = lineNumber;

    /// <summary>1 起始的行号；未知为 <see langword="null"/>。</summary>
    public int? LineNumber { get; }
}
