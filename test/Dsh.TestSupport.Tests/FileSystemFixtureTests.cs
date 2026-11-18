namespace Dsh.TestSupport.Tests;

using Dsh.TestSupport.Fixtures;

/// <summary>
/// <see cref="FileSystemFixture"/> 自身的判据。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 夹具也要有判据。</b> 它是后面 fs 族三到四片的共同底座；一个坏掉的夹具会让
/// **依赖它的每一条判据**都变成假绿或假红，而且症状会指向被测代码而不是夹具。
/// 所以这里钉四件事：建/删、嵌套写、符号链接、清理幂等。
/// </para>
/// <para>
/// <b>⚠️ 只钉夹具自己的契约，不钉操作系统。</b> 例如「删除失败要吞掉」这条只断言
/// 「不抛」，不断言「一定删得掉」——后者在 Windows 上会因句柄延迟变成偶发。
/// </para>
/// </remarks>
public sealed class FileSystemFixtureTests
{
    /// <summary>建出来的目录真实存在，且 <see cref="FileSystemFixture.Root"/> 是绝对路径。</summary>
    [Fact]
    public void CreatesARealAbsoluteRootDirectory()
    {
        using var fixture = FileSystemFixture.Create("fs-fixture");

        Assert.True(Directory.Exists(fixture.Root));
        Assert.True(Path.IsPathRooted(fixture.Root));

        // 每次建出来都不一样（并行跑多个类时固定名字会互相踩）。
        using var other = FileSystemFixture.Create("fs-fixture");
        Assert.NotEqual(fixture.Root, other.Root, StringComparer.Ordinal);
    }

    /// <summary>写文件会自动建父目录，且能原样读回（文本与字节两条路）。</summary>
    [Fact]
    public void WritingCreatesMissingParentsAndReadsBackBothWays()
    {
        using var fixture = FileSystemFixture.Create();

        var full = fixture.WriteText("a/b/c.txt", "hello");
        Assert.True(File.Exists(full));
        Assert.Equal("hello", fixture.ReadText("a/b/c.txt"));

        var binary = new byte[] { 0x00, 0x01, 0xFF };
        _ = fixture.WriteBytes("a/bin", binary);
        Assert.Equal(binary, fixture.ReadBytes("a/bin"));

        // 路径分隔符在判据里统一写 '/'，夹具负责换成平台分隔符。
        Assert.Equal(full, fixture.PathOf("a/b/c.txt"));
    }

    /// <summary>符号链接能建、能判「链接本身存在」，且指向的目标可达。</summary>
    /// <remarks>
    /// <b>这是本夹具存在的核心原因之一。</b> fs 判据里有 17 处 <c>symlink</c>，
    /// 判的是「不跟随最后一段」「realpath 的目标」「仓库自带的链接必须被拒」。
    /// </remarks>
    [Fact]
    public void SymbolicLinksAreObservableAsLinks()
    {
        // ⚠️ Windows 上建符号链接需要管理员权限或开发者模式，本仓环境没有。
        // **按平台跳过，与上游 `it.skipIf(process.platform === 'win32')` 同形**——
        // 这里刻意**不用能力探测**：探测结果会随夹具自身的实现变化，
        // 一旦夹具被改坏，探测给出错误结论就会让「跳过」变成「永远绿」。
        Assert.SkipWhen(
            OperatingSystem.IsWindows(),
            "creating symbolic links needs privilege on Windows (upstream skips this family too)");

        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteText("real.txt", "target");

        _ = fixture.Symlink("link.txt", "real.txt");

        Assert.True(fixture.LinkExists("link.txt"));
        Assert.Equal("target", fixture.ReadText("link.txt"));

        // 不跟随的观察：普通文件不是链接。
        Assert.False(fixture.LinkExists("real.txt"));

        // 目录链接同理。
        _ = fixture.MkDir("realdir");
        _ = fixture.DirectorySymlink("linkdir", "realdir");
        Assert.True(fixture.LinkExists("linkdir"));
    }

    /// <summary>只读位能被设上、也能被还原动作清掉。</summary>
    /// <remarks>
    /// <b>⚠️ 这里钉的是「还原动作有效」</b>，不是「写一定失败」——后者在某些平台上
    /// 对管理员账户不成立，判它会把环境差异当成缺陷。
    /// </remarks>
    [Fact]
    public void MakeReadOnlyIsReversible()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteText("ro.txt", "x");

        var restore = fixture.MakeReadOnly("ro.txt");
        Assert.True((File.GetAttributes(fixture.PathOf("ro.txt")) & FileAttributes.ReadOnly) != 0);

        restore();
        Assert.False((File.GetAttributes(fixture.PathOf("ro.txt")) & FileAttributes.ReadOnly) != 0);

        // 可写之后能正常覆盖（证明还原是真的生效，而不只是清了标志位）。
        _ = fixture.WriteText("ro.txt", "y");
        Assert.Equal("y", fixture.ReadText("ro.txt"));
    }

    /// <summary>列目录返回已排序的直接子项名，且不含孙辈。</summary>
    [Fact]
    public void ListNamesIsSortedDirectChildrenOnly()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteText("d/b.txt", "b");
        _ = fixture.WriteText("d/a.txt", "a");
        _ = fixture.WriteText("d/sub/deep.txt", "deep");

        Assert.Equal(["a.txt", "b.txt", "sub"], fixture.ListNames("d"));
    }

    /// <summary>清理会真的删掉目录；重复调用不抛（幂等）。</summary>
    /// <remarks>
    /// <b>幂等这一条是为了 <c>using</c> ＋ 手动 <c>Dispose</c> 混用的场景</b>：
    /// 两者都会触发清理，第二次必须是空操作而不是异常。
    /// </remarks>
    [Fact]
    public void DisposeRemovesTheTreeAndIsIdempotent()
    {
        var fixture = FileSystemFixture.Create();
        var root = fixture.Root;
        _ = fixture.WriteText("a/b.txt", "x");

        fixture.Dispose();
        Assert.False(Directory.Exists(root));

        fixture.Dispose();
        Assert.False(Directory.Exists(root));
    }

    /// <summary>只读文件不阻塞清理（否则副作用会漏进后面的用例）。</summary>
    /// <remarks>
    /// <b>这是本夹具最容易埋雷的一处。</b> 「造一个只读失败场景」之后若忘了还原，
    /// 递归删除会失败；而 <see cref="FileSystemFixture.Dispose"/> 吞掉删除异常，
    /// 于是**目录留了下来**、下一个用例可能撞到。这里钉住它确实被清掉了。
    /// </remarks>
    [Fact]
    public void ReadOnlyFilesDoNotBlockCleanup()
    {
        var fixture = FileSystemFixture.Create();
        var root = fixture.Root;
        _ = fixture.WriteText("ro/x.txt", "x");
        _ = fixture.MakeReadOnly("ro/x.txt");

        fixture.Dispose();

        Assert.False(Directory.Exists(root));
    }
}
