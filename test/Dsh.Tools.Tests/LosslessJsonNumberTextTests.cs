using System.Text;

namespace Dsh.Tools.Tests;

/// <summary>
/// 无损 JSON 数字的 JS <c>String(number)</c>／<c>JSON.stringify(number)</c> 文本口径判据
/// （上游 <c>ptc-runtime-node/src/output-json.ts</c> 的 <c>String(current)</c>、
/// <c>json-wire.ts</c>、<c>output-json.spec.ts:33</c> 与 <c>bootstrap.spec.ts:68</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 期望逐字抄 Node 实测。</b> 十进制最短往返 digits 的指数 <c>n</c>：
/// <c>-6 &lt; n ≤ 21</c> 用定点，否则用小写 <c>e±</c> 且指数无前导零；
/// 与 .NET <c>"R"</c> 的大写 <c>E±</c>／补零指数和指数阈值不同。
/// </remarks>
public sealed class LosslessJsonNumberTextTests
{
    [Theory]
    [InlineData(0.0, "0")]
    [InlineData(1.5, "1.5")]
    [InlineData(100.0, "100")]
    [InlineData(0.00001, "0.00001")]
    [InlineData(1e20, "100000000000000000000")]
    [InlineData(1e21, "1e+21")]
    [InlineData(1e-6, "0.000001")]
    [InlineData(1e-7, "1e-7")]
    [InlineData(1.5e-7, "1.5e-7")]
    [InlineData(-1e21, "-1e+21")]
    [InlineData(-1e-7, "-1e-7")]
    [InlineData(5e-324, "5e-324")]
    [InlineData(1.7976931348623157e308, "1.7976931348623157e+308")]
    [InlineData(9007199254740992.0, "9007199254740992")]
    [InlineData(1.0000000000000002, "1.0000000000000002")]
    [InlineData(1.2345678901234567e21, "1.2345678901234568e+21")]
    public void T3014FormatsFiniteNumbersAsJsStringDoes(double value, string expected)
    {
        Assert.Equal(expected, LosslessJsonNumber.Text(value));
        Assert.Equal(Encoding.UTF8.GetBytes(expected), PtcJsonValueBytes.Serialize(new PtcJsonNumber(value)));
    }

    [Theory]
    [InlineData(1e20, 21)]
    [InlineData(1e21, 5)]
    [InlineData(1e-6, 8)]
    [InlineData(1e-7, 4)]
    public void T3015MetersExactJsNumberBytesAtAndBelowCap(double value, int expectedBytes)
    {
        var number = new PtcJsonNumber(value);
        Assert.Equal(expectedBytes, JsonByteMeter.ValueBytesUpTo(number, expectedBytes));
        Assert.Null(JsonByteMeter.ValueBytesUpTo(number, expectedBytes - 1));
        Assert.Equal(expectedBytes, PtcJsonValueBytes.Serialize(number).Length);
    }

    [Fact]
    public void T3016SerializesAndMetersNestedNumbersWithJsThreshold()
    {
        var value = new PtcJsonObject(new Dictionary<string, PtcJsonValue>
        {
            ["big"] = new PtcJsonNumber(1e21),
            ["small"] = new PtcJsonNumber(-1e-7),
            ["boundary"] = new PtcJsonNumber(1e-6),
        });
        const string expected = "{\"big\":1e+21,\"small\":-1e-7,\"boundary\":0.000001}";
        var bytes = Encoding.UTF8.GetByteCount(expected);

        Assert.Equal(expected, Encoding.UTF8.GetString(PtcJsonValueBytes.Serialize(value)));
        Assert.Equal(bytes, JsonByteMeter.ValueBytesUpTo(value, bytes));
        Assert.Null(JsonByteMeter.ValueBytesUpTo(value, bytes - 1));
    }

    [Theory]
    [InlineData(1e21)]
    [InlineData(-1e-7)]
    [InlineData(5e-324)]
    public void T3017WireRoundTripPreservesExtremeFiniteNumbers(double value)
    {
        var wire = PtcJsonWireCodec.Encode(new PtcJsonNumber(value));
        var decoded = Assert.IsType<PtcJsonNumber>(PtcJsonWireCodec.DecodeTokens(wire));

        Assert.Equal(value, decoded.Value);
        Assert.Equal(LosslessJsonNumber.Text(value), LosslessJsonNumber.Text(decoded.Value));
    }
}
