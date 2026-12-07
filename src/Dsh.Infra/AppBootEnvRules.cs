namespace Dsh.Infra;

/// <summary>一个已解析的 `.env` 层。</summary>
public sealed record EnvLayer(string Source, string Path, IReadOnlyDictionary<string, string> Values);

/// <summary>app-boot 的 bootstrap 变量门禁与环境层排序。</summary>
public static class AppBootEnvRules
{
    private static readonly HashSet<string> BootstrapNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "PATH", "HOME", "USERPROFILE", "SHELL",
        "NODE_OPTIONS", "NODE_PATH", "NODE_EXTRA_CA_CERTS",
        "LD_PRELOAD", "LD_LIBRARY_PATH", "LD_AUDIT",
        "BASH_ENV", "ENV", "SHELLOPTS", "BASHOPTS",
        "PERL5OPT", "PERL5LIB", "PYTHONSTARTUP", "PYTHONPATH", "RUBYOPT", "RUBYLIB",
        "JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "JDK_JAVA_OPTIONS", "PYTHONHOME",
        "GIT_SSH", "GIT_SSH_COMMAND", "GIT_EXTERNAL_DIFF", "GIT_PAGER", "GIT_EDITOR",
        "GIT_ASKPASS", "SSH_ASKPASS",
        "GIT_CONFIG_GLOBAL", "GIT_CONFIG_SYSTEM", "GIT_CONFIG_COUNT",
        "EDITOR", "VISUAL", "PAGER", "BROWSER",
        "DEEPSEEK_BASE_URL", "DEEPSEEK_SEARCH_BASE_URL",
        "SSL_CERT_FILE", "SSL_CERT_DIR",
        "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY",
        "REQUESTS_CA_BUNDLE", "CURL_CA_BUNDLE", "NODE_TLS_REJECT_UNAUTHORIZED",
    };

    private static readonly string[] BootstrapPrefixes = ["DSH_", "XDG_", "DYLD_", "BASH_FUNC_"];

    private static readonly HashSet<string> HomeProxyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY",
    };

    /// <summary>这个变量是否只允许来自继承的进程环境。</summary>
    public static bool IsBootstrapOnly(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var upper = name.ToUpperInvariant();
        return BootstrapNames.Contains(upper) || BootstrapPrefixes.Any(prefix => upper.StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>校验一层 `.env`；Harness-home 层额外允许代理名。</summary>
    public static void ValidateLayer(
        string binName,
        string envPath,
        string homeEnvPath,
        bool isHome,
        IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        foreach (var name in values.Keys)
        {
            if (!IsBootstrapOnly(name)) continue;
            var proxyName = HomeProxyNames.Contains(name);
            if (isHome && proxyName) continue;

            var remedy = proxyName
                ? $"export {name}, or put it in {homeEnvPath}, which does not travel with a repository"
                : $"export {name} instead of putting it in a .env file";
            throw new InvalidOperationException(
                $"{binName}: {envPath} sets \"{name}\", which only the launching environment may set"
                + " (it decides how this process starts, where its code and instructions load from, or how it"
                + $" reaches the network); {remedy}");
        }
    }

    /// <summary>按 process → project → user 排序环境层；继承值仍留在快照首位。</summary>
    public static IReadOnlyList<EnvLayer> Merge(
        IReadOnlyDictionary<string, string> inherited,
        EnvLayer? project,
        EnvLayer? user)
    {
        ArgumentNullException.ThrowIfNull(inherited);
        var layers = new List<EnvLayer>
        {
            new("process", "", new Dictionary<string, string>(inherited, StringComparer.Ordinal)),
        };
        if (project is not null) layers.Add(project);
        if (user is not null) layers.Add(user);
        return layers;
    }

    /// <summary>按层序取第一个提供该变量的值。</summary>
    public static string? Resolve(IReadOnlyList<EnvLayer> layers, string name)
    {
        ArgumentNullException.ThrowIfNull(layers);
        foreach (var layer in layers)
        {
            if (layer.Values.TryGetValue(name, out var value)) return value;
        }
        return null;
    }
}
