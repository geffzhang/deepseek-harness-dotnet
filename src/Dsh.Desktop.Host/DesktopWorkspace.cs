namespace Dsh.Desktop.Host;

using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>
/// 桌面上"项目 → 会话 → 时间线"的中间一层：持有多个会话，任一时刻只有一个当前会话（P3a）。
/// </summary>
/// <remarks>
/// <para>
/// <b>每个会话有自己的代理与自己的 runner。</b> 身份过滤因此按 **agent 引用相等** 生效：
/// A 的实时流不会进 B 的时间线。这一层只做"选哪个"，不合并事件——
/// 合并会让"切回去看看刚才那句"变成"看到两句一样的"。
/// </para>
/// <para>
/// <b>新建会话不换工作区。</b> 所有会话共用同一个 `DesktopBootResult`（同一进程、同一套服务、
/// 同一个工作区根）；换工作区是另一件事，不该藏在"新建会话"里。
/// </para>
/// </remarks>
public sealed class DesktopWorkspace
{
    private readonly DesktopBootResult _boot;
    private readonly string _provider;
    private readonly string _model;
    private readonly string _prefix;
    private readonly object _gate = new();
    private readonly Dictionary<string, DesktopSession> _sessions = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];
    private string _currentId;

    /// <summary>用一个装好的宿主建工作区（带一个初始会话）。</summary>
    /// <param name="boot">启动结果。</param>
    /// <param name="provider">模型提供方路由。</param>
    /// <param name="model">模型名。</param>
    /// <param name="prefix">项目隔离用的桌面会话 id 前缀。</param>
    public DesktopWorkspace(
        DesktopBootResult boot,
        string provider = "desktop",
        string model = "desktop",
        string prefix = "")
    {
        ArgumentNullException.ThrowIfNull(boot);
        _boot = boot;
        _provider = provider;
        _model = model;
        _prefix = prefix;

        var first = new DesktopSession(boot, provider, model, prefix + "session-1");
        _sessions.Add(first.Id, first);
        _order.Add(first.Id);
        _currentId = first.Id;
    }

    /// <summary>
    /// 装工作区：`sessionPersistence` 在册时把所有已落盘会话恢复出来（`C403`）。
    /// </summary>
    /// <param name="boot">装好的宿主。</param>
    /// <param name="provider">模型提供方路由。</param>
    /// <param name="model">模型名。</param>
    /// <param name="prefix">项目隔离用的桌面会话 id 前缀。</param>
    /// <returns>工作区。</returns>
    public static async Task<DesktopWorkspace> CreateAsync(
        DesktopBootResult boot, string provider = "desktop", string model = "desktop", string prefix = "")
    {
        ArgumentNullException.ThrowIfNull(boot);
        var workspace = new DesktopWorkspace(boot, provider, model, prefix);
        var persistence = boot.Context.Get<SessionPersistence>(SessionPersistence.ServiceName, strict: false);
        if (persistence is null)
        {
            return workspace;
        }

        var snapshots = await persistence.ListAsync().ConfigureAwait(false);
        if (snapshots.Count == 0)
        {
            return workspace;
        }

        // ⚠️ 恢复出来的会话**替换**初始那个空会话，不能与它并列：
        //    否则重开一次就多一个"session-1"，用户看到的是两遍同一段历史。
        lock (workspace._gate)
        {
            workspace._sessions.Clear();
            workspace._order.Clear();
        }

        foreach (var snapshot in snapshots
            .OrderBy(item => item.Header.Id.Value, StringComparer.Ordinal))
        {
            var coreId = snapshot.Header.Id;
            var desktopId = coreId.Value.StartsWith("desk-", StringComparison.Ordinal)
                ? coreId.Value["desk-".Length..]
                : coreId.Value;
            var restored = await DesktopSession.RestoreAsync(
                boot, coreId, desktopId, provider, model).ConfigureAwait(false);
            lock (workspace._gate)
            {
                workspace._sessions[desktopId] = restored;
                workspace._order.Add(desktopId);
            }
        }

        lock (workspace._gate)
        {
            workspace._currentId = workspace._order[0];
        }

        return workspace;
    }

    /// <summary>
    /// 拆掉整个工作区（含写句柄），相当于"关掉进程"。
    /// </summary>
    /// <remarks>
    /// 不拆就会撞 `SessionAlreadyOwnedException`：同一个会话仍被前一个 fiber 的写句柄占着，
    /// 第二次装载会当成"有人在写"而拒绝恢复。这正是**重开**与"再开一个"的区别。
    /// </remarks>
    public async Task DisposeAsync() => await _boot.Context.Fiber.DisposeAsync().ConfigureAwait(false);

    /// <summary>当前会话的桌面身份。</summary>
    public string CurrentId
    {
        get { lock (_gate) { return _currentId; } }
    }

    /// <summary>当前会话。</summary>
    public DesktopSession Current
    {
        get { lock (_gate) { return _sessions[_currentId]; } }
    }

    /// <summary>按创建顺序列出的会话身份。</summary>
    /// <returns>身份快照。</returns>
    public IReadOnlyList<string> SessionIds()
    {
        lock (_gate)
        {
            return _order.ToArray();
        }
    }

    /// <summary>新建一个会话并切过去。</summary>
    /// <returns>新会话。</returns>
    public DesktopSession Create()
    {
        lock (_gate)
        {
            var id = $"{_prefix}session-{_order.Count + 1}";
            var session = new DesktopSession(_boot, _provider, _model, id);
            _sessions.Add(id, session);
            _order.Add(id);
            _currentId = id;
            return session;
        }
    }

    /// <summary>切到一个已有会话。</summary>
    /// <param name="id">桌面身份。</param>
    /// <returns>切到的会话。</returns>
    /// <exception cref="KeyNotFoundException">没有这个会话。</exception>
    public DesktopSession Switch(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out var session))
            {
                throw new KeyNotFoundException($"unknown desktop session: {id}");
            }

            _currentId = id;
            return session;
        }
    }
}
