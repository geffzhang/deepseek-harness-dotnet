namespace Dsh.Session.Json;

using Dsh.Ai;
using Dsh.Session.Format;

/// <summary>
/// 紧凑流记录的 JSON ↔ 展开后 chunk 的公开桥（回放与对拍用）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么它必须公开，而 <c>StreamReader</c>／<c>StreamJson</c> 保持 internal。</b>
/// 那两个是"怎么拼"的实现（键集、`Members` 别名、信封形状），不是对外契约。
/// 但**回放**需要一件恰好跨越两者的事：把一条会话里存的流记录 JSON
/// 直接展开成带时间戳的 chunk 序列。让调用方自己拼 `ReadRecords` + `Expand`
/// 会把格式层的细节（`SessionJsonValue`）漏到业务侧。
/// </para>
/// <para>
/// <b>⚠️ 展开后的时间戳来自记录本身，不是单调时钟。</b> 每一条紧凑记录自带
/// `time0` 与相邻间隔，跨记录不累加——那是上游的语义，改了就与参照实现对不上。
/// </para>
/// </remarks>
public static class AssistantStreamBridge
{
    /// <summary>把一段流记录 JSON 展开成带时间戳的 chunk 序列。</summary>
    /// <param name="stream">会话里存的那段 <c>stream</c> 数组（JSON）。</param>
    /// <param name="subject">诊断主语（出错时点名用）。</param>
    /// <returns>按源顺序展开的 chunk。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <exception cref="SessionFormatException">记录形状不成立。</exception>
    /// <exception cref="InvalidOperationException">间隔数与成员数不匹配。</exception>
    public static IReadOnlyList<TimedChunk> Expand(SessionJsonValue stream, string subject)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(subject);

        return AssistantStreamExpansion.Expand(StreamReader.ReadRecords(stream, subject));
    }

    /// <summary>把一个落盘 JSON 读回 chunk。</summary>
    /// <param name="value">JSON 值。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>chunk。</returns>
    /// <exception cref="SessionFormatException">认不出的形状。</exception>
    public static StreamChunk ReadChunk(SessionJsonValue value, string subject)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(subject);
        return StreamReader.ReadChunk(value, subject);
    }

    /// <summary>把一个 chunk 编成落盘 JSON。</summary>
    /// <param name="chunk">chunk。</param>
    /// <returns>JSON 值。</returns>
    /// <exception cref="NotSupportedException">认不出的 chunk 形状。</exception>
    /// <remarks>
    /// <b>⚠️ 与写侧共用同一份键序</b>：回放要对拍的正是"会话里存的与展开出来的逐字段一致"，
    /// 所以两边必须走同一个编码器——各写一遍迟早会差一个键。
    /// </remarks>
    public static SessionJsonValue EncodeChunk(StreamChunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return StreamJson.EncodeChunk(chunk);
    }
}
