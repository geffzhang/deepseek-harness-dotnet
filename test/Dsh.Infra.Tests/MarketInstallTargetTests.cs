namespace Dsh.Infra.Tests;

/// <summary>
/// 从市场版本条目派生安装目标（上游
/// <c>packages/util/plugin-market-index/src/index.ts</c> 的 <c>marketInstallTarget</c>；
/// 判据 <c>tests/index.spec.ts</c> 的两条 <c>pins …</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 本片只落 2 条一对一 ＋ 补充档。</b> 同文件 <c>parseMarketIndex</c>（442 行字段级校验）
/// 留后，本片**不声明它的后果**。
/// </remarks>
public sealed class MarketInstallTargetTests
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    /// <summary>一比一 <c>:270</c>：npm 版本钉到确切版本（以及点名时的 registry）。</summary>
    [Fact]
    public void PinsNpmVersionsToTheirExactVersionAndRegistry()
    {
        Assert.Equal(
            new MarketInstallTarget("dsh-foo@1.2.3"),
            MarketInstallTargets.For("dsh-foo", new MarketVersion("1.2.3", new MarketSource.Npm())));

        Assert.Equal(
            new MarketInstallTarget("@s/dsh-foo@1.2.3", "https://r.example/"),
            MarketInstallTargets.For(
                "@s/dsh-foo",
                new MarketVersion("1.2.3", new MarketSource.Npm("https://r.example/"))));
    }

    /// <summary>一比一 <c>:276</c>：git 版本钉到 commit（以及包目录）。</summary>
    [Fact]
    public void PinsGitVersionsToTheirCommitAndPackageDirectory()
    {
        Assert.Equal(
            new MarketInstallTarget($"git+https://github.com/o/r.git#{Commit}"),
            MarketInstallTargets.For(
                "a",
                new MarketVersion("1.0.0", new MarketSource.Git("https://github.com/o/r", Commit))));

        Assert.Equal(
            new MarketInstallTarget($"git+https://gitlab.example/g/s/r.git#{Commit}&path:/packages/a"),
            MarketInstallTargets.For(
                "a",
                new MarketVersion(
                    "1.0.0",
                    new MarketSource.Git("https://gitlab.example/g/s/r.git", Commit, "packages/a"))));
    }

    /// <summary>
    /// 甲：地址已以 <c>.git</c> 结尾时**不再重复追加**。
    /// </summary>
    /// <remarks>
    /// <b>这是上游那条三元表达式里最容易写错的一半，而两条判据只覆盖了「本来没有 .git」那一档。</b>
    /// 无条件追加会产出 <c>r.git.git</c>——那个 URL 在某些主机上仍能解析，
    /// **失败会推迟到 clone 时**，比当场报错难查得多。
    /// </remarks>
    [Fact]
    public void DoesNotDoubleTheGitSuffixWhenTheUrlAlreadyEndsWithIt()
    {
        var withSuffix = MarketInstallTargets.For(
            "a",
            new MarketVersion("1.0.0", new MarketSource.Git("https://gitlab.example/g/s/r.git", Commit)));

        Assert.Equal($"git+https://gitlab.example/g/s/r.git#{Commit}", withSuffix.Spec);
        Assert.DoesNotContain(".git.git", withSuffix.Spec, StringComparison.Ordinal);
    }

    /// <summary>
    /// 乙：git 规格**不用版本号**——换版本号结果一字不变。
    /// </summary>
    /// <remarks>
    /// 上游 git 分支只读 <c>url</c>／<c>commit</c>／<c>path</c>，<c>version</c> 一个字都没用。
    /// 这条钉住它：如果有人「顺手」把版本号拼进 git 规格（比如当标签用），行为就变了——
    /// 而 pin 到 commit 的意义正是**不看标签**。
    /// </remarks>
    [Fact]
    public void GitSpecsIgnoreTheVersionNumber()
    {
        var source = new MarketSource.Git("https://github.com/o/r", Commit);

        Assert.Equal(
            MarketInstallTargets.For("a", new MarketVersion("1.0.0", source)).Spec,
            MarketInstallTargets.For("a", new MarketVersion("9.9.9-beta.1", source)).Spec);
    }

    /// <summary>
    /// 丙：npm 规格**只用包名与版本**，不看 git 的三个字段；registry 缺席时整字段不出现。
    /// </summary>
    [Fact]
    public void NpmSpecsOmitTheRegistryFieldWhenItIsAbsent()
    {
        var bare = MarketInstallTargets.For("dsh-foo", new MarketVersion("1.2.3", new MarketSource.Npm()));

        Assert.Equal("dsh-foo@1.2.3", bare.Spec);
        Assert.Null(bare.Registry);

        // 带 scope 的包名原样进入 spec（不做任何改写）。
        Assert.Equal(
            "@s/dsh-foo@1.2.3",
            MarketInstallTargets.For("@s/dsh-foo", new MarketVersion("1.2.3", new MarketSource.Npm())).Spec);
    }

    /// <summary>丁：包目录缺席时**不出现** <c>&amp;path:</c> 片段（不是出现一个空值）。</summary>
    [Fact]
    public void OmitsThePathSegmentEntirelyWhenTheDirectoryIsAbsent()
    {
        var spec = MarketInstallTargets.For(
            "a",
            new MarketVersion("1.0.0", new MarketSource.Git("https://github.com/o/r", Commit))).Spec;

        Assert.Equal($"git+https://github.com/o/r.git#{Commit}", spec);
        Assert.DoesNotContain("&path:", spec, StringComparison.Ordinal);
    }
}
