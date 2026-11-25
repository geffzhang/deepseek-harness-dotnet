namespace Dsh.Cli.Tests;

using Dsh.Boot.AppBoot;
using Dsh.Config;
using Dsh.Cosmokit;
using Dsh.Loader;

/// <summary>
/// <see cref="ConfigDumpLayers.Collect"/> 的行为测试（上游 <c>apps/cli/src/dump-config.ts</c>
/// 的 <c>collectConfigDumpLayers</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游没有这一个函数的 spec。</b> 它整条路径只在 <c>bin.ts</c> 里被真进程间接走到，
/// 而那条路上还有 <c>prepareProfile</c> 与 <c>renderConfigDump</c> 夹着。
/// 所以这里<b>直接构造 <see cref="Profile"/> 作为输入</b>——那一层是纯函数，
/// 把 profile 装载与磁盘目录布局排除在外，判据只落在"层的顺序、label 与内容"这三件事上。
/// </para>
/// <para>
/// <b>本层要守的分支只有五个</b>：bundle 层、profile 用户层（文件在／不在）、
/// home 层（文件在／不在）、argv 层（按 argv 顺序）、<c>defaultOnly</c> 短路。
/// <b>判据的数量不是目标，分支的覆盖才是</b>——一个分支一条，不为凑数拆句。
/// </para>
/// <para>
/// <b>进 <see cref="ProcessStateCollection"/> 是因为磁盘。</b> 这些用例在临时 home 里写补丁文件；
/// home 层的位置由 <c>$DSH_HOME</c> 决定，而 <c>ProfileBoot.HomePatchPath</c> 每次调用都现取，
/// 进程级状态被并行用例改动会让"home 层在哪"变成随机。
/// </para>
/// </remarks>
[Collection(ProcessStateCollection.Name)]
public sealed class ConfigDumpLayersTests : IDisposable
{
    private const string TestBinName = "test";

    private readonly List<string> _roots = [];

    /// <summary>删掉本次用过的全部临时目录。</summary>
    public void Dispose()
    {
        foreach (var root in _roots)
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // 删不掉不参与判据（Windows 上刚关掉的句柄会让目录短暂删不掉）。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }

        _roots.Clear();
    }

    /// <summary>bundle 层先来，label 是**包名**。</summary>
    /// <remarks>
    /// <para>
    /// <b>label 用包名不是路径，这是有意的。</b> dump 的输出是给人看的：bundle 层要让人认出
    /// "这是哪个包贡献的"，而 profile/home/argv 三层要让人认出"这是我改的那个文件"。
    /// 所以 bundle 层给包名、其余给路径——**同一种东西给两种形状**才是这里该守的。
    /// </para>
    /// <para>
    /// <b>只断言前两层，不断言整份列表。</b> 这一条守的是"bundle 层在最前面、label 是包名"，
    /// 而"一共几层"是别的判据的事。用整份列表相等当断言会让**任何**多一层少一层的变异
    /// 把它一起打红——观察面没变窄，判据就彼此不分家。
    /// </para>
    /// </remarks>
    [Fact]
    public void PutsBundleLayersFirstLabelledByPackageName()
    {
        var home = NewRoot();
        var loaded = NewProfile(
            layers:
            [
                new ProfileLayer("@scope/pkg-a", Path.Join(home, "pkg-a"), [], [Patch("a")]),
                new ProfileLayer("@scope/pkg-b", Path.Join(home, "pkg-b"), [], [Patch("b")]),
            ],
            patchPath: Path.Join(home, "profile", "cordis.patch.yml"),
            patches: []);

        var layers = ConfigDumpLayers.Collect(loaded, defaultOnly: false, patches: [], home: home);

        Assert.Equal("@scope/pkg-a", layers[0].Label);
        Assert.Equal("@scope/pkg-b", layers[1].Label);
        Assert.Equal(["a", "b"], layers.Take(2).SelectMany(layer => layer.Patches).Select(patch => patch.Id));
    }

    /// <summary>profile 自己那层夹在 bundle 层与 home 层之间，label 是**路径**。</summary>
    /// <remarks>
    /// <para>
    /// <b>位置本身是契约。</b> <see cref="ConfigDump.Render"/> 按"前 k 层拍平后一次应用"算快照，
    /// 所以层的个数与顺序会改变每一行的来源注释——把 profile 层挪到最后，
    /// 输出里 <c># == …, patched by …</c> 那几行就会指向不同的层。
    /// </para>
    /// <para>
    /// <b>断言的是三个层各自的**位置**，不是"整份列表长这样"。</b>
    /// 这一条守的是"profile 层在 bundle 之后、home 之前"；层数是别的判据的事。
    /// </para>
    /// </remarks>
    [Fact]
    public void PutsTheProfilesOwnLayerBetweenTheBundleLayersAndTheHomeLayer()
    {
        var home = NewRoot();
        var profileDir = Path.Join(home, "profile");
        Directory.CreateDirectory(profileDir);
        var patchPath = Path.Join(profileDir, "cordis.patch.yml");
        File.WriteAllText(patchPath, "- id: profile-layer\n  disabled: true\n");

        var loaded = NewProfile(
            layers: [new ProfileLayer("@scope/pkg", Path.Join(home, "pkg"), [], [])],
            patchPath: patchPath,
            patches: [Patch("profile-layer")]);

        File.WriteAllText(Path.Join(home, "cordis.patch.yml"), "- id: home-layer\n  disabled: true\n");

        var layers = ConfigDumpLayers.Collect(loaded, defaultOnly: false, patches: [], home: home);

        // 三个位置各自断言：bundle 在 0、profile 在 1、home 在 2。
        // 不用"整份列表相等"——那会让任何多一层少一层的变异把它一起打红。
        Assert.Equal("@scope/pkg", layers[0].Label);
        Assert.Equal(patchPath, layers[1].Label);
        Assert.Equal(Path.Join(home, "cordis.patch.yml"), layers[2].Label);
    }

    /// <summary>profile 自己那份文件不在 ⇒ **没有这一层**（不是一层空的）。</summary>
    /// <remarks>
    /// <para>
    /// 上游判的是 <c>existsSync(loaded.patchPath)</c>：文件不在就整个跳过。
    /// <b>「缺席」与「空」的区别在这里是可见的</b>——空层会让渲染多算一次快照，
    /// 而快照决定来源注释，于是"这一层存在但什么都没改"与"这一层根本不存在"
    /// 会给出**不同的输出**。
    /// </para>
    /// <para>
    /// <b>判据钉的是"这一层不在"，不是"一共几层"。</b>
    /// 后者会把 home 层与 argv 层的任何变化也拖进来，观察面就宽了。
    /// </para>
    /// </remarks>
    [Fact]
    public void OmitsTheProfilesOwnLayerWhenItsFileIsAbsent()
    {
        var home = NewRoot();
        var patchPath = Path.Join(home, "profile", "cordis.patch.yml");
        var loaded = NewProfile(
            layers: [new ProfileLayer("@scope/pkg", Path.Join(home, "pkg"), [], [])],
            patchPath: patchPath,
            patches: []);

        var layers = ConfigDumpLayers.Collect(loaded, defaultOnly: false, patches: [], home: home);

        // **按路径精确匹配**，不用 `Contains("cordis.patch.yml")`。
        // 那个谓词同时匹配 home 层（home 下那份也叫 `cordis.patch.yml`），
        // 于是"home 层多了一层"会把它一起打红——观察面比它声称的宽。
        Assert.DoesNotContain(layers, layer => layer.Label == patchPath);
    }

    /// <summary>home 层是**可选**的：文件不在就没有这一层。</summary>
    /// <remarks>
    /// <para>
    /// 上游 <c>loadOptionalPatches</c> 在 <c>ENOENT</c> 时返回 <c>undefined</c>，
    /// 那一层就<b>不存在</b>（不是空层）。这条与 argv 层那条成对——argv 层缺席是**配置错**，
    /// home 层缺席是**常态**。合成一个判据就丢掉了这个区别。
    /// </para>
    /// <para>
    /// <b>判据钉的是"home 层不在"，不是"一共几层"。</b>
    /// 后者会让 profile 层与 argv 层的任何变化也拖进来。
    /// </para>
    /// </remarks>
    [Fact]
    public void OmitsTheHomeLayerWhenItsFileIsAbsent()
    {
        var home = NewRoot();
        var loaded = NewProfile(
            layers: [new ProfileLayer("@scope/pkg", Path.Join(home, "pkg"), [], [])],
            patchPath: Path.Join(home, "profile", "cordis.patch.yml"),
            patches: []);

        var layers = ConfigDumpLayers.Collect(loaded, defaultOnly: false, patches: [], home: home);

        Assert.DoesNotContain(layers, layer => layer.Label == Path.Join(home, "cordis.patch.yml"));
    }

    /// <summary>argv 覆盖层按 **argv 顺序**来，不是按文件名顺序。</summary>
    /// <remarks>
    /// <para>
    /// 判据取"两个文件、传参顺序与文件名顺序相反"：按名字排的实现会给出另一组 label。
    /// </para>
    /// <para>
    /// <b>断言的是两个 argv 层之间的相对次序。</b>
    /// 用"整份列表相等"会让 home 层或 profile 层的任何变化也把它一起打红——
    /// 观察面宽了，判据就彼此不分家。
    /// </para>
    /// </remarks>
    [Fact]
    public void PutsTheArgvOverlaysLastInArgvOrder()
    {
        var home = NewRoot();
        var loaded = NewProfile(layers: [], patchPath: Path.Join(home, "profile", "cordis.patch.yml"), patches: []);
        var first = WriteOverlay(home, "a.yml", "alpha");
        var second = WriteOverlay(home, "b.yml", "beta");

        var layers = ConfigDumpLayers.Collect(loaded, defaultOnly: false, patches: [second, first], home: home);

        // **只取末尾两层的相对次序**，不断言整份列表。
        // 整份列表相等会把"home 层多了一层"之类也拖进来——观察面比它声称的宽。
        Assert.Equal([second, first], layers.TakeLast(2).Select(layer => layer.Label));
        Assert.Equal(["beta", "alpha"], layers.TakeLast(2).SelectMany(layer => layer.Patches).Select(patch => patch.Id));
    }

    /// <summary>argv 覆盖层的相对路径按**给的那个** cwd 解析。</summary>
    /// <remarks>
    /// <para>
    /// 文件只存在于 <c>cwd</c> 下面：忽略这个参数的实现会去进程 cwd 找，然后报"读不到覆盖层"。
    /// 上游写的是 <c>resolve(file)</c>——相对**当前工作目录**。
    /// </para>
    /// <para>
    /// <b>断言的是那个 argv 层自己的 label</b>（取最后一个），
    /// 不用 <c>Assert.Single</c>——那会断言"整份只有这一层"，
    /// 于是 home 层与 profile 层的任何变化也把它一起打红。
    /// </para>
    /// </remarks>
    [Fact]
    public void ResolvesARelativeOverlayAgainstTheGivenBaseDirectory()
    {
        var home = NewRoot();
        var loaded = NewProfile(layers: [], patchPath: Path.Join(home, "profile", "cordis.patch.yml"), patches: []);
        WriteOverlay(home, "relative.yml", "gamma");

        var layers = ConfigDumpLayers.Collect(
            loaded, defaultOnly: false, patches: ["relative.yml"], home: home, cwd: home);

        Assert.Equal(Path.GetFullPath(Path.Join(home, "relative.yml")), layers[^1].Label);
    }

    /// <summary>读不出来的 argv 覆盖层**不吞**：它是调用方点了名的配置错。</summary>
    /// <remarks>
    /// 上游这一层的态度与 home 层相反：那边缺席等于"没有这一层"，这边缺席是
    /// <c>failed to read overlay</c>。判据读的是**文案的前缀**——它要与 home 层那条
    /// "缺席不算错"形成对照，否则两层就看不出区别。
    /// </remarks>
    [Fact]
    public void RefusesAnArgvOverlayThatCannotBeRead()
    {
        var home = NewRoot();
        var loaded = NewProfile(layers: [], patchPath: Path.Join(home, "profile", "cordis.patch.yml"), patches: []);
        var absent = Path.Join(home, "absent.yml");

        var error = Assert.Throws<InvalidOperationException>(
            () => ConfigDumpLayers.Collect(
                loaded, defaultOnly: false, patches: [absent], home: home, binName: TestBinName));

        Assert.StartsWith($"{TestBinName}: failed to read overlay {absent}: ", error.Message, StringComparison.Ordinal);
    }

    /// <summary><c>defaultOnly</c> 只给 bundle 层，且**不读**另外三个来源的文件。</summary>
    /// <remarks>
    /// <para>
    /// <b>这条是恢复通道，而"不读"是它的全部意义。</b> 上游用它来救一个坏掉的
    /// <c>cordis.patch.yml</c>：那份文件解析不了时，带用户层去 dump 会**在读它的时候就炸**。
    /// 所以这条通道必须能在**完全不碰那几个文件**的情况下把 bundle 层打出来。
    /// </para>
    /// <para>
    /// <b>判据用一个"语法坏掉"的文件，而不是"不存在的文件"。</b>
    /// 不存在的文件两种实现都读得过去（要么跳过、要么报错）；只有"文件在但内容非法"
    /// 才能分辨"读了"与"没读"——读了会抛 <see cref="FormatException"/>，没读则安静返回。
    /// </para>
    /// </remarks>
    [Fact]
    public void DefaultOnlyKeepsTheBundleLayersWithoutReadingTheOtherSources()
    {
        var home = NewRoot();
        var profileDir = Path.Join(home, "profile");
        Directory.CreateDirectory(profileDir);
        var patchPath = Path.Join(profileDir, "cordis.patch.yml");
        File.WriteAllText(patchPath, "this: is not a patch list\n");

        File.WriteAllText(Path.Join(home, "cordis.patch.yml"), "also: not a patch list\n");
        WriteOverlay(home, "broken.yml", "unused");

        var loaded = NewProfile(
            layers: [new ProfileLayer("@scope/pkg", Path.Join(home, "pkg"), [], [Patch("bundle")])],
            patchPath: patchPath,
            patches: []);

        var layers = ConfigDumpLayers.Collect(loaded, defaultOnly: true, patches: ["broken.yml"], home: home);

        var layer = Assert.Single(layers);
        Assert.Equal("@scope/pkg", layer.Label);
        Assert.Equal("bundle", Assert.Single(layer.Patches).Id);
    }

    /// <summary>层的内容真的能喂给渲染：label 与补丁都传得下去。</summary>
    /// <remarks>
    /// <b>这条不是重复，是接缝。</b> <see cref="ConfigDump.Render"/> 要的是
    /// <c>Layer(Label, Patches)</c>；本层产出别的东西（拍平的列表、或换了名字的层），
    /// 编译能过、判据也能过，<b>但渲染那一步就接不上</b>。
    /// 所以这里真的渲染一次，看输出里有没有出现那个 label。
    /// </remarks>
    [Fact]
    public void ProducesLayersThatRenderIntoTheDump()
    {
        var home = NewRoot();
        var basePath = Path.Join(home, "cordis.yml");
        File.WriteAllText(basePath, "- id: base-row\n  name: '@scope/base'\n");
        var loaded = NewProfile(
            layers: [new ProfileLayer("@scope/pkg", Path.Join(home, "pkg"), [], [Patch("base-row")])],
            patchPath: Path.Join(home, "profile", "cordis.patch.yml"),
            patches: []);

        var layers = ConfigDumpLayers.Collect(loaded, defaultOnly: false, patches: [], home: home);
        var dump = ConfigDump.Render(TestBinName, basePath, layers, _ => { });

        // base 那一行被 bundle 层改掉了 ⇒ 它的来源注释里带上这个层。
        // **这不是"渲染器的行为"，是"层的内容真的进去了"**：
        // 一个只把 label 传下去、没把补丁传下去的实现，渲染结果一样，但这里不会红。
        Assert.Contains("patched by @scope/pkg", dump, StringComparison.Ordinal);
    }

    /// <summary>造一个临时根目录。</summary>
    private string NewRoot()
    {
        var root = Path.GetFullPath(
            Path.Join(Path.GetTempPath(), "dsh-cli-dump-layers-" + Guid.NewGuid().ToString("n")));
        Directory.CreateDirectory(root);
        _roots.Add(root);
        return root;
    }

    /// <summary>造一个只带指定层的 profile。</summary>
    /// <remarks>
    /// <b>直接构造，不走装载。</b> 装载那一路要 bundle、包表、锚点三样东西，
    /// 而本层不关心它们——把 profile 当成输入，判据就只落在层收集这件事上。
    /// </remarks>
    private static Profile NewProfile(
        IReadOnlyList<ProfileLayer> layers,
        string patchPath,
        IReadOnlyList<PatchOptions> patches) =>
        new("custom", Path.GetDirectoryName(patchPath) ?? patchPath, layers, patchPath, patches, []);

    /// <summary>造一条"禁用某行"的补丁。</summary>
    /// <remarks>
    /// <b><c>disabled</c> 落在 <c>Overrides</c> 里，不在补丁的顶层。</b>
    /// 补丁的顶层只有 <c>id</c>／<c>name</c>／<c>insert</c> 三个"这层指向谁"的字段，
    /// 要改什么得进 <c>Overrides</c>——本仓用 <c>Optional</c> 三态表示"没设置过"，
    /// 那个区别对渲染结果有影响，所以不能拿默认值糊过去。
    /// </remarks>
    private static PatchOptions Patch(string id) => new()
    {
        Id = id,
        Overrides = new EntryOptionsPatch { Disabled = Optional<bool?>.Of(true) },
    };

    /// <summary>写一份覆盖层，内容是一条"禁用某行"的补丁。</summary>
    private static string WriteOverlay(string dir, string fileName, string id)
    {
        var path = Path.Join(dir, fileName);
        File.WriteAllText(path, $"- id: {id}\n  disabled: true\n");
        return path;
    }
}
