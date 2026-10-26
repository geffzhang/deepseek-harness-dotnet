namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Config;

/// <summary>
/// <see cref="ProfileResolution"/>：把安装锚点、profile 的 bundle 层、profile 自己的
/// <c>node_modules</c> 与链接根算成一张不可变的包表。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>profile.spec.ts</c> 的 <c>describe('createRuntimeResolution')</c> 有 10 条 <c>it</c>，
/// 其中 **5 条属 <c>profile.ts</c>**（本文件逐条对上），另 5 条要真的 import 一个模块
/// （<c>import-only exports</c> / 条件子路径 / <c>legacy index</c> / 无扩展名 <c>main</c> /
/// 原生 ESM 报错），属 <c>profile-resolution/resolver.ts</c>——本仓的拦截走 <c>Dsh.Loader</c>，
/// 那块不移植。**开工前先按文件数清楚这十来个 <c>it</c> 属哪儿，别再把一整块当成一个依赖。**
/// </para>
/// <para>
/// 另外补三条上游那 5 条没有覆盖的判据：被跳过的 bundle 走**哪一份清单**读
/// （<see cref="SkipsBundlesTheLoaderCouldNotLoad"/>）、<c>localPackageNames</c> 的形状
/// （<see cref="ReadsInstalledProfileDependenciesFromTheProfilesOwnNodeModules"/>）、
/// 以及链接根的两处排除（<see cref="ExcludesLinksThatPointIntoTheProfilesTreeOrTheProfileItself"/>）。
/// </para>
/// </remarks>
public sealed class ProfileResolutionTests : TempRoots
{
    /// <summary>判兼容性用的"正在跑的版本"。</summary>
    private const string RuntimeVersion = "0.1.7";

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>造一份"装好的应用"：一个 app 目录 ＋ 它 node_modules 下的若干包。</summary>
    /// <param name="root">临时根。</param>
    /// <param name="bundles">每个包：名字、补丁文件内容（<see langword="null"/> 表示不是 bundle）、依赖名。</param>
    /// <param name="appName">app 自己的包名。</param>
    /// <param name="extraAppDependencies">额外声明在 app 上、但**不装**的依赖名。</param>
    /// <returns>app 的 <c>package.json</c> 绝对路径（即"安装锚点"）。</returns>
    private static string StageInstallation(
        string root,
        IReadOnlyList<(string Bundle, string? Patch, string[] Deps)> bundles,
        string appName = "dsh-app",
        string[]? extraAppDependencies = null)
    {
        var appDir = Path.Join(root, "app");
        Directory.CreateDirectory(Path.Join(appDir, "node_modules"));

        var dependencies = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (bundle, patch, deps) in bundles)
        {
            dependencies[bundle] = "0.0.0";
            WritePackage(
                Path.Join(appDir, "node_modules", bundle),
                bundle,
                deps,
                patch is null ? null : new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["bundle"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["patch"] = "./cordis.patch.yml",
                    },
                },
                patch);
        }

        if (extraAppDependencies is not null)
        {
            foreach (var extra in extraAppDependencies) dependencies[extra] = "0.0.0";
        }

        File.WriteAllText(
            Path.Join(appDir, "package.json"),
            JsonConfig.Dump(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = appName,
                ["version"] = "0.0.0",
                ["main"] = "./index.js",
                ["dependencies"] = dependencies,
            }));
        File.WriteAllText(Path.Join(appDir, "index.js"), $"export const packageName = \"{appName}\"\n");

        return Path.Join(appDir, "package.json");
    }

    /// <summary>写一个包目录（清单 ＋ 可选的补丁文件）。</summary>
    private static void WritePackage(
        string dir,
        string name,
        string[] dependencies,
        IReadOnlyDictionary<string, object?>? dsh,
        string? patch)
    {
        Directory.CreateDirectory(dir);
        var depMap = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var dependency in dependencies) depMap[dependency] = "0.0.0";

        var manifest = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["name"] = name,
            ["version"] = "0.0.0",
            ["main"] = "./index.js",
            ["dependencies"] = depMap,
        };
        if (dsh is not null) manifest["dsh"] = dsh;

        File.WriteAllText(Path.Join(dir, "package.json"), JsonConfig.Dump(manifest));
        File.WriteAllText(Path.Join(dir, "index.js"), $"export const packageName = \"{name}\"\n");
        if (patch is not null) File.WriteAllText(Path.Join(dir, "cordis.patch.yml"), patch);
    }

    /// <summary>把一个外部 bundle 当成"已装载的 profile 层"。</summary>
    private static Profile StageProfile(string home, string name, string bundleAnchor)
    {
        var dir = ProfileLayout.ResolveProfileDir(name, home);
        Directory.CreateDirectory(dir);
        var bundleDir = Path.GetDirectoryName(bundleAnchor)!;
        var packageName = (string)ProfileManifest.Read("t", bundleDir)["name"]!;

        return new Profile(
            name,
            dir,
            [new ProfileLayer(packageName, bundleDir, [Path.Join(bundleDir, ProfileLayout.PatchFileName)], [])],
            Path.Join(dir, ProfileLayout.PatchFileName),
            [],
            []);
    }

    // ── 断言帮手 ────────────────────────────────────────────────────────────

    /// <summary>同一张表的逐项相等（上游 <c>toEqual</c>）。</summary>
    private static void AssertSameTable(RuntimeResolution expected, RuntimeResolution actual)
    {
        Assert.Equal(expected.ProfilesDir, actual.ProfilesDir);
        Assert.Equal(expected.ProfileDir, actual.ProfileDir);
        Assert.True(
            expected.LocalPackageNames.SequenceEqual(actual.LocalPackageNames, StringComparer.Ordinal),
            $"localPackageNames: [{string.Join(", ", expected.LocalPackageNames)}] vs "
            + $"[{string.Join(", ", actual.LocalPackageNames)}]");
        Assert.True(
            expected.Entries.SequenceEqual(actual.Entries),
            "entries: " + string.Join(" | ", actual.Entries));
        Assert.True(
            expected.LinkedRoots.SequenceEqual(actual.LinkedRoots),
            "linkedRoots: " + string.Join(" | ", actual.LinkedRoots));
    }

    /// <summary>取唯一一行（同名出现两次就当场红：那本身就是缺陷）。</summary>
    private static RuntimeResolutionEntry EntryOf(RuntimeResolution resolution, string name)
    {
        var matches = resolution.Entries.Where(entry => entry.Name == name).ToList();
        Assert.True(matches.Count == 1, $"expected exactly one entry named {name}, got {matches.Count}");
        return matches[0];
    }

    private static string[] NamesOf(RuntimeResolution resolution) =>
        [.. resolution.Entries.Select(entry => entry.Name)];

    // ── 判据 ────────────────────────────────────────────────────────────────

    /// <summary>安装范围从锚点 BFS 一遍，声明了没装的跳过，且**一个字节都不写盘**。</summary>
    /// <remarks>
    /// 上游第 1 条。三件事合起来才说明"算出来的"而不是"落盘了再读的"：
    /// ① 条目顺序就是 BFS 顺序（app → bundle-a → plain-lib → dep-of-a）；
    /// ② 同一个输入算两次逐项相等；
    /// ③ 算完 <c>&lt;home&gt;/profiles/node_modules</c> 不存在。
    /// </remarks>
    [Fact]
    public void CollectsTheAppAndBundleDependenciesWithoutWritingProfilePackages()
    {
        var anchor = StageInstallation(
            NewRoot(),
            [("bundle-a", "[]\n", ["dep-of-a", "ghost-dep"]), ("plain-lib", null, [])],
            extraAppDependencies: ["never-installed"]);
        var home = NewRoot();

        // dep-of-a 也装在安装自己的 node_modules 里（挂在 app 的**第一层**候选上）。
        var modules = Path.Join(Path.GetDirectoryName(anchor)!, "node_modules");
        WritePackage(Path.Join(modules, "dep-of-a"), "dep-of-a", [], null, null);

        var resolution = ProfileResolution.CreateRuntimeResolution(anchor, RuntimeVersion, profile: null, home);

        Assert.Equal(["dsh-app", "bundle-a", "plain-lib", "dep-of-a"], NamesOf(resolution));
        Assert.Equal(
            Path.GetFullPath(Path.Join(modules, "dep-of-a")),
            EntryOf(resolution, "dep-of-a").PackageDir);
        Assert.All(resolution.Entries, entry => Assert.Equal(ResolutionScope.Installation, entry.Scope));
        Assert.Equal("0.0.0", EntryOf(resolution, "dep-of-a").Version);

        // 声明了却没装：`never-installed` 与 `ghost-dep` 都不进表，但整次启动没失败。
        Assert.DoesNotContain("never-installed", NamesOf(resolution));
        Assert.DoesNotContain("ghost-dep", NamesOf(resolution));

        Assert.False(Directory.Exists(Path.Join(home, ProfileLayout.ProfilesDirectoryName, "node_modules")));

        AssertSameTable(
            resolution,
            ProfileResolution.CreateRuntimeResolution(anchor, RuntimeVersion, profile: null, home));

        // 没有 profile 时重算只重算安装范围，结果一样。
        AssertSameTable(resolution, resolution.ComputeLatestResolution());
    }

    /// <summary>选中的 bundle 带的闭包是 profile 范围的，且**不能顶掉**安装自带的同名包。</summary>
    /// <remarks>
    /// 上游第 2 条。两个 profile 各自选了一个 bundle，那两个 bundle 的 <c>node_modules</c> 里
    /// 各有一份同名的 <c>@scope/bundle-only</c> 与 <c>shared</c>：
    /// <c>shared</c> 必须一律来自安装（否则一次 <c>pnpm add</c> 就能让插件与宿主拿两个不同的 cordis），
    /// <c>@scope/bundle-only</c> 必须是**自己那一份**（不是另一个 profile 的）。
    /// </remarks>
    [Fact]
    public void KeepsSelectedBundleClosuresProfileLocalWithoutOverridingInstallation()
    {
        var installationAnchor = StageInstallation(NewRoot(), [("shared", null, [])]);
        var bundleA = StageInstallation(
            NewRoot(), [("shared", null, []), ("@scope/bundle-only", null, [])], "selected-bundle-a");
        var bundleB = StageInstallation(
            NewRoot(), [("shared", null, []), ("@scope/bundle-only", null, [])], "selected-bundle-b");
        var home = NewRoot();
        var profileA = StageProfile(home, "a", bundleA);
        var profileB = StageProfile(home, "b", bundleB);

        var resolutionA = ProfileResolution.CreateRuntimeResolution(
            installationAnchor, RuntimeVersion, profileA, home);
        AssertSameTable(
            resolutionA,
            ProfileResolution.CreateRuntimeResolution(installationAnchor, RuntimeVersion, profileA, home));
        var resolutionB = ProfileResolution.CreateRuntimeResolution(
            installationAnchor, RuntimeVersion, profileB, home);

        var sharedDir = Path.GetFullPath(Path.Join(Path.GetDirectoryName(installationAnchor)!, "node_modules", "shared"));
        foreach (var resolution in new[] { resolutionA, resolutionB })
        {
            var shared = EntryOf(resolution, "shared");
            Assert.Equal(sharedDir, shared.PackageDir);
            Assert.Equal(ResolutionScope.Installation, shared.Scope);
            Assert.Equal(Path.GetFullPath(installationAnchor), shared.Declarer);
        }

        Assert.False(Directory.Exists(Path.Join(home, ProfileLayout.ProfilesDirectoryName, "node_modules")));
        Assert.False(Directory.Exists(Path.Join(profileA.Dir, "node_modules", "shared")));
        Assert.False(Directory.Exists(Path.Join(profileB.Dir, "node_modules", "shared")));

        // **安装范围在前、profile 范围在后**——这张表的顺序就是优先级顺序
        // （拦截层是"先命中先用"）。`selected-bundle-a` 自己不在表里。
        Assert.Equal(["dsh-app", "shared", "@scope/bundle-only"], NamesOf(resolutionA));

        var onlyA = Path.GetFullPath(Path.Join(Path.GetDirectoryName(bundleA)!, "node_modules", "@scope", "bundle-only"));
        var onlyB = Path.GetFullPath(Path.Join(Path.GetDirectoryName(bundleB)!, "node_modules", "@scope", "bundle-only"));
        Assert.True(onlyA != onlyB, "fixture: the two bundles must carry different copies");

        Assert.Equal(onlyA, EntryOf(resolutionA, "@scope/bundle-only").PackageDir);
        Assert.Equal(ResolutionScope.Profile, EntryOf(resolutionA, "@scope/bundle-only").Scope);
        Assert.Equal(onlyB, EntryOf(resolutionB, "@scope/bundle-only").PackageDir);
        Assert.Equal(ResolutionScope.Profile, EntryOf(resolutionB, "@scope/bundle-only").Scope);

        // 一个 bundle 都没选中时，profile 范围整个是空的。
        var withoutBundles = ProfileResolution.CreateRuntimeResolution(
            installationAnchor,
            RuntimeVersion,
            new Profile(
                profileA.Name, profileA.Dir, [], profileA.PatchPath, [], []),
            home);
        Assert.DoesNotContain("@scope/bundle-only", NamesOf(withoutBundles));

        // 上一份**没有变**（表是不可变的，重算换一代而不是就地改）。
        Assert.Equal(onlyB, EntryOf(resolutionB, "@scope/bundle-only").PackageDir);
    }

    /// <summary>同名包被先到的那个占住之后，后一个显式 bundle 根**仍然要被遍历**。</summary>
    /// <remarks>
    /// 上游第 4 条。<c>bundle-a</c> 自己的 <c>node_modules</c> 里也有一份 <c>bundle-b</c>
    /// （依赖更浅，先解析到），于是 <c>links</c> 里的 <c>bundle-b</c> 指向嵌套那份；
    /// 但如果因为"already visited"就不再走它，**显式的** <c>root/bundle-b</c> 那棵树
    /// 就整个进不了表，<c>explicit-only</c> 会消失。
    /// 顺带钉住"选中 bundle 自己会被从 profile 范围里删掉"：嵌套那份 <c>bundle-b</c>
    /// 也不该留下。
    /// </remarks>
    [Fact]
    public void TraversesEveryExplicitBundleRootEvenWhenANestedPackageHasTheSameName()
    {
        var installationAnchor = StageInstallation(NewRoot(), []);
        var home = NewRoot();
        var root = NewRoot();
        var bundleADir = Path.Join(root, "bundle-a");
        var nestedBundleB = Path.Join(bundleADir, "node_modules", "bundle-b");
        var nestedOnly = Path.Join(nestedBundleB, "node_modules", "nested-only");
        var bundleBDir = Path.Join(root, "bundle-b");
        var explicitOnly = Path.Join(bundleBDir, "node_modules", "explicit-only");

        WritePackage(bundleADir, "bundle-a", ["bundle-b"], null, null);
        WritePackage(nestedBundleB, "bundle-b", ["nested-only"], null, null);
        WritePackage(nestedOnly, "nested-only", [], null, null);
        WritePackage(bundleBDir, "bundle-b", ["explicit-only"], null, null);
        WritePackage(explicitOnly, "explicit-only", [], null, null);

        var dir = ProfileLayout.ResolveProfileDir("explicit-roots", home);
        var profile = new Profile(
            "explicit-roots",
            dir,
            [
                new ProfileLayer("bundle-a", bundleADir, [Path.Join(bundleADir, ProfileLayout.PatchFileName)], []),
                new ProfileLayer("bundle-b", bundleBDir, [Path.Join(bundleBDir, ProfileLayout.PatchFileName)], []),
            ],
            Path.Join(dir, ProfileLayout.PatchFileName),
            [],
            []);

        var resolution = ProfileResolution.CreateRuntimeResolution(
            installationAnchor, RuntimeVersion, profile, home);

        Assert.Equal(Path.GetFullPath(nestedOnly), EntryOf(resolution, "nested-only").PackageDir);
        Assert.Equal(Path.GetFullPath(explicitOnly), EntryOf(resolution, "explicit-only").PackageDir);

        // 两个选中 bundle 自己都不是"profile 供给的依赖"。
        Assert.DoesNotContain("bundle-a", NamesOf(resolution));
        Assert.DoesNotContain("bundle-b", NamesOf(resolution));
    }

    /// <summary>走到一条链接的 bundle 时，依赖要按**真实目录**去解析。</summary>
    /// <remarks>
    /// <para>
    /// 上游第 3 条。它存在的理由：pnpm 把包装进 store，profile 的 <c>node_modules</c> 里只留链接；
    /// 如果拿链接路径去 <c>packageDirFromAnchor</c>，祖先链是
    /// <c>&lt;profile&gt;/node_modules/selected-bundle</c> 往上，永远走不到
    /// <c>&lt;store&gt;/node_modules/bundle-only</c>。
    /// </para>
    /// <para>
    /// <b>本机建不了符号链接</b>（<c>Directory.CreateSymbolicLink</c> 是静默空操作），
    /// 所以用 junction——上游在 Windows 上用的也正是 junction（<c>symlinkSync(..., 'junction')</c>）。
    /// 建不出来就 <see cref="Assert.Skip(string)"/>，不静默通过。
    /// </para>
    /// <para>
    /// ⚠️ 上游这一条是 <c>it.each([false, true])</c>，两遍分别把 <c>process.pkg</c> 设成
    /// <c>{}</c> 与 <c>undefined</c>，走 <c>realModuleDirectory</c> 的两个载体分支。
    /// 本仓没有第二个载体（<c>C190</c>），所以只跑一遍。
    /// </para>
    /// </remarks>
    [Fact]
    public void DiscoversDependenciesBesideASymlinkedBundleRealPath()
    {
        var installationAnchor = StageInstallation(NewRoot(), []);
        var home = NewRoot();
        var dir = ProfileLayout.ResolveProfileDir("symlinked", home);
        var profileModules = Path.Join(dir, "node_modules");

        var storeModules = Path.Join(NewRoot(), "node_modules", ".pnpm", "selected-bundle@0.0.0", "node_modules");
        var realBundle = Path.Join(storeModules, "selected-bundle");
        var realDependency = Path.Join(storeModules, "bundle-only");
        WritePackage(realBundle, "selected-bundle", ["bundle-only"], null, null);
        WritePackage(realDependency, "bundle-only", [], null, null);

        Directory.CreateDirectory(profileModules);
        var bundleLink = Path.Join(profileModules, "selected-bundle");
        if (!DirectoryLinks.TryCreateJunction(realBundle, bundleLink))
        {
            Assert.Skip("this machine cannot create a directory junction (see DirectoryLinks)");
            return;
        }

        try
        {
            var profile = new Profile(
                "symlinked",
                dir,
                [new ProfileLayer(
                    "selected-bundle", bundleLink, [Path.Join(bundleLink, ProfileLayout.PatchFileName)], [])],
                Path.Join(dir, ProfileLayout.PatchFileName),
                [],
                []);

            var resolution = ProfileResolution.CreateRuntimeResolution(
                installationAnchor, RuntimeVersion, profile, home);

            Assert.Equal(Path.GetFullPath(realDependency), EntryOf(resolution, "bundle-only").PackageDir);

            // 顺带：这条链接指向 profile 之外，所以它是一个链接根。
            var linked = Assert.Single(resolution.LinkedRoots);
            Assert.Equal("selected-bundle", linked.Name);
            Assert.Equal(Path.GetFullPath(realBundle), linked.RealPath);
        }
        finally
        {
            DirectoryLinks.DeleteJunction(bundleLink);
        }
    }

    /// <summary>被跳过的 bundle 读的是 **profile 清单**而不是普通清单。</summary>
    /// <remarks>
    /// <para>
    /// 五种坏法，条目名单不一样——这个差别正是"读哪一份清单"的唯一观测面：
    /// <list type="bullet">
    /// <item><c>missing package</c>：包目录都解析不到 ⇒ 条目**缺席**（连清单都读不到）；</item>
    /// <item><c>invalid manifest</c>：<c>{</c> ⇒ profile 清单读不了 ⇒ 条目**缺席**且不致命；</item>
    /// <item><c>not a bundle</c>（<c>{}</c>）：清单合法、只是没有 <c>dsh.bundle</c>
    /// ⇒ 条目**在**（这一条最容易被写成"被跳过的都不进表"）；</item>
    /// <item><c>missing patch</c> / <c>invalid patch</c>：清单合法 ⇒ 条目**在**。</item>
    /// </list>
    /// 也就是说：`skippedBundles.has(dep) ? readProfileManifest(...) : readPackageManifest(...)`
    /// 那条分支一旦写反，<c>not a bundle</c> 这一行会先红。
    /// </para>
    /// <para>
    /// 上游这条 <c>it</c> 在 <c>describe('loadProfile')</c> 里，前半段判的是装载层
    /// （层名单、合成结果、报告一次、文件没被改写），那半在
    /// <c>ProfileLoaderTests.SkipsABundleWithAFailure…</c> 已经判过；这里只搬"包表"那半。
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData("missing package", false)]
    [InlineData("invalid manifest", false)]
    [InlineData("not a bundle", true)]
    [InlineData("missing patch", true)]
    [InlineData("invalid patch", true)]
    public void SkipsBundlesTheLoaderCouldNotLoad(string failure, bool listed)
    {
        var anchor = StageInstallation(
            NewRoot(),
            [("before", "[]\n", []), ("broken", "[]\n", []), ("after", "[]\n", [])]);
        var home = NewRoot();
        var dir = ProfileLayout.ResolveProfileDir("demo", home);
        ProfileLayout.InitProfile(dir, ["before", "broken", "after"]);

        var bundleDir = Path.Join(Path.GetDirectoryName(anchor)!, "node_modules", "broken");
        var manifestPath = Path.Join(bundleDir, ProfileLayout.ManifestFileName);
        var patchPath = Path.Join(bundleDir, ProfileLayout.PatchFileName);
        switch (failure)
        {
            case "missing package":
                Directory.Delete(bundleDir, recursive: true);
                break;
            case "invalid manifest":
                File.WriteAllText(manifestPath, "{");
                break;
            case "not a bundle":
                File.WriteAllText(manifestPath, "{}");
                break;
            case "missing patch":
                File.Delete(patchPath);
                break;
            case "invalid patch":
                File.WriteAllText(patchPath, "[invalid");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(failure), failure, "unknown failure mode");
        }

        var profile = ProfileLoader.LoadProfile("t", "demo", anchor, RuntimeVersion, home);
        Assert.Equal(["broken"], profile.SkippedBundles.Select(skipped => skipped.PackageName));

        var resolution = ProfileResolution.CreateRuntimeResolution(
            anchor, RuntimeVersion, profile, home);

        string[] expected = listed
            ? ["dsh-app", "before", "broken", "after"]
            : ["dsh-app", "before", "after"];
        Assert.Equal(expected, NamesOf(resolution));
    }

    /// <summary><c>localPackageNames</c> 只收"profile 自己 <c>node_modules</c> 里真的装着"的直接依赖。</summary>
    /// <remarks>
    /// <b>不去重，上游也不去重。</b> 一个名字同时出现在 <c>dependencies</c> 与
    /// <c>peerDependencies</c> 里时（"实现 ＋ 它对外暴露的 Service Definition"就是这么写的），
    /// 上游的 <c>[...keys, ...keys].filter(...)</c> 会给出两行。这条判据把那个形状固定下来：
    /// 它是外露的，两边不一样就没法逐项对。
    /// </remarks>
    [Fact]
    public void ReadsInstalledProfileDependenciesFromTheProfilesOwnNodeModules()
    {
        var anchor = StageInstallation(NewRoot(), []);
        var home = NewRoot();
        var dir = ProfileLayout.ResolveProfileDir("local", home);
        ProfileLayout.InitProfile(dir, []);

        var modules = Path.Join(dir, "node_modules");
        WritePackage(Path.Join(modules, "plug-a"), "plug-a", [], null, null);
        WritePackage(Path.Join(modules, "plug-c"), "plug-c", [], null, null);

        // plug-a 既是 dependencies 又是 peerDependencies；plug-b 声明了但没装；plug-c 只装了一半（没有清单）。
        File.WriteAllText(
            Path.Join(dir, ProfileLayout.ManifestFileName),
            JsonConfig.Dump(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = "dsh-profile-local",
                ["dependencies"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["plug-a"] = "0.0.0",
                    ["plug-b"] = "0.0.0",
                    ["plug-c"] = "0.0.0",
                    ["plug-d"] = "0.0.0",
                },
                ["peerDependencies"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["plug-a"] = "*",
                },
            }));

        // plug-d 目录在，但没有 package.json：Node 解析不到它，不算"装着"。
        Directory.CreateDirectory(Path.Join(modules, "plug-d"));

        var profile = ProfileLoader.LoadProfileDirectory("t", dir, anchor, RuntimeVersion);
        var resolution = ProfileResolution.CreateRuntimeResolution(
            anchor, RuntimeVersion, profile, home);

        Assert.Equal(["plug-a", "plug-c", "plug-a"], resolution.LocalPackageNames);
    }

    /// <summary>指进 <c>profiles</c> 树、或指回 profile 自己的链接**不是**外部根。</summary>
    /// <remarks>
    /// <para>
    /// <c>linkedProfileRoots</c> 在上游测试里**零判据**（和 <c>pointsInto</c> 一样的处境）。
    /// 它只有两个排除项，而这两项都必须存在：指进共享 <c>profiles</c> 树的链接是**投影**，
    /// 指回 profile 自己的链接是自指——把任何一个当成"外部根"，拦截层会在同一处再挂一层映射。
    /// </para>
    /// <para>
    /// 名字里的 <c>@scope/pkg</c> 钉住"分隔符一律写成 <c>/</c>"；
    /// <c>Ab-root</c> 与 <c>a-root</c> 钉住"排过序"——NTFS 的目录枚举是**大小写不敏感**序
    /// （<c>a-root</c> 在前），序号比较是 <c>Ab-root</c> 在前，两者不同。
    /// </para>
    /// <para>
    /// 五条被排除的链接**各自钉一条规则**，缺一条就有分支没人管：
    /// <c>projection</c> = 在 <c>profiles</c> 树**下面**（前缀）；
    /// <c>at-profiles</c> = 正好**是** <c>profiles</c> 树（相等——它不以"树名 ＋ 分隔符"开头）；
    /// <c>self</c> = 指回 profile 自己（被"在 profiles 树下面"顺手兜住了，
    /// 因为 <c>&lt;home&gt;/profiles/links</c> 本来就在 <c>&lt;home&gt;/profiles/</c> 下面）。
    /// </para>
    /// <para>
    /// ⚠️ <c>C190</c>：上游用 <c>localeCompare</c>，顺序是 <c>[Ab-root, a-root, @scope/pkg]</c>
    /// （ICU 忽略标点权重）；本仓用序号比较，得到下面这个顺序。**集合一样、顺序不同**。
    /// </para>
    /// </remarks>
    [Fact]
    public void ExcludesLinksThatPointIntoTheProfilesTreeOrTheProfileItself()
    {
        var anchor = StageInstallation(NewRoot(), []);
        var home = NewRoot();
        var profilesDir = Path.Join(home, ProfileLayout.ProfilesDirectoryName);
        var dir = ProfileLayout.ResolveProfileDir("links", home);
        var modules = Path.Join(dir, "node_modules");
        Directory.CreateDirectory(modules);

        var outside = Path.Join(NewRoot(), "outside");
        var outsideScoped = Path.Join(NewRoot(), "outside-scoped");
        var outsideUpper = Path.Join(NewRoot(), "outside-upper");
        var projected = Path.Join(profilesDir, "node_modules", "projected");
        foreach (var target in new[] { outside, outsideScoped, outsideUpper, projected })
        {
            Directory.CreateDirectory(target);
            WritePackage(target, Path.GetFileName(target), [], null, null);
        }

        var links = new (string Target, string Path)[]
        {
            (outside, Path.Join(modules, "a-root")),
            (outsideScoped, Path.Join(modules, "@scope", "pkg")),
            (outsideUpper, Path.Join(modules, "Ab-root")),
            (projected, Path.Join(modules, "projection")),
            (dir, Path.Join(modules, "self")),
            // 指向 `profiles` 树**自己**（不是它下面）：这一条只能用"相等"那一支排除——
            // `<home>/profiles` 不以 `<home>/profiles/` 开头。
            (profilesDir, Path.Join(modules, "at-profiles")),
        };

        var created = new List<string>();
        try
        {
            foreach (var (target, path) in links)
            {
                if (!DirectoryLinks.TryCreateJunction(target, path))
                {
                    Assert.Skip("this machine cannot create a directory junction (see DirectoryLinks)");
                    return;
                }

                created.Add(path);
            }

            File.WriteAllText(
                Path.Join(dir, ProfileLayout.ManifestFileName),
                JsonConfig.Dump(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["name"] = "dsh-profile-links",
                }));

            var profile = ProfileLoader.LoadProfileDirectory("t", dir, anchor, RuntimeVersion);
            var resolution = ProfileResolution.CreateRuntimeResolution(
                anchor, RuntimeVersion, profile, home);

            Assert.Equal(["@scope/pkg", "Ab-root", "a-root"], resolution.LinkedRoots.Select(root => root.Name));
            Assert.Equal(Path.GetFullPath(outsideScoped), resolution.LinkedRoots[0].RealPath);
            Assert.Equal(Path.GetFullPath(outsideUpper), resolution.LinkedRoots[1].RealPath);
            Assert.Equal(Path.GetFullPath(outside), resolution.LinkedRoots[2].RealPath);
        }
        finally
        {
            foreach (var path in created) DirectoryLinks.DeleteJunction(path);
        }
    }
}
