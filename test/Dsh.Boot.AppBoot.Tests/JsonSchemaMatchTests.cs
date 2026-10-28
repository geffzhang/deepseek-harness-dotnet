namespace Dsh.Boot.AppBoot.Tests;

/// <summary>
/// <see cref="JsonSchemaMatch"/> 的判据。期望值全部来自 JSON Schema 2020-12 规范本身
/// （每条的备注写着是哪一条规矩），不是从实现读出来的。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层为什么要单独判。</b> 它在投影器里承担 <c>acceptsMissing</c> 的判定
/// （上游 <c>validator.validate(core, fallback.value)</c>），在测试里又承担"投影出来的 schema
/// 认不认某个输入"。**它要是错了，投影器的判据会跟着一起错**——所以它必须先有自己的判据。
/// </para>
/// <para>
/// <b>⚠️ 它不是自己的裁决者。</b> 真正说了算的是原生 <c>SchemaNode</c>：上游 spec 的写法是
/// 先 <c>Schema.resolve(value, native)</c> 抛不抛，再 <c>accepts(result, value)</c>。
/// 两边不一致就是真 bug。这里判的只是"这座桥本身走得通"。
/// </para>
/// </remarks>
public class JsonSchemaMatchTests
{
    /// <summary>造一个单键 schema。</summary>
    /// <param name="key">关键字。</param>
    /// <param name="value">值。</param>
    /// <returns>schema。</returns>
    private static JsonMap Schema(string key, object? value)
    {
        var map = new JsonMap();
        map.Set(key, value);
        return map;
    }

    /// <summary><c>number</c> 收整数、<c>integer</c> 不收小数；<c>type</c> 可以是数组。</summary>
    /// <remarks>
    /// JSON Schema 的 <c>number</c> 与 <c>integer</c> 是两回事（后者是"数学上是整数"，
    /// 不是"类型是 int"）：<c>1.0</c> 是 integer，<c>1.5</c> 不是。
    /// </remarks>
    [Fact]
    public void SeparatesNumberFromIntegerInTheTypeKeyword()
    {
        Assert.True(JsonSchemaMatch.Matches(Schema("type", "number"), 1.5));
        Assert.True(JsonSchemaMatch.Matches(Schema("type", "number"), 2.0));
        Assert.True(JsonSchemaMatch.Matches(Schema("type", "integer"), 2.0));
        Assert.False(JsonSchemaMatch.Matches(Schema("type", "integer"), 2.5));

        Assert.True(JsonSchemaMatch.Matches(Schema("type", new List<object?> { "boolean", "null" }), null));
        Assert.True(JsonSchemaMatch.Matches(Schema("type", new List<object?> { "boolean", "null" }), true));
        Assert.False(JsonSchemaMatch.Matches(Schema("type", new List<object?> { "boolean", "null" }), "x"));
    }

    /// <summary>对象不是数组——哪怕它本身可枚举。</summary>
    /// <remarks>
    /// <b>这条是因为一个真 bug 才有的。</b> <see cref="JsonMap"/> 实现了
    /// <c>IEnumerable&lt;KeyValuePair&lt;string, object?&gt;&gt;</c>（为了按键序序列化），
    /// 于是"认数组"的那个 <c>switch</c> 末尾的 <c>case IEnumerable</c> 把它收了进去，
    /// `type: "array"` 便认下了一个 JSON 对象。上游的投影器用 <c>type</c> 区分
    /// `tuple` 与 `dict`／`object`，判错这一格会把对象当元组校验。
    /// <para>
    /// 顺带解释为什么下面那条 `items: false` 对空对象用例<b>挡不住</b>这个 bug：
    /// 它通过的原因在修复前后<b>不一样</b>——修之前是"元素个数为 0"，修之后是"不是数组"；
    /// 两种实现合成同一个结果，判据就只剩装饰。这也正是它必须单独写一条用例的原因。
    /// </para>
    /// </remarks>
    [Fact]
    public void TreatsAnEnumerableObjectAsAnObjectRatherThanAnArray()
    {
        Assert.False(JsonSchemaMatch.Matches(Schema("type", "array"), new JsonMap()));
        Assert.True(JsonSchemaMatch.Matches(Schema("type", "object"), new JsonMap()));

        // 同样一条边界的反面：数组也不是对象。
        Assert.False(JsonSchemaMatch.Matches(Schema("type", "object"), new List<object?>()));
        Assert.True(JsonSchemaMatch.Matches(Schema("type", "array"), new List<object?>()));

        // `not` ＋ `type` 组合出来的那一格：空对象既不是数组，`not { type: array }` 就要通过。
        Assert.True(JsonSchemaMatch.Matches(Schema("not", Schema("type", "array")), new JsonMap()));
    }

    /// <summary>关键字只约束类型对得上的实例，其余实例一律通过。</summary>
    /// <remarks>
    /// <b>这是 JSON Schema 与"手写检查"最容易写反的地方。</b>
    /// <c>{ minimum: 3 }</c> 对字符串 <c>"abc"</c> 是<b>通过</b>的（数值关键字不适用于字符串），
    /// <c>{ required: ['a'] }</c> 对数组也是通过的。<b>不</b>写成"类型不符就拒"——
    /// 那样任何字段都会变成"只收某一种类型"，而这正是上游用 <c>anyOf</c> 拼出来的宽松面。
    /// </remarks>
    [Fact]
    public void AppliesKeywordsOnlyToInstancesOfTheMatchingType()
    {
        Assert.True(JsonSchemaMatch.Matches(Schema("minimum", 3.0), "abc"));
        Assert.True(JsonSchemaMatch.Matches(Schema("minLength", 3.0), 42.0));
        Assert.True(JsonSchemaMatch.Matches(Schema("required", new List<object?> { "a" }), new List<object?> { 1.0 }));
        Assert.True(JsonSchemaMatch.Matches(Schema("items", false), new JsonMap()));
        Assert.True(JsonSchemaMatch.Matches(Schema("properties", new JsonMap()), new List<object?> { 1.0 }));
    }

    /// <summary><c>const</c> 与 <c>enum</c> 按 JSON 值相等，对象不看键序。</summary>
    [Fact]
    public void ComparesConstantsByJsonValueRatherThanByKeyOrder()
    {
        var expected = new JsonMap();
        expected.Set("value", 1.0);
        expected.Set("nullable", null);

        var reordered = new JsonMap();
        reordered.Set("nullable", null);
        reordered.Set("value", 1.0);

        Assert.True(JsonSchemaMatch.Matches(Schema("const", expected), reordered));
        Assert.False(JsonSchemaMatch.Matches(Schema("const", expected), new JsonMap()));
        Assert.True(JsonSchemaMatch.Matches(Schema("const", new List<object?> { 1.0 }), new List<object?> { 1.0 }));
        Assert.False(JsonSchemaMatch.Matches(Schema("const", new List<object?> { 1.0 }), new List<object?> { 1.0, 1.0 }));

        Assert.True(JsonSchemaMatch.Matches(Schema("enum", new List<object?> { "", "stdio" }), "stdio"));
        Assert.False(JsonSchemaMatch.Matches(Schema("enum", new List<object?> { "", "stdio" }), "http"));
    }

    /// <summary><c>additionalProperties: false</c> 只挡"没被 properties 或 patternProperties 覆盖"的键。</summary>
    /// <remarks>
    /// <b>两条边界都在同一条用例里：</b>被 <c>properties</c> 覆盖的键要通过，被
    /// <c>patternProperties</c> 覆盖的键也要通过（否则 <c>additionalProperties</c> 会把它们再判一次——
    /// 那是实现里最容易漏的一处）。上游 <c>constant()</c> 正是拿
    /// <c>patternProperties</c> ＋ <c>additionalProperties: { type: 'null' }</c> 表达"原型键允许、别的都得是 null"。
    /// </remarks>
    [Fact]
    public void TreatsPatternCoveredMembersAsDeclared()
    {
        var properties = new JsonMap();
        properties.Set("value", Schema("const", 1.0));
        var patterns = new JsonMap();
        patterns.Set("^(?:toString|valueOf)$", new JsonMap());

        var schema = new JsonMap();
        schema.Set("type", "object");
        schema.Set("properties", properties);
        schema.Set("patternProperties", patterns);
        schema.Set("additionalProperties", Schema("type", "null"));

        var accepted = new JsonMap();
        accepted.Set("value", 1.0);
        accepted.Set("toString", null);

        var rejected = new JsonMap();
        rejected.Set("value", 1.0);
        rejected.Set("extra", 1.0);

        Assert.True(JsonSchemaMatch.Matches(schema, accepted));
        Assert.False(JsonSchemaMatch.Matches(schema, rejected));
    }

    /// <summary><c>propertyNames</c> 约束键名本身。</summary>
    /// <remarks>投影器的 <c>dict</c> 分支靠它表达"键必须匹配这个 schema"。</remarks>
    [Fact]
    public void ConstrainsMemberNamesThroughPropertyNames()
    {
        var schema = new JsonMap();
        schema.Set("propertyNames", Schema("pattern", "^[a-z]+$"));

        var good = new JsonMap();
        good.Set("abc", 1.0);
        var bad = new JsonMap();
        bad.Set("ABC", 1.0);

        Assert.True(JsonSchemaMatch.Matches(schema, good));
        Assert.False(JsonSchemaMatch.Matches(schema, bad));
    }

    /// <summary><c>prefixItems</c> 按位约束，<c>items: false</c> 挡住多出来的元素，<c>minItems</c> 挡缺。</summary>
    /// <remarks>
    /// <b>2020-12 里 <c>items</c> 作用在 <c>prefixItems</c> <u>之后</u>的那些元素上</b>
    /// （draft-07 的 <c>items</c> 是数组形式，两者不要混）。上游 <c>tuple</c> 分支就是这么表达的。
    /// </remarks>
    [Fact]
    public void AppliesItemsOnlyAfterThePrefixItems()
    {
        var schema = new JsonMap();
        schema.Set("prefixItems", new List<object?> { Schema("const", 1.0) });
        schema.Set("items", false);
        schema.Set("minItems", 1.0);

        Assert.True(JsonSchemaMatch.Matches(schema, new List<object?> { 1.0 }));
        Assert.False(JsonSchemaMatch.Matches(schema, new List<object?>()));
        Assert.False(JsonSchemaMatch.Matches(schema, new List<object?> { 1.0, 1.0 }));
        Assert.False(JsonSchemaMatch.Matches(schema, new List<object?> { 2.0 }));

        // `items` 收一个 schema 时，前缀之后的元素都过它。
        var open = new JsonMap();
        open.Set("prefixItems", new List<object?> { Schema("type", "string") });
        open.Set("items", Schema("type", "number"));
        Assert.True(JsonSchemaMatch.Matches(open, new List<object?> { "a", 1.0, 2.0 }));
        Assert.False(JsonSchemaMatch.Matches(open, new List<object?> { "a", "b" }));
    }

    /// <summary><c>minLength</c> / <c>maxLength</c> 数的是**码点**，不是 UTF-16 码元。</summary>
    /// <remarks>
    /// <b>这条正是上游 <c>maxLength</c> 那句 limitation 的来源。</b> 原生 Schemastery 数的是
    /// <c>String.length</c>（UTF-16 码元），JSON Schema 数码点——一个 <c>😀</c> 在两边是 2 与 1。
    /// 所以上游只在"上界下界不会因此改变结论"的情形才写 <c>maxLength</c>，其余交给 limitation。
    /// </remarks>
    [Fact]
    public void CountsCodePointsRatherThanUtf16Units()
    {
        var astral = "\U0001F600";

        Assert.True(JsonSchemaMatch.Matches(Schema("maxLength", 1.0), astral));
        Assert.False(JsonSchemaMatch.Matches(Schema("minLength", 2.0), astral));

        // 对照：同一句话在 UTF-16 码元口径下是 2，两个结论会各错一次。
        Assert.Equal(2, astral.Length);
    }

    /// <summary><c>pattern</c> 是非锚定的。</summary>
    /// <remarks>
    /// JSON Schema 的 <c>pattern</c> 是"**存在**一处匹配"，不是"整串匹配"——
    /// 与 <c>^…$</c> 的差别在 <c>[a-z]</c> 对 <c>"a1"</c>：非锚定通过，锚定不通过。
    /// </remarks>
    [Fact]
    public void MatchesPatternAnywhereRatherThanTheWholeString()
    {
        Assert.True(JsonSchemaMatch.Matches(Schema("pattern", "[a-z]"), "a1"));
        Assert.False(JsonSchemaMatch.Matches(Schema("pattern", "^[a-z]+$"), "a1"));
    }

    /// <summary><c>multipleOf</c> 对小数步长按除法结果判整。</summary>
    /// <remarks>
    /// 上游的 <c>number</c> 分支会把 <c>step</c> 写成 <c>multipleOf</c>（<c>step === 1</c> 时改写成
    /// <c>integer</c>）。<c>0.3 / 0.1</c> 在浮点里是 <c>2.9999999999999996</c>，所以要留余量——
    /// 与 ajv 同口径。
    /// </remarks>
    [Fact]
    public void AcceptsFractionalMultiplesWithinFloatingPointNoise()
    {
        Assert.True(JsonSchemaMatch.Matches(Schema("multipleOf", 0.1), 0.3));
        Assert.True(JsonSchemaMatch.Matches(Schema("multipleOf", 2.0), 4.0));
        Assert.False(JsonSchemaMatch.Matches(Schema("multipleOf", 2.0), 5.0));
        Assert.False(JsonSchemaMatch.Matches(Schema("minimum", 0.0), -1.0));
        Assert.True(JsonSchemaMatch.Matches(Schema("maximum", 1.0), 1.0));
    }

    /// <summary><c>anyOf</c> 至少一个、<c>allOf</c> 全部、<c>not</c> 反过来。</summary>
    /// <remarks>
    /// 上游用 <c>anyOf</c> 而不是 <c>oneOf</c> 是刻意的（"重叠的接受面不能变成互斥"），
    /// 所以两个分支同时成立时也必须通过——那正是 <c>anyOf</c> 与 <c>oneOf</c> 的分界。
    /// </remarks>
    [Fact]
    public void EvaluatesApplicatorsWithTheirOwnCardinality()
    {
        var overlapping = Schema("anyOf", new List<object?>
        {
            Schema("type", "number"),
            Schema("minimum", 0.0),
        });
        Assert.True(JsonSchemaMatch.Matches(overlapping, 1.0), "两个分支同时成立时 anyOf 仍通过");
        Assert.False(JsonSchemaMatch.Matches(Schema("anyOf", new List<object?> { Schema("type", "string") }), 1.0));

        var both = Schema("allOf", new List<object?>
        {
            Schema("type", "number"),
            Schema("minimum", 0.0),
        });
        Assert.True(JsonSchemaMatch.Matches(both, 1.0));
        Assert.False(JsonSchemaMatch.Matches(both, -1.0));

        Assert.False(JsonSchemaMatch.Matches(Schema("not", Schema("type", "string")), "x"));
        Assert.True(JsonSchemaMatch.Matches(Schema("not", Schema("type", "string")), 1.0));
    }

    /// <summary><c>if</c>/<c>then</c>/<c>else</c>：条件成立走 <c>then</c>，否则走 <c>else</c>。</summary>
    /// <remarks>
    /// <b><c>if</c> 本身从不拒。</b> 它只决定走哪一支——写成"<c>if</c> 不成立就拒"会让
    /// <c>document.ts</c> 里那条"按插件名选 schema"的规则把所有别的插件都挡掉。
    /// </remarks>
    [Fact]
    public void SelectsABranchThroughIfWithoutRejectingOnTheCondition()
    {
        // 条件写成 `required: ['name']` ＋ `properties.name.const` —— 光有 `properties`
        // 是不够的：它不要求键存在，于是"没有 name 的对象"也会被算成条件成立。
        var condition = Member("name", Schema("const", "group"));
        condition.Set("required", new List<object?> { "name" });

        var schema = new JsonMap();
        schema.Set("if", condition);
        schema.Set("then", Schema("type", "array"));
        schema.Set("else", Schema("type", "object"));

        // 条件成立（数组没有成员，两个成员关键字都不适用）⇒ 走 then。
        Assert.True(JsonSchemaMatch.Matches(schema, new List<object?>()));

        // 条件不成立（缺 name）⇒ 走 else。
        Assert.True(JsonSchemaMatch.Matches(schema, new JsonMap()));

        // 条件成立 ⇒ then 要求数组，对象被拒。
        Assert.False(JsonSchemaMatch.Matches(schema, new JsonMap { ["name"] = "group" }));

        // **关键的一条**：`if` 自己不拒。name 是别的值时条件不成立 ⇒ 走 else，照样通过。
        Assert.True(JsonSchemaMatch.Matches(schema, new JsonMap { ["name"] = "other" }));
    }

    /// <summary><c>$ref</c> 在文档里解析；解析不到一律不通过。</summary>
    /// <remarks>
    /// <b>"解析不到就不通过"是安全方向</b>：投影器只写 <c>#/$defs/…</c> 这一种形式，
    /// 出现别的一律说明两份代码不一致，这时候判"通过"会把 bug 藏起来。
    /// </remarks>
    [Fact]
    public void ResolvesReferencesInsideTheSameDocument()
    {
        var definitions = new JsonMap();
        definitions.Set("text", Schema("type", "string"));

        var document = new JsonMap();
        document.Set("$defs", definitions);
        document.Set("allOf", new List<object?> { Schema("$ref", "#/$defs/text") });

        Assert.True(JsonSchemaMatch.Matches(document, "x"));
        Assert.False(JsonSchemaMatch.Matches(document, 1.0));
        Assert.False(JsonSchemaMatch.Matches(Schema("$ref", "#/$defs/missing"), "x"));
    }

    /// <summary>布尔 schema：<c>true</c> 全收、<c>false</c> 全拒。</summary>
    [Fact]
    public void TreatsBooleanSchemasAsAlwaysOrNever()
    {
        Assert.True(JsonSchemaMatch.Matches(true, null));
        Assert.False(JsonSchemaMatch.Matches(false, null));
        Assert.False(JsonSchemaMatch.Matches(Schema("items", false), new List<object?> { 1.0 }));
    }

    /// <summary>造一个只含一个成员的 <c>properties</c>。</summary>
    private static JsonMap Member(string name, object? schema)
    {
        var properties = new JsonMap();
        properties.Set(name, schema);
        var map = new JsonMap();
        map.Set("properties", properties);
        return map;
    }
}
