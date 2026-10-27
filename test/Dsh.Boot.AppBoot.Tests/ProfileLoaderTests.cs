namespace Dsh.Boot.AppBoot.Tests;

using System.Text;
using Dsh.Config;

/// <summary>
/// <see cref="ProfileLoader"/>：把 <c>dsh.profile.bundles</c> 组装成层 ＋ 用户层。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>profile.spec.ts</c> 的 <c>describe('loadProfile')</c> 有 8 条 <c>it</c>，其中一条
/// <c>it.each</c> 跑 5 遍 = **12 次执行**；<c>describe('removeLinkProjections')</c> 3 条。
/// 本文件逐条对上（链接那三条里两半要真符号链接，见
/// <see cref="RemovesOnlyLinksThatPointIntoTheLinkProjectionTree"/>）。
/// </para>
/// <para>
/// <b>夹具的 YAML 一律用块式。</b> 上游夹具里 `- insert: [{ id: a, name: pkg-a }]` 是流式写法，
/// 这一片不靠"YAML 流式风格能不能解析"来判任何事（那属于补丁解析层，§139/§140 的判据在那儿）。
/// 换成块式是等价的写法，不改变任何被断言的东西。
/// </para>
/// </remarks>
public sealed class ProfileLoaderTests : TempRoots
{
    private const string Name = "t";

    /// <summary>判兼容性用的"正在跑的版本"。夹具里的包都不声明要求，除了故意写坏的。</summary>
    private const string RuntimeVersion = "0.1.7";

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>造一份"装好的应用"：一个 app 目录 ＋ 它 node_modules 下的若干 bundle。</summary>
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

    /// <summary>把一个包的清单换成给定内容（用来造坏形状）。</summary>
    private static string BundleDirOf(string anchor, string bundle) =>
        Path.Join(Path.GetDirectoryName(anchor) ?? ".", "node_modules", bundle);

    private static string FileUrl(string path) => new Uri(path).AbsoluteUri;

    private static string PatchesFile(string dir) => Path.Join(dir, ProfileLayout.PatchFileName);

    private static IReadOnlyList<string> LayerNames(Profile profile) =>
        [.. profile.Layers.Select(layer => layer.PackageName)];

    private static IReadOnlyList<string> SkippedNames(Profile profile) =>
        [.. profile.SkippedBundles.Select(skipped => skipped.PackageName)];

    // ── 上游第 1 条 ─────────────────────────────────────────────────────────

    [Fact]
    public void LoadsAnExplicitlyOwnedProfileDirectoryOutsideDiscovery()
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, [("bundle-a", "[]\n")]);
        var dir = Path.Join(root, "managed", "desktop");
        ProfileLayout.InitProfile(dir, ["bundle-a"]);

        var profile = ProfileLoader.LoadProfileDirectory(Name, dir, anchor, RuntimeVersion);

        Assert.Equal(dir, profile.Dir);
        Assert.Equal("desktop", profile.Name);
        Assert.Equal(["bundle-a"], LayerNames(profile));

        // 这条用例名叫 "outside CLI discovery"：它**不**经过 $DSH_HOME/profiles 那一层，
        // 目录是应用方自己给的。所以名字只能从 basename 来。
        Assert.Equal(PatchesFile(dir), profile.PatchPath);
    }

    // ── 上游第 2 条 ─────────────────────────────────────────────────────────

    [Fact]
    public void ResolvesEachBundleEntryToItsPatchLayerInOrderPlusTheUserLayer()
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, [
            ("bundle-a", "- insert:\n    - id: a\n      name: pkg-a\n"),
            ("bundle-b", "- id: a\n  config:\n    v: 2\n"),
        ]);
        var home = NewRoot();
        var dir = ProfileLayout.ResolveProfileDir("demo", home);
        ProfileLayout.InitProfile(dir, ["bundle-a", "bundle-b"]);
        File.WriteAllText(PatchesFile(dir), "- id: a\n  config:\n    v: 3\n");

        var profile = ProfileLoader.LoadProfile(Name, "demo", anchor, RuntimeVersion, home);

        Assert.Equal(["bundle-a", "bundle-b"], LayerNames(profile));
        Assert.Single(profile.Patches);

        // 三层叠出来的结果：bundle-a 插入行、bundle-b 把它 config 改成 v:2、用户层再改成 v:3。
        // **userLayer: false 那条路径不在这一条里**（它判的是"空"，见下一条用例）。
        var entries = EntryComposition.Compose([.. profile.Layers.Select(layer => layer.Patches), profile.Patches]);
        var row = Assert.Single(entries);
        Assert.Equal("a", row.Id);
        Assert.Equal("pkg-a", row.Name);
        var config = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(row.Config);
        Assert.Equal(3L, config["v"]);

        // 手搓的 profile：用户层文件没了 ⇒ 空，不抛。
        File.Delete(PatchesFile(dir));
        Assert.Empty(ProfileLoader.LoadProfile(Name, "demo", anchor, RuntimeVersion, home).Patches);

        // 清单里连 dsh.profile 都没有 ⇒ 零层。
        ProfileManifest.Write(dir, new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = "bare" });
        Assert.Empty(ProfileLoader.LoadProfile(Name, "demo", anchor, RuntimeVersion, home).Layers);
    }

    // ── 上游第 3 条 ─────────────────────────────────────────────────────────

    [Fact]
    public void AppliesABundlePatchListInOrderAnchoringInsertedPathsBesideEachFile()
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, [("multi", "[]\n"), ("broken", "[]\n")]);
        var bundleDir = BundleDirOf(anchor, "multi");
        Directory.CreateDirectory(Path.Join(bundleDir, "layers"));

        File.WriteAllText(Path.Join(bundleDir, "package.json"), JsonConfig.Dump(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = "multi",
                ["version"] = "0.0.0",
                ["dsh"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["bundle"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["patch"] = new List<object?> { "./first.patch.yml", "./layers/second.patch.yml" },
                    },
                },
            }));
        File.WriteAllText(
            Path.Join(bundleDir, "first.patch.yml"),
            "- insert:\n    - id: a\n      name: ./local.js\n      config:\n        v: 1\n");
        File.WriteAllText(
            Path.Join(bundleDir, "layers", "second.patch.yml"),
            "- id: a\n  config:\n    v: 2\n- insert:\n    - id: b\n      name: ./local.js\n");

        // `patch: [1]`：元素不是字符串。
        File.WriteAllText(Path.Join(BundleDirOf(anchor, "broken"), "package.json"), JsonConfig.Dump(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = "broken",
                ["version"] = "0.0.0",
                ["dsh"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["bundle"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["patch"] = new List<object?> { 1L },
                    },
                },
            }));

        var home = NewRoot();
        var dir = ProfileLayout.ResolveProfileDir("demo", home);
        ProfileLayout.InitProfile(dir, ["multi", "broken"]);

        var profile = ProfileLoader.LoadProfile(Name, "demo", anchor, RuntimeVersion, home);

        var layer = Assert.Single(profile.Layers);
        Assert.Equal("multi", layer.PackageName);
        Assert.Equal(bundleDir, layer.PackageDir);
        Assert.Equal(
            [Path.Join(bundleDir, "first.patch.yml"), Path.Join(bundleDir, "layers", "second.patch.yml")],
            layer.PatchPaths);
        Assert.Equal(3, layer.Patches.Count);

        // **锚定是"每个文件旁边"而不是"第一个文件旁边"**：`./local.js` 在
        // `first.patch.yml` 里指向 `<bundle>/local.js`，在 `layers/second.patch.yml` 里指向
        // `<bundle>/layers/local.js`。用一份基目录算全部会得到两个一样的 URL。
        var entries = EntryComposition.Compose([layer.Patches]);
        Assert.Equal(2, entries.Count);
        Assert.Equal("a", entries[0].Id);
        Assert.Equal(FileUrl(Path.Join(bundleDir, "local.js")), entries[0].Name);
        var config = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(entries[0].Config);
        Assert.Equal(2L, config["v"]);
        Assert.Equal("b", entries[1].Id);
        Assert.Equal(FileUrl(Path.Join(bundleDir, "layers", "local.js")), entries[1].Name);

        // 坏的那个进 skipped，理由是那句准的报错——**而且带 `Error: ` 前缀**（它是数据，会被原样打印）。
        var skipped = Assert.Single(profile.SkippedBundles);
        Assert.Equal("broken", skipped.PackageName);
        Assert.Equal("Error: dsh.bundle.patch must be a file path or a list of file paths", skipped.Reason);
    }

    // ── 上游第 4 条 ─────────────────────────────────────────────────────────

    [Fact]
    public void AutoInitializesOnlyShippedTemplatesAndFailsLoudOtherwise()
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, []);
        var home = NewRoot();

        var failed = Assert.Throws<InvalidOperationException>(
            () => ProfileLoader.LoadProfile(Name, "custom", anchor, RuntimeVersion, home));
        Assert.Contains("profile \"custom\" does not exist", failed.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(ProfileLayout.ResolveProfileDir("custom", home)));

        // 出厂模板本身是数据：三条断言钉住"照抄"（web 只 must contain base，另两条全等）。
        Assert.Contains("@deepseek-ai/dsh-base", ProfileLayout.Templates["web"], StringComparer.Ordinal);
        Assert.Equal(
            ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-acp-app"],
            ProfileLayout.Templates["acp"]);
        Assert.Equal(["@deepseek-ai/dsh-sdk-minimal"], ProfileLayout.Templates["sdk-minimal"]);

        _ = ProfileLoader.LoadProfile(Name, "web", anchor, RuntimeVersion, home);
        Assert.Equal(
            ProfileLayout.Templates["web"],
            ProfileManifest.Bundles(ProfileManifest.Read(Name, ProfileLayout.ResolveProfileDir("web", home))));
    }

    // ── 上游第 5 条 ─────────────────────────────────────────────────────────

    [Fact]
    public void NormalizesOnlyTheExactInstallationOwnedHeadlessBundleTuple()
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, [
            ("@deepseek-ai/dsh-base", "[]\n"),
            ("@deepseek-ai/dsh-web-app", "[]\n"),
            ("@deepseek-ai/dsh-headless", "[]\n"),
            ("custom-bundle", "[]\n"),
        ]);

        var home = NewRoot();
        var stock = ProfileLayout.ResolveProfileDir("headless", home);
        ProfileLayout.InitProfile(stock, [
            "@deepseek-ai/dsh-base", "@deepseek-ai/dsh-web-app", "@deepseek-ai/dsh-headless",
        ]);

        _ = ProfileLoader.LoadProfile(Name, "headless", anchor, RuntimeVersion, home);

        // 精确等于"安装方拥有"的那个元组 ⇒ 改回出厂模板（web-app 被摘掉）。
        Assert.Equal(
            ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-headless"],
            ProfileManifest.Bundles(ProfileManifest.Read(Name, stock)));

        // 多一个自定义 bundle ⇒ 不再是"安装方拥有的样子" ⇒ 一个都不许改。
        var customHome = NewRoot();
        var custom = ProfileLayout.ResolveProfileDir("headless", customHome);
        ProfileLayout.InitProfile(custom, [
            "@deepseek-ai/dsh-base", "@deepseek-ai/dsh-web-app", "@deepseek-ai/dsh-headless", "custom-bundle",
        ]);

        _ = ProfileLoader.LoadProfile(Name, "headless", anchor, RuntimeVersion, customHome);

        Assert.Equal(
            ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-web-app", "@deepseek-ai/dsh-headless", "custom-bundle"],
            ProfileManifest.Bundles(ProfileManifest.Read(Name, custom)));
    }

    // ── 上游第 6 条 ─────────────────────────────────────────────────────────

    [Fact]
    public void RemovesARetiredBundleFromAnApplicationOwnedProfileAndKeepsTheRestOfTheManifest()
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, [
            ("@deepseek-ai/dsh-base", "[]\n"),
            ("custom-bundle", "[]\n"),
        ]);
        var dir = Path.Join(NewRoot(), "app-profile");
        ProfileLayout.InitProfile(dir, [
            "@deepseek-ai/dsh-base", "@deepseek-ai/dsh-experimental-schedule-bundle", "custom-bundle",
        ]);

        // 清单里多一个这一层不认识的字段：删退役 bundle 时不能被吃掉。
        var before = new Dictionary<string, object?>(ProfileManifest.Read(Name, dir), StringComparer.Ordinal)
        {
            ["dependencies"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["custom-bundle"] = "^1.0.0",
            },
        };
        ProfileManifest.Write(dir, before);

        var profile = ProfileLoader.LoadProfileDirectory(Name, dir, anchor, RuntimeVersion);

        Assert.Empty(profile.SkippedBundles);
        Assert.Equal(["@deepseek-ai/dsh-base", "custom-bundle"], LayerNames(profile));

        var after = ProfileManifest.Read(Name, dir);
        var dependencies = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(after["dependencies"]);
        Assert.Equal("^1.0.0", dependencies["custom-bundle"]);
        Assert.Equal(["@deepseek-ai/dsh-base", "custom-bundle"], ProfileManifest.Bundles(after));
    }

    // ── 上游第 7 条（`it.each` 五遍）─────────────────────────────────────────

    [Theory]
    [InlineData("missing package")]
    [InlineData("invalid manifest")]
    [InlineData("not a bundle")]
    [InlineData("missing patch")]
    [InlineData("invalid patch")]
    public void SkipsABundleWithAFailureRetainsSelectionsAndRetriesItOnReread(string failure)
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, [
            ("before", "- insert:\n    - id: a\n      name: pkg-a\n"),
            ("broken", "[]\n"),
            ("after", "- id: a\n  config:\n    value: after\n"),
        ]);
        var home = NewRoot();
        var dir = ProfileLayout.ResolveProfileDir("demo", home);
        ProfileLayout.InitProfile(dir, ["before", "broken", "after"]);

        var bundleDir = BundleDirOf(anchor, "broken");
        var manifestPath = Path.Join(bundleDir, "package.json");
        var patchPath = Path.Join(bundleDir, "cordis.patch.yml");
        var originalManifest = File.ReadAllText(manifestPath);
        var originalPatch = File.ReadAllText(patchPath);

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
                throw new InvalidOperationException($"unexpected failure mode: {failure}");
        }

        var savedManifest = File.ReadAllText(Path.Join(dir, "package.json"));

        var profile = ProfileLoader.LoadProfile(Name, "demo", anchor, RuntimeVersion, home);

        // 加载**不打印**，报告是单独一次动作。
        Assert.Equal(["before", "after"], LayerNames(profile));
        var entries = EntryComposition.Compose([.. profile.Layers.Select(layer => layer.Patches)]);
        var row = Assert.Single(entries);
        Assert.Equal("a", row.Id);
        var config = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(row.Config);
        Assert.Equal("after", config["value"]);

        var skipped = Assert.Single(profile.SkippedBundles);
        Assert.Equal("broken", skipped.PackageName);

        // 理由按失败模式各钉一句（不能只比"非空"）：五种原因走的是五条不同的分支。
        var expectedFragment = failure switch
        {
            "missing package" => "cannot resolve profile bundle \"broken\"",
            "invalid manifest" => "Error: ",
            "not a bundle" => "declares no dsh.bundle in its package.json",
            "missing patch" => $"failed to read overlay {patchPath}",
            _ => "Error: ",
        };
        Assert.Contains(expectedFragment, skipped.Reason, StringComparison.Ordinal);

        // 报告那一行的**形状**（前缀 ＋ 引号 ＋ 冒号 ＋ 换行），而不是拿 reason 跟自己比。
        var sink = new StringWriter();
        ProfileLoader.ReportSkippedBundles(Name, profile, sink);
        Assert.Equal($"t: skipping profile bundle \"broken\": {skipped.Reason}\n", sink.ToString());

        // 清单一个字节都不许改：跳过不等于清理。
        Assert.Equal(savedManifest, File.ReadAllText(Path.Join(dir, "package.json")));

        // 修好之后**同一次进程里**重读就要能装上（没有任何缓存）。
        Directory.CreateDirectory(bundleDir);
        File.WriteAllText(manifestPath, originalManifest);
        File.WriteAllText(patchPath, originalPatch);
        Assert.Equal(
            ["before", "broken", "after"],
            LayerNames(ProfileLoader.LoadProfileDirectory(Name, dir, anchor, RuntimeVersion)));
    }

    // ── 上游第 8 条 ─────────────────────────────────────────────────────────

    [Fact]
    public void SkipsABundleWhoseOwnDshPeersAreIncompatibleUntilTheProfileExemptsThatExactPair()
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, [
            ("guarded", "- insert:\n    - id: a\n      name: pkg-a\n"),
            ("kept", "- insert:\n    - id: b\n      name: pkg-b\n"),
        ]);

        // 给 guarded 加上一个装不上的 peer：`@deepseek-ai/dsh: 999.0.0`。
        var manifestPath = Path.Join(BundleDirOf(anchor, "guarded"), "package.json");
        var manifest = new Dictionary<string, object?>(ProfileManifest.Read(Name, BundleDirOf(anchor, "guarded")),
            StringComparer.Ordinal)
        {
            ["peerDependencies"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["@deepseek-ai/dsh"] = "999.0.0",
            },
        };
        File.WriteAllText(manifestPath, JsonConfig.Dump(manifest));

        var dir = ProfileLayout.ResolveProfileDir("demo", NewRoot());
        ProfileLayout.InitProfile(dir, ["guarded", "kept"]);

        var denied = ProfileLoader.LoadProfileDirectory("dsh", dir, anchor, RuntimeVersion);
        Assert.Equal(["kept"], LayerNames(denied));
        var skipped = Assert.Single(denied.SkippedBundles);
        Assert.Equal("guarded", skipped.PackageName);
        Assert.Contains(
            $"Error: Plugin guarded@0.0.0 is incompatible with dsh {RuntimeVersion}",
            skipped.Reason,
            StringComparison.Ordinal);

        // 豁免**精确到那一个 pair** 之后，同一次启动就能装上。
        File.WriteAllText(
            Path.Join(dir, ProfileCompatibility.FileName),
            JsonConfig.Dump(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["guarded@0.0.0"] = new List<object?> { RuntimeVersion },
            }));

        Assert.Equal(
            ["guarded", "kept"],
            LayerNames(ProfileLoader.LoadProfileDirectory("dsh", dir, anchor, RuntimeVersion)));
    }

    // ── 上游第 9 条 ─────────────────────────────────────────────────────────

    [Fact]
    public void StillRejectsInvalidProfileManifestsAndUserPatches()
    {
        var root = NewRoot();
        var anchor = StageInstallation(root, []);
        var dir = NewRoot();
        ProfileLayout.InitProfile(dir, []);

        // 用户的补丁坏了 ⇒ 抛（用户手写的东西出错必须让他知道）。
        File.WriteAllText(PatchesFile(dir), "[invalid");
        Assert.ThrowsAny<Exception>(() => ProfileLoader.LoadProfileDirectory(Name, dir, anchor, RuntimeVersion));

        // 但"只要 bundle"的消费者不许因为坏的用户层全盘失败。
        Assert.Empty(
            ProfileLoader.LoadProfileDirectory(Name, dir, anchor, RuntimeVersion, userLayer: false).Layers);

        // 清单坏了 ⇒ 抛（没有清单就没有 profile）。
        File.WriteAllText(Path.Join(dir, ProfileLayout.ManifestFileName), "{");
        Assert.ThrowsAny<Exception>(() => ProfileLoader.LoadProfileDirectory(Name, dir, anchor, RuntimeVersion));
    }

    // ── 上游 removeLinkProjections 三条 ──────────────────────────────────────

    [Fact]
    public void LeavesAProfileWithoutTheProjectionDirectoryUntouched()
    {
        var home = NewRoot();
        var dir = Path.Join(home, "profiles", "web");
        var plugin = Path.Join(dir, "node_modules", "my-plugin");
        Directory.CreateDirectory(plugin);
        File.WriteAllText(Path.Join(plugin, "package.json"), "{\"name\":\"my-plugin\",\"version\":\"1.0.0\"}");

        ProfileLoader.RemoveLinkProjections(dir);

        // 一条**存在但不相干**的路径必须原样留着；一个不存在的 profile 目录也不许抛。
        Assert.True(File.Exists(Path.Join(plugin, "package.json")));
        ProfileLoader.RemoveLinkProjections(Path.Join(home, "profiles", "absent"));
    }

    [Fact]
    public void RemovesTheProjectionDirectoryEvenWhenTheProfileHasNoNodeModules()
    {
        var home = NewRoot();
        var dir = Path.Join(home, "profiles", "web");
        Directory.CreateDirectory(Path.Join(dir, ".dsh-module-fallback", "node_modules"));

        ProfileLoader.RemoveLinkProjections(dir);

        // 没有 node_modules 就没有链接要摘，但那个目录本身仍然要删掉——它是 0.1.5 那几版
        // 留下的垃圾，留着会让下一次启动的目录发现层以为profile 里有东西。
        Assert.False(Directory.Exists(Path.Join(dir, ".dsh-module-fallback")));

        // 第二次调用是空操作（幂等）。
        ProfileLoader.RemoveLinkProjections(dir);
    }

    [Fact]
    public void RemovesOnlyLinksThatPointIntoTheLinkProjectionTree()
    {
        var home = NewRoot();
        var dir = Path.Join(home, "profiles", "web");
        var modules = Path.Join(dir, "node_modules");
        var owned = Path.Join(dir, ".dsh-module-fallback", "node_modules");
        var outside = Path.Join(home, "workspace", "linked-plugin");

        Directory.CreateDirectory(modules);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Join(outside, "package.json"), "{\"name\":\"linked-plugin\",\"version\":\"1.0.0\"}");
        Directory.CreateDirectory(owned);
        Directory.CreateDirectory(Path.Join(owned, "bridge"));
        Directory.CreateDirectory(Path.Join(owned, "@scope"));
        Directory.CreateDirectory(Path.Join(owned, "@scope", "tool"));

        // 四种链接：指向外边（留）、指进投影树（删）、scope 里指进投影树（删）、悬空（留）。
        if (!TryCreateLink(outside, Path.Join(modules, "linked-plugin"))
            || !TryCreateLink(Path.Join(owned, "bridge"), Path.Join(modules, "bridge"))
            || !TryCreateLink(Path.Join(owned, "@scope", "tool"), Path.Join(modules, "@scope", "tool"))
            || !TryCreateLink(Path.Join(home, "missing-target"), Path.Join(modules, "dangling")))
        {
            // 本机没有 SeCreateSymbolicLinkPrivilege：`Directory.CreateSymbolicLink` 不抛异常
            // 但什么也没创建（§136 起的同一件事）。这条判据在本机无法成立，有链接权限的机器上会真跑。
            Assert.Skip("this machine cannot create directory links (CreateSymbolicLink is a silent no-op)");
        }

        ProfileLoader.RemoveLinkProjections(dir);

        Assert.False(Directory.Exists(Path.Join(dir, ".dsh-module-fallback")));

        // 指进投影树的两条没了（顶层一条、scope 里一条）。
        Assert.False(LinkExists(Path.Join(modules, "bridge")));
        Assert.False(LinkExists(Path.Join(modules, "@scope", "tool")));

        // 外边那条还在，且仍然指着原处。
        Assert.True(LinkExists(Path.Join(modules, "linked-plugin")));
        Assert.Equal(outside, new DirectoryInfo(Path.Join(modules, "linked-plugin")).LinkTarget);

        // 悬空那条也留着：目标父目录不在 == "不是我们的投影"，不是"删不掉就算"。
        Assert.True(LinkExists(Path.Join(modules, "dangling")));
    }

    /// <summary>
    /// 链接里存的绝对目标**解析成它自己**，而不是"链接目录 ＋ 它"。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>这条判据之所以存在，是因为上面那条用例红过一次。</b> 那条要
    /// <c>SeCreateSymbolicLinkPrivilege</c>（本机很长一段时间建不了链接，它一直自跳），
    /// 而缺陷恰好只在那条路能跑的时候才现形：<c>PointsInto</c> 里用
    /// <c>Path.Join(dirname(link), target)</c> 求绝对路径，于是
    /// <c>Path.Join(@"E:\a", @"E:\c")</c> 拼成 <c>E:\a\E:\c</c>，父目录不存在 ⇒ 判"不是我们的投影"
    /// ⇒ 投影链接一条都摘不掉。上游那句是 <c>path.resolve</c>，绝对路径直接胜出。
    /// </para>
    /// <para>
    /// <b>抽成纯路径函数之后，这条判据在任何机器上都跑得动</b>——不再依赖能不能建链接。
    /// 这是"判据下到能跑的那一层"的第 N 次：跳过的判据不算判据。
    /// </para>
    /// </remarks>
    [Fact]
    public void ResolvesAnAbsoluteLinkTargetToItself()
    {
        var modules = Path.Join(Path.GetTempPath(), "some-home", "profiles", "web", "node_modules");
        var target = Path.Join(
            Path.GetTempPath(), "some-home", "profiles", "web", ".dsh-module-fallback", "node_modules", "bridge");

        Assert.Equal(target, ProfileLoader.ResolveLinkTarget(Path.Join(modules, "bridge"), target));
    }

    /// <summary>相对目标按**链接所在目录**解析。</summary>
    [Fact]
    public void ResolvesARelativeLinkTargetAgainstTheLinksDirectory()
    {
        var modules = Path.Join(Path.GetTempPath(), "some-home", "profiles", "web", "node_modules");

        Assert.Equal(
            Path.Join(modules, "target"),
            ProfileLoader.ResolveLinkTarget(Path.Join(modules, "bridge"), "target"));
    }

    /// <summary>建一条目录链接；建完真的验一下（本机可能是静默空操作）。</summary>
    private static bool TryCreateLink(string target, string path)    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
        try
        {
            Directory.CreateSymbolicLink(path, target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return LinkExists(path);
    }

    private static bool LinkExists(string path) => new DirectoryInfo(path).LinkTarget is not null;
}
