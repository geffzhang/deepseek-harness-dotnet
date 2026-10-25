namespace Dsh.Session.Format;

using Dsh.Cosmokit;

/// <summary>一次重建时的物理行失败策略（上游 <c>SessionFormatRecovery</c>）。</summary>
public enum SessionFormatRecovery
{
    /// <summary>任何一行坏了就整体失败。</summary>
    Strict,

    /// <summary>坏行可以跳过（上游由各 codec 具体解释）。</summary>
    Recoverable,
}

/// <summary>迁移之后要不要再跑一遍当前格式的校验（上游 <c>validation</c>）。</summary>
/// <remarks>
/// <para>
/// <see cref="Transformed"/> 与 <see cref="Current"/> 的差别只在**迁移过**的产物上出现：
/// 迁移完的产物仍然要过一道当前格式的校验，但用的是"已发布的那一版校验"
/// （<c>restoreTransformedCurrent</c>），而不是当前构建里最新的那份
/// （<c>restoreCurrent</c>）。理由是：迁移的目标是"变成我们能读的旧格式"，
/// 拿今天新增的校验去卡一份历史产物，会把"当年合法的日志"判成损坏。
/// </para>
/// <para>
/// 当前格式的输入**只过 codec 校验**，两种取值都跳过后置还原——它已经是当前形状了。
/// </para>
/// </remarks>
public enum SessionFormatValidation
{
    /// <summary>已发布的那一版校验（只对迁移产物生效）。</summary>
    Transformed,

    /// <summary>当前构建里最新的校验。</summary>
    Current,
}

/// <summary>某条相邻边的输入是物理解码产物还是上一条边迁移后的产物。</summary>
/// <remarks>
/// 只有第一条边是 <see cref="Decoded"/>。这条信息影响**继承切点的语义**：
/// 解码产物上的切点指"物理行里的第几条"，而迁移产物上的切点已经是逻辑事件的序号。
/// 边实现据此决定要不要重算。
/// </remarks>
public enum SessionFormatSourceKind
{
    /// <summary>物理解码输出。</summary>
    Decoded,

    /// <summary>上一条迁移边转换后的输出。</summary>
    Transformed,
}

/// <summary>一份脱离后的完整逻辑会话产物（上游 <c>SessionFormatArtifact</c>）。</summary>
/// <param name="Header">当前格式的逻辑头。</param>
/// <param name="InheritedEventCount">
/// 继承前缀的**精确长度**。只有读完正文才能确定，所以头读取阶段拿不到它。
/// </param>
/// <param name="Events">按文件顺序排好的当前格式事件。</param>
public sealed record SessionFormatArtifact(
    SessionFormatHeader Header,
    long InheritedEventCount,
    IReadOnlyList<SessionFormatEvent> Events);

/// <summary>一次物理行重建的策略组合（上游 <c>SessionFormatRestoreOptions</c>）。</summary>
/// <param name="Recovery">坏行怎么办。</param>
/// <param name="Validation">迁移之后用哪一版校验。</param>
public sealed record SessionFormatRestoreOptions(
    SessionFormatRecovery Recovery,
    SessionFormatValidation Validation)
{
    /// <summary>严格 + 当前校验。</summary>
    public static SessionFormatRestoreOptions Strict { get; } =
        new(SessionFormatRecovery.Strict, SessionFormatValidation.Current);
}

/// <summary>只读头、不读正文时能给出的三种结论（上游 <c>SessionFormatHeaderReadResult</c>）。</summary>
public enum SessionFormatHeaderStatus
{
    /// <summary>就是当前格式，可以直接用。</summary>
    Current,

    /// <summary>可读，但需要迁移到当前格式。</summary>
    MigrationRequired,

    /// <summary>读得懂"它是什么版本"，但这份构建没有迁移路径（通常是版本太新）。</summary>
    Unsupported,

    /// <summary>连版本号都读不出来，或者头本身坏了。</summary>
    Malformed,
}

/// <summary>一次头分类的结果（上游 <c>SessionFormatHeaderReadResult</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么是一个类型而不是抛异常。</b> "这份日志是未来版本写的"不是错误，
/// 是**一个正常且常见的结论**——用户装了新版写了日志，又回退到旧版。调用方要拿它
/// 去决定"提示升级"还是"报损坏"，两者对用户说的话完全不同。
/// </para>
/// <para>
/// <b>字段为什么是可空的、而不是四个子类。</b> 四个状态里有三个共享
/// <c>storedVersion</c>/<c>targetVersion</c>，两个共享 <c>reason</c>，两个共享 <c>header</c>；
/// 拆四个子类会让"取一个所有分支都有的字段"变成一次又一次向下转型。所以这里是
/// **私有构造 + 三个工厂**：外面造不出"有 header 又是 malformed"这种组合，而读的一方
/// 直接拿想要的字段。与 <c>SessionEvent</c> 那种"每个子类载荷完全不同"的联合不是一回事。
/// </para>
/// </remarks>
public sealed record SessionFormatHeaderReadResult
{
    private SessionFormatHeaderReadResult(
        SessionFormatHeaderStatus status,
        Optional<long> storedVersion,
        long targetVersion,
        SessionFormatHeader? header,
        string? reason)
    {
        Status = status;
        StoredVersion = storedVersion;
        TargetVersion = targetVersion;
        Header = header;
        Reason = reason;
    }

    /// <summary>结论。</summary>
    public SessionFormatHeaderStatus Status { get; }

    /// <summary>磁盘上写的版本号；连它都读不出来时为空。</summary>
    public Optional<long> StoredVersion { get; }

    /// <summary>这份构建写出的版本号。</summary>
    public long TargetVersion { get; }

    /// <summary>迁移到当前格式之后的头；只有 <see cref="SessionFormatHeaderStatus.Current"/> 与 <see cref="SessionFormatHeaderStatus.MigrationRequired"/> 有。</summary>
    public SessionFormatHeader? Header { get; }

    /// <summary>为什么读不了；只有两种失败结论有。</summary>
    public string? Reason { get; }

    /// <summary>可读（当前格式或需要迁移）。</summary>
    /// <param name="status">这两种之一。</param>
    /// <param name="storedVersion">磁盘上的版本号。</param>
    /// <param name="targetVersion">当前版本号。</param>
    /// <param name="header">迁移到当前格式之后的头。</param>
    /// <returns>结论。</returns>
    public static SessionFormatHeaderReadResult Readable(
        SessionFormatHeaderStatus status,
        long storedVersion,
        long targetVersion,
        SessionFormatHeader header)
    {
        if (status is not (SessionFormatHeaderStatus.Current or SessionFormatHeaderStatus.MigrationRequired))
        {
            throw new ArgumentOutOfRangeException(nameof(status), status, "readable status must be current or migration-required");
        }

        return new SessionFormatHeaderReadResult(
            status,
            Optional<long>.Of(storedVersion),
            targetVersion,
            header,
            reason: null);
    }

    /// <summary>不支持（版本太新，或缺这条迁移）。</summary>
    /// <param name="storedVersion">磁盘上的版本号。</param>
    /// <param name="targetVersion">当前版本号。</param>
    /// <param name="reason">原因。</param>
    /// <returns>结论。</returns>
    public static SessionFormatHeaderReadResult Unsupported(long storedVersion, long targetVersion, string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        return new SessionFormatHeaderReadResult(
            SessionFormatHeaderStatus.Unsupported,
            Optional<long>.Of(storedVersion),
            targetVersion,
            header: null,
            reason);
    }

    /// <summary>损坏。</summary>
    /// <param name="storedVersion">读得出来的版本号；读不出来时为空。</param>
    /// <param name="targetVersion">当前版本号。</param>
    /// <param name="reason">原因。</param>
    /// <returns>结论。</returns>
    public static SessionFormatHeaderReadResult Malformed(
        Optional<long> storedVersion,
        long targetVersion,
        string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        return new SessionFormatHeaderReadResult(
            SessionFormatHeaderStatus.Malformed,
            storedVersion,
            targetVersion,
            header: null,
            reason);
    }
}
