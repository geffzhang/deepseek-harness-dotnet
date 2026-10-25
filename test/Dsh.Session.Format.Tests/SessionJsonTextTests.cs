namespace Dsh.Session.Format.Tests;

using System.Text;

/// <summary>JSON 文本的两个方向 —— 上游直接用的 <c>JSON.parse</c> / <c>JSON.stringify</c> 的对等物。</summary>
/// <remarks>
/// <para>
/// <b>上游这两个函数是运行时内建的，所以"spec"只能来自运行时本身。</b> 这里的
/// <see cref="JsStringifyOracle"/> 是 Node 22.22.2 现场跑出来的 126 条
/// <c>JSON.stringify(x)</c> 输出（固定种子的随机 double + 定值 + 字符串 + 容器），
/// 断言是 <c>Render(Parse(text)) == text</c>：一条用例同时钉住两个方向的字节。
/// 这不是"从上游读来的期望值"，而是**从一个与本仓实现无关的裁判读来的**——本仓两份
/// 实现（<see cref="JsNumbers"/> 与转义器）无论哪一份漂了，这里都会红。
/// </para>
/// <para>
/// <b>为什么需要这一层。</b> 上游 JSONL 后端写的是
/// <c>JSON.stringify(encodeCurrentEvent(event))</c>、读的是 <c>JSON.parse(line)</c>，
/// 两个方向都没有 spec 文件可对：判据 ⑧ 要求"同一段历史两次落盘逐字节相同"，
/// 而"逐字节"就是 <c>JSON.stringify</c> 的字节。
/// </para>
/// <para>
/// <b>这些细节都是实测来的，不是推断来的</b>（每一条我都先写错再被 Node 纠正）：
/// <c>JSON.parse</c> 的空白只有 U+0009/U+000A/U+000D/U+0020（<c>\u00a0</c>、<c>\ufeff</c>、
/// <c>\u2028</c>、<c>\u3000</c>、<c>\u000b</c>、<c>\u000c</c> 全部 <c>SyntaxError</c>，
/// 与 ES 的 <c>WhiteSpace</c> **不是**同一个集合）；转义用的是**小写**十六进制；
/// U+2028/U+2029 **不**转义；重复键取后到者但保留首次出现的位置。
/// </para>
/// </remarks>
public sealed class SessionJsonTextTests
{
    /// <summary>Node 22.22.2 的 <c>JSON.stringify</c> 输出（每一条都是完整的一行 JSON）。</summary>
    private static readonly string[] JsStringifyOracle =
    [
        "0",
        "1",
        "-1",
        "1.5",
        "-1.5",
        "100",
        "1e+21",
        "100000000000000000000",
        "0.000001",
        "1e-7",
        "0.00001",
        "5e-324",
        "1.7976931348623157e+308",
        "-1.7976931348623157e+308",
        "9007199254740992",
        "9007199254740994",
        "1234567890123456800",
        "0.1",
        "0.3333333333333333",
        "1.0000000000000002",
        "1.2345678e-7",
        "0.000001234",
        "123456789012345680000",
        "1e-323",
        "12345.6789",
        "-0.5",
        "7e-10",
        "-1.502162797917867e-288",
        "3.6689407597354033e-16",
        "1.6856724773577381e-75",
        "2.221233913108672e+254",
        "-1.1542906603734312e+83",
        "7.965978858248621e+223",
        "-7.729128159086888e+239",
        "-7.261112327109486e+172",
        "2.248241873991655e+233",
        "-2.8586617385875882e+218",
        "4.000453550268102e-22",
        "3.836443699682896e+49",
        "3.900231929845889e+124",
        "-3.642507873752623e+85",
        "1.8100509565207259e+189",
        "-4.219239415580766e-192",
        "1.0847067245498557e-159",
        "4.535519624377608e+199",
        "-1.6850544297399584e+53",
        "1.1129502865076345e+124",
        "-1.6234373507631279e+249",
        "1.0156827859618826e-72",
        "-2.261461293332646e+130",
        "1.855851057421801e-305",
        "-8.217815671216637e-95",
        "2.0693407816345655e-145",
        "-2.919613096098006e-237",
        "-6.713494436369091e-241",
        "2.0460952492174795e-37",
        "2.062547456983356e-142",
        "-6.760242150888058e-302",
        "-3.2117711484217083e-162",
        "-2.397597658324011e+38",
        "-3.499991516460355e-139",
        "3.1293708150118592e+211",
        "-9.296192498620586e-301",
        "1.1872858671194647e+297",
        "-9.72716631128276e+250",
        "1.5722737977692516e-277",
        "6.909310284268873e-249",
        "2.19136557847455e+80",
        "-1.903629771464043e-174",
        "2.444761562897328e+231",
        "-4.405359045922768e+109",
        "-4.748623702297122e-32",
        "-3.9446211208696995e+280",
        "3.351968302847952e-141",
        "-8.829474505672363e-239",
        "-9.212732979678153e+68",
        "1.154847244519129e-263",
        "-3.3983529664159836e+161",
        "-3.0968436046871258e+280",
        "1.6082132903018625e-169",
        "16262.005611467643",
        "2.0181330253494725e+96",
        "6.600586297399508e-221",
        "-9.65433313559551e-252",
        "1.3719602862741581e+306",
        "1.5557923564532855e+195",
        "2.055277704538307e+191",
        "\"\"",
        "\"abc\"",
        "\"\\\"\"",
        "\"\\\\\"",
        "\"\\n\"",
        "\"\\t\"",
        "\"\\r\"",
        "\"\\b\"",
        "\"\\f\"",
        "\"\\u0000\"",
        "\"\\u0001\"",
        "\"\\u001f\"",
        "\"\u007f\"",
        "\"\u0080\"",
        "\"\u00a0\"",
        "\"\u2028\"",
        "\"\u2029\"",
        "\"\\ud800\"",
        "\"\\udfff\"",
        "\"a\\ud800b\"",
        "\"\ud83d\ude00\"",
        "\"\u4e2d\u6587\"",
        "\"~\"",
        "\" . \"",
        "\"\u3000\"",
        "\"\ufeff\"",
        "\"/\"",
        "\"a/b\"",
        "{}",
        "[]",
        "{\"a\":1,\"b\":[true,null,\"x\"],\"c\":{\"d\":[]}}",
        "{\"a\":3,\"b\":2}",
        "{\"\":1,\" \":2,\"\\\"\":3,\"\\\\\":4,\"\\n\":5,\"\ud83d\ude00\":6}",
        "[[[]]]",
        "{\"k\":[[{\"n\":[1,2,{\"o\":null}]}]]}",
        "[[[[[[[[[[[[[[[[[[[[1]]]]]]]]]]]]]]]]]]]]",
        "{\"mixed\":[1,\"2\",true,null,{\"a\":[3]},4.5]}",
        "[0,1,2]",
        "{\"u\":\"\u00e9\u0301\",\"s\":\"\ud83d\ude00\"}",
    ];

    [Fact]
    public void EveryOracleTextSurvivesParseThenRender()
    {
        foreach (var text in JsStringifyOracle)
        {
            Assert.Equal(text, SessionJsonText.Render(SessionJsonText.Parse(text)));
        }
    }

    /// <summary>夹具自证：它必须真的同时覆盖两个方向的三类形状。</summary>
    /// <remarks>
    /// 上一批的教训："夹具生成器写错了"与"实现写错了"在断言上长得一样。
    /// 这里钉住条数与几个关键形态，避免夹具被悄悄掏空之后测试继续全绿。
    /// </remarks>
    [Fact]
    public void OracleCoversNumbersStringsAndContainers()
    {
        Assert.Equal(126, JsStringifyOracle.Length);

        // 数字：ES 的四个排版分支各至少一条（整数补零 / 小数点 / 0.000… / 指数）。
        Assert.Contains("100000000000000000000", JsStringifyOracle);
        Assert.Contains("1e+21", JsStringifyOracle);
        Assert.Contains("1.5", JsStringifyOracle);
        Assert.Contains("0.000001", JsStringifyOracle);
        Assert.Contains("1e-7", JsStringifyOracle);
        Assert.Contains("5e-324", JsStringifyOracle);
        Assert.Contains("1.7976931348623157e+308", JsStringifyOracle);

        // 字符串：五个具名转义、\u00xx（小写）、孤立代理项、成对代理项原样、非 ASCII 原样。
        Assert.Contains("\"\\u001f\"", JsStringifyOracle);
        Assert.Contains("\"\\ud800\"", JsStringifyOracle);
        Assert.Contains("\"\ud83d\ude00\"", JsStringifyOracle);
        Assert.Contains("\"\u2028\"", JsStringifyOracle);

        // 容器：空对象、空数组、重复键归一之后的形状。
        Assert.Contains("{}", JsStringifyOracle);
        Assert.Contains("[]", JsStringifyOracle);
        Assert.Contains("{\"a\":3,\"b\":2}", JsStringifyOracle);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData(" {} ")]
    [InlineData("\t[1]\r\n")]
    [InlineData("\n{\"a\":1}\n")]
    public void AcceptsJsonWhitespaceAroundTheDocument(string text) =>
        Assert.NotNull(SessionJsonText.Parse(text));

    /// <summary>空白集合只有四个字符 —— 这是本批最容易被"想当然"写错的一条。</summary>
    [Theory]
    [InlineData("\u00a0{}")]
    [InlineData("\ufeff{}")]
    [InlineData("\u2028{}")]
    [InlineData("\u3000{}")]
    [InlineData("\u000b{}")]
    [InlineData("\u000c{}")]
    public void RefusesWhitespaceOutsideTheJsonGrammar(string text) =>
        Assert.Throws<SessionFormatException>(() => SessionJsonText.Parse(text));

    /// <summary>数字文法：C# 的数字解析会放过一半，<c>JSON.parse</c> 一条都不放。</summary>
    [Theory]
    [InlineData("01")]
    [InlineData("+1")]
    [InlineData(".5")]
    [InlineData("1.")]
    [InlineData("0x10")]
    [InlineData("Infinity")]
    [InlineData("NaN")]
    [InlineData("1e")]
    [InlineData("--1")]
    [InlineData("-")]
    public void RefusesNumberFormsOutsideTheJsonGrammar(string text) =>
        Assert.Throws<SessionFormatException>(() => SessionJsonText.Parse(text));

    [Theory]
    [InlineData("\"\\x41\"")]
    [InlineData("\"a\u0001b\"")]
    [InlineData("\"abc")]
    [InlineData("\"\\u12\"")]
    [InlineData("{\"a\" 1}")]
    [InlineData("[1,2,]")]
    [InlineData("{\"a\":1,}")]
    public void RefusesMalformedStringsAndSeparators(string text) =>
        Assert.Throws<SessionFormatException>(() => SessionJsonText.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{} x")]
    [InlineData("{} {}")]
    [InlineData("nul")]
    [InlineData("tru")]
    public void RefusesEmptyDocumentsAndTrailingContent(string text) =>
        Assert.Throws<SessionFormatException>(() => SessionJsonText.Parse(text));

    /// <summary>重复键：后到者赢，但**位置**留在首次出现处（JS 赋值语义）。</summary>
    [Fact]
    public void DuplicateMembersKeepTheFirstPositionAndTheLastValue()
    {
        var parsed = Assert.IsType<SessionJsonObject>(SessionJsonText.Parse("{\"a\":1,\"b\":2,\"a\":3}"));

        Assert.Equal(["a", "b"], parsed.Entries.Select(entry => entry.Key));
        Assert.Equal(3d, Assert.IsType<SessionJsonNumber>(parsed.Get("a")).Value);
        Assert.Equal("{\"a\":3,\"b\":2}", SessionJsonText.Render(parsed));
    }

    /// <summary>溢出/负零在**值模型**那一层被拒 —— 与写出去的时候拒的是同一条判据。</summary>
    [Fact]
    public void NonFiniteAndNegativeZeroFailTheValueModel()
    {
        Assert.Contains(
            "non-finite",
            Assert.Throws<SessionFormatException>(() => SessionJsonText.Parse("1e999")).Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "negative zero",
            Assert.Throws<SessionFormatException>(() => SessionJsonText.Parse("-0")).Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "negative zero",
            Assert.Throws<SessionFormatException>(() => SessionJsonText.Parse("[-0.0]")).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void UnderflowCollapsesToZero()
    {
        var parsed = Assert.IsType<SessionJsonNumber>(SessionJsonText.Parse("1e-999"));

        Assert.Equal(0d, parsed.Value);
        Assert.Equal("0", SessionJsonText.Render(parsed));
    }

    /// <summary>深嵌套：两个方向都必须是迭代的，否则这里不是红而是**栈溢出杀进程**。</summary>
    [Fact]
    public void DeepNestingIsParsedAndRenderedWithoutRecursion()
    {
        const int Depth = 50_000;
        var text = new string('[', Depth) + "1" + new string(']', Depth);

        Assert.Equal(text, SessionJsonText.Render(SessionJsonText.Parse(text)));
    }

    /// <summary>坏 UTF-8 走替换，不抛 —— 与 <c>buffer.toString('utf8')</c> 一致。</summary>
    [Fact]
    public void InvalidUtf8IsReplacedRatherThanRefused()
    {
        byte[] bytes = [0x22, (byte)'a', 0xff, 0x22];
        var parsed = Assert.IsType<SessionJsonString>(SessionJsonText.Parse(bytes));

        Assert.Equal("a\ufffd", parsed.Value);
        Assert.Equal("\"a\ufffd\"", SessionJsonText.Render(parsed));
    }

    /// <summary>数字往返：渲染出来的文本必须能解析回**同一个** double（不是"看起来一样"）。</summary>
    [Fact]
    public void NumbersRoundTripThroughTheirRenderedText()
    {
        double[] values =
        [
            1, -1, 0.1, 1.0 / 3, 1e21, 1e-7, 5e-324, double.MaxValue, double.Epsilon,
            9007199254740992, 1234567890123456789, 1234.5678e-10, -1.7976931348623157e308,
        ];

        foreach (var value in values)
        {
            var text = SessionJsonText.Render(SessionJsonNumber.Of(value));
            var parsed = Assert.IsType<SessionJsonNumber>(SessionJsonText.Parse(text));

            Assert.Equal(value, parsed.Value);
        }
    }

    [Fact]
    public void ByteAndTextOverloadsAgree()
    {
        const string Text = "{\"a\":[1,\"\\u4e2d\",null],\"b\":{}}";

        Assert.Equal(
            SessionJsonText.Render(SessionJsonText.Parse(Text)),
            SessionJsonText.Render(SessionJsonText.Parse(Encoding.UTF8.GetBytes(Text))));
    }
}
