namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Config;
using Dsh.Schema;

/// <summary>
/// <c>description</c> 这个 meta 键的<b>对象形式</b>与 <c>badges</c>（<c>C224</c> 的 §368 第二支）。
/// </summary>
/// <remarks>
/// <para>
/// <b>裁决者是上游 <c>tests/schemastery-json-schema.spec.ts</c> 的三条 <c>it</c></b>：
/// <c>:317</c> 本地化表＋展示元数据、<c>:423</c> 三档「没有英文条目」、
/// <c>:541</c> 不可表示的 description 不执行回调；以及 <c>projector.ts:399-408</c>
/// （整表写 <c>x-cordis.descriptions</c>，再按 <c>en</c> → <c>''</c> → 首值降级）
/// 与 <c>:414</c>（<c>badges</c> 在键表里）。
/// </para>
/// <para>
/// <b>⚠️ 上游 <c>:322</c> 的 <c>JSON.stringify(...).toContain('凭据引用')</c> 不能照抄。</b>
/// 本仓 <c>JsonConfig.Dump</c> 会把非 ASCII 转成 <c>\uXXXX</c>，照抄那句连写错都会绿。
/// 按 §198 改钉等价后果：<c>x-cordis.descriptions["zh"]</c> 的<b>逐字值</b>。
/// </para>
/// <para>
/// <b>这五条只收两支。</b> <c>role</c> 第二参数、<c>extra('default', …)</c> 任意键、
/// 其余 meta 键的键位图、布尔键「内层显式写 false」、「抛非 <c>Error</c> 的 getter」
/// 与「声明不全的原生节点」仍不可表达，<c>C224</c> 因此保持 <c>gap</c>。
/// ⚠️ **§372 时效标注**：上面把「<c>role</c> 第二参数」列成不可表达，是 §163 时点的快照，
/// 按 §337 保留作历史。§372 已收口这一支：上游 <c>vendor/schemastery/src/index.ts:464</c>
/// 的 <c>role(role, extra)</c> 写的就是 <c>meta.extra</c>，而本仓 <c>SchemaMeta.Extra</c>、
/// <c>SchemaNode.Extra(object?)</c> 与投影器搬运 <c>extra</c> 那一行三件齐备却零消费者；
/// <c>Role(string, object?)</c> 接上第二参数、<c>SchemaMeta.ExtraPresent</c> 让 lazy 合并
/// 按有键覆盖，落点见 <c>RoleExtraTests</c>。⚠️ 逐格重判同批候选：
/// <c>extra('default', …)</c> 的 <c>default</c> 一格在本仓由 <c>Default(object?)</c> 表达
/// （入口名不同、可观察形状相同）；其余 meta 键的键位图、布尔键「内层显式写 false」、
/// 「抛非 <c>Error</c> 的 getter」与「声明不全的原生节点」仍是真差，
/// <c>C224</c> **仍保持 <c>gap</c>**。
/// </para>
/// ⚠️ **§373 时效标注**：上面把「布尔键『内层显式写 false』／其余 meta 键的键位图」
/// 整条列成不可表达，是 §163–§372 的时点快照，按 §337 保留作历史。
/// §373 已收口五个布尔键（<c>required</c>／<c>loose</c>／<c>hidden</c>／
/// <c>disabled</c>／<c>collapse</c>）：上游 <c>vendor/schemastery/src/index.ts:390-398</c>
/// 的 setter 能写显式 <c>false</c>，<c>projector.ts:411</c> 的 <c>copy</c> 只跳过
/// <c>undefined</c>，<c>:216</c>／<c>:222</c> 按 <c>Object.hasOwn</c> 判；
/// <c>SchemaMeta</c> 加五格显式键标记，<c>Copy</c>／<c>MergeMeta</c>／
/// <c>PropagatesMetadata</c> 三处改判，落点见 <c>BooleanMetaKeyTests</c>。
/// ⚠️ <c>volatile</c> 不在上游 setter 表、本仓无显式 <c>false</c> 入口，按实测不动；
/// 任意未知 meta 键、非 Error getter、声明不全的原生节点仍是真差，
/// <c>C224</c> **仍保持 <c>gap</c>**。
/// </remarks>
public sealed class LocalizedDescriptionTests
{
    private static ConfigProjection Project(SchemaNode schema) => new SchemaProjector().Project(schema, "test");

    /// <summary>按插入顺序造本地化表（上游 <c>Object.values(...)[0]</c> 的「首值」靠它）。</summary>
    private static IReadOnlyDictionary<string, object?> Table(params (string Key, object? Value)[] entries)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            map[key] = value;
        }

        return map;
    }

    private static string Json(ConfigProjection result)
    {
        var root = new JsonMap();
        root.Set("schema", result.Schema);
        root.Set("definitions", result.Definitions);
        return JsonConfig.Dump(root);
    }

    private static JsonMap Cordis(ConfigProjection result) => Assert.IsType<JsonMap>(result.Schema["x-cordis"]);

    private static bool Accepts(ConfigProjection result, object? value)
    {
        var definitions = result.Definitions.Copy();
        definitions.Set("loaderExpression", SchemaProjector.LoaderExpressionSchema);

        var document = new JsonMap();
        document.Set("$defs", definitions);
        document.Set("allOf", new List<object?> { result.Schema });
        return JsonSchemaMatch.Matches(document, value);
    }

    /// <summary>上游 <c>:317</c>：整表保真、<c>en</c> 出一条 description、展示元数据照写。</summary>
    /// <remarks>
    /// <b>正对照是字符串形式。</b> 只判「本地化表写得出整表」时，
    /// 「一律写整表」也全绿；字符串档必须不写 <c>descriptions</c>。
    /// </remarks>
    [Fact]
    public void PreservesALocalizedDescriptionTableBesideItsEnglishFallback()
    {
        var schema = SchemaNode.String()
            .Role("credential-ref")
            .Hidden()
            .Collapse()
            .Disabled()
            .Link("https://example.com")
            .Comment("Credential name")
            .Descriptions(Table(("en", "Credential reference"), ("zh", "凭据引用")));

        var result = Project(schema);
        var json = Json(result);

        Assert.Contains("credential-ref", json, StringComparison.Ordinal);
        Assert.Contains("Credential reference", json, StringComparison.Ordinal);
        Assert.Equal("Credential reference", Assert.IsType<string>(result.Schema["description"]));

        var cordis = Cordis(result);
        // 位置也是判据：整表要写在 x-cordis 里、且排在展示键之前。
        Assert.Equal("descriptions", cordis.Keys[0]);
        Assert.Equal("credential-ref", Assert.IsType<string>(cordis["role"]));
        var table = Assert.IsType<JsonMap>(cordis["descriptions"]);
        Assert.Equal(new[] { "en", "zh" }, table.Keys);
        Assert.Equal("Credential reference", Assert.IsType<string>(table["en"]));
        // 上游 :322 钉的是 JSON 文本里的中文；本仓序列化会转义，改钉字典逐字值。
        Assert.Equal("凭据引用", Assert.IsType<string>(table["zh"]));
        Assert.Empty(result.Limitations);

        var plain = Project(SchemaNode.String()
            .Description("Credential reference")
            .Link("https://example.com")
            .Comment("Credential name"));
        Assert.Equal("Credential reference", Assert.IsType<string>(plain.Schema["description"]));
        Assert.False(Cordis(plain).ContainsKey("descriptions"));
    }

    /// <summary>上游 <c>:423</c> 的三档，外加「<c>en</c> 优先」与「<c>en</c> 是 null 时继续降级」。</summary>
    /// <remarks>
    /// <b>属性组合 ≠ 固定单点</b>：五档各自跑完并逐位对比。
    /// 只判其中一档时，「一律取首值」或「一律不写 description」都能全绿；
    /// 空表那一档必须仍带 <c>descriptions</c> 键，否则「把空表当没写」也全绿。
    /// </remarks>
    [Fact]
    public void FallsBackThroughBlankAndFirstValueWithoutAnEnglishEntry()
    {
        var rows = new (string Name, IReadOnlyDictionary<string, object?> Table)[]
        {
            ("blank", Table(("", "Default language"))),
            ("zh", Table(("zh", "中文"))),
            ("empty", Table()),
            ("precedence", Table(("", "Default language"), ("en", "English"), ("zh", "中文"))),
            ("enNull", Table(("en", null), ("", "Default language"))),
        };

        var actual = new List<string?>();
        foreach (var (name, table) in rows)
        {
            var result = Project(SchemaNode.String().Descriptions(table));
            actual.Add(result.Schema.ContainsKey("description")
                ? (string?)result.Schema["description"]
                : null);
            Assert.True(
                Cordis(result).ContainsKey("descriptions"),
                name + ": descriptions 整表丢了");
            Assert.True(
                result.Limitations.Count == 0,
                name + ": " + string.Join(" | ", result.Limitations));
        }

        Assert.Equal(
            new string?[] { "Default language", "中文", null, "English", "Default language" },
            actual.ToArray());
    }

    /// <summary>上游 <c>:541</c> 的等价后果：不可表示的值不许执行、只记一条 omission。</summary>
    /// <remarks>
    /// 上游用 <c>vi.fn()</c> 造不可 JSON 化的值；本仓用 <c>Func&lt;string&gt;</c> 作等价载体
    /// （<c>JsonValue</c> 对 Delegate 直接抛，不会 invoke），计数器钉「确实没执行」。
    /// <b>正对照是字符串档</b>：少了它，「把整支投影废掉」也全绿。
    /// <c>accepts</c> 两档是上游同一条 <c>it</c> 的成功路径，缺了就只剩否定断言。
    /// </remarks>
    [Fact]
    public void OmitsAnUnrepresentableDescriptionWithoutExecutingItsCallback()
    {
        var calls = 0;
        Func<string> callback = () =>
        {
            calls++;
            return "DO_NOT_CALL";
        };
        var result = Project(SchemaNode.String().Descriptions(Table(("en", callback))));

        Assert.False(result.Schema.ContainsKey("description"));
        Assert.False(Cordis(result).ContainsKey("descriptions"));
        Assert.Contains(
            "description: annotation omitted",
            string.Join(" ", result.Limitations),
            StringComparison.Ordinal);
        Assert.Equal(0, calls);
        Assert.True(Accepts(result, "value"));
        Assert.False(Accepts(result, 3.0));

        var fine = Project(SchemaNode.String().Descriptions(Table(("en", "Fine"))));
        Assert.Equal("Fine", Assert.IsType<string>(fine.Schema["description"]));
        Assert.True(Cordis(fine).ContainsKey("descriptions"));
        Assert.Empty(fine.Limitations);
    }

    /// <summary>上游 <c>projector.ts:414</c> 的键表里 <c>badges</c> 不能漏；搬运是深拷。</summary>
    /// <remarks>正对照：没写 badges 时不许凭空造键，否则「一律写一个空表」也全绿。</remarks>
    [Fact]
    public void CopiesBadgesIntoTheCordisAnnotations()
    {
        var badges = new List<object?>
        {
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["text"] = "experimental",
                ["type"] = "warning",
            },
        };
        var result = Project(SchemaNode.String().Badges(badges).Comment("x"));
        var cordis = Cordis(result);
        Assert.True(cordis.ContainsKey("badges"));

        var copied = Assert.IsType<List<object?>>(cordis["badges"]);
        Assert.NotSame(badges, copied);
        var badge = Assert.IsType<JsonMap>(Assert.Single(copied));
        Assert.Equal("experimental", Assert.IsType<string>(badge["text"]));
        Assert.Equal("warning", Assert.IsType<string>(badge["type"]));
        Assert.Equal("x", Assert.IsType<string>(cordis["comment"]));

        var without = Project(SchemaNode.String().Comment("x"));
        Assert.False(Cordis(without).ContainsKey("badges"));
        Assert.Empty(without.Limitations);
    }

    /// <summary>上游 <c>:222</c> 的 <c>{ ...meta, ...next.meta }</c>：同一个 description 键，内层写过就整格覆盖。</summary>
    /// <remarks>
    /// <b>两档方向相反</b>：外层字符串／内层表，与外层表／内层字符串。
    /// 只判一档时，「按形状挑一个留下来」也全绿。
    /// <b>正对照是内层真没写这个键</b>：那时外层的两种形状都必须照旧生效，
    /// 否则「一律覆盖成内层」也全绿。
    /// </remarks>
    [Fact]
    public void AMergedInnerDescriptionKeyReplacesTheOuterOneWhicheverShapeItHas()
    {
        var innerTable = SchemaNode.String().Descriptions(Table(("en", "inner")));
        var a = Project(SchemaNode.Lazy(() => innerTable).Description("outer"));
        Assert.Equal("inner", Assert.IsType<string>(a.Schema["description"]));
        var aTable = Assert.IsType<JsonMap>(Cordis(a)["descriptions"]);
        Assert.Equal("inner", Assert.IsType<string>(aTable["en"]));
        Assert.DoesNotContain("outer", Json(a), StringComparison.Ordinal);

        var innerString = SchemaNode.String().Description("inner");
        var b = Project(SchemaNode.Lazy(() => innerString).Descriptions(Table(("en", "outer"))));
        Assert.Equal("inner", Assert.IsType<string>(b.Schema["description"]));
        Assert.False(b.Schema.ContainsKey("x-cordis"));
        Assert.DoesNotContain("outer", Json(b), StringComparison.Ordinal);

        var keepTable = Project(SchemaNode.Lazy(() => SchemaNode.String()).Descriptions(Table(("en", "outer"))));
        Assert.Equal("outer", Assert.IsType<string>(keepTable.Schema["description"]));
        Assert.True(Cordis(keepTable).ContainsKey("descriptions"));

        var keepString = Project(SchemaNode.Lazy(() => SchemaNode.String()).Description("outer"));
        Assert.Equal("outer", Assert.IsType<string>(keepString.Schema["description"]));
        Assert.False(keepString.Schema.ContainsKey("x-cordis"));
    }
}
