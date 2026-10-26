namespace Dsh.Boot.AppBoot.Tests;

/// <summary><see cref="ProfileLayout"/>：目录解析与初始化。</summary>
/// <remarks>
/// 上游 <c>profile.spec.ts</c> 的 <c>describe('resolveProfileDir')</c> 与 <c>describe('initProfile')</c>
/// 各一条 <c>it</c>，逐句对上。
/// </remarks>
public sealed class ProfileLayoutTests : TempRoots
{
    // ── 上游 `resolveProfileDir` 那一条 ─────────────────────────────────────────

    [Fact]
    public void JoinsTheHomeAndRejectsTraversalShapedNames()
    {
        var home = NewRoot();

        Assert.True(
            ProfileLayout.ResolveProfileDir("tui", home) == Path.Join(home, "profiles", "tui"),
            "profile 目录必须是 <home>/profiles/<name>");

        // 上游的五个坏名字逐字照抄。**`node_modules` 也在里面**：Node 保留那个名字做依赖查找，
        // 一个叫 node_modules 的 profile 会把整个解析器搞乱。
        foreach (var bad in new[] { "", ".", "..", "a/b", "a\\b" })
        {
            var error = Assert.Throws<InvalidOperationException>(
                () => ProfileLayout.ResolveProfileDir(bad, home));
            Assert.Contains("invalid profile name", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RejectsNodeModulesBecauseNodeReservesThatName()
    {
        // 上游的那个判断在同一个 if 里，测试没有单独点它；但它是**唯一一条不靠"穿透"成立的**
        // 拒绝理由，被删掉不会有别的用例红——所以单独判一次。
        var error = Assert.Throws<InvalidOperationException>(
            () => ProfileLayout.ResolveProfileDir("node_modules", NewRoot()));
        Assert.Contains("invalid profile name", error.Message, StringComparison.Ordinal);
    }

    // ── 上游 `initProfile` 那一条 ──────────────────────────────────────────────

    [Fact]
    public void CreatesManifestUserPatchLayerAndPnpmWorkspaceOnceNeverOverwriting()
    {
        var home = NewRoot();
        var dir = ProfileLayout.ResolveProfileDir("tui", home);

        ProfileLayout.InitProfile(dir, ["@deepseek-ai/dsh-base"]);

        var manifest = ProfileManifest.Read("t", dir);
        Assert.Equal(["@deepseek-ai/dsh-base"], ProfileManifest.Bundles(manifest));
        Assert.Contains("[]", File.ReadAllText(Path.Join(dir, ProfileLayout.PatchFileName)), StringComparison.Ordinal);
        Assert.Contains(
            "nodeLinker: hoisted",
            File.ReadAllText(Path.Join(dir, ProfileLayout.WorkspaceFileName)),
            StringComparison.Ordinal);

        // 用户的改动留存：重跑 init 不覆盖。
        File.WriteAllText(Path.Join(dir, ProfileLayout.PatchFileName), "- id: x\n  config: {}\n");
        ProfileLayout.InitProfile(dir, ["other"]);

        Assert.Equal(["@deepseek-ai/dsh-base"], ProfileManifest.Bundles(ProfileManifest.Read("t", dir)));
        Assert.Contains(
            "- id: x",
            File.ReadAllText(Path.Join(dir, ProfileLayout.PatchFileName)),
            StringComparison.Ordinal);
    }

    [Fact]
    public void WritesTheManifestByteForByteLikeStringifyWithTwoSpaces()
    {
        // **字节级**判据，不是"读回来能读出去"：上游 `JSON.stringify(manifest, undefined, 2) + '\n'`。
        // 缩进宽度与末尾换行是这个文件在版本控制里的 diff 长什么样的一部分；
        // 键序（name / private / dependencies / dsh）也是——上游写的是对象字面量。
        // ⚠️ 这条同时钉住 `C180`：清单是纯 ASCII 时逐字节相同（非 ASCII 的差异在别处登记）。
        var dir = ProfileLayout.ResolveProfileDir("tui", NewRoot());

        ProfileLayout.InitProfile(dir, ["@deepseek-ai/dsh-base"]);

        var expected =
            "{\n"
            + "  \"name\": \"dsh-profile-tui\",\n"
            + "  \"private\": true,\n"
            + "  \"dependencies\": {},\n"
            + "  \"dsh\": {\n"
            + "    \"profile\": {\n"
            + "      \"bundles\": [\n"
            + "        \"@deepseek-ai/dsh-base\"\n"
            + "      ]\n"
            + "    }\n"
            + "  }\n"
            + "}\n";

        var actual = File.ReadAllText(Path.Join(dir, ProfileLayout.ManifestFileName));

        Assert.True(
            actual == expected,
            "manifest 的字节与 JSON.stringify(…, 2) + 换行 不同。实际：\n" + actual.Replace("\r", "\\r", StringComparison.Ordinal));
    }

    [Fact]
    public void NamesTheManifestAfterTheLastSegmentEvenWithATrailingSeparator()
    {
        // `basename` 先削尾部分隔符再取最后一段。`Path.GetFileName` 不削：它对
        // `"<dir>/"` 返回空串，于是清单名字会变成 `"dsh-profile-"`。
        // 上游这里没有能红的判据（`resolveProfileDir` 拼出来的路径不带尾分隔符），
        // 但 `loadProfileDirectory` 会把调用方给的任意目录传进来——所以单独钉一条。
        var parent = NewRoot();
        var dir = Path.Join(parent, "tui") + Path.DirectorySeparatorChar;

        ProfileLayout.InitProfile(dir, []);

        var text = File.ReadAllText(Path.Join(parent, "tui", ProfileLayout.ManifestFileName));
        Assert.Contains("\"name\": \"dsh-profile-tui\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void WritesThePatchAndWorkspaceTemplatesVerbatim()    {
        // 两个模板是**给人读的**：补丁层那三行注释解释了这个文件该怎么写。
        // 模板漂了不会让任何功能坏掉，所以只能靠字节判据守。
        var dir = ProfileLayout.ResolveProfileDir("tui", NewRoot());

        ProfileLayout.InitProfile(dir, []);

        var patch =
            "# Your patch layer for this dsh profile, applied after every bundle layer:\n"
            + "# a top-level YAML array of loader patch entries (id-targeted config\n"
            + "# overrides, disables, and insert lists; `!!js` expressions allowed).\n"
            + "[]\n";
        var workspace = "packages:\n  - .\n\nnodeLinker: hoisted\nautoInstallPeers: false\n";

        Assert.True(File.ReadAllText(Path.Join(dir, ProfileLayout.PatchFileName)) == patch, "补丁层模板不同");
        Assert.True(
            File.ReadAllText(Path.Join(dir, ProfileLayout.WorkspaceFileName)) == workspace,
            "pnpm-workspace 模板不同");
    }

    [Fact]
    public void ShipsTheFiveTemplatesFromUpstream()
    {
        // 上游那条 `auto-initializes only shipped templates` 里断言了其中三个模板的内容。
        // 五个全判，顺序也判——`PROFILE_TEMPLATES` 是"哪些名字可以自动初始化"的唯一来源。
        Assert.Equal(
            ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-acp-app"],
            ProfileLayout.Templates["acp"]);
        Assert.Equal(
            ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-web-app"],
            ProfileLayout.Templates["web"]);
        Assert.Equal(
            ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-headless"],
            ProfileLayout.Templates["headless"]);
        Assert.Equal(
            ["@deepseek-ai/dsh-base", "@deepseek-ai/dsh-sdk-app"],
            ProfileLayout.Templates["sdk"]);
        Assert.Equal(["@deepseek-ai/dsh-sdk-minimal"], ProfileLayout.Templates["sdk-minimal"]);
        Assert.Equal(["@deepseek-ai/dsh-base"], ProfileLayout.DefaultBundles);
    }
}
