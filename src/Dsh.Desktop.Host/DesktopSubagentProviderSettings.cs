namespace Dsh.Desktop.Host;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Cordis;

/// <summary>
/// 桌面配置文件中一个已解析的外部子代理 provider 条目（N037 Host 设置装配）。
/// </summary>
/// <remarks>
/// <b>配置即真相。</b> 桌面 `config.json` 是 cordis 条目数组；本装配只读
/// <c>name == "desktop-subagent-providers"</c> 的条目，不读环境变量、不猜默认后端。
/// 解析与校验全部在触碰 <see cref="Context"/> 之前完成，避免半装后才发现第二条配置写错。
/// </remarks>
public abstract record ConfiguredSubagentProvider(string Backend, string ProviderName)
{
    /// <summary>把已校验的条目真正注册进当前宿主上下文。</summary>
    internal abstract IEffectHandle Install(Context ctx);
}

/// <summary><c>dsh-sdk</c> 后端条目。</summary>
public sealed record ConfiguredSdkProvider(string ProviderName, SdkSubagentConfig Config)
    : ConfiguredSubagentProvider("dsh-sdk", ProviderName)
{
    internal override IEffectHandle Install(Context ctx) => SdkSubagentProvider.Install(ctx, Config);
}

/// <summary><c>acp</c> 后端条目。</summary>
public sealed record ConfiguredAcpProvider(string ProviderName, AcpSubagentConfig Config)
    : ConfiguredSubagentProvider("acp", ProviderName)
{
    internal override IEffectHandle Install(Context ctx) => AcpSubagentProvider.Install(ctx, Config);
}

/// <summary><c>codex</c> 后端条目。</summary>
public sealed record ConfiguredCodexProvider(string ProviderName, CodexSubagentConfig Config)
    : ConfiguredSubagentProvider("codex", ProviderName)
{
    internal override IEffectHandle Install(Context ctx) => CodexSubagentProvider.Install(ctx, Config);
}

/// <summary><c>claude-code</c> 后端条目。</summary>
public sealed record ConfiguredClaudeCodeProvider(string ProviderName, ClaudeCodeSubagentConfig Config)
    : ConfiguredSubagentProvider("claude-code", ProviderName)
{
    internal override IEffectHandle Install(Context ctx) => ClaudeCodeSubagentProvider.Install(ctx, Config);
}

/// <summary>
/// 从桌面 `config.json` 读取、校验并装配外部子代理 provider（上游 Host-owned Subagent 设置装配）。
/// </summary>
/// <remarks>
/// <para>
/// <b>条目形状：</b>
/// <c>{"id":"subagent-providers","name":"desktop-subagent-providers","config":{"providers":[...]}}</c>。
/// 每个 provider 条目至少有 <c>backend</c>（<c>dsh-sdk</c>／<c>acp</c>／<c>codex</c>／<c>claude-code</c>）；
/// <c>providerName</c> 缺省用后端默认名；同名重复、未知后端、非法枚举与非法数值一律拒绝，
/// 与 <see cref="DesktopSubagent"/> 的 <c>modelSelection</c> 校验保持同一「响亮失败」纪律。
/// </para>
/// <para>
/// <b>缺省不改启动行为：</b>没有该条目或 <c>providers</c> 为空时，桌面仍照常启动，
/// 只是不注册任何外部 provider。四个真执行体由 §1191–§1194 落地，这一层把它们接进用户配置面。
/// </para>
/// </remarks>
public static class DesktopSubagentProviderSettings
{
    /// <summary>承载 provider 列表的 cordis 条目名。</summary>
    public const string ConfigEntryName = "desktop-subagent-providers";

    /// <summary>读取并校验配置文件里的所有 provider 条目。</summary>
    /// <param name="configPath">桌面配置文件路径（cordis 条目数组）。</param>
    /// <returns>按声明顺序排列的已校验条目；没有该条目时为空表。</returns>
    public static IReadOnlyList<ConfiguredSubagentProvider> Read(string configPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(configPath);
        if (!File.Exists(configPath)) return [];

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(File.ReadAllText(configPath));
        }
        catch (System.Text.Json.JsonException error)
        {
            throw new InvalidOperationException($"{ConfigEntryName}: config file is not valid JSON", error);
        }
        if (parsed is not JsonArray entries)
        {
            throw new InvalidOperationException($"{ConfigEntryName}: config file must be a top-level array of entries");
        }

        var sections = new List<JsonObject>();
        foreach (var entry in entries)
        {
            if (entry is JsonObject item
                && item["name"] is JsonValue name
                && name.TryGetValue<string>(out var text)
                && string.Equals(text, ConfigEntryName, StringComparison.Ordinal))
            {
                sections.Add(item);
            }
        }
        if (sections.Count == 0) return [];
        if (sections.Count > 1)
        {
            throw new InvalidOperationException($"{ConfigEntryName}: duplicate configuration entry");
        }

        if (sections[0]["config"] is not JsonObject section)
        {
            throw new InvalidOperationException($"{ConfigEntryName}: expected config to be an object");
        }
        if (!section.ContainsKey("providers")) return [];
        if (section["providers"] is not JsonArray providers)
        {
            throw new InvalidOperationException($"{ConfigEntryName}: expected providers to be an array");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var resolved = new List<ConfiguredSubagentProvider>(providers.Count);
        foreach (var node in providers)
        {
            if (node is not JsonObject fields)
            {
                throw new InvalidOperationException($"{ConfigEntryName}: expected each provider to be an object");
            }
            var configured = ParseOne(fields);
            if (!seen.Add(configured.ProviderName))
            {
                throw new InvalidOperationException($"{ConfigEntryName}: duplicate provider name \"{configured.ProviderName}\"");
            }
            resolved.Add(configured);
        }
        return resolved;
    }

    /// <summary>把配置条目装配进已挂载 <c>SubagentRuntime</c> 的宿主上下文。</summary>
    /// <param name="ctx">宿主上下文。</param>
    /// <param name="configPath">桌面配置文件路径。</param>
    /// <returns>注册句柄；宿主上下文销毁时自动卸载全部 provider。</returns>
    public static IEffectHandle Install(Context ctx, string configPath)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var providers = Read(configPath);
        var handles = new List<IEffectHandle>(providers.Count);
        try
        {
            foreach (var provider in providers)
            {
                handles.Add(provider.Install(ctx));
            }
        }
        catch
        {
            for (var index = handles.Count - 1; index >= 0; index--)
            {
                handles[index].Dispose();
            }
            throw;
        }
        return new RegisteredProviders(handles);
    }

    private static ConfiguredSubagentProvider ParseOne(JsonObject fields)
    {
        var backend = RequiredString(fields, "backend");
        return backend switch
        {
            "dsh-sdk" => ParseSdk(fields),
            "acp" => ParseAcp(fields),
            "codex" => ParseCodex(fields),
            "claude-code" => ParseClaudeCode(fields),
            _ => throw new InvalidOperationException($"{ConfigEntryName}: unknown backend \"{backend}\""),
        };
    }

    private static ConfiguredSubagentProvider ParseSdk(JsonObject fields)
    {
        var name = OptionalString(fields, "providerName") ?? SdkSubagentConfig.DefaultProviderName;
        var config = new SdkSubagentConfig
        {
            ProviderName = name,
            DshHome = RequiredString(fields, "dshHome"),
            DshBin = OptionalString(fields, "dshBin"),
            Profile = OptionalString(fields, "profile") ?? SdkSubagentConfig.DefaultProfile,
            Patches = OptionalStringArray(fields, "patches") ?? [],
            Provider = OptionalString(fields, "provider") ?? SdkSubagentConfig.DefaultProvider,
            Model = OptionalString(fields, "model") ?? SdkSubagentConfig.DefaultModel,
            MaxTokens = OptionalPositiveInt(fields, "maxTokens"),
            Env = OptionalEnv(fields, "env") ?? new Dictionary<string, string>(StringComparer.Ordinal),
            ShutdownTimeoutMs = OptionalPositiveNumber(fields, "shutdownTimeoutMs") ?? SdkSubagentConfig.DefaultShutdownTimeoutMs,
            DisposeEofGraceMs = OptionalPositiveNumber(fields, "disposeEofGraceMs") ?? SdkSubagentConfig.DefaultDisposeEofGraceMs,
            DisposeGraceMs = OptionalPositiveNumber(fields, "disposeGraceMs") ?? SdkSubagentConfig.DefaultDisposeGraceMs,
        };
        config.Validate();
        return new ConfiguredSdkProvider(name, config);
    }

    private static ConfiguredSubagentProvider ParseAcp(JsonObject fields)
    {
        var name = OptionalString(fields, "providerName") ?? AcpSubagentConfig.DefaultProviderName;
        var permission = OptionalString(fields, "permission") switch
        {
            null or "reject" => AcpSubagentPermissionPolicy.Reject,
            "allow" => AcpSubagentPermissionPolicy.Allow,
            var other => throw new InvalidOperationException($"{ConfigEntryName}: unknown acp permission \"{other}\""),
        };
        var config = new AcpSubagentConfig
        {
            ProviderName = name,
            Command = RequiredString(fields, "command"),
            Args = OptionalStringArray(fields, "args") ?? [],
            Permission = permission,
            Env = OptionalEnv(fields, "env") ?? new Dictionary<string, string>(StringComparer.Ordinal),
            DisposeEofGraceMs = OptionalPositiveNumber(fields, "disposeEofGraceMs") ?? AcpSubagentConfig.DefaultDisposeEofGraceMs,
            DisposeGraceMs = OptionalPositiveNumber(fields, "disposeGraceMs") ?? AcpSubagentConfig.DefaultDisposeGraceMs,
        };
        config.Validate();
        return new ConfiguredAcpProvider(name, config);
    }

    private static ConfiguredSubagentProvider ParseCodex(JsonObject fields)
    {
        var name = OptionalString(fields, "providerName") ?? CodexSubagentConfig.DefaultProviderName;
        var permission = OptionalString(fields, "permissionMode") switch
        {
            null or "never" => CodexSubagentPermissionMode.Never,
            "approveForMe" => CodexSubagentPermissionMode.ApproveForMe,
            "dangerouslyBypassApprovalsAndSandbox" => CodexSubagentPermissionMode.DangerouslyBypassApprovalsAndSandbox,
            var other => throw new InvalidOperationException($"{ConfigEntryName}: unknown codex permissionMode \"{other}\""),
        };
        var config = new CodexSubagentConfig
        {
            ProviderName = name,
            Command = OptionalString(fields, "command") ?? CodexSubagentConfig.DefaultCommand,
            Args = OptionalStringArray(fields, "args") ?? CodexSubagentConfig.DefaultArgs,
            Model = OptionalString(fields, "model"),
            PermissionMode = permission,
            Env = OptionalEnv(fields, "env") ?? new Dictionary<string, string>(StringComparer.Ordinal),
            DisposeEofGraceMs = OptionalPositiveNumber(fields, "disposeEofGraceMs") ?? CodexSubagentConfig.DefaultDisposeGraceMs,
            DisposeGraceMs = OptionalPositiveNumber(fields, "disposeGraceMs") ?? CodexSubagentConfig.DefaultDisposeGraceMs,
        };
        config.Validate();
        return new ConfiguredCodexProvider(name, config);
    }

    private static ConfiguredSubagentProvider ParseClaudeCode(JsonObject fields)
    {
        var name = OptionalString(fields, "providerName") ?? ClaudeCodeSubagentConfig.DefaultProviderName;
        var permission = OptionalString(fields, "permissionMode") switch
        {
            null or "dontAsk" => ClaudeCodeSubagentPermissionMode.DontAsk,
            "acceptEdits" => ClaudeCodeSubagentPermissionMode.AcceptEdits,
            "auto" => ClaudeCodeSubagentPermissionMode.Auto,
            "plan" => ClaudeCodeSubagentPermissionMode.Plan,
            "bypassPermissions" => ClaudeCodeSubagentPermissionMode.BypassPermissions,
            var other => throw new InvalidOperationException($"{ConfigEntryName}: unknown claude-code permissionMode \"{other}\""),
        };
        var config = new ClaudeCodeSubagentConfig
        {
            ProviderName = name,
            Command = OptionalString(fields, "command") ?? "claude",
            Args = OptionalStringArray(fields, "args") ?? [],
            Model = OptionalString(fields, "model"),
            PermissionMode = permission,
            Env = OptionalEnv(fields, "env") ?? new Dictionary<string, string>(StringComparer.Ordinal),
            DisposeEofGraceMs = OptionalPositiveNumber(fields, "disposeEofGraceMs") ?? ClaudeCodeSubagentConfig.DefaultDisposeGraceMs,
            DisposeGraceMs = OptionalPositiveNumber(fields, "disposeGraceMs") ?? ClaudeCodeSubagentConfig.DefaultDisposeGraceMs,
        };
        config.Validate();
        return new ConfiguredClaudeCodeProvider(name, config);
    }

    private static string RequiredString(JsonObject obj, string key) =>
        OptionalString(obj, key) ?? throw new InvalidOperationException($"{ConfigEntryName}: expected nonempty '{key}'");

    private static string? OptionalString(JsonObject obj, string key)
    {
        if (!obj.ContainsKey(key)) return null;
        if (obj[key] is not JsonValue value || !value.TryGetValue<string>(out var text))
        {
            throw new InvalidOperationException($"{ConfigEntryName}: expected '{key}' to be a string");
        }
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static IReadOnlyList<string>? OptionalStringArray(JsonObject obj, string key)
    {
        if (!obj.ContainsKey(key)) return null;
        if (obj[key] is not JsonArray array)
        {
            throw new InvalidOperationException($"{ConfigEntryName}: expected '{key}' to be an array of strings");
        }
        var items = new List<string>(array.Count);
        foreach (var node in array)
        {
            if (node is not JsonValue value || !value.TryGetValue<string>(out var text) || string.IsNullOrEmpty(text))
            {
                throw new InvalidOperationException($"{ConfigEntryName}: expected '{key}' to be an array of strings");
            }
            items.Add(text);
        }
        return items;
    }

    private static double? OptionalPositiveNumber(JsonObject obj, string key)
    {
        if (!obj.ContainsKey(key)) return null;
        if (obj[key] is not JsonValue value || !value.TryGetValue<double>(out var number)
            || !double.IsFinite(number) || number <= 0)
        {
            throw new InvalidOperationException($"{ConfigEntryName}: expected '{key}' to be a positive finite number");
        }
        return number;
    }

    private static int? OptionalPositiveInt(JsonObject obj, string key)
    {
        if (!obj.ContainsKey(key)) return null;
        if (obj[key] is not JsonValue value || !value.TryGetValue<int>(out var number) || number <= 0)
        {
            throw new InvalidOperationException($"{ConfigEntryName}: expected '{key}' to be a positive integer");
        }
        return number;
    }

    private static IReadOnlyDictionary<string, string>? OptionalEnv(JsonObject obj, string key)
    {
        if (!obj.ContainsKey(key)) return null;
        if (obj[key] is not JsonObject map)
        {
            throw new InvalidOperationException($"{ConfigEntryName}: expected '{key}' to be an object of strings");
        }
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (envKey, node) in map)
        {
            if (string.IsNullOrWhiteSpace(envKey)
                || node is not JsonValue value
                || !value.TryGetValue<string>(out var text))
            {
                throw new InvalidOperationException($"{ConfigEntryName}: expected '{key}' to be an object of strings");
            }
            result[envKey] = text;
        }
        return result;
    }

    private sealed class RegisteredProviders(IReadOnlyList<IEffectHandle> handles) : IEffectHandle
    {
        public string Label => ConfigEntryName;

        public EffectMeta Meta { get; } = new(ConfigEntryName);

        public bool IsDisposed { get; private set; }

        public Task Settled => Task.CompletedTask;

        public void Dispose()
        {
            if (IsDisposed) return;
            IsDisposed = true;
            for (var index = handles.Count - 1; index >= 0; index--)
            {
                handles[index].Dispose();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (IsDisposed) return;
            IsDisposed = true;
            for (var index = handles.Count - 1; index >= 0; index--)
            {
                await handles[index].DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
