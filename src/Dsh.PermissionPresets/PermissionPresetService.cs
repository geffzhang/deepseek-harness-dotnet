namespace Dsh.PermissionPresets;

using System.Text.Json.Nodes;

using Dsh.AgentLoop;
using Dsh.Approval;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Sandbox.Policy;
using Dsh.Schema;
using Dsh.Session;
using Dsh.Session.Projection;

using RuleSpec = Dsh.Infra.PermissionPresetSpec;

/// <summary>
/// 用户面向的权限预设：在相互独立的 sandbox-mode 与 approval-policy 两个旋钮之上包一张预设表
/// （上游 <c>PermissionPresetService</c>，<c>packages/interaction/permission-presets/src/index.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>切换先记耐久意图，再写<b>变了</b>的旋钮。</b> <c>permission/preset</c> 是只进日志的用户意图
/// （不进模型转录），两个旋钮事件照常跟随并由执行／提示／重放各自的折叠读取。两个预设共享同一组合时，
/// 这条意图让"用户选的是哪一个"在推导里不被抹平。
/// </para>
/// <para>
/// <b>派生规则的家在 <see cref="PermissionPresetRules"/>。</b> 认不出任何预设时报告
/// <see cref="CustomPreset"/> 而不是报错；它不是可切换目标，也不出现在事件载荷里。
/// </para>
/// <para>
/// <b>Auto 审查集成经 <see cref="RegisterAuto"/> 发布一个固定的、仅当前会话可用的预设。</b>
/// 设置默认仍限定在配置表里：<see cref="Catalog"/> 的 <c>DefaultOptions</c> 只含已配置项。
/// </para>
/// </remarks>
public sealed class PermissionPresetService : IPermissionPresetCurrent
{
    /// <summary>服务名（<c>ctx.get('permissionPresets')</c>）。</summary>
    public const string ServiceName = "permissionPresets";

    /// <summary>可选预设目录变化时的非否决广播事件名（无载荷：订阅者重读完整 catalog）。</summary>
    public const string CatalogChangedEvent = "permission-presets/catalog-changed";

    /// <summary>有效旋钮不匹配任何可用预设时派生的状态（不是错误，也不是切换目标）。</summary>
    public const string CustomPreset = "custom";

    /// <summary>实验性逐次审查预设的规范身份。</summary>
    public const string AutoPreset = "auto";

    /// <summary>Auto 的固定执行组合：<c>ask</c> 把审查者拒绝路由给用户；
    /// 写过 Auto 身份的会话也匹配 <c>never</c>（委派子代理会钉成 <c>never</c>，让拒绝保持终局）。</summary>
    private static readonly PermissionPresetSpec AutoPresetSpec = new(
        SandboxMode.DangerFullAccess,
        ApprovalPolicy.Ask);

    private readonly Context _ctx;
    private readonly IReadOnlyDictionary<string, PermissionPresetSpec> _presets;
    private readonly IReadOnlyDictionary<string, RuleSpec> _rulePresets;
    private readonly Func<string?>? _defaultPresetReader;
    private readonly string _inferredDefault;
    private readonly Func<PermissionSettings> _defaultSettings;
    private readonly SandboxPolicyService _sandboxPolicy;
    private readonly ApprovalService _approval;
    private readonly SessionProjectionRegistry _projections;
    private Action? _autoAdmit;

    /// <summary>装载服务：校验配置、注册投影单元、挂 <c>session/created</c> 监听并为既有会话钉初始权限。</summary>
    /// <param name="ctx">挂载上下文。</param>
    /// <param name="config">权限预设配置（表与默认预设读取委托）。</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 或 <paramref name="config"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">保留名出现在表里、组合默认不匹配任何预设、或必需服务缺席。</exception>
    public PermissionPresetService(Context ctx, PermissionPresetConfig config)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(config);

        _ctx = ctx;
        _sandboxPolicy = ctx.Get<SandboxPolicyService>(SandboxPolicyService.ServiceName)
            ?? throw new InvalidOperationException(
                "permission: the mounted shell executor does not confine (no sandboxMode) — "
                + "presets bundle a sandbox mode, so composing this plugin over an unconfined executor is a misconfiguration");
        _approval = ctx.Get<ApprovalService>(ApprovalService.ServiceName)
            ?? throw new InvalidOperationException("permission-presets requires the approval service");
        var sessions = ctx.Get<SessionStore>(SessionStore.ServiceName)
            ?? throw new InvalidOperationException("permission-presets requires the sessions service");
        _projections = ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)
            ?? throw new InvalidOperationException("permission-presets requires the sessionProjections service");

        _ = ctx.Provide(ServiceName, this);

        _presets = config.Presets;
        if (_presets.ContainsKey(CustomPreset))
        {
            throw new InvalidOperationException(
                $"permission: \"{CustomPreset}\" is reserved for the derived not-a-preset state and cannot name a table entry");
        }

        if (_presets.ContainsKey(AutoPreset))
        {
            throw new InvalidOperationException(
                $"permission: \"{AutoPreset}\" is reserved and cannot name a configured preset");
        }

        _rulePresets = BuildRulePresets(_presets);
        _defaultPresetReader = config.DefaultPreset;

        _inferredDefault = DeriveFromKnobs(new PermissionKnobState());
        var defaultPreset = _defaultPresetReader?.Invoke() ?? _inferredDefault;
        if (defaultPreset == CustomPreset)
        {
            throw new InvalidOperationException(
                "permission: composed sandbox and approval defaults match no preset; configure defaultPreset explicitly");
        }

        _ = Resolve(defaultPreset);
        _defaultSettings = () =>
        {
            var live = _defaultPresetReader?.Invoke() ?? _inferredDefault;
            if (!_presets.ContainsKey(live))
            {
                throw new InvalidOperationException($"permission: unknown default preset \"{live}\"");
            }

            return new PermissionSettings(live);
        };

        _ = _projections.Register(new PermissionsProjectionUnit(DeriveFromJson), ctx);
        _ = ctx.On(SessionStore.CreatedEvent, args =>
        {
            if (args.Length > 0 && args[0] is Session session)
            {
                PinInitialPermission(session);
            }

            return null;
        });
        foreach (var session in sessions.List())
        {
            PinInitialPermission(session);
        }
    }

    /// <summary>作为 cordis 插件加载（上游 <c>PermissionPresetService</c> 的 <c>static inject</c>）。</summary>
    public static readonly Plugin Plugin = new(
        static (ctx, config) =>
        {
            _ = new PermissionPresetService(ctx, PermissionPresetConfigSchema.Parse(config));
            return Effect.None.Instance;
        },
        "permission-presets",
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [SandboxPolicyService.ServiceName] = null,
            [ApprovalService.ServiceName] = null,
            [SessionStore.ServiceName] = null,
            [SessionProjectionRegistry.ServiceName] = null,
        },
        PermissionPresetConfigSchema.Instance);

    /// <summary>
    /// 可公告的预设名：已配置项按声明顺序，其后是 Auto（仅当它的集成活着时）。
    /// </summary>
    public IReadOnlyList<string> Names =>
        [.. _presets.Keys, .. _autoAdmit is null ? Array.Empty<string>() : [AutoPreset]];

    /// <summary>读完整的进程级目录（上游 <c>@Remote('catalog')</c>）。</summary>
    /// <returns>当前全部可选预设（按贡献顺序）。</returns>
    public PermissionCatalog Catalog() => new(
        [.. Names.Select(OptionOf)],
        [.. _presets.Keys.Select(OptionOf)],
        _defaultSettings().DefaultPreset);

    /// <summary>
    /// 为调用方集成的 effect 寿命发布固定的当前会话 Auto 预设。
    /// </summary>
    /// <param name="admit">活 Auto 选择或恢复前同步跑的准入闸。</param>
    /// <returns>移除 Auto 的 effect 句柄。</returns>
    /// <exception cref="InvalidOperationException"><c>auto</c> 已经注册过。</exception>
    public IEffectHandle RegisterAuto(Action admit)
    {
        ArgumentNullException.ThrowIfNull(admit);
        return _ctx.Effect(() =>
        {
            if (_autoAdmit is not null)
            {
                throw new InvalidOperationException("permission: preset \"auto\" is already registered");
            }

            _autoAdmit = admit;
            EmitCatalogChanged();
            return new Effect.Disposer(() =>
            {
                _autoAdmit = null;
                EmitCatalogChanged();
                return ValueTask.CompletedTask;
            });
        }, "permissionPresets.registerAuto()");
    }

    /// <summary>当前作为未来会话默认值选中的预设。</summary>
    public string DefaultPreset => _defaultSettings().DefaultPreset;

    /// <summary>解析与有效旋钮匹配的预设（上游 <c>current</c>）。</summary>
    /// <param name="session">读旋钮状态的会话。</param>
    /// <returns>有效预设名；无可用预设匹配时为 <see cref="CustomPreset"/>。</returns>
    public string Current(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return DeriveFromKnobs(PermissionState(session));
    }

    /// <summary>解析一个可用预设的旋钮组合（上游 <c>resolve</c>）。</summary>
    /// <param name="name">要解析的预设名。</param>
    /// <returns>配置或活 Auto 的组合。</returns>
    /// <exception cref="InvalidOperationException">既未配置也不是活的 Auto。</exception>
    public PermissionPresetSpec Resolve(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return SpecOf(name) ?? throw new InvalidOperationException(
            $"permission: unknown preset \"{name}\" (known: {string.Join(", ", Names)})");
    }

    /// <summary>为一个可用预设或 <see cref="CustomPreset"/> 造客户端选项（上游 <c>optionOf</c>）。</summary>
    /// <param name="name">已配置键、活 <c>auto</c> 或 <c>custom</c>。</param>
    /// <returns>客户端渲染的选项。</returns>
    public PresetOption OptionOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name == CustomPreset)
        {
            return new PresetOption(CustomPreset, "Custom",
                "Current sandbox and approval settings do not match a preset.");
        }

        var spec = Resolve(name);
        return new PresetOption(name, spec.Name ?? name, spec.Description);
    }

    /// <summary>
    /// 记录一个改动的预设，再经各自的 setter 更新每个<b>变了</b>的旋钮；再次选中有效预设不追加任何事件。
    /// </summary>
    /// <param name="session">切换归属的会话。</param>
    /// <param name="name">要切换到的预设；未知名字抛。</param>
    public void Set(Session session, string name)
    {
        ArgumentNullException.ThrowIfNull(session);
        Apply(session, name, policy => ApprovalService.SetApprovalPolicy(session, policy));
    }

    /// <summary>
    /// 同 <see cref="Set(Session, string)"/>，但把审批旋钮的变化经活代理的策略 setter 应用
    /// （上游 `/permission` 命令的 <c>apply(agent.session, name, policy =&gt; approval.setPolicy(agent, policy))</c>）。
    /// </summary>
    /// <param name="session">切换归属的会话。</param>
    /// <param name="name">要切换到的预设；未知名字抛。</param>
    /// <param name="agent">审批策略变化要排给它的活代理。</param>
    /// <remarks>
    /// <b>与单参数重载只差审批旋钮的那一位 setter。</b> 经 <see cref="ApprovalService.SetPolicy(IAgent, ApprovalPolicy)"/>
    /// 写时，策略真的变了才会追加 <c>approval/policy</c> 并给代理排一条「策略已变更（用户操作）」的注入通知；
    /// 预设只动了沙箱或有效策略没变时，通知不会发——与上游 <c>setPolicy</c> 的"先比再写"一致。
    /// </remarks>
    public void Set(Session session, string name, IAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        Apply(session, name, policy => _approval.SetPolicy(agent, policy));
    }

    /// <inheritdoc />
    string? IPermissionPresetCurrent.Current(Session session) => Current(session);

    private string DeriveFromJson(JsonNode? state) => DeriveFromKnobs(PermissionsProjectionUnit.DeriveState(state));

    private string DeriveFromKnobs(PermissionKnobState state) => PermissionPresetRules.Derive(
        state,
        SandboxModes.ToWire(_sandboxPolicy.DefaultMode),
        ApprovalPolicies.ToWire(_approval.DefaultPolicy),
        _rulePresets,
        autoAvailable: _autoAdmit is not null);

    private PermissionKnobState PermissionState(Session session)
    {
        if (!_projections.TryGetState(session, PermissionPresetPayloads.ProjectionKey, out var state))
        {
            throw new InvalidOperationException("permission: permissions session projection is not registered");
        }

        return PermissionsProjectionUnit.DeriveState(state);
    }

    /// <summary>经耐久身份与规范旋钮 setter 应用一个预设（上游 <c>apply</c>）。</summary>
    private void Apply(Session session, string name, Action<ApprovalPolicy> setApproval)
    {
        var spec = Resolve(name);
        if (name == AutoPreset)
        {
            _autoAdmit?.Invoke();
        }

        var current = Current(session);
        var knobs = PermissionState(session);
        if (current != name)
        {
            AppendPreset(session, name);
        }

        if (spec.Sandbox != (knobs.Sandbox is { } selected
                && SandboxModes.TryParse(selected, out var selectedMode) ? selectedMode : _sandboxPolicy.DefaultMode))
        {
            SandboxPolicyService.SetSandboxMode(session, spec.Sandbox);
        }

        if (spec.Approval != (knobs.Approval is { } selectedPolicy
                && ApprovalPolicies.TryParse(selectedPolicy, out var approvalPolicy) ? approvalPolicy : _approval.DefaultPolicy))
        {
            setApproval(spec.Approval);
        }
    }

    /// <summary>
    /// 在发布前补齐每个缺失的权限事实（上游 <c>pinInitialPermission</c>）。
    /// 真正全新的会话用当前用户默认；已播种或部分初始化的会话保留有效旋钮值，只补缺失的耐久事实。
    /// 写过 Auto 身份需要活集成并通过准入闸才能发布。
    /// </summary>
    private void PinInitialPermission(Session session)
    {
        var state = PermissionState(session);
        var (preset, sandbox, approval, seeded) = state;
        if (preset == AutoPreset)
        {
            if (_autoAdmit is null)
            {
                throw new InvalidOperationException(
                    "permission: cannot restore preset \"auto\" without its active integration");
            }

            _autoAdmit();
        }

        if (preset is null && sandbox is null && approval is null && !seeded)
        {
            var name = DefaultPreset;
            var spec = Resolve(name);
            AppendPreset(session, name);
            SandboxPolicyService.SetSandboxMode(session, spec.Sandbox);
            ApprovalService.SetApprovalPolicy(session, spec.Approval);
            return;
        }

        var effective = DeriveFromKnobs(state);
        if (preset is null && effective != CustomPreset)
        {
            AppendPreset(session, effective);
        }

        if (sandbox is null)
        {
            SandboxPolicyService.SetSandboxMode(session, _sandboxPolicy.DefaultMode);
        }

        if (approval is null)
        {
            ApprovalService.SetApprovalPolicy(session, _approval.DefaultPolicy);
        }
    }

    private static void AppendPreset(Session session, string name) =>
        session.Append(new UnknownSessionEvent(
            PermissionPresetPayloads.PresetEventType,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["preset"] = name,
            }));

    /// <summary>发布一次无载荷的非否决目录失效广播；监听器失败记警告而不是外溢（上游 <c>emitCatalogChanged</c>）。</summary>
    private void EmitCatalogChanged()
    {
        foreach (var callback in _ctx.Events.Resolve(DispatchMode.Emit, CatalogChangedEvent, [], _ctx))
        {
            try
            {
                var returned = callback([]);
                if (returned is Task task)
                {
                    _ = ObserveListenerFailure(task);
                }
            }
            catch (Exception error)
            {
                WarnListenerFailure(error);
            }
        }
    }

    private async Task ObserveListenerFailure(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            WarnListenerFailure(error);
        }
    }

    private void WarnListenerFailure(Exception error) =>
        _ctx.Logger.Log(LogLevel.Warning, $"permission: catalog-changed listener failed: {error.Message}");

    /// <summary>解析一个已配置或当前活的固定预设而不抛（上游 <c>specOf</c>）。</summary>
    private PermissionPresetSpec? SpecOf(string name) =>
        _presets.TryGetValue(name, out var spec)
            ? spec
            : name == AutoPreset && _autoAdmit is not null ? AutoPresetSpec : null;

    private static IReadOnlyDictionary<string, RuleSpec> BuildRulePresets(
        IReadOnlyDictionary<string, PermissionPresetSpec> presets)
    {
        var rulePresets = new Dictionary<string, RuleSpec>(StringComparer.Ordinal);
        foreach (var (name, spec) in presets)
        {
            rulePresets[name] = new RuleSpec(
                SandboxModes.ToWire(spec.Sandbox),
                ApprovalPolicies.ToWire(spec.Approval));
        }

        return rulePresets;
    }
}
