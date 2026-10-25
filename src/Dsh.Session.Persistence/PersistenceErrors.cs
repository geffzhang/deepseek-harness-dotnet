namespace Dsh.Session.Persistence;

/// <summary>后端解析出来的、**按会话**的原始产物位置（上游 <c>SessionLocation</c>）。</summary>
/// <param name="Kind">后端自定的产物种类，例如 <c>jsonl</c>。</param>
/// <param name="Path">该会话产物的绝对路径。</param>
/// <remarks>
/// <para>
/// <b>它只出现在拒绝诊断里。</b> 用途是让用户找到"这份日志我不认"的那个文件，
/// 不是面向消费者的查询接口——读日志要走 <see cref="ISessionHandle.ReadAsync"/>。
/// </para>
/// <para>
/// <b>为什么现在就要有这个类型。</b> 第二阶段（<c>h2</c>）之前没有后端，看着像空转；
/// 但拒绝文案的<b>形状</b>是这一层的契约：一旦哪个后端自己拼了
/// <c>(raw log: ...)</c> 后缀，同一份坏日志在两个后端下的输出就不再一致。
/// </para>
/// </remarks>
public sealed record SessionLocation(string Kind, string Path);

/// <summary>请求的会话标识在这个调用者可见范围内没有落盘日志（上游 <c>SessionPersistenceNotFoundError</c>）。</summary>
public sealed class SessionPersistenceNotFoundException : Exception
{
    /// <summary>构造。</summary>
    /// <param name="sessionId">不存在的会话标识。</param>
    public SessionPersistenceNotFoundException(SessionId sessionId)
        : base($"session \"{sessionId}\" not found") => SessionId = sessionId;

    /// <summary>不存在的会话标识。</summary>
    public SessionId SessionId { get; }
}

/// <summary><c>create</c> 指向了一个在这个后端里已经存在的会话（上游 <c>SessionAlreadyExistsError</c>）。</summary>
public sealed class SessionAlreadyExistsException : Exception
{
    /// <summary>构造。</summary>
    /// <param name="sessionId">被占用的会话标识。</param>
    public SessionAlreadyExistsException(SessionId sessionId)
        : base($"session \"{sessionId}\" already exists") => SessionId = sessionId;

    /// <summary>被占用的会话标识。</summary>
    public SessionId SessionId { get; }
}

/// <summary>一次写打开发现该会话已被一个活着的写句柄占用（上游 <c>SessionAlreadyOwnedError</c>）。</summary>
public sealed class SessionAlreadyOwnedException : Exception
{
    /// <summary>构造。</summary>
    /// <param name="sessionId">写所有权被占的会话。</param>
    public SessionAlreadyOwnedException(SessionId sessionId)
        : base($"session \"{sessionId}\" is already owned by an active write handle") => SessionId = sessionId;

    /// <summary>写所有权被占的会话。</summary>
    public SessionId SessionId { get; }
}

/// <summary>在只读句柄上调用了变更操作（<c>append</c>/<c>flush</c>）（上游 <c>SessionReadOnlyError</c>）。</summary>
public sealed class SessionReadOnlyException : Exception
{
    /// <summary>构造。</summary>
    /// <param name="sessionId">只读句柄观察的会话。</param>
    /// <param name="operation">被拒绝的变更操作名。</param>
    public SessionReadOnlyException(SessionId sessionId, string operation)
        : base($"session \"{sessionId}\": {operation} is not available on a read handle")
    {
        SessionId = sessionId;
        Operation = operation;
    }

    /// <summary>只读句柄观察的会话。</summary>
    public SessionId SessionId { get; }

    /// <summary>被拒绝的变更操作名。</summary>
    public string Operation { get; }
}

/// <summary>写句柄的所有权永久丢失（上游 <c>SessionOwnershipLostError</c>）。</summary>
/// <remarks>
/// <para>
/// 租约过期、续租失败，或落盘的所有权记录不再指向这个句柄——三种都是永久性的：
/// <b>这个句柄永远不会重新获得所有权</b>，只能关掉再按写打开。
/// </para>
/// <para>
/// <b>上游为跨进程租约层声明它，而随发布的内存后端还从不抛。</b> 本仓照抄这个状态：
/// 类型先立住（后端契约里要能表达），抛点留给 <c>h2</c> 的 <c>lease.ts</c>。
/// 提前把它写成"不可能发生"，等到租约层落地时就要回头改一遍调用方的 <c>catch</c>。
/// </para>
/// </remarks>
public sealed class SessionOwnershipLostException : Exception
{
    /// <summary>构造。</summary>
    /// <param name="sessionId">丢失写所有权的会话。</param>
    public SessionOwnershipLostException(SessionId sessionId)
        : base($"session \"{sessionId}\": write ownership was lost; close this handle and reopen") =>
        SessionId = sessionId;

    /// <summary>丢失写所有权的会话。</summary>
    public SessionId SessionId { get; }
}

/// <summary>在 <c>Close</c> 之后又调用了某个操作（上游 <c>SessionHandleClosedError</c>）。</summary>
public sealed class SessionHandleClosedException : Exception
{
    /// <summary>构造。</summary>
    /// <param name="sessionId">已关闭的句柄指向的会话。</param>
    /// <param name="operation">被拒绝的操作名。</param>
    public SessionHandleClosedException(SessionId sessionId, string operation)
        : base($"session \"{sessionId}\": {operation} on a closed handle")
    {
        SessionId = sessionId;
        Operation = operation;
    }

    /// <summary>已关闭的句柄指向的会话。</summary>
    public SessionId SessionId { get; }

    /// <summary>被拒绝的操作名。</summary>
    public string Operation { get; }
}

/// <summary>后端读成功之后，落盘内容没通过校验（上游 <c>SessionPersistenceCorruptionError</c>）。</summary>
/// <remarks>
/// <b>与 <see cref="SessionFormatUnsupportedException"/> 的分界是"东西坏没坏"。</b>
/// 这一条说"坏了"；那一条说"没坏，但这一份构建读不懂"。混用会让用户在两件完全不同的事上
/// 拿到同一句话。
/// </remarks>
public sealed class SessionPersistenceCorruptionException : Exception
{
    /// <summary>构造。</summary>
    /// <param name="message">稳定的损坏上下文。</param>
    /// <param name="cause">原始的校验失败。</param>
    public SessionPersistenceCorruptionException(string message, Exception cause)
        : base(message, cause) { }
}

/// <summary>日志是完整的，但这一份运行时不认它（上游 <c>SessionFormatUnsupportedError</c>）。</summary>
/// <remarks>
/// <para>
/// 两种来源：头带着不支持的格式版本，或某条事件的类型这一份构建不认识。
/// <b>与 <see cref="SessionPersistenceCorruptionException"/> 相反——什么都没坏</b>，
/// 原始日志仍然可读，位置在 <see cref="Location"/>（当后端保留每会话一份产物时）。
/// </para>
/// <para>
/// <b>本仓的类名带 <c>Exception</c> 后缀，上游是 <c>SessionFormatUnsupportedError</c>
/// （`C146`）。</b> 本仓 20 个工程的异常全是 <c>...Exception</c>，混进 8 个 <c>...Error</c>
/// 会让"这个 catch 抓的是异常还是返回值"在阅读时反复出错。上游 spec 断言的是
/// <c>error.name</c>；本仓的等价断言是类型本身——类型比字符串更不容易漂。
/// </para>
/// </remarks>
public sealed class SessionFormatUnsupportedException : Exception
{
    /// <summary>构造。</summary>
    /// <param name="message">稳定的"读不懂"原因（有原始日志时已含其路径）。</param>
    /// <param name="location">后端的产物位置（存在时）。</param>
    public SessionFormatUnsupportedException(string message, SessionLocation? location = null)
        : base(message) => Location = location;

    /// <summary>后端的产物位置（后端不保留每会话产物时为空）。</summary>
    public SessionLocation? Location { get; }
}

/// <summary>所有后端共用的**方向敏感**版本拒绝文案（上游 <c>sessionFormatVersionRefusal</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它被单独抽出来，是因为有两个调用时机。</b> 一是读盘之后的检查；二是后端在
/// **解析依赖版本的结构之前**就必须拒的场合——一份未来版本的日志可能根本不满足这一份构建的
/// 结构判据，而用户必须看到"升级 harness"，永远不该看到"日志损坏"。
/// </para>
/// <para>
/// <b>两个方向的措辞都是契约。</b> 更新的一侧说的是"去升级"（有出路）；
/// 更旧的一侧说的是"这一份构建没有升级路径"（没出路）——当前者写成后者，
/// 用户会去翻更新日志找一个不存在的东西。
/// </para>
/// </remarks>
public static class SessionFormatRefusals
{
    /// <summary>给出一份"这一份构建读不了这个版本"的稳定文案。</summary>
    /// <param name="id">落盘的会话标识，用于消息上下文。</param>
    /// <param name="version">落盘的格式版本。</param>
    /// <returns>稳定文案，**不含**原始日志路径后缀。</returns>
    /// <remarks>
    /// <b>版本号是 <see cref="double"/>，不是整数。</b> 上游的类型就是 JS 的 number，
    /// 于是一份坏头里的 <c>"version": 4.5</c> 或 <c>"version": 1e300</c> 会被原样印进文案里
    /// （<c>v4.5</c> / <c>v1e+300</c>）。把形参写成整数会让这两种输入印出完全无关的数字，
    /// 而这段文案正是用户拿去找版本的那把钥匙。格式化统一走 <c>JsNumbers.Format</c>，
    /// 与 JS 的 <c>String(version)</c> 同一份规则。
    /// </remarks>
    public static string SessionFormatVersionRefusal(string id, double version) =>
        version > SessionFormats.Version
            ? $"session \"{id}\" uses log format v{Dsh.Cosmokit.JsNumbers.Format(version)}, but this harness reads only v{SessionFormats.Version}: the log was written by a newer harness — upgrade the harness to open it"
            : $"session \"{id}\" uses log format v{Dsh.Cosmokit.JsNumbers.Format(version)}, older than the supported v{SessionFormats.Version}, and this build ships no upgrade path for it";
}
