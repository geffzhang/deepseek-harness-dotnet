namespace Dsh.Session.Json;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Format;

/// <summary>把"助手消息 + 精确流"那半边编成落盘 JSON：流记录、chunk、结束原因、重放信封、用量。</summary>
/// <remarks>
/// <para>
/// <b>这一层最容易写错的一条是"少一个键"。</b> <see cref="PackedStreamRun.Members"/> 是本仓的
/// **抽象计算属性**——它只是 <see cref="TextChunksRecord.Texts"/> / <see cref="ToolCallChunksRecord.Args"/>
/// 的别名，上游那两条记录根本没有这个名字。而上游 v4 的 `exactKeys` 判据要求**键集完全相等**，
/// 多出一个 <c>members</c> 的整条记录被拒。所以压缩段必须逐个具体类型手写，
/// 不能"把 <see cref="PackedStreamRun"/> 的公共属性一起序列化"。
/// </para>
/// <para>
/// <b>两条"可选但语义不同"的字段。</b>
/// <see cref="ToolCallDeltaChunk.Name"/> 的 <see langword="null"/> 是"这条 delta 没带名字"
/// （上游 <c>name?: string</c>，整键缺席），空串是"带了名字，名字是空串"（写 <c>""</c>）。
/// 用 <see cref="string.IsNullOrEmpty"/> 把两者合并会丢语义——而这条 delta 恰恰是
/// 压缩记录"能不能并段"的判据之一。
/// </para>
/// </remarks>
internal static class StreamJson
{
    /// <summary>编一串流记录。</summary>
    /// <param name="records">记录。</param>
    /// <returns>JSON 数组。</returns>
    internal static SessionJsonValue EncodeRecords(IReadOnlyList<AssistantStreamRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);

        var items = new List<SessionJsonValue>(records.Count);
        foreach (var record in records)
        {
            items.Add(EncodeRecord(record));
        }

        return new SessionJsonArray(items);
    }

    /// <summary>编一条流记录。</summary>
    /// <param name="record">记录。</param>
    /// <returns>JSON 对象。</returns>
    /// <exception cref="NotSupportedException">记录类型未移植。</exception>
    /// <remarks>
    /// 键序照上游 <c>assistant-stream.ts</c> 的四个对象字面量：
    /// 压缩段一律 <c>type, time0, index, dt,</c> 然后 <c>texts</c>（或 <c>id, name?, args</c>）；
    /// 原始 chunk 是 <c>type, time, chunk</c>。
    /// </remarks>
    internal static SessionJsonValue EncodeRecord(AssistantStreamRecord record) => record switch
    {
        TextChunksRecord text => SessionJson.Object(
            ("type", new SessionJsonString("text-chunks")),
            ("time0", SessionJsonNumber.Of(text.Time0)),
            ("index", SessionJsonNumber.Of((long)text.Index)),
            ("dt", EncodeNumbers(text.Dt)),
            ("texts", EncodeStrings(text.Texts))),

        ReasoningChunksRecord reasoning => SessionJson.Object(
            ("type", new SessionJsonString("reasoning-chunks")),
            ("time0", SessionJsonNumber.Of(reasoning.Time0)),
            ("index", SessionJsonNumber.Of((long)reasoning.Index)),
            ("dt", EncodeNumbers(reasoning.Dt)),
            ("texts", EncodeStrings(reasoning.Texts))),

        // name 缺席与空串不同义：上游 `name?: string`，absent ≠ ''。
        ToolCallChunksRecord call => call.Name is null
            ? SessionJson.Object(
                ("type", new SessionJsonString("tool-call-chunks")),
                ("time0", SessionJsonNumber.Of(call.Time0)),
                ("index", SessionJsonNumber.Of((long)call.Index)),
                ("dt", EncodeNumbers(call.Dt)),
                ("id", new SessionJsonString(call.Id.Value)),
                ("args", EncodeStrings(call.Args)))
            : SessionJson.Object(
                ("type", new SessionJsonString("tool-call-chunks")),
                ("time0", SessionJsonNumber.Of(call.Time0)),
                ("index", SessionJsonNumber.Of((long)call.Index)),
                ("dt", EncodeNumbers(call.Dt)),
                ("id", new SessionJsonString(call.Id.Value)),
                ("name", new SessionJsonString(call.Name)),
                ("args", EncodeStrings(call.Args))),

        RawChunkRecord raw => SessionJson.Object(
            ("type", new SessionJsonString("chunk")),
            ("time", SessionJsonNumber.Of(raw.Time)),
            ("chunk", EncodeChunk(raw.Chunk))),

        _ => throw new NotSupportedException(
            $"assistant stream record \"{record.GetType().Name}\" is not bridged (B3.1h1d); refusing to write a half-encoded row"),
    };

    /// <summary>编一个流 chunk。</summary>
    /// <param name="chunk">chunk。</param>
    /// <returns>JSON 对象。</returns>
    /// <exception cref="NotSupportedException">chunk 类型未移植。</exception>
    /// <remarks>
    /// <b>七个 chunk 都是"<c>type</c> 在前、载荷按上游字面量顺序"。</b>
    /// <c>tool-call-delta</c> 的 <c>name</c> 是唯一可选键；
    /// <c>finish</c> 的 <c>replayState</c> 同样是可选键，且信封内部还有一层可选 <c>blocks</c>。
    /// </remarks>
    internal static SessionJsonValue EncodeChunk(StreamChunk chunk) => chunk switch
    {
        BlockStartChunk start => SessionJson.Object(
            ("type", new SessionJsonString(start.Type)),
            ("index", SessionJsonNumber.Of((long)start.Index)),
            ("blockType", new SessionJsonString(start.BlockType))),

        TextDeltaChunk text => SessionJson.Object(
            ("type", new SessionJsonString(text.Type)),
            ("index", SessionJsonNumber.Of((long)text.Index)),
            ("text", new SessionJsonString(text.Text))),

        ReasoningDeltaChunk reasoning => SessionJson.Object(
            ("type", new SessionJsonString(reasoning.Type)),
            ("index", SessionJsonNumber.Of((long)reasoning.Index)),
            ("text", new SessionJsonString(reasoning.Text))),

        ToolCallDeltaChunk call => call.Name is null
            ? SessionJson.Object(
                ("type", new SessionJsonString(call.Type)),
                ("index", SessionJsonNumber.Of((long)call.Index)),
                ("id", new SessionJsonString(call.Id.Value)),
                ("argumentsDelta", new SessionJsonString(call.ArgumentsDelta)))
            : SessionJson.Object(
                ("type", new SessionJsonString(call.Type)),
                ("index", SessionJsonNumber.Of((long)call.Index)),
                ("id", new SessionJsonString(call.Id.Value)),
                ("name", new SessionJsonString(call.Name)),
                ("argumentsDelta", new SessionJsonString(call.ArgumentsDelta))),

        BlockEndChunk end => SessionJson.Object(
            ("type", new SessionJsonString(end.Type)),
            ("index", SessionJsonNumber.Of((long)end.Index)),
            ("block", MessageJson.EncodeBlock(end.Block))),

        UsageChunk usage => SessionJson.Object(
            ("type", new SessionJsonString(usage.Type)),
            ("usage", EncodeUsage(usage.Usage))),

        FinishChunk finish => finish.ReplayState is null
            ? SessionJson.Object(
                ("type", new SessionJsonString(finish.Type)),
                ("reason", EncodeFinishReason(finish.Reason)))
            : SessionJson.Object(
                ("type", new SessionJsonString(finish.Type)),
                ("reason", EncodeFinishReason(finish.Reason)),
                ("replayState", EncodeReplayEnvelope(finish.ReplayState))),

        _ => throw new NotSupportedException(
            $"stream chunk \"{chunk.Type}\" is not bridged (B3.1h1d); refusing to write a half-encoded row"),
    };

    /// <summary>编一份 token 记账。</summary>
    /// <param name="usage">记账。</param>
    /// <returns>JSON 对象。</returns>
    /// <remarks>
    /// <b>五个可选计数是"缺席"而不是"零"。</b> 上游的语义是"适配器没报告这一项"，
    /// 写成 0 会让 token 计量把"未知"当成"零消耗"，于是报表里的合计永远小于实际。
    /// </remarks>
    internal static SessionJsonValue EncodeUsage(TokenUsage usage)
    {
        ArgumentNullException.ThrowIfNull(usage);

        List<KeyValuePair<string, SessionJsonValue>> entries =
        [
            new("inputTokens", SessionJsonNumber.Of(usage.InputTokens)),
            new("outputTokens", SessionJsonNumber.Of(usage.OutputTokens)),
        ];

        if (usage.TotalTokens is { } total)
        {
            entries.Add(new("totalTokens", SessionJsonNumber.Of(total)));
        }

        if (usage.CacheReadTokens is { } cacheRead)
        {
            entries.Add(new("cacheReadTokens", SessionJsonNumber.Of(cacheRead)));
        }

        if (usage.CacheWriteTokens is { } cacheWrite)
        {
            entries.Add(new("cacheWriteTokens", SessionJsonNumber.Of(cacheWrite)));
        }

        if (usage.ReasoningTokens is { } reasoning)
        {
            entries.Add(new("reasoningTokens", SessionJsonNumber.Of(reasoning)));
        }

        return new SessionJsonObject(entries);
    }

    /// <summary>编一个结束原因。</summary>
    /// <param name="reason">原因。</param>
    /// <returns>JSON 对象。</returns>
    /// <exception cref="NotSupportedException">原因类型未移植。</exception>
    /// <remarks>
    /// 五个变体里只有 <c>aborted</c> 与 <c>error</c> 带载荷，载荷字段名都是 <c>failure</c>
    /// ——不是 <c>error</c>。这与 <c>turn/end</c> 的 <c>error</c> 字段**同名不同字**，
    /// 两处照各自的上游类型写，不要统一。
    /// </remarks>
    internal static SessionJsonValue EncodeFinishReason(FinishReason reason)
    {
        ArgumentNullException.ThrowIfNull(reason);

        return reason switch
        {
            AbortedFinish aborted => SessionJson.Object(
                ("kind", new SessionJsonString(aborted.Kind)),
                ("failure", ScalarJson.EncodeFailure(aborted.Failure))),

            ErrorFinish error => SessionJson.Object(
                ("kind", new SessionJsonString(error.Kind)),
                ("failure", ScalarJson.EncodeFailure(error.Failure))),

            StopFinish or ToolCallsFinish or MaxTokensFinish =>
                SessionJson.Object(("kind", new SessionJsonString(reason.Kind))),

            _ => throw new NotSupportedException(
                $"finish reason \"{reason.GetType().Name}\" is not bridged (B3.1h1d); refusing to write a half-encoded row"),
        };
    }

    /// <summary>编一个重放信封。</summary>
    /// <param name="envelope">信封。</param>
    /// <returns>JSON 对象。</returns>
    /// <remarks>
    /// <b><c>blocks</c> 缺席与空数组不同义。</b> 缺席表示"这个适配器的元数据与块结构无关，
    /// 信封原样穿过装配"；空数组表示"元数据与块有关，但一块都没发出"。
    /// 上游装配靠这个区别决定要不要在丢块时同步丢元数据，合并两者会让它丢掉不该丢的。
    /// </remarks>
    private static SessionJsonValue EncodeReplayEnvelope(ReplayEnvelope envelope) =>
        envelope.Blocks is null
            ? SessionJson.Object(
                ("response", ClrJson.ToJson(envelope.Response)))
            : SessionJson.Object(
                ("response", ClrJson.ToJson(envelope.Response)),
                ("blocks", EncodeValues(envelope.Blocks)));

    private static SessionJsonValue EncodeNumbers(IReadOnlyList<long> values)
    {
        var items = new List<SessionJsonValue>(values.Count);
        foreach (var value in values)
        {
            items.Add(SessionJsonNumber.Of(value));
        }

        return new SessionJsonArray(items);
    }

    private static SessionJsonValue EncodeStrings(IReadOnlyList<string> values)
    {
        var items = new List<SessionJsonValue>(values.Count);
        foreach (var value in values)
        {
            items.Add(new SessionJsonString(value));
        }

        return new SessionJsonArray(items);
    }

    private static SessionJsonValue EncodeValues(IReadOnlyList<object?> values)
    {
        var items = new List<SessionJsonValue>(values.Count);
        foreach (var value in values)
        {
            items.Add(ClrJson.ToJson(value));
        }

        return new SessionJsonArray(items);
    }
}
