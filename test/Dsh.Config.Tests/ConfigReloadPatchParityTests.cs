namespace Dsh.Config.Tests;

using Dsh.Cordis;
using Dsh.Cosmokit;
using Dsh.Infra;
using Dsh.Infra.Fakes;
using Dsh.Loader;

/// <summary>
/// §331 —— 配置级热重载下 <c>overlay patches</c> 重新应用的三条判据
/// （上游 <c>packages/boot/app-boot/tests/config-reload.spec.ts</c>，差异账 <c>C020</c>）。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **判重（数到格）**：既有 <c>EntryFileTreeTests</c> 的
/// <c>Refresh_WhenTheContentIsUnchanged_ShouldNotTouchTheTree</c>／
/// <c>Refresh_WhenTheContentChanged_ShouldRealignTheRows</c>／
/// <c>Refresh_WhenTheFileBecomesInvalid_ShouldKeepTheRunningTree</c>
/// 三格都**没有配置补丁**，判的是「裸文件的树」；
/// <c>Mount_WhenPatchesAreConfigured_ShouldApplyThemAfterReading</c> 只判**初次装载**。
/// 上游 spec 的 <c>include refresh with overlay patches</c>／
/// <c>include patches layered over one base</c> 两族问的是
/// 「每次重读是否把插入补丁与覆盖补丁都重新应用，与初次加载等价」——本仓没人判过。
/// </para>
/// <para>
/// ⚠️ **规划落点按实测改**：<c>C020.test</c> 写的
/// <c>tests/Dsh.Boot.Tests/ConfigReloadTests.cs</c> 不存在；
/// 被测对象 <c>EntryFileTree.RefreshAsync</c> 住在 <c>Dsh.Config</c>，
/// 夹具也在 <c>Dsh.Config.Tests</c>（§328/§329/§330 同族）。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**：T1 只钉「插入补丁每次重读都重新应用」、
/// T2 只钉「后一个覆盖补丁仍能命中前一个补丁插入的行」、
/// T3 只钉「读失败时保留的是**带补丁**的树、不是裸文件数据」；
/// 每条都以初次装载的形状作正对照，不把「零异常」当判据。
/// </para>
/// <para>
/// ⚠️ **诚实边界**：本片只收口配置级热重载（上游 config-only 模式）的行为欠账，
/// **不提供模块级 HMR**；<c>C020</c> 保持 <c>gap</c>。
/// </para>
/// </remarks>
public sealed class ConfigReloadPatchParityTests
{
    private static readonly string ConfigPath = System.IO.Path.GetFullPath("/cfg/dsh.yaml");

    [Fact]
    public async Task RefreshReappliesInsertedPatchesToTheNewFileContent()
    {
        var files = await FilesWith(ConfigPath, "- id: a\n  name: alpha\n");
        var tree = await MountAsync(files, new EntryFileTreeOptions
        {
            Path = ConfigPath,
            Patches = [InsertB()],
        });

        // 正对照：初次装载 = 文件行 + 补丁插入行。
        Assert.Equal(["a", "b"], Ids(tree));

        await files.WriteAllTextAsync(
            ConfigPath,
            "- id: a\n  name: alpha\n- id: c\n  name: gamma\n");
        await tree.RefreshAsync();
        await tree.AwaitAsync();

        // 本条**只钉插入补丁的重新应用**：与「对新文件应用同一份补丁」逐位等价，
        // 不是把上一次的补丁结果粘在新数据后面，也不是只留裸文件行。
        Assert.Equal(["a", "c", "b"], Ids(tree));
    }

    [Fact]
    public async Task RefreshKeepsALaterPatchDisablingAnInsertedRow()
    {
        var files = await FilesWith(ConfigPath, "- id: a\n  name: alpha\n");
        var tree = await MountAsync(files, new EntryFileTreeOptions
        {
            Path = ConfigPath,
            Patches =
            [
                InsertB(),
                new PatchOptions
                {
                    Id = "b",
                    Overrides = new EntryOptionsPatch { Disabled = Optional<bool?>.Of(true) },
                },
            ],
        });

        // 正对照：初次装载里，后一条覆盖补丁确实命中了前一条插入的行。
        Assert.Equal(["a", "b"], Ids(tree));
        Assert.Equal(true, DisabledOf(tree, "b"));

        await files.WriteAllTextAsync(
            ConfigPath,
            "- id: a\n  name: alpha\n- id: c\n  name: gamma\n");
        await tree.RefreshAsync();
        await tree.AwaitAsync();

        // 本条**只钉覆盖补丁的重新应用**：重读之后插入行仍被禁用，
        // 且新进来的 c 没有被顺手禁用（不是把 Disabled 泼到整棵树上）。
        Assert.Equal(["a", "c", "b"], Ids(tree));
        Assert.Equal(true, DisabledOf(tree, "b"));
        Assert.NotEqual(true, DisabledOf(tree, "c"));
    }

    [Fact]
    public async Task AFailedRefreshKeepsThePatchedTreeNotTheBareFile()
    {
        var files = await FilesWith(ConfigPath, "- id: a\n  name: alpha\n");
        var tree = await MountAsync(files, new EntryFileTreeOptions
        {
            Path = ConfigPath,
            Patches = [InsertB()],
        });

        // 正对照：失败之前跑着的树确实带补丁插入行。
        Assert.Equal(["a", "b"], Ids(tree));

        await files.WriteAllTextAsync(ConfigPath, "not: an array");
        await tree.RefreshAsync();

        // 本条**只钉失败时保留的是带补丁的树**：既有判据只判过裸树 ["a"]，
        // 若有人在 catch 里用裸 _data 覆盖回去，b 会静默消失。
        Assert.Equal(["a", "b"], Ids(tree));
    }

    private static PatchOptions InsertB() =>
        new() { Insert = [new EntryOptions { Id = "b", Name = "beta" }] };

    private static string[] Ids(EntryFileTree tree) =>
        tree.Root.Data.Select(row => row.Id ?? "<null>").ToArray();

    private static bool? DisabledOf(EntryFileTree tree, string id) =>
        tree.Root.Data.Single(row => row.Id == id).Disabled;

    private static async Task<InMemoryFileSystem> FilesWith(string path, string content)
    {
        var files = new InMemoryFileSystem();
        await files.WriteAllTextAsync(path, content);
        return files;
    }

    private static async Task<EntryFileTree> MountAsync(
        IFileSystem files,
        EntryFileTreeOptions options)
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
            Config = options,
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
