namespace Dsh.Config.Tests;

using Dsh.Loader;

/// <summary>
/// <see cref="YamlConfig"/>：配置文件的 YAML 方言。
/// </summary>
/// <remarks>
/// <para>
/// <b>这组测试守的是"读回来的类型对不对"，而不是"能不能读"。</b> YAML 最危险的地方不是解析失败，
/// 是它<b>猜</b>：把 <c>on</c> 猜成布尔、把 <c>0777</c> 猜成八进制、把日期猜成 DateTime。
/// 猜错了不会报错，只会在很远的地方表现成"插件名找不到"。
/// 上游用 <c>JSON_SCHEMA</c> 关掉这套猜测，所以这里的每条断言都是"不许猜"。
/// </para>
/// <para>
/// 上游 <c>vendor/include</c> 零测试，对照物是 <c>entryListSchema = yaml.JSON_SCHEMA.extend(JsExpr)</c>。
/// </para>
/// </remarks>
public sealed class YamlConfigTests
{
    [Fact]
    public void Load_WhenTheDocumentIsEmpty_ShouldReturnNull()
    {
        // 空文档在热重载里很常见（编辑器写一半、sed -i 的中间态）。
        // 上游 `yaml.load("")` 得到 undefined，调用方拿它区分"文件空了"与"解析失败"。
        Assert.Null(YamlConfig.Load(string.Empty));
        Assert.Null(YamlConfig.Load("   \n"));
    }

    [Fact]
    public void Load_WhenScalarsLookLikeYaml11Booleans_ShouldKeepThemAsStrings()
    {
        // `on`/`yes`/`Off` 在 YAML 1.1 里是布尔。一个插件名恰好写成 on，
        // 被猜成 true 之后在插件表里永远找不到——而且没有任何解析错误。
        var data = Assert.IsType<Dictionary<string, object?>>(YamlConfig.Load("""
            a: on
            b: yes
            c: Off
            d: NO
            """));

        Assert.Equal("on", data["a"]);
        Assert.Equal("yes", data["b"]);
        Assert.Equal("Off", data["c"]);
        Assert.Equal("NO", data["d"]);
    }

    [Fact]
    public void Load_WhenAnIntegerHasALeadingZero_ShouldKeepItAsAString()
    {
        // YAML 1.1 把 0777 读成八进制 511；JSON 里前导零不合法，于是只能是字符串。
        var data = Assert.IsType<Dictionary<string, object?>>(YamlConfig.Load("mode: 0777"));

        Assert.Equal("0777", data["mode"]);
    }

    [Fact]
    public void Load_WhenNumbersArePlainJson_ShouldProduceIntegersAndDoubles()
    {
        var data = Assert.IsType<Dictionary<string, object?>>(YamlConfig.Load("""
            count: 42
            negative: -7
            ratio: 0.5
            exponent: 1e3
            """));

        Assert.Equal(42L, data["count"]);
        Assert.Equal(-7L, data["negative"]);
        Assert.Equal(0.5, data["ratio"]);
        Assert.Equal(1000.0, data["exponent"]);
    }

    [Fact]
    public void Load_WhenBooleansAreLowercaseJson_ShouldProduceBooleans()
    {
        var data = Assert.IsType<Dictionary<string, object?>>(YamlConfig.Load("a: true\nb: false"));

        Assert.Equal(true, data["a"]);
        Assert.Equal(false, data["b"]);
    }

    [Fact]
    public void Load_WhenAValueIsQuoted_ShouldKeepItAsAString()
    {
        // 显式引号 = 作者已经声明"这是字符串"。再按 JSON 猜一遍会把 "123" 变成数字。
        var data = Assert.IsType<Dictionary<string, object?>>(YamlConfig.Load("""
            a: "123"
            b: 'true'
            """));

        Assert.Equal("123", data["a"]);
        Assert.Equal("true", data["b"]);
    }

    [Fact]
    public void Load_WhenNullIsWrittenInAnyUsualWay_ShouldProduceNull()
    {
        var data = Assert.IsType<Dictionary<string, object?>>(YamlConfig.Load("""
            a: null
            b: ~
            c:
            """));

        Assert.Null(data["a"]);
        Assert.Null(data["b"]);
        Assert.Null(data["c"]);
    }

    [Fact]
    public void Load_WhenAScalarCarriesTheJsTag_ShouldProduceAnExpression()
    {
        // 上游把这个 tag 构造成 `{__jsExpr: "..."}`，本仓有专门的类型。
        // **关键是不求值**：它必须还是一个可以比较、可以写回的值（C047）。
        var data = Assert.IsType<Dictionary<string, object?>>(
            YamlConfig.Load("path: !!js process.env.HOME"));

        var expression = Assert.IsType<JsExpression>(data["path"]);
        Assert.Equal("process.env.HOME", expression.Source);
    }

    [Fact]
    public void Load_WhenAnExpressionIsQuoted_ShouldStillBeAnExpression()
    {
        // 标签决定"这是表达式"，引号只决定标量怎么读。`!!js "1 + 1"` 仍然是表达式。
        var data = Assert.IsType<Dictionary<string, object?>>(
            YamlConfig.Load("""
                a: !!js "1 + 1"
                """));

        Assert.Equal("1 + 1", Assert.IsType<JsExpression>(data["a"]).Source);
    }

    [Fact]
    public void Load_WhenTheDocumentIsASequenceOfMappings_ShouldProduceRows()
    {
        // 配置文件的顶层永远是数组（一组配置行），这是 dsh 的形状。
        var rows = Assert.IsType<List<object?>>(YamlConfig.Load("""
            - id: a
              name: alpha
            - id: b
              name: beta
            """));

        Assert.Equal(2, rows.Count);
        Assert.Equal("alpha", Assert.IsType<Dictionary<string, object?>>(rows[0])["name"]);
    }

    [Fact]
    public void Load_WhenTheYamlIsMalformed_ShouldThrowFormatException()
    {
        // 解析失败必须是一个能识别出来的异常：调用方要拿它决定"保留旧树"，
        // 而不是把半份配置当成"文件空了"。
        Assert.Throws<FormatException>(() => YamlConfig.Load("a: [1, 2"));
    }

    [Fact]
    public void Dump_ThenLoad_ShouldRoundTripPlainData()
    {
        var original = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = "a",
            ["name"] = "alpha",
            ["disabled"] = true,
            ["count"] = 3L,
            ["ratio"] = 0.5,
            ["nested"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["deep"] = "x" },
            ["list"] = new List<object?> { 1L, "two", null },
        };

        var reloaded = Assert.IsType<Dictionary<string, object?>>(
            YamlConfig.Load(YamlConfig.Dump(original)));

        Assert.Equal("a", reloaded["id"]);
        Assert.Equal("alpha", reloaded["name"]);
        Assert.Equal(true, reloaded["disabled"]);
        Assert.Equal(3L, reloaded["count"]);
        Assert.Equal(0.5, reloaded["ratio"]);
        Assert.Equal("x", Assert.IsType<Dictionary<string, object?>>(reloaded["nested"])["deep"]);
        Assert.Equal(3, Assert.IsType<List<object?>>(reloaded["list"]).Count);
    }

    [Fact]
    public void Dump_WhenAStringWouldBeReadAsSomethingElse_ShouldQuoteIt()
    {
        // 一个插件名恰好叫 "true" 时，裸写会让它下次读回来变成布尔。
        // 判据是"读回来还是不是同一个字符串"，不是"看起来像不像数字"。
        var original = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["name"] = "true",
            ["id"] = "123",
            ["plain"] = "alpha",
        };

        var reloaded = Assert.IsType<Dictionary<string, object?>>(
            YamlConfig.Load(YamlConfig.Dump(original)));

        Assert.Equal("true", reloaded["name"]);
        Assert.Equal("123", reloaded["id"]);
        Assert.Equal("alpha", reloaded["plain"]);
    }

    [Fact]
    public void Dump_WhenAValueIsAnExpression_ShouldKeepTheTag()
    {
        // 往返里表达式不能退化成普通字符串，否则写回一次就把它变成了字面量，
        // 用户下次看到的是 "process.env.HOME" 这段文本而不是表达式。
        var original = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["path"] = new JsExpression("process.env.HOME"),
        };

        var reloaded = Assert.IsType<Dictionary<string, object?>>(
            YamlConfig.Load(YamlConfig.Dump(original)));

        Assert.Equal("process.env.HOME", Assert.IsType<JsExpression>(reloaded["path"]).Source);
    }
}
