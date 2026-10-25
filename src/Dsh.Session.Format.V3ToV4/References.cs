namespace Dsh.Session.Format.V3ToV4;

using Dsh.Session.Format;

/// <summary>插入一条"中断的轮次结束"之后，重映射 v3 的本地引用（上游 <c>references.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这一代只做一件事，但它会改变坐标。</b> v3 日志里"下一轮开始了、上一轮没结束"
/// 是一种合法状态（进程被杀），v4 要求轮次边界成对——所以迁移会**插入**一条
/// <c>turn/end</c>。插进去之后，它后面所有事件的目标序号都比源序号大 1，
/// 而事件之间的引用（指向**源**序号）必须跟着搬到目标序号。
/// </para>
/// <para>
/// <b>映射表只记"已经搬过去的事件"。</b> 引用必须指向更早的事件，所以查表时源序号
/// 一定已经在表里；查不到或指向自己/未来都是硬错误——不猜。
/// </para>
/// <para>
/// <b>五个槽位，五个都不许漏：</b> <c>command/done.sourceEventSeq</c>、
/// <c>compaction/{summary,prune}</c> 的 <c>shadowedRange</c>+<c>shadowedSeqs</c>、
/// <c>session/title*</c> 的 <c>messageSeqs</c>、<c>image/offload</c> 的 <c>targets[].seq</c>，
/// 以及**信封自己**的 <c>sourceEventSeqs</c> 与 <c>surfaceOp</c> 端点。
/// 上游的重映射表之所以一张就够，是因为这五处都读同一张映射。
/// </para>
/// <para>
/// <b>序号没变时返回同一实例。</b> 没有插入就没有重映射，此时连副本都不该造——
/// "恒等"是这一代的常态（绝大多数日志不需要插入）。
/// </para>
/// </remarks>
public static class V4References
{
    /// <summary>把一条 v3 事件的本地引用搬到目标坐标。</summary>
    /// <param name="event">信封重编号之前的源事件。</param>
    /// <param name="seq">目标位置。</param>
    /// <param name="mapping">更早的每个源事件的目标位置。</param>
    /// <returns>目标坐标的事件；不需要搬时返回同一实例。</returns>
    /// <exception cref="SessionFormatException">引用不指向更早的源事件，或形状不对。</exception>
    public static SessionFormatEvent RemapV3References(
        SessionFormatEvent @event,
        long seq,
        IReadOnlyList<long> mapping)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(mapping);
        if (seq == @event.Seq)
        {
            return @event;
        }

        long Reference(SessionJsonValue? value)
        {
            var source = SessionFormatJson.Count(value, "V3 source event reference");
            if (source >= @event.Seq || source >= mapping.Count)
            {
                throw new SessionFormatException("V3 reference must name an earlier source event");
            }

            return mapping[(int)source];
        }

        long[] References(SessionJsonValue? value)
        {
            if (value is not SessionJsonArray list)
            {
                throw new SessionFormatException("V3 event references must be an array");
            }

            var result = new long[list.Items.Count];
            for (var index = 0; index < list.Items.Count; index++)
            {
                result[index] = Reference(list.Items[index]);
            }

            return result;
        }

        var data = @event.Data;
        switch (@event.Type)
        {
            case "command/done":
            {
                var source = V4Js.Record(data, "V3 event reference container");
                if (source.Get("sourceEventSeq") is not null)
                {
                    data = source.With("sourceEventSeq", SessionJsonNumber.Of(Reference(source.Get("sourceEventSeq"))));
                }

                break;
            }

            case "compaction/summary":
            case "compaction/prune":
            {
                var source = V4Js.Record(data, "V3 event reference container");
                var shadowed = V4Js.Record(source.Get("shadowedRange"), "V3 event reference container");
                data = source
                    .With("shadowedRange", shadowed
                        .With("start", SessionJsonNumber.Of(Reference(shadowed.Get("start"))))
                        .With("end", SessionJsonNumber.Of(Reference(shadowed.Get("end")))))
                    .With("shadowedSeqs", ToArray(References(source.Get("shadowedSeqs"))));
                break;
            }

            case "session/title":
            case "session/title-llm-request":
            {
                var source = V4Js.Record(data, "V3 event reference container");
                data = source.With("messageSeqs", ToArray(References(source.Get("messageSeqs"))));
                break;
            }

            case "image/offload":
            {
                var source = V4Js.Record(data, "V3 event reference container");
                if (source.Get("targets") is not SessionJsonArray targets)
                {
                    throw new SessionFormatException("V3 image offload targets must be an array");
                }

                var mapped = new List<SessionJsonValue>(targets.Items.Count);
                foreach (var value in targets.Items)
                {
                    var target = V4Js.Record(value, "V3 event reference container");
                    mapped.Add(target.With("seq", SessionJsonNumber.Of(Reference(target.Get("seq")))));
                }

                data = source.With("targets", new SessionJsonArray(mapped));
                break;
            }
        }

        var surface = @event.Get("surfaceOp");
        var range = surface is null or SessionJsonString { Value: "append" }
            ? null
            : V4Js.Record(surface, "V3 event reference container");
        var rewritten = @event.With("seq", SessionJsonNumber.Of(seq)).WithData(data);
        if (@event.Get("sourceEventSeqs") is not null)
        {
            rewritten = rewritten.With("sourceEventSeqs", ToArray(References(@event.Get("sourceEventSeqs"))));
        }

        return range is null
            ? rewritten
            : rewritten.With("surfaceOp", range
                .With("startSeq", SessionJsonNumber.Of(Reference(range.Get("startSeq"))))
                .With("endSeq", SessionJsonNumber.Of(Reference(range.Get("endSeq")))));
    }

    private static SessionJsonArray ToArray(IEnumerable<long> values) =>
        new(values.Select(value => (SessionJsonValue)SessionJsonNumber.Of(value)).ToArray());
}
