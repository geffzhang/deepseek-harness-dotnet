namespace Dsh.Session.Format.Tests;

/// <summary>无损 JSON 值模型 —— 上游 <c>json.spec.ts</c> 的对等物。</summary>
/// <remarks>
/// <para>
/// 上游那 57 行里，**七种"JSON 保不住的值"有六种在本仓根本造不出来**
/// （<c>undefined</c> 成员、稀疏数组、Symbol 键、非枚举属性、挂在数组上的属性、
/// 自定义原型），再加上循环引用，一共七条（`C123`）：值模型是闭的，
/// <see cref="SessionJsonValue"/> 在构造期就已经无损，不存在"造出来之后被遍历发现"的路径。
/// 所以这里只测**还剩下的那一刻**——把 C# 的 <see cref="double"/> 装进值模型时
/// 那三条拒绝，以及被类型吸收之后仍然要成立的性质（分离、重复引用、<c>__proto__</c> 只是普通键）。
/// </para>
/// <para>
/// 另外补了两组上游没有、但本仓多出来的行为：<b>键序</b>（对象是有序的，改一个键不能
/// 把它挪到表尾）与 <b>调试串</b>（数字照 JS 落、转义照 <c>JSON.stringify</c> 落）。
/// </para>
/// </remarks>
public sealed class SessionJsonValueTests
{
    [Fact]
    public void RefusesNumbersThatJsonCannotPreserve()
    {
        Assert.Contains(
            "negative zero",
            Assert.Throws<SessionFormatException>(() => SessionJsonNumber.Of(-0.0)).Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "non-finite",
            Assert.Throws<SessionFormatException>(() => SessionJsonNumber.Of(double.NaN)).Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "non-finite",
            Assert.Throws<SessionFormatException>(() => SessionJsonNumber.Of(double.PositiveInfinity)).Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "non-finite",
            Assert.Throws<SessionFormatException>(() => SessionJsonNumber.Of(double.NegativeInfinity)).Message,
            StringComparison.Ordinal);

        // 正零是合法的，而且与整数 0 是同一个值。
        Assert.True(SessionJsonNumber.Of(0.0).DeepEquals(SessionJsonNumber.Of(0L)));
    }

    [Fact]
    public void RefusesInvalidScalarCoordinatesAndNonObjectHeaders()
    {
        Assert.Contains(
            "non-negative",
            Assert.Throws<SessionFormatException>(
                () => SessionFormatJson.Count(SessionJsonNumber.Of(-1L), "count")).Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "safe integer",
            Assert.Throws<SessionFormatException>(
                () => SessionFormatJson.SafeInteger(SessionJsonNumber.Of(1.5), "integer")).Message,
            StringComparison.Ordinal);

        // 超过 2^53-1 的整数在 double 里不再一一对应，写下去读回来是另一个数。
        Assert.Contains(
            "non-negative safe integer",
            Assert.Throws<SessionFormatException>(
                () => SessionFormatJson.Count(
                    SessionJsonNumber.Of(SessionFormatJson.MaxSafeInteger + 1d),
                    "count")).Message,
            StringComparison.Ordinal);

        Assert.Contains(
            "header",
            Assert.Throws<SessionFormatException>(
                () => SessionFormatJson.InspectVersion(SessionJson.Array())).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesANonObjectOrIncompleteHeader()
    {
        Assert.Contains(
            "must be a JSON object",
            Assert.Throws<SessionFormatException>(
                () => SessionFormatHeader.Snapshot(SessionJson.Null, "payload")).Message,
            StringComparison.Ordinal);

        var incomplete = FormatFixtures.Object(
            ("version", 1),
            ("id", "missing-seeded"),
            ("createdAt", 1),
            ("delegationDepth", 0));
        Assert.Contains(
            "isSeeded",
            Assert.Throws<SessionFormatException>(
                () => SessionFormatHeader.Snapshot(incomplete)).Message,
            StringComparison.Ordinal);

        // 消息里的主语前缀来自调用点，因为 <c>readHeader</c> 的 malformed 分支会把它原样端给用户。
        Assert.StartsWith(
            "format v0 header id must be a string",
            Assert.Throws<SessionFormatException>(
                () => SessionFormatHeader.Snapshot(
                    FormatFixtures.Object(("version", 0)),
                    "format v0 header")).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsRepeatedValuesAndTreatsProtoAsAnOrdinaryKey()
    {
        var shared = FormatFixtures.Object(("value", 1));
        var source = FormatFixtures.Object(
            ("__proto__", FormatFixtures.Object(("safe", true))),
            ("values", SessionJson.Array(shared, shared)));

        Assert.True(source.DeepEquals(source));
        Assert.NotNull(source.Get("__proto__"));
        var values = Assert.IsType<SessionJsonArray>(source.Get("values"));
        Assert.Equal(2, values.Items.Count);
        Assert.Same(values.Items[0], values.Items[1]);
    }

    [Fact]
    public void PreservesKeyOrderAcrossWritesAndTakesTheLastDuplicateInPlace()
    {
        var original = FormatFixtures.Object(("b", 1), ("a", 2));

        var rewritten = original.With("b", 3);

        Assert.Equal(new[] { "b", "a" }, rewritten.Entries.Select(entry => entry.Key));
        Assert.Equal(SessionJsonNumber.Of(3L), rewritten.Get("b"));

        // 追加新键才排到表尾。
        Assert.Equal(new[] { "b", "a", "c" }, rewritten.With("c", 4).Entries.Select(entry => entry.Key));

        // 同一个键出现两次：取后到者，位置留在第一次。
        var duplicated = new SessionJsonObject(
        [
            new KeyValuePair<string, SessionJsonValue>("a", SessionJsonNumber.Of(1L)),
            new KeyValuePair<string, SessionJsonValue>("b", SessionJsonNumber.Of(2L)),
            new KeyValuePair<string, SessionJsonValue>("a", SessionJsonNumber.Of(3L)),
        ]);
        Assert.Equal(new[] { "a", "b" }, duplicated.Entries.Select(entry => entry.Key));
        Assert.Equal(SessionJsonNumber.Of(3L), duplicated.Get("a"));
    }

    [Fact]
    public void ComparesObjectsWithoutLookingAtKeyOrder()
    {
        var left = FormatFixtures.Object(("a", 1), ("b", 2));
        var right = FormatFixtures.Object(("b", 2), ("a", 1));

        Assert.True(left.DeepEquals(right));

        // 相等必须与散列一致：相等而散列不同会让字典/集合静默丢项。
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
        Assert.False(left.DeepEquals(FormatFixtures.Object(("a", 1))));
        Assert.False(left.DeepEquals(FormatFixtures.Object(("a", 1), ("b", 3))));
    }

    [Fact]
    public void RendersDebugTextTheWayJavaScriptWould()
    {
        var value = FormatFixtures.Object(
            ("text", "a\"b\\c\nd\te"),
            ("control", ""),
            ("empty", SessionJson.Null),
            ("list", SessionJson.Array(1, true, "x")),
            ("tiny", 0.00001),
            ("big", 1e21));

        Assert.Equal(
            "{\"text\":\"a\\\"b\\\\c\\nd\\te\",\"control\":\"\\u0001\",\"empty\":null,"
            + "\"list\":[1,true,\"x\"],\"tiny\":0.00001,\"big\":1e+21}",
            value.ToString());
    }
}
