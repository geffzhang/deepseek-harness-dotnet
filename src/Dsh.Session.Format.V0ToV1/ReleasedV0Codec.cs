namespace Dsh.Session.Format.V0ToV1;

using System.Collections.Frozen;
using Dsh.Cosmokit;

/// <summary>一条尚未展开的已发布 Assistant 紧凑行（上游 <c>ReleasedAssistantChunkRun</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它是 v0 物理布局里的三行压缩之一，而且只在 v0→v1 这一跳有意义。</b>
/// v1 把压缩流内嵌进 <c>assistant/chunk</c> 的 <c>stream</c> 里，v2 起又换了形状；
/// 但 v0 磁盘上写的就是"一行 N 个 chunk"，逐行读的时候必须能不解开它就走完整条链。
/// </para>
/// <para>
/// <b>它是<b>唯一</b>会被 v0→v1 原样透传的串。</b> 归一化边把别的串都展开成逐条事件，
/// 只有这个不展开——因为它马上要在 v1→v2 里被重新压成 v1 的形状，现在展开纯属白做功，
/// 而"白做功"在这里是 N 倍内存。
/// </para>
/// </remarks>
public sealed class ReleasedAssistantChunkRun : ISessionFormatEventRun
{
    private readonly string _kind;
    private readonly long _index;
    private readonly string? _id;
    private readonly string? _name;
    private readonly SessionJsonArray _members;
    private readonly SessionJsonArray _gaps;

    internal ReleasedAssistantChunkRun(
        string kind,
        long firstSeq,
        long eventCount,
        long turn,
        long step,
        long lastSeq,
        long lastTime,
        SessionJsonObject stream,
        SessionJsonArray members,
        SessionJsonArray gaps)
    {
        _kind = kind;
        _index = ((SessionJsonNumber)stream.Get("index")!).AsLong();
        _id = (stream.Get("id") as SessionJsonString)?.Value;
        _name = (stream.Get("name") as SessionJsonString)?.Value;
        FirstSeq = firstSeq;
        EventCount = eventCount;
        Turn = turn;
        Step = step;
        LastSeq = lastSeq;
        LastTime = lastTime;
        Stream = stream;
        _members = members;
        _gaps = gaps;
    }

    /// <summary>从一条紧凑流记录构造串（给迁移侧与测试用，不走物理行的诊断文案）。</summary>
    /// <param name="kind">紧凑记录的 <c>type</c>（三种之一）。</param>
    /// <param name="firstSeq">第一条事件的序号。</param>
    /// <param name="turn">所属轮次。</param>
    /// <param name="step">所属步骤。</param>
    /// <param name="stream">紧凑记录本身（`{type,time0,index,dt,texts|args}`）。</param>
    /// <param name="lastTime">最后一个成员的时刻。</param>
    /// <returns>可交给 v1→v2 边直接消费的串。</returns>
    /// <exception cref="SessionFormatException">这条记录不是一个合法的紧凑记录。</exception>
    /// <remarks>
    /// 解码路径有它自己的诊断文案（带行号与 <c>released {type} row</c> 前缀），这里不复用：
    /// 两条路径的调用者不同，一条要报"这一行第几行坏了"，一条是代码自己造串。
    /// 但**形状规则是同一套**——非空成员数组、<c>dt</c> 长度等于成员数减一。
    /// </remarks>
    public static ReleasedAssistantChunkRun FromPackedStream(
        string kind,
        long firstSeq,
        long turn,
        long step,
        SessionJsonObject stream,
        long lastTime)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var isTool = kind == ReleasedV0Codecs.ToolCallChunks;
        var payload = stream.Get(isTool ? "args" : "texts") as SessionJsonArray
            ?? throw new SessionFormatException($"{kind} payload must be a string array");
        if (payload.Items.Count == 0 || payload.Items.Any(member => member is not SessionJsonString))
        {
            throw new SessionFormatException($"{kind} payload must be a non-empty string array");
        }

        var gaps = stream.Get("dt") as SessionJsonArray
            ?? throw new SessionFormatException($"{kind} dt must be an array");
        if (gaps.Items.Count != payload.Items.Count - 1)
        {
            throw new SessionFormatException($"{kind} dt length must match its payload");
        }

        return new ReleasedAssistantChunkRun(
            kind,
            firstSeq,
            payload.Items.Count,
            turn,
            step,
            firstSeq + payload.Items.Count - 1,
            lastTime,
            stream,
            payload,
            gaps);
    }

    /// <inheritdoc />
    public string RunType => ReleasedV0Codecs.AssistantChunkRunType;

    /// <inheritdoc />
    public long FirstSeq { get; }

    /// <inheritdoc />
    public long EventCount { get; }

    /// <summary>这段 chunk 属于哪个 turn。</summary>
    public long Turn { get; }

    /// <summary>这段 chunk 属于哪个 step。</summary>
    public long Step { get; }

    /// <summary>最后一个 chunk 的序号。</summary>
    public long LastSeq { get; }

    /// <summary>最后一个 chunk 的时刻。</summary>
    public long LastTime { get; }

    /// <summary>要交给下一版格式的压缩流（键序即写出顺序）。</summary>
    public SessionJsonObject Stream { get; }

    /// <inheritdoc />
    public IEnumerable<SessionFormatEvent> Expand()
    {
        var time = LastTimeAtStart();
        for (var index = 0; index < _members.Items.Count; index++)
        {
            if (index > 0)
            {
                time += ((SessionJsonNumber)_gaps.Items[index - 1]).AsLong();
            }

            var member = ((SessionJsonString)_members.Items[index]).Value;
            var chunk = _kind switch
            {
                ReleasedV0Codecs.TextChunks => ReleasedV0Codecs.Of(
                    ("type", new SessionJsonString("text-delta")),
                    ("index", SessionJsonNumber.Of(_index)),
                    ("text", new SessionJsonString(member))),
                ReleasedV0Codecs.ReasoningChunks => ReleasedV0Codecs.Of(
                    ("type", new SessionJsonString("reasoning-delta")),
                    ("index", SessionJsonNumber.Of(_index)),
                    ("text", new SessionJsonString(member))),
                _ => ToolCallDelta(member),
            };
            yield return new SessionFormatEvent(
            [
                new("type", new SessionJsonString(ReleasedV0Codecs.AssistantChunkType)),
                new("seq", SessionJsonNumber.Of(FirstSeq + index)),
                new("time", SessionJsonNumber.Of(time)),
                new("data", ReleasedV0Codecs.Of(
                    ("turn", SessionJsonNumber.Of(Turn)),
                    ("step", SessionJsonNumber.Of(Step)),
                    ("chunk", chunk))),
            ]);
        }
    }

    private SessionJsonObject ToolCallDelta(string member)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("type", new SessionJsonString("tool-call-delta")),
            new("index", SessionJsonNumber.Of(_index)),
            new("id", new SessionJsonString(_id!)),
        };
        if (_name is not null)
        {
            entries.Add(new("name", new SessionJsonString(_name)));
        }

        entries.Add(new("argumentsDelta", new SessionJsonString(member)));
        return new SessionJsonObject(entries);
    }

    private long LastTimeAtStart() => ((SessionJsonNumber)Stream.Get("time0")!).AsLong();
}

/// <summary>已发布 v0/v1 的物理 JSON 编解码器（上游 <c>createReleasedCodec</c>）。</summary>
/// <remarks>
/// <para>
/// <b>v0 与 v1 共用一份实现，只有版本号不同。</b> 这不是偷懒：v1 的边是**恒等**的——
/// 它挪动头部字段、加了一层事件（`compaction/*` 取代 `compact/*`），但磁盘上的
/// 行形状一模一样。共用一份实现让"v1 读得出来"与"v0 读得出来"变成同一件被测试过的事。
/// </para>
/// <para>
/// <b>物理头与逻辑头是两个东西。</b> 磁盘上的头带 <c>type:"session"</c> 与 <c>seedLength</c>，
/// 没有 <c>isSeeded</c>；逻辑头没有 <c>type</c> 与 <c>seedLength</c>，多一个 <c>isSeeded</c>。
/// 两者的键序都是契约：它们会一路走到下一次写出的字节里。
/// </para>
/// </remarks>
public sealed class ReleasedSessionFormatCodec : ISessionFormatCodec
{
    internal ReleasedSessionFormatCodec(long version) => Version = version;

    /// <inheritdoc />
    public long Version { get; }

    /// <inheritdoc />
    public SessionFormatHeader DecodeHeader(SessionJsonValue headerValue) =>
        DecodePhysicalHeader(headerValue, Version).Header;

    /// <inheritdoc />
    public ISessionFormatArtifactDecoder CreateDecoder(SessionJsonValue headerValue, SessionFormatRecovery recovery)
    {
        var physical = DecodePhysicalHeader(headerValue, Version);
        return new ReleasedArtifactDecoder(physical.Header, physical.InheritedEventCount, recovery);
    }

    /// <summary>把物理头解成逻辑头，并取出正文之前就能确定的继承切点。</summary>
    /// <param name="value">物理头。</param>
    /// <param name="version">这个 codec 认的版本。</param>
    /// <returns>逻辑头与继承切点。</returns>
    internal static (SessionFormatHeader Header, long InheritedEventCount) DecodePhysicalHeader(
        SessionJsonValue value,
        long version)
    {
        ArgumentNullException.ThrowIfNull(value);
        var label = $"released v{version} physical header";
        var record = ReleasedV0Keys.Record(value, label);
        ReleasedV0Keys.Assert(
            record,
            ["type", "version", "id", "createdAt", "delegationDepth"],
            ["cwd", "parentSession", "seedLength", "origin", "agentPreset"],
            label);
        if (record.Get("type") is not SessionJsonString type
            || type.Value != "session"
            || record.Get("version") is not SessionJsonNumber stored
            || stored.Value != version)
        {
            throw new SessionFormatException($"expected released v{version} physical Session header");
        }

        if (record.Get("id") is not SessionJsonString id)
        {
            throw new SessionFormatException($"released v{version} header id must be a string");
        }

        var createdAt = SessionFormatJson.Count(record.Get("createdAt"), $"released v{version} header createdAt");
        var delegationDepth = SessionFormatJson.Count(
            record.Get("delegationDepth"),
            $"released v{version} header delegationDepth");
        var hasSeed = record.ContainsKey("seedLength");
        var seedLength = hasSeed
            ? SessionFormatJson.Count(record.Get("seedLength"), $"released v{version} header seedLength")
            : 0;
        foreach (var key in (string[])["cwd", "parentSession", "agentPreset"])
        {
            if (record.Get(key) is not null and not SessionJsonString)
            {
                throw new SessionFormatException($"released v{version} header {key} must be a string");
            }
        }

        if (record.Get("origin") is not null && record.Get("origin") is not SessionJsonString { Value: "subagent" })
        {
            throw new SessionFormatException($"released v{version} header origin must be \"subagent\"");
        }

        // 键序是契约：它决定下一次写出的字节。isSeeded 落在 parentSession 之后、
        // delegationDepth 之前——这是上游对象字面量的顺序，不是随意排的。
        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("version", SessionJsonNumber.Of(version)),
            new("id", id),
            new("createdAt", SessionJsonNumber.Of(createdAt)),
        };
        AddIfPresent(entries, record, "cwd");
        AddIfPresent(entries, record, "parentSession");
        entries.Add(new("isSeeded", SessionJsonBoolean.Of(hasSeed)));
        AddIfPresent(entries, record, "origin");
        entries.Add(new("delegationDepth", SessionJsonNumber.Of(delegationDepth)));
        AddIfPresent(entries, record, "agentPreset");

        var header = new SessionFormatHeader(entries, label);
        ReleasedV0Validation.AssertReleasedSessionFormatHeader(header, version);
        return (header, seedLength);
    }

    private static void AddIfPresent(
        List<KeyValuePair<string, SessionJsonValue>> entries,
        SessionJsonObject source,
        string key)
    {
        if (source.Get(key) is { } value)
        {
            entries.Add(new(key, value));
        }
    }
}

/// <summary>已发布 v0/v1 物理行的有状态解码器（上游 <c>scanRows</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它是整条读取路径上唯一"有记忆"的地方</b>：序号稠密性、坏行之后的继续策略、
/// 以及 <c>turn/end</c> 那条特别的提前终止规则。这些都没法塞进逐行函数。
/// </para>
/// <para>
/// <b>可恢复模式的规则是"留第一个坏行，但读到 turn 边界就放弃"。</b> 半截日志最常见的
/// 形态是"写到一半崩了"：尾部一条坏行，前面的全都好。跳过坏行继续读，等于在
/// 一个 <c>turn</c> 中间断开——那样构造出来的会话表面是**错的**（缺了半轮工具调用），
/// 而错得静默。所以一旦踩到坏行，读到一个 <c>turn/end</c> 就立刻抛：宁可报告
/// "这份日志在 seq N 之后不可读"，也不给一份看起来正常、实则残缺的表面。
/// </para>
/// </remarks>
internal sealed class ReleasedArtifactDecoder : ISessionFormatArtifactDecoder
{
    private const string TurnEnd = "turn/end";

    private readonly bool _recoverable;
    private int _rowIndex;
    private long _eventCount;
    private SessionFormatException? _issue;

    internal ReleasedArtifactDecoder(
        SessionFormatHeader header,
        long inheritedEventCount,
        SessionFormatRecovery recovery)
    {
        Header = header;
        HeaderInheritedEventCount = Optional<long>.Of(inheritedEventCount);
        _recoverable = recovery == SessionFormatRecovery.Recoverable;
    }

    /// <inheritdoc />
    public SessionFormatHeader Header { get; }

    /// <inheritdoc />
    public Optional<long> HeaderInheritedEventCount { get; }

    /// <inheritdoc />
    public void DecodeRow(SessionJsonValue rowValue, ISessionFormatMigrationContext context)
    {
        ArgumentNullException.ThrowIfNull(rowValue);
        ArgumentNullException.ThrowIfNull(context);
        var currentRow = _rowIndex++;
        SessionJsonObject? row = null;
        string? rawType = null;
        ReleasedAssistantChunkRun? run = null;
        var packed = false;
        try
        {
            row = ReleasedV0Keys.Record(rowValue, $"released Session row {currentRow}");
            rawType = (row.Get("type") as SessionJsonString)?.Value;
            if (rawType is not null && ReleasedV0Codecs.PackedTags.Contains(rawType))
            {
                packed = true;
                run = DecodePackedRun(row, rawType, currentRow);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Fail(currentRow, error);
            return;
        }

        if (_issue is not null)
        {
            if (!packed && rawType == TurnEnd)
            {
                throw _issue;
            }

            return;
        }

        if (packed)
        {
            if (run!.FirstSeq != _eventCount)
            {
                var packedGap = new SessionFormatException(
                    $"released Session row {currentRow} has seq gap (expected {_eventCount}, got {run.FirstSeq})");
                if (!_recoverable)
                {
                    throw packedGap;
                }

                _issue = packedGap;
                return;
            }

            _eventCount += run.EventCount;
            context.EmitRun(run);
            return;
        }

        var rawSeq = row!.Get("seq");
        if (TryCount(rawSeq) != _eventCount)
        {
            var gap = new SessionFormatException(
                $"released Session row {currentRow} has seq gap (expected {_eventCount}, got {ReleasedV0Js.JsString(rawSeq)})");
            if (!_recoverable)
            {
                throw gap;
            }

            _issue = gap;
            if (rawType == TurnEnd)
            {
                throw gap;
            }

            return;
        }

        SessionFormatEvent decoded;
        try
        {
            decoded = DecodeEvent(row, currentRow);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Fail(currentRow, error);
            return;
        }

        _eventCount += 1;
        context.EmitEvent(decoded);
    }

    /// <inheritdoc />
    public long Finish(ISessionFormatMigrationContext context)
    {
        if (HeaderInheritedEventCount.Or(0) > _eventCount)
        {
            throw new SessionFormatException("Session inheritedEventCount exceeds its event count");
        }

        return HeaderInheritedEventCount.Or(0);
    }

    private static long? TryCount(SessionJsonValue? value) =>
        value is SessionJsonNumber number
            && number.Value >= 0
            && number.Value <= SessionFormatJson.MaxSafeInteger
            && Math.Floor(number.Value) == number.Value
            ? (long)number.Value
            : null;

    private void Fail(int currentRow, Exception error)
    {
        var current = error as SessionFormatException
            ?? new SessionFormatException($"released Session row {currentRow} is malformed", error);
        if (!_recoverable)
        {
            throw current;
        }

        _issue ??= current;
    }

    /// <summary>把一行物理记录解成事件，顺带把区间形式的 <c>sourceEventSeqs</c> 展开回数组。</summary>
    /// <param name="record">物理行。</param>
    /// <param name="rowIndex">行号。</param>
    /// <returns>事件。</returns>
    private static SessionFormatEvent DecodeEvent(SessionJsonObject record, int rowIndex)
    {
        var sources = record.Get("sourceEventSeqs");
        if (sources is null)
        {
            return new SessionFormatEvent(record.Entries);
        }

        var seq = SessionFormatJson.Count(record.Get("seq"), $"released Session row {rowIndex} seq");
        var expanded = DecodeSeqRanges(sources, seq);
        return new SessionFormatEvent(record.With("sourceEventSeqs", expanded).Entries);
    }

    private static SessionJsonArray DecodeSeqRanges(SessionJsonValue value, long maxEntries)
    {
        if (value is not SessionJsonArray array)
        {
            throw new SessionFormatException("sourceEventSeqs must be an array");
        }

        var output = new List<SessionJsonValue>();
        var hasRange = false;
        foreach (var entry in array.Items)
        {
            if (entry is SessionJsonNumber)
            {
                if (output.Count >= maxEntries)
                {
                    throw new SessionFormatException("sourceEventSeqs exceeds its event seq");
                }

                output.Add(SessionJsonNumber.Of(SessionFormatJson.Count(entry, "sourceEventSeqs member")));
                continue;
            }

            if (entry is not SessionJsonArray pair || pair.Items.Count != 2)
            {
                throw new SessionFormatException("sourceEventSeqs range must be a [start, end] pair");
            }

            var start = SessionFormatJson.Count(pair.Items[0], "sourceEventSeqs range start");
            var end = SessionFormatJson.Count(pair.Items[1], "sourceEventSeqs range end");
            if (end < start || end - start + 1 > maxEntries - output.Count)
            {
                throw new SessionFormatException("sourceEventSeqs range exceeds its event seq");
            }

            for (var seq = start; seq <= end; seq++)
            {
                output.Add(SessionJsonNumber.Of(seq));
            }

            hasRange = true;
        }

        if (hasRange)
        {
            for (var index = 1; index < output.Count; index++)
            {
                if (((SessionJsonNumber)output[index]).Value <= ((SessionJsonNumber)output[index - 1]).Value)
                {
                    throw new SessionFormatException("sourceEventSeqs ranges must be strictly increasing");
                }
            }
        }

        return new SessionJsonArray(output);
    }

    private static ReleasedAssistantChunkRun DecodePackedRun(SessionJsonObject row, string type, int rowIndex)
    {
        var label = $"released {type} row {rowIndex}";
        ReleasedV0Keys.Assert(row, ["type", "seq0", "time0", "data"], [], label);
        var seq0 = SessionFormatJson.Count(row.Get("seq0"), $"{label} seq0");
        var time0 = SessionFormatJson.SafeInteger(row.Get("time0"), $"{label} time0");
        var data = ReleasedV0Keys.Record(row.Get("data"), $"{label} data");
        var isTool = type == ReleasedV0Codecs.ToolCallChunks;
        ReleasedV0Keys.Assert(
            data,
            isTool
                ? ["turn", "step", "index", "id", "dt", "args"]
                : ["turn", "step", "index", "dt", "texts"],
            isTool ? ["name"] : [],
            $"{label} data");
        var payload = data.Get(isTool ? "args" : "texts");
        if (payload is not SessionJsonArray members
            || members.Items.Count == 0
            || members.Items.Any(member => member is not SessionJsonString))
        {
            throw new SessionFormatException($"{label} payload must be a non-empty string array");
        }

        var gaps = data.Get("dt");
        if (gaps is not SessionJsonArray gapArray || gapArray.Items.Count != members.Items.Count - 1)
        {
            throw new SessionFormatException($"{label} dt length must match its payload");
        }

        var lastTime = time0;
        foreach (var gap in gapArray.Items)
        {
            var validGap = SessionFormatJson.SafeInteger(gap, $"{label} dt member");
            lastTime = ReleasedV0Js.SafeInteger(lastTime + validGap, $"{label} member time");
        }

        var turn = SessionFormatJson.Count(data.Get("turn"), $"{label} turn");
        var step = SessionFormatJson.Count(data.Get("step"), $"{label} step");
        var chunkIndex = SessionFormatJson.Count(data.Get("index"), $"{label} index");
        string? toolId = null;
        string? toolName = null;
        if (isTool)
        {
            if (data.Get("id") is not SessionJsonString id || id.Value.Length == 0)
            {
                throw new SessionFormatException($"{label} id and optional name must be strings");
            }

            var nameValue = data.Get("name");
            if (nameValue is not null and not SessionJsonString)
            {
                throw new SessionFormatException($"{label} id and optional name must be strings");
            }

            toolId = id.Value;
            toolName = (nameValue as SessionJsonString)?.Value;
        }

        var lastSeq = SessionFormatJson.Count(
            SessionJsonNumber.Of(seq0 + members.Items.Count - 1),
            $"{label} final seq");

        var streamEntries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("type", new SessionJsonString(type)),
            new("time0", SessionJsonNumber.Of(time0)),
            new("index", SessionJsonNumber.Of(chunkIndex)),
            new("dt", gapArray),
        };
        if (isTool)
        {
            streamEntries.Add(new("id", new SessionJsonString(toolId!)));
            if (toolName is not null)
            {
                streamEntries.Add(new("name", new SessionJsonString(toolName)));
            }

            streamEntries.Add(new("args", members));
        }
        else
        {
            streamEntries.Add(new("texts", members));
        }

        return new ReleasedAssistantChunkRun(
            type,
            seq0,
            members.Items.Count,
            turn,
            step,
            lastSeq,
            lastTime,
            new SessionJsonObject(streamEntries),
            members,
            gapArray);
    }
}

/// <summary>已发布 v0 与 v1 的两个 codec。</summary>
public static class ReleasedV0Codecs
{
    /// <summary>v0 的物理布局。</summary>
    public static ISessionFormatCodec V0 { get; } = new ReleasedSessionFormatCodec(0);

    /// <summary>v1 的物理布局（与 v0 同行形状，只有版本号不同）。</summary>
    public static ISessionFormatCodec V1 { get; } = new ReleasedSessionFormatCodec(1);

    /// <summary>紧凑串的 <c>runType</c>。</summary>
    public const string AssistantChunkRunType = "released-assistant-chunks";

    /// <summary>展开出来的事件类型。</summary>
    public const string AssistantChunkType = "assistant/chunk";

    /// <summary>文本 chunk 行的 <c>type</c>。</summary>
    public const string TextChunks = "text-chunks";

    /// <summary>推理 chunk 行的 <c>type</c>。</summary>
    public const string ReasoningChunks = "reasoning-chunks";

    /// <summary>工具调用 chunk 行的 <c>type</c>。</summary>
    public const string ToolCallChunks = "tool-call-chunks";

    /// <summary>三行压缩的 <c>type</c> 集合。</summary>
    public static FrozenSet<string> PackedTags { get; } = new[] { TextChunks, ReasoningChunks, ToolCallChunks }
        .ToFrozenSet(StringComparer.Ordinal);

    /// <summary>按顺序造一个对象。</summary>
    /// <param name="entries">成员。</param>
    /// <returns>对象。</returns>
    internal static SessionJsonObject Of(params (string Key, SessionJsonValue Value)[] entries) =>
        new(entries.Select(entry => new KeyValuePair<string, SessionJsonValue>(entry.Key, entry.Value)));
}
