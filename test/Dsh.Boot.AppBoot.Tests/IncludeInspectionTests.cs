namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Config;
using Dsh.Cosmokit;
using Dsh.Infra;
using Dsh.Infra.Host;
using Dsh.Loader;

/// <summary>
/// <see cref="IncludeInspector"/> 的判据（上游 <c>config-schema.spec.ts</c> 里落在 <c>walkInclude</c>
/// 上的那些 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>每条用例的动作都是"展开一份真的文件"。</b> 上游用 <c>mkdtempSync</c> 造目录再
/// <c>writeFileSync</c> 真写；本仓照做，因为这一层的契约全在文件语义上（后缀、缺席、正文、
/// 相对基址）。用内存假件会让"file not found 与读不动要分开"这类判据失去意义。
/// </para>
/// <para>
/// <b>判据写在"用户会看到的那句话"上。</b> 上游这些消息是 <c>--dump-config-schema</c> 的诊断，
/// 于是用例逐字比对它们；只有一类例外——解析器的原话不许出现，那条要判"原文里的秘密没跟着漏出来"。
/// </para>
/// </remarks>
public sealed class IncludeInspectionTests : TempRoots
{
    private readonly List<string> _warnings = [];
    private readonly string _root;

    /// <summary>造一个临时根。</summary>
    public IncludeInspectionTests() => _root = NewRoot();

    /// <summary>相对路径按 include 文件自己的目录解析，补丁的告警按顺序转发。</summary>
    [Fact]
    public async Task ReadsIncludesRelativeToTheirOwnDirectoryAndForwardsPatchWarnings()
    {
        var child = Path.Join(_root, "child");
        Directory.CreateDirectory(child);
        File.WriteAllText(Path.Join(child, "list.yml"), "- id: a\n  name: noop\n");

        var (rows, childBase) = await ExpandAsync(Config("./child/list.yml", patches: List(
            Map(("id", "a"), ("disabled", true)),
            Map(("insert", List(RowMap("noop")))),
            Map(("id", "unknown"), ("disabled", true)))));

        Assert.Equal(Path.GetFullPath(child), childBase);
        Assert.Equal(new[] { "noop", "noop" }, rows.Select(row => row.Name).ToArray());
        Assert.Equal("a", rows[0].Id);
        Assert.True(rows[0].Disabled);
        Assert.Equal("noop", rows[1].Name);
        Assert.Equal(new[] { "patch: entry \"unknown\" not found" }, _warnings);
    }

    /// <summary>文件缺席时用 <c>initial</c> 在内存里展开，**不写盘**。</summary>
    [Fact]
    public async Task ExpandsInitialRowsWithoutWritingTheMissingFile()
    {
        var missing = Path.Join(_root, "missing.yml");

        var (rows, _) = await ExpandAsync(Config(
            "./missing.yml",
            initial: List(RowMap("noop")),
            patches: List(Map(("insert", List(RowMap("noop")))))));

        Assert.Equal(2, rows.Count);
        Assert.False(File.Exists(missing));
    }

    /// <summary>子行的基址换成 include 文件自己的目录，嵌套一层仍然解得出相对路径。</summary>
    [Fact]
    public async Task ResolvesNestedIncludesFromTheirOwnDirectory()
    {
        var outer = Path.Join(_root, "outer");
        var inner = Path.Join(outer, "inner");
        Directory.CreateDirectory(inner);
        File.WriteAllText(Path.Join(outer, "one.yml"), "- name: cordis:include\n  config:\n    path: ./inner/two.yml\n");
        File.WriteAllText(Path.Join(inner, "two.yml"), "- name: noop\n");

        var ancestors = new HashSet<string>(StringComparer.Ordinal);
        var seen = new List<string>();
        await new IncludeInspector(PhysicalFileSystem.Instance).WalkAsync(
            Config("./outer/one.yml"),
            _root,
            ancestors,
            async (rows, baseDir) =>
            {
                seen.Add(rows[0].Name);
                Assert.Equal(Path.GetFullPath(outer), baseDir);
                await new IncludeInspector(PhysicalFileSystem.Instance).WalkAsync(
                    rows[0].Config, baseDir, ancestors, (children, _) =>
                    {
                        seen.AddRange(children.Select(child => child.Name));
                        return Task.CompletedTask;
                    });
            },
            _warnings.Add);

        Assert.Equal(new[] { "cordis:include", "noop" }, seen);
    }

    /// <summary>环：同一份文件在自己展开期间又被指向，当场报环；退出后集合复原。</summary>
    [Fact]
    public async Task RejectsCyclesButReleasesTheAncestorsEntryAfterwards()
    {
        var cycle = Path.Join(_root, "cycle.yml");
        File.WriteAllText(cycle, "- name: cordis:include\n  config:\n    path: ./cycle.yml\n");
        var ancestors = new HashSet<string>(StringComparer.Ordinal);

        var error = await Record.ExceptionAsync(async () =>
            await new IncludeInspector(PhysicalFileSystem.Instance).WalkAsync(
                Config("./cycle.yml"),
                _root,
                ancestors,
                (_, baseDir) => new IncludeInspector(PhysicalFileSystem.Instance)
                    .WalkAsync(Config("./cycle.yml"), baseDir, ancestors, (_, _) => Task.CompletedTask)));

        Assert.NotNull(error);
        Assert.Equal($"include cycle at {Path.GetFullPath(cycle)}", error.Message);
        Assert.Empty(ancestors);

        // 同一份 include 出现在两处是合法的：集合复原之后第二次展开不该被当成环。
        _ = await ExpandAsync(Config("./cycle.yml"), ancestors: new HashSet<string>(StringComparer.Ordinal));
    }

    /// <summary>缺文件、坏正文、不是数组：三句话各不相同。</summary>
    /// <param name="file">要写的文件（为空表示不写，走"文件不存在"）。</param>
    /// <param name="content">正文。</param>
    /// <param name="expected">期望消息的前缀。</param>
    [Theory]
    [InlineData(null, null, "include file not found: ")]
    [InlineData("bad.yml", "[", "invalid YAML include ")]
    [InlineData("object.json", "{}", "expected a literal entry list; config expressions are not evaluated")]
    public async Task ReportsMissingFilesAndMalformedDocumentsDistinctly(string? file, string? content, string expected)
    {
        if (file is not null)
        {
            File.WriteAllText(Path.Join(_root, file), content!);
        }

        var message = await FailureAsync(Config("./" + (file ?? "missing.yml")));

        Assert.StartsWith(expected, message, StringComparison.Ordinal);
    }

    /// <summary>解析器的原话不进诊断：正文里的秘密一个字都不许跟出来。</summary>
    /// <param name="file">文件名。</param>
    /// <param name="content">带秘密的坏正文。</param>
    [Theory]
    [InlineData("invalid.yaml", "- name: noop\n  config:\n    secret: PRIVATE_CONFIG_SECRET\n    broken: [")]
    [InlineData("invalid.json", "[{\"name\":\"noop\",\"config\":{\"secret\":\"PRIVATE_CONFIG_SECRET\" broken}}]")]
    public async Task KeepsConfigurationTextOutOfInvalidFileMessages(string file, string content)
    {
        File.WriteAllText(Path.Join(_root, file), content);

        var message = await FailureAsync(Config("./" + file));

        // **逐字相等，不是"以它开头"。** 判据是"解析器的原话一个字都不进诊断"，
        // 而"以…开头"允许后面追加任何东西——变异把 `: {error.Message}` 接上去时它照样绿
        // （本片第一次就是这么写的，M7 用一次 GREEN 换来的）。
        var format = file.EndsWith(".json", StringComparison.Ordinal) ? "JSON" : "YAML";
        Assert.Equal($"invalid {format} include {Path.GetFullPath(Path.Join(_root, file))}", message);
        Assert.DoesNotContain("PRIVATE_CONFIG_SECRET", message, StringComparison.Ordinal);
    }

    /// <summary>读不动（不是"没有"）原样上报，绝不退回 <c>initial</c>。</summary>
    [Fact]
    public async Task PreservesReadFailuresOtherThanMissing()
    {
        var inspector = new IncludeInspector(new FaultyFileSystem(Path.Join(_root, "missing.yml")));

        var error = await Record.ExceptionAsync(() => inspector.WalkAsync(
            Config("./missing.yml", initial: List(RowMap("noop"))),
            _root,
            new HashSet<string>(StringComparer.Ordinal),
            (_, _) => Task.CompletedTask,
            _warnings.Add));

        Assert.NotNull(error);
        Assert.Equal("access denied", error.Message);

        // 退回 initial 的话这条会变成"展开成功、两行"——那正是要被挡住的行为。
        Assert.Empty(_warnings);
    }

    /// <summary>非字面量 / 不可支持的配置：每一格都要单独拒，消息各不相同。</summary>
    /// <param name="index">夹具序号（配置对象里带不了 JsExpression 之外的差异，用序号分支）。</param>
    /// <param name="expected">期望消息。</param>
    [Theory]
    [InlineData(0, "include config is missing")]
    [InlineData(1, "include config must be literal; config expressions are not evaluated")]
    [InlineData(2, "include path must be literal; config expressions are not evaluated")]
    [InlineData(3, "include extension \".js\" is not supported")]
    [InlineData(4, "expected a literal entry list; config expressions are not evaluated")]
    [InlineData(5, "include patches must be a literal patch list; config expressions are not evaluated")]
    [InlineData(6, "include patches must be literal mappings; config expressions are not evaluated")]
    [InlineData(7, "expected a literal entry list; config expressions are not evaluated")]
    public async Task RejectsNonLiteralOrUnsupportedConfigurations(int index, string expected)
    {
        File.WriteAllText(Path.Join(_root, "ok.yml"), "- name: noop\n");

        object? config = index switch
        {
            0 => null,
            1 => new JsExpression("throw new Error(\"never\")"),
            2 => Map(("path", new JsExpression("throw new Error(\"never\")"))),
            3 => Map(("path", "./config.js")),
            4 => Map(("path", "./missing.yml"), ("initial", new JsExpression("never"))),
            5 => Map(("path", "./missing.yml"), ("initial", List(RowMap("noop"))), ("patches", new JsExpression("never"))),
            6 => Map(("path", "./missing.yml"), ("initial", List(RowMap("noop"))), ("patches", List(new JsExpression("never")))),
            // `initial: null` 是"写了、写了空"，不是"没写"——两者一句之差，用户看到的是两句不同的话。
            _ => Map(("path", "./missing.yml"), ("initial", null)),
        };

        var message = await FailureAsync(config);

        Assert.Equal(expected, message);
    }

    /// <summary>补丁结构里的动态表达式：拒，且表达式的源不出现在消息里。</summary>
    /// <param name="index">夹具序号。</param>
    /// <param name="expected">期望消息。</param>
    [Theory]
    [InlineData(0, "id must be a literal string")]
    [InlineData(1, "name must be a literal string")]
    [InlineData(2, "group must be a literal boolean or null")]
    [InlineData(3, "expected a literal entry list; config expressions are not evaluated")]
    [InlineData(4, "id must be a literal string")]
    [InlineData(5, "group must be a literal boolean or null")]
    public async Task RejectsDynamicPatchStructureWithoutPrintingTheExpression(int index, string expected)
    {
        object? patch = index switch
        {
            0 => Map(("id", new JsExpression("PRIVATE_EXPRESSION")), ("disabled", true)),
            1 => Map(("name", new JsExpression("PRIVATE_EXPRESSION")), ("id", "noop")),
            2 => Map(("id", "noop"), ("group", new JsExpression("PRIVATE_EXPRESSION"))),
            3 => Map(("insert", new JsExpression("PRIVATE_EXPRESSION"))),
            4 => Map(("insert", List(Map(("name", "noop"), ("id", new JsExpression("PRIVATE_EXPRESSION")))))),
            _ => Map(("insert", List(Map(("name", "noop"), ("group", new JsExpression("PRIVATE_EXPRESSION")))))),
        };

        var message = await FailureAsync(Map(
            ("path", "./missing.yml"),
            ("initial", List(RowMap("noop"))),
            ("patches", List(patch))));

        Assert.Equal(expected, message);
        Assert.DoesNotContain("PRIVATE_EXPRESSION", message, StringComparison.Ordinal);
    }

    /// <summary>补丁**值**里的表达式与 <c>group: null</c> 是合法的（只有结构才必须是字面量）。</summary>
    [Fact]
    public async Task PreservesNullGroupOverridesAndExpressionsInsidePatchValues()
    {
        var (rows, _) = await ExpandAsync(Map(
            ("path", "./missing.yml"),
            ("initial", List(RowMap("noop"))),
            ("patches", List(Map(
                ("id", "noop"),
                ("group", null),
                ("config", new JsExpression("never")),
                ("disabled", new JsExpression("never")))))));

        Assert.Single(rows);
        Assert.Equal("noop", rows[0].Name);
        Assert.Empty(_warnings);
    }

    /// <summary>合成失败（畸形行 ＋ 补丁）只报一句"子声明不可用"，底层错进 inner。</summary>
    /// <param name="index">夹具序号。</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ReportsUnavailableChildrenWhenCompositionFails(int index)
    {
        object? initial = index switch
        {
            0 => List((object?)null, RowMap("noop")),
            1 => List(),
            _ => List(Map(("name", "cordis:group"), ("group", true), ("config", List((object?)null)))),
        };
        object? patches = index == 1
            ? List(Map(("insert", List((object?)null))))
            : List(Map(("id", "noop"), ("disabled", true)));

        var message = await FailureAsync(Map(
            ("path", "./missing.yml"),
            ("initial", initial),
            ("patches", patches)));

        Assert.Contains("child declarations are unavailable", message, StringComparison.Ordinal);
    }

    /// <summary>收集层读出来的行必须与启动路径读出来的同一份（一份文件，两个读者）。</summary>
    /// <remarks>
    /// <b>这是"第二份实现"的对照。</b> 本类与 <see cref="EntryFileTree"/> 是同一个格式的两个读者：
    /// 那边建树并会写盘，这边不建不写。它们的共同真源只有文件正文，所以判据是
    /// "两边的行逐字段相同"——任一边少读一个键（比如漏了 <c>group</c>）都会在这里露出来。
    /// </remarks>
    [Fact]
    public async Task ReadsTheSameRowsAsTheBootTree()
    {
        var file = Path.Join(_root, "shared.yml");
        File.WriteAllText(file, """
            - id: first
              name: noop
              group: true
              config:
                - name: inner
            - name: cordis:include
              config:
                path: ./other.yml
            """);

        var (rows, _) = await ExpandAsync(Config("./shared.yml"));
        var boot = EntryDocument.Parse(YamlConfig.Load(File.ReadAllText(file)));

        Assert.Equal(boot.Count, rows.Count);
        for (var index = 0; index < boot.Count; index++)
        {
            Assert.Equal(boot[index].Id, rows[index].Id);
            Assert.Equal(boot[index].Name, rows[index].Name);
            Assert.Equal(boot[index].Group, rows[index].Group);
            Assert.Equal(
                (boot[index].Config as IReadOnlyList<EntryOptions>)?.Count,
                (rows[index].Config as IReadOnlyList<EntryOptions>)?.Count);
        }
    }

    /// <summary>已经成形的配置对象也收（启动路径上它可能已经在前端被拼过一次）。</summary>
    [Fact]
    public async Task AcceptsAnAlreadyTypedConfiguration()
    {
        File.WriteAllText(Path.Join(_root, "typed.yml"), "- id: noop\n  name: noop\n");

        var (rows, _) = await ExpandAsync(new EntryFileTreeOptions
        {
            Path = "./typed.yml",
            Patches = [new PatchOptions { Id = "noop", Overrides = new EntryOptionsPatch { Disabled = Optional<bool?>.Of(true) } }],
        });

        Assert.Equal("noop", rows[0].Name);
        Assert.True(rows[0].Disabled);
    }

    /// <summary>绝对路径的 include 与基址无关。</summary>
    [Fact]
    public async Task ResolvesAbsoluteIncludePaths()
    {
        var absolute = Path.Join(_root, "absolute.yml");
        File.WriteAllText(absolute, "- name: noop\n");

        var (rows, childBase) = await ExpandAsync(
            Config(absolute),
            directory: Path.Join(_root, "elsewhere"));

        Assert.Equal("noop", rows[0].Name);
        Assert.Equal(Path.GetFullPath(_root), childBase);
    }

    private Task<(List<EntryOptions> Rows, string ChildBase)> ExpandAsync(
        object? config,
        string? directory = null,
        ISet<string>? ancestors = null)
    {
        var rows = new List<EntryOptions>();
        string? childBase = null;
        return ExpandCoreAsync();

        async Task<(List<EntryOptions>, string)> ExpandCoreAsync()
        {
            await new IncludeInspector(PhysicalFileSystem.Instance).WalkAsync(
                config,
                directory ?? _root,
                ancestors ?? new HashSet<string>(StringComparer.Ordinal),
                (children, baseDir) =>
                {
                    rows.AddRange(children);
                    childBase = baseDir;
                    return Task.CompletedTask;
                },
                _warnings.Add);

            return (rows, childBase ?? string.Empty);
        }
    }

    private async Task<string> FailureAsync(object? config, string? directory = null)
    {
        var error = await Record.ExceptionAsync(() => ExpandAsync(config, directory));
        Assert.NotNull(error);
        return error.Message;
    }

    private static Dictionary<string, object?> Config(string path, object? initial = null, object? patches = null)
    {
        var config = Map(("path", path));
        if (initial is not null)
        {
            config["initial"] = initial;
        }

        if (patches is not null)
        {
            config["patches"] = patches;
        }

        return config;
    }

    private static Dictionary<string, object?> RowMap(string name) => Map(("id", name), ("name", name));

    private static Dictionary<string, object?> Map(params (string Key, object? Value)[] pairs)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            map[key] = value;
        }

        return map;
    }

    private static List<object?> List(params object?[] items) => [.. items];

    /// <summary>读特定文件时抛权限错误的文件系统（其余转发给真磁盘）。</summary>
    private sealed class FaultyFileSystem(string unreadable) : IFileSystem
    {
        private static readonly IFileSystem Inner = PhysicalFileSystem.Instance;

        public bool FileExists(string path) => Inner.FileExists(path);

        public bool DirectoryExists(string path) => Inner.DirectoryExists(path);

        public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) =>
            string.Equals(Path.GetFullPath(path), Path.GetFullPath(unreadable), StringComparison.Ordinal)
                ? Task.FromException<string>(new UnauthorizedAccessException("access denied"))
                : Inner.ReadAllTextAsync(path, cancellationToken);

        public Task WriteAllTextAsync(string path, string contents, CancellationToken cancellationToken = default) =>
            Inner.WriteAllTextAsync(path, contents, cancellationToken);

        public Task AppendAllTextAsync(string path, string contents, CancellationToken cancellationToken = default) =>
            Inner.AppendAllTextAsync(path, contents, cancellationToken);

        public void DeleteFile(string path) => Inner.DeleteFile(path);

        public void CreateDirectory(string path) => Inner.CreateDirectory(path);

        public IReadOnlyList<string> EnumerateFiles(string path, string searchPattern, bool recursive) =>
            Inner.EnumerateFiles(path, searchPattern, recursive);

        public Task ReplaceFileAsync(string source, string destination, CancellationToken cancellationToken = default) =>
            Inner.ReplaceFileAsync(source, destination, cancellationToken);

        public Task<bool> CanWriteAsync(string path, CancellationToken cancellationToken = default) =>
            Inner.CanWriteAsync(path, cancellationToken);
    }
}
