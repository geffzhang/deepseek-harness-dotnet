namespace Dsh.Schema.Tests;

/// <summary>缺省值、空值、必填、宽松模式。</summary>
/// <remarks>
/// <para>
/// 这一组守的是 schemastery 最容易看漏的一条规则：<b>"可空"是默认状态，<c>required()</c> 才是例外</b>。
/// 上游没有 <c>Schema.nullable()</c>——字段天生可空，写 <c>required()</c> 才拒绝空值。
/// 所以任何人按 zod 的直觉去读 <c>Schema.string()</c> 都会读错。
/// </para>
/// <para>
/// 第二条规则同样反直觉：<b>对象与数组节点天生带一个默认值</b>（<c>{}</c> 与 <c>[]</c>）。
/// 于是"整个字段没写"与"写了空对象"在校验后得到同一个结果，不需要额外写 <c>default({})</c>。
/// </para>
/// </remarks>
public sealed class DefaultAndNullTests
{
    [Fact]
    public void String_WhenValueIsNullAndNothingSaidOtherwise_ShouldPassThrough()
    {
        var result = SchemaNode.String().Validate(null);

        Assert.Null(result.Issues);
        Assert.Null(result.Value);
    }

    [Fact]
    public void Object_WhenValueIsNull_ShouldFallBackToItsBuiltInEmptyObject()
    {
        // 默认值 `{}` 是工厂里给的，不是作者写的。
        var result = Schema.Object(("a", SchemaNode.String())).Validate(null);

        Assert.Null(result.Issues);
        var value = Assert.IsAssignableFrom<IDictionary<string, object?>>(result.Value);
        Assert.Empty(value);
    }

    [Fact]
    public void Array_WhenValueIsNull_ShouldFallBackToItsBuiltInEmptyArray()
    {
        var result = SchemaNode.Array(SchemaNode.String()).Validate(null);

        Assert.Null(result.Issues);
        Assert.Empty(Assert.IsAssignableFrom<IList<object?>>(result.Value));
    }

    [Fact]
    public void Object_WhenFieldIsAbsentAndHasDefault_ShouldFillItIn()
    {
        var schema = Schema.Object(("retries", SchemaNode.Number().Default(3)));

        var result = schema.Validate(Schema.Config());

        var value = Assert.IsAssignableFrom<IDictionary<string, object?>>(result.Value);
        Assert.Equal(3, value["retries"]);
    }

    [Fact]
    public void Object_WhenFieldIsExplicitlyNull_ShouldKeepTheNullInTheResult()
    {
        // "键在、值是 null" 是信息：作者显式写了 null。它不能被当成"没写"。
        var schema = Schema.Object(("note", SchemaNode.String()));

        var value = Assert.IsAssignableFrom<IDictionary<string, object?>>(
            schema.Validate(Schema.Config(("note", null))).Value);

        Assert.True(value.ContainsKey("note"));
        Assert.Null(value["note"]);
    }

    [Fact]
    public void Default_WhenResolvedTwice_ShouldHandOutIndependentCopies()
    {
        // 不拷贝的话两个插件实例会共享同一个默认对象——一个改字段，另一个跟着变，
        // 而且只在"恰好没配这个字段"时出现。
        var schema = SchemaNode.Any().Default(Schema.Config(("tags", new List<object?> { "a" })));

        var first = (IDictionary<string, object?>)schema.Validate(null).Value!;
        ((IList<object?>)first["tags"]!).Add("b");

        var second = (IDictionary<string, object?>)schema.Validate(null).Value!;

        Assert.Single((IList<object?>)second["tags"]!);
    }

    [Fact]
    public void Intersect_WhenValueIsNull_ShouldTakeTheDefaultFromItsFirstMember()
    {
        // 交集自己没有默认值，于是往上取第一个成员的。这条规则只在那层 while 循环里，
        // 删掉循环就会变成"交集永远没有默认值"。
        var schema = SchemaNode.Intersect(
            Schema.Object(("a", SchemaNode.Number())).Default(Schema.Config(("a", 1))),
            SchemaNode.Any());

        var value = Assert.IsAssignableFrom<IDictionary<string, object?>>(schema.Validate(null).Value);

        Assert.Equal(1, value["a"]);
    }

    [Fact]
    public void Loose_WhenValidationFails_ShouldReturnTheDefaultInsteadOfReporting()
    {
        var result = SchemaNode.Number().Default(5).Loose().Validate("abc");

        Assert.Null(result.Issues);
        Assert.Equal(5, result.Value);
    }

    [Fact]
    public void Loose_WhenThereIsNoDefault_ShouldReturnNull()
    {
        var result = SchemaNode.Number().Loose().Validate("abc");

        Assert.Null(result.Issues);
        Assert.Null(result.Value);
    }

    [Fact]
    public void Autofix_WhenFieldIsInvalid_ShouldDropTheKeyAndUseTheDefault()
    {
        var schema = Schema.Object(("retries", SchemaNode.Number().Default(3)));

        var result = schema.Validate(Schema.Config(("retries", "abc")), new ValidationOptions { Autofix = true });

        Assert.Null(result.Issues);
        var value = Assert.IsAssignableFrom<IDictionary<string, object?>>(result.Value);
        Assert.Equal(3, value["retries"]);
    }

    [Fact]
    public void Autofix_WhenThereIsNoDefault_ShouldLeaveTheKeyOut()
    {
        var schema = Schema.Object(("retries", SchemaNode.Number()));

        var result = schema.Validate(Schema.Config(("retries", "abc")), new ValidationOptions { Autofix = true });

        Assert.Null(result.Issues);
        Assert.False(Assert.IsAssignableFrom<IDictionary<string, object?>>(result.Value).ContainsKey("retries"));
    }

    [Fact]
    public void Required_WhenValueIsPresent_ShouldStillValidateTheType()
    {
        var result = SchemaNode.String().Required().Validate(42);

        Assert.Equal("expected string but got 42", Assert.Single(result.Issues!).Message);
    }

    [Fact]
    public void Required_WhenPathIsNested_ShouldPointAtTheField()
    {
        var schema = Schema.Object(("token", SchemaNode.String().Required()));

        var issue = Assert.Single(schema.Validate(Schema.Config()).Issues!);

        Assert.Equal("$.token missing required value", issue.Message);
        Assert.Equal(new object[] { "token" }, issue.Path!);
    }
}
