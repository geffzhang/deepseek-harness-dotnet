namespace Dsh.Acp;

using Dsh.AgentLoop;
using Dsh.Cosmokit;

/// <summary>
/// 新会话拿到的 agent options：上游 <c>agentOptions</c> 只写配置里**真的给了**的键。
/// </summary>
/// <param name="Provider">部署配置里的 provider；缺席是 <see cref="Optional{T}.Unset"/>。</param>
/// <param name="Model">部署配置里的 model；缺席是 <see cref="Optional{T}.Unset"/>。</param>
public sealed record AcpAgentOptions(Optional<string> Provider, Optional<string> Model);

/// <summary>
/// 上游 <c>index.ts:448-463</c> 的两个部署配置投影。
/// </summary>
/// <remarks>
/// 这两个函数没有独立的上游 <c>it</c>，语义逐字来自源码：
/// <list type="bullet">
/// <item><description><c>agentOptions</c> 用展开运算符，<c>undefined</c> 的键不进对象；</description></item>
/// <item><description><c>initialSelection</c> 只在 provider 与 model **都**存在时给一条路由。</description></item>
/// </list>
/// 本仓用 <see cref="Optional{T}"/> 表达“键在不在”，不拿空串冒充缺席。
/// </remarks>
public static class AcpDeploymentRouting
{
    /// <summary>按“给了才写键”的规则投影 agent options。</summary>
    public static AcpAgentOptions AgentOptions(string? provider, string? model) => new(
        Present(provider),
        Present(model));

    /// <summary>两格都给了才有初始路由；缺一格就退回调用方的兜底逻辑。</summary>
    public static ModelSelection? InitialSelection(string? provider, string? model) =>
        provider is null || model is null
            ? null
            : new ModelSelection { Provider = provider, Model = model };

    /// <summary>
    /// 把“给了才写键”的部署投影换成 agent-loop 的选项对象：<see cref="Optional{T}.Unset"/>
    /// 落成 <see langword="null"/>，显式空串仍是空串（上游 <c>Schema.string</c> 收下它）。
    /// </summary>
    public static AgentOptions ToAgentOptions(this AcpAgentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return new AgentOptions
        {
            Provider = options.Provider.HasValue ? options.Provider.Value : null,
            Model = options.Model.HasValue ? options.Model.Value : null,
        };
    }

    private static Optional<string> Present(string? value) =>
        value is null ? Optional<string>.Unset : Optional<string>.Of(value);
}
