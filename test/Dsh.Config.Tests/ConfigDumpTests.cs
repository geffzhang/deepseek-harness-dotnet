namespace Dsh.Config.Tests;

using Dsh.Cosmokit;
using Dsh.Loader;

/// <summary><see cref="ConfigDump"/>：`dsh --dump-config` 的合成与来源标注。</summary>
/// <remarks>
/// <para>
/// <b>上游这一组有 6 条 <c>it</c>（<c>app-boot/tests/config-dump.spec.ts</c> 201 行），
/// 全部对上。</b> 它们的价值不在"能跑"，在于把三件容易走偏的事钉住：
/// 多层必须**一次拍平**地应用（不是逐层叠）、来源注释按**位置 diff** 得出、
/// 被跳过的补丁走 <c>warn</c> 而不是让整份 dump 失败。
/// </para>
/// <para>
/// <b>一处刻意的差别：补丁对象直接构造，不经 <c>loadOverlayPatches</c>。</b>
/// 上游的夹具用那个 loader 读 YAML 补丁文件，而它会顺带把 <c>insert</c> 里的相对插件名
/// 转成 file URL。那段是**补丁文件加载器**的行为（本仓尚未移植），不是这一层的判据；
/// 于是夹具里直接把 URL 写进插入行，并在断言里用同一个 URL 相比——判的还是 dump。
/// </para>
/// </remarks>
[Collection(DumpProcessCollection.Name)]
public sealed class ConfigDumpTests : IDisposable
{
    private const string Name = "dsh-test-bin";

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
                // 临时目录清不掉不该让用例判失败：它不参与任何判据。
            }
        }
    }

    // ── 上游第 1 条 ────────────────────────────────────────────────────────────

    [Fact]
    public void ComposesOverlayLayersInOrderPrintsExpressionsVerbatimAndLabelsEachSection()
    {
        var dir = NewRoot();
        var basePath = WriteBase(dir);

        var surface = new ConfigDump.Layer("surface.yml", [
            new PatchOptions
            {
                Id = "shared",
                Overrides = new EntryOptionsPatch
                {
                    Config = Optional<object?>.Of(YamlConfig.Load("value: surface\nkey: !!js process.env.DSH_DUMP_SPEC\n")),
                },
            },
            new PatchOptions
            {
                Insert = [InsertedRow("surface-extra", FileUrl(dir, "noop.mjs"))],
            },
        ]);

        var user = new ConfigDump.Layer("user.yml", [
            new PatchOptions
            {
                Id = "surface-extra",
                Overrides = new EntryOptionsPatch
                {
                    Config = Optional<object?>.Of(YamlConfig.Load("value: user\n")),
                },
            },
        ]);

        var dump = ConfigDump.Render(Name, basePath, [surface, user], _ => { });

        // 注释不破坏可加载性：整份 dump 仍是一份文档，且内容等于 boot() 会挂载的那棵树。
        var parsed = EntryDocument.Parse(YamlConfig.Load(dump));
        Assert.Equal(3, parsed.Count);
        Assert.Equal("shared", parsed[0].Id);
        Assert.Equal("surface", Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(parsed[0].Config)["value"]);
        Assert.Equal(
            "process.env.DSH_DUMP_SPEC",
            Assert.IsType<JsExpression>(Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(parsed[0].Config)["key"]).Source);
        Assert.Equal("untouched", parsed[1].Id);
        Assert.Equal("surface-extra", parsed[2].Id);
        Assert.Equal(FileUrl(dir, "noop.mjs"), parsed[2].Name);

        // 未求值：表达式文本原样往返成 !!js 标量。
        Assert.Contains("!!js process.env.DSH_DUMP_SPEC", dump, StringComparison.Ordinal);

        // 来源注释：原始文件 ＋ 每一个改过它的层；插入行的来源是插入它的那一层。
        Assert.Contains("# == base.yml, patched by surface.yml", dump, StringComparison.Ordinal);
        Assert.Contains("# == base.yml\n- id: untouched", dump, StringComparison.Ordinal);
        Assert.Contains("# == surface.yml, patched by user.yml\n- id: surface-extra", dump, StringComparison.Ordinal);
        Assert.True(
            dump.IndexOf("# == base.yml, patched by surface.yml", StringComparison.Ordinal)
                < dump.IndexOf("# == base.yml\n- id: untouched", StringComparison.Ordinal),
            "第一行（被改过）必须排在第二行（没被改）之前");

        // 段与段之间只能有一个换行。上游 `yaml.dump(...).trimEnd()` 再把整份用 `'\n'` 拼起来，
        // 所以多出来的空行就是实打实的输出差异（`wc -l`、逐字节比诊断都会看见）。
        Assert.DoesNotContain("\n\n", dump, StringComparison.Ordinal);
    }

    // ── 上游第 2 条 ────────────────────────────────────────────────────────────

    [Fact]
    public void GroupsContiguousRowsWithTheSameOriginAndPatchesUnderOneSeparator()
    {
        var dir = NewRoot();
        var basePath = Path.Join(dir, "base.yml");
        File.WriteAllText(basePath, "- id: a\n  name: ./noop.mjs\n- id: b\n  name: ./noop.mjs\n");

        var dump = ConfigDump.Render(Name, basePath, [], _ => { });

        // 两行同源且都没被改过 → 只有一条注释，不是每条一行。
        Assert.Equal(1, CountOccurrences(dump, "# == base.yml"));
        Assert.Contains("# == base.yml\n- id: a", dump, StringComparison.Ordinal);
    }

    // ── 上游第 3 条 ────────────────────────────────────────────────────────────

    [Fact]
    public void ComposesAllLayersAsOneFlattenedPatchListExactlyLikeBoot()
    {
        // boot() 把每一层拍平成**一次** applyEntryPatches 调用，它的 id 索引能看见插入的行，
        // 但看不见"用一个普通 config 覆盖引入的组子行"。逐层合成会在层间重建索引，
        // 让第二层打到那棵真实的启动永远不会挂载的子行上。钉住这一次调用的语义：
        // 子行补丁被跳过（带层标签的告警），与 boot 一致。
        var dir = NewRoot();
        var basePath = Path.Join(dir, "base.yml");
        File.WriteAllText(basePath, "- id: g\n  name: ./group.mjs\n  group: true\n  config: []\n");

        var a = new ConfigDump.Layer("a.yml", [
            new PatchOptions
            {
                Id = "g",
                Overrides = new EntryOptionsPatch
                {
                    Config = Optional<object?>.Of(new List<EntryOptions>
                    {
                        new() { Id = "child", Name = "./noop.mjs", Config = YamlConfig.Load("v: 1\n") },
                    }),
                },
            },
        ]);

        var b = new ConfigDump.Layer("b.yml", [
            new PatchOptions
            {
                Id = "child",
                Overrides = new EntryOptionsPatch
                {
                    Config = Optional<object?>.Of(YamlConfig.Load("v: 2\n")),
                },
            },
        ]);

        var warnings = new List<string>();
        var dump = ConfigDump.Render(Name, basePath, [a, b], warnings.Add);

        Assert.Equal($"{Name}: [b.yml] patch: entry \"child\" not found", Assert.Single(warnings));

        var parsed = EntryDocument.Parse(YamlConfig.Load(dump));

        // 断在**最里层那个键**上，不是"列表长度"：组子行必须真的读回成行，
        // 且它的 config 里那个 v 必须还是 1（第二层的补丁被跳过，没有生效）。
        var children = Assert.IsAssignableFrom<IReadOnlyList<EntryOptions>>(parsed[0].Config);
        var child = Assert.Single(children);
        Assert.Equal("child", child.Id);
        Assert.Equal(1L, Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(child.Config)["v"]);

        // 被跳过的那一层没有改动这一行，所以注释里不列它。
        Assert.Contains("# == base.yml, patched by a.yml\n- id: g", dump, StringComparison.Ordinal);
        Assert.DoesNotContain("b.yml\n- id: g", dump, StringComparison.Ordinal);
    }

    // ── 上游第 4 条 ────────────────────────────────────────────────────────────

    [Fact]
    public void ReportsAPatchWhoseTargetRowIsAbsentThroughWarnWithItsLayerLabel()
    {
        var dir = NewRoot();
        var basePath = WriteBase(dir);

        // 这一条走**真加载器**（上游也是 `loadOverlayPatches(NAME, overlay.yml)`）：
        // §138 时它还没移植，夹具只能直接构造 `PatchOptions`，于是"文件 → 补丁"这段没被判过。
        // §139 把 `PatchDocument` 落下来之后，这里改成写一份真的 overlay 文件——
        // 顺带把 `C176` 那条"不经 loadOverlayPatches"的保留条款关掉。
        var overlayPath = Path.Join(dir, "overlay.yml");
        File.WriteAllText(overlayPath, string.Join("\n", [
            "- id: only-on-another-surface",
            "  config:",
            "    value: ignored",
            "- id: shared",
            "  config:",
            "    value: patched",
            string.Empty,
        ]));

        var warnings = new List<string>();
        var overlay = new ConfigDump.Layer("overlay.yml", PatchDocument.LoadOverlay(Name, overlayPath));
        var dump = ConfigDump.Render(Name, basePath, [overlay], warnings.Add);

        Assert.Equal($"{Name}: [overlay.yml] patch: entry \"only-on-another-surface\" not found", Assert.Single(warnings));

        var parsed = EntryDocument.Parse(YamlConfig.Load(dump));
        Assert.Equal("patched", Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(parsed[0].Config)["value"]);
    }

    // ── 上游第 5 条 ────────────────────────────────────────────────────────────

    [Fact]
    public void DefaultsItsWarnSinkToOneStderrLinePerSkippedPatch()
    {
        var dir = NewRoot();
        var basePath = WriteBase(dir);

        var previous = Console.Error;
        var captured = new StringWriter();
        try
        {
            Console.SetError(captured);
            ConfigDump.Render(Name, basePath, [
                new ConfigDump.Layer("x.yml", [
                    new PatchOptions { Id = "absent", Overrides = new EntryOptionsPatch() },
                ]),
            ]);
        }
        finally
        {
            Console.SetError(previous);
        }

        Assert.Equal($"{Name}: [x.yml] patch: entry \"absent\" not found\n", captured.ToString());
    }

    // ── 上游第 6 条 ────────────────────────────────────────────────────────────

    [Fact]
    public void FailsLoudOnAMissingUnparsableOrNonArrayBaseConfig()
    {
        var dir = NewRoot();

        var missing = Assert.Throws<InvalidOperationException>(
            () => ConfigDump.Render(Name, Path.Join(dir, "absent.yml"), [], _ => { }));
        Assert.StartsWith($"{Name}: failed to read config ", missing.Message, StringComparison.Ordinal);

        var invalidPath = Path.Join(dir, "invalid.yml");
        File.WriteAllText(invalidPath, "invalid: [unclosed\n");
        var invalid = Assert.Throws<FormatException>(() => ConfigDump.Render(Name, invalidPath, [], _ => { }));
        Assert.StartsWith($"{Name}: failed to parse config ", invalid.Message, StringComparison.Ordinal);

        var scalarPath = Path.Join(dir, "scalar.yml");
        File.WriteAllText(scalarPath, "id: not-a-list\n");
        var scalar = Assert.Throws<FormatException>(() => ConfigDump.Render(Name, scalarPath, [], _ => { }));
        Assert.EndsWith("must be a top-level YAML array of entries", scalar.Message, StringComparison.Ordinal);
    }

    // ── 本仓补 1：空配置仍然以换行结尾 ────────────────────────────────────────

    [Fact]
    public void EmitsOneTrailingNewlineEvenWhenThereAreNoRows()
    {
        var dir = NewRoot();
        var emptyPath = Path.Join(dir, "empty.yml");
        File.WriteAllText(emptyPath, "[]\n");

        // 上游 `[].join('\n') + '\n'` 的结果就是一个换行。空输出与"一个空行"在管道里
        // 是两件事：前者让 `wc -l` 报 0，后者报 1。
        Assert.Equal("\n", ConfigDump.Render(Name, emptyPath, [], _ => { }));
    }

    // ── 本仓补 2：没改动任何行的层不产生新段落 ────────────────────────────────

    [Fact]
    public void ALayerThatChangesNothingLeavesTheOriginCommentUnchanged()
    {
        var dir = NewRoot();
        var basePath = WriteBase(dir);

        // 补丁把 config 覆盖成**与原来等价**的值：值没变，来源就不该变。
        // 这条判的是"规范形式比较"那条路——用记录相等会把它判成"改过"（Config 是字典，
        // 记录对集合是引用比较），注释上就会多出一个假来源。
        var same = new ConfigDump.Layer("same.yml", [
            new PatchOptions
            {
                Id = "shared",
                Overrides = new EntryOptionsPatch
                {
                    Config = Optional<object?>.Of(YamlConfig.Load("value: base\nkey: !!js process.env.DSH_DUMP_SPEC\n")),
                },
            },
        ]);

        var dump = ConfigDump.Render(Name, basePath, [same], _ => { });

        Assert.Contains("# == base.yml\n- id: shared", dump, StringComparison.Ordinal);
        Assert.DoesNotContain("patched by same.yml", dump, StringComparison.Ordinal);
    }

    // ── 本仓补 3：跨层的跳过告警各归各层、各报一次 ────────────────────────────

    [Fact]
    public void AttributesEachSkippedPatchToTheLayerThatAddedItAndReportsItOnce()
    {
        var dir = NewRoot();
        var basePath = Path.Join(dir, "base.yml");
        File.WriteAllText(basePath, "- id: a\n  name: ./noop.mjs\n");

        // 每一层的快照都是"前 k 层**一起**应用"，所以第 k 次快照的告警列表必然
        // 以第 k-1 次为前缀——新尾巴才属于刚加进来的那一层。这条判的是那个切片：
        // 切成"从头再来"会让第一层的告警报两次，切成"全不要"会漏掉。
        var one = new ConfigDump.Layer("one.yml", [
            new PatchOptions { Id = "ghost-1", Overrides = new EntryOptionsPatch() },
        ]);
        var two = new ConfigDump.Layer("two.yml", [
            new PatchOptions { Id = "ghost-2", Overrides = new EntryOptionsPatch() },
        ]);

        var warnings = new List<string>();
        ConfigDump.Render(Name, basePath, [one, two], warnings.Add);

        Assert.Equal(
            [
                $"{Name}: [one.yml] patch: entry \"ghost-1\" not found",
                $"{Name}: [two.yml] patch: entry \"ghost-2\" not found",
            ],
            warnings);
    }

    private string NewRoot()    {
        var root = Directory.CreateTempSubdirectory("dsh-config-dump-").FullName;
        _roots.Add(root);
        return root;
    }

    private static string WriteBase(string dir)
    {
        var path = Path.Join(dir, "base.yml");
        File.WriteAllText(path, string.Join("\n", [
            "- id: shared",
            "  name: ./noop.mjs",
            "  config:",
            "    value: base",
            "    key: !!js process.env.DSH_DUMP_SPEC",
            "- id: untouched",
            "  name: ./noop.mjs",
            string.Empty,
        ]));
        return path;
    }

    private static EntryOptions InsertedRow(string id, string name) => new() { Id = id, Name = name };

    private static string FileUrl(string dir, string file) => new Uri(Path.Join(dir, file)).AbsoluteUri;

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }
}

/// <summary>改 <see cref="Console.Error"/> 的用例不许与其他类并行。</summary>
/// <remarks>
/// <c>Console.Error</c> 是进程级的：并行的另一个类正好在写诊断，就会写进本类装的
/// <see cref="StringWriter"/> 里——症状是"断言里多出一行别人的输出"。
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DumpProcessCollection
{
    /// <summary>集合名。</summary>
    public const string Name = "config-dump-console";
}
