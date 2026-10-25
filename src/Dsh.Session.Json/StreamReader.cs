namespace Dsh.Session.Json;

using Dsh.Ai;
using Dsh.Session.Format;

/// <summary>把落盘 JSON 读回"助手消息 + 精确流"那半边：流记录、chunk、用量、重放信封。</summary>
/// <remarks>
/// <para>
/// <b>压缩段逐字段读，绝不"按属性名批量装配"。</b> 上游那三条记录的字段名是
/// <c>texts</c>/<c>args</c>，而本仓的 <see cref="PackedStreamRun"/> 还多一个计算属性
/// <c>Members</c>——批量装配会把它当成一个可写字段去找，症状是"读自己的日志也缺字段"。
/// 逐个具体类型手写，是这一层唯一能保证"读的键恰好是写的键"的写法。
/// </para>
/// <para>
/// <b><c>name</c> 的缺席与空串在读一侧同样是两件事。</b> 缺席读成
/// <see langword="null"/>（这条 delta 没带名字），空串读成空串（带了名字，名字是空的）。
/// 合并两者会毁掉打包判据：多条参数 delta 会因为"有的带名字有的不带"被判成不同段。
/// </para>
/// </remarks>
internal static class StreamReader
{
    /// <summary>读一串流记录。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>流记录。</returns>
    internal static IReadOnlyList<AssistantStreamRecord> ReadRecords(SessionJsonValue value, string subject)
    {
        var items = SessionJsonRead.Array(value, subject + " stream");

        var records = new List<AssistantStreamRecord>(items.Count);
        foreach (var item in items)
        {
            records.Add(ReadRecord(item, subject));
        }

        return records;
    }

    /// <summary>读一条流记录。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>记录。</returns>
    /// <exception cref="SessionFormatException">认不出的 <c>type</c>。</exception>
    internal static AssistantStreamRecord ReadRecord(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " stream record");
        var type = SessionJsonRead.Text(
            SessionJsonRead.Required(source, "type", subject),
            subject + " stream record type");

        return type switch
        {
            StreamRecordTypes.TextChunks => new TextChunksRecord(
                SessionJsonRead.Integer(SessionJsonRead.Required(source, "time0", subject), subject + " time0"),
                SessionJsonRead.Int32(SessionJsonRead.Required(source, "index", subject), subject + " index"),
                ReadIntegers(SessionJsonRead.Required(source, "dt", subject), subject + " dt"),
                ReadStrings(SessionJsonRead.Required(source, "texts", subject), subject + " texts")),

            StreamRecordTypes.ReasoningChunks => new ReasoningChunksRecord(
                SessionJsonRead.Integer(SessionJsonRead.Required(source, "time0", subject), subject + " time0"),
                SessionJsonRead.Int32(SessionJsonRead.Required(source, "index", subject), subject + " index"),
                ReadIntegers(SessionJsonRead.Required(source, "dt", subject), subject + " dt"),
                ReadStrings(SessionJsonRead.Required(source, "texts", subject), subject + " texts")),

            StreamRecordTypes.ToolCallChunks => new ToolCallChunksRecord(
                SessionJsonRead.Integer(SessionJsonRead.Required(source, "time0", subject), subject + " time0"),
                SessionJsonRead.Int32(SessionJsonRead.Required(source, "index", subject), subject + " index"),
                ReadIntegers(SessionJsonRead.Required(source, "dt", subject), subject + " dt"),
                new ToolCallId(SessionJsonRead.Text(SessionJsonRead.Required(source, "id", subject), subject + " tool call id")),
                SessionJsonRead.Optional(source, "name") is { } name
                    ? SessionJsonRead.Text(name, subject + " tool call name")
                    : null,
                ReadStrings(SessionJsonRead.Required(source, "args", subject), subject + " args")),

            StreamRecordTypes.RawChunk => new RawChunkRecord(
                SessionJsonRead.Integer(SessionJsonRead.Required(source, "time", subject), subject + " time"),
                ReadChunk(SessionJsonRead.Required(source, "chunk", subject), subject)),

            _ => throw new SessionFormatException(
                $"assistant stream record type \"{type}\" is not bridged; refusing to read a half-understood row"),
        };
    }

    /// <summary>读一个流 chunk。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>chunk。</returns>
    /// <exception cref="SessionFormatException">认不出的 <c>type</c>。</exception>
    internal static StreamChunk ReadChunk(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " stream chunk");
        var type = SessionJsonRead.Text(
            SessionJsonRead.Required(source, "type", subject),
            subject + " stream chunk type");

        return type switch
        {
            StreamChunkTypes.BlockStart => new BlockStartChunk(
                SessionJsonRead.Int32(SessionJsonRead.Required(source, "index", subject), subject + " index"),
                SessionJsonRead.Text(SessionJsonRead.Required(source, "blockType", subject), subject + " blockType")),

            StreamChunkTypes.TextDelta => new TextDeltaChunk(
                SessionJsonRead.Int32(SessionJsonRead.Required(source, "index", subject), subject + " index"),
                SessionJsonRead.Text(SessionJsonRead.Required(source, "text", subject), subject + " text")),

            StreamChunkTypes.ReasoningDelta => new ReasoningDeltaChunk(
                SessionJsonRead.Int32(SessionJsonRead.Required(source, "index", subject), subject + " index"),
                SessionJsonRead.Text(SessionJsonRead.Required(source, "text", subject), subject + " text")),

            StreamChunkTypes.ToolCallDelta => new ToolCallDeltaChunk(
                SessionJsonRead.Int32(SessionJsonRead.Required(source, "index", subject), subject + " index"),
                new ToolCallId(SessionJsonRead.Text(SessionJsonRead.Required(source, "id", subject), subject + " tool call id")),
                SessionJsonRead.Optional(source, "name") is { } name
                    ? SessionJsonRead.Text(name, subject + " tool call name")
                    : null,
                SessionJsonRead.Text(SessionJsonRead.Required(source, "argumentsDelta", subject), subject + " argumentsDelta")),

            StreamChunkTypes.BlockEnd => new BlockEndChunk(
                SessionJsonRead.Int32(SessionJsonRead.Required(source, "index", subject), subject + " index"),
                MessageReader.ReadBlock(SessionJsonRead.Required(source, "block", subject), subject)),

            StreamChunkTypes.Usage => new UsageChunk(
                ReadUsage(SessionJsonRead.Required(source, "usage", subject), subject)),

            StreamChunkTypes.Finish => new FinishChunk(
                ScalarReader.ReadFinishReason(SessionJsonRead.Required(source, "reason", subject), subject),
                SessionJsonRead.Optional(source, "replayState") is { } envelope
                    ? ReadEnvelope(envelope, subject)
                    : null),

            _ => throw new SessionFormatException(
                $"stream chunk type \"{type}\" is not bridged; refusing to read a half-understood row"),
        };
    }

    /// <summary>读一份 token 记账。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>记账。</returns>
    /// <remarks>
    /// <b>四个可选计数缺席时读成 <see langword="null"/>，不是零。</b> 缺席的含义是
    /// "适配器没报告这一项"；读成零会让计量把"未知"记成"零消耗"，
    /// 而这个错误只会在报表里表现为"合计偏小一点点"。
    /// </remarks>
    internal static TokenUsage ReadUsage(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " usage");

        return new TokenUsage(
            SessionJsonRead.Integer(SessionJsonRead.Required(source, "inputTokens", subject), subject + " inputTokens"),
            SessionJsonRead.Integer(SessionJsonRead.Required(source, "outputTokens", subject), subject + " outputTokens"),
            SessionJsonRead.OptionalInteger(source, "totalTokens", subject + " totalTokens"),
            SessionJsonRead.OptionalInteger(source, "cacheReadTokens", subject + " cacheReadTokens"),
            SessionJsonRead.OptionalInteger(source, "cacheWriteTokens", subject + " cacheWriteTokens"),
            SessionJsonRead.OptionalInteger(source, "reasoningTokens", subject + " reasoningTokens"));
    }

    /// <summary>读一个重放信封。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>信封。</returns>
    /// <remarks>
    /// <b><c>blocks</c> 缺席读成 <see langword="null"/>，与空数组不同义。</b>
    /// 缺席表示"这个适配器的元数据与块结构无关，信封原样穿过装配"；
    /// 空数组表示"元数据与块有关，但一块都没发出"。差别落在装配丢块时要不要同步丢元数据上。
    /// </remarks>
    internal static ReplayEnvelope ReadEnvelope(SessionJsonValue value, string subject)
    {
        var source = SessionJsonRead.Object(value, subject + " replay state");

        IReadOnlyList<object?>? blocks = null;
        if (SessionJsonRead.Optional(source, "blocks") is { } declared)
        {
            var items = SessionJsonRead.Array(declared, subject + " replay blocks");
            var list = new List<object?>(items.Count);
            foreach (var item in items)
            {
                list.Add(SessionJsonRead.ToClr(item));
            }

            blocks = list;
        }

        // response 是必填键，但它的值可以是 JSON null——那不表示"没写"，而表示
        // "适配器没有响应级元数据"。所以判据是键在不在，不是值是不是 null。
        return new ReplayEnvelope(
            SessionJsonRead.ToClr(SessionJsonRead.Required(source, "response", subject)),
            blocks);
    }

    private static IReadOnlyList<long> ReadIntegers(SessionJsonValue value, string label)
    {
        var items = SessionJsonRead.Array(value, label);
        var numbers = new List<long>(items.Count);
        foreach (var item in items)
        {
            numbers.Add(SessionJsonRead.Integer(item, label));
        }

        return numbers;
    }

    private static IReadOnlyList<string> ReadStrings(SessionJsonValue value, string label)
    {
        var items = SessionJsonRead.Array(value, label);
        var texts = new List<string>(items.Count);
        foreach (var item in items)
        {
            texts.Add(SessionJsonRead.Text(item, label));
        }

        return texts;
    }

    /// <summary>流记录的四个 <c>type</c> 字面量。</summary>
    /// <remarks>
    /// 写一侧这四个是内联字面量（压缩段在上游没有"类型标签"这个概念，它只是判别字段的值），
    /// 所以读一侧也照写。两处都不引用某个常量类——那样会暗示"这个标签有个权威定义"，
    /// 而它其实只存在于两边的字面量里。
    /// </remarks>
    private static class StreamRecordTypes
    {
        internal const string TextChunks = "text-chunks";
        internal const string ReasoningChunks = "reasoning-chunks";
        internal const string ToolCallChunks = "tool-call-chunks";
        internal const string RawChunk = "chunk";
    }

    /// <summary>七个 chunk 的 <c>type</c> 字面量。</summary>
    /// <remarks>
    /// 写一侧取 <see cref="StreamChunk.Type"/>；读一侧需要编译期常量。对齐由
    /// <c>StreamReaderTests</c> 里那条"七个 chunk 类型的 <c>Type</c> 与这里逐字相等"的用例钉住。
    /// </remarks>
    private static class StreamChunkTypes
    {
        internal const string BlockStart = "block-start";
        internal const string TextDelta = "text-delta";
        internal const string ReasoningDelta = "reasoning-delta";
        internal const string ToolCallDelta = "tool-call-delta";
        internal const string BlockEnd = "block-end";
        internal const string Usage = "usage";
        internal const string Finish = "finish";
    }
}
