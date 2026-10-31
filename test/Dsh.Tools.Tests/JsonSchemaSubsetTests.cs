namespace Dsh.Tools.Tests;

using System.Collections;
using System.Collections.ObjectModel;

/// <summary>
/// 受支持子集的判定（上游 `packages/core/tools/tests/json-schema.spec.ts` 的第一个 `describe`）。
/// </summary>
/// <remarks>
/// <para>
/// <b>每一条断的期望值都是上游逐字给的字符串</b>，不是"看起来差不多"。这一层唯一的产物就是
/// 违规文案，文案差一个字符，调用方（工具注册表、PTC 生成器、子代理）就读不出它要的分支——
/// 而它们读的方式是"整句比对"，不是正则。
/// </para>
/// <para>
/// <b>顺序也是判据。</b> `violations[0]` 是作者最常读的那一条，所以凡是上游断言了完整数组的
/// 地方，本文件也断言完整数组（不是 <c>Contains</c>）。
/// </para>
/// </remarks>
public sealed class JsonSchemaSubsetTests
{
    // ── 1 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void AcceptsEveryJsonRootAndEverySupportedNode()
    {
        object?[] schemas =
        [
            Schema(("type", "string")),
            Schema(("type", "number")),
            Schema(("type", "integer")),
            Schema(("type", "boolean")),
            Schema(("type", "null")),
            Schema(("type", "array"), ("items", Schema(("type", "string")))),
            Schema(
                ("type", "object"),
                ("properties", Schema(
                    ("nested", Schema(("type", "object"), ("properties", Schema()), ("additionalProperties", false))),
                    ("free", Schema()))),
                ("required", new object?[] { "nested" }),
                ("additionalProperties", true)),
            Schema(("oneOf", new object?[] { Schema(("type", "string")), Schema(("type", "number")) })),
            Schema(
                ("description", "any JSON"),
                ("title", "JSON"),
                ("default", null),
                ("examples", new object?[] { 1, "x" })),
        ];

        foreach (var schema in schemas)
        {
            // 逐个报出是哪一条没通过：一整批断言失败时，默认消息只给"N 条里有一条"，不说是哪条。
            Assert.Null(Record.Exception(() => JsonSchemaGuard.AssertSupportedJsonSchema(schema)));
        }
    }

    // ── 2 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void RetainsAnObjectRootGuardOnlyAtConsumersThatNeedIt()
    {
        var raw = Schema(("type", "object"));
        var node = JsonSchemaGuard.AssertObjectJsonSchema(raw);

        // 断言函数不改变值：句柄拿回来的就是**同一棵树**（上游 `asserts schema is JsonSchemaNode`
        // 也是零运行期动作）。一个"顺手复制一份"的实现会让调用方之后的写入落到副本上。
        Assert.Same(raw, node.Raw);
        Assert.True(node.Has("type"));
        Assert.False(node.Has("properties"));

        foreach (var schema in new object?[]
                 {
                     Schema(),
                     Schema(("type", "string")),
                     Schema(("type", "array")),
                     Schema(("oneOf", new object?[] { Schema(("type", "string")), Schema(("type", "null")) })),
                 })
        {
            Assert.Equal(
                ["schema.type must be \"object\" (structured output is object-rooted)"],
                ViolationsOf(schema, objectRoot: true));
        }
    }

    // ── 3 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void RejectsNonSchemaNodesUnknownTypesAndTypeArrays()
    {
        Assert.Equal(["schema must be a schema object"], ViolationsOf(null));
        Assert.Equal(["schema must be a schema object"], ViolationsOf(new object?[0]));
        Assert.Equal(["schema must be a schema object"], ViolationsOf("no"));

        // 上游只断言了前缀 `/type must be one of/`：这条文案的动词选的是"必须是一个类型名"，
        // 后半句是那七个字的枚举，本仓只钉前缀（整句另有一条，见 `...FormatsTheRejection...`）。
        Assert.StartsWith("schema.type must be one of", ViolationsOf(Schema(("type", "tuple")))[0]);

        Assert.Equal(
            ["schema.type must be a single type string (type arrays are not supported)"],
            ViolationsOf(Schema(("type", new object?[] { "string", "null" }))));
    }

    // ── 4 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void EnforcesOneOfVocabularyAndItsMinimumBranchCount()
    {
        Assert.Equal(
            ["schema.oneOf must be an array of at least two schemas"],
            ViolationsOf(Schema(("oneOf", new object?[0]))));
        Assert.Equal(
            ["schema.oneOf must be an array of at least two schemas"],
            ViolationsOf(Schema(("oneOf", new object?[] { Schema() }))));
        Assert.Equal(
            ["schema.oneOf must be an array of at least two schemas"],
            ViolationsOf(Schema(("oneOf", "x"))));
        Assert.Equal(
            ["schema cannot declare both type and oneOf"],
            ViolationsOf(Schema(("type", "string"), ("oneOf", new object?[] { Schema(), Schema() }))));
        Assert.Equal(
            ["schema.items is not supported beside oneOf"],
            ViolationsOf(Schema(("oneOf", new object?[] { Schema(("type", "string")), Schema(("type", "number")) }), ("items", Schema()))));

        Assert.Contains("schema.oneOf[1].type", ViolationsOf(
            Schema(("oneOf", new object?[] { Schema(("type", "string")), Schema(("type", "weird")) })))[0]);
    }

    // ── 4b（换方向的判据：上游是"稀疏数组"，本仓是"分支是 null"）─────────────

    [Fact]
    public void RejectsANullUnionBranchWithItsBranchPath()
    {
        // 上游用稀疏数组与 `Proxy` 制造"长度说有 2 个、实际拿不到第 2 个"，本仓的数组天然稠密，
        // 但"某一支不是 schema 对象"这件事照样能构造出来，而且路径必须点到具体下标——
        // 报在 `schema.oneOf` 上会让作者以为结构错了，实际是那一支写坏了。
        Assert.Equal(
            ["schema.oneOf[1] must be a schema object"],
            ViolationsOf(Schema(("oneOf", new object?[] { Schema(("type", "string")), null }))));
    }

    // ── 5 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void RejectsUnknownAndMisplacedKeywordsInsteadOfAcceptingThem()
    {
        foreach (var keyword in new[] { "anyOf", "allOf", "not", "pattern", "minimum", "maxLength", "$ref" })
        {
            Assert.Contains(
                $"schema.{keyword} is not a supported keyword",
                ViolationsOf(Schema(("type", "object"), (keyword, new object?[0])))[0]);
        }

        Assert.Equal(
            ["schema.items is not supported on type \"object\""],
            ViolationsOf(Schema(("type", "object"), ("items", Schema()))));
        Assert.Equal(
            ["schema.properties is not supported on type \"array\""],
            ViolationsOf(Schema(("type", "array"), ("properties", Schema()))));
        Assert.Equal(
            ["schema.enum is not supported on type \"object\""],
            ViolationsOf(Schema(("type", "object"), ("enum", new object?[] { "x" }))));
        Assert.Equal(
            ["schema.const is not supported on type \"array\""],
            ViolationsOf(Schema(("type", "array"), ("const", null))));

        // 一条没有 type/oneOf 的 schema 是"无约束 JSON"，于是六个同级关键字全都无处安放。
        // 顺序 = `ONE_OF_SIBLING_KEYWORDS` 的顺序（上游 6 条，逐条对齐）。
        Assert.Equal(
            [
                "schema.properties requires type or oneOf",
                "schema.required requires type or oneOf",
                "schema.additionalProperties requires type or oneOf",
                "schema.items requires type or oneOf",
                "schema.enum requires type or oneOf",
                "schema.const requires type or oneOf",
            ],
            ViolationsOf(Schema(
                ("properties", Schema()),
                ("required", new object?[0]),
                ("additionalProperties", true),
                ("items", Schema()),
                ("enum", new object?[0]),
                ("const", null))));
    }

    // ── 6 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void ReportsEveryIndependentSchemaViolation()
    {
        // 三条互不相关：一个不认识的键、一个不认识的孩子类型、一个不认识的孙键。
        // 断言**条数**而不是内容：这条判的是"没有在第一条就停"。
        Assert.Equal(
            3,
            ViolationsOf(Schema(
                ("type", "object"),
                ("pattern", "x"),
                ("properties", Schema(
                    ("a", Schema(("type", "weird"))),
                    ("b", Schema(("type", "string"), ("minimum", 1))))))).Length);
    }

    // ── 7 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void ValidatesObjectPropertiesRequiredNamesAndOpenness()
    {
        Assert.Equal(
            ["schema.properties must be an object of schemas"],
            ViolationsOf(Schema(("type", "object"), ("properties", new object?[0]))));
        Assert.Equal(
            ["schema.properties.a must be a schema object"],
            ViolationsOf(Schema(("type", "object"), ("properties", Schema(("a", "x"))))));
        Assert.Equal(
            ["schema.required must be an array of strings"],
            ViolationsOf(Schema(("type", "object"), ("required", "a"))));
        Assert.Equal(
            ["schema.required must be an array of strings"],
            ViolationsOf(Schema(("type", "object"), ("required", new object?[] { 1 }))));
        Assert.Equal(
            ["schema.required names \"missing\" which is not in properties"],
            ViolationsOf(Schema(("type", "object"), ("properties", Schema()), ("required", new object?[] { "missing" }))));
        Assert.Equal(
            ["schema.additionalProperties must be a boolean"],
            ViolationsOf(Schema(("type", "object"), ("additionalProperties", "yes"))));

        // 在场但为 null ≠ 缺席：两条都要报，且顺序是先 properties、后 required
        // （尾任务的违规排在子分支之后）。
        Assert.Equal(
            ["schema.properties must be an object of schemas"],
            ViolationsOf(Schema(("type", "object"), ("properties", null))));
        Assert.Equal(
            [
                "schema.properties must be an object of schemas",
                "schema.required names \"missing\" which is not in properties",
            ],
            ViolationsOf(Schema(("type", "object"), ("properties", null), ("required", new object?[] { "missing" }))));
    }

    // ── 8 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void RequiresTypeCorrectScalarEnumAndConstValues()
    {
        foreach (var schema in new object?[]
                 {
                     Schema(("type", "string"), ("enum", new object?[] { "a" }), ("const", "a")),
                     Schema(("type", "number"), ("enum", new object?[] { 1.5 }), ("const", 1.5)),
                     Schema(("type", "integer"), ("enum", new object?[] { 1 }), ("const", 1)),
                     Schema(("type", "boolean"), ("enum", new object?[] { true }), ("const", true)),
                     Schema(("type", "null"), ("enum", new object?[] { null }), ("const", null)),
                 })
        {
            Assert.Null(Record.Exception(() => JsonSchemaGuard.AssertSupportedJsonSchema(schema)));
        }

        Assert.Equal(
            ["schema.enum must be a non-empty array of string values"],
            ViolationsOf(Schema(("type", "string"), ("enum", new object?[0]))));
        Assert.Equal(
            ["schema.enum must be a non-empty array of number values"],
            ViolationsOf(Schema(("type", "number"), ("enum", new object?[] { "1" }))));
        Assert.Equal(
            ["schema.enum must be a non-empty array of integer values"],
            ViolationsOf(Schema(("type", "integer"), ("enum", new object?[] { 1.5 }))));

        // NaN 与负零是"看起来是数字、其实不是 JSON 数字"的两个代表（前者写出去变 null，
        // 后者写出去变 0）。
        Assert.Equal(
            ["schema.enum must be a non-empty array of number values"],
            ViolationsOf(Schema(("type", "number"), ("enum", new object?[] { double.NaN }))));
        Assert.Equal(
            ["schema.const must be a number value"],
            ViolationsOf(Schema(("type", "number"), ("const", -0.0))));
        Assert.Equal(
            ["schema.const must be a boolean value"],
            ViolationsOf(Schema(("type", "boolean"), ("const", 1))));

        // 在场但为 null 的 enum：与上游 `enum: undefined` 同一个结论（不是"缺席就放过"）。
        Assert.Equal(
            ["schema.enum must be a non-empty array of string values"],
            ViolationsOf(Schema(("type", "string"), ("enum", null))));

        Assert.Equal(
            ["schema.const must be one of schema.enum when both are declared"],
            ViolationsOf(Schema(("type", "string"), ("enum", new object?[] { "a" }), ("const", "b"))));

        // 数值身份：`1` / `1L` / `1.0` 是同一个 JSON 数字（上游只有一种 number）。
        // 写成 int 与 long 两个盒子，是"同一个数被判成两个"最容易漏的那一格。
        Assert.Null(Record.Exception(() => JsonSchemaGuard.AssertSupportedJsonSchema(
            Schema(("type", "integer"), ("enum", new object?[] { 1 }), ("const", 1L)))));
    }

    // ── 9 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void ValidatesAnnotationTypesAndLosslessJsonPayloads()
    {
        Assert.Equal(["schema.description must be a string"], ViolationsOf(Schema(("description", 1))));
        Assert.Equal(["schema.title must be a string"], ViolationsOf(Schema(("title", 1))));

        // ⚠️ 这一条与上游方向**相反**：上游 `default: undefined` 必须被拒，而本仓的 `null`
        // 是合法 JSON（C004：C# 的 null 同时覆盖 JS 的 null 与 undefined）。
        // 于是"缺席的默认值"在本仓只有一个写法——真的不写这个键。
        Assert.Null(Record.Exception(() => JsonSchemaGuard.AssertSupportedJsonSchema(Schema(("default", null)))));

        Assert.Equal(
            ["schema.default annotation must be lossless JSON data"],
            ViolationsOf(Schema(("default", double.PositiveInfinity))));
        Assert.Equal(
            ["schema.examples annotation must be lossless JSON data"],
            ViolationsOf(Schema(("examples", new object?[] { new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero) }))));

        var cyclic = Schema();
        cyclic["self"] = cyclic;
        Assert.Equal(
            ["schema.default annotation must be lossless JSON data"],
            ViolationsOf(Schema(("default", cyclic))));
    }

    // ── 10（换方向的判据：上游是"跨 realm 的普通对象"，本仓是"换了具体实现类的字典"）──

    [Fact]
    public void AcceptsAnnotationContainersOfAnyConcreteDictionaryType()
    {
        // 上游在这里判的是"另一个 realm 的 Object.prototype 直系对象也要认"，动机是
        // 别把"实现不同"当成"形状不同"。本仓的对应情形是同一份契约、不同具体类型：
        // `ReadOnlyDictionary` 不是 `Dictionary`，但它是同一个 `IReadOnlyDictionary`。
        // 一个写成 `is Dictionary<string, object?>` 的实现会在这里红。
        var readOnlyProperties = new ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["value"] = Schema(("type", "string")),
            });
        var readOnlySchema = new ReadOnlyDictionary<string, object?>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "object" });

        Assert.Null(Record.Exception(() => JsonSchemaGuard.AssertSupportedJsonSchema(readOnlySchema)));
        Assert.Null(Record.Exception(() => JsonSchemaGuard.AssertSupportedJsonSchema(
            Schema(("type", "object"), ("properties", readOnlyProperties)))));
        Assert.Null(Record.Exception(() => JsonSchemaGuard.AssertSupportedJsonSchema(
            Schema(("default", readOnlySchema)))));

        // ⚠️ 反面：值类型参数不是 `object` 的字典不认。`IReadOnlyDictionary<,>` **不**对值参数
        // 协变，所以 `Dictionary<string, string>` 不是同一个形状——这条判据的作用是让这个边界
        // 在有人拿"键值都是字符串的字典"当 schema 传进来时**看得见**，而不是得到一个
        // "必须是一个 schema 对象"的谜语。
        // （注意：`Dictionary<string, object>` 是**认**的——`object?` 在运行期被擦除，
        // 一度以为这里会拒，判据把这个假设打红了；见 `IsPlainJsonRecord` 的备注。）
        Assert.Equal(
            ["schema must be a schema object"],
            ViolationsOf(new Dictionary<string, string>(StringComparer.Ordinal) { ["type"] = "string" }));
        Assert.Null(Record.Exception(() => JsonSchemaGuard.AssertSupportedJsonSchema(
            new Dictionary<string, object>(StringComparer.Ordinal) { ["type"] = "string" })));
    }

    // ── 11 ───────────────────────────────────────────────────────────────────

    [Fact]
    public void RejectsCyclicStructureButPermitsSiblingReuse()
    {
        var cyclic = Schema(("type", "object"));
        cyclic["properties"] = Schema(("self", cyclic));
        Assert.Equal(["schema.properties.self is circular"], ViolationsOf(cyclic));

        // 兄弟复用同一个子 schema 是合法的（JSON 会展开两份）。写成全局"已见集合"会把它判成环。
        var leaf = Schema(("type", "string"));
        Assert.Null(Record.Exception(() => JsonSchemaGuard.AssertSupportedJsonSchema(
            Schema(("type", "object"), ("properties", Schema(("a", leaf), ("b", leaf)))))));

        Assert.Equal(
            ["schema.properties must be an object of schemas"],
            ViolationsOf(Schema(("type", "object"), ("properties", new object?[] { "a" }))));
        Assert.Equal(
            ["schema.properties.at must be a schema object"],
            ViolationsOf(Schema(("type", "object"), ("properties", Schema(("at", new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero)))))));
    }

    // ── 12 ───────────────────────────────────────────────────────────────────

    [Fact]
    public void AssertsDeeplyNestedRawUnionsWithoutUsingTheCallStack()
    {
        // 上游同一深度（5,000）。.NET 的栈溢出**不可捕获**：递归写法在这里的症状不是
        // "这条用例失败"，而是测试宿主整个消失、报出"没有汇总行"。
        const int Depth = 5_000;
        object? schema = Schema(("type", "string"));
        for (var index = 0; index < Depth; index++)
        {
            schema = Schema(("oneOf", new object?[] { schema, Schema(("type", "null")) }));
        }

        Assert.Null(Record.Exception(() => JsonSchemaGuard.AssertSupportedJsonSchema(schema)));
    }

    // ── 13 ───────────────────────────────────────────────────────────────────

    [Fact]
    public void UsesOwnKeySemanticsForRequiredDeclarations()
    {
        // `toString` 在 JS 里从原型链上"查得到"，所以上游这条判的是"自有键"。
        // 本仓对应的是任何"回落到别的名字来源"的实现（例如拿 `Type.GetProperty` 去猜）。
        Assert.Equal(
            ["schema.required names \"toString\" which is not in properties"],
            ViolationsOf(Schema(("type", "object"), ("properties", Schema()), ("required", new object?[] { "toString" }))));
    }

    // ── 14（换方向的判据：上游是"会抛的 Proxy"，本仓是"会抛的字典"）─────────

    [Fact]
    public void ReportsAThrowingAnnotationContainerAsALossyPayload()
    {
        var hostile = new ThrowingDictionary(Schema(("type", "string")));

        // 异常必须变成一条违规，而不是逃出去：调用方对"schema 不合规"的处置是上报，
        // 一次未处理异常会让上报路径自己炸掉（上游同一个位置也是 catch）。
        Assert.Equal(
            ["schema.examples annotation must be lossless JSON data"],
            ViolationsOf(Schema(("examples", hostile))));
    }

    // ── 15 ───────────────────────────────────────────────────────────────────

    [Fact]
    public void FormatsTheRejectionWithTheUpstreamWordingAndCode()
    {
        var single = Assert.Throws<JsonSchemaError>(() => JsonSchemaGuard.AssertSupportedJsonSchema(null));
        Assert.Equal("unsupported JSON schema: schema must be a schema object", single.Message);
        Assert.Equal("UNSUPPORTED_SCHEMA", single.Code);
        Assert.Equal("JsonSchemaError", single.Name);
        Assert.Equal(["schema must be a schema object"], single.Violations);

        // 多条用 "; " 连接（不是 ", "）：条目自己带引号与括号，逗号会让"一条里有两个名字"
        // 与"两条"看起来一样。
        var several = Assert.Throws<JsonSchemaError>(() => JsonSchemaGuard.AssertSupportedJsonSchema(
            Schema(("type", "object"), ("properties", null), ("required", new object?[] { "missing" }))));
        Assert.Equal(
            "unsupported JSON schema: schema.properties must be an object of schemas; schema.required names \"missing\" which is not in properties",
            several.Message);
    }

    // ── 自己的补充：三个形状守卫的正面 ───────────────────────────────────────

    [Fact]
    public void RecognisesTheJsonAlphabetThroughTheThreeShapeGuards()
    {
        Assert.True(JsonSchemaGuard.IsPlainJsonRecord(Schema(("type", "string"))));
        Assert.True(JsonSchemaGuard.IsJsonSchemaRecord(Schema(("type", "string"))));
        Assert.False(JsonSchemaGuard.IsPlainJsonRecord(new object?[] { 1 }));

        // 值类型数组也算普通数组（上游只有一个 number 类型，没有这个岔口）——
        // 这条判的是"按下标读完"，不是"元素是 object"。
        Assert.True(JsonSchemaGuard.IsPlainJsonArray(new object?[] { 1, "x" }));
        Assert.True(JsonSchemaGuard.IsPlainJsonArray(new[] { 1, 2 }));
        Assert.True(JsonSchemaGuard.IsPlainJsonArray(new[] { "a" }));
        Assert.False(JsonSchemaGuard.IsPlainJsonArray("ax"));
        Assert.False(JsonSchemaGuard.IsPlainJsonArray(Schema()));
        Assert.False(JsonSchemaGuard.IsPlainJsonArray(new HashSet<string>(StringComparer.Ordinal) { "a" }));
    }

    // ── 夹具 ─────────────────────────────────────────────────────────────────

    /// <summary>按声明顺序建一个 schema 记录（顺序就是违规顺序，所以不能用集合初始化器的语言细节碰运气）。</summary>
    private static Dictionary<string, object?> Schema(params (string Key, object? Value)[] entries)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            map[key] = value;
        }

        return map;
    }

    /// <summary>取一次拒绝的违规清单；没被拒就直接失败（"预期会被拒"本身是判据的一部分）。</summary>
    private static string[] ViolationsOf(object? schema, bool objectRoot = false)
    {
        try
        {
            if (objectRoot)
            {
                JsonSchemaGuard.AssertObjectJsonSchema(schema);
            }
            else
            {
                JsonSchemaGuard.AssertSupportedJsonSchema(schema);
            }
        }
        catch (JsonSchemaError error)
        {
            return [.. error.Violations];
        }

        throw new InvalidOperationException("expected schema rejection");
    }

    /// <summary>一个"读注解就抛"的字典：对应上游那个 `ownKeys` 会抛的 `Proxy`。</summary>
    private sealed class ThrowingDictionary : IReadOnlyDictionary<string, object?>
    {
        private readonly IReadOnlyDictionary<string, object?> _inner;

        internal ThrowingDictionary(IReadOnlyDictionary<string, object?> inner) => _inner = inner;

        public object? this[string key] => _inner[key];

        public IEnumerable<string> Keys => _inner.Keys;

        public IEnumerable<object?> Values => _inner.Values;

        public int Count => _inner.Count;

        public bool ContainsKey(string key) => _inner.ContainsKey(key);

        public bool TryGetValue(string key, out object? value) => _inner.TryGetValue(key, out value);

        // 抛在**枚举**上，不是抛在下标器上：上游那条判的是 `ownKeys` 陷阱（遍历键时炸），
        // 本仓对应"遍历条目时炸"。抛在下标器上会被断言入口之外的地方先读到，判据就变成
        // 在判"哪一处先读"，而那是实现细节。
        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() =>
            throw new InvalidOperationException("annotation trap");

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
