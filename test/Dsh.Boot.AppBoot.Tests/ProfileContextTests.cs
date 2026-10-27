namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Config;
using Dsh.Cosmokit;
using Dsh.Loader;

/// <summary>
/// <see cref="ProfilePatches"/> 与 <see cref="ProfileContext"/>：一棵树的补丁栈是怎么算出来的。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游只有一条 <c>it</c>。</b> <c>profile.spec.ts</c> 里那条
/// <c>composes current files from profile data and retains launch overlay and telemetry precedence</c>
/// 是一个顶层 <c>it</c>（1 次执行），里面串了六句断言；它测的是<strong>同一个函数</strong>的
/// 六条互不相干的规则。本仓按"一条判据只钉一条规则"拆开——这与 §137「第 1 条拆成两个判据」
/// 是同一个做法，不是为了凑数：一条断言红的时候，你得知道是哪条规则坏了。
/// </para>
/// <para>
/// <b>另有四条上游没有的判据</b>，各自因为一个"上游零覆盖"的理由存在：
/// </para>
/// <list type="number">
/// <item><description><c>initialProfile</c> 那条 <c>??</c> 分支——上游用例全都不传它，而 <c>runProfile</c> 天天传；</description></item>
/// <item><description>home 层的"可选层"口径（文件缺席 vs 文件坏掉）——两种"没有"必须分开；</description></item>
/// <item><description><c>hasRow</c> 的不落地反例——带 id 却打不到行的补丁，上游没有这种夹具；</description></item>
/// <item><description><c>userLayer: false</c> 的"连解析都不碰"——见该用例的注释，这条是<b>变异找出来的</b>。</description></item>
/// </list>
/// </remarks>
public sealed class ProfileContextTests : TempRoots
{
    private const string Name = "test";
    private const string BinName = "test-bin";

    /// <summary>判兼容性用的"正在跑的版本"。夹具里的包都不声明要求。</summary>
    private const string RuntimeVersion = "0.1.7";

    private const string TelemetryRowId = "session-telemetry-otel";

    /// <summary>出厂 <c>base</c> bundle 里"挂上遥测那一行"的补丁。</summary>
    private const string TelemetryInsert =
        "- insert:\n"
        + "  - id: session-telemetry-otel\n"
        + "    name: telemetry\n";

    // ── 上游那一条 `it` 的六条规则 ──────────────────────────────────────────────

    /// <summary>
    /// <c>readBundlePatches</c> 只拍平选中 bundle 的补丁，**不碰 profile 自己的补丁文件**。
    /// </summary>
    [Fact]
    public void ReadsBundlePatchesInBundleOrderAndSkipsTheUserLayer()
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, [
            ("first", Disable(true)),
            ("second", Disable(false)),
        ]);

        var dir = ProfileLayout.ResolveProfileDir(Name, root);
        ProfileLayout.InitProfile(dir, ["first", "second"]);
        // profile 自己那一层：内容与两个 bundle 都不同，出现就说明读错了层。
        File.WriteAllText(PatchesFile(dir), "- id: only-in-profile\n  disabled: true\n");

        var patches = ProfilePatches.ReadBundlePatches(BinName, Context(root, anchor));

        Assert.Equal(2, patches.Count);
        // 顺序＝bundle 顺序：`first` 那条（true）在前，`second` 那条（false）在后。
        Assert.All(patches, static patch => Assert.Equal(TelemetryRowId, patch.Id));
        Assert.Equal<bool?>(true, patches[0].Overrides.Disabled.Value);
        Assert.Equal<bool?>(false, patches[1].Overrides.Disabled.Value);
    }

    /// <summary>
    /// <c>readBundlePatches</c> 连**解析**都不碰用户层：盘上那份坏掉也不影响它。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>这条判据是被变异找出来的。</b> 上一版只在盘上放一份**合法**的用户补丁，
    /// 然后断言"补丁条数还是两个"——而 `userLayer: true` 同样能过它：用户层被解析进
    /// <c>Profile.Patches</c>，而这个函数只拍平 <c>Profile.Layers</c>，两份东西根本不碰面。
    /// 于是那条断言对 `userLayer` 这个参数一点约束都没有。
    /// </para>
    /// <para>
    /// <b>真正的后果是"同一份文件被解析两次"。</b> 用户层由
    /// <see cref="ProfilePatches.ReadProfilePatches"/> 单独按可选层读；这里再读一遍，
    /// 一份坏文件就会报两遍（或者一处抛一处静默）。所以判据落在**坏文件也不抛**上：
    /// 那份文件在这个函数的视野里不该存在。
    /// </para>
    /// </remarks>
    [Fact]
    public void ReadsBundlePatchesWithoutParsingTheUserLayer()
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, [("first", Disable(true)), ("second", Disable(false))]);

        var dir = ProfileLayout.ResolveProfileDir(Name, root);
        ProfileLayout.InitProfile(dir, ["first", "second"]);
        // 用户层是**坏的**：谁去解析它，谁就当场炸。
        File.WriteAllText(PatchesFile(dir), "- id: broken\n  disabled: [oops\n");

        var patches = ProfilePatches.ReadBundlePatches(BinName, Context(root, anchor));

        Assert.Equal(2, patches.Count);
        // 对照：同一份文件在"读用户层"的那个入口上确实会抛——否则这条用例可能只是因为
        // 那个文件根本没被解析器看见（比如路径算错了）而绿。
        Assert.Throws<FormatException>(() => ProfilePatches.ReadProfilePatches(BinName, Context(root, anchor)));
    }

    /// <summary>
    /// 叠放顺序：home 层压过 profile 层、overlay 压过 home 层、遥测开关压过一切。
    /// </summary>
    /// <remarks>
    /// <b>判据是"最后一层写什么，结果就是什么"。</b> 每层都给一个不同的 <c>disabled</c>，
    /// 于是合成结果直接告诉你谁赢了。只断言"结果是 true"是不够的——那样三种不同的叠放顺序都能过。
    /// </remarks>
    [Fact]
    public void AppliesProfileThenHomeThenOverlayThenTelemetryInOrder()
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, [("base", TelemetryInsert)]);
        var dir = ProfileLayout.ResolveProfileDir(Name, root);
        ProfileLayout.InitProfile(dir, ["base"]);

        // profile 层说 true，home 层说 false：home 赢。
        File.WriteAllText(PatchesFile(dir), Disable(true));
        File.WriteAllText(Path.Join(root, ProfileLayout.PatchFileName), Disable(false));
        Assert.Equal<bool?>(false, Composed(root, anchor, dir, overlays: [], telemetryDisabledEnv: null));

        // overlay 说 true：它在 home 之上。
        Assert.Equal<bool?>(true, Composed(root, anchor, dir, Overlay(Disable(true)), telemetryDisabledEnv: null));

        // overlay 说 false、遥测开关又开着：遥测最后追加，所以它赢。
        Assert.Equal<bool?>(
            true, Composed(root, anchor, dir, Overlay(Disable(false)), telemetryDisabledEnv: "1"));
    }

    /// <summary>home 层与 profile 层的先后，以及 home 层缺席时落到 profile 层。</summary>
    [Fact]
    public void LetsTheHomeLayerOutrankTheProfileLayer()
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, [("base", TelemetryInsert)]);
        var dir = ProfileLayout.ResolveProfileDir(Name, root);
        ProfileLayout.InitProfile(dir, ["base"]);

        File.WriteAllText(PatchesFile(dir), Disable(true));
        File.WriteAllText(Path.Join(root, ProfileLayout.PatchFileName), Disable(false));
        Assert.Equal<bool?>(false, Composed(root, anchor, dir, overlays: [], telemetryDisabledEnv: null));

        // 反过来写：home 说 true、profile 说 false ⇒ 仍然是 home 赢。
        File.WriteAllText(PatchesFile(dir), Disable(false));
        File.WriteAllText(Path.Join(root, ProfileLayout.PatchFileName), Disable(true));
        Assert.Equal<bool?>(true, Composed(root, anchor, dir, overlays: [], telemetryDisabledEnv: null));

        // home 层整个不存在时，落到 profile 层。
        File.Delete(Path.Join(root, ProfileLayout.PatchFileName));
        Assert.Equal<bool?>(false, Composed(root, anchor, dir, overlays: [], telemetryDisabledEnv: null));
    }

    /// <summary><c>DSH_TELEMETRY_DISABLED</c> 的<b>任何非空值</b>都禁用，包括 <c>'0'</c> 与 <c>'false'</c>。</summary>
    /// <param name="disabledEnv">环境值。</param>
    /// <param name="expected">期望的 <c>disabled</c>；<see langword="null"/> 表示"没人碰过它"。</param>
    /// <remarks>
    /// <para>
    /// <b>这是隐私开关的取向问题，不是笔误。</b> 把 <c>'false'</c> 读成"打开遥测"是"默认开启"的
    /// 另一种写法；这里宁可"不小心关掉"也不要"不小心开着"。判据是逐个**字面量**钉的：
    /// 上游那条用例只试了 <c>'false'</c> 一个值，而"按真值判断"的实现同样能过它
    /// （<c>'false'</c> 在 JS 里也是真值），于是那条用例其实证明不了取向。
    /// </para>
    /// <para>
    /// 空值那两行期望 <see langword="null"/> 而不是 <see langword="false"/>：开关不生成补丁，
    /// 于是没有任何一层碰过这一行，它的 <c>disabled</c> 就是"没提到"（上游是 <c>undefined</c>，
    /// 与 <c>false</c> 同义，见 <see cref="EntryOptions.Disabled"/> 的注释）。
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData("1", true)]
    [InlineData("0", true)]
    [InlineData("false", true)]
    [InlineData("true", true)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void TreatsAnyNonEmptyTelemetrySwitchAsDisabled(string? disabledEnv, bool? expected)
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, [("base", TelemetryInsert)]);
        var dir = ProfileLayout.ResolveProfileDir(Name, root);
        ProfileLayout.InitProfile(dir, ["base"]);

        Assert.Equal<bool?>(expected, Composed(root, anchor, dir, [], disabledEnv));
    }

    /// <summary>组合里没有遥测那一行时，不生成补丁（自定义 profile 可以不挂遥测）。</summary>
    [Fact]
    public void SkipsTheTelemetryPatchWhenTheCompositionHasNoRow()
    {
        // base 的补丁什么都不挂：这棵树上没有 session-telemetry-otel 那一行。
        var root = NewRoot();
        var anchor = StageInstallation(root, [("base", "- insert:\n  - id: unrelated\n    name: other\n")]);
        var dir = ProfileLayout.ResolveProfileDir(Name, root);
        ProfileLayout.InitProfile(dir, ["base"]);

        var patches = ProfilePatches.ReadProfilePatches(BinName, Context(root, anchor, disabledEnv: "1"));

        Assert.DoesNotContain(patches, static patch => patch.Id == TelemetryRowId);
        // 而且那一行本来就不存在，合成结果里也没有它。
        Assert.DoesNotContain(EntryComposition.Compose([patches]), static row => row.Id == TelemetryRowId);
    }

    /// <summary>返回的补丁与入参**不共享可变状态**（上游 <c>structuredClone</c>）。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游那条断言是 <c>patches.at(-1)!.disabled = true</c> 之后看 overlay 有没有被改。</b>
    /// C# 里 <c>disabled</c> 是 <c>init</c>-only，改不动，所以真正能穿透的是**配置树**
    /// （字典/列表）。这条判据就拿字典去改：改返回值的那份，入参那份必须一个字都不变。
    /// 只断言"两个不是同一个实例"是不够的——浅拷贝同样满足它，而浅拷贝正是要防的东西。
    /// </para>
    /// <para>
    /// <b>两条路都要断。</b> 上游的 <c>structuredClone</c> 是一次性拷整棵数组，两条路一起覆盖；
    /// 本仓拆成 <c>Overrides.Config</c> 与 <c>Insert[i].Config</c> 两处各自拷，漏一处只错一半——
    /// 只测其中一条，另一条就是零判据（§138「一个共享判据必须两侧都断」）。
    /// </para>
    /// </remarks>
    [Fact]
    public void ReturnsDetachedPatchesThatDoNotShareTheirConfigTree()
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, [("base", TelemetryInsert)]);
        var dir = ProfileLayout.ResolveProfileDir(Name, root);
        ProfileLayout.InitProfile(dir, ["base"]);

        // 两条路各给一个配置树，都握在手上，于是"入参那份变没变"可以直接问。
        var overrideConfig = new Dictionary<string, object?>(StringComparer.Ordinal) { ["mode"] = "fast" };
        var insertedConfig = new Dictionary<string, object?>(StringComparer.Ordinal) { ["mode"] = "slow" };
        var overridePatch = new PatchOptions
        {
            Id = "with-config",
            Overrides = new EntryOptionsPatch { Config = Optional<object?>.Of(overrideConfig) },
        };
        var insertPatch = new PatchOptions
        {
            Insert =
            [
                new EntryOptions
                {
                    Id = "inserted",
                    Name = "other",
                    Config = insertedConfig,
                },
            ],
        };

        var patches = ProfilePatches.ReadProfilePatches(
            BinName, Context(root, anchor, [overridePatch, insertPatch]), initialProfile: null);

        var returnedOverride = Assert.IsAssignableFrom<IDictionary<string, object?>>(
            patches.Single(static patch => patch.Id == "with-config").Overrides.Config.Value);
        var returnedInsert = Assert.IsAssignableFrom<IDictionary<string, object?>>(
            patches.SelectMany(static patch => patch.Insert ?? []).Single(static entry => entry.Id == "inserted").Config);

        Assert.NotSame(overrideConfig, returnedOverride);
        Assert.NotSame(insertedConfig, returnedInsert);
        returnedOverride["mode"] = "tampered";
        returnedInsert["mode"] = "tampered";

        // 穿透就该是坏的：入参那两份必须一个字都不变。
        Assert.Equal("fast", overrideConfig["mode"]);
        Assert.Equal("slow", insertedConfig["mode"]);
        // 而且刚才那两处改动确实生效过（否则"没穿透"可能只是因为它改的是别的对象）。
        Assert.Equal("tampered", returnedOverride["mode"]);
        Assert.Equal("tampered", returnedInsert["mode"]);
    }

    /// <summary>
    /// "有没有遥测那一行"问的是<b>合成之后的树</b>，不是补丁里出现过这个 id。
    /// </summary>
    /// <remarks>
    /// <b>这是 <c>hasRow</c> 的唯一边界：一条补丁可以带着这个 id 却打不到任何行。</b>
    /// 夹具里那条 <c>insert</c> 指定的目标组 <c>ghost-group</c> 在树上不存在，于是它被整条跳过——
    /// 树里没有遥测那一行。若实现改成"扫一遍补丁里的 id"，它会认为有行、生成一条
    /// <c>id: session-telemetry-otel</c> 的补丁，而那条补丁照样打不到东西，
    /// Loader 每次启动都会多一条"entry not found"。这条用例的观测量是**补丁条数**
    /// （扫 id 会产生第二条），不是合成结果——两种实现的合成结果是一样的。
    /// </remarks>
    [Fact]
    public void TreatsATelemetryRowThatNeverLandedAsAbsent()
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, [
            ("base", "- id: ghost-group\n  insert:\n  - id: session-telemetry-otel\n    name: telemetry\n"),
        ]);
        var dir = ProfileLayout.ResolveProfileDir(Name, root);
        ProfileLayout.InitProfile(dir, ["base"]);

        var patches = ProfilePatches.ReadProfilePatches(BinName, Context(root, anchor, disabledEnv: "1"));

        Assert.Single(patches);
        Assert.DoesNotContain(EntryComposition.Compose([patches]), static row => row.Id == TelemetryRowId);
    }

    // ── 上游没有判据、但接线要求钉住的两条 ──────────────────────────────────────

    /// <summary>给了已装载的 profile 时，那一层读**它**，不再去读盘上的文件。</summary>
    /// <remarks>
    /// <b>上游写的是 <c>initialProfile?.patches ?? loadOptionalPatches(context.patchPath)</c>，
    /// 而它的用例全都不传 <c>initialProfile</c>。</b> 这条分支只有 <c>runProfile</c> 用得上，
    /// 所以上游零判据。本仓的判据是"装载时盘上说 true、之后盘上改成 false、结果必须还是 true"——
    /// 如果实现去读了文件，这条会红。
    /// </remarks>
    [Fact]
    public void UsesTheLoadedProfileLayerInsteadOfRereadingTheFile()
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, [("base", TelemetryInsert)]);
        var dir = ProfileLayout.ResolveProfileDir(Name, root);
        ProfileLayout.InitProfile(dir, ["base"]);

        File.WriteAllText(PatchesFile(dir), Disable(true));
        var loaded = ProfileLoader.LoadProfileDirectory(BinName, dir, anchor, RuntimeVersion);
        Assert.Single(loaded.Patches);

        // 装载之后把盘上那份改掉：谁去读文件，谁就会拿到 true→false 的另一半。
        File.WriteAllText(PatchesFile(dir), Disable(false));

        var rows = EntryComposition.Compose(
            [ProfilePatches.ReadProfilePatches(BinName, Context(root, anchor), loaded)]);

        Assert.Equal<bool?>(true, rows.Single(row => row.Id == TelemetryRowId).Disabled);
    }

    /// <summary>
    /// home 层是"可选层"：文件不在 = 没有这一层，文件坏 = 抛。
    /// </summary>
    /// <remarks>
    /// <b>这两种"没有"必须分开。</b> 缺席是绝大多数机器的常态（谁也不会先写一个空的
    /// <c>$DSH_HOME/cordis.patch.yml</c>）；而"在的、但解析不了"是一份用不了的补丁，
    /// 静默跳过会让用户以为它生效了。<see cref="PatchDocument"/> 那一层已经判过这条口径，
    /// 这里判的是**接线有没有用对入口**（<c>LoadOptional</c> 而不是 <c>LoadOverlay</c>）。
    /// </remarks>
    [Fact]
    public void TreatsAMissingHomeLayerAsAbsentAndABrokenOneAsFatal()
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, [("base", TelemetryInsert)]);
        var dir = ProfileLayout.ResolveProfileDir(Name, root);
        ProfileLayout.InitProfile(dir, ["base"]);

        var homePatch = Path.Join(root, ProfileLayout.PatchFileName);
        Assert.False(File.Exists(homePatch));
        _ = ProfilePatches.ReadProfilePatches(BinName, Context(root, anchor));

        File.WriteAllText(homePatch, "- id: broken\n  disabled: [oops\n");
        Assert.Throws<FormatException>(() => ProfilePatches.ReadProfilePatches(BinName, Context(root, anchor)));
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>一条"把遥测那一行设成 <paramref name="disabled"/>" 的补丁文件正文。</summary>
    /// <param name="disabled">是否禁用。</param>
    /// <returns>YAML 正文。</returns>
    private static string Disable(bool disabled) =>
        $"- id: {TelemetryRowId}\n  disabled: {(disabled ? "true" : "false")}\n";

    /// <summary>把一段补丁 YAML 解析成覆盖层（与 <c>--patch</c> 走同一个入口）。</summary>
    /// <param name="yaml">补丁正文。</param>
    /// <returns>补丁列表。</returns>
    private static IReadOnlyList<PatchOptions> Overlay(string yaml) =>
        PatchDocument.Parse(BinName, Path.Join(Path.GetTempPath(), "overlay.yml"), yaml, PatchDocument.OverlayLabel);

    /// <summary>造一包启动器事实。</summary>
    /// <param name="home">harness home。</param>
    /// <param name="anchor">安装锚点。</param>
    /// <param name="overlays">覆盖层。</param>
    /// <param name="disabledEnv">遥测开关的原值。</param>
    /// <returns>上下文。</returns>
    private static ProfileContext Context(
        string home,
        string anchor,
        IReadOnlyList<PatchOptions>? overlays = null,
        string? disabledEnv = null)
    {
        var dir = ProfileLayout.ResolveProfileDir(Name, home);
        return new ProfileContext
        {
            Name = Name,
            Dir = dir,
            PatchPath = PatchesFile(dir),
            InstallAnchor = anchor,
            Cwd = home,
            Home = home,
            StartedBundles = ["base"],
            Overlays = overlays ?? [],
            TelemetryDisabledEnv = disabledEnv,
            RuntimeVersion = RuntimeVersion,
        };
    }

    /// <summary>算一遍，返回合成之后遥测那一行的 <c>disabled</c>。</summary>
    /// <param name="home">harness home。</param>
    /// <param name="anchor">安装锚点。</param>
    /// <param name="dir">profile 目录（顺带断言它确实在那儿）。</param>
    /// <param name="overlays">覆盖层。</param>
    /// <param name="telemetryDisabledEnv">遥测开关原值。</param>
    /// <returns>合成结果里那一行的 <c>disabled</c>（没人碰过时为空）。</returns>
    private static bool? Composed(
        string home,
        string anchor,
        string dir,
        IReadOnlyList<PatchOptions> overlays,
        string? telemetryDisabledEnv)
    {
        Assert.True(Directory.Exists(dir));
        var context = Context(home, anchor, overlays, telemetryDisabledEnv);
        var rows = EntryComposition.Compose([ProfilePatches.ReadProfilePatches(BinName, context)]);
        return rows.Single(row => row.Id == TelemetryRowId).Disabled;
    }

    /// <summary>造一份"装好的应用"：一个 app 目录 ＋ 它 node_modules 下的若干 bundle。</summary>
    /// <param name="root">临时根。</param>
    /// <param name="bundles">包名与该包补丁文件的内容（<see langword="null"/> 表示这个包不是 bundle）。</param>
    /// <param name="appName">应用包名。</param>
    /// <returns>应用的 <c>package.json</c> 绝对路径。</returns>
    /// <remarks>
    /// <b>与 <see cref="ProfileLoaderTests"/> 里那份同形。</b> 这个项目里现在有三份"造一份安装"
    /// 的夹具（另一份在 <see cref="BundleResolverTests"/>，签名不同）。这一轮没有合并：
    /// 合并要动十几条已经绿的用例，而这一片的目标是加判据。下一次碰它们时优先收到一处——
    /// 三份各写一遍同一个盘上形状，就是三份会各自漂移的"安装长什么样"。
    /// </remarks>
    private static string StageInstallation(
        string root,
        IReadOnlyList<(string Bundle, string? Patch)> bundles,
        string appName = "dsh-app")
    {
        var appDir = Path.Join(root, "app");
        Directory.CreateDirectory(Path.Join(appDir, "node_modules"));

        var dependencies = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (bundle, patch) in bundles)
        {
            dependencies[bundle] = "0.0.0";

            var dir = Path.Join(appDir, "node_modules", bundle);
            Directory.CreateDirectory(dir);

            var manifest = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = bundle,
                ["version"] = "0.0.0",
                ["main"] = "./index.js",
                ["dependencies"] = new Dictionary<string, object?>(StringComparer.Ordinal),
            };
            if (patch is not null)
            {
                manifest["dsh"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["bundle"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["patch"] = "./cordis.patch.yml",
                    },
                };
            }

            File.WriteAllText(Path.Join(dir, "package.json"), JsonConfig.Dump(manifest));
            File.WriteAllText(Path.Join(dir, "index.js"), $"export const packageName = \"{bundle}\"\n");
            if (patch is not null) File.WriteAllText(Path.Join(dir, "cordis.patch.yml"), patch);
        }

        var app = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["name"] = appName,
            ["version"] = "0.0.0",
            ["main"] = "./index.js",
            ["dependencies"] = dependencies,
        };
        File.WriteAllText(Path.Join(appDir, "package.json"), JsonConfig.Dump(app));
        File.WriteAllText(Path.Join(appDir, "index.js"), $"export const packageName = \"{appName}\"\n");

        return Path.Join(appDir, "package.json");
    }

    /// <summary>profile 自己那份补丁文件的路径。</summary>
    /// <param name="dir">profile 目录。</param>
    /// <returns>绝对路径。</returns>
    private static string PatchesFile(string dir) => Path.Join(dir, ProfileLayout.PatchFileName);
}
