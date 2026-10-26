namespace Dsh.AtomicWrite;

/// <summary>文件系统错误的分类：上游整段协议都是**按 errno 分支**的，所以这里必须能表达它们。</summary>
/// <remarks>
/// <para>
/// <b>这不是把异常改成返回码，而是把「哪一类失败」变成类型。</b> 上游的每一次判断都是
/// `error.code === 'EEXIST'` 这种形状：`EEXIST` 是**争用**、`EPERM` 在 Windows 上是**未确认的争用**、
/// `ESRCH` 是**持锁者已死**、`EACCES`/`EBUSY`/`EPERM` 在改名时是**可以重试的瞬时干扰**。
/// 同一个 `EPERM` 在三个地方有三种含义——用"是不是 IOException"来分支会把这些全部抹平。
/// </para>
/// <para>
/// <b>只做这几类，不做 errno 全表。</b> 协议真正区分的是「已存在 / 权限 / 忙 / 没有这个进程 /
/// 没有这条路」，其余一律 <see cref="Other"/>——`Other` 在上面每一处判断里的行为都与上游
/// 「码不在名单里」一致。
/// </para>
/// </remarks>
public enum AtomicFileErrorCode
{
    /// <summary><c>EEXIST</c>：目标已存在（独占创建撞上了别人）。</summary>
    AlreadyExists,

    /// <summary><c>EPERM</c>：权限不足；在独占创建时可能是 Windows 的争用表现。</summary>
    Permission,

    /// <summary><c>EACCES</c>：访问被拒（Windows 上改名时常见的瞬时干扰）。</summary>
    Access,

    /// <summary><c>EBUSY</c>：目标正被占用（Windows 上改名时的瞬时干扰）。</summary>
    Busy,

    /// <summary><c>ESRCH</c>：没有这个进程。</summary>
    /// <remarks>
    /// ⚠️ **本仓没有任何生产点。** 上游拿 <c>kill(pid, 0)</c> 抛的 `ESRCH` 判"持锁者已死"，
    /// 而本仓的探针是 <see cref="IAtomicFileSystem.ReportsAbsent"/>（返回 <see langword="bool"/>），
    /// 没有异常可翻译。留着它是为了与上游的词汇表对齐——读代码的人不会以为"少了一类"。
    /// </remarks>
    NoSuchProcess,

    /// <summary><c>ENOENT</c>：没有这条路。</summary>
    NotFound,

    /// <summary><c>ENOTDIR</c>：路径中间有一段不是目录。</summary>
    NotDirectory,

    /// <summary>其余一切：不参与任何重试或接管判断，一律立刻上抛。</summary>
    Other,
}

/// <summary>带分类的文件系统错误（上游那个 `NodeJS.ErrnoException`）。</summary>
/// <remarks>
/// 继承 <see cref="IOException"/> 而不是新开一个根基类：调用方仍然可以只按 IO 错误处理，
/// 需要区分的那些（重试、接管）才去看 <see cref="Code"/>。
/// </remarks>
public sealed class AtomicFileSystemException : IOException
{
    /// <summary>造一个带分类的错误。</summary>
    /// <param name="code">分类。</param>
    /// <param name="message">人能读的消息。</param>
    public AtomicFileSystemException(AtomicFileErrorCode code, string message)
        : base(message) => Code = code;

    /// <summary>造一个带分类与内层错误的错误。</summary>
    /// <param name="code">分类。</param>
    /// <param name="message">人能读的消息。</param>
    /// <param name="inner">内层错误。</param>
    public AtomicFileSystemException(AtomicFileErrorCode code, string message, Exception inner)
        : base(message, inner) => Code = code;

    /// <summary>分类。</summary>
    public AtomicFileErrorCode Code { get; }
}
