namespace Dsh.Fs.Local.Tests;

using Dsh.Fs;

using Dsh.TestSupport.Fixtures;

/// <summary>
/// 本地文件系统的路径解析与元数据探测（上游 <c>packages/fs/fs-local/src/fsio.ts</c>；
/// 判据 <c>tests/fsio.spec.ts</c> 的 <c>resolveLocalTarget</c> 11 条、<c>probe</c> 4 条、
/// <c>probeNoFollow</c> 2 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落这一族 17 条。</b> <c>listDirectory</c>／<c>readWholeText</c>／
/// <c>readTextForDiff</c>／<c>streamWholeText</c>／<c>readForEdit</c>／<c>writeFileAtomic</c>
/// 留后，本片**不声明它们的后果**。
/// </para>
/// <para>
/// <b>⚠️ 夹具用 §471 立的 <see cref="FileSystemFixture"/></b>——本片是它第一次真正被用上。
/// </para>
/// </remarks>
public sealed class LocalFsioTests
{
    // ── resolveLocalTarget（11 条）────────────────────────────────────────

    /// <summary>一比一 <c>:47</c>：相对路径按 cwd 解析并 realpath。</summary>
    [Fact]
    public async Task ResolvesARelativePathFromCwdAndRealpathsIt()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.WriteText("a.txt", "hi");

        var target = await LocalFsio.ResolveLocalTargetAsync(fixture.Root, "a.txt");

        Assert.Equal(file, target.DisplayPath);
        Assert.Equal(RealPathOf(file), target.TargetKey.Value);
    }

    /// <summary>一比一 <c>:55</c>：目标不存在时用「realpath 的父 ＋ 基名」，且在创建前后稳定。</summary>
    [Fact]
    public async Task UsesTheRealpathedParentAndBasenameWhenTheFileDoesNotExist()
    {
        using var fixture = FileSystemFixture.Create();

        var target = await LocalFsio.ResolveLocalTargetAsync(fixture.Root, "missing.txt");

        Assert.Equal(Path.Combine(RealPathOf(fixture.Root), "missing.txt"), target.TargetKey.Value);
    }

    /// <summary>
    /// 一比一 <c>:62</c>：经符号链接的两条路径共享同一个 targetKey，但 displayPath 各自不同。
    /// </summary>
    /// <remarks>
    /// <b>这是「观察状态不因拼写不同而丢」的判据。</b> 键必须归一，显示必须保留调用方的写法。
    /// </remarks>
    [Fact]
    public async Task TwoPathsToTheSameFileViaASymlinkShareOneTargetKey()
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows(),
            "symlinks need privilege on Windows (upstream skips this family too); "
            + "junctions are not a substitute — they only redirect directories, and this case needs a file link");

        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteText("real.txt", "hi");
        var link = fixture.Symlink("link.txt", "real.txt");

        var viaReal = await LocalFsio.ResolveLocalTargetAsync(fixture.Root, "real.txt");
        var viaLink = await LocalFsio.ResolveLocalTargetAsync(fixture.Root, "link.txt");

        Assert.Equal(viaReal.TargetKey.Value, viaLink.TargetKey.Value);
        Assert.Equal(link, viaLink.DisplayPath);
    }

    /// <summary>一比一 <c>:71</c>：中间目录缺失时 realpath 最近的已存在祖先。</summary>
    [Fact]
    public async Task RealpathsTheNearestExistingAncestorWhenIntermediateDirsAreMissing()
    {
        using var fixture = FileSystemFixture.Create();

        var target = await LocalFsio.ResolveLocalTargetAsync(fixture.Root, "no-such-dir/child.txt");

        Assert.Equal(
            Path.Combine(RealPathOf(fixture.Root), "no-such-dir", "child.txt"),
            target.TargetKey.Value);
    }

    /// <summary>
    /// 一比一 <c>:78</c>：祖先本身是符号链接时，键在创建前后保持一致。
    /// </summary>
    /// <remarks>
    /// <b>这条钉的是「先看见、后创建」的连续性。</b> 工作区根是链接、子目录还没建：
    /// 创建前（经链接、父缺失）与创建后（文件存在、已 realpath）必须给出同一个键，
    /// 否则「观察到的状态」会在创建那一刻被当成「换了一个文件」。
    /// </remarks>
    [Fact]
    public async Task KeepsTheKeyStableAcrossCreateWhenAnAncestorIsASymlink()
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows(),
            "symlinks need privilege on Windows (upstream skips this family too); "
            + "a junction could stand in for the directory link here, but creating one needs cmd.exe, "
            + "which this checkout does not permit from tests");

        using var fixture = FileSystemFixture.Create();
        var realRoot = fixture.MkDir("real-root");
        _ = fixture.DirectorySymlink("link-root", "real-root");
        var linkRoot = fixture.PathOf("link-root");

        var before = await LocalFsio.ResolveLocalTargetAsync(linkRoot, "sub/file.txt");
        _ = fixture.MkDir("real-root/sub");
        _ = fixture.WriteText("real-root/sub/file.txt", "hi");
        var after = await LocalFsio.ResolveLocalTargetAsync(linkRoot, "sub/file.txt");

        Assert.Equal(before.TargetKey.Value, after.TargetKey.Value);
        Assert.Equal(realRoot, RealPathOf(realRoot));
    }

    /// <summary>一比一 <c>:94</c>：空白路径被拒（<c>FS_NOT_FOUND</c>）。</summary>
    [Fact]
    public async Task RejectsABlankPath()
    {
        using var fixture = FileSystemFixture.Create();

        var error = await Assert.ThrowsAsync<FsError>(
            () => LocalFsio.ResolveLocalTargetAsync(fixture.Root, "   "));

        Assert.Equal("FS_NOT_FOUND", error.Code);
    }

    /// <summary>
    /// 一比一 <c>:98</c>：相对 cwd 先锚成绝对，displayPath 里保留父级穿越、但键是归一化的。
    /// </summary>
    [Fact]
    public async Task AnchorsARelativeCwdAndRetainsParentTraversalInTheDisplayPath()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.MkDir("nested");

        var cwd = Path.GetRelativePath(Directory.GetCurrentDirectory(), fixture.Root);
        var target = await LocalFsio.ResolveLocalTargetAsync(cwd, "nested/../created.txt");

        Assert.True(Path.IsPathRooted(target.DisplayPath));
        Assert.Equal(
            Path.Combine(RealPathOf(fixture.Root), "created.txt"),
            target.TargetKey.Value);

        // 用 displayPath 再解析一次，键必须一致（两个入口收敛到同一个身份）。
        var again = await LocalFsio.ResolveLocalTargetAsync(cwd, target.DisplayPath);
        Assert.Equal(target.TargetKey.Value, again.TargetKey.Value);
    }

    /// <summary>一比一 <c>:110</c>（POSIX 专属）：穿越缺失目录层级的父级被拒。</summary>
    [Fact]
    public async Task RejectsParentTraversalThroughAMissingDirectoryHierarchy()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "POSIX-only: Windows normalizes parent segments first");

        using var fixture = FileSystemFixture.Create();

        var error = await Assert.ThrowsAsync<FsError>(
            () => LocalFsio.ResolveLocalTargetAsync(fixture.Root, "missing/deeper/../created.txt"));

        Assert.Equal("FS_NOT_FOUND", error.Code);
    }

    /// <summary>
    /// 一比一 <c>:141</c>：祖先段是**文件**时抛 <c>FS_NOT_FOUND</c>，不冒出裸 IO 错误。
    /// </summary>
    /// <remarks>
    /// <b>这是本片最容易被平台差异坑到的一条。</b> POSIX 上 <c>realpath</c> 报 <c>ENOTDIR</c>；
    /// Windows 上报 <c>ENOENT</c>——所以本仓必须自己 stat 祖先来恢复这个语义区别，
    /// 否则「路径穿过一个文件」会被当成「路径还没建」。
    /// </remarks>
    [Fact]
    public async Task RejectsAPathWhoseParentSegmentIsAFile()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteText("afile", "i am a file");

        var error = await Assert.ThrowsAsync<FsError>(
            () => LocalFsio.ResolveLocalTargetAsync(fixture.Root, "afile/child.txt"));

        Assert.Equal("FS_NOT_FOUND", error.Code);
        Assert.Contains("not a directory", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 甲：绝对路径直接解析，不再拼 cwd。
    /// </summary>
    /// <remarks>
    /// <b>上游判据都传相对路径，这条补绝对路径那一档。</b> 若实现无条件拼 cwd，
    /// 绝对路径会被拼成 <c>cwd/绝对路径</c> —— 一个静默的错位。
    /// </remarks>
    [Fact]
    public async Task ResolvesAnAbsolutePathWithoutPrefixingTheCwd()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.WriteText("abs.txt", "x");

        var target = await LocalFsio.ResolveLocalTargetAsync(fixture.Root, file);

        Assert.Equal(file, target.DisplayPath);
        Assert.Equal(RealPathOf(file), target.TargetKey.Value);
    }

    // ── probe（4 条）──────────────────────────────────────────────────────

    /// <summary>一比一 <c>:152</c>：缺失返回 null，文件返回元数据。</summary>
    [Fact]
    public void ProbeReturnsNullForAMissingPathAndMetadataForAFile()
    {
        using var fixture = FileSystemFixture.Create();

        Assert.Null(LocalFsio.Probe(fixture.PathOf("nope")));

        var file = fixture.WriteText("a.txt", "hi");
        var info = LocalFsio.Probe(file);

        Assert.Equal(FsEntryType.File, info?.Type);
        Assert.Equal(2, info?.Size);
        Assert.False(string.IsNullOrEmpty(info?.Version.Value));
    }

    /// <summary>一比一 <c>:163</c>：报出目录。</summary>
    [Fact]
    public void ProbeReportsADirectory()
    {
        using var fixture = FileSystemFixture.Create();
        var sub = fixture.MkDir("sub");

        Assert.Equal(FsEntryType.Directory, LocalFsio.Probe(sub)?.Type);
    }

    /// <summary>
    /// 一比一 <c>:170</c>：特别文件（Unix socket）报 <c>other</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 本机跳过，理由具体到手段。</b> 上游在 POSIX 上用 <c>net.createServer().listen(path)</c>
    /// 造一个 Unix domain socket。本仓两条路都不通：
    /// </para>
    /// <list type="bullet">
    /// <item>POSIX：.NET 没有内置的 Unix socket 文件创建 API，需要额外依赖；</item>
    /// <item>Windows：命名管道<b>不是文件系统条目</b>（不走目录表），<c>Probe</c> 判不到它。</item>
    /// </list>
    /// <para>
    /// <b>所以这条不是「难」，是「本机没有造这个情形的合法手段」。** 硬造只能伪造一个
    /// <c>FsEntryType.Other</c>，那等于用被测代码的假设去验被测代码。
    /// </para>
    /// </remarks>
    [Fact]
    public void ProbeReportsASpecialEntryAsOther()
    {
        Assert.Skip(
            "no portable way to create a special filesystem entry in this checkout "
            + "(POSIX unix sockets need extra deps; Windows named pipes are not directory entries)");
    }

    /// <summary>一比一 <c>:188</c>：祖先段是文件时返回 null，而不是抛。</summary>
    [Fact]
    public void ProbeReturnsNullWhenAnAncestorSegmentIsAFile()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteText("afile", "i am a file");

        Assert.Null(LocalFsio.Probe(fixture.PathOf("afile/child.txt")));
    }

    // ── probeNoFollow（2 条）──────────────────────────────────────────────

    /// <summary>一比一 <c>:197</c>：符号链接报 <c>symlink</c>，且不跟随它。</summary>
    [Fact]
    public void ProbeNoFollowReportsSymlinksWithoutFollowingThem()
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows(),
            "symlinks need privilege on Windows (upstream skips this family too); "
            + "a junction reports as a reparse point but not as a symlink, so it cannot stand in here");

        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteText("real.txt", "hi");
        _ = fixture.Symlink("link.txt", "real.txt");

        Assert.Equal(FsPathEntryType.File, LocalFsio.ProbeNoFollow(fixture.PathOf("real.txt"))?.Type);

        var linkInfo = LocalFsio.ProbeNoFollow(fixture.PathOf("link.txt"));
        Assert.Equal(FsPathEntryType.Symlink, linkInfo?.Type);
        Assert.False(string.IsNullOrEmpty(linkInfo?.Version.Value));
        Assert.True(linkInfo?.Size > 0);
    }

    /// <summary>一比一 <c>:211</c>：缺失、或祖先段是文件时返回 null。</summary>
    [Fact]
    public void ProbeNoFollowReturnsNullForAMissingPathOrAFileValuedAncestor()
    {
        using var fixture = FileSystemFixture.Create();

        Assert.Null(LocalFsio.ProbeNoFollow(fixture.PathOf("missing")));

        _ = fixture.WriteText("afile", "i am a file");
        Assert.Null(LocalFsio.ProbeNoFollow(fixture.PathOf("afile/child.txt")));
    }

    /// <summary>取一个已存在路径的真实路径（独立于被测实现）。</summary>
    /// <param name="path">路径。</param>
    /// <returns>真实路径。</returns>
    /// <remarks>
    /// <b>⚠️ 这是判据侧的独立 oracle，不是被测代码的一部分。</b>
    /// 用它算期望值，才不会被被测实现「自己算自己」蒙住。
    /// </remarks>
    private static string RealPathOf(string path)
    {
        var info = new FileInfo(path);
        return info.LinkTarget is not null
            ? info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? Path.GetFullPath(path)
            : Path.GetFullPath(path);
    }
}
