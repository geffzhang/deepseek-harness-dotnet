namespace Dsh.PermissionPresets.Tests;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Approval;
using Dsh.Cordis;
using Dsh.Sandbox.Policy;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>装载一次 `mounted(options)`（上游 <c>permission-presets.spec.ts</c> 的夹具）。</summary>
internal sealed class MountOptions
{
    /// <summary>权限预设配置；缺省是空配置（默认表 ＋ 推断默认）。</summary>
    public PermissionPresetConfig? Config { get; init; }

    /// <summary>执行器的部署默认沙箱模式（上游 <c>bashDefault</c>，缺省 workspace-write）。</summary>
    public SandboxMode BashDefault { get; init; } = SandboxMode.WorkspaceWrite;

    /// <summary>执行器是否收口；<see langword="false"/> 模拟上游 <c>bashDefault: undefined</c>。</summary>
    public bool Confining { get; init; } = true;

    /// <summary>审批服务配置的部署默认策略（上游 <c>approvalDefault</c>，缺省 ask）。</summary>
    public ApprovalPolicy ApprovalDefault { get; init; } = ApprovalPolicy.Ask;

    /// <summary>是否挂载会话投影注册表；<see langword="false"/> 对应上游 <c>projection: false</c>。</summary>
    public bool Projection { get; init; } = true;

    /// <summary>是否挂载权限预设服务本身；<see langword="false"/> 用于「先建会话再挂服务」的判据。</summary>
    public bool Permission { get; init; } = true;
}

/// <summary>带「可更新的存储配置」的夹具（上游 <c>mountedStore</c> ＋ <c>liveConfig.update</c>）。</summary>
internal sealed class StoreFixture(Context ctx, Action<string?> setDefaultPreset)
{
    /// <summary>装配好的上下文。</summary>
    public Context Ctx { get; } = ctx;

    /// <summary>本夹具的服务。</summary>
    public PermissionPresetService Service => Harness.Service(Ctx);

    /// <summary>改存储里的默认预设（上游 <c>configurations.get(ctx).update({ defaultPreset })</c>）。</summary>
    /// <param name="value">新的默认预设名。</param>
    public void UpdateDefaultPreset(string? value) => setDefaultPreset(value);
}

/// <summary>权限预设判据的公共夹具与形状助手。</summary>
internal static class Harness
{
    private sealed class LiveDefault
    {
        public string? Value { get; set; }
    }

    /// <summary>装配 SessionStore ＋ 投影 ＋ 沙箱策略 ＋ 审批 ＋ 权限预设。</summary>
    /// <param name="options">可选的装载选项。</param>
    /// <returns>装配好的上下文。</returns>
    public static async Task<Context> MountedAsync(MountOptions? options = null)
    {
        options ??= new MountOptions();
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        if (options.Projection)
        {
            await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        }

        if (options.Confining)
        {
            await ctx.Plugin(SandboxPolicyService.Plugin, SandboxPolicyRaw(options.BashDefault)).AwaitAsync();
        }

        await ctx.Plugin(ApprovalService.Plugin, ApprovalRaw(options.ApprovalDefault)).AwaitAsync();
        if (options.Permission)
        {
            await ctx.Plugin(PermissionPresetService.Plugin, RawConfig(options.Config ?? PermissionPresetConfig.Empty)).AwaitAsync();
        }

        return ctx;
    }

    /// <summary>上游 <c>mountedStore</c>：存储与依赖已装好，权限预设接在一个可实时改写的默认值上。</summary>
    /// <param name="approvalDefault">审批服务的部署默认策略。</param>
    /// <returns>带可改写默认预设的夹具。</returns>
    public static async Task<StoreFixture> MountedStoreAsync(ApprovalPolicy approvalDefault = ApprovalPolicy.Ask)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(SandboxPolicyService.Plugin, SandboxPolicyRaw(SandboxMode.WorkspaceWrite)).AwaitAsync();
        await ctx.Plugin(ApprovalService.Plugin, ApprovalRaw(approvalDefault)).AwaitAsync();

        var live = new LiveDefault();
        var config = new PermissionPresetConfig(PermissionPresetConfig.DefaultPresets, () => live.Value);
        var plugin = new Plugin(
            (pluginCtx, _) =>
            {
                _ = new PermissionPresetService(pluginCtx, config);
                return Effect.None.Instance;
            },
            "permission-presets",
            PermissionPresetService.Plugin.Inject,
            null);
        await ctx.Plugin(plugin).AwaitAsync();
        return new StoreFixture(ctx, value => live.Value = value);
    }

    /// <summary>上游 <c>freshSession(id)</c>：分离的、不经过存储的会话。</summary>
    /// <param name="rawId">会话 id。</param>
    /// <returns>会话。</returns>
    public static Session FreshSession(string rawId) => Session.Create(new SessionId(rawId));

    /// <summary>取权限预设服务。</summary>
    /// <param name="ctx">装配好的上下文。</param>
    /// <returns>服务。</returns>
    public static PermissionPresetService Service(Context ctx) =>
        Assert.IsType<PermissionPresetService>(ctx.Get<PermissionPresetService>(PermissionPresetService.ServiceName));

    /// <summary>取会话存储。</summary>
    /// <param name="ctx">装配好的上下文。</param>
    /// <returns>存储。</returns>
    public static SessionStore Store(Context ctx) =>
        Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName));

    /// <summary>取投影注册表。</summary>
    /// <param name="ctx">装配好的上下文。</param>
    /// <returns>注册表。</returns>
    public static SessionProjectionRegistry Projections(Context ctx) =>
        Assert.IsType<SessionProjectionRegistry>(ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName));

    /// <summary>把会话事件排成紧凑的一行文本，便于与上游的 <c>[type, data]</c> 比较。</summary>
    /// <param name="session">要读的会话。</param>
    /// <returns>逐事件描述。</returns>
    public static string[] Summaries(Session session) =>
        [.. session.SnapshotEvents().Select(Summarize)];

    /// <summary>一条事件的紧凑描述。</summary>
    /// <param name="sessionEvent">事件。</param>
    /// <returns>描述文本。</returns>
    public static string Summarize(SessionEvent sessionEvent) => sessionEvent switch
    {
        UnknownSessionEvent unknown => $"{unknown.EventType}:{JsonNodes.To(unknown.Data)?.ToJsonString() ?? "null"}",
        SandboxModeEvent mode => $"sandbox/mode:{{\"mode\":\"{SandboxModes.ToWire(mode.Mode)}\"}}",
        ApprovalPolicyEvent policy => $"approval/policy:{{\"policy\":\"{ApprovalPolicies.ToWire(policy.Policy)}\"}}",
        SessionEndSeedEvent => "session/end-seed",
        _ => sessionEvent.Type,
    };

    /// <summary>预期文本：一条 `permission/preset` 事件。</summary>
    /// <param name="name">预设名。</param>
    /// <returns>预期文本。</returns>
    public static string PresetEvent(string name) => $"permission/preset:{{\"preset\":\"{name}\"}}";

    /// <summary>预期文本：一条 `sandbox/mode` 事件。</summary>
    /// <param name="mode">模式。</param>
    /// <returns>预期文本。</returns>
    public static string ModeEvent(SandboxMode mode) => $"sandbox/mode:{{\"mode\":\"{SandboxModes.ToWire(mode)}\"}}";

    /// <summary>预期文本：一条 `approval/policy` 事件。</summary>
    /// <param name="policy">策略。</param>
    /// <returns>预期文本。</returns>
    public static string PolicyEvent(ApprovalPolicy policy) =>
        $"approval/policy:{{\"policy\":\"{ApprovalPolicies.ToWire(policy)}\"}}";

    /// <summary>读 `permissions` 投影单元的宿主状态（四键对象）。</summary>
    /// <param name="ctx">装配好的上下文。</param>
    /// <param name="session">要读的会话。</param>
    /// <returns>状态对象。</returns>
    public static JsonObject State(Context ctx, Session session)
    {
        var found = Projections(ctx).TryGetState(session, PermissionPresetPayloads.ProjectionKey, out var state);
        Assert.True(found, "the permissions projection key must be registered");
        return Assert.IsType<JsonObject>(state);
    }

    /// <summary>读 `permissions` 客户端视图（`{ currentValue }`）。</summary>
    /// <param name="ctx">装配好的上下文。</param>
    /// <param name="session">要读的会话。</param>
    /// <returns>视图对象。</returns>
    public static JsonObject View(Context ctx, Session session)
    {
        var values = Projections(ctx).Snapshot(session).Values;
        Assert.True(values.TryGetValue(PermissionPresetPayloads.ProjectionKey, out var value));
        return Assert.IsType<JsonObject>(value);
    }

    /// <summary>读 `permissions` 视图里的当前值。</summary>
    /// <param name="ctx">装配好的上下文。</param>
    /// <param name="session">要读的会话。</param>
    /// <returns>当前值文本。</returns>
    public static string CurrentValue(Context ctx, Session session) =>
        View(ctx, session)["currentValue"]!.GetValue<string>();

    private static Dictionary<string, object?> SandboxPolicyRaw(SandboxMode mode) =>
        new(StringComparer.Ordinal)
        {
            ["mode"] = SandboxModes.ToWire(mode),
            ["workspaceRoot"] = "/fallback",
        };

    private static Dictionary<string, object?> ApprovalRaw(ApprovalPolicy policy) =>
        new(StringComparer.Ordinal)
        {
            ["policy"] = ApprovalPolicies.ToWire(policy),
        };

    /// <summary>把配置记录翻成内核交给插件的原始字典。</summary>
    /// <param name="config">配置记录。</param>
    /// <returns>原始字典。</returns>
    public static Dictionary<string, object?> RawConfig(PermissionPresetConfig config)
    {
        var presets = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, spec) in config.Presets)
        {
            var entry = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["sandbox"] = SandboxModes.ToWire(spec.Sandbox),
                ["approval"] = ApprovalPolicies.ToWire(spec.Approval),
            };
            if (spec.Name is not null)
            {
                entry["name"] = spec.Name;
            }

            if (spec.Description is not null)
            {
                entry["description"] = spec.Description;
            }

            presets[name] = entry;
        }

        var raw = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["presets"] = presets,
        };
        var defaultPreset = config.DefaultPreset?.Invoke();
        if (defaultPreset is not null)
        {
            raw["defaultPreset"] = defaultPreset;
        }

        return raw;
    }
}
