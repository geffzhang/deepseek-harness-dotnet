namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Xunit;

/// <summary>夹具里那台小 JSON 解析器的自证（不是上游用例，是本仓的前置条件）。</summary>
/// <remarks>
/// <para>
/// <b>这一代的上游用例几乎每一条都是"一份 JSON 字面量进、一份 JSON 字面量出"。</b>
/// 本仓没有 <c>JSON.parse</c> 的对等物（落盘读取器要到 B3.1h），而把上百份字面量手写成
/// 构造器调用最贵的代价不是长度，是**转写错误**——"测试错、实现对"正是这个移植里
/// 出现最多的一类返工。于是夹具自带一台极小解析器，它必须先被证明可用。
/// </para>
/// <para>
/// <b>自证分两档，因为"往返"有两种。</b> 规范的 JSON 文本应当**逐字**回来；
/// 而 <c>\/</c> 与 <c>\uXXXX</c> 这两种写法渲染器不产生（它只输出
/// <c>\" \\ \b \f \n \r \t</c> 与非转义字符），所以它们只能比**值**，不能比文本。
/// 把这两档混成一条，结果是测试对渲染器的实现细节敏感——那不是被测对象。
/// </para>
/// </remarks>
public sealed class FixtureTests
{
    [Theory]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("2.5")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("[1,2,3]")]
    [InlineData("""{"a":1}""")]
    [InlineData("""{"a":[1,2,3],"b":{"c":true,"d":false,"e":null}}""")]
    [InlineData("""{"escaped":"q\"q \\ b\b f\f n\n r\r t\t"}""")]
    [InlineData("""{"deep":[[[{"x":[null]}]]]}""")]
    public void RoundTripsCanonicalJsonTextExactly(string text)
    {
        Assert.Equal(text, SessionJsonText.Render(V4.J(text)));

        // 再走一遍：解析 → 渲染 → 解析 → 渲染，稳定。
        Assert.Equal(text, SessionJsonText.Render(V4.J(SessionJsonText.Render(V4.J(text)))));
    }

    [Fact]
    public void NormalizesEscapesTheRendererNeverEmits()
    {
        // `\/` 与 `\uXXXX` 都能读，但渲染器只输出最朴素的形式——所以这里比的是值。
        Assert.Equal("/", ((SessionJsonString)V4.J("\"\\/\"")).Value);
        Assert.Equal("é中", ((SessionJsonString)V4.J("\"\\u00e9\\u4e2d\"")).Value);
        Assert.Equal("é中", SessionJsonText.Render(V4.J("\"\\u00e9\\u4e2d\""))[1..^1]);
    }

    [Fact]
    public void ReadsExponentsNegativeFractionsAndBareIntegersAsNumbers()
    {
        var value = (SessionJsonArray)V4.J("[1e3,1.5e-3,0,-0.25,42]");

        Assert.Equal(1000d, ((SessionJsonNumber)value.Items[0]).Value);
        Assert.Equal(0.0015d, ((SessionJsonNumber)value.Items[1]).Value);
        Assert.Equal(0d, ((SessionJsonNumber)value.Items[2]).Value);
        Assert.Equal(-0.25d, ((SessionJsonNumber)value.Items[3]).Value);
        Assert.Equal(42d, ((SessionJsonNumber)value.Items[4]).Value);
    }

    [Fact]
    public void RefusesNegativeZeroAtConstructionRatherThanAtRenderTime()
    {
        // `JSON.parse('-0')` 在 JS 里得到的是 -0，一个合法但会丢符号的值。本仓在**构造期**
        // 就拒它（`C123`）：JSON 文本 `-0` 与 `0` 在这里没有区分的余地。这是第三次被 `-0` 咬——
        // 前两次分别在 `SessionSeq` 与头校验上，所以这条单独立一个用例，别让它再藏在数字用例里。
        var rejected = Assert.ThrowsAny<Exception>(() => V4.J("[-0]"));
        Assert.Contains("negative zero", rejected.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsAnEventEnvelopeExactlyAsWritten()
    {
        // 事件是按写者键序造出来的：`type, seq, time, data`，再追加信封字段。
        var @event = V4.E("""{"type":"turn/start","seq":3,"time":4,"data":{"turn":1},"ignorable":true}""");

        Assert.Equal("turn/start", @event.Type);
        Assert.Equal(3, @event.Seq);
        Assert.Equal(4, @event.Time);
        Assert.True(@event.Get("data")!.DeepEquals(V4.O("""{"turn":1}""")));
        Assert.Same(SessionJsonBoolean.True, @event.Get("ignorable"));
    }

    [Fact]
    public void RefusesTrailingInputRatherThanSilentlyTruncating()
    {
        // 少关一层括号、多写一段尾巴，都必须炸——静默截断会让期望值看起来"对上了"。
        Assert.ThrowsAny<FormatException>(() => V4.J("""{"a":1} {}"""));
        Assert.ThrowsAny<FormatException>(() => V4.J("""{"a":1"""));
        Assert.ThrowsAny<FormatException>(() => V4.J("""{"a":}"""));
        Assert.ThrowsAny<FormatException>(() => V4.J("""{"a" 1}"""));
        Assert.ThrowsAny<FormatException>(() => V4.J("\"\\q\""));
    }
}
