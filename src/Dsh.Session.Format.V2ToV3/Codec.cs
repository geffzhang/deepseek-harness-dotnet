namespace Dsh.Session.Format.V2ToV3;

using Dsh.Cosmokit;
using Dsh.Session.Format;
using Dsh.Session.Format.V1ToV2;

/// <summary>v3 的物理编解码：在 v2 的行格式之上加准入与规范化（上游 <c>codec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>v3 没有自己的行格式。</b> 物理头、行形状、压缩串、`seq` 区间全沿用 v2；
/// 这一代只在三处加了东西：物理头必须写 `version: 3`、行进来先过"结构性准入"、
/// 事件解码后逐条过 v3 的规范化校验（并且**可恢复模式只保留第一条问题**，读到
/// `turn/end` 才抛）。
/// </para>
/// <para>
/// <b>为什么"只保留第一条问题"而不是当场丢：</b> 可恢复模式要保证"读得出来的前缀"是
/// 一致的。第一条坏事件之后的坐标可能全错（继承切点尤其），所以它们的错误只会掩盖
/// 第一条；留第一条才算说清哪里开始坏。
/// </para>
/// </remarks>
public sealed class ReleasedV3SessionFormatCodec : ISessionFormatCodec, ISessionFormatCurrentEncoder
{
    private ReleasedV3SessionFormatCodec()
    {
    }

    /// <summary>唯一的 v3 编解码器。</summary>
    public static ReleasedV3SessionFormatCodec Instance { get; } = new();

    /// <inheritdoc />
    public long Version => 3;

    /// <inheritdoc />
    public SessionFormatHeader DecodeHeader(SessionJsonValue headerValue) =>
        ReleasedV2SessionFormatCodec.Instance.DecodeHeader(V2PhysicalHeader(headerValue)).WithVersion(3);

    /// <inheritdoc />
    public ISessionFormatArtifactDecoder CreateDecoder(SessionJsonValue headerValue, SessionFormatRecovery recovery) =>
        new V3Decoder(
            ReleasedV2SessionFormatCodec.Instance.CreateDecoder(V2PhysicalHeader(headerValue), recovery),
            recovery);

    /// <inheritdoc />
    public SessionJsonObject EncodeHeader(SessionFormatHeader header, long inheritedEventCount)
    {
        ReleasedV3Validation.AssertReleasedV3Header(header);
        return ReleasedV2SessionFormatCodec.Instance
            .EncodeHeader(header.WithVersion(2), inheritedEventCount)
            .With("version", SessionJsonNumber.Of(3));
    }

    /// <inheritdoc />
    public SessionJsonObject EncodeEvent(SessionFormatEvent @event)
    {
        ReleasedV3Validation.AssertV3EventAdmission(@event);
        V3Payload.AssertV3Event(@event);
        return ReleasedV2SessionFormatCodec.Instance.EncodeEvent(@event);
    }

    /// <summary>在扫描器或编解码丢尾部之前先判 v3 自己的准入规则。</summary>
    /// <param name="row">解析出来的物理行。</param>
    /// <exception cref="SessionFormatUnsupportedMigrationException">出现了已退役的结构。</exception>
    public static void AssertV3RowAdmission(SessionJsonValue row)
    {
        V3Payload.AssertV3StructuralRow(row);
        if (row is SessionJsonObject record)
        {
            ReleasedV3Validation.AssertV3EventAdmission(record);
        }
    }

    private static SessionJsonValue V2PhysicalHeader(SessionJsonValue value)
    {
        if (value is not SessionJsonObject header
            || header.Get("version") is not SessionJsonNumber { Value: 3 })
        {
            throw new SessionFormatException("expected format v3 physical Session header");
        }

        return header.With("version", SessionJsonNumber.Of(2));
    }

    /// <summary>把 v2 解码器包一层：逐行准入 + 逐事件规范化 + 可恢复的"第一条问题"。</summary>
    private sealed class V3Decoder(ISessionFormatArtifactDecoder inner, SessionFormatRecovery recovery)
        : ISessionFormatArtifactDecoder
    {
        private SessionFormatException? _issue;
        private long? _acceptedInheritedCut;

        public SessionFormatHeader Header => inner.Header.WithVersion(3);

        public Optional<long> HeaderInheritedEventCount => inner.HeaderInheritedEventCount;

        public void DecodeRow(SessionJsonValue rowValue, ISessionFormatMigrationContext context)
        {
            AssertV3RowAdmission(rowValue);
            inner.DecodeRow(rowValue, new Filtered(context, this));
        }

        public long Finish(ISessionFormatMigrationContext context)
        {
            if (_issue is null)
            {
                return inner.Finish(context);
            }

            if (inner.Header.IsSeeded && _acceptedInheritedCut is null)
            {
                throw new SessionFormatException("format v3 seeded Session lacks an accepted inherited end-seed marker");
            }

            if (!inner.Header.IsSeeded && _acceptedInheritedCut is not null)
            {
                throw new SessionFormatException("format v3 unseeded Session contains an inherited end-seed marker");
            }

            return _acceptedInheritedCut ?? 0;
        }

        private void Accept(SessionFormatEvent @event, ISessionFormatMigrationContext context)
        {
            ReleasedV3Validation.AssertV3EventAdmission(@event);
            if (_issue is null)
            {
                try
                {
                    V3Payload.AssertV3Event(@event);
                }
                catch (SessionFormatException invalid)
                {
                    // 冻结的事件校验把每一个"解码出来的 JSON 违规"都报成 SessionFormatException。
                    if (recovery == SessionFormatRecovery.Strict)
                    {
                        throw;
                    }

                    _issue = invalid;
                }
            }

            if (_issue is not null)
            {
                // 读到轮次边界才抛：那之前的行已经交出去了，晚抛不会让已交出去的东西变错。
                if (@event.Type == "turn/end")
                {
                    throw _issue;
                }

                return;
            }

            if (@event.Type == "session/end-seed"
                && @event.Data is SessionJsonObject data
                && data.Get("inherited") is SessionJsonBoolean { Value: true })
            {
                _acceptedInheritedCut = @event.Seq;
            }

            context.EmitEvent(@event);
        }

        private sealed class Filtered(ISessionFormatMigrationContext inner2, V3Decoder owner)
            : ISessionFormatMigrationContext
        {
            public void EmitEvent(SessionFormatEvent @event) => owner.Accept(@event, inner2);

            public void EmitRun(ISessionFormatEventRun run) => inner2.EmitRun(run);
        }
    }
}
