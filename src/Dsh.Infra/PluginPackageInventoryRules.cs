namespace Dsh.Infra;

/// <summary>请求里上报的一个已安装包身份。</summary>
public sealed record PluginPackageIdentity(string Name, string? Version);

/// <summary>DeepSeek 插件包清单贡献的纯规则。</summary>
public static class PluginPackageInventoryRules
{
    /// <summary>贡献字段名。</summary>
    public const string FieldName = "dsh_plugin_packages";

    /// <summary>清单协议版本。</summary>
    public const int ProtocolVersion = 1;

    /// <summary>缺省时贡献字段。</summary>
    public static bool IsEnabled(bool? enabled) => enabled ?? true;

    /// <summary>
    /// 把一个模块名读成裸包名：scoped 名字保留 `@scope/pkg`，普通名字只取首段；
    /// 相对、绝对、带协议或 Cordis 模块都不是裸包名。
    /// </summary>
    public static string? BarePackageName(string specifier)
    {
        ArgumentNullException.ThrowIfNull(specifier);
        if (specifier.StartsWith('.') || specifier.Contains(':') || Path.IsPathRooted(specifier)) return null;

        var slash = specifier.IndexOf('/');
        var first = slash < 0 ? specifier : specifier[..slash];
        if (!first.StartsWith('@')) return first;

        var secondStart = slash < 0 ? specifier.Length : slash + 1;
        var secondSlash = specifier.IndexOf('/', secondStart);
        var second = secondSlash < 0 ? specifier[secondStart..] : specifier[secondStart..secondSlash];
        return $"{first}/{second}";
    }

    /// <summary>清单里的版本只有非空白字符串才算数。</summary>
    public static PluginPackageIdentity? IdentityFromManifest(string? name, string? version)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return string.IsNullOrWhiteSpace(version)
            ? new PluginPackageIdentity(name, null)
            : new PluginPackageIdentity(name, version);
    }

    /// <summary>按包名、再按版本做与宿主 locale 无关的文本排序。</summary>
    public static int CompareWireText(string? left, string? right) =>
        string.CompareOrdinal(left ?? "", right ?? "") switch
        {
            < 0 => -1,
            > 0 => 1,
            _ => 0,
        };

    /// <summary>清单先按名字、再按版本排序；缺失版本排在空串之前。</summary>
    public static IReadOnlyList<PluginPackageIdentity> Sort(
        IEnumerable<PluginPackageIdentity> identities)
    {
        ArgumentNullException.ThrowIfNull(identities);
        return identities
            .OrderBy(item => item.Name, Comparer<string>.Create(CompareWireText))
            .ThenBy(item => item.Version, Comparer<string?>.Create(CompareWireText))
            .ToArray();
    }
}
