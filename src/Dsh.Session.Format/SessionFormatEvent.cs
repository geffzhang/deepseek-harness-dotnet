namespace Dsh.Session.Format;

/// <summary>一条解码出来的逻辑会话事件（上游 <c>SessionFormatEvent</c>）。</summary>
/// <remarks>
/// <para>
/// <b>仍然是"JSON 对象 + 必填字段"。</b> 除了 <c>type</c>/<c>seq</c>/<c>time</c>/<c>data</c>，
/// 事件可以带版本专属的额外键——v2 起的 <c>sourceEventSeqs</c> 就是长在事件自己身上的
/// （编码时它被压成区间对，解码时展开回数组）。所以这里的类型不能是四个字段的 record：
/// 迁移包会写 <c>{ ...event, data: … }</c>，编译器给不了那个形状。
/// </para>
/// <para>
/// <b>判别字段与载荷不是一个联合。</b> 本层不认识 <c>turn/start</c>/<c>tool/result</c> 这些类型，
/// 也不该认识：它要能读写"未来版本写下的、本构建没有子类的事件"。类型化的联合在
/// <c>Dsh.Session</c> 里（`C110`），这一层只保证"这四样在"。
/// </para>
/// </remarks>
public sealed class SessionFormatEvent : SessionJsonObject
{
    /// <summary>默认的校验标签。</summary>
    public const string DefaultLabel = "Session event";

    /// <summary>从一组成员构造并校验。</summary>
    /// <param name="entries">成员。</param>
    /// <param name="label">诊断主语。</param>
    /// <exception cref="SessionFormatException">缺少或不满足必填项。</exception>
    public SessionFormatEvent(
        IEnumerable<KeyValuePair<string, SessionJsonValue>> entries,
        string label = DefaultLabel)
        : base(entries)
    {
        Type = SessionFormatJson.RequireString(this, "type", label);
        Seq = SessionFormatJson.Count(Get("seq"), $"{label} seq");
        Time = SessionFormatJson.SafeInteger(Get("time"), $"{label} time");
        Data = SessionFormatJson.Require(this, "data", label);
    }

    /// <summary>把任意 JSON 值当成事件来校验并接管。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="label">诊断主语。</param>
    /// <returns>校验通过的事件。</returns>
    /// <exception cref="SessionFormatException">不是对象，或缺少必填项。</exception>
    public static SessionFormatEvent Snapshot(SessionJsonValue value, string label = DefaultLabel)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value is not SessionJsonObject @object)
        {
            throw new SessionFormatException($"{label} must be a JSON object");
        }

        return new SessionFormatEvent(@object.Entries, label);
    }

    /// <summary>判别字段。</summary>
    public string Type { get; }

    /// <summary>会话内单调序号。</summary>
    public long Seq { get; }

    /// <summary>写下的时刻（Unix 纪元毫秒）。</summary>
    public long Time { get; }

    /// <summary>载荷。</summary>
    public SessionJsonValue Data { get; }

    /// <summary>换一个 <see cref="Type"/>，其余键与顺序不变。</summary>
    /// <param name="type">新类型名。</param>
    /// <returns>新事件。</returns>
    /// <remarks>
    /// 上游写 <c>{ ...event, type: 'compaction/start' }</c>：v0 有四类压缩事件在 v1 被拆开，
    /// 改的只是判别字段，<c>seq</c>/<c>time</c>/<c>data</c> 原样带走。
    /// </remarks>
    public SessionFormatEvent WithType(string type) => With("type", new SessionJsonString(type));

    /// <summary>换一份 <see cref="Data"/>，其余键与顺序不变。</summary>
    /// <param name="data">新载荷。</param>
    /// <returns>新事件。</returns>
    public SessionFormatEvent WithData(SessionJsonValue data) => With("data", data);

    /// <inheritdoc />
    public override SessionFormatEvent With(string key, SessionJsonValue value) =>
        new(base.With(key, value).Entries);
}
