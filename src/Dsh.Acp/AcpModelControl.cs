namespace Dsh.Acp;

using System.Text.Encodings.Web;
using System.Text.Json;
using Dsh.AgentLoop;
using Dsh.Ai;

/// <summary>ACP 配置选择器里的一个可选项（上游 <c>SessionConfigValue</c>）。</summary>
/// <param name="Value">不透明的 wire 值。</param>
/// <param name="Name">展示名。</param>
/// <param name="Description">可选说明；上游只在字段存在时才放进对象。</param>
public sealed record AcpConfigOptionValue(
    string Value,
    string Name,
    string? Description = null);

/// <summary>model 选项里的一个 provider 分组（上游 <c>SessionConfigOptionGroup</c>）。</summary>
/// <param name="Group">分组键，即 provider id。</param>
/// <param name="Name">provider 展示名。</param>
/// <param name="Options">该 provider 下的模型条目，按目录顺序。</param>
public sealed record AcpConfigOptionGroup(
    string Group,
    string Name,
    IReadOnlyList<AcpConfigOptionValue> Options);

/// <summary>一条标准 ACP session 配置选项（上游 <c>SessionConfigOption</c>）。</summary>
/// <param name="Id">标准选项 id。</param>
/// <param name="Name">展示名。</param>
/// <param name="Category">ACP 类别字面量。</param>
/// <param name="Type">固定 <c>select</c>。</param>
/// <param name="CurrentValue">当前选中的不透明 wire 值。</param>
public abstract record AcpConfigOption(
    string Id,
    string Name,
    string Category,
    string Type,
    string CurrentValue);

/// <summary>model 选项：<c>options</c> 是 provider 分组数组。</summary>
/// <param name="CurrentValue">当前路由的 <c>modelValue</c>。</param>
/// <param name="Groups">非空分组，按 <c>listProviders</c> 顺序。</param>
public sealed record AcpModelConfigOption(
    string CurrentValue,
    IReadOnlyList<AcpConfigOptionGroup> Groups)
    : AcpConfigOption("model", "Model", "model", "select", CurrentValue);

/// <summary>reasoning effort 选项：<c>options</c> 是平铺的值数组。</summary>
/// <param name="CurrentValue">当前 effort，或空串表示沿用 provider 默认。</param>
/// <param name="Values">provider 默认档（若适用）＋全部已广告 effort。</param>
public sealed record AcpReasoningConfigOption(
    string CurrentValue,
    IReadOnlyList<AcpConfigOptionValue> Values)
    : AcpConfigOption(
        "reasoning_effort", "Reasoning effort", "thought_level", "select", CurrentValue);

/// <summary>
/// <c>model-control.ts</c> 需要的 LLM 目录入口（上游 <c>LlmRuntime</c> 的四个方法）。
/// </summary>
/// <param name="ListProviders">已注册 provider 目录。</param>
/// <param name="ListModels">某 provider 的模型目录；可因部署原因暂不可用。</param>
/// <param name="ResolveCallConfig">把一条选择解析成完整调用配置。</param>
/// <param name="ResolveModelInfo">精确路由的推理强度等元数据。</param>
/// <remarks>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b> 本仓
/// <c>Dsh.Llm.LlmRuntime</c> 是 <c>sealed</c> 且需要完整注册才能构造，
/// 上游 spec 用的是 <c>Partial&lt;LlmRuntime&gt;</c> 替身。本片因此收成
/// <b>委托记录</b>，四个方法的返回值仍全部是本仓真类型
/// （<see cref="LlmProviderInfo"/>／<see cref="LlmModelInfo"/>／
/// <see cref="LlmCallConfig"/>／<see cref="LlmResolvedModelInfo"/>），
/// 不另造目录 DTO；上游的 <c>signal</c> 与 <c>Promise.all</c> 并发
/// 在本片只钉「每个 provider 都被精确查询、组顺序按目录顺序」，
/// 如实写明未落、不冒充等价。
/// </para>
/// </remarks>
public sealed record AcpModelCatalog(
    Func<IReadOnlyList<LlmProviderInfo>> ListProviders,
    Func<string, ValueTask<IReadOnlyList<LlmModelInfo>>> ListModels,
    Func<ModelSelection, ValueTask<LlmCallConfig>> ResolveCallConfig,
    Func<string, string, ValueTask<LlmResolvedModelInfo>> ResolveModelInfo);

/// <summary>
/// 把一个 Agent 的 provider/model/reasoning 选择投影成标准 ACP 配置选项
/// （上游 <c>packages/acp/acp/src/model-control.ts</c> 的**静态配置投影**一格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界（按服务门切格，不按函数名切格）：</b> 只落
/// <c>snapshot()</c>／<c>options()</c>／<c>state()</c>／
/// <c>resolveSelection()</c>／<c>modelValue()</c> 这条只读投影链，
/// 覆盖 <c>model-control.spec.ts</c> 第 1／2／3／5 条 <c>it</c> 的 options 档。
/// <c>set()</c> 的变更面（值类型校验、未知选项、reasoning effort 校验、
/// <c>serialize</c> 接收顺序与拒绝后恢复）、<c>pinTurn</c>／<c>releaseTurn</c>
/// 与 <c>install()</c>（<c>ModelSelectionInstaller.Install</c>）属后续片，
/// <b>不提供方法、不假装成功</b>，余账如实写进 <c>N008</c>。
/// </para>
/// <para>
/// <b>⚠️ 真类型在场就不造 DTO：</b> <see cref="ModelSelection"/>／
/// <see cref="ModelSelectionRef"/> 直接取自 <c>Dsh.AgentLoop</c>（上游
/// <c>@deepseek-ai/dsh-agent</c> 的等价物），<c>Dsh.Acp</c> 因此补一条
/// <c>Dsh.AgentLoop</c> 工程引用——上游 ACP 包本来就依赖 agent 包，
/// 方向已核过无循环。目录返回值全用 <c>Dsh.Ai</c> 真类型。
/// </para>
/// <para>
/// <b>⚠️ <c>JSON.stringify([provider, model])</c> 的等价物：</b> 临时探针实测
/// <c>JsonSerializer.Serialize</c> 在默认编码器下把 <c>"</c> 写成
/// <c>\u0022</c>，且带 <c>RequiresUnreferencedCode</c>／<c>RequiresDynamicCode</c>
/// 会在 <c>IsAotCompatible=true</c> 的本工程打红 IL2026／IL3050 ⇒
/// 与 §434 同款走无反射的 <c>JsonEncodedText.Encode</c> ＋
/// <c>JavaScriptEncoder.UnsafeRelaxedJsonEscaping</c>，逐字得到
/// <c>["private","unlisted"]</c>。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>test/</c>／<c>src/</c> 里
/// <c>SessionConfigOption</c>／<c>modelValue</c>／<c>AcpModelControl</c>
/// 零引用；§432 <c>AcpUpdates</c> 是 session update 投影、
/// §433/§435 是 content 准入，均非同一观察点。
/// </para>
/// </remarks>
public sealed class AcpModelControl
{
    private readonly AcpModelCatalog _catalog;
    private bool _hasResolvedState;

    /// <summary>构造一份配置控制器。</summary>
    /// <param name="catalog">LLM 目录入口。</param>
    /// <param name="initial">初始选择；<see langword="null"/> 表示本会话尚无路由。</param>
    public AcpModelControl(AcpModelCatalog catalog, ModelSelection? initial)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        Selection = new ModelSelectionRef { Current = initial };
    }

    /// <summary>供 Agent 请求装配消费的可变选择引用（上游 <c>selection</c>）。</summary>
    public ModelSelectionRef Selection { get; }

    private ModelSelection? Selected
    {
        get => Selection.Current;
        set => Selection.Current = value;
    }

    /// <summary>取一份与内部状态脱钩的选择副本；无路由时返回 <see langword="null"/>。</summary>
    /// <returns>独立的 <see cref="ModelSelection"/> 副本。</returns>
    public ModelSelection? Snapshot() => Selected is null ? null : Selected with { };

    /// <summary>投影当前全部标准配置选项。</summary>
    /// <returns>model 选项，以及精确路由声明了推理强度时的 reasoning 选项。</returns>
    public ValueTask<IReadOnlyList<AcpConfigOption>> OptionsAsync() => StateAsync();

    private async ValueTask<IReadOnlyList<AcpConfigOption>> StateAsync()
    {
        var selected = Selected;
        if (selected is null)
        {
            return [];
        }

        ModelSelection resolved;
        var routeAvailable = true;
        try
        {
            resolved = await ResolveSelectionAsync(selected);
            _hasResolvedState = true;
        }
        catch (Exception)
        {
            // 上游：第一次还没解析成功时不吞错；之后目录暂不可用则退回已选路由。
            if (!_hasResolvedState)
            {
                throw;
            }

            resolved = selected;
            routeAvailable = false;
        }

        // 上游 state() 返回 Map<value, ModelSelection> 供 set() 查表；本片不落 set()，
        // 只需要「哪些值已广告」这一个键集合，不凭空造一个没有消费者的映射。
        var advertised = new HashSet<string>(StringComparer.Ordinal);
        var groups = new List<AcpConfigOptionGroup>();
        foreach (var provider in _catalog.ListProviders())
        {
            IReadOnlyList<LlmModelInfo> models;
            try
            {
                models = await _catalog.ListModels(provider.Id);
            }
            catch (Exception)
            {
                // 上游 catch (_providerCatalogUnavailable) 返回空组。
                models = [];
            }

            var entries = new List<AcpConfigOptionValue>(models.Count);
            foreach (var model in models)
            {
                var value = ModelValue(provider.Id, model.Id);
                advertised.Add(value);
                entries.Add(new AcpConfigOptionValue(value, model.Name, model.Description));
            }

            groups.Add(new AcpConfigOptionGroup(provider.Id, provider.Name, entries));
        }

        var currentValue = ModelValue(resolved.Provider, resolved.Model);
        if (!advertised.Contains(currentValue))
        {
            advertised.Add(currentValue);
            var index = groups.FindIndex(group => group.Group == resolved.Provider);
            if (index < 0)
            {
                groups.Add(new AcpConfigOptionGroup(resolved.Provider, resolved.Provider, []));
                index = groups.Count - 1;
            }

            groups[index] = groups[index] with
            {
                Options = new[] { new AcpConfigOptionValue(currentValue, resolved.Model) }
                    .Concat(groups[index].Options)
                    .ToArray(),
            };
        }

        var options = new List<AcpConfigOption>
        {
            new AcpModelConfigOption(
                currentValue,
                groups.Where(group => group.Options.Count > 0).ToArray()),
        };

        if (routeAvailable)
        {
            var info = await _catalog.ResolveModelInfo(resolved.Provider, resolved.Model);
            if (info.Reasoning is { } reasoning)
            {
                var values = new List<AcpConfigOptionValue>();
                if (reasoning.DefaultEffort is null)
                {
                    values.Add(new AcpConfigOptionValue(
                        ProviderDefaultReasoningValue, "Provider default"));
                }

                foreach (var effort in reasoning.Efforts)
                {
                    values.Add(new AcpConfigOptionValue(
                        effort.Id.Value, effort.Name, effort.Description));
                }

                options.Add(new AcpReasoningConfigOption(
                    resolved.ReasoningEffort?.Value ?? ProviderDefaultReasoningValue,
                    values));
            }
        }

        return options;
    }

    /// <summary>验证精确路由，并只保留 Agent 自有的三个选择字段。</summary>
    private async ValueTask<ModelSelection> ResolveSelectionAsync(ModelSelection selection)
    {
        var call = await _catalog.ResolveCallConfig(selection);
        return new ModelSelection
        {
            Provider = call.Provider,
            Model = call.Model,
            ReasoningEffort = call.ReasoningEffort,
        };
    }

    /// <summary>DSH 的 effort id 非空，所以空串是「沿用 provider 默认」的独立档。</summary>
    internal const string ProviderDefaultReasoningValue = "";

    /// <summary>把完整路由身份编码成不透明的 ACP 选择值。</summary>
    internal static string ModelValue(string provider, string model) =>
        "[" + Quote(provider) + "," + Quote(model) + "]";

    private static string Quote(string value) =>
        "\"" + JsonEncodedText.Encode(
            value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() + "\"";
}
