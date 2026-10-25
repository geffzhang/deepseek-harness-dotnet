namespace Dsh.Session.Persistence;

/// <summary>一次打开授予的日志访问方式（上游 <c>SessionAccess</c>）。</summary>
/// <remarks>
/// <c>Write</c> 是读写：它是这个会话唯一的变更方，也读自己的日志。
/// <c>Read</c> 只观察——它**从不取得所有权**，别人（甚至别的进程）持有写的时候照常工作。
/// </remarks>
public enum SessionAccess
{
    /// <summary>只观察，不取得所有权。</summary>
    Read,

    /// <summary>读写，并取得单写者所有权。</summary>
    Write,
}

/// <summary>一次读取交还的事件切片（上游 <c>SessionHandleReadResult</c>）。</summary>
/// <param name="EventState">
/// 事件值归调用方独占，还是**深冻结之后**才共享。切出空片时仍然保留产方的状态——
/// 空片不等于"没有东西可读"，它等于"这一段是空的"。
/// </param>
/// <param name="Events">调用方独占外层数组的事件值。</param>
public sealed record SessionHandleReadResult(
    SessionSeedEventState EventState,
    IReadOnlyList<SessionEvent> Events);

/// <summary>一个已存储会话上的**一条**打开通道（上游 <c>SessionHandle</c>）。</summary>
/// <remarks>
/// <para>
/// <b>句柄是单所有者状态，不是共享服务。</b> 三条由此而来：
/// <c>Read</c> 永不回退到本句柄已经观察过的位置之前；写句柄读得见自己成功追加的事件；
/// <c>CloseAsync</c> 是唯一的拆除动作（幂等、不可取消，<see cref="IAsyncDisposable"/>
/// 委托给它）。
/// </para>
/// <para>
/// <b>跨句柄的新鲜度。</b> 写句柄上的一次 <see cref="AppendAsync"/> 或
/// <see cref="FlushAsync"/> 落定之后，此后在**同一个后端实例**上开始的任何读
/// （任何句柄、或经由 <c>Stat</c>/<c>List</c>）至少能看见那段前缀。
/// 与变更并发的读不承诺超出"合法连续前缀"以外的任何顺序。
/// </para>
/// </remarks>
public interface ISessionHandle : IAsyncDisposable
{
    /// <summary>这个句柄指向的已存储会话。</summary>
    SessionId Id { get; }

    /// <summary>在 <c>Create</c>/<c>Open</c> 时固定下来的不可变头。</summary>
    SessionHeader Header { get; }

    /// <summary>
    /// 与日志一起存储的 fork 继承前缀**确切长度**；<see cref="SessionHeader.IsSeeded"/>
    /// 为假时是零。它是与头配对存储的元数据，永远不属于可重放的事件日志。
    /// </summary>
    SessionLogOffset InheritedEventCount { get; }

    /// <summary>这个句柄是否可以变更日志。</summary>
    SessionAccess Access { get; }

    /// <summary>读一段合法连续的逻辑日志。</summary>
    /// <param name="offset">要包含的第一条逻辑事件序号；默认零。</param>
    /// <param name="length">最多返回多少条；默认取到日志末尾。偏移达到或越过末尾时返回空片。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>调用方独占的外层切片，以及其事件值的所有权状态。</returns>
    /// <remarks>
    /// <b>切片一定是一段合法的日志前缀。</b> 撕裂的物理尾巴永远不会被返回；
    /// 同一个句柄上重复读，永不观察到比上一次更旧的状态。
    /// </remarks>
    Task<SessionHandleReadResult> ReadAsync(
        long offset = 0,
        long? length = null,
        CancellationToken cancellationToken = default);

    /// <summary>追加一批接在当前逻辑末尾之后的连续事件。</summary>
    /// <param name="events">按序号排好的连续批次。</param>
    /// <param name="cancellationToken">取消（在写入开始之前观察）。</param>
    /// <returns>批次被接受之后完成。</returns>
    /// <remarks>
    /// <para>
    /// 第一条事件的 <c>Seq</c> **必须**等于已存储的下一个序号；已提交的事件永不被重写。
    /// </para>
    /// <para>
    /// <b>持久化是尽力而为的。</b> 落定时批次已被接受、有序、对同一个后端实例上的读可见，
    /// 但只有落定的 <see cref="FlushAsync"/> 才承诺它扛得住崩溃——后端完全可以在
    /// <c>Append</c> 背后缓冲或攒批物理写。只读句柄上抛
    /// <see cref="SessionReadOnlyException"/>；写所有权没了时抛
    /// <see cref="SessionOwnershipLostException"/>。
    /// </para>
    /// </remarks>
    Task AppendAsync(IReadOnlyList<SessionEvent> events, CancellationToken cancellationToken = default);

    /// <summary>耐久屏障——唯一承诺"进了存储"的操作。</summary>
    /// <param name="cancellationToken">取消（在屏障开始之前观察）。</param>
    /// <returns>屏障完成。</returns>
    /// <remarks>
    /// <para>
    /// 落定时：每一次已被确认的追加都已耐久，且这个会话对别的进程**物化**可见；
    /// 一个空的已创建会话也是在这里变得可列出。必须扛住崩溃的调用方要 flush；
    /// 而"append 落定即已持久"的后端把这一条实现成"需要时物化"。
    /// </para>
    /// <para>只读句柄上抛 <see cref="SessionReadOnlyException"/>。</para>
    /// </remarks>
    Task FlushAsync(CancellationToken cancellationToken = default);

    /// <summary>释放句柄。</summary>
    /// <returns>释放完成。</returns>
    /// <remarks>
    /// 只读句柄释放本地资源；写句柄先完成待决的耐久再释放写所有权。
    /// **幂等、异步，且刻意不可取消**——一个能被取消的拆除会把资源留在半关状态。
    /// </remarks>
    Task CloseAsync();
}
