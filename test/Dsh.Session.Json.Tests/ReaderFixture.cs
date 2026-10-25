namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Format;

/// <summary>夹具：把"造一条格式层记录"与"把它读回事件"这两件事固定下来。</summary>
/// <remarks>
/// <para>
/// <b>往返断言比的是**渲染出来的文本**，不是对象相等。</b> 本仓的消息对
/// <see cref="Message.Content"/> 做引用比较（刻意如此，见 <c>Messages.cs</c>），
/// 所以 <c>Assert.Equal(原始事件, 读回来的事件)</c> 在任何一侧新建了列表时都会假红。
/// 而"同一段历史两次落盘字节相同"恰恰是这一层唯一有意义的正确性判据——
/// 于是断言就落成 <c>Text(Decode(Encode(e))) == Text(e)</c>。
/// </para>
/// <para>
/// <b>畸形记录用手搓的键值对造，不从事件改。</b> 那些形状（<c>"reason":"fallback"</c>、
/// 非数组的 <c>sourceEventSeqs</c>、多余键的 <c>surfaceOp</c>）正是**写一侧永远产不出**的东西，
/// 用编码器造不出来，只能直接拼一条记录。
/// </para>
/// </remarks>
internal static class Rows
{
    /// <summary>读一份日志时用的会话 id。</summary>
    internal static readonly SessionId Session = new("fixture");

    /// <summary>把一条事件编成格式层记录。</summary>
    /// <param name="event">事件。</param>
    /// <returns>记录。</returns>
    internal static SessionFormatEvent Of(SessionEvent @event) => SessionEventJson.Encode(@event);

    /// <summary>把一条事件编成记录再读回来。</summary>
    /// <param name="event">事件。</param>
    /// <returns>读回来的事件。</returns>
    internal static SessionEvent RoundTrip(SessionEvent @event) => Decode(Of(@event));

    /// <summary>读一条记录。</summary>
    /// <param name="row">记录。</param>
    /// <returns>事件。</returns>
    internal static SessionEvent Decode(SessionFormatEvent row) => SessionEventReader.Decode(row, Session);

    /// <summary>手搓一条记录。</summary>
    /// <param name="entries">键值对。</param>
    /// <returns>记录。</returns>
    internal static SessionFormatEvent Raw(params (string Key, SessionJsonValue Value)[] entries)
    {
        var pairs = new List<KeyValuePair<string, SessionJsonValue>>(entries.Length);
        foreach (var entry in entries)
        {
            pairs.Add(new(entry.Key, entry.Value));
        }

        return new SessionFormatEvent(pairs);
    }

    /// <summary>把一条记录的 <c>data</c> 换成另一份载荷。</summary>
    /// <param name="row">记录。</param>
    /// <param name="data">新载荷。</param>
    /// <returns>新记录。</returns>
    internal static SessionFormatEvent WithData(SessionFormatEvent row, SessionJsonValue data) =>
        row.WithData(data);

    /// <summary>读出记录 <c>data</c> 里的某个成员。</summary>
    /// <param name="row">记录。</param>
    /// <param name="key">键。</param>
    /// <returns>成员值。</returns>
    internal static SessionJsonValue DataMember(SessionFormatEvent row, string key) =>
        ((SessionJsonObject)row.Data).Require(key, "data");
}
