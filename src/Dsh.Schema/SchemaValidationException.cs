namespace Dsh.Schema;

/// <summary>校验失败（上游 <c>schemastery</c> 的 <c>ValidationError</c>）。</summary>
/// <remarks>
/// <para>
/// <b>消息里自带路径，这一点必须照抄。</b> 上游的构造函数把 <paramref name="options"/> 的
/// <c>path</c> 拼成 <c>$.a[0].b</c> 前缀，再拼一句人话：
/// </para>
/// <code>
/// $.port expected number but got abc     ← 嵌套字段
/// expected number but got abc            ← 根级字段（不拼 $）
/// </code>
/// <para>
/// 于是框架侧那条 <c>invalid config:</c> 里会出现**两遍**路径：
/// <c>  - $.port expected number but got abc (at port)</c>。
/// 看起来像 bug，但它是上游的真实行为，判据⑤要的就是逐字一致——"稍微好看一点"会让对照失效。
/// </para>
/// <para>
/// 为什么自建而不是复用 <c>Dsh.Cordis.ValidationException</c>：那是<b>聚合后</b>的人读消息
/// （<c>invalid config:</c> 加多行），本类型是<b>单点</b>校验失败的原始错误，两者生命周期不同——
/// 前者在 fiber 加载路径上，后者在 schema 递归里。
/// </para>
/// </remarks>
public sealed class SchemaValidationException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="message">不含路径的描述。</param>
    /// <param name="options">当时的校验选项（提供路径）。</param>
    public SchemaValidationException(string message, ValidationOptions? options = null)
        : base(WithPathPrefix(message, options)) => Options = options;

    /// <summary>当时的校验选项。</summary>
    public ValidationOptions? Options { get; }

    /// <summary>结构化的路径（<c>Options.Path</c> 的便捷读法）。</summary>
    public IReadOnlyList<object> Path => Options?.Path ?? [];

    private static string WithPathPrefix(string message, ValidationOptions? options)
    {
        var prefix = new System.Text.StringBuilder("$");

        foreach (var segment in options?.Path ?? [])
        {
            switch (segment)
            {
                case string text:
                    prefix.Append('.').Append(text);
                    break;
                case int index:
                    prefix.Append('[').Append(index.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(']');
                    break;
                default:
                    // 上游这里还有 symbol 分支（`[Symbol(x)]`）。C# 里没有 symbol，也不该有——
                    // 路径段的合法取值只有"对象键"和"数组下标"两种，别的一律是上游内部的泄漏。
                    prefix.Append('[').Append(segment).Append(']');
                    break;
            }
        }

        var head = prefix.ToString();
        return head == "$" ? message : head + " " + message;
    }
}
