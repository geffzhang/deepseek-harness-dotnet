namespace Dsh.Session.Format.V1ToV2;

using Dsh.Session.Format.V0ToV1;

/// <summary>把逐条 <c>assistant/chunk</c> 压成 v2 的紧凑 <c>stream</c>（上游 <c>AssistantStreamAccumulator</c> 的 v2 侧用法）。</summary>
/// <remarks>
/// <para>
/// <b>为什么这里不是直接用 <c>Dsh.Ai.AssistantStreamAccumulator</c>。</b>
/// 上游那行是 <c>accumulator.push({ time, chunk: data['chunk'] as StreamChunk })</c>——
/// 一个**零成本**的强转，因为 JS 的对象是结构类型：`{type:'text-delta',index,text}` 既是
/// JSON 也是 `StreamChunk`。本仓的 <c>StreamChunk</c> 是闭类型层次，要交给累加器就必须先写
/// 一整套 `ContentBlock`/`TokenUsage`/`FinishReason`/`ReplayEnvelope` 的 JSON 桥；
/// 而那套桥属于**类型化事件层**（`Dsh.Session` 那侧），放进格式层会把依赖方向倒过来
/// ——格式层现在的全部价值就是"不认识任何具体类型"（见 `SessionFormatEvent` 的注释）。
/// 于是这里按上游逐行重写打包规则（约 60 行，判据就是"字节一样"），
/// 另有一条测试拿 <c>Dsh.Ai</c> 的累加器做对照（`C131`）。
/// </para>
/// <para>
/// <b>打包规则本身是"合并窗口"，不是"把同类归并"。</b> 只有"上一条记录类型相同、
/// 块下标相同、时间差是安全整数、工具调用连 id 与 name 的**有无**都相同"时才合并；
/// 否则新开一条。所以同一段流里可以出现两条 <c>text-chunks</c>（因为中间换了块下标），
/// 而它们不能合并——合并了就丢了块边界，展开回去的消息会错。
/// </para>
/// <para>
/// <b>原文 chunk 一律原样穿过。</b> <c>block-start</c>/<c>block-end</c>/<c>usage</c>/<c>finish</c>
/// 不做任何压缩，连 <c>block-end</c> 里那个装配好的块都原样存着。上游也一样：
/// 压缩只针对 delta，因为只有 delta 是"很多条同样形状的小东西"。
/// </para>
/// </remarks>
internal sealed class SessionStreamPacker
{
    private const string TextChunks = ReleasedV0Codecs.TextChunks;
    private const string ReasoningChunks = ReleasedV0Codecs.ReasoningChunks;
    private const string ToolCallChunks = ReleasedV0Codecs.ToolCallChunks;

    private readonly List<PackedStreamRecord> _records = [];

    /// <summary>把一条逐条 chunk 加进紧凑流。</summary>
    /// <param name="chunk">chunk 载荷。</param>
    /// <param name="time">这条 chunk 的时刻。</param>
    internal void Push(SessionJsonObject chunk, long time)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        var previous = _records.Count == 0 ? null : _records[^1];
        switch (chunk.Get("type"))
        {
            case SessionJsonString { Value: "text-delta" }:
            case SessionJsonString { Value: "reasoning-delta" }:
            {
                var kind = chunk.Get("type") is SessionJsonString { Value: "text-delta" }
                    ? TextChunks
                    : ReasoningChunks;
                var index = SafeIndex(chunk.Get("index"), kind);
                var text = chunk.Get("text") as SessionJsonString
                    ?? throw new SessionFormatException("assistant delta text must be a string");
                var gap = previous is not null && previous.Kind == kind
                    ? SafeGap(previous.LastTime, time)
                    : null;
                if (previous is not null && previous.Kind == kind && previous.Index == index && gap is not null)
                {
                    previous.Dt.Add(gap.Value);
                    previous.Members.Add(text.Value);
                    previous.LastTime = time;
                    return;
                }

                _records.Add(PackedStreamRecord.Packed(kind, time, index, [], [text.Value], time));
                return;
            }

            case SessionJsonString { Value: "tool-call-delta" }:
            {
                var index = SafeIndex(chunk.Get("index"), "tool-call-delta");
                var id = chunk.Get("id") as SessionJsonString
                    ?? throw new SessionFormatException("tool-call-delta id must be a string");
                if (chunk.ContainsKey("name") && chunk.Get("name") is not SessionJsonString)
                {
                    throw new SessionFormatException("tool-call-delta name must be a string");
                }

                var argumentsDelta = chunk.Get("argumentsDelta") as SessionJsonString
                    ?? throw new SessionFormatException("tool-call-delta argumentsDelta must be a string");
                var hasName = chunk.ContainsKey("name");
                var name = (chunk.Get("name") as SessionJsonString)?.Value;

                // 空 id 或空名字的调用不是一条可合并的 delta：它可能是一条"说不清是谁"的
                // 残留，压进同一条记录会把两个不同的调用缝在一起。
                if (id.Value.Length == 0 || name is "")
                {
                    _records.Add(PackedStreamRecord.Raw(time, chunk));
                    return;
                }

                var gap = previous?.Kind == ToolCallChunks ? SafeGap(previous.LastTime, time) : null;
                var sameName = previous?.Kind == ToolCallChunks
                    && previous.HasName == hasName
                    && previous.Name == name;
                if (previous is not null && previous.Kind == ToolCallChunks
                    && previous.Index == index
                    && previous.Id == id.Value
                    && sameName
                    && gap is not null)
                {
                    previous.Dt.Add(gap.Value);
                    previous.Members.Add(argumentsDelta.Value);
                    previous.LastTime = time;
                    return;
                }

                _records.Add(PackedStreamRecord.Packed(
                    ToolCallChunks, time, index, [], [argumentsDelta.Value], time, id.Value, hasName, name));
                return;
            }

            case SessionJsonString { Value: "block-start" }:
            case SessionJsonString { Value: "block-end" }:
            case SessionJsonString { Value: "usage" }:
            case SessionJsonString { Value: "finish" }:
                _records.Add(PackedStreamRecord.Raw(time, chunk));
                return;

            default:
                throw new SessionFormatException(
                    $"assistant/chunk has unknown stream chunk type {ReleasedV0Js.JsonString(chunk.Get("type"))}");
        }
    }

    /// <summary>把一段 v1 紧凑串接进流里（它已经是打包形状，只需合并窗口）。</summary>
    /// <param name="stream">串里的紧凑记录。</param>
    /// <param name="lastTime">这段串最后一个成员的时刻。</param>
    internal void AppendRun(SessionJsonObject stream, long lastTime)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var kind = (stream.Get("type") as SessionJsonString)?.Value
            ?? throw new SessionFormatException("assistant/chunk run type must be a string");
        if (kind is not (TextChunks or ReasoningChunks or ToolCallChunks))
        {
            throw new SessionFormatException($"assistant/chunk run has unknown type {ReleasedV0Js.JsonString(stream.Get("type"))}");
        }

        var record = PackedStreamRecord.FromRun(stream, kind, lastTime);
        var previous = _records.Count == 0 ? null : _records[^1];
        if (previous is null || previous.Kind != record.Kind)
        {
            _records.Add(record);
            return;
        }

        var gap = SafeGap(previous.LastTime, record.Time0);
        if (previous.Index != record.Index || gap is null)
        {
            _records.Add(record);
            return;
        }

        if (record.Kind == ToolCallChunks)
        {
            if (previous.Id != record.Id || previous.HasName != record.HasName || previous.Name != record.Name)
            {
                _records.Add(record);
                return;
            }
        }

        previous.Dt.Add(gap.Value);
        previous.Dt.AddRange(record.Dt);
        previous.Members.AddRange(record.Members);
        previous.LastTime = lastTime;
    }

    /// <summary>把紧凑流渲染成可写出的 JSON 数组。</summary>
    /// <returns>紧凑记录数组。</returns>
    internal SessionJsonArray Render() => new([.. _records.Select(record => record.Render())]);

    private static long SafeIndex(SessionJsonValue? value, string label)
    {
        var index = SessionFormatJson.Count(value, $"{label} index");
        if (index < 0)
        {
            throw new SessionFormatException($"{label} index must be a non-negative safe integer");
        }

        return index;
    }

    /// <summary>两个时刻之间的间隔；不是安全整数就当"接不上"。</summary>
    /// <param name="previous">上一条的时刻。</param>
    /// <param name="next">这一条的时刻。</param>
    /// <returns>间隔，或 <see langword="null"/>。</returns>
    /// <remarks>
    /// 上游写的是 <c>Number.isSafeInteger(gap) &amp;&amp; previous + gap === next</c>——
    /// 第二个条件是防浮点加法丢精度的：两个安全整数相减可能超出安全整数范围，
    /// 那样再加回去就不一定等于原来的数。本仓是 <see cref="long"/>，溢出会抛，
    /// 所以用 <c>checked</c> 把它变成"接不上"而不是"算错"。
    /// </remarks>
    private static long? SafeGap(long previous, long next)
    {
        try
        {
            var gap = checked(next - previous);
            if (Math.Abs(gap) > SessionFormatJson.MaxSafeInteger)
            {
                return null;
            }

            return checked(previous + gap) == next ? gap : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }
}

/// <summary>紧凑流里的一条记录（上游 <c>AssistantStreamRecord</c> 的可变版本）。</summary>
internal sealed class PackedStreamRecord
{
    internal const string ToolCallChunksKind = ReleasedV0Codecs.ToolCallChunks;

    private PackedStreamRecord(
        string kind,
        long time0,
        long index,
        List<long> dt,
        List<string> members,
        long lastTime,
        string? id,
        bool hasName,
        string? name,
        SessionJsonObject? rawChunk)
    {
        Kind = kind;
        Time0 = time0;
        Index = index;
        Dt = dt;
        Members = members;
        LastTime = lastTime;
        Id = id;
        HasName = hasName;
        Name = name;
        RawChunk = rawChunk;
    }

    internal string Kind { get; }

    internal long Time0 { get; }

    internal long Index { get; }

    internal List<long> Dt { get; }

    internal List<string> Members { get; }

    internal long LastTime { get; set; }

    internal string? Id { get; }

    internal bool HasName { get; }

    internal string? Name { get; }

    internal SessionJsonObject? RawChunk { get; }

    internal bool IsRaw => RawChunk is not null;

    internal static PackedStreamRecord Packed(
        string kind,
        long time0,
        long index,
        List<long> dt,
        List<string> members,
        long lastTime,
        string? id = null,
        bool hasName = false,
        string? name = null) =>
        new(kind, time0, index, dt, members, lastTime, id, hasName, name, null);

    internal static PackedStreamRecord Raw(long time, SessionJsonObject chunk) =>
        new("chunk", time, 0, [], [], time, null, false, null, chunk);

    internal static PackedStreamRecord FromRun(SessionJsonObject stream, string kind, long lastTime)
    {
        var index = SessionFormatJson.Count(stream.Get("index"), $"assistant/chunk {kind} index");

        // 时间是"安全整数"，不是"计数"：紧凑串可以带着负的时间戳读进来
        // （上游 `decodePackedRun` 用的是 `sessionFormatSafeInteger`）。这里写成 `Count`
        // 会把一份合法的 v1 日志判成坏的。
        var time0 = SessionFormatJson.SafeInteger(stream.Get("time0"), $"assistant/chunk {kind} time0");
        if (stream.Get("dt") is not SessionJsonArray gaps)
        {
            throw new SessionFormatException($"assistant/chunk {kind} dt must be an array");
        }

        var dt = new List<long>(gaps.Items.Count);
        foreach (var gap in gaps.Items)
        {
            dt.Add(SessionFormatJson.SafeInteger(gap, $"assistant/chunk {kind} dt member"));
        }

        var payload = stream.Get(kind == ToolCallChunksKind ? "args" : "texts");
        if (payload is not SessionJsonArray members || members.Items.Count == 0
            || members.Items.Any(member => member is not SessionJsonString))
        {
            throw new SessionFormatException($"assistant/chunk {kind} payload must be a non-empty string array");
        }

        var strings = members.Items.Select(member => ((SessionJsonString)member).Value).ToList();
        if (kind != ToolCallChunksKind)
        {
            return Packed(kind, time0, index, dt, strings, lastTime);
        }

        var id = (stream.Get("id") as SessionJsonString)?.Value
            ?? throw new SessionFormatException("assistant/chunk tool-call-chunks id must be a string");
        var hasName = stream.ContainsKey("name");
        if (hasName && stream.Get("name") is not SessionJsonString)
        {
            throw new SessionFormatException("assistant/chunk tool-call-chunks name must be a string");
        }

        return Packed(kind, time0, index, dt, strings, lastTime, id, hasName,
            (stream.Get("name") as SessionJsonString)?.Value);
    }

    /// <summary>渲染成一条紧凑记录；键序即写出顺序。</summary>
    /// <returns>紧凑记录。</returns>
    internal SessionJsonObject Render()
    {
        if (RawChunk is not null)
        {
            return new SessionJsonObject(
            [
                new("type", new SessionJsonString("chunk")),
                new("time", SessionJsonNumber.Of(Time0)),
                new("chunk", RawChunk),
            ]);
        }

        var entries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("type", new SessionJsonString(Kind)),
            new("time0", SessionJsonNumber.Of(Time0)),
            new("index", SessionJsonNumber.Of(Index)),
            new("dt", new SessionJsonArray([.. Dt.Select(SessionJsonNumber.Of)])),
        };
        if (Kind == ToolCallChunksKind)
        {
            entries.Add(new("id", new SessionJsonString(Id!)));
            if (HasName)
            {
                entries.Add(new("name", new SessionJsonString(Name!)));
            }

            entries.Add(new("args", new SessionJsonArray([.. Members.Select(member => new SessionJsonString(member))])));
        }
        else
        {
            entries.Add(new("texts", new SessionJsonArray([.. Members.Select(member => new SessionJsonString(member))])));
        }

        return new SessionJsonObject(entries);
    }
}
