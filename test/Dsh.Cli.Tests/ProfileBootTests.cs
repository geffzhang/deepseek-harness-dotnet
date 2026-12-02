namespace Dsh.Cli.Tests;

using System.Diagnostics;
using Dsh.Boot.AppBoot;
using Dsh.Config;
using Dsh.HomePaths;

/// <summary>
/// <see cref="ProfileBoot"/> 的行为测试（上游 <c>apps/cli/tests/profile-initialization.spec.ts</c>
/// 263 行 / **20 次执行**，外加三条上游没有的自有契约）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游那次数错了。</b> 这是一条真发生过的账：本片开工前的笔记把这一份记成"14 次执行"，
/// 实际数下来是 <c>5（模板逐个）＋ 7（单项）＋ 5（出厂名逐个）＋ 2（未知模板逐个）＋ 1（两进程竞争）＝ 20</c>。
/// 记错的原因是只数了 <c>it(</c> 的个数（10 个），把三处 <c>it.each</c> 各算成 1。
/// <b>带 <c>.each</c> 的要按它的数据源数</b>，而数据源本身还要数：<c>PROFILE_TEMPLATES</c> 是 5 个键。
/// </para>
/// <para>
/// <b>改名接缝只有这里在用。</b> 上游 <c>vi.mock('node:fs')</c> 换掉 <c>renameSync</c>，
/// 本仓换成 <see cref="ProfileBootInternals.RenameDirectory"/>；因为它是静态面，
/// 整个类进 <see cref="ProcessStateCollection"/>（禁用并行），且 <see cref="Dispose"/> 一定还原。
/// </para>
/// <para>
/// <b>断言下到 JSON 树的最里层。</b> 上游用 <c>toEqual</c> 比整个对象；本仓不写"这个清单有 4 个键"
/// 这类形状断言，而是逐层下到 <c>dsh.profile.bundles</c> 的**元素**去比——
/// "容器换了、容器里的东西没换"是这个仓栽过六次的坑。
/// </para>
/// </remarks>
[Collection(ProcessStateCollection.Name)]
public sealed class ProfileBootTests : IDisposable
{
    private const string TestBinName = "test";
    private const string RuntimeVersion = "0.1.0";

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly List<string> _homes = [];

    /// <summary>模板名，按字典自己的键序（上游 <c>Object.entries(PROFILE_TEMPLATES)</c>）。</summary>
    public static TheoryData<string> TemplateNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in ProfileLayout.Templates.Keys) data.Add(name);
        return data;
    }

    /// <summary>还原接缝并删掉本次用过的全部临时 home。</summary>
    public void Dispose()
    {
        ProfileBootInternals.Reset();

        foreach (var home in _homes)
        {
            try
            {
                Directory.Delete(home, recursive: true);
            }
            catch (IOException)
            {
                // 删不掉不参与判据。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上（Windows 上刚被别的进程关掉的句柄会让目录短暂删不掉）。
            }
        }

        _homes.Clear();
    }

    // ── 上游 profile-initialization.spec.ts 的 20 次执行 ───────────────────────────

    /// <summary>每个出厂模板都能被整份拷成一个独立 profile。</summary>
    /// <param name="source">模板名。</param>
    [Theory]
    [MemberData(nameof(TemplateNames))]
    public void CopiesTheTemplateMetadataIntoAnIndependentProfile(string source)
    {
        var home = NewHome();

        ProfileBoot.InitializeProfileFromDefault("custom", source, home);

        var dir = ProfileLayout.ResolveProfileDir("custom", home);
        AssertManifestIsFreshTemplate(ProfileManifest.Read(TestBinName, dir), "custom", ProfileLayout.Templates[source]);
        Assert.Contains(
            "[]",
            File.ReadAllText(Path.Join(dir, ProfileLayout.PatchFileName)),
            StringComparison.Ordinal);
        Assert.Contains(
            "nodeLinker: hoisted",
            File.ReadAllText(Path.Join(dir, ProfileLayout.WorkspaceFileName)),
            StringComparison.Ordinal);
    }

    /// <summary>同名的出厂 profile 里的本地状态（依赖、用户补丁）一个都不读。</summary>
    [Fact]
    public void DoesNotCopyTheLocalSourceProfileDependenciesOrUserPatch()
    {
        var home = NewHome();

        var sourceDir = ProfileLayout.ResolveProfileDir("web", home);
        ProfileLayout.InitProfile(sourceDir, ["local-bundle"]);
        var sourceManifest = new Dictionary<string, object?>(
            ProfileManifest.Read(TestBinName, sourceDir), StringComparer.Ordinal)
        {
            ["dependencies"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["local-bundle"] = "1.0.0",
            },
        };
        ProfileManifest.Write(sourceDir, sourceManifest);
        File.WriteAllText(
            Path.Join(sourceDir, ProfileLayout.PatchFileName), "- id: local-only\n  disabled: true\n");

        ProfileBoot.InitializeProfileFromDefault("rescue", "web", home);

        var targetDir = ProfileLayout.ResolveProfileDir("rescue", home);
        var target = ProfileManifest.Read(TestBinName, targetDir);
        Assert.Empty(JsonObject(target["dependencies"], "dependencies"));
        Assert.Equal(ProfileLayout.Templates["web"], ProfileManifest.Bundles(target));
        Assert.DoesNotContain(
            "local-only",
            File.ReadAllText(Path.Join(targetDir, ProfileLayout.PatchFileName)),
            StringComparison.Ordinal);
    }

    /// <summary>已有目标（带依赖、用户补丁、<c>node_modules</c>）被整份替换掉，暂存不留痕。</summary>
    [Fact]
    public void ReplacesAnExistingTargetWithAFreshTemplateCopy()
    {
        var home = NewHome();

        var dir = ProfileLayout.ResolveProfileDir("rescue", home);
        ProfileLayout.InitProfile(dir, ["existing-bundle"]);
        var manifest = new Dictionary<string, object?>(
            ProfileManifest.Read(TestBinName, dir), StringComparer.Ordinal)
        {
            ["dependencies"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["existing-bundle"] = "1.0.0",
            },
        };
        ProfileManifest.Write(dir, manifest);
        File.WriteAllText(Path.Join(dir, ProfileLayout.PatchFileName), "- id: existing\n  disabled: true\n");
        Directory.CreateDirectory(Path.Join(dir, "node_modules", "existing-bundle"));

        ProfileBoot.InitializeProfileFromDefault("rescue", "web", home);

        AssertManifestIsFreshTemplate(ProfileManifest.Read(TestBinName, dir), "rescue", ProfileLayout.Templates["web"]);
        Assert.DoesNotContain(
            "existing",
            File.ReadAllText(Path.Join(dir, ProfileLayout.PatchFileName)),
            StringComparison.Ordinal);
        // 依赖目录是随旧目标一起消失的：新 profile 还没装任何包。
        Assert.False(Directory.Exists(Path.Join(dir, "node_modules")));
        // 暂存目录不许留下：profiles 目录里只剩这一个 profile。
        Assert.Equal(["rescue"], DirectoryNames(Path.GetDirectoryName(dir)!));
    }

    /// <summary>一个只剩残留文件的目标目录也算"要替换的目标"。</summary>
    [Fact]
    public void ReplacesAResidualTargetDirectory()
    {
        var home = NewHome();

        var dir = ProfileLayout.ResolveProfileDir("rescue", home);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Join(dir, "residual"), string.Empty);

        ProfileBoot.InitializeProfileFromDefault("rescue", "web", home);

        Assert.False(File.Exists(Path.Join(dir, "residual")));
        Assert.Equal(ProfileLayout.Templates["web"], ProfileManifest.Bundles(ProfileManifest.Read(TestBinName, dir)));
    }

    /// <summary>新副本搬不进去、但旧目标能搬回来时：报原错误，旧目标原样回来。</summary>
    [Fact]
    public void RestoresThePreviousTargetWhenTheFreshCopyCannotBeMovedIntoPlace()
    {
        var home = NewHome();

        var dir = ProfileLayout.ResolveProfileDir("rescue", home);
        ProfileLayout.InitProfile(dir, ["existing-bundle"]);
        var manifestPath = Path.Join(dir, ProfileLayout.ManifestFileName);
        var before = File.ReadAllText(manifestPath);

        ProfileBootInternals.RenameDirectory = (from, to) =>
        {
            if (IsSamePath(to, dir) && from.EndsWith(Path.Join("new", "rescue"), PathComparison))
            {
                throw new IOException("rename failed");
            }

            return false;
        };

        var error = Assert.Throws<IOException>(
            () => ProfileBoot.InitializeProfileFromDefault("rescue", "web", home));

        Assert.Contains("rename failed", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(manifestPath));
        Assert.Equal(["rescue"], DirectoryNames(Path.GetDirectoryName(dir)!));
    }

    /// <summary>连"搬回去"也失败时：旧目标留在暂存里，错误是 <see cref="AggregateException"/> 且点名那个路径。</summary>
    [Fact]
    public void KeepsThePreviousTargetInStagingWhenRestoringItAlsoFails()
    {
        var home = NewHome();

        var dir = ProfileLayout.ResolveProfileDir("rescue", home);
        ProfileLayout.InitProfile(dir, ["existing-bundle"]);
        var before = File.ReadAllText(Path.Join(dir, ProfileLayout.ManifestFileName));

        ProfileBootInternals.RenameDirectory = (_, to) =>
            IsSamePath(to, dir) ? throw new IOException("rename failed") : false;

        var error = Assert.Throws<AggregateException>(
            () => ProfileBoot.InitializeProfileFromDefault("rescue", "web", home));

        // 两次失败都要在：一次是"新副本搬不进去"，一次是"旧目标搬不回去"。
        Assert.Equal(2, error.InnerExceptions.Count);

        var parent = Path.GetDirectoryName(dir)!;
        var staging = Assert.Single(DirectoryNames(parent));
        Assert.Matches(@"^\.rescue\.staging-", staging);

        var previous = Path.Join(parent, staging, "previous");
        Assert.Contains(previous, error.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Path.Join(previous, ProfileLayout.ManifestFileName)));
    }

    /// <summary>两次改名之间目标被别人重建：报"被并发重建"并**保住对方那一份**。</summary>
    [Fact]
    public void ReportsATargetRecreatedBetweenTheTwoRenamesAndKeepsThatCopy()
    {
        var home = NewHome();

        var dir = ProfileLayout.ResolveProfileDir("rescue", home);
        ProfileLayout.InitProfile(dir, ["existing-bundle"]);

        ProfileBootInternals.RenameDirectory = (_, to) =>
        {
            if (!IsSamePath(to, dir)) return false;

            // 只在第一次撞到目标时搞事：撤掉 hook，让后面那次真改名照跑。
            ProfileBootInternals.RenameDirectory = null;
            ProfileLayout.InitProfile(dir, ["concurrent-bundle"]);
            return false;
        };

        var error = Assert.Throws<InvalidOperationException>(
            () => ProfileBoot.InitializeProfileFromDefault("rescue", "web", home));

        Assert.Contains("was recreated concurrently", error.Message, StringComparison.Ordinal);
        // 别人的替换赢了：目标里是**他**的 bundle，不是模板的。
        Assert.Equal(
            ["concurrent-bundle"],
            ProfileManifest.Bundles(ProfileManifest.Read(TestBinName, dir)));
        // 旧目标被作废，暂存也不留。
        Assert.Equal(["rescue"], DirectoryNames(Path.GetDirectoryName(dir)!));
    }

    /// <summary>出厂 profile 名的大小写变体一律拒绝，且磁盘上一个字节都没动。</summary>
    [Fact]
    public void RejectsACaseVariantOfAShippedProfileWithoutChangingIt()
    {
        var home = NewHome();

        var dir = ProfileLayout.ResolveProfileDir("web", home);
        ProfileLayout.InitProfile(dir, ["existing-bundle"]);
        var manifestPath = Path.Join(dir, ProfileLayout.ManifestFileName);
        var before = File.ReadAllText(manifestPath);

        var error = Assert.Throws<InvalidOperationException>(
            () => ProfileBoot.InitializeProfileFromDefault("Web", "headless", home));

        Assert.Contains(
            "profile \"Web\" names shipped profile \"web\"", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(manifestPath));
    }

    /// <summary>出厂 profile 的名字不能当自定义目标，而且**在被拒绝的那一侧也不许建目录**。</summary>
    /// <param name="name">出厂 profile 名。</param>
    [Theory]
    [MemberData(nameof(TemplateNames))]
    public void RejectsAShippedTargetNameWithoutCreatingIt(string name)
    {
        var home = NewHome();

        var error = Assert.Throws<InvalidOperationException>(
            () => ProfileBoot.InitializeProfileFromDefault(name, "web", home));

        Assert.Contains(
            $"names shipped profile {JsJsonText.Quote(name)}", error.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(ProfileLayout.ResolveProfileDir(name, home)));
    }

    /// <summary>不认识的模板名（含原型链上的 <c>toString</c>）一律拒绝，且不建目标。</summary>
    /// <param name="source">模板名。</param>
    [Theory]
    [InlineData("unknown")]
    [InlineData("toString")]
    public void RejectsAnUnknownTemplateWithoutCreatingTheTarget(string source)
    {
        var home = NewHome();

        var error = Assert.Throws<InvalidOperationException>(
            () => ProfileBoot.InitializeProfileFromDefault("rescue", source, home));

        Assert.Contains(
            $"unknown default profile {JsJsonText.Quote(source)}", error.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(ProfileLayout.ResolveProfileDir("rescue", home)));
    }

    /// <summary>
    /// "不认识这个模板"这句话里列出的候选是**排过序的字面量**。
    /// </summary>
    /// <remarks>
    /// <b>这条判据是上游没有的。</b> 上游把 <c>expected</c> 从同一个常量算出来再比，
    /// 于是"排序还在不在"没有任何东西钉住——把 <c>.sort()</c> 删掉，上游全绿。
    /// 本仓把整句写死：模板表一变，这条会红，提示作者回来确认这句话。
    /// 它值得钉住，因为**这是用户唯一能看到"你到底支持哪些名字"的地方**。
    /// </remarks>
    [Fact]
    public void ListsTheSupportedTemplatesInSortedOrderInTheUnknownTemplateMessage()
    {
        var home = NewHome();

        var error = Assert.Throws<InvalidOperationException>(
            () => ProfileBoot.InitializeProfileFromDefault("rescue", "unknown", home));

        Assert.Contains(
            "expected one of \"acp\", \"headless\", \"sdk\", \"sdk-minimal\", \"web\"",
            error.Message,
            StringComparison.Ordinal);
    }

    /// <summary>两个同步过的真进程同时替换同一个目标，最后盘上只剩一份完整拷贝。</summary>
    [Fact]
    public async Task LeavesOneCompleteTemplateCopyAfterTwoSynchronizedProcessesReplaceTheTarget()
    {
        var home = NewHome();
        var gate = Path.Join(home, "start");
        var ready = new[] { Path.Join(home, "ready-1"), Path.Join(home, "ready-2") };

        using var first = RacerProcess.Start(home, "rescue", "web", ready[0], gate);
        using var second = RacerProcess.Start(home, "rescue", "web", ready[1], gate);
        try
        {
            // 两个子进程都起来了再放行，否则这条"并发"退化成"跑两遍"。
            await WaitForFileAsync(ready[0]);
            await WaitForFileAsync(ready[1]);
            File.WriteAllText(gate, string.Empty);

            var results = await Task.WhenAll(first.WaitAsync(), second.WaitAsync());

            // 两边都成功也是允许的（先到的那次建目标、后到的那次替换它）；失败的那一边
            // 必须说清自己是输给了并发，而不是坏在别处。
            Assert.Contains(results, static result => result.ExitCode == 0);
            foreach (var result in results.Where(static result => result.ExitCode != 0))
            {
                Assert.Contains("was recreated concurrently", result.Stderr, StringComparison.Ordinal);
            }

            var dir = ProfileLayout.ResolveProfileDir("rescue", home);
            Assert.Equal(
                ProfileLayout.Templates["web"],
                ProfileManifest.Bundles(ProfileManifest.Read(TestBinName, dir)));
            Assert.Equal(["rescue"], DirectoryNames(Path.GetDirectoryName(dir)!));
        }
        finally
        {
            first.Kill();
            second.Kill();
        }
    }

    // ── 上游没有判据、但这段代码的契约要求钉住的三条 ───────────────────────────────

    /// <summary>
    /// 根配置**每次装载都重写**。
    /// </summary>
    /// <remarks>
    /// <b>为什么这条必须有判据。</b> 上游注释里写着理由：vendored Loader 的树回写
    /// （某个插件自拆除时会把当前树持久化）可能把**组合后的行**烤进 <c>cordis.yml</c>，
    /// 下一次启动每个 bundle 的 insert 就会重复一遍。所以"文件在就跳过"是错的写法，
    /// 而且是**不会崩、只会错**的那一类：第一次启动看不出来，第二次多挂一遍插件。
    /// 上游没有任何用例碰这件事（<c>cordis.yml</c> 只在 e2e 的配置文件里出现）。
    /// </remarks>
    [Fact]
    public void RewritesTheEmptyRootConfigOnEveryLoad()
    {
        var home = NewHome();
        var anchor = NewInstallAnchor(home);

        var profile = ProfileBoot.PrepareProfile("web", anchor, RuntimeVersion, home: home, reportSink: TextWriter.Null);
        var rootPath = Path.Join(profile.Dir, ProfileBoot.ProfileRootFileName);
        Assert.Equal(ProfileBoot.ProfileRootConfig, File.ReadAllText(rootPath));

        // 模拟 Loader 把组合后的树回写进这个文件。
        File.WriteAllText(rootPath, "- id: baked\n  name: cordis:baked\n");
        ProfileBoot.PrepareProfile("web", anchor, RuntimeVersion, home: home, reportSink: TextWriter.Null);

        Assert.Equal(ProfileBoot.ProfileRootConfig, File.ReadAllText(rootPath));
    }

    /// <summary><c>userLayer: false</c> 时 profile 自己那层补丁不解析（<c>--dump-default-config</c>）。</summary>
    [Fact]
    public void SkipsTheUserLayerWhenAskedTo()
    {
        var home = NewHome();
        var anchor = NewInstallAnchor(home);
        var dir = ProfileLayout.ResolveProfileDir("web", home);
        ProfileLayout.InitProfile(dir, []);
        File.WriteAllText(
            Path.Join(dir, ProfileLayout.PatchFileName), "- id: custom\n  disabled: true\n");

        var withLayer = ProfileBoot.PrepareProfile(
            "web", anchor, RuntimeVersion, home: home, reportSink: TextWriter.Null);
        var withoutLayer = ProfileBoot.PrepareProfile(
            "web", anchor, RuntimeVersion, userLayer: false, home: home, reportSink: TextWriter.Null);

        Assert.Single(withLayer.Patches);
        Assert.Empty(withoutLayer.Patches);
    }

    /// <summary>"跳过了哪些 bundle"是**数据**，不是"加载时顺手打出去的日志"。</summary>
    [Fact]
    public void ReportsSkippedBundlesToTheGivenSink()
    {
        var home = NewHome();
        var anchor = NewInstallAnchor(home);
        var sink = new StringWriter();

        // 安装目录里一个包都没有 ⇒ 模板里的每个 bundle 都解析不到 ⇒ 全部跳过。
        var profile = ProfileBoot.PrepareProfile("web", anchor, RuntimeVersion, home: home, reportSink: sink);

        Assert.Equal(ProfileLayout.Templates["web"].Count, profile.SkippedBundles.Count);
        var lines = sink.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(profile.SkippedBundles.Count, lines.Length);
        foreach (var skipped in profile.SkippedBundles)
        {
            Assert.Contains(
                $"skipping profile bundle {JsJsonText.Quote(skipped.PackageName)}",
                sink.ToString(),
                StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// 搬旧目标时只有"源不存在"能被接受；别的失败必须照抛。
    /// </summary>
    /// <remarks>
    /// <b>这条判据是上游没有的。</b> 上游那句 <c>if (error.code !== 'ENOENT') throw error</c>
    /// 整个仓库里没有一条用例碰过它。它是这一段里**唯一的窄口子**：放宽成"什么都能容忍"，
    /// 一次权限失败就会被读成"本来就没有旧目标"，于是旧 profile 被静默丢掉、
    /// 用户看到的是"替换成功"。这属于"不会崩、只会错"的那一类。
    /// </remarks>
    [Fact]
    public void RethrowsAFailedMoveOfThePreviousTargetThatIsNotAMissingSource()
    {
        var home = NewHome();

        var dir = ProfileLayout.ResolveProfileDir("rescue", home);
        ProfileLayout.InitProfile(dir, ["existing-bundle"]);
        var manifestPath = Path.Join(dir, ProfileLayout.ManifestFileName);
        var before = File.ReadAllText(manifestPath);

        // 只拦"把目标搬进暂存"那一次：源是 dir、目标是暂存里的 previous。
        ProfileBootInternals.RenameDirectory = (from, to) =>
            IsSamePath(from, dir) && Path.GetFileName(to) == "previous"
                ? throw new UnauthorizedAccessException("access denied")
                : false;

        var error = Assert.Throws<UnauthorizedAccessException>(
            () => ProfileBoot.InitializeProfileFromDefault("rescue", "web", home));

        Assert.Contains("access denied", error.Message, StringComparison.Ordinal);
        // 旧目标原地未动，暂存也清了。
        Assert.Equal(before, File.ReadAllText(manifestPath));
        Assert.Equal(["rescue"], DirectoryNames(Path.GetDirectoryName(dir)!));
    }

    /// <summary>home 级补丁路径按<b>每次调用</b>解析，不是在加载时就定死。</summary>
    /// <remarks>
    /// <b>上游专门注释了这件事</b>（"Resolved per call, not at module load: <c>$DSH_HOME</c> may be
    /// set by the test or launcher after import"），但没有用例。本仓把它变成判据的理由是
    /// C# 里一个 <c>static readonly</c> 字段就会让这句话失效，而失效的样子是
    /// "启动器设了 DSH_HOME，补丁却从另一个 home 读"——又一次不会崩、只会错。
    /// </remarks>
    [Fact]
    public void ResolvesTheHomePatchPathPerCallRatherThanAtLoad()
    {
        var first = NewHome();
        var second = NewHome();
        var original = Environment.GetEnvironmentVariable(HomePath.DshHomeEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(HomePath.DshHomeEnvironmentVariable, first);
            var before = ProfileBoot.HomePatchPath();
            Environment.SetEnvironmentVariable(HomePath.DshHomeEnvironmentVariable, second);
            var after = ProfileBoot.HomePatchPath();

            Assert.Equal(Path.Join(first, ProfileLayout.PatchFileName), before);
            Assert.Equal(Path.Join(second, ProfileLayout.PatchFileName), after);
            // 显式给的 home 压过环境变量（上游是 `join(resolveDshHome(), ...)`，本仓多出这个参数）。
            Assert.Equal(Path.Join(first, ProfileLayout.PatchFileName), ProfileBoot.HomePatchPath(first));
        }
        finally
        {
            Environment.SetEnvironmentVariable(HomePath.DshHomeEnvironmentVariable, original);
        }
    }

    // ── 夹具 ──────────────────────────────────────────────────────────────────
    /// <summary>造一个新的临时 home（已 <c>realpath</c>：判据里要拿它拼期望值）。</summary>
    /// <returns>绝对路径。</returns>
    private string NewHome()
    {
        var home = Path.GetFullPath(
            Path.Join(Path.GetTempPath(), "dsh-cli-profile-" + Guid.NewGuid().ToString("n")));
        Directory.CreateDirectory(home);
        home = HomePath.CanonicalizeWatchPath(home);
        _homes.Add(home);
        return home;
    }

    /// <summary>造一个"安装锚点"：一个空的 <c>package.json</c>（bundle 解析全部落空，这正是想要的）。</summary>
    /// <param name="home">临时 home。</param>
    /// <returns><c>package.json</c> 的绝对路径。</returns>
    private static string NewInstallAnchor(string home)
    {
        var dir = Path.Join(home, "install");
        Directory.CreateDirectory(dir);
        var anchor = Path.Join(dir, ProfileLayout.ManifestFileName);
        File.WriteAllText(anchor, "{}\n");
        return anchor;
    }

    /// <summary>断言清单**正好**是刚 init 出来的样子（逐层下到 bundles 的元素）。</summary>
    /// <param name="manifest">读回来的清单。</param>
    /// <param name="name">profile 名（决定清单里的 <c>name</c>）。</param>
    /// <param name="bundles">期望的 bundle 列表。</param>
    private static void AssertManifestIsFreshTemplate(
        IReadOnlyDictionary<string, object?> manifest,
        string name,
        IReadOnlyList<string> bundles)
    {
        // 键序也是契约（上游是对象字面量，写出来就是 name/private/dependencies/dsh）。
        Assert.Equal(["name", "private", "dependencies", "dsh"], manifest.Keys);
        Assert.Equal($"dsh-profile-{name}", manifest["name"]);
        Assert.Equal(true, manifest["private"]);
        Assert.Empty(JsonObject(manifest["dependencies"], "dependencies"));

        var dsh = JsonObject(manifest["dsh"], "dsh");
        Assert.Equal(["profile"], dsh.Keys);
        var profile = JsonObject(dsh["profile"], "dsh.profile");
        Assert.Equal(["bundles"], profile.Keys);
        Assert.Equal(bundles, ProfileManifest.Bundles(manifest));
    }

    /// <summary>把一个 JSON 对象子节点取出来（不是对象就当场失败，而不是静默当成空）。</summary>
    /// <param name="value">节点。</param>
    /// <param name="what">诊断用的路径名。</param>
    /// <returns>那个对象。</returns>
    private static IReadOnlyDictionary<string, object?> JsonObject(object? value, string what) =>
        value as IReadOnlyDictionary<string, object?>
        ?? throw new InvalidOperationException($"{what} is not a JSON object but {value?.GetType().Name ?? "null"}");

    /// <summary>目录下的条目名（排序后返回，免得依赖文件系统的枚举顺序）。</summary>
    /// <param name="dir">目录。</param>
    /// <returns>条目名。</returns>
    private static string[] DirectoryNames(string dir) =>
        [.. Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)];

    /// <summary>两个路径是不是同一个（Windows 上大小写不敏感）。</summary>
    /// <param name="left">路径。</param>
    /// <param name="right">路径。</param>
    /// <returns>同一个。</returns>
    private static bool IsSamePath(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), PathComparison);

    /// <summary>等一个标记文件出现。</summary>
    /// <param name="path">标记文件。</param>
    /// <returns>任务。</returns>
    private static async Task WaitForFileAsync(string path)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!File.Exists(path))
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new InvalidOperationException($"child process marker did not appear: {path}");
            }

            await Task.Delay(20);
        }
    }

    /// <summary>一次子进程竞争的结果。</summary>
    /// <param name="ExitCode">退出码。</param>
    /// <param name="Stderr">标准错误全文。</param>
    private sealed record RacerResult(int ExitCode, string Stderr);

    /// <summary>按路径拉起竞争夹具（与 <c>JsonlTwoProcessServiceTests</c> 同一套定位办法）。</summary>
    private sealed class RacerProcess : IDisposable
    {
        private readonly Process _process;

        private RacerProcess(Process process) => _process = process;

        public static RacerProcess Start(string home, string name, string source, string ready, string gate)
        {
            var start = new ProcessStartInfo(ExecutablePath())
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add(home);
            start.ArgumentList.Add(name);
            start.ArgumentList.Add(source);
            start.ArgumentList.Add(ready);
            start.ArgumentList.Add(gate);

            var process = Process.Start(start) ?? throw new InvalidOperationException("racer did not start");
            return new RacerProcess(process);
        }

        public async Task<RacerResult> WaitAsync()
        {
            var stderr = _process.StandardError.ReadToEndAsync();
            await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            return new RacerResult(_process.ExitCode, await stderr);
        }

        public void Kill()
        {
            try
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // 已经退了。
            }
        }

        public void Dispose()
        {
            Kill();
            _process.Dispose();
        }

        /// <summary>
        /// 夹具可执行文件的路径：从测试自己的输出目录向上找 <c>Dsh.slnx</c>，配置从本程序集路径里取。
        /// </summary>
        /// <returns>绝对路径。</returns>
        /// <exception cref="InvalidOperationException">找不到仓库根，或夹具还没构建。</exception>
        private static string ExecutablePath()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Dsh.slnx")))
            {
                directory = directory.Parent;
            }

            if (directory is null)
            {
                throw new InvalidOperationException($"could not find Dsh.slnx above {AppContext.BaseDirectory}");
            }

            var configuration = AppContext.BaseDirectory.Contains(
                $"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal)
                ? "Release"
                : "Debug";

            var targetFramework = new DirectoryInfo(
                AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Name;
            var output = Path.Combine(
                directory.FullName, "test", "Dsh.TestSupport.ProfileInitRacer", "bin", configuration, targetFramework);

            var executable = Path.Combine(output, "Dsh.TestSupport.ProfileInitRacer.exe");
            if (File.Exists(executable)) return executable;

            var plain = Path.Combine(output, "Dsh.TestSupport.ProfileInitRacer");
            if (File.Exists(plain)) return plain;

            throw new InvalidOperationException(
                $"profile initialization racer is not built for {configuration}: expected it under {output}. "
                + "Build the solution first (dotnet build Dsh.slnx).");
        }
    }
}
