namespace Dsh.Config.Tests;

using Dsh.Cosmokit;
using Dsh.Loader;

/// <summary><see cref="PatchDocument"/>：补丁文件的读取、解析与插件名锚定。</summary>
/// <remarks>
/// <para>
/// 上游 <c>app-boot/tests/user-patches.spec.ts</c>（480 行）一共 5 个 <c>describe</c>，但只有第一个
/// （<c>loadOptionalPatches</c>，6 条 <c>it</c>，其中一条 <c>it.each</c> 跑两遍 = **8 次执行**）
/// 落在这一层；其余四组都要真 `boot()` ＋ 真 Loader ＋ 真插件文件，属于装载面。
/// 那 8 次执行全部对上，另补 6 条自有。
/// </para>
/// <para>
/// <b>"跳过"与"抛"的分界是这一层的主判据</b>：文件<b>不存在</b>在可选那一侧等于"没有这一层"；
/// 文件<b>在、但读不动或解析不了</b>两侧都抛——静默跳过会让用户以为补丁生效了。
/// </para>
/// </remarks>
public sealed class PatchDocumentTests : IDisposable
{
    private const string Name = "dsh-test-bin";
    private const string PatchFile = "cordis.patch.yml";

    private readonly List<string> _roots = [];

    /// <inheritdoc />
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
                // 临时目录清不掉不参与任何判据。
            }
        }
    }

    // ── 上游第 1 条 ────────────────────────────────────────────────────────────

    [Fact]
    public void ReturnsNullWhenNoUserPatchFileExists()
    {
        Assert.Null(PatchDocument.LoadOptional(Name, Path.Join(NewRoot(), PatchFile)));
    }

    // ── 上游第 2 条 ────────────────────────────────────────────────────────────

    [Fact]
    public void ParsesAPatchListAndPreservesJsExpressionsAsLoaderExpressionNodes()
    {
        var dir = NewRoot();
        var path = WritePatch(dir, [
            "- id: agent-loop",
            "  name: '@deepseek-ai/dsh-agent-loop'",
            "  config:",
            "    model: !!js process.env.DSH_SPEC_MODEL",
            "- insert:",
            "    - id: llm",
            "      name: '@deepseek-ai/dsh-llm-pi-ai'",
            string.Empty,
        ]);

        var patches = PatchDocument.LoadOptional(Name, path);
        Assert.NotNull(patches);
        Assert.Equal(2, patches.Count);

        // 未求值：`!!js` 读成表达式节点，而不是去算它。
        Assert.Equal("agent-loop", patches[0].Id);
        Assert.Equal("@deepseek-ai/dsh-agent-loop", patches[0].Name);
        var config = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            patches[0].Overrides.Config.Value);
        Assert.Equal(
            "process.env.DSH_SPEC_MODEL",
            Assert.IsType<JsExpression>(config["model"]).Source);

        var insert = Assert.Single(patches[1].Insert!);
        Assert.Equal("llm", insert.Id);
        Assert.Equal("@deepseek-ai/dsh-llm-pi-ai", insert.Name);
    }

    // ── 上游第 3 条（`it.each` 两遍：可选 / 覆盖层）──────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadsAbsolutePluginPathsFromPatchFilesAsFileUrls(bool overlay)
    {
        var dir = NewRoot();
        var pluginPath = Path.Join(dir, "absolute #100%.mjs");
        var pluginUrl = FileUrl(pluginPath);
        var path = WritePatch(dir, [
            "[",
            "  {\"id\":\"existing\",\"name\":" + Quote(pluginPath) + "},",
            "  {\"insert\":[",
            "    {\"id\":\"absolute\",\"name\":" + Quote(pluginPath) + "},",
            "    {\"id\":\"url\",\"name\":" + Quote(pluginUrl) + "},",
            "    {\"id\":\"bare\",\"name\":\"@deepseek-ai/dsh-system-prompt\"},",
            "    {\"id\":\"nested\",\"name\":\"cordis:group\",\"group\":true,\"config\":[",
            "      {\"id\":\"child\",\"name\":" + Quote(pluginPath) + "}",
            "    ]}",
            "  ]}",
            "]",
            string.Empty,
        ]);

        var patches = overlay
            ? PatchDocument.LoadOverlay(Name, path)
            : PatchDocument.LoadOptional(Name, path)!;

        // 补丁自己的 name 是"打得准不准"的断言名，**不改写**。
        Assert.Equal(pluginPath, patches[0].Name);

        var insert = patches[1].Insert!;
        Assert.Equal(
            [pluginUrl, pluginUrl, "@deepseek-ai/dsh-system-prompt", "cordis:group"],
            insert.Select(entry => entry.Name));

        // 组子行也要改写（递归条件：group && config 是列表）。
        var children = Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(insert[3].Config);
        Assert.Equal(pluginUrl, Assert.Single(children).Name);

        // 文件名里的空格、`#`、`%` 必须百分号转义——否则 URL 会在 `#` 处截断、
        // `%10` 会被当成转义序列。上游用 `pathToFileURL`，这里断它做的那三件。
        Assert.Contains("%20", pluginUrl, StringComparison.Ordinal);
        Assert.Contains("%23100%25", pluginUrl, StringComparison.Ordinal);
    }

    // ── 上游第 4 条 ────────────────────────────────────────────────────────────

    [Fact]
    public void AnchorsInsertedRelativePluginsToThePatchFileAndKeepsAssertionNamesLiteral()
    {
        var dir = NewRoot();
        var path = WritePatch(dir, [
            "- id: existing",
            "  name: ./assertion.mjs",
            "- insert:",
            "    - id: rule",
            "      name: ./rule.mjs",
            "    - id: nested",
            "      name: cordis:group",
            "      group: true",
            "      config:",
            "        - id: child",
            "          name: ../child.mjs",
            string.Empty,
        ]);

        var patches = PatchDocument.LoadOptional(Name, path)!;

        Assert.Equal("./assertion.mjs", patches[0].Name);
        Assert.Equal(FileUrl(Path.Join(dir, "rule.mjs")), patches[1].Insert![0].Name);

        // `../child.mjs` 锚到补丁文件目录的**父目录**，且路径被规范化（Node 那边是 `resolve`）。
        var children = Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(patches[1].Insert![1].Config);
        var child = Assert.Single(children);
        var parent = Path.GetDirectoryName(dir)!;
        Assert.Equal(FileUrl(Path.Join(parent, "child.mjs")), child.Name);
        Assert.DoesNotContain("..", child.Name, StringComparison.Ordinal);
    }

    [Fact]
    public void LeavesAReplacementConfigsChildNamesLiteralButStillHandsThemToThePatcherAsRows()
    {
        // 两件事被同一条用例钉住：
        //
        // ① **锚定是"插入"独有的特权。** 上游 `anchorInsertedPluginNames` 只走
        //    `for (const patch of patches) patch.insert?.forEach(visit)`——覆盖用的 `config`
        //    不在其中，那里面的 `./child.mjs` 原样留着。照抄（看起来像漏了，但不是）。
        // ② 这段 config 经 `EntryPatcher` 之后必须变成**行**（`C179`），否则往这个组
        //    再插入一次时，替换进来的子行会被静默丢掉。
        var dir = NewRoot();
        var path = WritePatch(dir, [
            "- id: nested",
            "  config:",
            "    - id: child",
            "      name: ./child.mjs",
            string.Empty,
        ]);

        var patches = PatchDocument.LoadOptional(Name, path)!;
        var raw = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<object?>>(patches[0].Overrides.Config.Value));
        Assert.Equal("./child.mjs", Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(raw)["name"]);

        var rows = EntryPatcher.Apply(
            [new EntryOptions { Id = "nested", Name = "cordis:group", Group = true }],
            patches);

        var children = Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(Assert.Single(rows).Config);
        Assert.Equal("./child.mjs", Assert.Single(children).Name);
    }

    // ── 上游第 5 条 ────────────────────────────────────────────────────────────

    [Fact]
    public void FailsLoudOnAnUnreadableFileBecauseAPresentLayerIsNeverSkipped()
    {
        var dir = NewRoot();
        // 同名的是个目录：文件"在"，但读不动。上游只把 ENOENT 当成"没有这一层"。
        Directory.CreateDirectory(Path.Join(dir, PatchFile));

        var error = Assert.Throws<InvalidOperationException>(
            () => PatchDocument.LoadOptional(Name, Path.Join(dir, PatchFile)));
        Assert.StartsWith($"{Name}: failed to read patches ", error.Message, StringComparison.Ordinal);
    }

    // ── 上游第 6 条 ────────────────────────────────────────────────────────────

    [Fact]
    public void FailsLoudOnUnparsableYamlAndOnAJsTagWithNoExpressionBody()
    {
        var dir = NewRoot();
        var path = WritePatch(dir, ["invalid: [unclosed"]);
        var invalid = Assert.Throws<FormatException>(() => PatchDocument.LoadOptional(Name, path));
        Assert.StartsWith($"{Name}: failed to parse patches ", invalid.Message, StringComparison.Ordinal);

        // `!!js` 后面什么都没有：上游的 tag resolve 收不到标量正文，js-yaml 直接报"无法解析这个标签"。
        // 本仓照抄这条 fail-loud（见 YamlConfig 的注释）。
        WritePatch(dir, ["- id: x", "  config:", "    a: !!js"]);
        var empty = Assert.Throws<FormatException>(() => PatchDocument.LoadOptional(Name, path));
        Assert.StartsWith($"{Name}: failed to parse patches ", empty.Message, StringComparison.Ordinal);

        // **对照组**：写成 `!!js ""` 是作者明确给了空串，那是合法的空表达式。
        // 没有这一条，"空 `!!js` 该抛"就分不清是判"没正文"还是判"值为空"——两种情况都在这一行，
        // 差别只在引号（Style）。变异要把这条规则改成"值为空就抛"，它会红。
        WritePatch(dir, ["- id: x", "  config:", "    a: !!js \"\""]);
        var quoted = Assert.Single(PatchDocument.LoadOptional(Name, path)!);
        var config = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(quoted.Overrides.Config.Value);
        Assert.Equal(string.Empty, Assert.IsType<JsExpression>(config["a"]).Source);
    }

    // ── 上游第 7 条 ────────────────────────────────────────────────────────────

    [Fact]
    public void FailsLoudWhenTheFileIsNotATopLevelArrayOrAnEntryIsNotAnObject()
    {
        var dir = NewRoot();
        var path = WritePatch(dir, ["id: not-a-list"]);

        var notArray = Assert.Throws<FormatException>(() => PatchDocument.LoadOptional(Name, path));
        Assert.EndsWith(
            "must be a top-level YAML array of loader patch entries",
            notArray.Message,
            StringComparison.Ordinal);

        // 条目不是映射：文案要说出"第几条"和"哪个文件"——否则用户得自己数。
        WritePatch(dir, ["- just-a-string"]);
        var notMapping = Assert.Throws<FormatException>(() => PatchDocument.LoadOptional(Name, path));
        Assert.StartsWith($"{Name}: patches entry 1 in ", notMapping.Message, StringComparison.Ordinal);
        Assert.EndsWith("must be a mapping (a loader patch entry)", notMapping.Message, StringComparison.Ordinal);
    }

    // ── 本仓补 1：反斜杠相对写法**不**被改写 ─────────────────────────────────

    [Fact]
    public void LeavesABackslashRelativeNameLiteralBecauseThePrefixIsForwardSlashOnly()
    {
        var dir = NewRoot();
        var path = WritePatch(dir, [
            "- insert:",
            "    - id: rule",
            "      name: .\\rule.mjs",
            string.Empty,
        ]);

        // 上游判的是字符串前缀 `'./'` / `'../'` 与 `isAbsolute`——`.\rule.mjs` 三条都不满足。
        // 这条**看起来像 bug**，但它是上游的行为：改写它会让本仓的补丁与上游对不上。
        Assert.Equal(".\\rule.mjs", Assert.Single(PatchDocument.LoadOptional(Name, path)![0].Insert!).Name);
    }

    // ── 本仓补 2：驱动器相对名不算绝对 ───────────────────────────────────────

    [Fact]
    public void TreatsADriveRelativeNameAsLiteralBecauseNodeDoes()
    {
        var dir = NewRoot();
        var path = WritePatch(dir, [
            "- insert:",
            "    - id: rule",
            "      name: C:rule.mjs",
            string.Empty,
        ]);

        // `path.win32.isAbsolute('C:foo')` 是 **false**，而 .NET 的 `Path.IsPathRooted` 说是 true。
        // 两个 BCL 函数各与 Node 差一处（`IsPathFullyQualified('/foo')` 又反过来说 false），
        // 所以这一层照 Node 的规则自己判——这条用例就是钉那处差。
        Assert.Equal("C:rule.mjs", Assert.Single(PatchDocument.LoadOptional(Name, path)![0].Insert!).Name);
    }

    // ── 本仓补 3：覆盖层那一路的措辞与"缺席即错" ─────────────────────────────

    [Fact]
    public void LoadOverlayNamesItselfInDiagnosticsAndRejectsAMissingFile()
    {
        var dir = NewRoot();

        var missing = Assert.Throws<InvalidOperationException>(
            () => PatchDocument.LoadOverlay(Name, Path.Join(dir, "absent.yml")));
        Assert.StartsWith($"{Name}: failed to read overlay ", missing.Message, StringComparison.Ordinal);

        var path = WritePatch(dir, ["not: an array"]);
        var invalid = Assert.Throws<FormatException>(() => PatchDocument.LoadOverlay(Name, path));
        Assert.StartsWith($"{Name}: overlay ", invalid.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            "must be a top-level YAML array of loader patch entries",
            invalid.Message,
            StringComparison.Ordinal);
    }

    // ── 本仓补 4：认不出的键丢弃而不是报错（C061）────────────────────────────

    [Fact]
    public void DropsKeysThisLayerDoesNotKnowInsteadOfRejectingTheFile()
    {
        var dir = NewRoot();
        var path = WritePatch(dir, [
            "- id: target",
            "  value: 42",
            "  config:",
            "    a: 1",
            string.Empty,
        ]);

        // 上游的 PatchOptions 带 `[key: string]: any`，多出来的键会随覆盖写进目标行；
        // 本仓字段固定，写不进去——丢弃是安全的（那些键在上游也没人读）。
        var patch = Assert.Single(PatchDocument.LoadOptional(Name, path)!);
        Assert.Equal("target", patch.Id);
        Assert.Equal(1L, Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            patch.Overrides.Config.Value)["a"]);
    }

    // ── 本仓补 5：disabled 的两副面孔 ─────────────────────────────────────────

    [Fact]
    public void ReadsDisabledAsEitherABooleanOrAnExpression()
    {
        var dir = NewRoot();
        var path = WritePatch(dir, [
            "- id: literal",
            "  disabled: true",
            "- id: expression",
            "  disabled: !!js process.platform === \"win32\"",
            string.Empty,
        ]);

        var patches = PatchDocument.LoadOptional(Name, path)!;
        Assert.Equal(true, patches[0].Overrides.Disabled.Value);
        Assert.False(patches[0].Overrides.DisabledExpression.HasValue);

        // 表达式：布尔那一侧**没有**值，源在另一个字段上——两副面孔不能同时成立。
        Assert.False(patches[1].Overrides.Disabled.HasValue);
        Assert.Equal("process.platform === \"win32\"", patches[1].Overrides.DisabledExpression.Value);
    }

    // ── 本仓补 6：`insert` 不是列表时说人话（上游是 TypeError）──────────────

    [Fact]
    public void RejectsAnInsertThatIsNotAList()
    {
        var dir = NewRoot();
        var path = WritePatch(dir, ["- insert: ./oops.mjs"]);

        var error = Assert.Throws<FormatException>(() => PatchDocument.LoadOptional(Name, path));
        Assert.Contains("has an insert that is not a list of loader entries", error.Message, StringComparison.Ordinal);
    }

    private string NewRoot()
    {
        var root = Directory.CreateTempSubdirectory("dsh-patch-doc-").FullName;
        _roots.Add(root);
        return root;
    }

    private static string WritePatch(string dir, IReadOnlyList<string> lines)
    {
        var path = Path.Join(dir, PatchFile);
        File.WriteAllText(path, string.Join("\n", lines));
        return path;
    }

    private static string Quote(string text) => "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal) + "\"";

    private static string FileUrl(string path) => new Uri(path).AbsoluteUri;
}
