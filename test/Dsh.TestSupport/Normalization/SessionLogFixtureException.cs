namespace Dsh.TestSupport.Normalization;

/// <summary>会话日志 / 夹具的形状违反。</summary>
/// <remarks>
/// 上游在两个地方抛错：<c>seq-ranges.ts</c> 抛 <c>TypeError</c>，其余抛 <c>Error</c>。
/// 我们不复制这个分裂——调用方要的是"这条日志不合规"，不是"JavaScript 的哪个错误类"；
/// 但**消息文本逐字照抄**，因为上游测试断言的是消息子串。
/// </remarks>
public sealed class SessionLogFixtureException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="message">消息（与上游文本一致）。</param>
    public SessionLogFixtureException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">消息（与上游文本一致）。</param>
    /// <param name="inner">内部异常。</param>
    public SessionLogFixtureException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
