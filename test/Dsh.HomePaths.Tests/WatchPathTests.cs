namespace Dsh.HomePaths.Tests;

/// <summary><see cref="HomePath.CanonicalizeWatchPath"/>：只对这一层存在的路径给答案。</summary>
/// <remarks>
/// <para>
/// 上游这条用例建真目录、真软链接，本仓照做——**这个函数按定义就是在问真实文件系统**，
/// 用内存假文件系统测它等于测假的那个。
/// </para>
/// <para>
/// 三段判据的"牙齿"分布不均，得说清：缺失后缀与"文件当祖先"两段不需要任何特权就能判；
/// 链接那段在 Windows 上需要 `SeCreateSymbolicLinkPrivilege` 或开发者模式，拿不到时
/// <see cref="Assert.Skip"/> 并写明原因——**跳过要留痕**，不能让"没跑"看起来像"跑绿了"。
/// </para>
/// </remarks>
public sealed class WatchPathTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("dsh-watch-path-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void CanonicalizesTheAncestorWhilePreservingAMissingSuffix()
    {
        var target = Path.Join(_root.FullName, "later", "config.yml");

        var canonical = HomePath.CanonicalizeWatchPath(target);

        Assert.Equal(Path.Join(HomePath.CanonicalizeWatchPath(_root.FullName), "later", "config.yml"), canonical);

        // 判据的另一半：这条路径**没有被创建**。一个"顺手把它建出来"的实现
        // 也能让上一行变绿，而它会把监视器永久绑在一个空目录上。
        Assert.False(Directory.Exists(Path.Join(_root.FullName, "later")));
    }

    [Fact]
    public void RefusesAFileAsTheExistingAncestorOfAMissingSuffix()
    {
        var file = Path.Join(_root.FullName, "not-a-directory");
        File.WriteAllText(file, "x");

        var error = Assert.Throws<IOException>(() => HomePath.CanonicalizeWatchPath(Path.Join(file, "child")));

        // 判据是"不是 ENOENT 语义"：把"存在但不是目录"报成"不存在"，调用方会去建一个
        // 与现有文件同名的目录，然后永远失败。
        Assert.IsNotType<DirectoryNotFoundException>(error);
    }

    [Fact]
    public void ResolvesAnAliasedAncestorToItsTarget()
    {
        var target = Path.Join(_root.FullName, "target");
        var alias = Path.Join(_root.FullName, "alias");
        Directory.CreateDirectory(target);

        try
        {
            Directory.CreateSymbolicLink(alias, target);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException)
        {
            Assert.Skip($"cannot create a symlink on this machine: {error.GetType().Name}");
            return;
        }

        // ⚠️ 不抛异常 ≠ 链接建成了：本机实测 `CreateSymbolicLink` 静默不做事
        // （返回一个 Exists=false 的 DirectoryInfo，目录里什么都没有）。
        // 判据要落在后果上，所以先确认链接真的存在，再谈解析。
        if (!Directory.Exists(alias) || new DirectoryInfo(alias).LinkTarget is null)
        {
            Assert.Skip("directory symlink creation is a silent no-op on this machine");
            return;
        }

        Assert.Equal(Path.GetFullPath(target), HomePath.CanonicalizeWatchPath(alias));

        // 链接在**祖先**上——只解末端的那种实现在这里会返回 alias 的拼写。
        Assert.Equal(
            Path.Join(Path.GetFullPath(target), "later", "config.yml"),
            HomePath.CanonicalizeWatchPath(Path.Join(alias, "later", "config.yml")));
    }

    [Fact]
    public void NormalizesDotsBeforePreservingTheMissingSuffix()
    {
        // 缺了这一段，"什么都不做"也能让上面那条变绿——因为不含链接时
        // canonicalize 与 GetFullPath 是同一个答案。`..` 才是两者分得开的地方。
        var canonical = HomePath.CanonicalizeWatchPath(
            Path.Join(_root.FullName, "later", "..", "later", "config.yml"));

        Assert.Equal(Path.Join(HomePath.CanonicalizeWatchPath(_root.FullName), "later", "config.yml"), canonical);
    }

    [Fact]
    public void ResolvesARelativePathAgainstTheWorkingDirectory()
    {
        var relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), _root.FullName);

        var canonical = HomePath.CanonicalizeWatchPath(relative);

        // 相对路径先按当前目录解析（上游的 resolve），再规范化——否则"规范化"会把
        // 一个相对路径原样还给你，而监视器只接受绝对路径。
        Assert.Equal(HomePath.CanonicalizeWatchPath(_root.FullName), canonical);
        Assert.True(Path.IsPathFullyQualified(canonical), "the canonical form must be absolute");
    }
}
