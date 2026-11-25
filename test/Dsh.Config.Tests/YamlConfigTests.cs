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

        // ⚠️ §634 起这条升级成**逐字节**：制表符要写成 `\t` 两字符（反斜杠 + t），
        // 不是真制表符。上游 js-yaml 实测就是 `a: "x\ty"`。
        // 先前只能断言"有引号、不裸写"——那是 §631 的水平（当时只做到不裸写，
        // 真制表符仍然在引号里）。现在两字符形态也对上了。
        Assert.Contains("a: \"x\\ty\"", dumped, StringComparison.Ordinal);

        // 反向：**裸制表符不该出现**（含"在引号里的真制表符"）。
        Assert.DoesNotContain("\t", dumped, StringComparison.Ordinal);

        // 往返仍无损（`\t` 与真制表符在 YAML 里等价）——那才是这么改的前提。
        var reloaded = Assert.IsType<Dictionary<string, object?>>(YamlConfig.Load(dumped));
        Assert.Equal("x\ty", reloaded["a"]);
    }

    /// <summary>其它控制字符的转义形态与上游一致（不只制表符）。</summary>
    /// <remarks>
    /// <para>
    /// <b>§634 实测：本仓除制表符外**本来就对**。</b> 逐个对撞上游 js-yaml：
    /// <c>\r</c> → <c>"a\rb"</c>、<c>\0</c> → <c>"a\0b"</c>、DEL →
    /// <c>"a\x7Fb"</c>——三个都与上游逐字节相同，只有 <c>\t</c> 本仓原先吐真制表符。
    /// </para>
    /// <para>
    /// <b>这条是"别把修一处搞成改一片"的护栏。</b> 制表符的修法是在出口做字符替换；
    /// 一个"顺手把所有控制字符都自己转义"的实现很容易把已经被 YamlDotNet 正确转义的
    /// <c>\r</c> / <c>\0</c> / DEL 搞坏。三个值各自钉住在场，防止那种过度修复。
    /// </para>
    /// </remarks>
    [Fact]
    public void Dump_WhenAValueHoldsOtherControlCharacters_ShouldEscapeThemLikeUpstream()
    {
        var value = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cr"] = "a\rb",
            ["nul"] = "a\0b",
            ["del"] = "a\u007fb",
        };

        var dumped = YamlConfig.Dump(value);

        Assert.Contains("cr: \"a\\rb\"", dumped, StringComparison.Ordinal);
        Assert.Contains("nul: \"a\\0b\"", dumped, StringComparison.Ordinal);
        Assert.Contains("del: \"a\\x7Fb\"", dumped, StringComparison.Ordinal);
    }

    /// <summary>含制表符的值**不走块样式**（块样式写不出 `\t` 转义）⇒ 双引号 + `\t`。</summary>
    /// <remarks>
    /// <para>
    /// <b>这条钉的是 `NeedsFolding` 里的那个排除。</b> `<see cref="NeedsFolding"/>`
    /// 对含控制字符的值返回 <see langword="false"/>，理由是**块样式写不出制表符转义**
    /// ——块里的制表符是内容，只能原样吐；而双引号样式能写 `\t`。
    /// </para>
    /// <para>
    /// ⚠️ <b>我第一版这条写错了。</b> 我以为"超长 ⇒ 折叠块"，于是夹具用了 20 个 word
    /// 加一个制表符、断言它走块样式。实际输出是**双引号**（正是那个排除在起作用）——
    /// **判据的前提错了，不是实现错了**。这已经是这一族里第三次（§628 空列表、
    /// §632 不可断长词、本条），共同点是**我对上游/实现某条分支的预期没验证就写进断言**。
    /// </para>
    /// </remarks>
    [Fact]
    public void Dump_WhenAValueHoldsATab_ShouldUseDoubleQuotesNotABlockScalar()
    {
        var value = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["s"] = "x\ty " + string.Join(' ', Enumerable.Repeat("word", 20)),
        };

        var dumped = YamlConfig.Dump(value);

        // 双引号样式（不是 `>` 也不是 `|`）—— 因为块样式写不出 `\t`。
        Assert.Contains("s: \"", dumped, StringComparison.Ordinal);
        Assert.DoesNotContain("s: >", dumped, StringComparison.Ordinal);
        Assert.DoesNotContain("s: |", dumped, StringComparison.Ordinal);

        // 制表符写成两字符，且全文没有真制表符。
        Assert.Contains("\\t", dumped, StringComparison.Ordinal);
        Assert.DoesNotContain("\t", dumped, StringComparison.Ordinal);

        // 往返无损（`\t` 与真制表符等价，这是替换的前提）。
        var reloaded = Assert.IsType<Dictionary<string, object?>>(YamlConfig.Load(dumped));
        Assert.Equal(value["s"], reloaded["s"]);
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

    // ── §632：折叠块的样式与断行（`C378` ③）───────────────────────────────

    /// <summary>无换行但超宽的值折成 <c>&gt;-</c>，且断行位置照上游（80 列贪心）。</summary>
    /// <remarks>
    /// <para>
    /// <b>期望值是从上游 js-yaml 抄下来的，不是我自己算的。</b>
    /// 这段文案取自真实配置（`dsh-plan-mode` 的 `section` 之外那几条 `!!js`），
    /// 上游 `--dump-config` 输出里它就长这样。
    /// </para>
    /// <para>
    /// <b>为什么必须钉断行位置而不是只钉"有 `&gt;-`"。</b>
    /// YamlDotNet 的 <see cref="ScalarStyle.Folded"/> 也会加 <c>&gt;-</c>，
    /// 但实测它断在 ~100 列、上游 ~78 列。只断言"有 `&gt;-`"的话，
    /// 修前（本仓已有 Folded）与修后**都能过**——那条判据没有牙齿。
    /// </para>
    /// </remarks>
    [Fact]
    public void Dump_WhenAnOverlongValueIsFolded_ShouldBreakLinesLikeUpstream()
    {
        var value = new List<object?>
        {
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = "deepseek-account",
                ["config"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["desktopPlatform"] = new JsExpression(
                        "ctx.get('profileContext')?.name === 'desktop' && ['darwin', 'win32'].includes(process.platform) ? process.platform : null"),
                },
            },
        };

        var dumped = YamlConfig.Dump(value);

        // 上游的原文（`--dump-config` 实测）。
        Assert.Contains(
            "    desktopPlatform: !!js >-\n"
            + "      ctx.get('profileContext')?.name === 'desktop' && ['darwin',\n"
            + "      'win32'].includes(process.platform) ? process.platform : null\n",
            dumped,
            StringComparison.Ordinal);
    }

    /// <summary>含换行且每行都不超宽 ⇒ 字面块 <c>|-</c>（不是折叠块）。</summary>
    /// <remarks>
    /// <para>
    /// <b>这条守的是"别一律折"。</b> 折叠块会把段落内的换行折成空格；
    /// 对一个"每行都是有意断行"的短多行文本，那会**改变语义**
    /// （`a\nb` 变成 `a b`）。字面块才是原样保留。
    /// </para>
    /// <para>
    /// 上游实测：<c>{s: "aa\nbb"}</c> ⇒ <c>s: |-\n  aa\n  bb</c>。
    /// </para>
    /// </remarks>
    [Fact]
    public void Dump_WhenAMultilineValueFits_ShouldUseLiteralBlockNotFolded()
    {
        var value = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["s"] = "line one\nline two\nline three",
        };

        var dumped = YamlConfig.Dump(value);

        Assert.Contains("s: |-\n  line one\n  line two\n  line three", dumped, StringComparison.Ordinal);
        Assert.DoesNotContain("s: >", dumped, StringComparison.Ordinal);
    }

    /// <summary>含换行**且**某行超宽 ⇒ 折叠块（字面块折不了那些长行）。</summary>
    /// <remarks>
    /// <para>
    /// <b>这条与上一条成对，是"含换行"分支里的两个出口。</b>
    /// 缺了它，一个"含换行一律字面块"的实现会全绿——
    /// 而那种实现遇到超宽段落会写出 200 字符的长行（上游是折开的）。
    /// </para>
    /// <para>
    /// 上游实测：<c>{s: "a×90\n\nb×90"}</c> ⇒ <c>s: &gt;-</c>。
    /// </para>
    /// <para>
    /// ⚠️ <b>断言里不能包含"每一行都不超 80"。</b> 这组夹具是**一个 90 字符的词**
    /// （中间没有空格），上游也不折它——实测上游那一行是 92 字符
    /// （缩进 2 + 90 个 a）。我第一版断言了全局不超 80，于是红在
    /// "line too long (92)"，而**那是上游的行为、不是缺陷**。
    /// 可断性的判据放在下一条（用真词）。
    /// </para>
    /// </remarks>
    [Fact]
    public void Dump_WhenAMultilineValueHasAnOverlongLine_ShouldUseFoldedBlock()
    {
        var value = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["s"] = new string('a', 90) + "\n\n" + new string('b', 90),
        };

        var dumped = YamlConfig.Dump(value);

        // 含换行 + 超宽 ⇒ 折叠块（不是字面块）。
        Assert.Contains("s: >-", dumped, StringComparison.Ordinal);
        // 两段都在（`>-` 用空行保留段落）。
        Assert.Contains(new string('a', 90), dumped, StringComparison.Ordinal);
        Assert.Contains(new string('b', 90), dumped, StringComparison.Ordinal);
    }

    /// <summary>折行上限是 **80**（含缩进），不是 78 —— 用能分辨两者的夹具钉住。</summary>
    /// <remarks>
    /// <para>
    /// <b>为什么需要专门一条。</b> 我最初用「24 个 word」和真实 `!!js` 文案做判据，
    /// 但实测**那两个夹具在 78 与 80 下折出来的结果完全相同**（恰好都断在同一处）——
    /// 于是把常量改成 78 的变异体全绿，那条判据对阈值没有牙齿。
    /// </para>
    /// <para>
    /// <b>这个夹具是算出来的。</b> 扫 `a` 的长度得出 66 是第一个能分辨的：
    /// 顶格缩进 2 时，`66 个 a` + 空格 + `10 个 b` = 78 字符 —— 阈值 78 断、
    /// 阈值 80 容得下。期望值照上游 js-yaml 实测。
    /// </para>
    /// </remarks>
    [Fact]
    public void Dump_FoldWidthIsEightyNotSeventyEight()
    {
        var text = new string('a', 66) + " " + new string('b', 10) + " " + new string('c', 10);
        var value = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["s"] = text,
        };

        var dumped = YamlConfig.Dump(value);

        // 上游（阈值 80）：`a×66 b×10` 那一行 = 2 + 77 = 79，容得下。
        Assert.Contains(
            "  " + new string('a', 66) + " " + new string('b', 10) + "\n",
            dumped,
            StringComparison.Ordinal);
        // 阈值 78 的实现会在这里断成 `a×66` / `b×10 c×10`。
        Assert.DoesNotContain(
            "  " + new string('a', 66) + "\n",
            dumped,
            StringComparison.Ordinal);
    }

    /// <summary>多段落折叠块里，**每一段**都要被重折（不能只折第一段）。</summary>
    /// <remarks>
    /// <para>
    /// <b>这是我在实现里踩过的一个坑。</b> 块收集循环原来只在「第一个空行」处
    /// peek 下一行，而 YamlDotNet 对多段落折叠块会产出**两个**连续空行
    /// （`>-` 的段落分隔）⇒ 第一个空行后是空行 ⇒ 误判成块尾 ⇒ 第二段往后都不重折。
    /// 症状很隐蔽：第一段完美、后面几段行宽到 85。
    /// </para>
    /// <para>
    /// 判据用三段、每段都超宽，断言**每一行**都不超 80——只断言第一段的话
    /// 那个 bug 照样绿。
    /// </para>
    /// </remarks>
    [Fact]
    public void Dump_RefoldsEveryParagraphOfAMultilineFoldedBlock()
    {
        var paragraph = string.Join(' ', Enumerable.Repeat("word", 24));
        var value = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["s"] = paragraph + "\n\n" + paragraph + "\n\n" + paragraph,
        };

        var dumped = YamlConfig.Dump(value);
        var lines = dumped.Split('\n');

        Assert.Contains("s: >-", dumped, StringComparison.Ordinal);
        // 三段都被折过 ⇒ 总行数远多于 3。
        Assert.True(lines.Length > 10, $"应被折成多行，实际 {lines.Length} 行");
        for (var index = 0; index < lines.Length; index++)
        {
            Assert.True(lines[index].Length <= 80, $"第 {index} 行超宽 ({lines[index].Length}): {lines[index]}");
        }
    }
}
