namespace Dsh.Session.Persistence.Jsonl;

/// <summary>写句柄在它所属服务上调用的那几件存储原语（上游 <c>JsonlHandleStorage</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这是"句柄会做什么"与"磁盘上怎么做"之间的那道缝。</b> 上游把两件事放在同一个类里
/// （`JsonlSessionPersistence` 既当服务又实现这几个方法），本仓把它拆成接口，理由只有一个：
/// 句柄的判据面（串行链、活写缓冲、读单调、close 聚合）**与压缩、世代、租约全无关系**。
/// 缝拆开之后，这些判据可以用一个假的存储在一个文件都不碰的前提下钉死。
/// </para>
/// <para>
/// <b>缝不能比上游宽。</b> 上游这七个方法就是句柄用到的全部能力；多一个方法，
/// 就意味着句柄知道了一件它本来不该知道的事（比如"当前激活的世代号"），
/// 而那会让后面的 `index.ts` 装配更难对齐。
/// </para>
/// </remarks>
public interface IJsonlHandleStorage
{
    /// <summary>追加编码后的行；<paramref name="isMaterialized"/> 决定"新建"还是"延长"。</summary>
    /// <param name="header">会话头。</param>
    /// <param name="events">要落盘的事件。</param>
    /// <param name="isMaterialized">这份会话是否已经有磁盘产物。</param>
    /// <param name="inheritedEventCount">fork 继承前缀的确切长度。</param>
    /// <returns>落盘完成。</returns>
    Task PersistBatchAsync(
        SessionHeader header,
        IReadOnlyList<SessionEvent> events,
        bool isMaterialized,
        SessionLogOffset inheritedEventCount);

    /// <summary>为"显式 flush 过的空会话"物化只有头的产物。</summary>
    /// <param name="header">会话头。</param>
    /// <param name="inheritedEventCount">fork 继承前缀的确切长度。</param>
    /// <returns>物化完成。</returns>
    Task PersistHeaderAsync(SessionHeader header, SessionLogOffset inheritedEventCount);

    /// <summary>在第一次新的追加落位之前，截掉撕裂的物理尾巴。</summary>
    /// <param name="header">会话头。</param>
    /// <param name="truncateTo">截到哪个字节。</param>
    /// <returns>截断完成。</returns>
    Task TruncateTornTailAsync(SessionHeader header, long truncateTo);

    /// <summary>解析当前世代的产物路径；不存在时返回 <see langword="null"/>。</summary>
    /// <param name="id">会话。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>产物路径或 <see langword="null"/>。</returns>
    Task<string?> ResolveCurrentLogAsync(SessionId id, CancellationToken cancellationToken = default);

    /// <summary>读取并校验 <paramref name="path"/> 上的已存储日志，含它确立的事件别名状态。</summary>
    /// <param name="path">物理路径。</param>
    /// <param name="expectedId">这份日志必须属于的会话。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>完整读取结果。</returns>
    Task<SessionHandleReadResult> ReadStoredLogAsync(
        string path,
        SessionId expectedId,
        CancellationToken cancellationToken = default);

    /// <summary>这个 id 现在是否仍是"已创建但未物化"的会话。</summary>
    /// <param name="id">会话。</param>
    /// <returns>仍挂在本进程的待物化表里时为真。</returns>
    bool HasPendingSession(SessionId id);

    /// <summary>在会话的产物目录里取得跨进程写锁。</summary>
    /// <param name="header">会话头。</param>
    /// <returns>持有的锁。</returns>
    /// <remarks>
    /// 返回类型是 <see cref="IJsonlWriteLease"/> 而不是具体类型：句柄只用得到
    /// <c>ReleaseAsync</c>（上游对 <c>SessionWriteLease</c> 也只调 <c>release</c>），
    /// 而收窄到接口才让"释放失败"这个分支可以在不碰磁盘的前提下被注入。
    /// </remarks>
    Task<IJsonlWriteLease> AcquireWriteLeaseAsync(SessionHeader header);

    /// <summary>句柄关闭时把它在本进程的记账丢掉。</summary>
    /// <param name="handle">正在关闭的句柄。</param>
    /// <param name="materialized">这份会话是否已经到了磁盘上。</param>
    void ReleaseHandle(JsonlSessionHandle handle, bool materialized);
}

/// <summary>写句柄自己那一份可变日志状态（上游 <c>StorageHandleState</c>）。</summary>
/// <remarks>
/// <b>它是一个会话唯一的变更方，所以这份状态不需要锁</b>——所有改动都发生在
/// <see cref="JsonlSessionHandle"/> 的串行链上，一次只有一件。
/// </remarks>
public sealed class JsonlStorageHandleState
{
    /// <summary>已存储的下一个序号（这个句柄知道的逻辑末尾）。</summary>
    public long Cursor { get; set; }

    /// <summary>这份会话是否已经有耐久产物。</summary>
    public bool Materialized { get; set; }

    /// <summary>撕裂尾巴的截断点，由第一次新的追加消费掉。</summary>
    public long? TornTruncateTo { get; set; }

    /// <summary>从撕裂的最后一帧里恢复出来的完整事件；第一次变更会把它们重写一遍。</summary>
    public IReadOnlyList<SessionEvent>? RecoveredTail { get; set; }

    /// <summary>与日志一起存储的 fork 继承前缀长度；未 seed 时为零。</summary>
    public SessionLogOffset InheritedEventCount { get; init; }

    /// <summary>写打开时校验过的已存储前缀，供第一次追加之前的读使用。</summary>
    public SessionHandleReadResult? Primed { get; set; }
}
