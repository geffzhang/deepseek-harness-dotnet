namespace Dsh.Session.Json.Tests;

using System.Text.Json;
using Dsh.Session.Format;

/// <summary>CLR 值 → 值模型：能装什么、不能装什么，以及"不能装时抛"这条 fail-closed 方向。</summary>
/// <remarks>
/// 判据来自上游 <c>walkJsonValue</c>（<c>isJsonValue</c> / <c>snapshotJsonValue</c>）：
/// 非有限浮点、<c>-0</c>、非安全整数、环、非普通对象一律**拒绝**。
/// 这与 <c>Dsh.Ai.ContainerJson</c>（出站请求那条路把 NaN 写成 null）刻意不同，两处都对。
/// </remarks>
public sealed class ClrJsonTests
{
    [Fact]
    public void PrimitivesRoundToTheirJsonValues()
    {
        Assert.Equal("null", Render(null));
        Assert.Equal("true", Render(true));
        Assert.Equal("\"s\"", Render("s"));
        Assert.Equal("1", Render(1));
        Assert.Equal("1", Render(1L));
        Assert.Equal("1.5", Render(1.5));
        Assert.Equal("[]", Render(Array.Empty<object?>()));
        Assert.Equal("[1,null,\"x\"]", Render(new object?[] { 1, null, "x" }));
    }

    [Fact]
    public void NestedDictionariesKeepInsertionOrder()
    {
        var value = new Dictionary<string, object?>
        {
            ["b"] = 2,
            ["a"] = new Dictionary<string, object?> { ["deep"] = true },
        };

        Assert.Equal("{\"b\":2,\"a\":{\"deep\":true}}", Render(value));
    }

    [Fact]
    public void JsonElementsAreConvertedNotReEmbedded()
    {
        using var document = JsonDocument.Parse("{\"n\":1,\"a\":[true,\"s\",null]}");

        Assert.Equal(
            "{\"n\":1,\"a\":[true,\"s\",null]}",
            Render(document.RootElement));
    }

    [Fact]
    public void AlreadyTypedValuesPassThrough()
    {
        var value = SessionJson.Object(("k", new SessionJsonString("v")));

        Assert.Same(value, ClrJson.ToJson(value));
    }

    [Fact]
    public void NonFiniteNumbersAreRefused()
    {
        // 落盘是事实来源：JSON.stringify(NaN) 会变成 null，也就是"悄悄换了个值"。
        Assert.Throws<SessionFormatException>(() => Render(double.NaN));
        Assert.Throws<SessionFormatException>(() => Render(double.PositiveInfinity));
        Assert.Throws<SessionFormatException>(() => Render(double.NegativeInfinity));
        Assert.Throws<SessionFormatException>(() => Render(float.NaN));
    }

    [Fact]
    public void NegativeZeroIsRefused()
    {
        // JSON 文本里 -0 与 0 是同一个字节，但它们不是同一个值（Object.is 判得出）。
        Assert.Throws<SessionFormatException>(() => Render(-0.0));
        Assert.Equal("0", Render(0.0));
    }

    [Fact]
    public void IntegersBeyondTheSafeRangeAreRefused()
    {
        Assert.Throws<SessionFormatException>(() => Render((1L << 53) + 1));
        Assert.Throws<SessionFormatException>(() => Render(ulong.MaxValue));
        Assert.Equal("9007199254740991", Render((1L << 53) - 1));
    }

    [Fact]
    public void DecimalIsRefusedBecauseItHasNoLosslessDoubleCounterpart()
    {
        Assert.Throws<SessionFormatException>(() => Render(0.1m));
    }

    [Fact]
    public void OpaqueTypesAreRefused()
    {
        Assert.Throws<SessionFormatException>(() => Render(new object()));
        Assert.Throws<SessionFormatException>(() => Render(Guid.Empty));
    }

    [Fact]
    public void CyclesAreRefusedRatherThanOverflowingTheStack()
    {
        var map = new Dictionary<string, object?>();
        map["self"] = map;

        Assert.Throws<SessionFormatException>(() => Render(map));
    }

    [Fact]
    public void DepthLimitIsEnforced()
    {
        object? value = "leaf";
        for (var index = 0; index < 70; index++)
        {
            value = new Dictionary<string, object?> { ["n"] = value };
        }

        Assert.Throws<SessionFormatException>(() => Render(value));
    }

    private static string Render(object? value) =>
        SessionJsonText.Render(ClrJson.ToJson(value));
}
