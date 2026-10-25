namespace Dsh.Schema.Tests;

using Dsh.Cosmokit;

/// <summary>容器、联合、交集、变换与延迟构造。</summary>
/// <remarks>
/// 这一组验的是"校验完拿到的东西是什么、原始数据被改成了什么"。
/// 后者容易被忽略但同样是可观察行为：<b>上游会在校验过程中就地规范化传入的对象</b>
/// （变换结果写回字段、字典键改名），所以插件拿到的 <c>config</c> 与用户写的并不总是同一份形状。
/// </remarks>
public sealed class ContainerTests
{
    [Fact]
    public void Object_WhenUnknownKeysArePresent_ShouldPreserveThem()
    {
        var schema = Schema.Object(("a", SchemaNode.Number()));

        var value = Assert.IsAssignableFrom<IDictionary<string, object?>>(
            schema.Validate(Schema.Config(("a", 1), ("extra", true))).Value);

        Assert.Equal(1, value["a"]);
        Assert.Equal(true, value["extra"]);
    }

    [Fact]
    public void Transform_WhenResolvingInnerStrictly_ShouldDropUnknownKeys()
    {
        // transform 的内层一律按严格模式校验——所以"包一层 transform"会顺手丢掉未声明的字段，
        // 而直接用 object 不会。这不是巧合，上游 transform resolver 传的就是 strict=true。
        var schema = SchemaNode.Transform(
            Schema.Object(("a", SchemaNode.Number())),
            (value, _) => value,
            preserve: true);

        var value = Assert.IsAssignableFrom<IDictionary<string, object?>>(
            schema.Validate(Schema.Config(("a", 1), ("extra", true))).Value);

        Assert.Equal(1, value["a"]);
        Assert.False(value.ContainsKey("extra"));
    }

    [Fact]
    public void Transform_WhenPreserveIsFalse_ShouldWriteTheAdaptedValueBack()
    {
        var input = Schema.Config(("port", "8080"));
        var schema = Schema.Object(("port", SchemaNode.Transform(SchemaNode.String(), (value, _) => int.Parse((string)value!))));

        var result = schema.Validate(input);

        var value = Assert.IsAssignableFrom<IDictionary<string, object?>>(result.Value);
        Assert.Equal(8080, value["port"]);

        // 关键的一半：原始对象被就地改写了。
        Assert.Equal(8080, input["port"]);
    }

    [Fact]
    public void Transform_WhenPreserveIsTrue_ShouldLeaveTheInputAlone()
    {
        var input = Schema.Config(("port", "8080"));
        var schema = Schema.Object(("port", SchemaNode.Transform(SchemaNode.String(), (value, _) => int.Parse((string)value!), preserve: true)));

        var value = Assert.IsAssignableFrom<IDictionary<string, object?>>(schema.Validate(input).Value);

        Assert.Equal(8080, value["port"]);
        Assert.Equal("8080", input["port"]);
    }

    [Fact]
    public void Dict_WhenKeySchemaRewrites_ShouldRenameKeysInPlaceAndInResult()
    {
        var input = Schema.Config(("a", 1));
        var schema = SchemaNode.Dict(
            SchemaNode.Number(),
            SchemaNode.Transform(SchemaNode.String(), (value, _) => ((string)value!).ToUpperInvariant()));

        var value = Assert.IsAssignableFrom<IDictionary<string, object?>>(schema.Validate(input).Value);

        Assert.Equal(1, value["A"]);
        Assert.True(input.ContainsKey("A"));
        Assert.False(input.ContainsKey("a"));
    }

    [Fact]
    public void Dict_WhenKeySchemaIsDefault_ShouldKeepKeysAsIs()
    {
        var schema = SchemaNode.Dict(SchemaNode.Number());

        var value = Assert.IsAssignableFrom<IDictionary<string, object?>>(
            schema.Validate(Schema.Config(("a", 1), ("b", 2))).Value);

        Assert.Equal(2, value.Count);
    }

    [Fact]
    public void Array_WhenShorterThanMinAndInnerHasNoDefault_ShouldFail()
    {
        var result = SchemaNode.Array(SchemaNode.Number()).Min(2).Validate(new List<object?>());

        Assert.Equal("expected array length >= 2 but got 0", Assert.Single(result.Issues!).Message);
    }

    [Fact]
    public void Array_WhenInnerHasADefault_ShouldSkipTheMinCheck()
    {
        // 这条规则很奇怪但有用：内层有默认值时下限不检查，于是空数组总能补成默认值。
        var result = SchemaNode.Array(SchemaNode.Number().Default(0)).Min(2).Validate(new List<object?>());

        Assert.Null(result.Issues);
    }

    [Fact]
    public void Tuple_WhenLongerThanTheSchema_ShouldKeepTheTail()
    {
        var schema = SchemaNode.Tuple(SchemaNode.String(), SchemaNode.Number());

        var value = Assert.IsAssignableFrom<IList<object?>>(
            schema.Validate(new List<object?> { "a", 1, true }).Value);

        Assert.Equal(3, value.Count);
        Assert.Equal(true, value[2]);
    }

    [Fact]
    public void Union_WhenSeveralMembersMatch_ShouldTakeTheFirst()
    {
        var schema = SchemaNode.Union(
            SchemaNode.Number(),
            SchemaNode.Transform(SchemaNode.Number(), (value, _) => "transformed"));

        Assert.Equal(1, schema.Validate(1).Value);
    }

    [Fact]
    public void Union_WhenNestedInArray_ShouldParenthesizeItsTypeString()
    {
        Assert.Equal(
            "(string | number)[]",
            SchemaNode.Array(SchemaNode.Union(SchemaNode.String(), SchemaNode.Number())).Describe());
    }

    [Fact]
    public void Intersect_WhenMembersAreObjects_ShouldMergeThem()
    {
        var schema = SchemaNode.Intersect(
            Schema.Object(("a", SchemaNode.Number())),
            Schema.Object(("b", SchemaNode.String())));

        var value = Assert.IsAssignableFrom<IDictionary<string, object?>>(
            schema.Validate(Schema.Config(("a", 1), ("b", "x"))).Value);

        Assert.Equal(1, value["a"]);
        Assert.Equal("x", value["b"]);
    }

    [Fact]
    public void Intersect_WhenAScalarMemberFails_ShouldSurfaceThatMembersMessage()
    {
        // 成员自己的报错原样冒出来，不会被换成 "expected a & b"。上游同样如此。
        var schema = SchemaNode.Intersect(SchemaNode.String(), SchemaNode.Number());

        Assert.Equal("expected number but got x", Assert.Single(schema.Validate("x").Issues!).Message);
    }

    [Fact]
    public void Lazy_WhenSchemaIsRecursive_ShouldValidateEveryLevel()
    {
        SchemaNode? tree = null;
        tree = Schema.Object(
            ("name", SchemaNode.String()),
            ("children", SchemaNode.Array(SchemaNode.Lazy(() => tree!))));

        var child = Schema.Config(("name", "leaf"), ("children", new List<object?>()));
        var root = Schema.Config(("name", "root"), ("children", new List<object?> { child }));

        Assert.Null(tree.Validate(root).Issues);

        var broken = Schema.Config(("name", "root"), ("children", new List<object?> { Schema.Config(("name", 1)) }));
        var issue = Assert.Single(tree.Validate(broken).Issues!);

        Assert.Equal("$.children[0].name expected string but got 1", issue.Message);
    }

    [Fact]
    public void Lazy_WhenResolvedTwice_ShouldReuseTheBuiltSchema()
    {
        var built = 0;
        var schema = SchemaNode.Lazy(() =>
        {
            built++;
            return SchemaNode.String();
        });

        schema.Validate("a");
        schema.Validate("b");

        // 记忆化不是优化而是必需的：不记住的话递归 schema 每次校验都要重建整棵树。
        Assert.Equal(1, built);
    }

    [Fact]
    public void Volatile_WhenAtAFixedObjectPath_ShouldWrapTheValue()
    {
        var schema = Schema.Object(("threshold", SchemaNode.Number().Volatile()));

        var value = Assert.IsAssignableFrom<IDictionary<string, object?>>(
            schema.Validate(Schema.Config(("threshold", 5))).Value);

        var reference = Assert.IsType<VolatileRef>(value["threshold"]);
        Assert.Equal(5, reference.Get());
    }

    [Fact]
    public void Volatile_WhenNestedInsideAnotherVolatile_ShouldBeRefused()
    {
        var schema = Schema.Object(
            ("outer", Schema.Object(("inner", SchemaNode.Number().Volatile())).Volatile()));

        var issue = Assert.Single(schema.Validate(Schema.Config()).Issues!);

        Assert.Equal(
            "$.outer.inner volatile fields require a fixed object path without an enclosing volatile field",
            issue.Message);
    }

    [Fact]
    public void Describe_WhenObjectHasMixedRequiredness_ShouldMarkOptionalWithQuestionMark()
    {
        var schema = Schema.Object(
            ("a", SchemaNode.Number()),
            ("b", SchemaNode.String().Required()));

        Assert.Equal("{ a?: number, b: string }", schema.Describe());
    }

    [Fact]
    public void Describe_WhenGivenEachShape_ShouldMatchUpstreamFormatting()
    {
        Assert.Equal("any", SchemaNode.Any().Describe());
        Assert.Equal("string[]", SchemaNode.Array(SchemaNode.String()).Describe());
        Assert.Equal("{ [key: string]: number }", SchemaNode.Dict(SchemaNode.Number()).Describe());
        Assert.Equal("[string, number]", SchemaNode.Tuple(SchemaNode.String(), SchemaNode.Number()).Describe());
        Assert.Equal("{ a?: number } & { b?: string }", SchemaNode.Intersect(
            Schema.Object(("a", SchemaNode.Number())),
            Schema.Object(("b", SchemaNode.String()))).Describe());
        Assert.Equal("string | number", SchemaNode.Union(SchemaNode.String(), SchemaNode.Number()).Describe());
        Assert.Equal("(string | number)", SchemaNode.Union(SchemaNode.String(), SchemaNode.Number()).Describe(true));
        Assert.Equal("{}", Schema.Object().Describe());
    }
}
