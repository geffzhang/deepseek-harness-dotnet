namespace Dsh.Acp;

using Dsh.AgentLoop;

/// <summary>
/// acp-app 补丁层里**有真消费者**的配置值：session/list 每页条数、persona 模板与 provider/model 路由。
/// </summary>
/// <remarks>
/// 上游 `packages/bundle/acp-app/cordis.patch.yml` 覆盖 base 的同名行：
/// `system-prompt.personaPrefix` 用 `{{model}}` 占位，acp 行的 provider/model 被
/// `initialize` 的图片能力门与新建会话的初始路由读取，`sessionListPageSize` 由
/// `@deepseek-ai/dsh-acp` 的 `resolveSessionListPageSize` 收成正的安全整数。
/// 本仓不解析整张 bundle 插件表；先把这些已经接得上的配置值落到进程入口，
/// 其余行（session-title-llm disabled、hmr disabled）仍按 C409 的薄入口边界。
/// </remarks>
public sealed record AcpProfileConfig(
    int SessionListPageSize,
    string PersonaPrefix,
    string? Provider = null,
    string? Model = null)
{
    /// <summary>上游 acp-app 的 persona 模板，逐字保留 `{{model}}` 占位。</summary>
    public const string UpstreamPersonaPrefix =
        "You are a coding agent powered by the {{model}} model.";

    /// <summary>上游 acp 行的 provider 字面量。</summary>
    public const string UpstreamProvider = "deepseek-official";

    /// <summary>上游 acp 行的 model 字面量。</summary>
    public const string UpstreamModel = "deepseek-v4-flash";

    /// <summary>上游 acp-app 的补丁默认值（不读整棵 profile 树时的诚实缺省）。</summary>
    public static AcpProfileConfig UpstreamAcpApp { get; } =
        new(AcpSessionList.DefaultPageSize, UpstreamPersonaPrefix, UpstreamProvider, UpstreamModel);

    /// <summary>
    /// 解析部署方给的值；<see langword="null"/> 表示采用 acp-app 的补丁默认值。
    /// 路由两格允许显式传 <see langword="null"/>（直接构造）表达"没有路由"，能力门会因此不广告。
    /// </summary>
    public static AcpProfileConfig Create(
        int? sessionListPageSize = null,
        string? personaPrefix = null,
        string? provider = null,
        string? model = null) =>
        new(
            AcpSessionList.ResolvePageSize(sessionListPageSize),
            personaPrefix ?? UpstreamPersonaPrefix,
            provider ?? UpstreamProvider,
            model ?? UpstreamModel);

    /// <summary>
    /// 上游 <c>agentOptions(config)</c>：缺席的键不造值，显式空串仍是合法值。
    /// 这是进程入口构造默认路由时读的那份投影，不另写第二套“给了才写键”的规则。
    /// </summary>
    public Dsh.AgentLoop.AgentOptions AgentOptions =>
        AcpDeploymentRouting.AgentOptions(Provider, Model).ToAgentOptions();

    /// <summary>
    /// 上游 <c>initialSelection(config)</c>：只有 provider/model 两格都在时才有初始路由。
    /// 与 <see cref="AgentOptions"/> 共用同一份“null 才缺席”的部署规则；空串是合法选择值。
    /// </summary>
    public ModelSelection? InitialSelection =>
        AcpDeploymentRouting.InitialSelection(Provider, Model);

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
