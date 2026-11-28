namespace Dsh.Desktop.Host;

/// <summary>
/// 桌面上的"项目"层（P3f）：一个项目持有一份会话工作区；切换项目只是换当前工作区。
/// </summary>
/// <remarks>
/// **这一片的项目是会话的分组，不是新的工作区根。** 所有项目共用同一个
/// `DesktopBootResult`（同一进程、同一套服务、同一个文件系统挂载）；
/// 每个项目靠会话 id 前缀隔离，因此 A 项目的会话不会被 B 项目恢复出来。
/// 真正"一个项目一个根目录"需要重挂文件系统，登记为后续 gap。
/// </remarks>
public sealed class DesktopProject(string id, DesktopWorkspace workspace)
{
    /// <summary>项目身份。</summary>
    public string Id { get; } = id;

    /// <summary>这个项目下的会话工作区。</summary>
    public DesktopWorkspace Workspace { get; } = workspace;
}

/// <summary>项目集合与当前项目。</summary>
public sealed class DesktopProjects
{
    private readonly DesktopBootResult _boot;
    private readonly string _provider;
    private readonly string _model;
    private readonly object _gate = new();
    private readonly Dictionary<string, DesktopProject> _projects = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];
    private string _currentId;

    private DesktopProjects(DesktopBootResult boot, string provider, string model)
    {
        _boot = boot;
        _provider = provider;
        _model = model;
        _currentId = "project-1";
    }

    /// <summary>装起默认项目（含从磁盘恢复的会话）。</summary>
    /// <param name="boot">装好的宿主。</param>
    /// <param name="provider">模型提供方路由。</param>
    /// <param name="model">模型名。</param>
    /// <returns>项目集合。</returns>
    public static async Task<DesktopProjects> CreateAsync(
        DesktopBootResult boot, string provider = "desktop", string model = "desktop")
    {
        ArgumentNullException.ThrowIfNull(boot);
        var projects = new DesktopProjects(boot, provider, model);
        var workspace = await DesktopWorkspace.CreateAsync(boot, provider, model).ConfigureAwait(false);
        projects._projects.Add(projects._currentId, new DesktopProject(projects._currentId, workspace));
        projects._order.Add(projects._currentId);
        return projects;
    }

    /// <summary>当前项目身份。</summary>
    public string CurrentId
    {
        get { lock (_gate) { return _currentId; } }
    }

    /// <summary>当前项目。</summary>
    public DesktopProject Current
    {
        get { lock (_gate) { return _projects[_currentId]; } }
    }

    /// <summary>按创建顺序列出项目身份。</summary>
    /// <returns>身份快照。</returns>
    public IReadOnlyList<string> ProjectIds()
    {
        lock (_gate)
        {
            return _order.ToArray();
        }
    }

    /// <summary>新建项目并切过去。</summary>
    /// <remarks>
    /// 前缀 `project-N-` 进入会话身份与核心会话 id，所以两个项目的同名会话不会互相恢复。
    /// </remarks>
    /// <returns>新项目。</returns>
    public DesktopProject Create()
    {
        lock (_gate)
        {
            var id = $"project-{_order.Count + 1}";
            // 新项目用**空工作区**，不恢复磁盘会话：那是另一个项目的历史。
            var workspace = new DesktopWorkspace(_boot, _provider, _model, id + "-");
            var project = new DesktopProject(id, workspace);
            _projects.Add(id, project);
            _order.Add(id);
            _currentId = id;
            return project;
        }
    }

    /// <summary>切到已有项目。</summary>
    /// <param name="id">项目身份。</param>
    /// <returns>切到的项目。</returns>
    /// <exception cref="KeyNotFoundException">没有这个项目。</exception>
    public DesktopProject Switch(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        lock (_gate)
        {
            if (!_projects.TryGetValue(id, out var project))
            {
                throw new KeyNotFoundException($"unknown desktop project: {id}");
            }

            _currentId = id;
            return project;
        }
    }

    /// <summary>收掉共用的 fiber 写句柄，相当于"关掉进程"。</summary>
    public async Task DisposeAsync() => await _boot.Context.Fiber.DisposeAsync().ConfigureAwait(false);
}
