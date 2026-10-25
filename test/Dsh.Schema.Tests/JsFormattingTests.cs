namespace Dsh.Schema.Tests;

/// <summary>数字与字符串进错误消息时的格式（JS 的 <c>String()</c> 与 <c>JSON.stringify</c>）。</summary>
/// <remarks>
/// <para>
/// 这一组看起来像在测格式化的边角，实际测的是<b>判据⑤会不会在数字上悄悄失真</b>。
/// .NET 与 JS 都用"最短往返"的数字表示，但落地格式的规则不同：
/// <c>1E-05</c> 对 <c>0.00001</c>、<c>1E+21</c> 对 <c>1e+21</c>。
/// 一条 <c>expected number &gt;= 0.00001</c> 若写成 <c>1E-05</c>，端到端对照就红。
/// </para>
/// <para>
/// 所以这里不直接测格式化函数（它是 internal），而是让数字<b>从真实的报错路径走一遍</b>——
/// 顺便也证明了那条路径确实用了 JS 规则。
/// </para>
/// </remarks>
public sealed class JsFormattingTests
{
    private static string Message(SchemaNode schema, object? value) =>
        Assert.Single(schema.Validate(value).Issues!).Message;

    [Theory]
    [InlineData(100, 99, "expected number >= 100 but got 99")]
    [InlineData(1.5, 0.5, "expected number >= 1.5 but got 0.5")]
    [InlineData(0.01, -1, "expected number >= 0.01 but got -1")]
    [InlineData(0.00001, -1, "expected number >= 0.00001 but got -1")]
    [InlineData(1e-7, -1, "expected number >= 1e-7 but got -1")]
    [InlineData(1e21, 0, "expected number >= 1e+21 but got 0")]
    [InlineData(-3, -4, "expected number >= -3 but got -4")]
    public void Min_WhenBoundIsWrittenIntoMessage_ShouldUseJavascriptNumberRules(
        double bound,
        double data,
        string expected)
    {
        Assert.Equal(expected, Message(SchemaNode.Number().Min(bound), data));
    }

    [Fact]
    public void Max_WhenValueIsTinyExponent_ShouldFormatTheValueWithJavascriptRules()
    {
        // String(1e-7) 在 JS 里是 "1e-7"（指数不带前导零、e 小写）。.NET 给的是 "1E-07"。
        Assert.Equal("expected number <= 0 but got 1e-7", Message(SchemaNode.Number().Max(0), 1e-7));
    }

    [Fact]
    public void Max_WhenValueIsLargeExponent_ShouldKeepThePlusSign()
    {
        Assert.Equal("expected number <= 0 but got 1e+21", Message(SchemaNode.Number().Max(0), 1e21));
    }

    [Fact]
    public void Union_WhenValueIsAString_ShouldJsonQuoteAndEscapeIt()
    {
        Assert.Equal(
            "expected number but got \"a\\\"b\\n\"",
            Message(SchemaNode.Union(SchemaNode.Number()), "a\"b\n"));
    }

    [Fact]
    public void Union_WhenValueIsChinese_ShouldNotEscapeNonAscii()
    {
        // JSON.stringify 不转义非 ASCII；若这里出现 \uXXXX，两侧就再也对不上了。
        Assert.Equal("expected number but got \"中文\"", Message(SchemaNode.Union(SchemaNode.Number()), "中文"));
    }

    [Fact]
    public void Union_WhenValueIsAnArray_ShouldJsonEncodeNestedShape()
    {
        Assert.Equal(
            "expected number but got [1,null,\"x\"]",
            Message(SchemaNode.Union(SchemaNode.Number()), new List<object?> { 1, null, "x" }));
    }

    [Fact]
    public void Const_WhenValueIsNumber_ShouldNotQuoteIt()
    {
        // const 的报错走 String()，不是 JSON：字符串不加引号、对象退化成 [object Object]。
        Assert.Equal("expected 1.5 but got 2", Message(SchemaNode.Const(1.5), 2));
    }

    [Fact]
    public void Number_WhenGivenBoolean_ShouldReportLowercaseCoercion()
    {
        // JS 的 String(true) 是 "true" 小写；C# 的 ToString() 是 "True"。
        Assert.Equal("expected number but got true", Message(SchemaNode.Number(), true));
    }

    [Fact]
    public void Array_WhenElementIsBoolean_ShouldCarryTheIndexInTheMessage()
    {
        Assert.Equal(
            "$[0] expected number but got true",
            Message(SchemaNode.Array(SchemaNode.Number()), new List<object?> { true }));
    }
}
