namespace Dsh.Schema.Tests;

/// <summary>
/// 判据⑤：错误形状 <c>{path, message}</c> 与上游逐字一致。
/// </summary>
/// <remarks>
/// <para>
/// 这些字符串不是"设计"出来的，是<b>从 <c>vendor/schemastery/src/index.ts</c> 里抄出来的</b>。
/// 每条用例的注释写了它对应的上游位置，便于回去核对——因为上游这 979 行一行测试都没有，
/// 我们唯一的证据就是"这几句拼法与那几行代码一致"。
/// </para>
/// <para>
/// <b>文案里的语病是故意的。</b> <c>expect string to match regexp</c> 少了个 ed，
/// <c>never</c> 的报错说的是 <c>expected nullable</c>。它们都是上游原文，
/// 通顺化会让端到端对照失效。
/// </para>
/// </remarks>
public sealed class ValidationMessageTests
{
    private static ConfigIssue Single(SchemaNode schema, object? value)
    {
        var result = schema.Validate(value);
        return Assert.Single(result.Issues!);
    }

    [Fact]
    public void Number_WhenGivenAString_ShouldReportJavascriptStringCoercion()
    {
        // 上游 `expected number but got ${data}`，而 JS 的模板字面量对字符串不加引号。
        var issue = Single(SchemaNode.Number(), "abc");

        Assert.Equal("expected number but got abc", issue.Message);
        Assert.Null(issue.Path);
    }

    [Fact]
    public void Number_WhenAboveMax_ShouldFormatBoundWithJavascriptRules()
    {
        var issue = Single(SchemaNode.Number().Max(10), 11);

        Assert.Equal("expected number <= 10 but got 11", issue.Message);
    }

    [Fact]
    public void Number_WhenBelowMin_ShouldReportTheBound()
    {
        var issue = Single(SchemaNode.Number().Min(0), -1);

        Assert.Equal("expected number >= 0 but got -1", issue.Message);
    }

    [Fact]
    public void Number_WhenNotAMultipleOfStep_ShouldReportTheStep()
    {
        var issue = Single(SchemaNode.Number().Step(1), 1.5);

        Assert.Equal("expected number multiple of 1 but got 1.5", issue.Message);
    }

    [Fact]
    public void Percent_WhenOffGrid_ShouldUseTheDecimalStep()
    {
        // 0.01 在二进制里没有精确表示，所以这条同时守住了"按小数位数位移再取模"那段。
        var issue = Single(SchemaNode.Percent(), 0.001);

        Assert.Equal("expected number multiple of 0.01 but got 0.001", issue.Message);
    }

    [Fact]
    public void String_WhenPatternDoesNotMatch_ShouldKeepUpstreamWordingWithoutEd()
    {
        // 上游原句就是 "expect"（缺 ed）。它不是笔误的笔误——是笔误，但必须照抄。
        var issue = Single(SchemaNode.String().Pattern(new SchemaPattern("^a+$")), "b");

        Assert.Equal("expect string to match regexp /^a+$/", issue.Message);
    }

    [Fact]
    public void String_WhenLongerThanMax_ShouldReportLengthNotValue()
    {
        // 长度超限时 ${data} 里放的是 data.length（一个数字），不是原字符串。
        var issue = Single(SchemaNode.String().Max(3), "abcd");

        Assert.Equal("expected string length <= 3 but got 4", issue.Message);
    }

    [Fact]
    public void Boolean_WhenGivenNumber_ShouldReportCoercedValue()
    {
        var issue = Single(SchemaNode.Boolean(), 1);

        Assert.Equal("expected boolean but got 1", issue.Message);
    }

    [Fact]
    public void Never_WhenGivenNonNull_ShouldSayNullableNotNever()
    {
        // `never` 的文案是 "expected nullable"——因为它的用途是"这里只能空着"。
        var issue = Single(SchemaNode.Never(), 1);

        Assert.Equal("expected nullable but got 1", issue.Message);
    }

    [Fact]
    public void Const_WhenGivenAnotherObject_ShouldProduceTwoUselessObjectObjects()
    {
        // JS 的 String({a:1}) 是 "[object Object]"。于是这条消息两边都读不出信息。
        // 这不是我们该"修好"的地方：要改也得改上游，改在这里就再也没法对照了。
        var issue = Single(
            SchemaNode.Const(Schema.Config(("a", 1))),
            Schema.Config(("a", 2)));

        Assert.Equal("expected [object Object] but got [object Object]", issue.Message);
    }

    [Fact]
    public void Const_WhenGivenAnotherString_ShouldNotQuoteTheValues()
    {
        // 与 Describe() 不同：const 的**报错**走 String() 不加引号，
        // 而它的**类型串**走 JSON.stringify 加引号。两条规则在这里分岔。
        var issue = Single(SchemaNode.Const("x"), "y");

        Assert.Equal("expected x but got y", issue.Message);
        Assert.Equal("\"x\"", SchemaNode.Const("x").Describe());
    }

    [Fact]
    public void Is_WhenInstanceDoesNotMatch_ShouldNameTheClrType()
    {
        var issue = Single(SchemaNode.Is(typeof(int)), "abc");

        Assert.Equal("expected Int32 but got abc", issue.Message);
    }

    [Fact]
    public void Array_WhenGivenPlainObject_ShouldReportCoercedValue()
    {
        var issue = Single(SchemaNode.Array(SchemaNode.Number()), Schema.Config(("a", 1)));

        Assert.Equal("expected array but got [object Object]", issue.Message);
    }

    [Fact]
    public void Object_WhenGivenArray_ShouldReportJoinedElements()
    {
        // JS 的 String([1,2]) 是 "1,2"，不是 "[1,2]"。
        var issue = Single(Schema.Object(), new List<object?> { 1, 2 });

        Assert.Equal("expected object but got 1,2", issue.Message);
    }

    [Fact]
    public void Union_WhenNoMemberMatches_ShouldReportTypeStringAndJsonValue()
    {
        // 这里的 data 走 JSON.stringify（带引号、带结构），与上面那些 String() 的地方相反。
        var issue = Single(
            SchemaNode.Union(SchemaNode.String(), SchemaNode.Number()),
            true);

        Assert.Equal("expected string | number but got true", issue.Message);
    }

    [Fact]
    public void Union_WhenNoMemberMatches_ShouldJsonEncodeObjectShape()
    {
        var issue = Single(
            SchemaNode.Union(SchemaNode.String(), SchemaNode.Number()),
            Schema.Config(("a", 1)));

        Assert.Equal("expected string | number but got {\"a\":1}", issue.Message);
    }

    [Fact]
    public void Intersect_WhenMembersProduceDifferentTypes_ShouldReportTheIntersectionType()
    {
        var schema = SchemaNode.Intersect(
            SchemaNode.Number(),
            SchemaNode.Transform(SchemaNode.Number(), (value, _) => JsNumberText(value)));

        var issue = Single(schema, 1);

        Assert.Equal("expected number & number but got 1", issue.Message);

        static string JsNumberText(object? value) => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!;
    }

    [Fact]
    public void Required_WhenValueIsNull_ShouldSayMissingRequiredValue()
    {
        var issue = Single(SchemaNode.String().Required(), null);

        Assert.Equal("missing required value", issue.Message);
    }

    [Fact]
    public void Nested_WhenFieldFails_ShouldPrefixPathInMessageAndKeepItStructured()
    {
        var schema = Schema.Object(("port", SchemaNode.Number()));

        var result = schema.Validate(Schema.Config(("port", "abc")));
        var issue = Assert.Single(result.Issues!);

        // 消息里带 $.port 前缀，Path 里带结构化路径——**两者都在**，这是上游的形状。
        Assert.Equal("$.port expected number but got abc", issue.Message);
        Assert.Equal(new object[] { "port" }, issue.Path!);
    }

    [Fact]
    public void Nested_WhenArrayElementFails_ShouldUseBracketIndexInMessage()
    {
        var schema = Schema.Object(("list", SchemaNode.Array(SchemaNode.Number())));

        var result = schema.Validate(Schema.Config(("list", new List<object?> { 1, "x" })));
        var issue = Assert.Single(result.Issues!);

        Assert.Equal("$.list[1] expected number but got x", issue.Message);
        Assert.Equal(new object[] { "list", 1 }, issue.Path!);
    }

    [Fact]
    public void Validate_WhenMultipleFieldsAreWrong_ShouldReportOnlyTheFirst()
    {
        // 不是"只报第一条更好看"，而是上游 resolve 在第一个失败处就抛，没有聚合路径。
        var schema = Schema.Object(
            ("a", SchemaNode.Number()),
            ("b", SchemaNode.Number()));

        var result = schema.Validate(Schema.Config(("a", "x"), ("b", "y")));

        Assert.Single(result.Issues!);
    }

    [Fact]
    public void ValidationException_WhenIssueHasPath_ShouldAppendPathAgainInParentheses()
    {
        // 框架侧会把路径拼**第二遍**：消息里已有 $.port，后面再加 (at port)。
        // 看着重复，但这是上游端到端输出，判据⑤要的是这一整行。
        var result = Schema.Object(("port", SchemaNode.Number()))
            .Validate(Schema.Config(("port", "abc")));

        var error = new Dsh.Cordis.ValidationException(result.Issues!);

        Assert.Equal(
            "invalid config:\n  - $.port expected number but got abc (at port)",
            error.Message);
    }

    [Fact]
    public void ValidationException_WhenIssueIsAtRoot_ShouldOmitTheAtClause()
    {
        var result = SchemaNode.Number().Validate("abc");
        var error = new Dsh.Cordis.ValidationException(result.Issues!);

        Assert.Equal("invalid config:\n  - expected number but got abc", error.Message);
    }

    [Fact]
    public void Volatile_WhenNestedInArray_ShouldRefuseUnstablePlacement()
    {
        var schema = Schema.Object(
            ("items", SchemaNode.Array(SchemaNode.String().Volatile())));

        var result = schema.Validate(Schema.Config(("items", new List<object?> { "x" })));
        var issue = Assert.Single(result.Issues!);

        // 这条消息同样带路径前缀——上游抛它时传了 `{ path }`。
        Assert.Equal(
            "$.items.* volatile fields require a fixed object path without an enclosing volatile field",
            issue.Message);
        Assert.Equal(new object[] { "items", "*" }, issue.Path!);
    }
}
