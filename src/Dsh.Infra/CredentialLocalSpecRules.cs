namespace Dsh.Infra;

/// <summary>credentials-local 插件配置的解析：默认只在缺席时生效。</summary>
public static class CredentialLocalSpecRules
{
    /// <summary>文档 basename；显式 path 完全取代它和 home。</summary>
    public const string CredentialsFilename = ".credentials.yaml";

    /// <summary>resolveSpec 的注入式版本：home 与 resolve 由宿主给，便於判路径来源。</summary>
    public static ResolvedCredentialSpec Resolve(
        CredentialLocalConfig config,
        Func<string?, string> resolveHome,
        Func<string, string> resolvePath)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(resolveHome);
        ArgumentNullException.ThrowIfNull(resolvePath);
        var filename = config.Path is not null
            ? resolvePath(config.Path)
            : resolvePath(Path.Combine(resolveHome(config.DshHome), CredentialsFilename));
        return new ResolvedCredentialSpec(filename, config.Watch ?? true, config.DebounceMs ?? 100);
    }
}

/// <summary>raw 插件配置；null 表示字段缺席，不是「值为空」。</summary>
public sealed record CredentialLocalConfig(
    string? Path = null,
    string? DshHome = null,
    bool? Watch = null,
    double? DebounceMs = null);

/// <summary>完全解析后的 provider 参数。</summary>
public sealed record ResolvedCredentialSpec(string Filename, bool Watch, double DebounceMs);
