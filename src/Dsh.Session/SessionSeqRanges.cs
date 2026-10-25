namespace Dsh.Session;

using System.Text.Json;

/// <summary><c>sourceEventSeqs</c> 的无损范围编码（上游 <c>seq-ranges.ts</c>，73 行）。</summary>
/// <remarks>
/// <para>
/// <b>为什么要编码。</b> 一次压缩会把上百条被遮蔽的事件挂到一条事件的 <c>sourceEventSeqs</c> 上，
/// 而那个数组要写进 JSONL。连续区间压成 <c>[start, end]</c> 能把"一条会话的全部前缀"
/// 从一百多个数字变成两个。
/// </para>
/// <para>
/// <b>"三段才划算"是一条契约，不是优化阈值。</b> 上游的判据是 <c>end - start &gt;= 2</c>：
/// 三段及以上才编码。两段的 <c>[a, a+1]</c> 与两个数字 <c>a, a+1</c> 在 JSON 里都是 8 个字符左右，
/// 而区间形式多一层嵌套——**改这个阈值会让同一份日志写出不同的字节**，
/// 于是"同一段历史两次落盘是否相同"这条性质就没了。
/// </para>
/// <para>
/// <b>解码比编码严格得多。</b> 编码是先验证过序的（不严格递增时原样返回、不编码），
/// 解码面对的是磁盘上可能被手改过的文本，所以每一种畸形形状都有自己的消息：
/// 非数组、区间不是二元组、<c>end &lt; start</c>、超上限、区间之间有重叠。
/// 这五条都是"拒绝而不是修补"——修补一个日志的后果比拒绝严重。
/// </para>
/// </remarks>
public static class SessionSeqRanges
{
    /// <summary>一个存储形态的条目：单个序号，或闭区间。</summary>
    /// <param name="Start">单个序号本身，或区间的起点。</param>
    /// <param name="End">区间的终点；单项时与 <paramref name="Start"/> 相同。</param>
    /// <param name="IsRange">是否为 <c>[start, end]</c> 形式。</param>
    public readonly record struct EncodedSeq(long Start, long End, bool IsRange)
    {
        /// <summary>造一个单项。</summary>
        /// <param name="value">序号。</param>
        /// <returns>单项。</returns>
        public static EncodedSeq Single(long value) => new(value, value, false);

        /// <summary>造一个区间。</summary>
        /// <param name="start">起点。</param>
        /// <param name="end">终点（含）。</param>
        /// <returns>区间项。</returns>
        public static EncodedSeq Range(long start, long end) => new(start, end, true);
    }

    /// <summary>把一段已校验的事件序号压成存储形态。</summary>
    /// <param name="values">内存里的序号；要求严格递增才编码。</param>
    /// <returns>无损的存储形态。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="values"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>不严格递增时原样返回。</b> 这不是"容错"，是"这件事只能在解码端报错"：
    /// 编码端拿到的乱序数组本来就不该被编码，压成区间会让解码端看到一个
    /// 看起来合法、实际换过位置的序列。原样返回保住"往返等值"这条性质。
    /// </remarks>
    public static IReadOnlyList<EncodedSeq> Encode(IReadOnlyList<SessionSeq> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        var encoded = new List<EncodedSeq>(values.Count);
        if (!IsStrictlyIncreasing(values))
        {
            foreach (var value in values)
            {
                encoded.Add(EncodedSeq.Single(value.Value));
            }

            return encoded;
        }

        for (var start = 0; start < values.Count;)
        {
            var end = start;
            while (end + 1 < values.Count && values[end + 1].Value == values[end].Value + 1)
            {
                end++;
            }

            if (end - start >= 2)
            {
                encoded.Add(EncodedSeq.Range(values[start].Value, values[end].Value));
            }
            else
            {
                for (var index = start; index <= end; index++)
                {
                    encoded.Add(EncodedSeq.Single(values[index].Value));
                }
            }

            start = end + 1;
        }

        return encoded;
    }

    /// <summary>展开存储形态。</summary>
    /// <param name="value">解析出来的 JSON 值。</param>
    /// <param name="maxEntries">拥有该字段的事件允许的最大条数。</param>
    /// <returns>内存里的序号。</returns>
    /// <exception cref="ArgumentOutOfRangeException">某个数字不是非负安全整数，或是 <c>-0</c>。</exception>
    /// <exception cref="JsonException">形状不合法，或超出 <paramref name="maxEntries"/>。</exception>
    public static IReadOnlyList<SessionSeq> Decode(JsonElement value, long maxEntries = SessionPositions.MaxSafeInteger)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("sourceEventSeqs must be an array");
        }

        var decoded = new List<SessionSeq>();
        var hasRange = false;
        foreach (var entry in value.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.Number)
            {
                var seq = ReadSeq(entry);
                if (decoded.Count >= maxEntries)
                {
                    throw new JsonException("sourceEventSeqs exceeds its event sequence");
                }

                decoded.Add(seq);
                continue;
            }

            if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() != 2)
            {
                throw new JsonException("sourceEventSeqs range entries must be [start, end] pairs");
            }

            var start = ReadSeq(entry[0]);
            var end = ReadSeq(entry[1]);
            if (end < start)
            {
                throw new JsonException("sourceEventSeqs ranges require start <= end");
            }

            var length = end.Value - start.Value + 1;
            if (length > maxEntries - decoded.Count)
            {
                throw new JsonException("sourceEventSeqs range exceeds its event sequence");
            }

            for (var seq = start.Value; seq <= end.Value; seq++)
            {
                decoded.Add(new SessionSeq(seq));
            }

            hasRange = true;
        }

        if (hasRange && !IsStrictlyIncreasing(decoded))
        {
            throw new JsonException("sourceEventSeqs ranges must be strictly increasing");
        }

        return decoded;
    }

    /// <summary>把内存形态转成可直接喂给 JSON 写入器的值。</summary>
    /// <param name="values">编码结果。</param>
    /// <returns>单项是数字、区间是二元数组。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="values"/> 为 <see langword="null"/>。</exception>
    public static IReadOnlyList<object> ToJson(IReadOnlyList<EncodedSeq> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        var json = new List<object>(values.Count);
        foreach (var value in values)
        {
            json.Add(value.IsRange ? new object[] { value.Start, value.End } : value.Start);
        }

        return json;
    }

    /// <summary>读一个条目，先过"非负安全整数"这道门，再交给品牌的构造函数。</summary>
    /// <remarks>
    /// <para>
    /// <b>两道检查、两条消息，不能合并。</b> 上游 <c>seq-ranges.ts</c> 的 <c>assertSeq</c> 只判
    /// "安全整数且非负"，抛的是 <c>sourceEventSeqs must contain non-negative safe integers</c>；
    /// 之后才调 <c>SessionSeq()</c>，那里额外拒 <c>-0</c> 并抛它自己的消息。
    /// </para>
    /// <para>
    /// 合并成一道的后果不是"错误消息换了个字"：<c>-0</c> 会被第一道门放行（它是安全整数、不小于零），
    /// 于是它要么落进解码结果、要么报一条与上游不同的错。**只留第二条消息看起来更"统一"，
    /// 但它把 <c>-0</c> 的诊断文本从"品牌拒绝"改成了"字段拒绝"**，而这两条消息在日志里
    /// 指向的是不同的排查方向。
    /// </para>
    /// </remarks>
    private static SessionSeq ReadSeq(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Number)
        {
            throw new JsonException("sourceEventSeqs must contain non-negative safe integers");
        }

        var raw = element.GetDouble();
        if (!SessionSeq.IsSafeInteger(raw) || raw < 0)
        {
            throw new JsonException("sourceEventSeqs must contain non-negative safe integers");
        }

        return SessionSeq.FromJsonNumber(raw);
    }

    private static bool IsStrictlyIncreasing(IReadOnlyList<SessionSeq> values)
    {
        for (var index = 1; index < values.Count; index++)
        {
            if (values[index].Value <= values[index - 1].Value)
            {
                return false;
            }
        }

        return true;
    }
}
