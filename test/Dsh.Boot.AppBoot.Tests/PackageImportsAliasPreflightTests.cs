namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Config;
using Dsh.Loader;

/// <summary>
/// 差异账 <c>C198</c> 的入口判据：<c>#</c> 包内导入在兼容性准入里只「没有意见」，
/// 不拒收、不报错、也不去问包表（上游 <c>manifestOf</c> 第一步的 <c>resolvePluginResource</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么判据必须装一份包表回调。</b> 探针实测：<c>manifests</c> 为 <see langword="null"/>
/// 时，<c>#alias</c> 既不是裸包名（<c>PackageNames.BarePackageName</c> 给 <see langword="null"/>）、
/// 也不是路径形状（<c>IsPathShaped</c> 给 <see langword="false"/>），于是**删掉整个
/// <c>name.StartsWith('#')</c> 分支也照样一路落到「没有清单可判」**——那一支在磁盘走查
/// 的世界里是结构恒真的，一条断言也红不了。只有装了包表，<c>#</c> 分支才挡在
/// <c>manifests(name, parentUrl)</c> 之前，分支的存在与位置才有可观察的后果。
/// 这就是 §198「换落点」在这里的具体形状，也是「单元判据 ≠ 入口判据」的又一格：
/// <c>CompatibilityPreflightTests.cs:629</c> 的 <c>[InlineData("#alias", null)]</c>
/// 只判 <c>BarePackageName</c> 的返回值，<c>PrepareProfileEntries</c>／
/// <c>PrepareProfilePatches</c> 两条真入口里 <c>ManifestOf</c> 的 <c>#</c> 分支零命中。
/// </para>
/// <para>
/// <b>三条判据各钉一个观察点。</b> T1 钉「包表回调的调用面」：五档名字逐位对比
/// （两个 <c>#</c> 开头、一个 <c>#</c> 在中间、一个裸包名、一个带协议说明符），
/// 回调收到的名字与基准逐位相等、两个 <c>#</c> 行连对象引用都不换。T2 钉
/// <c>PrepareProfilePatches</c> 这条**另一条公开入口**：它先经 <c>EntryPatcher.Apply</c>
/// 合成行、再把整棵树交给准入，<c>#</c> 名必须在合成之后仍拿到同一个「没有意见」。
/// T3 钉「方向」：让包表回调**抛**（上游 <c>resolvePluginResource</c> 解析失败的形状），
/// 并让组子行递归走到同一个 <c>ManifestOf</c>；<c>#</c> 名不许被 <c>Denial</c> 的
/// <c>catch</c> 兜成「its declared dsh requirements cannot be validated」而拒收。
/// </para>
/// <para>
/// <b>否定断言一律配成功路径正对照。</b> 三条里都有普通裸包名被真拒收、回调被真调用、
/// 诊断被真写出；否则「整条准入被废掉」也会全绿。回调对任何名字返回的是一份
/// <c>peerDependencies</c> 不满足的清单，或干脆抛异常——两种都让「问过」与「没问过」
/// 在结果上分得开。
/// </para>
/// <para>
/// <b>形状差写明等价物、不新增号。</b> 上游会把 <c>#alias</c> 用 Node ESM 的
/// <c>imports</c> 字段解成一个**文件路径**，再拿那个路径去问包表 / 走目录走查，
/// 于是「一条被拒插件经包内别名到达」会被判出来。本仓没有模块解析器（<c>C022</c>），
/// 只能选「没有意见」：少判，但不会把所有 <c>#</c> 行默认拒收。本片只收口
/// **行为判据欠账**，<c>C198</c> 保持 <c>gap</c>；<c>isBuiltin</c> 那半是已接受的差，
/// 不在这一片里改写。
/// </para>
/// </remarks>
public sealed class PackageImportsAliasPreflightTests : TempRoots
{
    private const string Runtime = "1.2.3";
    private const string UnmetPeer = "^9.0.0";

    /// <summary>T1：<c>#</c> 名不进包表查询，五档逐位对比。</summary>
    [Fact]
    public void APackageImportsAliasNeverReachesTheManifestLookup()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin", peer: UnmetPeer);
        var manifest = Path.Join(dir, "node_modules", "denied-plugin", "package.json");

        var called = new List<(string Name, string? Parent)>();
        var written = new List<string>();
        PackageManifestLookup lookup = (name, parent) =>
        {
            called.Add((name, parent));
            return manifest;
        };

        var input = new List<EntryOptions>
        {
            Row("alias", "#alias"),
            Row("sub", "#internal/sub"),
            Row("midhash", "plugin#alias"),
            Row("bare", "bare-plugin"),
            Row("builtin", "node:fs"),
        };

        var rows = CompatibilityPreflight.PrepareProfileEntries(
            ProfileIn(dir), input, BaseUrl(dir), manifests: lookup, write: written.Add);

        // 逐位相等，不是「两行都没被禁」这种可以靠恒真蒙过去的断言。
        Assert.Equal(
            new bool?[] { null, null, true, true, true },
            rows.Select(row => row.Disabled).ToArray());

        // 分支在包表查询之前：两个 # 开头的名字一次都没被问到；
        // # 在中间的、裸包名、带协议说明符三种都要照旧被问到（正对照）。
        Assert.Equal(
            new[] { "plugin#alias", "bare-plugin", "node:fs" },
            called.Select(call => call.Name).ToArray());
        Assert.All(called, call => Assert.Equal(BaseUrl(dir), call.Parent));

        Assert.True(
            ReferenceEquals(rows[0], input[0]) && ReferenceEquals(rows[1], input[1]),
            "a row with no opinion must come back as the caller's own object");

        var diagnostics = string.Join("\n", written);
        Assert.Contains("row \"midhash\"", diagnostics);
        Assert.Contains("row \"bare\"", diagnostics);
        Assert.Contains("row \"builtin\"", diagnostics);
        Assert.DoesNotContain("row \"alias\"", diagnostics);
        Assert.DoesNotContain("row \"sub\"", diagnostics);
    }

    /// <summary>T2：补丁合成之后走的是同一条准入链。</summary>
    [Fact]
    public void ComposedPatchesKeepTheAliasAndStillDenyABareName()
    {
        var dir = NewRoot();
        WritePlugin(dir, "denied-plugin", peer: UnmetPeer);
        var manifest = Path.Join(dir, "node_modules", "denied-plugin", "package.json");

        var called = new List<string>();
        var written = new List<string>();
        PackageManifestLookup lookup = (name, _) =>
        {
            called.Add(name);
            return manifest;
        };

        var patches = CompatibilityPreflight.PrepareProfilePatches(
            ProfileIn(dir),
            [new PatchOptions { Insert = [Row("alias", "#alias"), Row("bare", "bare-plugin")] }],
            BaseUrl(dir), manifests: lookup, write: written.Add);

        var patch = Assert.Single(patches);
        Assert.True(patch.Id is null && patch.Name is null, "the composition is one root insertion patch");
        var inserted = Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(patch.Insert);
        Assert.True(inserted.Count == 2, $"exactly two composed rows expected, got {inserted.Count}");
        Assert.Equal("#alias", inserted[0].Name);
        Assert.Equal("bare-plugin", inserted[1].Name);
        Assert.Equal(
            new bool?[] { null, true },
            inserted.Select(row => row.Disabled).ToArray());

        Assert.Equal(new[] { "bare-plugin" }, called.ToArray());

        var diagnostics = string.Join("\n", written);
        Assert.Contains("row \"bare\"", diagnostics);
        Assert.DoesNotContain("row \"alias\"", diagnostics);
    }

    /// <summary>T3：包表会抛时，<c>#</c> 名也不许被兜成拒收；组子行递归同形。</summary>
    [Fact]
    public void AFailingLookupNeverTurnsAnAliasIntoADenial()
    {
        var dir = NewRoot();

        var called = new List<string>();
        var written = new List<string>();
        PackageManifestLookup lookup = (name, _) =>
        {
            called.Add(name);
            throw new InvalidOperationException("alias resolution failed");
        };

        var input = new List<EntryOptions>
        {
            Row("alias", "#alias"),
            Row("sub", "#internal/sub"),
            Row("bare", "bare-plugin"),
            Row("group", "cordis:group") with
            {
                Group = true,
                Config = new List<EntryOptions> { Row("childAlias", "#alias"), Row("childBare", "bare-plugin") },
            },
        };

        var rows = CompatibilityPreflight.PrepareProfileEntries(
            ProfileIn(dir), input, BaseUrl(dir), manifests: lookup, write: written.Add);

        Assert.Equal(
            new bool?[] { null, null, true, null },
            rows.Select(row => row.Disabled).ToArray());
        Assert.True(
            ReferenceEquals(rows[0], input[0]) && ReferenceEquals(rows[1], input[1]),
            "a failing lookup must not rewrite an alias row it never asked about");

        var children = Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(rows[3].Config);
        Assert.True(children.Count == 2, $"exactly two group children expected, got {children.Count}");
        Assert.Equal(
            new bool?[] { null, true },
            children.Select(row => row.Disabled).ToArray());

        // 顶层与组子行各问一次，只有普通裸包名被问到（正对照：回调真的会抛）。
        Assert.Equal(new[] { "bare-plugin", "bare-plugin" }, called.ToArray());

        var diagnostics = string.Join("\n", written);
        Assert.Contains(
            "row \"bare\": its declared dsh requirements cannot be validated: alias resolution failed",
            diagnostics);
        Assert.Contains(
            "row \"childBare\": its declared dsh requirements cannot be validated: alias resolution failed",
            diagnostics);
        Assert.DoesNotContain("row \"alias\"", diagnostics);
        Assert.DoesNotContain("row \"sub\"", diagnostics);
        Assert.DoesNotContain("row \"childAlias\"", diagnostics);
        Assert.True(written.Count == 2, $"exactly two denials expected, got {written.Count}");
    }

    /// <summary>夹具里的 profile 事实。</summary>
    private static ProfileContext ProfileIn(string dir) => new()
    {
        Name = "alias-preflight",
        Dir = dir,
        PatchPath = Path.Join(dir, "cordis.patch.yml"),
        InstallAnchor = Path.Join(dir, "package.json"),
        Cwd = dir,
        Home = dir,
        StartedBundles = [],
        Overlays = [],
        RuntimeVersion = Runtime,
    };

    /// <summary>一棵树的解析基准。</summary>
    private static string BaseUrl(string dir) => CompatibilityPreflight.FileUrlOf(dir) + "/";

    /// <summary>造一行。</summary>
    private static EntryOptions Row(string id, string name) => new() { Id = id, Name = name };

    /// <summary>造一个装好的、声明了不满足的 peer 要求的插件。</summary>
    private static void WritePlugin(string dir, string name, string? peer)
    {
        var packageDir = Path.Join(dir, "node_modules", name);
        Directory.CreateDirectory(packageDir);
        var peers = peer is null
            ? string.Empty
            : $",\"peerDependencies\":{{\"@deepseek-ai/dsh-test\":\"{peer}\"}}";
        File.WriteAllText(
            Path.Join(packageDir, "package.json"),
            $"{{\"name\":\"{name}\",\"version\":\"1.0.0\",\"type\":\"module\"{peers}}}");
        File.WriteAllText(Path.Join(packageDir, "index.mjs"), "export function apply() { }\n");
    }
}
