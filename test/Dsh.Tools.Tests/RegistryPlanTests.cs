namespace Dsh.Tools.Tests;

/// <summary>
/// registry 选择与失败归因判据（上游 <c>boot/plugin-manager/tests/registry.spec.ts</c> 14 条 it 全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 核心不变量：私有 registry 绝不回落到公共 registry。</b> 查不到就转去问公共源，
/// 等于泄漏私有包名与依赖拓扑。
/// <para>
/// <b>⚠️ 失败归因只读"错误行"。</b> 警告里链接到的 host 不是这次失败触达的主机。
/// </para>
/// </remarks>
public sealed class RegistryPlanTests
{
    private const string Mirror = "https://registry.npmmirror.com/";
    private const string Corp = "https://npm.corp.example/";

    /// <summary>pnpm 指向 npm 官方源时的出厂配置。</summary>
    private static PluginRegistries Shipped => new(null, [Mirror], RegistryPlan.OfficialNpmRegistry);

    [Fact]
    public void NormalizeParsesAnHttpUrlIntoPnpmsComparisonForm()
    {
        Assert.Equal(Mirror, RegistryPlan.Normalize("https://REGISTRY.npmmirror.com"));
        Assert.Equal("http://npm.corp.example:4873/prefix/", RegistryPlan.Normalize("http://npm.corp.example:4873/prefix"));
        Assert.Equal(Mirror, RegistryPlan.Normalize(Mirror));
    }

    [Fact]
    public void NormalizeRefusesAnythingButAnHttpUrl()
    {
        foreach (var url in new[] { "registry.npmmirror.com", "ftp://x/", "file:///tmp", "", "https://" })
        {
            Assert.Throws<ArgumentException>(() => RegistryPlan.Normalize(url));
            Assert.False(RegistryPlan.RegistryUrl.IsMatch(url), url);
        }

        Assert.Matches(RegistryPlan.RegistryUrl, Mirror);
    }

    [Fact]
    public void AsksPnpmsOwnRegistryFirstThenFallbacksWhenOwnIsPublic()
    {
        Assert.Equal([null, Mirror], RegistryPlan.Plan(Shipped)); // requested 缺席
    }

    [Fact]
    public void MovesARequestedRegistryToTheFrontWhenItIsInTheConfiguredSet()
    {
        Assert.Equal([Mirror, null], RegistryPlan.Plan(Mirror, Shipped));
        Assert.Equal([Mirror, null], RegistryPlan.Plan("https://REGISTRY.npmmirror.com", Shipped));
        Assert.Equal([null], RegistryPlan.Plan(null, new PluginRegistries(Mirror, [], RegistryPlan.OfficialNpmRegistry)));
    }

    [Fact]
    public void AsksARegistryOutsideTheConfiguredSetAlone()
    {
        Assert.Equal([Corp], RegistryPlan.Plan(Corp, Shipped));
        Assert.Equal([Corp], RegistryPlan.Plan(new PluginRegistries(Corp, [], RegistryPlan.OfficialNpmRegistry)));
        Assert.Equal([Corp, Mirror], RegistryPlan.Plan(new PluginRegistries(Corp, [Mirror], RegistryPlan.OfficialNpmRegistry)));
    }

    [Fact]
    public void KeepsPnpmsOwnRegistryAloneWhenItNamesAPrivateOne()
    {
        var corporate = Shipped with { Resolved = Corp };
        Assert.Equal([null], RegistryPlan.Plan(corporate));          // requested 缺席
        Assert.Equal([null], RegistryPlan.Plan(null, corporate));    // 显式 null = pnpm 自己的
        Assert.Equal([Corp], RegistryPlan.Plan(Corp, corporate)); // 同一个 registry 用 URL 写也是私有那个
        Assert.Equal([Mirror], RegistryPlan.Plan(Mirror, corporate)); // 选了公共镜像就只问它
    }

    [Fact]
    public void KeepsPnpmsOwnRegistryAloneWhileWhatItNamesIsUnknown()
    {
        var unknown = Shipped with { Resolved = null };
        Assert.Equal([null], RegistryPlan.Plan(unknown));
        Assert.Equal([Mirror], RegistryPlan.Plan(Mirror, unknown));
    }

    [Fact]
    public void AsksARegistryOnceWhenPnpmsOwnConfigurationAlreadyNamesAFallback()
    {
        var mirrored = Shipped with { Resolved = Mirror };
        Assert.Equal([null], RegistryPlan.Plan(mirrored));
        Assert.Equal([Mirror], RegistryPlan.Plan(Mirror, mirrored));
        Assert.Equal([null, Corp], RegistryPlan.Plan(new PluginRegistries(null, [Mirror, Corp], Mirror)));
    }

    [Fact]
    public void ListsEachRegistryOnce()
    {
        Assert.Equal([Mirror, Corp], RegistryPlan.Plan(new PluginRegistries(Mirror, [Mirror, Corp], RegistryPlan.OfficialNpmRegistry)));

        // 重复的回退项也只问一次——而且这条的重复项**不是**首选，去重逻辑没被"排除首选"掩盖。
        Assert.Equal([Corp, Mirror], RegistryPlan.Plan(new PluginRegistries(Corp, [Mirror, Mirror], RegistryPlan.OfficialNpmRegistry)));
    }

    private static readonly ParsedInstallSpec NameSpec = new(InstallSpecKind.Registry, "dsh-x", Name: "dsh-x");
    private static readonly ParsedInstallSpec GitSpec = new(InstallSpecKind.Git, "github:acme/dsh-x", Host: "github.com");
    private static readonly ParsedInstallSpec TarballSpec = new(InstallSpecKind.Tarball, "https://cdn.example.com/dsh-x-1.0.0.tgz", Host: "cdn.example.com");

    private const string RegistryLog =
        "ERR_PNPM_META_FETCH_FAIL  GET https://registry.npmjs.org/dsh-x: getaddrinfo ENOTFOUND registry.npmjs.org";

    [Fact]
    public void LaysAFailureAnotherRegistryCanChangeAtTheRegistry()
    {
        foreach (var kind in new[] { "network", "timeout", "not-found", "no-matching-version" })
        {
            Assert.Equal(FailureAttribution.Registry, RegistryPlan.Attribute(kind, RegistryLog, NameSpec));
        }
    }

    [Fact]
    public void LaysAFailureNoRegistryWouldChangeAtNeither()
    {
        foreach (var kind in new[] { "build-blocked", "disk-full", "permission", "integrity", "pnpm-missing", "unknown" })
        {
            Assert.Equal(FailureAttribution.Other, RegistryPlan.Attribute(kind, RegistryLog, NameSpec));
        }
    }

    [Fact]
    public void LaysAFailureWhoseErrorLineNamesTheSpecHostAtThatHost()
    {
        Assert.Equal(FailureAttribution.SpecHost, RegistryPlan.Attribute(
            "network", "fatal: unable to access 'https://github.com/acme/dsh-x/': Could not resolve host: github.com", GitSpec));
        Assert.Equal(FailureAttribution.SpecHost, RegistryPlan.Attribute(
            "network", "ssh: Could not resolve hostname GITHUB.COM: nodename nor servname provided", GitSpec));
        Assert.Equal(FailureAttribution.SpecHost, RegistryPlan.Attribute(
            "network", "ERR_PNPM_FETCH_502  GET https://cdn.example.com/dsh-x-1.0.0.tgz: Bad Gateway", TarballSpec));

        // 同样的 spec，但失败在 registry 上。
        Assert.Equal(FailureAttribution.Registry, RegistryPlan.Attribute("network", RegistryLog, GitSpec));
        Assert.Equal(FailureAttribution.Registry, RegistryPlan.Attribute("network", RegistryLog, TarballSpec));
        Assert.Equal(FailureAttribution.Registry, RegistryPlan.Attribute(
            "not-found", "ERR_PNPM_FETCH_404  GET https://registry.npmjs.org/left-pad: Not Found - 404", GitSpec));
    }

    [Fact]
    public void ReadsTheHostOnlyOffErrorLines()
    {
        var log = string.Join('\n',
            "WARN  deprecated left-pad@1.0.0: see https://github.com/acme/dsh-x#readme",
            "ERR_PNPM_META_FETCH_FAIL  GET https://registry.npmjs.org/left-pad: ETIMEDOUT");
        Assert.Equal(FailureAttribution.Registry, RegistryPlan.Attribute("network", log, GitSpec));
    }

    [Fact]
    public void ReadsAFailureThatNamesNoHostAsTheRegistrys()
    {
        Assert.Equal(FailureAttribution.Registry, RegistryPlan.Attribute("network", "ECONNRESET", GitSpec));
        Assert.Equal(FailureAttribution.Registry, RegistryPlan.Attribute("network", "socket hang up", NameSpec));
    }
}
