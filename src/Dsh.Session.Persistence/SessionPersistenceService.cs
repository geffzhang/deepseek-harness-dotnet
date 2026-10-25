namespace Dsh.Session.Persistence;

using Dsh.Cordis;

/// <summary>向后端查询时能否便宜地拿到格式分类（上游 <c>formatStatus</c>）。</summary>
public enum SessionPersistenceFormatStatus
{
    /// <summary>已经是当前格式，不需要迁移。</summary>
    Current,

    /// <summary>读得出头，但要迁移才能当正文用。</summary>
    MigrationRequired,
}

/// <summary>不读完整事件日志、也不取得所有权的一次轻量观察（上游 <c>SessionPersistenceSnapshot</c>）。</summary>
/// <param name="Header">某个已存储会话的脱离元数据。</param>
/// <param name="Revision">不透明的变更令牌；语义见 <see cref="SessionPersistence.StatAsync"/>。</param>
public sealed record SessionPersistenceSnapshot(
    SessionHeader Header,
    SessionPersistenceRevision Revision)
{
    /// <summary>只有头的格式分类；后端没有版本化产物元数据时为空。</summary>
    public SessionPersistenceFormatStatus? FormatStatus { get; init; }

    /// <summary>逻辑事件条数，后端能从元数据便宜地算出来时给出。</summary>
    public long? EventCount { get; init; }

    /// <summary>物理产物字节数，后端能便宜地拿到时给出（例如 JSONL）。</summary>
    public long? SizeBytes { get; init; }
}

/// <summary>逻辑会话头与它确切继承切点的配对（上游 <c>SessionStorageMetadata</c>）。</summary>
/// <param name="Meta">已校验的不可变会话头。</param>
/// <param name="InheritedEventCount">从 fork 父会话继承来的前导事件条数。</param>
/// <remarks>
/// <b>切点与头分开走。</b> <see cref="SessionHeader.IsSeeded"/> 只标"有没有 fork 血缘"，
/// 而**确切长度**是存储元数据：它是物理布局的一部分，永远不进可重放的事件日志——
/// 否则"这条标记事件本身算不算继承"就成了一个必须靠推理回答的问题。
/// </remarks>
public record SessionStorageMetadata(
    SessionHeader Meta,
    SessionLogOffset InheritedEventCount);

/// <summary>一份不可变的逻辑会话读取：存储元数据加上完整校验过的事件日志（上游 <c>SessionInspection</c>）。</summary>
/// <param name="Meta">已校验的不可变会话头。</param>
/// <param name="InheritedEventCount">从 fork 父会话继承来的前导事件条数。</param>
/// <param name="Events">从序号零开始连续、已校验的事件。</param>
/// <remarks>
/// <b>它**是**一份 <see cref="SessionStorageMetadata"/>，不是"另有一份同名字段"。</b>
/// 上游写的是 <c>extends</c>，于是任何收存储元数据的地方都能直接吃一份读取结果；
/// 本仓若把三个字段抄一遍，调用方就得手工拆包——那是个纯人造的差别。
/// 代价是 <see cref="SessionStorageMetadata"/> 不能 <c>sealed</c>。
/// </remarks>
public sealed record SessionInspection(
    SessionHeader Meta,
    SessionLogOffset InheritedEventCount,
    IReadOnlyList<SessionEvent> Events) : SessionStorageMetadata(Meta, InheritedEventCount);

/// <summary>经每个会话的句柄来寻址的、只追加的耐久会话存储（上游 <c>SessionPersistence</c>）。</summary>
/// <remarks>
/// <para>
/// <b>所有后端共享的存储语义。</b> 事件从序号零开始连续、永不被重写；撕裂的物理尾巴
/// 从不返回给读者，并且在第一次追加之前由写路径截掉；读只校验当前格式的记录，
/// 遇到不认识的词表**失败即拒**。<c>AppendAsync</c> 尽力而为地持久化；
/// <c>FlushAsync</c>（每句柄或整个服务）才是耐久屏障。
/// </para>
/// <para>
/// <b>可见性。</b> 一个已创建的会话从 <c>CreateAsync</c> 落定那一刻起，就能被本进程里的
/// <c>StatAsync</c>/<c>ListAsync</c>/<c>OpenAsync</c> 看见——即使后端把物理物化推迟了
/// （那只是优化）。别的进程要等它物化才看得见；而一个在崩溃之前从未物化过的会话
/// **从未存在过**。<c>ISessionHandle.FlushAsync</c> 强制物化。
/// </para>
/// <para>
/// <b>新鲜度。</b> 一次 <c>AppendAsync</c> 或 <c>FlushAsync</c> 落定之后，此后在同一后端实例上
/// 开始的读至少能看见那段前缀。
/// </para>
/// <para>
/// <b>本仓用可选参数代替上游的 options 对象（`C148`）。</b> 上游每个方法外面套一个
/// <c>SessionPersistenceXxxOptions</c>，为的是"将来加字段不破签名"；C# 的具名可选参数
/// 达到同一个目的，且调用点更短。代价是"取消令牌"必须排在最后（本仓全仓同款）。
/// </para>
/// </remarks>
public abstract class SessionPersistence
{
    /// <summary>服务名（<c>ctx.get('sessionPersistence')</c>）。</summary>
    public const string ServiceName = "sessionPersistence";

    /// <summary>构造并把自己注册成 <c>sessionPersistence</c> 服务。</summary>
    /// <param name="ctx">挂载上下文；服务的生命周期跟着它的 fiber。</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    protected SessionPersistence(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        Context = ctx;
        ctx.Provide(ServiceName, this);
    }

    /// <summary>挂载上下文。</summary>
    protected Context Context { get; }

    /// <summary>进程内的实例身份：穿过引用保持稳定，服务被替换之后不同。</summary>
    /// <remarks>
    /// 上游是 <c>Symbol('sessionPersistence')</c>。本仓没有属性访问拦截／代理，
    /// 所以"穿过代理仍稳定"这半句无从体现；剩下的用途是让后端与消费者能判断
    /// "这是不是同一个服务实例"（例如缓存键要不要换一代）。
    /// </remarks>
    public object Identity { get; } = new();

    /// <summary>创建一个新的已存储会话，并取得它的写所有权。</summary>
    /// <param name="header">要存储的不可变头（id、版本、工作目录、血缘）。</param>
    /// <param name="inheritedEventCount">
    /// 确切的 fork 继承前缀长度。<see cref="SessionHeader.IsSeeded"/> 为真时必填，
    /// 否则必须省略或为零；后端在 create 时就拒不一致。
    /// </param>
    /// <param name="cancellationToken">取消（在后端开始干活之前观察）。</param>
    /// <returns>调用方拥有的写句柄；关掉它才释放所有权。</returns>
    /// <exception cref="SessionAlreadyExistsException">该 id 已经存在。</exception>
    public abstract Task<ISessionHandle> CreateAsync(
        SessionHeader header,
        SessionLogOffset? inheritedEventCount = null,
        CancellationToken cancellationToken = default);

    /// <summary>打开一个已存储的会话。</summary>
    /// <param name="id">要打开的已存储会话。</param>
    /// <param name="access"><see cref="SessionAccess.Read"/> 或 <see cref="SessionAccess.Write"/>。</param>
    /// <param name="cancellationToken">取消（在后端开始干活之前观察）。</param>
    /// <returns>打开的句柄。</returns>
    /// <remarks>
    /// <b>两种访问的所有权语义相反。</b> 读**从不取得所有权**，别人（或别的进程）持有写的时候
    /// 照常工作；写会原子地抢占单写者所有权，已有活跃所有者就拒。
    /// </remarks>
    /// <exception cref="SessionPersistenceNotFoundException">会话不存在。</exception>
    /// <exception cref="SessionAlreadyOwnedException">写打开时所有权已被占。</exception>
    public abstract Task<ISessionHandle> OpenAsync(
        SessionId id,
        SessionAccess access,
        CancellationToken cancellationToken = default);

    /// <summary>把本服务实例拥有的每一个活写句柄收进同一次耐久屏障。</summary>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>调用时刻活跃的每个写句柄都已 flush 之后完成。</returns>
    /// <remarks>
    /// <b>每个句柄的行为与它自己的 <c>FlushAsync</c> 完全一致</b>：活事件排干、会话物化。
    /// 读句柄不缓冲任何东西，不受影响。一个在并发中被关掉的句柄算作已 flush——
    /// 关闭自己就会耐久排干。
    /// <para>
    /// 某个句柄失败**不阻止**其余句柄继续 flush；失败集合以聚合异常的形式在最后抛出。
    /// </para>
    /// </remarks>
    public abstract Task FlushAsync(CancellationToken cancellationToken = default);

    /// <summary>不读事件日志、也不取得所有权地观察一个已存储会话。</summary>
    /// <param name="id">要观察的已存储会话。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>快照；会话不存在时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>修订令牌的语义只有两条。</b> 相等可以当作"日志没变"；不等**不承诺任何事**。
    /// 写所有权的换手不改变修订。它存在的理由是给派生读模型做缓存键；
    /// 在 open / read / resume 里它不起任何作用。
    /// </para>
    /// <para>
    /// <b>可比性范围。</b> 只在同一个服务实例、同一个会话 id 之间可比——
    /// 跨实例或跨会话比较修订，结果没有定义。
    /// </para>
    /// </remarks>
    public abstract Task<SessionPersistenceSnapshot?> StatAsync(
        SessionId id,
        CancellationToken cancellationToken = default);

    /// <summary>列出本进程可见的每一个已存储会话。</summary>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>每个已存储会话一份快照；**顺序不作承诺**。</returns>
    public abstract Task<IReadOnlyList<SessionPersistenceSnapshot>> ListAsync(
        CancellationToken cancellationToken = default);
}
