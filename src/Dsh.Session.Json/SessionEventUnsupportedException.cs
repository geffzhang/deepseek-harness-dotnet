namespace Dsh.Session.Json;

using Dsh.Session.Format;

/// <summary>日志是**完整**的，但这一份构建没有解释它的路径（上游 <c>SessionFormatUnsupportedError</c> 的读取侧）。</summary>
/// <remarks>
/// <para>
/// <b>它与 <see cref="SessionFormatException"/> 的分界是"能不能靠近"。</b> 后者说"这份数据坏了"，
/// 用户该去报 bug；这一条说"这份数据没坏，只是它来自一个已经退役的版本"，用户该去找当时的构建。
/// 混用会让两件完全不同的事拿到同一句话。
/// </para>
/// <para>
/// <b>它继承 <see cref="SessionFormatException"/> 而不是另起一棵树。</b> 所有读盘失败的调用方
/// 都在 <c>catch (SessionFormatException)</c> 这一层兜底；如果"读不懂"被抛到那棵树之外，
/// 一个"没坏但读不懂"的日志就会被当成未处理异常漏出去。
/// </para>
/// <para>
/// <b>它存在于桥这一层，是因为上游那条渲染发生在别处。</b> 上游在
/// <c>validateStoredEvents</c> 里抛 <c>SessionFormatUnsupportedError</c>（那里手上有
/// <c>meta.id</c>）；本仓的枚举装不下 <c>"fallback"</c>，判据前移到读取器，而读取器手上
/// 也有会话 id（调用方传进来的）——所以文案能逐字照抄。后半程由后端把这一条翻译成
/// <c>Dsh.Session.Persistence</c> 的 <c>SessionFormatUnsupportedException</c> 并挂上产物位置。
/// </para>
/// </remarks>
public sealed class SessionEventUnsupportedException : SessionFormatException
{
    /// <summary>用一条消息构造。</summary>
    /// <param name="message">稳定的"读不懂"原因（已含会话 id 与事件序号）。</param>
    public SessionEventUnsupportedException(string message)
        : base(message)
    {
    }
}
