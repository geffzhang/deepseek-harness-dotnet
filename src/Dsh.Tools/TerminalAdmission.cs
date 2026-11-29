namespace Dsh.Tools;

/// <summary>
/// 终端分配与关闭的准入规则（上游 <c>index.ts</c> 里那些**不碰宿主服务**的判断）。
/// </summary>
/// <remarks>
/// <para>
/// <b>本类只装"纯规则"。</b> 上游 <c>TerminalController</c> 里凡是需要 <c>spawnTerminal</c>、
/// <c>Agent</c> fiber、<c>TypertRemoteService</c> 的部分都不在这里——它们要么依赖真进程，
/// 要么依赖本仓尚未移植的 RPC 载具（见 <c>LlmRuntime</c> 的 <c>C082</c> 先例）。
/// 抽出来的这些判断恰好是**请求到达时第一道门**：身份、尺寸、标题、以及
/// "这个身份是不是已经关闭过"。它们的错误文本是判据逐字钉住的，所以集中在一处。
/// </para>
/// <para>
/// <b>⚠️ 校验必须发生在分配之前。</b> 上游的顺序是
/// <c>id 正则 → dimensions → requireOpen</c>，全部在 <c>spawn</c> 之前；
/// 判据用 <c>spawnTerminal</c> 零调用来钉这件事。若把校验挪到 spawn 之后，
/// "非法尺寸也启动了一个进程再杀掉"就会变成可观测行为。
/// </para>
/// </remarks>
public static class TerminalAdmission
{
    /// <summary>身份允许的最大长度（上游 <c>/^[\w-]{1,128}$/</c> 的 <c>{1,128}</c>）。</summary>
    public const int MaxIdentityLength = 128;

    /// <summary>标题允许的最大长度。</summary>
    public const int MaxTitleLength = 120;

    /// <summary>身份是否合法：只允许 ASCII 字母数字、下划线与连字符，长度 1–128。</summary>
    /// <param name="id">调用方生成的身份。</param>
    /// <returns>合法为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 上限是 128 而不是"任意长"。</b> 身份会进 <c>env</c>、进日志、也可能进文件名；
    /// 上游用 <c>{1,128}</c> 限死。判据里 `<c>../terminal</c>` 这一档专门钉"路径分隔符也非法"——
    /// 只检查非空是不够的。
    /// </remarks>
    public static bool IsValidIdentity(string? id)
    {
        if (id is null || id.Length is < 1 or > MaxIdentityLength) return false;
        foreach (var character in id)
        {
            var allowed = character is >= 'a' and <= 'z'
                or >= 'A' and <= 'Z'
                or >= '0' and <= '9'
                or '_' or '-';
            if (!allowed) return false;
        }

        return true;
    }

    /// <summary>校验身份，非法时抛出与上游同文本的异常。</summary>
    /// <param name="id">调用方生成的身份。</param>
    /// <exception cref="ArgumentException">身份不合法。</exception>
    public static void RequireIdentity(string? id)
    {
        if (!IsValidIdentity(id))
        {
            throw new ArgumentException("Invalid terminal identity");
        }
    }

    /// <summary>校验初始尺寸。</summary>
    /// <param name="cols">列数。</param>
    /// <param name="rows">行数。</param>
    /// <param name="limits">配置里的上限。</param>
    /// <exception cref="ArgumentException">尺寸越界或不是整数。</exception>
    /// <remarks>
    /// <b>⚠️ 下限不对称：列 ≥ 2、行 ≥ 1。</b> 一列宽的终端没有意义（光标无处置放），
    /// 而一行高的终端是合法的。上游判据用 <c>cols: 1</c> 与 <c>rows: 0</c> 分别打红这两侧。
    /// 另外整列都要求 <c>Number.isSafeInteger</c>，所以 <c>1.5</c> 必须拒。
    /// </remarks>
    public static void RequireDimensions(int cols, int rows, TerminalConfig limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (cols < 2 || cols > limits.MaxCols || rows < 1 || rows > limits.MaxRows)
        {
            throw new ArgumentException("Terminal dimensions exceed the configured limits");
        }
    }

    /// <summary>校验标题并返回去掉首尾空白后的值。</summary>
    /// <param name="title">用户标题。</param>
    /// <returns>去掉首尾空白后的标题。</returns>
    /// <exception cref="ArgumentException">标题为空或过长。</exception>
    /// <remarks>
    /// <b>⚠️ 长度按**原始**标题算、存的是**去空白**的值。</b> 上游
    /// <c>title.trim().length === 0 || title.length &gt; 120</c> 再
    /// <c>rename(title.trim())</c>——两个长度用的不是同一个串。全空白标题（<c>"  "</c>）
    /// 被第一条挡掉，而 121 个字符被第二条挡掉。
    /// </remarks>
    public static string RequireTitle(string? title)
    {
        if (title is null || title.Trim().Length == 0 || title.Length > MaxTitleLength)
        {
            throw new ArgumentException("Terminal title must contain 1–120 characters");
        }

        return title.Trim();
    }

    /// <summary>终端身份不可用（上游 <c>RemoteError('terminal/unavailable')</c>）。</summary>
    /// <param name="message">诊断文本。</param>
    public sealed class UnavailableException(string message) : Exception(message)
    {
        /// <summary>结构化错误码（上游 <c>code</c>）。</summary>
        public string Code => "terminal/unavailable";
    }

    /// <summary>会话已达终端数量上限（上游 <c>RemoteError('terminal/limit-reached')</c>）。</summary>
    /// <param name="limit">上限值。</param>
    public sealed class LimitReachedException(int limit)
        : Exception("Session terminal limit reached")
    {
        /// <summary>结构化错误码。</summary>
        public string Code => "terminal/limit-reached";

        /// <summary>上限值（上游 <c>details.limit</c>）。</summary>
        public int Limit { get; } = limit;
    }
}

/// <summary>
/// 一个会话持有的终端记账（上游 <c>OwnedSession</c> 中**与宿主无关**的那部分）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 三个集合必须分开记：已提交、待分配、失败待清理。</b> 上游用
/// <c>terminals</c>／<c>pending</c>／<c>allocations</c> 三个 Map，而**数量上限把三者相加**：
/// "正在分配"也算占位，否则并发创建能突破上限。
/// </para>
/// <para>
/// <b>⚠️ <c>closedIds</c> 是单调集合，close 之后永不移除。</b> 它挡的是"关闭之后
/// 又来的创建/附着"——若随终端一起删除，关闭过的身份就能被重新创建，
/// 而判据要求它一直拒绝（<c>terminal/unavailable</c>）。
/// </para>
/// </remarks>
public sealed class OwnedSessionLedger
{
    // ⚠️ 拆树是真并发：多个终端创建/关闭的续体可能同时落在这里。
    // HashSet 的并发 Add/Remove 会直接破坏集合状态（实测抛 "Operations that change
    // non-concurrent collections must have exclusive access"），而不是偶发算错一个数。
    private readonly Lock _gate = new();
    private readonly HashSet<string> _committed = [];
    private readonly HashSet<string> _pending = [];
    private readonly HashSet<string> _allocations = [];
    private readonly HashSet<string> _closedIds = [];

    /// <summary>已提交的终端身份。</summary>
    public IReadOnlyCollection<string> Committed
    {
        get { lock (_gate) { return [.. _committed]; } }
    }

    /// <summary>正在分配的身份。</summary>
    public IReadOnlyCollection<string> Pending
    {
        get { lock (_gate) { return [.. _pending]; } }
    }

    /// <summary>分配失败、等待显式清理的身份。</summary>
    public IReadOnlyCollection<string> Allocations
    {
        get { lock (_gate) { return [.. _allocations]; } }
    }

    /// <summary>已关闭的身份（单调，永不移除）。</summary>
    public IReadOnlyCollection<string> ClosedIds
    {
        get { lock (_gate) { return [.. _closedIds]; } }
    }

    /// <summary>当前占用的名额数：已提交 + 待分配 + 失败待清理。</summary>
    public int Occupied
    {
        get { lock (_gate) { return _committed.Count + _pending.Count + _allocations.Count; } }
    }

    /// <summary>这个身份是否已被关闭。</summary>
    /// <param name="id">身份。</param>
    /// <returns>已关闭为 <see langword="true"/>。</returns>
    public bool IsClosed(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        lock (_gate) { return _closedIds.Contains(id); }
    }

    /// <summary>标记身份已关闭（单调）。</summary>
    /// <param name="id">身份。</param>
    public void MarkClosed(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        lock (_gate) { _closedIds.Add(id); }
    }

    /// <summary>身份已关闭时拒绝。</summary>
    /// <param name="id">身份。</param>
    /// <exception cref="TerminalAdmission.UnavailableException">身份已在本会话关闭过。</exception>
    public void RequireOpen(string id)
    {
        if (IsClosed(id))
        {
            throw new TerminalAdmission.UnavailableException("Terminal was closed in this Session");
        }
    }

    /// <summary>
    /// 为一次新分配预留名额。
    /// </summary>
    /// <param name="id">身份。</param>
    /// <param name="limit">会话的终端上限。</param>
    /// <exception cref="TerminalAdmission.LimitReachedException">名额已满。</exception>
    /// <remarks>
    /// <b>⚠️ 上限按"已提交 + 待分配 + 失败待清理"三者之和算。</b> 只看已提交的话，
    /// 同时发起 N 个创建就能突破上限——因为此刻它们都还在 <see cref="Pending"/> 里。
    /// </remarks>
    public void Reserve(string id, int limit)
    {
        ArgumentNullException.ThrowIfNull(id);
        // 判上限与占位必须在同一把锁里：两次并发 Reserve 各自看到 limit-1 就会一起挤进去。
        lock (_gate)
        {
            if (_committed.Count + _pending.Count + _allocations.Count >= limit)
            {
                throw new TerminalAdmission.LimitReachedException(limit);
            }

            _pending.Add(id);
        }
    }

    /// <summary>把预留转成已提交。</summary>
    /// <param name="id">身份。</param>
    public void Commit(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        lock (_gate)
        {
            _pending.Remove(id);
            _allocations.Remove(id);
            _committed.Add(id);
        }
    }

    /// <summary>分配失败：保留占位等待显式清理。</summary>
    /// <param name="id">身份。</param>
    public void Fail(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        lock (_gate)
        {
            _pending.Remove(id);
            _allocations.Add(id);
        }
    }

    /// <summary>清理完成：交还名额。</summary>
    /// <param name="id">身份。</param>
    public void Release(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        lock (_gate)
        {
            _pending.Remove(id);
            _allocations.Remove(id);
            _committed.Remove(id);
        }
    }

    /// <summary>放弃一次预留（不产生占位）。</summary>
    /// <param name="id">身份。</param>
    public void Abandon(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        lock (_gate) { _pending.Remove(id); }
    }

    /// <summary>
    /// 这个身份现在能不能接受一次创建请求，以及该走哪条路。
    /// </summary>
    /// <param name="id">身份。</param>
    /// <returns>已提交 / 待分配 / 全新三种之一。</returns>
    public TerminalAdmissionRoute Route(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        lock (_gate)
        {
            if (_committed.Contains(id)) return TerminalAdmissionRoute.AlreadyCommitted;
            if (_pending.Contains(id)) return TerminalAdmissionRoute.AwaitPending;
            return TerminalAdmissionRoute.Fresh;
        }
    }
}

/// <summary>一次创建请求在记账上的走向。</summary>
public enum TerminalAdmissionRoute
{
    /// <summary>已提交：直接返回既有终端（幂等，不重复分配）。</summary>
    AlreadyCommitted,

    /// <summary>正在分配：等那个分配完成。</summary>
    AwaitPending,

    /// <summary>全新身份：需要占位并分配。</summary>
    Fresh,
}
