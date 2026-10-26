namespace Dsh.Boot.AppBoot.Tests;

/// <summary><see cref="ProfileManifest"/>：清单读写与三处 bundle 列表归一化。</summary>
/// <remarks>
/// 上游把 <c>dropRetiredBundles</c> / <c>normalizeShippedProfile</c> / <c>bundlePatchFiles</c>
/// 都藏在 <c>loadProfile</c> 后面（那三个函数没导出），判据要真 `boot()` 才走得到。
/// 本仓把它们暴露成公开函数，于是可以**直接**判——比上游更容易弄红，不是更松。
/// </remarks>
public sealed class ProfileManifestTests : TempRoots
{
    private static Dictionary<string, object?> Manifest(params string[] bundles) => new(StringComparer.Ordinal)
    {
        ["dsh"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["profile"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["bundles"] = new List<string>(bundles),
            },
        },
    };

    // ── 上游 `manifest round-trip` 那一条 ───────────────────────────────────────

    [Fact]
    public void WritesAndReadsBackAndFailsLoudOnABrokenManifest()
    {
        var dir = NewRoot();
        ProfileManifest.Write(dir, Manifest("a"));

        Assert.Equal(["a"], ProfileManifest.Bundles(ProfileManifest.Read("t", dir)));

        // 写回也是两空格 ＋ 末尾换行（与 initProfile 同一个格式契约）。
        Assert.EndsWith("}\n", File.ReadAllText(Path.Join(dir, ProfileLayout.ManifestFileName)), StringComparison.Ordinal);

        File.WriteAllText(Path.Join(dir, ProfileLayout.ManifestFileName), "[]");
        var shape = Assert.Throws<InvalidOperationException>(() => ProfileManifest.Read("t", dir));
        Assert.Contains("must hold a JSON object", shape.Message, StringComparison.Ordinal);

        var missing = Assert.Throws<InvalidOperationException>(
            () => ProfileManifest.Read("t", Path.Join(dir, "nope")));
        Assert.Contains("failed to read profile manifest", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsFieldsThisLayerDoesNotKnow()
    {
        // **这是"清单用数据树而不是强类型对象"的理由。** 上游 `{...manifest, dsh: ...}` 保留
        // 其余字段；本仓要是把它读成强类型再写回，`scripts` 会静默消失，下次 npm install 就少一步。
        var dir = NewRoot();
        var manifest = Manifest("a");
        manifest["scripts"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["postinstall"] = "echo hi" };
        manifest["private"] = true;
        ProfileManifest.Write(dir, manifest);

        var normalized = ProfileManifest.WithBundles(ProfileManifest.Read("t", dir), ["b"]);
        ProfileManifest.Write(dir, normalized);
        var after = File.ReadAllText(Path.Join(dir, ProfileLayout.ManifestFileName));

        Assert.Contains("\"postinstall\": \"echo hi\"", after, StringComparison.Ordinal);
        Assert.Contains("\"private\": true", after, StringComparison.Ordinal);
        Assert.Equal(["b"], ProfileManifest.Bundles(ProfileManifest.Read("t", dir)));
    }

    [Fact]
    public void RejectsABundlesSectionThatIsNotAListOfNames()
    {
        // 上游这里不校验：`bundles` 写成字符串时 `for (const x of bundles)` 会逐个字符迭代，
        // 然后在下游炸得莫名其妙。本仓当场说清楚是哪一段。
        var manifest = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["dsh"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["profile"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["bundles"] = "base" },
            },
        };

        var error = Assert.Throws<InvalidOperationException>(() => ProfileManifest.Bundles(manifest));
        Assert.Contains("must be a list of bundle names", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TreatsAMissingDshSectionAsAnEmptyBundleList()
    {
        // 上游 `manifest.dsh?.profile?.bundles ?? []`：手写的裸清单不该抛。
        Assert.Empty(ProfileManifest.Bundles(new Dictionary<string, object?>(StringComparer.Ordinal)));
        Assert.Empty(ProfileManifest.Bundles(new Dictionary<string, object?>(StringComparer.Ordinal) { ["dsh"] = null }));
    }

    // ── 上游 `normalizes only the exact installation-owned headless bundle tuple` ──

    [Fact]
    public void NormalizesOnlyTheExactInstallationOwnedHeadlessTuple()
    {
        // 早期发行版给 headless 写过三元组（base ＋ web-app ＋ headless），而出厂模板是两条。
        // 精确等于那个三元组时改回模板，其余一概不动。
        var stock = ProfileLayout.ResolveProfileDir("headless", NewRoot());
        ProfileLayout.InitProfile(
            stock,
            ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-web-app", "@deepseek-ai/dsh-headless"]);

        ProfileManifest.NormalizeShippedProfile("headless", stock, ProfileManifest.Read("t", stock));

        Assert.Equal(
            ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-headless"],
            ProfileManifest.Bundles(ProfileManifest.Read("t", stock)));

        // 多一个 bundle 就不再是"安装方拥有的样子"——用户手加的东西绝不能被悄悄改回去。
        var custom = ProfileLayout.ResolveProfileDir("headless", NewRoot());
        ProfileLayout.InitProfile(
            custom,
            ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-web-app", "@deepseek-ai/dsh-headless", "custom-bundle"]);

        ProfileManifest.NormalizeShippedProfile("headless", custom, ProfileManifest.Read("t", custom));

        Assert.Equal(
            ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-web-app", "@deepseek-ai/dsh-headless", "custom-bundle"],
            ProfileManifest.Bundles(ProfileManifest.Read("t", custom)));
    }

    [Fact]
    public void LeavesAProfileWithoutShippedTemplateUntouched()
    {
        // `acp` 有模板但没有"安装方拥有的元组"，所以哪怕它恰好是 acp 模板的样子也不该被改写；
        // 一个名字没模板的 profile 更不该被碰。两种情况都得判：`name` 查表失败与模板查得到
        // 但元组查不到是两条不同的早退。
        var acp = ProfileLayout.ResolveProfileDir("acp", NewRoot());
        ProfileLayout.InitProfile(acp, ["@deepseek-ai/dsh-base"]);
        ProfileManifest.NormalizeShippedProfile("acp", acp, ProfileManifest.Read("t", acp));
        Assert.Equal(["@deepseek-ai/dsh-base"], ProfileManifest.Bundles(ProfileManifest.Read("t", acp)));

        var custom = ProfileLayout.ResolveProfileDir("custom", NewRoot());
        ProfileLayout.InitProfile(custom, ["@deepseek-ai/dsh-base"]);
        ProfileManifest.NormalizeShippedProfile("custom", custom, ProfileManifest.Read("t", custom));
        Assert.Equal(["@deepseek-ai/dsh-base"], ProfileManifest.Bundles(ProfileManifest.Read("t", custom)));
    }

    // ── 上游 `removes a retired bundle from an application-owned profile` ──────

    [Fact]
    public void RemovesARetiredBundleAndKeepsTheRestOfTheManifest()
    {
        var dir = Path.Join(NewRoot(), "app-profile");
        ProfileLayout.InitProfile(
            dir,
            ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-experimental-schedule-bundle", "custom-bundle"]);

        var manifest = ProfileManifest.Read("t", dir);
        var withDependencies = new Dictionary<string, object?>(manifest, StringComparer.Ordinal)
        {
            ["dependencies"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["custom-bundle"] = "^1.0.0" },
        };
        ProfileManifest.Write(dir, withDependencies);

        ProfileManifest.DropRetiredBundles(dir, ProfileManifest.Read("t", dir));

        var after = ProfileManifest.Read("t", dir);
        Assert.Equal(["@deepseek-ai/dsh-base", "custom-bundle"], ProfileManifest.Bundles(after));

        // 其余字段原样留着（上游 `toMatchObject({ dependencies: ... })`）。
        var dependencies = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(after["dependencies"]);
        Assert.Equal("^1.0.0", dependencies["custom-bundle"]);
        Assert.True(
            File.ReadAllText(Path.Join(dir, ProfileLayout.ManifestFileName)).Contains(
                "\"dependencies\": {\n    \"custom-bundle\": \"^1.0.0\"\n  },",
                StringComparison.Ordinal),
            "dependencies 那一段被改写了");
    }

    [Fact]
    public void DoesNotRewriteTheManifestWhenNoRetiredBundleIsListed()
    {
        // "删到了才写回"是可观测的：没删到就不该碰文件（mtime 与内容都不变）。
        // 判据落在**返回的是不是入参那一份**上——上游 `if (kept.length === bundles.length) return manifest`。
        var dir = ProfileLayout.ResolveProfileDir("demo", NewRoot());
        ProfileLayout.InitProfile(dir, ["@deepseek-ai/dsh-base"]);
        var manifest = ProfileManifest.Read("t", dir);

        var result = ProfileManifest.DropRetiredBundles(dir, manifest);

        Assert.Same(manifest, result);
    }

    // ── 上游通过 `applies a dsh.bundle.patch list in order` 覆盖的部分 ─────────

    [Fact]
    public void ReadsABundlePatchDeclarationAsOneFileOrAnOrderedList()
    {
        var single = new Dictionary<string, object?>(StringComparer.Ordinal) { ["patch"] = "./cordis.patch.yml" };
        Assert.Equal(["./cordis.patch.yml"], ProfileManifest.BundlePatchFiles(single));

        var list = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["patch"] = new List<object?> { "./first.patch.yml", "./layers/second.patch.yml" },
        };
        Assert.Equal(["./first.patch.yml", "./layers/second.patch.yml"], ProfileManifest.BundlePatchFiles(list));

        // 路径相对**包目录**拼，顺序不变；`./` 被吃掉（上游是 Node 的 `join`，不是字符串拼接）。
        // ⚠️ 这里的期望值必须**独立**写出来：§146 之前它是 `Path.Join("pkg", "./first.patch.yml")`，
        // 与实现同一个表达式 ⇒ 实现错成"不归一化"时断言照样绿（`C189`）。
        var packageDir = NewRoot();
        Assert.Equal(
            [Path.Join(packageDir, "first.patch.yml"), Path.Join(packageDir, "layers", "second.patch.yml")],
            ProfileManifest.BundlePatchPaths(packageDir, list));

        // 相对基目录直接拒收：真实调用点上的 packageDir 永远来自"解析到的包目录"。
        Assert.Throws<ArgumentException>(() => ProfileManifest.BundlePatchPaths("pkg", list));

        // 上游那条 `broken` 夹具：`patch: [1]` 只该让这个 bundle 被跳过（消息逐字对上）。
        var broken = new Dictionary<string, object?>(StringComparer.Ordinal) { ["patch"] = new List<object?> { 1L } };
        var error = Assert.Throws<InvalidOperationException>(() => ProfileManifest.BundlePatchFiles(broken));
        Assert.True(
            error.Message == "dsh.bundle.patch must be a file path or a list of file paths",
            "错误文本与上游不同：" + error.Message);

        // 缺席也是同一条错误：`typeof undefined === 'string'` 为假，落到下面的 Array.isArray 分支。
        var absent = new Dictionary<string, object?>(StringComparer.Ordinal);
        Assert.Throws<InvalidOperationException>(() => ProfileManifest.BundlePatchFiles(absent));
    }
}
