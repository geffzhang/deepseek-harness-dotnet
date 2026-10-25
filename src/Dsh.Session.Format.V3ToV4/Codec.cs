namespace Dsh.Session.Format.V3ToV4;

using Dsh.Cosmokit;
using Dsh.Session.Format;
using Dsh.Session.Format.V1ToV2;

/// <summary>v4 的物理编解码：沿用 v2 的行格式，准入换成 v4 那一套（上游 <c>codec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>v4 也没有自己的行格式。</b> 物理头写 <c>version: 4</c>，行形状、压缩串、<c>seq</c>
/// 区间全沿用 v2——所以这里是"把 <c>version</c> 拨回 2 交给 v2 编解码器，再把结果拨回 4"。
/// 三代（v2/v3/v4）共用一套物理帧，这件事本身就是"升级不该改动已落盘的东西"的体现。
/// </para>
/// <para>
/// <b>与 v3 的关键差别：v4 不在解码之后逐条复查。</b> v3 的 <c>V3Decoder</c> 会在
/// 每条事件交付前再跑一遍规范化，并且可恢复模式下只留第一条问题；v4 只在
/// **读一行之前**跑准入（<see cref="AssertV4RowAdmission"/>），解码之后不再插手——
/// 因为"这一行能不能读懂"在 v4 里已经全在准入里判完了，再判一次只会让同一份坏行
/// 报出两种文案。
/// </para>
/// <para>
/// <b>准入必须抢在恢复之前。</b> 可恢复模式的扫描器会把坏行当成"尾部损坏"丢掉；
/// 而一条"形状合法、语义退役"的行（比如还带着 <c>tool-result</c> 包装块）不该被
/// 当成损坏——它是**读懂了并且拒绝**。两者的区别对用户是"日志能修"还是"数据没了"。
/// </para>
/// </remarks>
public sealed class ReleasedV4SessionFormatCodec : ISessionFormatCodec, ISessionFormatCurrentEncoder
{
    private ReleasedV4SessionFormatCodec()
    {
    }

    /// <summary>唯一的 v4 编解码器。</summary>
    public static ReleasedV4SessionFormatCodec Instance { get; } = new();

    /// <inheritdoc />
    public long Version => 4;

    /// <inheritdoc />
    public SessionFormatHeader DecodeHeader(SessionJsonValue headerValue) =>
        ReleasedV2SessionFormatCodec.Instance.DecodeHeader(PhysicalV2(headerValue)).WithVersion(4);

    /// <inheritdoc />
    public ISessionFormatArtifactDecoder CreateDecoder(SessionJsonValue headerValue, SessionFormatRecovery recovery) =>
        new V4Decoder(ReleasedV2SessionFormatCodec.Instance.CreateDecoder(PhysicalV2(headerValue), recovery));

    /// <inheritdoc />
    public SessionJsonObject EncodeHeader(SessionFormatHeader header, long inheritedEventCount)
    {
        ReleasedV4Validation.AssertReleasedV4Header(header);
        return ReleasedV2SessionFormatCodec.Instance
            .EncodeHeader(header.WithVersion(2), inheritedEventCount)
            .With("version", SessionJsonNumber.Of(4));
    }

    /// <inheritdoc />
    public SessionJsonObject EncodeEvent(SessionFormatEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (@event.Type == "developer/message" && @event.Get("ignorable") is SessionJsonBoolean { Value: true })
        {
            V4Developer.AssertV4DeveloperData(@event);
            V4RetiredSyntax.AssertV4RetiredSyntax(@event);
        }

        AssertV4RowAdmission(@event);
        return ReleasedV2SessionFormatCodec.Instance.EncodeEvent(@event);
    }

    private static SessionJsonValue PhysicalV2(SessionJsonValue value)
    {
        if (value is not SessionJsonObject header || header.Get("version") is not SessionJsonNumber { Value: 4 })
        {
            throw new SessionFormatException("expected format v4 physical Session header");
        }

        return header.With("version", SessionJsonNumber.Of(2));
    }

    /// <summary>在扫描器丢掉可恢复尾部之前先判 v4 自己的准入规则。</summary>
    /// <param name="row">解析出来的物理行。</param>
    /// <param name="knownEventTypes">读者的事件类型表；缺席表示"还在物理层，不知道"。</param>
    /// <exception cref="SessionFormatException">形状或语义不合法。</exception>
    /// <exception cref="SessionFormatUnsupportedMigrationException">出现了退役的事件类型。</exception>
    public static void AssertV4RowAdmission(SessionJsonValue? row, IReadOnlySet<string>? knownEventTypes = null)
    {
        if (row is SessionJsonObject record
            && record.Get("type") is SessionJsonString { Value: "developer/message" }
            && record.Get("ignorable") is SessionJsonBoolean { Value: true }
            && knownEventTypes?.Contains("developer/message") != true)
        {
            // 读者不认识这个事件的载荷：物理层不解释它，交给上层按"不认识"处理。
            return;
        }

        V4Developer.AssertV4DeveloperData(row);
        V4MessageSources.AssertV4SourceRowAdmission(row);
        V4RetiredSyntax.AssertV4RetiredSyntax(row);
        V4SystemMessage.AssertV4SystemMessageFields(row);
        if (row is not SessionJsonObject result || result.Get("type") is not SessionJsonString { Value: "tool/result" })
        {
            return;
        }

        V4ToolRole.AssertV4ToolResultMessage(result);
        V4ForkResult.AssertV4ForkResult(result);
    }

    /// <summary>把 v2 解码器包一层：只有"读一行之前"那道准入。</summary>
    private sealed class V4Decoder(ISessionFormatArtifactDecoder inner) : ISessionFormatArtifactDecoder
    {
        public SessionFormatHeader Header => inner.Header.WithVersion(4);

        public Optional<long> HeaderInheritedEventCount => inner.HeaderInheritedEventCount;

        public void DecodeRow(SessionJsonValue rowValue, ISessionFormatMigrationContext context)
        {
            AssertV4RowAdmission(rowValue);
            inner.DecodeRow(rowValue, context);
        }

        public long Finish(ISessionFormatMigrationContext context) => inner.Finish(context);
    }
}
