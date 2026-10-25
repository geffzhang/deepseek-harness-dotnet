namespace Dsh.Cordis;

using Dsh.Schema;

/// <summary>配置校验失败。</summary>
/// <remarks>
/// <para>
/// <b>这一条属于 cordis，不属于 schema 库。</b> 上游的 <c>ValidationError</c> 定义在
/// <c>vendor/cordis/src/fiber.ts</c>，不在 schemastery 里——因为"把多条问题拼成一段人读文本"
/// 是框架对<b>插件作者</b>的交代，schema 库只负责说清"哪个字段出了什么错"。
/// </para>
/// <para>
/// 消息格式与上游逐字一致：
/// </para>
/// <code>
/// invalid config:
///   - &lt;message&gt; (at &lt;path 用点连接&gt;)
/// </code>
/// <para>
/// 路径为空的那条不带 <c>(at …)</c>。这段文本会被端到端测试整段比对，所以不能"稍微好看一点"。
/// </para>
/// <para>
/// <b>注意它会同时出现两遍路径</b>，因为 <c>message</c> 自己已经带了 <c>$.port</c> 前缀：
/// <c>  - $.port expected number but got abc (at port)</c>。看着重复，但这是上游的真实输出。
/// 想"去重"的人先去看 <c>SchemaValidationException</c> 的注释。
/// </para>
/// <para>
/// <b>实际上永远只有一行。</b> schemastery 的 <c>validate</c> 在第一个失败处就抛，
/// 没有"收集全部错误"的路径。多行是 standard-schema 契约允许、而上游实现用不到的能力。
/// </para>
/// </remarks>
public sealed class ValidationException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="issues">校验问题。</param>
    public ValidationException(IReadOnlyList<ConfigIssue> issues)
        : base(BuildMessage(issues)) => Issues = issues;

    /// <summary>校验问题。</summary>
    public IReadOnlyList<ConfigIssue> Issues { get; }

    private static string BuildMessage(IReadOnlyList<ConfigIssue> issues)
    {
        var builder = new System.Text.StringBuilder("invalid config:");

        foreach (var issue in issues)
        {
            builder.Append("\n  - ").Append(issue.Message);
            if (issue.Path is { Count: > 0 } path)
            {
                builder.Append(" (at ")
                    .Append(string.Join('.', path))
                    .Append(')');
            }
        }

        return builder.ToString();
    }
}
