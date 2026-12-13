namespace Dsh.Acp;

using Dsh.AgentLoop;

/// <summary>
/// acp-app 补丁层里两个**有真消费者**的配置值：session/list 每页条数与 persona 模板。
/// </summary>
/// <remarks>
/// 上游 `packages/bundle/acp-app/cordis.patch.yml` 覆盖 base 的同名行：
/// `system-prompt.personaPrefix` 用 `{{model}}` 占位，`sessionListPageSize` 由
/// `@deepseek-ai/dsh-acp` 的 `resolveSessionListPageSize` 收成正的安全整数。
/// 本仓不解析整张 bundle 插件表；先把这两个已经接得上的配置值落到进程入口，
/// 其余行（provider/model、session-title-llm disabled、hmr disabled）仍按 C409 的薄入口边界。
/// </remarks>
public sealed record AcpProfileConfig(int SessionListPageSize, string PersonaPrefix)
{
    /// <summary>上游 acp-app 的 persona 模板，逐字保留 `{{model}}` 占位。</summary>
    public const string UpstreamPersonaPrefix =
        "You are a coding agent powered by the {{model}} model.";

    /// <summary>上游 acp-app 的补丁默认值（不读整棵 profile 树时的诚实缺省）。</summary>
    public static AcpProfileConfig UpstreamAcpApp { get; } =
        new(AcpSessionList.DefaultPageSize, UpstreamPersonaPrefix);

    /// <summary>
    /// 解析部署方给的两个值；<see langword="null"/> 表示采用 acp-app 的补丁默认值。
    /// </summary>
    public static AcpProfileConfig Create(int? sessionListPageSize = null, string? personaPrefix = null) =>
        new(
            AcpSessionList.ResolvePageSize(sessionListPageSize),
            personaPrefix ?? UpstreamPersonaPrefix);

    /// <summary>
    /// 把 persona 模板渲染成本轮 prompt 的前置文本；没有路由时返回 <see langword="null"/>
    /// （上游同样只在 turnSelection 在场时插入 persona 块）。
    /// </summary>
    public string? RenderPersona(ModelSelection? selection)
    {
        if (selection is null || PersonaPrefix.Length == 0) return null;
        return PersonaPrefix.Replace("{{model}}", selection.Model, StringComparison.Ordinal);
    }
}
