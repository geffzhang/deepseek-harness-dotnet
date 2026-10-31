namespace Dsh.Tools.Tests;

/// <summary>
/// 作者面 schema DSL 的编译器（上游 `packages/core/tools/tests/schema.spec.ts`，**10 个 `it`**）。
/// </summary>
/// <remarks>
/// <para>
/// <b>处置：6 条 1:1、5 条按"不成立"或"天然成立但要钉住"换判据。</b> 上游 10 个 `it` 里有
/// **4 个是纯类型级**的（`expectTypeOf`：`InferValue` / `InferArgs` / 推理深度上界 /
/// "非法作者形式是编译错误"），它们在 C# 没有对应物——泛型不做类型级模式匹配，所以
/// <c>InferArgs</c> 那一族整体不存在（`C276`）。剩下 6 个运行期用例里有 1 个
/// （`preserves a property literally named __proto__`）在 C# **天然成立**：
/// <c>Dictionary&lt;string, object?&gt;</c> 没有原型链，索引器就是写数据。仍然留着它，
/// 因为"天然成立"是**当前容器实现**的性质，不是语言保证。
/// </para>
/// <para>
/// <b>有一条上游用例是反的。</b> 伪造清单里的 <c>{ type: 'json', default: undefined }</c>
/// 在本仓编译**通过**：C# 的 <c>null</c> 同时覆盖 JS 的 <c>undefined</c> 与 <c>null</c>（`C004`），
/// 而 <c>null</c> 是合法 JSON。同族的还有 <c>C273</c>（值校验）与 <c>C270</c>（形状守卫）。
/// </para>
/// <para>
/// <b>比上游多钉的是"为什么被拒"。</b> 上游对 14 种伪造形式只判 <c>toThrow(JsonSchemaError)</c>
/// ——只要抛了就过，哪怕抛的是**另一条**规则。这里每条都钉住**恰好那一条**违规文案：作者面的错
/// 与子集面的错措辞不同（<c>… is not supported by the value schema DSL</c> vs
/// <c>… must be an explicit true or false</c>），能被分辨，于是"拒绝的理由"也成了判据。
/// </para>
/// </remarks>
public sealed class AuthorSchemaTests
{
    // ── 1 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void CompilesEveryValueRootAndTheAuthorOnlyJsonNode()
    {
        AssertJsonEqual(
            Schema(("type", "string"), ("enum", new object?[] { "a", "b" }), ("const", "a")),
            AuthorSchema.CompileValueSpec(
                Schema(("type", "string"), ("enum", new object?[] { "a", "b" }), ("const", "a"))));
        AssertJsonEqual(Schema(("type", "number")), AuthorSchema.CompileValueSpec(Schema(("type", "number"))));
        AssertJsonEqual(Schema(("type", "integer")), AuthorSchema.CompileValueSpec(Schema(("type", "integer"))));
        AssertJsonEqual(Schema(("type", "boolean")), AuthorSchema.CompileValueSpec(Schema(("type", "boolean"))));
        AssertJsonEqual(Schema(("type", "null")), AuthorSchema.CompileValueSpec(Schema(("type", "null"))));

        // 作者面的 `json` 节点编译成**空 schema**：原始子集里没有 `json` 这个类型。
        AssertJsonEqual(
            Schema(("type", "array"), ("items", Schema())),
            AuthorSchema.CompileValueSpec(Schema(("type", "array"), ("items", Schema(("type", "json"))))));

        AssertJsonEqual(
            Schema(("type", "object"), ("additionalProperties", false), ("properties", Schema())),
            AuthorSchema.CompileValueSpec(
                Schema(
                    ("type", "object"),
                    ("additionalProperties", false),
                    ("properties", Schema()))));

        // 四个注解键原样落地（`json` 节点是唯一一个"只带注解"的形态）。
        AssertJsonEqual(
            Schema(
                ("description", "anything"),
                ("title", "Any JSON"),
                ("default", null),
                ("examples", new object?[] { Schema(("nested", true)) })),
            AuthorSchema.CompileValueSpec(
                Schema(
                    ("type", "json"),
                    ("description", "anything"),
                    ("title", "Any JSON"),
                    ("default", null),
                    ("examples", new object?[] { Schema(("nested", true)) }))));

        AssertJsonEqual(
            Schema(("oneOf", new object?[] { Schema(("type", "string")), Schema(("type", "null")) })),
            AuthorSchema.CompileValueSpec(
                Schema(("oneOf", new object?[] { Schema(("type", "string")), Schema(("type", "null")) }))));
    }

    // ── 2 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void KeepsTheImplicitParameterRootOpenWhilePreservingExplicitObjectOpenness()
    {
        var compiled = AuthorSchema.CompileParameterSpec(Schema(
            ("closed", Schema(
                ("type", "object"),
                ("additionalProperties", false),
                ("required", true),
                ("properties", Schema(("id", Schema(("type", "integer"), ("required", true))))))),
            ("open", Schema(("type", "object"), ("additionalProperties", true)))));

        var expectedClosed = Schema(
            ("type", "object"),
            ("additionalProperties", false),
            ("properties", Schema(("id", Schema(("type", "integer"))))),
            ("required", new object?[] { "id" }));
        var expectedOpen = Schema(("type", "object"), ("additionalProperties", true));

        AssertJsonEqual(
            Schema(
                ("type", "object"),
                ("properties", Schema(("closed", expectedClosed), ("open", expectedOpen))),
                ("required", new object?[] { "closed" })),
            compiled);

        // 隐式参数根**不**声明 additionalProperties：多余的实参不该被拒。
        var root = (IReadOnlyDictionary<string, object?>)compiled.Raw!;
        Assert.False(root.ContainsKey("additionalProperties"));
    }

    // ── 3 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void RejectsRuntimeForgedAuthorFormsRatherThanCompilingThemLossily()
    {
        // 每条都钉"恰好那一条"违规：拒绝的理由也是契约（作者面 vs 子集面两种措辞）。
        (string Label, object? Spec, string Violation)[] forged =
        [
            ("显式对象少开闭", Schema(("type", "object")),
                "schema.additionalProperties must be explicitly true or false"),
            ("oneOf 只有一支", Schema(("oneOf", new object?[] { Schema(("type", "string")) })),
                "schema.oneOf must be an array of at least two schemas"),
            ("enum 与 type 不一致", Schema(("type", "number"), ("enum", new object?[] { "1" })),
                "schema.enum must be a non-empty array of number values"),
            ("const 不在 enum 里", Schema(("type", "string"), ("enum", new object?[] { "a" }), ("const", "b")),
                "schema.const must be one of schema.enum when both are declared"),
            ("整数节点上的小数 const", Schema(("type", "integer"), ("const", 1.5)),
                "schema.const must be a integer value"),
            ("items 里带了 required", Schema(("type", "array"), ("items", Schema(("type", "string"), ("required", true)))),
                "schema.items.required is not supported by the value schema DSL"),
            ("items 不是对象", Schema(("type", "array"), ("items", 42)),
                "schema.items must be a value schema object"),
            ("多了个键", Schema(("type", "string"), ("extra", true)),
                "schema.extra is not supported by the value schema DSL"),
            ("type 与 oneOf 并存", Schema(
                ("type", "string"),
                ("oneOf", new object?[] { Schema(("type", "string")), Schema(("type", "null")) })),
                "schema cannot declare both type and oneOf"),
            ("oneOf 不是数组", Schema(("oneOf", "not-an-array")),
                "schema.oneOf must be an array of at least two value schemas"),
            ("enum 不是数组", Schema(("type", "string"), ("enum", "a")),
                "schema.enum must be a non-empty array of scalar values"),
            ("空节点", Schema(),
                "schema.type must be string/number/integer/boolean/null/array/object/json, or use oneOf"),
            ("根不是对象", null,
                "schema must be a value schema object"),

            // 上游的"稀疏 oneOf"在本仓没有对应物（数组天然稠密，`C270`）；能构造出来的
            // 等价物是"分支位上有个空洞"——它必须在**分支路径**上被拒，而不是在根上。
            ("oneOf 的分支位是空洞", Schema(("oneOf", new object?[] { Schema(("type", "string")), null })),
                "schema.oneOf[1] must be a value schema object"),
        ];

        foreach (var (label, spec, violation) in forged)
        {
            var error = Assert.Throws<JsonSchemaError>(() => AuthorSchema.CompileValueSpec(spec));
            Assert.True(
                error.Violations.SequenceEqual([violation], StringComparer.Ordinal),
                $"{label}：期望 \u300c{violation}\u300d，实际 \u300c{string.Join(" / ", error.Violations)}\u300d");
        }

        (string Label, object? Spec, string Violation)[] forgedParameters =
        [
            ("属性上的 required 只能取 true", Schema(("value", Schema(("type", "string"), ("required", false)))),
                "parameters.value.required must be true when present"),
            ("参数根不是对象", null,
                "parameters must be an object of value schemas"),
            ("属性不是对象", Schema(("bad", 42)),
                "parameters.bad must be a value schema object"),
        ];

        foreach (var (label, spec, violation) in forgedParameters)
        {
            var error = Assert.Throws<JsonSchemaError>(() => AuthorSchema.CompileParameterSpec(spec));
            Assert.True(
                error.Violations.SequenceEqual([violation], StringComparer.Ordinal),
                $"{label}：期望 \u300c{violation}\u300d，实际 \u300c{string.Join(" / ", error.Violations)}\u300d");
        }

        // 反方向：`default: null` **在场且合法**，于是编译通过（上游那条用 `undefined` 的
        // 伪造形式在本仓不存在，`C004`）。正对照不可省：否则上面 17 条可以靠"什么都拒"全绿。
        AssertJsonEqual(
            Schema(("default", null)),
            AuthorSchema.CompileValueSpec(Schema(("type", "json"), ("default", null))));
    }

    // ── 4 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void RejectsCyclicAuthorSchemas()
    {
        var selfReferential = Schema(("type", "array"));
        selfReferential["items"] = selfReferential;
        var valueError = Assert.Throws<JsonSchemaError>(() => AuthorSchema.CompileValueSpec(selfReferential));
        Assert.Equal(["schema.items is circular"], valueError.Violations);

        var properties = Schema();
        properties["self"] = Schema(("type", "object"), ("additionalProperties", true), ("properties", properties));
        var parameterError = Assert.Throws<JsonSchemaError>(() => AuthorSchema.CompileParameterSpec(properties));
        Assert.Equal(["parameters.self.properties is circular"], parameterError.Violations);
    }

    // ── 5 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void CompilesDeeplyNestedAuthorUnionsWithoutUsingTheCallStack()
    {
        const int Depth = 5_000;
        object? spec = Schema(("type", "string"));
        for (var index = 0; index < Depth; index++)
        {
            spec = Schema(("oneOf", new object?[] { spec, Schema(("type", "null")) }));
        }

        var compiled = AuthorSchema.CompileValueSpec(spec).Raw!;

        // 往下走也用循环（判据自己递归同样会爆栈，而那会被读成"实现有问题"）。
        var cursor = (IReadOnlyDictionary<string, object?>)compiled;
        var layers = 0;
        while (cursor.ContainsKey("oneOf"))
        {
            cursor = (IReadOnlyDictionary<string, object?>)((IReadOnlyList<object?>)cursor["oneOf"]!)[0]!;
            layers++;
        }

        Assert.Equal(Depth, layers);
        AssertJsonEqual(Schema(("type", "string")), cursor);
    }

    // ── 6 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void KeepsAPropertyLiterallyNamedProtoAsSchemaData()
    {
        // 上游要靠 `Object.create(null)` ＋ `Object.defineProperty` 才敢写这个名字；本仓的
        // 字典没有原型链，于是**天然**成立。留一条判据是因为"天然成立"是当前容器的性质：
        // 换成带原型语义（或任何"特殊键"处理）的容器，这条会立刻红。
        var parameters = Schema();
        parameters["__proto__"] = Schema(("type", "string"), ("required", true));

        var compiled = AuthorSchema.CompileParameterSpec(parameters);
        var root = (IReadOnlyDictionary<string, object?>)compiled.Raw!;
        var properties = (IReadOnlyDictionary<string, object?>)root["properties"]!;

        Assert.True(properties.ContainsKey("__proto__"));
        AssertJsonEqual(Schema(("type", "string")), properties["__proto__"]);
        Assert.Equal(["__proto__"], (IReadOnlyList<object?>)root["required"]!);
    }

    // ── 7（自有）────────────────────────────────────────────────────────────

    [Fact]
    public void CopiesTheFourAnnotationKeysVerbatim()
    {
        // 注解是"原样搬"的：类型对不对由断言层判（`description` 必须是字符串那两条在
        // `JsonSchemaSubsetTests` 里）。这里钉的是**在场即拷**，包括 `default: null`——
        // 用"读出来非 null 才拷"会把它静默丢掉，而它是最常见的注解之一。
        var compiled = AuthorSchema.CompileValueSpec(Schema(
            ("type", "string"),
            ("description", "d"),
            ("title", "t"),
            ("default", null),
            ("examples", new object?[] { "x" })));

        AssertJsonEqual(
            Schema(("type", "string"), ("description", "d"), ("title", "t"), ("default", null), ("examples", new object?[] { "x" })),
            compiled);

        // `required` 不落地：它是纯作者面的（这里连"是不是参数属性"都不影响——根上的
        // `required` 在词表外，见下一条判据）。
        var parameterRoot = (IReadOnlyDictionary<string, object?>)AuthorSchema.CompileParameterSpec(
            Schema(("value", Schema(("type", "string"), ("required", true))))).Raw!;
        var property = (IReadOnlyDictionary<string, object?>)((IReadOnlyDictionary<string, object?>)parameterRoot["properties"]!)["value"]!;
        Assert.Equal(["type"], property.Keys);
    }

    // ── 8（自有）────────────────────────────────────────────────────────────

    [Fact]
    public void RejectsEveryKeyOutsideTheDeclaredVocabulary()
    {
        // 词表按形态收窄：同一批键在不同形态上各自被拒，而参数属性**多一个** `required`。
        (string Label, object? Spec, string Violation)[] rejected =
        [
            ("标量上带 required", Schema(("type", "string"), ("required", true)),
                "schema.required is not supported by the value schema DSL"),
            ("标量上带 items", Schema(("type", "string"), ("items", Schema())),
                "schema.items is not supported by the value schema DSL"),
            ("对象上带 items", Schema(("type", "object"), ("additionalProperties", true), ("items", Schema())),
                "schema.items is not supported by the value schema DSL"),
            ("对象上带 enum", Schema(("type", "object"), ("additionalProperties", true), ("enum", new object?[] { 1 })),
                "schema.enum is not supported by the value schema DSL"),
            ("数组上带 properties", Schema(("type", "array"), ("properties", Schema())),
                "schema.properties is not supported by the value schema DSL"),
            ("json 节点带 enum", Schema(("type", "json"), ("enum", new object?[] { 1 })),
                "schema.enum is not supported by the value schema DSL"),
            ("oneOf 上带 enum", Schema(
                ("oneOf", new object?[] { Schema(("type", "string")), Schema(("type", "null")) }),
                ("enum", new object?[] { 1 })),
                "schema.enum is not supported by the value schema DSL"),
            ("oneOf 上带 additionalProperties", Schema(
                ("oneOf", new object?[] { Schema(("type", "string")), Schema(("type", "null")) }),
                ("additionalProperties", true)),
                "schema.additionalProperties is not supported by the value schema DSL"),

            // `required` 只在**参数属性**这一层合法：`oneOf` 的分支不是参数属性，
            // 数组的 `items` 也不是（后者在伪造清单里）。
            ("oneOf 分支上带 required", Schema(
                ("oneOf", new object?[] { Schema(("type", "string"), ("required", true)), Schema(("type", "null")) })),
                "schema.oneOf[0].required is not supported by the value schema DSL"),
        ];

        foreach (var (label, spec, violation) in rejected)
        {
            var error = Assert.Throws<JsonSchemaError>(() => AuthorSchema.CompileValueSpec(spec));
            Assert.True(
                error.Violations.SequenceEqual([violation], StringComparer.Ordinal),
                $"{label}：期望 \u300c{violation}\u300d，实际 \u300c{string.Join(" / ", error.Violations)}\u300d");
        }

        // 正对照：同一批键里只有 `required` 在**参数属性**上是合法的。
        AssertJsonEqual(
            Schema(("type", "object"), ("additionalProperties", true), ("properties", Schema())),
            AuthorSchema.CompileValueSpec(Schema(("type", "object"), ("additionalProperties", true), ("properties", Schema()))));
        Assert.Empty(AuthorSchema.ValidateArgs(
            Schema(("value", Schema(("type", "string"), ("required", true)))),
            Schema(("value", "x"))));
    }

    // ── 9（自有）────────────────────────────────────────────────────────────

    [Fact]
    public void CollectsRequiredNamesInDeclarationOrderAndOmitsTheKeywordWhenEmpty()
    {
        var compiled = AuthorSchema.CompileParameterSpec(Schema(
            ("second", Schema(("type", "string"), ("required", true))),
            ("first", Schema(("type", "integer"), ("required", true))),
            ("third", Schema(("type", "boolean")))));

        var root = (IReadOnlyDictionary<string, object?>)compiled.Raw!;

        // **声明序**，不是字典序：属性任务是倒着压栈的，出栈即声明序。一个"排序过"的实现
        // 能通过前面那条 `closed`/`open` 的用例（它恰好也是字典序），但过不了这一条。
        Assert.Equal(["second", "first"], (IReadOnlyList<object?>)root["required"]!);

        // 全可选 ⇒ **没有** `required` 键，不是空数组。两者在 JSON Schema 里等价，在判据里不等价。
        var optional = (IReadOnlyDictionary<string, object?>)AuthorSchema.CompileParameterSpec(
            Schema(("value", Schema(("type", "string"))))).Raw!;
        Assert.False(optional.ContainsKey("required"));

        // 显式对象节点也一样：`open` 那一支没有 required。
        var node = (IReadOnlyDictionary<string, object?>)AuthorSchema.CompileValueSpec(
            Schema(("type", "object"), ("additionalProperties", true))).Raw!;
        Assert.False(node.ContainsKey("required"));
    }

    // ── 10（自有）───────────────────────────────────────────────────────────

    [Fact]
    public void SharesARepeatedSubSchemaWithoutReportingItAsCircular()
    {
        // 同一个子 schema **对象**被两个兄弟复用：合法。`seen` 是"当前路径"上的集合——
        // 出这一层就摘掉（`LeaveCompileTask`），不是"全局已见"。做成全局集合的实现会在这里
        // 报 `parameters.b is circular`，而环形那两条判据照样全绿（它们只要求"报循环"）。
        var shared = Schema(("type", "string"));
        var compiled = AuthorSchema.CompileParameterSpec(Schema(("a", shared), ("b", shared)));

        AssertJsonEqual(
            Schema(
                ("type", "object"),
                ("properties", Schema(
                    ("a", Schema(("type", "string"))),
                    ("b", Schema(("type", "string")))))),
            compiled);

        // 深层复用（同一个子 schema 出现在嵌套的两处）也一样。
        var nested = Schema(("type", "integer"));
        Assert.Empty(AuthorSchema.ValidateArgs(
            Schema(
                ("left", Schema(("type", "object"), ("additionalProperties", true), ("properties", Schema(("n", nested))))),
                ("right", nested)),
            Schema(("left", Schema(("n", 1))), ("right", 2))));
    }

    // ── 11（自有）───────────────────────────────────────────────────────────

    [Fact]
    public void ValidateArgsLabelsTheImplicitRootAsAnAnonymousRoot()
    {
        var spec = Schema(("file", Schema(("type", "string"), ("required", true))));

        // 空 path 是**匿名根**哨兵，但它的效果只在**根这一层**读成 `arguments`：
        // 属性路径在空串上只给键名（`PropertyPath` 的第一段不加点），于是类型违规读成
        // `"file" must be a string`。传 `"value"` 会让它们变成 `"value.file"`——
        // 这条判据就是靠"没有那个词"抓住它。
        Assert.Equal(["missing required property \"file\""], AuthorSchema.ValidateArgs(spec, Schema()));
        Assert.Equal(["\"file\" must be a string"], AuthorSchema.ValidateArgs(spec, Schema(("file", 1))));
        Assert.Empty(AuthorSchema.ValidateArgs(spec, Schema(("file", "x"))));

        // 根这一层才是 `arguments` 出现的地方：实参根本不是对象。
        Assert.Equal(["\"arguments\" must be an object"], AuthorSchema.ValidateArgs(spec, "x"));

        // 参数 schema 本身不合规是**作者的错**，要抛；实参不合法只是返回值。
        Assert.Throws<JsonSchemaError>(() => AuthorSchema.ValidateArgs(Schema(("file", 42)), Schema()));
    }

    // ── 12（自有）───────────────────────────────────────────────────────────

    [Fact]
    public void BuildsToolArgsErrorWithTheJoinedViolations()
    {
        var error = new ToolArgsError(["a must be a string", "missing required property \"file\""]);

        // 分隔符是 `"; "`：违规条目自己带引号，用逗号会让"一条里有两个名字"与"两条"同形。
        Assert.Equal(
            "invalid arguments: a must be a string; missing required property \"file\"",
            error.Message);
        Assert.Equal(ToolArgsErrorCodes.InvalidArgs, error.Code);
        Assert.Equal("ToolArgsError", error.Name);
        Assert.Equal(["a must be a string", "missing required property \"file\""], error.Violations);
    }

    // ── 夹具 ─────────────────────────────────────────────────────────────────

    private static Dictionary<string, object?> Schema(params (string Key, object? Value)[] entries)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            map[key] = value;
        }

        return map;
    }

    private static void AssertJsonEqual(object? expected, JsonSchemaNode node) => AssertJsonEqual(expected, node.Raw);

    /// <summary>结构相等（上游 <c>toEqual</c> 的替身）：**不看键序**，看键集与每个值。</summary>
    /// <remarks>
    /// 键序不判是有意的：JSON 对象无序，上游的 <c>toEqual</c> 也不看。真正对顺序敏感的只有
    /// 数组（<c>required</c> 的名字、<c>oneOf</c> 的分支），而它们照常逐位比。
    /// </remarks>
    private static void AssertJsonEqual(object? expected, object? actual, string path = "$")
    {
        if (expected is IReadOnlyDictionary<string, object?> expectedMap)
        {
            Assert.True(
                actual is IReadOnlyDictionary<string, object?>,
                $"{path}: 期望一个对象，实际是 {Describe(actual)}");
            var actualMap = (IReadOnlyDictionary<string, object?>)actual!;
            Assert.True(
                expectedMap.Keys.OrderBy(static key => key, StringComparer.Ordinal)
                    .SequenceEqual(actualMap.Keys.OrderBy(static key => key, StringComparer.Ordinal)),
                $"{path}: 键集不同，期望 [{string.Join(", ", expectedMap.Keys)}]，"
                + $"实际 [{string.Join(", ", actualMap.Keys)}]");

            foreach (var (key, value) in expectedMap)
            {
                AssertJsonEqual(value, actualMap[key], $"{path}.{key}");
            }

            return;
        }

        if (expected is IReadOnlyList<object?> expectedList)
        {
            Assert.True(
                actual is IReadOnlyList<object?>,
                $"{path}: 期望一个数组，实际是 {Describe(actual)}");
            var actualList = (IReadOnlyList<object?>)actual!;
            Assert.True(
                expectedList.Count == actualList.Count,
                $"{path}: 长度不同，期望 {expectedList.Count}，实际 {actualList.Count}");

            for (var index = 0; index < expectedList.Count; index++)
            {
                AssertJsonEqual(expectedList[index], actualList[index], $"{path}[{index}]");
            }

            return;
        }

        Assert.True(
            Equals(expected, actual),
            $"{path}: 期望 {Describe(expected)}，实际 {Describe(actual)}");
    }

    private static string Describe(object? value) => value switch
    {
        null => "null",
        string text => $"\"{text}\"",
        _ => $"{value} ({value.GetType().Name})",
    };
}
