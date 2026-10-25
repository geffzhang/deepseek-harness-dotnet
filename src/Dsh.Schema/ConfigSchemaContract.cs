namespace Dsh.Schema;

/// <summary>一条配置校验问题（standard-schema 的 <c>Issue</c> 等价物）。</summary>
/// <param name="Message">问题描述。</param>
/// <param name="Path">出问题的字段路径；根级问题为空。</param>
/// <remarks>
/// <para>
/// <b>形状 <c>{path, message}</c> 是契约</b>（判据⑤）。上游把它交给 standard-schema 的
/// <c>~standard.validate</c> 返回，再由 cordis 拼成一条聚合消息。之所以不直接拼字符串：
/// 调用方需要<b>结构化</b>路径才能把错误标到配置界面的某个输入框上，字符串做不到这件事。
/// </para>
/// <para>
/// <b>它与 <c>Dsh.Cordis.ValidationException</c> 的分工要说清</b>：本类型只描述"哪个字段出了什么错"，
/// 不认识"插件"；把多条问题拼成 <c>invalid config:</c> 那段人读文本是框架的事，归 cordis。
/// 上游也是这么切的（`schemastery` 不 import `cordis`）。
/// </para>
/// </remarks>
public sealed record ConfigIssue(string Message, IReadOnlyList<object>? Path = null);

/// <summary>配置校验结果。</summary>
/// <param name="Value">校验并规范化后的值；有问题时为 <see langword="null"/>（无意义）。</param>
/// <param name="Issues">问题列表；为空表示通过。</param>
public sealed record ConfigValidationResult(object? Value, IReadOnlyList<ConfigIssue>? Issues = null)
{
    /// <summary>通过。</summary>
    /// <param name="value">规范化后的值。</param>
    /// <returns>结果。</returns>
    public static ConfigValidationResult Ok(object? value) => new(value);

    /// <summary>失败。</summary>
    /// <param name="issues">问题列表。</param>
    /// <returns>结果。</returns>
    public static ConfigValidationResult Invalid(params ConfigIssue[] issues) => new(null, issues);
}

/// <summary>插件配置的校验器（schemastery 的接口面）。</summary>
/// <remarks>
/// <para>
/// <b>只留一个同步方法。</b> 上游的 standard-schema 契约允许异步，cordis 遇到异步结果会直接抛
/// <c>Async config validation is not supported</c>——因为配置解析发生在 fiber 加载的同步路径上，
/// 异步会把它变成两阶段提交。这里用类型签名直接排除异步，而不是留一个永远抛异常的运行时分支。
/// 差别登记在 <c>C039</c>。
/// </para>
/// <para>
/// <b>为什么它住在 <c>Dsh.Schema</c> 而不是 <c>Dsh.Cordis</c>：</b>上游把这份契约放在
/// <c>@standard-schema/spec</c> 这个独立的 spec 包里，两侧都只依赖它。本仓不为一页接口单开一个项目，
/// 于是放进低一层的 <c>Dsh.Schema</c>，让依赖方向保持 <c>Dsh.Schema</c> ← <c>Dsh.Cordis</c>。
/// 反过来（schema 库引用插件内核）会把通用校验库绑死在 fiber 上。
/// </para>
/// </remarks>
public interface IConfigSchema
{
    /// <summary>校验并规范化。</summary>
    /// <param name="value">原始配置。</param>
    /// <returns>结果。</returns>
    ConfigValidationResult Validate(object? value);
}
