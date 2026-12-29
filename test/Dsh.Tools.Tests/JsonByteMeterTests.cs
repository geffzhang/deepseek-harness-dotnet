namespace Dsh.Tools.Tests;

/// <summary>
/// JSON  serialization 字节计量判据（上游
/// <c>ptc-runtime-node/tests/output-json.spec.ts</c> 前 5 条；第 6 条 intrinsics
/// 防全局篡改是 JS 特有、C# 无可观察对应，不落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 期望逐字抄上游。</b> 转义字节按 JS <c>JSON.stringify</c> 计，不是 C# 序列化：
/// 引号/反斜杠/常见控制字符 2 字节、其他控制字符与孤立代理 6 字节、代理对 4 字节。
/// </remarks>
public sealed class JsonByteMeterTests
{
    [Fact]
    public void FitsAStringWholeAndRejectsBudgetsWithoutJsonQuotes()
    {
        Assert.Equal("fits", JsonByteMeter.TruncateStringBytes("fits", 6));
        Assert.Equal(string.Empty, JsonByteMeter.TruncateStringBytes("x", 1));
        Assert.Equal(6, JsonByteMeter.StringBytesUpTo("fits", 6));
        Assert.Null(JsonByteMeter.StringBytesUpTo("fits", 5));
    }

    [Fact]
    public void AccountsEveryEscapeAndCutsOnlyBetweenCompleteCodePoints()
    {
        // 上游：'"\\\b\t\n\f\r\u0000😀\ud800€a'，budget = JSON.stringify(prefix) 的 UTF-8 字节 = 36。
        var prefix = "\"\\\b\t\n\f\r\0😀\ud800€a";
        Assert.Equal(36, JsonByteMeter.StringBytesUpTo(prefix, 36));

        var text = prefix + "z";
        Assert.Equal(prefix, JsonByteMeter.TruncateStringBytes(text, 36));
        Assert.Equal(36, JsonByteMeter.StringBytesUpTo(JsonByteMeter.TruncateStringBytes(text, 36), 36));
    }

    [Fact]
    public void BoundsHostileStringsWithoutMaterializingTheEscapedForm()
    {
        var quotes = new string('"', 10_000);
        Assert.Null(JsonByteMeter.StringBytesUpTo(quotes, 32));
        Assert.Equal(new string('"', 15), JsonByteMeter.TruncateStringBytes(quotes, 32));
    }

    [Fact]
    public void T3004RejectsNegativeZeroAndSerializesZeroAsJsDoes()
    {
        // 上游 output-json.ts 以 String(number) 计字节，且 lossless JSON 不接受 -0。
        Assert.Null(JsonByteMeter.ValueBytesUpTo(new PtcJsonNumber(-0.0), 16));
        Assert.Equal(1, JsonByteMeter.ValueBytesUpTo(new PtcJsonNumber(0.0), 1));
        Assert.Equal("0", System.Text.Encoding.UTF8.GetString(PtcJsonValueBytes.Serialize(new PtcJsonNumber(-0.0))));
        Assert.Equal("0", System.Text.Encoding.UTF8.GetString(PtcJsonValueBytes.Serialize(new PtcJsonNumber(0.0))));
    }

    private static PtcJsonValue Sample() => new PtcJsonObject(new Dictionary<string, PtcJsonValue>
    {
        ["empty"] = new PtcJsonObject(new Dictionary<string, PtcJsonValue>()),
        ["nil"] = new PtcJsonNull(),
        ["yes"] = new PtcJsonBool(true),
        ["no"] = new PtcJsonBool(false),
        ["number"] = new PtcJsonNumber(1.5),
        ["text"] = new PtcJsonString("\"\n😀"),
        ["array"] = new PtcJsonArray([new PtcJsonNumber(1), new PtcJsonString("x")]),
    });

    [Fact]
    public void MatchesJsonSerializationForEveryBranchAndStopsAtTheCap()
    {
        // 手工推导：{"empty":{},"nil":null,"yes":true,"no":false,"number":1.5,"text":"\"\n😀","array":[1,"x"]}
        // 用 System.Text.Json 只作本判据的 oracle（非生产路径），键序与构造顺序一致。
        var bytes = System.Text.Encoding.UTF8.GetByteCount(
            "{\"empty\":{},\"nil\":null,\"yes\":true,\"no\":false,\"number\":1.5,\"text\":\"\\\"\\n😀\",\"array\":[1,\"x\"]}");
        Assert.Equal(bytes, JsonByteMeter.ValueBytesUpTo(Sample(), bytes));
        Assert.Null(JsonByteMeter.ValueBytesUpTo(Sample(), bytes - 1));
    }

    [Fact]
    public void StopsAtEveryStructuralCapBoundary()
    {
        Assert.Null(JsonByteMeter.ValueBytesUpTo(new PtcJsonObject(new Dictionary<string, PtcJsonValue>()), 1));
        Assert.Null(JsonByteMeter.ValueBytesUpTo(new PtcJsonArray([]), 1));
        Assert.Equal(2, JsonByteMeter.ValueBytesUpTo(new PtcJsonArray([]), 2));
        Assert.Null(JsonByteMeter.ValueBytesUpTo(new PtcJsonNull(), 3));
        Assert.Null(JsonByteMeter.ValueBytesUpTo(new PtcJsonNumber(10), 1));
        Assert.Null(JsonByteMeter.ValueBytesUpTo(new PtcJsonBool(false), 4));
        Assert.Null(JsonByteMeter.ValueBytesUpTo(new PtcJsonArray([new PtcJsonNull()]), 5));
        Assert.Null(JsonByteMeter.ValueBytesUpTo(
            new PtcJsonArray([new PtcJsonNumber(0), new PtcJsonNumber(0)]), 3));
    }

    [Fact]
    public void MeasuresNestedObjectsAndTheirKeyEscapes()
    {
        var twoNulls = new PtcJsonObject(new Dictionary<string, PtcJsonValue>
        {
            ["a"] = new PtcJsonNull(),
            ["b"] = new PtcJsonNull(),
        });
        Assert.Null(JsonByteMeter.ValueBytesUpTo(twoNulls, 10)); // {"a":null,"b":null} = 19 bytes

        var longKey = new PtcJsonObject(new Dictionary<string, PtcJsonValue>
        {
            ["long"] = new PtcJsonNull(),
        });
        Assert.Null(JsonByteMeter.ValueBytesUpTo(longKey, 2));

        var emptyKey = new PtcJsonObject(new Dictionary<string, PtcJsonValue>
        {
            [""] = new PtcJsonNull(),
        });
        Assert.Null(JsonByteMeter.ValueBytesUpTo(emptyKey, 4));

        var oneNull = new PtcJsonObject(new Dictionary<string, PtcJsonValue>
        {
            ["a"] = new PtcJsonNull(),
        });
        Assert.Null(JsonByteMeter.ValueBytesUpTo(oneNull, 9)); // {"a":null} = 10 bytes
    }

    [Fact]
    public void AnUndefinedValueFailsRatherThanSerializingAsNull()
    {
        var value = new PtcJsonObject(new Dictionary<string, PtcJsonValue>
        {
            ["a"] = new PtcJsonUndefined(),
        });
        Assert.Null(JsonByteMeter.ValueBytesUpTo(value, 100));
    }

    [Fact]
    public void MetersDeeplyNestedArraysWithoutRecursiveStackGrowth()
    {
        PtcJsonValue value = new PtcJsonNull();
        for (var depth = 0; depth < 5_000; depth += 1)
        {
            value = new PtcJsonArray([value]);
        }

        // 5000 层 '[' + 'null'(4) + 5000 层 ']' = 10004
        Assert.Equal(10_004, JsonByteMeter.ValueBytesUpTo(value, 10_004));
        Assert.Null(JsonByteMeter.ValueBytesUpTo(value, 10_003));
    }
}
