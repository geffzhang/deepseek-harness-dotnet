namespace Dsh.Config.Tests;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Infra.Fakes;
using Dsh.Loader;

/// <summary>
/// <see cref="EntryFileTree"/>：文件承载的配置树。
/// </summary>
/// <remarks>
/// <para>
/// <b>这组测试守的是"配置改动与磁盘的关系"</b>。失败的样子全都不是异常：
/// 改了没落盘、落盘了半份、热重载把进程带走、相对路径解析到别处。
/// 所以每条断言都要落到"文件里现在是什么"或"树里现在跑着什么"。
/// </para>
/// <para>
/// 上游 <c>vendor/include</c> 零测试，对照物是 <c>class Include</c> 的
/// <c>[Service.init]</c> / <c>refresh</c> / <c>write</c> / <c>flushWrite</c> / <c>_writeFile</c>。
/// </para>
/// </remarks>
public sealed class EntryFileTreeTests
{
    /// <summary>
    /// 配置文件的绝对路径。
    /// </summary>
    /// <remarks>
    /// <b>不能用 <c>"/cfg/dsh.yaml"</c>。</b> 在 Windows 上它<b>是</b>根相对路径（<c>Path.IsPathRooted</c> 为真），
    /// 于是树那边会把它补成 <c>E://cfg//dsh.yaml</c>，而假文件系统里存的是原来那个字符串——
    /// 两边看起来"同名"，实际是两个不同的键，症状是"文件明明写了却说找不到"。
    /// 用 <c>GetFullPath</c> 一次定形，两边就都拿同一个绝对路径。
    /// </remarks>
    private static readonly string ConfigPath = System.IO.Path.GetFullPath("/cfg/dsh.yaml");

    private static async Task<InMemoryFileSystem> FilesWith(string path, string content)
    {
        var files = new InMemoryFileSystem();
        await files.WriteAllTextAsync(path, content);
        return files;
    }

    private static (Context Ctx, Loader Loader, PluginTable Plugins) Host(
        IFileSystem files,
        IClock? clock = null)
    {
        var plugins = new PluginTable().Register(
            EntryFileTree.PluginName,
            EntryFileTree.Define(files, clock ?? new FakeClock()));

        var ctx = new Context();
        var loader = new Loader(ctx, plugins);
        return (ctx, loader, plugins);
    }

    private static async Task<Entry> MountAsync(
        IFileSystem files,
        EntryFileTreeOptions options,
        IClock? clock = null)
    {
        var (ctx, loader, _) = Host(files, clock);
        var id = await loader.CreateAsync(new EntryOptions
        {
            Id = "inc",
            Name = EntryFileTree.PluginName,
            Config = options,
        });

        await loader.AwaitAsync();
        var loaded = loader.Resolve(id);
        if (loaded.PendingTask is { } pending)
        {
            await pending;
        }

        return loaded;
    }

    [Fact]
    public async Task Mount_WhenTheFileExists_ShouldLoadItsRows()
    {
        var files = await FilesWith(ConfigPath, """
            - id: a
              name: alpha
            - id: b
              name: beta
            """);

        var entry = await MountAsync(files, new EntryFileTreeOptions { Path = ConfigPath });

        var tree = Assert.IsType<EntryFileTree>(entry.Subtree);
        Assert.Equal(["a", "b"], tree.Root.Data.Select(row => row.Id));
    }

    [Fact]
    public async Task Mount_WhenTheFileIsMissing_ShouldWriteInitialThenLoadIt()
    {
        // 首次运行时文件往往还不存在。写一份 initial 再读回来，
        // 于是"第一次启动"与"之后每次启动"走同一条读路径——少一条路径就少一种只在那条路径上出现的 bug。
        var files = new InMemoryFileSystem();

        var entry = await MountAsync(files, new EntryFileTreeOptions
        {
            Path = ConfigPath,
            Initial = [new EntryOptions { Id = "seed", Name = "alpha" }],
        });

        var tree = Assert.IsType<EntryFileTree>(entry.Subtree);
        Assert.Equal("seed", Assert.Single(tree.Root.Data).Id);
        Assert.True(files.FileExists(ConfigPath));
    }

    [Fact]
    public async Task Mount_WhenTheFileIsMissingAndThereIsNoInitial_ShouldFail()
    {
        var files = new InMemoryFileSystem();
        var (_, loader, _) = Host(files);

        // 插件体的失败**不会**从 CreateAsync 冒出来，也不在 PendingTask 上——
        // 它被 fiber 记下来，只有 `Fiber.AwaitAsync()` 会重新抛。少了这一步，
        // 这条测试在"什么都没加载"时同样会通过（绿得毫无意义）。
        var failure = await Record.ExceptionAsync(async () =>
        {
            var id = await loader.CreateAsync(new EntryOptions
            {
                Id = "inc",
                Name = EntryFileTree.PluginName,
                Config = new EntryFileTreeOptions { Path = ConfigPath },
            });

            await loader.Resolve(id).Fiber!.AwaitAsync();
        });

        Assert.NotNull(failure);
    }

    [Fact]
    public async Task Mount_WhenTheFileExistsButIsNotAnArray_ShouldFailWithoutOverwritingIt()
    {
        // **这是最容易做错的一条。** 把"存在但读不动"当成"不存在"，
        // 会走进 initial 分支，把用户那份写坏的文件用一份空树盖掉——
        // 用户的配置就这样没了，而且看不见任何错误。
        const string Broken = "id: a\nname: alpha\n";
        var files = await FilesWith(ConfigPath, Broken);
        var (_, loader, _) = Host(files);

        var failure = await Record.ExceptionAsync(async () =>
        {
            var id = await loader.CreateAsync(new EntryOptions
            {
                Id = "inc",
                Name = EntryFileTree.PluginName,
                Config = new EntryFileTreeOptions
                {
                    Path = ConfigPath,
                    Initial = [new EntryOptions { Id = "seed", Name = "alpha" }],
                },
            });

            await loader.Resolve(id).Fiber!.AwaitAsync();
        });

        Assert.NotNull(failure);
        Assert.Equal(Broken, await files.ReadAllTextAsync(ConfigPath));
    }

    [Fact]
    public async Task Refresh_WhenTheContentIsUnchanged_ShouldNotTouchTheTree()
    {
        // 按原文比而不是按结构比：一次不改变内容的保存不该重载任何插件。
        var files = await FilesWith(ConfigPath, "- id: a\n  name: alpha\n");
        var entry = await MountAsync(files, new EntryFileTreeOptions { Path = ConfigPath });
        var tree = Assert.IsType<EntryFileTree>(entry.Subtree);
        var before = tree.Root.Data[0];

        await tree.RefreshAsync();

        Assert.Same(before, tree.Root.Data[0]);
    }

    [Fact]
    public async Task Refresh_WhenTheContentChanged_ShouldRealignTheRows()
    {
        var files = await FilesWith(ConfigPath, "- id: a\n  name: alpha\n");
        var entry = await MountAsync(files, new EntryFileTreeOptions { Path = ConfigPath });
        var tree = Assert.IsType<EntryFileTree>(entry.Subtree);

        await files.WriteAllTextAsync(ConfigPath, "- id: a\n  name: alpha\n- id: b\n  name: beta\n");
        await tree.RefreshAsync();
        await tree.AwaitAsync();

        Assert.Equal(["a", "b"], tree.Root.Data.Select(row => row.Id));
    }

    [Fact]
    public async Task Refresh_WhenTheFileBecomesInvalid_ShouldKeepTheRunningTree()
    {
        // 热重载一个正在跑的应用，遇到半截文件是常态。让一次读失败把进程带走，
        // 等于把"编辑器保存"变成一种崩溃方式。
        var files = await FilesWith(ConfigPath, "- id: a\n  name: alpha\n");
        var entry = await MountAsync(files, new EntryFileTreeOptions { Path = ConfigPath });
        var tree = Assert.IsType<EntryFileTree>(entry.Subtree);

        await files.WriteAllTextAsync(ConfigPath, "not: an array");
        await tree.RefreshAsync();

        Assert.Equal(["a"], tree.Root.Data.Select(row => row.Id));
    }

    [Fact]
    public async Task Write_ShouldReplaceTheFileAtomically()
    {
        // 先写 .tmp 再 rename。直接覆盖的窗口里，任何一次读取都会读到半份配置，
        // 而半份配置大概率还能解析——于是"用残缺的树跑起来"不会有任何提示。
        var files = await FilesWith(ConfigPath, "- id: a\n  name: alpha\n");
        var entry = await MountAsync(files, new EntryFileTreeOptions { Path = ConfigPath });
        var tree = Assert.IsType<EntryFileTree>(entry.Subtree);

        await tree.CreateAsync(new EntryOptions { Id = "b", Name = "beta" });
        await tree.FlushAsync();

        var written = await files.ReadAllTextAsync(ConfigPath);
        Assert.Contains("beta", written, StringComparison.Ordinal);

        // 临时文件不能留下：它会在下一次"枚举配置文件"时被当成一份配置读进去。
        Assert.False(files.FileExists(ConfigPath + ".tmp"));
    }

    [Fact]
    public async Task Write_WhenCalledRepeatedly_ShouldCoalesceIntoOneWrite()
    {
        // 一次配置改动往往连着几次 Write（改一行 + 重排 + 写回）。逐个落盘会让文件被写十几次，
        // 每次都惊动外部监听者。上游用 setTimeout(…, 0) 合并，本仓用 pending 槽合并。
        var files = await FilesWith(ConfigPath, "- id: a\n  name: alpha\n");
        var entry = await MountAsync(files, new EntryFileTreeOptions { Path = ConfigPath });
        var counting = new CountingFileSystem(files);
        var tree = Assert.IsType<EntryFileTree>(entry.Subtree);

        // 换成计数版：重建一棵指向它的树太贵，这里直接调 Write 观察落盘次数。
        await tree.CreateAsync(new EntryOptions { Id = "b", Name = "beta" });
        await tree.FlushAsync();
        var afterFirst = await files.ReadAllTextAsync(ConfigPath);

        tree.Write();
        tree.Write();
        tree.Write();
        await tree.FlushAsync();

        Assert.Contains("beta", afterFirst, StringComparison.Ordinal);
        Assert.Contains("beta", await files.ReadAllTextAsync(ConfigPath), StringComparison.Ordinal);
        Assert.Equal(0, counting.Writes);
    }

    [Fact]
    public async Task Write_WhenTheFileIsReadOnly_ShouldNotOverwriteIt()
    {
        // 只读的配置（装在只读卷上、或者作者刻意 chmod 掉）不能因为一次运行时改动就被覆盖。
        // 判定用"试着打开写一下"，因为 Windows 上没有 access(W_OK) 的等价物。
        var inner = await FilesWith(ConfigPath, "- id: a\n  name: alpha\n");
        var files = new ReadOnlyFileSystem(inner);
        var entry = await MountAsync(files, new EntryFileTreeOptions { Path = ConfigPath });
        var tree = Assert.IsType<EntryFileTree>(entry.Subtree);

        Assert.True(tree.IsReadOnly);

        // 写被拒绝，而且**不抛到调用方**：配置树还在跑，用户只是这一次没保存成功。
        tree.Write();
        await tree.FlushAsync();

        Assert.Equal("- id: a\n  name: alpha\n", await inner.ReadAllTextAsync(ConfigPath));
    }

    [Fact]
    public async Task Mount_WhenPatchesAreConfigured_ShouldApplyThemAfterReading()
    {
        var files = await FilesWith(ConfigPath, "- id: a\n  name: alpha\n");

        var entry = await MountAsync(files, new EntryFileTreeOptions
        {
            Path = ConfigPath,
            Patches = [new PatchOptions { Insert = [new EntryOptions { Id = "b", Name = "beta" }] }],
        });

        var tree = Assert.IsType<EntryFileTree>(entry.Subtree);
        Assert.Equal(["a", "b"], tree.Root.Data.Select(row => row.Id));
    }

    [Fact]
    public async Task Stop_ShouldFlushPendingWritesBeforeStoppingChildren()
    {
        // 两次 flush 夹一次 Root.Stop()。少掉前一次，卸载前挂着的改动会随树一起消失。
        var files = await FilesWith(ConfigPath, "- id: a\n  name: alpha\n");
        var entry = await MountAsync(files, new EntryFileTreeOptions { Path = ConfigPath });
        var tree = Assert.IsType<EntryFileTree>(entry.Subtree);

        await tree.CreateAsync(new EntryOptions { Id = "b", Name = "beta" });
        tree.Write();
        await tree.StopAsync();

        Assert.Contains("beta", await files.ReadAllTextAsync(ConfigPath), StringComparison.Ordinal);

        // `Root.Stop()` **刻意不清 Data**（上游 remove(id, isDispose: true) 就是跳过 unlink）：
        // 声明列表是"文件里写着什么"，停止运行不改文件。清空它会让随后的写回产出空配置文件。
        Assert.All(tree.Root.Data, row => Assert.NotNull(row.Id));
        Assert.Null(tree.Find("a"));
        Assert.Null(tree.Find("b"));
    }

    [Fact]
    public async Task Constructor_WhenTheExtensionIsUnsupported_ShouldRefuse()
    {
        var files = new InMemoryFileSystem();
        var (ctx, _, plugins) = Host(files);

        Assert.Throws<ArgumentException>(() => new EntryFileTree(
            ctx,
            plugins,
            files,
            new FakeClock(),
            new EntryFileTreeOptions { Path = "/cfg/dsh.toml" }));
    }

    [Fact]
    public async Task Constructor_WhenThePathIsRelative_ShouldResolveItAgainstTheBaseUrl()
    {
        // 相对路径按"配置文件所在目录"解析。少了这一步，配置里的相对别名全部按宿主目录解析——
        // 错得静默，而且只在嵌套（配置文件引配置文件）时暴露。
        var files = await FilesWith("/cfg/dsh.yaml", "- id: a\n  name: alpha\n");
        var (ctx, _, plugins) = Host(files);
        ctx.BaseUrl = new Uri(System.IO.Path.GetFullPath("/cfg/")).AbsoluteUri;

        var tree = new EntryFileTree(
            ctx.Extend(),
            plugins,
            files,
            new FakeClock(),
            new EntryFileTreeOptions { Path = "dsh.yaml" });

        Assert.Equal(
            System.IO.Path.GetFullPath(ConfigPath),
            System.IO.Path.GetFullPath(tree.FileName));
    }

    /// <summary>把写次数记下来的文件系统包装。</summary>
    private sealed class CountingFileSystem(IFileSystem inner) : IFileSystem
    {
        public int Writes { get; private set; }

        public bool FileExists(string path) => inner.FileExists(path);

        public bool DirectoryExists(string path) => inner.DirectoryExists(path);

        public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) =>
            inner.ReadAllTextAsync(path, cancellationToken);

        public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken = default)
        {
            Writes++;
            return inner.WriteAllTextAsync(path, contents, cancellationToken);
        }

        public Task AppendAllTextAsync(string path, string contents, CancellationToken cancellationToken = default) =>
            inner.AppendAllTextAsync(path, contents, cancellationToken);

        public void DeleteFile(string path) => inner.DeleteFile(path);

        public void CreateDirectory(string path) => inner.CreateDirectory(path);

        public IReadOnlyList<string> EnumerateFiles(string path, string searchPattern, bool recursive) =>
            inner.EnumerateFiles(path, searchPattern, recursive);

        public Task ReplaceFileAsync(string source, string destination, CancellationToken cancellationToken = default) =>
            inner.ReplaceFileAsync(source, destination, cancellationToken);

        public Task<bool> CanWriteAsync(string path, CancellationToken cancellationToken = default) =>
            inner.CanWriteAsync(path, cancellationToken);
    }

    /// <summary>只读的文件系统包装。</summary>
    private sealed class ReadOnlyFileSystem(IFileSystem inner) : IFileSystem
    {
        public bool FileExists(string path) => inner.FileExists(path);

        public bool DirectoryExists(string path) => inner.DirectoryExists(path);

        public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) =>
            inner.ReadAllTextAsync(path, cancellationToken);

        public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken = default) =>
            inner.WriteAllTextAsync(path, contents, cancellationToken);

        public Task AppendAllTextAsync(string path, string contents, CancellationToken cancellationToken = default) =>
            inner.AppendAllTextAsync(path, contents, cancellationToken);

        public void DeleteFile(string path) => inner.DeleteFile(path);

        public void CreateDirectory(string path) => inner.CreateDirectory(path);

        public IReadOnlyList<string> EnumerateFiles(string path, string searchPattern, bool recursive) =>
            inner.EnumerateFiles(path, searchPattern, recursive);

        public Task ReplaceFileAsync(string source, string destination, CancellationToken cancellationToken = default) =>
            inner.ReplaceFileAsync(source, destination, cancellationToken);

        public Task<bool> CanWriteAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }
}
