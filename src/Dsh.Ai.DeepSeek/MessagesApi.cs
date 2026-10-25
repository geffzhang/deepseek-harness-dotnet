namespace Dsh.Ai.DeepSeek;

/// <summary>DeepSeek Messages 端点与请求头策略（上游 <c>messages-api.ts</c>）。</summary>
public static class MessagesApi
{
    /// <summary>会话中途 <c>tool_addition</c> / <c>tool_removal</c> 块必须显式开启。</summary>
    /// <remarks>
    /// 这个 beta 值出现在出站 <c>anthropic-beta</c> 头里，**只在消息里真的含工具变更块时**
    /// 才发送。无条件发送会让每一轮纯对话都把一个用不到的能力挂上，
    /// 而无条件不发送会让一次工具变更请求被端点按"未知块类型"拒掉。
    /// </remarks>
    public const string ToolChangesBeta = "mid-conversation-tool-changes-2026-07-01";

    /// <summary>把配置的端点根解析成 Messages 资源所在的根，不重复已经写明的版本段。</summary>
    /// <param name="baseUrl">已验证的端点根。</param>
    /// <returns>其后接 <c>/messages</c> 的根。</returns>
    /// <exception cref="UriFormatException"><paramref name="baseUrl"/> 不是绝对 URI。</exception>
    /// <remarks>
    /// <para>
    /// 三件事按顺序发生：去掉尾部斜杠 → 看路径是否已经以 <c>/v1</c> 结尾 → 没有就补上。
    /// </para>
    /// <para>
    /// <b>为什么"去掉尾部斜杠"必须在解析之前：</b> 配置面允许用户填 <c>https://host/v1/</c>，
    /// 而 <see cref="Uri.AbsolutePath"/> 会把它规范化成 <c>/v1/</c>，那样
    /// <c>EndsWith("/v1")</c> 不成立，于是拼出 <c>https://host/v1//v1</c>。
    /// 上游先 trim 就是为了这个。
    /// </para>
    /// <para>
    /// <b>为什么用 <see cref="Uri"/> 而不是直接看字符串结尾：</b> 字符串
    /// <c>https://host/v1?x=y</c> 的结尾不是 <c>/v1</c>，但它的**路径**是。
    /// 直接看字符串会把查询串里的字符算进路径判断，进而把 <c>/v1</c> 再补一遍。
    /// </para>
    /// </remarks>
    public static string MessagesApiRoot(string baseUrl)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);

        var trimmed = baseUrl.TrimEnd('/');
        var path = new Uri(trimmed).AbsolutePath;
        return path.EndsWith("/v1", StringComparison.Ordinal) ? trimmed : trimmed + "/v1";
    }

    /// <summary>拼出完整的 Messages 资源地址。</summary>
    /// <param name="baseUrl">已验证的端点根。</param>
    /// <returns>形如 <c>https://host/v1/messages</c> 的地址。</returns>
    public static string MessagesUrl(string baseUrl) => MessagesApiRoot(baseUrl) + "/messages";
}
