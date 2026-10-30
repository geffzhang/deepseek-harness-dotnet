namespace Dsh.SystemPrompt;

/// <summary>
/// 这个插件自己的配置（上游 <c>SystemPrompt.Config</c> 的一组默认值）。
/// </summary>
/// <remarks>
/// <para>
/// 上游用 <c>schemastery</c> 声明默认值并在装插件时校验；本仓的配置校验层是 B4 的事
/// （`C229` 一族的"包表 → 插件源"缺口），这一层只保留**语义上的默认值**，于是
/// <c>new SystemPromptConfig()</c> 与上游 `z.object({...}).default(...)` 的结果一致。
/// </para>
/// <para>
/// <b><see cref="ToolOrder"/> 的"没配"与"配成空表"必须分得开。</b> 上游在这一格上写了
/// `z.array(z.string()).default(undefined)` 并附一句注释："保留省略，因为一个显式的空顺序
/// 缺少 rest 标记"。也就是说 <see langword="null"/>（没配 ⇒ 字典序）与 <c>[]</c>
/// （配了、但漏了 `<unlisted-tools>` ⇒ **装插件就失败**）是两件事。
/// 用 `IReadOnlyList&lt;string&gt;` 的默认空数组会把它们压成一个，那两条用例就只剩一条。
/// </para>
/// </remarks>
public sealed class SystemPromptConfig
{
    /// <summary>是否在部署人格之前加上固定的 Harness 身份句。缺省是。</summary>
    public bool IncludeHarnessIdentity { get; init; } = true;

    /// <summary>是否把可选的运行时上下文快照放进模型历史。缺省是；<c>required</c> 的仍然保留。</summary>
    public bool IncludeRuntimeContext { get; init; } = true;

    /// <summary>
    /// 部署级的人格前缀模板，排在第一方指引之前。作用域里同名的
    /// <c>deployment:persona-prefix</c> 分区会**遮蔽**它；<c>{{variable}}</c> 是严格的。
    /// </summary>
    public string PersonaPrefix { get; init; } = string.Empty;

    /// <summary>部署级的人格后缀模板，排在第一方指引之后；缺省为空。</summary>
    public string PersonaSuffix { get; init; } = string.Empty;

    /// <summary>
    /// 面向模型的工具名顺序，`&lt;unlisted-tools&gt;` 必须恰好出现一次。
    /// 字段本身不合法在装载时失败，名字不在册在**装配**时失败。
    /// 缺省（<see langword="null"/>）表示按字典序。
    /// </summary>
    public IReadOnlyList<string>? ToolOrder { get; init; }
}
