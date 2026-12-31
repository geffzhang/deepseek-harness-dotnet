namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;
using Dsh.Cordis;

/// <summary>
/// Host 拥有的子代理模型选择开关与精确授权路由（对齐上游
/// <c>packages/subagent/tool-subagent/src/model-selection-settings.ts</c> 的
/// <c>SubagentModelSelectionSettings</c>）。
/// </summary>
/// <param name="Enabled">新建顶层会话是否接收模型选择。</param>
/// <param name="AllowedModels">逐个精确授权的 provider/model 路线。</param>
public sealed record SubagentModelSelectionSettings(
    bool Enabled,
    IReadOnlyList<SubagentRouteDefaults> AllowedModels)
{
    /// <summary>默认关闭且不授权任何路线。</summary>
    public static SubagentModelSelectionSettings Defaults => new(false, []);
}

/// <summary>
/// 委派工具组合时读取的 Host 单例设置服务（上游
/// <c>SubagentModelSelectionConfig extends Service</c>，服务名
/// <c>subagentModelSelection</c>）。
/// </summary>
/// <remarks>
/// <b>每次读取都要返回一份脱离存储的快照。</b> 上游 <c>current()</c> 用
/// <c>allowedModels.map(route =&gt; ({ ...route }))</c> 防止调用方改动设置对象；
/// 本仓把路线解码成新的 <see cref="SubagentRouteDefaults"/> 数组，与会话投影
/// <see cref="SubagentModelSelectionPolicy.Decode"/> 共用同一套校验，保证
/// 「Host 设置能选的路线」与「会话投影能落的路线」逐字同口径。
/// </remarks>
public sealed class SubagentModelSelectionConfig
{
    /// <summary>挂进宿主上下文的服务名。</summary>
    public const string ServiceName = "subagentModelSelection";

    private readonly Func<SubagentModelSelectionSettings> _source;

    /// <summary>按动态来源注册设置服务。</summary>
    /// <param name="ctx">宿主上下文。</param>
    /// <param name="source">读取当前用户设置的委托。</param>
    public SubagentModelSelectionConfig(Context ctx, Func<SubagentModelSelectionSettings> source)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _ = ctx.Provide(ServiceName, this);
    }

    /// <summary>按固定初始值注册设置服务。</summary>
    public SubagentModelSelectionConfig(Context ctx, SubagentModelSelectionSettings initial)
        : this(ctx, () => initial)
    {
    }

    /// <summary>读取一份已校验、与存储脱离的设置快照。</summary>
    /// <exception cref="InvalidOperationException">
    /// 开启但零条授权路线，或授权路线存在重复／空 provider／空 model。
    /// </exception>
    public SubagentModelSelectionSettings Current()
    {
        var settings = _source();
        if (settings.Enabled && settings.AllowedModels.Count == 0)
            throw new InvalidOperationException("enabled subagent model selection requires at least one allowed model");
        if (settings.AllowedModels.Count == 0)
            return SubagentModelSelectionSettings.Defaults;
        var models = new JsonArray();
        foreach (var route in settings.AllowedModels)
            models.Add((JsonNode)new JsonObject { ["provider"] = route.Provider, ["model"] = route.Model });
        return new SubagentModelSelectionSettings(settings.Enabled, SubagentModelSelectionPolicy.Decode(models));
    }
}
