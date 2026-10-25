namespace Dsh.Session.Format.V1ToV2;

using Dsh.Cosmokit;
using Dsh.Session.Format.V0ToV1;

/// <summary>已发布 v2 的物理 JSON 编解码器（上游 <c>codec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>v2 的行形状与 v1 有三处不同，都是判据级的。</b>
/// ① 头里 <c>seedLength</c> 没了，换成必填的布尔 <c>isSeeded</c>；
/// ② 顶层不再有压缩行（三行压缩已被收进 <c>assistant/attempt</c>），于是每一行对应恰好一条事件；
/// ③ <c>sourceEventSeqs</c> 的解码多一条"每个成员都必须更早且不重复"。
/// </para>
/// <para>
/// <b>继承切点在 v2 不再来自头，而是从正文里推算。</b> v1 的切点是头里的
/// <c>seedLength</c>——那是"下一个子会话该继承多少条"的显式字段，会撒谎；
/// v2 改成"最后一条 <c>inherited:true</c> 的 <c>session/end-seed</c> 的序号"，
/// 并在收尾时反过来要求"有种子 ⟺ 有这条标记"。于是同一份日志不会出现
/// "头说 7 条、正文只有 5 条"这种自相矛盾，代价是切点必须读到正文末尾才知道。
/// </para>
/// <para>
/// <b>它同时是写出方（<see cref="ISessionFormatCurrentEncoder"/>）。</b> 上游也是：
/// v2 是当前格式，读的那一侧（解码）与写的那一侧（编码）必须成对存在，
/// 否则"能读出来"与"能写回去"会各自漂移。
/// </para>
/// </remarks>
public sealed class ReleasedV2SessionFormatCodec : ISessionFormatCodec, ISessionFormatCurrentEncoder
{
    private static readonly string[] HeaderRequired =
        ["type", "version", "id", "createdAt", "isSeeded", "delegationDepth"];

    private static readonly string[] HeaderOptional = ["cwd", "parentSession", "origin", "agentPreset"];
    private static readonly string[] EventRequired = ["type", "seq", "time", "data"];
    private static readonly string[] EventOptional = ["ignorable", "sourceEventSeqs", "surfaceOp"];

    private static readonly HashSet<string> EventKeys =
        new([.. EventRequired, .. EventOptional], StringComparer.Ordinal);

    private ReleasedV2SessionFormatCodec()
    {
    }

    /// <summary>唯一的一份 v2 编解码器。</summary>
    public static ReleasedV2SessionFormatCodec Instance { get; } = new();

    /// <inheritdoc />
    public long Version => 2;

    /// <inheritdoc />
    public SessionFormatHeader DecodeHeader(SessionJsonValue headerValue) => DecodePhysicalHeader(headerValue);

    /// <inheritdoc />
    public ISessionFormatArtifactDecoder CreateDecoder(SessionJsonValue headerValue, SessionFormatRecovery recovery)
    {
        ArgumentNullException.ThrowIfNull(headerValue);
        return new ReleasedV2Decoder(DecodePhysicalHeader(headerValue), recovery);
    }

    /// <inheritdoc />
    public SessionJsonObject EncodeHeader(SessionFormatHeader header, long inheritedEventCount)
    {
        ArgumentNullException.ThrowIfNull(header);
        ReleasedV2Validation.AssertReleasedV2Header(header);
        var cut = SessionFormatJson.Count(inheritedEventCount, "format v2 inherited event count");
        if (!header.IsSeeded && cut != 0)
        {
            throw new SessionFormatException("unseeded format v2 Session has inherited events");
        }

        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("type", new SessionJsonString("session")),
            new("version", SessionJsonNumber.Of(2)),
            new("id", new SessionJsonString(header.Id)),
            new("createdAt", SessionJsonNumber.Of(header.CreatedAt)),
        };
        AppendOptional(entries, header, "cwd");
        AppendOptional(entries, header, "parentSession");
        entries.Add(new("isSeeded", SessionJsonBoolean.Of(header.IsSeeded)));
        AppendOptional(entries, header, "origin");
        entries.Add(new("delegationDepth", SessionJsonNumber.Of(header.DelegationDepth)));
        AppendOptional(entries, header, "agentPreset");
        return new SessionJsonObject(entries);
    }

    /// <inheritdoc />
    public SessionJsonObject EncodeEvent(SessionFormatEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (@event.Get("sourceEventSeqs") is null)
        {
            return @event;
        }

        return @event.With("sourceEventSeqs", EncodeSeqRanges(ReadNumberArray(@event.Get("sourceEventSeqs"))));
    }

    private static void AppendOptional(
        List<KeyValuePair<string, SessionJsonValue>> entries,
        SessionFormatHeader header,
        string key)
    {
        if (header.Get(key) is { } value)
        {
            entries.Add(new(key, value));
        }
    }

    private static SessionFormatHeader DecodePhysicalHeader(SessionJsonValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        const string Label = "released v2 physical header";
        var record = ReleasedV2Validation.ReleasedV2Record(value, Label);
        ExactKeys(record, HeaderRequired, HeaderOptional, Label);
        if (record.Get("type") is not SessionJsonString { Value: "session" }
            || record.Get("version") is not SessionJsonNumber { Value: 2 })
        {
            throw new SessionFormatException("expected released v2 physical Session header");
        }

        if (record.Get("id") is not SessionJsonString id)
        {
            throw new SessionFormatException("released v2 header id must be a string");
        }

        var createdAt = SessionFormatJson.Count(record.Get("createdAt"), "released v2 header createdAt");
        var delegationDepth = SessionFormatJson.Count(record.Get("delegationDepth"), "released v2 header delegationDepth");
        if (record.Get("isSeeded") is not SessionJsonBoolean isSeeded)
        {
            throw new SessionFormatException("released v2 header isSeeded must be boolean");
        }

        foreach (var key in (string[])["cwd", "parentSession", "agentPreset"])
        {
            if (record.Get(key) is not null and not SessionJsonString)
            {
                throw new SessionFormatException($"released v2 header {key} must be a string");
            }
        }

        if (record.Get("origin") is not null && record.Get("origin") is not SessionJsonString { Value: "subagent" })
        {
            throw new SessionFormatException("released v2 header origin must be \"subagent\"");
        }

        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("version", SessionJsonNumber.Of(2)),
            new("id", id),
            new("createdAt", SessionJsonNumber.Of(createdAt)),
        };
        foreach (var key in (string[])["cwd", "parentSession"])
        {
            if (record.Get(key) is { } optional)
            {
                entries.Add(new(key, optional));
            }
        }

        entries.Add(new("isSeeded", isSeeded));
        if (record.Get("origin") is { } origin)
        {
            entries.Add(new("origin", origin));
        }

        entries.Add(new("delegationDepth", SessionJsonNumber.Of(delegationDepth)));
        if (record.Get("agentPreset") is { } agentPreset)
        {
            entries.Add(new("agentPreset", agentPreset));
        }

        var header = new SessionFormatHeader(entries, "released v2 logical header");
        ReleasedV2Validation.AssertReleasedV2Header(header);
        return header;
    }

    private static SessionFormatEvent DecodeEvent(SessionJsonValue value, long rowIndex)
    {
        var record = ReleasedV2Validation.ReleasedV2Record(value, $"released v2 row {rowIndex}");
        foreach (var key in EventRequired)
        {
            if (!record.ContainsKey(key))
            {
                throw new SessionFormatException($"released v2 row {rowIndex} lacks required field {key}");
            }
        }

        foreach (var (key, _) in record.Entries)
        {
            if (!EventKeys.Contains(key))
            {
                throw new SessionFormatException($"released v2 row {rowIndex} has unexpected field {key}");
            }
        }

        if (record.Get("type") is not SessionJsonString)
        {
            throw new SessionFormatException($"released v2 row {rowIndex} type must be a string");
        }

        SessionFormatJson.SafeInteger(record.Get("time"), $"released v2 row {rowIndex} time");
        if (record.Get("ignorable") is not null && record.Get("ignorable") is not SessionJsonBoolean { Value: true })
        {
            throw new SessionFormatException($"released v2 row {rowIndex} ignorable must be true when present");
        }

        var @event = SessionFormatEvent.Snapshot(record, $"released v2 row {rowIndex}");
        if (record.Get("sourceEventSeqs") is null)
        {
            return @event;
        }

        var seq = SessionFormatJson.Count(record.Get("seq"), $"released v2 row {rowIndex} seq");
        return @event.With("sourceEventSeqs", new SessionJsonArray(
            [.. DecodeSeqRanges(record.Get("sourceEventSeqs")!, seq)]));
    }

    private static long[] DecodeSeqRanges(SessionJsonValue value, long maxEntries)
    {
        if (value is not SessionJsonArray entries)
        {
            throw new SessionFormatException("sourceEventSeqs must be an array");
        }

        var output = new List<long>();
        var hasRange = false;
        foreach (var entry in entries.Items)
        {
            if (entry is not SessionJsonArray pair)
            {
                output.Add(SessionFormatJson.Count(entry, "sourceEventSeqs member"));
                continue;
            }

            if (pair.Items.Count != 2)
            {
                throw new SessionFormatException("sourceEventSeqs range must be a [start, end] pair");
            }

            var start = SessionFormatJson.Count(pair.Items[0], "sourceEventSeqs range start");
            var end = SessionFormatJson.Count(pair.Items[1], "sourceEventSeqs range end");
            if (start > end || end >= maxEntries || end - start + 1 > maxEntries - output.Count)
            {
                throw new SessionFormatException("sourceEventSeqs range exceeds its event seq");
            }

            for (var current = start; current <= end; current++)
            {
                output.Add(current);
            }

            hasRange = true;
        }

        var seen = new HashSet<long>();
        foreach (var source in output)
        {
            if (source >= maxEntries || !seen.Add(source))
            {
                throw new SessionFormatException("sourceEventSeqs ranges must contain unique earlier seqs");
            }
        }

        if (hasRange)
        {
            for (var index = 1; index < output.Count; index++)
            {
                if (output[index] <= output[index - 1])
                {
                    throw new SessionFormatException("sourceEventSeqs ranges must be strictly increasing");
                }
            }
        }

        return [.. output];
    }

    private static SessionJsonArray EncodeSeqRanges(long[] values)
    {
        for (var index = 1; index < values.Length; index++)
        {
            if (values[index] <= values[index - 1])
            {
                return new SessionJsonArray([.. values.Select(SessionJsonNumber.Of)]);
            }
        }

        var output = new List<SessionJsonValue>();
        for (var index = 0; index < values.Length;)
        {
            var start = values[index];
            var end = start;
            while (index + 1 < values.Length && values[index + 1] == end + 1)
            {
                index++;
                end++;
            }

            if (end - start >= 2)
            {
                output.Add(new SessionJsonArray([SessionJsonNumber.Of(start), SessionJsonNumber.Of(end)]));
            }
            else
            {
                output.Add(SessionJsonNumber.Of(start));
                if (end - start == 1)
                {
                    output.Add(SessionJsonNumber.Of(end));
                }
            }

            index++;
        }

        return new SessionJsonArray(output);
    }

    private static long[] ReadNumberArray(SessionJsonValue? value)
    {
        if (value is not SessionJsonArray array)
        {
            throw new SessionFormatException("sourceEventSeqs must be an array");
        }

        return [.. array.Items.Select(item => SessionFormatJson.Count(item, "sourceEventSeqs member"))];
    }

    private static void ExactKeys(
        SessionJsonObject record,
        IReadOnlyList<string> required,
        IReadOnlyList<string> optional,
        string label)
    {
        foreach (var key in required)
        {
            if (!record.ContainsKey(key))
            {
                throw new SessionFormatException($"{label} lacks {key}");
            }
        }

        var allowed = new HashSet<string>(required, StringComparer.Ordinal);
        foreach (var key in optional)
        {
            allowed.Add(key);
        }

        foreach (var (key, _) in record.Entries)
        {
            if (!allowed.Contains(key))
            {
                throw new SessionFormatException($"{label} has unexpected field {key}");
            }
        }
    }

    /// <summary>v2 的逐行解码器：坏行策略与切点推算（上游 <c>createDecoder</c>）。</summary>
    /// <remarks>
    /// <b>可恢复模式下"记第一个错、继续解、见到 <c>turn/end</c> 立刻抛"这套行为与 v1 相同。</b>
    /// 理由也一样：在一个 turn 中间收尾，构造出来的表面会缺半轮内容而且不报错。
    /// v2 多出来的是 <c>finish</c> 里那条"有种子必须找到继承标记"——切点在这里才算得出来。
    /// </remarks>
    private sealed class ReleasedV2Decoder(SessionFormatHeader header, SessionFormatRecovery recovery)
        : ISessionFormatArtifactDecoder
    {
        private long _rowIndex;
        private long _eventCount;
        private long? _inheritedEventCount;
        private SessionFormatException? _issue;

        public SessionFormatHeader Header { get; } = header;

        public Optional<long> HeaderInheritedEventCount => Optional<long>.Unset;

        public void DecodeRow(SessionJsonValue rowValue, ISessionFormatMigrationContext context)
        {
            ArgumentNullException.ThrowIfNull(rowValue);
            ArgumentNullException.ThrowIfNull(context);
            var currentRow = _rowIndex;
            _rowIndex++;
            SessionFormatEvent @event;
            try
            {
                @event = DecodeEvent(rowValue, currentRow);
            }
            catch (SessionFormatException failure)
            {
                if (recovery == SessionFormatRecovery.Strict)
                {
                    throw;
                }

                _issue ??= failure;
                return;
            }

            if (_issue is not null)
            {
                if (@event.Type == "turn/end")
                {
                    throw _issue;
                }

                return;
            }

            if (@event.Seq != _eventCount)
            {
                var gap = new SessionFormatException(
                    $"released v2 row {currentRow} has seq gap (expected {_eventCount}, got {@event.Seq})");
                if (recovery == SessionFormatRecovery.Strict)
                {
                    throw gap;
                }

                _issue = gap;
                if (@event.Type == "turn/end")
                {
                    throw gap;
                }

                return;
            }

            _eventCount++;
            if (@event.Type == "session/end-seed")
            {
                var data = ReleasedV2Validation.ReleasedV2Record(@event.Data, $"session/end-seed {@event.Seq} data");
                if (data.Get("inherited") is SessionJsonBoolean { Value: true })
                {
                    _inheritedEventCount = @event.Seq;
                }
            }

            context.EmitEvent(@event);
        }

        public long Finish(ISessionFormatMigrationContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (Header.IsSeeded && _inheritedEventCount is null)
            {
                throw new SessionFormatException("released v2 seeded Session lacks an inherited end-seed marker");
            }

            if (!Header.IsSeeded && _inheritedEventCount is not null)
            {
                throw new SessionFormatException("released v2 unseeded Session contains an inherited end-seed marker");
            }

            return _inheritedEventCount ?? 0;
        }
    }
}
