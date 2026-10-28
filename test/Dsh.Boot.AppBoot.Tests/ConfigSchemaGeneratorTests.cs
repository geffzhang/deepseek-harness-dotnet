namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Config;
using Dsh.Cordis;
using Dsh.Cosmokit;
using Dsh.Infra.Host;
using Dsh.Loader;
using Dsh.Schema;

/// <summary>
/// <see cref="ConfigSchemaGenerator"/> 的判据（上游 <c>config-schema.spec.ts</c> 里
/// <c>describe('generateConfigSchema')</c> 那 **2 个 <c>it</c>**）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游两条，本仓五条执行。</b> 第一条（<c>owns ordered composition, skipped-bundle diagnostics,
/// and runtime resolution without mutating layers</c>）一次断了六件事，本仓按"失败时要能一眼看出是哪一件"
/// 拆成四个方法：合成与诊断（A）、包表那一次调用（C）、层不被改写（D），以及一条本仓补的
/// "生成器不读 <c>profile.layers</c>"（B，见下）。第二条（<c>propagates resolution setup failure
/// without starting collection</c>）是 E。
/// </para>
/// <para>
/// <b>B 是本仓自己补的判据，上游夹具让这一格不可观测。</b> 上游那条用例虽然给
/// <c>profile.layers</c> 塞了一层，但那一层的 <c>patches</c> 是空的，于是"生成器到底读了
/// <c>layers</c> 还是 <c>profile.layers</c>"两边结果一样。而这不是吹毛求疵：
/// <c>profile.layers</c> 只有 bundle 那几层，用户层 / home 层 / <c>--patch</c> 都不在里面，
/// 读错的那一版会**少掉用户写的所有行而不报错**。
/// </para>
/// <para>
/// <b>上游那条 <c>expect(dispose).toHaveBeenCalledOnce()</c> 不写。</b> 收集期在本仓不装模块解析拦截
/// （<c>C227</c> ①），没有可释放的东西；写一句"没有东西要释放"只会是绿装饰。
/// </para>
/// <para>
/// <b>包表接缝是假的，插件源也是假的。</b> 真的 <see cref="ProfileResolution.CreateRuntimeResolution"/>
/// 要读盘上的 <c>package.json</c> 与 <c>node_modules</c>，而这一层要判的是
/// "它被调用了吗、拿的是什么参数、什么时候被调用"——那三件事只有换掉才能观察。
/// 上游同样 <c>vi.spyOn(profileOperations, 'createRuntimeResolution')</c>。
/// </para>
/// </remarks>
public sealed class ConfigSchemaGeneratorTests : TempRoots
{
    private const string RuntimeVersion = "1.2.3";

    private readonly string _root;

    /// <summary>造一个临时根（profile 目录就是它）。</summary>
    public ConfigSchemaGeneratorTests() => _root = NewRoot();

    /// <summary>合成顺序、被跳过 bundle 的 error、补丁告警的 warning，以及 <c>complete</c>。</summary>
    /// <remarks>
    /// <b>诊断的顺序在这里是判据。</b> 上游的期望值是一个**有序**数组：先"缺了一个 bundle"，
    /// 再"某条补丁没打到"。两者都没有 <c>path</c>（前者不属于任何一行，后者是补丁自己的事），
    /// 所以文档末尾那趟按位置的重排不会换它们的先后——顺序全靠生成器自己的追加顺序。
    /// </remarks>
    [Fact]
    public async Task ComposesLayersInOrderAndReportsSkippedBundlesBeforePatchWarnings()
    {
        var recorder = new Recorder(_root);
        var profile = NewProfile(skipped:
        [
            new SkippedBundle("missing", "Error: cannot resolve profile bundle \"missing\""),
        ]);

        var dump = await recorder.Generator().GenerateAsync(
            profile, SampleLayers().Layers, recorder.InstallAnchor, RuntimeVersion, recorder.Home);

        // 合成顺序即文档顺序：组的子行挂在 `/0/config/0` 上（段名是 config，不是 children）。
        Assert.Equal(["/0", "/0/config/0"], dump.Entries.Select(entry => entry.Path).ToArray());
        Assert.Equal(["cordis:group", "server"], dump.Entries.Select(entry => entry.Name!).ToArray());

        // `/0/config/0` 拿到了原生 schema；组那一行没有 Config（组自己解析 config）。
        Assert.Equal(ConfigSchemaEntryStatus.Schema, dump.Entries[1].Status);

        Assert.Equal(2, dump.Diagnostics.Count);

        var skippedBundle = dump.Diagnostics[0];
        Assert.Equal(ConfigSchemaDiagnosticLevel.Error, skippedBundle.Level);
        Assert.Null(skippedBundle.Path);
        Assert.Equal(
            "Selected profile bundle \"missing\" could not be loaded; repair or remove its bundle selection.",
            skippedBundle.Message);

        var patchWarning = dump.Diagnostics[1];
        Assert.Equal(ConfigSchemaDiagnosticLevel.Warning, patchWarning.Level);
        Assert.Null(patchWarning.Path);
        Assert.Equal("patch: entry \"absent\" not found", patchWarning.Message);

        // 一条 error 诊断就够让整份文档不完整——那个 bundle 没装上，schema 确实少了一块。
        Assert.False(dump.Complete);
        Assert.Equal("test", dump.Profile);
    }

    /// <summary>生成器只吃调用方给的层，<b>不读</b> <c>profile.layers</c>（本仓补充，理由见类型备注）。</summary>
    [Fact]
    public async Task KeepsThePreparedProfilesOwnLayersOutOfTheGeneration()
    {
        var recorder = new Recorder(_root);
        var decoy = new ProfileLayer(
            "loaded",
            _root,
            [Path.Join(_root, "bundle.yml")],
            [new PatchOptions { Insert = [new EntryOptions { Id = "bundle-only", Name = "server" }] }]);
        var profile = NewProfile(layers: [decoy]);

        var dump = await recorder.Generator().GenerateAsync(
            profile, SampleLayers().Layers, recorder.InstallAnchor, RuntimeVersion, recorder.Home);

        Assert.DoesNotContain("bundle-only", dump.Entries.Select(entry => entry.Id));
        Assert.Equal(2, dump.Entries.Count);
    }

    /// <summary>包表只算一遍，输入是安装锚点与那份 profile；插件源从算出来的那一份打开。</summary>
    /// <remarks>
    /// <b>"一遍"也是判据。</b> 算两遍不会报错（第二份覆盖第一份），只会让一次生成读两遍
    /// <c>node_modules</c>——那是每秒几十次系统调用的差别，用户看不见，但上游断的就是这一句。
    /// </remarks>
    [Fact]
    public async Task ResolvesTheRuntimeTableOnceBeforeOpeningAnyPluginSource()
    {
        var recorder = new Recorder(_root);
        var profile = NewProfile();

        await recorder.Generator().GenerateAsync(
            profile, SampleLayers().Layers, recorder.InstallAnchor, RuntimeVersion, recorder.Home);

        var call = Assert.Single(recorder.ResolutionCalls);
        Assert.Equal(recorder.InstallAnchor, call.InstallAnchor);
        Assert.Equal(RuntimeVersion, call.RuntimeVersion);
        Assert.Same(profile, call.Profile);
        Assert.Equal(recorder.Home, call.Home);

        // 打开插件源拿到的就是刚才算出来的那一份（不是重算的第二份）。
        Assert.Same(recorder.LastResolution, Assert.Single(recorder.OpenedResolutions));
    }

    /// <summary>调用方给的补丁层一个字节都不改（上游那句 <c>structuredClone</c> 的对照物）。</summary>
    /// <remarks>
    /// <b>本仓这条是护栏，不是被变异覆盖的判据。</b> 上游必须先 <c>structuredClone</c>，是因为
    /// 它的 <c>applyEntryPatches</c> 会**就地**往目标行的 <c>config</c> 数组里 push——那个数组就是
    /// 前一层 <c>insert</c> 里那个对象的字段，于是补丁层跟着一起变。本仓的
    /// <see cref="EntryPatcher"/> 用 `row with { Config = merged }` 换一个对象，天生不改输入；
    /// 删掉其中任何一行都不会让这条用例变红，**只有把它改写回就地 push 才会**。
    /// 所以它不计入"每条判据都被变异约束"的账，理由记在 <c>05-roadmap.md</c> §166。
    /// </remarks>
    [Fact]
    public async Task LeavesTheSuppliedLayersUntouched()
    {
        var recorder = new Recorder(_root);
        var profile = NewProfile();
        var (layers, groupRow, groupPatch) = SampleLayers();

        _ = await recorder.Generator().GenerateAsync(
            profile, layers, recorder.InstallAnchor, RuntimeVersion, recorder.Home);

        // 第二层往组里插了一行；如果它就地改了第一层那一行的 config，这里会是 1。
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(groupRow.Config));
        Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(groupPatch.Insert));
        Assert.True(layers[2][0].Overrides.Config.HasValue);
    }

    /// <summary>包表算不出来 ⇒ 原样抛出，而且<b>一个插件源都不打开</b>。</summary>
    /// <remarks>
    /// <b>这是上游 <c>expect(installRuntimeInterception).not.toHaveBeenCalled()</c> 在本仓唯一的等价观测面。</b>
    /// 上游那句话判的是"拦截器没装、也就是一个插件都还没开始加载"；本仓的对应动作是
    /// <see cref="ConfigSchemaGenerationSeams.OpenPlugins"/>——它要是被调用了，说明收集已经起步。
    /// 异常原样抛（不包一层）：调用方要看见的是"能不能算包表"这件事本身。
    /// </remarks>
    [Fact]
    public async Task PropagatesResolutionFailureWithoutOpeningAPluginSource()
    {
        var recorder = new Recorder(_root) { ResolutionFailure = new InvalidOperationException("resolution setup failed") };
        var profile = NewProfile();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            recorder.Generator().GenerateAsync(
                profile, SampleLayers().Layers, recorder.InstallAnchor, RuntimeVersion, recorder.Home));

        Assert.Equal("resolution setup failed", error.Message);
        Assert.Empty(recorder.OpenedResolutions);

        // 包表那一次调用**发生过**（它是失败的那一步），只是后面没有继续。
        Assert.Single(recorder.ResolutionCalls);
    }

    /// <summary>上游夹具那三层：插一个组、往组里插一行、再打一条打不到 id 的补丁。</summary>
    /// <returns>层、那个组行（判"没被改写"用）、以及插它的那条补丁。</returns>
    private static (IReadOnlyList<IReadOnlyList<PatchOptions>> Layers, EntryOptions GroupRow, PatchOptions GroupPatch)
        SampleLayers()
    {
        var groupRow = new EntryOptions
        {
            Id = "group",
            Name = Group.PluginName,
            Group = true,
            Config = Array.Empty<EntryOptions>(),
        };
        var groupPatch = new PatchOptions { Insert = [groupRow] };

        IReadOnlyList<IReadOnlyList<PatchOptions>> layers =
        [
            [groupPatch],
            [new PatchOptions { Id = "group", Insert = [new EntryOptions { Id = "server", Name = "server", Config = "configured" }] }],
            [new PatchOptions
            {
                Id = "absent",
                Overrides = new EntryOptionsPatch { Config = Optional<object?>.Of(new Dictionary<string, object?>(StringComparer.Ordinal)) },
            }],
        ];
        return (layers, groupRow, groupPatch);
    }

    /// <summary>装好的 profile；<paramref name="layers"/> 与 <paramref name="skipped"/> 由用例决定。</summary>
    private Profile NewProfile(
        IReadOnlyList<ProfileLayer>? layers = null,
        IReadOnlyList<SkippedBundle>? skipped = null) =>
        new("test", _root, layers ?? [], Path.Join(_root, "cordis.patch.yml"), [], skipped ?? []);

    /// <summary>两处接缝的记录器：谁被调了、拿的是什么、返回了什么。</summary>
    private sealed class Recorder
    {
        private readonly string _root;

        public Recorder(string root)
        {
            _root = root;
            Home = Path.Join(root, "home");
            InstallAnchor = Path.Join(root, "installation.json");
        }

        /// <summary>包表接缝抛什么（<see langword="null"/> 表示正常返回一份空表）。</summary>
        public Exception? ResolutionFailure { get; init; }

        public string Home { get; }

        public string InstallAnchor { get; }

        public List<(string InstallAnchor, string RuntimeVersion, Profile Profile, string? Home)> ResolutionCalls { get; } = [];

        public List<ProfileRuntimeResolution> OpenedResolutions { get; } = [];

        /// <summary>最后一次算出来的包表；用例拿它判"插件源拿到的是同一份"。</summary>
        public ProfileRuntimeResolution? LastResolution { get; private set; }

        public ConfigSchemaGenerator Generator() => new(PhysicalFileSystem.Instance, new ConfigSchemaGenerationSeams
        {
            CreateRuntimeResolution = (installAnchor, runtimeVersion, profile, home) =>
            {
                ResolutionCalls.Add((installAnchor, runtimeVersion, profile, home));
                if (ResolutionFailure is { } failure) throw failure;

                LastResolution = new ProfileRuntimeResolution(
                    installAnchor,
                    runtimeVersion,
                    home ?? _root,
                    new RuntimeResolution(Path.Join(_root, "profiles"), profile.Dir, [], [], []));
                return LastResolution;
            },
            OpenPlugins = resolution =>
            {
                OpenedResolutions.Add(resolution);
                return new PluginTable()
                    .Register(Group.PluginName, Group.Define())
                    .Register("server", Declared(SchemaNode.String()));
            },
        });

        /// <summary>一份声明：只有配置校验器，入口永不运行。</summary>
        private static Plugin Declared(IConfigSchema config) => new(static (_, _) => Effect.None.Instance, config: config);
    }
}
