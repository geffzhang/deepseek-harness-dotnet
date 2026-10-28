namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Config;
using Dsh.Schema;

/// <summary><see cref="ConfigSchemaDocument"/> 的判据。</summary>
/// <remarks>
/// <para>
/// <b>裁决者是上游 <c>tests/config-schema.spec.ts</c></b>（601 行）。这一层没有自己的 <c>describe</c>——
/// 它的判据散在 <c>collectConfigSchemas</c> 那 40 多个 <c>it</c> 里（典型的一"条 describe 不是一个面"）。
/// 其中<b>只有 4 个 <c>it</c> 直接调 <c>buildConfigSchemaDocument</c></b>，其余都是
/// <c>collect → document</c> 整条链走到这里。本片只做文档层，所以把链上"由文档决定"的那部分
/// 用<b>手搭的条目</b>重现，收集期的事留给 <c>collect.ts</c> 那一片。
/// </para>
/// <para>
/// <b>期望值全部按 <c>document.ts</c> 的算法反推</b>，另有一个独立的对照物：
/// 上游 <c>apps/cli/tests/expected/dump-config-schema.json</c>——那是黄金输出，
/// 键序与 <c>$defs</c> 的先后从它逐字读出（见 <see cref="OrdersDefinitionsAndDocumentKeysAsTheGoldenOutput"/>）。
/// </para>
/// </remarks>
public class ConfigSchemaDocumentTests
{
    private const string Config0 = "#/$defs/config0";
    private const string UnknownConfig = "#/$defs/unknownConfig";
    private const string EntryList = "#/$defs/entryList";
    private const string IncludeConfigRef = "#/$defs/includeConfig";

    /// <summary>造一个条目。</summary>
    /// <param name="path">结构位置。</param>
    /// <param name="name">插件名。</param>
    /// <param name="id">字面 id。</param>
    /// <param name="status">收集期状态。</param>
    /// <param name="native">原生 schema。</param>
    /// <param name="tree">原生容器身份。</param>
    /// <returns>条目。</returns>
    private static ConfigSchemaEntry Entry(
        string path,
        string? name = null,
        string? id = null,
        ConfigSchemaEntryStatus status = ConfigSchemaEntryStatus.Absent,
        SchemaNode? native = null,
        ConfigSchemaTree? tree = null)
        => new()
        {
            Path = path,
            Name = name,
            Id = id,
            Status = status,
            Native = native,
            Tree = tree,
        };

    /// <summary>造一个 JSON 对象。</summary>
    /// <param name="pairs">键值对。</param>
    /// <returns>对象。</returns>
    private static JsonMap Obj(params (string Key, object? Value)[] pairs)
    {
        var map = new JsonMap();
        foreach (var (key, value) in pairs)
        {
            map.Set(key, value);
        }

        return map;
    }

    /// <summary>造一个 JSON 数组。</summary>
    /// <param name="items">元素。</param>
    /// <returns>数组。</returns>
    private static List<object?> Arr(params object?[] items) => [.. items];

    /// <summary>造一个 <c>!!js</c> 表达式标记（切点后的惰性表示）。</summary>
    /// <param name="code">表达式源码。</param>
    /// <returns>标记对象。</returns>
    private static JsonMap JsExpr(string code) => Obj(("__jsExpr", code));

    /// <summary>判"这份文档认不认这个输入"。</summary>
    /// <param name="dump">文档。</param>
    /// <param name="value">输入。</param>
    /// <param name="definition">拿去判的 <c>$defs</c> 下标。</param>
    /// <returns>通过时 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>与上游 <c>validates()</c> 同形</b>：把 <c>$defs</c> 与 <c>$ref</c> 一起搭成一个根再判。
    /// 少了 <c>$ref</c> 这一层就只能判"文档长得对不对"，判不了"它说的话对不对"。
    /// </remarks>
    private static bool Validates(ConfigSchemaDump dump, object? value, string definition = "entryList")
    {
        var root = new JsonMap();
        root.Set("$schema", dump.Document["$schema"]);
        root.Set("$defs", dump.Definitions);
        root.Set("$ref", "#/$defs/" + definition);
        return JsonSchemaMatch.Matches(root, value);
    }

    /// <summary>把文档序列化出来。</summary>
    /// <param name="dump">文档。</param>
    /// <returns>JSON 文本。</returns>
    private static string Json(ConfigSchemaDump dump) => JsonConfig.Dump(dump.Document);

    /// <summary>同一个原生 schema 被两个条目共用时只投影一次。</summary>
    /// <remarks>
    /// 上游 <c>it('serializes namespace and class Config exports…')</c> 的最后两条
    /// （<c>new Set(configRefs).size === 1</c>）判的就是这里：投影器按<b>节点身份</b>缓存，
    /// 于是 `Schema.object({ port, anotherPort: port })` 那种"一个节点出现两次"的声明
    /// 在文档里也只有一个 <c>config0</c>。判据要<b>两侧都断</b>：引用相同 <b>且</b> <c>$defs</c> 里只有一条。
    /// </remarks>
    [Fact]
    public void ProjectsASharedNativeSchemaOnlyOnce()
    {
        var native = SchemaNode.Object(new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
        {
            ["port"] = SchemaNode.Number(),
        });
        var dump = ConfigSchemaDocument.Build(
            "test",
            [Entry("/0", "server", native: native), Entry("/1", "server", "again", native: native)],
            [],
            []);

        Assert.Equal([Config0, Config0], dump.Entries.Select(entry => entry.ConfigRef));
        Assert.Equal([ConfigSchemaEntryStatus.Schema, ConfigSchemaEntryStatus.Schema], dump.Entries.Select(entry => entry.Status));
        Assert.Equal(
            ["loaderExpression", "entryMetadata", "entryList", "patchList", "unknownConfig", "includeConfig", "includePatch", "config0", "entry", "patch"],
            dump.Definitions.Keys);
        Assert.True(dump.Complete);
    }

    /// <summary>共享一份"带 limitation"的投影时，每个条目都要各自重复那几条诊断。</summary>
    /// <remarks>
    /// 上游 <c>it('repeats projection limitations for every entry sharing a partial Config')</c>：
    /// 诊断是逐条目挂的（<c>path</c> 不同），<b>不是</b>按投影去重。同一个 <c>transform</c> 声明被两行用到时，
    /// 用户看到的是两条诊断，一条指向 <c>/0</c>、一条指向 <c>/2</c>——因为修复动作发生在<b>行</b>上。
    /// </remarks>
    [Fact]
    public void RepeatsLimitationsForEveryEntrySharingAPartialConfig()
    {
        var native = SchemaNode.Transform(SchemaNode.String(), (value, _) => value);
        var dump = ConfigSchemaDocument.Build(
            "test",
            [Entry("/0", "partial", native: native), Entry("/1", "noop"), Entry("/2", "partial", "again", native: native)],
            [],
            []);

        Assert.Equal(
            [ConfigSchemaEntryStatus.Partial, ConfigSchemaEntryStatus.Absent, ConfigSchemaEntryStatus.Partial],
            dump.Entries.Select(entry => entry.Status));
        Assert.Equal(["/0", "/2"], dump.Diagnostics.Select(item => item.Path));
        Assert.Single(dump.Diagnostics.Select(item => item.Message).Distinct());
        Assert.All(dump.Diagnostics, item => Assert.Equal(ConfigSchemaDiagnosticLevel.Warning, item.Level));
        Assert.False(dump.Complete);
    }

    /// <summary>休眠的条目可以不写 config，但 <c>group: true</c> 与"写了 config"照旧要校验。</summary>
    /// <remarks>
    /// <para>
    /// 上游 <c>it('allows disabled config omission without disabling group:true or supplied-config validation')</c>。
    /// Loader 不会初始化一条 <c>disabled</c> 的行（除非 <c>group: true</c> 强制它），所以那条的 <c>config</c>
    /// 可以缺席——这就是 <see cref="ConfigSchemaDocument"/> 里那段 <c>dormant</c> 规则。
    /// </para>
    /// <para>
    /// <b>三个名字全都要判</b>（普通插件 / group / include）：只用 `required` 一条的话，
    /// "容器不建子节点"那半条规则（<c>trees</c>）根本走不到。
    /// </para>
    /// </remarks>
    [Fact]
    public void AllowsDormantEntriesToOmitConfigWithoutDisablingGroupOrSuppliedConfig()
    {
        var dump = ConfigSchemaDocument.Build(
            "test",
            [
                Entry("/0", "required", native: SchemaNode.String().Required()),
                Entry("/1", "cordis:group", tree: ConfigSchemaTree.Group),
                Entry("/2", "cordis:include", tree: ConfigSchemaTree.Include),
            ],
            [],
            []);

        foreach (var name in new[] { "required", "cordis:group", "cordis:include" })
        {
            Assert.True(Validates(dump, Arr(Obj(("name", name), ("disabled", true)))));
            Assert.True(Validates(dump, Arr(Obj(("name", name), ("disabled", JsExpr("ctx.disabled"))))));
            foreach (var disabled in new object?[] { false, null })
            {
                Assert.False(Validates(dump, Arr(Obj(("name", name), ("disabled", disabled)))));
            }

            Assert.False(Validates(dump, Arr(Obj(("name", name)))));
            Assert.False(Validates(dump, Arr(Obj(("name", name), ("disabled", true), ("group", true)))));
        }

        // 休眠只免掉"缺席"，不免掉"写了就得对"。
        Assert.False(Validates(dump, Arr(Obj(("name", "required"), ("disabled", true), ("config", 3)))));

        var children = Arr(Obj(("name", "required")));
        Assert.False(Validates(dump, Arr(Obj(("name", "cordis:group"), ("config", children)))));
        Assert.True(Validates(dump, Arr(Obj(("name", "cordis:group"), ("disabled", true), ("config", children)))));
        Assert.False(Validates(dump, Arr(Obj(("name", "cordis:group"), ("disabled", true), ("group", true), ("config", children)))));

        var include = Obj(("path", "./plugins.yml"), ("initial", children));
        Assert.False(Validates(dump, Arr(Obj(("name", "cordis:include"), ("config", include)))));
        Assert.True(Validates(dump, Arr(Obj(("name", "cordis:include"), ("disabled", JsExpr("ctx.disabled")), ("config", include)))));
    }

    /// <summary>不拒绝缺席的 projection 不产生 <c>dormant</c> 分支。</summary>
    /// <remarks>
    /// <b>这条是上一条的另一半。</b> <c>dormant</c> 只在那条规则<b>所有</b>候选都"缺席即拒"时才生成；
    /// 少了这条判据，把 <c>requiredConfigs</c> 的判断写成恒真也能让上一条全绿
    /// ——那种时候 <c>{ name: 'optional' }</c> 会被误拒。
    /// </remarks>
    [Fact]
    public void OmitsTheDormantBranchWhenTheProjectionAcceptsOmission()
    {
        var dump = ConfigSchemaDocument.Build("test", [Entry("/0", "optional", native: SchemaNode.Number())], [], []);

        Assert.True(Validates(dump, Arr(Obj(("name", "optional")))));
        // allOf[0] 是 entryMetadata，之后按"名字首次出现"排行：cordis:group、cordis:include、然后才是 optional。
        var entry = (JsonMap)dump.Definitions["entry"]!;
        var rules = (List<object?>)entry["allOf"]!;
        var rule = (JsonMap)rules[^1]!;
        var then = (JsonMap)rule["then"]!;
        Assert.False(then.ContainsKey("if"));
        Assert.Null(then["required"]);
    }

    /// <summary>同一个插件名有两种解析时，条目规则是两者的并。</summary>
    /// <remarks>
    /// 上游 <c>it('keeps different resolutions of one plugin name explicit instead of selecting one arbitrarily')</c>：
    /// 模块解析取决于条目所在的树，文档层<b>不知道</b>哪一份会被用上，所以既不随便挑一个，
    /// 也不把两者都当必须满足——判据只能是并集，并让整份文档 <c>complete: false</c>。
    /// <b>那句话逐字钉住</b>（用户会在诊断里读到它）。
    /// </remarks>
    [Fact]
    public void AcceptsTheUnionWhenOnePluginNameHasTwoCollectedSchemas()
    {
        var dump = ConfigSchemaDocument.Build(
            "test",
            [
                Entry("/0", "./plugin.js", native: SchemaNode.Number()),
                Entry("/1", "./plugin.js", native: SchemaNode.String()),
            ],
            [],
            []);

        Assert.False(dump.Complete);
        Assert.NotEqual(dump.Entries[0].ConfigRef, dump.Entries[1].ConfigRef);
        Assert.True(Validates(dump, Arr(Obj(("name", "./plugin.js"), ("config", 3)))));
        Assert.True(Validates(dump, Arr(Obj(("name", "./plugin.js"), ("config", "value")))));
        Assert.False(Validates(dump, Arr(Obj(("name", "./plugin.js"), ("config", true)))));
        Assert.Equal(
            "Plugin \"./plugin.js\" has multiple collected schemas; entry validation accepts their union "
            + "because module resolution depends on the owning tree.",
            Assert.Single(dump.Diagnostics).Message);
    }

    /// <summary>没有拿到 schema 的那种解析保持开放，但不放松已知目标。</summary>
    /// <remarks>
    /// 上游 <c>it.each(['unsupported','error'])('keeps an %s alternate resolution open…')</c>（两次执行）。
    /// 两种状态在文档层的处理必须一致：都挂 <c>unknownConfig</c>（"未知配置"不是"禁止字段"），
    /// 而<b>已知</b>那条的补丁约束照旧生效——一侧放松、一侧收紧，缺一条就只剩半边。
    /// </remarks>
    /// <param name="status">收集期状态。</param>
    [Theory]
    [InlineData(ConfigSchemaEntryStatus.Unsupported)]
    [InlineData(ConfigSchemaEntryStatus.Error)]
    public void KeepsAnAlternateResolutionWithoutASchemaOpen(ConfigSchemaEntryStatus status)
    {
        var known = Entry("/0", "./plugin.js", "known", ConfigSchemaEntryStatus.Schema, SchemaNode.Number());
        var other = Entry("/1", "./plugin.js", status: status);
        var dump = ConfigSchemaDocument.Build("test", [known, other], [new("known", known)], []);

        Assert.False(dump.Complete);
        Assert.Equal(UnknownConfig, dump.Entries[1].ConfigRef);
        Assert.True(Validates(dump, Arr(Obj(("name", "./plugin.js"), ("config", "value")))));
        Assert.False(Validates(dump, Arr(Obj(("id", "known"), ("config", "value"))), "patchList"));
        Assert.Contains("multiple collected schemas", string.Join('\n', dump.Diagnostics.Select(item => item.Message)));
    }

    /// <summary>索引里有一条目标、但收集结果里没有它时，用 <c>unknownConfig</c>。</summary>
    /// <remarks>
    /// 上游 <c>it('uses an unknown schema for an indexed target without a collected declaration')</c>。
    /// 这条同时是"按引用认实体"的反面：<b>找不到</b>的时候要落到 <c>unknownConfig</c>，
    /// 而不是抛「怎么可能没有」。
    /// </remarks>
    [Fact]
    public void UsesUnknownConfigForAnIndexedTargetWithoutACollectedDeclaration()
    {
        var missing = Entry("/0", "missing", "missing", ConfigSchemaEntryStatus.Error);
        var dump = ConfigSchemaDocument.Build("test", [], [new("missing", missing)], []);

        Assert.True(Validates(dump, Arr(Obj(("id", "missing"), ("config", "value"))), "patchList"));
    }

    /// <summary>目标条目没有字面插件名时，<b>不生成</b>补丁规则。</summary>
    /// <remarks>
    /// 上游 <c>it('does not retain a stale patch constraint after an invalid duplicate-id row')</c> 后半段：
    /// 名字缺席意味着"这一行畸形"，此时对 id 下约束会把一份合法补丁误拒。
    /// 留旧约束同样错——所以判据是"这条 id 在 <c>patchList</c> 里<b>完全自由</b>"。
    /// </remarks>
    [Fact]
    public void SkipsPatchRulesForTargetsWithoutALiteralName()
    {
        var unnamed = Entry("/0", id: "bad", status: ConfigSchemaEntryStatus.Error);
        var dump = ConfigSchemaDocument.Build("test", [unnamed], [new("bad", unnamed)], []);

        // 没有名字的条目也不该出现在 entry 的规则表里：只剩两个内置名字（+ entryMetadata 那条）。
        var entry = (JsonMap)dump.Definitions["entry"]!;
        Assert.Equal(3, ((List<object?>)entry["allOf"]!).Count);
        Assert.True(Validates(dump, Arr(Obj(("id", "bad"), ("config", "unknown"))), "patchList"));
        Assert.Equal(UnknownConfig, dump.Entries[0].ConfigRef);
        Assert.False(dump.Complete);
    }

    /// <summary>已知插件的条目与补丁都按投影出来的 schema 校验，纯元数据补丁不受约束。</summary>
    /// <remarks>
    /// 上游 <c>it('validates known entry Config and whole-config patches while keeping metadata-only patches valid')</c>。
    /// 补丁那侧的三个条件（<b>id 相等</b>、<b>不是 insert</b>、<b>name 为空或等于原名</b>）缺一个就会
    /// 把"改名补丁"也按旧 schema 判——那正是上游刻意排除的情形。
    /// </remarks>
    [Fact]
    public void ValidatesKnownConfigAndWholeConfigPatchesOnly()
    {
        var native = SchemaNode.Object(new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
        {
            ["port"] = SchemaNode.Number().Required(),
        });
        var server = Entry("/0", "server", "server", ConfigSchemaEntryStatus.Schema, native);
        var dump = ConfigSchemaDocument.Build("test", [server], [new("server", server)], []);

        Assert.True(Validates(dump, Arr(Obj(("name", "server"), ("config", Obj(("port", 8080.0))), ("extra", "metadata")))));
        Assert.False(Validates(dump, Arr(Obj(("name", "server")))));
        Assert.False(Validates(dump, Arr(Obj(("name", "server"), ("config", Obj(("port", "wrong")))))));
        Assert.True(Validates(dump, Arr(Obj(("name", "new-plugin"), ("config", Obj(("arbitrary", true)))))));

        Assert.True(Validates(dump, Arr(Obj(("id", "server"), ("disabled", true))), "patchList"));
        Assert.False(Validates(dump, Arr(Obj(("id", "server"), ("config", Obj(("port", "wrong"))))), "patchList"));
        Assert.False(Validates(dump, Arr(Obj(("id", "server"), ("config", new JsonMap()))), "patchList"));

        // 改名补丁按新名字走，旧 schema 不再适用。
        Assert.True(Validates(dump, Arr(Obj(("id", "server"), ("name", "not-server"), ("config", "ignored"))), "patchList"));

        // 带 insert 的补丁是"新增条目"，不是"替换这一条的 config"——旧 schema 同样不适用。
        Assert.True(Validates(dump, Arr(Obj(("id", "server"), ("insert", Arr()), ("config", "ignored"))), "patchList"));
        Assert.True(Validates(dump, Arr(Obj(("config", new JsonMap()))), "patchList"));
        Assert.True(Validates(dump, Arr(Obj(("id", "new-id"), ("config", new JsonMap()))), "patchList"));
    }

    /// <summary>补丁骨架接受空对象、空 id 与"只有 config"的形状。</summary>
    /// <remarks>
    /// 上游 <c>it('does not validate contents of an insertion that Loader skips')</c> 的循环：
    /// <c>{} </c>、<c>{ config: {} }</c>、<c>{ id: '', config: {} }</c> 在 <c>patchList</c> 与 <c>includePatch</c>
    /// 上都过。空 id 的补丁是<b>合法</b>的（Loader 跳过它并告警），schema 不该把"会被跳过"说成"不合法"。
    /// </remarks>
    [Fact]
    public void AcceptsEmptyAndIdlessPatchesInBothPatchLists()
    {
        var dump = ConfigSchemaDocument.Build("test", [Entry("/0", "noop")], [], []);

        foreach (var definition in new[] { "patchList", "includePatch" })
        {
            foreach (var value in new object?[] { Obj(), Obj(("config", new JsonMap())), Obj(("id", string.Empty), ("config", new JsonMap())) })
            {
                var input = definition == "patchList" ? Arr(value) : value;
                Assert.True(Validates(dump, input, definition), definition);
            }
        }
    }

    /// <summary>元数据按 Loader 的宽严来判：<c>inject</c>/<c>isolate</c>/<c>intercept</c> 各有自己的形状。</summary>
    /// <remarks>
    /// 上游 <c>it('describes Loader metadata and anonymous insertion separately from config replacement')</c>。
    /// <c>isolate</c> 的值只允许 <c>true</c> 或字符串——<c>false</c> 会被 Loader 当成"没有这一项"，
    /// 写出来就是误导；<c>id</c> 必须是字面字符串（表达式在补丁索引里没法定位）。
    /// </remarks>
    [Fact]
    public void ValidatesLoaderMetadataShapes()
    {
        var native = SchemaNode.Object(new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
        {
            ["port"] = SchemaNode.Number().Required(),
        });
        var server = Entry("/0", "server", "group", ConfigSchemaEntryStatus.Schema, native);
        var dump = ConfigSchemaDocument.Build(
            "test",
            [server, Entry("/1", "cordis:group", "group", tree: ConfigSchemaTree.Group)],
            [new("group", server)],
            []);

        var config = Obj(("port", 8080.0));
        Assert.True(Validates(dump, Arr(Obj(
            ("name", "server"),
            ("config", config),
            ("inject", Obj(("tools", Obj(("required", false))))),
            ("isolate", Obj(("tools", true), ("llm", "shared"))),
            ("intercept", null)))));
        Assert.False(Validates(dump, Arr(Obj(("name", "server"), ("config", config), ("isolate", Obj(("tools", false)))))));
        Assert.False(Validates(dump, Arr(Obj(("name", "server"), ("config", config), ("inject", 1)))));
        Assert.False(Validates(dump, Arr(Obj(("name", "server"), ("config", config), ("id", JsExpr("not literal"))))));

        // 插入是"新增条目"，不是"替换整个 config"。
        Assert.True(Validates(dump, Arr(Obj(("id", "group"), ("insert", Arr(Obj(("name", "server"), ("config", config)))))), "patchList"));
    }

    /// <summary>容器的配置保持字面，但普通插件配置里可以有表达式。</summary>
    /// <remarks>
    /// 上游 <c>it('allows config and disabled expressions but keeps Include and Group containers literal')</c>。
    /// 这是<b>同一份文档里两个方向相反</b>的规则：<c>group</c> 的 config 是子条目列表、<c>include</c> 的
    /// <c>path</c> 要被当文件名打开，两者都不能是表达式；而条目的 <c>config</c> 与 <c>disabled</c> 可以。
    /// 只判一侧（比如只判"表达式被拒"）时，把 <c>disabled</c> 的表达式接受度一起删掉也能全绿。
    /// </remarks>
    [Fact]
    public void KeepsContainerConfigLiteralWhileAllowingEntryExpressions()
    {
        var native = SchemaNode.Object(new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
        {
            ["ports"] = SchemaNode.Array(SchemaNode.Number()).Required(),
        });
        var dump = ConfigSchemaDocument.Build(
            "test",
            [
                Entry("/0", "server", native: native),
                Entry("/1", "cordis:group", tree: ConfigSchemaTree.Group),
                Entry("/2", "cordis:include", tree: ConfigSchemaTree.Include),
            ],
            [],
            []);

        Assert.True(Validates(dump, Arr(Obj(
            ("name", "server"),
            ("config", Obj(("ports", Arr(JsExpr("ctx.port"))))),
            ("disabled", JsExpr("ctx.disabled"))))));
        Assert.True(Validates(dump, Arr(Obj(("name", "server"), ("config", JsExpr("ctx.config"))))));
        Assert.False(Validates(dump, Arr(Obj(("name", "cordis:group"), ("config", JsExpr("ctx.entries"))))));
        Assert.False(Validates(dump, Arr(Obj(("name", "cordis:include"), ("config", Obj(("path", JsExpr("ctx.path"))))))));
        var childWithExpression = Obj(("name", "server"), ("config", JsExpr("ctx.config")));
        var includeWithExpression = Obj(
            ("name", "cordis:include"),
            ("config", Obj(
                ("path", "./plugins.yml"),
                ("initial", Arr(childWithExpression)))));
        Assert.True(Validates(dump, Arr(includeWithExpression)));
    }

    /// <summary>投影器抛异常时只把这一条标成 error，其余条目照旧。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游没有能红的用例</b>（它的 <c>project()</c> 只在 volatile 位置非法时抛，而收集期先一步把那种
    /// 声明标成 error 了），本仓自己补一条：一个插件声明炸掉不该让整份 <c>--dump-config-schema</c> 失败
    /// ——那正是这条 <c>catch</c> 的全部理由。
    /// </para>
    /// <para>
    /// 消息<b>逐字钉住</b>：它是投影器唯一抛得出的那句话，而这段代码的价值就在于"原样转述"。
    /// </para>
    /// </remarks>
    [Fact]
    public void ReportsProjectionFailureAsOneErrorDiagnostic()
    {
        var broken = SchemaNode.Array(SchemaNode.String().Volatile());
        var dump = ConfigSchemaDocument.Build(
            "test",
            [Entry("/0", "broken", native: broken), Entry("/1", "server", native: SchemaNode.Number())],
            [],
            []);

        Assert.Equal([ConfigSchemaEntryStatus.Error, ConfigSchemaEntryStatus.Schema], dump.Entries.Select(entry => entry.Status));
        Assert.Equal(UnknownConfig, dump.Entries[0].ConfigRef);
        Assert.Equal(Config0, dump.Entries[1].ConfigRef);
        var diagnostic = Assert.Single(dump.Diagnostics);
        Assert.Equal(ConfigSchemaDiagnosticLevel.Error, diagnostic.Level);
        Assert.Equal("/0", diagnostic.Path);
        Assert.Equal(
            "config/inner: volatile fields require a fixed object path without an enclosing volatile field",
            diagnostic.Message);

        // 序列化出来的那一格也要对：`level` 是用户与 CI 都读的字符串，枚举对不代表它写对了。
        var rendered = (JsonMap)((List<object?>)((JsonMap)dump.Document["x-cordis"]!)["diagnostics"]!)[0]!;
        Assert.Equal("error", rendered["level"]);
        Assert.False(dump.Complete);

        // 失败那一条不该在 $defs 里留下半份 config0，成功的也不能被它挤掉。
        Assert.Equal(Config0, dump.Entries[1].ConfigRef);
        Assert.DoesNotContain("config1", dump.Definitions.Keys);
    }

    /// <summary>诊断按条目位置重排，但调用方带来的那几条保持在最前面且不被改动。</summary>
    /// <remarks>
    /// 上游 <c>it('includes caller composition diagnostics without mutating them')</c>。
    /// 两个方向都要断：<b>顺序</b>（无 path 的排最前，因为上游给它们位置 <c>-1</c>）与
    /// <b>不可变</b>（返回的是复制品，调用方的列表事后仍只有两条）。
    /// </remarks>
    [Fact]
    public void SortsDiagnosticsByEntryPositionWithoutMutatingCallers()
    {
        var initial = new List<ConfigSchemaDiagnostic>
        {
            new(ConfigSchemaDiagnosticLevel.Error, "bundle could not be loaded"),
            new(ConfigSchemaDiagnosticLevel.Warning, "overlay target was not found"),
        };
        // ⚠️ 这里必须让"推入顺序"与"位置顺序"**不同**：同一个循环推出来的诊断本来就跟条目同序，
        // 那样即使把排序删掉也读不出差别。所以带一条 path='/1' 的调用方诊断——它先于循环推入，
        // 却属于后面那个条目。
        initial.Add(new(ConfigSchemaDiagnosticLevel.Warning, "late caller diagnostic") { Path = "/1" });
        var native = SchemaNode.Transform(SchemaNode.String(), (value, _) => value);
        var dump = ConfigSchemaDocument.Build(
            "test",
            [Entry("/0", "first", native: native), Entry("/1", "second", native: native)],
            [],
            initial);

        Assert.Equal([null, null, "/0", "/1", "/1"], dump.Diagnostics.Select(item => item.Path));
        Assert.Equal("bundle could not be loaded", dump.Diagnostics[0].Message);
        Assert.Equal("overlay target was not found", dump.Diagnostics[1].Message);
        Assert.Equal("late caller diagnostic", dump.Diagnostics[3].Message);
        var rendered = ((List<object?>)xcordisOf(dump)["diagnostics"]!).Cast<JsonMap>().ToList();
        Assert.Equal(["level", "message"], rendered[0].Keys);
        Assert.Equal(["level", "path", "message"], rendered[2].Keys);
        Assert.Equal(3, initial.Count);
        Assert.NotSame(initial, dump.Diagnostics);
    }

    private static JsonMap xcordisOf(ConfigSchemaDump dump) => (JsonMap)dump.Document["x-cordis"]!;

    /// <summary><c>complete</c> 由三个条件共同决定，<c>absent</c> 不算缺陷。</summary>
    /// <remarks>
    /// 上游那句 <c>complete</c> 是三段 <c>&amp;&amp;</c>（§160 M8 的同形）：只写一侧时，
    /// 删掉另外两条判断照样绿。所以这里把三条<b>分别</b>打一遍，再加一条"全干净"和一条
    /// "只有 absent"的对照——最后那条是"别把正常情形当缺陷"。
    /// </remarks>
    [Fact]
    public void ComputesCompleteFromErrorsPartialEntriesAndAmbiguousNames()
    {
        Assert.True(ConfigSchemaDocument.Build("test", [Entry("/0", "noop")], [], []).Complete);
        Assert.True(ConfigSchemaDocument.Build("test", [Entry("/0", "plain", native: SchemaNode.Number())], [], []).Complete);

        Assert.False(ConfigSchemaDocument.Build(
            "test",
            [Entry("/0", "noop")],
            [],
            [new(ConfigSchemaDiagnosticLevel.Error, "boom")]).Complete);

        // 只有 warning 不算缺陷：否则"投影带 limitation"和"调用方有话说"会被混成一条。
        Assert.True(ConfigSchemaDocument.Build(
            "test",
            [Entry("/0", "plain", native: SchemaNode.Number())],
            [],
            [new(ConfigSchemaDiagnosticLevel.Warning, "just a warning")]).Complete);

        Assert.False(ConfigSchemaDocument.Build(
            "test",
            [Entry("/0", "partial", native: SchemaNode.Transform(SchemaNode.String(), (value, _) => value))],
            [],
            []).Complete);

        Assert.False(ConfigSchemaDocument.Build(
            "test",
            [Entry("/0", "x", native: SchemaNode.Number()), Entry("/1", "x", native: SchemaNode.String())],
            [],
            []).Complete);

        Assert.False(ConfigSchemaDocument.Build(
            "test",
            [Entry("/0", "x", status: ConfigSchemaEntryStatus.Unsupported)],
            [],
            []).Complete);
    }

    /// <summary>条目在 <c>x-cordis.entries</c> 里的键序与 <c>native</c> 的缺席。</summary>
    /// <remarks>
    /// <b>键序是契约</b>（<c>--dump-config-schema</c> 逐字节打印它），而 <c>tree</c> 排在
    /// <c>configRef</c> <b>之前</b>是 collect 与 document 两处赋值顺序的合成结果。
    /// <c>native</c> 必须不出现：它是 Schemastery 节点，序列化出来是垃圾。
    /// </remarks>
    [Fact]
    public void RendersEntryKeysInLoaderOrderWithoutTheNativeNode()
    {
        var dump = ConfigSchemaDocument.Build(
            "test",
            [
                Entry("/0", "cordis:group", "group", ConfigSchemaEntryStatus.Absent, tree: ConfigSchemaTree.Group),
                Entry("/1", "noop"),
            ],
            [],
            []);
        var xcordis = (JsonMap)dump.Document["x-cordis"]!;
        var entries = (List<object?>)xcordis["entries"]!;

        Assert.Equal(["path", "id", "name", "status", "tree", "configRef"], ((JsonMap)entries[0]!).Keys);
        Assert.Equal(["path", "name", "status", "configRef"], ((JsonMap)entries[1]!).Keys);
        Assert.Equal(EntryList, ((JsonMap)entries[0]!)["configRef"]);
        Assert.Equal(IncludeConfigRef, "#/$defs/includeConfig");
        Assert.DoesNotContain("native", Json(dump), StringComparison.Ordinal);
    }

    /// <summary>文档顶层与 <c>$defs</c> 的键序照黄金输出。</summary>
    /// <remarks>
    /// 对照物是上游 <c>apps/cli/tests/expected/dump-config-schema.json</c>：顶层八键与
    /// <c>$defs</c> 的"七个前置 + <c>configN</c> + <c>entry</c> + <c>patch</c>"都是从那里面读出来的。
    /// 这条判据的形状是"顺序"，所以它挡不住改文案——文案由
    /// <see cref="PinsUserVisibleSentences"/> 管。
    /// </remarks>
    [Fact]
    public void OrdersDefinitionsAndDocumentKeysAsTheGoldenOutput()
    {
        var dump = ConfigSchemaDocument.Build("test", [Entry("/0", "plain", native: SchemaNode.Number())], [], []);

        Assert.Equal(
            ["$schema", "title", "description", "$comment", "type", "items", "$defs", "x-cordis"],
            dump.Document.Keys);
        Assert.Equal(["profile", "complete", "entries", "diagnostics", "patchSchema"], ((JsonMap)dump.Document["x-cordis"]!).Keys);
        Assert.Equal(
            ["loaderExpression", "entryMetadata", "entryList", "patchList", "unknownConfig", "includeConfig", "includePatch", "config0", "entry", "patch"],
            dump.Definitions.Keys);
        Assert.Equal(
            ["id", "name", "config", "group", "disabled", "inject", "intercept", "isolate"],
            ((JsonMap)((JsonMap)dump.Definitions["entryMetadata"]!)["properties"]!).Keys);
        Assert.Equal(["type", "required", "properties", "description"], ((JsonMap)dump.Definitions["includeConfig"]!).Keys);
        Assert.Equal(["type", "allOf", "properties", "description"], ((JsonMap)dump.Definitions["includePatch"]!).Keys);
        Assert.Equal("Cordis configuration for profile test", dump.Document["title"]);
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", dump.Document["$schema"]);
        Assert.Equal("#/$defs/patchList", ((JsonMap)dump.Document["x-cordis"]!)["patchSchema"]);
    }

    /// <summary>投影自带的 <c>$defs</c> 必须并进文档，否则引用悬空。</summary>
    /// <remarks>
    /// <para>
    /// <b>递归 schema 的根值就是一条 <c>$ref</c></b>：投影器把循环部分放进自己的定义表
    /// （<c>config0Recursive0</c>），文档层不并进来就是一条悬空引用——而"解析不到"在 JSON Schema 里
    /// 不是错误，是<b>静默通过</b>。所以判据不能只数 <c>$defs</c> 的键，还得拿一份嵌套值真跑一遍。
    /// </para>
    /// <para>
    /// 夹具照 <c>SchemaProjectorTests</c> 那条的写法：<b>先把字段表交给节点再往里塞</b>
    /// ——本仓 <c>Set</c> 是写时复制（<c>C040</c>），照抄上游的链式 <c>Set</c> 写不出递归。
    /// </para>
    /// </remarks>
    [Fact]
    public void MergesProjectionDefinitionsSoRecursiveReferencesResolve()
    {
        var fields = new Dictionary<string, SchemaNode>(StringComparer.Ordinal);
        var recursive = SchemaNode.Object(fields);
        fields["children"] = SchemaNode.Array(recursive);

        var dump = ConfigSchemaDocument.Build("test", [Entry("/0", "tree", native: recursive)], [], []);

        Assert.Equal(
            ["loaderExpression", "entryMetadata", "entryList", "patchList", "unknownConfig", "includeConfig", "includePatch", "config0", "config0Recursive0", "entry", "patch"],
            dump.Definitions.Keys);
        var leaf = Obj(("children", Arr()));
        var nested = Obj(("children", Arr(leaf)));
        Assert.True(Validates(dump, Arr(Obj(("name", "tree"), ("config", nested)))));
        Assert.False(Validates(dump, Arr(Obj(("name", "tree"), ("config", Obj(("children", Arr(3.0))))))));
    }

    /// <summary>用户会读到的那几句话逐字不变。</summary>
    /// <remarks>
    /// <b>文案也是判据。</b> 上游的 <c>description</c>/<c>$comment</c> 是 <c>--dump-config-schema</c>
    /// 的产出，谁抄错一个字都不会有别的判据发现。这里钉三条最容易在搬运里走样的：
    /// <c>includeConfig.path</c> 的"不是表达式"、<c>unknownConfig</c> 的"未知不是禁止"、
    /// 以及 <c>disabled</c> 的"Loader 会把别的真值也当禁用，这份 schema 拒绝它们"。
    /// </remarks>
    [Fact]
    public void PinsUserVisibleSentences()
    {
        var dump = ConfigSchemaDocument.Build("test", [], [], []);
        var include = (JsonMap)dump.Definitions["includeConfig"]!;
        var path = (JsonMap)((JsonMap)include["properties"]!)["path"]!;
        var metadata = (JsonMap)((JsonMap)dump.Definitions["entryMetadata"]!)["properties"]!;

        Assert.Equal(
            "YAML/JSON filename resolved relative to the owning Loader tree. This field is literal, not a !!js expression.",
            path["description"]);
        Assert.Equal(
            "No projected Config schema is available; this is unknown configuration, not a prohibition on fields.",
            ((JsonMap)dump.Definitions["unknownConfig"]!)["$comment"]);
        Assert.Equal(
            "Boolean or !!js expression. The Loader coerces other truthy values as disabled; this schema rejects them.",
            ((JsonMap)metadata["disabled"]!)["description"]);
        Assert.Equal(
            "An insert appends entries, optionally inside the group identified by id. Other patches replace supplied "
            + "fields; config is replaced wholesale, not deep-merged. A truthy name asserts the existing plugin name "
            + "rather than renaming it. Unknown targets and non-insert patches without a nonempty id are warned and skipped.",
            ((JsonMap)dump.Definitions["patch"]!)["description"]);
        Assert.Equal(8, ((JsonMap)metadata).Count);
    }
}
