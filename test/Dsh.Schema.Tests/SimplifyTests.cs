namespace Dsh.Schema.Tests;

using Dsh.Cosmokit;

/// <summary><c>SchemaNode.Simplify</c> 的单元判据（上游 <c>vendor/schemastery/src/index.ts:422-457</c>）。</summary>
/// <remarks>
/// <para>
/// <b>裁决者逐句照上游</b>：先解 <c>VolatileRef</c>、两处判「等于 <c>meta.default</c> 就返回
/// <c>null</c>」（<c>dict</c> 用 strict）、然后按 <c>object</c>／<c>dict</c>／<c>array</c>／
/// <c>tuple</c>／<c>intersect</c>／<c>union</c> 六类递归，其余类型原样返回。
/// 期望值全部手算自上游算法，<b>没有一条从本仓实现里读出来</b>。
/// </para>
/// <para>
/// ⚠️ <b>单元判据 ≠ 入口判据</b>：这一组只证明函数算得对；
/// 「插件改配置时写回树上的是简化后的值」由
/// <c>Dsh.Loader.Tests/ConfigWriteBackSimplifyTests.cs</c> 从真入口钉。
/// </para>
/// </remarks>
public sealed class SimplifyTests
{
    private static Dictionary<string, object?> D(params (string Key, object? Value)[] pairs)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            map[key] = value;
        }

        return map;
    }

    private static Dictionary<string, SchemaNode> Fields(params (string Key, SchemaNode Schema)[] pairs)
    {
        var map = new Dictionary<string, SchemaNode>(StringComparer.Ordinal);
        foreach (var (key, schema) in pairs)
        {
            map[key] = schema;
        }

        return map;
    }

    /// <summary>上游 <c>:422-436</c>：object 剥掉等于默认值的键，全剥完返回 null。</summary>
    /// <remarks>
    /// <b>三档属性组合逐位对比</b>：只判一档时「一律删光」或「一律不删」都可能全绿。
    /// <c>extra</c> 没有声明 schema，按上游 <c>item = value[key]</c> 原样保留 ——
    /// 这一格钉住「不是靠对象比较猜默认值」。
    /// </remarks>
    [Fact]
    public void StripsObjectFieldsEqualToTheirSchemaDefaults()
    {
        var schema = SchemaNode.Object(Fields(
            ("count", SchemaNode.Number().Default(10.0)),
            ("name", SchemaNode.String().Default("n"))));

        var withExtra = Assert.IsType<Dictionary<string, object?>>(
            schema.Simplify(D(("count", 10.0), ("name", "n"), ("extra", "x"))));
        Assert.Equal(new[] { "extra" }, withExtra.Keys);
        Assert.Equal("x", withExtra["extra"]);

        // 两个键都等于默认值 ⇒ 结果是 {}，而 object 的天然 default 也是 {} ⇒ 整体返回 null。
        Assert.Null(schema.Simplify(D(("count", 10.0), ("name", "n"))));

        var changed = Assert.IsType<Dictionary<string, object?>>(
            schema.Simplify(D(("count", 11.0), ("name", "n"))));
        Assert.Equal(new[] { "count" }, changed.Keys);
        Assert.Equal(11.0, changed["count"]);
    }

    /// <summary>上游 <c>:429-430</c> 的 <c>this.type === 'dict' || !isNullable(item)</c> 分界。</summary>
    /// <remarks><b>两档方向相反</b>：同一个输入，dict 留键写 null、object 丢键后整体变 null。</remarks>
    [Fact]
    public void DictKeepsItsKeysWhileObjectDropsThem()
    {
        var dict = SchemaNode.Dict(SchemaNode.String().Default("d"));
        var obj = SchemaNode.Object(Fields(("a", SchemaNode.String().Default("d"))));

        var kept = Assert.IsType<Dictionary<string, object?>>(dict.Simplify(D(("a", "d"))));
        Assert.Equal(new[] { "a" }, kept.Keys);
        Assert.Null(kept["a"]);

        Assert.Null(obj.Simplify(D(("a", "d"))));
    }

    /// <summary>四种容器形状各走一遍上游的递归分支。</summary>
    /// <remarks>
    /// <c>union</c> 两档（命中且等于 default / 命中但不等）钉住「挑第一个能 resolve 的成员」；
    /// <c>intersect</c> 钉住两个成员都跑过并按 <c>Object.assign</c> 顺序合并。
    /// </remarks>
    [Fact]
    public void ArraysTuplesIntersectionsAndUnionsSimplifyTheirMembers()
    {
        var array = SchemaNode.Array(SchemaNode.Number().Default(0.0));
        var arr = Assert.IsType<List<object?>>(array.Simplify(new List<object?> { 1.0, 0.0 }));
        Assert.Equal(new object?[] { 1.0, null }, arr);

        var tuple = SchemaNode.Tuple(
            SchemaNode.String().Default("a"),
            SchemaNode.String().Default("b"));
        var tup = Assert.IsType<List<object?>>(tuple.Simplify(new List<object?> { "a", "x" }));
        Assert.Equal(new object?[] { null, "x" }, tup);

        var union = SchemaNode.Union(
            SchemaNode.String().Default("s"),
            SchemaNode.Number().Default(0.0));
        Assert.Null(union.Simplify(0.0));
        Assert.Equal(3.0, union.Simplify(3.0));

        var intersect = SchemaNode.Intersect(
            SchemaNode.Object(Fields(("a", SchemaNode.Number().Default(1.0)))),
            SchemaNode.Object(Fields(("b", SchemaNode.Number().Default(2.0)))));
        var merged = Assert.IsType<Dictionary<string, object?>>(
            intersect.Simplify(D(("a", 1.0), ("b", 2.0))));
        Assert.Equal(new[] { "b", "a" }, merged.Keys);
        Assert.Equal(2.0, merged["b"]);
        Assert.Equal(1.0, merged["a"]);
    }

    /// <summary>上游 <c>:423</c> 的 <c>isVolatile(value) → value.get()</c>。</summary>
    /// <remarks>正对照：解包后不等于 default 的值必须原样回来，否则「一律返回 null」也全绿。</remarks>
    [Fact]
    public void AVolatileRefIsUnwrappedBeforeTheDefaultComparison()
    {
        var schema = SchemaNode.Number().Default(10.0);

        Assert.Null(schema.Simplify(VolatileRef.Create(10.0)));
        Assert.Equal(11.0, schema.Simplify(VolatileRef.Create(11.0)));
        Assert.Null(schema.Simplify(10.0));
    }
}
