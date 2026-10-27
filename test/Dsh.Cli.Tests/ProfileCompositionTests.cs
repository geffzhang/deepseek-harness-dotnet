namespace Dsh.Cli.Tests;

using Dsh.Boot.AppBoot;
using Dsh.Config;
using Dsh.HomePaths;

/// <summary>
/// <see cref="ProfileBoot.ComposeProfile"/> 的行为测试（上游 <c>apps/cli/src/profile-boot.ts</c>
/// 的 <c>composeProfile</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游没有这一个函数的 spec。</b> <c>apps/cli/tests/</c> 下没有 <c>profile-boot.spec.ts</c>：
/// 它整条路径只在 <c>bin.ts</c> 里被真进程间接走到。所以这里的每条判据都是**按函数分支**补的，
/// 分支清单只有五个：绕过具名装载、补写根配置、安装锚点的两个来源、覆盖层按 argv 顺序、
/// 覆盖层路径的归一。**判据的数量不是目标，分支的覆盖才是**——一个分支一条，不为凑数拆句。
/// </para>
/// <para>
/// <b>进 <see cref="ProcessStateCollection"/> 是因为磁盘。</b> 这些用例在临时 home 里建 profile，
/// 与 <see cref="ProfileBootTests"/> 共用同一套目录约定；那边的改名接缝是静态面，
/// 两个类并行会让"这次改名被谁接走了"变成随机。
/// </para>
/// </remarks>
[Collection(ProcessStateCollection.Name)]
public sealed class ProfileCompositionTests : IDisposable
{
    private const string TestBinName = "test";
    private const string RuntimeVersion = "0.1.0";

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

    /// <summary>覆盖层按 **argv 顺序**拼，不是按文件名顺序。</summary>
    /// <remarks>
    /// 判据取"两个文件、传参顺序与文件名顺序相反"：按名字排的实现会给出另一组 id。
    /// </remarks>
    [Fact]
    public void ComposesOverlaysInArgvOrder()
    {
        var home = NewRoot();
        InitNamedProfile(home, "custom");
        var first = WriteOverlay(home, "a.yml", "alpha");
        var second = WriteOverlay(home, "b.yml", "beta");

        var composed = ProfileBoot.ComposeProfile(
            "custom", [second, first], NewInstallAnchor(home), RuntimeVersion,
            home: home, binName: TestBinName, reportSink: TextWriter.Null);

        var ids = new List<string?>();
        foreach (var overlay in composed.Overlays) ids.Add(overlay.Id);
        Assert.Equal(["beta", "alpha"], ids);
    }

    /// <summary>相对路径的覆盖层按**给的那个** cwd 解析，不是按进程的 cwd。</summary>
    /// <remarks>
    /// 文件只存在于 <c>cwd</c> 下面：忽略这个参数的实现会去进程 cwd 找，然后报"读不到覆盖层"。
    /// </remarks>
    [Fact]
    public void ResolvesARelativeOverlayAgainstTheGivenBaseDirectory()
    {
        var home = NewRoot();
        InitNamedProfile(home, "custom");
        WriteOverlay(home, "relative.yml", "gamma");

        var composed = ProfileBoot.ComposeProfile(
            "custom", ["relative.yml"], NewInstallAnchor(home), RuntimeVersion,
            home: home, binName: TestBinName, reportSink: TextWriter.Null, cwd: home);

        Assert.Equal("gamma", Assert.Single(composed.Overlays).Id);
    }

    /// <summary>绝对路径的覆盖层不被重新锚定。</summary>
    /// <remarks>
    /// <b>这条判的是 API 的选择。</b> 上游写 <c>resolve(file)</c>；若照字面翻成
    /// <c>Path.Join(cwd, file)</c>，一个绝对路径会被拼成 <c>E:\a\E:\b</c> 这种不存在的东西，
    /// 于是 <c>--patch E:\x.yml</c> 永远读不到，而相对路径一条都不受影响。
    /// </remarks>
    [Fact]
    public void KeepsAnAbsoluteOverlayPathUnchanged()
    {
        var home = NewRoot();
        var elsewhere = NewRoot();
        InitNamedProfile(home, "custom");
        var absolute = WriteOverlay(elsewhere, "absolute.yml", "delta");

        var composed = ProfileBoot.ComposeProfile(
            "custom", [absolute], NewInstallAnchor(home), RuntimeVersion,
            home: home, binName: TestBinName, reportSink: TextWriter.Null, cwd: home);

        Assert.Equal("delta", Assert.Single(composed.Overlays).Id);
    }

    /// <summary>给了应用自有 profile 时，它的根配置**照样**重写。</summary>
    /// <remarks>
    /// <b>这一笔是分支补的。</b> 具名那一路由 <see cref="ProfileBoot.PrepareProfile"/> 写；
    /// 应用自有那一路把 <c>PrepareProfile</c> 整个绕过去了，所以要在合成里补写。
    /// 漏掉不报错：那份文件会被 Loader 的树回写烤进组合后的行，下一次启动 bundle 的插入就重复一遍。
    /// </remarks>
    [Fact]
    public void RewritesTheRootConfigOfAnApplicationOwnedProfile()
    {
        var home = NewRoot();
        var anchor = NewInstallAnchor(home);
        var profile = StageProfile(home, "app", anchor);

        var rootConfig = Path.Join(profile.Dir, ProfileBoot.ProfileRootFileName);
        File.WriteAllText(rootConfig, "- id: baked-by-the-tree\n  name: leftover\n");

        ProfileBoot.ComposeProfile(
            "custom", [], anchor, RuntimeVersion,
            resolvedProfile: new ResolvedProfileRuntime(profile, anchor),
            home: home, binName: TestBinName, reportSink: TextWriter.Null);

        Assert.Equal(ProfileBoot.ProfileRootConfig, File.ReadAllText(rootConfig));
    }

    /// <summary>给了应用自有 profile 时，**不**去装载那个具名 profile。</summary>
    /// <remarks>
    /// 证据是"具名的那个目录根本没被建出来"：走 <c>PrepareProfile</c> 的实现会顺手 init 一个
    /// （<c>custom</c> 不是出厂模板名，于是直接抛"profile does not exist"）。
    /// </remarks>
    [Fact]
    public void BypassesNamedProfileLoadingWhenAnApplicationOwnedProfileIsSupplied()
    {
        var home = NewRoot();
        var anchor = NewInstallAnchor(home);
        var profile = StageProfile(home, "app", anchor);

        var composed = ProfileBoot.ComposeProfile(
            "custom", [], anchor, RuntimeVersion,
            resolvedProfile: new ResolvedProfileRuntime(profile, anchor),
            home: home, binName: TestBinName, reportSink: TextWriter.Null);

        Assert.Equal(profile.Dir, composed.Profile.Dir);
        Assert.False(Directory.Exists(ProfileLayout.ResolveProfileDir("custom", home)));
    }

    /// <summary>安装锚点跟着应用自有 profile 走，且**只有**那个方向生效。</summary>
    /// <remarks>
    /// <b>两个来源、一个赢家，两侧都要断。</b> 只判"用了应用的锚点"会让"两个锚点都读"的实现
    /// 照样绿（它把参数那份也算了进去）；只判"没用参数的"会让"用了应用的"漏过去。
    /// 包表里的一个包名是唯一观测量：它来自哪个安装，看 <c>Entries</c> 里有没有。
    /// </remarks>
    [Fact]
    public void TakesTheInstallAnchorFromTheApplicationOwnedProfileOnly()
    {
        var home = NewRoot();
        var parameterAnchor = StageInstallation(home, "parameter-install", "from-parameter");
        var ownedAnchor = StageInstallation(home, "owned-install", "from-owned");
        var profile = StageProfile(home, "app", ownedAnchor);

        // ① 应用那份带 from-owned、参数那份带 from-parameter：只该出现前者。
        var composed = ProfileBoot.ComposeProfile(
            "custom", [], parameterAnchor, RuntimeVersion,
            resolvedProfile: new ResolvedProfileRuntime(profile, ownedAnchor),
            home: home, binName: TestBinName, reportSink: TextWriter.Null);

        var names = new List<string>();
        foreach (var entry in composed.Resolution.Entries) names.Add(entry.Name);
        Assert.Contains("from-owned", names, StringComparer.Ordinal);
        Assert.DoesNotContain("from-parameter", names, StringComparer.Ordinal);

        // ② 反过来：应用那份是空安装、参数那份有包 ⇒ 表里一个包都没有（证明参数那份真被忽略）。
        var emptyOwned = StageInstallation(home, "owned-empty");
        var second = ProfileBoot.ComposeProfile(
            "custom", [], parameterAnchor, RuntimeVersion,
            resolvedProfile: new ResolvedProfileRuntime(StageProfile(home, "app2", emptyOwned), emptyOwned),
            home: home, binName: TestBinName, reportSink: TextWriter.Null);

        var secondNames = new List<string>();
        foreach (var entry in second.Resolution.Entries) secondNames.Add(entry.Name);
        Assert.DoesNotContain("from-parameter", secondNames, StringComparer.Ordinal);
    }

    /// <summary>具名那一路把 profile 自己的用户层读进来（<c>userLayer: true</c>）。</summary>
    /// <remarks>
    /// 上游在这个位置写死了 <c>prepareProfile(name, true, …)</c>；那个 <c>true</c> 是一个**字面量分支**，
    /// 翻成 <c>false</c> 不会有任何报错，只是用户补丁静默不生效。
    /// </remarks>
    [Fact]
    public void ReadsTheProfilesOwnUserLayer()
    {
        var home = NewRoot();
        var dir = ProfileLayout.ResolveProfileDir("custom", home);
        ProfileLayout.InitProfile(dir, []);
        File.WriteAllText(Path.Join(dir, ProfileLayout.PatchFileName), "- id: user-layer\n  disabled: true\n");

        var composed = ProfileBoot.ComposeProfile(
            "custom", [], NewInstallAnchor(home), RuntimeVersion,
            home: home, binName: TestBinName, reportSink: TextWriter.Null);

        Assert.Equal("user-layer", Assert.Single(composed.Profile.Patches).Id);
    }

    /// <summary>读不出来的覆盖层**不吞**：它是调用方点了名的配置错。</summary>
    /// <remarks>
    /// 上游这一层的态度与"可选的补丁层"相反（那边缺席等于没有这一层）。判据读的是**文案的前缀**
    /// 与**异常的落地位置**：谁能把 <c>IOException</c> 包起来、谁不能，是这一层的契约。
    /// </remarks>
    [Fact]
    public void PropagatesAMissingOverlayAsAFailure()
    {
        var home = NewRoot();
        InitNamedProfile(home, "custom");
        var missing = Path.Join(home, "no-such-overlay.yml");

        var error = Assert.Throws<InvalidOperationException>(() => ProfileBoot.ComposeProfile(
            "custom", [missing], NewInstallAnchor(home), RuntimeVersion,
            home: home, binName: TestBinName, reportSink: TextWriter.Null));

        Assert.Contains($"{TestBinName}: failed to read overlay {missing}", error.Message, StringComparison.Ordinal);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────────

    private string NewRoot()
    {
        var root = Path.GetFullPath(
            Path.Join(Path.GetTempPath(), "dsh-cli-compose-" + Guid.NewGuid().ToString("n")));
        Directory.CreateDirectory(root);
        var canonical = HomePath.CanonicalizeWatchPath(root);
        _roots.Add(canonical);
        return canonical;
    }

    /// <summary>造一个空的具名 profile（没有 bundle、没有用户层）。</summary>
    /// <remarks>
    /// <b>必须先造。</b> <c>custom</c> 不是出厂模板名，<see cref="ProfileLoader.LoadProfile"/> 在
    /// 目录缺失时直接抛"profile does not exist"——那是它的正确行为（上游同样不替用户凭空造一个
    /// 非模板 profile），所以这里显式造，而不是把那条拒绝改掉。
    /// </remarks>
    private static void InitNamedProfile(string home, string name) =>
        ProfileLayout.InitProfile(ProfileLayout.ResolveProfileDir(name, home), []);

    /// <summary>造一个空的安装锚点（bundle 解析全部落空，这正是想要的）。</summary>
    private static string NewInstallAnchor(string root)
    {
        var dir = Path.Join(root, "install");
        Directory.CreateDirectory(dir);
        var anchor = Path.Join(dir, ProfileLayout.ManifestFileName);
        File.WriteAllText(anchor, "{}\n");
        return anchor;
    }

    /// <summary>造一个装好了若干包的安装锚点。</summary>
    /// <param name="root">临时根。</param>
    /// <param name="label">安装目录名（同一根下可以造两份）。</param>
    /// <param name="packages">装进 <c>node_modules</c> 的包名。</param>
    /// <returns><c>package.json</c> 的绝对路径。</returns>
    private static string StageInstallation(string root, string label, params string[] packages)
    {
        var appDir = Path.Join(root, label);
        var modules = Path.Join(appDir, "node_modules");
        Directory.CreateDirectory(modules);

        var dependencies = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var package in packages)
        {
            dependencies[package] = "0.0.0";
            var dir = Path.Join(modules, package);
            Directory.CreateDirectory(dir);
            File.WriteAllText(
                Path.Join(dir, ProfileLayout.ManifestFileName),
                JsonConfig.Dump(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["name"] = package,
                    ["version"] = "0.0.0",
                    ["main"] = "./index.js",
                }));
            File.WriteAllText(Path.Join(dir, "index.js"), $"export const packageName = \"{package}\"\n");
        }

        var anchor = Path.Join(appDir, ProfileLayout.ManifestFileName);
        File.WriteAllText(
            anchor,
            JsonConfig.Dump(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = "dsh-app",
                ["version"] = "0.0.0",
                ["main"] = "./index.js",
                ["dependencies"] = dependencies,
            }));
        File.WriteAllText(Path.Join(appDir, "index.js"), "export const packageName = \"dsh-app\"\n");
        return anchor;
    }

    /// <summary>造一个装好的 profile（一个包都没有，用户层也空）。</summary>
    /// <remarks>
    /// 先 <see cref="ProfileLayout.InitProfile"/> 再装载：<c>app</c> 不是出厂模板名，
    /// 直接 <see cref="ProfileLoader.LoadProfile"/> 会抛"profile does not exist"。
    /// </remarks>
    private static Profile StageProfile(string root, string name, string installAnchor)
    {
        ProfileLayout.InitProfile(ProfileLayout.ResolveProfileDir(name, root), []);
        return ProfileLoader.LoadProfile(TestBinName, name, installAnchor, RuntimeVersion, root);
    }

    /// <summary>写一份覆盖层，内容是一条"禁用某行"的补丁。</summary>
    private static string WriteOverlay(string dir, string fileName, string id)
    {
        var path = Path.Join(dir, fileName);
        File.WriteAllText(path, $"- id: {id}\n  disabled: true\n");
        return path;
    }
}
