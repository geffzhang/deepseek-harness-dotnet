namespace Dsh.TestSupport.Tests.Json;

using Dsh.TestSupport.Json;

/// <summary>
/// <c>JSON.parse</c> / <c>JSON.stringify</c> 的等价性。
/// </summary>
/// <remarks>
/// 这一组测试守着归一化的**底座**：只要解析→序列化不能逐字节还原，上层任何"逐字节比对"
/// 的断言都会变成噪声源，而且极难定位。所以宁可在这里多花几条用例。
/// </remarks>
public sealed class JsonRoundTripTests
{
    [Fact]
    public void ToCompactJson_WhenGivenEveryGoldenLine_ShouldReproduceItByteForByte()
    {
        var failures = new List<string>();

        foreach (var relativePath in GoldenFixtures.All())
        {
            var text = GoldenFixtures.Read(relativePath);
            var lines = text.Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                if (line.Trim().Length == 0)
                {
                    continue;
                }

                string reproduced;
                try
                {
                    reproduced = JsonValue.Parse(line).ToCompactJson();
                }
                catch (JsonParseException error)
                {
                    failures.Add($"{relativePath}:{index + 1} parse failed: {error.Message}");
                    continue;
                }

                if (!string.Equals(line, reproduced, StringComparison.Ordinal))
                {
                    failures.Add(
                        $"{relativePath}:{index + 1} round-trip mismatch\n"
                        + $"    source  : {line}\n"
                        + $"    produced: {reproduced}");
                }
            }
        }

        Assert.Empty(failures);
    }

    [Fact]
    public void Parse_WhenObjectRepeatsKey_ShouldKeepFirstPositionAndLastValue()
    {
        // V8：{a:1,b:2,a:3} → {a:3,b:2}。键留在首次出现的位置，值取最后一次。
        var value = JsonValue.Parse("""{"a":1,"b":2,"a":3}""");

        Assert.Equal("""{"a":3,"b":2}""", value.ToCompactJson());
    }

    [Fact]
    public void Parse_WhenNumberUsesExponentSpelling_ShouldPreserveRawText()
    {
        // 刻意偏差 N012：不经 double 往返，所以 1e3 不会变成 1000。
        var value = JsonValue.Parse("""{"n":1e3,"m":-0,"k":1.50}""");

        Assert.Equal("""{"n":1e3,"m":-0,"k":1.50}""", value.ToCompactJson());
    }

    [Fact]
    public void Parse_WhenNumberExceedsSafeInteger_ShouldNotTruncate()
    {
        // JS 的 JSON.parse 会把它变成 12345678901234567000。我们不复制这个损失。
        const string Source = """{"n":12345678901234567890}""";

        Assert.Equal(Source, JsonValue.Parse(Source).ToCompactJson());
    }

    [Fact]
    public void ToCompactJson_WhenStringHasControlAndSurrogateCharacters_ShouldEscapeLikeStringify()
    {
        var value = new JsonObject()
            .Set("esc", new JsonString("\"\\\b\f\n\r\t"))
            .Set("ctrl", new JsonString("\u0001"))
            .Set("del", new JsonString("\u007f"))
            .Set("cjk", new JsonString("中文"))
            .Set("pair", new JsonString("\ud83d\ude00"))
            .Set("lone", new JsonString("\ud800"));

        // 逐段拼而不是写一整行字面量：每一段都在说明一条规则，读的人不必数字符。
        var expected = "{\"esc\":\"\\\"\\\\\\b\\f\\n\\r\\t\","
                       + "\"ctrl\":\"\\u0001\","      // < 0x20 → \u00XX
                       + "\"del\":\"\u007f\","        // 0x7f **不**转义（JSON.stringify 也不转）
                       + "\"cjk\":\"中文\","           // 非 ASCII 原样输出
                       + "\"pair\":\"\ud83d\ude00\"," // 合法代理对原样输出
                       + "\"lone\":\"\\ud800\"}";     // 落单代理项按 ES2019 转义

        Assert.Equal(expected, value.ToCompactJson());
    }

    [Theory]
    [InlineData("""{"a":1,}""")]
    [InlineData("""{"a":1} extra""")]
    [InlineData("{'a':1}")]
    [InlineData("""{"a":01}""")]
    [InlineData("""{"a":NaN}""")]
    [InlineData("""{"a":1 /* c */}""")]
    [InlineData("""{"a":"\x41"}""")]
    [InlineData("""{"a":1""")]
    public void Parse_WhenInputIsNotStrictJson_ShouldThrow(string source)
    {
        // 严格性是刻意的：normalizeStdout 拿"非法 JSON 抛异常"当协议 stdout 纯净性检查。
        Assert.Throws<JsonParseException>(() => JsonValue.Parse(source));
    }

    [Fact]
    public void Parse_WhenInputSpansLines_ShouldReportLineNumberOfFailure()
    {
        var error = Assert.Throws<JsonParseException>(() => JsonValue.Parse("{\n  \"a\": 1,\n  \"b\":\n}"));

        Assert.Equal("Unexpected token '}' in JSON (line 4)", error.Message);
        Assert.Equal(4, error.LineNumber);
    }
}
