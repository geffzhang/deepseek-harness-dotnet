namespace Dsh.Config.Tests;

/// <summary><see cref="JsonConfig"/>：配置文件 JSON 的读写形状。</summary>
/// <remarks>
/// <para>
/// <b>这个类在 §141 之前一条判据都没有。</b> 它从 B 批就在写配置文件（<see cref="EntryFileTree"/>），
/// 十五个用例读的都是"读回来对不对"，没有一个读"写出去的字节长什么样"——于是
/// <c>System.Text.Json</c> 默认的 <c>\r\n</c> 在 Windows 上一直写着，全仓零红。
/// 这一组补的就是那个缺口（<c>C180</c>）。
/// </para>
/// </remarks>
public sealed class JsonConfigTests
{
    [Fact]
    public void IndentsWithTwoSpacesAndTerminatesEveryLineWithLfOnly()
    {
        // 上游写的是 `JSON.stringify(x, null, 2)`：两空格缩进、**只有 `\n`**、没有尾随空格。
        // `JsonSerializerOptions.NewLine` 的默认值是 `Environment.NewLine`，Windows 上是 `\r\n`；
        // 少了那一行配置，同一份配置在 Windows 与 macOS 上写出来字节不同。
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["outer"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["list"] = new List<object?> { 1L, "text" },
                ["empty"] = new Dictionary<string, object?>(StringComparer.Ordinal),
            },
        };

        var json = JsonConfig.Dump(data);

        var expected =
            "{\n"
            + "  \"outer\": {\n"
            + "    \"list\": [\n"
            + "      1,\n"
            + "      \"text\"\n"
            + "    ],\n"
            + "    \"empty\": {}\n"
            + "  }\n"
            + "}";

        Assert.True(json == expected, "JSON 写回的形状与 JSON.stringify(…, 2) 不同：" + json.Replace("\r", "\\r", StringComparison.Ordinal));
        Assert.DoesNotContain('\r', json);
    }

    [Fact]
    public void LoadsNumbersAsLongOrDouble()
    {
        // 读回来只有两种数值：整数给 `long`、其余给 `double`。类型漂了不会报错，
        // 只会在比较 `Assert.Equal(1, …)` 时报出一句"Expected: 1, Actual: 1"（§138 踩过）。
        var loaded = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            JsonConfig.Load("{\"integer\": 1, \"fraction\": 1.5, \"big\": 9007199254740993}"));

        Assert.IsType<long>(loaded["integer"]);
        Assert.IsType<double>(loaded["fraction"]);

        // 超出 `long` 才退回 double；这个值仍在 long 里，所以还是 long。
        Assert.IsType<long>(loaded["big"]);
    }

    [Fact]
    public void RejectsCommentsAndTrailingCommasLikeJsonParse()
    {
        // 上游的 `JSON.parse` 两种都不接受。宽松度必须**一致**：一份只在 JSON5 下能读、
        // 在 YAML 下报错的配置，会让人以为是解析器的 bug。
        Assert.Throws<FormatException>(() => JsonConfig.Load("{/* c */ \"a\": 1}"));
        Assert.Throws<FormatException>(() => JsonConfig.Load("{\"a\": 1,}"));
    }

    [Fact]
    public void EscapesNonAsciiWhereJsonStringifyWouldNot()
    {
        // ⚠️ **这是一处已知差（`C180`），不是期望行为。** 上游 `JSON.stringify` 原样输出非 ASCII，
        // 而 `System.Text.Json` 的默认编码器转成 `\uXXXX`。换 `UnsafeRelaxedJsonEscaping`
        // 会牵进反射路径（trim/AOT 下要告警），所以先承认下来，用例把**当前**行为钉住——
        // 钉住的意义是：哪天有人把它改对了，这条会红，逼着他来改 `C180` 而不是悄悄改掉。
        var json = JsonConfig.Dump(new Dictionary<string, object?>(StringComparer.Ordinal) { ["名字"] = "值" });

        Assert.Contains("\\u", json, StringComparison.Ordinal);
    }

    [Fact]
    public void WritesTopLevelNullAsTheJsonNullLiteral()
    {
        // **`JsonNode` 的 null 是"没有节点"，不是"JSON null"。** 于是顶层 `null` 一旦走
        // `Format(null).ToJsonString()` 就是空引用（§143 抓到，`C184`）——而这个缺陷从 B 批
        // 一直活到现在，因为从来没有判据把 `null` 交给 `Dump`。
        // 上游 `JSON.stringify(null)` 是 `"null"`。
        Assert.True(JsonConfig.Dump(null) == "null", "顶层 null 应当写成 null 字面量");

        // 嵌套的 null 一直是对的（给 JsonObject 的槽赋值 null 就是 JSON null），
        // 这两条是对照组：把顶层的修法误推广到嵌套就会红。
        Assert.True(JsonConfig.Dump(new List<object?> { null }) == "[\n  null\n]");
        Assert.True(JsonConfig.Dump(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["a"] = null }) == "{\n  \"a\": null\n}");

        // 读回来也是 null（而不是抛）：`JSON.parse("null")` 同样给 null。
        Assert.Null(JsonConfig.Load("null"));
    }

    [Fact]
    public void WritesAJsonExpressionAsAnObjectNotABareString()
    {
        // 表达式（`!!js`）在 JSON 里没有 tag 机制，只能是一个约定形状的对象。
        // **不能写成裸字符串**：那样写回一次就把它变成了字面量，下次读回来是个普通配置值，
        // 用户完全看不出它曾经是表达式。
        var json = JsonConfig.Dump(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["port"] = new Dsh.Loader.JsExpression("ctx.port ?? 3080"),
            });

        Assert.Contains("\"__jsExpr\": \"ctx.port ?? 3080\"", json, StringComparison.Ordinal);
    }
}
