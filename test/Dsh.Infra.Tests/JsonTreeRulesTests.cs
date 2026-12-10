namespace Dsh.Infra.Tests;

public class JsonTreeRulesTests
{
    private static JsonPathPart[] OddKeyPath =>
    [
        JsonPathPart.Name("odd-key"),
        JsonPathPart.Item(0),
        JsonPathPart.Name(string.Empty),
    ];

    [Fact]
    public void T924FieldTextAndPathIdUseExplicitEmptyAndTypedSegments()
    {
        Assert.Equal("\"\"", JsonTreeRules.FieldText(string.Empty));
        Assert.Equal("a", JsonTreeRules.FieldText("a"));
        Assert.Equal("s7:odd-key/n0/s0:", JsonTreeRules.PathId(OddKeyPath));
        Assert.Equal(string.Empty, JsonTreeRules.PathId([]));
    }

    [Fact]
    public void T925FormattedPathUsesDotOnlyForAsciiIdentifiers()
    {
        Assert.Equal("$", JsonTreeRules.FormattedPath([]));
        Assert.Equal(
            "$.list[0]",
            JsonTreeRules.FormattedPath([JsonPathPart.Name("list"), JsonPathPart.Item(0)]));
        Assert.Equal("$[\"odd-key\"]", JsonTreeRules.FormattedPath([JsonPathPart.Name("odd-key")]));
        Assert.Equal("$[\"\"]", JsonTreeRules.FormattedPath([JsonPathPart.Name(string.Empty)]));
        Assert.Equal("$[\"a b\"]", JsonTreeRules.FormattedPath([JsonPathPart.Name("a b")]));
        Assert.Equal("$[\"中文\"]", JsonTreeRules.FormattedPath([JsonPathPart.Name("中文")]));
        Assert.Equal("$[\"a\\\"b\"]", JsonTreeRules.FormattedPath([JsonPathPart.Name("a\"b")]));
        Assert.Equal("$.a_1$b", JsonTreeRules.FormattedPath([JsonPathPart.Name("a_1$b")]));
    }

    [Fact]
    public void T926CopyModesRespectStringsJsonAndSpecialValues()
    {
        var path = new[] { JsonPathPart.Name("odd-key") };
        Assert.Equal("$[\"odd-key\"]", JsonTreeRules.CopyText(path, "ignored", JsonCopyMode.Path));
        Assert.Equal("hello", JsonTreeRules.CopyText(path, "hello", JsonCopyMode.Value));
        Assert.Equal("\"hello\"", JsonTreeRules.CopyText(path, "hello", JsonCopyMode.Json));

        var value = new Dictionary<string, object?> { ["a"] = 1 };
        Assert.Equal("{\"a\":1}", JsonTreeRules.CopyText(path, value, JsonCopyMode.Json));
        Assert.Equal("{\n  \"a\": 1\n}", JsonTreeRules.CopyText(path, value, JsonCopyMode.PrettyJson));

        Assert.Equal("undefined", JsonTreeRules.CopyText(path, JsonSpecialValue.Undefined, JsonCopyMode.Value));
        Assert.Equal("7", JsonTreeRules.CopyText(path, JsonSpecialValue.BigInteger("7"), JsonCopyMode.Value));
        Assert.Equal("token", JsonTreeRules.CopyText(path, JsonSpecialValue.Symbol("token"), JsonCopyMode.Value));
        Assert.Equal("named", JsonTreeRules.CopyText(path, JsonSpecialValue.Function("named"), JsonCopyMode.Value));
        Assert.Equal("Function", JsonTreeRules.CopyText(path, JsonSpecialValue.Function(string.Empty), JsonCopyMode.Value));
    }

    [Fact]
    public void T927PreviewTextMatchesPrimitiveVocabulary()
    {
        Assert.Equal("null", JsonTreeRules.PreviewText(null));
        Assert.Equal("\"quoted\"", JsonTreeRules.PreviewText("quoted"));
        Assert.Equal("3", JsonTreeRules.PreviewText(3));
        Assert.Equal("true", JsonTreeRules.PreviewText(true));
        Assert.Equal("9", JsonTreeRules.PreviewText(JsonSpecialValue.BigInteger("9")));
        Assert.Equal("undefined", JsonTreeRules.PreviewText(JsonSpecialValue.Undefined));
        Assert.Equal("Symbol", JsonTreeRules.PreviewText(JsonSpecialValue.Symbol(null)));
        Assert.Equal("Function", JsonTreeRules.PreviewText(JsonSpecialValue.Function(string.Empty)));
        Assert.Equal(string.Empty, JsonTreeRules.PreviewText(JsonSpecialValue.Date("2026-07-28T00:00:00.000Z")));
    }

    [Fact]
    public void T928PreviewTextBoundsContainersAndDepth()
    {
        Assert.Equal("{}", JsonTreeRules.PreviewText(new Dictionary<string, object?>()));
        Assert.Equal("[]", JsonTreeRules.PreviewText(Array.Empty<object?>()));

        var primitives = new Dictionary<string, object?>
        {
            ["nil"] = null,
            ["flag"] = false,
            ["big"] = JsonSpecialValue.BigInteger("9"),
            ["missing"] = JsonSpecialValue.Undefined,
        };
        Assert.Equal(
            "{nil: null, flag: false, big: 9, missing: undefined}",
            JsonTreeRules.PreviewText(primitives));

        var exotic = new Dictionary<string, object?>
        {
            ["symbol"] = JsonSpecialValue.Symbol(null),
            ["named"] = JsonSpecialValue.Function("sample"),
            ["anonymous"] = JsonSpecialValue.Function(string.Empty),
            ["date"] = JsonSpecialValue.Date("2026-07-28T00:00:00.000Z"),
        };
        Assert.Equal(
            "{symbol: Symbol, named: sample, anonymous: Function, date: }",
            JsonTreeRules.PreviewText(exotic));

        var wideObject = new Dictionary<string, object?>
        {
            ["a"] = 1, ["b"] = 2, ["c"] = 3, ["d"] = 4, ["e"] = 5,
        };
        Assert.Equal("{a: 1, b: 2, c: 3, d: 4, …}", JsonTreeRules.PreviewText(wideObject));
        Assert.Equal("[1, 2, 3, 4, 5, …]", JsonTreeRules.PreviewText(new object?[] { 1, 2, 3, 4, 5, 6 }));

        var deep = new Dictionary<string, object?>
        {
            ["a"] = new Dictionary<string, object?>
            {
                ["b"] = new Dictionary<string, object?> { ["c"] = 1 },
            },
        };
        Assert.Equal("{a: {b: {…}}}", JsonTreeRules.PreviewText(deep));
    }
}
