namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Config;
using Dsh.Semver;

/// <summary>
/// <see cref="PluginCompatibility"/>：上游 <c>tests/plugin-compatibility.spec.ts</c> 225 行 / 14 条 <c>it</c>
/// （其中 5 条是 <c>it.each</c>，展开成 41 次执行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>哪几条在这里换了形状，为什么。</b>
/// </para>
/// <list type="bullet">
///   <item>
///     <b>「reads the exact version with a string path…」</b>：上游那条的一半在判
///     "`readFileSync` 收到的是字符串路径而不是 URL"（可执行文件的虚拟 FS 会拦截字符串路径）。
///     本仓的参数类型就是 <see cref="string"/>，这个缺陷不可表达；留下的是另一半——
///     **版本号原样返回、不被规范化**（<c>0.1.7-alpha.1</c> 出来还是 <c>0.1.7-alpha.1</c>），
///     以及"读的就是调用方给的那份文件"。路径从哪来由调用方决定（见 <see cref="PluginCompatibility.ReadRuntimeVersion"/>）。
///   </item>
///   <item>
///     <b>「ignores inherited peer declarations…」与「does not accept inherited exemptions…」</b>：
///     这两条判的是原型链（<c>Object.create</c>）。C# 的字典没有继承来的成员，这两条
///     在这里**不可表达**，写一条"恒真"的用例只会变成假绿。它们挡的那件事在本仓由
///     <c>ObjectOf</c> 的"必须是字典"与名字过滤承担，对应用例是下面那些。
///   </item>
///   <item>
///     <b><c>undefined</c></b>：JSON 里没有 <c>undefined</c>，C# 也没有。上游
///     <c>{ [field]: undefined }</c> 与"键缺席"在这里合并成"键缺席"，判定结果相同（都抛）。
///     唯一受影响的是诊断尾巴（<c>null</c> 对 <c>undefined</c>），见
///     <see cref="PluginCompatibility.ReadRuntimeVersion"/> 的 <c>Missing</c> 哨兵。
///   </item>
/// </list>
/// </remarks>
public sealed class PluginCompatibilityTests : TempRoots
{
    private const string Runtime = "0.1.7-alpha.1";

    // ── 上游 `describe('dsh runtime version')` ──────────────────────────────────

    [Fact]
    public void ReadsTheExactVersionOutOfAManifestFile()
    {
        // 版本号**原样**返回：`0.1.7-alpha.1` 不能被规范化成 `0.1.7-alpha.1+build` 之类，
        // 也不能被 trim 掉什么——豁免就是拿这个串逐字比。
        var dir = NewRoot();
        var path = Path.Join(dir, "package.json");
        File.WriteAllText(path, """{"name":"@deepseek-ai/dsh-app-boot","version":"0.1.7-alpha.1+build.9"}""");

        var version = PluginCompatibility.ReadRuntimeVersion(path);

        Assert.True(version == "0.1.7-alpha.1+build.9", $"实际读回 {version}");
        Assert.NotNull(SemVer.TryParse(version));

        // 同一份文件换个位置（相对路径 / 带 `..` 的路径）读到的还是同一份：
        // 这个函数**不解析**路径，交给文件系统。
        var nested = Directory.CreateDirectory(Path.Join(dir, "a", "b")).FullName;
        Assert.True(PluginCompatibility.ReadRuntimeVersion(Path.Join(nested, "..", "..", "package.json")) == version);
    }

    [Fact]
    public void RejectsAnInvalidOrAbsentPackageVersion()
    {
        // 五种坏版本，五种都在同一个岔口被挡下：`0.1` 不合法、`not-semver` 不合法。
        (string Key, object? Value)[][] manifests =
        [
            [],
            [("version", null)],
            [("version", 1L)],
            [("version", "")],
            [("version", "not-semver")],
        ];

        foreach (var fields in manifests)
        {
            var path = WriteManifest(fields);
            var error = Assert.Throws<InvalidOperationException>(() => PluginCompatibility.ReadRuntimeVersion(path));
            Assert.Contains("Invalid dsh runtime version", error.Message, StringComparison.Ordinal);
        }

        // 版本号在，但带着前导空格：`semver.valid` 会 trim 之后接受它，所以这里**不**抛。
        // 这条是反面对照——没有它，"凡是带空白的都抛"也能让上面五条全绿。
        Assert.True(PluginCompatibility.ReadRuntimeVersion(WriteManifest([("version", " 0.1.7 ")])) == " 0.1.7 ");
    }

    [Fact]
    public void RejectsNonObjectPackageJson()
    {
        foreach (var contents in new[] { "null", "[]", "1", "\"text\"" })
        {
            var path = Path.Join(NewRoot(), "package.json");
            File.WriteAllText(path, contents);
            var error = Assert.Throws<InvalidOperationException>(() => PluginCompatibility.ReadRuntimeVersion(path));
            Assert.Contains("app-boot package.json must be an object", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PropagatesMalformedJsonAndReadFailures()
    {
        // 坏 JSON：上游让 JSON.parse 的 SyntaxError 原样冒出去，本仓是 FormatException。
        var path = Path.Join(NewRoot(), "package.json");
        File.WriteAllText(path, "{");
        Assert.Throws<FormatException>(() => PluginCompatibility.ReadRuntimeVersion(path));

        // 读不到：同样原样冒出去（不包一层 "failed to read ..."）。
        var missing = Path.Join(NewRoot(), "package.json");
        Assert.ThrowsAny<IOException>(() => PluginCompatibility.ReadRuntimeVersion(missing));
    }

    // ── 上游 `describe('plugin compatibility')` ─────────────────────────────────

    [Fact]
    public void NeedsNoIdentityWhenNothingIsUnmet()
    {
        // 空清单：没有要求，也就没有东西要报，因此**不需要** name/version。
        Assert.Null(PluginCompatibility.Evaluate(new Dictionary<string, object?>(StringComparer.Ordinal), null, Runtime));

        // 唯一那条 peer 恰好等于运行时版本本身（取自文件，不是手抄的字面量）。
        var installed = PluginCompatibility.ReadRuntimeVersion(WriteManifest([("version", Runtime)]));
        Assert.Null(Check(Peers(("@deepseek-ai/dsh", installed))));

        Assert.Null(Check(Peers()));
    }

    [Fact]
    public void IncludesPrereleasesInSupportedSemverRanges()
    {
        // `*` 与 `^0.1.0` 之所以能匹配一个**预发布**运行时，全靠 `includePrerelease`。
        // 默认那一档（预发布只匹配同 version tuple）在这里会把其中好几条判成不满足。
        string[] ranges =
        [
            "*", "^0.1.0", "~0.1.0", ">=0.1.0 <0.2.0", "0.1.x", "0.1.0 - 0.1.9", "^0.2.0 || ^0.1.0", Runtime,
        ];

        foreach (var range in ranges)
        {
            Assert.True(
                Check(Peers(("@deepseek-ai/dsh", range), ("@deepseek-ai/dsh-session", range))) is null,
                $"范围 {range} 应当满足 {Runtime}");
        }
    }

    [Fact]
    public void UsesTheSourceRuntimeForWorkspaceProtocols()
    {
        foreach (var range in new[] { "workspace:^", "workspace:~", "workspace:*" })
        {
            Assert.True(Check(Peers(("@deepseek-ai/dsh-session", range))) is null, $"{range} 应当按运行时自身判");
        }

        // 对照组：**只有**这三个值有这个含义。`workspace:>=0.2.0` 是一个非法范围 → 不满足。
        Assert.NotNull(Check(Peers(("@deepseek-ai/dsh-session", "workspace:>=0.2.0"))));
    }

    [Fact]
    public void ReturnsOnlyTheMismatchesInDeclarationOrder()
    {
        var issue = Check(Peers(
            ("@deepseek-ai/dsh", "^0.1.0"),
            ("@deepseek-ai/dsh-session", ">=0.2.0"),
            ("@deepseek-ai/dsh-tools", "<0.1.0"),
            ("@deepseek-ai/cordis", "^99.0.0")));

        Assert.NotNull(issue);
        Assert.True(issue.Name == "@example/plugin");
        Assert.True(issue.Version == "2.0.0");
        Assert.True(issue.RuntimeVersion == Runtime);
        Assert.False(issue.Exempted);

        // `dsh` 满足 → 不列；`cordis` 不是 dsh 包 → 不列；剩下两条**按声明顺序**。
        Assert.Equal(
            ["@deepseek-ai/dsh-session", "@deepseek-ai/dsh-tools"],
            issue.Requirements.Keys);
        Assert.True(issue.Requirements["@deepseek-ai/dsh-session"] == ">=0.2.0");
        Assert.True(issue.Requirements["@deepseek-ai/dsh-tools"] == "<0.1.0");
    }

    [Fact]
    public void FailsClosedForAnIncompatibleOrMalformedRange()
    {
        // `<0.1.0` 不满足一个预发布版本是 semver 的事；`''` / `' '` 不满足是**这一层**的事
        // （semver 把空串当 `*`，`*` 什么都满足）。两类放在同一张表里，正是为了让"空范围"
        // 不能靠 semver 的宽容混过去。
        string[] ranges = ["^0.2.0", ">=0.1.7", "broken", "", " ", "workspace:>=0.2.0", "file:../dsh", "npm:dsh@*"];

        foreach (var range in ranges)
        {
            var issue = Check(Peers(("@deepseek-ai/dsh", range)));
            Assert.True(issue is not null, $"范围 {range} 应当判不满足");
            Assert.Equal(new[] { range }, issue!.Requirements.Values);
        }
    }

    [Fact]
    public void IgnoresUnrelatedNamesAndDependencyFields()
    {
        var issue = Check(Peers(
            ("@deepseek-ai/cordis", "broken"),
            ("@deepseek-ai/cordis-plugin-loader", "^99"),
            ("@other/dsh", "^99"),
            ("@deepseek-ai/dshx", "^99"),
            ("dsh", "^99"),
            ("constructor", "^99"),
            ("hasOwnProperty", "^99"),
            ("__proto__", "^99")));

        Assert.Null(issue);

        // `dependencies` 不是 `peerDependencies`：一个写着 `^99` 的普通依赖不影响兼容性判定。
        var dependencies = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["dependencies"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["@deepseek-ai/dsh"] = "^99" },
        };
        Assert.Null(PluginCompatibility.Evaluate(dependencies, null, Runtime));
    }

    [Fact]
    public void RejectsMalformedPeerDependencies()
    {
        object?[] values = [null, new List<object?>(), "bad", 1L, false];
        foreach (var value in values)
        {
            var manifest = Identity(("peerDependencies", value));
            var error = Assert.Throws<InvalidOperationException>(
                () => PluginCompatibility.Evaluate(manifest, null, Runtime));
            Assert.Contains("peerDependencies must be an object", error.Message, StringComparison.Ordinal);
        }

        // 键缺席与"值是 undefined"合并成同一件事（本仓没有 undefined）。
        Assert.Null(PluginCompatibility.Evaluate(Identity(), null, Runtime));
    }

    [Fact]
    public void RejectsNonStringPeerRanges()
    {
        object?[] values = [null, new List<object?>(), new Dictionary<string, object?>(StringComparer.Ordinal), 1L, false];

        foreach (var name in new[] { "@deepseek-ai/dsh", "@deepseek-ai/cordis" })
        {
            foreach (var value in values)
            {
                // **名字要出现在消息里，而且是 JSON 字面量形式**：过滤发生在类型检查**之后**，
                // 所以连一个无关的 cordis 包写了非字符串范围也要报错。
                var error = Assert.Throws<InvalidOperationException>(() => Check(Peers((name, value))));
                Assert.Contains(
                    $"peerDependencies[{JsJsonText.Quote(name)}] must be a string",
                    error.Message,
                    StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void RequiresIdentityOnAMismatch()
    {
        object?[] values = [null, "", " ", 3L];

        foreach (var field in new[] { "name", "version" })
        {
            foreach (var value in values)
            {
                var manifest = Identity(("peerDependencies", FailingPeers()));
                manifest[field] = value;
                var error = Assert.Throws<InvalidOperationException>(
                    () => PluginCompatibility.Evaluate(manifest, null, Runtime));
                Assert.Contains($"Plugin manifest {field} must be a non-empty string", error.Message, StringComparison.Ordinal);
            }

            // 缺这个键也一样。
            var missing = Identity(("peerDependencies", FailingPeers()));
            missing.Remove(field);
            Assert.Throws<InvalidOperationException>(() => PluginCompatibility.Evaluate(missing, null, Runtime));
        }
    }

    [Fact]
    public void RejectsAnInvalidExplicitRuntimeEvenWithoutPeers()
    {
        // **校验运行时版本发生在校验清单之前**：一个空清单 ＋ 一个坏版本，抛的是版本那句。
        var error = Assert.Throws<InvalidOperationException>(
            () => PluginCompatibility.Evaluate(new Dictionary<string, object?>(StringComparer.Ordinal), null, "invalid"));
        Assert.Contains("Invalid dsh runtime version", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsNonObjectManifests()
    {
        foreach (var manifest in new object?[] { null, new List<object?>(), "bad", 1L })
        {
            var error = Assert.Throws<InvalidOperationException>(
                () => PluginCompatibility.Evaluate(manifest, null, Runtime));
            Assert.Contains("Plugin manifest must be an object", error.Message, StringComparison.Ordinal);
        }
    }

    // ── 上游 `describe('engines.dsh')` ──────────────────────────────────────────

    [Fact]
    public void EnginesDecidesAloneWhenSatisfiedIgnoringFailingPeers()
    {
        foreach (var range in new[] { "^0.1.0", ">=0.1.7-alpha.0", "0.1.x", Runtime })
        {
            Assert.True(Engines(range, FailingPeers()) is null, $"engines.dsh {range} 满足，peers 不该参与");
        }
    }

    [Fact]
    public void EnginesDecidesAloneWhenUnsatisfiedIgnoringPassingPeers()
    {
        var issue = Engines("^0.2.0", PassingPeers());

        Assert.NotNull(issue);
        Assert.True(issue.Name == "@example/plugin");
        Assert.Equal(["engines.dsh"], issue.Requirements.Keys);
        Assert.True(issue.Requirements["engines.dsh"] == "^0.2.0");
        Assert.False(issue.Exempted);

        // 上下文里那条 peers 是满足的，但它**没有**把这次不兼容救回来：
        // 把 peers 换成"全满足"的 `*`，结果里仍然只有 engines.dsh 这一条。
        Assert.Equal(["engines.dsh"], issue.Requirements.Keys);
        Assert.True(issue.Requirements["engines.dsh"] == "^0.2.0");
    }

    [Fact]
    public void EnginesTreatsEmptyAndWorkspaceRangesAsUnmet()
    {
        // `workspace:^` 在 engines.dsh 里**不是**"当前运行时"——那条规则只对 peer 生效。
        // 一个在 engines 里写 workspace 协议的插件，本仓判它不满足（上游 `semver.satisfies` 对它是 false）。
        foreach (var range in new[] { "", " ", "broken", "workspace:^", "workspace:*", "workspace:~" })
        {
            var issue = Engines(range, PassingPeers());
            Assert.True(issue is not null, $"engines.dsh {range} 应当不满足");
            Assert.Equal(new[] { range }, issue!.Requirements.Values);
        }
    }

    [Fact]
    public void RejectsMalformedEngines()
    {
        foreach (var value in new object?[] { null, new List<object?>(), "bad", 1L, false })
        {
            var error = Assert.Throws<InvalidOperationException>(
                () => PluginCompatibility.Evaluate(Identity(("engines", value)), null, Runtime));
            Assert.Contains("Plugin manifest engines must be an object", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RejectsANonStringEnginesDsh()
    {
        foreach (var value in new object?[] { null, new List<object?>(), new Dictionary<string, object?>(StringComparer.Ordinal), 1L, false })
        {
            var error = Assert.Throws<InvalidOperationException>(
                () => PluginCompatibility.Evaluate(Identity(("engines", EnginesMap(value)), ("peerDependencies", PassingPeers())), null, Runtime));
            Assert.Contains("Plugin manifest engines.dsh must be a string", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void FallsBackToPeersWithoutAnOwnEnginesDsh()
    {
        // `engines` 存在但没有 dsh 成员（含只有 node 的那种）→ 回到 peer 判定。
        Dictionary<string, object?>[] engines =
        [
            new(StringComparer.Ordinal),
            new(StringComparer.Ordinal) { ["node"] = ">=99" },
        ];

        foreach (var value in engines)
        {
            var failing = PluginCompatibility.Evaluate(
                Identity(("engines", value), ("peerDependencies", FailingPeers())), null, Runtime);
            Assert.NotNull(failing);
            Assert.Equal(["@deepseek-ai/dsh"], failing.Requirements.Keys);

            Assert.Null(PluginCompatibility.Evaluate(
                Identity(("engines", value), ("peerDependencies", PassingPeers())), null, Runtime));
        }
    }

    [Fact]
    public void AppliesExactVersionExemptionsToAnEnginesMismatch()
    {
        var issue = PluginCompatibility.Evaluate(
            Identity(("engines", EnginesMap("^0.2.0"))),
            Exemptions(("@example/plugin@2.0.0", Runtime)),
            Runtime);

        Assert.NotNull(issue);
        Assert.True(issue.Requirements["engines.dsh"] == "^0.2.0");
        Assert.True(issue.Exempted);
    }

    // ── 上游 `describe('exact-version exemptions')` ─────────────────────────────

    [Fact]
    public void ExemptsOnlyTheExactPluginAndRuntimeVersions()
    {
        var exemptions = Exemptions(("@example/plugin@2.0.0", Runtime));

        Assert.True(PluginCompatibility.Evaluate(Incompatible(), exemptions, Runtime)!.Exempted);

        // 四个"差一点"的情形，一个都不许命中：版本差一个字、包名差一个 scope、
        // 运行时差一个预发布号、运行时多了构建元数据。
        var otherVersion = Identity(("version", "2.0.1"), ("peerDependencies", FailingPeers()));
        Assert.False(PluginCompatibility.Evaluate(otherVersion, exemptions, Runtime)!.Exempted);

        var otherName = Identity(("name", "@other/plugin"), ("peerDependencies", FailingPeers()));
        Assert.False(PluginCompatibility.Evaluate(otherName, exemptions, Runtime)!.Exempted);

        Assert.False(PluginCompatibility.Evaluate(Incompatible(), exemptions, "0.1.7-alpha.2")!.Exempted);
        Assert.False(PluginCompatibility.Evaluate(Incompatible(), exemptions, Runtime + "+build")!.Exempted);
    }

    [Fact]
    public void DoesNotInterpretAnExemptionValueAsARange()
    {
        // 豁免里写的是**版本列表**，不是范围。`*`、`^0.1.0`、`0.1.7`（换个写法）、
        // `0.1.7-alpha.2` 四个都不等于运行时，所以一个都不命中——
        // 尤其 `0.1.7` 与 `*` 这两条：如果实现拿 `Satisfies` 去比对，它们会命中。
        foreach (var version in new[] { "*", "^0.1.0", "0.1.7", "0.1.7-alpha.2" })
        {
            var issue = PluginCompatibility.Evaluate(
                Incompatible(),
                Exemptions(("@example/plugin@2.0.0", version)),
                Runtime);
            Assert.False(issue!.Exempted, $"豁免值 {version} 不该被当成范围");
        }

        // 对照组：同一张表里写运行时本身，命中。
        Assert.True(PluginCompatibility.Evaluate(
            Incompatible(), Exemptions(("@example/plugin@2.0.0", Runtime)), Runtime)!.Exempted);
    }

    [Fact]
    public void HandlesPrototypeNamesAsPlainIdentities()
    {
        // 三个在 JS 里会撞上 `Object.prototype` 的名字。在 C# 里它们只是普通字符串——
        // 这条判据钉的是"实现没有为它们开任何后门"：既能正常当身份，
        // 也能正常作为豁免键的一部分被逐字匹配。
        foreach (var name in new[] { "constructor", "hasOwnProperty", "__proto__" })
        {
            var manifest = Identity(("name", name), ("peerDependencies", FailingPeers()));

            var plain = PluginCompatibility.Evaluate(manifest, null, Runtime);
            Assert.NotNull(plain);
            Assert.True(plain!.Name == name);
            Assert.False(plain.Exempted);

            var exempted = PluginCompatibility.Evaluate(manifest, Exemptions(($"{name}@2.0.0", Runtime)), Runtime);
            Assert.True(exempted!.Exempted, $"{name} 的精确豁免应当命中");
        }
    }

    [Fact]
    public void ProducesNoIssueForACompatiblePluginEvenWhenExempted()
    {
        Assert.Null(PluginCompatibility.Evaluate(
            Identity(("peerDependencies", PassingPeers())),
            Exemptions(("@example/plugin@2.0.0", Runtime)),
            Runtime));
    }

    // ── 上游 `describe('compatibility warning')` ────────────────────────────────

    [Fact]
    public void WarningRetainsMismatchDetailsAndRisk()
    {
        foreach (var exempted in new[] { false, true })
        {
            // 手工造一个"两条未满足 + 指定豁免状态"的结果：走的是同一批输入，不是拼一个对象出来。
            var built = PluginCompatibility.Evaluate(
                Identity((
                    "peerDependencies",
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["@deepseek-ai/dsh"] = "^0.2.0",
                        ["@deepseek-ai/dsh-session"] = "broken",
                    })),
                exempted ? Exemptions(("@example/plugin@2.0.0", Runtime)) : null,
                Runtime);
            Assert.NotNull(built);
            Assert.True(built.Exempted == exempted);

            var expected = "Plugin @example/plugin@2.0.0 is incompatible with dsh 0.1.7-alpha.1: "
                + "requirements {\"@deepseek-ai/dsh\":\"^0.2.0\",\"@deepseek-ai/dsh-session\":\"broken\"}. "
                + "Running it may cause crashes or data loss. "
                + "Update the plugin or install a plugin version compatible with this dsh runtime. "
                + "To accept this risk explicitly, grant the exact-version exemption for @example/plugin@2.0.0 on dsh 0.1.7-alpha.1 "
                + "with `dsh plugin allow-version` or the plugin manager, then retry the installation or restart dsh. "
                + $"Exact-version exemption: {(exempted ? "active" : "not active")}.";

            var actual = PluginCompatibility.Warning(built);
            Assert.True(actual == expected, $"实际：{actual}");
        }
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────────

    private static Dictionary<string, object?> Identity(params (string Key, object? Value)[] extra)
    {
        var manifest = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["name"] = "@example/plugin",
            ["version"] = "2.0.0",
        };

        foreach (var (key, value) in extra) manifest[key] = value;
        return manifest;
    }

    private static Dictionary<string, object?> Incompatible() => Identity(("peerDependencies", FailingPeers()));

    private static Dictionary<string, object?> Peers(params (string Key, object? Value)[] peers)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in peers) map[key] = value;
        return map;
    }

    private static Dictionary<string, object?> FailingPeers() => Peers(("@deepseek-ai/dsh", "^0.2.0"));

    private static Dictionary<string, object?> PassingPeers() => Peers(("@deepseek-ai/dsh", "*"));

    private static Dictionary<string, object?> EnginesMap(object? dsh) =>
        new(StringComparer.Ordinal) { ["dsh"] = dsh };

    private static PluginCompatibility.Result? Check(Dictionary<string, object?> peers) =>
        PluginCompatibility.Evaluate(Identity(("peerDependencies", peers)), null, Runtime);

    private static PluginCompatibility.Result? Engines(object? dsh, Dictionary<string, object?> peers) =>
        PluginCompatibility.Evaluate(
            Identity(("engines", EnginesMap(dsh)), ("peerDependencies", peers)),
            null,
            Runtime);

    private static Dictionary<string, IReadOnlyList<string>> Exemptions(params (string Key, string Version)[] entries)
    {
        var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (key, version) in entries) map[key] = [version];
        return map;
    }

    /// <summary>把 <c>(键, 值)</c> 序列写成一份真的 <c>package.json</c>，返回路径。</summary>
    private string WriteManifest((string Key, object? Value)[] fields)
    {
        var manifest = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in fields) manifest[key] = value;

        var path = Path.Join(NewRoot(), "package.json");
        File.WriteAllText(path, JsonConfig.Dump(manifest));
        return path;
    }
}
