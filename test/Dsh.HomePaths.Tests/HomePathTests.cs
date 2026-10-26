namespace Dsh.HomePaths.Tests;

/// <summary>改进程环境变量的用例不许与其他类并行。</summary>
/// <remarks>
/// <b>这是必要的，不是保守。</b> <c>DSH_HOME</c> 是进程级的；同程序集里另一个类同时在解析
/// "我的家目录在哪"，会读到本类刚设的值，症状是"断言里拿到别人的家目录"——
/// 而那看起来像产品 bug。
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessEnvironmentCollection
{
    /// <summary>集合名。</summary>
    public const string Name = "home-paths-process-environment";
}

/// <summary>临时设置一个环境变量，<see cref="Dispose"/> 时还原（含"原本没有"这种情形）。</summary>
internal sealed class EnvironmentScope : IDisposable
{
    private readonly string _name;
    private readonly string? _previous;

    internal EnvironmentScope(string name, string? value)
    {
        _name = name;
        _previous = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
    }

    public void Dispose() => Environment.SetEnvironmentVariable(_name, _previous);
}

/// <summary>上游 <c>home-paths.spec.ts</c> 的 <c>describe('dsh path helpers')</c> 那一组。</summary>
[Collection(ProcessEnvironmentCollection.Name)]
public sealed class HomePathTests
{
    private static string Home => HomePath.Homedir();

    [Fact]
    public void OwnsTheSharedDefaultDshHomeDirectoryName()
    {
        Assert.Equal(".dsh", HomePath.DshHomeDirectoryName);
        Assert.Equal("~/.dsh", HomePath.DefaultDshHomeDisplay);
        Assert.Equal(Path.Join(Home, ".dsh"), HomePath.DefaultDshHome());
    }

    [Fact]
    public void ExpandsTildePathsWithoutChangingNonTildePaths()
    {
        Assert.Equal(Home, HomePath.ExpandHomePath("~"));
        Assert.Equal(Path.Join(Home, ".dsh"), HomePath.ExpandHomePath("~/.dsh"));

        // `~\` 在**两个平台**上都展开：上游的 startsWith('~\\') 不分平台。
        Assert.Equal(Path.Join(Home, ".dsh"), HomePath.ExpandHomePath("~\\.dsh"));

        Assert.Equal("/tmp/.dsh", HomePath.ExpandHomePath("/tmp/.dsh"));

        // `~other` 不是受支持的前缀：那是别人的家，不能猜。
        Assert.Equal("~other/.dsh", HomePath.ExpandHomePath("~other/.dsh"));
    }

    [Fact]
    public void ResolvesExplicitPathBeforeTheEnvironmentAndTheDefault()
    {
        var envHome = Path.Join(Home, "env-dsh");
        var env = new Dictionary<string, string?>(StringComparer.Ordinal) { ["DSH_HOME"] = "~/env-dsh" };

        Assert.Equal(Path.GetFullPath("/tmp/explicit-dsh"), HomePath.ResolveDshHome("/tmp/explicit-dsh", env));
        Assert.Equal(envHome, HomePath.ResolveDshHome(null, env));
        Assert.Equal(HomePath.DefaultDshHome(), HomePath.ResolveDshHome(null, new Dictionary<string, string?>()));
    }

    [Fact]
    public void TreatsAnEmptyOrWhitespaceOnlyHomeVariableAsUnset()
    {
        // 一个 `DSH_HOME=` 的 shell profile 不该把整个家目录挪到当前工作目录。
        Assert.Equal(
            HomePath.DefaultDshHome(),
            HomePath.ResolveDshHome(null, new Dictionary<string, string?> { ["DSH_HOME"] = string.Empty }));
        Assert.Equal(
            HomePath.DefaultDshHome(),
            HomePath.ResolveDshHome(null, new Dictionary<string, string?> { ["DSH_HOME"] = "   " }));
    }

    [Fact]
    public void AnExplicitEmptyRootResolvesToTheWorkingDirectory()
    {
        // 上游的 `??`：空串**也算给了**，于是走 resolve('')，也就是当前工作目录。
        // 与上一条正好相反——这就是为什么不能把两条写成一条。
        Assert.Equal(
            Directory.GetCurrentDirectory(),
            HomePath.ResolveDshHome(string.Empty, new Dictionary<string, string?> { ["DSH_HOME"] = "~/ignored" }));
    }

    [Fact]
    public void ReadsTheProcessEnvironmentWhenNoMappingIsSupplied()
    {
        using var scope = new EnvironmentScope(HomePath.DshHomeEnvironmentVariable, "~/from-process");

        // 两条路的大小写语义不同：显式映射逐字符匹配，进程环境按操作系统的规矩。
        // 这一条只钉"省略映射时真的读了进程环境"——否则默认路径等于没被任何用例约束。
        Assert.Equal(Path.Join(Home, "from-process"), HomePath.ResolveDshHome());
        Assert.NotEqual(
            Path.Join(Home, "from-process"),
            HomePath.ResolveDshHome(null, new Dictionary<string, string?>()));
    }

    [Fact]
    public void JoinsChildSegmentsOntoTheResolvedHome()
    {
        using var scope = new EnvironmentScope(HomePath.DshHomeEnvironmentVariable, "~/env-dsh");

        Assert.Equal(Path.Join(Home, "env-dsh"), HomePath.DshHomePath());
        Assert.Equal(
            Path.Join(Home, "env-dsh", "storages", "cache"),
            HomePath.DshHomePath("storages", "cache"));
    }

    [Fact]
    public void LabelsAResolvedHomeByWhetherItIsTheDefaultRoot()
    {
        Assert.Equal("~/.dsh", HomePath.DshHomeDisplay(Path.GetFullPath(HomePath.DefaultDshHome())));
        Assert.Equal("$DSH_HOME", HomePath.DshHomeDisplay(Path.Join(Path.GetTempPath(), "some-other-root")));
    }

    [Fact]
    public void OwnsTheSharedDefaultAgentsHomeDirectoryName()
    {
        Assert.Equal(".agents", HomePath.AgentsHomeDirectoryName);
        Assert.Equal("~/.agents", HomePath.DefaultAgentsHomeDisplay);
        Assert.Equal(Path.Join(Home, ".agents"), HomePath.DefaultAgentsHome());
    }

    [Fact]
    public void ResolvesAnExplicitAgentsRootBeforeTheEnvironmentAndTheDefault()
    {
        var envHome = Path.Join(Home, "env-agents");
        var env = new Dictionary<string, string?> { ["DSH_AGENTS_HOME"] = "~/env-agents" };

        Assert.Equal(Path.GetFullPath("/tmp/explicit-agents"), HomePath.ResolveAgentsHome("/tmp/explicit-agents", env));
        Assert.Equal(envHome, HomePath.ResolveAgentsHome(null, env));
        Assert.Equal(HomePath.DefaultAgentsHome(), HomePath.ResolveAgentsHome(null, new Dictionary<string, string?>()));
    }

    [Fact]
    public void TreatsAnEmptyOrWhitespaceOnlyAgentsVariableAsUnset()
    {
        Assert.Equal(
            HomePath.DefaultAgentsHome(),
            HomePath.ResolveAgentsHome(null, new Dictionary<string, string?> { ["DSH_AGENTS_HOME"] = string.Empty }));
        Assert.Equal(
            HomePath.DefaultAgentsHome(),
            HomePath.ResolveAgentsHome(null, new Dictionary<string, string?> { ["DSH_AGENTS_HOME"] = "   " }));
    }

    [Fact]
    public void LabelsAResolvedAgentsRootByWhetherItIsTheDefaultRoot()
    {
        Assert.Equal("~/.agents", HomePath.AgentsHomeDisplay(Path.GetFullPath(HomePath.DefaultAgentsHome())));
        Assert.Equal("$DSH_AGENTS_HOME", HomePath.AgentsHomeDisplay(Path.Join(Path.GetTempPath(), "some-other-root")));
    }

    /// <summary>上游那张 5 行的 <c>it.each</c> 表。</summary>
    public static TheoryData<string?, string> CacheRows => new()
    {
        { null, Path.Join(Home, ".dsh") },
        { string.Empty, Path.Join(Home, ".dsh") },
        { "   ", Path.Join(Home, ".dsh") },
        { "~/env-dsh", Path.Join(Home, "env-dsh") },
        { "./relative-dsh", Path.GetFullPath("./relative-dsh") },
    };

    [Theory]
    [MemberData(nameof(CacheRows))]
    public void ResolvesCachePathsWithTheHomeVariable(string? variable, string expectedRoot)
    {
        using var scope = new EnvironmentScope(HomePath.DshHomeEnvironmentVariable, variable);

        Assert.Equal(Path.Join(expectedRoot, "cache"), HomePath.DshCachePath());
        Assert.Equal(
            Path.Join(expectedRoot, "cache", "models", "index.json"),
            HomePath.DshCachePath("models", "index.json"));
    }

    [Fact]
    public void ResolvesConfiguredCacheRootsBeforeTheEnvironment()
    {
        using var scope = new EnvironmentScope(HomePath.DshHomeEnvironmentVariable, "~/env-dsh");

        Assert.Equal(
            Path.Join(Home, "explicit-dsh", "cache"),
            HomePath.DshCachePath(new DshCachePathOptions("~/explicit-dsh")));

        Assert.Equal(
            Path.GetFullPath(Path.Join(".", "explicit-dsh", "cache", "attachments", "request-images")),
            HomePath.DshCachePath(new DshCachePathOptions("./explicit-dsh"), "attachments", "request-images"));

        // 给了 options 但没给 DshHome：回到环境那一级，而不是回到默认值。
        Assert.Equal(
            Path.Join(Home, "env-dsh", "cache", "attachments"),
            HomePath.DshCachePath(new DshCachePathOptions(), "attachments"));
    }

    /// <summary>一条根与另一条根互不继承（上游没有这条，但两个变量名字太像）。</summary>
    [Fact]
    public void KeepsTheSharedAgentsRootIndependentOfTheHarnessHome()
    {
        var env = new Dictionary<string, string?>
        {
            ["DSH_HOME"] = "~/only-harness",
        };

        Assert.Equal(Path.Join(Home, "only-harness"), HomePath.ResolveDshHome(null, env));
        Assert.Equal(HomePath.DefaultAgentsHome(), HomePath.ResolveAgentsHome(null, env));
    }

    /// <summary>显示形式永远是符号，不出绝对路径。</summary>
    [Fact]
    public void NeverLeaksAnAbsolutePathThroughTheDisplayForm()
    {
        var configured = Path.Join(Path.GetTempPath(), "leaky", "dsh");

        var display = HomePath.DshHomeDisplay(configured);

        Assert.Equal("$DSH_HOME", display);
        Assert.DoesNotContain(Path.GetTempPath(), display, StringComparison.Ordinal);
    }

    /// <summary>拼段之后仍然是绝对、归一化的（`..` 与空段都吃掉）。</summary>
    [Fact]
    public void NormalizesSegmentsBeforeReturning()
    {
        using var scope = new EnvironmentScope(HomePath.DshHomeEnvironmentVariable, "~/normalized");

        Assert.Equal(
            Path.Join(Home, "normalized", "a", "c"),
            HomePath.DshHomePath("a", "..", "a", "c"));

        // 空段不能留下尾部分隔符：上游 `path.join(root, '')` 给的是 root 本身。
        Assert.Equal(Path.Join(Home, "normalized"), HomePath.DshHomePath(string.Empty));

        // ⚠️ 上一行对"削尾部分隔符"其实**没有牙齿**：`Path.Join(root, "")` 本来就等于 root
        // （实测：去掉 Normalize 之后它照样绿）。真正会产生尾部斜杠的是**段自己带斜杠**，
        // 所以判据要落在这一句上。
        Assert.Equal(Path.Join(Home, "normalized", "a"), HomePath.DshHomePath("a/"));
    }
}
