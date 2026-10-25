namespace Dsh.Session.Format.V2ToV3;

using Dsh.Session.Format.V0ToV1;

/// <summary>v2 序号 → v3 序号的显式重映射（上游 <c>references.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>只改"本产物内"的引用。</b> 投递水位、会话引用的 `capturedThroughSeq`、工作流序号、
/// 压缩串的块下标、`turn`/`step`、工具 JSON 里的数字都**不是**会话序号——
/// 动了它们就是改内容，而迁移只许改坐标。
/// </para>
/// <para>
/// 与 v1→v2 那张表相比，这里多两层：`surfaceOp` 的端点也要重映射（v2 的
/// `{op,start,end}`），而且**生成出来的** `system/message` 也带 `sourceEventSeqs`。
/// </para>
/// </remarks>
public static class V3References
{
    /// <summary>把一条已校验的源事件搬到目标坐标。</summary>
    /// <param name="event">源事件。</param>
    /// <param name="seq">输出位置。</param>
    /// <param name="mapping">更早的源位置到输出位置的映射。</param>
    /// <returns>目标坐标下的事件。</returns>
    /// <exception cref="SessionFormatException">引用不指向更早的源事件。</exception>
    public static SessionFormatEvent RemapEvent(
        SessionFormatEvent @event,
        long seq,
        IReadOnlyList<long> mapping)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(mapping);

        long One(SessionJsonValue? value)
        {
            var source = SessionFormatJson.Count(value, "source event reference");
            if (source >= @event.Seq || source >= mapping.Count)
            {
                throw new SessionFormatException("reference must name an earlier source event");
            }

            return mapping[(int)source];
        }

        SessionJsonArray List(SessionJsonValue? value)
        {
            if (value is not SessionJsonArray array)
            {
                throw new SessionFormatException("sequence references must be an array");
            }

            return new SessionJsonArray([.. array.Items.Select(item => SessionJsonNumber.Of(One(item)))]);
        }

        SessionJsonObject Range(SessionJsonValue? value)
        {
            var source = V3Payload.Record(value, "sequence range");
            return source
                .With("start", SessionJsonNumber.Of(One(source.Get("start"))))
                .With("end", SessionJsonNumber.Of(One(source.Get("end"))));
        }

        var data = V3Payload.Record(@event.Data, @event.Type);
        switch (@event.Type)
        {
            case "command/done":
                if (data.Get("sourceEventSeq") is not null)
                {
                    data = data.With("sourceEventSeq", SessionJsonNumber.Of(One(data.Get("sourceEventSeq"))));
                }

                break;
            case "compaction/summary":
            case "compaction/prune":
                data = data
                    .With("shadowedRange", Range(data.Get("shadowedRange")))
                    .With("shadowedSeqs", List(data.Get("shadowedSeqs")));
                break;
            case "session/title":
            case "session/title-llm-request":
                data = data.With("messageSeqs", List(data.Get("messageSeqs")));
                break;
        }

        var target = @event.With("seq", SessionJsonNumber.Of(seq)).WithData(data);
        if (@event.Get("sourceEventSeqs") is not null)
        {
            target = target.With("sourceEventSeqs", List(@event.Get("sourceEventSeqs")));
        }

        if (@event.Get("surfaceOp") is not null && @event.Get("surfaceOp") is not SessionJsonString { Value: "append" })
        {
            target = target.With("surfaceOp", Range(@event.Get("surfaceOp")));
        }

        return target;
    }
}
