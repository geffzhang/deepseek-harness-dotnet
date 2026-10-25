namespace Dsh.TestSupport.Normalization;

using System.Globalization;
using Dsh.TestSupport.Json;

/// <summary>
/// JSONL <c>sourceEventSeqs</c> 数组的无损区间编码。
/// </summary>
/// <remarks>
/// <para>
/// 移植自 <c>packages/core/session/src/seq-ranges.ts</c>（74 行）。编码规则：严格递增的序列里，
/// 连续长度 ≥ 3 的段压成 <c>[start, end]</c>（闭区间），不足 3 的段逐个输出——
/// 因为 <c>[7,7]</c> 占的字节比 <c>7</c> 多，压缩反而变大。
/// </para>
/// <para>
/// 两条不能省的校验：解码时逐项检查"非负安全整数"，以及"一旦出现过区间，整条序列必须严格递增"。
/// 后者的存在理由是存储形态可能把区间与单值混排，混排后是否仍单调只有展开才知道。
/// </para>
/// </remarks>
public static class SeqRanges
{
    /// <summary>JS <c>Number.MAX_SAFE_INTEGER</c>。<c>Number.isSafeInteger</c> 的上界。</summary>
    public const long MaxSafeInteger = 9007199254740991;

    /// <summary>把内存态序号序列编码成存储形态。</summary>
    /// <param name="values">已校验的源序号。</param>
    /// <returns>存储形态；非严格递增时**原样**返回逐项数组（不压缩、不报错）。</returns>
    public static JsonArray Encode(IReadOnlyList<long> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        if (!IsStrictlyIncreasing(values))
        {
            var verbatim = new List<JsonValue>(values.Count);
            foreach (var value in values)
            {
                verbatim.Add(JsonNumber.FromInt64(value));
            }

            return new JsonArray(verbatim);
        }

        var encoded = new List<JsonValue>();
        for (var start = 0; start < values.Count;)
        {
            var end = start;
            while (end + 1 < values.Count && values[end + 1] == values[end] + 1)
            {
                end++;
            }

            if (end - start >= 2)
            {
                encoded.Add(new JsonArray([JsonNumber.FromInt64(values[start]), JsonNumber.FromInt64(values[end])]));
            }
            else
            {
                for (var index = start; index <= end; index++)
                {
                    encoded.Add(JsonNumber.FromInt64(values[index]));
                }
            }

            start = end + 1;
        }

        return new JsonArray(encoded);
    }

    /// <summary>把存储形态展开成内存态序号序列。</summary>
    /// <param name="value">解析后的存储值。</param>
    /// <param name="maxEntries">所属事件允许的最大条数。</param>
    /// <returns>展开后的序号（升序，形如 <c>JsonArray</c> 的数字节点）。</returns>
    /// <exception cref="SessionLogFixtureException">形状不符、越界、或展开后不严格递增。</exception>
    public static JsonArray Decode(JsonValue value, long maxEntries = MaxSafeInteger)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (value is not JsonArray entries)
        {
            throw new SessionLogFixtureException("sourceEventSeqs must be an array");
        }

        var decoded = new List<JsonValue>();
        var hasRange = false;
        foreach (var entry in entries.Items)
        {
            if (entry is JsonNumber)
            {
                var seq = RequireSeq(entry);
                if (decoded.Count >= maxEntries)
                {
                    throw new SessionLogFixtureException("sourceEventSeqs exceeds its event sequence");
                }

                decoded.Add(JsonNumber.FromInt64(seq));
                continue;
            }

            if (entry is not JsonArray pair || pair.Count != 2)
            {
                throw new SessionLogFixtureException(
                    "sourceEventSeqs range entries must be [start, end] pairs");
            }

            var start = RequireSeq(pair[0]);
            var end = RequireSeq(pair[1]);
            if (end < start)
            {
                throw new SessionLogFixtureException("sourceEventSeqs ranges require start <= end");
            }

            var length = end - start + 1;
            if (length > maxEntries - decoded.Count)
            {
                throw new SessionLogFixtureException(
                    "sourceEventSeqs range exceeds its event sequence");
            }

            for (var seq = start; seq <= end; seq++)
            {
                decoded.Add(JsonNumber.FromInt64(seq));
            }

            hasRange = true;
        }

        if (hasRange && !IsStrictlyIncreasingValues(decoded))
        {
            throw new SessionLogFixtureException(
                "sourceEventSeqs ranges must be strictly increasing");
        }

        return new JsonArray(decoded);
    }

    private static bool IsStrictlyIncreasing(IReadOnlyList<long> values)
    {
        for (var index = 1; index < values.Count; index++)
        {
            if (values[index] <= values[index - 1])
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsStrictlyIncreasingValues(IReadOnlyList<JsonValue> values)
    {
        long? previous = null;
        foreach (var value in values)
        {
            var current = RequireSeq(value);
            if (previous is not null && current <= previous.Value)
            {
                return false;
            }

            previous = current;
        }

        return true;
    }

    /// <summary>
    /// 复现 <c>assertSeq</c>：必须是"非负安全整数"。
    /// </summary>
    /// <remarks>
    /// 关键细节：上游拿到的值来自 <c>JSON.parse</c>，已经是 double。所以 <c>1e3</c> 这个**拼写**
    /// 在上游眼里是 1000，<c>Number.isSafeInteger(1000)</c> 为真——这里必须一致，
    /// 不能因为源拼写不是纯整数文本就拒绝。反之 <c>9007199254740993</c> 会被 double 舍入成
    /// <c>9007199254740992</c>，超出安全整数上界而拒绝，两边也一样。
    /// </remarks>
    private static long RequireSeq(JsonValue value)
    {
        const string Message = "sourceEventSeqs must contain non-negative safe integers";

        if (value is not JsonNumber number)
        {
            throw new SessionLogFixtureException(Message);
        }

        if (!double.TryParse(number.RawText, NumberStyles.Float,
                CultureInfo.InvariantCulture, out var parsed)
            || double.IsNaN(parsed)
            || double.IsInfinity(parsed))
        {
            throw new SessionLogFixtureException(Message);
        }

        if (Math.Floor(parsed) != parsed || parsed < 0 || parsed > MaxSafeInteger)
        {
            throw new SessionLogFixtureException(Message);
        }

        return (long)parsed;
    }
}
