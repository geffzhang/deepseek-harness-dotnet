namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Config;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Infra.Fakes;
using Dsh.Loader;

/// <summary>
/// <see cref="RootInclude"/> 与 <see cref="HostResolvedPlugins"/>：根 include 那一行怎么捏出来。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一组的判据分两层，别混。</b> 上层是纯形状（id／插件名／<c>config.path</c>／<c>patches</c> 缺席），
/// 下层是真装配（把两个内置插件注册进一张<b>起始为空</b>的表，再读一份真配置文件）。
/// 只有上层会漏掉"形状对了但没接上"；只有下层会漏掉"接上了但形状不对"。
/// </para>
/// <para>
/// 上游 <c>mountRootInclude</c> 在 <c>app-boot.spec.ts</c> 里<b>一条直接用例都没有</b>
/// （按 <c>mountRootInclude</c> 与 <c>bareModuleBaseUrl</c> grep 该目录，零命中）——
/// 它只被 <c>boot</c> 间接走到。所以这里的判据不是"照上游抄"，而是按函数里每个分支各自补一条。
/// </para>
/// </remarks>
public sealed class RootIncludeTests
{
    /// <summary>配置文件里的一行：<c>alpha</c>。</summary>
    private const string Yaml = "- id: alpha\n  name: alpha\n";

    /// <summary>配置文件的绝对路径。</summary>
    /// <remarks>
    /// <b>不能写 <c>"/cfg/dsh.yaml"</c>。</b> 在 Windows 上它<b>是</b>根相对路径，
    /// 而假文件系统按字符串存键：一边写成 <c>/cfg/dsh.yaml</c>、另一边被 <c>GetFullPath</c> 补成
    /// <c>E:\cfg\dsh.yaml</c>，症状是"文件明明写了却说找不到"（同 <see cref="Dsh.Config.Tests.EntryFileTreeTests"/>）。
    /// </remarks>
    private static readonly string ConfigPath = Path.GetFullPath("/cfg/dsh.yaml");

    private static async Task<InMemoryFileSystem> FilesWith(string path, string content)
    {
        var files = new InMemoryFileSystem();
        await files.WriteAllTextAsync(path, content);
        return files;
    }

    /// <summary>造一个只有 <c>alpha</c> 的表（两个内置插件都<b>不在</b>里面）。</summary>
    private static (Context Ctx, Loader Loader, PluginTable Table) Host(
        IFileSystem files,
        List<string>? log = null)
    {
        var table = new PluginTable().Register("alpha", (_, _) =>
        {
            log?.Add("load:alpha");
            return Effect.None.Instance;
        });

        var ctx = new Context();
        return (ctx, new Loader(ctx, table), table);
    }

    /// <summary>一个把"谁被问了什么名字"记下来的源。</summary>
    private sealed class RecordingSource(string tag, List<string> log) : IPluginSource
    {
        public ValueTask<Plugin> ResolveAsync(string name, CancellationToken cancellationToken = default)
        {
            log.Add($"{tag}:{name}");
            return ValueTask.FromResult(new Plugin(static (_, _) => Effect.None.Instance, tag));
        }
    }

    // ── 形状 ────────────────────────────────────────────────────────────────

    [Fact]
    public void PinsTheRootIncludeIdAndPluginName()
    {
        var row = RootInclude.Build(ConfigPath, null);

        // 字面量而不是引用常量：这两个值会进启动诊断与 Loader 的失败链，
        // 上游为此特意钉死 id（随机 id 会让两次启动的诊断对不上）。
        Assert.Equal("include", row.Id);
        Assert.Equal("cordis:include", row.Name);
    }

    [Fact]
    public void LeavesThePatchesKeyAbsentWhenThereIsNothingToPatch()
    {
        // 空表与"没有这一层"在上游是两个形状（`...(len > 0 ? { patches } : {})`）。
        // 本仓用 null 表示缺席：`EntryFileTree` 读到空表会真的跑一遍 EntryPatcher.Apply。
        Assert.Null(Assert.IsType<EntryFileTreeOptions>(RootInclude.Build(ConfigPath, []).Config).Patches);
        Assert.Null(Assert.IsType<EntryFileTreeOptions>(RootInclude.Build(ConfigPath, null).Config).Patches);
    }

    [Fact]
    public void KeepsThePreparedPatchLayersAsTheyAre()
    {
        var layer = new PatchOptions { Insert = [new EntryOptions { Id = "beta", Name = "beta" }] };

        var options = Assert.IsType<EntryFileTreeOptions>(RootInclude.Build(ConfigPath, [layer]).Config);

        // 判"层数与原样"，**不判"是不是同一个列表对象"**：`EntryFileTree` 只读它，
        // 复制一份与传原数组行为完全一样 ⇒ 那条断言判不出东西（变异 M4 就是这么跑绿的，
        // 已删）。第一版这里写的 `Assert.Same(layer, …)` 更糟：`[.. prepared]` 复制列表、
        // 元素引用不变，于是注释在说"不是复制一份"、判据对复制零约束。
        var only = Assert.Single(options.Patches!);
        Assert.Equal("beta", Assert.Single(only.Insert!).Id);
    }

    [Fact]
    public void NormalizesTheConfigPath()
    {
        var messy = Path.Join(Path.GetDirectoryName(ConfigPath), "sub", "..", "dsh.yaml");

        var options = Assert.IsType<EntryFileTreeOptions>(RootInclude.Build(messy, null).Config);

        // 上游的 pathToFileURL 顺手归一了；本仓也得归一，因为这个值参与"HMR 时配置变了没有"的比对。
        Assert.Equal(ConfigPath, options.Path);
        Assert.True(Path.IsPathRooted(options.Path), "config.path must be absolute");

        // 本仓给的是路径不是 file URL（C203）。给 URL 也能被 ResolveFileName 收下，
        // 于是这条很容易被"改回去也能跑绿"，必须按字面量钉。
        Assert.False(options.Path.Contains("file:", StringComparison.Ordinal), "config.path is a path, not a URL");
    }

    // ── baseUrl 两侧同源 ────────────────────────────────────────────────────

    [Fact]
    public async Task ComputesTheSameBaseUrlTheTreeUsesForItself()
    {
        var files = await FilesWith(ConfigPath, Yaml);
        var (_, loader, _) = Host(files);

        var entry = await RootInclude.MountAsync(loader, files, new FakeClock(), new RootIncludeMountOptions
        {
            ConfigPath = ConfigPath,
        });
        await loader.AwaitAsync();

        // 共享判据必须两侧都断：这个值准入要用（parentUrl）、树自己也要用（子行的相对锚点），
        // 两边各算一次就会分叉，而分叉的症状不是报错，是"准入判的目录和实际加载的目录不是同一个"。
        Assert.Equal(RootInclude.BaseUrl(ConfigPath), entry!.Subtree!.Context.BaseUrl);
    }

    [Fact]
    public void EndsTheBaseUrlAtTheConfigDirectory()
    {
        var url = RootInclude.BaseUrl(ConfigPath);

        // 尾分隔符不是装饰：少了它，`new Uri(base, "a.yml")` 会把最后一段当文件名替换掉。
        Assert.EndsWith("/", url, StringComparison.Ordinal);
        Assert.False(url.Contains("dsh.yaml", StringComparison.Ordinal), "the base names the directory, not the file");
    }

    // ── 装饰器 ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("./local.mjs")]
    [InlineData("../up.mjs")]
    [InlineData("cordis:group")]
    [InlineData("cordis:include")]
    public async Task SendsRelativeAndBuiltinNamesToTheTreesOwnTable(string name)
    {
        var log = new List<string>();
        var source = new HostResolvedPlugins(new RecordingSource("ambient", log), new RecordingSource("host", log));

        await source.ResolveAsync(name);

        Assert.Equal([$"ambient:{name}"], log);
    }

    [Theory]
    [InlineData("some-plugin")]
    [InlineData("/opt/plugins/a.dll")]
    [InlineData("CORdis:group")]
    public async Task SendsBareAndAbsoluteNamesToTheHostSource(string name)
    {
        var log = new List<string>();
        var source = new HostResolvedPlugins(new RecordingSource("ambient", log), new RecordingSource("host", log));

        await source.ResolveAsync(name);

        // 绝对路径不以 `.` 开头 ⇒ 与裸包名一样走宿主（上游先把它转成 file URL 再交出去）。
        // `CORdis:group` 大小写不同就不是内置插件：上游是逐字 startsWith。
        Assert.Equal([$"host:{name}"], log);
    }

    // ── 真装配 ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task RegistersBothBuiltinsBeforeCreatingTheRow()
    {
        var files = await FilesWith(ConfigPath, Yaml);
        var log = new List<string>();
        var (_, loader, table) = Host(files, log);

        // 起始表里两个内置插件都没有：这一步要是漏了，create 会以 PluginNotFoundException 失败，
        // 而错误消息看起来像"配置写错了插件名"。
        Assert.DoesNotContain(EntryFileTree.PluginName, table.Names);
        Assert.DoesNotContain(Group.PluginName, table.Names);

        var entry = await RootInclude.MountAsync(loader, files, new FakeClock(), new RootIncludeMountOptions
        {
            ConfigPath = ConfigPath,
        });
        await loader.AwaitAsync();

        Assert.NotNull(entry);
        Assert.Equal(RootInclude.Id, entry.Id);
        Assert.Same(entry, loader.Resolve(RootInclude.Id));
        Assert.Contains(EntryFileTree.PluginName, table.Names);
        Assert.Contains(Group.PluginName, table.Names);

        // 配置里那一行真的加载了：注册对了但文件没读到是另一种坏法。
        Assert.Equal(["load:alpha"], log);
    }

    [Fact]
    public async Task AppliesThePreparedPatchLayersToTheRootInclude()
    {
        var files = await FilesWith(ConfigPath, Yaml);
        var log = new List<string>();
        var (_, loader, table) = Host(files, log);
        table.Register("beta", (_, _) =>
        {
            log.Add("load:beta");
            return Effect.None.Instance;
        });

        await RootInclude.MountAsync(loader, files, new FakeClock(), new RootIncludeMountOptions
        {
            ConfigPath = ConfigPath,
            Patches = [new PatchOptions { Insert = [new EntryOptions { Id = "beta", Name = "beta" }] }],
        });
        await loader.AwaitAsync();

        // 形状对了但没接到根 include 上是这一片最容易犯的错：只有"那一行真的跑起来了"能判出来。
        Assert.Contains("load:beta", log);
        Assert.Equal(2, log.Count);
    }

    [Fact]
    public async Task HandsTheHostSourceToEveryIncludeRow()
    {
        var files = await FilesWith(ConfigPath, Yaml);
        var (_, loader, table) = Host(files);
        var log = new List<string>();

        var entry = await RootInclude.MountAsync(loader, files, new FakeClock(), new RootIncludeMountOptions
        {
            ConfigPath = ConfigPath,
            HostPlugins = new RecordingSource("host", log),
        });
        await loader.AwaitAsync();

        var decorated = Assert.IsType<HostResolvedPlugins>(entry!.Subtree!.Plugins);
        Assert.Same(table, decorated.Ambient);
        Assert.Equal("host", (await decorated.Host.ResolveAsync("x")).Name);

        // 嵌套 include 拿到的**也是**装饰过的源，不是原表：上游换掉的是整个内置插件类
        // （`ctx.loader.builtins.include = HostResolvedRootInclude`），子类里没有任何"我是不是根"的
        // 判断，所以每个 include 树都按同一个策略解析裸名。判"只对根生效"会红，而那是想来的、
        // 不是读来的——函数名里的 root 说的是"它挂的是根那一行"，不是"覆盖只作用在根"。
        var nested = await loader.CreateAsync(new EntryOptions
        {
            Id = "nested",
            Name = EntryFileTree.PluginName,
            Config = new EntryFileTreeOptions { Path = ConfigPath },
        });
        await loader.AwaitAsync();

        var alsoDecorated = Assert.IsType<HostResolvedPlugins>(loader.Resolve(nested).Subtree!.Plugins);
        Assert.Same(table, alsoDecorated.Ambient);
    }

    [Fact]
    public async Task LeavesTheRootIncludeOnItsOwnTableWithoutAHostSource()
    {
        var files = await FilesWith(ConfigPath, Yaml);
        var (_, loader, table) = Host(files);

        var entry = await RootInclude.MountAsync(loader, files, new FakeClock(), new RootIncludeMountOptions
        {
            ConfigPath = ConfigPath,
        });
        await loader.AwaitAsync();

        Assert.Same(table, entry!.Subtree!.Plugins);
    }

    [Fact]
    public async Task RejectsAPluginSourceItCannotRegisterInto()
    {
        var files = await FilesWith(ConfigPath, Yaml);
        var ctx = new Context();
        var loader = new Loader(ctx, new RecordingSource("ambient", []));

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => RootInclude.MountAsync(
            loader,
            files,
            new FakeClock(),
            new RootIncludeMountOptions { ConfigPath = ConfigPath }));

        // 静默跳过会让"内置插件没注册上"变成下一条 create 的失败，而那条消息不提这件事。
        Assert.Contains("writable plugin table", thrown.Message, StringComparison.Ordinal);
    }
}
