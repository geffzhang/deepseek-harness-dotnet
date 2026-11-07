namespace Dsh.Tools.Tests;

/// <summary>
/// 工具 schema DSL 的属性三条：编译器是总函数、校验器是总函数、生成器与校验器对偶
/// （上游 <c>packages/core/tools/tests/properties.spec.ts</c> 的
/// <c>describe('schema DSL properties')</c> <c>:130</c>／<c>:136</c>／<c>:142</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 换族到「规划过但一直没落」的属性测试族。</b> §283 后主线余账
/// 每个 <c>describe</c> 最多 2 条，按「支线凑不成一族就换族」重扫 68 个 core spec，
/// 把「按文件名零引用／早期按行数判过全份 ✅／账本判结构性挡住」三类旧判断都按
/// 代码路径重判：<c>session.spec.ts</c> 的合法载荷往返已由
/// <c>SessionTests.AssertSameEventData</c> 判过 <c>TurnEndEvent.Reason</c>；
/// <c>surface.spec.ts</c> 的 append opts 只剩「返回值 vs 落盘」一格；
/// <c>tools.spec.ts</c> 的 <c>schemas()</c> 白名单在本仓是 <c>ToolSchema</c>
/// 类型系统结构恒真；<c>cancel.spec.ts</c> 的 whenIdle 三条要精确控制同步窗口。
/// 而 <c>properties.spec.ts</c> 的 6 条同 <c>describe</c> 里，本仓
/// <c>AuthorSchemaTests</c> 只有**固定单点样本**：
/// <c>CollectsRequiredNamesInDeclarationOrderAndOmitsTheKeywordWhenEmpty</c> 判 root 层
/// required 声明序、<c>ValidateArgsLabelsTheImplicitRootAsAnAnonymousRoot</c> 判四个
/// 具体 args 的文案、<c>SharesARepeatedSubSchemaWithoutReportingItAsCircular</c> 判
/// 一个嵌套 args。三条组合性判据（任意 spec 编译不抛／任意 spec × 任意输入校验不抛／
/// 生成器给出的合法 args 必通过）从没以「一套样本 × 独立 oracle」落过。
/// </para>
/// <para>
/// <b>⚠️ 属性测试换固定样本（§274／§275 先例）：</b>上游
/// <c>fc.assert(fc.property(specArb(3), ...))</c> 换成一张手写样本表
/// （8 个 spec，覆盖 6 种叶类型、enum／const／oneOf、嵌套 object／array、
/// 必填／可选混合、两层嵌套），按上游 <c>minLength</c>／<c>maxLength</c> 取边界形状。
/// <c>validArgsForSpec</c> ⇒ 手写 <see cref="ValueFor"/> 生成器（按 spec 递归造值，
/// 必填键总在场）。<b>生成器与校验器是两条独立路径</b>：生成器只读作者方言、
/// 校验器只读编译后的 JSON Schema，两边不共享结论 ⇒ 这是「独立 oracle」而不是
/// 「两边对称比较」。工程条数仍按 3 条报，不虚增。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（防「裸夹具也绿」）：</b>三条都补样本数逐字、
/// 「每个样本真的跑过」的计数与逐字名单、正对照；T1 补每个属性都编译出来、
/// <c>required</c> 集合逐字、全可选样本无 <c>required</c> 键；T2 补组合数逐字、
/// 「非对象顶层真的产生违规」与「合法 args 零违规」两个正对照；T3 补
/// 「生成器真的按必填键产键」以及删一个必填键必被拒（<c>:151</c> 的组合性）。
/// 上游 <c>:151</c>／<c>:166</c> 的非法标量（<c>as never</c>）在本仓强类型上不可表达，
/// 属 <c>C113</c> 已登记形状，本片不取。
/// </para>
/// </remarks>
public sealed class SchemaDslPropertiesTests
{
    private static Dictionary<string, object?> Schema(params (string Key, object? Value)[] entries)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            map[key] = value;
        }

        return map;
    }

    /// <summary>一个样本：作者方言 spec ＋ 顶层标了 required 的键（按声明序）。</summary>
    private sealed record Sample(
        string Name,
        Dictionary<string, object?> Spec,
        string[] RequiredKeys,
        string[] NestedRequiredKeys);

    /// <summary>8 个边界样本；顺序即判据里逐字对上的名单。</summary>
    private static List<Sample> Samples() =>
    [
        new(
            "flat-scalars",
            Schema(
                ("a", Schema(("type", "string"), ("required", true))),
                ("b", Schema(("type", "integer"))),
                ("c", Schema(("type", "boolean"), ("required", true)))),
            ["a", "c"],
            []),
        new(
            "all-optional",
            Schema(("x", Schema(("type", "string"))), ("y", Schema(("type", "number")))),
            [],
            []),
        new(
            "enum-and-const",
            Schema(
                ("e", Schema(("type", "string"), ("enum", new object?[] { "a", "b" }), ("required", true))),
                ("k", Schema(("type", "string"), ("const", "fixed")))),
            ["e"],
            []),
        new(
            "one-of-and-integer",
            Schema(
                ("u", Schema(("oneOf", new object?[] { Schema(("type", "string")), Schema(("type", "null")) }))),
                ("v", Schema(("type", "integer"), ("required", true)))),
            ["v"],
            []),
        new(
            "nested-object",
            NestedObject(),
            ["obj"],
            ["id"]),
        new(
            "nested-array",
            Schema(
                ("list", Schema(("type", "array"), ("items", Schema(("type", "integer"))), ("required", true))),
                ("label", Schema(("type", "string")))),
            ["list"],
            []),
        new(
            "deep-two-levels",
            DeepTwoLevels(),
            ["outer"],
            ["inner", "n"]),
        new(
            "json-leaf",
            Schema(
                ("payload", Schema(("type", "json"))),
                ("name", Schema(("type", "string"), ("required", true)))),
            ["name"],
            []),
    ];

    /// <summary>一层嵌套 object：内层自带 required，括号分步写以免嵌套歧义。</summary>
    private static Dictionary<string, object?> NestedObject()
    {
        var properties = Schema(
            ("id", Schema(("type", "integer"), ("required", true))),
            ("note", Schema(("type", "string"))));
        var obj = Schema(
            ("type", "object"),
            ("additionalProperties", true),
            ("required", true),
            ("properties", properties));
        return Schema(("obj", obj));
    }

    /// <summary>两层嵌套 object：每层都带自己的 required，括号分步写以免嵌套歧义。</summary>
    private static Dictionary<string, object?> DeepTwoLevels()
    {
        var innermost = Schema(("n", Schema(("type", "string"), ("required", true))));
        var inner = Schema(
            ("type", "object"),
            ("additionalProperties", true),
            ("required", true),
            ("properties", innermost));
        var outer = Schema(
            ("type", "object"),
            ("additionalProperties", false),
            ("required", true),
            ("properties", Schema(
                ("inner", inner),
                ("tail", Schema(("type", "boolean"))))));
        return Schema(("outer", outer));
    }

    private static readonly string[] SampleNames =
    [
        "flat-scalars", "all-optional", "enum-and-const", "one-of-and-integer",
        "nested-object", "nested-array", "deep-two-levels", "json-leaf",
    ];

    /// <summary>按作者方言生成一个满足它的值（独立 oracle 的生成器半边）。</summary>
    private static object? ValueFor(IReadOnlyDictionary<string, object?> prop)
    {
        if (prop.TryGetValue("oneOf", out var branches)
            && branches is IReadOnlyList<object?> list
            && list.Count > 0
            && list[0] is IReadOnlyDictionary<string, object?> first)
        {
            return ValueFor(first);
        }

        if (prop.TryGetValue("const", out var constant))
        {
            return constant;
        }

        if (!prop.TryGetValue("type", out var rawType) || rawType is not string type)
        {
            return "x";
        }

        switch (type)
        {
            case "string":
                return prop.TryGetValue("enum", out var values)
                    && values is IReadOnlyList<object?> options
                    && options.Count > 0
                        ? options[0]
                        : "x";
            case "number":
                return 1.5;
            case "integer":
                return 1L;
            case "boolean":
                return true;
            case "null":
                return null;
            case "json":
                return Schema(("k", "v"));
            case "object":
                return ObjectFor(prop);
            case "array":
                return prop.TryGetValue("items", out var items)
                    && items is IReadOnlyDictionary<string, object?> itemSchema
                        ? new object?[] { ValueFor(itemSchema) }
                        : [];
            default:
                return "x";
        }
    }

    /// <summary>对象节点：每个声明的属性都按它自己的 schema 造一个值。</summary>
    private static Dictionary<string, object?> ObjectFor(IReadOnlyDictionary<string, object?> prop)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (prop.TryGetValue("properties", out var raw)
            && raw is IReadOnlyDictionary<string, object?> properties)
        {
            foreach (var (key, child) in properties)
            {
                result[key] = child is IReadOnlyDictionary<string, object?> childSchema
                    ? ValueFor(childSchema)
                    : "x";
            }
        }

        return result;
    }

    /// <summary>上游 <c>validArgsForSpec</c>：所有声明的属性都造出合法值。</summary>
    private static Dictionary<string, object?> ValidArgsFor(Sample sample)
    {
        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, child) in sample.Spec)
        {
            args[key] = child is IReadOnlyDictionary<string, object?> childSchema
                ? ValueFor(childSchema)
                : "x";
        }

        return args;
    }

    /// <summary><c>:130</c>：任意形状的 spec 都能编译，且编译结果逐字段对得上。</summary>
    [Fact]
    public void CompileParameterSpecIsTotalForEverySpecShape()
    {
        var samples = Samples();
        Assert.Equal(8, samples.Count);

        var seen = new List<string>();
        foreach (var sample in samples)
        {
            // 总函数：这一句不许抛；返回的是一个结构完整的对象根。
            var node = AuthorSchema.CompileParameterSpec(sample.Spec);
            var root = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(node.Raw);
            Assert.Equal("object", Assert.IsType<string>(root["type"]));
            Assert.False(root.ContainsKey("additionalProperties"));

            var properties = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(root["properties"]!);
            Assert.Equal(sample.Spec.Count, properties.Count);
            foreach (var key in sample.Spec.Keys)
            {
                Assert.True(properties.ContainsKey(key), $"{sample.Name}: 属性 {key} 没编译出来");
            }

            // required 集合按声明序逐字，全可选时整个键缺席。
            if (sample.RequiredKeys.Length == 0)
            {
                Assert.False(root.ContainsKey("required"));
            }
            else
            {
                Assert.Equal(
                    sample.RequiredKeys,
                    Assert.IsAssignableFrom<IReadOnlyList<object?>>(root["required"]!)
                        .Select(static value => Assert.IsType<string>(value))
                        .ToArray());
            }

            seen.Add(sample.Name);
        }

        Assert.Equal(SampleNames, seen);
    }

    /// <summary><c>:136</c>：任意 spec × 任意输入，校验器都是总函数。</summary>
    [Fact]
    public void ValidateArgsIsTotalForEverySpecAndAnyInput()
    {
        var samples = Samples();
        object?[] inputs =
        [
            null,
            "not-an-object",
            1L,
            true,
            new object?[] { 1, 2 },
            Schema(),
            Schema(("unknown", 1)),
            Schema(("a", 1)),
        ];

        var pairs = 0;
        foreach (var sample in samples)
        {
            foreach (var input in inputs)
            {
                // 总函数：畸形输入只产生违规列表，不许抛。
                var violations = AuthorSchema.ValidateArgs(sample.Spec, input);
                Assert.NotNull(violations);
                pairs++;
            }
        }

        Assert.Equal(8 * 8, pairs);

        // 正对照：非对象顶层真的被判为违规（不是「什么都没校验」）。
        Assert.Equal(
            ["\"arguments\" must be an object"],
            AuthorSchema.ValidateArgs(samples[0].Spec, "not-an-object"));

        // 正对照：合法 args 零违规。
        Assert.Empty(AuthorSchema.ValidateArgs(samples[0].Spec, ValidArgsFor(samples[0])));
    }

    /// <summary><c>:142</c>：生成器给出的合法 args 对每个 spec 都通过校验。</summary>
    [Fact]
    public void GeneratedArgsPassValidateArgsForEverySpecShape()
    {
        var samples = Samples();
        var seen = new List<string>();
        var checkedRequired = 0;

        foreach (var sample in samples)
        {
            var args = ValidArgsFor(sample);

            // 生成器真按必填键产键，否则「零违规」可能只是「什么都没送进去」。
            foreach (var key in sample.RequiredKeys)
            {
                Assert.True(args.ContainsKey(key), $"{sample.Name}: 生成器漏了必填键 {key}");
                Assert.NotNull(args[key]);
            }

            // 独立 oracle：生成器读作者方言、校验器读编译后的 JSON Schema。
            Assert.Empty(AuthorSchema.ValidateArgs(sample.Spec, args));

            // 配套（上游 :151 的组合性）：删掉一个必填键必被点名拒收。
            if (sample.RequiredKeys.Length > 0)
            {
                var victim = sample.RequiredKeys[0];
                var broken = new Dictionary<string, object?>(args, StringComparer.Ordinal);
                _ = broken.Remove(victim);
                Assert.Contains(
                    AuthorSchema.ValidateArgs(sample.Spec, broken),
                    violation => violation.Contains($"\"{victim}\"", StringComparison.Ordinal));
                checkedRequired++;
            }

            seen.Add(sample.Name);
        }

        Assert.Equal(SampleNames, seen);
        // 8 个样本里只有 1 个全可选 ⇒ 7 次「删必填键」都真的跑过。
        Assert.Equal(7, checkedRequired);
    }
}
