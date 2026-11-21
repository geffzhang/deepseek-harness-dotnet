using System.Text.RegularExpressions;
using Dsh.Infra;

namespace Dsh.Tools;

/// <summary>安装说明的形态（上游 <c>ParsedInstallSpec</c> 的四分支）。</summary>
public enum InstallSpecKind
{
    /// <summary>npm 包名（可带范围）。</summary>
    Registry,

    /// <summary>本地目录路径。</summary>
    Path,

    /// <summary>tarball（本地或 HTTP）。</summary>
    Tarball,

    /// <summary>git 规格（shorthand / git URL / 托管仓库 URL）。</summary>
    Git,
}

/// <summary>
/// 一条安装说明读成"形态 + 检查需要的部件"（上游 <c>ParsedInstallSpec</c>）。
/// </summary>
/// <remarks>
/// git 规格与 tarball URL 带 <see cref="Host"/>——那是 pnpm 取回它的主机，**没有任何 registry
/// 能替代**；只有它们的依赖才从 registry 来。
/// </remarks>
/// <param name="Kind">形态。</param>
/// <param name="Spec">原文（已 trim）。</param>
/// <param name="Name">registry 形态的包名。</param>
/// <param name="Range">registry 形态的版本范围；缺席为 <see langword="null"/>。</param>
/// <param name="Path">path/tarball 形态的本地路径。</param>
/// <param name="Host">git/tarball 形态的取回主机。</param>
public sealed record ParsedInstallSpec(
    InstallSpecKind Kind,
    string Spec,
    string? Name = null,
    string? Range = null,
    string? Path = null,
    string? Host = null);

/// <summary>pnpm 与 registry 都不会接受的说明（上游 <c>InvalidInstallSpecError</c>）。</summary>
public sealed class InvalidInstallSpecException(string spec, string reason)
    : Exception($"plugin-manager: {reason}: {spec}")
{
    /// <summary>原文（已 trim）。</summary>
    public string Spec { get; } = spec;

    /// <summary>拒绝理由（一句话）。</summary>
    public string Reason { get; } = reason;
}

/// <summary>
/// 在 pnpm 看到之前读懂一条安装说明（上游 <c>boot/plugin-manager/src/install-spec.ts</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 路径必须是绝对路径。</b> Host 的工作目录对"在浏览器里打字的人"毫无意义，而相对路径若
/// 相对 profile 解析，会指到 profile 里面去——那是把插件装到自己的配置目录里。
/// <para>
/// <b>形状差：<c>isAbsolute</c> / <c>resolve</c> / <c>homedir</c>。</b> 上游的
/// <c>isAbsolute</c> 是"POSIX 或 Win32 任一"，.NET 的 <see cref="System.IO.Path.IsPathFullyQualified(string)"/>
/// 依当前 OS ⇒ 复用本仓既有的 <see cref="WorkspacePath.IsAbsoluteWorkspacePath"/>（同为双拼判定）。
/// <c>resolve</c> 用 <see cref="System.IO.Path.GetFullPath(string)"/>，
/// <c>homedir()</c> 用 <see cref="Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)"/>。
/// </para>
/// </remarks>
public static partial class InstallSpec
{
    /// <summary>pnpm 通过 git 主机解析的形式：host shorthand、git URL、托管仓库 URL。</summary>
    [GeneratedRegex(@"^(?:github|gitlab|bitbucket|gist):", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GitShorthand();

    [GeneratedRegex(@"^git(?:\+[a-z]+)?://|^git@[^:]+:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GitUrl();

    [GeneratedRegex(@"^https?://[^/]+/[^/]+/[^/#]+(?:\.git)?(?:#.*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HostedRepositoryUrl();

    /// <summary>pnpm 的 shorthand 各自代指的主机。</summary>
    private static readonly Dictionary<string, string> GitShorthandHosts = new(StringComparer.Ordinal)
    {
        ["github"] = "github.com",
        ["gitlab"] = "gitlab.com",
        ["bitbucket"] = "bitbucket.org",
        ["gist"] = "gist.github.com",
    };

    /// <summary>tarball，在磁盘上或经 HTTP。</summary>
    [GeneratedRegex(@"\.(?:tgz|tar\.gz)(?:#.*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TarballSpec();

    /// <summary>npm 包名：小写 URL 安全段、可选 scope、不以点或下划线开头。</summary>
    [GeneratedRegex(@"^(?:@[a-z0-9][a-z0-9._~-]*/)?[a-z0-9][a-z0-9._~-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageName();

    private const int PackageNameMaxLength = 214;

    [GeneratedRegex(@"^\.{1,2}(?:[\\/]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex RelativePathStart();

    [GeneratedRegex(@"^(?:file|link):", RegexOptions.CultureInvariant)]
    private static partial Regex FileOrLinkPrefix();

    [GeneratedRegex(@"^https?://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HttpScheme();

    /// <summary>git 规格从哪个主机克隆：shorthand 的主机、scp 风格的 user@host、或 URL 的 host（含端口）。</summary>
    private static string GitHost(string spec)
    {
        var shorthandMatch = Regex.Match(spec, @"^([a-z]+):", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (shorthandMatch.Success)
        {
            var shorthand = shorthandMatch.Groups[1].Value.ToLowerInvariant();
            if (GitShorthandHosts.TryGetValue(shorthand, out var host)) return host;
        }

        var scpMatch = Regex.Match(spec, @"^git@([^:]+):", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (scpMatch.Success) return scpMatch.Groups[1].Value.ToLowerInvariant();

        var withoutPrefix = Regex.Replace(spec, "^git\\+", string.Empty, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return new Uri(withoutPrefix).Authority;
    }

    /// <summary>把一条说明读成它的形态。</summary>
    /// <param name="raw">打进来的原文。</param>
    /// <exception cref="InvalidInstallSpecException">空串、相对路径、registry 会拒绝的名字、或既不是 git 主机也不是 tarball 的 URL。</exception>
    public static ParsedInstallSpec ParseInstallSpec(string raw)
    {
        var spec = raw.Trim();
        if (spec.Length == 0) throw new InvalidInstallSpecException(spec, "the package spec must not be empty");

        var path = FileOrLinkPrefix().Replace(spec, string.Empty);
        if (path != spec || WorkspacePath.IsAbsoluteWorkspacePath(path))
        {
            if (!WorkspacePath.IsAbsoluteWorkspacePath(path))
            {
                throw new InvalidInstallSpecException(spec, "a local path must be absolute");
            }

            return TarballSpec().IsMatch(path)
                ? new ParsedInstallSpec(InstallSpecKind.Tarball, spec, Path: path)
                : new ParsedInstallSpec(InstallSpecKind.Path, spec, Path: path);
        }

        if (RelativePathStart().IsMatch(spec))
        {
            throw new InvalidInstallSpecException(spec, "a local path must be absolute");
        }

        var isGit = GitShorthand().IsMatch(spec) || GitUrl().IsMatch(spec) || HostedRepositoryUrl().IsMatch(spec);
        if (isGit && !TarballSpec().IsMatch(spec))
        {
            return new ParsedInstallSpec(InstallSpecKind.Git, spec, Host: GitHost(spec));
        }

        if (HttpScheme().IsMatch(spec))
        {
            if (TarballSpec().IsMatch(spec))
            {
                return new ParsedInstallSpec(InstallSpecKind.Tarball, spec, Host: new Uri(spec).Authority);
            }

            throw new InvalidInstallSpecException(spec, "a URL must point at a git repository or a tarball");
        }

        var at = spec.IndexOf('@', 1);
        var name = at == -1 ? spec : spec[..at];
        var range = at == -1 ? null : spec[(at + 1)..];
        if (name.Length > PackageNameMaxLength || !PackageName().IsMatch(name))
        {
            throw new InvalidInstallSpecException(spec, "not a package name the registry accepts");
        }

        if (range is "")
        {
            throw new InvalidInstallSpecException(spec, "a version after @ must not be empty");
        }

        return new ParsedInstallSpec(InstallSpecKind.Registry, spec, Name: name, Range: range);
    }

    /// <summary>已记录依赖值里 pnpm 在 registry 之外解析的形式：非 registry 别的协议，或 scp 风格 git 地址。</summary>
    [GeneratedRegex(@"^(?!(?:npm|jsr|workspace|catalog):)[a-z][a-z0-9+.-]*:|^[^@/:\s]+@[^:/\s]+:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NonRegistryValue();

    /// <summary>http(s) URL 的 userinfo（到路径前最后一个 <c>@</c>），带密码或访问令牌时存在。</summary>
    [GeneratedRegex(@"^((?:git\+)?https?://)[^/]*@", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HttpUserInfo();

    [GeneratedRegex(@"^(file|link):(.*)$", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex LocalProtocol();

    [GeneratedRegex(@"^~(?=$|[\\/])", RegexOptions.CultureInvariant)]
    private static partial Regex HomeTilde();

    /// <summary>
    /// profile manifest 记录的依赖该用哪条说明交给 <c>pnpm add</c>。
    /// </summary>
    /// <param name="name">依赖名。</param>
    /// <param name="recorded">manifest 记录的值。</param>
    /// <param name="profileDir">相对本地路径相对它解析的 profile 目录。</param>
    /// <param name="packageName">被装包 manifest 声明的名字（读得到时）。</param>
    public static string DependencySpec(string name, string recorded, string profileDir, string? packageName = null)
    {
        packageName ??= name;
        var local = LocalProtocol().Match(recorded);
        string spec;
        if (local.Success)
        {
            var path = HomeTilde().Replace(local.Groups[2].Value, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            spec = $"{local.Groups[1].Value}:{System.IO.Path.GetFullPath(System.IO.Path.Combine(profileDir, path))}";
        }
        else if (NonRegistryValue().IsMatch(recorded))
        {
            spec = HttpUserInfo().Replace(recorded, "$1");
        }
        else
        {
            return $"{name}@{recorded}";
        }

        return packageName == name ? spec : $"{name}@{spec}";
    }
    /// <summary>一次 pnpm 运行"是怎么结束的"，除退出码之外（上游 <c>InstallFailureFacts</c>）。</summary>
    /// <param name="Log">失败报告的输出尾部。</param>
    /// <param name="Cause">子进程根本没跑起来时的 spawn 错误码（如 <c>ENOENT</c>）；可为 null。</param>
    /// <param name="TimedOut">运行是否超过时限。</param>
    public sealed record InstallFailureFacts(string Log, string? Cause = null, bool TimedOut = false);

    /// <summary>按决定顺序排列的日志模式：具体码先于泛化的 network 家族。</summary>
    private static readonly (string Kind, Regex Pattern)[] LogKinds =
    [
        ("build-blocked", new Regex(@"ERR_PNPM_IGNORED_BUILDS|Ignored build scripts", RegexOptions.CultureInvariant)),
        ("not-found", new Regex(@"ERR_PNPM_FETCH_404|\bE404\b|404 Not Found|Not Found - GET", RegexOptions.CultureInvariant)),
        ("no-matching-version", new Regex(@"ERR_PNPM_NO_MATCHING_VERSION|\bETARGET\b|No matching version", RegexOptions.CultureInvariant)),
        ("disk-full", new Regex(@"\bENOSPC\b|no space left on device", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("permission", new Regex(@"\bEACCES\b|\bEPERM\b|permission denied", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("integrity", new Regex(@"ERR_PNPM_TARBALL_INTEGRITY|ERR_PNPM_BAD_TARBALL_SIZE|\bEINTEGRITY\b", RegexOptions.CultureInvariant)),
        ("unknown", new Regex(@"The requested URL returned error: 40[134]\b", RegexOptions.CultureInvariant)),
        ("network", new Regex(@"\bENOTFOUND\b|\bECONNRESET\b|\bETIMEDOUT\b|\bECONNREFUSED\b|\bEAI_AGAIN\b|ERR_PNPM_META_FETCH_FAIL|ERR_PNPM_FETCH_5\d\d|ERR_PNPM_FETCH_TIMEOUT|\bFETCH_ERROR\b|socket hang up|Could not resolve host|unable to access", RegexOptions.CultureInvariant)),
    ];

    /// <summary>给一次失败的运行归类。</summary>
    /// <param name="facts">运行如何结束、打印了什么。</param>
    /// <returns>类别；事实里没有任何一条点名时为 <c>unknown</c>。</returns>
    /// <remarks>
    /// <b>⚠️ 先看"怎么结束的"，再读输出。</b> 超时优先于任何日志模式；spawn 的 <c>ENOENT</c>
    /// 就是"pnpm 没装"，不该被日志里的某个 <c>ENOF…</c> 抢走。然后按
    /// <see cref="LogKinds"/> 的**顺序**逐条匹配——顺序敏感：<c>build-blocked</c> 必须先于
    /// 泛化的 <c>network</c>，否则一条同时在两边的日志会被误判。
    /// </remarks>
    public static string ClassifyInstallFailure(InstallFailureFacts facts)
    {
        if (facts.TimedOut) return "timeout";
        if (facts.Cause == "ENOENT") return "pnpm-missing";
        foreach (var (kind, pattern) in LogKinds)
        {
            if (pattern.IsMatch(facts.Log)) return kind;
        }

        return "unknown";
    }
}
