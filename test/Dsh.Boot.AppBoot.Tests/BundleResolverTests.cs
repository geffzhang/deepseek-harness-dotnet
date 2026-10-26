namespace Dsh.Boot.AppBoot.Tests;

/// <summary><see cref="BundleResolver"/>：两个锚点的 bundle 目录解析。</summary>
/// <remarks>
/// 上游 <c>describe('resolveBundleDir')</c> 的两条 <c>it</c>：三向分支（安装优先 / profile 兜底 /
/// 抛）与"<c>exports</c> 里没写 <c>./package.json</c> 的包也要能找到"。
/// </remarks>
public sealed class BundleResolverTests : TempRoots
{
    /// <summary>造一个假的 dsh 安装：<c>app/package.json</c> ＋ <c>app/node_modules/&lt;name&gt;</c>。</summary>
    private static string StageInstallation(string root, params string[] bundles)
    {
        var appDir = Path.Join(root, "app");
        Directory.CreateDirectory(Path.Join(appDir, "node_modules"));

        foreach (var name in bundles)
        {
            var dir = Path.Join(appDir, "node_modules", name);
            Directory.CreateDirectory(dir);
            File.WriteAllText(
                Path.Join(dir, "package.json"),
                "{\"name\":\"" + name + "\",\"version\":\"0.0.0\"}");
        }

        File.WriteAllText(
            Path.Join(appDir, "package.json"),
            "{\"name\":\"dsh-app\",\"version\":\"0.0.0\"}");
        return Path.Join(appDir, "package.json");
    }

    // ── 上游第 1 条 ────────────────────────────────────────────────────────────

    [Fact]
    public void PrefersTheInstallationAnchorFallsBackToTheProfileAndFailsLoud()
    {
        var anchor = StageInstallation(NewRoot(), "in-box");
        var profileDir = NewRoot();
        Directory.CreateDirectory(Path.Join(profileDir, "node_modules", "local-only"));
        File.WriteAllText(Path.Join(profileDir, "package.json"), "{}");
        File.WriteAllText(
            Path.Join(profileDir, "node_modules", "local-only", "package.json"),
            "{\"name\":\"local-only\",\"version\":\"0.0.0\"}");

        Assert.Contains(
            "in-box",
            BundleResolver.ResolveBundleDir("t", "in-box", anchor, profileDir),
            StringComparison.Ordinal);
        Assert.Contains(
            "local-only",
            BundleResolver.ResolveBundleDir("t", "local-only", anchor, profileDir),
            StringComparison.Ordinal);

        var error = Assert.Throws<InvalidOperationException>(
            () => BundleResolver.ResolveBundleDir("t", "absent", anchor, profileDir));
        Assert.Contains("cannot resolve profile bundle", error.Message, StringComparison.Ordinal);

        // 补救办法得写在错误里（上游那句 `run 'dsh plugin --profile <name> install'`）——
        // 这条消息是人第一次遇到"包里少了依赖"时唯一的线索。
        Assert.Contains("install", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LetsTheInstallationWinWhenBothAnchorsHoldTheSameName()
    {
        // **顺序是契约，不是巧合。** 出厂 bundle 必须来自与正在运行的 dsh 同一份安装；
        // 一次 `pnpm add` 在 profile 里装了个同名副本，不该让插件与宿主拿两个不同的 cordis。
        // 上游的三向分支用例里没有任何一条能让"顺序反过来"变红（两个名字各只在一侧存在），
        // 所以这一条是本仓补的。
        var anchor = StageInstallation(NewRoot(), "shared");
        var profileDir = NewRoot();
        Directory.CreateDirectory(Path.Join(profileDir, "node_modules", "shared"));
        File.WriteAllText(Path.Join(profileDir, "package.json"), "{}");
        File.WriteAllText(
            Path.Join(profileDir, "node_modules", "shared", "package.json"),
            "{\"name\":\"shared\",\"version\":\"9.9.9\"}");

        var resolved = BundleResolver.ResolveBundleDir("t", "shared", anchor, profileDir);

        Assert.Contains(Path.Join("app", "node_modules"), resolved, StringComparison.Ordinal);
        Assert.DoesNotContain(profileDir, resolved, StringComparison.Ordinal);
    }

    // ── 上游第 2 条 ────────────────────────────────────────────────────────────

    [Fact]
    public void ResolvesAPackageWhoseExportsMapOmitsPackageJson()
    {
        // npm 上很常见：`exports` 里没写 `"./package.json"` 会让
        // `require.resolve('<pkg>/package.json')` 抛 ERR_PACKAGE_PATH_NOT_EXPORTED。
        // 走 `resolve.paths()` 逐个探目录就不会把装好的包误报成"没装"。
        var anchor = StageInstallation(NewRoot());
        var profileDir = NewRoot();
        File.WriteAllText(Path.Join(profileDir, "package.json"), "{}");

        var dir = Path.Join(profileDir, "node_modules", "sealed-bundle");
        Directory.CreateDirectory(dir);
        File.WriteAllText(
            Path.Join(dir, "package.json"),
            "{\"name\":\"sealed-bundle\",\"version\":\"0.0.0\",\"exports\":{\".\":\"./index.js\"},"
            + "\"dsh\":{\"bundle\":{\"patch\":\"./cordis.patch.yml\"}}}");
        File.WriteAllText(Path.Join(dir, "index.js"), string.Empty);
        File.WriteAllText(Path.Join(dir, "cordis.patch.yml"), "[]\n");

        Assert.True(
            BundleResolver.ResolveBundleDir("t", "sealed-bundle", anchor, profileDir) == dir,
            "带 exports 映射的包必须解析到它自己的目录");
    }

    [Fact]
    public void SkipsTheNodeModulesSegmentItselfWhenWalkingUp()
    {
        // Node 的规则：从 `/a/node_modules/b` 出发，候选里**只有一次** `/a/node_modules`，
        // 不会再来一遍 `/a/node_modules/node_modules`。漏掉这条会在 pnpm 的嵌套布局里
        // 找到"上一次安装留下的那份"。判据落在"候选里没有 node_modules\node_modules"上。
        var start = Path.Join(Path.GetPathRoot(Path.GetTempPath())!, "a", "node_modules", "b");

        var paths = BundleResolver.NodeModulePaths(start).ToList();

        Assert.Equal(Path.Join(start, "node_modules"), paths[0]);
        Assert.DoesNotContain(paths, path => path.Contains("node_modules" + Path.DirectorySeparatorChar + "node_modules", StringComparison.Ordinal));

        // 祖先那一层只出现一次（不是零次、也不是两次）。
        var ancestor = Path.Join(Path.GetPathRoot(Path.GetTempPath())!, "a", "node_modules");
        Assert.Equal(1, paths.Count(path => string.Equals(path, ancestor, StringComparison.Ordinal)));
    }

    [Fact]
    public void DoesNotNeedTheAnchorToExist()
    {
        // `resolve.paths` 是纯路径运算：锚点文件在不在都不影响候选。
        // 这条能成立很重要——`loadProfileDirectory` 会在 profile 还没初始化时先探 bundle。
        var root = NewRoot();

        var resolved = BundleResolver.PackageDirFromAnchor(Path.Join(root, "ghost", "package.json"), "nothing");

        Assert.Null(resolved);
    }
}
