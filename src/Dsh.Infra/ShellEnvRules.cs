namespace Dsh.Infra;

using System.Text;

/// <summary>一个被管理的 <c>DSH_*</c> 变量声明。</summary>
public sealed record ShellEnvVariable(string Description);

/// <summary>一个 shell 环境变量贡献者。</summary>
public sealed record ShellEnvContributor(
    string Name,
    IReadOnlyDictionary<string, ShellEnvVariable> Variables,
    Func<IReadOnlyDictionary<string, string?>, IReadOnlyDictionary<string, object?>> Resolve);

/// <summary>shell-env 注册表的纯校验与环境快照规则。</summary>
public static class ShellEnvRules
{
    /// <summary>受管理的环境变量前缀。</summary>
    public const string Prefix = "DSH_";

    /// <summary>保留给注册表自身的变量。</summary>
    public static readonly IReadOnlySet<string> ReservedKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "DSH_HOME",
        "DSH_SHELL",
        "DSH_SESSION_ID",
        "DSH_PROFILE",
        "DSH_PROFILE_DIR",
    };

    /// <summary>校验贡献者声明；成功返回 null，失败返回上游文案。</summary>
    public static string? ValidateContributor(
        ShellEnvContributor contributor,
        IReadOnlyCollection<string> existingNames,
        IReadOnlyDictionary<string, string> owners)
    {
        ArgumentNullException.ThrowIfNull(contributor);
        if (contributor.Name.Trim().Length == 0) return "bash env contributor name must be non-empty";
        if (existingNames.Contains(contributor.Name))
            return $"bash env contributor \"{contributor.Name}\" is already registered";

        foreach (var (key, variable) in contributor.Variables)
        {
            if (!IsValidDeclaredKey(key))
                return $"bash env contributor \"{contributor.Name}\" declared invalid key \"{key}\"";
            if (ReservedKeys.Contains(key))
                return $"bash env contributor \"{contributor.Name}\" cannot own reserved key \"{key}\"";
            if (variable.Description.Trim().Length == 0)
                return $"bash env contributor \"{contributor.Name}\" must describe \"{key}\"";
            if (owners.TryGetValue(key, out var owner))
                return $"bash env key \"{key}\" is already owned by contributor \"{owner}\"; contributor \"{contributor.Name}\" cannot also own it";
        }
        return null;
    }

    /// <summary>变量名必须是 <c>DSH_</c> 加上非空大写字母/数字/下划线。</summary>
    public static bool IsValidDeclaredKey(string key)
    {
        if (string.IsNullOrEmpty(key) || !key.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        var suffix = key[Prefix.Length..];
        if (suffix.Length == 0 || !IsUpper(suffix[0])) return false;
        foreach (var ch in suffix)
        {
            if (!IsUpper(ch) && !IsDigit(ch) && ch != '_') return false;
        }
        return true;
    }

    /// <summary>构造一次 shell 调用的受信环境覆盖层。</summary>
    public static IReadOnlyDictionary<string, string> Collect(
        string dshHome,
        string? sessionId,
        string? profileName,
        string? profileDir,
        IReadOnlyCollection<ShellEnvContributor> contributors,
        IReadOnlyDictionary<string, string?> execution)
    {
        ArgumentNullException.ThrowIfNull(contributors);
        ArgumentNullException.ThrowIfNull(execution);
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DSH_HOME"] = dshHome,
            ["DSH_SHELL"] = "1",
        };
        if (sessionId is not null) values["DSH_SESSION_ID"] = sessionId;
        if (profileName is not null) values["DSH_PROFILE"] = profileName;
        if (profileDir is not null) values["DSH_PROFILE_DIR"] = profileDir;

        foreach (var contributor in contributors.OrderBy(item => item.Name, StringComparer.Ordinal))
        {
            var resolved = contributor.Resolve(execution);
            foreach (var (rawKey, value) in resolved)
            {
                if (!contributor.Variables.ContainsKey(rawKey))
                    throw new InvalidOperationException(
                        $"bash env contributor \"{contributor.Name}\" returned undeclared key \"{rawKey}\"");
                if (value is not string text)
                    throw new InvalidOperationException(
                        $"bash env contributor \"{contributor.Name}\" returned a non-string value for \"{rawKey}\"");
                values[rawKey] = text;
            }
        }

        var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in values) sorted[key] = value;
        return sorted;
    }

    /// <summary>列出贡献变量，按变量名排序，不执行 resolver。</summary>
    public static IReadOnlyList<(string Contributor, string Key, string Description)> List(
        IReadOnlyCollection<ShellEnvContributor> contributors)
    {
        ArgumentNullException.ThrowIfNull(contributors);
        return contributors
            .SelectMany(contributor => contributor.Variables.Select(pair =>
                (contributor.Name, Key: pair.Key, pair.Value.Description)))
            .OrderBy(item => item.Key, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsUpper(char value) => value is >= 'A' and <= 'Z';

    private static bool IsDigit(char value) => value is >= '0' and <= '9';
}
