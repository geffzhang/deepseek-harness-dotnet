namespace Dsh.Tools.Tests;

using System.Collections;

/// <summary>
/// 按 schema 校验值（上游 `packages/core/tools/tests/json-schema.spec.ts` 的
/// `describe('validateJsonSchemaValue')`，**12 个 `it`**）。
/// </summary>
/// <remarks>
/// <para>
/// <b>每一条断的都是上游逐字给的字符串。</b> 这一层的唯一产物是违规文案与它的**顺序**，
/// 调用方（工具执行器、PTC 生成器）读的是"整句比对"，不是一个前缀或一个正则片段——
/// 文案差一个字符，那条分支就走不到。
/// </para>
/// <para>
/// <b>三条处置写在测试工程的 csproj 头注里</b>（不成立 / 反了方向 / 少了），因为
/// "判据数为什么不是 12" 的全部原因都在那儿。
/// </para>
/// </remarks>
public sealed class JsonSchemaValueValidationTests
{
    // ── 1 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void ValidatesScalarArrayObjectAndNullRoots()
    {
        Assert.Empty(Validate(Asserted(("type", "string")), "x"));
        Assert.Empty(Validate(Asserted(("type", "number")), 1.5));
        Assert.Empty(Validate(Asserted(("type", "integer")), 2));
        Assert.Empty(Validate(Asserted(("type", "boolean")), true));
        Assert.Empty(Validate(Asserted(("type", "null")), null));
        Assert.Empty(Validate(
            Asserted(("type", "array"), ("items", Schema(("type", "string")))),
            new object?[] { "x" }));
        Assert.Empty(Validate(Asserted(("type", "object")), Schema(("x", 1))));
    }

    // ── 2 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void RejectsWrongScalarTypesAndLossyNumbers()
    {
        var stringType = Asserted(("type", "string"));
        var numberType = Asserted(("type", "number"));
        var integerType = Asserted(("type", "integer"));
        var booleanType = Asserted(("type", "boolean"));
        var nullType = Asserted(("type", "null"));

        Assert.Equal(["\"value\" must be a string"], Validate(stringType, 1));
        Assert.Equal(["\"value\" must be a number"], Validate(numberType, "1"));

        // NaN 与负零都是"是数、但不能无损表示"：JSON 里没有这两种值，写出去会变成 null 或 0。
        Assert.Equal(["\"value\" must be a finite JSON number"], Validate(numberType, double.NaN));
        Assert.Equal(["\"value\" must be a finite JSON number"], Validate(numberType, -0.0));
        Assert.Equal(["\"value\" must be an integer"], Validate(integerType, 1.5));
        Assert.Equal(["\"value\" must be a boolean"], Validate(booleanType, "true"));
        Assert.Equal(["\"value\" must be null"], Validate(nullType, 0));
    }

    // ── 3 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void EnforcesScalarEnumAndConstTogether()
    {
        var schema = Asserted(("type", "string"), ("enum", new object?[] { "a", "b" }), ("const", "a"));

        Assert.Empty(Validate(schema, "a"));
        Assert.Equal(["\"value\" must be one of [\"a\",\"b\"]"], Validate(schema, "c"));

        // `const` 在 `enum` 之后判：`b` 通过了枚举，卡在常量上。顺序反了这条消息会变成枚举那条。
        Assert.Equal(["\"value\" must be \"a\""], Validate(schema, "b"));
    }

    // ── 4 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void ValidatesObjectRequirednessNestedValuesAndRawOpenDefaults()
    {
        var open = Asserted(
            ("type", "object"),
            ("properties", Schema(
                ("file", Schema(("type", "string"))),
                ("nested", Schema(
                    ("type", "object"),
                    ("properties", Schema(("line", Schema(("type", "integer"))))),
                    ("required", new object?[] { "line" }),
                    ("additionalProperties", false))))),
            ("required", new object?[] { "file" }));

        // 没有声明 additionalProperties 的对象是**开放**的：多出来的键不管。
        Assert.Empty(Validate(open, Schema(("file", "a"), ("extra", new object?[] { 1 }), ("nested", Schema(("line", 2))))));

        Assert.Equal(
            ["missing required property \"value.file\""],
            Validate(open, Schema(("nested", Schema(("line", 1))))));

        // 顺序是契约：先"缺必填"，再按 properties 的声明序跑孩子。
        Assert.Equal(
            ["\"value.file\" must be a string", "missing required property \"value.nested.line\""],
            Validate(open, Schema(("file", 1), ("nested", Schema()))));

        // 多出来的键在那棵**关着**的子对象上报，且是最后一条（孩子跑完才追加）。
        Assert.Equal(
            ["\"value.nested.extra\" is not a declared property (additionalProperties: false)"],
            Validate(open, Schema(("file", "a"), ("nested", Schema(("line", 1), ("extra", true))))));

        Assert.Equal(["\"value\" must be an object"], Validate(open, "x"));
    }

    // ── 5 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void TreatsAPresentNullAsMissingWhenRequiredThenAcceptsItOnAnOpenObject()
    {
        var required = Asserted(
            ("type", "object"),
            ("properties", Schema(("x", Schema()))),
            ("required", new object?[] { "x" }));

        // 上游这一句判的是 `{ x: undefined }`：在场但"没有值"等于缺。本仓的 null 同时覆盖
        // undefined（`C004`），所以这里 `{ x: null }` 也读成缺——**比上游宽一格**，方向没变。
        Assert.Equal(["missing required property \"value.x\""], Validate(required, Schema(("x", null))));

        // 而一个开放对象里的 null 本身就是合法 JSON：上游那一条（"必须是 lossless object"）
        // 在本仓**反了方向**，因为 `undefined` 在这里写不出来。
        Assert.Empty(Validate(Asserted(("type", "object")), Schema(("x", null))));

        // 同一道闸门仍然在：**值是个记录、但里面的东西装不进 JSON** 时，报的是对象那一句，
        // 不是"必须是个对象"。上游这句由 `{ x: undefined }` 触发，本仓由"不认识的实例"触发。
        Assert.Equal(
            ["\"value\" must be a lossless JSON object"],
            Validate(Asserted(("type", "object")), Schema(("x", new object()))));

        // 不是记录的东西一律"不是对象"——不是"不是 lossless 对象"，两句话落在不同分支上。
        Assert.Equal(["\"value\" must be an object"], Validate(Asserted(("type", "object")), DateTimeOffset.UnixEpoch));
    }

    // ── 6 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void ReturnsAViolationInsteadOfThrowingForAContainerWithAHostileGetter()
    {
        var value = new ThrowingReadDictionary(Schema(("answer", null)), "answer");
        var schema = Asserted(
            ("type", "object"),
            ("properties", Schema(("answer", Schema(("type", "integer"))))),
            ("required", new object?[] { "answer" }));

        // 读属性的那一刻炸了：异常要在**这一层**（类型可信的那一帧）变成一条违规。
        // 注意路径是 `value` 而不是 `value.answer`——接住异常的是父亲。
        Assert.Equal(["\"value\" must be a lossless JSON value"], Validate(schema, value));
    }

    // ── 7 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void ValidatesDenseArraysPerIndexAndRejectsLossyArrays()
    {
        var schema = Asserted(("type", "array"), ("items", Schema(("type", "integer"))));

        Assert.Empty(Validate(schema, new object?[] { 1, 2 }));

        // 换成**另一种具体实现**的列表（上游是同一条用例跑在 vm 里造出来的 Array 上）：
        // 判的仍然是"能按下标读完"，不是"具体是哪个类"。
        Assert.Empty(Validate(schema, new List<object?> { 1, 2 }));

        Assert.Equal(["\"value[1]\" must be an integer"], Validate(schema, new object?[] { 1, 1.5 }));
        Assert.Equal(["\"value\" must be an array"], Validate(schema, "x"));

        // 没有 items 时，收尾那一句判"能不能无损表示成稠密数组"：NaN 让整条数组不合格。
        // 上游用"稀疏数组"触发同一句（`flatMap` 跳过空洞 ⇒ 没有孩子 ⇒ 直接落到收尾）；
        // 本仓数组天然稠密，"读了却装不进 JSON"只剩元素这一条路。
        Assert.Equal(
            ["\"value\" must be a dense lossless JSON array"],
            Validate(Asserted(("type", "array")), new object?[] { 1, double.NaN }));
    }

    // ── 8 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void ValidatesExactOneOfSemanticsIncludingOverlap()
    {
        var disjoint = Asserted(("oneOf", new object?[]
        {
            Schema(("type", "string")),
            Schema(("type", "number")),
        }));

        Assert.Empty(Validate(disjoint, "x"));
        Assert.Equal(
            ["\"value\" must match exactly one oneOf branch (matched 0)"],
            Validate(disjoint, null));

        // 重叠：`int` 既是 number 也是 integer ⇒ 命中两支，同样是违规（"恰一"不是"至少一"）。
        var overlap = Asserted(("oneOf", new object?[]
        {
            Schema(("type", "number")),
            Schema(("type", "integer")),
        }));

        Assert.Equal(
            ["\"value\" must match exactly one oneOf branch (matched 2)"],
            Validate(overlap, 1));
        Assert.Empty(Validate(overlap, 1.5));
    }

    // ── 9 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void ValidatesDeeplyNestedExactOneUnionsWithoutUsingTheCallStack()
    {
        const int Depth = 5_000;
        object? deep = Schema(("type", "string"));
        for (var index = 0; index < Depth; index++)
        {
            deep = Schema(("oneOf", new object?[] { deep, Schema(("type", "null")) }));
        }

        var node = JsonSchemaGuard.AssertSupportedJsonSchema(deep);

        // .NET 的栈溢出不可捕获：写成递归的实现会让**测试宿主整个消失**（报"没有汇总行"），
        // 所以这一条不是"性能更好"，是"能不能跑完"。
        Assert.Empty(Validate(node, "leaf"));
        Assert.Equal(
            ["\"value\" must match exactly one oneOf branch (matched 0)"],
            Validate(node, 42));
    }

    // ── 10 ───────────────────────────────────────────────────────────────────

    [Fact]
    public void AnUnconstrainedSchemaAcceptsOnlyLosslessJsonValues()
    {
        var anyJson = Asserted();

        Assert.Empty(Validate(anyJson, null));
        Assert.Empty(Validate(anyJson, true));
        Assert.Empty(Validate(anyJson, 1));
        Assert.Empty(Validate(anyJson, "x"));
        Assert.Empty(Validate(anyJson, new object?[] { 1 }));
        Assert.Empty(Validate(anyJson, Schema(("x", null))));

        // 五类"看起来像 JSON、其实走不了一趟"的值。第五个（`Dictionary<string, string>`）
        // 是 `Map` 的对应物：它不是 `IReadOnlyDictionary<string, object?>`，所以不在字母表里。
        Assert.Equal(["\"value\" must be a lossless JSON value"], Validate(anyJson, new object()));
        Assert.Equal(["\"value\" must be a lossless JSON value"], Validate(anyJson, (Func<int>)(() => 1)));
        Assert.Equal(["\"value\" must be a lossless JSON value"], Validate(anyJson, double.PositiveInfinity));
        Assert.Equal(["\"value\" must be a lossless JSON value"], Validate(anyJson, -0.0));
        Assert.Equal(
            ["\"value\" must be a lossless JSON value"],
            Validate(anyJson, new Dictionary<string, string>(StringComparer.Ordinal) { ["a"] = "b" }));

        // 环：同一个对象回到自己的祖先。
        var cyclic = Schema();
        cyclic["self"] = cyclic;
        Assert.Equal(["\"value\" must be a lossless JSON value"], Validate(anyJson, cyclic));

        // 会抛的容器：读它等于抛异常，结果仍然是"这个值不能无损表示"，不是"校验器崩了"。
        Assert.Equal(["\"value\" must be a lossless JSON value"], Validate(anyJson, new ThrowingEnumerationDictionary(Schema())));
    }

    // ── 11 ───────────────────────────────────────────────────────────────────

    [Fact]
    public void UsesOwnPropertiesForRequirednessRecursionAndClosedObjectChecks()
    {
        Assert.Equal(
            ["missing required property \"value.toString\""],
            Validate(
                Asserted(
                    ("type", "object"),
                    ("properties", Schema(("toString", Schema(("type", "string"))))),
                    ("required", new object?[] { "toString" })),
                Schema()));

        Assert.Equal(
            ["\"value.toString\" is not a declared property (additionalProperties: false)"],
            Validate(Asserted(("type", "object"), ("additionalProperties", false)), Schema(("toString", 1))));

        // `constructor` 在 JS 里也是原型上的名字，但它**不是**自有属性 ⇒ 不算"有"。
        Assert.Empty(Validate(
            Asserted(("type", "object"), ("properties", Schema(("constructor", Schema(("type", "string")))))),
            Schema()));

        // 一份"只在原型上"挂了一棵 oneOf 的节点：在场判定读的是自有键，所以它按 type 走。
        var inheritedUnion = JsonSchemaNode.FromRaw(new InheritingKeyDictionary(
            Schema(("type", "object")),
            "oneOf",
            new object?[] { Schema(("type", "string")), Schema(("type", "null")) }));

        Assert.Empty(Validate(inheritedUnion, Schema()));
        Assert.Equal(["\"value\" must be an object"], Validate(inheritedUnion, "x"));

        // 关键字在场、值是 null ⇒ 读成"这一层没声明什么"，与"缺席"同一个处置（`C004`）。
        Assert.Empty(Validate(JsonSchemaNode.FromRaw(Schema(("type", "object"), ("properties", null))), Schema()));
        Assert.Empty(Validate(JsonSchemaNode.FromRaw(Schema(("type", "object"), ("required", null))), Schema()));
    }

    // ── 12 ───────────────────────────────────────────────────────────────────

    [Fact]
    public void KeepsUnreachableVariantAsAForgedSchemaBackstop()
    {
        var forged = JsonSchemaNode.FromRaw(Schema(("type", "tuple")));

        var error = Assert.Throws<JsonSchemaUnreachableVariantError>(
            () => JsonSchemaValueValidation.Validate(forged, 1));

        // 整句钉住：上下文名与值的 JSON 文本都来自调用点，抄错任一个都会让"伪造节点被咽掉"
        // 看起来像一次正常的拒绝。
        Assert.Equal("unreachable variant in JsonSchemaType: \"tuple\"", error.Message);
        Assert.Equal(JsonSchemaErrorCodes.UnreachableVariant, error.Code);
    }

    // ── 13（自有）────────────────────────────────────────────────────────────

    [Fact]
    public void LabelsTheImplicitRootAsArguments()
    {
        // 空串是"匿名根"的哨兵：PTC 用它表达"这次的根是一组参数"。原样印出来会得到
        // 空的一截引号 `""` 或 `".file"`，两条都读不懂。
        Assert.Equal(["\"arguments\" must be an object"], Validate(Asserted(("type", "object")), "x", path: string.Empty));

        // 消息里换成 `arguments`，**路径里不换**：下标与前缀照原样拼。
        Assert.Equal(
            ["\"[1]\" must be an integer"],
            Validate(Asserted(("type", "array"), ("items", Schema(("type", "integer")))), new object?[] { 1, 1.5 }, path: string.Empty));
    }

    // ── 14（自有）────────────────────────────────────────────────────────────

    [Fact]
    public void OmitsTheLeadingDotForPropertiesAtAnImplicitRoot()
    {
        var schema = Asserted(
            ("type", "object"),
            ("properties", Schema(
                ("file", Schema(("type", "string"))),
                ("nested", Schema(
                    ("type", "object"),
                    ("properties", Schema(("line", Schema(("type", "integer"))))),
                    ("required", new object?[] { "line" }))))),
            ("required", new object?[] { "file" }));

        Assert.Equal(["missing required property \"file\""], Validate(schema, Schema(), path: string.Empty));
        Assert.Equal(["\"file\" must be a string"], Validate(schema, Schema(("file", 1)), path: string.Empty));

        // 匿名根只影响**第一段**：再往下的属性照常加点。
        Assert.Equal(
            ["missing required property \"nested.line\""],
            Validate(schema, Schema(("file", "a"), ("nested", Schema())), path: string.Empty));
    }

    // ── 15（自有）────────────────────────────────────────────────────────────

    [Fact]
    public void ComparesScalarLiteralsAcrossNumericBoxes()
    {
        // 上游只有一个 number 类型，`1` 与 `1.0` 天生相等。本仓的 1 可能是 int / long / double，
        // 直接 `Equals` 会把同一个数判成两个 ⇒ 合法的参数被拒。
        var integral = Asserted(("type", "integer"), ("enum", new object?[] { 1 }), ("const", 1L));
        Assert.Empty(Validate(integral, 1.0));
        Assert.Empty(Validate(integral, 1));
        Assert.Equal(["\"value\" must be one of [1]"], Validate(integral, 2));

        var fractional = Asserted(("type", "number"), ("const", 1.5));
        Assert.Empty(Validate(fractional, 1.5f));
    }

    // ── 16（自有）────────────────────────────────────────────────────────────

    [Fact]
    public void RendersEnumAndConstWithJsonStringifyText()
    {
        // 文案里的值走 `JSON.stringify`，不是 `ToString`：字符串带引号、布尔是小写、
        // 数字走 ECMA-262 的 Number::toString（1e21 要印成 `1e+21`）。
        Assert.Equal(
            ["\"value\" must be one of [\"a\"]"],
            Validate(Asserted(("type", "string"), ("enum", new object?[] { "a" })), "b"));

        // 文案里的值是**声明的那个**（`const: true`），不是传进来的那个（`false`）。
        Assert.Equal(
            ["\"value\" must be true"],
            Validate(Asserted(("type", "boolean"), ("const", true)), false));

        Assert.Equal(
            ["\"value\" must be one of [1.5]"],
            Validate(Asserted(("type", "number"), ("enum", new object?[] { 1.5 })), 2));

        Assert.Equal(
            ["\"value\" must be 1e+21"],
            Validate(Asserted(("type", "number"), ("const", 1e21)), 1));
    }

    // ── 17（自有）────────────────────────────────────────────────────────────

    [Fact]
    public void AcceptsEveryListImplementationAsAnArray()
    {
        // 上游判 `Array.isArray`；本仓判"能不能按下标读完"，所以值类型数组也算。
        // 这一条同时是"没有把 `IsPlainJsonArray` 写成 `is object?[]`"的判据。
        var schema = Asserted(("type", "array"), ("items", Schema(("type", "integer"))));

        Assert.Empty(Validate(schema, new[] { 1, 2 }));
        Assert.Empty(Validate(schema, new List<int> { 1, 2 }));

        // 反方向：只实现 `IEnumerable` 的东西不是数组——它没有下标。
        Assert.Equal(["\"value\" must be an array"], Validate(schema, Enumerable.Range(1, 2).Select(static entry => (object?)entry)));
    }

    // ── 18（自有）────────────────────────────────────────────────────────────

    [Fact]
    public void ReportsRequiredViolationsThenChildrenThenUndeclaredProperties()
    {
        var schema = Asserted(
            ("type", "object"),
            ("properties", Schema(
                ("a", Schema(("type", "string"))),
                ("b", Schema(("type", "integer"))))),
            ("required", new object?[] { "a", "b" }),
            ("additionalProperties", false));

        // 三段顺序是契约，而上游没有一条用例同时触发这三段（它的对象用例每次都只落一段）。
        // 顺序一坏，"调用方读 [0]" 就会读到别人那条：缺项要最先，孩子按声明序，多余的键最后
        // ——最后这一段是**孩子全跑完**才追加的，所以它不可能挤到中间。
        Assert.Equal(
            [
                "missing required property \"value.a\"",
                "\"value.b\" must be an integer",
                "\"value.extra\" is not a declared property (additionalProperties: false)",
            ],
            Validate(schema, Schema(("b", "x"), ("extra", 1))));
    }

    // ── 夹具 ─────────────────────────────────────────────────────────────────

    private static IReadOnlyList<string> Validate(JsonSchemaNode schema, object? value, string path = "value") =>
        JsonSchemaValueValidation.Validate(schema, value, path);

    private static JsonSchemaNode Asserted(params (string Key, object? Value)[] entries) =>
        JsonSchemaGuard.AssertSupportedJsonSchema(Schema(entries));

    private static Dictionary<string, object?> Schema(params (string Key, object? Value)[] entries)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            map[key] = value;
        }

        return map;
    }

    /// <summary>一个"读某个键就抛"的字典：对应上游那个 `get()` 会抛的对象字面量。</summary>
    /// <remarks>
    /// 抛在**下标器**上，因为上游那条判的正是"读属性时炸"（`frame.value[key]`）。这和
    /// `JsonSchemaSubsetTests` 里那个抛在枚举上的夹具是两个位置：那一条判的是 `ownKeys` 陷阱。
    /// </remarks>
    private sealed class ThrowingReadDictionary : IReadOnlyDictionary<string, object?>
    {
        private readonly IReadOnlyDictionary<string, object?> _inner;
        private readonly string _hostileKey;

        internal ThrowingReadDictionary(IReadOnlyDictionary<string, object?> inner, string hostileKey)
        {
            _inner = inner;
            _hostileKey = hostileKey;
        }

        public object? this[string key] => string.Equals(key, _hostileKey, StringComparison.Ordinal)
            ? throw new InvalidOperationException("value trap")
            : _inner[key];

        public IEnumerable<string> Keys => _inner.Keys;

        public IEnumerable<object?> Values => _inner.Values;

        public int Count => _inner.Count;

        public bool ContainsKey(string key) => _inner.ContainsKey(key);

        public bool TryGetValue(string key, out object? value) => _inner.TryGetValue(key, out value);

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => _inner.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>一个"枚举就抛"的字典：对应上游那个 `ownKeys` 会抛的 `Proxy`。</summary>
    private sealed class ThrowingEnumerationDictionary : IReadOnlyDictionary<string, object?>
    {
        private readonly IReadOnlyDictionary<string, object?> _inner;

        internal ThrowingEnumerationDictionary(IReadOnlyDictionary<string, object?> inner) => _inner = inner;

        public object? this[string key] => _inner[key];

        public IEnumerable<string> Keys => _inner.Keys;

        public IEnumerable<object?> Values => _inner.Values;

        public int Count => _inner.Count;

        public bool ContainsKey(string key) => _inner.ContainsKey(key);

        public bool TryGetValue(string key, out object? value) => _inner.TryGetValue(key, out value);

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() =>
            throw new InvalidOperationException("value trap");

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>一个"把某个键挂在原型上"的字典：`ContainsKey` 说不在，下标器读得出。</summary>
    /// <remarks>
    /// 对应上游的 `Object.create({ oneOf: [...] })` ＋ 自有 `type`。本仓没有原型，但
    /// <see cref="JsonSchemaNode.TryRead"/> 的在场判定就是 `ContainsKey`，于是"在场判定"与
    /// "读得出"可以被拆开——这正是那条判据要守的那一格。
    /// </remarks>
    private sealed class InheritingKeyDictionary : IReadOnlyDictionary<string, object?>
    {
        private readonly IReadOnlyDictionary<string, object?> _own;
        private readonly string _inheritedKey;
        private readonly object? _inheritedValue;

        internal InheritingKeyDictionary(IReadOnlyDictionary<string, object?> own, string inheritedKey, object? inheritedValue)
        {
            _own = own;
            _inheritedKey = inheritedKey;
            _inheritedValue = inheritedValue;
        }

        public object? this[string key] => _own.ContainsKey(key)
            ? _own[key]
            : string.Equals(key, _inheritedKey, StringComparison.Ordinal) ? _inheritedValue : null;

        public IEnumerable<string> Keys => _own.Keys;

        public IEnumerable<object?> Values => _own.Values;

        public int Count => _own.Count;

        public bool ContainsKey(string key) => _own.ContainsKey(key);

        public bool TryGetValue(string key, out object? value)
        {
            if (_own.TryGetValue(key, out value))
            {
                return true;
            }

            value = null;
            return false;
        }

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => _own.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
