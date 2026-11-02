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

    /// <summary>同一棵子树出现在两个位置不是环（环判据只对**当前路径**生效）。</summary>
    /// <remarks>
    /// <b>这条与 <see cref="CyclesAreRefusedRatherThanOverflowingTheStack"/> 是一对。</b>
    /// 显式栈的实现里两者只差一步"容器装配完就退出祖先集合"；少那一步，第二个引用会被
    /// 当成环，而把 <c>ancestors.Remove</c> 整个删掉之后——**除这条以外没有判据会红**。
    /// </remarks>
    [Fact]
    public void SharedSubtreesAreConvertedRatherThanTreatedAsCycles()
    {
        var shared = new Dictionary<string, object?>(StringComparer.Ordinal) { ["leaf"] = "v" };
        var value = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["left"] = shared,
            ["right"] = shared,
        };

        Assert.Equal("{\"left\":{\"leaf\":\"v\"},\"right\":{\"leaf\":\"v\"}}", Render(value));
    }

    /// <summary>上游 <c>walkJsonValue</c> 没有深度上限；5,000 层的合法树必须转换得出来。</summary>
    /// <remarks>
    /// <b>这条判据此前判的是反的。</b> 它原先叫 <c>DepthLimitIsEnforced</c>，构造 70 层就断言抛——
    /// 也就是把本仓自己发明的 64 层上限当成了规则。上游的 <c>walkJsonValue</c> 走显式任务栈，
    /// 深度的代价是堆上的任务数，不是调用栈的帧数，所以它根本没有上限；而那个上限的代价是
    /// **一个 5,000 层的合法工具参数被拒**，拒绝文案还只说"不是无损 JSON"（§224）。
    /// </remarks>
    [Fact]
    public void DeeplyNestedTreesAreConvertedWithoutADepthLimit()
    {
        var converted = ClrJson.ToJson(Nested(5_000, "leaf"));

        var depth = 0;
        var cursor = converted;
        while (cursor is SessionJsonObject map)
        {
            depth++;
            cursor = map.Get("n");
        }

        Assert.Equal(5_000, depth);
        Assert.Equal("leaf", Assert.IsType<SessionJsonString>(cursor).Value);
    }

    /// <summary>深树过一趟文本往返仍然是同一棵（写出去与读回来都不靠调用栈）。</summary>
    /// <remarks>
    /// <b>为什么往返也要判。</b> 转换只是这条路上的第一段：<c>SessionJsonText</c> 的渲染与解析
    /// 各是一段独立实现，任何一段退回递归都会让"日志写得出来、读不回来"。
    /// 三段一起走通才算"落得下去"。
    /// </remarks>
    [Fact]
    public void DeeplyNestedTreesSurviveTheTextRoundTrip()
    {
        var text = SessionJsonText.Render(ClrJson.ToJson(Nested(5_000, "leaf")));
        var parsed = SessionJsonText.Parse(text);

        var depth = 0;
        var cursor = parsed;
        while (cursor is SessionJsonObject map)
        {
            depth++;
            cursor = map.Get("n");
        }

        Assert.Equal(5_000, depth);
        Assert.Equal("leaf", Assert.IsType<SessionJsonString>(cursor).Value);
    }

    private static Dictionary<string, object?> Nested(int depth, object? leaf)
    {
        object? value = leaf;
        for (var index = 0; index < depth; index++)
        {
            value = new Dictionary<string, object?>(StringComparer.Ordinal) { ["n"] = value };
        }

        return (Dictionary<string, object?>)value!;
    }

    private static string Render(object? value) =>
        SessionJsonText.Render(ClrJson.ToJson(value));
}
