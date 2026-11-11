namespace Dsh.Session.Json.Tests;

using Dsh.Session.Format;

/// <summary>
/// §363：读一侧 <c>SessionJsonRead.ToClr</c> 与写一侧 <c>ClrJson.ToJson</c> 一样不设深度上限。
/// </summary>
/// <remarks>
/// <para>
/// <b>旧版是递归的。</b> <c>JsonObjectMap</c> 在构造里对每个键调 <c>ToClr</c>，
/// <c>ToClrList</c> 对每个元素调 <c>ToClr</c>；于是 5,000 层的合法
/// <c>replayState.response</c> 在 §362 的真入口探针里直接
/// <c>StackOverflowException</c>（进程级、不可捕获）。写一侧早在 §224 就改成了
/// 显式栈，读一侧滞后到本片才补齐 —— 与上游 <c>JSON.parse</c> 只受内存限制同形。
/// </para>
/// <para>
/// <b>两条按容器支拆开。</b> 对象走 <c>JsonObjectMap</c>、数组走 <c>List&lt;object?&gt;</c>，
/// 是两条独立的递归旧路径，各要一条判据；都过一趟文本往返
/// （<see cref="SessionJsonText.Render"/> → <see cref="SessionJsonText.Parse"/>），
/// 贴住「日志写得出来也要读得回来」。
/// </para>
/// </remarks>
public sealed class ClrJsonReadTests
{
    /// <summary>5,000 层对象树读回 CLR 后仍能逐层下钻到叶子。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public void AFiveThousandLevelObjectIsReadBackIntoAClrTree()
    {
        var clr = RoundTrip(NestedObject(5_000, "leaf"));

        var depth = 0;
        object? cursor = clr;
        while (cursor is IReadOnlyDictionary<string, object?> map)
        {
            depth++;
            cursor = map["n"];
        }

        Assert.Equal(5_000, depth);
        Assert.Equal("leaf", cursor);

        // 正对照：浅树也逐字读回（不是把整条转换废成恒值）。
        var first = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            RoundTrip(NestedObject(2, "leaf")));
        var second = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(first["n"]);
        Assert.Equal("leaf", second["n"]);
    }

    /// <summary>5,000 层数组树读回 CLR 后仍能逐层下钻到叶子（数组支独立）。</summary>
    /// <returns>判据的完成。</returns>
    [Fact]
    public void AFiveThousandLevelArrayIsReadBackIntoAClrTree()
    {
        var clr = RoundTrip(NestedArray(5_000, "leaf"));

        var depth = 0;
        object? cursor = clr;
        while (cursor is IReadOnlyList<object?> list)
        {
            depth++;
            cursor = list[0];
        }

        Assert.Equal(5_000, depth);
        Assert.Equal("leaf", cursor);

        // 正对照：浅数组同样逐字读回。
        var outer = Assert.IsAssignableFrom<IReadOnlyList<object?>>(
            RoundTrip(NestedArray(2, "leaf")));
        var inner = Assert.IsAssignableFrom<IReadOnlyList<object?>>(outer[0]);
        Assert.Equal("leaf", inner[0]);
    }

    /// <summary>深层标量仍按值域分流，深对象的键序仍是写入顺序。</summary>
    /// <returns>判据的完成。</returns>
    /// <remarks>
    /// 只判「能下钻 5,000 层」时，"容器全压平成 null"也绿；这一支在最深处放一个
    /// 混合对象，钉住 <c>long</c>／<c>double</c>／字符串／布尔／JSON null 各自就位，
    /// 以及 <see cref="SessionJsonRead.JsonObjectMap"/> 的 <c>Keys</c> 保序。
    /// </remarks>
    [Fact]
    public void ADeepLeafKeepsScalarShapesAndKeyOrder()
    {
        var leaf = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["long"] = 7L,
            ["double"] = 1.5d,
            ["text"] = "x",
            ["flag"] = true,
            ["nothing"] = null,
        };
        var clr = RoundTrip(NestedObject(256, leaf));

        var depth = 0;
        object? cursor = clr;
        while (cursor is IReadOnlyDictionary<string, object?> map && map.ContainsKey("n"))
        {
            depth++;
            cursor = map["n"];
        }

        Assert.Equal(256, depth);
        var deep = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(cursor);
        Assert.Equal(["long", "double", "text", "flag", "nothing"], deep.Keys);
        Assert.Equal(7L, deep["long"]);
        Assert.Equal(1.5d, deep["double"]);
        Assert.Equal("x", deep["text"]);
        Assert.Equal(true, deep["flag"]);
        Assert.Null(deep["nothing"]);

        // 正对照：同一个混合对象放在浅处，形状逐字相同。
        var shallow = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(RoundTrip(leaf));
        Assert.Equal(deep.Keys, shallow.Keys);
        Assert.Equal(deep["long"], shallow["long"]);
        Assert.Equal(deep["double"], shallow["double"]);
    }

    private static object? RoundTrip(object? value) =>
        SessionJsonRead.ToClr(SessionJsonText.Parse(SessionJsonText.Render(ClrJson.ToJson(value))));

    private static Dictionary<string, object?> NestedObject(int depth, object? leaf)
    {
        object? value = leaf;
        for (var index = 0; index < depth; index++)
        {
            value = new Dictionary<string, object?>(StringComparer.Ordinal) { ["n"] = value };
        }

        return (Dictionary<string, object?>)value!;
    }

    private static List<object?> NestedArray(int depth, object? leaf)
    {
        object? value = leaf;
        for (var index = 0; index < depth; index++)
        {
            value = new List<object?> { value };
        }

        return (List<object?>)value!;
    }
}
