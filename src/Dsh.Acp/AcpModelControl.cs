namespace Dsh.Acp;

using System.Text.Encodings.Web;
using System.Text.Json;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Llm;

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

/// <summary>调用方可纠正的会话配置失败（上游 <c>AcpModelConfigError</c>）。</summary>
public sealed class AcpModelConfigException : Exception
{
    /// <summary>构造一条稳定的配置失败。</summary>
    /// <param name="message">不含凭据或宿主机路径的原因。</param>
    public AcpModelConfigException(string message) : base(message)
    {
    }
}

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
/// 不另造目录 DTO。
/// </para>
/// <para>
/// <b>⚠️【§1095 时效标注】</b> 上面 §436 写的「上游 <c>signal</c> 与
/// <c>Promise.all</c> 并发在本片未落」已过期：§1095 把上游
/// <c>llm.resolveCallConfig(selection, signal)</c>／
/// <c>llm.resolveModelInfo(provider, model, signal)</c> 的可选取消接到
/// <c>ResolveCallConfig</c>／<c>ResolveModelInfo</c> 两个委托，且
/// <c>state()</c> 对每个 provider 的 <c>listModels</c> 改为先全部并发启动再收齐
/// （见 <see cref="AcpModelControl"/>）。上游 <c>llm.listModels(provider)</c>
/// 本身不带 signal，<c>ListModels</c> 委托因此仍不接收 token。
/// </para>
/// </remarks>
public sealed record AcpModelCatalog(
    Func<IReadOnlyList<LlmProviderInfo>> ListProviders,
    Func<string, ValueTask<IReadOnlyList<LlmModelInfo>>> ListModels,
    Func<ModelSelection, CancellationToken, ValueTask<LlmCallConfig>> ResolveCallConfig,
    Func<string, string, CancellationToken, ValueTask<LlmResolvedModelInfo>> ResolveModelInfo)
{
    /// <summary>
    /// 从宿主 <c>llm</c> 服务（<c>ctx.get('llm')</c>）构造目录：上游 <c>apply</c> 直接把
    /// <c>LlmRuntime</c> 交给 <c>AcpModelControl</c>，本仓在装配处把它的四个方法映射成目录委托。
    /// </summary>
    /// <param name="llm">宿主上下文里的真 LLM 运行时。</param>
    /// <returns>四个委托都转发到 <paramref name="llm"/> 的目录记录。</returns>
    public static AcpModelCatalog FromLlmRuntime(LlmRuntime llm)
    {
        ArgumentNullException.ThrowIfNull(llm);
        return new AcpModelCatalog(
            () => llm.ListProviders(),
            provider => new ValueTask<IReadOnlyList<LlmModelInfo>>(llm.ListModelsAsync(provider)),
            (requested, cancellationToken) => new ValueTask<LlmCallConfig>(
                llm.ResolveCallConfigAsync(new LlmCallConfig
                {
                    Provider = requested.Provider,
                    Model = requested.Model,
                    ReasoningEffort = requested.ReasoningEffort,
                }, cancellationToken)),
            (provider, model, cancellationToken) => new ValueTask<LlmResolvedModelInfo>(
                llm.ResolveModelInfoAsync(provider, model, cancellationToken)));
    }
}

/// <summary>
/// 把一个 Agent 的 provider/model/reasoning 选择投影成标准 ACP 配置选项
/// （上游 <c>packages/acp/acp/src/model-control.ts</c> 的**配置投影与变更面**）。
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
/// <b>⚠️【§438 时效标注】</b> 上面这段是 §437 开工时点的边界判词，按 §337
/// 逐字保留作历史：§438 已补上 <c>set()</c> 变更面与
/// <c>serialize</c> 的接收顺序／拒绝后恢复，并把 <c>state()</c> 的
/// <c>Map&lt;value, ModelSelection&gt;</c> 真映射落回来（§437 曾因「不落
/// <c>set()</c>」把它收成键集合）。<c>OptionsAsync</c> 的语义与 §437 判据
/// 全部不变。仍<b>未提供</b>的是 <c>pinTurn</c>／<c>releaseTurn</c> 与
/// <c>install()</c>（<c>ModelSelectionInstaller.Install</c> 已在场），
/// 以及上游的可选 <c>signal</c>；余账如实写进 <c>N008</c>。
/// </para>
/// <para>
/// <b>⚠️【§1095 时效标注】</b> 上面的「可选 <c>signal</c> 未提供」已过期：
/// <c>options(signal)</c>／<c>set(..., signal)</c> 现把 token 透传到
/// <c>state</c>／<c>resolveSelection</c>／<c>resolveModelInfo</c>，且
/// <c>state</c> 对每个 provider 的 <c>listModels</c> 先并发启动再收齐
/// （对齐上游 <c>Promise.all</c>）；<c>pinTurn</c>／<c>releaseTurn</c> 已在
/// §1076 落定。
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
/// <b>⚠️ 判重（§437 落片时）：</b> 全仓 <c>test/</c>／<c>src/</c> 里
/// <c>SessionConfigOption</c>／<c>modelValue</c>／<c>AcpModelControl</c>
/// 零引用；§432 <c>AcpUpdates</c> 是 session update 投影、
/// §433/§435 是 content 准入，均非同一观察点。
/// <para>
/// <b>后续：<c>AcpModelControl</c> 已被 §438 起的 <c>AcpModelSetTests</c>／
/// <c>AcpTurnOverrideTests</c> 正常复用</b>——§438 落的正是它的 <c>set()</c> 变更面，
/// 复用同一类型是预期而非重复实现。
/// </para>
/// </para>
/// </remarks>
/// <summary>一条回合级路由覆盖（上游 <c>turnSelection: { turn, selection }</c>）。</summary>
/// <param name="Turn">被钉住的 Agent 回合。</param>
/// <param name="Selection">该回合每次装配要用的精确路由副本。</param>
public sealed record AcpPinnedTurn(int Turn, ModelSelection Selection);

/// <summary>
/// 控制器对外暴露的可变选择视图（上游 <c>selection</c> 对象：
/// <c>get current()</c> 返回回合覆盖 ?? selected，<c>set current()</c> 写 selected）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b> 本仓
/// <c>Dsh.AgentLoop.ModelSelectionRef.Current</c> 是自动属性、无法注入 getter
/// 逻辑；上游把「回合覆盖优先于 selected」写进 <c>selection.current</c> 的
/// getter ⇒ 控制器内部持有一份 <see cref="ModelSelectionRef"/>，每次
/// selected／回合覆盖变化都把生效值同步进它的 <see cref="ModelSelectionRef.Current"/>，
/// 本视图的 getter 读的就是那份 ref；<see cref="AcpModelControl.SelectionRef"/>
/// 暴露同一个对象给 <c>install(agentCtx)</c>。
/// </para>
/// <para>
/// <b>⚠️【§1075 时效标注】</b> 上面「将来落 <c>install()</c> 时再在视图与
/// <c>ModelSelectionRef</c> 之间做适配」已兑现：视图与 ref 现在是同一份选择的两张面孔，
/// 装进 agent 作用域的就是 <see cref="AcpModelControl.SelectionRef"/>——<c>set_config_option</c>
/// 之后同会话下一次装配/请求读到的就是新路由。
/// </para>
/// </remarks>
public sealed class AcpSelectionView(
    Func<ModelSelection?> getCurrent,
    Action<ModelSelection?> setCurrent)
{
    /// <summary>下一步进装配要用的选择：回合覆盖优先，其次才是 selected。</summary>
    public ModelSelection? Current
    {
        get => getCurrent();
        set => setCurrent(value);
    }
}

public sealed class AcpModelControl
{
    private readonly AcpModelCatalog _catalog;
    private readonly ModelSelectionRef _selection;
    private bool _hasResolvedState;
    private Task _tail = Task.CompletedTask;
    private ModelSelection? _selected;
    private AcpPinnedTurn? _turnSelection;

    /// <summary>构造一份配置控制器。</summary>
    /// <param name="catalog">LLM 目录入口。</param>
    /// <param name="initial">初始选择；<see langword="null"/> 表示本会话尚无路由。</param>
    public AcpModelControl(AcpModelCatalog catalog, ModelSelection? initial)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        _selected = initial;
        _selection = new ModelSelectionRef { Current = initial };
        Selection = new AcpSelectionView(
            () => _selection.Current,
            SetSelected);
    }

    /// <summary>供 Agent 请求装配消费的可变选择视图（上游 <c>selection</c>）。</summary>
    public AcpSelectionView Selection { get; }

    /// <summary>不含回合覆盖的当前选择；未钉住时以装进作用域的 ref 为唯一真源。</summary>
    /// <remarks>
    /// §1076：恢复组合期会把日志里恢复出的路由写进共享的 <see cref="SelectionRef"/>；
    /// 若这里仍只读私有 <c>_selected</c>，配置投影与下一次 <c>set</c> 会继续看见旧路由。
    /// 未钉住时读 ref 把两处并成一份；钉住期间仍读钉住之前的 selected，释放时写回 ref。
    /// </remarks>
    private ModelSelection? Selected => _turnSelection is null ? _selection.Current : _selected;

    /// <summary>
    /// 装进 agent 作用域的那一份可变选择（上游 <c>install(agentCtx)</c> 装的就是
    /// <c>selection</c> 本体）：其 <see cref="ModelSelectionRef.Current"/> 始终是
    /// 「回合覆盖优先，其次 selected」的生效路由。
    /// </summary>
    public ModelSelectionRef SelectionRef => _selection;

    /// <summary>
    /// 把一条回合路由钉在当前覆盖上，直到精确完成回合被释放
    /// （上游 <c>pinTurn(turn, selection)</c>；存的是副本）。
    /// </summary>
    /// <param name="turn">被钉住的 Agent 回合。</param>
    /// <param name="selection">精确的 prompt 准入路由。</param>
    public void PinTurn(int turn, ModelSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (_turnSelection is null)
        {
            _selected = _selection.Current;
        }

        _turnSelection = new AcpPinnedTurn(turn, selection with { });
        _selection.Current = _turnSelection.Selection;
    }

    /// <summary>只释放精确完成回合的路由覆盖（上游 <c>releaseTurn(turn)</c>）。</summary>
    /// <param name="turn">完成的 Agent 回合。</param>
    public void ReleaseTurn(int turn)
    {
        if (_turnSelection?.Turn == turn)
        {
            _turnSelection = null;
            _selection.Current = _selected;
        }
    }

    /// <summary>写 selected；没有回合覆盖时同步进装进 agent 作用域的 ref。</summary>
    private void SetSelected(ModelSelection? value)
    {
        _selected = value;
        if (_turnSelection is null)
        {
            _selection.Current = value;
        }
    }

    /// <summary>取一份与内部状态脱钩的选择副本；无路由时返回 <see langword="null"/>。</summary>
    /// <returns>独立的 <see cref="ModelSelection"/> 副本。</returns>
    public ModelSelection? Snapshot() => Selected is { } selected ? selected with { } : null;

    /// <summary>投影当前全部标准配置选项。</summary>
    /// <param name="cancellationToken">可选的目录与精确模型查询取消（上游 <c>options(signal)</c>）。</param>
    /// <returns>model 选项，以及精确路由声明了推理强度时的 reasoning 选项。</returns>
    public ValueTask<IReadOnlyList<AcpConfigOption>> OptionsAsync(
        CancellationToken cancellationToken = default) =>
        new(Serialize(async () => (await StateAsync(cancellationToken)).Options));

    /// <summary>设置一个已广告的选项，返回串行化变更后的完整选项状态。</summary>
    /// <param name="configId">标准选项 id。</param>
    /// <param name="value">不透明的选择值；非字符串一律按调用方错误拒绝。</param>
    /// <param name="cancellationToken">可选的目录与精确模型查询取消（上游 <c>set(configId, value, signal)</c>）。</param>
    /// <returns>变更后的全部标准选项。</returns>
    /// <exception cref="AcpModelConfigException">值类型、路由、选项 id 或 effort 不合法。</exception>
    public ValueTask<IReadOnlyList<AcpConfigOption>> SetAsync(
        string configId, object? value, CancellationToken cancellationToken = default) =>
        new(Serialize(() => SetCoreAsync(configId, value, cancellationToken)));

    private sealed record AcpConfigState(
        Dictionary<string, ModelSelection> Choices,
        IReadOnlyList<AcpConfigOption> Options);

    private async Task<IReadOnlyList<AcpConfigOption>> SetCoreAsync(
        string configId, object? value, CancellationToken cancellationToken)
    {
        if (value is not string text)
        {
            throw new AcpModelConfigException($"{configId} requires a select value");
        }

        var current = Selected;
        if (current is null)
        {
            throw new AcpModelConfigException("this session has no model selection");
        }

        if (configId == ModelConfigId)
        {
            var state = await StateAsync(cancellationToken);
            if (!state.Choices.TryGetValue(text, out var selected))
            {
                throw new AcpModelConfigException($"unknown model option: {text}");
            }

            await ResolveSelectionAsync(selected, cancellationToken);
            SetSelected(selected);
        }
        else if (configId == ReasoningConfigId)
        {
            var info = await _catalog.ResolveModelInfo(
                current.Provider, current.Model, cancellationToken);
            var reasoning = info.Reasoning;
            var providerDefault = text.Length == 0 && reasoning?.DefaultEffort is null;
            if (reasoning is null
                || (!providerDefault
                    && !reasoning.Efforts.Any(effort => effort.Id.Value == text)))
            {
                throw new AcpModelConfigException(
                    $"unknown reasoning effort for {current.Provider}/{current.Model}: {text}");
            }

            SetSelected(await ResolveSelectionAsync(new ModelSelection
            {
                Provider = current.Provider,
                Model = current.Model,
                ReasoningEffort = providerDefault ? null : new ReasoningEffortId(text),
            }, cancellationToken));
        }
        else
        {
            throw new AcpModelConfigException($"unknown session config option: {configId}");
        }

        return (await StateAsync(cancellationToken)).Options;
    }

    /// <summary>上游 <c>serialize</c>：按接收顺序串行化，拒绝后不楔住队列。</summary>
    private Task<T> Serialize<T>(Func<Task<T>> operation)
    {
        var result = _tail.ContinueWith(
            _ => operation(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default).Unwrap();
        _tail = result.ContinueWith(
            _ => { },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return result;
    }

    private async Task<AcpConfigState> StateAsync(CancellationToken cancellationToken = default)
    {
        var selected = Selected;
        if (selected is null)
        {
            return new AcpConfigState([], []);
        }

        ModelSelection resolved;
        var routeAvailable = true;
        try
        {
            resolved = await ResolveSelectionAsync(selected, cancellationToken);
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

        // ⚠️ §1095：上游 state() 用 Promise.all 对每个 provider 并发 listModels，
        // 再按目录顺序收成 groups（choices 键含 provider 身份、互不重叠）。
        // 这里先并发启动全部查询、再按 provider 顺序建表，结果等价且不并发写字典。
        var providers = _catalog.ListProviders();
        var listings = new Task<IReadOnlyList<LlmModelInfo>>[providers.Count];
        for (var i = 0; i < providers.Count; i++)
        {
            listings[i] = ListModelsAsync(providers[i]);
        }

        var catalog = await Task.WhenAll(listings);

        // ⚠️ §438 起 set(configId='model', value) 真的要按 value 查回整条选择，
        // 所以 §437 那个「只留键集合」的判断到此过期，改回上游的
        // Map<value, ModelSelection>（旧理由过时 ⇒ 结论要重判，见 §198）。
        var choices = new Dictionary<string, ModelSelection>(StringComparer.Ordinal);
        var groups = new List<AcpConfigOptionGroup>(providers.Count);
        for (var index = 0; index < providers.Count; index++)
        {
            var provider = providers[index];
            var models = catalog[index];
            var entries = new List<AcpConfigOptionValue>(models.Count);
            foreach (var model in models)
            {
                var value = ModelValue(provider.Id, model.Id);
                choices[value] = new ModelSelection
                {
                    Provider = provider.Id,
                    Model = model.Id,
                };
                entries.Add(new AcpConfigOptionValue(value, model.Name, model.Description));
            }

            groups.Add(new AcpConfigOptionGroup(provider.Id, provider.Name, entries));
        }

        var currentValue = ModelValue(resolved.Provider, resolved.Model);
        if (!choices.ContainsKey(currentValue))
        {
            choices[currentValue] = new ModelSelection
            {
                Provider = resolved.Provider,
                Model = resolved.Model,
            };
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
            var info = await _catalog.ResolveModelInfo(
                resolved.Provider, resolved.Model, cancellationToken);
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

        return new AcpConfigState(choices, options);
    }

    /// <summary>列出一个 provider 的模型目录；不可用时按上游返回空组而不是让整次投影失败。</summary>
    private async Task<IReadOnlyList<LlmModelInfo>> ListModelsAsync(LlmProviderInfo provider)
    {
        try
        {
            return await _catalog.ListModels(provider.Id);
        }
        catch (Exception)
        {
            // 上游 catch (_providerCatalogUnavailable) 返回空组。
            return [];
        }
    }

    /// <summary>验证精确路由，并只保留 Agent 自有的三个选择字段。</summary>
    private async ValueTask<ModelSelection> ResolveSelectionAsync(
        ModelSelection selection, CancellationToken cancellationToken)
    {
        var call = await _catalog.ResolveCallConfig(selection, cancellationToken);
        return new ModelSelection
        {
            Provider = call.Provider,
            Model = call.Model,
            ReasoningEffort = call.ReasoningEffort,
        };
    }

    /// <summary>标准 model 选项 id。</summary>
    internal const string ModelConfigId = "model";

    /// <summary>标准 reasoning effort 选项 id。</summary>
    internal const string ReasoningConfigId = "reasoning_effort";

    /// <summary>DSH 的 effort id 非空，所以空串是「沿用 provider 默认」的独立档。</summary>
    internal const string ProviderDefaultReasoningValue = "";

    /// <summary>把完整路由身份编码成不透明的 ACP 选择值。</summary>
    internal static string ModelValue(string provider, string model) =>
        "[" + Quote(provider) + "," + Quote(model) + "]";

    private static string Quote(string value) =>
        "\"" + JsonEncodedText.Encode(
            value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() + "\"";
}
