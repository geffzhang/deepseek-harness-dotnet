namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Config;
using Dsh.Schema;

/// <summary><see cref="SchemaProjector"/> 的判据。</summary>
/// <remarks>
/// <para>
/// <b>裁决者是上游 <c>tests/schemastery-json-schema.spec.ts</c></b>（564 行 / 47 个 <c>it</c>）。
/// 本文件逐条照它写，期望值全部按 <c>projector.ts</c> 的算法反推；**没有一条是从本仓实现里读出来的**。
/// 上游跑不动（仓里没装 <c>ajv</c> 与 <c>@deepseek-ai/schemastery</c>，且不该为跑测试去污染那个仓），
/// 所以每条备注都写清"这个数是从哪一段推来的"。
/// </para>
/// <para>
/// <b>⚠️ 有七条上游 <c>it</c> 在本仓无法表达</b>，原因不是"没做"，而是<b>载体不表达</b>（<c>C224</c>）：
/// 本地化 <c>description</c>（对象形式）、<c>badges</c>、<c>role</c> 的第二个参数、
/// <c>extra('default', …)</c> 这种"随便写个 meta 键"、<c>JS undefined</c> 与 <c>null</c> 的区分、
/// "抛非 <c>Error</c> 的 getter"、以及"声明不全的原生节点"（<see cref="SchemaNode"/> 的工厂造不出残缺节点）。
/// 各自的落点在对应用例上注明；<b>不写"等价替代"</b>——那会把差异藏起来。
/// ⚠️ **§367 时效标注**：上面把「<c>JS undefined</c> 与 <c>null</c> 的区分」整条列成不可表达，
/// 那是 §163 时点的快照。§367 只给 <c>default</c> 这一个键加了
/// <c>SchemaMeta.DefaultPresent</c>，于是「显式写成 null」在 <c>default</c> 上已由
/// <c>ExplicitDefaultKeyTests</c> 一比一判；其余 meta 键的区分、本地化 <c>description</c>、
/// <c>badges</c>、<c>role</c> 第二参数、<c>extra('default', …)</c> 任意键、
/// 以及「抛非 <c>Error</c> 的 getter」「声明不全的原生节点」仍不可表达，
/// <c>C224</c> 因此保持 <c>gap</c>。原文按 §337 保留作历史。
/// ⚠️ **§368 时效标注**：上面「七条无法表达」里的<b>本地化 <c>description</c>（对象形式）
/// 与 <c>badges</c> 两支已由 <c>LocalizedDescriptionTests</c> 收口</b>——
/// <c>SchemaMeta.Descriptions</c>／<c>Badges</c> 承载形状，投影按 <c>projector.ts:399-408</c>
/// 与 <c>:414</c> 写。仍不可表达的是 <c>role</c> 第二参数、<c>extra('default', …)</c> 任意键、
/// 其余 meta 键的键位图、布尔键「内层显式写 false」、「抛非 <c>Error</c> 的 getter」
/// 与「声明不全的原生节点」，<c>C224</c> 仍保持 <c>gap</c>。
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
/// <para>
/// <b>⚠️ 还有一条判据与上游相反，是刻意的</b>（<c>C225</c>）：上游的 <c>ajv</c> 默认**走原型链**读成员，
/// 本仓的求值器只认自有成员。于是 <c>const({toString:null})</c> 对 <c>{}</c> 的判定两边相反——
/// 见 <see cref="KeepsInheritedKeyObjectConstantBehaviorPartialWithoutRejectingValidDefaults"/>。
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
public class SchemaProjectorTests
{
    /// <summary>整份用例共用的投影器（与上游一致：<c>lazy</c> 构造器的记忆跨用例共享）。</summary>
    private static readonly SchemaProjector Projector = new();

    /// <summary>造一个单键对象。</summary>
    /// <param name="key">键。</param>
    /// <param name="value">值。</param>
    /// <returns>对象。</returns>
    private static JsonMap Schema(string key, object? value)
    {
        var map = new JsonMap();
        map.Set(key, value);
        return map;
    }

    /// <summary>造一个字段表（<c>properties</c> 的值）。</summary>
    /// <param name="entries">字段。</param>
    /// <returns>字段表。</returns>
    private static JsonMap Fields(params (string Name, object? Schema)[] entries)
    {
        var map = new JsonMap();
        foreach (var (name, schema) in entries)
        {
            map.Set(name, schema);
        }

        return map;
    }

    /// <summary>造一个<b>原生</b>字段表（<c>SchemaNode.Object</c> 的参数）。</summary>
    /// <param name="entries">字段。</param>
    /// <returns>字段表。</returns>
    private static Dictionary<string, SchemaNode> Decl(params (string Name, SchemaNode Schema)[] entries)
    {
        var map = new Dictionary<string, SchemaNode>(StringComparer.Ordinal);
        foreach (var (name, schema) in entries)
        {
            map[name] = schema;
        }

        return map;
    }

    /// <summary>空字段表。</summary>
    private static Dictionary<string, SchemaNode> NoFields => [];

    private static ConfigProjection Project(SchemaNode schema) => Projector.Project(schema, "test");

    /// <summary>判"投影出来的 schema 认不认这个输入"。</summary>
    /// <param name="result">投影结果。</param>
    /// <param name="value">输入。</param>
    /// <returns>通过时 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>要连 <c>$defs</c> 一起搭起来</b>：上游 <c>accepts()</c> 也是这么做的（把
    /// <c>loaderExpression</c> 与本次定义并进文档再 <c>allOf</c>）。少这一层，<c>$ref</c> 解析不到，
    /// 本仓的求值器会判"不通过"——那会把"引用坏了"和"输入真的不合法"混成一个结论。
    /// </remarks>
    private static bool Accepts(ConfigProjection result, object? value)
    {
        var definitions = result.Definitions.Copy();
        definitions.Set("loaderExpression", SchemaProjector.LoaderExpressionSchema);

        var document = new JsonMap();
        document.Set("$defs", definitions);
        document.Set("allOf", new List<object?> { result.Schema });
        return JsonSchemaMatch.Matches(document, value);
    }

    /// <summary>把结果序列化出来，供"JSON 里有没有某个词"这类判据用。</summary>
    /// <param name="result">投影结果。</param>
    /// <returns>JSON 文本。</returns>
    private static string Json(ConfigProjection result)
    {
        var root = new JsonMap();
        root.Set("schema", result.Schema);
        root.Set("definitions", result.Definitions);
        return JsonConfig.Dump(root);
    }

    /// <summary>缺席与 null 的接受度，一张表。</summary>
    /// <remarks>
    /// <b>两条规矩合起来决定了这一列：</b> <c>required</c> 直接决定"缺席即拒"；
    /// 否则有没有 <c>default</c> 决定 <c>acceptsMissing</c>，而 <c>acceptsMissing !== false</c>
    /// 决定 <c>nullable()</c> 要不要往 <c>type</c> 里加 <c>null</c>。所以"缺省值存在"与"null 能过"
    /// 在这张表里是同一条线，不是两件事。
    /// </remarks>
    [Fact]
    public void PreservesOmissionAndNullAcceptance()
    {
        var required = SchemaNode.String().Required();
        var rows = new (string Name, SchemaNode Schema, MissingAcceptance Missing, bool NullOk)[]
        {
            ("optional scalar", SchemaNode.String(), MissingAcceptance.Accepts, true),
            ("required scalar", required, MissingAcceptance.Rejects, false),
            ("required with default", required.Default("fallback"), MissingAcceptance.Rejects, false),
            ("default scalar", SchemaNode.Number().Default(3.0), MissingAcceptance.Accepts, true),
            ("invalid scalar fallback", SchemaNode.Number().Default("invalid"), MissingAcceptance.Rejects, false),
            ("implicit object default", SchemaNode.Object(Decl(("token", required))), MissingAcceptance.Rejects, false),
            (
                "nested implicit object",
                SchemaNode.Object(Decl(("auth", SchemaNode.Object(Decl(("token", required)))))),
                MissingAcceptance.Rejects,
                false),
            (
                "required array item missing",
                SchemaNode.Array(SchemaNode.String().Required()).Min(1),
                MissingAcceptance.Rejects,
                false),
            (
                "union wrapper has no object default",
                SchemaNode.Union(SchemaNode.Object(Decl(("token", required)))),
                MissingAcceptance.Accepts,
                true),
            ("nullable never", SchemaNode.Never(), MissingAcceptance.Accepts, true),
            ("required never", SchemaNode.Never().Required(), MissingAcceptance.Rejects, false),
            ("required null const", SchemaNode.Const(null).Required(), MissingAcceptance.Rejects, false),
            ("null const", SchemaNode.Const(null), MissingAcceptance.Accepts, true),
        };

        foreach (var (name, schema, missing, nullOk) in rows)
        {
            var result = Project(schema);
            Assert.Equal(missing, result.AcceptsMissing);
            Assert.True(Accepts(result, null) == nullOk, name + ": null 的接受度不对");
            Assert.True(result.Limitations.Count == 0, name + ": 不该有 limitation（" + string.Join(" | ", result.Limitations) + "）");
        }

        // 上游还有一行 `removed array default`（`extra('default', undefined)`）与两行 `undefined const`。
        // 前者本仓表达不了（C224：`extra` 只有一个值槽，不是"随便写个 meta 键"）；
        // 后者在 C# 里与 `null` 同形（C004），已在上面按 `null const` 覆盖。
    }

    /// <summary>父对象的 <c>required</c> 来自<b>默认值能不能通过自己的 schema</b>，不只是 <c>meta.required</c>。</summary>
    /// <remarks>
    /// <c>object({auth: object({token: required})})</c> 的 <c>auth</c> 没有 <c>required</c> 标记，
    /// 但它天生的默认值 <c>{}</c> 过不了自己（缺 <c>token</c>）⇒ <c>acceptsMissing</c> 是 <c>false</c>
    /// ⇒ 父对象把 <c>auth</c> 写进 <c>required</c>。<b>漏了这一条，一份缺 <c>auth</c> 的配置会被放过去。</b>
    /// </remarks>
    [Fact]
    public void DerivesRequiredParentFieldsFromFallbackValidationNotOnlyMetaRequired()
    {
        var result = Project(SchemaNode.Object(Decl(
            ("auth", SchemaNode.Object(Decl(("token", SchemaNode.String().Required())))))));

        Assert.False(Accepts(result, new JsonMap()));
        Assert.False(Accepts(result, Fields(("auth", new JsonMap()))));

        var valid = Fields(
            ("auth", Fields(("token", "secret"))),
            ("extra", true));
        Assert.True(Accepts(result, valid));
    }

    /// <summary>重叠的联合用 <c>anyOf</c> 而不是 <c>oneOf</c>，并把"取第一个成功的"写进注解。</summary>
    /// <remarks>
    /// <c>oneOf</c> 要求<b>恰好一个</b>分支成立；而原生是按顺序取第一个能过的。
    /// 一个同时满足两个分支的对象在 <c>oneOf</c> 下会被拒——那是把两份合法配置判成非法。
    /// </remarks>
    [Fact]
    public void PreservesOverlappingUnionAcceptanceInsteadOfEmittingOneOf()
    {
        var schema = SchemaNode.Union(
            SchemaNode.Object(Decl(
                ("command", SchemaNode.String().Required()),
                ("transport", SchemaNode.Const("stdio")))),
            SchemaNode.Object(Decl(
                ("url", SchemaNode.String().Required()),
                ("transport", SchemaNode.Const("http")))));

        var result = Project(schema);
        var overlap = Fields(("command", "server"), ("url", "https://example.com"));
        Assert.True(Accepts(result, overlap));

        var json = Json(result);
        Assert.DoesNotContain("oneOf", json, StringComparison.Ordinal);
        Assert.Contains("first-success", json, StringComparison.Ordinal);
    }

    /// <summary>数组 / 字典 / 元组的容器语义。</summary>
    /// <remarks>
    /// <b><c>Array(String)</c> 与 <c>Array(string())</c> 不是一回事。</b> 上游 <c>Schema.from(String)</c>
    /// 把 JS 的 <c>String</c> 构造器变成 <c>string().required()</c>——<b>带 required</b>，
    /// 于是元素不收 <c>null</c>；而显式写出来的 <c>string()</c> 没有 required，收了 <c>null</c>。
    /// 这一格是"看起来一样、其实差一个 required"的典型。
    /// </remarks>
    [Fact]
    public void KeepsNativeContainerBehaviorForArraysDictionariesAndTuples()
    {
        Assert.False(Accepts(Project(SchemaNode.Array(SchemaNode.String().Required())), new List<object?> { null }));
        Assert.True(Accepts(Project(SchemaNode.Array(SchemaNode.String())), new List<object?> { null }));

        // 元素自己有默认值 ⇒ 原生会先补一个元素 ⇒ `min` 不再约束输入。
        Assert.True(Accepts(Project(SchemaNode.Array(SchemaNode.Object(NoFields)).Min(2)), new List<object?>()));

        var limited = Project(SchemaNode.Array(SchemaNode.String().Required()).Min(1).Max(2));
        Assert.False(Accepts(limited, new List<object?> { "a", "b", "c" }));

        // 字典的第二个参数是**键**的 schema：值是 string，键只能是 low / high。
        var dictionary = Project(SchemaNode.Dict(SchemaNode.String(), SchemaNode.Union(SchemaNode.Const("low"), SchemaNode.Const("high"))));
        Assert.True(Accepts(dictionary, Fields(("low", null))));
        Assert.False(Accepts(dictionary, Fields(("invalid", "value"))));

        var tuple = Project(SchemaNode.Tuple(SchemaNode.String().Required(), SchemaNode.Number()));
        Assert.False(Accepts(tuple, new List<object?>()));
        Assert.True(Accepts(tuple, new List<object?> { "a" }));
        Assert.True(Accepts(tuple, new List<object?> { "a", 1.0, "extra" }));
    }

    /// <summary>普通的 number / string / const 约束照写。</summary>
    [Fact]
    public void EmitsOrdinaryNumberStringAndConstConstraints()
    {
        var integer = Project(SchemaNode.Number().Min(1).Max(10).Step(1));
        Assert.False(Accepts(integer, 1.5));
        Assert.False(Accepts(integer, 11.0));
        Assert.True(Accepts(integer, 2.0));

        Assert.False(Accepts(Project(SchemaNode.Number().Step(2).Min(0)), 3.0));

        // 步长 0 在原生里是"没有步长"（`if (meta.step)` 的 0 是假值），不能写成 multipleOf 0。
        Assert.True(Accepts(Project(SchemaNode.Number().Step(0)), 1.5));

        var url = Project(SchemaNode.String().Min(1).Pattern(new SchemaPattern("^https?://\\S+$", "u")));
        Assert.False(Accepts(url, string.Empty));

        Assert.False(Accepts(Project(SchemaNode.String().Max(0)), "x"));
        Assert.False(Accepts(Project(SchemaNode.Const("fixed")), "other"));
        Assert.False(Accepts(Project(SchemaNode.Boolean()), "true"));

        // `any().required()` 与 `union([]).required()` 都只能收空：前者缺省被拒、后者根本没有分支。
        Assert.False(Accepts(Project(SchemaNode.Any().Required()), null));
        Assert.False(Accepts(Project(SchemaNode.Union().Required()), 1.0));
    }

    /// <summary>投影不了的语义要**明说**，不能默默少写一条约束。</summary>
    [Fact]
    public void MarksUnprojectedBehaviorExplicitly()
    {
        var cases = new (string Name, SchemaNode Schema)[]
        {
            ("offset step", SchemaNode.Number().Min(1).Step(2)),
            ("UTF-16 minimum", SchemaNode.String().Min(2)),
            ("UTF-16 maximum", SchemaNode.String().Max(2)),
            ("regexp with flags", SchemaNode.String().Pattern(new SchemaPattern("^a$", "i"))),
            ("intersect", SchemaNode.Intersect(SchemaNode.Object(NoFields))),
            ("function", SchemaNode.Function()),
            ("loose", SchemaNode.String().Loose()),
        };

        foreach (var (name, schema) in cases)
        {
            var result = Project(schema);
            Assert.True(result.Limitations.Count > 0, name + " 应当至少有一条 limitation");
        }
    }

    /// <summary><c>transform</c> 的回调一次都不跑，它的校验被标成"不完整"。</summary>
    /// <remarks>
    /// <b>投影是纯静态的：</b> 回调里可能有 IO、可能抛、可能改输入。
    /// 所以这里既不调用它，也不能把"回调不抛"当成校验的一部分——<c>acceptsMissing</c> 直接是 <c>unknown</c>。
    /// </remarks>
    [Fact]
    public void DoesNotRunTransformCallbacksAndMarksTheirValidationPartial()
    {
        var calls = 0;
        var schema = SchemaNode
            .Transform(SchemaNode.String().Required(), (_, _) =>
            {
                calls++;
                throw new InvalidOperationException("must not run");
            })
            .Default("value");

        var result = Project(schema);
        Assert.Equal(0, calls);
        Assert.Equal(MissingAcceptance.Unknown, result.AcceptsMissing);
        Assert.Contains("transform callback", string.Join(" ", result.Limitations), StringComparison.Ordinal);
        Assert.False(Accepts(result, 3.0));
        Assert.DoesNotContain("must not run", Json(result), StringComparison.Ordinal);
    }

    /// <summary>不带 <c>u</c> 且有风险的正则不写进 <c>pattern</c>，并说明原因。</summary>
    /// <remarks>
    /// JSON Schema 的 <c>pattern</c> 是<b>带 <c>u</c></b> 的语义。这三个正则在不带 <c>u</c> 时
    /// 与带 <c>u</c> 时行为不同（或干脆不合法），写进去就是一份会说谎的 schema。
    /// 判据本身在 <c>PatternPortabilityTests</c> 里，这里只判"投影器用上了它"。
    /// </remarks>
    [Theory]
    [InlineData("^.$")]
    [InlineData("\\uD83D")]
    [InlineData("\\a")]
    public void DoesNotEmitUnsafeFlaglessRegexConstraints(string source)
    {
        var result = Project(SchemaNode.String().Pattern(new SchemaPattern(source)));
        Assert.Contains("regular-expression", string.Join(" ", result.Limitations), StringComparison.Ordinal);
        Assert.True(Accepts(result, "😀"));
    }

    /// <summary>被 <c>transform</c> 夹住的字典与普通字典分开处理。</summary>
    /// <remarks>
    /// <c>transform</c> 的输入位置是<b>严格模式</b>：键会被归一化的字典不能再让
    /// <c>propertyNames</c> 去挡（归一之后键可能撞车，值就不是校验时看到的那个了）。
    /// 于是核心退回 <c>{type:'object'}</c>，真正的校验交给 <c>x-cordis.dictionaryValidation</c>。
    /// </remarks>
    [Fact]
    public void KeepsTransformStrictDictionariesSeparateFromOrdinaryDictionaries()
    {
        var calls = 0;
        var dictionary = SchemaNode.Dict(SchemaNode.String(), SchemaNode.Union(SchemaNode.Const("allowed")));

        var result = Project(SchemaNode.Object(Decl(
            ("plain", dictionary),
            ("transformed", SchemaNode.Transform(dictionary, (value, _) =>
            {
                calls++;
                return value;
            })),
            ("throughUnion", SchemaNode.Transform(SchemaNode.Union(dictionary), (value, _) =>
            {
                calls++;
                return value;
            })))));

        Assert.Equal(0, calls);
        Assert.True(Accepts(result, Fields(
            ("plain", Fields(("allowed", "text"))),
            ("transformed", Fields(("other", 3.0))),
            ("throughUnion", Fields(("other", 3.0))))));
        Assert.False(Accepts(result, Fields(("plain", Fields(("other", "text"))))));

        var json = Json(result);
        Assert.Contains("strict dictionary filtering", string.Join(" ", result.Limitations), StringComparison.Ordinal);
        Assert.Contains("dictionaryValidation", json, StringComparison.Ordinal);
    }

    /// <summary>结构化常量里，值位置仍然可以写表达式；多出来的成员只能是 <c>null</c>。</summary>
    [Fact]
    public void PermitsExpressionsInsideStructuredConstants()
    {
        var value = new JsonMap();
        value.Set("value", 1.0);
        value.Set("nullable", null);
        var result = Project(SchemaNode.Const(value));

        Assert.True(Accepts(result, Fields(
            ("value", Schema("__jsExpr", "1")),
            ("nullable", null))));
        Assert.False(Accepts(result, Fields(("value", 2.0), ("nullable", null))));
        Assert.False(Accepts(result, Fields(("value", 1.0), ("nullable", null), ("extra", 1.0))));
        Assert.True(Accepts(result, Fields(
            ("value", 1.0),
            ("extra", Schema("__jsExpr", "ctx.optional")))));

        var array = Project(SchemaNode.Const(new List<object?> { 1.0 }));
        Assert.True(Accepts(array, new List<object?> { Schema("__jsExpr", "1") }));
        Assert.False(Accepts(array, new List<object?> { 1.0, Schema("__jsExpr", "1") }));

        Assert.True(Accepts(Project(SchemaNode.Const(new List<object?>())), new List<object?>()));
        Assert.True(Accepts(Project(SchemaNode.Const(new JsonMap())), new JsonMap()));
    }

    /// <summary>对象常量里"写成 null"的成员按<b>缺席</b>算，与原生一致。</summary>
    /// <remarks>
    /// 原生比常量用的是 <c>deepEqual</c>（<c>{x: undefined}</c> 与 <c>{}</c> 相等），
    /// 投影侧对应的是"值为 <c>null</c> 的成员不写进 <c>required</c>"。
    /// 这条<b>不是</b> JSON Schema 的默认行为，所以要额外报一条 limitation 说明
    /// "对象常量的原型链比较要靠原生校验"。
    /// </remarks>
    [Fact]
    public void MatchesNativeNullableConstantObjectMembers()
    {
        var native = SchemaNode.Const(Fields(("x", null)));
        var result = Project(native);

        Assert.True(Accepts(result, new JsonMap()));
        Assert.True(Accepts(result, Fields(("x", null))));
        Assert.True(Accepts(result, Fields(("x", null), ("extra", null))));
        Assert.False(Accepts(result, Fields(("x", 1.0))));
        Assert.False(Accepts(result, Fields(("extra", 1.0))));

        Assert.Contains("inherited-member comparison", string.Join(" ", result.Limitations), StringComparison.Ordinal);
    }

    /// <summary>嵌套的 null 常量与"数组长度恰好相等"。</summary>
    [Fact]
    public void RetainsNestedNullishConstantsAndExactArrayLength()
    {
        var nested = Fields(("x", null));
        var native = SchemaNode.Const(Fields(
            ("nested", nested),
            ("values", new List<object?> { null })));

        var result = Project(native);
        Assert.True(Accepts(result, Fields(
            ("nested", new JsonMap()),
            ("values", new List<object?> { null }),
            ("extra", null))));
        Assert.False(Accepts(result, Fields(("nested", new JsonMap()), ("values", new List<object?>()))));
        Assert.False(Accepts(result, Fields(("nested", new JsonMap()), ("values", new List<object?> { 1.0 }))));
    }

    /// <summary>带原型链名字的对象常量：限定得保守，但不能把合法默认值也拒掉。</summary>
    /// <remarks>
    /// <b>⚠️ 这里有一条与上游相反的判据（<c>C225</c>）。</b> 上游用 <c>ajv</c> 默认配置，
    /// 它校验 <c>properties</c> 时<b>走原型链</b>读成员：`{}` 的 `toString` 是继承来的函数，
    /// 于是 <c>const({toString:null})</c> 把 `{}` 判成不通过。JSON Schema 规范只说"出现该成员时校验"，
    /// 自有成员里没有就跳过；本仓的求值器按规范办。**按规范那一侧判**，并把差异登记下来。
    /// </remarks>
    [Fact]
    public void KeepsInheritedKeyObjectConstantBehaviorPartialWithoutRejectingValidDefaults()
    {
        var prototype = Fields(("__proto__", new JsonMap()));
        var native = SchemaNode.Const(new JsonMap()).Default(prototype);
        var result = Project(native);

        Assert.True(Accepts(result, prototype));
        Assert.Equal(MissingAcceptance.Unknown, result.AcceptsMissing);
        Assert.Contains("inherited-member comparison", string.Join(" ", result.Limitations), StringComparison.Ordinal);

        Assert.True(Project(SchemaNode.Const(new JsonMap())).Limitations.Count > 0);

        var named = Project(SchemaNode.Const(Fields(("toString", null))));
        Assert.True(Accepts(named, Fields(("toString", null))));
    }

    /// <summary><c>intersect</c> 判不出来就写 <c>unknown</c>，不能写成"可选"。</summary>
    /// <remarks>
    /// "可选"会让一份缺字段的配置过关；"必填"会拒掉合法配置。<b>两者都比 <c>unknown</c> 更错。</b>
    /// </remarks>
    [Fact]
    public void MarksInheritedIntersectFallbackAcceptanceUnknownInsteadOfOptional()
    {
        var native = SchemaNode.Intersect(SchemaNode.Object(Decl(("x", SchemaNode.String().Required()))));

        Assert.Equal(MissingAcceptance.Unknown, Project(native).AcceptsMissing);
        Assert.Equal(MissingAcceptance.Unknown, Project(SchemaNode.Intersect(native)).AcceptsMissing);
        Assert.Equal(MissingAcceptance.Rejects, Project(native.Required()).AcceptsMissing);

        var enclosing = Project(SchemaNode.Object(Decl(("nested", native))));
        Assert.Equal(MissingAcceptance.Unknown, enclosing.AcceptsMissing);
        Assert.Contains("intersect", string.Join(" ", enclosing.Limitations), StringComparison.Ordinal);
    }

    /// <summary>前面的联合分支能改写输入时，整条联合退回 <c>true</c> 并说明原因。</summary>
    /// <remarks>
    /// 原生按顺序试分支，失败的分支<b>可能已经把改过的值写回了输入</b>——
    /// 于是第二个分支看到的不是调用方给的那份数据。静态 <c>anyOf</c> 对此一无所知。
    /// </remarks>
    [Fact]
    public void WidensOrderedUnionsWhenFailedBranchesCanAdaptTheInput()
    {
        var calls = 0;
        var native = SchemaNode.Union(
            SchemaNode.Object(Decl(
                ("x", SchemaNode.Transform(SchemaNode.String(), (_, _) =>
                {
                    calls++;
                    return 1.0;
                })),
                ("stop", SchemaNode.Never().Required()))),
            SchemaNode.Object(Decl(("x", SchemaNode.Number().Required())))).Required();

        var result = Project(native);
        Assert.Equal(0, calls);
        Assert.True(Accepts(result, Fields(("x", "text"))));
        Assert.False(Accepts(result, null));
        Assert.Contains("earlier union branches", string.Join(" ", result.Limitations), StringComparison.Ordinal);
    }

    /// <summary>普通的默认值<b>不是</b>写回。</summary>
    [Fact]
    public void DoesNotMistakeOrdinaryDefaultsForInputWriteback()
    {
        var native = SchemaNode.Union(
            SchemaNode.Object(Decl(
                ("x", SchemaNode.Number().Default(1.0)),
                ("stop", SchemaNode.Never().Required()))),
            SchemaNode.Object(Decl(("x", SchemaNode.Number().Required())))).Required();

        Assert.False(Accepts(Project(native), Fields(("x", null))));
    }

    /// <summary>键会被归一化的字典：原始值可以过，因为归一之后的值本来就没被校验。</summary>
    /// <remarks>
    /// 两种归一方式都算：<c>transform</c> 直接改键，<c>loose</c> 用默认值替换非法键。
    /// 两者都会让"键 a 归一成 b"时把 b 原来的值覆盖掉——而那份值从没被校验。
    /// </remarks>
    [Theory]
    [InlineData("transform")]
    [InlineData("loose")]
    public void AllowsOriginalDictionaryValuesAffectedByKeyCollisions(string kind)
    {
        var calls = 0;
        var key = kind == "transform"
            ? SchemaNode.Transform(SchemaNode.String(), (_, _) =>
            {
                calls++;
                return "b";
            })
            : SchemaNode.String().Pattern(new SchemaPattern("^b$")).Loose().Default("b");

        var native = SchemaNode.Dict(SchemaNode.Number().Required(), key);
        var result = Project(native);

        Assert.Equal(0, calls);
        Assert.True(Accepts(result, Fields(("a", 1.0), ("b", "bad"))));
        Assert.Contains("key normalization", string.Join(" ", result.Limitations), StringComparison.Ordinal);
    }

    /// <summary>键 schema 接受"任何字符串"时，严格模式也留得住值断言。</summary>
    [Fact]
    public void KeepsStrictDictionaryValueAssertionsWhenEveryStringKeyIsAcceptedUnchanged()
    {
        var calls = 0;
        var result = Project(SchemaNode
            .Transform(SchemaNode.Dict(SchemaNode.Number().Required()), (value, _) =>
            {
                calls++;
                return value;
            })
            .Required());

        Assert.Equal(0, calls);
        Assert.True(Accepts(result, Fields(("a", 1.0))));
        Assert.False(Accepts(result, Fields(("a", "bad"))));
        Assert.DoesNotContain("dictionaryValidation", Json(result), StringComparison.Ordinal);
    }

    /// <summary><c>lazy</c> ＋ <c>loose</c>：构造器一次都不跑，整个节点退成"什么都能过"。</summary>
    [Fact]
    public void PreservesLazyLooseFallbackIncludingMissingInput()
    {
        var native = SchemaNode.Lazy(() => SchemaNode.String().Required()).Required().Loose();
        var result = Project(native);

        Assert.True(Accepts(result, 3.0));
        Assert.True(Accepts(result, null));
        Assert.NotEqual(MissingAcceptance.Rejects, result.AcceptsMissing);
        Assert.Contains("lazy loose fallback", string.Join(" ", result.Limitations), StringComparison.Ordinal);
    }

    /// <summary>一次失败的遍历不能留下悬空的递归引用。</summary>
    /// <remarks>
    /// <b>关键在于"<c>loose</c> 让构造器根本不跑"。</b> 若先跑构造器再判断 loose，
    /// 那个会抛的 <c>builder</c> 就会把一次本该成功的投影变成异常。
    /// 第二段反过来：共享的那份 schema 真的会走到坏 <c>builder</c>，那就该抛。
    /// </remarks>
    [Fact]
    public void DoesNotTurnAFailedSharedTraversalIntoADanglingRecursiveReference()
    {
        foreach (var _ in new[] { 0 })
        {
            var calls = 0;
            var shared = SchemaNode.Object(Decl(("bad", SchemaNode.Lazy(() =>
            {
                calls++;
                throw new InvalidOperationException("bad builder");
            }))));

            var loose = Project(SchemaNode.Lazy(() => shared).Loose());
            Assert.True(Accepts(loose, new JsonMap()));
            Assert.Equal(0, calls);

            var native = SchemaNode.Object(Decl(
                ("first", SchemaNode.Lazy(() => shared).Loose()),
                ("second", shared)));

            var error = Assert.Throws<InvalidOperationException>(() => Project(native));
            Assert.Contains("bad builder", error.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>lazy 的元数据传播不模拟，只报一条 limitation。</summary>
    [Fact]
    public void DoesNotSimulateSharedLazyMetadataChangesOrRejectValuesTheyMayEnable()
    {
        var shared = SchemaNode.Number();
        var native = SchemaNode.Object(Decl(
            ("first", SchemaNode.Lazy(() => shared).Loose()),
            ("second", shared)));

        var result = Project(native);
        Assert.False(shared.Meta.Loose);
        Assert.True(Accepts(result, Fields(("first", 1.0), ("second", "bad"))));
        Assert.Contains("metadata propagation", string.Join(" ", result.Limitations), StringComparison.Ordinal);

        var item = SchemaNode.String();
        var container = SchemaNode.Object(Decl(
            ("first", SchemaNode.Lazy(() => item).Default("x")),
            ("later", SchemaNode.Array(item).Min(2))));

        var projected = Project(container);
        Assert.True(item.Meta.Default is null);
        Assert.True(Accepts(projected, Fields(("first", "hello"), ("later", new List<object?>()))));

        var booleanItem = SchemaNode.Boolean();
        var booleans = SchemaNode.Object(Decl(
            ("first", SchemaNode.Lazy(() => booleanItem).Default(false)),
            ("later", SchemaNode.Array(booleanItem).Min(2))));

        Assert.True(Accepts(Project(booleans), Fields(("first", true), ("later", new List<object?>()))));
        Assert.True(booleanItem.Meta.Default is null);
    }

    /// <summary>UTF-16 的<b>最大</b>长度可以按码点写成上界（不会多拒），<b>最小</b>不行。</summary>
    /// <remarks>
    /// 一个星文平面字符在 JS 里算 2 个长度单位、在 JSON Schema 里算 1 个码点。
    /// <c>maxLength = floor(max)</c> 是<b>宽松</b>方向（可能多收），所以写得出；
    /// <c>minLength</c> 同理是严格方向（可能多拒），所以只在 <c>min ≤ 1</c> 这种不影响的地方写。
    /// </remarks>
    [Fact]
    public void KeepsUtf16MaximumLengthAsASoundCodePointUpperBound()
    {
        var native = Project(SchemaNode.String().Max(4));
        Assert.False(Accepts(native, "abcde"));
        Assert.True(Accepts(native, "😀😀😀"));
        Assert.Contains("UTF-16 maximum", string.Join(" ", native.Limitations), StringComparison.Ordinal);

        Assert.False(Accepts(Project(SchemaNode.String().Max(-1).Pattern(new SchemaPattern("x"))), string.Empty));
    }

    /// <summary>子节点的 limitation 挂在**它自己**那一格，不会冒到根上。</summary>
    [Fact]
    public void KeepsDescendantLimitationsAtTheirOwningField()
    {
        var result = Project(SchemaNode.Object(Decl(
            ("nested", SchemaNode.Object(Decl(("value", SchemaNode.String().Pattern(new SchemaPattern("x", "i")))))))));

        Assert.Single(result.Limitations);

        // 根上可以有 x-cordis（子节点不全 exact ⇒ 根的缺席态度也是 unknown），
        // 但**不能**有 limitations：那是子节点自己的事，冒到根上就变成"整份 schema 不可信"。
        if (result.Schema["x-cordis"] is JsonMap rootAnnotations)
        {
            Assert.False(rootAnnotations.ContainsKey("limitations"));
        }

        Assert.Equal(1, Json(result).Split("regular-expression syntax").Length - 1);
    }

    /// <summary>展示类元数据照写（对 UI 有用，不影响校验）。</summary>
    /// <remarks>
    /// <b>上游这一条还判了本地化 <c>description</c> 与 <c>badges</c>。</b>
    /// 本仓的 <see cref="SchemaMeta"/> 没有这两个形状（<c>C224</c>），所以这里只判能表达的那部分。
    /// ⚠️ **§368 时效标注**：上面两句是 §163 快照，按 §337 保留作历史，本判据逐字未改。
    /// 这两个形状已由 <c>LocalizedDescriptionTests</c> 收口（上游 <c>:317</c>／<c>:423</c>／<c>:541</c>）；
    /// 这里仍只判字符串形式与展示元数据，是既有判据，不重复、不删。
    /// </remarks>
    [Fact]
    public void PreservesRolesPresentationMetadataAndDescriptions()
    {
        var schema = SchemaNode.String()
            .Role("credential-ref")
            .Hidden()
            .Collapse()
            .Disabled()
            .Link("https://example.com")
            .Comment("Credential name")
            .Description("Credential reference");

        var json = Json(Project(schema));
        Assert.Contains("credential-ref", json, StringComparison.Ordinal);
        Assert.Contains("Credential reference", json, StringComparison.Ordinal);
        Assert.Contains("https://example.com", json, StringComparison.Ordinal);

        Assert.Contains("ms", Json(Project(SchemaNode.Natural().Role("ms").Default(100.0))), StringComparison.Ordinal);
        Assert.Contains("secret", Json(Project(SchemaNode.String().Role("secret"))), StringComparison.Ordinal);
    }

    /// <summary>每一个配置值位置都能写表达式，字典的**键**不能。</summary>
    [Fact]
    public void AcceptsExpressionsAtEveryConfigValueButNotDictionaryKeys()
    {
        var result = Project(SchemaNode
            .Object(Decl(("values", SchemaNode.Array(SchemaNode.Number().Required()).Required())))
            .Required());

        Assert.True(Accepts(result, Schema("__jsExpr", "throw new Error(\"not evaluated\")")));
        Assert.True(Accepts(result, Fields(("values", Schema("__jsExpr", "ctx.values")))));
        Assert.True(Accepts(result, Fields(("values", new List<object?> { Schema("__jsExpr", "ctx.value") }))));
        Assert.False(Accepts(result, Fields(("values", new List<object?> { "wrong" }))));
    }

    /// <summary>递归 schema 导出成有限的 <c>$defs</c> 引用，且<strong>不改</strong>原生节点。</summary>
    [Fact]
    public void ExportsFiniteRecursiveReferencesWithoutMutatingNativeLazySchemas()
    {
        SchemaNode? recursive = null;
        recursive = SchemaNode.Lazy(() => SchemaNode.Object(Decl(("children", SchemaNode.Array(recursive!)))));
        var lazy = recursive;

        var result = Project(lazy);
        Assert.True(lazy.Inner is null);
        Assert.Equal(["testRecursive0"], result.Definitions.Keys);

        Assert.True(Accepts(result, Fields(("children", new List<object?> { Fields(("children", new List<object?>())) }))));
        Assert.Contains("recursive default", string.Join(" ", result.Limitations), StringComparison.Ordinal);

        result.Definitions.TryGet("testRecursive0", out var definition);
        Assert.False(((JsonMap)definition!).ContainsKey("anyOf"));

        Assert.True(Accepts(result, Schema("__jsExpr", "ctx.root")));
        Assert.True(Accepts(result, Fields(("children", new List<object?> { Schema("__jsExpr", "ctx.child") }))));
        Assert.False(Accepts(result, Fields(("children", new List<object?> { 3.0 }))));
        Assert.DoesNotContain("\"uid\"", Json(result), StringComparison.Ordinal);
    }

    /// <summary>没有具体内层的 lazy 循环当场拒；构造器抛的错原样传出来。</summary>
    [Fact]
    public void RejectsLazyCyclesWithoutAConcreteSchemaAndReportsBuilderFailures()
    {
        SchemaNode? cycle = null;
        cycle = SchemaNode.Lazy(() => cycle!);

        var cyclic = Assert.Throws<InvalidOperationException>(() => Project(cycle!));
        Assert.Contains("lazy cycle has no concrete schema", cyclic.Message, StringComparison.Ordinal);

        var failing = Assert.Throws<InvalidOperationException>(
            () => Project(SchemaNode.Lazy(() => throw new InvalidOperationException("builder failed"))));
        Assert.Contains("builder failed", failing.Message, StringComparison.Ordinal);
    }

    /// <summary>同一个递归目标被两条路走到时复用同一个 <c>$defs</c> 名字。</summary>
    [Fact]
    public void ReusesRecursiveTargetsReachedMoreThanOnceAndKeepsRequiredNullRejection()
    {
        // ⚠️ 这里**不能**写 `Object(...).Required().Set("left", self).Set("right", self)`。
        // 上游的 `set` 是就地改共享的 `dict`，`left` 指到的那个对象随后就有了 `left`/`right`；
        // 本仓的 `Set` 是写时复制（C040），原对象永远是空对象，于是"递归"根本不存在。
        // 所以要先拿到字段表本身、把它交给节点、再往里塞——这才是"同一个对象回到自己"。
        var fields = NoFields;
        var recursive = SchemaNode.Object(fields).Required();
        fields["left"] = recursive;
        fields["right"] = recursive;
        var native = recursive;

        var result = Project(native);
        Assert.Equal(["testRecursive0"], result.Definitions.Keys);
        Assert.Equal(MissingAcceptance.Rejects, result.AcceptsMissing);
        Assert.False(Accepts(result, null));
    }

    /// <summary>已经解出内层的 lazy<b>不再合并</b>外层后加的 <c>required</c>。</summary>
    /// <remarks>
    /// 原生只在"第一次真的跑构造器"那一刻把外层元数据并进内层。之后再 <c>.required()</c>
    /// 只是给 lazy 节点自己加了标记，内层已经定了——所以 `{}` 仍然能过，整份的
    /// <c>acceptsMissing</c> 也还是 <c>true</c>。
    /// </remarks>
    [Fact]
    public void PreservesEffectiveCachedLazyMetadataInsteadOfApplyingLaterOuterRequiredness()
    {
        var lazy = SchemaNode.Lazy(() => SchemaNode.String());
        lazy.Validate("value");

        var declared = Project(SchemaNode.Object(Decl(("field", lazy.Required()))));
        Assert.True(Accepts(declared, new JsonMap()));
        Assert.Equal(MissingAcceptance.Accepts, declared.AcceptsMissing);

        // 没解出内层的那一份：外层 required 与内层不一致 ⇒ 传播不确定 ⇒ 整份 unknown。
        Assert.Equal(MissingAcceptance.Unknown, Project(SchemaNode.Lazy(() => SchemaNode.String()).Required()).AcceptsMissing);
    }

    /// <summary>volatile 写进 <c>x-cordis</c>，但**不改**输入类型。</summary>
    [Fact]
    public void RetainsVolatileMetadataWithoutChangingJsonInputTypes()
    {
        var result = Project(SchemaNode.Object(Decl(("value", SchemaNode.String().Volatile()))));
        Assert.True(Accepts(result, Fields(("value", "updated"))));
        Assert.False(Accepts(result, Fields(("value", 3.0))));

        // 断言下到最里层那个键，不写成"文本里出现过 volatile"：后者连"注解挂在了父节点上"也能过。
        // 根在值位置被包了一层 `anyOf`，所以要先取出核心那一支再往下走。
        var core = (JsonMap)((List<object?>)result.Schema["anyOf"]!)[0]!;
        var field = (JsonMap)((JsonMap)core["properties"]!)["value"]!;
        Assert.True((bool)((JsonMap)field["x-cordis"]!)["volatile"]!);

        var lazy = Project(SchemaNode.Lazy(() => SchemaNode.String()).Volatile());
        Assert.True((bool)((JsonMap)lazy.Schema["x-cordis"]!)["volatile"]!);
        Assert.True(Accepts(lazy, "value"));
    }

    /// <summary>volatile 只能待在固定对象路径上；别的位置在**投影前**就拒。</summary>
    [Fact]
    public void RejectsVolatileFieldsWithoutAFixedNonvolatileParentPath()
    {
        var cases = new (string Name, SchemaNode Schema)[]
        {
            ("array item", SchemaNode.Array(SchemaNode.String().Volatile())),
            ("dict value", SchemaNode.Dict(SchemaNode.String().Volatile())),
            ("union branch", SchemaNode.Union(SchemaNode.String().Volatile())),
            ("tuple slot", SchemaNode.Tuple(SchemaNode.String().Volatile())),
            ("volatile container", SchemaNode.Object(Decl(("nested", SchemaNode.String().Volatile()))).Volatile()),
            ("lazy inner", SchemaNode.Lazy(() => SchemaNode.String().Volatile())),
        };

        foreach (var (name, schema) in cases)
        {
            var error = Assert.Throws<InvalidOperationException>(() => Project(schema));
            Assert.Contains("volatile fields require a fixed object path", error.Message, StringComparison.Ordinal);
            Assert.True(name.Length > 0);
        }
    }

    /// <summary>已经有内层的 lazy 不再跑构造器。</summary>
    [Fact]
    public void UsesAnAlreadyResolvedLazyInnerSchemaWithoutInvokingItsBuilderAgain()
    {
        var calls = 0;
        var lazy = SchemaNode.Lazy(() =>
        {
            calls++;
            return SchemaNode.String().Required();
        });

        lazy.Validate("x");
        Assert.Equal(1, calls);

        Assert.Equal(MissingAcceptance.Rejects, Project(lazy).AcceptsMissing);
        Assert.Equal(1, calls);
    }

    /// <summary>空元组 / 可选元组 / 无约束对象 / 负上界 / 负步长。</summary>
    [Fact]
    public void SupportsEmptyAndOptionalTuplesAndUnrestrictedObjectDeclarations()
    {
        Assert.True(Accepts(Project(SchemaNode.Tuple()), new List<object?> { "extra" }));
        Assert.True(Accepts(Project(SchemaNode.Tuple(SchemaNode.String())), new List<object?>()));
        Assert.True(Accepts(Project(SchemaNode.Object(NoFields)), Fields(("extra", true))));
        Assert.True(Accepts(Project(SchemaNode.Dict(SchemaNode.String())), Fields(("anyKey", "value"))));
        Assert.False(Accepts(Project(SchemaNode.Array(SchemaNode.String()).Max(-1)), new List<object?>()));
        Assert.True(Accepts(Project(SchemaNode.Number().Step(-2).Min(0)), 4.0));
        Assert.True(Project(SchemaNode.Number().Step(0.1)).Limitations.Count > 0);
    }

    /// <summary>非有限的 <c>min</c>/<c>max</c>/<c>step</c> 一律略过，但不能连类型约束一起丢掉。</summary>
    [Fact]
    public void OmitsNonFiniteConstraintsWithoutLosingTypeConstraints()
    {
        var cases = new (string Name, SchemaNode Schema, string Keyword)[]
        {
            ("min", SchemaNode.Number().Min(double.PositiveInfinity), "non-finite min"),
            ("max", SchemaNode.Number().Max(double.NegativeInfinity), "non-finite max"),
            ("step", SchemaNode.Number().Step(double.PositiveInfinity), "non-finite step"),
            ("step", SchemaNode.Number().Step(double.NaN), "non-finite step"),
        };

        foreach (var (name, schema, keyword) in cases)
        {
            var result = Project(schema);
            Assert.Contains(keyword, string.Join(" ", result.Limitations), StringComparison.Ordinal);
            Assert.True(Accepts(result, 3.0), name + ": 非有限约束不该改类型");
            Assert.False(Accepts(result, "wrong"), name + ": 类型约束丢了");
        }
    }

    /// <summary>原生的"无限边界"就是没有边界，除非步长的原点靠它。</summary>
    [Fact]
    public void TreatsNativeNoOpInfiniteBoundsAsAbsentUnlessAStepOriginDependsOnThem()
    {
        var inert = new[]
        {
            SchemaNode.Number().Max(double.PositiveInfinity),
            SchemaNode.Number().Min(double.NegativeInfinity),
            SchemaNode.String().Max(double.PositiveInfinity),
            SchemaNode.Array(SchemaNode.Number()).Max(double.PositiveInfinity),
        };

        foreach (var schema in inert)
        {
            var result = Project(schema);
            Assert.Empty(result.Limitations);
            var json = Json(result);
            Assert.DoesNotContain("maximum", json, StringComparison.Ordinal);
            Assert.DoesNotContain("minimum", json, StringComparison.Ordinal);
        }

        // 步长的原点被 -Infinity 钉住时，`4 % 2` 在原生那边不成立 —— 这条会真的改结论。
        Assert.Contains(
            "non-finite min",
            string.Join(" ", Project(SchemaNode.Number().Min(double.NegativeInfinity).Step(2)).Limitations),
            StringComparison.Ordinal);
    }

    /// <summary>裸的 <c>transform(primitive)</c> 不写回输入，<c>anyOf</c> 照旧成立。</summary>
    /// <remarks>
    /// <b>这一条是 <c>mutating</c> 与 <c>effectful</c> 的分界。</b> 两者都为真时看起来一样，
    /// 差别在"改的东西写不写得回输入"：只有容器能写回。判错的代价是一份能过原生校验的输入
    /// 被投影出来的 schema 拒掉。
    /// </remarks>
    [Fact]
    public void KeepsAnyOfWhenAnEarlierPrimitiveTransformBranchCannotWriteBackIntoTheInput()
    {
        var calls = 0;
        var native = SchemaNode.Union(
            SchemaNode.Transform(SchemaNode.String(), (value, _) =>
            {
                calls++;
                return new List<object?> { value };
            }),
            SchemaNode.Array(SchemaNode.String())).Required();

        var result = Project(native);
        Assert.Equal(0, calls);
        Assert.DoesNotContain("earlier union branches", string.Join(" ", result.Limitations), StringComparison.Ordinal);
        Assert.True(Accepts(result, "text"));
        Assert.True(Accepts(result, new List<object?> { "text" }));
        Assert.False(Accepts(result, 3.0));

        var container = SchemaNode.Transform(
            SchemaNode.Object(Decl(("x", SchemaNode.Transform(SchemaNode.String(), (value, _) => value)))),
            (value, _) => value);

        Assert.Contains(
            "earlier union branches",
            string.Join(" ", Project(SchemaNode.Union(container, SchemaNode.Object(NoFields))).Limitations),
            StringComparison.Ordinal);
    }

    /// <summary>被包起来的"只收 null"投影不要在 <c>type</c> 列表里出现两个 <c>null</c>。</summary>
    [Fact]
    public void DoesNotDuplicateNullInTheTypeListOfAWrappedNullOnlyProjection()
    {
        var native = SchemaNode.Object(Decl(("never", SchemaNode.Transform(SchemaNode.Never(), (value, _) => value))));
        var result = Project(native);

        Assert.True(Accepts(result, new JsonMap()));
        Assert.True(Accepts(result, Fields(("never", null))));
        Assert.False(Accepts(result, Fields(("never", 1.0))));

        var nullable = Project(SchemaNode.Transform(SchemaNode.String(), (value, _) => value));
        var branch = nullable.Schema["anyOf"] as List<object?>;
        Assert.NotNull(branch);
        var first = (JsonMap)branch![0]!;
        Assert.Equal(["string", "null"], (List<object?>)first["type"]!);

        Assert.False(Accepts(Project(SchemaNode.Transform(SchemaNode.String(), (value, _) => value).Required()), null));
        Assert.False(Accepts(Project(SchemaNode.Transform(SchemaNode.Never(), (value, _) => value).Required()), null));
    }

    /// <summary>同一份文档里，共享的 lazy 构造器只跑一次。</summary>
    [Fact]
    public void InvokesASharedLazyBuilderOnceAcrossChainsWithinOneDocument()
    {
        var calls = 0;
        var shared = SchemaNode.Lazy(() =>
        {
            calls++;
            return SchemaNode.String().Required();
        });

        var result = Project(SchemaNode.Object(Decl(("a", SchemaNode.Lazy(() => shared)), ("b", shared))));
        Assert.Equal(1, calls);
        Assert.True(Accepts(result, Fields(("a", "x"), ("b", "y"))));
        Assert.False(Accepts(result, Fields(("a", "x"), ("b", 1.0))));
    }

    /// <summary>成环的默认值不写进注解，但 schema 本身还在。</summary>
    [Fact]
    public void OmitsCyclicDefaultAnnotationsWhileRetainingTheSchema()
    {
        var cycle = new JsonMap();
        cycle.Set("self", cycle);

        var result = Project(SchemaNode.String().Default(cycle));
        Assert.False(result.Schema.ContainsKey("default"));
        Assert.Equal(MissingAcceptance.Unknown, result.AcceptsMissing);
        Assert.Contains("cycle", string.Join(" ", result.Limitations), StringComparison.Ordinal);
        Assert.True(Accepts(result, "value"));
        Assert.False(Accepts(result, 1.0));
    }

    /// <summary>输出与原生对象的分配顺序无关。</summary>
    [Fact]
    public void HasDeterministicOutputIndependentOfNativeAllocationIds()
    {
        var first = Json(Project(SchemaNode.Object(Decl(("a/b~c", SchemaNode.String().Default("value"))))));
        for (var index = 0; index < 10; index++)
        {
            _ = SchemaNode.String();
        }

        Assert.Equal(first, Json(Project(SchemaNode.Object(Decl(("a/b~c", SchemaNode.String().Default("value")))))));
    }

    /// <summary>不是 JSON 的默认值：**不写**，但要说清为什么，并且照样保留类型约束。</summary>
    [Fact]
    public void OmitsNonJsonDefaultsWithAnExplicitPartialAnnotation()
    {
        var cases = new (string Name, object? Value)[]
        {
            ("infinite", double.PositiveInfinity),
            ("delegate", new Func<int>(() => 1)),
            ("object", new object()),
        };

        foreach (var (name, value) in cases)
        {
            var result = Project(SchemaNode.String().Default(value));
            Assert.False(result.Schema.ContainsKey("default"));
            Assert.Equal(MissingAcceptance.Unknown, result.AcceptsMissing);
            Assert.Contains("default: annotation omitted", string.Join(" ", result.Limitations), StringComparison.Ordinal);
            Assert.True(Accepts(result, "value"), name);
            Assert.False(Accepts(result, 3.0), name);
            Assert.Equal(MissingAcceptance.Rejects, Project(SchemaNode.String().Required().Default(value)).AcceptsMissing);
        }

        // 上游还有一行 `{ value: undefined }`：C# 里没有 undefined（C004），表达不了。
    }

    /// <summary>嵌套的非法默认值 / 常量不会连累兄弟字段的约束。</summary>
    [Fact]
    public void RetainsSiblingConstraintsWhenANestedDefaultOrConstantIsNotJsonCompatible()
    {
        var result = Project(SchemaNode.Object(Decl(
            ("value", SchemaNode.String().Default(new Func<string>(() => "dynamic"))),
            ("constant", SchemaNode.Const(new object())),
            ("count", SchemaNode.Number().Required()))));

        Assert.True(Accepts(result, Fields(("value", "literal"), ("count", 1.0))));
        Assert.False(Accepts(result, Fields(("value", 3.0), ("count", 1.0))));
        Assert.False(Accepts(result, Fields(("count", "wrong"))));
        Assert.True(result.Limitations.Count > 0);
    }
}
