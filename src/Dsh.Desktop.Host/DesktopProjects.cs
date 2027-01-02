namespace Dsh.Desktop.Host;

using System.Text;
using System.Text.Json.Nodes;
using Dsh.Session;

/// <summary>
/// 桌面上的"项目"（P3g）：每个项目有自己的工作区根、自己的会话日志与自己的核心上下文。
/// </summary>
/// <remarks>
/// **切换项目不再只是换一组会话。**
/// 两个项目各自 boot 一次，所以 A 项目的 `fs-local` 根与 B 项目不同——
/// 这是"A 的工具看不到 B 的文件"的物理保证，不是靠路径前缀做字符串过滤。
/// 项目清单落在同一份 catalog 里，重开进程后按清单重新挂载。
/// </remarks>
public sealed class DesktopProject(
    string id,
    string name,
    string root,
    DesktopBootResult boot,
    DesktopWorkspace workspace)
{
    /// <summary>项目身份。</summary>
    public string Id { get; } = id;

    /// <summary>给人看的项目名（可改，改后写回 catalog）。</summary>
    public string Name { get; internal set; } = name;

    /// <summary>墓碑：删除只从清单移除，不碰磁盘上的用户文件。</summary>
    public bool IsDeleted { get; internal set; }

    /// <summary>这个项目的工作区根。</summary>
    public string Root { get; } = root;

    /// <summary>这个项目自己的核心上下文。</summary>
    public DesktopBootResult Boot { get; } = boot;

    /// <summary>这个项目下的会话工作区。</summary>
    public DesktopWorkspace Workspace { get; } = workspace;
}

/// <summary>项目集合、当前项目与项目清单的持久化。</summary>
public sealed class DesktopProjects
{
    private readonly string _baseRoot;
    private readonly string _configPath;
    private readonly string _persistenceRoot;
    private readonly string _catalogPath;
    private readonly DesktopHostOptions _template;
    private readonly string _provider;
    private readonly string _model;
    private readonly object _gate = new();
    private readonly Dictionary<string, DesktopProject> _projects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DesktopSubagentSettingsController> _settings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IDesktopApprovalAnswers?> _answers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IDesktopApprovalDetails?> _details = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];
    // 含墓碑：id 计数不能回收，否则删除 project-2 再新建会继承它的旧文件。
    private readonly List<string> _all = [];
    private string _currentId;

    private DesktopProjects(
        string baseRoot,
        string configPath,
        DesktopHostOptions template,
        string provider,
        string model)
    {
        _baseRoot = baseRoot;
        _configPath = configPath;
        _template = template;
        _provider = provider;
        _model = model;
        _persistenceRoot = template.PersistenceRoot
            ?? throw new InvalidOperationException("project catalog needs a persistence root");
        _catalogPath = Path.Combine(_persistenceRoot, "projects.json");
        _currentId = "project-1";
    }

    /// <summary>按 catalog 挂载所有项目；没有 catalog 时建一个默认项目。</summary>
    /// <param name="baseRoot">默认项目的工作区根。</param>
    /// <param name="configPath">模型配置文件路径。</param>
    /// <param name="template">装配选项（模型适配器；持久化根指向 catalog 所在目录）。</param>
    /// <param name="provider">模型提供方路由。</param>
    /// <param name="model">模型名。</param>
    /// <param name="firstBoot">已经装好的默认项目宿主（避免重复 boot）；可为 <see langword="null"/>。</param>
    /// <returns>项目集合。</returns>
    public static async Task<DesktopProjects> CreateAsync(
        string baseRoot,
        string configPath,
        DesktopHostOptions template,
        string provider = "desktop",
        string model = "desktop",
        DesktopBootResult? firstBoot = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(baseRoot);
        ArgumentNullException.ThrowIfNull(template);
        if (string.IsNullOrEmpty(template.PersistenceRoot))
        {
            throw new InvalidOperationException("project catalog needs a persistence root");
        }

        Directory.CreateDirectory(template.PersistenceRoot);
        var projects = new DesktopProjects(baseRoot, configPath, template, provider, model);

        if (!File.Exists(projects._catalogPath))
        {
            var first = firstBoot is null
                ? await projects.MountAsync("project-1", "默认项目", baseRoot).ConfigureAwait(false)
                : await projects.AdoptAsync("project-1", "默认项目", baseRoot, firstBoot).ConfigureAwait(false);
            projects.Add(first);
            await projects.SaveAsync().ConfigureAwait(false);
            return projects;
        }

        var catalog = JsonNode.Parse(await File.ReadAllTextAsync(projects._catalogPath).ConfigureAwait(false))
            ?.AsArray()
            ?? throw new InvalidOperationException("project catalog is not an array");
        foreach (var node in catalog)
        {
            var item = node?.AsObject()
                ?? throw new InvalidOperationException("project catalog contains a non-object");
            var id = item["id"]?.GetValue<string>()
                ?? throw new InvalidOperationException("project catalog entry has no id");
            var name = item["name"]?.GetValue<string>() ?? id;
            var root = item["root"]?.GetValue<string>()
                ?? throw new InvalidOperationException($"project {id} has no workspace root");
            projects._all.Add(id);
            if (item["deleted"]?.GetValue<bool>() is true)
            {
                // 墓碑项不挂载：文件还在，但不在界面上，也不会被恢复。
                continue;
            }

            var mounted = await projects.MountAsync(id, name, root).ConfigureAwait(false);
            projects.Add(mounted);
        }

        if (projects._order.Count == 0)
        {
            throw new InvalidOperationException("project catalog has no projects");
        }

        projects._currentId = projects._order[0];
        return projects;
    }

    /// <summary>接纳一个已经装好的宿主作为默认项目，不再重复 boot。</summary>
    private async Task<DesktopProject> AdoptAsync(
        string id, string name, string root, DesktopBootResult boot)
    {
        var workspace = await DesktopWorkspace.CreateAsync(
            boot, _provider, _model, id + "-").ConfigureAwait(false);
        return new DesktopProject(id, name, root, boot, workspace);
    }

    private async Task<DesktopProject> MountAsync(string id, string name, string root)
    {
        Directory.CreateDirectory(root);
        var scoped = new DesktopHostOptions
        {
            LlmAdapters = _template.LlmAdapters,
            PersistenceRoot = Path.Combine(_persistenceRoot, "projects", id, "sessions"),
        };
        var boot = await DesktopHost.StartAsync(root, _configPath, scoped).ConfigureAwait(false);
        var workspace = await DesktopWorkspace.CreateAsync(
            boot, _provider, _model, id + "-").ConfigureAwait(false);
        return new DesktopProject(id, name, root, boot, workspace);
    }

    private void Add(DesktopProject project)
    {
        _projects.Add(project.Id, project);
        _order.Add(project.Id);
        if (!_all.Contains(project.Id, StringComparer.Ordinal))
        {
            _all.Add(project.Id);
        }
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

    /// <summary>桌面配置文件路径（设置 UI 的读写目标）。</summary>
    public string ConfigPath => _configPath;

    /// <summary>面向当前项目上下文的子代理设置控制器（preset 编辑与 provider 热切换）。</summary>
    public DesktopSubagentSettingsController Settings
    {
        get
        {
            lock (_gate)
            {
                var current = _projects[_currentId];
                if (!_settings.TryGetValue(current.Id, out var controller))
                {
                    controller = new DesktopSubagentSettingsController(
                        current.Boot.Context, _configPath, current.Boot.SubagentProviders);
                    _settings[current.Id] = controller;
                }
                return controller;
            }
        }
    }

    /// <summary>
    /// 面向当前项目上下文的审批答案接缝（§1214）：视图层按它把"允许/拒绝"对回待决票据。
    /// </summary>
    /// <remarks>
    /// <b>接缝跟着当前项目走。</b> 每个项目有自己的核心上下文与自己的应答者；
    /// 没装应答者（老装配）时返回 <see langword="null"/>——视图此时不接管输入区，
    /// 审批行仍走时间线里的普通一行。
    /// </remarks>
    public IDesktopApprovalAnswers? Answers
    {
        get
        {
            lock (_gate)
            {
                var current = _projects[_currentId];
                if (!_answers.TryGetValue(current.Id, out var answers))
                {
                    answers = current.Boot.Context.Get<DesktopApprovalAnswerer>(
                        DesktopApprovalAnswerer.ServiceName);
                    _answers[current.Id] = answers;
                }

                return answers;
            }
        }
    }

    /// <summary>
    /// 面向当前项目上下文的工具自有明细接缝（§1216，上游 conversation.approval.detail 子槽的对应物）：
    /// 视图层按 callId 取工具写的待决明细。
    /// </summary>
    /// <remarks>
    /// <b>接缝跟着当前项目走。</b> 没有工具登记明细（缺省装配）时返回
    /// <see langword="null"/>——视图的明细区不显示，卡片只有 headline 与动作行。
    /// </remarks>
    public IDesktopApprovalDetails? Details
    {
        get
        {
            lock (_gate)
            {
                var current = _projects[_currentId];
                if (!_details.TryGetValue(current.Id, out var details))
                {
                    details = current.Boot.Context.Get<IDesktopApprovalDetails>(
                        IDesktopApprovalDetails.ServiceName);
                    _details[current.Id] = details;
                }

                return details;
            }
        }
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

    /// <summary>新建项目（带自己的根目录）并切过去。</summary>
    /// <returns>新项目。</returns>
    public async Task<DesktopProject> CreateAsync()
    {
        string id;
        string root;
        lock (_gate)
        {
            id = $"project-{_all.Count + 1}";
            root = Path.Combine(_persistenceRoot, "projects", id, "workspace");
        }

        // boot 是同步阻塞的装配，不能卡着 _gate；挂好再一次性登记。
        var mounted = await MountAsync(id, id, root).ConfigureAwait(false);
        lock (_gate)
        {
            _projects.Add(mounted.Id, mounted);
            _order.Add(mounted.Id);
            _all.Add(mounted.Id);
            _currentId = mounted.Id;
        }

        await SaveAsync().ConfigureAwait(false);
        return mounted;
    }

    /// <summary>同步包装（UI 的事件处理器是同步的）。</summary>
    /// <returns>新项目。</returns>
    public DesktopProject Create() => CreateAsync().GetAwaiter().GetResult();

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

    /// <summary>改项目名并写回 catalog。</summary>
    /// <param name="id">项目身份。</param>
    /// <param name="name">新名字。</param>
    /// <exception cref="KeyNotFoundException">没有这个项目。</exception>
    public async Task RenameAsync(string id, string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (_gate)
        {
            if (!_projects.TryGetValue(id, out var project))
            {
                throw new KeyNotFoundException($"unknown desktop project: {id}");
            }

            project.Name = name;
        }

        await SaveAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 删除项目：只立墓碑、不碰磁盘上的文件，也不能删掉最后一个项目。
    /// </summary>
    /// <param name="id">项目身份。</param>
    /// <exception cref="InvalidOperationException">这是最后一个项目。</exception>
    public async Task DeleteAsync(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        DesktopProject project;
        lock (_gate)
        {
            if (_order.Count == 1)
            {
                throw new InvalidOperationException("the last desktop project cannot be deleted");
            }

            if (!_projects.TryGetValue(id, out project!))
            {
                throw new KeyNotFoundException($"unknown desktop project: {id}");
            }

            project.IsDeleted = true;
            _projects.Remove(id);
            _order.Remove(id);
            if (_currentId == id)
            {
                _currentId = _order[0];
            }
        }

        await project.Boot.Context.Fiber.DisposeAsync().ConfigureAwait(false);
        await SaveAsync().ConfigureAwait(false);
    }

    /// <summary>把项目清单写回 catalog。</summary>
    public async Task SaveAsync()
    {
        List<DesktopProject> snapshot;
        lock (_gate)
        {
            // 墓碑对象已从 _projects 摘掉，这里保存一份最小的壳给 catalog。
            snapshot = _all.Select(id =>
                _projects.TryGetValue(id, out var project)
                    ? project
                    : new DesktopProject(id, id, Path.Combine(_persistenceRoot, "projects", id, "workspace"),
                        null!, null!) { IsDeleted = true }).ToList();
        }

        // ⚠️ 手写 JSON：JsonArray.Add<T> 在 AOT 下带 RequiresDynamicCode（警告即错误）。
        var json = new StringBuilder("[");
        for (var index = 0; index < snapshot.Count; index++)
        {
            if (index > 0)
            {
                json.Append(',');
            }

            var project = snapshot[index];
            json.Append("{\"id\":").Append(Q(project.Id))
                .Append(",\"name\":").Append(Q(project.Name))
                .Append(",\"root\":").Append(Q(project.Root));
            if (project.IsDeleted)
            {
                json.Append(",\"deleted\":true");
            }

            json.Append('}');
        }

        json.Append(']');
        await File.WriteAllTextAsync(_catalogPath, json.ToString()).ConfigureAwait(false);
    }

    /// <summary>收掉所有项目的写句柄，相当于"关掉进程"。</summary>
    public async Task DisposeAsync()
    {
        foreach (var project in _projects.Values)
        {
            await project.Boot.Context.Fiber.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static string Q(string value) =>
        "\"" + System.Text.Json.JsonEncodedText.Encode(value).ToString() + "\"";
}
