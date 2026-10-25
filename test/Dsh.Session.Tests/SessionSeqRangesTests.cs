namespace Dsh.Session.Tests;

using System.Text.Json;

/// <summary><c>sourceEventSeqs</c> 的范围编码：无损往返、"三段才划算"、以及五种畸形拒绝。</summary>
/// <remarks>
/// 上游 <c>seq-ranges.spec.ts</c> 的六组往返值与三条编码断言逐条对齐。
/// 这里额外补了两条本仓独有的：编码结果转 JSON 的形状（本仓多一个 <see cref="SessionSeqRanges.ToJson"/>），
/// 以及"两段不编码"的边界——后者是这条编码最容易写错的地方（把 <c>&gt;= 2</c> 写成 <c>&gt;= 1</c>
/// 会让每一对相邻序号都变成一个区间，往返仍然正确，只是同一份日志写出了不同的字节）。
/// </remarks>
public sealed class SessionSeqRangesTests
{
    private static SessionSeq[] Seqs(params long[] values) =>
        [.. values.Select(value => new SessionSeq(value))];

    private static string Json(IReadOnlyList<SessionSeqRanges.EncodedSeq> encoded) =>
        "[" + string.Join(
            ",",
            encoded.Select(item => item.IsRange
                ? $"[{item.Start},{item.End}]"
                : item.Start.ToString(System.Globalization.CultureInfo.InvariantCulture))) + "]";

    private static IReadOnlyList<SessionSeq> Decode(JsonElement element, long maxEntries = SessionPositions.MaxSafeInteger) =>
        SessionSeqRanges.Decode(element, maxEntries);

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>
    /// 往返：<b>输入 → 编码 → 解码 → 等于输入</b>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>这里不能断言"编码输出等于输入"。</b> 上游 <c>seq-ranges.spec.ts</c> 的写法是
    /// <c>expect(decodeSeqRanges(encodeSeqRanges(seqs(values)))).toEqual(values)</c>——
    /// 五连的 <c>[10,11,12,13,14]</c> 编码后**本来就不是**自己，而是 <c>[[10,14]]</c>。
    /// 把"无损"理解成"形状不变"，会得到一条恒真的断言和一条恒假的断言各一半。
    /// 编码的确切形状由 <see cref="EncodeUsesRangesOnlyForProfitableRuns"/> 与
    /// <see cref="EncodeLeavesTwoElementRunsExpanded"/> 单独钉。
    /// </para>
    /// <para>
    /// 最后一组 <c>[MAX-1, 0, MAX-2]</c> 刻意掉头：编码端见到不严格递增就原样返回，
    /// 往返仍成立。它同时验证"大数不被 <c>+1</c> 撞出安全整数范围"——
    /// <c>9007199254740990 + 1</c> 在 JS 里是精确的（<c>2^53-1</c> 仍是 double 可表示值），
    /// 在本仓的 <see cref="long"/> 里同样精确。
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData("[]")]
    [InlineData("[5]")]
    [InlineData("[10,11,12,13,14]")]
    [InlineData("[16,17,100,200,201,202,203]")]
    [InlineData("[3,2]")]
    [InlineData("[9007199254740990,0,9007199254740989]")]
    public void EncodeThenDecodeRoundTrips(string json)
    {
        var values = Decode(Parse(json));
        var encoded = SessionSeqRanges.Encode(values);

        Assert.Equal(values, Decode(Parse(Json(encoded))));
    }

    /// <summary>同一组值里，编码确实把长连续段压成了区间——往返断言单独成立、不证明压缩发生过。</summary>
    [Fact]
    public void EncodeThenDecodeRoundTripsCompressesTheLongRuns()
    {
        Assert.Equal("[[10,14]]", Json(SessionSeqRanges.Encode(Seqs(10, 11, 12, 13, 14))));
        Assert.Equal("[16,17,100,[200,203]]", Json(SessionSeqRanges.Encode(Seqs(16, 17, 100, 200, 201, 202, 203))));
    }

    /// <summary>三段及以上才编码；两段与单项一样按数字输出。</summary>
    [Fact]
    public void EncodeUsesRangesOnlyForProfitableRuns()
    {
        Assert.Equal("[1,[3,5],7]", Json(SessionSeqRanges.Encode(Seqs(1, 3, 4, 5, 7))));
        Assert.Equal("[1,3,4,7]", Json(SessionSeqRanges.Encode(Seqs(1, 3, 4, 7))));
        Assert.Equal("[3,2]", Json(SessionSeqRanges.Encode(Seqs(3, 2))));
    }

    /// <summary>两段是"不划算"的边界：长度 2 的连续段必须逐项写出，长度 3 才成区间。</summary>
    [Fact]
    public void EncodeLeavesTwoElementRunsExpanded()
    {
        Assert.Equal("[5,6]", Json(SessionSeqRanges.Encode(Seqs(5, 6))));
        Assert.Equal("[[5,7]]", Json(SessionSeqRanges.Encode(Seqs(5, 6, 7))));
        Assert.Equal("[[4,7],9]", Json(SessionSeqRanges.Encode(Seqs(4, 5, 6, 7, 9))));
    }

    /// <summary>一百万条连续序号压成两个数字——这正是这段编码存在的理由。</summary>
    [Fact]
    public void EncodeCollapsesALargeConsecutiveRun()
    {
        var values = new SessionSeq[1_000_001];
        for (var index = 0; index < values.Length; index++)
        {
            values[index] = new SessionSeq(index);
        }

        var encoded = SessionSeqRanges.Encode(values);

        Assert.Single(encoded);
        Assert.Equal(SessionSeqRanges.EncodedSeq.Range(0, 1_000_000), encoded[0]);
    }

    [Fact]
    public void DecodeRejectsANonArray()
    {
        var error = Assert.Throws<JsonException>(() => Decode(Parse("\"nope\"")));

        Assert.Contains("must be an array", error.Message, StringComparison.Ordinal);
    }

    /// <summary>负数由 <c>decodeSeqRanges</c> 自己的 <c>assertSeq</c> 拦下，消息是字段级的。</summary>
    [Fact]
    public void DecodeRejectsNegativeEntries()
    {
        var error = Assert.Throws<JsonException>(() => Decode(Parse("[-1]")));

        Assert.Equal("sourceEventSeqs must contain non-negative safe integers", error.Message);
    }

    /// <summary>
    /// <c>-0</c> 与负数走的是**两道不同的门**：它不是负数，所以过得了 <c>assertSeq</c>，
    /// 被品牌构造函数拒下，消息回到 <c>SessionSeq</c> 前缀。
    /// </summary>
    /// <remarks>
    /// 这条钉的是"两道检查不能合并"——合并之后这条会变成上一条的消息，
    /// 而往返仍然全绿，因为 <c>-0</c> 还是被拒了，只是拒得没有诊断价值。
    /// </remarks>
    [Fact]
    public void DecodeRejectsNegativeZeroThroughTheBrandMessage()
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => Decode(Parse("[-0]")));

        Assert.StartsWith(
            "SessionSeq must be a non-negative safe integer, got 0",
            error.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void DecodeRejectsAOneElementRange()
    {
        var error = Assert.Throws<JsonException>(() => Decode(Parse("[[1]]")));

        Assert.Contains("[start, end] pairs", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DecodeRejectsAReversedRange()
    {
        var error = Assert.Throws<JsonException>(() => Decode(Parse("[[4,2]]")));

        Assert.Contains("start <= end", error.Message, StringComparison.Ordinal);
    }

    /// <summary>两个区间各自合法但叠加起来重叠：只在全部展开之后才看得出来。</summary>
    [Fact]
    public void DecodeRejectsOverlappingRanges()
    {
        var error = Assert.Throws<JsonException>(() => Decode(Parse("[[2,5],[4,7]]")));

        Assert.Contains("strictly increasing", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DecodeRejectsASingleEntryBeyondTheLimit()
    {
        var error = Assert.Throws<JsonException>(() => Decode(Parse("[0]"), 0));

        Assert.Contains("exceeds its event sequence", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DecodeRejectsARangeBeyondTheLimit()
    {
        var error = Assert.Throws<JsonException>(() => Decode(Parse("[[0,10]]"), 10));

        Assert.Contains("exceeds its event sequence", error.Message, StringComparison.Ordinal);
    }

    /// <summary>恰好用满上限是合法的：上界是"最多这么多条"，不是"必须小于"。</summary>
    [Fact]
    public void DecodeAcceptsAListThatExactlyFillsTheLimit()
    {
        var decoded = Decode(Parse("[[0,9]]"), 10);

        Assert.Equal(10, decoded.Count);
        Assert.Equal(new SessionSeq(9), decoded[^1]);
    }

    /// <summary>写回 JSON 时单项是数字、区间是二元数组，与上游的 <c>EncodedSeq</c> 形状一致。</summary>
    [Fact]
    public void ToJsonProducesNumbersAndPairs()
    {
        var encoded = SessionSeqRanges.Encode(Seqs(1, 3, 4, 5));

        Assert.Equal("[1,[3,5]]", JsonSerializer.Serialize(SessionSeqRanges.ToJson(encoded)));
    }
}
