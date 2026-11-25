namespace Dsh.Cli.Tests;

using Dsh.Boot.AppBoot;
using Dsh.Config;
using Dsh.HomePaths;

/// <summary>
/// <see cref="RunDumpConfig"/> 的行为测试（上游 <c>apps/cli/src/dump-config.ts</c>
/// 的 <c>runDumpConfig</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游没有这个函数的 spec。</b> 它整条路径只在 <c>bin.ts</c> 里被真进程间接走到，
/// 而且上游自己的注释把这段标了 <c>/* v8 ignore start */</c>——"由 built-bin 验收驱动"。
/// 所以这里的判据按<b>分支</b>补：装载参数、根配置锚点、层顺序、输出去处、恢复通道。
/// </para>
/// <para>
/// <b>这一层与 §627 的 <see cref="ConfigDumpLayers"/> 分界在哪。</b> 那边测"层怎么收集"，
/// 这边测"<b>接线</b>"——它把 <c>defaultOnly</c> 同时喂给装载与层收集、
/// 把渲染锚在 profile 的根配置文件上、把输出写进给的那个 writer。
/// 三件事都是**在层收集之外**的决定，层收集的判据一条也覆盖不到。
/// </para>
/// <para>
/// <b>⚠️ 夹具必须造一个真实的 bundle 包。</b> 第一版用"空 bundle 列表"的 profile，
/// 于是根配置是 <c>[]</c>、没有任何层能改动它 ⇒ <b>渲染输出只有一个换行</b>，
/// 而三条判据都在断言"输出里有某个字符串" ⇒ 一起红。
/// 那不是我实现错了，是<b>我对"空列表渲染成什么"的假设错了</b>
/// （<see cref="ConfigDump.Render"/> 对空行集不产出任何行）。
/// 现在夹具照上游真实形态造：<c>&lt;install&gt;/node_modules/&lt;pkg&gt;/package.json</c>
/// 带 <c>dsh.bundle.patch</c>，bundle 层于是有真实补丁——上游 <c>--dump-config</c>
/// 打出来的 382 行正是这个形状。
/// </para>
/// <para>
/// <b>进 <see cref="ProcessStateCollection"/> 是因为磁盘、<c>$DSH_HOME</c> 与进程 cwd。</b>
/// 有一条用例会切 cwd；并行用例共用进程 cwd 会让别人读到错的目录。
/// </para>
/// </remarks>
[Collection(ProcessStateCollection.Name)]
public sealed class RunDumpConfigTests : IDisposable
{
    private const string TestBinName = "test";
    private const string RuntimeVersion = "0.1.0";
    private const string BundleName = "dsh-test-bundle";

    private readonly List<string> _homes = [];

    /// <summary>删掉本次用过的全部临时 home，并还原 cwd。</summary>
    public void Dispose()
    {
        foreach (var home in _homes)
        {
            try
            {
                Directory.Delete(home, recursive: true);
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

        _homes.Clear();
    }

    /// <summary>渲染的基址是 profile 目录里的**根配置文件**，不是 cwd。</summary>
    /// <remarks>
    /// <para>
    /// <b>这条守的是"两条路锚在同一个文件上"。</b> 上游注释：
    /// <c>// The dump anchors on the same empty root file the boot includes.</c>
    /// 锚错了（比如锚到 cwd 的 <c>cordis.yml</c>）在"恰好 cwd 里也有一份"时**看不出任何症状**，
    /// 而在别的目录跑就整份 dump 崩掉——那是一个只在别人机器上出现的错。
    /// </para>
    /// <para>
    /// <b>怎么分辨：把 cwd 里放一份**语法坏掉**的 <c>cordis.yml</c>。</b>
    /// 锚错了 ⇒ 渲染器去解析它 ⇒ 抛 <see cref="FormatException"/>；
    /// 锚对了 ⇒ 那份文件根本不看，安静渲染出 bundle 层那一段。
    /// </para>
    /// <para>
    /// <b>不能用"输出里有 <c>[]</c>"当判据</b>：空列表渲染出来**就是空**。
    /// 第一版正是这么写的，三条一起红。**判据的错与实现的错在这里长得一样**——
    /// 区别在于上游也这么渲染，而我是拿"应该有个 []"去猜的。
    /// </para>
    /// </remarks>
    [Fact]
    public void AnchorsTheDumpOnTheProfilesRootConfigFileNotTheCurrentDirectory()
    {
        var home = NewHome();
        NewProfile(home, "custom");
        var output = new StringWriter();

        // cwd 里放一份**语法坏掉**的根配置：锚错了就会去解析它并抛错。
        var stray = NewStrayDirectory(home);
        File.WriteAllText(
            Path.Join(stray, ProfileBoot.ProfileRootFileName),
            "this: is not an entry list\n");
        var original = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(stray);

            // 不抛 ⇒ 没读 cwd 那份。
            RunDumpConfig.Run(
                "custom", defaultOnly: false, patches: [], fromDefaultProfile: null,
                installAnchor: NewInstallAnchor(home), runtimeVersion: RuntimeVersion,
                output: output, home: home, binName: TestBinName);
        }
        finally
        {
            Directory.SetCurrentDirectory(original);
        }

        // 顺带钉住 bundle 层真的被渲染了（否则"没抛"在"什么都没读"时也成立）。
        Assert.Contains($"# == {BundleName}", output.ToString(), StringComparison.Ordinal);
    }

    /// <summary><c>--patch</c> 覆盖层会出现在输出里，且带的来源标注指向那个文件。</summary>
    /// <remarks>
    /// <b>这条是接线判据，不是层收集判据。</b> 它要证明的是「argv 传进来的路径真的
    /// 一路走到了渲染」，而不是「层收集会收集 argv 层」——后者
    /// <see cref="ConfigDumpLayersTests"/> 已经钉过。
    /// 分辨方法：只断言**输出里出现了那个基名**，不重复断言层的个数或顺序。
    /// </remarks>
    [Fact]
    public void RendersTheArgvOverlaysIntoTheOutput()
    {
        var home = NewHome();
        NewProfile(home, "custom");
        var overlay = Path.Join(NewStrayDirectory(home), "extra.patch.yml");
        // 覆盖层要改的是 bundle 层插进来的那一行（按 id 打）。
        File.WriteAllText(overlay, $"- id: {BundleName}-row\n  disabled: true\n");
        var output = new StringWriter();

        RunDumpConfig.Run(
            "custom", defaultOnly: false, patches: [overlay], fromDefaultProfile: null,
            installAnchor: NewInstallAnchor(home), runtimeVersion: RuntimeVersion,
            output: output, home: home, binName: TestBinName);

        // 覆盖层的基名出现在来源标注里（渲染按基名标注基础层、按路径标注覆盖层）。
        Assert.Contains("extra.patch.yml", output.ToString(), StringComparison.Ordinal);
    }

    /// <summary><c>defaultOnly</c> 同时关掉装载的用户层与层收集的三层——只打 bundle 层。</summary>
    /// <remarks>
    /// <para>
    /// <b>两处都由同一个开关控制，这条判据要证明它们**同时**生效。</b>
    /// 只关一处会留下半吊子状态：关了层收集但没说 <c>userLayer:false</c>，
    /// 装载那一步仍会去解析 <c>cordis.patch.yml</c>——而恢复通道存在的全部理由就是
    /// **那份文件可能坏掉**。所以判据必须用一份**语法坏掉**的用户补丁：
    /// 不存在的话两种实现都读得过去，分辨不出来。
    /// </para>
    /// <para>
    /// <b>也不能只断言"没抛异常"。</b> 不抛可能是"没读"，也可能是"读了但容忍了"
    /// ——后者是错的行为，却同样不抛。
    /// </para>
    /// </remarks>
    [Fact]
    public void DefaultOnlySkipsTheBrokenUserPatchInsteadOfParsingIt()
    {
        var home = NewHome();
        var profileDir = NewProfile(home, "custom");

        // ⚠️ 语法坏掉的用户补丁：读了必抛，没读则安静。
        File.WriteAllText(
            Path.Join(profileDir, ProfileLayout.PatchFileName),
            "this: is not a patch list\n");
        // home 层也放一份坏掉的（另一条来源，同样不该被碰）。
        File.WriteAllText(
            Path.Join(home, ProfileLayout.PatchFileName),
            "also: not a patch list\n");

        var output = new StringWriter();

        // 抛异常本身就是判据：说明它去解析了那份坏文件。
        RunDumpConfig.Run(
            "custom", defaultOnly: true, patches: [], fromDefaultProfile: null,
            installAnchor: NewInstallAnchor(home), runtimeVersion: RuntimeVersion,
            output: output, home: home, binName: TestBinName);

        var text = output.ToString();
        // bundle 层还在（恢复通道打的就是它）。
        Assert.Contains($"# == {BundleName}", text, StringComparison.Ordinal);
        // 那两份坏文件的内容不该出现（读了会炸，或至少会被写进输出）。
        Assert.DoesNotContain("not a patch list", text, StringComparison.Ordinal);
    }

    /// <summary><c>defaultOnly</c> 为假时，用户补丁**会**被读进来。</summary>
    /// <remarks>
    /// <b>与上一条成对，缺了它上一条就没有分辨力。</b>
    /// 若实现无论 <c>defaultOnly</c> 是真是假都不读用户补丁，
    /// 上一条（真的时候不读）照样绿——那它守的就不是"开关生效"而是"从来没读过"。
    /// 这条用同一份**合法**的用户补丁，要求它出现在输出的来源标注里。
    /// </remarks>
    [Fact]
    public void ReadsTheUserLayerWhenDefaultOnlyIsFalse()
    {
        var home = NewHome();
        var profileDir = NewProfile(home, "custom");
        File.WriteAllText(
            Path.Join(profileDir, ProfileLayout.PatchFileName),
            $"- id: {BundleName}-row\n  disabled: true\n");
        var output = new StringWriter();

        RunDumpConfig.Run(
            "custom", defaultOnly: false, patches: [], fromDefaultProfile: null,
            installAnchor: NewInstallAnchor(home), runtimeVersion: RuntimeVersion,
            output: output, home: home, binName: TestBinName);

        var text = output.ToString();
        // 用户层的 label 是**路径**（含 cordis.patch.yml），它出现在 patched by 那行里。
        Assert.Contains("cordis.patch.yml", text, StringComparison.Ordinal);
        Assert.Contains("patched by", text, StringComparison.Ordinal);
    }

    /// <summary>输出写进给的那个 writer，不是标准输出。</summary>
    /// <remarks>
    /// <b>这条看着琐碎，但它守的是"这个函数的输出契约可测"。</b>
    /// 一个写死 <see cref="Console.Out"/> 的实现功能完全正确——
    /// 而调用方就再也无法在不重定向整个进程的前提下验证它输出什么。
    /// </remarks>
    [Fact]
    public void WritesTheDumpIntoTheGivenWriter()
    {
        var home = NewHome();
        NewProfile(home, "custom");
        var output = new StringWriter();

        RunDumpConfig.Run(
            "custom", defaultOnly: true, patches: [], fromDefaultProfile: null,
            installAnchor: NewInstallAnchor(home), runtimeVersion: RuntimeVersion,
            output: output, home: home, binName: TestBinName);

        Assert.Contains($"# == {BundleName}", output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>诊断前缀一路传到底：覆盖层读不出来时带的是给的那个前缀。</summary>
    /// <remarks>
    /// <b>前缀是契约的一部分</b>（§616 那族修的就是"两个字符串看起来一样但一个带前缀"）。
    /// <b>它同时钉住"覆盖层缺席不吞"这个语义在 dump 这条路上也成立</b>——
    /// 接线把 <c>binName</c> 传丢了的话，这里会打出 <c>dsh:</c> 而不是 <c>test:</c>。
    /// </remarks>
    [Fact]
    public void ForwardsTheDiagnosticPrefixToTheLayerLoadingFailures()
    {
        var home = NewHome();
        NewProfile(home, "custom");
        var absent = Path.Join(home, "absent.patch.yml");

        var error = Assert.Throws<InvalidOperationException>(
            () => RunDumpConfig.Run(
                "custom", defaultOnly: false, patches: [absent], fromDefaultProfile: null,
                installAnchor: NewInstallAnchor(home), runtimeVersion: RuntimeVersion,
                output: new StringWriter(), home: home, binName: TestBinName));

        Assert.StartsWith(
            $"{TestBinName}: failed to read overlay {absent}: ", error.Message, StringComparison.Ordinal);
    }

    /// <summary>造一个临时 home（规范化过的绝对路径）。</summary>
    /// <returns>home 路径。</returns>
    private string NewHome()
    {
        var home = Path.GetFullPath(
            Path.Join(Path.GetTempPath(), "dsh-cli-dump-" + Guid.NewGuid().ToString("n")));
        Directory.CreateDirectory(home);
        home = HomePath.CanonicalizeWatchPath(home);
        _homes.Add(home);
        return home;
    }

    /// <summary>在 home 里造一个具名 profile（清单 + 一个 bundle）。</summary>
    /// <param name="home">临时 home。</param>
    /// <param name="name">profile 名。</param>
    /// <returns>profile 目录的绝对路径。</returns>
    /// <remarks>
    /// <b>bundle 必须有内容，否则整份 dump 是空的。</b> 见类注释那段"夹具必须造真实的 bundle 包"。
    /// </remarks>
    private static string NewProfile(string home, string name)
    {
        var dir = ProfileLayout.ResolveProfileDir(name, home);
        ProfileLayout.InitProfile(dir, [BundleName]);
        return dir;
    }

    /// <summary>造一个"安装锚点"目录，并在它下面装一个带真实补丁的 bundle 包。</summary>
    /// <param name="home">临时 home。</param>
    /// <returns><c>package.json</c> 的绝对路径（安装锚点）。</returns>
    /// <remarks>
    /// <para>
    /// <b>形状照上游真实包</b>：<c>&lt;install&gt;/node_modules/&lt;pkg&gt;/package.json</c>
    /// 里写 <c>dsh.bundle.patch</c> 指向同目录的补丁文件。
    /// 这不是"为了测试方便硬造的结构"——它是 <c>BundleResolver</c> 唯一认的那种形状，
    /// 上游的每个 bundle 包都是这个样子。
    /// </para>
    /// <para>
    /// <b>补丁用 <c>insert</c> 往空的根配置里插一行。</b> 根配置是 <c>[]</c>，
    /// 所以<b>只能插入、不能覆盖</b>——按 id 覆盖一个不存在的行只会得到一条告警。
    /// </para>
    /// </remarks>
    private static string NewInstallAnchor(string home)
    {
        var installDir = Path.Join(home, "install");
        Directory.CreateDirectory(installDir);
        var anchor = Path.Join(installDir, ProfileLayout.ManifestFileName);
        File.WriteAllText(anchor, "{}\n");

        var packageDir = Path.Join(installDir, "node_modules", BundleName);
        Directory.CreateDirectory(packageDir);

        // 补丁文件：往根配置（空列表）里插一行。
        File.WriteAllText(
            Path.Join(packageDir, "bundle.patch.yml"),
            $"- insert:\n    - id: {BundleName}-row\n      name: '@scope/{BundleName}'\n");

        // 包清单：`dsh.bundle.patch` 指向上面的补丁文件。
        File.WriteAllText(
            Path.Join(packageDir, ProfileLayout.ManifestFileName),
            $$"""
            {
              "name": "{{BundleName}}",
              "version": "1.0.0",
              "dsh": { "bundle": { "patch": "./bundle.patch.yml" } }
            }

            """);

        return anchor;
    }

    /// <summary>造一个与 profile 无关的目录（用来放"诱饵"文件或覆盖层）。</summary>
    /// <param name="home">临时 home。</param>
    /// <returns>目录路径。</returns>
    private static string NewStrayDirectory(string home)
    {
        var dir = Path.Join(home, "stray-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
