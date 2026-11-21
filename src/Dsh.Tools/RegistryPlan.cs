using System.Text.RegularExpressions;

namespace Dsh.Tools;

/// <summary>安装说明的形态（上游 <c>ParsedInstallSpec</c> 的最小投影）。</summary>
public enum InstallSpecKind
{
    /// <summary>npm 包名。</summary>
    Name,

    /// <summary>git 规格（shorthand / git URL / 托管仓库 URL）。</summary>
    Git,

    /// <summary>tarball（本地或 HTTP）。</summary>
    Tarball,
}

/// <summary>
/// 一次安装的说明（上游 <c>ParsedInstallSpec</c> 的匹配相关投影，只保留 kind 与 host）。
/// </summary>
/// <param name="Kind">形态。</param>
/// <param name="Host">git/tarball 取回时用的主机；包名没有。</param>
public sealed record ParsedInstallSpec(InstallSpecKind Kind, string? Host = null);

/// <summary>一次安装失败能否被另一个 registry 改变（上游 <c>attributeFailure</c> 的返回）。</summary>
public enum FailureAttribution
{
    /// <summary>换一个 registry 可能改观。</summary>
    Registry,

    /// <summary>错误行点到了 git/tarball 取回的主机，registry 替代不了。</summary>
    SpecHost,

    /// <summary>两者都解释不了。</summary>
    Other,
}

/// <summary>pnpm 的 registry 集合（上游 <c>PluginRegistries</c>）。</summary>
/// <param name="Registry">配置的首选 registry；<see langword="null"/> 表示 pnpm 自己的配置。</param>
/// <param name="FallbackRegistries">首选之后的回退，按顺序。</param>
/// <param name="Resolved">pnpm 自己的配置**实际指向**哪个 URL；未知为 <see langword="null"/>。</param>
public sealed record PluginRegistries(
    string? Registry,
    IReadOnlyList<string?> FallbackRegistries,
    string? Resolved);

/// <summary>
/// 一次包操作按什么顺序问哪些 registry，以及一次失败到底没能触达什么（上游
/// <c>boot/plugin-manager/src/registry.ts</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 核心不变量：私有 registry 绝不回落到公共 registry。</b> 一个只在公司内网可见的包，
/// 如果查不到就转去问公共源，等于把私有包名与依赖拓扑泄漏出去。所以请求的 registry 若**不在**
/// 已配置集合里，就只问它自己。
/// <para>
/// <b>⚠️ pnpm 自己的 registry（<c>null</c>）归属要看它指向什么。</b> 只有当它指向的东西**已知是公共的**
/// （npm 官方源，或某个已配置的回退）时，它才进入集合、参与回落；指向私有或未知时，它单独被问，
/// 而选了公共 registry 时也绝不回落到它。
/// </para>
/// <para>
/// <b>⚠️ 同一个 registry 只问一次。</b> pnpm 自己的配置已经点名某个回退时，那条回退不重复出现。
/// </para>
/// <para>
/// <b>⚠️ 失败归因只读"错误行"。</b> 一行 <c>WARN deprecated ... https://github.com/...</c> 里的
/// host 只是警告里的链接，不是这次失败触达的主机——按整段日志找 host 会把"registry 超时"错判成
/// "git 主机不可达"，于是永远不去换源重试。
/// </para>
/// </remarks>
public static class RegistryPlan
{
    /// <summary>npm 官方源：pnpm 无配置时点名的那个，也是计划唯一信任为"公开"的公共源。</summary>
    public const string OfficialNpmRegistry = "https://registry.npmjs.org/";

    /// <summary>公共 npmmirror，回退配置与"是否公共"比较共用。</summary>
    public const string NpmmirrorRegistry = "https://registry.npmmirror.com/";

    /// <summary>一个 http(s) URL，pnpm 的 <c>--registry</c> 接受的形式。</summary>
    public static readonly Regex RegistryUrl = new(@"^https?://\S+$", RegexOptions.CultureInvariant);

    /// <summary>换一个 registry 可能改观的失败类别。</summary>
    private static readonly HashSet<string> NextRegistryKinds =
        new(["network", "timeout", "not-found", "no-matching-version"], StringComparer.Ordinal);

    /// <summary>pnpm 或 git 输出里报告失败的一行（相对警告/进度行）。</summary>
    private static readonly Regex ErrorLine = new(
        @"ERR_|ERROR|\berror\b|fatal:|Could not resolve|unable to access|ssh:|\bE[A-Z]{4,}\b",
        RegexOptions.CultureInvariant);

    /// <summary>把一个 registry URL 解析成 pnpm 比较用的形态：host 小写、补尾斜杠。</summary>
    /// <param name="url">配置或请求里的 registry。</param>
    /// <exception cref="ArgumentException">不是 http(s) URL。</exception>
    public static string Normalize(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"a registry must be an http(s) URL: {url}", nameof(url));
        }

        var path = parsed.PathAndQuery;
        if (!path.EndsWith('/'))
        {
            path += "/";
        }

        // 上游比的是 location.href：scheme://host[:port]/path。
        var authority = parsed.IsDefaultPort ? parsed.Host : $"{parsed.Host}:{parsed.Port}";
        return $"{parsed.Scheme}://{authority}{path}";
    }

    /// <summary>调用方没指定 registry（上游 <c>requested === undefined</c>）：交给配置的首选。</summary>
    /// <param name="configured">配置的首选、其后的回退，以及 pnpm 自己配置实际指向什么。</param>
    public static IReadOnlyList<string?> Plan(PluginRegistries configured) => PlanCore(null, Requested: false, configured);

    /// <summary>调用方显式指定了 registry（含显式 <see langword="null"/> = pnpm 自己的）。</summary>
    /// <param name="requested">调用方指定的 registry；<see langword="null"/> 表示 pnpm 自己的配置。</param>
    /// <param name="configured">配置的首选、其后的回退，以及 pnpm 自己配置实际指向什么。</param>
    public static IReadOnlyList<string?> Plan(string? requested, PluginRegistries configured) =>
        PlanCore(requested, Requested: true, configured);

    private static IReadOnlyList<string?> PlanCore(string? requested, bool Requested, PluginRegistries configured)
    {
        var own = configured.Resolved is null ? null : Normalize(configured.Resolved);
        var fallbacks = configured.FallbackRegistries.Select(f => f is null ? null : Normalize(f)).ToList();
        var ownIsPublic = own is not null
            && (own == OfficialNpmRegistry || fallbacks.Contains(own, StringComparer.Ordinal));

        string? KeyOf(string? registry) => registry is null ? own : Normalize(registry);

        var known = new List<string?>();
        var keys = new List<string?>();
        var set = new List<string?> { configured.Registry };
        set.AddRange(configured.FallbackRegistries);
        foreach (var registry in set)
        {
            if (registry is null && !ownIsPublic) continue;
            var key = KeyOf(registry);
            if (keys.Contains(key, StringComparer.Ordinal)) continue;
            known.Add(registry is null ? null : Normalize(registry));
            keys.Add(key);
        }

        // requested 缺席 ⇒ 用配置的首选；显式传值（含 null）就照传。
        var first = Requested ? requested : configured.Registry;
        var firstKey = KeyOf(first);
        var normalizedFirst = first is null ? null : Normalize(first);

        // pnpm 自己的私有/未知 registry，无论怎么被请求，都单独被问。
        if ((first is null || firstKey == own) && !ownIsPublic) return [normalizedFirst];
        if (!keys.Contains(firstKey, StringComparer.Ordinal)) return [normalizedFirst];

        var result = new List<string?> { normalizedFirst };
        for (var index = 0; index < known.Count; index += 1)
        {
            if (keys[index] != firstKey) result.Add(known[index]);
        }

        return result;
    }

    /// <summary>一次失败到底没能触达什么。</summary>
    /// <param name="kind">失败类别（pnpm 的 <c>PluginInstallFailureKind</c> 拼法）。</param>
    /// <param name="log">这次尝试打印了什么。</param>
    /// <param name="spec">这次安装的说明。</param>
    public static FailureAttribution Attribute(string kind, string log, ParsedInstallSpec spec)
    {
        if (!NextRegistryKinds.Contains(kind)) return FailureAttribution.Other;
        var host = spec.Kind is InstallSpecKind.Git or InstallSpecKind.Tarball ? spec.Host?.ToLowerInvariant() : null;
        if (host is null) return FailureAttribution.Registry;
        var named = log.Split('\n').Any(line =>
            ErrorLine.IsMatch(line) && line.ToLowerInvariant().Contains(host, StringComparison.Ordinal));
        return named ? FailureAttribution.SpecHost : FailureAttribution.Registry;
    }
}
