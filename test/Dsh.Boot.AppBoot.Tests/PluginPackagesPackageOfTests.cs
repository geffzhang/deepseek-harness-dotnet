namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Boot.AppBoot;
using Dsh.Cordis;

/// <summary>
/// `C229` 第一片：`PluginPackages.PackageOf` 的纯数据半边。
/// 只判"哪个已解析的包目录拥有这个名字 + 读清单"，不假装运行时拦截已移植。
/// </summary>
public sealed class PluginPackagesPackageOfTests
{
    [Fact]
    public void T2417ProfileScopeWinsOverInstallationScopeAndBareSpecifiersAreRejected()
    {
        using var temp = new TestTree();
        var installed = temp.Make("install/demo", "{\"name\":\"demo\",\"version\":\"1.0.0\"}");
        var scoped = temp.Make("profile/demo", "{\"name\":\"demo\",\"version\":\"2.0.0\"}");
        var ctx = new Context();
        var packages = new PluginPackages(ctx, temp.Resolution(
            new RuntimeResolutionEntry("demo", installed, "1.0.0", "install-manifest", ResolutionScope.Installation),
            new RuntimeResolutionEntry("demo", scoped, "2.0.0", "profile-manifest", ResolutionScope.Profile)));
        var parent = new Uri(Path.Join(temp.Root, "profile", "config.yml")).AbsoluteUri;

        var found = packages.PackageOf("demo/sub/path", parent);

        Assert.NotNull(found);
        Assert.Equal("demo", found.Name);
        Assert.Equal("2.0.0", found.Version);
        Assert.Equal(scoped, found.Dir);
        Assert.Equal(Path.Join(scoped, "package.json"), found.ManifestPath);
        Assert.NotNull(found.Manifest);

        // 非裸包名不查表；没在表里也没在 node_modules 里的名字回 null。
        Assert.Null(packages.PackageOf("node:fs", parent));
        Assert.Null(packages.PackageOf("#demo", parent));
        Assert.Null(packages.PackageOf("absent", parent));
    }

    [Fact]
    public void T2418AParentDirectoryNodeModulesFallbackStillReadsTheManifest()
    {
        using var temp = new TestTree();
        var native = temp.Make(Path.Join("profile", "node_modules", "native"), "{\"name\":\"native\",\"version\":\"3.1.4\"}");
        var ctx = new Context();
        var packages = new PluginPackages(ctx, temp.Resolution());
        var parent = new Uri(Path.Join(temp.Root, "profile", "entry.yml")).AbsoluteUri;

        var found = packages.PackageOf("native/sub", parent);

        Assert.NotNull(found);
        Assert.Equal(native, found.Dir);
        Assert.Equal("3.1.4", found.Version);
    }

    [Fact]
    public void T2419ReplacePublishesANewGenerationAndInvalidatesTheManifestCache()
    {
        using var temp = new TestTree();
        var scoped = temp.Make("profile/demo", "{\"name\":\"demo\",\"version\":\"2.0.0\"}");
        var ctx = new Context();
        var current = temp.Resolution(new RuntimeResolutionEntry(
            "demo", scoped, "2.0.0", "old-manifest", ResolutionScope.Profile));
        var packages = new PluginPackages(ctx, current);
        var parent = new Uri(Path.Join(temp.Root, "profile", "entry.yml")).AbsoluteUri;
        Assert.Equal("2.0.0", packages.PackageOf("demo", parent)!.Version);

        File.WriteAllText(Path.Join(scoped, "package.json"), "{\"name\":\"demo\",\"version\":\"3.0.0\"}");
        var successor = temp.Resolution(new RuntimeResolutionEntry(
            "demo", scoped, "3.0.0", "new-manifest", ResolutionScope.Profile));
        packages.Replace(successor);

        Assert.Same(successor, packages.Resolution);
        // 缓存清掉了：同一 (dir,name) 不能再拿旧清单回答。
        Assert.Equal("3.0.0", packages.PackageOf("demo", parent)!.Version);
    }

    [Fact]
    public void T2420ReplaceRejectsScopeAndInstallationChangesAndRefreshNeedsARecomputableTable()
    {
        using var temp = new TestTree();
        var installed = temp.Make("install/base", "{\"name\":\"base\",\"version\":\"1.0.0\"}");
        var baseEntry = new RuntimeResolutionEntry(
            "base", installed, "1.0.0", "install-manifest", ResolutionScope.Installation);
        var ctx = new Context();
        var packages = new PluginPackages(ctx, temp.Resolution(baseEntry));

        var movedScope = new ProfileRuntimeResolution(
            Path.Join(temp.Root, "install", "package.json"), "9.9.9", temp.Root,
            new RuntimeResolution(Path.Join(temp.Root, "other-profiles"), Path.Join(temp.Root, "profile"), [], [baseEntry], []));
        Assert.Contains("cannot change its profile scope",
            Assert.Throws<InvalidOperationException>(() => packages.Replace(movedScope)).Message);

        Assert.Contains("installation entry",
            Assert.Throws<InvalidOperationException>(() => packages.Replace(temp.Resolution())).Message);

        var ctxPlain = new Context();
        var plain = new PluginPackages(ctxPlain, new RuntimeResolution(
            Path.Join(temp.Root, "profiles"), Path.Join(temp.Root, "profile"), [], [baseEntry], []));
        Assert.Contains("cannot be recomputed",
            Assert.Throws<InvalidOperationException>(() => plain.Refresh()).Message);
    }

    private sealed class TestTree : IDisposable
    {
        public TestTree() => Root = Path.Combine(
            Path.GetTempPath(), $"dsh-plugin-packages-{Guid.NewGuid():N}");

        public string Root { get; }

        public string Make(string relative, string manifest)
        {
            var dir = Path.Join(Root, relative);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Join(dir, "package.json"), manifest);
            return dir;
        }

        public ProfileRuntimeResolution Resolution(params RuntimeResolutionEntry[] entries)
        {
            Directory.CreateDirectory(Path.Join(Root, "profiles"));
            return new ProfileRuntimeResolution(
                Path.Join(Root, "install", "package.json"),
                "9.9.9",
                Root,
                new RuntimeResolution(
                    Path.Join(Root, "profiles"), Path.Join(Root, "profile"), [], entries, []));
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
