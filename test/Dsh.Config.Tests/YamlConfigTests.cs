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

    // ── §631：排版照上游 js-yaml（`C378`）────────────────────────────────────

    /// <summary>嵌套序列缩进 2（`indentSequences`），不是零缩进。</summary>
    /// <remarks>
    /// <para>
    /// <b>这是向上游对齐的一条纯字节差异。</b> YamlDotNet 默认
    /// <c>indentSequences: false</c>，写出
    /// <code>
    /// thresholds:
    /// - 3
    /// </code>
    /// 而上游 js-yaml 写
    /// <code>
    /// thresholds:
    ///   - 3
    /// </code>
    /// 两者 YAML 语义等价，但 `--dump-config` 要与上游**逐字节**比对。
    /// </para>
    /// <para>
    /// <b>判据必须用"嵌套"的序列。</b> 顶层序列（<c>- id: x</c>）在两种设置下都是缩进 0
    /// ——它是文档根、没有"父键"可对齐。只测顶层的话这条判据恒绿，什么也守不住。
    /// </para>
    /// </remarks>
    [Fact]
    public void Dump_WhenASequenceIsNested_ShouldIndentItLikeUpstream()
    {
        // 夹具的层级与真实配置行一致：`- id:` 在根、`config:` 缩进 2、
        // `thresholds:` 缩进 4、序列元素缩进 6。**层级差一层，断言的缩进就全错**
        //（我第一版用了两层，断言写成 6 空格，实际输出 4 空格 ⇒ 红）。
        var value = new List<object?>
        {
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = "repeat-tool-reminder",
                ["config"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["thresholds"] = new List<object?> { 3L, 5L, 8L },
                },
            },
        };

        var dumped = YamlConfig.Dump(value);

        // 上游：`    thresholds:`（4 空格）之后是 `      - 3`（6 空格）。
        Assert.Contains("\n    thresholds:\n      - 3\n", dumped, StringComparison.Ordinal);
        Assert.Contains("\n      - 8\n", dumped, StringComparison.Ordinal);
        // 反向：零缩进那种写法（YamlDotNet 的默认）不该再出现。
        Assert.DoesNotContain("\n    - 3\n", dumped, StringComparison.Ordinal);
    }

    /// <summary>必须加引号时用**单引号**，与上游 js-yaml 一致。</summary>
    /// <remarks>
    /// <para>
    /// 上游实测（`js-yaml` 的 `dump`）：<c>@scope/pkg</c> → <c>'@scope/pkg'</c>。
    /// 本仓原先一律双引号 ⇒ <c>"@scope/pkg"</c>。语义等价、字节不同。
    /// </para>
    /// <para>
    /// <b>判据必须选一个真的需要引号的字符串。</b> 用 <c>simple</c> 这种会裸写，
    /// 两种实现都输出 <c>simple</c> —— 那什么都分辨不出来。这里用 <c>@</c> 开头，
    /// 它在 <see cref="YamlConfig"/> 的 <c>NeedsQuoting</c> 里确实被列为需要引号。
    /// </para>
    /// </remarks>
    [Fact]
    public void Dump_WhenAValueNeedsQuotes_ShouldUseSingleQuotesLikeUpstream()
    {
        var value = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["name"] = "@scope/pkg",
        };

        var dumped = YamlConfig.Dump(value);

        Assert.Contains("name: '@scope/pkg'", dumped, StringComparison.Ordinal);
        Assert.DoesNotContain("name: \"@scope/pkg\"", dumped, StringComparison.Ordinal);
    }

    /// <summary>含单引号的值用单引号样式并写成 <c>''</c>（上游对 <c>!!js</c> 的做法）。</summary>
    /// <remarks>
    /// <para>
    /// <b>第一版这里写错了。</b> 我给 <c>QuoteStyle</c> 加了"含单引号就退双引号"的规则，
    /// 于是 <c>!ctx.get('profileContext')</c> 仍然输出
    /// <c>"!ctx.get('profileContext')"</c>，而上游是
    /// <c>'!ctx.get(''profileContext'')'</c>。**含单引号不该退**——
    /// 单引号样式本来就定义了 <c>''</c> 这个转义。
    /// </para>
    /// <para>
    /// 这条判据同时钉住**表达式正文**那条路（<see cref="JsExpression"/> 不走
    /// <c>EmitString</c>，是独立的发射分支），所以要用 <c>!!js</c> 才能覆盖。
    /// </para>
    /// </remarks>
    [Fact]
    public void Dump_WhenAExpressionHoldsSingleQuotes_ShouldDoubleThemInsideSingleQuotes()
    {
        var value = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["disabled"] = new JsExpression("!ctx.get('profileContext')"),
        };

        var dumped = YamlConfig.Dump(value);

        Assert.Contains("disabled: !!js '!ctx.get(''profileContext'')'", dumped, StringComparison.Ordinal);
    }

    /// <summary>含控制字符的值必须加引号（不再裸写）。</summary>
    /// <remarks>
    /// <para>
    /// <b>这条守的是"别裸写"，不是"转义成什么样"。</b> 修之前
    /// <c>NeedsQuoting</c> 漏了控制字符这一条，于是 <c>x&lt;TAB&gt;y</c> 被**裸写**
    /// 进文件——裸制表符在 YAML 里是合法缩进字符，读回来可能被当成缩进吃掉，
    /// 那是个只在特定值上出现的静默损坏。
    /// </para>
    /// <para>
    /// ⚠️ <b>转义形式仍与上游不同，那条已单独记进 `C378`。</b>
    /// 上游 js-yaml 写 <c>"x\t y"</c>（反斜杠 + t 两字符），
    /// 而 YamlDotNet 的 <see cref="ScalarStyle.DoubleQuoted"/> 保留**真实的制表符**。
    /// 两者 YAML 语义等价（双引号里裸制表符合法），但字节不同。
    /// **这是 YamlDotNet 发射器的行为，不是本仓的判断**——本片不修，见 `C378`。
    /// 所以这里只断言"有引号"与"没有裸制表符"，不断言转义形式。
    /// </para>
    /// </remarks>
    [Fact]
    public void Dump_WhenAValueHoldsAControlCharacter_ShouldQuoteItRatherThanWriteItBare()
    {
        var value = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["a"] = "x\ty",
        };

        var dumped = YamlConfig.Dump(value);

        // 有双引号包着（不裸写）。
        Assert.Contains("a: \"", dumped, StringComparison.Ordinal);
        // 反向：**裸制表符紧跟在冒号后**的那种写法不该再出现。
        Assert.DoesNotContain("a: x\ty", dumped, StringComparison.Ordinal);

        // 往返仍无损（值本身不能变）——那才是这条修复的实际收益。
        var reloaded = Assert.IsType<Dictionary<string, object?>>(YamlConfig.Load(dumped));
        Assert.Equal("x\ty", reloaded["a"]);
    }

    /// <summary>顶层序列保持零缩进（`indentSequences` 不该动它）。</summary>
    /// <remarks>
    /// <b>这条是上一条的反向护栏。</b> 打开 <c>indentSequences</c> 之后，
    /// 一个"给所有序列都加缩进"的理解会把 <c>- id: x</c> 写成 <c>  - id: x</c>，
    /// 而上游的顶层条目是零缩进的。判据用文档的第一个序列元素来分辨。
    /// </remarks>
    [Fact]
    public void Dump_WhenASequenceIsTopLevel_ShouldKeepItUnindented()
    {
        var value = new List<object?>
        {
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = "a" },
        };

        var dumped = YamlConfig.Dump(value);

        Assert.StartsWith("- id: a", dumped, StringComparison.Ordinal);
        Assert.DoesNotContain("  - id: a", dumped, StringComparison.Ordinal);
    }
}
