namespace Dsh.Config.Tests;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Infra.Fakes;
using Dsh.Loader;

/// <summary>
/// §332 —— 配置级热重载失败后恢复的三条判据
/// （上游 <c>packages/boot/app-boot/tests/config-reload.spec.ts</c>
/// 的 <c>include refresh with an invalid file</c>，差异账 <c>C020</c>）。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **判重（数到格）**：既有 <c>EntryFileTreeTests.Refresh_WhenTheFileBecomesInvalid_ShouldKeepTheRunningTree</c>
/// 只判到「坏文件之后保留 <c>["a"]</c>」这一步就没了；上游同一条 <c>it</c> 还要求
/// 「then applies the next valid edit」，并且点名**空文件**要按解析失败处理
/// （<c>empty file parses to undefined without a YAML error</c>）。
/// <c>Refresh_WhenTheContentIsUnchanged_ShouldNotTouchTheTree</c> 判的是
/// **没有失败插在中间**的未变比较；<c>ReadAsync</c> 的注释另写了一条更硬的契约：
/// 「一次读到一半的编辑回滚成上一次的好内容时，必须能被判成『没变』」——
/// 也就是失败不许污染 <c>_content</c>。这三格本仓都没判过。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**：T1 只钉「坏文件之后下一次有效编辑真的生效」、
/// T2 只钉「失败不污染按原文比的缓存」、T3 只钉「空文件这一档」；
/// 每条都以初次装载／失败中间态作正对照。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：本片只收口配置级热重载（上游 config-only 模式）的行为欠账，
/// **不提供模块级 HMR**；<c>C020</c> 保持 <c>gap</c>。
/// 上游 <c>best-effort config failure recovery</c> 那族是 fiber／插件 apply 的形状，
/// 本仓没有等价物，不在本片范围。
/// </para>
/// </remarks>
public sealed class ConfigReloadRecoveryTests
{
    private const string Initial = "- id: a\n  name: alpha\n";

    private static readonly string ConfigPath = System.IO.Path.GetFullPath("/cfg/dsh.yaml");

    [Fact]
    public async Task ANextValidEditIsAppliedAfterABrokenFile()
    {
        var files = await FilesWith(ConfigPath, Initial);
        var tree = await MountAsync(files);

        Assert.Equal(["a"], Ids(tree));

        await files.WriteAllTextAsync(ConfigPath, "invalid: [unclosed\n");
        await tree.RefreshAsync();

        // 中间正对照：坏文件那一步确实保留了上一棵好树。
        Assert.Equal(["a"], Ids(tree));

        await files.WriteAllTextAsync(
            ConfigPath,
            "- id: a\n  name: alpha\n- id: c\n  name: gamma\n");
        await tree.RefreshAsync();
        await tree.AwaitAsync();

        // 本条**只钉恢复**：失败之后的下一次有效编辑必须真的对齐到新行，
        // 不是「失败过一次就永远不再读」。
        Assert.Equal(["a", "c"], Ids(tree));
    }

    [Fact]
    public async Task AFailedReadDoesNotPoisonTheUnchangedComparison()
    {
        var files = await FilesWith(ConfigPath, Initial);
        var tree = await MountAsync(files);
        var before = tree.Root.Data[0];

        await files.WriteAllTextAsync(ConfigPath, "invalid: [unclosed\n");
        await tree.RefreshAsync();

        // 中间正对照：坏文件确实被当成失败、树没被改掉。
        Assert.Equal(["a"], Ids(tree));

        // 把文件**逐字改回**上一次成功的原文：按原文比应当判成「没变」，
        // 于是不能碰树。只有失败时也把 _content 提交成坏内容，
        // 这里才会误判成「变了」并重建整棵树。
        await files.WriteAllTextAsync(ConfigPath, Initial);
        await tree.RefreshAsync();

        Assert.Same(before, tree.Root.Data[0]);
    }

    [Fact]
    public async Task AnEmptyFileIsTreatedAsAParseFailure()
    {
        var files = await FilesWith(ConfigPath, Initial);
        var tree = await MountAsync(files);

        Assert.Equal(["a"], Ids(tree));

        // 上游注释点名：空文件解析成 undefined、不抛 YAML 错，
        // 必须与解析失败同等对待，不能当成「空配置」把树清空。
        await files.WriteAllTextAsync(ConfigPath, string.Empty);
        await tree.RefreshAsync();

        Assert.Equal(string.Empty, await files.ReadAllTextAsync(ConfigPath));
        Assert.Equal(["a"], Ids(tree));
    }

    private static string[] Ids(EntryFileTree tree) =>
        tree.Root.Data.Select(row => row.Id ?? "<null>").ToArray();

    private static async Task<InMemoryFileSystem> FilesWith(string path, string content)
    {
        var files = new InMemoryFileSystem();
        await files.WriteAllTextAsync(path, content);
        return files;
    }

    private static async Task<EntryFileTree> MountAsync(IFileSystem files)
    {
        var plugins = new PluginTable().Register(
            EntryFileTree.PluginName,
            EntryFileTree.Define(files, new FakeClock()));

        var ctx = new Context();
        var loader = new Loader(ctx, plugins);

        var id = await loader.CreateAsync(new EntryOptions
        {
            Id = "inc",
            Name = EntryFileTree.PluginName,
            Config = new EntryFileTreeOptions { Path = ConfigPath },
        });

        await loader.AwaitAsync();
        var loaded = loader.Resolve(id);
        if (loaded.PendingTask is { } pending)
        {
            await pending;
        }

        return Assert.IsType<EntryFileTree>(loaded.Subtree);
    }
}
